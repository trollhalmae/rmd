// RestPatch_v3.cs
// CrossMapWorkMVP - Rest cross-map transfer patch (v3)
// Key change:
// - If pawn has an OWNED bed on the OTHER map, ALWAYS transfer there when rest is low,
//   even if current map has other (unowned) beds.
// - Otherwise, keep v2 behavior: move only if current map has no usable bed but other has.
//
// Uses auto portal cells (RVwithPD / SimplePortal_Square) via CrossMapLink.GetAutoPortalCell().

using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    [HarmonyPatch(typeof(JobGiver_GetRest), "TryGiveJob")]
    public static class Patch_JobGiverGetRest_TryGiveJob
    {
        private const float RestThreshold = 0.35f;
        private const int SwitchCooldownTicks = 250;

        private static readonly Dictionary<int, int> lastSwitchTickByPawn = new Dictionary<int, int>();

        public static void Postfix(Pawn pawn, ref Job __result)
        {
            if (pawn == null || pawn.Dead || pawn.Downed) return;
            if (!pawn.Spawned || pawn.Map == null) return;
            if (!CrossMapLink.IsReady) return;

            if (pawn.needs?.rest == null) return;
            if (pawn.needs.rest.CurLevelPercentage > RestThreshold) return;

            int now = Find.TickManager.TicksGame;
            int id = pawn.thingIDNumber;
            if (lastSwitchTickByPawn.TryGetValue(id, out int last) && now - last < SwitchCooldownTicks)
                return;

            Map curMap = pawn.Map;
            Map otherMap = CrossMapLink.GetOther(curMap);
            if (otherMap == null) return;

            if (pawn.CurJob != null && pawn.CurJob.def == CMW_JobDefOf.CMW_UsePortal)
                return;

            bool urgentNeedNow = ShouldYieldNow(pawn, out string urgentReason);
            bool blockNeedPortalForBillChain = IsCrossMapBillChainActive(pawn) && !urgentNeedNow;
            if (blockNeedPortalForBillChain)
            {
                Log.Message("[CMW_BillTest][NEED] SkipNeedPortalDuringBillChain pawn=" + pawn.LabelShort
                    + " curJob=" + (pawn.CurJob?.def?.defName ?? "null") + " source=Rest");
                return;
            }

            // 1) Owned bed on other map => always go there
            Building_Bed owned = pawn.ownership?.OwnedBed;
            if (owned != null && owned.Map == otherMap && !owned.Destroyed && owned.Spawned && !owned.ForPrisoners)
            {
                if (RestUtility.CanUseBedEver(pawn, owned.def))
                {
                    // override only if vanilla is null or fallback-ish
                    if (__result == null || IsFallbackRestJob(__result))
                    {
                        Job portalOwned = MakePortalJob(pawn, otherMap);
                        if (portalOwned != null)
                        {
                            lastSwitchTickByPawn[id] = now;
                            __result = portalOwned;
                        }
                    }
                    return;
                }
            }

            // 2) Otherwise: move only if current has no usable bed but other has one
            bool curHasBed = MapHasUsableBedFor_SameMap(pawn, curMap);
            bool otherHasBed = MapHasAnyUsableBed_ExistenceOnly(pawn, otherMap);

            if (curHasBed) return;
            if (!otherHasBed) return;

            if (__result != null && !IsFallbackRestJob(__result))
                return;

            Job portal = MakePortalJob(pawn, otherMap);
            if (portal != null)
            {
                lastSwitchTickByPawn[id] = now;
                __result = portal;
            }
        }

        private static bool IsFallbackRestJob(Job j)
        {
            if (j == null || j.def == null) return true;
            string dn = j.def.defName ?? string.Empty;

            if (dn.IndexOf("LayDown", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (dn.IndexOf("Wait", StringComparison.OrdinalIgnoreCase) >= 0) return true;

            return false;
        }

        private static Job MakePortalJob(Pawn pawn, Map destMap)
        {
            Map curMap = pawn.Map;
            if (curMap == null || destMap == null || curMap == destMap) return null;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(curMap);
            IntVec3 destCell = CrossMapLink.GetAutoPortalCell(destMap);

            bool approachOk = approach.IsValid && approach.InBounds(curMap) && approach.Standable(curMap);
            bool destOk = destCell.IsValid && destCell.InBounds(destMap) && destCell.Standable(destMap);

            if (!approachOk || !destOk)
                return null;

            Job job = JobMaker.MakeJob(CMW_JobDefOf.CMW_UsePortal, approach, destCell);
            job.count = destMap.uniqueID;
            job.expiryInterval = 1200;
            job.checkOverrideOnExpire = true;
            job.playerForced = false;
            return job;
        }


        private static bool IsCrossMapBillChainJob(Job job)
        {
            if (job == null || job.def == null) return false;

            if (job.def == JobDefOf.DoBill) return true;

            string defName = job.def.defName;
            if (string.IsNullOrEmpty(defName)) return false;

            return defName == "DoBill"
                || defName == "CMW_DoBillAcrossMaps"
                || defName == "CMW_DeliverBillAcrossMapsPayload"
                || defName == "CMW_ResumeBillAcrossMaps";
        }

        private static bool IsCrossMapBillChainActive(Pawn pawn)
        {
            if (pawn == null || pawn.jobs == null) return false;

            if (IsCrossMapBillChainJob(pawn.CurJob))
                return true;

            if (pawn.jobs.jobQueue != null)
            {
                for (int i = 0; i < pawn.jobs.jobQueue.Count; i++)
                {
                    Job queued = pawn.jobs.jobQueue[i].job;
                    if (IsCrossMapBillChainJob(queued))
                        return true;
                }
            }

            return false;
        }


        private static bool ShouldYieldNow(Pawn pawn, out string reason)
        {
            reason = null;
            if (pawn == null || pawn.needs == null) return false;

            try
            {
                var food = pawn.needs.food;
                if (food != null && food.CurLevelPercentage <= 0.30f)
                {
                    reason = "food:" + food.CurLevelPercentage.ToString("F2");
                    return true;
                }
            }
            catch { }

            try
            {
                var rest = pawn.needs.rest;
                if (rest != null && rest.CurLevelPercentage <= 0.30f)
                {
                    reason = "rest:" + rest.CurLevelPercentage.ToString("F2");
                    return true;
                }
            }
            catch { }

            try
            {
                var joy = pawn.needs.joy;
                if (joy != null && joy.CurLevelPercentage <= 0.30f)
                {
                    reason = "joy:" + joy.CurLevelPercentage.ToString("F2");
                    return true;
                }
            }
            catch { }

            return false;
        }

        // Same-map: CanReach is safe
        private static bool MapHasUsableBedFor_SameMap(Pawn pawn, Map map)
        {
            if (pawn == null || map == null) return false;

            Building_Bed owned = pawn.ownership?.OwnedBed;
            if (owned != null && owned.Map == map && !owned.Destroyed && owned.Spawned && !owned.ForPrisoners)
            {
                if (RestUtility.CanUseBedEver(pawn, owned.def) &&
                    pawn.CanReach(owned, PathEndMode.OnCell, Danger.Some))
                    return true;
            }

            List<Thing> beds = map.listerThings.ThingsInGroup(ThingRequestGroup.Bed);
            if (beds == null) return false;

            for (int i = 0; i < beds.Count; i++)
            {
                Building_Bed bed = beds[i] as Building_Bed;
                if (bed == null || bed.Destroyed || !bed.Spawned) continue;
                if (bed.ForPrisoners) continue;

                if (bed.OwnersForReading != null && bed.OwnersForReading.Count > 0) continue;

                if (!RestUtility.CanUseBedEver(pawn, bed.def)) continue;
                if (!pawn.CanReach(bed, PathEndMode.OnCell, Danger.Some)) continue;

                return true;
            }
            return false;
        }

        // Other-map: existence-only; NO reach checks using pawn.
        private static bool MapHasAnyUsableBed_ExistenceOnly(Pawn pawn, Map map)
        {
            if (pawn == null || map == null) return false;

            Building_Bed owned = pawn.ownership?.OwnedBed;
            if (owned != null && owned.Map == map && !owned.Destroyed && owned.Spawned && !owned.ForPrisoners)
            {
                if (RestUtility.CanUseBedEver(pawn, owned.def))
                    return true;
            }

            List<Thing> beds = map.listerThings.ThingsInGroup(ThingRequestGroup.Bed);
            if (beds == null) return false;

            for (int i = 0; i < beds.Count; i++)
            {
                Building_Bed bed = beds[i] as Building_Bed;
                if (bed == null || bed.Destroyed || !bed.Spawned) continue;
                if (bed.ForPrisoners) continue;

                if (bed.OwnersForReading != null && bed.OwnersForReading.Count > 0) continue;

                if (!RestUtility.CanUseBedEver(pawn, bed.def)) continue;

                return true;
            }

            return false;
        }
    }
}
