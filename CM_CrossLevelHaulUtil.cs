// CMW_CrossLevelHaulUtil.cs
// Cross-map hauling helpers extracted from CM_CrosslevelHaul.cs
// C# 7.3 compatible.

using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    internal static class CMW_CrossLevelHaulUtil
    {
        // -------------------- Bill drop cell --------------------
        public static IntVec3 FindBillDropCellNearBench(Building bench, Pawn pawn)
        {
            if (bench == null || bench.DestroyedOrNull() || pawn == null) return IntVec3.Invalid;
            Map map = bench.Map;
            if (map == null) return IntVec3.Invalid;

            // Prefer a standable cell near the bench. Avoid always using InteractionCell (can be blocked),
            // because it may cause fallback placement near the pawn (often near the portal).
            IntVec3 center = bench.Position;
            if (center.IsValid && center.InBounds(map) && center.Standable(map))
                return center;

            // If bench tile isn't standable (rare for buildings), search nearby.
            try
            {
                IntVec3 found;
                if (CellFinder.TryFindRandomCellNear(center, map, 8,
                    c => c.InBounds(map) && c.Standable(map), out found))
                {
                    return found;
                }
            }
            catch { }

            // Fallbacks
            try
            {
                IntVec3 ic = bench.InteractionCell;
                if (ic.IsValid && ic.InBounds(map) && ic.Standable(map)) return ic;
            }
            catch { }

            return pawn.Position;
        }

        // -------------------- Dest map resolve --------------------
        public static Map ResolveMapById(int id)
        {
            if (id < 0) return null;
            try
            {
                List<Map> maps = Find.Maps;
                for (int i = 0; i < maps.Count; i++)
                {
                    Map m = maps[i];
                    if (m != null && m.uniqueID == id) return m;
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Prefer choosing destination from job.targetC (hub portal cell).
        /// This prevents BillHaul from being misrouted by storage priority logic.
        /// </summary>
        public static Map ResolveDestMapFromJobTargetC(Job job)
        {
            try
            {
                if (job == null) return null;

                IntVec3 c = job.targetC.Cell;
                if (!c.IsValid) return null;

                Map outside = CrossMapLink.OutsideMap;
                Map inside = CrossMapLink.InsideMap;
                if (outside == null || inside == null) return null;

                IntVec3 outPortal = CrossMapLink.GetAutoPortalCell(outside);
                IntVec3 inPortal = CrossMapLink.GetAutoPortalCell(inside);

                // exact / near match (<=2 tiles)
                if (outPortal.IsValid && (c == outPortal || (c - outPortal).LengthHorizontalSquared <= 4)) return outside;
                if (inPortal.IsValid && (c == inPortal || (c - inPortal).LengthHorizontalSquared <= 4)) return inside;
            }
            catch { }

            return null;
        }

        public static Map ChooseHubMapForAnyHauled(Pawn pawn)
        {
            try
            {
                if (pawn == null) return null;

                if (pawn.inventory != null && pawn.inventory.innerContainer != null && pawn.inventory.innerContainer.Count > 0)
                    return ChooseHubMapForThing(pawn.inventory.innerContainer[0]);

                if (pawn.carryTracker != null && pawn.carryTracker.CarriedThing != null)
                    return ChooseHubMapForThing(pawn.carryTracker.CarriedThing);
            }
            catch { }

            return null;
        }

        public static Map ComputeDestMapFromJobTargetsFallback(Pawn pawn, Job job)
        {
            Map inside = CrossMapLink.InsideMap;
            Map outside = CrossMapLink.OutsideMap;
            if (inside == null || outside == null) return null;

            Thing sample = null;
            try
            {
                if (job != null && job.targetQueueA != null && job.targetQueueA.Count > 0)
                    sample = job.targetQueueA[0].Thing;
                if (sample == null && job != null)
                    sample = job.targetA.Thing;
            }
            catch { sample = null; }

            if (sample == null)
                return pawn != null && pawn.Map == inside ? outside : inside;

            StoragePriority outPrio = BestPriorityForThingOnMap(sample, outside);
            StoragePriority inPrio = BestPriorityForThingOnMap(sample, inside);

            if (outPrio == StoragePriority.Unstored && inPrio == StoragePriority.Unstored)
                return pawn != null && pawn.Map == inside ? outside : inside;

            return outPrio >= inPrio ? outside : inside;
        }

        private static Map ChooseHubMapForThing(Thing t)
        {
            Map inside = CrossMapLink.InsideMap;
            Map outside = CrossMapLink.OutsideMap;
            if (inside == null || outside == null) return null;

            StoragePriority outPrio = BestPriorityForThingOnMap(t, outside);
            StoragePriority inPrio = BestPriorityForThingOnMap(t, inside);

            if (outPrio == StoragePriority.Unstored && inPrio == StoragePriority.Unstored)
                return null;

            return outPrio >= inPrio ? outside : inside;
        }

        public static StoragePriority BestPriorityForThingOnMap(Thing t, Map map)
        {
            if (t == null || map == null) return StoragePriority.Unstored;

            HaulDestinationManager hdm = map.haulDestinationManager;
            if (hdm == null) return StoragePriority.Unstored;

            List<SlotGroup> groups = hdm.AllGroupsListForReading;
            if (groups == null) return StoragePriority.Unstored;

            StoragePriority best = StoragePriority.Unstored;
            for (int i = 0; i < groups.Count; i++)
            {
                SlotGroup g = groups[i];
                if (g == null) continue;
                StorageSettings s = g.Settings;
                if (s == null) continue;
                if (!s.AllowedToAccept(t)) continue;

                List<IntVec3> cells = g.CellsList;
                if (cells == null || cells.Count == 0) continue;

                StoragePriority p = s.Priority;
                if (p > best) best = p;
            }

            return best;
        }

        // -------------------- Inventory helpers --------------------
        public static bool TryMoveToInventory(Pawn pawn, Thing thing)
        {
            try
            {
                if (pawn == null || thing == null) return false;
                if (pawn.inventory == null || pawn.inventory.innerContainer == null) return false;

                ThingOwner inv = pawn.inventory.innerContainer;
                if (inv.Contains(thing)) return true;

                ThingOwner carry = null;
                try { carry = pawn.carryTracker != null ? pawn.carryTracker.innerContainer : null; }
                catch { carry = null; }

                if (carry != null && carry.Contains(thing))
                {
                    int moved = 0;
                    try { moved = carry.TryTransferToContainer(thing, inv, thing.stackCount); }
                    catch { moved = 0; }
                    return moved > 0 && inv.Contains(thing);
                }

                return false;
            }
            catch { return false; }
        }

        public static bool TryRemoveFromInventory(Pawn pawn, Thing thing)
        {
            try
            {
                if (pawn == null || thing == null) return false;
                if (pawn.inventory == null || pawn.inventory.innerContainer == null) return false;

                if (pawn.inventory.innerContainer.Contains(thing))
                {
                    pawn.inventory.innerContainer.Remove(thing);
                    return true;
                }

                return false;
            }
            catch { return false; }
        }

        // -------------------- Carry start compat --------------------
        private static MethodInfo miTryStartCarry;
        private static int miTryStartCarryParamCount;

        public static bool TryStartCarryCompat(Pawn pawn, Thing thing, int count)
        {
            if (pawn == null || thing == null) return false;
            if (pawn.carryTracker == null) return false;

            try
            {
                ResolveTryStartCarry();
                if (miTryStartCarry == null) return false;

                if (count < 1) count = 1;
                if (count > thing.stackCount) count = thing.stackCount;

                // 이미 다른 컨테이너(holdingOwner)에 들어있는 것처럼 남아있는 케이스 선처리:
                // holdingOwner -> carryTracker.innerContainer로 Transfer 시도 (가장 안전)
                try
                {
                    ThingOwner owner = null;
                    try { owner = thing.holdingOwner; } catch { owner = null; }

                    if (owner != null)
                    {
                        ThingOwner carryCont = null;
                        try { carryCont = pawn.carryTracker != null ? pawn.carryTracker.innerContainer : null; } catch { carryCont = null; }

                        if (carryCont != null)
                        {
                            int moved = 0;
                            try { moved = owner.TryTransferToContainer(thing, carryCont, count); }
                            catch { moved = 0; }

                            if (moved > 0)
                                return true;
                        }

                        // Transfer 실패 시 최후의 수단: Remove 시도
                        try { if (owner.Contains(thing)) owner.Remove(thing); } catch { }
                    }
                }
                catch { }

                // 이미 뭔가 들고 있으면 여기선 실패 처리(위쪽 로직이 루프 방지에 도움됨)
                try
                {
                    if (pawn.carryTracker.CarriedThing != null)
                        return false;
                }
                catch { }

                object tracker = pawn.carryTracker;
                object ret = null;

                if (miTryStartCarryParamCount == 1)
                    ret = miTryStartCarry.Invoke(tracker, new object[] { thing });
                else if (miTryStartCarryParamCount == 2)
                    ret = miTryStartCarry.Invoke(tracker, new object[] { thing, count });
                else if (miTryStartCarryParamCount == 3)
                    ret = miTryStartCarry.Invoke(tracker, new object[] { thing, count, false });
                else
                    ret = miTryStartCarry.Invoke(tracker, new object[] { thing, count, false, false });

                // int/bool 둘 다 처리
                if (ret is bool) return (bool)ret;
                if (ret is int) return (int)ret > 0;
            }
            catch { }

            return false;
        }

        private static void ResolveTryStartCarry()
        {
            if (miTryStartCarry != null) return;

            try
            {
                Type t = typeof(Pawn_CarryTracker);
                BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                MethodInfo[] ms = t.GetMethods(f);

                MethodInfo best = null;
                int bestScore = -1;
                int bestParams = 0;

                for (int i = 0; i < ms.Length; i++)
                {
                    MethodInfo m = ms[i];
                    if (m == null) continue;
                    if (m.Name != "TryStartCarry") continue;
                    if (m.ReturnType != typeof(bool)) continue;

                    ParameterInfo[] ps = m.GetParameters();
                    if (ps == null || ps.Length < 1) continue;
                    if (ps[0].ParameterType != typeof(Thing)) continue;

                    int score;
                    if (ps.Length == 2 && ps[1].ParameterType == typeof(int)) score = 10;
                    else if (ps.Length == 1) score = 9;
                    else score = 8;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = m;
                        bestParams = ps.Length;
                    }
                }

                miTryStartCarry = best;
                miTryStartCarryParamCount = bestParams;
            }
            catch
            {
                miTryStartCarry = null;
                miTryStartCarryParamCount = 0;
            }
        }

        // -------------------- TryDropCarriedThing compat --------------------
        private static MethodInfo miTryDropCarried;
        private static int miTryDropCarriedParamCount;

        public static bool TryDropCarriedThingCompat(Pawn pawn, IntVec3 cell, ThingPlaceMode mode, out Thing dropped)
        {
            dropped = null;
            if (pawn == null || pawn.carryTracker == null) return false;

            Pawn_CarryTracker tracker = pawn.carryTracker;

            try
            {
                // direct call if matches signature
                if (tracker.TryDropCarriedThing(cell, mode, out dropped))
                    return true;
            }
            catch { }

            try
            {
                ResolveTryDropCarried();
                if (miTryDropCarried == null) return false;

                if (miTryDropCarriedParamCount == 3)
                {
                    object[] args = new object[] { cell, mode, null };
                    object ret = miTryDropCarried.Invoke(tracker, args);
                    dropped = args[2] as Thing;
                    return ret is bool && (bool)ret;
                }

                if (miTryDropCarriedParamCount == 4)
                {
                    object[] args = new object[] { cell, mode, null, null };
                    object ret = miTryDropCarried.Invoke(tracker, args);
                    dropped = args[2] as Thing;
                    return ret is bool && (bool)ret;
                }

                // fallback: 5 args variant
                {
                    object outThing = null;
                    object[] args = new object[] { cell, mode, outThing, null, null };
                    object ret = miTryDropCarried.Invoke(tracker, args);
                    dropped = args[2] as Thing;
                    return ret is bool && (bool)ret;
                }
            }
            catch { }

            return false;
        }

        public static void TryReleaseFromAnyOwner(Thing t)
        {
            if (t == null) return;
            try
            {
                // VIF/PD 계열에서 Spawned==true인데 holdingOwner가 남아있는 케이스가 있음
                // 이 상태면 carryTracker(ThingOwner)에 넣을 때 "already in another container"로 실패함.
                ThingOwner owner = null;
                try { owner = t.holdingOwner; } catch { owner = null; }

                if (owner != null)
                {
                    try { owner.Remove(t); } catch { }
                }
            }
            catch { }
        }

        private static void ResolveTryDropCarried()
        {
            if (miTryDropCarried != null) return;

            try
            {
                Type t = typeof(Pawn_CarryTracker);
                BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                MethodInfo[] ms = t.GetMethods(f);

                MethodInfo best = null;
                int bestScore = -1;
                int bestParams = 0;

                for (int i = 0; i < ms.Length; i++)
                {
                    MethodInfo m = ms[i];
                    if (m == null) continue;
                    if (m.Name != "TryDropCarriedThing") continue;
                    if (m.ReturnType != typeof(bool)) continue;

                    ParameterInfo[] ps = m.GetParameters();
                    if (ps == null || ps.Length < 3) continue;
                    if (ps[0].ParameterType != typeof(IntVec3)) continue;
                    if (ps[1].ParameterType != typeof(ThingPlaceMode)) continue;
                    if (!ps[2].IsOut) continue;

                    int score;
                    if (ps.Length == 3) score = 10;
                    else if (ps.Length == 4) score = 9;
                    else score = 8;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = m;
                        bestParams = ps.Length;
                    }
                }

                miTryDropCarried = best;
                miTryDropCarriedParamCount = bestParams;
            }
            catch
            {
                miTryDropCarried = null;
                miTryDropCarriedParamCount = 0;
            }
        }

        // -------------------- Teleport helper --------------------
        public static void TeleportPawn(Pawn pawn, Map destMap, IntVec3 destCell)
        {
            if (pawn == null || destMap == null) return;

            try
            {
                CrossMapWorkMVP.CMW_TeleportCooldown.MarkTeleportNow(pawn);
            }
            catch { }

            try
            {
                if (pawn.Spawned) pawn.DeSpawn();
            }
            catch { }

            try
            {
                GenSpawn.Spawn(pawn, destCell, destMap, WipeMode.Vanish);
                return;
            }
            catch
            {
            }

            try
            {
                IntVec3 near = CellFinder.StandableCellNear(destCell, destMap, 6f);
                GenSpawn.Spawn(pawn, near, destMap, WipeMode.Vanish);
            }
            catch
            {
            }
        }
    }
}