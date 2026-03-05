// PUAH_RegisterCompat.cs
// Optional compatibility: if PickUpAndHaul is installed, call CompHauledToInventory.RegisterHauledItem(Thing)
// so PUAH can keep track of what was hauled to inventory.

using System;
using System.Reflection;
using Verse;

namespace CrossMapWorkMVP
{
    public static class PUAH_RegisterCompat
    {
        private static bool _resolved;
        private static Type _tComp;
        private static MethodInfo _miRegister;

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;

            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string an = asm.GetName().Name ?? "";
                    if (an.IndexOf("PickUpAndHaul", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    _tComp = asm.GetType("PickUpAndHaul.CompHauledToInventory", throwOnError: false)
                         ?? asm.GetType("CompHauledToInventory", throwOnError: false);

                    if (_tComp == null) continue;

                    _miRegister = _tComp.GetMethod("RegisterHauledItem", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    return;
                }
            }
            catch { }
        }

        public static void TryRegisterHauledItem(Pawn pawn, Thing thing)
        {
            if (pawn == null || thing == null) return;
            Resolve();
            if (_tComp == null || _miRegister == null) return;

            try
            {
                var comps = pawn.AllComps;
                if (comps == null) return;

                for (int i = 0; i < comps.Count; i++)
                {
                    var c = comps[i];
                    if (c == null) continue;
                    if (_tComp.IsInstanceOfType(c))
                    {
                        _miRegister.Invoke(c, new object[] { thing });
                        return;
                    }
                }
            }
            catch { }
        }
    }
}
