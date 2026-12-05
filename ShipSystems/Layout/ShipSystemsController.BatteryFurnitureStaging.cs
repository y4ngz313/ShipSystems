using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Power;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// #1560 — the exterior battery's build-mode furniture anchor, staged on the host like the fuel
    /// chute's ensure (#1498). The world probe begins it once the station has finished building (its
    /// default pose exists); <see cref="Tick"/> runs one stage a frame, each on a frame with no other
    /// first-time world work:
    /// <list type="number">
    /// <item><c>FindAndPrepare</c>: an anchor already in the world (a saved one vanilla restored) is
    /// adopted as it is; otherwise the hidden unlockable is readied for vanilla's spawn (unlocked, out of
    /// storage). Its placed pose is not written.</item>
    /// <item><c>VanillaSpawnUnlockable</c>: vanilla's own <c>StartOfRound.SpawnUnlockable(id,
    /// useSavedPositionData: false)</c>, which restores an in-memory or saved placement and makes the
    /// host's NGO spawn.</item>
    /// <item><c>Configure</c>: the station adopts the anchor (id stamp, its default as the reset pose).</item>
    /// </list>
    /// Every stage first checks the staging still holds: ship systems on, still the host, the same ship
    /// world, a ship that has not started leaving since, the station still built. There is no local
    /// fallback: without an anchor the battery simply stays on its default mount. A client never stages;
    /// its world probe adopts the replicated anchor once it arrives.
    /// </summary>
    internal sealed partial class ShipSystemsController
    {
        private enum BatteryFurnitureStage
        {
            FindAndPrepare,
            VanillaSpawnUnlockable,
            Configure,
        }

        // A staging that stopped is not begun again sooner than this, so a lasting cause cannot churn.
        private const float BatteryFurnitureRetrySeconds = 5f;

        private bool _batteryFurnitureStageActive;
        private BatteryFurnitureStage _batteryFurnitureStageNext;
        private int _batteryFurnitureStageLastFrame = -1;
        private Transform _batteryFurnitureStageShip;
        private bool _batteryFurnitureStageShipWasLeaving;
        private BatteryFurnitureAnchor _batteryFurnitureStageAnchor;
        private float _batteryFurnitureRetryAt;
        private string _batteryFurnitureLastStopReason;

        /// <summary>
        /// One world-probe ensure, after the station's build: a client adopts the replicated anchor, the
        /// host (or an offline process) begins the staging. No stage runs in this call.
        /// </summary>
        private void EnsureBatteryFurniture()
        {
            if (_batteryFurnitureStageActive || _batteryStation == null || !_batteryStation.IsFurnitureReady ||
                _batteryStation.HasFurnitureAnchor)
            {
                return;
            }

            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.elevatorTransform == null)
                return;

            NetworkManager manager = NetworkManager.Singleton;
            if (manager != null && manager.IsListening && !manager.IsServer)
            {
                BatteryFurnitureRegistry.EnsureRegistered();
                if (BatteryFurnitureRegistry.TryFindSpawnedAnchor(out BatteryFurnitureAnchor anchor))
                    _batteryStation.AdoptFurnitureAnchor(anchor);
                return;
            }

            if (Time.unscaledTime < _batteryFurnitureRetryAt)
                return;

            _batteryFurnitureStageActive = true;
            _batteryFurnitureStageNext = BatteryFurnitureStage.FindAndPrepare;
            _batteryFurnitureStageShip = sor.elevatorTransform;
            _batteryFurnitureStageShipWasLeaving = sor.shipIsLeaving;
            _batteryFurnitureStageAnchor = null;
        }

        private void TickBatteryFurnitureStaging()
        {
            if (!_batteryFurnitureStageActive || _firstTimeWorldWorkThisFrame || _batteryFurnitureStageLastFrame == Time.frameCount)
                return;

            RunBatteryFurnitureStage();
            _firstTimeWorldWorkThisFrame = true;
        }

        private void RunBatteryFurnitureStage()
        {
            _batteryFurnitureStageLastFrame = Time.frameCount;
            string abortReason = BatteryFurnitureStagingAbortReason();
            if (abortReason != null)
            {
                AbortBatteryFurnitureStaging(abortReason);
                return;
            }

            BatteryFurnitureStage stage = _batteryFurnitureStageNext;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            string detail;
            bool finished;
            string stageAbortReason;
            try
            {
                detail = RunBatteryFurnitureStageStep(stage, out finished, out stageAbortReason);
            }
            catch
            {
                // Retrying a throwing stage would throw every frame: stop, and let the error surface.
                AbortBatteryFurnitureStaging("stage " + stage + " threw");
                throw;
            }

            double milliseconds = SlowTickElapsedMilliseconds(start);
            if (milliseconds >= 8d)
                ShipSystemsBootstrap.Log.LogWarning(
                    $"[LGUShipSystems.Perf] Battery.FurnitureStage.{stage} frame={Time.frameCount} took {milliseconds:0.00}ms ({detail}).");

            if (stageAbortReason != null)
            {
                AbortBatteryFurnitureStaging(stageAbortReason);
            }
            else if (finished)
            {
                _batteryFurnitureLastStopReason = null;
                FinishBatteryFurnitureStaging();
                ShipSystemsBootstrap.Log.LogInfo(
                    $"[LGUShipSystems.BatteryPlacement] Exterior battery furniture ready ({detail}, unlockableId={BatteryFurnitureRegistry.UnlockableId}).");
            }
        }

        private string BatteryFurnitureStagingAbortReason()
        {
            if (!SystemsEnabled)
                return "ship systems disabled";

            NetworkManager manager = NetworkManager.Singleton;
            if (manager != null && manager.IsListening && !manager.IsServer)
                return "no longer the host";

            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.elevatorTransform != _batteryFurnitureStageShip || !IsShipWorldReady())
                return "ship world gone";

            if (sor.shipIsLeaving && !_batteryFurnitureStageShipWasLeaving)
                return "ship leaving";

            if (_batteryStation == null || !_batteryStation.IsFurnitureReady)
                return "battery station gone";

            return null;
        }

        private string RunBatteryFurnitureStageStep(BatteryFurnitureStage stage, out bool finished, out string abortReason)
        {
            finished = false;
            abortReason = null;
            switch (stage)
            {
                case BatteryFurnitureStage.FindAndPrepare:
                    BatteryFurnitureRegistry.EnsureRegistered();
                    if (BatteryFurnitureRegistry.TryFindSpawnedAnchor(out BatteryFurnitureAnchor existing))
                    {
                        _batteryFurnitureStageAnchor = existing;
                        _batteryFurnitureStageNext = BatteryFurnitureStage.Configure;
                        return "existing anchor";
                    }

                    if (BatteryFurnitureRegistry.TryPrepareHostSpawn())
                    {
                        _batteryFurnitureStageNext = BatteryFurnitureStage.VanillaSpawnUnlockable;
                        return "no anchor, vanilla spawn prepared";
                    }

                    abortReason = "vanilla spawn unavailable; the battery keeps its default mount";
                    return "no anchor";

                case BatteryFurnitureStage.VanillaSpawnUnlockable:
                    switch (BatteryFurnitureRegistry.TrySpawnPreparedAnchor(out BatteryFurnitureAnchor spawned))
                    {
                        case BatteryFurnitureRegistry.HostSpawnResult.Spawned:
                            _batteryFurnitureStageAnchor = spawned;
                            _batteryFurnitureStageNext = BatteryFurnitureStage.Configure;
                            return "spawned";
                        case BatteryFurnitureRegistry.HostSpawnResult.AnchorAppeared:
                            _batteryFurnitureStageAnchor = spawned;
                            _batteryFurnitureStageNext = BatteryFurnitureStage.Configure;
                            return "anchor appeared, not spawned";
                        default:
                            abortReason = "vanilla spawn failed; the battery keeps its default mount";
                            return "spawn failed";
                    }

                default:
                    if (_batteryFurnitureStageAnchor == null)
                    {
                        abortReason = "the staged anchor was destroyed";
                        return "anchor gone";
                    }

                    _batteryStation.AdoptFurnitureAnchor(_batteryFurnitureStageAnchor);
                    finished = true;
                    return "adopted";
            }
        }

        /// <summary>Stops the staging; the next probe after the retry delay begins again. Each cause logs once.</summary>
        private void AbortBatteryFurnitureStaging(string reason)
        {
            if (!_batteryFurnitureStageActive)
                return;

            BatteryFurnitureStage stage = _batteryFurnitureStageNext;
            FinishBatteryFurnitureStaging();
            _batteryFurnitureRetryAt = Time.unscaledTime + BatteryFurnitureRetrySeconds;
            if (string.Equals(_batteryFurnitureLastStopReason, reason, System.StringComparison.Ordinal))
                return;

            _batteryFurnitureLastStopReason = reason;
            ShipSystemsBootstrap.Log.LogInfo(
                $"[LGUShipSystems.BatteryPlacement] Staged exterior battery furniture ensure stopped at {stage}: {reason}.");
        }

        private void FinishBatteryFurnitureStaging()
        {
            _batteryFurnitureStageActive = false;
            _batteryFurnitureStageShip = null;
            _batteryFurnitureStageAnchor = null;
        }

        /// <summary>
        /// Every slow tick, ship systems on or off: an anchor on a peer without a built station (battery
        /// gameplay off, a build in progress, the station torn down) is parked by vanilla's own
        /// <c>disableObject</c>, and unparked once the station exists. An unparked anchor's handle
        /// colliders come back after vanilla's fired sequence disabled them, unless this peer is placing it.
        /// </summary>
        private void SyncBatteryFurnitureParking()
        {
            IReadOnlyList<BatteryFurnitureAnchor> anchors = BatteryFurnitureAnchor.EnabledAnchors;
            if (anchors.Count == 0)
                return;

            bool park = !SystemsEnabled || _batteryStation == null || !_batteryStation.IsFurnitureReady;
            StartOfRound sor = StartOfRound.Instance;
            bool restoreColliders = !park && sor != null && !sor.suckingFurnitureOutOfShip;
            for (int i = 0; i < anchors.Count; i++)
            {
                BatteryFurnitureAnchor anchor = anchors[i];
                AutoParentToShip parent = anchor != null ? anchor.Parent : null;
                if (parent == null)
                    continue;

                if (parent.disableObject != park)
                    parent.disableObject = park;
                if (restoreColliders && !IsLocallyPlacing(anchor))
                    anchor.EnableHandleColliders();
            }
        }

        private static bool IsLocallyPlacing(BatteryFurnitureAnchor anchor)
        {
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            return manager != null && manager.InBuildMode &&
                   ShipFurnitureUnlockable.GetPlacingObject(manager) == anchor.Placeable;
        }
    }
}
