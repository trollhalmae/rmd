using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    public class WorkGiver_CMW_StartDoBillAcrossMaps : WorkGiver
    {
        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            if (pawn == null || pawn.Map == null) return true;
            if (!CrossMapLink.IsReady) return true;
            Map otherMap = CrossMapLink.GetOther(pawn.Map);
            if (otherMap == null) return true;
            return false;
        }

        public override Job NonScanJob(Pawn pawn)
        {
            if (CMW_TeleportCooldown.IsInCooldown(pawn))
            {
                Log.Message("[CMW_BillTest][WG] NonScanJob reject: teleport cooldown");
                return null;
            }
            if (pawn == null || pawn.Map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            Map curMap = pawn.Map;
            Map otherMap = CrossMapLink.GetOther(curMap);

            Log.Message("[CMW_BillTest][WG] LATEST_CLASS2_ACTIVE_DEFERUNTIL_FIX2");
            Log.Message("[CMW_BillTest][WG] NonScanStart pawn=" + pawn.LabelShort
                + " curMap=" + curMap.uniqueID
                + " otherMap=" + (otherMap != null ? otherMap.uniqueID.ToString() : "null"));

            if (otherMap == null) return null;

            Job resumeJob;
            HashSet<int> blockedBenchIds;
            CMW_ResumeProbeResult resumeState = CMW_BillResumeUtility.TryProbeResumeJob(pawn, otherMap, out resumeJob, out blockedBenchIds);
            Log.Message("[CMW_BillTest][WG] ResumeProbe state=" + resumeState
                + " blockedCount=" + (blockedBenchIds != null ? blockedBenchIds.Count.ToString() : "null"));
            if (resumeState == CMW_ResumeProbeResult.Ready && resumeJob != null)
            {
                Log.Message("[CMW_BillTest][WG] ResumeJobCreated def="
                    + (resumeJob.def != null ? resumeJob.def.defName : "null")
                    + " bill=" + (resumeJob.bill != null ? resumeJob.bill.LabelCap : "null"));
                return resumeJob;
            }

            List<Thing> buildings = otherMap.listerThings != null
                ? otherMap.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial)
                : null;

            if (buildings == null || buildings.Count == 0)
            {
                Log.Message("[CMW_BillTest][WG] NonScan: no buildings on otherMap");
                return null;
            }

            for (int i = 0; i < buildings.Count; i++)
            {
                Building bench = buildings[i] as Building;
                if (bench == null || bench.DestroyedOrNull() || !bench.Spawned) continue;
                if (!(bench is IBillGiver)) continue;

                if (resumeState == CMW_ResumeProbeResult.Deferred)
                {
                    bool blockedByResume = blockedBenchIds == null || blockedBenchIds.Count == 0 || blockedBenchIds.Contains(bench.thingIDNumber);
                    if (blockedByResume)
                    {
                        Log.Message("[CMW_BillTest][WG] SkipFreshStart pending resume/deferred bench=" + bench.LabelCap);
                        continue;
                    }
                }

                Log.Message("[CMW_BillTest][WG] CheckBench bench=" + bench.LabelCap
                    + " def=" + bench.def.defName
                    + " map=" + bench.Map.uniqueID);

                Bill chosenBill;
                if (!CMW_CrossLevelBillUtility.TryFindCandidateBill(pawn, bench, out chosenBill))
                {
                    Log.Message("[CMW_BillTest][WG] NoCandidateBill pawn=" + pawn.LabelShort
                        + " bench=" + bench.LabelCap
                        + " benchMap=" + bench.Map.uniqueID);
                    continue;
                }

                Pawn chosenCrafter;
                if (!CMW_CrossLevelBillUtility.TryFindBestBillCrafter(bench, chosenBill, out chosenCrafter))
                {
                    Log.Message("[CMW_BillTest][WG] NoBillCrafter pawn=" + pawn.LabelShort
                        + " bench=" + bench.LabelCap
                        + " bill=" + chosenBill.LabelCap);
                    continue;
                }

                Log.Message("[CMW_BillTest][WG] CrafterPick bench=" + bench.LabelCap
                    + " bill=" + chosenBill.LabelCap
                    + " chosenCrafter=" + chosenCrafter.LabelShort
                    + " currentPawn=" + pawn.LabelShort);

                if (chosenCrafter != pawn)
                {
                    Log.Message("[CMW_BillTest][WG] SkipNotChosenCrafter pawn=" + pawn.LabelShort
                        + " chosen=" + chosenCrafter.LabelShort);
                    continue;
                }

                ThingDef ingredientDef;
                int neededCount;
                Map sourceMap;
                if (!CMW_CrossLevelBillUtility.TryFindCrossMapBillNeed(
                    pawn, bench, chosenBill, out ingredientDef, out neededCount, out sourceMap))
                {
                    Log.Message("[CMW_BillTest][WG] NoCrossMapNeed pawn=" + pawn.LabelShort
                        + " bench=" + bench.LabelCap
                        + " bill=" + chosenBill.LabelCap);

                    if (pawn.Map != bench.Map)
                    {
                        Job noNeedStartJob = CMW_CrossLevelResumeJobFactory.MakeResumeBillAcrossMapsJob(pawn, bench, chosenBill);
                        if (noNeedStartJob != null)
                        {
                            Log.Message("[CMW_BillTest][WG] MakeNoNeedStartJob pawn=" + pawn.LabelShort
                                + " bench=" + bench.LabelCap
                                + " benchMap=" + bench.Map.uniqueID
                                + " bill=" + chosenBill.LabelCap);
                            return noNeedStartJob;
                        }

                        Log.Message("[CMW_BillTest][WG] MakeNoNeedStartJobFailed pawn=" + pawn.LabelShort
                            + " bench=" + bench.LabelCap
                            + " bill=" + chosenBill.LabelCap);
                    }
                    continue;
                }

                if (ingredientDef == null || neededCount <= 0 || sourceMap == null)
                {
                    Log.Message("[CMW_BillTest][WG] InvalidNeed pawn=" + pawn.LabelShort
                        + " bench=" + bench.LabelCap
                        + " bill=" + chosenBill.LabelCap
                        + " ingredient=" + (ingredientDef != null ? ingredientDef.defName : "null")
                        + " neededCount=" + neededCount
                        + " sourceMap=" + (sourceMap != null ? sourceMap.uniqueID.ToString() : "null"));
                    continue;
                }

                Log.Message("[CMW_BillTest][WG] MakeJob pawn=" + pawn.LabelShort
                    + " bench=" + bench.LabelCap
                    + " benchMap=" + bench.Map.uniqueID
                    + " bill=" + chosenBill.LabelCap
                    + " ingredient=" + ingredientDef.defName
                    + " neededCount=" + neededCount
                    + " sourceMap=" + sourceMap.uniqueID);

                Job job = CMW_CrossLevelBillJobFactory.MakeDoBillAcrossMapsJob(pawn, bench);
                if (job == null)
                {
                    Log.Message("[CMW_BillTest][WG] MakeJob returned null");
                    continue;
                }

                try { job.bill = chosenBill; } catch { }

                Log.Message("[CMW_BillTest][WG] JobCreated def="
                    + (job.def != null ? job.def.defName : "null")
                    + " targetA=" + (job.targetA.HasThing ? job.targetA.Thing.LabelCap : "null")
                    + " bill=" + (job.bill != null ? job.bill.LabelCap : "null"));

                return job;
            }

            Log.Message("[CMW_BillTest][WG] NonScanEnd no job");
            return null;
        }
    }
}
