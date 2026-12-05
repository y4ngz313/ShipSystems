using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal readonly struct RefitPurchaseContext
    {
        public readonly ShipUpgradeId Upgrade;
        public readonly bool Enabled;
        public readonly bool QuotaUnlocked;
        public readonly bool InOrbit;
        public readonly bool ModInstalled;
        // The buyer's ledger level and the level asked for; the host fills both from its own
        // ledger and the request, never from anything else the client sent.
        public readonly int CurrentLevel;
        public readonly int RequestedLevel;
        public readonly bool TerminalPresent;
        public readonly int Cost;
        public readonly int Credits;

        public RefitPurchaseContext(
            ShipUpgradeId upgrade,
            bool enabled,
            bool quotaUnlocked,
            bool inOrbit,
            bool modInstalled,
            int currentLevel,
            int requestedLevel,
            bool terminalPresent,
            int cost,
            int credits)
        {
            Upgrade = upgrade;
            Enabled = enabled;
            QuotaUnlocked = quotaUnlocked;
            InOrbit = inOrbit;
            ModInstalled = modInstalled;
            CurrentLevel = currentLevel;
            RequestedLevel = requestedLevel;
            TerminalPresent = terminalPresent;
            Cost = cost;
            Credits = credits;
        }
    }

    /// <summary>A refit the host sells, at its level-one price.</summary>
    internal readonly struct RefitOffer
    {
        public readonly ShipUpgradeId Id;
        public readonly int Price;

        public RefitOffer(ShipUpgradeId id, int price)
        {
            Id = id;
            Price = price;
        }
    }

    internal static partial class RefitPurchaseRules
    {
        public static ShipUpgradePurchaseResult Evaluate(in RefitPurchaseContext c)
        {
            if (!ShipUpgradeCatalog.TryGet(c.Upgrade, out ShipUpgradeDefinition definition))
                return ShipUpgradePurchaseResult.NotAvailable;
            if (!c.Enabled)
                return ShipUpgradePurchaseResult.NotAvailable;
            if (!c.QuotaUnlocked)
                return ShipUpgradePurchaseResult.NotAvailable;
            if (!c.InOrbit)
                return ShipUpgradePurchaseResult.NotInOrbit;
            if (!c.ModInstalled)
                return ShipUpgradePurchaseResult.ModNotInstalled;
            if (!IsRequestableLevel(definition, c.CurrentLevel, c.RequestedLevel))
                return ShipUpgradePurchaseResult.NotAvailable;
            if (!c.TerminalPresent)
                return ShipUpgradePurchaseResult.NoTerminal;
            if (c.Credits < c.Cost)
                return ShipUpgradePurchaseResult.NotEnoughCredits;
            return ShipUpgradePurchaseResult.Success;
        }

        /// <summary>
        /// Whether <paramref name="requestedLevel"/> may be bought from
        /// <paramref name="currentLevel"/>: never outside 1..MaxLevel; any different level for a
        /// <see cref="ShipUpgradeDefinition.SelectableLevels"/> upgrade, including its first
        /// purchase; otherwise only the next level.
        /// </summary>
        public static bool IsRequestableLevel(ShipUpgradeDefinition definition, int currentLevel, int requestedLevel)
        {
            if (definition == null || requestedLevel < 1 || requestedLevel > definition.MaxLevel)
                return false;
            if (definition.SelectableLevels)
                return requestedLevel != currentLevel;
            return requestedLevel == currentLevel + 1;
        }

        /// <summary>
        /// The enabled, installed refits at their level-one <paramref name="price"/> (clamped to
        /// 0), ascending by ID. Level prices derive from it through <see cref="RefitPricing"/>.
        /// </summary>
        public static IReadOnlyList<RefitOffer> BuildOffers(
            Func<ShipUpgradeId, bool> enabled,
            Func<ShipUpgradeId, bool> modInstalled,
            Func<ShipUpgradeId, int> price)
        {
            IReadOnlyList<ShipUpgradeDefinition> catalog = ShipUpgradeCatalog.All;
            List<RefitOffer> offers = null;
            for (int i = 0; i < catalog.Count; i++)
            {
                ShipUpgradeId id = catalog[i].Id;
                if (!enabled(id) || !modInstalled(id))
                    continue;

                if (offers == null)
                    offers = new List<RefitOffer>(catalog.Count);
                offers.Add(new RefitOffer(id, Math.Max(0, price(id))));
            }

            if (offers == null)
                return Array.Empty<RefitOffer>();

            offers.Sort((left, right) => ((int)left.Id).CompareTo((int)right.Id));
            return offers.AsReadOnly();
        }
    }
}
