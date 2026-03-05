// CMW_BillUtil.cs
// Shared helper for bill scanning & ingredient matching across maps.
// C# 7.3 compatible.

using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace CrossMapWorkMVP
{
    internal static class CMW_BillUtil
    {
        public static bool MapHasUsableColonistPawn(Map map)
        {
            try
            {
                List<Pawn> pawns = map?.mapPawns?.FreeColonistsSpawned;
                if (pawns == null) return false;

                for (int i = 0; i < pawns.Count; i++)
                {
                    Pawn p = pawns[i];
                    if (p == null) continue;
                    if (p.Dead || p.Downed) continue;
                    if (p.InMentalState) continue;
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static bool MapHasActiveBill(Map map)
        {
            if (map == null) return false;
            try
            {
                List<Thing> buildings = map.listerThings?.ThingsInGroup(ThingRequestGroup.BuildingArtificial);
                if (buildings == null) return false;

                for (int i = 0; i < buildings.Count; i++)
                {
                    Building b = buildings[i] as Building;
                    if (b == null) continue;

                    IBillGiver giver = b as IBillGiver;
                    if (giver == null) continue;

                    BillStack stack = giver.BillStack;
                    if (stack == null) continue;

                    List<Bill> bills = stack.Bills;
                    if (bills == null) continue;

                    for (int j = 0; j < bills.Count; j++)
                    {
                        Bill bill = bills[j];
                        if (bill == null) continue;
                        if (bill.suspended) continue;
                        if (!bill.ShouldDoNow()) continue;
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        public static bool IsOnPlayerSlotGroup(Map map, IntVec3 pos)
        {
            try { return map?.haulDestinationManager?.SlotGroupAt(pos) != null; }
            catch { return false; }
        }

        /// <summary>
        /// map에 "플레이어 슬롯그룹(저장구역)"이 하나라도 존재하는지.
        /// </summary>
        public static bool HasAnyPlayerSlotGroup(Map map)
        {
            try
            {
                var mgr = map?.haulDestinationManager;
                if (mgr == null) return false;

                // AllGroupsListInPriorityOrder는 RimWorld에서 흔히 쓰는 리스트
                var list = mgr.AllGroupsListInPriorityOrder;
                return list != null && list.Count > 0;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// ✅ Bill/재료 스캔에서 "소스 재료로 인정할 Thing"인지.
        /// - 저장구역이 존재하면: 기존처럼 SlotGroup 위만 인정 (안전)
        /// - 저장구역이 없으면: 포탈 근처 반경(fallbackRadius) 또는 HomeArea 안이면 인정 (저장소 없어도 동작)
        /// </summary>
        public static bool IsValidBillSourceThing(Map map, Thing t, int fallbackRadius = 30)
        {
            if (map == null || t == null) return false;
            if (t.Destroyed || !t.Spawned) return false;
            if (!t.def.EverHaulable) return false;

            // Corpse/Chunk 같은 건 여기서 바로 제외(원치 않는 후보 방지)
            try
            {
                if (t is Corpse) return false;
                if (t.def?.thingCategories != null && t.def.thingCategories.Contains(ThingCategoryDefOf.Chunks)) return false;
            }
            catch { }

            bool hasSlots = HasAnyPlayerSlotGroup(map);

            // 저장구역이 있으면: SlotGroup 위만
            if (hasSlots)
                return IsOnPlayerSlotGroup(map, t.Position);

            // 저장구역이 없으면: 포탈 근처/홈영역이면 OK
            try
            {
                // HomeArea
                if (map.areaManager != null && map.areaManager.Home != null)
                {
                    if (map.areaManager.Home[t.Position]) return true;
                }
            }
            catch { }

            try
            {
                IntVec3 portal = CrossMapLink.GetAutoPortalCell(map);
                if (portal.IsValid)
                {
                    int r2 = fallbackRadius * fallbackRadius;
                    if ((t.Position - portal).LengthHorizontalSquared <= r2) return true;
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// Bill filter AND recipe ingredient filter must allow the def.
        /// </summary>
        public static bool BillWantsDef(Bill bill, ThingDef def)
        {
            if (bill == null || def == null) return false;
            if (bill.recipe == null) return false;

            ThingFilter billFilter = bill.ingredientFilter;
            if (billFilter != null && !billFilter.Allows(def)) return false;

            var ings = bill.recipe.ingredients;
            if (ings == null) return false;

            for (int k = 0; k < ings.Count; k++)
            {
                IngredientCount ing = ings[k];
                if (ing == null) continue;

                ThingFilter rf = ing.filter;
                if (rf == null) continue;

                if (rf.Allows(def)) return true;
            }

            return false;
        }

        public static bool TryFindBenchRequestingDef(Map billMap, ThingDef def, int maxBillScan, out Building bench)
        {
            bench = null;
            if (billMap == null || def == null) return false;

            int scanned = 0;

            try
            {
                List<Thing> benches = billMap.listerThings?.ThingsInGroup(ThingRequestGroup.BuildingArtificial);
                if (benches == null) return false;

                for (int i = 0; i < benches.Count; i++)
                {
                    Building b = benches[i] as Building;
                    if (b == null) continue;

                    IBillGiver giver = b as IBillGiver;
                    if (giver == null) continue;

                    BillStack stack = giver.BillStack;
                    if (stack == null) continue;

                    List<Bill> bills = stack.Bills;
                    if (bills == null || bills.Count == 0) continue;

                    for (int j = 0; j < bills.Count; j++)
                    {
                        Bill bill = bills[j];
                        if (bill == null) continue;
                        if (bill.suspended) continue;
                        if (!bill.ShouldDoNow()) continue;

                        if (BillWantsDef(bill, def))
                        {
                            bench = b;
                            return true;
                        }

                        scanned++;
                        if (scanned > maxBillScan) return false;
                    }
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// billMap(=Bill이 있는 맵)의 활성 Bill들이 요구하는 재료 후보가,
        /// sourceMap(=현재 폰이 있는 맵)에서 "소스로 인정되는 범위"에 존재하면 true.
        /// -> 이 경우는 GoToBillsMap(직접 이동)보다 BillHaul(배송)이 먼저 돌아야 함.
        /// </summary>
        public static bool SourceMapHasBillIngredients(Map billMap, Map sourceMap, int maxBillScan = 200, int maxSourceScan = 260)
        {
            if (billMap == null || sourceMap == null) return false;
            if (!MapHasActiveBill(billMap)) return false;

            List<Thing> src = null;
            try { src = sourceMap.listerThings?.ThingsInGroup(ThingRequestGroup.HaulableEver); }
            catch { src = null; }

            if (src == null || src.Count == 0) return false;

            int scanned = 0;
            for (int i = 0; i < src.Count && scanned < maxSourceScan; i++)
            {
                Thing t = src[i];
                if (t == null || t.Destroyed) continue;
                if (!t.Spawned) continue;
                if (!t.def.EverHaulable) continue;

                // ✅ 변경: SlotGroup 고정 → 저장구역 없으면 포탈 근처/홈영역도 인정
                if (!IsValidBillSourceThing(sourceMap, t, fallbackRadius: 30)) continue;

                scanned++;

                Building bench;
                if (TryFindBenchRequestingDef(billMap, t.def, maxBillScan, out bench))
                    return true;
            }

            return false;
        }
    }
}