// CM_PUAHBridge_v2.cs
// CrossMapWorkMVP - Pick Up And Haul compatibility (v2)
//
// Problem:
// - When PUAH is active and we disable our cross-map hauling WorkGiver,
//   the old "deliver inventory" bridge only triggers AFTER a pawn is already carrying/inventory-loaded.
//   That means: nothing starts moving from outside->inside by itself.
//
// Solution (v2):
// - Keep the "PUAH ON => our normal cross-map haul WorkGiver OFF" rule (to avoid ping-pong),
//   BUT make the PUAH bridge itself a scanner WorkGiver that creates OUR cross-map hauling job (CMW_HaulAcrossMaps).
// - PUAH can still handle same-map haul batching; we only issue cross-map haul jobs.
// - This avoids relying on PUAH internals while still working when PUAH is enabled.
//
// Uses existing:
// - JobDef: CMW_HaulAcrossMaps (driverClass=CrossMapWorkMVP.JobDriver_CMW_HaulAcrossMaps)
// - WorkType: Hauling
// - Portal cells: CrossMapLink.GetAutoPortalCell()

using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{

    public static class CMW_ModCompat
    {
        // Pick Up And Haul packageId: Mehni.PickUpAndHaul
        public static bool IsPickUpAndHaulActive
        {
            get
            {
                try
                {
                    foreach (var m in ModsConfig.ActiveModsInLoadOrder)
                    {
                        if (m != null && m.PackageIdPlayerFacing == "Mehni.PickUpAndHaul")
                            return true;
                    }
                }
                catch { }
                return false;
            }
        }
    }

    public class WorkGiver_CMW_PUAH_CrossMapHaulToStorage : WorkGiver_Scanner
    {
        public override ThingRequest PotentialWorkThingRequest => ThingRequest.ForGroup(ThingRequestGroup.HaulableEver);
        public override PathEndMode PathEndMode => PathEndMode.ClosestTouch;

        // needs guard (keep your needs system responsive)
        private const float FoodBlock = 0.35f;
        private const float JoyBlock = 0.35f;
        private const float RestBlock = 0.30f;

        // spam guard
        private const int CooldownTicks = 180;
        private static readonly Dictionary<int, int> lastTryTickByPawn = new Dictionary<int, int>();

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            Map map = pawn.Map;
            if (map == null) yield break;

            List<Thing> things = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver);
            if (things == null) yield break;

            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t != null && t.Spawned && !t.Destroyed)
                    yield return t;
            }
        }

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            if (pawn == null || pawn.Map == null) return true;
            if (!CrossMapLink.IsReady) return true;

            // only active when PUAH is active
            if (!CMW_ModCompat.IsPickUpAndHaulActive) return true;

            if (pawn.workSettings == null) return true;
            if (!pawn.workSettings.WorkIsActive(WorkTypeDefOf.Hauling)) return true;

            if (IsNeedLow(pawn)) return true;

            // don't start if already carrying something
            if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null) return true;

            int now = Find.TickManager.TicksGame;
            int id = pawn.thingIDNumber;
            if (lastTryTickByPawn.TryGetValue(id, out int last) && now - last < CooldownTicks) return true;

            // don't fight portal/haul jobs
            if (pawn.CurJob != null && pawn.CurJob.def != null)
            {
                if (pawn.CurJob.def == CMW_JobDefOf.CMW_UsePortal) return true;
                if (CMW_JobDefOf2.CMW_HaulAcrossMaps != null && pawn.CurJob.def == CMW_JobDefOf2.CMW_HaulAcrossMaps) return true;
            }

            return false;
        }

        private static bool IsNeedLow(Pawn pawn)
        {
            try
            {
                if (pawn.needs == null) return false;

                var food = pawn.needs.food;
                var joy = pawn.needs.joy;
                var rest = pawn.needs.rest;

                if (food != null && food.CurLevelPercentage <= FoodBlock) return true;
                if (joy != null && joy.CurLevelPercentage <= JoyBlock) return true;
                if (rest != null && rest.CurLevelPercentage <= RestBlock) return true;
            }
            catch { }
            return false;
        }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (pawn == null || t == null) return false;
            if (!CrossMapLink.IsReady) return false;
            if (CMW_JobDefOf2.CMW_HaulAcrossMaps == null) return false;

            lastTryTickByPawn[pawn.thingIDNumber] = Find.TickManager.TicksGame;

            if (pawn.Map == null || t.Map != pawn.Map) return false;
            if (!t.def.EverHaulable) return false;
            if (t.IsForbidden(pawn)) return false;
            if (!pawn.CanReserve(t, 1, -1, null, forced)) return false;
            if (!pawn.CanReach(t, PathEndMode.ClosestTouch, Danger.Some)) return false;

            if (StoreUtility.IsInValidStorage(t)) return false;

            if (!TryChooseHub(t, out Map hubMap)) return false;
            if (hubMap == pawn.Map) return false; // only cross-map

            // portal cells ok
            IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
            IntVec3 arrival = CrossMapLink.GetAutoPortalCell(hubMap);
            if (!approach.IsValid || !arrival.IsValid) return false;
            if (!approach.Standable(pawn.Map) || !arrival.Standable(hubMap)) return false;

            return true;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (!TryChooseHub(t, out Map hubMap)) return null;
            if (hubMap == null || hubMap == pawn.Map) return null;

            IntVec3 approach = CrossMapLink.GetAutoPortalCell(pawn.Map);
            if (!approach.IsValid || !approach.InBounds(pawn.Map) || !approach.Standable(pawn.Map))
                return null;

            int carryCount = t.stackCount;
            if (carryCount < 1) carryCount = 1;

            Job job = JobMaker.MakeJob(CMW_JobDefOf2.CMW_HaulAcrossMaps, t, approach);
            job.count = carryCount;
            job.expiryInterval = 2000;
            job.checkOverrideOnExpire = true;
            return job;
        }

        // Hub rule: Outside first, else Inside (existence-only)

        // choose hub by best storage priority; tie -> outside
        private static bool TryChooseHub(Thing t, out Map hubMap)
        {
            hubMap = null;

            Map inside = CrossMapLink.InsideMap;
            Map outside = CrossMapLink.OutsideMap;
            if (inside == null || outside == null) return false;

            StoragePriority outPrio = GetBestStoragePriorityOnMap_ExistenceOnly(t, outside);
            StoragePriority inPrio = GetBestStoragePriorityOnMap_ExistenceOnly(t, inside);

            if (outPrio == StoragePriority.Unstored && inPrio == StoragePriority.Unstored)
                return false;

            // outside default when equal
            hubMap = (outPrio >= inPrio) ? outside : inside;
            return true;
        }

        // Existence-only: best storage priority for this item on the map.
        // Intentionally ignores pawn reachability because cross-map hauling uses teleport.
        private static StoragePriority GetBestStoragePriorityOnMap_ExistenceOnly(Thing t, Map map)
        {
            if (t == null || map == null) return StoragePriority.Unstored;

            var groups = map.haulDestinationManager?.AllGroupsListForReading;
            if (groups == null) return StoragePriority.Unstored;

            StoragePriority best = StoragePriority.Unstored;

            for (int i = 0; i < groups.Count; i++)
            {
                SlotGroup sg = groups[i];
                if (sg == null) continue;

                StorageSettings s = sg.Settings;
                if (s == null || !s.AllowedToAccept(t)) continue;

                var cells = sg.CellsList;
                if (cells == null) continue;

                bool hasAnyValidCell = false;
                for (int c = 0; c < cells.Count; c++)
                {
                    IntVec3 cell = cells[c];
                    if (!cell.InBounds(map)) continue;
                    if (!cell.Standable(map)) continue;
                    if (cell.Fogged(map)) continue;

                    hasAnyValidCell = true;
                    break;
                }

                if (!hasAnyValidCell) continue;

                if (s.Priority > best)
                    best = s.Priority;
            }

            return best;
        }

    }
}
