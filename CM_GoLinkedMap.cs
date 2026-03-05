using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    /// <summary>
    /// Outside에 있는 폰이 Inside에 "정리/운반(재배치 포함)" 할 일이 있으면 먼저 Inside로 입장시키는 WorkGiver.
    /// - NonScanJob 기반
    /// </summary>
    public class WorkGiver_CMW_GoInsideForWork : WorkGiver
    {
        private const int CooldownTicks = 600;
        private static readonly Dictionary<int, int> lastTryTick = new Dictionary<int, int>();

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            if (pawn == null || pawn.Map == null) return true;
            if (!CrossMapLink.IsReady) return true;

            Map outside = CrossMapLink.OutsideMap;
            Map inside = CrossMapLink.InsideMap;
            if (outside == null || inside == null) return true;

            if (pawn.Map != outside) return true;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            int key = pawn.thingIDNumber;
            int last;
            if (lastTryTick.TryGetValue(key, out last) && now < last + CooldownTicks) return true;

            return !InsideNeedsWork(inside);
        }

        public override Job NonScanJob(Pawn pawn)
        {
            if (pawn == null || pawn.Map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            // ✅ Guard: 크로스맵 운반 잡 진행 중에는 맵 이동 잡이 끼어들지 않게 한다.
            try
            {
                var cur = pawn.CurJob;
                if (cur != null && cur.def != null && cur.def.defName == "CMW_HaulAcrossMaps") return null;

                var drv = pawn.jobs?.curDriver;
                if (drv != null && drv.GetType().Name == "JobDriver_CMW_HaulAcrossMaps") return null;

                if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null) return null;
            }
            catch { }

            Map outside = CrossMapLink.OutsideMap;
            Map inside = CrossMapLink.InsideMap;
            if (outside == null || inside == null) return null;
            if (pawn.Map != outside) return null;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            lastTryTick[pawn.thingIDNumber] = now;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(outside);
            if (!approach.IsValid || !approach.InBounds(outside)) return null;
            if (!approach.Standable(outside)) return null;
            if (!pawn.CanReach(approach, PathEndMode.OnCell, Danger.Some)) return null;

            IntVec3 arrival = CrossMapLink.GetAutoPortalCell(inside);
            if (!arrival.IsValid || !arrival.InBounds(inside)) return null;

            Job job = JobMaker.MakeJob(CMW_JobDefOf2.CMW_GoToLinkedMap, approach);
            job.targetC = new LocalTargetInfo(arrival);
            job.expiryInterval = 1200;
            job.checkOverrideOnExpire = true;

            CMW_DebugLog.MsgThrottled($"[CMW][GoInside][JobMade] pawn={CMW_DebugLog.PawnTag(pawn)} outside={outside.uniqueID} inside={inside.uniqueID} approach={approach}", 90);
            return job;
        }

        private static bool InsideNeedsWork(Map inside)
        {
            if (inside == null) return false;

            try
            {
                var lister = inside.listerHaulables;
                if (lister != null)
                {
                    foreach (Thing t in lister.ThingsPotentiallyNeedingHauling())
                    {
                        if (t == null) continue;
                        if (!t.Spawned) continue;
                        if (t.IsForbidden(Faction.OfPlayer)) continue;
                        if (!t.def.EverHaulable) continue;
                        return true;
                    }
                }
            }
            catch { }

            try
            {
                var list = inside.listerThings?.ThingsInGroup(ThingRequestGroup.HaulableEver);
                if (list != null && list.Count > 0) return true;
            }
            catch { }

            return false;
        }
    }

    /// <summary>
    /// Bill 맵에 폰이 0명이면, 반대편에서 폰을 불러온다.
    /// 핵심 수정:
    /// - "현재 맵(source)에서 BillHaul(배송) 생성이 가능한 재료가 보이면", 직접 이동(GoToBillsMap) 대신 배송이 먼저 돌아야 하므로 호출 금지.
    /// </summary>
    public class WorkGiver_CMW_GoToBillsMap : WorkGiver
    {
        private const int CooldownTicks = 600;
        private static readonly Dictionary<int, int> lastTryTick = new Dictionary<int, int>();

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            if (pawn == null || pawn.Map == null) return true;
            if (!CrossMapLink.IsReady) return true;

            Map inside = CrossMapLink.InsideMap;
            Map outside = CrossMapLink.OutsideMap;
            if (inside == null || outside == null) return true;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            int key = pawn.thingIDNumber;
            int last;
            if (lastTryTick.TryGetValue(key, out last) && now < last + CooldownTicks) return true;

            Map billsMap = pawn.Map == inside ? outside : (pawn.Map == outside ? inside : null);
            if (billsMap == null) return true;

            // Bill이 없으면 당연히 스킵
            if (!CMW_BillUtil.MapHasActiveBill(billsMap)) return true;

            // billsMap에 이미 작업자가 있으면 호출할 필요 없음
            if (CMW_BillUtil.MapHasUsableColonistPawn(billsMap)) return true;

            // ✅ 중요: 현재 맵에서 "bill 배송(BillHaul)"이 가능하면, 직접 이동을 먼저 하지 않는다.
            // (이게 inside에 bill 뜨자마자 inside로 들어갔다가 바로 나오는 문제를 끊는다)
            if (CMW_BillUtil.SourceMapHasBillIngredients(billsMap, pawn.Map))
                return true;

            return false;
        }

        public override Job NonScanJob(Pawn pawn)
        {
            if (pawn == null || pawn.Map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            // ✅ Guard: 크로스맵 운반 잡 진행 중에는 맵 이동 잡이 끼어들지 않게 한다.
            try
            {
                var cur = pawn.CurJob;
                if (cur != null && cur.def != null && cur.def.defName == "CMW_HaulAcrossMaps") return null;

                var drv = pawn.jobs?.curDriver;
                if (drv != null && drv.GetType().Name == "JobDriver_CMW_HaulAcrossMaps") return null;

                if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null) return null;
            }
            catch { }

            Map inside = CrossMapLink.InsideMap;
            Map outside = CrossMapLink.OutsideMap;
            if (inside == null || outside == null) return null;

            Map billsMap = pawn.Map == inside ? outside : (pawn.Map == outside ? inside : null);
            if (billsMap == null) return null;

            // ShouldSkip과 동일 조건
            if (!CMW_BillUtil.MapHasActiveBill(billsMap)) return null;
            if (CMW_BillUtil.MapHasUsableColonistPawn(billsMap)) return null;
            if (CMW_BillUtil.SourceMapHasBillIngredients(billsMap, pawn.Map)) return null;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            lastTryTick[pawn.thingIDNumber] = now;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
            if (!approach.IsValid || !approach.InBounds(pawn.Map)) return null;
            if (!approach.Standable(pawn.Map)) return null;
            if (!pawn.CanReach(approach, PathEndMode.OnCell, Danger.Some)) return null;

            IntVec3 arrival = CrossMapLink.GetAutoPortalCell(billsMap);
            if (!arrival.IsValid || !arrival.InBounds(billsMap)) return null;

            Job job = JobMaker.MakeJob(CMW_JobDefOf2.CMW_GoToLinkedMap, approach);
            job.targetC = new LocalTargetInfo(arrival);
            job.expiryInterval = 1200;
            job.checkOverrideOnExpire = true;

            CMW_DebugLog.MsgThrottled($"[CMW][GoToBillsMap][JobMade] pawn={CMW_DebugLog.PawnTag(pawn)} from={pawn.Map.uniqueID} toBills={billsMap.uniqueID}", 90);
            return job;
        }
    }

    /// <summary>
    /// ✅ A안 2: Bill 재료가 반대편에만 있으면, 폰을 "재료 맵"으로 보내 BillHaul(소스 스캔)을 생성하게 한다.
    /// </summary>
    public class WorkGiver_CMW_GoToMaterialMapForBills : WorkGiver
    {
        private const int CooldownTicks = 600;
        private static readonly Dictionary<int, int> lastTryTick = new Dictionary<int, int>();

        private const int NearBenchRadius = 8;
        private const int MaxScanBenches = 80;
        private const int MaxScanMaterials = 220;

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            if (pawn == null || pawn.Map == null) return true;
            if (!CrossMapLink.IsReady) return true;

            // ✅ Guard: CMW_HaulAcrossMaps 수행 중 / 들고 운반 중이면 절대 끼어들지 않음
            try
            {
                var cur = pawn.CurJob;
                if (cur != null && cur.def != null && cur.def.defName == "CMW_HaulAcrossMaps") return true;

                var drv = pawn.jobs?.curDriver;
                if (drv != null && drv.GetType().Name == "JobDriver_CMW_HaulAcrossMaps") return true;

                if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null) return true;
            }
            catch { }

            Map a = CrossMapLink.InsideMap;
            Map b = CrossMapLink.OutsideMap;
            if (a == null || b == null) return true;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            int key = pawn.thingIDNumber;
            int last;
            if (lastTryTick.TryGetValue(key, out last) && now < last + CooldownTicks) return true;

            Map other = pawn.Map == a ? b : (pawn.Map == b ? a : null);
            if (other == null) return true;

            return !NeedGoToMaterialMap(pawn.Map, other);
        }

        public override Job NonScanJob(Pawn pawn)
        {
            if (pawn == null || pawn.Map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            // ✅ Guard(중요): ShouldSkip을 어떤 이유로 통과해도, 잡 생성 직전에 다시 차단
            try
            {
                var cur = pawn.CurJob;
                if (cur != null && cur.def != null && cur.def.defName == "CMW_HaulAcrossMaps") return null;

                var drv = pawn.jobs?.curDriver;
                if (drv != null && drv.GetType().Name == "JobDriver_CMW_HaulAcrossMaps") return null;

                if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null) return null;
            }
            catch { }

            Map a = CrossMapLink.InsideMap;
            Map b = CrossMapLink.OutsideMap;
            if (a == null || b == null) return null;

            Map other = pawn.Map == a ? b : (pawn.Map == b ? a : null);
            if (other == null) return null;

            if (!NeedGoToMaterialMap(pawn.Map, other)) return null;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            lastTryTick[pawn.thingIDNumber] = now;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
            if (!approach.IsValid || !approach.InBounds(pawn.Map)) return null;
            if (!approach.Standable(pawn.Map)) return null;
            if (!pawn.CanReach(approach, PathEndMode.OnCell, Danger.Some)) return null;

            IntVec3 arrival = CrossMapLink.GetAutoPortalCell(other);
            if (!arrival.IsValid || !arrival.InBounds(other)) return null;

            Job job = JobMaker.MakeJob(CMW_JobDefOf2.CMW_GoToLinkedMap, approach);
            job.targetC = new LocalTargetInfo(arrival);
            job.expiryInterval = 1200;
            job.checkOverrideOnExpire = true;

            CMW_DebugLog.MsgThrottled($"[CMW][GoToMaterialMapForBills][JobMade] pawn={CMW_DebugLog.PawnTag(pawn)} from={pawn.Map.uniqueID} toMaterial={other.uniqueID}", 90);
            return job;
        }

        private static bool NeedGoToMaterialMap(Map billsMap, Map materialMap)
        {
            if (billsMap == null || materialMap == null) return false;

            List<Building> benches = GetActiveBillBenches(billsMap, MaxScanBenches);
            if (benches == null || benches.Count == 0) return false;

            List<Thing> mats = materialMap.listerThings?.ThingsInGroup(ThingRequestGroup.HaulableEver);
            if (mats == null || mats.Count == 0) return false;

            int scanned = 0;
            for (int i = 0; i < mats.Count && scanned < MaxScanMaterials; i++)
            {
                Thing t = mats[i];
                if (t == null || t.Destroyed) continue;
                if (!t.Spawned) continue;
                if (!t.def.EverHaulable) continue;
                if (!CMW_BillUtil.IsValidBillSourceThing(materialMap, t, fallbackRadius: 30)) continue;

                scanned++;
                ThingDef def = t.def;

                for (int b = 0; b < benches.Count; b++)
                {
                    Building bench = benches[b];
                    if (bench == null || bench.Destroyed) continue;

                    if (!BenchRequestsDefNow(bench, def)) continue;

                    if (!MapHasDefNear(billsMap, def, bench.Position, NearBenchRadius))
                        return true;
                }
            }

            return false;
        }

        private static List<Building> GetActiveBillBenches(Map map, int cap)
        {
            var res = new List<Building>();
            try
            {
                List<Thing> buildings = map.listerThings?.ThingsInGroup(ThingRequestGroup.BuildingArtificial);
                if (buildings == null) return res;

                for (int i = 0; i < buildings.Count && res.Count < cap; i++)
                {
                    Building b = buildings[i] as Building;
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

                        res.Add(b);
                        break;
                    }
                }
            }
            catch { }

            return res;
        }

        private static bool BenchRequestsDefNow(Building bench, ThingDef def)
        {
            try
            {
                IBillGiver giver = bench as IBillGiver;
                if (giver == null) return false;

                BillStack stack = giver.BillStack;
                if (stack == null) return false;

                List<Bill> bills = stack.Bills;
                if (bills == null) return false;

                for (int i = 0; i < bills.Count; i++)
                {
                    Bill bill = bills[i];
                    if (bill == null) continue;
                    if (bill.suspended) continue;
                    if (!bill.ShouldDoNow()) continue;

                    if (CMW_BillUtil.BillWantsDef(bill, def)) return true;
                }
            }
            catch { }

            return false;
        }

        private static bool IsOnPlayerSlotGroup(Map map, IntVec3 pos)
        {
            try { return map.haulDestinationManager?.SlotGroupAt(pos) != null; }
            catch { return false; }
        }

        private static bool MapHasDefNear(Map map, ThingDef def, IntVec3 center, int radius)
        {
            if (map == null || def == null) return false;

            try
            {
                List<Thing> list = map.listerThings?.ThingsOfDef(def);
                if (list == null || list.Count == 0) return false;

                int r2 = radius * radius;
                for (int i = 0; i < list.Count; i++)
                {
                    Thing t = list[i];
                    if (t == null || t.Destroyed || !t.Spawned) continue;
                    if ((t.Position - center).LengthHorizontalSquared <= r2) return true;
                }
            }
            catch { }

            return false;
        }
    }

    /// <summary>
    /// ✅ 범용 링크 이동 JobDriver
    /// - targetA: 현재 맵 포탈 접근 셀
    /// - targetC: 목적지 맵 포탈 셀(근처 판정 포함)
    /// </summary>
    public class JobDriver_CMW_GoToLinkedMap : JobDriver
    {
        private const int WaitTicks = 1;

        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOn(() => pawn == null || pawn.Map == null || !CrossMapLink.IsReady);

            IntVec3 approach = job.targetA.Cell;
            yield return Toils_Goto.GotoCell(approach, PathEndMode.OnCell);

            Toil wait = Toils_General.Wait(WaitTicks);
            wait.WithProgressBarToilDelay(TargetIndex.A);
            yield return wait;

            Toil tp = new Toil();
            tp.initAction = () =>
            {
                Map inside = CrossMapLink.InsideMap;
                Map outside = CrossMapLink.OutsideMap;
                if (inside == null || outside == null)
                {
                    CMW_DebugLog.StageFail(pawn, "GoLinked", "MapNull");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                Map dest = null;

                try
                {
                    IntVec3 c = job.targetC.Cell;
                    IntVec3 inPortal = CrossMapLink.GetAutoPortalCell(inside);
                    IntVec3 outPortal = CrossMapLink.GetAutoPortalCell(outside);

                    if (c.IsValid)
                    {
                        if (inPortal.IsValid && (c == inPortal || (c - inPortal).LengthHorizontalSquared <= 4)) dest = inside;
                        else if (outPortal.IsValid && (c == outPortal || (c - outPortal).LengthHorizontalSquared <= 4)) dest = outside;
                    }
                }
                catch { dest = null; }

                if (dest == null) dest = inside;

                IntVec3 arrival = CrossMapLink.GetAutoPortalCell(dest);
                if (!arrival.IsValid || !arrival.InBounds(dest))
                {
                    CMW_DebugLog.StageFail(pawn, "GoLinked", "ArrivalInvalid", $"arrival={arrival} dest={dest.uniqueID}");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                IntVec3 finalCell = arrival;
                if (!finalCell.Standable(dest))
                    finalCell = CellFinder.StandableCellNear(arrival, dest, 6f);

                if (!finalCell.IsValid || !finalCell.InBounds(dest) || !finalCell.Standable(dest))
                {
                    CMW_DebugLog.StageFail(pawn, "GoLinked", "FinalCellBad", $"arrival={arrival} final={finalCell} dest={dest.uniqueID}");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                CMW_DebugLog.Stage(pawn, "GoLinkedTeleportOK", $"dest={dest.uniqueID} arrival={arrival} final={finalCell}", 45);

                if (pawn.Spawned) pawn.DeSpawn();
                GenSpawn.Spawn(pawn, finalCell, dest, WipeMode.Vanish);

                EndJobWith(JobCondition.Succeeded);
            };
            tp.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return tp;
        }
    }
}