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

        private const int UseDelayTicks = 60; // 약 1초 정도 "탑승/출입" 연출

        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            // 안전장치
            this.FailOn(() => pawn == null || pawn.Dead || pawn.Downed || pawn.Map == null);

            IntVec3 approach = job.targetA.Cell;

            yield return Toils_Goto.GotoCell(approach, PathEndMode.OnCell);

            // 잠깐 대기(“문 열고 들어간다” 느낌)
            var wait = Toils_General.Wait(UseDelayTicks);
            wait.WithProgressBarToilDelay(TargetIndex.A);
            yield return wait;

            yield return new Toil
            {
                initAction = () =>
                {
                    try
                    {
                        int destMapId = job.count;
                        Map destMap = Find.Maps.Find(m => m.uniqueID == destMapId);
                        if (destMap == null)
                        {
                            EndJobWith(JobCondition.Incompletable);
                            return;
                        }

                        IntVec3 destCell = job.targetB.Cell;

                        // 목적지가 막혀있으면 근처로 보정
                        if (!destCell.IsValid || !destCell.InBounds(destMap) || !destCell.Standable(destMap))
                        {
                            destCell = CellFinder.StandableCellNear(destMap.Center, destMap, 60f);
                            if (destCell == IntVec3.Invalid)
                            {
                                EndJobWith(JobCondition.Incompletable);
                                return;
                            }
                        }

                        // 텔포
                        if (pawn.Spawned)
                            pawn.DeSpawn(DestroyMode.Vanish);

                        GenSpawn.Spawn(pawn, destCell, destMap, pawn.Rotation, WipeMode.Vanish);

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