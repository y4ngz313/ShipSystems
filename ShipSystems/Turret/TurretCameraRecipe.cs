using System;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 D4: the turret camera's render recipe, aligned with LethalCCTV's feed cameras, which render in
    /// game: the player camera's layers plus the CCTV feed's named enemy, prop and hazard layers, never UI,
    /// the helmet visor or scan nodes; and the CCTV feed profile's shadow-map and ambient-occlusion pair
    /// (LethalCCTV's config defaults). Unlike CCTV's feeds the turret feed opts into volumetrics
    /// (<see cref="Volumetrics"/>, #1760 W15-C). Kept free of Unity types so the regression project links it.
    /// </summary>
    internal static class TurretCameraRecipe
    {
        /// <summary>The vanilla gameplay camera's culling mask, which LethalCCTV's feed cameras start from.</summary>
        internal const int PlayerCameraMask = 0x233B17FF;

        internal const int UiLayer = 5;
        internal const int HelmetVisorLayer = 7;
        internal const int ScanNodeLayer = 22;

        /// <summary>CCTV's feed profile choices (<c>CCTVShadowMapsEnabled</c>, <c>CCTVAmbientOcclusionEnabled</c> defaults).</summary>
        internal const bool ShadowMaps = true;
        internal const bool AmbientOcclusion = true;

        /// <summary>
        /// #1760 W15-C: the turret feed opts into HDRP volumetrics so Foggy's local volumetric fog and the moon
        /// fog's volumetric part render on the console; LethalCCTV's feeds keep it off.
        /// </summary>
        internal const bool Volumetrics = true;

        private const int ExcludedLayers = (1 << UiLayer) | (1 << HelmetVisorLayer) | (1 << ScanNodeLayer);

        // LethalCCTV's QuadCameraAssignment adds these by name, so a moon that renames a layer drops it
        // instead of rendering a wrong bit.
        private static readonly string[] NamedLayers = { "Enemies", "Enemy", "PhysicsProp", "Props", "MapHazards" };

        /// <summary>
        /// <see cref="PlayerCameraMask"/> plus every named layer <paramref name="nameToLayer"/> resolves to
        /// 0..31, then without UI, the helmet visor and scan nodes, whichever bit a named layer resolved to.
        /// </summary>
        internal static int CullingMask(Func<string, int> nameToLayer)
        {
            int mask = PlayerCameraMask;
            if (nameToLayer != null)
            {
                for (int i = 0; i < NamedLayers.Length; i++)
                {
                    int layer = nameToLayer(NamedLayers[i]);
                    if (layer >= 0 && layer <= 31)
                        mask |= 1 << layer;
                }
            }

            return mask & ~ExcludedLayers;
        }

        /// <summary>HDRP's Default volume layer, where vanilla keeps every moon's global sky and fog volume.</summary>
        internal const int DefaultVolumeLayerMask = 1;

        /// <summary>
        /// #1760 S9: the turret blends the volumes the local gameplay camera blends: its mask when it carries
        /// HDRP camera data, else <see cref="DefaultVolumeLayerMask"/>. HDRP's own fallback for a camera without
        /// data, every layer, would add the UI, map and ship-camera volumes the player never sees.
        /// </summary>
        internal static int FeedVolumeLayerMask(bool gameplayHasHdrpData, int gameplayVolumeLayerMask)
        {
            return gameplayHasHdrpData ? gameplayVolumeLayerMask : DefaultVolumeLayerMask;
        }
    }
}
