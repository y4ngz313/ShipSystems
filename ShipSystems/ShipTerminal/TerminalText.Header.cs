using System;
using Y4NGZCompany.ShipSystems.Fuel;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    // The page header lives apart from TerminalText.cs, which test projects link on its own:
    // only this half needs the glyph set and the fuel sprites.
    internal static partial class TerminalText
    {
        internal const int HeaderWidth = 60;

        internal static string Header(string title, int credits, string fuelUnits)
        {
            string left = string.IsNullOrWhiteSpace(title) ? "TERMINAL" : title.Trim().ToUpperInvariant();
            // The same "$" as every price on the terminal; the vanilla font draws it as the credit
            // symbol. A glyph touches its number: the sprite takes no space, the text fallback does.
            string right = "$" + credits;
            if (fuelUnits != null)
            {
                string icon = FuelTerminalSprite.Icon;
                right += "  " + icon + (icon == FuelTerminalSprite.IconMarkup ? string.Empty : " ") + fuelUnits;
            }

            int rightWidth = TerminalFuelSprite.VisibleLength(right);
            // A status too wide for the row still keeps one title cell and the two-space gap; the
            // row then runs past HeaderWidth rather than throwing.
            left = Trim(left, Math.Max(1, HeaderWidth - rightWidth - 4));
            int gap = Math.Max(2, HeaderWidth - TerminalFuelSprite.VisibleLength(left) - rightWidth - 2);
            return " " + TerminalPalette.WhiteText(left) + new string(' ', gap)
                + TerminalPalette.WhiteText(right) + " ";
        }
    }
}
