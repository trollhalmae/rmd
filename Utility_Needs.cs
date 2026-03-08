// Class5.cs
// CrossMapWorkMVP - need-based cross-map transfer (walk to portal cell -> teleport)
// RimWorld 1.6 friendly / C# 7.3 compatible
//
// Fix for error:
// "Called CanReach() with a pawn spawned not on this map."
// => Never run any reachability check that uses the Pawn when scanning a DIFFERENT map.
//    (pawn is spawned on pawn.Map, so CanReach / TraverseParms.For(pawn, ...) will throw/log on other maps.)
//    For other maps, we do existence-only checks (MVP).

using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    [HarmonyPatch(typeof(JobGiver_Work), nameof(JobGiver_Work.TryIssueJobPackage))]
    public static class Patch_JobGiverWork_TryIssueJobPackage
    {
        // ----------------------------
        // Tunables
        // ----------------------------
        private const float HungerThreshold = 0.25f;   // below => try move for food
        private const float JoyThreshold = 0.25f;   // below => try move for joy
        private const float RestThreshold = 0.20f;   // below => try move for bed
        private const float OutdoorsThreshold = 0.20f; // below => try move outside (if inside)

        private const int NeedSwitchCooldownTicks = 900;   // 15 sec
        private const int WorkSwitchCooldownTicks = 1200;  // 20 sec

        // ----------------------------
        // Cooldowns (key = pawn thingIDNumber)
        // ----------------------------
        private static readonly Dictionary<int, int> lastNeedSwitchTickByPawn = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> lastWorkSwitchTickByPawn = new Dictionary<int, int>();

        // ----------------------------
        // Harmony Postfix
        // ----------------------------
        public static void Postfix(JobGiver_Work __instance, Pawn pawn, ref ThinkResult __result)
        {
            if (pawn == null || pawn.Dead || pawn.Downed) return;
            if (!pawn.Spawned || pawn.Map == null) return;
            if (!CrossMapLink.IsReady) return;

            Map curMap = pawn.Map;
            Map otherMap = CrossMapLink.GetOther(curMap);
            if (otherMap == null) return;

            // If already doing portal job, don't fight it
            if (pawn.CurJob != null && pawn.CurJob.def == CMW_JobDefOf.CMW_UsePortal)
                return;

            int now = Find.TickManager.TicksGame;

            bool urgentNeedNow = CMW_UrgentNeedGate.ShouldYieldNow(pawn, out string urgentReason);
            bool blockNeedPortalForBillChain = IsCrossMapBillChainActive(pawn) && !urgentNeedNow;

            if (blockNeedPortalForBillChain)
            {
                Log.Message("[CMW_BillTest][NEED] SkipNeedPortalDuringBillChain pawn=" + pawn.LabelShort
                    + " curJob=" + (pawn.CurJob != null && pawn.CurJob.def != null ? pawn.CurJob.def.defName : "null"));
            }

            // 1) Needs-driven transfer first (rest/food/joy/outdoors)
            if (CanNeedSwitch(pawn, now) && !blockNeedPortalForBillChain)
            {
                // REST
                if (NeedsRestMove(pawn, curMap, otherMap))
                {
                    if (TryMakePortalThinkResult(__instance, pawn, otherMap, out ThinkResult tr))
                    {
                        Log.Message("[CMW_BillTest][NEED] NeedPortalJob pawn=" + pawn.LabelShort
                            + " curMap=" + curMap.uniqueID + " destMap=" + otherMap.uniqueID
                            + " curJob=" + (pawn.CurJob != null && pawn.CurJob.def != null ? pawn.CurJob.def.defName : "null")
                            + " reason=rest"
                            + (urgentNeedNow ? " urgent=" + urgentReason : "")
                            + " approach=" + tr.Job.targetA.Cell);
                        MarkNeedSwitch(pawn, now);
                        __result = tr;
                        return;
                    }
                }

                // FOOD
                if (NeedsFoodMove(pawn, curMap, otherMap))
                {
                    if (TryMakePortalThinkResult(__instance, pawn, otherMap, out ThinkResult tr))
                    {
                        Log.Message("[CMW_BillTest][NEED] NeedPortalJob pawn=" + pawn.LabelShort
                            + " curMap=" + curMap.uniqueID + " destMap=" + otherMap.uniqueID
                            + " curJob=" + (pawn.CurJob != null && pawn.CurJob.def != null ? pawn.CurJob.def.defName : "null")
                            + " reason=food"
                            + (urgentNeedNow ? " urgent=" + urgentReason : "")
                            + " approach=" + tr.Job.targetA.Cell);
                        MarkNeedSwitch(pawn, now);
                        __result = tr;
                        return;
                    }
                }

                // JOY
                if (NeedsJoyMove(pawn, curMap, otherMap))
                {
                    if (TryMakePortalThinkResult(__instance, pawn, otherMap, out ThinkResult tr))
                    {
                        Log.Message("[CMW_BillTest][NEED] NeedPortalJob pawn=" + pawn.LabelShort
                            + " curMap=" + curMap.uniqueID + " destMap=" + otherMap.uniqueID
                            + " curJob=" + (pawn.CurJob != null && pawn.CurJob.def != null ? pawn.CurJob.def.defName : "null")
                            + " reason=joy"
                            + (urgentNeedNow ? " urgent=" + urgentReason : "")
                            + " approach=" + tr.Job.targetA.Cell);
                        MarkNeedSwitch(pawn, now);
                        __result = tr;
                        return;
                    }
                }

                // OUTDOORS
                if (NeedsOutdoorsMove(pawn, curMap, otherMap))
                {
                    if (TryMakePortalThinkResult(__instance, pawn, otherMap, out ThinkResult tr))
                    {
                        Log.Message("[CMW_BillTest][NEED] NeedPortalJob pawn=" + pawn.LabelShort
                            + " curMap=" + curMap.uniqueID + " destMap=" + otherMap.uniqueID
                            + " curJob=" + (pawn.CurJob != null && pawn.CurJob.def != null ? pawn.CurJob.def.defName : "null")
                            + " reason=outdoors"
                            + (urgentNeedNow ? " urgent=" + urgentReason : "")
                            + " approach=" + tr.Job.targetA.Cell);
                        MarkNeedSwitch(pawn, now);
                        __result = tr;
                        return;
                    }
                }
            }

            // 2) Work-driven transfer (Cleaning MVP)
            if (CanWorkSwitch(pawn, now) &&
                IsEffectivelyIdle(__result) &&
                WantsCrossMapCleaning(pawn, curMap, otherMap))
            {
                if (TryMakePortalThinkResult(__instance, pawn, otherMap, out ThinkResult tr))
                {
                    MarkWorkSwitch(pawn, now);
                    __result = tr;
                    return;
                }
            }
        }

        // =========================================================
        // Need switch gating
        // =========================================================
        private static bool CanNeedSwitch(Pawn pawn, int now)
        {
            int id = pawn.thingIDNumber;
            if (lastNeedSwitchTickByPawn.TryGetValue(id, out int last))
                return now - last >= NeedSwitchCooldownTicks;
            return true;
        }

        private static void MarkNeedSwitch(Pawn pawn, int now)
        {
            lastNeedSwitchTickByPawn[pawn.thingIDNumber] = now;
        }

        private static bool CanWorkSwitch(Pawn pawn, int now)
        {
            int id = pawn.thingIDNumber;
            if (lastWorkSwitchTickByPawn.TryGetValue(id, out int last))
                return now - last >= WorkSwitchCooldownTicks;
            return true;
        }

        private static void MarkWorkSwitch(Pawn pawn, int now)
        {
            lastWorkSwitchTickByPawn[pawn.thingIDNumber] = now;
        }

        // =========================================================
        // Need checks
        // =========================================================
        private static bool NeedsFoodMove(Pawn pawn, Map curMap, Map otherMap)
        {
            if (pawn.needs?.food == null) return false;
            if (pawn.needs.food.CurLevelPercentage >= HungerThreshold) return false;

            if (HasAllowedFoodInInventory(pawn)) return false;

            bool curHasFood = MapHasAnyEdibleFoodFor(pawn, curMap);
            bool otherHasFood = MapHasAnyEdibleFoodFor(pawn, otherMap);

            // conservative: only if current has none but other has some
            return otherHasFood && !curHasFood;
        }

        private static bool NeedsJoyMove(Pawn pawn, Map curMap, Map otherMap)
        {
            if (pawn.needs?.joy == null) return false;
            if (pawn.needs.joy.CurLevelPercentage >= JoyThreshold) return false;

            bool otherHasJoy = MapHasAnyJoySource(otherMap);
            if (!otherHasJoy) return false;

            // aggressive: allow transfer if other has joy
            return true;
        }

        private static bool NeedsRestMove(Pawn pawn, Map curMap, Map otherMap)
        {
            if (pawn.needs?.rest == null) return false;
            if (pawn.needs.rest.CurLevelPercentage >= RestThreshold) return false;

            bool curHasBed = MapHasUsableBedFor(pawn, curMap);
            bool otherHasBed = MapHasUsableBedFor(pawn, otherMap);

            return !curHasBed && otherHasBed;
        }

        private static bool NeedsOutdoorsMove(Pawn pawn, Map curMap, Map otherMap)
        {
            Need_Outdoors outdoors = pawn.needs?.TryGetNeed<Need_Outdoors>();
            if (outdoors == null) return false;

            if (outdoors.CurLevelPercentage >= OutdoorsThreshold) return false;

            if (curMap == CrossMapLink.InsideMap && otherMap == CrossMapLink.OutsideMap)
                return true;

            return false;
        }

        // =========================================================
        // Work checks (Cleaning MVP)
        // =========================================================
        private static bool WantsCrossMapCleaning(Pawn pawn, Map curMap, Map otherMap)
        {
            if (pawn.workSettings == null) return false;
            if (!pawn.workSettings.WorkIsActive(WorkTypeDefOf.Cleaning)) return false;

            if (MapHasCleanableFilthFor(pawn, curMap)) return false;
            return MapHasCleanableFilthFor(pawn, otherMap);
        }

        private static bool IsEffectivelyIdle(ThinkResult result)
        {
            if (result == ThinkResult.NoJob) return true;

            Job j = result.Job;
            if (j == null) return true;

            if (j.def == JobDefOf.Wait) return true;
            if (j.def == JobDefOf.GotoWander) return true;

            string dn = j.def?.defName;
            if (!string.IsNullOrEmpty(dn))
            {
                if (dn.IndexOf("Wander", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (dn.IndexOf("Wait", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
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

        // =========================================================
        // Portal job creation (walk to portal cell -> teleport)
        // =========================================================
        private static bool TryMakePortalThinkResult(ThinkNode thinker, Pawn pawn, Map destMap, out ThinkResult thinkResult)
        {
            thinkResult = ThinkResult.NoJob;
            if (pawn == null || destMap == null) return false;
            if (!CrossMapLink.IsReady) return false;

            Map curMap = pawn.Map;
            if (curMap == null) return false;
            if (curMap == destMap) return false;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(curMap);
            IntVec3 destCell = CrossMapLink.GetAutoPortalCell(destMap);

            bool approachOk = approach.IsValid && approach.InBounds(curMap) && approach.Standable(curMap);
            bool destOk = destCell.IsValid && destCell.InBounds(destMap) && destCell.Standable(destMap);

            if (!approachOk || !destOk)
            {
                // User wants "walk to portal then teleport" ONLY.
                // If portal cells are not configured/valid, do NOT fallback to center (that feels like instant teleport).
                return false;
            }

            Job job = JobMaker.MakeJob(CMW_JobDefOf.CMW_UsePortal, approach, destCell);
            job.count = destMap.uniqueID;
            job.expiryInterval = 1200;
            job.checkOverrideOnExpire = true;
            job.playerForced = false;

            thinkResult = new ThinkResult(job, thinker);
            return true;
        }

        // =========================================================
        // Helpers: Food
        // =========================================================
        private static bool HasAllowedFoodInInventory(Pawn pawn)
        {
            if (pawn?.inventory?.innerContainer == null) return false;

            foreach (Thing t in pawn.inventory.innerContainer)
            {
                if (t == null) continue;
                if (t.def?.ingestible == null) continue;
                if (t.IngestibleNow && t.def.IsNutritionGivingIngestible) return true;
            }
            return false;
        }

        private static bool MapHasAnyEdibleFoodFor(Pawn pawn, Map map)
        {
            if (map == null || pawn == null) return false;

            bool sameMap = pawn.Map == map;

            List<Thing> items = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver);
            if (items == null) return false;

            for (int i = 0; i < items.Count; i++)
            {
                Thing t = items[i];
                if (t == null || t.Destroyed) continue;
                if (t.def?.ingestible == null) continue;
                if (!t.def.IsNutritionGivingIngestible) continue;
                if (!t.IngestibleNow) continue;
                if (t.IsForbidden(pawn)) continue;

                // Only do real reach-check on the SAME map.
                if (sameMap)
                {
                    if (!pawn.CanReach(t, PathEndMode.ClosestTouch, Danger.Some)) continue;
                }

                return true;
            }

            return false;
        }

        // =========================================================
        // Helpers: Joy (string-safe)
        // =========================================================
        private static bool MapHasAnyJoySource(Map map)
        {
            if (map == null) return false;

            List<Thing> all = map.listerThings.AllThings;
            for (int i = 0; i < all.Count; i++)
            {
                Thing t = all[i];
                if (t == null || t.Destroyed) continue;

                ThingDef def = t.def;
                if (def == null || def.comps == null) continue;

                for (int c = 0; c < def.comps.Count; c++)
                {
                    CompProperties cp = def.comps[c];
                    if (cp == null) continue;

                    string propsName = cp.GetType().Name;
                    string compClassName = cp.compClass != null ? cp.compClass.Name : null;

                    if (propsName == "CompProperties_JoySource") return true;
                    if (compClassName == "CompJoySource") return true;
                }
            }
            return false;
        }

        // =========================================================
        // Helpers: Bed
        // =========================================================
        private static bool MapHasUsableBedFor(Pawn pawn, Map map)
        {
            if (pawn == null || map == null) return false;

            Building_Bed owned = pawn.ownership?.OwnedBed;
            if (owned != null && owned.Map == map && !owned.Destroyed && owned.Spawned)
            {
                if (RestUtility.CanUseBedEver(pawn, owned.def) && !owned.ForPrisoners)
                    return true;
            }

            List<Thing> beds = map.listerThings.ThingsInGroup(ThingRequestGroup.Bed);
            if (beds == null) return false;

            for (int i = 0; i < beds.Count; i++)
            {
                Building_Bed bed = beds[i] as Building_Bed;
                if (bed == null || bed.Destroyed) continue;
                if (!bed.Spawned) continue;
                if (bed.ForPrisoners) continue;

                if (bed.OwnersForReading != null && bed.OwnersForReading.Count > 0) continue;

                if (!RestUtility.CanUseBedEver(pawn, bed.def)) continue;
                return true;
            }

            return false;
        }

        // =========================================================
        // Helpers: Filth (Cleaning)
        // =========================================================
        private static bool MapHasCleanableFilthFor(Pawn pawn, Map map)
        {
            if (pawn == null || map == null) return false;

            List<Thing> filths = map.listerThings.ThingsInGroup(ThingRequestGroup.Filth);
            if (filths == null || filths.Count == 0) return false;

            bool sameMap = pawn.Map == map;

            int n = Math.Min(120, filths.Count);
            for (int i = 0; i < n; i++)
            {
                Filth f = filths[i] as Filth;
                if (f == null || f.Destroyed) continue;
                if (f.IsForbidden(pawn)) continue;

                // Only do reach-check on SAME map (optional).
                if (sameMap)
                {
                    if (!pawn.CanReach(f, PathEndMode.Touch, Danger.Some)) continue;
                }

                return true;
            }

            return false;
        }
    }
}



namespace CrossMapWorkMVP
{
    internal static class CMW_UrgentNeedGate
    {
        public static bool ShouldYieldNow(Pawn pawn, out string reason)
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
    }
}

namespace CrossMapWorkMVP
{
    [HarmonyPatch(typeof(JobDriver), nameof(JobDriver.DriverTick))]
    public static class Patch_JobDriver_DriverTick_UrgentInterrupt
    {
        private static readonly Dictionary<int, int> lastInterruptTickByPawn = new Dictionary<int, int>();
        private const int InterruptCooldownTicks = 90;
        private const int ResumeBlockAfterInterruptTicks = 1800;

        public static void Postfix(JobDriver __instance)
        {
            if (!(__instance is JobDriver_DoBill)) return;

            Pawn pawn = null;
            try { pawn = Traverse.Create(__instance).Field("pawn").GetValue<Pawn>(); }
            catch { pawn = null; }
            if (pawn == null || pawn.jobs == null || pawn.Dead || pawn.Downed || pawn.Map == null) return;

            Job curJob = null;
            try { curJob = pawn.CurJob; } catch { curJob = null; }
            if (curJob == null || curJob.def == null) return;
            if (curJob.def != JobDefOf.DoBill && curJob.def.defName != "DoBill") return;
            if (curJob.playerForced) return;

            string reason;
            if (!CMW_UrgentNeedGate.ShouldYieldNow(pawn, out reason)) return;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            int id = pawn.thingIDNumber;
            int last;
            if (lastInterruptTickByPawn.TryGetValue(id, out last) && now - last < InterruptCooldownTicks)
                return;

            lastInterruptTickByPawn[id] = now;
            CMW_ResumeAfterInterruptGate.Set(pawn, ResumeBlockAfterInterruptTicks);
            Log.Message("[CMW_BillTest][NEED] InterruptDoBill pawn=" + pawn.LabelShort + " reason=" + reason);
            try { pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, true); }
            catch { }
        }
    }
}