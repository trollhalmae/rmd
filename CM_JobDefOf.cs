// CMW_JobDefOf2.cs
// Separate DefOf holder to avoid CS0103 when files are reorganized.
// RimWorld 1.6 / C# 7.3 compatible

using RimWorld;
using Verse;

namespace CrossMapWorkMVP
{
    [DefOf]
    public static class CMW_JobDefOf2
    {
        public static JobDef CMW_HaulAcrossMaps;

        // Teleport-only helper job: sends a pawn to the linked map (typically Outside->Inside)
        public static JobDef CMW_GoToLinkedMap;

        static CMW_JobDefOf2()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(CMW_JobDefOf2));
        }
    }
}
