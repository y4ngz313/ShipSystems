using System.Collections;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// The console's truth log and its layout-change re-level. One Info line,
    /// <c>[LGUShipSystems.TurretConsole] Console truth (...)</c>, at the end of a frame with placements on this peer
    /// (several coalesce to one), once on the first Update with the ship world loaded and parked, and when the
    /// layout-change re-level fires; nothing per frame otherwise. The re-level runs the post-placement D29 rule
    /// (<see cref="TurretConsoleFurnitureRegistry.TryEnforceScreenHeight"/>) on this peer only, once per change of
    /// the console's layout (the applied layout's fixture layout for its face, as the host's default follow
    /// keys on), after a physics step has synced the new hull's colliders: a late joiner's console is
    /// placed before its replicated layout builds the hull it stands on.
    /// </summary>
    internal sealed partial class TurretConsole
    {
        private static readonly WaitForEndOfFrame EndOfFrame = new WaitForEndOfFrame();

        private int _truthPlacements;
        private string _truthReason;
        private bool _truthLevelled;
        private float _truthFromY;
        private float _truthToY;
        private bool _truthFlushQueued;
        private bool _truthFirstReadyLogged;
        private TurretConsoleLayoutWatch _layoutWatch;

        /// <summary>
        /// One vanilla placement on this peer, for the truth line at the end of the frame: its reason and the D29
        /// enforcement's outcome. Several in one frame make one line with the last one's numbers and the count. The
        /// placement levelled against the applied layout of the moment, which seeds the layout watch: a late
        /// joiner's console placed on the vanilla hull re-levels once its replicated layout applies, even when that
        /// happens before the console's first Update.
        /// </summary>
        internal void NotePlacement(string reason, bool levelled, float fromY, float toY)
        {
            TurretConsolePlacement.NoteAppliedLayout(ref _layoutWatch, ShipLayoutManager.FixtureLayout(TurretConsolePlacement.DefaultFace), Time.fixedTime);
            _truthPlacements++;
            _truthReason = reason;
            _truthLevelled = levelled;
            _truthFromY = fromY;
            _truthToY = toY;
            QueueTruthFlush();
        }

        // A placement noted before this instance is enabled flushes from its first Update.
        private void QueueTruthFlush()
        {
            if (_truthFlushQueued || _truthPlacements == 0 || !_referencesResolved || !isActiveAndEnabled)
                return;

            _truthFlushQueued = true;
            StartCoroutine(FlushPlacementTruth());
        }

        private IEnumerator FlushPlacementTruth()
        {
            yield return EndOfFrame;
            _truthFlushQueued = false;
            int count = _truthPlacements;
            _truthPlacements = 0;
            if (count == 0)
                yield break;

            string outcome = _truthLevelled ? $"levelled {_truthFromY:F3} -> {_truthToY:F3}" : "kept";
            LogTruth(count > 1 ? $"placement x{count}: {_truthReason}, {outcome}" : $"placement: {_truthReason}, {outcome}");
        }

        // From Update: a queued flush, the first-ready line and the layout-change re-level.
        private void TickTruth()
        {
            QueueTruthFlush();
            if (!_truthFirstReadyLogged && ShipSystemsController.IsTurretConsoleShipReady())
            {
                _truthFirstReadyLogged = true;
                LogTruth("first-ready");
            }

            TickLayoutRelevel();
        }

        private void TickLayoutRelevel()
        {
            TurretConsolePlacement.NoteAppliedLayout(ref _layoutWatch, ShipLayoutManager.FixtureLayout(TurretConsolePlacement.DefaultFace), Time.fixedTime);
            if (!_layoutWatch.Armed)
                return;

            StartOfRound sor = StartOfRound.Instance;
            bool free = sor != null && !sor.suckingFurnitureOutOfShip && _parent != null && !_parent.disableObject && !IsLocallyPlacing() &&
                        !TurretConsoleFurnitureRegistry.IsStored();
            if (!TurretConsolePlacement.TakeLayoutRelevel(ref _layoutWatch, Time.fixedTime, ShipSystemsController.IsTurretConsoleShipReady(), free))
                return;

            ShipLayoutType layout = _layoutWatch.Layout;
            float heldYaw = TurretConsolePlacement.YawOf(Quaternion.Euler(_parent.rotationOffset) * Vector3.forward);
            bool isHost = NetworkRole.IsServerOrNoManager();
            Vector3 followRoot = default;
            float followYaw = 0f;
            bool followHasDefault = isHost && ShipSystemsController.TryGetTurretConsoleFollowDefault(this, out followRoot, out followYaw);

            if (TurretConsolePlacement.LayoutRelevelLeftToFollow(isHost, followHasDefault, _parent.positionOffset, heldYaw, followRoot, followYaw))
            {
                LogTruth($"layout-change {layout}: at the follow's default, left to the host's follow");
                return;
            }

            bool levelled = TurretConsoleFurnitureRegistry.TryEnforceScreenHeight(_parent, out float fromY, out float toY);
            if (levelled)
                NotifyMoved();
            LogTruth(levelled ? $"layout-change {layout}: levelled {fromY:F3} -> {toY:F3}" : $"layout-change {layout}: kept");
        }

        // A deactivated GameObject drops its coroutines; a placement count left over flushes on the next enable. The
        // layout watch survives: a placement seeded it, and a layout applied while disabled re-levels on enable.
        private void ResetTruthOnDisable()
        {
            _truthFlushQueued = false;
        }

        internal void LogTruth(string trigger)
        {
            StartOfRound sor = StartOfRound.Instance;
            Transform ship = sor != null ? sor.elevatorTransform : null;
            string role = NetworkRole.IsServerOrNoManager() ? "host" : "client";
            float rootY = transform.position.y;
            string floorY = "none";
            string delta = "none";
            string offset = "none";
            if (ship != null && _parent != null)
            {
                Vector3 held = _parent.positionOffset;
                float heldYaw = TurretConsolePlacement.YawOf(Quaternion.Euler(_parent.rotationOffset) * Vector3.forward);
                if (TurretConsoleFurnitureRegistry.TryProbeFloorUnderStand(ship, held, heldYaw, transform, out _, out Vector3 floorWorld))
                {
                    floorY = floorWorld.y.ToString("F3");
                    delta = (rootY - floorWorld.y).ToString("F3");
                }

                offset = held.ToString("F3");
            }

            string screen = ScreenRenderer != null
                ? $"{ScreenRenderer.transform.position.y:F3} bounds {ScreenRenderer.bounds.center.y:F3}"
                : "none";
            string elevator = ship != null ? $"{ship.position:F3} scale {ship.lossyScale:F3}" : "none";
            ShipSystemsBootstrap.Log?.LogInfo(
                $"[LGUShipSystems.TurretConsole] Console truth ({trigger}, {role}, root y {rootY:F3}, ship floor y {floorY}, delta {delta}, " +
                $"offset {offset}, screen y {screen}, elevator {elevator}).");
        }
    }
}
