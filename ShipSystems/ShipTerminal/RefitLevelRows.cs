using System;
using System.Collections.Generic;

using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>The price and state columns of a refit's row on SHIP UPGRADES (the name is the title).</summary>
    internal readonly struct RefitMainColumns
    {
        internal readonly string Price;
        internal readonly string State;

        internal RefitMainColumns(string price, string state)
        {
            Price = price;
            State = state;
        }
    }

    /// <summary>One level of a <see cref="ShipUpgradeDefinition.SelectableLevels"/> refit, as listed in its detail.</summary>
    internal readonly struct RefitSubRow
    {
        internal readonly int Level;
        internal readonly string Label;
        internal readonly string PriceText;
        internal readonly bool IsCurrent;
        internal readonly bool Requestable;

        internal RefitSubRow(int level, string label, string priceText, bool isCurrent, bool requestable)
        {
            Level = level;
            Label = label;
            PriceText = priceText;
            IsCurrent = isCurrent;
            Requestable = requestable;
        }
    }

    /// <summary>
    /// What SHIP UPGRADES shows of a refit's levels, as plain data the page
    /// lays out in its own columns. Unity-free and controller-free: the level, the host's prices
    /// and whether the host offers a purchase now come in as arguments, and which level may be
    /// requested is <see cref="RefitPurchaseRules.IsRequestableLevel"/>.
    /// </summary>
    internal static class RefitLevelRows
    {
        internal const string LockedState = "LOCKED";
        internal const string CurrentState = "CURRENT";
        internal const string FreePrice = "FREE";

        /// <summary>
        /// The price and state columns of <paramref name="definition"/>'s row.
        /// <paramref name="available"/> is the host's "some level may be bought now";
        /// <paramref name="priceOf"/> answers a level's price, or null when the host offers none.
        /// A refit shows <c>level/MaxLevel</c> and the NEXT level's price (none at the top, and
        /// none for a selectable entry once owned, where every level has its own sub-row).
        /// </summary>
        internal static RefitMainColumns MainColumns(
            ShipUpgradeDefinition definition,
            int currentLevel,
            bool available,
            Func<int, int?> priceOf)
        {
            int max = definition.MaxLevel;
            int level = Math.Max(0, Math.Min(currentLevel, max));

            string ratio = level + "/" + max;
            if (definition.SelectableLevels)
            {
                if (level >= 1)
                    return new RefitMainColumns(string.Empty, ratio);

                return new RefitMainColumns(PriceText(priceOf, 1), available ? ratio : LockedState);
            }

            if (level >= max)
                return new RefitMainColumns(string.Empty, ratio + " MAX");

            string next = PriceText(priceOf, level + 1);
            if (available)
                return new RefitMainColumns(next, ratio);
            return new RefitMainColumns(next, level >= 1 ? ratio + " " + LockedState : LockedState);
        }

        /// <summary>
        /// Replaces <paramref name="into"/> with one entry per level 1..MaxLevel, in order, for a
        /// selectable-levels refit; empty for any other. An entry is requestable only while the
        /// host offers a purchase and <see cref="RefitPurchaseRules.IsRequestableLevel"/> allows it.
        /// </summary>
        internal static void SubRows(
            ShipUpgradeDefinition definition,
            int currentLevel,
            bool available,
            Func<int, int?> priceOf,
            List<RefitSubRow> into)
        {
            into.Clear();
            if (!definition.SelectableLevels)
                return;

            for (int level = 1; level <= definition.MaxLevel; level++)
            {
                int? price = priceOf(level);
                string priceText = !price.HasValue ? string.Empty : price.Value == 0 ? FreePrice : "$" + price.Value;
                into.Add(new RefitSubRow(
                    level,
                    definition.LevelName(level),
                    priceText,
                    level == currentLevel,
                    available && price.HasValue && RefitPurchaseRules.IsRequestableLevel(definition, currentLevel, level)));
            }
        }

        private static string PriceText(Func<int, int?> priceOf, int level)
        {
            int? price = priceOf(level);
            return price.HasValue ? "$" + price.Value : string.Empty;
        }
    }
}
