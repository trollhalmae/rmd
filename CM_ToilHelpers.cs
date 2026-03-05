// CMW_ToilHelpers.cs
// Small helper methods to reduce JobDriver boilerplate.
// C# 7.3 compatible.

using System;
using Verse;
using Verse.AI;

namespace CrossMapWorkMVP
{
    internal static class CMW_ToilHelpers
    {
        /// <summary>
        /// Creates an instant toil that jumps to <paramref name="jumpTo"/> when <paramref name="condition"/> is true.
        /// We pass <paramref name="driver"/> explicitly to avoid relying on toil.actor / curDriver timing.
        /// </summary>
        public static Toil JumpIf(JobDriver driver, Toil jumpTo, Func<bool> condition)
        {
            var t = new Toil();
            t.initAction = () =>
            {
                bool ok = false;
                try { ok = condition != null && condition(); }
                catch { ok = false; }

                if (ok)
                {
                    try { driver.JumpToToil(jumpTo); }
                    catch { }
                }
            };
            t.defaultCompleteMode = ToilCompleteMode.Instant;
            return t;
        }

        /// <summary>
        /// Creates an instant toil.
        /// </summary>
        public static Toil Instant(Action action)
        {
            var t = new Toil();
            t.initAction = () =>
            {
                try { action?.Invoke(); }
                catch { }
            };
            t.defaultCompleteMode = ToilCompleteMode.Instant;
            return t;
        }
    }
}