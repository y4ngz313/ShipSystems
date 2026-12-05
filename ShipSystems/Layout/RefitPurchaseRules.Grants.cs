using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The host's inputs to a free upgrade grant (#1702): <see cref="RefitPurchaseContext"/>
    /// without the requested level, terminal, price and credits. The host fills every field from
    /// its own config, phase and ledger; the level a grant adds is derived from
    /// <see cref="CurrentLevel"/>, never supplied by the caller.
    /// </summary>
    internal readonly struct RefitGrantContext
    {
        public readonly ShipUpgradeId Upgrade;
        public readonly bool Enabled;
        public readonly bool QuotaUnlocked;
        public readonly bool InOrbit;
        public readonly bool ModInstalled;
        public readonly int CurrentLevel;

        public RefitGrantContext(
            ShipUpgradeId upgrade,
            bool enabled,
            bool quotaUnlocked,
            bool inOrbit,
            bool modInstalled,
            int currentLevel)
        {
            Upgrade = upgrade;
            Enabled = enabled;
            QuotaUnlocked = quotaUnlocked;
            InOrbit = inOrbit;
            ModInstalled = modInstalled;
            CurrentLevel = currentLevel;
        }
    }

    // The free-grant half (#1702). Its own file so the suites that link only the purchase half
    // need no grant types.
    internal static partial class RefitPurchaseRules
    {
        /// <summary>
        /// A free grant of the next level: the gates <see cref="Evaluate"/> applies to a
        /// purchase, in the same order, minus terminal and credits. A sequential upgrade is
        /// granted <c>CurrentLevel + 1</c> while <see cref="IsRequestableLevel"/> allows it. A
        /// <see cref="ShipUpgradeDefinition.SelectableLevels"/> upgrade is granted ownership only
        /// (level 1 from 0); once owned it answers AlreadyOwned, so a grant never changes the
        /// crew's chosen selection. <paramref name="grantLevel"/> is the granted level, 0 for
        /// every other answer.
        /// </summary>
        public static ShipUpgradeGrantResult EvaluateGrant(in RefitGrantContext c, out int grantLevel)
        {
            grantLevel = 0;
            if (!ShipUpgradeCatalog.TryGet(c.Upgrade, out ShipUpgradeDefinition definition))
                return ShipUpgradeGrantResult.UnknownUpgrade;
            if (!c.Enabled)
                return ShipUpgradeGrantResult.Disabled;
            if (!c.QuotaUnlocked)
                return ShipUpgradeGrantResult.Locked;
            if (!c.InOrbit)
                return ShipUpgradeGrantResult.WrongPhase;
            if (!c.ModInstalled)
                return ShipUpgradeGrantResult.RequiredModMissing;

            int next = c.CurrentLevel + 1;
            if ((definition.SelectableLevels && c.CurrentLevel >= 1)
                || !IsRequestableLevel(definition, c.CurrentLevel, next))
                return ShipUpgradeGrantResult.AlreadyOwned;

            grantLevel = next;
            return ShipUpgradeGrantResult.Granted;
        }

        /// <summary>
        /// The upgrade a grant names: the enum member name of a catalogue upgrade, trimmed, in
        /// any case. False for a blank ID, a number, a comma-separated list and any other name;
        /// <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/> would turn the first two
        /// into some other upgrade.
        /// </summary>
        public static bool TryResolveUpgradeName(string upgradeId, out ShipUpgradeId upgrade)
        {
            upgrade = default;
            string name = upgradeId?.Trim();
            if (string.IsNullOrEmpty(name))
                return false;

            IReadOnlyList<ShipUpgradeDefinition> catalog = ShipUpgradeCatalog.All;
            for (int i = 0; i < catalog.Count; i++)
            {
                ShipUpgradeId id = catalog[i].Id;
                // An ID with no enum member prints as its number.
                if (Enum.IsDefined(typeof(ShipUpgradeId), id)
                    && string.Equals(id.ToString(), name, StringComparison.OrdinalIgnoreCase))
                {
                    upgrade = id;
                    return true;
                }
            }

            return false;
        }
    }
}
