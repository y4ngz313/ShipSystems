using System;

using Y4NGZCompany.ShipSystems.Fuel;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal static class TerminalFuelSprite
    {
        internal static string PadRightVisible(string value, int width)
        {
            int targetWidth = Math.Max(0, width);
            string trimmed = TrimVisible(value ?? string.Empty, targetWidth);
            int padding = Math.Max(0, targetWidth - VisibleLength(trimmed));
            return trimmed + new string(' ', padding);
        }

        internal static int VisibleLength(string value)
        {
            if (string.IsNullOrEmpty(value))
                return 0;

            int length = 0;
            for (int i = 0; i < value.Length;)
            {
                int markup = SpriteMarkupLengthAt(value, i);
                length++;
                i += markup > 0 ? markup : 1;
            }

            return length;
        }

        private static string TrimVisible(string value, int width)
        {
            if (string.IsNullOrEmpty(value) || width <= 0)
                return string.Empty;

            int visible = 0;
            int end = 0;
            for (int i = 0; i < value.Length;)
            {
                int markup = SpriteMarkupLengthAt(value, i);
                int tokenLength = markup > 0 ? markup : 1;
                if (visible + 1 > width)
                    break;

                visible++;
                end = i + tokenLength;
                i += tokenLength;
            }

            return value.Substring(0, end);
        }

        private static int SpriteMarkupLengthAt(string value, int index)
        {
            if (IsMarkupAt(value, index, FuelTerminalSprite.IconMarkup))
                return FuelTerminalSprite.IconMarkup.Length;
            return 0;
        }

        private static bool IsMarkupAt(string value, int index, string markup)
        {
            return index >= 0
                && index + markup.Length <= value.Length
                && string.CompareOrdinal(value, index, markup, 0, markup.Length) == 0;
        }
    }
}
