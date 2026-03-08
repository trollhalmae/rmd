// CM_CrosslevelHaul.cs
// CrossMapWorkMVP - JobDriver for cross-map hauling job (CMW_HaulAcrossMaps) (queue + PUAH-like)
// Refactored: heavy helpers moved to CMW_CrossLevelHaulUtil + CMW_ToilHelpers.
// C# 7.3 compatible.

using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    public class JobDriver_CMW_HaulAcrossMaps : JobDriver
    {
        private const int UseDelayTicks = 60;

        private int destMapId = -1;
        private int collectIndex = 0;
        private int unloadIndex = 0;
        private List<Thing> unloadList;
        private bool collectedAny = false;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref destMapId, "cmw_destMapId", -1);
            Scribe_Values.Look(ref collectIndex, "cmw_collectIndex", 0);
            Scribe_Values.Look(ref unloadIndex, "cmw_unloadIndex", 0);
            Scribe_Values.Look(ref collectedAny, "cmw_collectedAny", false);
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOn(() => pawn == null || pawn.Dead || pawn.Downed || pawn.Map == null);

            // init
            yield return CMW_ToilHelpers.Instant(() =>
            {
                collectIndex = 0;
                unloadIndex = 0;
                unloadList = null;
                collectedAny = false;

                try
                {
                    string defName = job?.def?.defName ?? "null";
                    string aTag = (job != null && job.targetA.IsValid && job.targetA.HasThing)
                        ? CMW_DebugLog.ThingTag(job.targetA.Thing)
                        : "none";
                    string bTag = (job != null && job.targetB.IsValid) ? job.targetB.ToString() : "none";
                    int qA = job?.targetQueueA?.Count ?? 0;
                    int qB = job?.targetQueueB?.Count ?? 0;
                    int mapId = pawn?.Map?.uniqueID ?? -1;

                    CMW_DebugLog.Stage(pawn, "JobStart",
                        $"def={defName} A={aTag} B={bTag} queueA={qA} queueB={qB} map={mapId}",
                        30);
                }
                catch { }
            });

            // ---------------- collect loop (PUAH-like queue) ----------------
            Toil collectLoopStart = new Toil { defaultCompleteMode = ToilCompleteMode.Instant };
            Toil gotoPortal = new Toil { defaultCompleteMode = ToilCompleteMode.Instant };

            yield return collectLoopStart;

            yield return CMW_ToilHelpers.JumpIf(this, gotoPortal, () =>
                job.targetQueueA == null || collectIndex >= job.targetQueueA.Count);

            // skip invalid targets
            yield return CMW_ToilHelpers.Instant(() =>
            {
                while (job.targetQueueA != null && collectIndex < job.targetQueueA.Count)
                {
                    Thing t = job.targetQueueA[collectIndex].Thing;
                    if (t != null && !t.Destroyed && t.Spawned) break;
                    collectIndex++;
                }
            });

            yield return CMW_ToilHelpers.JumpIf(this, gotoPortal, () =>
                job.targetQueueA == null || collectIndex >= job.targetQueueA.Count);

            // set current targetA
            yield return CMW_ToilHelpers.Instant(() =>
            {
                Thing t = job.targetQueueA[collectIndex].Thing;
                job.targetA = t;
            });

            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.ClosestTouch);

            // pickup -> try move to inventory (if fail, keep carried and stop collecting)
            yield return CMW_ToilHelpers.Instant(() =>
            {
                Thing t = job.targetA.Thing;
                if (t == null || t.Destroyed || !t.Spawned)
                {
                    collectIndex++;
                    JumpToToil(collectLoopStart);
                    return;
                }

                if (!pawn.CanReserve(t))
                {
                    try { CMW_DebugLog.StageFail(pawn, "Collect", "CantReserve", CMW_DebugLog.ThingTag(t), 60); } catch { }
                    collectIndex++;
                    JumpToToil(collectLoopStart);
                    return;
                }

                int count = 1;
                try
                {
                    if (job.countQueue != null && collectIndex < job.countQueue.Count)
                        count = job.countQueue[collectIndex];
                    if (count < 1) count = 1;
                    if (count > t.stackCount) count = t.stackCount;
                }
                catch { count = 1; }

                // SplitOff to carry requested count when possible
                Thing toCarry = t;
                try
                {
                    if (t.stackCount > count)
                    {
                        toCarry = t.SplitOff(count);
                    }
                }
                catch { toCarry = t; }

                if (toCarry == null || toCarry.Destroyed)
                {
                    collectIndex++;
                    JumpToToil(collectLoopStart);
                    return;
                }

                // ✅ VIF/PD 컨테이너 꼬임 방지
                try { CMW_CrossLevelHaulUtil.TryReleaseFromAnyOwner(toCarry); } catch { }

                if (!CMW_CrossLevelHaulUtil.TryStartCarryCompat(pawn, toCarry, toCarry.stackCount))
                {
                    try { CMW_DebugLog.StageFail(pawn, "Collect", "TryStartCarryFail", CMW_DebugLog.ThingTag(toCarry)); } catch { }
                    collectIndex++;
                    JumpToToil(collectLoopStart);
                    return;
                }

                Thing carried = null;
                try { carried = pawn.carryTracker != null ? pawn.carryTracker.CarriedThing : null; }
                catch { carried = null; }

                if (carried == null)
                {
                    try { CMW_DebugLog.StageFail(pawn, "Collect", "CarriedNull"); } catch { }
                    collectIndex++;
                    JumpToToil(collectLoopStart);
                    return;
                }

                collectedAny = true;

                if (CMW_CrossLevelHaulUtil.TryMoveToInventory(pawn, carried))
                {
                    try { PUAH_RegisterCompat.TryRegisterHauledItem(pawn, carried); } catch { }
                    collectIndex++;
                    JumpToToil(collectLoopStart);
                    return;
                }

                // ✅ MoveInvFail: 손에 든 채로라도 텔포/드롭되게 해야 함.
                try { CMW_DebugLog.StageFail(pawn, "Collect", "MoveInvFail", CMW_DebugLog.ThingTag(carried)); } catch { }

                // Carrying something blocks further pickup; end collecting and head to portal.
                try
                {
                    if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null)
                        collectIndex = job.targetQueueA != null ? job.targetQueueA.Count : collectIndex + 1;
                }
                catch { }

                collectIndex++;
                JumpToToil(collectLoopStart);
            });

            yield return gotoPortal;

            // if nothing collected, finish (no teleport)
            yield return CMW_ToilHelpers.Instant(() =>
            {
                if (!collectedAny)
                    EndJobWith(JobCondition.Succeeded);
            });

            // go to portal cell on current map (targetB)
            yield return CMW_ToilHelpers.Instant(() =>
            {
                try
                {
                    CMW_DebugLog.Stage(pawn, "GotoPortal",
                        $"def={job?.def?.defName} B={job?.targetB} map={pawn?.Map?.uniqueID}",
                        30);
                }
                catch { }
            });

            yield return Toils_Goto.GotoCell(TargetIndex.B, PathEndMode.OnCell);
            yield return Toils_General.Wait(UseDelayTicks);

            // ✅ 텔포 직전: 실제로 들고 있거나 인벤에 있는게 0이면 텔포 금지(출구 드롭/들락날락 방지)
            yield return CMW_ToilHelpers.Instant(() =>
            {
                try
                {
                    bool hasCarried = pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null;
                    bool hasInv = pawn.inventory != null && pawn.inventory.innerContainer != null && pawn.inventory.innerContainer.Count > 0;

                    if (!hasCarried && !hasInv)
                    {
                        CMW_DebugLog.StageFail(pawn, "Teleport", "Blocked_NoItems", $"def={job?.def?.defName}", 60);
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }
                }
                catch
                {
                    EndJobWith(JobCondition.Incompletable);
                }
            });

            // ---------------- teleport once ----------------
            yield return CMW_ToilHelpers.Instant(() =>
            {
                Map destMap = GetOrComputeDestMap();
                if (destMap == null)
                {
                    try { CMW_DebugLog.StageFail(pawn, "Teleport", "DestMapNull"); } catch { }
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                IntVec3 arrival = CrossMapLink.GetAutoPortalCell(destMap);
                if (!arrival.IsValid || !arrival.InBounds(destMap))
                {
                    try { CMW_DebugLog.StageFail(pawn, "Teleport", "ArrivalInvalid", $"arrival={arrival} dest={destMap.uniqueID}"); } catch { }
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                IntVec3 finalCell = arrival;

                if (!finalCell.Standable(destMap))
                {
                    IntVec3 found;
                    bool ok = false;
                    try
                    {
                        ok = CellFinder.TryFindRandomCellNear(arrival, destMap, 4,
                            (IntVec3 c) => c.InBounds(destMap) && c.Standable(destMap), out found);
                    }
                    catch { ok = false; found = IntVec3.Invalid; }

                    if (ok && found.IsValid) finalCell = found;
                }

                if (!finalCell.Standable(destMap))
                {
                    try { CMW_DebugLog.StageFail(pawn, "Teleport", "FinalCellNotStandable", $"arrival={arrival} final={finalCell} dest={destMap.uniqueID}"); } catch { }
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                CMW_DebugLog.Stage(pawn, "TeleportOK", $"dest={destMap.uniqueID} arrival={arrival} final={finalCell}", 30);

                // ✅ 텔포 직후 쿨다운 기록 (역텔포 루프 방지)
                CMW_TeleportCooldown.MarkTeleportNow(pawn);

                CMW_CrossLevelHaulUtil.TeleportPawn(pawn, destMap, finalCell);
            });

            // BillHaul: go to bench after teleport BEFORE unloading, so drop happens near bench instead of portal.
            yield return new Toil
            {
                initAction = () =>
                {
                    Building b = null;
                    try
                    {
                        // ✅ bench는 targetQueueB[0]로 전달됨 (targetB는 portal cell)
                        if (job?.targetQueueB != null && job.targetQueueB.Count > 0)
                            b = job.targetQueueB[0].Thing as Building;
                    }
                    catch { b = null; }

                    if (b == null || b.Destroyed || b.Map != pawn.Map)
                    {
                        // Not a bill haul (or bench invalid) -> skip
                        ReadyForNextToil();
                        return;
                    }

                    pawn.pather.StartPath(b, PathEndMode.Touch);
                },
                defaultCompleteMode = ToilCompleteMode.PatherArrival
            };

            // ---------------- unload (single loop) ----------------
            // Build unload list from inventory + carriedThing
            yield return CMW_ToilHelpers.Instant(() =>
            {
                unloadIndex = 0;
                unloadList = new List<Thing>();

                try
                {
                    if (pawn.inventory != null && pawn.inventory.innerContainer != null)
                    {
                        for (int i = 0; i < pawn.inventory.innerContainer.Count; i++)
                        {
                            Thing it = pawn.inventory.innerContainer[i];
                            if (it != null && !it.Destroyed)
                                unloadList.Add(it);
                        }
                    }

                    if (pawn.carryTracker != null)
                    {
                        Thing carried = pawn.carryTracker.CarriedThing;
                        if (carried != null && !carried.Destroyed && !unloadList.Contains(carried))
                            unloadList.Add(carried);
                    }
                }
                catch { }

                try
                {
                    CMW_DebugLog.Stage(pawn, "UnloadList",
                        $"count={(unloadList != null ? unloadList.Count : -1)} inv={(pawn.inventory?.innerContainer?.Count ?? -1)} carried={(pawn.carryTracker?.CarriedThing != null)}",
                        30);
                }
                catch { }
            });

            Toil unloadLoopStart = new Toil { defaultCompleteMode = ToilCompleteMode.Instant };
            Toil unloadDone = new Toil { defaultCompleteMode = ToilCompleteMode.Instant };

            yield return unloadLoopStart;

            yield return CMW_ToilHelpers.JumpIf(this, unloadDone, () =>
                unloadList == null || unloadIndex >= unloadList.Count);

            // prune destroyed
            yield return CMW_ToilHelpers.Instant(() =>
            {
                while (unloadList != null && unloadIndex < unloadList.Count)
                {
                    Thing it = unloadList[unloadIndex];
                    if (it != null && !it.Destroyed) break;
                    unloadIndex++;
                }
            });

            yield return CMW_ToilHelpers.JumpIf(this, unloadDone, () =>
                unloadList == null || unloadIndex >= unloadList.Count);

            // place one
            yield return CMW_ToilHelpers.Instant(() =>
            {
                Thing it = unloadList[unloadIndex];
                if (it == null || it.Destroyed)
                {
                    unloadIndex++;
                    JumpToToil(unloadLoopStart);
                    return;
                }

                bool isCarried = false;
                try { isCarried = pawn.carryTracker != null && pawn.carryTracker.CarriedThing == it; }
                catch { isCarried = false; }

                // Bill meta: targetQueueB[0] = bench
                Building billBench = null;
                bool isBillHaul = false;
                try
                {
                    if (job != null && job.targetQueueB != null && job.targetQueueB.Count > 0)
                        billBench = job.targetQueueB[0].Thing as Building;
                    isBillHaul = billBench != null && billBench.Map == pawn.Map && !billBench.Destroyed;
                }
                catch { billBench = null; isBillHaul = false; }

                IntVec3 storeCell = IntVec3.Invalid;
                bool found = false;

                // BillHaul은 "저장"이 목적이 아니라 "벤치 공급"이 목적이므로,
                // 저장소가 있어도 벤치 근처 드롭을 우선한다(우선순위 재배치 루프 방지).
                if (!isBillHaul)
                {
                    try
                    {
                        found = StoreUtility.TryFindBestBetterStoreCellFor(
                            it, pawn, pawn.Map, StoragePriority.Unstored, pawn.Faction, out storeCell);
                    }
                    catch { found = false; storeCell = IntVec3.Invalid; }
                }
                else
                {
                    found = false;
                    storeCell = IntVec3.Invalid;
                }

                // --- DEBUG: why/where we drop ---
                try
                {
                    string qb0 = "none";
                    try
                    {
                        if (job?.targetQueueB != null && job.targetQueueB.Count > 0)
                            qb0 = job.targetQueueB[0].Thing != null
                                ? job.targetQueueB[0].Thing.GetType().Name
                                : job.targetQueueB[0].ToString();
                    }
                    catch { }

                    CMW_DebugLog.Stage(pawn, "DropPlan",
                        $"def={job?.def?.defName} item={CMW_DebugLog.ThingTag(it)} isBill={isBillHaul} qb0={qb0} " +
                        $"foundStore={found} storeCell={storeCell} bench={(billBench != null ? billBench.Position.ToString() : "null")} " +
                        $"pos={pawn.Position} map={pawn.Map?.uniqueID}",
                        30);
                }
                catch { }

                IntVec3 dropCell;
                ThingPlaceMode mode;

                if (found && storeCell.IsValid && storeCell.InBounds(pawn.Map) && storeCell.Standable(pawn.Map))
                {
                    dropCell = storeCell;
                    mode = ThingPlaceMode.Direct;
                }
                else
                {
                    dropCell = isBillHaul && billBench != null
                        ? CMW_CrossLevelHaulUtil.FindBillDropCellNearBench(billBench, pawn)
                        : pawn.Position;

                    if (!dropCell.IsValid) dropCell = pawn.Position;
                    mode = ThingPlaceMode.Near;
                }

                // ✅ Guard는 BillHaul로 배송된 재료가 벤치 공급용으로 남아있도록 보호한다.
                bool shouldGuard = false;
                try { shouldGuard = isBillHaul && billBench != null; }
                catch { shouldGuard = false; }

                if (isCarried)
                {
                    Thing dropped;
                    if (!CMW_CrossLevelHaulUtil.TryDropCarriedThingCompat(pawn, dropCell, mode, out dropped))
                    {
                        // fallback
                        try { CMW_CrossLevelHaulUtil.TryDropCarriedThingCompat(pawn, pawn.Position, ThingPlaceMode.Near, out dropped); } catch { }
                    }

                    if (shouldGuard)
                    {
                        try
                        {
                            Thing reg = dropped ?? it;
                            if (reg != null && !reg.Destroyed && reg.Spawned && reg.Map == pawn.Map)
                                CMW_BillDeliveryGuard.Register(reg, pawn.Map, billBench.Position, ttlTicks: 3000, radius: 10);
                        }
                        catch { }
                    }
                }
                else
                {
                    // ✅ 안정적인 인벤→맵 드롭: ThingOwner.TryDrop 사용
                    Thing droppedInv = null;
                    bool droppedOk = false;

                    try
                    {
                        if (pawn.inventory != null && pawn.inventory.innerContainer != null)
                        {
                            droppedOk = pawn.inventory.innerContainer.TryDrop(it, dropCell, pawn.Map, mode, out droppedInv);
                            if (!droppedOk)
                                droppedOk = pawn.inventory.innerContainer.TryDrop(it, pawn.Position, pawn.Map, ThingPlaceMode.Near, out droppedInv);
                        }
                    }
                    catch { droppedOk = false; droppedInv = null; }

                    if (shouldGuard)
                    {
                        try
                        {
                            Thing reg = droppedInv ?? it;
                            if (reg != null && !reg.Destroyed && reg.Spawned && reg.Map == pawn.Map)
                                CMW_BillDeliveryGuard.Register(reg, pawn.Map, billBench.Position, ttlTicks: 3000, radius: 10);
                        }
                        catch { }
                    }
                }

                unloadIndex++;
                JumpToToil(unloadLoopStart);
            });

            yield return unloadDone;

            // ✅ 배송 끝났고, 현재 맵에 bench가 있으면 바로 제작 시도(벤치로 이동)
            yield return CMW_ToilHelpers.Instant(() =>
            {
                try
                {
                    Building bench = null;
                    if (job != null && job.targetQueueB != null && job.targetQueueB.Count > 0)
                        bench = job.targetQueueB[0].Thing as Building;

                    if (bench != null && !bench.Destroyed && bench.Map == pawn.Map)
                    {
                        IBillGiver giver = bench as IBillGiver;
                        bool hasActive = false;

                        try
                        {
                            List<Bill> bills = giver?.BillStack?.Bills;
                            if (bills != null)
                            {
                                for (int i = 0; i < bills.Count; i++)
                                {
                                    Bill b = bills[i];
                                    if (b != null && !b.suspended && b.ShouldDoNow())
                                    {
                                        hasActive = true;
                                        break;
                                    }
                                }
                            }
                        }
                        catch { }

                        if (hasActive && pawn.CanReach(bench, PathEndMode.InteractionCell, Danger.Some))
                        {
                            Job doBill = null;
                            try { doBill = JobMaker.MakeJob(JobDefOf.DoBill, bench); }
                            catch { doBill = null; }

                            if (doBill != null)
                                pawn.jobs?.jobQueue?.EnqueueFirst(doBill);
                        }
                    }
                }
                catch { }

                EndJobWith(JobCondition.Succeeded);
            });

            yield return CMW_ToilHelpers.Instant(() => EndJobWith(JobCondition.Succeeded));
        }

        // ---- destination map lock ----
        private Map GetOrComputeDestMap()
        {
            Map existing = CMW_CrossLevelHaulUtil.ResolveMapById(destMapId);
            if (existing != null) return existing;

            // ✅ BillHaul: if bench meta exists, force destination map to bench.Map
            try
            {
                if (job != null && job.targetQueueB != null && job.targetQueueB.Count > 0)
                {
                    Building b = job.targetQueueB[0].Thing as Building;
                    if (b != null && b.Map != null)
                    {
                        destMapId = b.Map.uniqueID;
                        return b.Map;
                    }
                }
            }
            catch { }

            // ✅ Prefer job.targetC based resolve
            Map fromC = CMW_CrossLevelHaulUtil.ResolveDestMapFromJobTargetC(job);
            if (fromC != null)
            {
                destMapId = fromC.uniqueID;
                return fromC;
            }

            Map computed = CMW_CrossLevelHaulUtil.ChooseHubMapForAnyHauled(pawn);
            if (computed == null)
                computed = CMW_CrossLevelHaulUtil.ComputeDestMapFromJobTargetsFallback(pawn, job);

            destMapId = computed != null ? computed.uniqueID : -1;
            return computed;
        }
    }
}
