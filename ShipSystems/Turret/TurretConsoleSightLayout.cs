using System;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>The colour a sight element draws in; <see cref="TurretConsoleSightLayout.InkRgb"/> gives the exact colour.</summary>
    internal enum TurretConsoleSightInk : byte
    {
        Green = 0,
        Dim = 1,
        Amber = 2,
        Red = 3,
    }

    /// <summary>One axis-aligned sight stroke in reference feed pixels: origin the glass centre, +x right, +y up.</summary>
    internal readonly struct TurretConsoleSightRect
    {
        internal readonly float MinX;
        internal readonly float MinY;
        internal readonly float MaxX;
        internal readonly float MaxY;

        internal TurretConsoleSightRect(float minX, float minY, float maxX, float maxY)
        {
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
        }

        /// <summary>A horizontal stroke from <paramref name="x0"/> to <paramref name="x1"/>, <paramref name="thickness"/> tall, centred on <paramref name="y"/>.</summary>
        internal static TurretConsoleSightRect Horizontal(float x0, float x1, float y, float thickness)
        {
            return new TurretConsoleSightRect(Math.Min(x0, x1), y - thickness * 0.5f, Math.Max(x0, x1), y + thickness * 0.5f);
        }

        /// <summary>A vertical stroke from <paramref name="y0"/> to <paramref name="y1"/>, <paramref name="thickness"/> wide, centred on <paramref name="x"/>.</summary>
        internal static TurretConsoleSightRect Vertical(float x, float y0, float y1, float thickness)
        {
            return new TurretConsoleSightRect(x - thickness * 0.5f, Math.Min(y0, y1), x + thickness * 0.5f, Math.Max(y0, y1));
        }
    }

    /// <summary>
    /// #1560 U1 (D39): the geometry and colours of the console's gunner sight and idle test card. Every
    /// length is in reference feed pixels: the 512 x 384 turret view is width-filled across the 0.50 m
    /// glass (<see cref="TurretConsoleScreenText.FillScale"/>), so one pixel is 0.5 m / 512 and the
    /// visible area is <see cref="VisibleHalfWidth"/> x <see cref="VisibleHalfHeight"/> about the glass
    /// centre. Writers fill caller-owned arrays and allocate nothing. No Unity types, so the regression
    /// project links this file directly.
    /// </summary>
    internal static class TurretConsoleSightLayout
    {
        /// <summary>The turret view's width in pixels (ShipTurret.Core's view size).</summary>
        internal const int FeedWidthPixels = 512;

        /// <summary>Metres per reference pixel: the feed's width spans the glass.</summary>
        internal const float PixelMetres = TurretConsoleScreenText.ScreenWidthMetres / FeedWidthPixels;

        internal const float VisibleHalfWidth = FeedWidthPixels * 0.5f;

        /// <summary>Half the glass height in reference pixels (the feed's height is cropped to it): 174.08.</summary>
        internal const float VisibleHalfHeight = TurretConsoleScreenText.ScreenHeightMetres / PixelMetres * 0.5f;

        /// <summary>Peripheral lines: corners, stadia, tape, ticks, ladder.</summary>
        internal const float HairlinePixels = 1f;

        /// <summary>Aiming strokes: reticle, yaw caret, pitch pointer.</summary>
        internal const float AimStrokePixels = 2f;

        // Text rows. The gun tag and the state slot share the top row; the idle caption sits on the bottom row.
        internal const float TextEdgeX = 220f;
        internal const float TopRowY = 135f;
        internal const float CaptionRowY = -135f;
        internal const float TopCapPixels = 11f;
        internal const float LabelCapPixels = 8f;

        // Yaw tape: the window shows TapeHalfWidth / TapePixelsPerDegree = 30 degrees each side of the aim.
        internal const float TapeY = 100f;
        internal const float TapeHalfWidth = 150f;
        internal const float TapePixelsPerDegree = 5f;
        internal const int TapeMinorStepDegrees = 5;
        internal const int TapeMajorStepDegrees = 15;
        internal const float TapeMinorTickPixels = 4f;
        internal const float TapeMajorTickPixels = 8f;
        internal const float TapeLabelY = 114f;
        internal const float CaretPixels = 10f;

        /// <summary>Ticks the 60 degree window can hold: one every 5 degrees, both ends included.</summary>
        internal const int MaxTapeTicks = 13;

        /// <summary>Labelled (major) ticks the window can hold: one every 15 degrees, both ends included.</summary>
        internal const int MaxTapeLabels = 5;

        // Pitch ladder: fixed, on the right; 0 degrees is on the reticle row.
        internal const float LadderX = 200f;
        internal const float LadderPixelsPerDegree = 1.6f;
        internal const int LadderFirstMarkDegrees = -40;
        internal const int LadderMarkStepDegrees = 10;
        internal const int LadderMarkCount = 7;
        internal const float LadderMarkPixels = 6f;
        internal const float LadderZeroMarkPixels = 10f;
        internal const float LadderLabelRightX = 176f;
        internal const float PointerLeftX = 182f;
        internal const float PointerRightX = 192f;

        // Reticle: open centre, four 2 px arms, two short unnumbered stadia below.
        internal const float ReticleGap = 8f;
        internal const float ReticleArmX = 28f;
        internal const float ReticleArmY = 20f;
        internal const float UpperStadiumY = -34f;
        internal const float UpperStadiumHalf = 10f;
        internal const float LowerStadiumY = -46f;
        internal const float LowerStadiumHalf = 6f;

        // Four viewport corners pointing inward.
        internal const float CornerX = 220f;
        internal const float CornerY = 88f;
        internal const float CornerArmX = 22f;
        internal const float CornerArmY = 16f;

        /// <summary>Strokes <see cref="WriteCardStrokes"/> writes: 8 corner arms, 4 reticle arms, 2 stadia, tape baseline, ladder spine, 7 ladder marks.</summary>
        internal const int CardStrokeCount = 23;

        /// <summary>Strokes <see cref="WritePointerStrokes"/> writes: the yaw caret and the pitch pointer.</summary>
        internal const int PointerStrokeCount = 2;

        /// <summary>The 3270 face's cap height per em; used when a font reports no cap line.</summary>
        internal const float CapRatio3270 = 0.6f;

        /// <summary>A world-space (non-UGUI) TextMeshPro em is fontSize * 0.1 local units.</summary>
        internal const float TmpWorldEmPerFontSize = 0.1f;

        /// <summary>Green phosphor: every line and text in the operating sight, and all card text.</summary>
        internal const int GreenRgb = 0x8CFF9E;

        /// <summary>The test card's lines (green at about half strength).</summary>
        internal const int DimRgb = 0x46804F;

        internal const int AmberRgb = 0xFFB833;
        internal const int RedRgb = 0xFF5950;

        /// <summary>The near-black ground the card draws on.</summary>
        internal const int BackgroundRgb = 0x050E09;

        internal static int InkRgb(TurretConsoleSightInk ink)
        {
            switch (ink)
            {
                case TurretConsoleSightInk.Dim: return DimRgb;
                case TurretConsoleSightInk.Amber: return AmberRgb;
                case TurretConsoleSightInk.Red: return RedRgb;
                default: return GreenRgb;
            }
        }

        /// <summary>Line ink: green on the live sight, dim on every test card.</summary>
        internal static TurretConsoleSightInk LineInk(TurretConsoleSightMode mode)
        {
            return mode == TurretConsoleSightMode.Operating ? TurretConsoleSightInk.Green : TurretConsoleSightInk.Dim;
        }

        /// <summary>
        /// The state slot's ink for the text <see cref="TurretConsoleScreenText.WriteSlot"/> writes: amber for a
        /// cooldown and IN USE, red for a block reason and OFFLINE, green otherwise.
        /// </summary>
        internal static TurretConsoleSightInk SlotInk(TurretConsoleSightMode mode, int statusKey)
        {
            switch (mode)
            {
                case TurretConsoleSightMode.Operating:
                    if (statusKey >= 1000)
                        return TurretConsoleSightInk.Red;
                    return statusKey > 0 ? TurretConsoleSightInk.Amber : TurretConsoleSightInk.Green;
                case TurretConsoleSightMode.InUse:
                    return TurretConsoleSightInk.Amber;
                case TurretConsoleSightMode.Offline:
                    return TurretConsoleSightInk.Red;
                default:
                    return TurretConsoleSightInk.Green;
            }
        }

        /// <summary>
        /// Tenths of a degree, rounded: the sight redraws its tape or pointer only when this changes.
        /// Not-a-number and infinities read as 0; the value is bounded so it never overflows.
        /// </summary>
        internal static int AimTenths(float degrees)
        {
            if (!(Math.Abs(degrees) <= 1e6f))
                return 0;
            return (int)Math.Round(degrees * 10.0);
        }

        /// <summary>The ladder's y for <paramref name="pitch"/> degrees, clamped to the turret's pitch limits; not-a-number is 0.</summary>
        internal static float LadderY(float pitch)
        {
            if (float.IsNaN(pitch))
                return 0f;
            float clamped = Math.Max(ShipTurretAuthority.PitchMinDeg, Math.Min(ShipTurretAuthority.PitchMaxDeg, pitch));
            return clamped * LadderPixelsPerDegree;
        }

        /// <summary>The ladder mark degrees for mark <paramref name="index"/> (0 is the lowest, -40).</summary>
        internal static int LadderMarkDegrees(int index)
        {
            return LadderFirstMarkDegrees + index * LadderMarkStepDegrees;
        }

        /// <summary>
        /// The strokes that never move, the whole test card: corners, reticle, stadia, tape baseline, ladder
        /// spine and marks. Writes at most the buffer's length; returns the count (<see cref="CardStrokeCount"/>).
        /// </summary>
        internal static int WriteCardStrokes(TurretConsoleSightRect[] buffer)
        {
            int count = 0;
            for (int corner = 0; corner < 4; corner++)
            {
                float sx = (corner & 1) == 0 ? -1f : 1f;
                float sy = (corner & 2) == 0 ? -1f : 1f;
                // The horizontal arm covers the corner pixel itself so the two arms join square.
                Put(buffer, ref count, TurretConsoleSightRect.Horizontal(
                    sx * (CornerX + HairlinePixels * 0.5f), sx * (CornerX - CornerArmX), sy * CornerY, HairlinePixels));
                Put(buffer, ref count, TurretConsoleSightRect.Vertical(
                    sx * CornerX, sy * CornerY, sy * (CornerY - CornerArmY), HairlinePixels));
            }

            Put(buffer, ref count, TurretConsoleSightRect.Horizontal(-ReticleArmX, -ReticleGap, 0f, AimStrokePixels));
            Put(buffer, ref count, TurretConsoleSightRect.Horizontal(ReticleGap, ReticleArmX, 0f, AimStrokePixels));
            Put(buffer, ref count, TurretConsoleSightRect.Vertical(0f, ReticleGap, ReticleArmY, AimStrokePixels));
            Put(buffer, ref count, TurretConsoleSightRect.Vertical(0f, -ReticleArmY, -ReticleGap, AimStrokePixels));
            Put(buffer, ref count, TurretConsoleSightRect.Horizontal(-UpperStadiumHalf, UpperStadiumHalf, UpperStadiumY, HairlinePixels));
            Put(buffer, ref count, TurretConsoleSightRect.Horizontal(-LowerStadiumHalf, LowerStadiumHalf, LowerStadiumY, HairlinePixels));

            // The baseline reaches half a hairline past the end ticks so they sit on it.
            float tapeEnd = TapeHalfWidth + HairlinePixels * 0.5f;
            Put(buffer, ref count, TurretConsoleSightRect.Horizontal(-tapeEnd, tapeEnd, TapeY, HairlinePixels));

            Put(buffer, ref count, TurretConsoleSightRect.Vertical(
                LadderX, ShipTurretAuthority.PitchMinDeg * LadderPixelsPerDegree, ShipTurretAuthority.PitchMaxDeg * LadderPixelsPerDegree, HairlinePixels));
            for (int i = 0; i < LadderMarkCount; i++)
            {
                int degrees = LadderMarkDegrees(i);
                float length = degrees == 0 ? LadderZeroMarkPixels : LadderMarkPixels;
                Put(buffer, ref count, TurretConsoleSightRect.Horizontal(
                    LadderX - length, LadderX, degrees * LadderPixelsPerDegree, HairlinePixels));
            }

            return Math.Min(count, buffer.Length);
        }

        /// <summary>
        /// The operator's two moving marks: the fixed caret under the tape's centre and the pitch pointer at
        /// <see cref="LadderY"/>. Returns the count (<see cref="PointerStrokeCount"/>, or less for a short buffer).
        /// </summary>
        internal static int WritePointerStrokes(TurretConsoleSightRect[] buffer, float pitch)
        {
            int count = 0;
            Put(buffer, ref count, TurretConsoleSightRect.Vertical(0f, TapeY, TapeY - CaretPixels, AimStrokePixels));
            Put(buffer, ref count, TurretConsoleSightRect.Horizontal(PointerLeftX, PointerRightX, LadderY(pitch), AimStrokePixels));
            return Math.Min(count, buffer.Length);
        }

        /// <summary>A tape tick rising from the baseline at <paramref name="x"/>; majors rise twice as far.</summary>
        internal static TurretConsoleSightRect TapeTickStroke(float x, bool major)
        {
            return TurretConsoleSightRect.Vertical(x, TapeY, TapeY + (major ? TapeMajorTickPixels : TapeMinorTickPixels), HairlinePixels);
        }

        /// <summary>
        /// The yaw tape under the fixed caret for <paramref name="yaw"/>: one tick per 5 absolute degrees v whose
        /// x = (v - yaw) * <see cref="TapePixelsPerDegree"/> lies within +/- <see cref="TapeHalfWidth"/>, left to
        /// right. <paramref name="major"/> marks every 15 degrees; <paramref name="degrees"/> is v wrapped to
        /// (-180, 180], the label a major shows. #1760 W14-D: the scale ends at the gun's yaw stops, so no tick lies
        /// beyond +/- <paramref name="yawLimitDeg"/> (180 or more draws the whole circle). Not-a-number or infinite
        /// yaw draws the tape at 0. Writes at most the shortest buffer's length; returns the count (at most
        /// <see cref="MaxTapeTicks"/>).
        /// </summary>
        internal static int WriteTapeTicks(float yaw, float yawLimitDeg, float[] x, bool[] major, int[] degrees)
        {
            float centre = WrapDegrees(yaw);
            float halfWindow = TapeHalfWidth / TapePixelsPerDegree;
            // A tolerance keeps a tick that lands exactly on a window end despite float rounding.
            int first = (int)Math.Ceiling((centre - halfWindow) / TapeMinorStepDegrees - 1e-4f);
            int last = (int)Math.Floor((centre + halfWindow) / TapeMinorStepDegrees + 1e-4f);
            int capacity = Math.Min(x.Length, Math.Min(major.Length, degrees.Length));
            int count = 0;
            for (int k = first; k <= last && count < capacity; k++)
            {
                int absolute = k * TapeMinorStepDegrees;
                float tickX = (absolute - centre) * TapePixelsPerDegree;
                if (tickX < -TapeHalfWidth - 0.01f || tickX > TapeHalfWidth + 0.01f)
                    continue;

                int wrapped = WrapDegrees(absolute);
                if (Math.Abs(wrapped) > yawLimitDeg)
                    continue;

                x[count] = Math.Max(-TapeHalfWidth, Math.Min(TapeHalfWidth, tickX));
                major[count] = wrapped % TapeMajorStepDegrees == 0;
                degrees[count] = wrapped;
                count++;
            }

            return count;
        }

        /// <summary>Whole degrees wrapped into (-180, 180].</summary>
        internal static int WrapDegrees(int degrees)
        {
            int wrapped = degrees % 360;
            if (wrapped > 180)
                wrapped -= 360;
            else if (wrapped <= -180)
                wrapped += 360;
            return wrapped;
        }

        /// <summary>Degrees wrapped into (-180, 180]; not-a-number and infinities are 0.</summary>
        internal static float WrapDegrees(float degrees)
        {
            if (!(Math.Abs(degrees) <= float.MaxValue))
                return 0f;
            float wrapped = (float)Math.IEEERemainder(degrees, 360.0);
            return wrapped <= -180f ? wrapped + 360f : wrapped;
        }

        /// <summary>
        /// The TextMeshPro font size whose caps are <paramref name="capPixels"/> tall in this layer, from the
        /// font's cap line, point size and face scale (TMP draws a face's metrics times fontSize / pointSize *
        /// faceScale * 0.1). A font that reports no cap line uses the 3270 ratio.
        /// </summary>
        internal static float FontSizeForCap(float capPixels, float capLine, float pointSize, float faceScale)
        {
            float ratio = capLine > 0f && pointSize > 0f && faceScale > 0f
                ? capLine / pointSize * faceScale
                : CapRatio3270;
            return capPixels / (ratio * TmpWorldEmPerFontSize);
        }

        private static void Put(TurretConsoleSightRect[] buffer, ref int count, TurretConsoleSightRect rect)
        {
            if (count < buffer.Length)
                buffer[count] = rect;
            count++;
        }
    }
}
