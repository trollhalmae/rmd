using RimWorld;
using RimWorld.Planet;
using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{

    internal static class CMW_BillCrafterClaim
    {
        private struct ClaimEntry
        {
            public int pawnId;
            public int expireTick;
        }

        private static readonly Dictionary<string, ClaimEntry> _claims = new Dictionary<string, ClaimEntry>();
        private static int NowTick
        {
            get { return Find.TickManager != null ? Find.TickManager.TicksGame : 0; }
        }

        private static string MakeKey(Building bench, Bill bill)
        {
            if (bench == null || bill == null) return null;
            return bench.thingIDNumber.ToString() + ":" + bill.GetHashCode().ToString();
        }

        private static void CleanupOne(string key, ClaimEntry e)
        {
            if (NowTick > e.expireTick) _claims.Remove(key);
        }

        public static bool TryGet(Building bench, Bill bill, out Pawn pawn)
        {
            pawn = null;
            string key = MakeKey(bench, bill);
            if (key == null) return false;
            ClaimEntry e;
            if (!_claims.TryGetValue(key, out e)) return false;
            if (NowTick > e.expireTick)
            {
                _claims.Remove(key);
                return false;
            }
            List<Pawn> pawns = PawnsFinder.AllMaps_FreeColonistsSpawned;
            if (pawns == null) return false;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null) continue;
                if (p.thingIDNumber != e.pawnId) continue;
                if (p.Dead || p.Downed || p.Map == null) { _claims.Remove(key); return false; }
                pawn = p;
                return true;
            }
            _claims.Remove(key);
            return false;
        }

        public static void Set(Building bench, Bill bill, Pawn pawn, int ttlTicks = 3000)
        {
            string key = MakeKey(bench, bill);
            if (key == null || pawn == null) return;
            if (ttlTicks < 120) ttlTicks = 120;
            _claims[key] = new ClaimEntry { pawnId = pawn.thingIDNumber, expireTick = NowTick + ttlTicks };
        }

        public static void Refresh(Building bench, Bill bill, Pawn pawn, int ttlTicks = 3000)
        {
            Set(bench, bill, pawn, ttlTicks);
        }

        public static void Release(Building bench, Bill bill, Pawn pawn = null)
        {
            string key = MakeKey(bench, bill);
            if (key == null) return;
            if (pawn == null) { _claims.Remove(key); return; }
            ClaimEntry e;
            if (!_claims.TryGetValue(key, out e)) return;
            if (e.pawnId == pawn.thingIDNumber) _claims.Remove(key);
        }
    }
    internal static class CMW_BillJobStarter
    {
        public static bool TryEnqueueNextBillJob(Pawn pawn, Building bench, Bill preferredBill, Action<string> log)
        {
            if (pawn == null || bench == null) return false;
            if (pawn.jobs == null || pawn.jobs.jobQueue == null) return false;
            if (pawn.Map == null || bench.Map == null) return false;
            if (pawn.Map != bench.Map) return false;

            Job next = TryCreateVanillaDoBillJob(pawn, bench, preferredBill, log);
            if (next == null) return false;

            try
            {
                pawn.jobs.jobQueue.EnqueueFirst(next);
                return true;
            }
            catch (Exception ex)
            {
                if (log != null) log("enqueue exception=" + ex.GetType().Name);
                return false;
            }
        }

        public static bool TryStartBillJobNow(Pawn pawn, Building bench, Bill preferredBill, Action<string> log)
        {
            if (pawn == null || bench == null) return false;
            if (pawn.jobs == null) return false;
            if (pawn.Map == null || bench.Map == null) return false;
            if (pawn.Map != bench.Map) return false;

            Job next = TryCreateVanillaDoBillJob(pawn, bench, preferredBill, log);
            if (next == null) return false;

            return TryStartJobNow(pawn, next, log, "bill");
        }

        public static bool TryStartJobNow(Pawn pawn, Job next, Action<string> log, string label)
        {
            if (pawn == null || next == null || pawn.jobs == null) return false;

            try
            {
                pawn.jobs.TryTakeOrderedJob(next, JobTag.Misc);
                if (log != null) log("TryTakeOrderedJob ok label=" + (label ?? "job")
                    + " def=" + (next.def != null ? next.def.defName : "null"));
                return true;
            }
            catch (Exception ex)
            {
                if (log != null) log("TryTakeOrderedJob exception=" + ex.GetType().Name
                    + " label=" + (label ?? "job"));
            }

            try
            {
                if (pawn.jobs.jobQueue != null)
                {
                    pawn.jobs.jobQueue.EnqueueFirst(next);
                    if (log != null) log("fallback EnqueueFirst ok label=" + (label ?? "job")
                        + " def=" + (next.def != null ? next.def.defName : "null"));
                    return true;
                }
            }
            catch (Exception ex)
            {
                if (log != null) log("fallback EnqueueFirst exception=" + ex.GetType().Name
                    + " label=" + (label ?? "job"));
            }

            return false;
        }

        private static Job TryCreateVanillaDoBillJob(Pawn pawn, Building bench, Bill preferredBill, Action<string> log)
        {
            if (pawn == null || bench == null) return null;

            List<WorkGiverDef> defs = DefDatabase<WorkGiverDef>.AllDefsListForReading;
            if (defs != null)
            {
                for (int i = 0; i < defs.Count; i++)
                {
                    WorkGiverDef def = defs[i];
                    if (def == null || def.giverClass == null || def.workType == null) continue;
                    if (!typeof(WorkGiver_DoBill).IsAssignableFrom(def.giverClass)) continue;
                    if (pawn.workSettings == null || !pawn.workSettings.WorkIsActive(def.workType)) continue;

                    WorkGiver worker = null;
                    try { worker = def.Worker; } catch { worker = null; }
                    WorkGiver_DoBill wg = worker as WorkGiver_DoBill;
                    if (wg == null) continue;

                    WorkGiver_Scanner scanner = worker as WorkGiver_Scanner;
                    if (scanner == null) continue;

                    bool accepts = false;
                    try { accepts = scanner.PotentialWorkThingRequest.Accepts(bench); } catch { accepts = false; }
                    if (!accepts) continue;

                    try
                    {
                        Job wgJob = wg.JobOnThing(pawn, bench, false);
                        if (wgJob != null)
                        {
                            if (preferredBill != null && wgJob.bill == null)
                            {
                                try { wgJob.bill = preferredBill; } catch { }
                            }
                            if (log != null) log("created via WorkGiverDef=" + def.defName);
                            return wgJob;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (log != null) log("WorkGiver_DoBill def=" + def.defName + " exception=" + ex.GetType().Name);
                    }
                }
            }

            if (log != null) log("no valid WorkGiver_DoBill job");
            return null;
        }
    }

    public class JobDriver_CMW_DeliverBillAcrossMapsPayload : JobDriver
    {
        private const int PortalWaitTicks = 1;

        private Building Bench
        {
            get
            {
                if (job == null) return null;
                return job.targetA.Thing as Building;
            }
        }

        private void DLog(string msg)
        {
            Log.Message("[CMW_BillTest][DLV] pawn=" + (pawn != null ? pawn.LabelShort : "null") + " " + msg);
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return true;
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOn(() => pawn == null || pawn.Dead || pawn.Downed || pawn.Map == null);
            this.FailOn(() => Bench == null || Bench.Destroyed || Bench.Map == null);

            yield return CMW_ToilHelpers.Instant(() =>
            {
                DLog("Start bench=" + (Bench != null ? Bench.LabelCap : "null")
                    + " benchMap=" + (Bench != null && Bench.Map != null ? Bench.Map.uniqueID.ToString() : "null")
                    + " curMap=" + (pawn != null && pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null"));
            });

            // 혹시 아직 다른 맵이면: 현재 맵의 포털까지 걸어가고, 그 다음에 벤치 맵으로 진입
            yield return new Toil
            {
                initAction = () =>
                {
                    Building bench = Bench;
                    if (bench == null || bench.Map == null)
                    {
                        DLog("bench null -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    if (pawn.Map == bench.Map)
                    {
                        DLog("already on benchMap");
                        ReadyForNextToil();
                        return;
                    }

                    IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
                    if (!approach.IsValid)
                    {
                        DLog("approach invalid -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    DLog("walkToBenchPortal approach=" + approach
                        + " fromMap=" + (pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null")
                        + " toBenchMap=" + (bench.Map != null ? bench.Map.uniqueID.ToString() : "null"));
                    pawn.pather.StartPath(approach, PathEndMode.OnCell);
                },
                defaultCompleteMode = ToilCompleteMode.PatherArrival
            };

            Toil benchPortalWait = Toils_General.Wait(PortalWaitTicks);
            benchPortalWait.WithProgressBarToilDelay(TargetIndex.A);
            yield return benchPortalWait;

            yield return CMW_ToilHelpers.Instant(() =>
            {
                Building bench = Bench;
                if (bench == null || bench.Map == null)
                {
                    DLog("bench null after walk -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                if (pawn.Map != bench.Map)
                {
                    IntVec3 arrival = CrossMapLink.GetAutoPortalCell(bench.Map);
                    if (!arrival.IsValid)
                    {
                        DLog("arrival invalid -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    CMW_CrossLevelHaulUtil.TeleportPawn(pawn, bench.Map, arrival);
                    DLog("teleported to benchMap arrival=" + arrival);
                }
            });

            yield return new Toil
            {
                initAction = () =>
                {
                    Building bench = Bench;
                    DLog("pathStart bench=" + (bench != null ? bench.LabelCap : "null"));

                    if (bench == null || bench.Destroyed || bench.Map != pawn.Map)
                    {
                        ReadyForNextToil();
                        return;
                    }

                    pawn.pather.StartPath(bench, PathEndMode.Touch);
                },
                defaultCompleteMode = ToilCompleteMode.PatherArrival
            };

            yield return CMW_ToilHelpers.Instant(() =>
            {
                Building bench = Bench;
                if (bench == null || bench.Map != pawn.Map)
                {
                    DLog("drop invalid bench/map -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                DLog("dropStart");

                // 1) 손에 든 물건 드롭: 물건 def 기준으로 셀 재계산
                try
                {
                    Thing carried = pawn.carryTracker != null ? pawn.carryTracker.CarriedThing : null;
                    if (carried != null && !carried.Destroyed)
                    {
                        IntVec3 dropCell = CMW_CrossLevelBillUtility.FindBillSupplyCell(pawn, bench, carried.def);
                        if (!dropCell.IsValid) dropCell = pawn.Position;

                        Thing dropped = null;
                        bool ok = CMW_CrossLevelHaulUtil.TryDropCarriedThingCompat(
                            pawn, dropCell, ThingPlaceMode.Near, out dropped);

                        if (!ok)
                        {
                            ok = CMW_CrossLevelHaulUtil.TryDropCarriedThingCompat(
                                pawn, pawn.Position, ThingPlaceMode.Near, out dropped);
                        }

                        DLog("carriedDrop ok=" + ok
                            + " dropCell=" + dropCell
                            + " carried=" + carried.LabelCap
                            + " dropped=" + (dropped != null ? dropped.LabelCap : "null"));
                    }
                }
                catch
                {
                    DLog("carriedDrop exception");
                }

                // 2) 인벤토리 드롭: 아이템마다 def 기준으로 셀 재계산
                try
                {
                    if (pawn.inventory != null && pawn.inventory.innerContainer != null)
                    {
                        List<Thing> toDrop = new List<Thing>();

                        for (int i = 0; i < pawn.inventory.innerContainer.Count; i++)
                        {
                            Thing t = pawn.inventory.innerContainer[i];
                            if (t == null || t.Destroyed) continue;
                            toDrop.Add(t);
                        }

                        DLog("inventoryCandidates count=" + toDrop.Count);

                        for (int i = 0; i < toDrop.Count; i++)
                        {
                            Thing t = toDrop[i];
                            Thing droppedInv = null;
                            bool ok = false;

                            IntVec3 dropCell = CMW_CrossLevelBillUtility.FindBillSupplyCell(pawn, bench, t.def);
                            if (!dropCell.IsValid) dropCell = pawn.Position;

                            try
                            {
                                ok = pawn.inventory.innerContainer.TryDrop(
                                    t, dropCell, pawn.Map, ThingPlaceMode.Near, out droppedInv);

                                if (!ok)
                                {
                                    ok = pawn.inventory.innerContainer.TryDrop(
                                        t, pawn.Position, pawn.Map, ThingPlaceMode.Near, out droppedInv);
                                }
                            }
                            catch
                            {
                                ok = false;
                                droppedInv = null;
                            }

                            DLog("invDrop ok=" + ok
                                + " dropCell=" + dropCell
                                + " thing=" + (t != null ? t.LabelCap : "null")
                                + " dropped=" + (droppedInv != null ? droppedInv.LabelCap : "null"));
                        }
                    }
                }
                catch
                {
                    DLog("inventoryDrop exception");
                }
            });

            yield return CMW_ToilHelpers.Instant(() =>
            {
                Building bench = Bench;
                if (bench == null)
                {
                    DLog("recheck bench null -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                Bill selectedBill = null;
                try { selectedBill = job != null ? job.bill : null; } catch { selectedBill = null; }
                if (selectedBill == null)
                {
                    if (!CMW_CrossLevelBillUtility.TryFindCandidateBill(pawn, bench, out selectedBill))
                    {
                        DLog("recheck no candidate bill -> succeeded");
                        EndJobWith(JobCondition.Succeeded);
                        return;
                    }
                }

                ThingDef nextDef;
                int nextNeed;
                Map nextSource;

                bool stillNeedCrossMap = CMW_CrossLevelBillUtility.TryFindCrossMapBillNeed(
                    pawn, bench, selectedBill, out nextDef, out nextNeed, out nextSource);

                DLog("recheck stillNeed=" + stillNeedCrossMap
                    + " nextDef=" + (nextDef != null ? nextDef.defName : "null")
                    + " nextNeed=" + nextNeed);

                if (stillNeedCrossMap)
                {
                    CMW_BillCrafterClaim.Refresh(bench, selectedBill, pawn, 3600);
                    Job again = CMW_CrossLevelBillJobFactory.MakeDoBillAcrossMapsJob(pawn, bench, selectedBill);
                    bool startedAgain = CMW_BillJobStarter.TryStartJobNow(pawn, again, DLog, "next cross-map bill");
                    DLog("recheck start next cross-map bill job=" + startedAgain);

                    EndJobWith(JobCondition.Succeeded);
                    return;
                }

                CMW_BillCrafterClaim.Refresh(bench, selectedBill, pawn, 1200);
                bool started = CMW_BillJobStarter.TryStartBillJobNow(pawn, bench, selectedBill, DLog);
                DLog("recheck start vanilla doBill=" + started);
                if (!started)
                {
                    DLog("recheck vanilla doBill not started -> keep claim and succeed");
                }
                else
                {
                    // Keep claim while long-running work may still produce unfinished and need resume later.
                    CMW_BillCrafterClaim.Refresh(bench, selectedBill, pawn, 3600);
                }

                EndJobWith(JobCondition.Succeeded);
            });
        }
    }
    /*
     * 1차 목표
     * - CMW_HaulAcrossMaps는 더 이상 역할을 늘리지 않는다.
     * - Bill 전용 상위 흐름을 별도 Job으로 분리한다.
     * - 제작자 선정 -> 크로스맵 재료 수급 -> 벤치 공급 -> 같은 pawn의 DoBill 연결
     *   까지를 하나의 상위 흐름으로 묶는다.
     *
     * 현재 파일은 "컴파일 가능한 수준의 뼈대 + TODO 주석" 중심 초안이다.
     * 실제 재료 계산 / 맵간 이동 / 드롭 정돈 / claim 로직은 다음 단계에서 구체화.
     */

    // ---------------------------------------------------------------------
    // JobDef placeholder usage notes
    // ---------------------------------------------------------------------
    // XML 쪽에 아래 JobDef가 있다고 가정:
    // <JobDef ParentName="JobBase">
    //   <defName>CMW_DoBillAcrossMaps</defName>
    //   <driverClass>CrossMapWorkMVP.JobDriver_CMW_DoBillAcrossMaps</driverClass>
    //   <reportString>preparing bill across maps.</reportString>
    //   <casualInterruptible>false</casualInterruptible>
    // </JobDef>

    public static class CMW_CrossLevelBillJobFactory
    {

        public static Job MakeDeliverBillAcrossMapsPayloadJob(Pawn pawn, Building bench, Bill preferredBill = null)
        {
            if (pawn == null || bench == null) return null;
            if (pawn.Map == null || bench.Map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            Job job = JobMaker.MakeJob(CMW_JobDefOf2.CMW_DeliverBillAcrossMapsPayload, bench);
            try { if (preferredBill != null) job.bill = preferredBill; } catch { }
            job.globalTarget = new GlobalTargetInfo(IntVec3.Zero, bench.Map, false);
            job.expiryInterval = 1200;
            job.checkOverrideOnExpire = true;
            job.playerForced = false;
            return job;
        }
        /// <summary>
        /// 상위 Bill 수행 잡 생성.
        ///
        /// 1차 버전 정책:
        /// - pawn은 이미 "이 Bill을 맡길 제작자"로 선정된 상태라고 가정한다.
        /// - bench 기준으로 현재 활성 bill 중 하나를 JobDriver에서 다시 고른다.
        /// - Job 생성 시점엔 최소 정보만 넣고, 실제 부족 재료 계산은 JobDriver 시작부에서 한다.
        /// </summary>
        public static Job MakeDoBillAcrossMapsJob(Pawn pawn, Building bench, Bill preferredBill = null)
        {
            if (pawn == null || bench == null) return null;
            if (pawn.Map == null || bench.Map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            Job job = JobMaker.MakeJob(CMW_JobDefOf2.CMW_DoBillAcrossMaps, bench);
            try { if (preferredBill != null) job.bill = preferredBill; } catch { }
            job.globalTarget = new GlobalTargetInfo(IntVec3.Zero, bench.Map, false);
            job.expiryInterval = 2400;
            job.checkOverrideOnExpire = true;
            job.playerForced = false;

            return job;
        }
    }

    public static class CMW_CrossLevelBillUtility
    {
        /// <summary>
        /// bench의 활성 bill 중 현재 pawn이 수행 가능하고,
        /// 필요 시 반대맵에서라도 재료 수급이 가능한 bill 하나를 고른다.
        ///
        /// 1차 버전은 "활성 bill 하나 선택"에 집중한다.
        /// exact bill locking 은 다음 단계 과제.
        /// </summary>
        private const System.Reflection.BindingFlags BillBind = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        private static System.Reflection.FieldInfo _fiPawnRestrictionObj;
        private static System.Reflection.PropertyInfo _piPawnRestrictionObj;
        private static System.Reflection.MethodInfo _miPawnAllowedToStartAnew;
        private static System.Reflection.MethodInfo _miPawnAllowedToStart;
        private static Type _tRestrCached;
        private static System.Reflection.MethodInfo _miRestrAllows;

        private static bool RestrictionAllows(Bill bill, Pawn pawn)
        {
            if (bill == null || pawn == null) return false;

            object restrObj = null;
            try
            {
                if (_fiPawnRestrictionObj == null)
                    _fiPawnRestrictionObj = typeof(Bill).GetField("pawnRestriction", BillBind);
                if (_fiPawnRestrictionObj != null)
                    restrObj = _fiPawnRestrictionObj.GetValue(bill);
            }
            catch { restrObj = null; }

            if (restrObj == null)
            {
                try
                {
                    if (_piPawnRestrictionObj == null)
                        _piPawnRestrictionObj = typeof(Bill).GetProperty("PawnRestriction", BillBind);
                    if (_piPawnRestrictionObj != null)
                        restrObj = _piPawnRestrictionObj.GetValue(bill, null);
                }
                catch { restrObj = null; }
            }

            if (restrObj == null) return true;

            try
            {
                Type rt = restrObj.GetType();
                if (_tRestrCached != rt)
                {
                    _tRestrCached = rt;
                    _miRestrAllows =
                        rt.GetMethod("Allows", BillBind, null, new Type[] { typeof(Pawn) }, null) ??
                        rt.GetMethod("AllowsPawn", BillBind, null, new Type[] { typeof(Pawn) }, null) ??
                        rt.GetMethod("PawnAllowed", BillBind, null, new Type[] { typeof(Pawn) }, null) ??
                        rt.GetMethod("Allowed", BillBind, null, new Type[] { typeof(Pawn) }, null);
                }

                if (_miRestrAllows == null) return false;
                object ret = _miRestrAllows.Invoke(restrObj, new object[] { pawn });
                return ret is bool && (bool)ret;
            }
            catch
            {
                return false;
            }
        }

        private static bool PawnAllowedForBill(Bill bill, Pawn pawn)
        {
            if (bill == null || pawn == null) return false;
            if (pawn.Dead || pawn.Downed) return false;
            if (pawn.workSettings == null) return false;

            try
            {
                if (!RestrictionAllows(bill, pawn)) return false;
            }
            catch { }

            try
            {
                if (_miPawnAllowedToStartAnew == null)
                    _miPawnAllowedToStartAnew = typeof(Bill).GetMethod("PawnAllowedToStartAnew", BillBind, null, new Type[] { typeof(Pawn) }, null);
                if (_miPawnAllowedToStartAnew != null)
                {
                    object ret = _miPawnAllowedToStartAnew.Invoke(bill, new object[] { pawn });
                    if (ret is bool && !(bool)ret) return false;
                }
            }
            catch { }

            try
            {
                if (_miPawnAllowedToStart == null)
                    _miPawnAllowedToStart = typeof(Bill).GetMethod("PawnAllowedToStart", BillBind, null, new Type[] { typeof(Pawn) }, null);
                if (_miPawnAllowedToStart != null)
                {
                    object ret = _miPawnAllowedToStart.Invoke(bill, new object[] { pawn });
                    if (ret is bool && !(bool)ret) return false;
                }
            }
            catch { }

            return true;
        }
        private static bool PawnMeetsRecipeSkillRequirements(Pawn pawn, Bill bill)
        {
            if (pawn == null || bill == null) return false;
            RecipeDef recipe = null;
            try { recipe = bill.recipe; } catch { recipe = null; }
            if (recipe == null) return true;
            if (pawn.skills == null) return true;

            try
            {
                var list = recipe.skillRequirements;
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var req = list[i];
                        if (req == null || req.skill == null) continue;
                        var rec = pawn.skills.GetSkill(req.skill);
                        int lvl = rec != null ? rec.Level : 0;
                        if (lvl < req.minLevel) return false;
                    }
                }
            }
            catch { }
            return true;
        }

        private static bool PawnCanActuallyStartBillOnBench(Pawn pawn, Building bench, Bill bill, out int bestPriority)
        {
            bestPriority = int.MaxValue;
            if (pawn == null || bench == null || bill == null) return false;
            if (pawn.Dead || pawn.Downed) return false;
            if (pawn.workSettings == null) return false;
            if (!PawnMeetsRecipeSkillRequirements(pawn, bill)) return false;

            List<WorkGiverDef> defs = DefDatabase<WorkGiverDef>.AllDefsListForReading;
            if (defs == null) return false;

            bool anyAccepting = false;
            for (int i = 0; i < defs.Count; i++)
            {
                WorkGiverDef def = defs[i];
                if (def == null || def.giverClass == null || def.workType == null) continue;
                if (!typeof(WorkGiver_DoBill).IsAssignableFrom(def.giverClass)) continue;

                WorkGiver worker = null;
                try { worker = def.Worker; } catch { worker = null; }
                WorkGiver_Scanner scanner = worker as WorkGiver_Scanner;
                if (scanner == null) continue;

                bool accepts = false;
                try { accepts = scanner.PotentialWorkThingRequest.Accepts(bench); } catch { accepts = false; }
                if (!accepts) continue;
                anyAccepting = true;

                bool active = false;
                int prio = int.MaxValue;
                try
                {
                    active = pawn.workSettings.WorkIsActive(def.workType);
                    if (active) prio = pawn.workSettings.GetPriority(def.workType);
                }
                catch { active = false; }
                if (!active || prio <= 0) continue;

                if (prio < bestPriority) bestPriority = prio;
            }

            return anyAccepting && bestPriority != int.MaxValue;
        }

        public static bool TryFindBestBillCrafter(Building bench, Bill bill, out Pawn chosenPawn)
        {
            chosenPawn = null;
            if (bench == null || bill == null) return false;

            Pawn claimed;
            if (CMW_BillCrafterClaim.TryGet(bench, bill, out claimed) && PawnAllowedForBill(bill, claimed))
            {
                int claimedPrio;
                if (PawnCanActuallyStartBillOnBench(claimed, bench, bill, out claimedPrio))
                {
                    chosenPawn = claimed;
                    return true;
                }
                CMW_BillCrafterClaim.Release(bench, bill, claimed);
            }

            List<Pawn> pawns = PawnsFinder.AllMaps_FreeColonistsSpawned;
            if (pawns == null || pawns.Count == 0) return false;

            Pawn best = null;
            int bestPriority = int.MaxValue;

            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null) continue;
                if (p.Dead || p.Downed) continue;
                if (p.Map == null) continue;
                if (p.jobs == null) continue;
                if (!PawnAllowedForBill(bill, p)) continue;

                int prio;
                if (!PawnCanActuallyStartBillOnBench(p, bench, bill, out prio))
                    continue;

                if (best == null || prio < bestPriority)
                {
                    best = p;
                    bestPriority = prio;
                    continue;
                }

                if (prio == bestPriority)
                {
                    bool pSameMap = p.Map == bench.Map;
                    bool bestSameMap = best.Map == bench.Map;
                    if (pSameMap && !bestSameMap)
                    {
                        best = p;
                        bestPriority = prio;
                    }
                }
            }

            chosenPawn = best;
            if (chosenPawn != null)
                CMW_BillCrafterClaim.Set(bench, bill, chosenPawn, 3600);
            return chosenPawn != null;
        }

        public static bool TryFindCandidateBill(Pawn pawn, Building bench, out Bill chosenBill)
        {
            chosenBill = null;

            if (pawn == null || bench == null) return false;
            IBillGiver giver = bench as IBillGiver;
            if (giver == null || giver.BillStack == null) return false;

            List<Bill> bills = giver.BillStack.Bills;
            if (bills == null || bills.Count == 0) return false;

            for (int i = 0; i < bills.Count; i++)
            {
                Bill bill = bills[i];
                if (bill == null) continue;
                if (bill.suspended) continue;
                if (!bill.ShouldDoNow()) continue;

                // 현재 pawn 기준으로 막히더라도, 실제 제작자는 다른 pawn일 수 있다.
                // bill 후보 자체는 suspended/ShouldDoNow까지만 보고 넘긴다.
                chosenBill = bill;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 현재 벤치/빌 기준으로 "가장 먼저 챙길 한 ingredient def"와 부족 수량,
        /// 그리고 sourceMap(반대맵)을 찾는다.
        ///
        /// 1차 버전은 단순화:
        /// - 한 번에 한 ingredient def만 처리
        /// - sourceMap은 항상 bench.Map의 반대맵
        /// </summary>
        public static bool TryFindCrossMapBillNeed(
            Pawn pawn,
            Building bench,
            Bill bill,
            out ThingDef ingredientDef,
            out int neededCount,
            out Map sourceMap)
        {
            ingredientDef = null;
            neededCount = 0;
            sourceMap = null;

            if (pawn == null || bench == null || bill == null) return false;
            if (bench.Map == null) return false;

            sourceMap = GetOtherMap(bench.Map);
            if (sourceMap == null) return false;

            // 중요:
            // 같은 bill의 unfinished가 bench 근처에 이미 존재하면,
            // 바닐라가 재료를 unfinished 내부로 흡수한 뒤 바닥 재료가 사라지는 순간을
            // cross-map 부족으로 오판할 수 있다.
            // 현재 구조에서는 unfinished가 있으면 "추가 재료 haul 불필요"로 간주해
            // 초기 1회 중복 haul / 입구만 찍는 왕복을 우선 차단한다.
            try
            {
                if (CMW_BillResumeUtility.HasRelevantUnfinishedNearBench(bench, bill))
                    return false;
            }
            catch { }

            // 1차 버전 정책:
            // - recipe.ingredients 기준으로 ingredient filter를 순회한다.
            // - bench 주변(공급 셀 반경) + pawn 인벤/손에 이미 있는 수량을 현재 확보분으로 본다.
            // - sourceMap에 실제 존재하는 candidate def가 있는 경우만 cross-map need로 인정한다.
            // - 첫 번째로 발견한 부족 ingredient 1종만 반환한다.
            return TryFindFirstMissingIngredientAcrossMaps(pawn, bench, bill, sourceMap, out ingredientDef, out neededCount);
        }

        /// <summary>
        /// sourceMap에서 ingredientDef를 neededCount만큼 충족하도록 resource queue를 만든다.
        /// targetQueueA/countQueue 용.
        /// </summary>
        public static bool TryBuildResourceQueue(
            Pawn pawn,
            ThingDef ingredientDef,
            int neededCount,
            Map sourceMap,
            out List<LocalTargetInfo> targets,
            out List<int> counts,
            out int plannedTotal)
        {
            targets = new List<LocalTargetInfo>();
            counts = new List<int>();
            plannedTotal = 0;

            if (pawn == null || ingredientDef == null || sourceMap == null) return false;
            if (neededCount <= 0) return false;

            List<Thing> list = sourceMap.listerThings != null ? sourceMap.listerThings.ThingsOfDef(ingredientDef) : null;
            if (list == null || list.Count == 0) return false;

            // TODO:
            // - 거리순 / reserve 가능 / forbidden / valid bill source 필터
            // - stack 분할 고려
            // - bill source로 부적절한 thing 제외
            for (int i = 0; i < list.Count && plannedTotal < neededCount; i++)
            {
                Thing t = list[i];
                if (t == null || t.Destroyed || !t.Spawned) continue;
                if (t.IsForbidden(Faction.OfPlayer)) continue;
                if (!t.def.EverHaulable) continue;

                int take = Math.Min(t.stackCount, neededCount - plannedTotal);
                if (take <= 0) continue;

                targets.Add(t);
                counts.Add(take);
                plannedTotal += take;
            }

            return targets.Count > 0 && plannedTotal > 0;
        }

        /// <summary>
        /// Bill 공급용 고정/정돈 드롭 셀 계산.
        ///
        /// 1차 버전은 기존 util 재사용.
        /// 다음 단계에서 "고정 spot / 같은 def 스택 우선 / 통로 회피" 강화.
        /// </summary>
        public static IntVec3 FindBillSupplyCell(Pawn pawn, Building bench, ThingDef preferredDef = null)
        {
            if (bench == null || bench.Map == null)
                return IntVec3.Invalid;

            Map map = bench.Map;
            Rot4 rot = bench.Rotation;
            IntVec3 interact = bench.InteractionCell;

            // 제작대 바로 앞 중앙
            IntVec3 frontCenter = interact + rot.FacingCell;

            IntVec3 frontLeft;
            IntVec3 frontRight;
            IntVec3 interactLeft;
            IntVec3 interactRight;

            if (rot == Rot4.North)
            {
                frontLeft = frontCenter + IntVec3.West;
                frontRight = frontCenter + IntVec3.East;
                interactLeft = interact + IntVec3.West;
                interactRight = interact + IntVec3.East;
            }
            else if (rot == Rot4.South)
            {
                frontLeft = frontCenter + IntVec3.East;
                frontRight = frontCenter + IntVec3.West;
                interactLeft = interact + IntVec3.East;
                interactRight = interact + IntVec3.West;
            }
            else if (rot == Rot4.East)
            {
                frontLeft = frontCenter + IntVec3.North;
                frontRight = frontCenter + IntVec3.South;
                interactLeft = interact + IntVec3.North;
                interactRight = interact + IntVec3.South;
            }
            else // West
            {
                frontLeft = frontCenter + IntVec3.South;
                frontRight = frontCenter + IntVec3.North;
                interactLeft = interact + IntVec3.South;
                interactRight = interact + IntVec3.North;
            }

            IntVec3[] candidates = new IntVec3[]
            {
        frontCenter,
        frontLeft,
        frontRight,
        interactLeft,
        interactRight
            };

            // 1차: 같은 재료가 이미 있는 칸 우선
            if (preferredDef != null)
            {
                for (int i = 0; i < candidates.Length; i++)
                {
                    IntVec3 c = candidates[i];
                    if (!IsValidSupplyCell(map, c))
                        continue;

                    if (HasPreferredThingAtCell(map, c, preferredDef))
                        return c;
                }
            }

            // 2차: 그냥 우선순위대로 사용 가능한 칸
            for (int i = 0; i < candidates.Length; i++)
            {
                IntVec3 c = candidates[i];
                if (!IsValidSupplyCell(map, c))
                    continue;

                return c;
            }

            if (IsValidSupplyCell(map, interact))
                return interact;

            return bench.Position;
        }

        private static bool HasPreferredThingAtCell(Map map, IntVec3 c, ThingDef preferredDef)
        {
            if (map == null || !c.IsValid || preferredDef == null)
                return false;

            List<Thing> thingList = c.GetThingList(map);
            if (thingList == null || thingList.Count == 0)
                return false;

            for (int i = 0; i < thingList.Count; i++)
            {
                Thing t = thingList[i];
                if (t == null || t.Destroyed) continue;
                if (t.def == preferredDef) return true;
            }

            return false;
        }

        private static bool IsValidSupplyCell(Map map, IntVec3 c)
        {
            if (map == null) return false;
            if (!c.IsValid) return false;
            if (!c.InBounds(map)) return false;
            if (!c.Walkable(map)) return false;
            if (c.Impassable(map)) return false;

            Building edifice = c.GetEdifice(map);
            if (edifice != null) return false;

            return true;
        }

        /// <summary>
        /// 생성한 상위 Bill 잡에 현재 부족 재료 queue를 주입.
        ///
        /// targetA      = 대표 재료 1개
        /// targetQueueA = 추가 포함 전체 재료 목록
        /// countQueue   = 각 재료에서 가져갈 수량
        /// targetQueueB[0] = bench
        /// targetB      = source map portal approach cell
        /// targetC      = bench map arrival portal cell
        /// globalTarget = bench map
        /// </summary>
        public static bool TryInjectBillNeedIntoJob(
            Job job,
            Building bench,
            Map sourceMap,
            List<LocalTargetInfo> targets,
            List<int> counts)
        {
            if (job == null || bench == null || sourceMap == null) return false;
            if (targets == null || counts == null) return false;
            if (targets.Count == 0 || counts.Count == 0 || targets.Count != counts.Count) return false;
            if (bench.Map == null) return false;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(sourceMap);
            IntVec3 arrival = CrossMapLink.GetAutoPortalCell(bench.Map);
            if (!approach.IsValid || !arrival.IsValid) return false;

            job.targetA = targets[0];
            job.count = counts[0];
            job.targetB = new LocalTargetInfo(approach);
            job.targetC = new LocalTargetInfo(arrival);
            job.globalTarget = new GlobalTargetInfo(IntVec3.Zero, bench.Map, false);

            if (job.targetQueueA == null) job.targetQueueA = new List<LocalTargetInfo>();
            if (job.countQueue == null) job.countQueue = new List<int>();
            job.targetQueueA.Clear();
            job.countQueue.Clear();

            for (int i = 0; i < targets.Count; i++)
            {
                job.targetQueueA.Add(targets[i]);
                job.countQueue.Add(counts[i]);
            }

            if (job.targetQueueB == null) job.targetQueueB = new List<LocalTargetInfo>();
            job.targetQueueB.Clear();
            job.targetQueueB.Add(bench);

            return true;
        }

        private static Map GetOtherMap(Map map)
        {
            if (map == null) return null;
            if (!CrossMapLink.IsReady) return null;

            if (map == CrossMapLink.InsideMap) return CrossMapLink.OutsideMap;
            if (map == CrossMapLink.OutsideMap) return CrossMapLink.InsideMap;
            return null;
        }

        private static bool TryFindFirstMissingIngredientAcrossMaps(
            Pawn pawn,
            Building bench,
            Bill bill,
            Map sourceMap,
            out ThingDef ingredientDef,
            out int neededCount)
        {
            ingredientDef = null;
            neededCount = 0;

            if (pawn == null || bench == null || bill == null || sourceMap == null) return false;

            RecipeDef recipe = null;
            try { recipe = bill.recipe; }
            catch { recipe = null; }
            if (recipe == null || recipe.ingredients == null || recipe.ingredients.Count == 0) return false;

            IntVec3 center = bench.Position;
            int searchRadius = 8;

            for (int i = 0; i < recipe.ingredients.Count; i++)
            {
                IngredientCount ing = recipe.ingredients[i];
                if (ing == null) continue;

                float requiredValue = 0f;
                try { requiredValue = ing.GetBaseCount(); }
                catch { requiredValue = 0f; }
                if (requiredValue <= 0f) continue;

                List<ThingDef> candidates = GetIngredientCandidateDefs(ing);
                if (candidates == null || candidates.Count == 0) continue;

                // 1) 같은 ingredient slot을 이미 충족하는 단일 재료가 bench 주변/인벤에 있으면
                //    그 slot은 만족한 것으로 간주한다.
                bool satisfiedByAnySingleDef = false;
                for (int c = 0; c < candidates.Count; c++)
                {
                    ThingDef def = candidates[c];
                    if (def == null) continue;

                    float valuePerUnit = GetIngredientValuePerUnit(recipe, def);
                    if (valuePerUnit <= 0f) continue;

                    int haveNearBench = CountThingsOfDefNear(bench.Map, def, center, searchRadius);
                    int haveOnPawn = CountThingsOnPawn(pawn, def);
                    float haveValue = (haveNearBench + haveOnPawn) * valuePerUnit;
                    if (haveValue + 0.0001f >= requiredValue)
                    {
                        satisfiedByAnySingleDef = true;
                        break;
                    }
                }
                if (satisfiedByAnySingleDef) continue;

                // 2) 아직 만족하지 않았다면, 한 종류만 골라서 그 종류로 끝까지 채우도록 선택한다.
                //    우선순위:
                //    - 이미 bench 주변/인벤에 일부라도 있는 종류
                //    - 그 외에는 sourceMap에서 가장 많이 확보 가능한 종류
                ThingDef bestDef = null;
                int bestNeedItems = 0;
                float bestCurrentValue = -1f;
                float bestSourceValue = -1f;

                for (int c = 0; c < candidates.Count; c++)
                {
                    ThingDef def = candidates[c];
                    if (def == null) continue;

                    float valuePerUnit = GetIngredientValuePerUnit(recipe, def);
                    if (valuePerUnit <= 0f) continue;

                    int haveNearBench = CountThingsOfDefNear(bench.Map, def, center, searchRadius);
                    int haveOnPawn = CountThingsOnPawn(pawn, def);
                    int currentItems = haveNearBench + haveOnPawn;
                    float currentValue = currentItems * valuePerUnit;

                    int sourceItems = CountUsableThingsOfDefOnMap(sourceMap, def);
                    if (sourceItems <= 0) continue;
                    float sourceValue = sourceItems * valuePerUnit;
                    if (currentValue + sourceValue <= 0f) continue;

                    float missingValue = requiredValue - currentValue;
                    if (missingValue <= 0f) continue;

                    int needItems = Mathf.CeilToInt(missingValue / valuePerUnit);
                    if (needItems <= 0) continue;
                    if (needItems > sourceItems) needItems = sourceItems;
                    if (needItems <= 0) continue;

                    bool better = false;
                    if (bestDef == null) better = true;
                    else if (currentValue > bestCurrentValue + 0.0001f) better = true;
                    else if (Math.Abs(currentValue - bestCurrentValue) <= 0.0001f && sourceValue > bestSourceValue + 0.0001f) better = true;

                    if (better)
                    {
                        bestDef = def;
                        bestNeedItems = needItems;
                        bestCurrentValue = currentValue;
                        bestSourceValue = sourceValue;
                    }
                }

                if (bestDef != null && bestNeedItems > 0)
                {
                    ingredientDef = bestDef;
                    neededCount = bestNeedItems;
                    return true;
                }
            }

            return false;
        }


        private static float GetIngredientValuePerUnit(RecipeDef recipe, ThingDef def)
        {
            if (def == null) return 0f;

            try
            {
                if (recipe != null && recipe.IngredientValueGetter != null)
                {
                    float v = recipe.IngredientValueGetter.ValuePerUnitOf(def);
                    if (v > 0f) return v;
                }
            }
            catch { }

            // fallback: 기본 재료는 1, small-volume 계열은 valuePerUnit이 더 작을 수 있지만
            // 위 getter를 먼저 시도했으니 여기선 보수적으로 1 사용.
            return 1f;
        }

        private static List<ThingDef> GetIngredientCandidateDefs(IngredientCount ing)
        {
            List<ThingDef> result = new List<ThingDef>();
            if (ing == null) return result;

            try
            {
                if (ing.filter != null)
                {
                    List<ThingDef> defs = DefDatabase<ThingDef>.AllDefsListForReading;
                    for (int i = 0; i < defs.Count; i++)
                    {
                        ThingDef def = defs[i];
                        if (def == null) continue;
                        if (ing.filter.Allows(def)) result.Add(def);
                    }
                }
            }
            catch { }

            return result;
        }

        private static int CountThingsOfDefNear(Map map, ThingDef def, IntVec3 center, int radius)
        {
            if (map == null || def == null) return 0;

            int total = 0;
            int r2 = radius * radius;

            try
            {
                List<Thing> things = map.listerThings != null ? map.listerThings.ThingsOfDef(def) : null;
                if (things == null) return 0;

                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (t == null || t.Destroyed || !t.Spawned) continue;
                    if ((t.Position - center).LengthHorizontalSquared > r2) continue;
                    total += Math.Max(1, t.stackCount);
                }
            }
            catch { }

            return total;
        }

        private static int CountThingsOnPawn(Pawn pawn, ThingDef def)
        {
            if (pawn == null || def == null) return 0;
            int total = 0;

            try
            {
                if (pawn.carryTracker != null)
                {
                    Thing carried = pawn.carryTracker.CarriedThing;
                    if (carried != null && carried.def == def)
                        total += Math.Max(1, carried.stackCount);
                }
            }
            catch { }

            try
            {
                if (pawn.inventory != null && pawn.inventory.innerContainer != null)
                {
                    for (int i = 0; i < pawn.inventory.innerContainer.Count; i++)
                    {
                        Thing t = pawn.inventory.innerContainer[i];
                        if (t == null || t.def != def) continue;
                        total += Math.Max(1, t.stackCount);
                    }
                }
            }
            catch { }

            return total;
        }

        private static int CountUsableThingsOfDefOnMap(Map map, ThingDef def)
        {
            if (map == null || def == null) return 0;
            int total = 0;

            try
            {
                List<Thing> things = map.listerThings != null ? map.listerThings.ThingsOfDef(def) : null;
                if (things == null) return 0;

                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (t == null || t.Destroyed || !t.Spawned) continue;
                    if (t.IsForbidden(Faction.OfPlayer)) continue;
                    if (!t.def.EverHaulable) continue;
                    total += Math.Max(1, t.stackCount);
                }
            }
            catch { }

            return total;
        }
    }

    /// <summary>
    /// 상위 Bill 수행 잡.
    ///
    /// 책임:
    /// - bench 기준 active bill 하나 선택
    /// - 현재/반대맵 재료 상태 재평가
    /// - 필요 시 sourceMap으로 이동 -> 필요한 만큼 수집 -> benchMap 복귀 -> 공급
    /// - 재료가 충분해지면 같은 pawn에게 DoBill enqueue
    ///
    /// 비책임:
    /// - 실제 recipe 작업 전체 재구현
    ///   => 마지막 제작은 바닐라 DoBill에 맡긴다.
    /// </summary>
    public class JobDriver_CMW_DoBillAcrossMaps : JobDriver
    {
        private const int PortalWaitTicks = 1;

        private const int UseDelayTicks = 1;

        private Bill selectedBill;
        private ThingDef currentIngredientDef;
        private int currentNeededCount;
        private Map currentSourceMap;

        private bool queueReady;
        private IntVec3 cachedSupplyCell = IntVec3.Invalid;

        private static readonly bool DebugLog = true;

        private Building Bench
        {
            get
            {
                if (job == null) return null;

                Building b = job.targetA.Thing as Building;
                if (b != null) return b;

                if (job.targetQueueB != null && job.targetQueueB.Count > 0)
                    return job.targetQueueB[0].Thing as Building;

                return null;
            }
        }

        private void DLog(string msg)
        {
            Log.Message("[CMW_BillTest][JD] pawn=" + (pawn != null ? pawn.LabelShort : "null") + " " + msg);
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            Building bench = Bench;

            // cross-map 시작 단계에서는 다른 맵 bench를 미리 reserve하지 않는다.
            // benchMap에 도착한 뒤 필요하면 그때 별도로 처리.
            if (bench != null && pawn != null && pawn.Map == bench.Map)
            {
                if (!pawn.Reserve(bench, job, 1, -1, null, errorOnFailed))
                    return false;
            }

            return true;
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOn(() => pawn == null || pawn.Dead || pawn.Downed || pawn.Map == null);
            this.FailOn(() => Bench == null || Bench.Destroyed || Bench.Map == null);

            DLog("Start job=" + (job != null && job.def != null ? job.def.defName : "null")
                + " bench=" + (Bench != null ? Bench.LabelCap : "null")
                + " benchMap=" + (Bench != null && Bench.Map != null ? Bench.Map.uniqueID.ToString() : "null"));

            // -------------------------------------------------------------
            // Stage 0: bill 선택 + 현재 부족 재료 평가
            // -------------------------------------------------------------
            yield return InstantToil(() =>
            {
                Building bench = Bench;
                if (bench == null)
                {
                    DLog("Stage0 bench null -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                DLog("Stage0 begin bench=" + bench.LabelCap
                    + " benchMap=" + (bench.Map != null ? bench.Map.uniqueID.ToString() : "null"));

                selectedBill = null;
                try { selectedBill = job != null ? job.bill : null; } catch { selectedBill = null; }

                if (selectedBill == null)
                {
                    if (!CMW_CrossLevelBillUtility.TryFindCandidateBill(pawn, bench, out selectedBill))
                    {
                        DLog("Stage0 no candidate bill -> succeeded");
                        EndJobWith(JobCondition.Succeeded);
                        return;
                    }
                }

                DLog("Stage0 candidate bill=" + (selectedBill != null ? selectedBill.LabelCap : "null"));

                bool needCrossMap = CMW_CrossLevelBillUtility.TryFindCrossMapBillNeed(
                    pawn,
                    bench,
                    selectedBill,
                    out currentIngredientDef,
                    out currentNeededCount,
                    out currentSourceMap);

                DLog("Stage0 needCrossMap=" + needCrossMap
                    + " ingredient=" + (currentIngredientDef != null ? currentIngredientDef.defName : "null")
                    + " need=" + currentNeededCount
                    + " sourceMap=" + (currentSourceMap != null ? currentSourceMap.uniqueID.ToString() : "null"));

                if (!needCrossMap)
                {
                    DLog("Stage0 no cross-map need -> start DoBill");
                    CMW_BillCrafterClaim.Refresh(bench, selectedBill, pawn, 1200);
                    bool startedNow = CMW_BillJobStarter.TryStartBillJobNow(pawn, bench, selectedBill, DLog);
                    DLog("Stage0 start vanilla doBill=" + startedNow);
                    if (startedNow)
                        CMW_BillCrafterClaim.Refresh(bench, selectedBill, pawn, 3600);
                    EndJobWith(JobCondition.Succeeded);
                    return;
                }

                List<LocalTargetInfo> targets;
                List<int> counts;
                int plannedTotal;

                bool queueBuilt = CMW_CrossLevelBillUtility.TryBuildResourceQueue(
                    pawn,
                    currentIngredientDef,
                    currentNeededCount,
                    currentSourceMap,
                    out targets,
                    out counts,
                    out plannedTotal);

                DLog("Stage0 queueBuilt=" + queueBuilt
                    + " plannedTotal=" + plannedTotal
                    + " targets=" + (targets != null ? targets.Count.ToString() : "null")
                    + " counts=" + (counts != null ? counts.Count.ToString() : "null"));

                if (!queueBuilt)
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                bool injected = CMW_CrossLevelBillUtility.TryInjectBillNeedIntoJob(
                    job,
                    bench,
                    currentSourceMap,
                    targets,
                    counts);

                DLog("Stage0 injected=" + injected
                    + " targetQueueA=" + (job != null && job.targetQueueA != null ? job.targetQueueA.Count.ToString() : "null")
                    + " countQueue=" + (job != null && job.countQueue != null ? job.countQueue.Count.ToString() : "null"));

                if (!injected)
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                cachedSupplyCell = CMW_CrossLevelBillUtility.FindBillSupplyCell(pawn, bench, currentIngredientDef);
                queueReady = true;

                DLog("Stage0 ready supplyCell=" + cachedSupplyCell);
            });


            // -------------------------------------------------------------
            // Stage 1: source map으로 이동 (필요한 경우)
            // - 현재 맵의 포털까지 걸어가고, 그 다음 sourceMap으로 진입
            // -------------------------------------------------------------
            yield return new Toil
            {
                initAction = () =>
                {
                    DLog("Stage1 moveToSource begin currentMap="
                        + (pawn != null && pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null")
                        + " sourceMap=" + (currentSourceMap != null ? currentSourceMap.uniqueID.ToString() : "null"));

                    if (currentSourceMap == null)
                    {
                        DLog("Stage1 sourceMap null -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    if (pawn.Map == currentSourceMap)
                    {
                        DLog("Stage1 already on sourceMap");
                        ReadyForNextToil();
                        return;
                    }

                    IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
                    if (!approach.IsValid)
                    {
                        DLog("Stage1 invalid approach -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    DLog("Stage1 walkToPortal approach=" + approach
                        + " fromMap=" + (pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null")
                        + " toSourceMap=" + (currentSourceMap != null ? currentSourceMap.uniqueID.ToString() : "null"));
                    pawn.pather.StartPath(approach, PathEndMode.OnCell);
                },
                defaultCompleteMode = ToilCompleteMode.PatherArrival
            };

            Toil stage1PortalWait = Toils_General.Wait(PortalWaitTicks);
            stage1PortalWait.WithProgressBarToilDelay(TargetIndex.A);
            yield return stage1PortalWait;

            yield return InstantToil(() =>
            {
                if (currentSourceMap == null)
                {
                    DLog("Stage1 sourceMap null after walk -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                if (pawn.Map != currentSourceMap)
                {
                    IntVec3 arrival = CrossMapLink.GetAutoPortalCell(currentSourceMap);
                    if (!arrival.IsValid)
                    {
                        DLog("Stage1 invalid arrival -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    CMW_CrossLevelHaulUtil.TeleportPawn(pawn, currentSourceMap, arrival);
                    DLog("Stage1 teleported arrival=" + arrival
                        + " nowMap=" + (pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null"));
                }
            });

            // -------------------------------------------------------------
            // Stage 2: source map에서 resource queue 수집
            //
            // 안정화 우선 버전:
            // - 실제 pathing loop 대신 즉시 수집 시도
            // - 빌드/테스트를 먼저 통과시키기 위한 단순 형태
            // -------------------------------------------------------------
            // -------------------------------------------------------------
            // Stage 2: source map에서 resource queue 수집
            // -------------------------------------------------------------
            yield return InstantToil(() =>
            {
                DLog("Stage2 collectStart queueA="
                    + (job != null && job.targetQueueA != null ? job.targetQueueA.Count.ToString() : "null")
                    + " countQueue="
                    + (job != null && job.countQueue != null ? job.countQueue.Count.ToString() : "null")
                    + " currentMap="
                    + (pawn != null && pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null"));

                if (job == null || job.targetQueueA == null || job.countQueue == null)
                {
                    DLog("Stage2 queue null -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                int movedCount = 0;

                for (int i = 0; i < job.targetQueueA.Count && i < job.countQueue.Count; i++)
                {
                    Thing t = job.targetQueueA[i].Thing;
                    int want = job.countQueue[i];

                    DLog("Stage2 queueItem index=" + i
                        + " thing=" + (t != null ? t.LabelCap : "null")
                        + " want=" + want
                        + " thingMap=" + (t != null && t.Map != null ? t.Map.uniqueID.ToString() : "null")
                        + " stack=" + (t != null ? t.stackCount.ToString() : "null"));

                    if (t == null || t.Destroyed || !t.Spawned)
                    {
                        DLog("Stage2 skip invalid thing");
                        continue;
                    }

                    if (t.Map != pawn.Map)
                    {
                        DLog("Stage2 skip map mismatch pawnMap="
                            + (pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null"));
                        continue;
                    }

                    if (want <= 0)
                    {
                        DLog("Stage2 skip want<=0");
                        continue;
                    }

                    try
                    {
                        if (!pawn.CanReserve(t))
                        {
                            DLog("Stage2 skip cannot reserve thing=" + t.LabelCap);
                            continue;
                        }
                    }
                    catch
                    {
                        DLog("Stage2 skip reserve exception");
                        continue;
                    }

                    int take = System.Math.Min(want, t.stackCount);
                    if (take <= 0)
                    {
                        DLog("Stage2 skip take<=0");
                        continue;
                    }

                    Thing picked = t;
                    try
                    {
                        if (t.stackCount > take)
                        {
                            picked = t.SplitOff(take);
                            DLog("Stage2 splitOff original=" + t.LabelCap + " take=" + take);
                        }
                    }
                    catch
                    {
                        picked = t;
                        DLog("Stage2 splitOff failed, fallback original");
                    }

                    if (picked == null || picked.Destroyed)
                    {
                        DLog("Stage2 skip picked null/destroyed");
                        continue;
                    }

                    try
                    {
                        CMW_CrossLevelHaulUtil.TryReleaseFromAnyOwner(picked);
                    }
                    catch
                    {
                        DLog("Stage2 release owner exception");
                    }

                    bool carryOk = false;
                    try
                    {
                        carryOk = CMW_CrossLevelHaulUtil.TryStartCarryCompat(pawn, picked, picked.stackCount);
                    }
                    catch
                    {
                        carryOk = false;
                    }

                    DLog("Stage2 carryResult carryOk=" + carryOk
                        + " picked=" + (picked != null ? picked.LabelCap : "null")
                        + " pickedStack=" + (picked != null ? picked.stackCount.ToString() : "null"));

                    if (!carryOk)
                        continue;

                    try
                    {
                        Thing carried = pawn.carryTracker != null ? pawn.carryTracker.CarriedThing : null;
                        if (carried != null)
                        {
                            bool moved = CMW_CrossLevelHaulUtil.TryMoveToInventory(pawn, carried);
                            DLog("Stage2 moveToInventory moved=" + moved
                                + " carried=" + carried.LabelCap
                                + " stack=" + carried.stackCount);
                            if (moved) movedCount++;
                        }
                        else
                        {
                            DLog("Stage2 no carried thing after carry start");
                        }
                    }
                    catch
                    {
                        DLog("Stage2 moveToInventory exception");
                    }
                }

                int invCount = 0;
                try
                {
                    if (pawn.inventory != null && pawn.inventory.innerContainer != null)
                        invCount = pawn.inventory.innerContainer.Count;
                }
                catch { }

                DLog("Stage2 collectEnd movedCount=" + movedCount
                    + " invCount=" + invCount
                    + " carried="
                    + (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null
                        ? pawn.carryTracker.CarriedThing.LabelCap
                        : "null"));
            });

            // -------------------------------------------------------------
            // Stage 3: bench map 복귀
            // - source map 포털까지 걸어간 뒤 bench map으로 진입
            // -------------------------------------------------------------
            yield return InstantToil(() =>
            {
                Building bench = Bench;
                DLog("Stage3 return begin currentMap="
                    + (pawn != null && pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null")
                    + " benchMap=" + (bench != null && bench.Map != null ? bench.Map.uniqueID.ToString() : "null"));

                if (bench == null || bench.Map == null)
                {
                    DLog("Stage3 bench/map null -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }
            });

            yield return new Toil
            {
                initAction = () =>
                {
                    Building bench = Bench;
                    if (bench == null || bench.Map == null)
                    {
                        DLog("Stage3 bench/map null before portal walk -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    if (pawn.Map == bench.Map)
                    {
                        DLog("Stage3 already on benchMap before portal walk");
                        ReadyForNextToil();
                        return;
                    }

                    IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
                    if (!approach.IsValid)
                    {
                        DLog("Stage3 invalid approach -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    DLog("Stage3 walkToBenchPortal approach=" + approach
                        + " fromMap=" + (pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null")
                        + " toBenchMap=" + (bench.Map != null ? bench.Map.uniqueID.ToString() : "null"));
                    pawn.pather.StartPath(approach, PathEndMode.OnCell);
                },
                defaultCompleteMode = ToilCompleteMode.PatherArrival
            };

            Toil stage3PortalWait = Toils_General.Wait(PortalWaitTicks);
            stage3PortalWait.WithProgressBarToilDelay(TargetIndex.B);
            yield return stage3PortalWait;

            yield return InstantToil(() =>
            {
                Building bench = Bench;
                if (bench == null || bench.Map == null)
                {
                    DLog("Stage3 bench/map null after portal walk -> incompletable");
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }

                if (pawn.Map != bench.Map)
                {
                    IntVec3 arrival = CrossMapLink.GetAutoPortalCell(bench.Map);
                    if (!arrival.IsValid)
                    {
                        DLog("Stage3 invalid arrival -> incompletable");
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }

                    CMW_CrossLevelHaulUtil.TeleportPawn(pawn, bench.Map, arrival);
                    DLog("Stage3 teleported arrival=" + arrival
                        + " nowMap=" + (pawn.Map != null ? pawn.Map.uniqueID.ToString() : "null"));
                }
                else
                {
                    DLog("Stage3 already on benchMap");
                }

                Job deliver = CMW_CrossLevelBillJobFactory.MakeDeliverBillAcrossMapsPayloadJob(pawn, bench, selectedBill);
                if (deliver != null)
                {
                    pawn.jobs.jobQueue.EnqueueFirst(deliver);
                    DLog("Stage3 enqueue deliver job");
                }
                else
                {
                    DLog("Stage3 deliver job null");
                }

                EndJobWith(JobCondition.Succeeded);
            });
        }


        private static Toil InstantToil(Action action)
        {
            return new Toil
            {
                initAction = () => action(),
                defaultCompleteMode = ToilCompleteMode.Instant
            };
        }

        private static void TryEnqueueDoBill(Pawn pawn, Building bench)
        {
            CMW_BillJobStarter.TryEnqueueNextBillJob(pawn, bench, null, null);
        }
    }
}
