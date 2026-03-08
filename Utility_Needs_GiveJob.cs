// JoyPatch_v3.cs
// CrossMapWorkMVP - Joy cross-map transfer patch (v3)
// - Uses JoyGiverDef.thingDefs scan (like your old working code) to avoid false positives/negatives.
// - If joy is low and other map has joy sources, move when current map has none.
// - Uses auto portal cells (RVwithPD / SimplePortal_Square) via CrossMapLink.GetAutoPortalCell().

using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    [HarmonyPatch(typeof(JobGiver_GetJoy), "TryGiveJob")]
    public static class Patch_JobGiverGetJoy_TryGiveJob
    {
        private const float JoyThreshold = 0.40f;
        private const int SwitchCooldownTicks = 250;

        private static readonly Dictionary<int, int> lastSwitchTickByPawn = new Dictionary<int, int>();

        public static void Postfix(Pawn pawn, ref Job __result)
        {
            if (pawn == null || pawn.Dead || pawn.Downed) return;
            if (!pawn.Spawned || pawn.Map == null) return;
            if (!CrossMapLink.IsReady) return;

            if (pawn.needs?.joy == null) return;
            if (pawn.needs.joy.CurLevelPercentage > JoyThreshold) return;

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
                    + " curJob=" + (pawn.CurJob?.def?.defName ?? "null") + " source=Joy");
                return;
            }

            bool curHasJoy = MapHasAnyJoySource(curMap);
            bool otherHasJoy = MapHasAnyJoySource(otherMap);

            if (curHasJoy) return;
            if (!otherHasJoy) return;

            // Override only when vanilla job is null or looks like fallback-ish.
            if (__result != null && !IsFallbackJoyJob(__result))
                return;

            Job portal = MakePortalJob(pawn, otherMap);
            if (portal != null)
            {
                lastSwitchTickByPawn[id] = now;
                __result = portal;
            }
        }

        private static bool IsFallbackJoyJob(Job j)
        {
            if (j == null || j.def == null) return true;
            string dn = j.def.defName ?? string.Empty;

            if (dn.IndexOf("Wait", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (dn.IndexOf("Wander", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (dn.IndexOf("Meditate", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (dn.IndexOf("SocialRelax", StringComparison.OrdinalIgnoreCase) >= 0) return true;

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
                return null; // require portal cells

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

        // ---- Joy detection (old working style) ----
        private static bool MapHasAnyJoySource(Map map)
        {
            if (map == null) return false;

            var all = map.listerThings.AllThings;
            var joyDefs = DefDatabase<JoyGiverDef>.AllDefsListForReading;

            for (int i = 0; i < all.Count; i++)
            {
                Thing t = all[i];
                if (t == null || t.def == null) continue;

                // 1) Direct joy comp (some defs use CompProperties_Joy)
                if (t.def.comps != null)
                {
                    var comps = t.def.comps;
                    for (int c = 0; c < comps.Count; c++)
                    {
                        var cp = comps[c];
                        if (cp != null && cp.GetType().Name == "CompProperties_Joy")
                            return true;
                    }
                }

                // 2) JoyGiverDef explicit target thingDefs
                for (int j = 0; j < joyDefs.Count; j++)
                {
                    JoyGiverDef jg = joyDefs[j];
                    if (jg == null || jg.thingDefs == null) continue;

                    if (jg.thingDefs.Contains(t.def))
                        return true;
                }
            }

            return false;
        }
    }
}
