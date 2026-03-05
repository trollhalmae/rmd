// CMW_BillDeliveryGuard.cs
// Prevent "bill-delivered" materials from being immediately hauled away to storage.
// C# 7.3 compatible.

using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace CrossMapWorkMVP
{
    public static class CMW_BillDeliveryGuard
    {
        private struct GuardEntry
        {
            public int mapId;
            public IntVec3 benchPos;
            public int radius;
            public int expireTick;
        }

        // thingIDNumber -> guard entry
        private static readonly Dictionary<int, GuardEntry> _guards = new Dictionary<int, GuardEntry>(512);

        // throttle cleanup
        private static int _nextCleanupTick = 0;

        /// <summary>
        /// Register a thing as "bill delivered near bench". While guarded, haul-to-storage should ignore it.
        /// </summary>
        public static void Register(Thing t, Map map, IntVec3 benchPos, int ttlTicks = 3000, int radius = 10)
        {
            if (t == null || t.Destroyed) return;
            if (map == null) return;
            if (!t.Spawned || t.Map != map) return;
            if (!benchPos.IsValid) return;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (ttlTicks < 60) ttlTicks = 60;
            if (radius < 2) radius = 2;

            _guards[t.thingIDNumber] = new GuardEntry
            {
                mapId = map.uniqueID,
                benchPos = benchPos,
                radius = radius,
                expireTick = now + ttlTicks
            };

            TryCleanup(now);
        }

        /// <summary>
        /// True if the thing should be ignored by haul-to-storage (guard active, near bench, not expired).
        /// </summary>
        public static bool ShouldIgnoreHaulToStorage(Thing t)
        {
            if (t == null || t.Destroyed || !t.Spawned || t.Map == null) return false;

            int id = t.thingIDNumber;
            GuardEntry e;
            if (!_guards.TryGetValue(id, out e)) return false;

            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (now > e.expireTick)
            {
                _guards.Remove(id);
                return false;
            }

            if (t.Map.uniqueID != e.mapId)
            {
                _guards.Remove(id);
                return false;
            }

            // keep guarded only near bench area
            int r2 = e.radius * e.radius;
            if ((t.Position - e.benchPos).LengthHorizontalSquared > r2)
            {
                // moved away from bench area => allow storage hauling again
                _guards.Remove(id);
                return false;
            }

            return true;
        }

        private static void TryCleanup(int now)
        {
            if (now < _nextCleanupTick) return;
            _nextCleanupTick = now + 2500;

            // lazy cleanup: remove expired
            if (_guards.Count == 0) return;

            // avoid iterator invalidation
            List<int> dead = null;

            foreach (var kv in _guards)
            {
                if (now > kv.Value.expireTick)
                {
                    if (dead == null) dead = new List<int>();
                    dead.Add(kv.Key);
                }
            }

            if (dead != null)
            {
                for (int i = 0; i < dead.Count; i++)
                    _guards.Remove(dead[i]);
            }
        }
    }
}