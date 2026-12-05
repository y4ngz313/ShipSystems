using System;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7a2 / U1: the turret console screen's Unity-free text layer. The screen face, the texture to
    /// screen aspect fit, and allocation-free char-buffer writers that produce exactly the characters of the
    /// sight's state slot, its scale labels and the idle caption (geometry is
    /// <see cref="TurretConsoleSightLayout"/>; the sight's gun tag is <see cref="TurretSides.Tag"/>). No Unity types,
    /// so the regression project links this file directly.
    /// </summary>
    internal static class TurretConsoleScreenText
    {
        /// <summary>The prefab's screen face, in metres, centred on the root's X and Y; docs/assets/30-turret-console-asset.md.</summary>
        internal const float ScreenWidthMetres = 0.50f;
        internal const float ScreenHeightMetres = 0.34f;
        internal const float ScreenFaceCentreZ = 0.2625f;

        /// <summary>
        /// #1760 W14-D: the idle caption before its blinking cursor: both guns' tags (<see cref="TurretSides.Tag"/>),
        /// then the state.
        /// </summary>
        internal static readonly string IdleCaption =
            TurretSides.Tag(TurretSide.Port) + "  " + TurretSides.Tag(TurretSide.Starboard) + "  NO OPERATOR";

        /// <summary>The slot's fixed width: the longest <see cref="WriteSlot"/> output (COOL 99.9, EMERGENCY).</summary>
        internal const int SlotBufferLength = 9;

        /// <summary>Large enough for every <see cref="WriteScaleLabel"/> output ("-175").</summary>
        internal const int LabelBufferLength = 4;

        /// <summary>Exactly <see cref="WriteIdleCaption"/> with its cursor (31 characters and " _").</summary>
        internal const int CaptionBufferLength = 33;

        /// <summary>
        /// UV scale and offset that make a texture of aspect <paramref name="textureAspect"/> fill a
        /// screen of aspect <paramref name="screenAspect"/> edge to edge without stretching: the longer
        /// side of the fit is cropped, centred. Identity when the aspects match.
        /// </summary>
        internal static void FillScale(
            float textureAspect, float screenAspect, out float scaleX, out float scaleY, out float offsetX, out float offsetY)
        {
            scaleX = 1f;
            scaleY = 1f;
            offsetX = 0f;
            offsetY = 0f;
            if (!(textureAspect > 0f) || !(screenAspect > 0f))
                return;

            if (textureAspect < screenAspect)
            {
                scaleY = textureAspect / screenAspect;
                offsetY = (1f - scaleY) * 0.5f;
            }
            else if (textureAspect > screenAspect)
            {
                scaleX = screenAspect / textureAspect;
                offsetX = (1f - scaleX) * 0.5f;
            }
        }

        /// <summary>
        /// Writes the state slot for <paramref name="mode"/> into the buffer and returns its length. Operating:
        /// READY, COOL n.n, or the block (<see cref="TurretConsoleRules.StatusKey"/> 1000 + block) as
        /// <see cref="SlotBlockText"/>; InUse: IN USE; Offline: OFFLINE; Idle: nothing.
        /// </summary>
        internal static int WriteSlot(char[] buffer, TurretConsoleSightMode mode, int statusKey)
        {
            int pos = 0;
            switch (mode)
            {
                case TurretConsoleSightMode.Operating:
                    if (statusKey >= 1000)
                    {
                        PutText(buffer, ref pos, SlotBlockText((TurretConsoleBlock)(statusKey - 1000)));
                    }
                    else if (statusKey <= 0)
                    {
                        PutText(buffer, ref pos, "READY");
                    }
                    else
                    {
                        PutText(buffer, ref pos, "COOL ");
                        PutNumber(buffer, ref pos, statusKey / 10);
                        Put(buffer, ref pos, '.');
                        PutNumber(buffer, ref pos, statusKey % 10);
                    }

                    break;
                case TurretConsoleSightMode.InUse:
                    PutText(buffer, ref pos, "IN USE");
                    break;
                case TurretConsoleSightMode.Offline:
                    PutText(buffer, ref pos, "OFFLINE");
                    break;
            }

            return Math.Min(pos, buffer.Length);
        }

        /// <summary>
        /// The slot's word for a block seen while operating. A shot the turret refuses locally (power, emergency)
        /// raises no HUD tip, so the slot names those reasons; anything else is FAULT.
        /// </summary>
        internal static string SlotBlockText(TurretConsoleBlock block)
        {
            switch (block)
            {
                case TurretConsoleBlock.NoPower: return "NO POWER";
                case TurretConsoleBlock.Emergency: return "EMERGENCY";
                case TurretConsoleBlock.InOrbit: return "IN ORBIT";
                default: return "FAULT";
            }
        }

        /// <summary>
        /// Writes a yaw or pitch scale label: <paramref name="degrees"/> wrapped to (-180, 180], signed except
        /// 0 and 180 ("0", "+15", "-30", "180"). Returns its length.
        /// </summary>
        internal static int WriteScaleLabel(char[] buffer, int degrees)
        {
            int wrapped = TurretConsoleSightLayout.WrapDegrees(degrees);
            int pos = 0;
            if (wrapped < 0)
                Put(buffer, ref pos, '-');
            else if (wrapped > 0 && wrapped < 180)
                Put(buffer, ref pos, '+');
            PutNumber(buffer, ref pos, Math.Abs(wrapped));
            return Math.Min(pos, buffer.Length);
        }

        /// <summary>Writes "T01 PORT  T02 STBD  NO OPERATOR _", or the same without the cursor; returns its length.</summary>
        internal static int WriteIdleCaption(char[] buffer, bool cursorVisible)
        {
            int pos = 0;
            PutText(buffer, ref pos, IdleCaption);
            if (cursorVisible)
            {
                Put(buffer, ref pos, ' ');
                Put(buffer, ref pos, '_');
            }

            return Math.Min(pos, buffer.Length);
        }

        /// <summary>The idle cursor blinks at 1 Hz: shown for the first half of every second.</summary>
        internal static bool CursorVisible(float seconds)
        {
            return seconds - Math.Floor(seconds) < 0.5;
        }

        private static void PutText(char[] buffer, ref int pos, string text)
        {
            for (int i = 0; i < text.Length; i++)
                Put(buffer, ref pos, text[i]);
        }

        private static void Put(char[] buffer, ref int pos, char c)
        {
            if (pos < buffer.Length)
                buffer[pos] = c;
            pos++;
        }

        /// <summary>Decimal digits of a non-negative value, without padding.</summary>
        private static void PutNumber(char[] buffer, ref int pos, int value)
        {
            int divisor = 1;
            while (value / divisor >= 10)
                divisor *= 10;
            for (; divisor > 0; divisor /= 10)
                Put(buffer, ref pos, (char)('0' + value / divisor % 10));
        }
    }
}
