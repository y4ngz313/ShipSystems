using System;
using System.Collections.Generic;
using System.Globalization;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// #1904 S7: the ShipSystems rows of ClickableTerminal's SHIP UPGRADES store page, built from the
    /// rows and level prices the vanilla <c>upgrades</c> page reads, so what is offered and what it
    /// costs match that page. A buyable row names the one level its BUY purchases; owned, maxed and
    /// locked rows are listed but cannot be bought. PAINT JOBS gets one row per scheme. Unity-free:
    /// linked into the terminal regression.
    /// </summary>
    internal static class ClickableTerminalUpgradeRows
    {
        internal const string OwnedText = "Owned";
        internal const string LockedText = "Locked";
        /// <summary>ClickableTerminal groups rows whose labels share the text before it under one header.</summary>
        internal const string SchemeSeparator = " - ";
        /// <summary>The detail panel's Type, as ClickableTerminal names its own ship upgrades.</summary>
        internal const string Kind = "Ship upgrade";

        /// <summary>The host's price of one level, as <see cref="IVanillaUpgradesHost.TryGetLevelPrice"/>.</summary>
        internal delegate bool LevelPrice(ShipUpgradeId id, int level, out int price);

        internal sealed class Row
        {
            internal ShipUpgradeId Id;
            /// <summary>The level BUY purchases; 0 when the row cannot be bought.</summary>
            internal int Level;
            internal bool Buyable;
            internal string Label;
            /// <summary>The typed request for this row (<c>buy &lt;upgrade&gt;</c>, with the scheme number for a scheme).</summary>
            internal string Command;
            /// <summary><c>owned/max</c> for a multi-level upgrade, else empty.</summary>
            internal string OwnedCell;
            /// <summary><c>$price</c>, <see cref="OwnedText"/> or <see cref="LockedText"/>.</summary>
            internal string PriceCell;
            internal int OwnedLevel;
            /// <summary>The price of <see cref="Level"/> when buyable, of the next level when locked, 0 when owned.</summary>
            internal int Price;
            internal bool Dim;
            /// <summary>Under the label: the lock reason on a locked row, else the description.</summary>
            internal string Sub;
            /// <summary>The detail panel's text.</summary>
            internal string Text;
        }

        /// <summary>
        /// Replaces <paramref name="into"/> with one row per offered upgrade (one per scheme for a
        /// selectable one). <paramref name="offered"/> is what the upgrades page lists; an upgrade
        /// missing from it gets no row, and so does a buyable level the host does not price.
        /// </summary>
        internal static void Build(IReadOnlyList<ShipUpgradeRow> offered, LevelPrice priceOf, int groupCredits, List<Row> into)
        {
            into.Clear();
            if (offered == null || priceOf == null)
                return;

            for (int i = 0; i < offered.Count; i++)
            {
                ShipUpgradeRow row = offered[i];
                if (row == null || !ShipUpgradeCatalog.TryGet(row.Id, out ShipUpgradeDefinition definition))
                    continue;
                if (definition.SelectableLevels)
                    AddSchemes(row, definition, priceOf, groupCredits, into);
                else
                    AddSequential(row, definition, priceOf, groupCredits, into);
            }
        }

        // Levels in order: the next level is buyable; at the top (a one-level upgrade once owned) the
        // row reads Owned, and a refusal below the top reads Locked, as the upgrades page reads them.
        private static void AddSequential(ShipUpgradeRow row, ShipUpgradeDefinition definition, LevelPrice priceOf, int groupCredits, List<Row> into)
        {
            int max = definition.MaxLevel;
            int owned = row.Level;
            var entry = new Row
            {
                Id = row.Id,
                Label = row.Title,
                Command = "buy " + VanillaUpgradesCommand.Normalize(definition.Title),
                OwnedCell = max > 1 ? Number(owned) + "/" + Number(max) : string.Empty,
                OwnedLevel = owned,
                Text = Describe(row),
            };

            if (owned >= max)
            {
                entry.PriceCell = OwnedText;
            }
            else if (!row.Available)
            {
                entry.PriceCell = LockedText;
                entry.Price = row.Cost;
            }
            else
            {
                int next = owned + 1;
                if (!priceOf(row.Id, next, out int price))
                    return;
                entry.Buyable = true;
                entry.Level = next;
                entry.Price = price;
                entry.PriceCell = "$" + Number(price);
            }

            Finish(entry, row, definition, groupCredits);
            into.Add(entry);
        }

        // One row per scheme: the scheme on the ship reads Owned; any other is bought at the host's
        // price of that level (the first purchase's price, 0 once a scheme is owned) unless the host
        // refuses the upgrade, when it reads Locked.
        private static void AddSchemes(ShipUpgradeRow row, ShipUpgradeDefinition definition, LevelPrice priceOf, int groupCredits, List<Row> into)
        {
            string noun = VanillaUpgradesCommand.Normalize(definition.Title);
            string text = Describe(row);
            for (int level = 1; level <= definition.MaxLevel; level++)
            {
                var entry = new Row
                {
                    Id = row.Id,
                    Label = row.Title + SchemeSeparator + definition.LevelName(level),
                    Command = "buy " + noun + " " + Number(level),
                    OwnedCell = string.Empty,
                    OwnedLevel = row.Level,
                    Text = text,
                };

                if (level == row.Level)
                {
                    entry.PriceCell = OwnedText;
                }
                else if (!row.Available)
                {
                    entry.PriceCell = LockedText;
                    entry.Price = row.Cost;
                }
                else
                {
                    if (!priceOf(row.Id, level, out int price))
                        continue;
                    entry.Buyable = true;
                    entry.Level = level;
                    entry.Price = price;
                    entry.PriceCell = "$" + Number(price);
                }

                Finish(entry, row, definition, groupCredits);
                into.Add(entry);
            }
        }

        private static void Finish(Row entry, ShipUpgradeRow row, ShipUpgradeDefinition definition, int groupCredits)
        {
            entry.Dim = !entry.Buyable || entry.Price > groupCredits;
            if (string.Equals(entry.PriceCell, LockedText, StringComparison.Ordinal))
            {
                entry.Sub = VanillaUpgradesCommand.RowReason(row, definition);
                return;
            }

            // ClickableTerminal shows only the price column in this section, so a multi-level
            // upgrade's level goes under its label.
            string description = row.ShortDescription ?? string.Empty;
            entry.Sub = entry.OwnedCell.Length > 0
                ? "Level " + entry.OwnedCell + (description.Length > 0 ? ". " + description : ".")
                : description;
        }

        private static string Describe(ShipUpgradeRow row) => row.ShortDescription ?? string.Empty;

        private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
