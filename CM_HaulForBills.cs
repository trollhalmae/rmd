using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    /// <summary>
    /// WorkGiver: cross-map pre-haul ingredients for bills.
    /// - PUAH-like targetQueueA + countQueue multi-collect
    /// - planned(in-flight) tracking to prevent overshoot
    /// - per-bench single-hauler claim
    /// - HARD RULE: only pawns checked in bill worker tab may do this (pawnRestriction)
    /// - Also requires pawn can actually start the bill (PawnAllowedToStartAnew/Start)
    /// </summary>
    public class WorkGiver_CMW_CrossMapHaulIngredientsForBills : WorkGiver_Scanner
    {
        private const int CooldownTicks = 300;
        private static readonly Dictionary<int, int> _lastTryTick = new Dictionary<int, int>(256);

        private const int MaxQueue = 12;
        private const int MaxBillScan = 200;

        private const int NearBenchRadius = 8;
        private const int MaxPerThingTake = 75;

        // ---- in-flight planned (prevents overshoot across pawns/jobs) ----
        private struct PlanEntry { public int count; public int expires; }
        private static readonly Dictionary<long, PlanEntry> _planned = new Dictionary<long, PlanEntry>(256);

        // ---- Single-hauler guard (per bench) ----
        private struct BenchClaim { public int pawnId; public int expires; }
        private static readonly Dictionary<int, BenchClaim> _benchClaim = new Dictionary<int, BenchClaim>(64);

        private static void CleanupBenchClaims(int now)
        {
            if (_benchClaim.Count == 0) return;
            List<int> kill = null;
            foreach (var kv in _benchClaim)
            {
                if (now >= kv.Value.expires)
                {
                    if (kill == null) kill = new List<int>();
                    kill.Add(kv.Key);
                }
            }
            if (kill == null) return;
            for (int i = 0; i < kill.Count; i++) _benchClaim.Remove(kill[i]);
        }

        private static bool IsBenchClaimedByOther(Building bench, Pawn pawn, int now)
        {
            if (bench == null || pawn == null) return false;
            CleanupBenchClaims(now);

            BenchClaim c;
            if (_benchClaim.TryGetValue(bench.thingIDNumber, out c))
            {
                if (now < c.expires && c.pawnId != pawn.thingIDNumber)
                    return true;
            }
            return false;
        }

        private static void ClaimBench(Building bench, Pawn pawn, int now, int ttlTicks)
        {
            if (bench == null || pawn == null) return;
            if (ttlTicks < 120) ttlTicks = 120;
            CleanupBenchClaims(now);
            _benchClaim[bench.thingIDNumber] = new BenchClaim
            {
                pawnId = pawn.thingIDNumber,
                expires = now + ttlTicks
            };
        }

        // ---- plan key helpers ----
        private static long PlanKey(Building bench, ThingDef def)
        {
            unchecked
            {
                int b = bench != null ? bench.thingIDNumber : 0;
                int d = def != null ? (int)def.shortHash : 0;
                return ((long)b << 32) ^ (uint)d;
            }
        }

        private static void CleanupPlans(int now)
        {
            if (_planned.Count == 0) return;
            List<long> kill = null;
            foreach (var kv in _planned)
            {
                if (now >= kv.Value.expires)
                {
                    if (kill == null) kill = new List<long>();
                    kill.Add(kv.Key);
                }
            }
            if (kill == null) return;
            for (int i = 0; i < kill.Count; i++) _planned.Remove(kill[i]);
        }

        private static int GetPlanned(Building bench, ThingDef def, int now)
        {
            CleanupPlans(now);
            PlanEntry e;
            return _planned.TryGetValue(PlanKey(bench, def), out e) ? e.count : 0;
        }

        private static void AddPlanned(Building bench, ThingDef def, int add, int now, int ttl)
        {
            if (bench == null || def == null || add <= 0) return;
            CleanupPlans(now);

            long key = PlanKey(bench, def);
            PlanEntry e;
            if (_planned.TryGetValue(key, out e))
            {
                e.count += add;
                e.expires = Math.Max(e.expires, now + ttl);
                _planned[key] = e;
            }
            else
            {
                _planned[key] = new PlanEntry { count = add, expires = now + ttl };
            }
        }

        // ---- Bill pawn + worker-tab restriction helpers (RW 1.6 / C# 7.3) ----
        private const BindingFlags BillBind = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static MethodInfo _miPawnAllowedToStartAnew;
        private static MethodInfo _miPawnAllowedToStart;

        // Bill.pawnRestriction (field) or Bill.PawnRestriction (property) typically stores a Bill_PawnRestriction object.
        private static FieldInfo _fiPawnRestrictionObj;
        private static PropertyInfo _piPawnRestrictionObj;

        // cache resolved allows method per restriction type
        private static Type _tRestrCached;
        private static MethodInfo _miRestrAllows;

        /// <summary>
        /// HARD RULE: if bill has a worker-tab restriction, only pawns checked there are allowed.
        /// If we can't evaluate restriction reliably, fail-closed (return false).
        /// </summary>
        private static bool RestrictionAllows(Bill bill, Pawn pawn)
        {
            if (bill == null || pawn == null) return false;

            object restrObj = null;
            try
            {
                if (_fiPawnRestrictionObj == null)
                    _fiPawnRestrictionObj = typeof(Bill).GetField("pawnRestriction", BillBind);
                if (_fiPawnRestrictionObj != null)
                    restrObj = _fiPawnRestrictionObj.GetValue(bill);
            }
            catch { restrObj = null; }

            if (restrObj == null)
            {
                try
                {
                    if (_piPawnRestrictionObj == null)
                        _piPawnRestrictionObj = typeof(Bill).GetProperty("PawnRestriction", BillBind);
                    if (_piPawnRestrictionObj != null)
                        restrObj = _piPawnRestrictionObj.GetValue(bill, null);
                }
                catch { restrObj = null; }
            }

            // No restriction object => treat as "no worker-tab restriction"
            if (restrObj == null) return true;

            try
            {
                Type rt = restrObj.GetType();
                if (_tRestrCached != rt)
                {
                    _tRestrCached = rt;
                    _miRestrAllows =
                        rt.GetMethod("Allows", BillBind, null, new Type[] { typeof(Pawn) }, null) ??
                        rt.GetMethod("AllowsPawn", BillBind, null, new Type[] { typeof(Pawn) }, null) ??
                        rt.GetMethod("PawnAllowed", BillBind, null, new Type[] { typeof(Pawn) }, null) ??
                        rt.GetMethod("Allowed", BillBind, null, new Type[] { typeof(Pawn) }, null);
                }

                if (_miRestrAllows == null) return false;
                object ret = _miRestrAllows.Invoke(restrObj, new object[] { pawn });
                return ret is bool && (bool)ret;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Absolute gate:
        /// 1) worker tab assignment (restriction) must allow pawn
        /// 2) pawn must be able to start the bill (vanilla checks)
        /// Fail-closed on uncertainty.
        /// </summary>
        private static bool PawnAllowedForBill(Bill bill, Pawn pawn)
        {
            if (bill == null || pawn == null) return false;

            // 1) Worker tab restriction (user assignment) is absolute.
            if (!RestrictionAllows(bill, pawn))
                return false;

            // 2) Must actually be able to start the bill (work enabled/capability/etc.)
            try
            {
                if (_miPawnAllowedToStartAnew == null)
                    _miPawnAllowedToStartAnew = typeof(Bill).GetMethod(
                        "PawnAllowedToStartAnew", BillBind, null, new Type[] { typeof(Pawn) }, null);

                if (_miPawnAllowedToStartAnew != null)
                    return (bool)_miPawnAllowedToStartAnew.Invoke(bill, new object[] { pawn });
            }
            catch { }

            try
            {
                if (_miPawnAllowedToStart == null)
                    _miPawnAllowedToStart = typeof(Bill).GetMethod(
                        "PawnAllowedToStart", BillBind, null, new Type[] { typeof(Pawn) }, null);

                if (_miPawnAllowedToStart != null)
                    return (bool)_miPawnAllowedToStart.Invoke(bill, new object[] { pawn });
            }
            catch { }

            // Can't prove startability -> fail closed
            return false;
        }

        // ---------------------------------------------------------------------

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            if (pawn == null || pawn.Map == null) yield break;
            List<Thing> list = pawn.Map.listerThings != null
                ? pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                : null;

            if (list == null) yield break;
            for (int i = 0; i < list.Count; i++) yield return list[i];
        }

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            if (pawn == null || pawn.Map == null) return true;
            if (!CrossMapLink.IsReady) return true;
            if (CrossMapLink.InsideMap == null || CrossMapLink.OutsideMap == null) return true;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            int last;
            if (_lastTryTick.TryGetValue(pawn.thingIDNumber, out last) && now < last + CooldownTicks)
                return true;

            return false;
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (pawn == null || t == null) return false;
            if (pawn.Map == null) return false;
            if (!CrossMapLink.IsReady) return false;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            int last;
            if (_lastTryTick.TryGetValue(pawn.thingIDNumber, out last) && now < last + CooldownTicks)
                return false;

            if (t.Map != pawn.Map) return false;
            if (!t.Spawned) return false;
            if (!t.def.EverHaulable) return false;
            if (t.IsForbidden(pawn)) return false;

            // If storage exists => SlotGroup priority; otherwise allow portal radius/home fallback via util.
            if (!CMW_BillUtil.IsValidBillSourceThing(pawn.Map, t, fallbackRadius: 30))
                return false;

            Map hub = GetOtherMap(pawn.Map);
            if (hub == null) return false;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
            IntVec3 arrival = CrossMapLink.GetAutoPortalCell(hub);
            if (!approach.IsValid || !arrival.IsValid) return false;
            if (!approach.InBounds(pawn.Map) || !arrival.InBounds(hub)) return false;

            // IMPORTANT: Don't create jobs that can't reach portal cell.
            if (!approach.Standable(pawn.Map)) return false;
            if (!pawn.CanReach(approach, PathEndMode.OnCell, Danger.Some)) return false;

            Building bench;
            if (!TryFindBenchRequestingDef(hub, t.def, pawn, out bench)) return false;

            if (IsBenchClaimedByOther(bench, pawn, now)) return false;

            int remaining = ComputeRemainingNeededForDefAtBench(bench, t.def, NearBenchRadius, now);
            if (remaining <= 0) return false;

            if (!pawn.CanReserve(t, 1, -1, null, forced)) return false;
            if (!pawn.CanReach(t, PathEndMode.ClosestTouch, Danger.Some)) return false;

            return true;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (pawn == null || t == null) return null;
            if (pawn.Map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            Map hub = GetOtherMap(pawn.Map);
            if (hub == null) return null;

            Building bench;
            if (!TryFindBenchRequestingDef(hub, t.def, pawn, out bench)) return null;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            int remaining = ComputeRemainingNeededForDefAtBench(bench, t.def, NearBenchRadius, now);
            if (remaining <= 0) return null;

            if (IsBenchClaimedByOther(bench, pawn, now)) return null;
            ClaimBench(bench, pawn, now, ttlTicks: 1800);

            _lastTryTick[pawn.thingIDNumber] = now;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
            IntVec3 arrival = CrossMapLink.GetAutoPortalCell(hub);

            if (!approach.IsValid || !arrival.IsValid) return null;
            if (!approach.InBounds(pawn.Map) || !arrival.InBounds(hub)) return null;
            if (!approach.Standable(pawn.Map)) return null;
            if (!pawn.CanReach(approach, PathEndMode.OnCell, Danger.Some)) return null;

            int firstTake = Math.Min(t.stackCount, Math.Min(MaxPerThingTake, remaining));
            if (firstTake <= 0) return null;

            Job job = JobMaker.MakeJob(CMW_JobDefOf2.CMW_HaulAcrossMaps, t, new LocalTargetInfo(approach));
            job.count = firstTake;
            job.targetC = new LocalTargetInfo(arrival);

            // bench metadata for JobDriver
            if (job.targetQueueB == null) job.targetQueueB = new List<LocalTargetInfo>();
            job.targetQueueB.Clear();
            if (bench != null) job.targetQueueB.Add(bench);

            // also set targetB for reliable goto-to-bench in JobDriver
            if (bench != null) job.targetB = bench;

            // Queue A: only remaining needed amount
            if (job.targetQueueA == null) job.targetQueueA = new List<LocalTargetInfo>();
            if (job.countQueue == null) job.countQueue = new List<int>();
            job.targetQueueA.Clear();
            job.countQueue.Clear();

            job.targetQueueA.Add(t);
            job.countQueue.Add(firstTake);
            remaining -= firstTake;

            if (remaining > 0)
                TryBuildQueue(pawn, t, forced, job, remaining);

            // in-flight planned record
            int planned = 0;
            try
            {
                for (int i = 0; i < job.countQueue.Count; i++) planned += job.countQueue[i];
            }
            catch { planned = 0; }

            AddPlanned(bench, t.def, planned, now, ttl: 1800);

            return job;
        }

        // ---------------- internals ----------------

        private static Map GetOtherMap(Map cur)
        {
            if (cur == null) return null;
            Map inside = CrossMapLink.InsideMap;
            Map outside = CrossMapLink.OutsideMap;
            if (inside == null || outside == null) return null;

            if (cur == inside) return outside;
            if (cur == outside) return inside;
            return null;
        }

        /// <summary>
        /// Finds a bench on mapWithBills that currently wants 'def' AND the pawn is allowed for at least one such bill.
        /// </summary>
        private static bool TryFindBenchRequestingDef(Map mapWithBills, ThingDef def, Pawn pawn, out Building bestBench)
        {
            bestBench = null;
            if (mapWithBills == null || def == null || pawn == null) return false;

            int scanned = 0;

            try
            {
                List<Thing> benches = mapWithBills.listerThings != null
                    ? mapWithBills.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial)
                    : null;

                if (benches == null) return false;

                for (int i = 0; i < benches.Count; i++)
                {
                    Building b = benches[i] as Building;
                    if (b == null) continue;

                    IBillGiver giver = b as IBillGiver;
                    if (giver == null) continue;

                    BillStack stack = giver.BillStack;
                    if (stack == null) continue;

                    List<Bill> bills = stack.Bills;
                    if (bills == null || bills.Count == 0) continue;

                    for (int j = 0; j < bills.Count; j++)
                    {
                        Bill bill = bills[j];
                        if (bill == null) continue;
                        if (bill.suspended) continue;
                        if (!bill.ShouldDoNow()) continue;

                        if (CMW_BillUtil.BillWantsDef(bill, def) && PawnAllowedForBill(bill, pawn))
                        {
                            bestBench = b;
                            return true;
                        }

                        scanned++;
                        if (scanned > MaxBillScan) return false;
                    }
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// remaining = need - haveNear - inflight(planned)
        /// </summary>
        private static int ComputeRemainingNeededForDefAtBench(Building bench, ThingDef def, int radius, int now)
        {
            if (bench == null || bench.Destroyed || bench.Map == null || def == null) return 0;

            int need = ComputeNeedForDefAtBench_Minimum(bench, def);
            if (need <= 0) return 0;

            int have = CountDefNear(bench.Map, def, bench.Position, radius);
            int inflight = GetPlanned(bench, def, now);

            int remaining = need - have - inflight;
            return remaining > 0 ? remaining : 0;
        }

        /// <summary>
        /// Minimum need model: sum ingredient base counts of active bills that want this def.
        /// </summary>
        private static int ComputeNeedForDefAtBench_Minimum(Building bench, ThingDef def)
        {
            try
            {
                IBillGiver giver = bench as IBillGiver;
                if (giver == null) return 0;

                List<Bill> bills = giver.BillStack != null ? giver.BillStack.Bills : null;
                if (bills == null || bills.Count == 0) return 0;

                int need = 0;

                for (int i = 0; i < bills.Count; i++)
                {
                    Bill bill = bills[i];
                    if (bill == null) continue;
                    if (bill.suspended) continue;
                    if (!bill.ShouldDoNow()) continue;
                    if (!CMW_BillUtil.BillWantsDef(bill, def)) continue;

                    List<IngredientCount> ings = bill.recipe != null ? bill.recipe.ingredients : null;
                    if (ings == null) continue;

                    for (int k = 0; k < ings.Count; k++)
                    {
                        IngredientCount ing = ings[k];
                        if (ing == null || ing.filter == null) continue;
                        if (!ing.filter.Allows(def)) continue;

                        float bc = 0f;
                        try { bc = ing.GetBaseCount(); } catch { bc = 0f; }

                        int ic = (int)Math.Ceiling(bc);
                        if (ic > 0) need += ic;
                    }
                }

                return need;
            }
            catch { }

            return 0;
        }

        private static int CountDefNear(Map map, ThingDef def, IntVec3 center, int radius)
        {
            if (map == null || def == null) return 0;

            int r2 = radius * radius;
            int sum = 0;

            try
            {
                List<Thing> list = map.listerThings != null ? map.listerThings.ThingsOfDef(def) : null;
                if (list == null || list.Count == 0) return 0;

                for (int i = 0; i < list.Count; i++)
                {
                    Thing t = list[i];
                    if (t == null || t.Destroyed || !t.Spawned) continue;
                    if ((t.Position - center).LengthHorizontalSquared > r2) continue;

                    int sc = 0;
                    try { sc = t.stackCount; } catch { sc = 0; }
                    if (sc > 0) sum += sc;
                }
            }
            catch { }

            return sum;
        }

        private static void TryBuildQueue(Pawn pawn, Thing root, bool forced, Job job, int remainingNeed)
        {
            if (pawn == null || root == null || pawn.Map == null || job == null) return;
            if (remainingNeed <= 0) return;

            if (job.targetQueueA == null) job.targetQueueA = new List<LocalTargetInfo>();
            if (job.countQueue == null) job.countQueue = new List<int>();

            List<Thing> haulables = pawn.Map.listerThings != null
                ? pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                : null;

            if (haulables == null) return;

            int added = job.targetQueueA.Count;

            for (int i = 0; i < haulables.Count && added < MaxQueue && remainingNeed > 0; i++)
            {
                Thing cand = haulables[i];
                if (cand == null || cand == root) continue;

                if (!cand.Spawned) continue;
                if (cand.def != root.def) continue;
                if (cand.IsForbidden(pawn)) continue;
                if (!CMW_BillUtil.IsValidBillSourceThing(pawn.Map, cand, fallbackRadius: 30)) continue;

                if (!pawn.CanReserve(cand, 1, -1, null, forced)) continue;
                if (!pawn.CanReach(cand, PathEndMode.ClosestTouch, Danger.Some)) continue;

                int take = Math.Min(cand.stackCount, Math.Min(MaxPerThingTake, remainingNeed));
                if (take <= 0) continue;

                job.targetQueueA.Add(cand);
                job.countQueue.Add(take);
                remainingNeed -= take;
                added++;
            }
        }
    }
}