using RimWorld;
using Verse;

namespace CrossMapWorkMVP
{
    [DefOf]
    public static class CMW_JobDefOf2
    {
        public static JobDef CMW_HaulAcrossMaps;
        public static JobDef CMW_GoToLinkedMap;
        public static JobDef CMW_DoBillAcrossMaps;
        public static JobDef CMW_DeliverBillAcrossMapsPayload;
        public static JobDef CMW_ResumeBillAcrossMaps;

        static CMW_JobDefOf2()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(CMW_JobDefOf2));
        }
    }
}
