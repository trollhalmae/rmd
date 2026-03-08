using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    /// <summary>
    /// 공용 유틸: 최근 텔포한 폰을 잠깐 동안 다른 맵이동 WorkGiver가 건드리지 못하게 막는다.
    /// </summary>
    public static class CMW_TeleportCooldown
    {
        private static readonly Dictionary<int, int> lastTeleportTick = new Dictionary<int, int>();

        // 60 ticks = 1초
        public const int CooldownAfterTeleportTicks = 120;

        public static void MarkTeleportNow(Pawn pawn)
        {
            if (pawn == null) return;

            try
            {
                int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
                lastTeleportTick[pawn.thingIDNumber] = now;
            }
            catch { }
        }

        public static bool IsInCooldown(Pawn pawn, int extraTicks = 0)
        {
            if (pawn == null) return false;

            try
            {
                int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
                int last;
                if (!lastTeleportTick.TryGetValue(pawn.thingIDNumber, out last))
                    return false;

                return now < last + CooldownAfterTeleportTicks + extraTicks;
            }
            catch
            {
                return false;
            }
        }
    }

    internal static class CMW_MapMoveGuard
    {
        public static bool ShouldBlockForCrossMapHaul(Pawn pawn)
        {
            if (pawn == null) return true;

            try
            {
                // 최근 텔포 직후에는 새 cross-map 계열 잡이 끼어들지 못하게 잠깐 막음
                if (CMW_TeleportCooldown.IsInCooldown(pawn, 120))
                    return true;

                Job cur = pawn.CurJob;
                if (cur != null && cur.def != null)
                {
                    string defName = cur.def.defName;

                    if (defName == "CMW_HaulAcrossMaps")
                        return true;

                    if (defName == "CMW_DoBillAcrossMaps")
                        return true;

                    if (defName == "CMW_GoToLinkedMap")
                        return true;
                }

                JobDriver drv = pawn.jobs != null ? pawn.jobs.curDriver : null;
                if (drv != null)
                {
                    string n = drv.GetType().Name;

                    if (n == "JobDriver_CMW_HaulAcrossMaps")
                        return true;

                    if (n == "JobDriver_CMW_DoBillAcrossMaps")
                        return true;

                    if (n == "JobDriver_CMW_GoToLinkedMap")
                        return true;
                }

                // 손에 든 게 있으면 일단 다른 맵 이동/개입 금지
                if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null)
                    return true;
            }
            catch { }

            return false;
        }

        public static bool CanUsePortalNow(Pawn pawn, IntVec3 approach)
        {
            if (pawn == null || pawn.Map == null) return false;
            if (!approach.IsValid || !approach.InBounds(pawn.Map)) return false;
            if (!approach.Standable(pawn.Map)) return false;
            if (!pawn.CanReach(approach, PathEndMode.OnCell, Danger.Some)) return false;
            return true;
        }
    }

    /// <summary>
    /// Outside에 있는 폰이 Inside에 "정리/운반(재배치 포함)" 할 일이 있으면 먼저 Inside로 입장시키는 WorkGiver.
    /// </summary>
    public class WorkGiver_CMW_GoInsideForWork : WorkGiver
    {
        private const int CooldownTicks = 600;
        private static readonly Dictionary<int, int> lastTryTick = new Dictionary<int, int>();

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            return true;
        }

        public override Job NonScanJob(Pawn pawn)
        {
            return null;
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
                List<Thing> list = inside.listerThings != null
                    ? inside.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                    : null;

                if (list != null && list.Count > 0) return true;
            }
            catch { }

            return false;
        }
    }

    /// <summary>
    /// Bill이 있는 맵에 식민지 폰이 전혀 없고, 현재 맵에서 배송(BillHaul)도 불가능하면
    /// 반대편에서 폰을 불러온다.
    /// </summary>
    public class WorkGiver_CMW_GoToBillsMap : WorkGiver
    {
        private const int CooldownTicks = 600;
        private static readonly Dictionary<int, int> lastTryTick = new Dictionary<int, int>();

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            return true;
        }


        public override Job NonScanJob(Pawn pawn)
        {
            return null;
        }
    }

    /// <summary>
    /// Bill 재료가 반대 맵에만 있고, Bill 맵 근처에는 필요한 재료가 없으면
    /// 폰을 재료 맵으로 보내서 BillHaul 생성이 가능하게 한다.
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
            return true;
        }

        public override Job NonScanJob(Pawn pawn)
        {
            return null;
        }

        private static bool NeedGoToMaterialMap(Map billsMap, Map materialMap)
        {
            if (billsMap == null || materialMap == null) return false;

            List<Building> benches = GetActiveBillBenches(billsMap, MaxScanBenches);
            if (benches == null || benches.Count == 0) return false;

            List<Thing> mats = materialMap.listerThings != null
                ? materialMap.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                : null;

            if (mats == null || mats.Count == 0) return false;

            int scanned = 0;
            for (int i = 0; i < mats.Count && scanned < MaxScanMaterials; i++)
            {
                Thing t = mats[i];
                if (t == null || t.Destroyed) continue;
                if (!t.Spawned) continue;
                if (!t.def.EverHaulable) continue;
                if (!CMW_BillUtil.IsValidBillSourceThing(materialMap, t, 30)) continue;

                scanned++;
                ThingDef def = t.def;
                if (def == null) continue;

                for (int b = 0; b < benches.Count; b++)
                {
                    Building bench = benches[b];
                    if (bench == null || bench.Destroyed) continue;

                    if (!BenchRequestsDefNow(bench, def)) continue;

                    // 이미 bill 맵 벤치 주변에 재료가 있으면 이동할 필요 없음
                    if (!MapHasDefNear(billsMap, def, bench.Position, NearBenchRadius))
                        return true;
                }
            }

            return false;
        }

        private static List<Building> GetActiveBillBenches(Map map, int cap)
        {
            List<Building> res = new List<Building>();
            if (map == null) return res;

            try
            {
                List<Thing> buildings = map.listerThings != null
                    ? map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial)
                    : null;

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
            if (bench == null || def == null) return false;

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

                    if (CMW_BillUtil.BillWantsDef(bill, def))
                        return true;
                }
            }
            catch { }

            return false;
        }

        private static bool MapHasDefNear(Map map, ThingDef def, IntVec3 center, int radius)
        {
            if (map == null || def == null) return false;

            try
            {
                List<Thing> list = map.listerThings != null ? map.listerThings.ThingsOfDef(def) : null;
                if (list == null || list.Count == 0) return false;

                int r2 = radius * radius;
                for (int i = 0; i < list.Count; i++)
                {
                    Thing t = list[i];
                    if (t == null || t.Destroyed || !t.Spawned) continue;

                    if ((t.Position - center).LengthHorizontalSquared <= r2)
                        return true;
                }
            }
            catch { }

            return false;
        }
    }

    /// <summary>
    /// 범용 링크 이동 JobDriver
    /// - targetA: 현재 맵 포탈 접근 셀
    /// - targetC: 목적지 맵 포탈 셀(근처 판정 포함)
    /// </summary>
    public class JobDriver_CMW_GoToLinkedMap : JobDriver
    {
        private const int WaitTicks = 1;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return true;
        }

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
                        if (inPortal.IsValid && (c == inPortal || (c - inPortal).LengthHorizontalSquared <= 4))
                            dest = inside;
                        else if (outPortal.IsValid && (c == outPortal || (c - outPortal).LengthHorizontalSquared <= 4))
                            dest = outside;
                    }
                }
                catch
                {
                    dest = null;
                }

                if (dest == null) dest = inside;

                IntVec3 arrival = CrossMapLink.GetAutoPortalCell(dest);
                if (!arrival.IsValid || !arrival.InBounds(dest))
                {
                    CMW_DebugLog.StageFail(pawn, "GoLinked", "ArrivalInvalid", "arrival=" + arrival + " dest=" + dest.uniqueID);
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                IntVec3 finalCell = arrival;
                if (!finalCell.Standable(dest))
                    finalCell = CellFinder.StandableCellNear(arrival, dest, 6f);

                if (!finalCell.IsValid || !finalCell.InBounds(dest) || !finalCell.Standable(dest))
                {
                    CMW_DebugLog.StageFail(pawn, "GoLinked", "FinalCellBad", "arrival=" + arrival + " final=" + finalCell + " dest=" + dest.uniqueID);
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                CMW_DebugLog.Stage(pawn, "GoLinkedTeleportOK", "dest=" + dest.uniqueID + " arrival=" + arrival + " final=" + finalCell, 45);

                try { CMW_TeleportCooldown.MarkTeleportNow(pawn); } catch { }

                if (pawn.Spawned) pawn.DeSpawn();
                GenSpawn.Spawn(pawn, finalCell, dest, WipeMode.Vanish);

                EndJobWith(JobCondition.Succeeded);
            };
            tp.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return tp;
        }
    }
}