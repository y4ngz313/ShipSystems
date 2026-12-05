using Y4NGZCompany.ShipSystems.Upgrades.PaintJobs;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7f: what the turret's paint slots show for one PAINT JOBS level: the HDRP/Lit base colour plus the two
    /// remap minimums that lift the paint islands' mask towards the bare steel. Plain numbers so the regression suites
    /// check it without Unity. No UnityEngine usage.
    /// </summary>
    internal readonly struct ShipTurretPaintLook
    {
        internal readonly ShipPaintScheme.Rgb BaseColor;
        internal readonly float MetallicRemapMin;
        internal readonly float SmoothnessRemapMin;

        /// <summary>The bundle's authored <c>_MetallicRemapMin</c> (also the HDRP/Lit default).</summary>
        internal const float AuthoredMetallicRemapMin = 0f;

        /// <summary>The bundle's authored <c>_SmoothnessRemapMin</c> (also the HDRP/Lit default).</summary>
        internal const float AuthoredSmoothnessRemapMin = 0f;

        internal ShipTurretPaintLook(ShipPaintScheme.Rgb baseColor, float metallicRemapMin, float smoothnessRemapMin)
        {
            BaseColor = baseColor;
            MetallicRemapMin = metallicRemapMin;
            SmoothnessRemapMin = smoothnessRemapMin;
        }

        // Offline UnityPy survey of y4ngz-ship-turret.bundle: M_ShipTurret_Paint and M_ShipTurret_Metal are identical
        // HDRP/Lit materials except _BaseColor (paint orange, metal white). Under the paint triangles the atlas is a
        // neutral grey (mean linear 0.5806 since the #1760 W14-F wall bracket, mask metallic 0.037, smoothness 0.429);
        // under the bare steel it is darker (mean linear 0.1167/0.1186/0.1215 = sRGB 96/97/98, metallic 0.642, smoothness
        // 0.540). Swapping the paint slot to the Metal material would therefore show the paint islands' light grey (linear
        // 0.58), five times brighter than the steel. The steel look is a tinted clone instead: base colour = steel / 0.5806 =
        // sRGB 124/125/126, and the remap minimums lift the paint mask means (metallic 0.037 -> 0.642, smoothness 0.429 -> 0.540).
        internal static readonly ShipTurretPaintLook Steel = new ShipTurretPaintLook(new ShipPaintScheme.Rgb(124, 125, 126), 0.628f, 0.194f);

        /// <summary>A hull palette colour with the authored remaps.</summary>
        internal static ShipTurretPaintLook Painted(ShipPaintScheme.Rgb tint) => new ShipTurretPaintLook(tint, AuthoredMetallicRemapMin, AuthoredSmoothnessRemapMin);

        /// <summary>
        /// Every level <see cref="ShipPaintScheme.TryGetTint"/> knows (the hull paint colours, level 2 and up) takes the hull
        /// palette with the authored remaps; 0 (none or disabled), 1 (Company Standard) and anything else show steel.
        /// </summary>
        internal static ShipTurretPaintLook ForLevel(int level)
        {
            return ShipPaintScheme.TryGetTint(level, out ShipPaintScheme.Rgb tint) ? Painted(tint) : Steel;
        }
    }
}
