using RimWorld;
using System;
using System.Collections.Generic;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    [DefOf]
    public static class CMW_JobDefOf
    {
        public static JobDef CMW_UsePortal;

        static CMW_JobDefOf()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(CMW_JobDefOf));
        }
    }

    public class JobDriver_CMW_UsePortal : JobDriver
    {
        // targetA = approach cell (current map)
        // targetB = destination cell (other map)
        // job.count = destination map uniqueID

        private const int UseDelayTicks = 60;

        private void DLog(string msg)
        {
            Log.Message("[CMW_BillTest][PORTAL] pawn=" + (pawn != null ? pawn.LabelShort : "null") + " " + msg);
        }

        private static bool IsUrgentNeedNow(Pawn p)
        {
            string reason;
            try
            {
                return CMW_UrgentNeedGate.ShouldYieldNow(p, out reason);
            }
            catch
            {
                return false;
            }
        }

        private static bool HasLocalBillChain(Map map)
        {
            if (map == null || map.listerThings == null) return false;
            List<Thing> all = map.listerThings.AllThings;
            if (all == null) return false;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] is UnfinishedThing)
                    return true;
            }
            return false;
        }

        private bool ShouldAbortPortal(string stage)
        {
            if (pawn == null || pawn.Map == null) return false;
            if (IsUrgentNeedNow(pawn)) return false;

            Job cur = pawn.CurJob;
            if (cur != null && cur.def != null)
            {
                string defName = cur.def.defName;
                if (defName == "DoBill" ||
                    defName == "CMW_DoBillAcrossMaps" ||
                    defName == "CMW_DeliverBillAcrossMapsPayload" ||
                    defName == "CMW_ResumeBillAcrossMaps")
                {
                    DLog("abort portal " + stage + " active-bill-chain curJob=" + defName + " map=" + pawn.Map.uniqueID);
                    return true;
                }
            }

            if (HasLocalBillChain(pawn.Map))
            {
                DLog("abort portal " + stage + " local-bill-chain map=" + pawn.Map.uniqueID);
                return true;
            }

            return false;
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed) { return true; }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOn(delegate { return pawn == null || pawn.Dead || pawn.Downed || pawn.Map == null; });

            IntVec3 approach = job.targetA.Cell;

            yield return new Toil
            {
                initAction = delegate
                {
                    DLog("Start approach=" + approach
                        + " curMap=" + (pawn != null && pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null")
                        + " destMapId=" + job.count
                        + " destCell=" + job.targetB.Cell);

                    if (ShouldAbortPortal("start"))
                    {
                        EndJobWith(JobCondition.Incompletable);
                    }
                },
                defaultCompleteMode = ToilCompleteMode.Instant
            };

            yield return Toils_Goto.GotoCell(approach, PathEndMode.OnCell);

            Toil wait = Toils_General.Wait(UseDelayTicks);
            wait.WithProgressBarToilDelay(TargetIndex.A);
            yield return wait;

            yield return new Toil
            {
                initAction = delegate
                {
                    try
                    {
                        if (ShouldAbortPortal("before-teleport"))
                        {
                            EndJobWith(JobCondition.Incompletable);
                            return;
                        }

                        int destMapId = job.count;
                        Map destMap = Find.Maps.Find(delegate (Map m) { return m.uniqueID == destMapId; });
                        if (destMap == null)
                        {
                            EndJobWith(JobCondition.Incompletable);
                            return;
                        }

                        IntVec3 destCell = job.targetB.Cell;
                        if (!destCell.IsValid || !destCell.InBounds(destMap) || !destCell.Standable(destMap))
                        {
                            destCell = CellFinder.StandableCellNear(destMap.Center, destMap, 60f);
                            if (destCell == IntVec3.Invalid)
                            {
                                EndJobWith(JobCondition.Incompletable);
                                return;
                            }
                        }

                        DLog("Teleport begin fromMap=" + (pawn != null && pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null")
                            + " toMap=" + destMap.uniqueID
                            + " destCell=" + destCell);

                        if (pawn.Spawned)
                            pawn.DeSpawn(DestroyMode.Vanish);

                        GenSpawn.Spawn(pawn, destCell, destMap, pawn.Rotation, WipeMode.Vanish);
                        DLog("Teleport done nowMap=" + (pawn != null && pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null"));

                        EndJobWith(JobCondition.Succeeded);
                    }
                    catch (Exception e)
                    {
                        Log.Error("[CrossMapWorkMVP] Portal job failed: " + e);
                        EndJobWith(JobCondition.Errored);
                    }
                },
                defaultCompleteMode = ToilCompleteMode.Instant
            };
        }
    }
}
