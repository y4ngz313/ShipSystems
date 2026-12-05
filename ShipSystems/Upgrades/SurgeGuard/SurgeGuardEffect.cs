using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.SurgeGuard
{
    /// <summary>#1760 S3 applies the host guard in live sessions; discovered by the refit registry.</summary>
    internal sealed class SurgeGuardEffect : IRefitEffect
    {
        private static bool _teardownRegistered;
        private static SurgeGuardPresentationTick _tick;

        public ShipUpgradeId Id => ShipUpgradeId.SurgeGuard;

        public void Apply(int level, RefitEffectContext context)
        {
            // Menu ticks can load an owned save as an offline host; they must not arm the guard.
            int effective = InActiveSession() ? level : 0;
            if (effective >= 1 && !_teardownRegistered)
            {
                _teardownRegistered = true;
                ShipLayoutBootstrap.Registrations.Add("surge guard", Teardown);
            }

            SurgeGuardHost.Apply(effective, context.IsHost);

            // The arc is local presentation on every peer; warm it here, never on the hit path.
            if (effective >= 1)
            {
                SurgeGuardArc.Wanted = true;
                SurgeGuardArc.Prepare();
                Transform root = context.ShipRoot;
                if (root != null && (_tick == null || _tick.gameObject != root.gameObject))
                {
                    DestroyTick();
                    _tick = root.gameObject.AddComponent<SurgeGuardPresentationTick>();
                }
            }
            else
            {
                DestroyTick();
                SurgeGuardArc.Teardown();
            }
        }

        private static bool InActiveSession()
        {
            NetworkManager network = NetworkManager.Singleton;
            return StartOfRound.Instance != null && network != null && network.IsListening;
        }

        private static void Teardown()
        {
            _teardownRegistered = false;
            SurgeGuardHost.Apply(0, false);
            DestroyTick();
            SurgeGuardArc.Teardown();
        }

        private static void DestroyTick()
        {
            if (_tick != null)
                UnityEngine.Object.Destroy(_tick);
            _tick = null;
        }
    }
}
