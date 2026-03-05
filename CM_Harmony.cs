using HarmonyLib;
using UnityEngine;
using Verse;

namespace CrossMapWorkMVP
{
    public class CrossMapWorkMVPMod : Mod
    {
        public CrossMapWorkMVPMod(ModContentPack content) : base(content)
        {
            var h = new Harmony("CrossMapWorkMVP");
            h.PatchAll();
            Log.Message("[CrossMapWorkMVP] Loaded.");
        }
    }
}