using Y4NGZCompany.ShipSystems.Upgrades.FuelEfficiency;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed partial class ShipSystemsController
    {
        internal IFuelCostModifier FuelCostModifier;
        private ShipCommandController _preparedFuelRefits;

        private void PrepareFuelCostModifier()
        {
            bool isHost = NetworkRole.IsListeningServer();
            if (!isHost)
            {
                _preparedFuelRefits = null;
            }

            ShipCommandController command = ShipCommandController.Instance;
            if (isHost && command != null && _preparedFuelRefits != command)
            {
                // The first route can arrive before the refit controller's first tick. Its
                // existing refresh loads the host save and applies its effective refit levels.
                _preparedFuelRefits = command;
                command.RefreshUpgradeStateForTerminal();
            }

            FuelEfficiencyEffect.PrepareForQuote(this);
        }
    }
}
