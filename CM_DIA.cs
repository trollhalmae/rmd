// WorkGiver_CMW_DeliverInventoryAcrossMaps.cs
// Compatibility shim for XML defs referencing this type.
// Inherits the existing cross-map haul-to-storage workgiver so playdata loading won't fail.
//
// Namespace MUST match XML: CrossMapWorkMVP

using RimWorld;

namespace CrossMapWorkMVP
{
    public class WorkGiver_CMW_DeliverInventoryAcrossMaps : WorkGiver_CMW_CrossMapHaulToStorage_V3
    {
        // Intentionally empty.
        // If you later want different scan/filter logic for "deliver inventory", override JobOnThing/HasJobOnThing.
    }
}
