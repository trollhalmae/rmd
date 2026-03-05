using System.Linq;
using Verse;

namespace CrossMapWorkMVP
{
    public class CrossMapGameComp : GameComponent
    {
        public CrossMapGameComp(Game game) { }

        public override void GameComponentTick()
        {
            // Keep links up-to-date without manual debug actions.
            // Run periodically to reduce overhead.
            if (Find.TickManager != null && Find.TickManager.TicksGame % 250 == 0)
            {
                CrossMapLink.AutoUpdateLinks();
            }
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref CrossMapLink.OutsideMapId, "CMW_OutsideMapId", -1);
            Scribe_Values.Look(ref CrossMapLink.InsideMapId, "CMW_InsideMapId", -1);

            Scribe_Values.Look(ref CrossMapLink.OutsidePortalCell, "CMW_OutsidePortalCell", IntVec3.Invalid);
            Scribe_Values.Look(ref CrossMapLink.InsidePortalCell, "CMW_InsidePortalCell", IntVec3.Invalid);
        }

        public override void LoadedGame()
        {
            ResolveMaps();
        }

        public override void StartedNewGame()
        {
            ResolveMaps();
        }

        private void ResolveMaps()
        {
            CrossMapLink.OutsideMap = Find.Maps.FirstOrDefault(m => m.uniqueID == CrossMapLink.OutsideMapId);
            CrossMapLink.InsideMap = Find.Maps.FirstOrDefault(m => m.uniqueID == CrossMapLink.InsideMapId);
            CrossMapLink.AutoUpdateLinks();
        }

    }
}