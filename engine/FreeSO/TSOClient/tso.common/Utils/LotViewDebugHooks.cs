using System;

namespace FSO.Common.Utils
{
    /// <summary>
    /// Lightweight runtime GPU pass isolation switches and LotView render counters.
    /// Zero allocations; all toggles default to false so normal rendering behavior is unchanged.
    /// </summary>
    public static class LotViewDebugHooks
    {
        public static bool DisableLighting;
        public static bool DisableShadows;
        public static bool Disable3DHeads;
        public static bool DisableStaticLayer;
        public static bool DisableDynamicObjects;
        public static bool DisableAvatars;
        public static bool DisableArchitecture;
        public static bool DisableWorldBackbuffer;
        public static bool DisableSoftwareDepthPass;

        public static long StaticSurfaceRebuilds;
        public static long WallRecaches;
        public static long FloorResets;
        public static long LightUpdates;
        public static long DirtyDispatches;
        public static readonly long[] DirtyBitHits = new long[24];

        public static void ResetToggles()
        {
            DisableLighting = false;
            DisableShadows = false;
            Disable3DHeads = false;
            DisableStaticLayer = false;
            DisableDynamicObjects = false;
            DisableAvatars = false;
            DisableArchitecture = false;
            DisableWorldBackbuffer = false;
            DisableSoftwareDepthPass = false;
            PPXDepthEngine.RenderScale = 1f;
        }

        public static void RecordDirtyFlags(int flagsMask)
        {
            DirtyDispatches++;
            if (flagsMask == 0) return;
            for (int bit = 0; bit < DirtyBitHits.Length; bit++)
            {
                if ((flagsMask & (1 << bit)) != 0)
                    DirtyBitHits[bit]++;
            }
        }
    }
}
