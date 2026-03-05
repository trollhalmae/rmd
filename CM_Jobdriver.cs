// JobDriver_CMW_DeliverInventoryAcrossMaps.cs
// Compatibility shim for XML defs referencing this type.
// Reuses the same behavior as JobDriver_CMW_HaulAcrossMaps so playdata loading won't fail.
//
// Namespace MUST match XML: CrossMapWorkMVP

using Verse.AI;

namespace CrossMapWorkMVP
{
    public class JobDriver_CMW_DeliverInventoryAcrossMaps : JobDriver_CMW_HaulAcrossMaps
    {
        // Intentionally empty.
        // If you later want true "deliver from inventory" behavior, override MakeNewToils().
    }
}
