using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    public class WorkGiver_CMW_CrossMapHaulToStorage_V3 : WorkGiver_Scanner
    {
        private const float QueueRadius = 20f;
        private const int QueueMaxCellsScanned = 180;
        private const int QueueMaxThings = 12;

        public override ThingRequest PotentialWorkThingRequest
        {
            get { return ThingRequest.ForGroup(ThingRequestGroup.HaulableEver); }
        }

        public override bool Prioritized
        {
            get { return true; }
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            Map map = pawn.Map;
            if (map == null) yield break;

            List<Thing> things = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver);
            if (things == null) yield break;

            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t != null) yield return t;
            }
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (pawn == null || t == null) return false;

            // helper: 한 줄 찍고 false
            bool Reject(string reason, string extra = null, int interval = 120)
            {
                // 스팸 방지: 돌 청크/시체는 로그를 남기지 않고 조용히 false
                bool silent = false;
                try
                {
                    if (t is Corpse) silent = true;
                    else if (t.def != null)
                    {
                        // 청크/바위덩이류: defName이 Chunk로 시작하거나 thingCategories에 Chunks가 포함되면 silent
                        if (!string.IsNullOrEmpty(t.def.defName) && t.def.defName.StartsWith("Chunk", StringComparison.OrdinalIgnoreCase))
                            silent = true;
                        else if (t.def.thingCategories != null)
                        {
                            for (int i = 0; i < t.def.thingCategories.Count; i++)
                            {
                                var cat = t.def.thingCategories[i];
                                if (cat != null && !string.IsNullOrEmpty(cat.defName) &&
                                    cat.defName.IndexOf("Chunks", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    silent = true;
                                    break;
                                }
                            }
                        }
                    }
                }
                catch { }

                if (!silent)
                    CMW_DebugLog.HasJobReject(pawn, t, reason, extra, interval);

                return false;
            }

            if (!CrossMapLink.IsReady) return Reject("NotReady");
            if (CMW_JobDefOf2.CMW_HaulAcrossMaps == null) return Reject("JobDefNull");

            if (pawn.Map == null) return Reject("PawnMapNull");
            if (t.Map != pawn.Map) return Reject("ThingNotOnPawnMap", $"tMap={(t.Map != null ? t.Map.uniqueID.ToString() : "null")}");

            if (!t.def.EverHaulable) return Reject("NotHaulable");
            if (t.IsForbidden(pawn)) return Reject("Forbidden");

            // ✅ 컨테이너 판정 수정
            // VIF/PD/DeepStorage 환경에서 Spawned인데 holdingOwner!=null 인 경우가 많다.
            // holdingOwner로 컷하면 '바닥 아이템 전부'가 컨테이너로 오판되어 큐가 1개로 고정된다.
            // -> Spawned=false (진짜 컨테이너/인벤/캐리)만 스킵.
            if (!t.Spawned)
                return Reject("NotSpawned", $"parentHolder={(t.ParentHolder != null ? t.ParentHolder.GetType().Name : "null")}");

            try
            {
                if (CMW_BillDeliveryGuard.ShouldIgnoreHaulToStorage(t))
                    return false; // silent
            }
            catch { }

            // (선택) 폰 인벤/캐리 안에 들어있는 것은 제외
            try
            {
                var ph = t.ParentHolder;
                if (ph is Pawn || ph is Pawn_InventoryTracker || ph is Pawn_CarryTracker)
                    return Reject("InPawnContainer", $"holder={ph.GetType().Name}");
            }
            catch (Exception e)
            {
                return Reject("InContainerCheckException", e.GetType().Name);
            }

            if (!pawn.CanReserve(t, 1, -1, null, forced)) return Reject("CantReserve");
            if (!pawn.CanReach(t, PathEndMode.ClosestTouch, Danger.Some)) return Reject("CantReach");

            Map hubMap;
            if (!TryChooseHub(t, out hubMap))
            {
                Map inside = CrossMapLink.InsideMap;
                Map outside = CrossMapLink.OutsideMap;
                StoragePriority outPrio = outside != null ? GetBestPriorityForThingOnMap(t, outside) : StoragePriority.Unstored;
                StoragePriority inPrio = inside != null ? GetBestPriorityForThingOnMap(t, inside) : StoragePriority.Unstored;

                // 스팸 방지: 양쪽 다 Unstored면(=어느 쪽에도 저장할 곳이 없음) 조용히 스킵
                if (outPrio == StoragePriority.Unstored && inPrio == StoragePriority.Unstored)
                    return false;

                return Reject("TryChooseHubFail",
                    $"outPrio={outPrio} inPrio={inPrio} inside={(inside != null ? inside.uniqueID.ToString() : "null")} outside={(outside != null ? outside.uniqueID.ToString() : "null")}",
                    60);
            }

            if (hubMap == null) return Reject("HubNull");
            if (hubMap == pawn.Map)
            {
                // 디버그: 왜 같은 맵이 허브로 선택됐는지(out/in 우선순위 + 현재 위치 우선순위) 같이 찍기
                Map inside2 = CrossMapLink.InsideMap;
                Map outside2 = CrossMapLink.OutsideMap;
                StoragePriority outP = outside2 != null ? GetBestPriorityForThingOnMap(t, outside2) : StoragePriority.Unstored;
                StoragePriority inP = inside2 != null ? GetBestPriorityForThingOnMap(t, inside2) : StoragePriority.Unstored;
                StoragePriority curP = GetCurrentStoragePriority(t, pawn.Map);
                return Reject("HubSameMap", $"hub={hubMap.uniqueID} outPrio={outP} inPrio={inP} curPrio={curP}", 60);
            }

            // Portal cells must exist on both maps.
            IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
            IntVec3 arrival = CrossMapLink.GetAutoPortalCell(hubMap);
            if (!approach.IsValid) return Reject("ApproachInvalid", $"approach={approach}");
            if (!arrival.IsValid) return Reject("ArrivalInvalid", $"arrival={arrival} hub={hubMap.uniqueID}");
            if (!approach.InBounds(pawn.Map)) return Reject("ApproachOOB", $"approach={approach}");
            if (!arrival.InBounds(hubMap)) return Reject("ArrivalOOB", $"arrival={arrival} hub={hubMap.uniqueID}");

            // approach는 지금 맵에서 실제로 서 있을 수 있어야 함
            if (!approach.Standable(pawn.Map)) return Reject("ApproachNotStandable", $"approach={approach}");

            // ✅ HOTFIX: Standable이어도 길이 막혀 있으면 잡이 생성되었다가
            // '들었다가 포탈 가기 전에 드롭'이 발생한다. 그래서 CanReach를 반드시 체크한다.
            if (!pawn.CanReach(approach, PathEndMode.OnCell, Danger.Some))
                return Reject("ApproachCantReach", $"approach={approach}");

            // arrival은 Standable=false여도 JobDriver에서 근처 standable로 보정하니 여기서 막지 않음

            // hubMap에서 accepting storage가 있는지(=best prio가 Unstored인지) 확인
            StoragePriority hubBest = GetBestPriorityForThingOnMap(t, hubMap);
            if (hubBest == StoragePriority.Unstored) return Reject("BestDestUnstored", $"hub={hubMap.uniqueID}");

            if (!MapHasAnyAcceptingStorage(t, hubMap)) return Reject("NoAcceptingStorageOnHub", $"hub={hubMap.uniqueID}");

            // Move only when destination offers STRICTLY higher priority than current storage priority.
            StoragePriority currentPrio = GetCurrentStoragePriority(t, pawn.Map);
            StoragePriority bestDestPrio = hubBest;

            if (bestDestPrio <= currentPrio)
                return Reject("PrioNotHigher", $"curr={currentPrio} dest={bestDestPrio} hub={hubMap.uniqueID}", 60);

            return true;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (pawn == null || t == null) return null;
            if (pawn.Map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            Map hubMap;
            if (!TryChooseHub(t, out hubMap)) return null;
            if (hubMap == null || hubMap == pawn.Map) return null;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
            IntVec3 arrival = CrossMapLink.GetAutoPortalCell(hubMap);
            if (!approach.IsValid || !arrival.IsValid) return null;

            // ✅ HOTFIX: HasJobOnThing과 동일하게 포탈 셀 도달 가능 체크를 재확인
            // (레이스/상태변화로 HasJob 통과 후 길이 막힐 수 있어 방어)
            if (!approach.InBounds(pawn.Map)) return null;
            if (!approach.Standable(pawn.Map)) return null;
            if (!pawn.CanReach(approach, PathEndMode.OnCell, Danger.Some)) return null;

            Job job = JobMaker.MakeJob(CMW_JobDefOf2.CMW_HaulAcrossMaps, t, new LocalTargetInfo(approach));
            job.targetC = new LocalTargetInfo(arrival);

            // build queue
            TryBuildQueue(pawn, t, forced, hubMap, job);

            // debug
            try
            {
                CMW_DebugLog.JobMade(pawn, t, hubMap, approach, arrival,
                    job.targetQueueA != null ? job.targetQueueA.Count : 0);
            }
            catch { }

            return job;
        }

        // ------------------ Hub selection ------------------

        private bool TryChooseHub(Thing t, out Map hubMap)
        {
            hubMap = null;
            if (t == null || t.Map == null) return false;

            Map inside = CrossMapLink.InsideMap;
            Map outside = CrossMapLink.OutsideMap;
            if (inside == null || outside == null) return false;

            StoragePriority outPrio = GetBestPriorityForThingOnMap(t, outside);
            StoragePriority inPrio = GetBestPriorityForThingOnMap(t, inside);

            // Prefer the map with higher best storage priority
            Map best = null;
            if (outPrio > inPrio) best = outside;
            else if (inPrio > outPrio) best = inside;
            else
            {
                // tie: prefer opposite map (move across) if possible
                best = (t.Map == outside) ? inside : outside;
            }

            hubMap = best;
            return hubMap != null;
        }

        // ------------------ Priority / storage helpers ------------------

        private static StoragePriority GetBestPriorityForThingOnMap(Thing t, Map map)
        {
            if (t == null || map == null) return StoragePriority.Unstored;
            StoragePriority best = StoragePriority.Unstored;

            try
            {
                var mgr = map.haulDestinationManager;
                if (mgr == null) return best;

                var groups = mgr.AllGroupsListForReading;
                if (groups == null) return best;

                for (int i = 0; i < groups.Count; i++)
                {
                    SlotGroup g = groups[i];
                    if (g == null) continue;
                    if (!g.Settings.AllowedToAccept(t)) continue;

                    StoragePriority p = g.Settings.Priority;
                    if (p > best) best = p;
                }
            }
            catch { }

            return best;
        }

        private static StoragePriority GetCurrentStoragePriority(Thing t, Map map)
        {
            if (t == null || map == null) return StoragePriority.Unstored;

            try
            {
                SlotGroup sg = map.haulDestinationManager?.SlotGroupAt(t.Position);
                if (sg != null) return sg.Settings.Priority;
            }
            catch { }

            return StoragePriority.Unstored;
        }

        private static bool MapHasAnyAcceptingStorage(Thing t, Map map)
        {
            if (t == null || map == null) return false;

            try
            {
                var mgr = map.haulDestinationManager;
                if (mgr == null) return false;

                var groups = mgr.AllGroupsListForReading;
                if (groups == null || groups.Count == 0) return false;

                for (int i = 0; i < groups.Count; i++)
                {
                    SlotGroup g = groups[i];
                    if (g == null) continue;
                    if (!g.Settings.AllowedToAccept(t)) continue;

                    if (g.CellsList == null || g.CellsList.Count == 0) continue;
                    return true;
                }
            }
            catch { }

            return false;
        }

        // ------------------ Queue building ------------------

        private void TryBuildQueue(Pawn pawn, Thing root, bool forced, Map hubMap, Job job)
        {
            if (pawn == null || root == null || pawn.Map == null || hubMap == null || job == null) return;

            Map map = pawn.Map;

            if (job.targetQueueA == null) job.targetQueueA = new List<LocalTargetInfo>();
            if (job.countQueue == null) job.countQueue = new List<int>();

            // Root first
            if (job.targetQueueA.Count == 0)
            {
                job.targetQueueA.Add(root);
                job.countQueue.Add(Math.Min(root.stackCount, 75));
            }

            // Nearby things of same def (PUAH-like)
            List<Thing> thingList = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver);
            if (thingList == null) return;

            int scannedCells = 0;
            int added = job.targetQueueA.Count;

            IntVec3 rootPos = root.Position;

            for (int i = 0; i < thingList.Count; i++)
            {
                if (added >= QueueMaxThings) break;

                Thing cand = thingList[i];
                if (cand == null || cand == root) continue;
                if (!cand.def.EverHaulable) continue;
                if (cand.IsForbidden(pawn)) continue;
                if (cand.Map != map) continue;

                // ✅ VIF/PD 환경: Spawned인데 holdingOwner가 있는 것은 정상일 수 있음.
                // Spawned=false (진짜 컨테이너/인벤/캐리)만 스킵.
                if (!cand.Spawned) continue;

                // (선택) 폰 인벤/캐리 중인 것은 스킵
                try
                {
                    var ph = cand.ParentHolder;
                    if (ph is Pawn || ph is Pawn_InventoryTracker || ph is Pawn_CarryTracker) continue;
                }
                catch { }

                // same def only (simple/robust)
                if (cand.def != root.def) continue;

                // distance gate
                if ((cand.Position - rootPos).LengthHorizontalSquared > QueueRadius * QueueRadius) continue;

                // reach/reserve
                if (!pawn.CanReserve(cand, 1, -1, null, forced)) continue;
                if (!pawn.CanReach(cand, PathEndMode.ClosestTouch, Danger.Some)) continue;

                job.targetQueueA.Add(cand);
                job.countQueue.Add(Math.Min(cand.stackCount, 75));
                added++;

                scannedCells++;
                if (scannedCells > QueueMaxCellsScanned) break;
            }
        }
    }
}