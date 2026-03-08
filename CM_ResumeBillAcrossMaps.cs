using RimWorld;
using RimWorld.Planet;
using System;
using System.Collections.Generic;
using System.Reflection;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    public enum CMW_ResumeProbeResult
    {
        None,
        Deferred,
        Ready
    }

    public static class CMW_CrossLevelResumeJobFactory
    {
        public static Job MakeResumeBillAcrossMapsJob(Pawn pawn, Building bench, Bill bill)
        {
            if (pawn == null || bench == null || bill == null) return null;
            if (pawn.Map == null || bench.Map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            Job job = JobMaker.MakeJob(CMW_JobDefOf2.CMW_ResumeBillAcrossMaps, bench);
            job.bill = bill;
            job.globalTarget = new GlobalTargetInfo(IntVec3.Zero, bench.Map, false);
            job.expiryInterval = 1800;
            job.checkOverrideOnExpire = true;
            job.playerForced = false;
            return job;
        }
    }

    public static class CMW_ResumeAfterInterruptGate
    {
        private static readonly Dictionary<int, int> blockedUntilByPawn = new Dictionary<int, int>();

        public static void Set(Pawn pawn, int ticks)
        {
            if (pawn == null) return;
            blockedUntilByPawn[pawn.thingIDNumber] = Find.TickManager.TicksGame + ticks;
        }

        public static bool IsBlocked(Pawn pawn, out int blockedUntilTick)
        {
            blockedUntilTick = 0;
            if (pawn == null) return false;

            int until;
            if (!blockedUntilByPawn.TryGetValue(pawn.thingIDNumber, out until))
                return false;

            if (Find.TickManager.TicksGame >= until)
            {
                blockedUntilByPawn.Remove(pawn.thingIDNumber);
                return false;
            }

            blockedUntilTick = until;
            return true;
        }

        public static void Clear(Pawn pawn)
        {
            if (pawn == null) return;
            blockedUntilByPawn.Remove(pawn.thingIDNumber);
        }
    }

    internal static class CMW_BillResumeDeferredUntil
    {
        private static readonly Dictionary<int, int> BenchDeferredUntil = new Dictionary<int, int>();

        public static bool IsDeferred(Building bench)
        {
            if (bench == null || Find.TickManager == null) return false;
            int until;
            if (!BenchDeferredUntil.TryGetValue(bench.thingIDNumber, out until)) return false;
            if (Find.TickManager.TicksGame >= until)
            {
                BenchDeferredUntil.Remove(bench.thingIDNumber);
                return false;
            }
            return true;
        }

        public static int GetUntil(Building bench)
        {
            if (bench == null) return -1;
            int until;
            return BenchDeferredUntil.TryGetValue(bench.thingIDNumber, out until) ? until : -1;
        }

        public static void Set(Building bench, int ticks)
        {
            if (bench == null || Find.TickManager == null) return;
            BenchDeferredUntil[bench.thingIDNumber] = Find.TickManager.TicksGame + Math.Max(1, ticks);
        }

        public static void Clear(Building bench)
        {
            if (bench == null) return;
            BenchDeferredUntil.Remove(bench.thingIDNumber);
        }
    }

    internal static class CMW_BillResumeRecentAttempt
    {
        private static readonly Dictionary<string, int> _until = new Dictionary<string, int>();

        private static int NowTick => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

        private static string MakeKey(Pawn pawn, Building bench, Bill bill)
        {
            if (pawn == null || bench == null || bill == null) return null;
            return pawn.thingIDNumber.ToString() + ":" + bench.thingIDNumber.ToString() + ":" + bill.GetHashCode().ToString();
        }

        public static bool IsBlocked(Pawn pawn, Building bench, Bill bill)
        {
            string key = MakeKey(pawn, bench, bill);
            if (key == null) return false;
            int until;
            if (!_until.TryGetValue(key, out until)) return false;
            if (NowTick >= until)
            {
                _until.Remove(key);
                return false;
            }
            return true;
        }

        public static int GetUntil(Pawn pawn, Building bench, Bill bill)
        {
            string key = MakeKey(pawn, bench, bill);
            if (key == null) return -1;
            int until;
            return _until.TryGetValue(key, out until) ? until : -1;
        }

        public static void Set(Pawn pawn, Building bench, Bill bill, int ticks)
        {
            string key = MakeKey(pawn, bench, bill);
            if (key == null) return;
            if (ticks < 60) ticks = 60;
            _until[key] = NowTick + ticks;
        }

        public static void Clear(Pawn pawn, Building bench, Bill bill)
        {
            string key = MakeKey(pawn, bench, bill);
            if (key == null) return;
            _until.Remove(key);
        }
    }

    internal static class CMW_BillResumeUtility
    {
        private const int SearchRadius = 8;
        private const float FoodBlockBelow = 0.30f;
        private const float RestBlockBelow = 0.30f;
        private const float JoyBlockBelow = 0.30f;
        private const float FoodAllowAbove = 0.32f;
        private const float RestAllowAbove = 0.32f;
        private const float JoyAllowAbove = 0.32f;
        private const int BusyDeferTicks = 240;
        private const int NeedsDeferTicks = 180;
        private const int ResumeRetryCooldownTicks = 180;

        public static CMW_ResumeProbeResult TryProbeResumeJob(Pawn pawn, Map otherMap, out Job job, out HashSet<int> blockedBenchIds)
        {
            job = null;
            blockedBenchIds = new HashSet<int>();
            if (pawn == null || otherMap == null) return CMW_ResumeProbeResult.None;

            List<Thing> buildings = otherMap.listerThings != null
                ? otherMap.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial)
                : null;
            if (buildings == null || buildings.Count == 0) return CMW_ResumeProbeResult.None;

            bool anyDeferred = false;

            for (int i = 0; i < buildings.Count; i++)
            {
                Building bench = buildings[i] as Building;
                if (bench == null || bench.DestroyedOrNull() || !bench.Spawned) continue;
                if (!(bench is IBillGiver)) continue;

                Bill chosenBill;
                if (!TryFindAnyCandidateBillForResume(bench, out chosenBill))
                    continue;

                if (!HasRelevantUnfinishedNearBench(bench, chosenBill))
                {
                    CMW_BillResumeDeferredUntil.Clear(bench);
                    continue;
                }

                blockedBenchIds.Add(bench.thingIDNumber);

                string sameBillBusyReason;
                if (IsSameBillAlreadyActiveOrQueued(pawn, bench, chosenBill, out sameBillBusyReason))
                {
                    Log.Message("[CMW_BillTest][RESUME] SkipProbeActive pawn=" + pawn.LabelShort
                        + " bench=" + bench.LabelCap
                        + " reason=" + sameBillBusyReason);
                    anyDeferred = true;
                    continue;
                }

                if (CMW_BillResumeRecentAttempt.IsBlocked(pawn, bench, chosenBill))
                {
                    int until = CMW_BillResumeRecentAttempt.GetUntil(pawn, bench, chosenBill);
                    Log.Message("[CMW_BillTest][RESUME] RetryCooldown pawn=" + pawn.LabelShort
                        + " bench=" + bench.LabelCap
                        + " until=" + until);
                    anyDeferred = true;
                    continue;
                }

                if (CMW_BillResumeDeferredUntil.IsDeferred(bench))
                {
                    blockedBenchIds.Add(bench.thingIDNumber);
                    int until = CMW_BillResumeDeferredUntil.GetUntil(bench);
                    Log.Message("[CMW_BillTest][RESUME] DeferredActive pawn=" + pawn.LabelShort
                        + " bench=" + bench.LabelCap
                        + " until=" + until);
                    anyDeferred = true;
                    continue;
                }

                string reason;
                int deferTicks;
                if (ShouldDeferResumeForNeedsOrBusy(pawn, out reason, out deferTicks))
                {
                    blockedBenchIds.Add(bench.thingIDNumber);
                    Log.Message("[CMW_BillTest][RESUME] Defer pawn=" + pawn.LabelShort + " reason=" + reason);
                    CMW_BillResumeDeferredUntil.Set(bench, deferTicks);
                    anyDeferred = true;
                    continue;
                }

                ThingDef ingredientDef;
                int neededCount;
                Map sourceMap;
                bool stillNeedCrossMap = CMW_CrossLevelBillUtility.TryFindCrossMapBillNeed(
                    pawn, bench, chosenBill, out ingredientDef, out neededCount, out sourceMap);
                if (stillNeedCrossMap)
                {
                    Log.Message("[CMW_BillTest][RESUME] ProbeResumeNeedSupply pawn=" + pawn.LabelShort
                        + " bench=" + bench.LabelCap
                        + " nextDef=" + (ingredientDef != null ? ingredientDef.defName : "null")
                        + " nextNeed=" + neededCount);
                    CMW_BillResumeDeferredUntil.Clear(bench);
                    job = CMW_CrossLevelBillJobFactory.MakeDoBillAcrossMapsJob(pawn, bench, chosenBill);
                    if (job != null)
                    {
                        CMW_BillResumeRecentAttempt.Set(pawn, bench, chosenBill, ResumeRetryCooldownTicks);
                        return CMW_ResumeProbeResult.Ready;
                    }
                    anyDeferred = true;
                    continue;
                }

                CMW_BillResumeDeferredUntil.Clear(bench);
                job = CMW_CrossLevelResumeJobFactory.MakeResumeBillAcrossMapsJob(pawn, bench, chosenBill);
                if (job != null)
                {
                    CMW_BillResumeRecentAttempt.Set(pawn, bench, chosenBill, ResumeRetryCooldownTicks);
                    Log.Message("[CMW_BillTest][RESUME] MakeResumeJob pawn=" + pawn.LabelShort
                        + " bench=" + bench.LabelCap
                        + " bill=" + chosenBill.LabelCap);
                    return CMW_ResumeProbeResult.Ready;
                }
            }

            return anyDeferred ? CMW_ResumeProbeResult.Deferred : CMW_ResumeProbeResult.None;
        }

        private static bool ShouldDeferResumeForNeedsOrBusy(Pawn pawn, out string reason, out int deferTicks)
        {
            reason = null;
            deferTicks = NeedsDeferTicks;
            if (pawn == null) { reason = "null"; return true; }
            if (pawn.Drafted) { reason = "drafted"; return true; }
            if (pawn.needs != null)
            {
                float food = 1f, rest = 1f, joy = 1f;
                try { if (pawn.needs.food != null) food = pawn.needs.food.CurLevelPercentage; } catch { }
                try { if (pawn.needs.rest != null) rest = pawn.needs.rest.CurLevelPercentage; } catch { }
                try { if (pawn.needs.joy != null) joy = pawn.needs.joy.CurLevelPercentage; } catch { }

                if (food < FoodBlockBelow) { reason = "food:" + food.ToString("F2"); return true; }
                if (rest < RestBlockBelow) { reason = "rest:" + rest.ToString("F2"); return true; }
                if (joy < JoyBlockBelow) { reason = "joy:" + joy.ToString("F2"); return true; }

                if (food < FoodAllowAbove) { reason = "food:" + food.ToString("F2"); return true; }
                if (rest < RestAllowAbove) { reason = "rest:" + rest.ToString("F2"); return true; }
                if (joy < JoyAllowAbove) { reason = "joy:" + joy.ToString("F2"); return true; }
            }

            try
            {
                Job curJob = pawn.CurJob;
                if (curJob != null)
                {
                    JobDef jd = curJob.def;
                    string jdName = jd != null ? jd.defName : "";
                    bool idleLike = jdName == "Wait" || jdName == "Wait_MaintainPost" || jdName == "GotoWander" || jdName == "WaitCombat";
                    bool ourBill = jdName == "DoBill" || jdName == "CMW_DoBillAcrossMaps" || jdName == "CMW_DeliverBillAcrossMapsPayload" || jdName == "CMW_ResumeBillAcrossMaps";
                    if (!idleLike && !ourBill)
                    {
                        reason = "busy:" + jdName;
                        deferTicks = BusyDeferTicks;
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }


        private static bool SameBillJobMatches(Job j, Building bench, Bill bill)
        {
            if (j == null || bench == null || bill == null) return false;
            if (j.bill != null && j.bill != bill) return false;
            Thing a = null;
            try { a = j.targetA.Thing; } catch { a = null; }
            if (a != null && a != bench) return false;
            string defName = j.def != null ? j.def.defName : null;
            return defName == "DoBill"
                || defName == "CMW_DoBillAcrossMaps"
                || defName == "CMW_DeliverBillAcrossMapsPayload"
                || defName == "CMW_ResumeBillAcrossMaps";
        }

        private static bool IsSameBillAlreadyActiveOrQueued(Pawn pawn, Building bench, Bill bill, out string why)
        {
            why = null;
            if (pawn == null || bench == null || bill == null || pawn.jobs == null) return false;

            Job cur = null;
            try { cur = pawn.CurJob; } catch { cur = null; }
            if (SameBillJobMatches(cur, bench, bill))
            {
                why = "cur:" + (cur != null && cur.def != null ? cur.def.defName : "null");
                return true;
            }

            try
            {
                if (pawn.jobs.jobQueue != null)
                {
                    var queued = pawn.jobs.jobQueue;
                    for (int i = 0; i < queued.Count; i++)
                    {
                        Job q = queued[i].job;
                        if (!SameBillJobMatches(q, bench, bill)) continue;
                        why = "queue:" + (q != null && q.def != null ? q.def.defName : "null");
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }
        private static bool TryFindAnyCandidateBillForResume(Building bench, out Bill chosenBill)
        {
            chosenBill = null;
            if (bench == null) return false;
            IBillGiver giver = bench as IBillGiver;
            if (giver == null || giver.BillStack == null) return false;
            List<Bill> bills = giver.BillStack.Bills;
            if (bills == null || bills.Count == 0) return false;

            for (int i = 0; i < bills.Count; i++)
            {
                Bill bill = bills[i];
                if (bill == null) continue;
                if (bill.suspended) continue;
                if (!bill.ShouldDoNow()) continue;
                chosenBill = bill;
                return true;
            }
            return false;
        }

        public static bool HasRelevantUnfinishedNearBench(Building bench, Bill bill)
        {
            if (bench == null || bench.Map == null || bill == null) return false;
            List<Thing> allThings = null;
            try { allThings = bench.Map.listerThings != null ? bench.Map.listerThings.AllThings : null; }
            catch { allThings = null; }
            if (allThings == null || allThings.Count == 0) return false;

            int r2 = SearchRadius * SearchRadius;
            for (int i = 0; i < allThings.Count; i++)
            {
                Thing t = allThings[i];
                if (!(t is UnfinishedThing)) continue;
                if (t == null || t.Destroyed || !t.Spawned) continue;
                if ((t.Position - bench.Position).LengthHorizontalSquared > r2) continue;
                if (MatchesUnfinishedToBill(t, bill)) return true;
            }
            return false;
        }

        private static bool MatchesUnfinishedToBill(Thing unfinished, Bill bill)
        {
            if (unfinished == null || bill == null) return false;
            object boundBill = TryGetMember(unfinished, "BoundBill");
            if (boundBill == null) boundBill = TryGetMember(unfinished, "boundBill");
            if (boundBill == bill) return true;

            object recipeA = TryGetMember(unfinished, "Recipe");
            if (recipeA == null) recipeA = TryGetMember(unfinished, "recipe");
            RecipeDef recipe = recipeA as RecipeDef;
            if (recipe != null && bill.recipe != null && recipe == bill.recipe) return true;
            return false;
        }

        private static object TryGetMember(object obj, string name)
        {
            if (obj == null || string.IsNullOrEmpty(name)) return null;
            Type t = obj.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                PropertyInfo pi = t.GetProperty(name, flags);
                if (pi != null) return pi.GetValue(obj, null);
            }
            catch { }
            try
            {
                FieldInfo fi = t.GetField(name, flags);
                if (fi != null) return fi.GetValue(obj);
            }
            catch { }
            return null;
        }
    }

    public class JobDriver_CMW_ResumeBillAcrossMaps : JobDriver
    {
        private const int PortalWaitTicks = 1;

        private Building Bench => job != null ? job.targetA.Thing as Building : null;
        private Bill SelectedBill => job != null ? job.bill : null;

        private void DLog(string msg)
        {
            Log.Message("[CMW_BillTest][RSM] pawn=" + (pawn != null ? pawn.LabelShort : "null") + " " + msg);
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOn(() => pawn == null || pawn.Dead || pawn.Downed || pawn.Map == null);
            this.FailOn(() => Bench == null || Bench.Destroyed || Bench.Map == null);

            yield return CMW_ToilHelpers.Instant(() =>
            {
                DLog("Start bench=" + (Bench != null ? Bench.LabelCap : "null")
                    + " benchMap=" + (Bench != null && Bench.Map != null ? Bench.Map.uniqueID.ToString() : "null")
                    + " bill=" + (SelectedBill != null ? SelectedBill.LabelCap : "null"));
            });

            yield return CMW_ToilHelpers.Instant(() =>
            {
                Building bench = Bench;
                Bill bill = SelectedBill;
                if (bench == null || bill == null)
                {
                    DLog("missing bench/bill -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                bool hasUnfinished = CMW_BillResumeUtility.HasRelevantUnfinishedNearBench(bench, bill);
                DLog("resume hasUnfinished=" + hasUnfinished);

                if (!hasUnfinished)
                {
                    DLog("no unfinished near bench -> continue to bench/start");
                }
            });

            yield return new Toil
            {
                initAction = () =>
                {
                    Building bench = Bench;
                    if (bench == null || bench.Map == null)
                    {
                        DLog("missing bench/map before portal walk -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    if (pawn.Map == bench.Map)
                    {
                        DLog("already on benchMap before portal walk");
                        ReadyForNextToil();
                        return;
                    }

                    IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
                    if (!approach.IsValid)
                    {
                        DLog("invalid approach -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    DLog("walkToBenchPortal approach=" + approach
                        + " fromMap=" + (pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null")
                        + " toBenchMap=" + (bench.Map != null ? bench.Map.uniqueID.ToString() : "null"));
                    pawn.pather.StartPath(approach, PathEndMode.OnCell);
                },
                defaultCompleteMode = ToilCompleteMode.PatherArrival
            };

            Toil benchPortalWait = Toils_General.Wait(PortalWaitTicks);
            benchPortalWait.WithProgressBarToilDelay(TargetIndex.A);
            yield return benchPortalWait;

            yield return CMW_ToilHelpers.Instant(() =>
            {
                Building bench = Bench;
                if (bench == null || bench.Map == null)
                {
                    DLog("missing bench/map after portal walk -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                if (pawn.Map != bench.Map)
                {
                    IntVec3 arrival = CrossMapLink.GetAutoPortalCell(bench.Map);
                    if (!arrival.IsValid)
                    {
                        DLog("invalid arrival -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    CMW_CrossLevelHaulUtil.TeleportPawn(pawn, bench.Map, arrival);
                    DLog("teleported arrival=" + arrival);
                }
            });

            yield return new Toil
            {
                initAction = () =>
                {
                    Building bench = Bench;
                    if (bench == null || bench.Destroyed || bench.Map != pawn.Map)
                    {
                        ReadyForNextToil();
                        return;
                    }
                    pawn.pather.StartPath(bench, PathEndMode.Touch);
                },
                defaultCompleteMode = ToilCompleteMode.PatherArrival
            };

            yield return CMW_ToilHelpers.Instant(() =>
            {
                Building bench = Bench;
                Bill bill = SelectedBill;
                if (bench == null || bill == null)
                {
                    DLog("resume missing bench/bill at start -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                bool started = CMW_BillJobStarter.TryStartBillJobNow(pawn, bench, bill, DLog);
                if (started) CMW_BillResumeRecentAttempt.Clear(pawn, bench, bill);
                DLog("resume start vanilla doBill=" + started);
                EndJobWith(JobCondition.Succeeded);
            });
        }
    }
}
