using System;
using System.Collections.Generic;
using Verse;

namespace CrossMapWorkMVP
{
    public static class CrossMapLink
    {
        // 런타임 참조
        public static Map OutsideMap;
        public static Map InsideMap;

        // 세이브용 (Map.uniqueID)
        public static int OutsideMapId = -1;
        public static int InsideMapId = -1;


        // --- Legacy (manual portal cell) ---
        // 이전 버전(Class3/4 저장/디버그)과의 호환을 위해 남겨둠.
        // 자동 포탈(ThingDef 스캔) 로직에서는 기본적으로 사용하지 않음.
        public static IntVec3 OutsidePortalCell = IntVec3.Invalid;
        public static IntVec3 InsidePortalCell = IntVec3.Invalid;
        // --- Auto-portal 설정 (ThingDef.defName 기반) ---
        // 밖->안: Outside 맵에서 RVwithPD 주변 1칸(OccupiedRect 확장) 범위
        public const string OutsidePortalThingDefName = "RVwithPD";
        // 안->밖: Inside 맵에서 SimplePortal_Square
        public const string InsidePortalThingDefName = "SimplePortal_Square";

        // 캐시
        private static IntVec3 cachedOutsidePortalCell = IntVec3.Invalid;
        private static IntVec3 cachedInsidePortalCell = IntVec3.Invalid;
        private static int lastOutsideScanTick = -999999;
        private static int lastInsideScanTick = -999999;
        private const int PortalScanIntervalTicks = 300; // 5초 정도

        public static bool IsReady => OutsideMap != null && InsideMap != null && OutsideMap != InsideMap;


        // --- Auto link (no manual debug needed) ---
        // Rule:
        //  - OutsideMap = map that contains the camping car entrance (RVwithPD)
        //  - InsideMap  = map that contains the interior exit portal (SimplePortal_Square)
        // If the car moves and RVwithPD disappears from the current OutsideMap, the outside link is cleared automatically.
        // Same for InsideMap when the interior exit portal disappears.
        public static void AutoUpdateLinks()
        {
            try
            {
                // Find best candidates from currently loaded maps
                Map foundOutside = null;
                Map foundInside = null;

                List<Map> maps = Find.Maps;
                if (maps != null)
                {
                    for (int i = 0; i < maps.Count; i++)
                    {
                        Map m = maps[i];
                        if (m == null) continue;

                        if (foundOutside == null && MapHasThingDef(m, OutsidePortalThingDefName))
                            foundOutside = m;

                        if (foundInside == null && MapHasThingDef(m, InsidePortalThingDefName))
                            foundInside = m;

                        if (foundOutside != null && foundInside != null)
                            break;
                    }
                }

                // Clear stale links (vehicle moved away, portal removed, etc.)
                if (OutsideMap != null && !MapHasThingDef(OutsideMap, OutsidePortalThingDefName))
                {
                    OutsideMap = null;
                    OutsideMapId = -1;
                    InvalidatePortalCache();
                }

                if (InsideMap != null && !MapHasThingDef(InsideMap, InsidePortalThingDefName))
                {
                    InsideMap = null;
                    InsideMapId = -1;
                    InvalidatePortalCache();
                }

                // Apply newly found links (only if different)
                if (foundOutside != null && OutsideMap != foundOutside)
                    SetOutside(foundOutside);

                if (foundInside != null && InsideMap != foundInside)
                    SetInside(foundInside);

                // If links accidentally point to the same map, keep only the one that matches its marker.
                if (OutsideMap != null && InsideMap != null && OutsideMap == InsideMap)
                {
                    bool hasOutside = MapHasThingDef(OutsideMap, OutsidePortalThingDefName);
                    bool hasInside = MapHasThingDef(InsideMap, InsidePortalThingDefName);

                    if (hasOutside && !hasInside)
                    {
                        InsideMap = null;
                        InsideMapId = -1;
                    }
                    else if (hasInside && !hasOutside)
                    {
                        OutsideMap = null;
                        OutsideMapId = -1;
                    }
                    else
                    {
                        // ambiguous: clear both to avoid wrong hauling
                        Clear();
                    }
                }
            }
            catch
            {
                // never hard-fail
            }
        }

        private static bool MapHasThingDef(Map map, string defName)
        {
            if (map == null || string.IsNullOrEmpty(defName)) return false;
            List<Thing> all = map.listerThings?.AllThings;
            if (all == null) return false;

            for (int i = 0; i < all.Count; i++)
            {
                Thing t = all[i];
                if (t == null || t.Destroyed) continue;
                if (t.def == null) continue;
                if (t.def.defName == defName) return true;
            }
            return false;
        }

        public static void SetOutside(Map map)
        {
            OutsideMap = map;
            OutsideMapId = map?.uniqueID ?? -1;
            InvalidatePortalCache();
        }

        public static void SetInside(Map map)
        {
            InsideMap = map;
            InsideMapId = map?.uniqueID ?? -1;
            InvalidatePortalCache();
        }

        public static void Clear()
        {
            OutsideMap = null;
            InsideMap = null;
            OutsideMapId = -1;
            InsideMapId = -1;

            // legacy
            OutsidePortalCell = IntVec3.Invalid;
            InsidePortalCell = IntVec3.Invalid;

            InvalidatePortalCache();
        }

        public static void InvalidatePortalCache()
        {
            cachedOutsidePortalCell = IntVec3.Invalid;
            cachedInsidePortalCell = IntVec3.Invalid;
            lastOutsideScanTick = -999999;
            lastInsideScanTick = -999999;

            // legacy
            // (자동 포탈만 쓸 거면 굳이 초기화 안 해도 되지만, 세이브/디버그 혼동 방지)
            OutsidePortalCell = IntVec3.Invalid;
            InsidePortalCell = IntVec3.Invalid;
        }


        public static Map GetOther(Map current)
        {
            if (!IsReady) return null;
            if (current == OutsideMap) return InsideMap;
            if (current == InsideMap) return OutsideMap;
            return null;
        }

        /// <summary>
        /// 포탈 접근 셀 자동 결정.
        /// - OutsideMap: RVwithPD 오브젝트 OccupiedRect 확장(1칸) 중 standable 셀
        /// - InsideMap: SimplePortal_Square 주변에서 standable 셀 (우선 interactionCell)
        /// </summary>
        public static IntVec3 GetAutoPortalCell(Map map)
        {
            if (map == null) return IntVec3.Invalid;
            if (!IsReady) return IntVec3.Invalid;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;

            if (map == OutsideMap)
            {
                if (now - lastOutsideScanTick >= PortalScanIntervalTicks || !cachedOutsidePortalCell.IsValid)
                {
                    cachedOutsidePortalCell = ScanPortalCell(map, OutsidePortalThingDefName, expandOccupiedBy: 1, preferInteractionCell: false);
                    lastOutsideScanTick = now;
                }
                return cachedOutsidePortalCell;
            }

            if (map == InsideMap)
            {
                if (now - lastInsideScanTick >= PortalScanIntervalTicks || !cachedInsidePortalCell.IsValid)
                {
                    cachedInsidePortalCell = ScanPortalCell(map, InsidePortalThingDefName, expandOccupiedBy: 1, preferInteractionCell: true);
                    lastInsideScanTick = now;
                }
                return cachedInsidePortalCell;
            }

            return IntVec3.Invalid;
        }

        private static IntVec3 ScanPortalCell(Map map, string defName, int expandOccupiedBy, bool preferInteractionCell)
        {
            if (map == null || string.IsNullOrEmpty(defName)) return IntVec3.Invalid;

            // Scan all things - works even for mod defs without direct ThingDef refs.
            List<Thing> all = map.listerThings?.AllThings;
            if (all == null) return IntVec3.Invalid;

            Thing portalThing = null;

            // pick the first matching (or you can customize selection later)
            for (int i = 0; i < all.Count; i++)
            {
                Thing t = all[i];
                if (t == null || t.Destroyed) continue;
                if (t.def == null) continue;
                if (t.def.defName == defName)
                {
                    portalThing = t;
                    break;
                }
            }

            if (portalThing == null) return IntVec3.Invalid;

            // 1) Prefer interaction cell if requested and valid
            if (preferInteractionCell)
            {
                try
                {
                    IntVec3 ic = portalThing.InteractionCell;
                    if (ic.IsValid && ic.InBounds(map) && ic.Standable(map))
                        return ic;
                }
                catch { /* ignore */ }
            }

            // 2) Search within occupied rect expanded by N
            CellRect rect;
            try
            {
                rect = portalThing.OccupiedRect().ExpandedBy(expandOccupiedBy);
            }
            catch
            {
                rect = new CellRect(portalThing.Position.x, portalThing.Position.z, 1, 1).ExpandedBy(expandOccupiedBy);
            }

            IntVec3 best = IntVec3.Invalid;
            int bestDist = int.MaxValue;
            IntVec3 center = portalThing.Position;

            foreach (IntVec3 c in rect.Cells)
            {
                if (!c.InBounds(map)) continue;
                if (!c.Standable(map)) continue;

                int d = (c - center).LengthHorizontalSquared;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = c;
                }
            }

            return best;
        }
    }
}
