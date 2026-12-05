using Unity.Netcode;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.ReserveCell
{
    /// <summary>#1760 W13-S2 applies the host's extra battery break in live sessions; discovered by the refit registry.</summary>
    internal sealed class ReserveCellEffect : IRefitEffect
    {
        private static bool _teardownRegistered;

        public ShipUpgradeId Id => ShipUpgradeId.ReserveCell;

        public void Apply(int level, RefitEffectContext context)
        {
            // Menu ticks can load an owned save as an offline host; they must not raise the break cap.
            int effective = InActiveSession() ? level : 0;
            if (effective >= 1 && !_teardownRegistered)
            {
                _teardownRegistered = true;
                ShipLayoutBootstrap.Registrations.Add("reserve cell", Teardown);
            }

            ReserveCellHost.Apply(effective, context.IsHost);
        }

        private static bool InActiveSession()
        {
            NetworkManager network = NetworkManager.Singleton;
            return StartOfRound.Instance != null && network != null && network.IsListening;
        }

        private static void Teardown()
        {
            _teardownRegistered = false;
            ReserveCellHost.Apply(0, false);
        }
    }
}
