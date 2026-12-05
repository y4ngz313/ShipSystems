using Unity.Netcode;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.BatteryShield
{
    /// <summary>
    /// #1525 S7c the Battery Shield refit: the host installs its damage modifier and every peer
    /// presents the emitter, field and hum. Found by <see cref="RefitEffects.RegisterFromAssembly"/>.
    /// </summary>
    internal sealed class BatteryShieldEffect : IRefitEffect
    {
        private static bool _teardownRegistered;

        public ShipUpgradeId Id => ShipUpgradeId.BatteryShield;

        public void Apply(int level, RefitEffectContext context)
        {
            // Nothing off a live session: the menu tick reloads the save as offline host (ShipCommandController.cs:152,568-581,1492-1498).
            int effective = InActiveSession() ? level : 0;
            if (effective >= 1 && !_teardownRegistered)
            {
                _teardownRegistered = true;
                ShipLayoutBootstrap.Registrations.Add("battery shield", Teardown);
            }

            BatteryShieldHost.Apply(effective, context.IsHost);
            // The level is host-effective: 0 on every peer when the host disabled the upgrade.
            BatteryShieldPresenter.Apply(effective >= 1);
        }

        private static bool InActiveSession()
        {
            NetworkManager network = NetworkManager.Singleton;
            return StartOfRound.Instance != null && network != null && network.IsListening;
        }

        private static void Teardown()
        {
            _teardownRegistered = false;
            BatteryShieldHost.Apply(0, false);
            BatteryShieldPresenter.Apply(false);
        }
    }
}
