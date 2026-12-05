using UnityEngine;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The fuel chute's upkeep once the staging configured it. The host keeps it inside the
    /// hull: a layout change runs rule 1d and a fired reset runs the pose decision again, each
    /// placed on every peer. A client, whose replica Netcode spawns inactive, finds it with a walk over
    /// the spawned objects at most once a second.
    /// </summary>
    internal sealed partial class ShipSystemsController
    {
        private const float FuelChuteReplicaScanSeconds = 1f;

        private float _fuelChuteReplicaScanAt;
        private float _fuelChutePlacementProbeAt;
        // Host: the ship and layout the chute's pose was last decided against.
        private Transform _fuelChuteResolvedShip;
        private ShipLayoutType _fuelChuteResolvedLayout;
        // Host: the layout the last probe saw; a change is resolved once it holds for a second probe.
        private ShipLayoutType _fuelChuteSeenLayout;
        // Host: set by the fired reset; the pose decision runs again once the ship is parked.
        private bool _fuelChuteReposeDue;

        /// <summary>Host: the chute's pose was just decided against this ship and the applied layout.</summary>
        private void RecordFuelChuteResolved(Transform ship)
        {
            _fuelChuteResolvedShip = ship;
            _fuelChuteResolvedLayout = FuelChuteFurnitureRegistry.ResolveChuteLayout();
            _fuelChuteSeenLayout = _fuelChuteResolvedLayout;
            _fuelChuteReposeDue = false;
        }

        /// <summary>
        /// Every peer, from Core's RunReset (after vanilla's ResetShip): on the host the fired reset
        /// zeroed the chute's saved pose and may revert the hull, so the pose decision runs again.
        /// </summary>
        internal void OnFuelChuteShipReset()
        {
            if (_fuelChute != null && NetworkRole.IsServerOrNotListening())
                _fuelChuteReposeDue = true;
        }

        /// <summary>
        /// Host, from Tick, at most once per world probe interval. With the ship parked, not leaving, no
        /// fired suck-out and the host not placing the chute (the turret console's follow gates), a due
        /// fired re-pose runs; otherwise a layout change that held for a probe runs rule 1d.
        /// </summary>
        private void TickFuelChutePlacement()
        {
            if (_fuelChute == null || _fuelStageActive || Time.unscaledTime < _fuelChutePlacementProbeAt)
                return;

            _fuelChutePlacementProbeAt = Time.unscaledTime + WorldProbeReadyIntervalSeconds;
            if (!NetworkRole.IsServerOrNotListening())
                return;

            StartOfRound sor = StartOfRound.Instance;
            Transform ship = sor != null ? sor.elevatorTransform : null;
            // PlaceShipObject reads and writes world poses, valid only with the ship parked, and would end
            // the fired suck-out.
            if (ship == null || ship != _fuelChuteResolvedShip || sor.shipIsLeaving || sor.suckingFurnitureOutOfShip ||
                !ExternalBatteryStation.IsShipAtRest() || FuelChuteFurnitureRegistry.IsLocallyPlacing())
            {
                return;
            }

            GameObject root = _fuelChute.gameObject;
            if (_fuelChuteReposeDue)
            {
                FuelChuteFurnitureRegistry.PlaceHostChute(root, "fired");
                RecordFuelChuteResolved(ship);
                return;
            }

            ShipLayoutType layout = FuelChuteFurnitureRegistry.ResolveChuteLayout();
            if (!FuelChutePlacementRules.ShouldResolveLayout(layout, ref _fuelChuteSeenLayout, _fuelChuteResolvedLayout))
                return;

            ShipLayoutType previous = _fuelChuteResolvedLayout;
            _fuelChuteResolvedLayout = layout;
            FuelChuteFurnitureRegistry.FollowHullLayout(root, previous, layout);
        }

        /// <summary>Client: the inactive replica Netcode spawned, looked for at most once a second.</summary>
        private bool TryFindFuelChuteReplica(out GameObject root, out FuelChuteController controller)
        {
            root = null;
            controller = null;
            if (Time.unscaledTime < _fuelChuteReplicaScanAt)
                return false;

            _fuelChuteReplicaScanAt = Time.unscaledTime + FuelChuteReplicaScanSeconds;
            return FuelChuteFurnitureRegistry.TryFindSpawnedReplica(out root, out controller);
        }
    }
}
