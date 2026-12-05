using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.Beacon
{
    /// <summary>
    /// #1560 the Brighter Floodlights refit (config stem Beacon): level 1 brightens the two roof floodlights, level 2 also sweeps the
    /// lamp head. Visual only, so it runs on every peer at the host-effective level. Found by
    /// <see cref="RefitEffects.RegisterFromAssembly"/>. <c>Apply(0)</c>, which
    /// <see cref="RefitEffectLifecycle"/> sends before every layout rebuild, restores the vanilla
    /// lamps and forgets the rig, so the next pass re-resolves them from the live scene.
    /// </summary>
    internal sealed class BeaconEffect : IRefitEffect
    {
        private readonly BeaconPresentation _presentation = new BeaconPresentation();
        private Transform _rigRoot;
        private BeaconPresentationTick _tick;
        private bool _disposed;

        public ShipUpgradeId Id => ShipUpgradeId.Beacon;

        internal BeaconEffect()
        {
            ShipLayoutBootstrap.Registrations.Add("beacon", Dispose);
        }

        public void Apply(int level, RefitEffectContext context)
        {
            if (_disposed) return;
            // Nothing off a live session: the menu tick reloads the save as offline host.
            int effective = InActiveSession() ? level : 0;
            Transform root = context.ShipRoot;
            if (effective <= 0 || root == null)
            {
                _presentation.Restore();
                DestroyTick();
                _rigRoot = null;
                return;
            }

            if (!_presentation.HasLiveRig || _rigRoot != root)
            {
                _presentation.Restore();
                BeaconSceneRig rig = BeaconSceneRig.TryResolve(root);
                if (rig == null)
                {
                    DestroyTick();
                    _rigRoot = null;
                    return;
                }
                _presentation.Attach(rig);
                _rigRoot = root;
            }

            if (_tick == null || _tick.gameObject != root.gameObject)
            {
                DestroyTick();
                _tick = root.gameObject.AddComponent<BeaconPresentationTick>();
            }
            _tick.Effect = this;

            _presentation.Apply(effective, LightsOn(), ShipSystemsApi.IsShipPowerOnline(), BeaconConfig.Current);
        }

        internal void Refresh(float deltaTime)
        {
            if (_disposed) return;
            _presentation.Tick(deltaTime, LightsOn(), ShipSystemsApi.IsShipPowerOnline(), BeaconConfig.Current);
        }

        private void Dispose()
        {
            if (_disposed) return;
            _presentation.Restore();
            DestroyTick();
            _rigRoot = null;
            _disposed = true;
        }

        private void DestroyTick()
        {
            if (_tick != null)
            {
                _tick.Effect = null;
                UnityEngine.Object.Destroy(_tick);
            }
            _tick = null;
        }

        private static bool LightsOn()
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null)
                return true;
            ShipLights lights = round.shipRoomLights;
            return lights == null || lights.areLightsOn;
        }

        private static bool InActiveSession()
        {
            NetworkManager network = NetworkManager.Singleton;
            return StartOfRound.Instance != null && network != null && network.IsListening;
        }
    }
}
