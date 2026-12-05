using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// #1904 S7: the ClickableTerminal decisions that need no game: whether the custom terminal
    /// runs, the one notice that says why it does not, and where SHIP UPGRADES sits among
    /// ClickableTerminal's store sections. Unity-free: linked into the terminal regression.
    /// </summary>
    internal static class ClickableTerminalRules
    {
        /// <summary>ClickableTerminal's own title (and group) of its ship upgrade store section.</summary>
        internal const string ShipUpgradesSection = "SHIP UPGRADES";

        // The sections ClickableTerminal adds after SHIP UPGRADES (StorePage.AddUnlockables order).
        private static readonly string[] SectionsAfterShipUpgrades = { "DECORATIONS", "SUITS" };

        /// <summary>
        /// Whether the custom terminal replaces the vanilla screen on this machine: the saved
        /// <c>Enable Custom Terminal</c> value, but never while ClickableTerminal is installed,
        /// which draws the terminal itself. The saved value is never written.
        /// </summary>
        internal static bool EffectiveCustomTerminal(bool configured, bool clickableTerminalInstalled)
            => configured && !clickableTerminalInstalled;

        /// <summary>The one Info line logged per session while ClickableTerminal is installed.</summary>
        internal static string OffNotice(bool configured)
            => "ClickableTerminal is installed, so the enhanced terminal is off for this session (Enable Custom Terminal = "
                + (configured ? "true" : "false")
                + " is kept unchanged). ShipSystems upgrades are listed in ClickableTerminal's SHIP UPGRADES store page.";

        /// <summary>
        /// The index of the section titled SHIP UPGRADES in <paramref name="titles"/>, or -1 when
        /// there is none (ClickableTerminal adds it only while it has a row of its own). Then
        /// <paramref name="insertAt"/> is where a new one goes: before the first DECORATIONS or
        /// SUITS section, as ClickableTerminal orders its own, else at the end.
        /// </summary>
        internal static int FindShipUpgradesSection(IReadOnlyList<string> titles, out int insertAt)
        {
            insertAt = titles.Count;
            for (int i = 0; i < titles.Count; i++)
            {
                string title = titles[i];
                if (string.Equals(title, ShipUpgradesSection, StringComparison.Ordinal))
                    return i;
                if (insertAt == titles.Count && Array.IndexOf(SectionsAfterShipUpgrades, title) >= 0)
                    insertAt = i;
            }
            return -1;
        }
    }
}
