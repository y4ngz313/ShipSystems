using System;
using System.Collections.Generic;
using Y4NGZCore.Modules;
using Y4NGZCore.Modules.Quota;
using Y4NGZCore.Modules.ShipSystems;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal static class RefitProviderRegistration
    {
        public static void Register(
            RefitRegistrations scope,
            IShipUpgradeStateProvider upgradeState,
            IExternalQuotaUnlockSource externalUnlocks,
            Func<IReadOnlyList<string>> upgradeCatalog)
        {
            if (scope == null)
                throw new ArgumentNullException(nameof(scope));

            if (ModuleCapabilityRegistry.Register(ModuleCapabilities.ShipUpgradeState, upgradeState))
            {
                scope.Add(ModuleCapabilities.ShipUpgradeState,
                    () => ModuleCapabilityRegistry.Unregister(ModuleCapabilities.ShipUpgradeState, upgradeState));
            }

            if (ModuleCapabilityRegistry.Register(ModuleCapabilities.ExternalQuotaUnlocks, externalUnlocks))
            {
                scope.Add(ModuleCapabilities.ExternalQuotaUnlocks,
                    () => ModuleCapabilityRegistry.Unregister(ModuleCapabilities.ExternalQuotaUnlocks, externalUnlocks));
            }

            if (QuotaUnlockCatalogs.Register(QuotaUnlockCategories.ShipUpgrade, upgradeCatalog))
            {
                scope.Add(QuotaUnlockCategories.ShipUpgrade,
                    () => QuotaUnlockCatalogs.Unregister(QuotaUnlockCategories.ShipUpgrade, upgradeCatalog));
            }
        }
    }
}
