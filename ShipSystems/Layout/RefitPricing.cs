using System;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// Level prices (#1525 S7p). The host prices purchases from its config and a client prices
    /// its listing from the host's level-one offer; both go through here so they round the same.
    /// </summary>
    internal static class RefitPricing
    {
        /// <summary>
        /// Sequential levels cost <paramref name="levelOnePrice"/> times their requested-level
        /// multiplier. Selectable levels use the first multiplier for any first purchase and
        /// cost 0 once owned. Rounded half away from zero, never below 0; a null definition uses 1.
        /// </summary>
        public static int PriceFor(ShipUpgradeDefinition definition, int levelOnePrice, int currentLevel, int requestedLevel)
        {
            double multiplier = 1d;
            if (definition != null)
            {
                if (definition.SelectableLevels && currentLevel >= 1)
                    return 0;

                int count = definition.LevelPriceMultipliers.Count;
                int index = definition.SelectableLevels ? 0 : Math.Max(0, Math.Min(requestedLevel - 1, count - 1));
                multiplier = definition.LevelPriceMultipliers[index];
            }

            // In double on purpose: Mono may widen float arithmetic and .NET does not, so a float
            // product could round differently in game and in the regression suites.
            double price = Math.Round(levelOnePrice * multiplier, MidpointRounding.AwayFromZero);
            if (price <= 0d || double.IsNaN(price))
                return 0;
            // A misconfigured multiplier must not wrap to a negative price.
            return price >= int.MaxValue ? int.MaxValue : (int)price;
        }
    }
}
