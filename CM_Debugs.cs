using LudeonTK;
using System;
using System.Collections.Generic;
using Verse;

namespace CrossMapWorkMVP
{
    public static class DebugActions_CrossMap
    {
        [DebugAction("CrossMapWorkMVP", "Set Outside Map", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        public static void SetOutside()
        {
            CrossMapLink.SetOutside(Find.CurrentMap);
            Log.Message($"[CrossMapWorkMVP] Outside map set: id={Find.CurrentMap.uniqueID}");
        }

        [DebugAction("CrossMapWorkMVP", "Set Inside Map", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        public static void SetInside()
        {
            CrossMapLink.SetInside(Find.CurrentMap);
            Log.Message($"[CrossMapWorkMVP] Inside map set: id={Find.CurrentMap.uniqueID}");
        }

        // --- ToolMap: click a cell on map ---
        [DebugAction("CrossMapWorkMVP", "Set Outside Portal Cell (tool)", allowedGameStates = AllowedGameStates.PlayingOnMap, actionType = DebugActionType.ToolMap)]
        public static void SetOutsidePortalCell()
        {
            var c = UI.MouseCell();
            CrossMapLink.OutsidePortalCell = c;
            Log.Message($"[CrossMapWorkMVP] Outside portal cell set: {c} (mapId={Find.CurrentMap.uniqueID})");
        }

        [DebugAction("CrossMapWorkMVP", "Set Inside Portal Cell (tool)", allowedGameStates = AllowedGameStates.PlayingOnMap, actionType = DebugActionType.ToolMap)]
        public static void SetInsidePortalCell()
        {
            var c = UI.MouseCell();
            CrossMapLink.InsidePortalCell = c;
            Log.Message($"[CrossMapWorkMVP] Inside portal cell set: {c} (mapId={Find.CurrentMap.uniqueID})");
        }

        [DebugAction("CrossMapWorkMVP", "Clear Map Link", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        public static void Clear()
        {
            CrossMapLink.Clear();
            Log.Message("[CrossMapWorkMVP] Link cleared.");
        }
    }
        /// <summary>
        /// Spam-throttled logger for CrossMapWorkMVP.
        /// </summary>
        public static class CMW_DebugLog
        {
            // DevMode일 때만 켜고 싶으면 true 대신 Prefs.DevMode로 바꾸면 됨.
            public static bool Enabled = true;

            // 같은 키는 intervalTicks 동안 1번만 출력
            private static readonly Dictionary<int, int> _nextTickByKey = new Dictionary<int, int>(512);

            public static void MsgThrottled(string msg, int intervalTicks = 120)
            {
                if (!Enabled) return;
                int key = msg.GetHashCode();
                int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;

                int next;
                if (_nextTickByKey.TryGetValue(key, out next) && now < next) return;

                _nextTickByKey[key] = now + Math.Max(10, intervalTicks);
                Log.Message(msg);
            }

            public static void WarnThrottled(string msg, int intervalTicks = 180)
            {
                if (!Enabled) return;
                int key = (msg.GetHashCode() * 397) ^ 0x5f3759df;
                int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;

                int next;
                if (_nextTickByKey.TryGetValue(key, out next) && now < next) return;

                _nextTickByKey[key] = now + Math.Max(10, intervalTicks);
                Log.Warning(msg);
            }

            public static string PawnTag(Pawn p)
            {
                if (p == null) return "pawn=null";
                string mapId = p.Map != null ? p.Map.uniqueID.ToString() : "null";
                return $"{p.LabelShort}(id={p.thingIDNumber},map={mapId})";
            }

            public static string ThingTag(Thing t)
            {
                if (t == null) return "thing=null";
                string mapId = t.Map != null ? t.Map.uniqueID.ToString() : "null";
                string pos = t.Spawned ? t.Position.ToString() : "(unspawned)";
                string hold = "hold=null";
                try
                {
                    if (t.holdingOwner != null) hold = "holdingOwner!=null";
                    else if (t.ParentHolder != null && !(t.ParentHolder is Map)) hold = "parentHolder!=Map";
                    else hold = "onMap";
                }
                catch { }
                return $"{t.def.defName}(stack={t.stackCount},pos={pos},map={mapId},{hold})";
            }

            /// <summary>
            /// 핵심: HasJobOnThing에서 false 직전에 찍는 한 줄
            /// </summary>
            public static void HasJobReject(Pawn pawn, Thing t, string reason, string extra = null, int intervalTicks = 120)
            {
                if (!Enabled) return;
                string msg = $"[CMW][HasJobReject] {reason} pawn={PawnTag(pawn)} thing={ThingTag(t)}" +
                             (string.IsNullOrEmpty(extra) ? "" : $" extra=({extra})");
                MsgThrottled(msg, intervalTicks);
            }

            public static void JobMade(Pawn pawn, Thing root, Map hubMap, IntVec3 approach, IntVec3 arrival, int qCount)
            {
                if (!Enabled) return;
                string hubId = hubMap != null ? hubMap.uniqueID.ToString() : "null";
                MsgThrottled($"[CMW][JobMade] pawn={PawnTag(pawn)} root={ThingTag(root)} hubMap={hubId} approach={approach} arrival={arrival} queue={qCount}", 60);
            }

            public static void Stage(Pawn pawn, string stage, string extra = null, int intervalTicks = 90)
            {
                if (!Enabled) return;
                string msg = $"[CMW][Stage] {stage} pawn={PawnTag(pawn)}" + (string.IsNullOrEmpty(extra) ? "" : $" extra=({extra})");
                MsgThrottled(msg, intervalTicks);
            }

            public static void StageFail(Pawn pawn, string stage, string fail, string extra = null, int intervalTicks = 120)
            {
                if (!Enabled) return;
                string msg = $"[CMW][Fail] {stage}:{fail} pawn={PawnTag(pawn)}" + (string.IsNullOrEmpty(extra) ? "" : $" extra=({extra})");
                WarnThrottled(msg, intervalTicks);
            }
        }
    }