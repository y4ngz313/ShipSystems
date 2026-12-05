namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 U3: the console feed's scanline overlay, as pure numbers. A transparent black layer over the glass
    /// repeats a 1x4 alpha texture: one faint row in every four with quarter-strength shoulders either
    /// side, so the lines read as a restrained phosphor edge and never as a dark grid. The texture is
    /// sampled bilinear and repeating; its mip chain averages the rows at distance, which suppresses moire.
    /// </summary>
    internal static class TurretConsoleScanlines
    {
        /// <summary>Feed rows in one repeat of the pattern.</summary>
        internal const int PeriodRows = 4;

        /// <summary>Alpha of the one dim row: 10 % attenuation of the picture.</summary>
        internal const float PeakAlpha = 0.10f;

        /// <summary>Alpha of the rows either side of the dim row; softens its edge.</summary>
        internal const float ShoulderAlpha = 0.025f;

        /// <summary>
        /// The overlay's offset toward the viewer, in metres along the console's face normal. The Screen mesh is
        /// bowed: its face centre sits at <see cref="TurretConsoleScreenText.ScreenFaceCentreZ"/> (0.2625) and its
        /// rim 7 mm behind it (bundle mesh Z 0.2555 to 0.2625). The overlay is that same mesh moved forward by the
        /// lift, so every point of it is exactly the lift in front of the glass. Its front-most point is then
        /// 0.2625 + 0.002 = 0.2645, 2 mm behind the sight layer plane (0.2625 + <see cref="SightLiftMetres"/> = 0.2665).
        /// </summary>
        internal const float LiftMetres = 0.002f;

        /// <summary>
        /// The sight layer's distance in front of the face centre; mirrors <c>TurretConsole.Screen.OverlayLiftMetres</c>
        /// (private there). The scanline lift stays strictly below it so the sight draws over the lines.
        /// </summary>
        internal const float SightLiftMetres = 0.004f;

        private static readonly float[] Pattern = { 0f, ShoulderAlpha, PeakAlpha, ShoulderAlpha };

        /// <summary>Alpha of pattern row <paramref name="row"/>; any integer wraps into the period.</summary>
        internal static float RowAlpha(int row)
        {
            int index = row % PeriodRows;
            if (index < 0)
                index += PeriodRows;
            return Pattern[index];
        }

        /// <summary>The alpha as the texture stores it: 8 bits, rounded to nearest.</summary>
        internal static byte RowAlphaByte(int row)
        {
            return (byte)(RowAlpha(row) * 255f + 0.5f);
        }

        /// <summary>
        /// Texture repeats over the full glass UV range so one period covers <see cref="PeriodRows"/> visible feed
        /// rows: the feed's visible rows (<paramref name="textureHeight"/> times the feed's Y fill scale) over
        /// the period. A non-positive or non-finite input returns 0, which samples one transparent texel
        /// (no lines) instead of a wrong pitch.
        /// </summary>
        internal static float TilingY(int textureHeight, float fillScaleY)
        {
            if (textureHeight <= 0 || !(fillScaleY > 0f) || float.IsInfinity(fillScaleY))
                return 0f;
            return textureHeight * fillScaleY / PeriodRows;
        }
    }
}
