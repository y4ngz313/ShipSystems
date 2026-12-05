using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCompany.ShipSystems.Turret;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The turret console furniture, staged on the host like the battery's anchor. A probe
    /// polls <see cref="ShipTurretApi.IsUnlocked"/> (set on every peer by <c>TurretEffect.Apply</c>; never
    /// read inside a refit effect) and asks <see cref="TurretConsolePlacement.ResolveSpawnAction"/>: TURRET
    /// unlocked with no console begins the staging, level 0 with a console despawns it. The staging begins
    /// only with the ship at rest and not leaving, holds while the ship moves (vanilla's placements are world
    /// poses), and runs one stage a frame, each on a frame with no other first-time world work:
    /// <list type="number">
    /// <item><c>FindAndPrepare</c>: a console already in the world (one vanilla restored at load) is
    /// configured as it is; otherwise the hidden unlockable is readied for vanilla's spawn.</item>
    /// <item><c>VanillaSpawnUnlockable</c>: vanilla's own <c>StartOfRound.SpawnUnlockable(id,
    /// useSavedPositionData: false)</c>, which restores an in-memory or saved placement and makes the host's
    /// NGO spawn.</item>
    /// <item><c>Configure</c>: a valid saved pose or the layout's default, placed on every peer.</item>
    /// </list>
    /// After that, each probe takes a console held at the default along when a layout change moves it
    /// (<see cref="FollowTurretConsoleDefault"/>), and places it at the default again once vanilla zeroed its
    /// saved pose (<see cref="ReposeTurretConsoleAtDefault"/>).
    /// Ship systems on or off: the turret does not depend on them. A client never stages; its instance
    /// adopts itself (<see cref="TurretConsole.Enabled"/>), and a late joiner gets it from NGO and vanilla's
    /// unlockable sync.
    /// </summary>
    internal sealed partial class ShipSystemsController
    {
        private enum TurretConsoleStage
        {
            FindAndPrepare,
            VanillaSpawnUnlockable,
            Configure,
        }

        private const float TurretConsoleProbeSeconds = WorldProbeReadyIntervalSeconds;
        // A staging that stopped is not begun again sooner than this, so a lasting cause cannot churn.
        private const float TurretConsoleRetrySeconds = 5f;

        private bool _turretConsoleStageActive;
        private TurretConsoleStage _turretConsoleStageNext;
        private int _turretConsoleStageLastFrame = -1;
        private Transform _turretConsoleStageShip;
        private TurretConsole _turretConsoleStageConsole;
        // The console the host last placed; a different one (restored by vanilla) is placed once.
        private TurretConsole _turretConsoleConfigured;
        private float _turretConsoleNextProbeAt;
        private float _turretConsoleRetryAt;
        private string _turretConsoleLastStopReason;
        // The layout default the host last enforced against, and the ship it belongs to. Kept across a
        // despawn, so a console restored at the default of a layout it left follows the current one.
        private Transform _turretConsoleDefaultShip;
        private TurretConsoleDefaultPose _turretConsoleDefault;
        // The default's inputs at the last probe: a change is resolved once it holds for a probe, after the
        // physics step has synced any hull colliders the layout moved.
        private TurretConsoleDefaultFrame _turretConsoleSeenFrame;

        private void TickTurretConsoleStaging()
        {
            if (_turretConsoleStageActive)
            {
                if (_firstTimeWorldWorkThisFrame || _turretConsoleStageLastFrame == Time.frameCount)
                    return;

                if (RunTurretConsoleStage())
                    _firstTimeWorldWorkThisFrame = true;
                return;
            }

            if (Time.unscaledTime < _turretConsoleNextProbeAt)
                return;

            _turretConsoleNextProbeAt = Time.unscaledTime + TurretConsoleProbeSeconds;
            ProbeTurretConsole();
        }

        private void ProbeTurretConsole()
        {
            bool isHost = NetworkRole.IsListeningServer();
            bool worldReady = IsShipWorldReady();
            bool unlocked = ShipTurretApi.IsUnlocked;
            TurretConsole console = null;
            bool spawned = isHost && worldReady && TurretConsoleFurnitureRegistry.TryFindSpawnedConsole(out console);
            StartOfRound sor = StartOfRound.Instance;
            Transform ship = sor != null ? sor.elevatorTransform : null;
            // The console the host placed on this ship, whose saved pose vanilla zeroed.
            bool savedPoseCleared = spawned && ship != null && ReferenceEquals(console, _turretConsoleConfigured) &&
                                    _turretConsoleDefaultShip == ship && TurretConsoleFurnitureRegistry.IsSavedPoseCleared();
            switch (TurretConsolePlacement.ResolveSpawnAction(isHost, worldReady, unlocked, spawned, savedPoseCleared,
                        sor != null && sor.shipIsLeaving, sor != null && sor.suckingFurnitureOutOfShip,
                        ExternalBatteryStation.IsShipAtRest(), spawned && console.IsLocallyPlacing()))
            {
                case TurretConsoleSpawnAction.Spawn:
                    BeginTurretConsoleStaging();
                    return;
                case TurretConsoleSpawnAction.Despawn:
                    TurretConsoleFurnitureRegistry.DespawnHostConsole(console);
                    _turretConsoleConfigured = null;
                    ShipSystemsBootstrap.Log.LogInfo("[LGUShipSystems.TurretConsole] Turret console despawned: TURRET is not installed.");
                    return;
                case TurretConsoleSpawnAction.Repose:
                    ReposeTurretConsoleAtDefault(console, ship);
                    return;
            }

            if (!isHost || !worldReady || !unlocked || !spawned)
                return;

            // A console the host has not placed (vanilla restored it with the save): its pose is checked once.
            if (!ReferenceEquals(console, _turretConsoleConfigured))
            {
                BeginTurretConsoleStaging();
                return;
            }

            FollowTurretConsoleDefault(console);
        }

        /// <summary>
        /// Host: vanilla zeroed the saved pose of the console the host placed while it stayed spawned (a fired
        /// reset that kept TURRET, a challenge round's end). It goes to this layout's default, the pose the
        /// Configure stage gives a console with no saved pose and so the one a reload of that save gives, placed
        /// on every peer; vanilla's placement saves it again for a later joiner's unlockable sync.
        /// </summary>
        private void ReposeTurretConsoleAtDefault(TurretConsole console, Transform ship)
        {
            TurretConsoleDefaultPose pose = TurretConsoleFurnitureRegistry.ResolveDefaultPose(ship, console.transform);
            if (!TurretConsoleFurnitureRegistry.PlaceAtDefault(console, pose))
                return;

            _turretConsoleDefault = pose;
            ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems.TurretConsole] Turret console placed at the default again: vanilla cleared its saved pose ({pose}).");
        }

        /// <summary>
        /// Host only, like the battery's FollowMountIfHeld: when the layout default moved (a layout applied
        /// or changed after the console was placed), a console still held at the previous default is placed
        /// at the new one on every peer (PlaceShipObject + its ClientRpc, so NotifyMoved re-registers the stand
        /// everywhere); one a player put elsewhere stays there, re-levelled to the screen height above the ship
        /// floor under its stand when that floor moved. It waits, recording nothing, while the ship is not at
        /// rest, is leaving, the fired suck-out runs or the host is placing the console. A client's build mode
        /// is not replicated: a client placing it then confirms over the follow, as over any vanilla move.
        /// </summary>
        private void FollowTurretConsoleDefault(TurretConsole console)
        {
            StartOfRound sor = StartOfRound.Instance;
            Transform ship = sor != null ? sor.elevatorTransform : null;
            AutoParentToShip parent = console.Parent;
            if (ship == null || parent == null || _turretConsoleDefaultShip != ship || sor.shipIsLeaving || sor.suckingFurnitureOutOfShip ||
                !ExternalBatteryStation.IsShipAtRest() || console.IsLocallyPlacing())
            {
                return;
            }

            // The console's fixture layout (the applied layout for its face) and hierarchy reads only; the
            // hull is raycast once the changed inputs hold.
            TurretConsoleDefaultFrame frame = TurretConsoleFurnitureRegistry.ResolveDefaultFrame(ship, out _);
            if (!TurretConsolePlacement.ShouldResolveDefault(frame, ref _turretConsoleSeenFrame, _turretConsoleDefault.Frame))
                return;

            TurretConsoleDefaultPose next = TurretConsoleFurnitureRegistry.ResolveDefaultPose(ship, console.transform);
            // PlaceShipObject leaves the root's ship-frame pose in the offsets AutoParentToShip holds it at.
            float heldYaw = TurretConsolePlacement.YawOf(Quaternion.Euler(parent.rotationOffset) * Vector3.forward);
            TurretConsoleDefaultFollow follow = TurretConsolePlacement.ResolveDefaultFollow(parent.positionOffset, heldYaw,
                _turretConsoleDefault.RootLocal, _turretConsoleDefault.RootYaw, next.RootLocal, next.RootYaw);
            _turretConsoleDefault = next;
            if (follow == TurretConsoleDefaultFollow.Follow && TurretConsoleFurnitureRegistry.PlaceAtDefault(console, next))
                ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems.TurretConsole] Turret console at the previous default follows the new one ({next}).");
            else if (follow == TurretConsoleDefaultFollow.Adopt &&
                     TurretConsoleFurnitureRegistry.TryRelevelHeldConsole(console, next.Frame.UnsnappedLocal.y, out string relevelled))
                ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems.TurretConsole] Turret console a player placed is re-levelled for {next.Frame.Layout} ({relevelled}).");
        }

        private void BeginTurretConsoleStaging()
        {
            StartOfRound sor = StartOfRound.Instance;
            if (Time.unscaledTime < _turretConsoleRetryAt || sor == null || sor.elevatorTransform == null || sor.shipIsLeaving ||
                !ExternalBatteryStation.IsShipAtRest())
            {
                return;
            }

            _turretConsoleStageActive = true;
            _turretConsoleStageNext = TurretConsoleStage.FindAndPrepare;
            _turretConsoleStageShip = sor.elevatorTransform;
            _turretConsoleStageConsole = null;
        }

        /// <summary>One stage, or nothing when it stopped or holds; true when a stage ran.</summary>
        private bool RunTurretConsoleStage()
        {
            _turretConsoleStageLastFrame = Time.frameCount;
            string abortReason = TurretConsoleStagingAbortReason();
            if (abortReason != null)
            {
                AbortTurretConsoleStaging(abortReason);
                return false;
            }

            // Vanilla's spawn and PlaceShipObject read and write world poses, valid only with the ship parked.
            if (!ExternalBatteryStation.IsShipAtRest())
                return false;

            TurretConsoleStage stage = _turretConsoleStageNext;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            string detail;
            bool finished;
            string stageAbortReason;
            try
            {
                detail = RunTurretConsoleStageStep(stage, out finished, out stageAbortReason);
            }
            catch
            {
                // Retrying a throwing stage would throw every frame: stop, and let the error surface.
                AbortTurretConsoleStaging("stage " + stage + " threw");
                throw;
            }

            double milliseconds = SlowTickElapsedMilliseconds(start);
            if (milliseconds >= 8d)
                ShipSystemsBootstrap.Log.LogWarning(
                    $"[LGUShipSystems.Perf] TurretConsole.Stage.{stage} frame={Time.frameCount} took {milliseconds:0.00}ms ({detail}).");

            if (stageAbortReason != null)
            {
                AbortTurretConsoleStaging(stageAbortReason);
            }
            else if (finished)
            {
                _turretConsoleLastStopReason = null;
                FinishTurretConsoleStaging();
                ShipSystemsBootstrap.Log.LogInfo(
                    $"[LGUShipSystems.TurretConsole] Turret console ready ({detail}, unlockableId={TurretConsoleFurnitureRegistry.UnlockableId}).");
            }

            return true;
        }

        private string TurretConsoleStagingAbortReason()
        {
            if (!NetworkRole.IsListeningServer())
                return "no longer the host";

            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.elevatorTransform != _turretConsoleStageShip || !IsShipWorldReady())
                return "ship world gone";

            if (sor.shipIsLeaving)
                return "ship leaving";

            if (!ShipTurretApi.IsUnlocked)
                return "TURRET no longer installed";

            // Vanilla's PlaceShipObject would end the fired suck-out.
            if (sor.suckingFurnitureOutOfShip)
                return "furniture being sucked out of the ship";

            return null;
        }

        private string RunTurretConsoleStageStep(TurretConsoleStage stage, out bool finished, out string abortReason)
        {
            finished = false;
            abortReason = null;
            switch (stage)
            {
                case TurretConsoleStage.FindAndPrepare:
                    TurretConsoleFurnitureRegistry.EnsureRegistered();
                    if (TurretConsoleFurnitureRegistry.TryFindSpawnedConsole(out TurretConsole existing))
                    {
                        _turretConsoleStageConsole = existing;
                        _turretConsoleStageNext = TurretConsoleStage.Configure;
                        return "existing console";
                    }

                    if (TurretConsoleFurnitureRegistry.TryPrepareHostSpawn())
                    {
                        _turretConsoleStageNext = TurretConsoleStage.VanillaSpawnUnlockable;
                        return "no console, vanilla spawn prepared";
                    }

                    abortReason = "vanilla spawn unavailable";
                    return "no console";

                case TurretConsoleStage.VanillaSpawnUnlockable:
                    switch (TurretConsoleFurnitureRegistry.TrySpawnPreparedConsole(out TurretConsole spawned))
                    {
                        case TurretConsoleFurnitureRegistry.HostSpawnResult.Spawned:
                            _turretConsoleStageConsole = spawned;
                            _turretConsoleStageNext = TurretConsoleStage.Configure;
                            return "spawned";
                        case TurretConsoleFurnitureRegistry.HostSpawnResult.ConsoleAppeared:
                            _turretConsoleStageConsole = spawned;
                            _turretConsoleStageNext = TurretConsoleStage.Configure;
                            return "console appeared, not spawned";
                        default:
                            abortReason = "vanilla spawn failed";
                            return "spawn failed";
                    }

                default:
                    if (_turretConsoleStageConsole == null)
                    {
                        abortReason = "the staged console was destroyed";
                        return "console gone";
                    }

                    if (!TurretConsoleFurnitureRegistry.TryPlaceHostConsole(_turretConsoleStageConsole, out TurretConsoleDefaultPose resolvedDefault,
                            out string detail))
                    {
                        abortReason = "placement unavailable: " + detail;
                        return "not placed";
                    }

                    _turretConsoleConfigured = _turretConsoleStageConsole;
                    // First placement on this ship: the default it saw is the one to follow from. One already
                    // known (before a despawn) stays, so the next probes can take a console restored at it to
                    // the current default.
                    if (_turretConsoleDefaultShip != _turretConsoleStageShip)
                    {
                        _turretConsoleDefaultShip = _turretConsoleStageShip;
                        _turretConsoleDefault = resolvedDefault;
                    }
                    finished = true;
                    return detail;
            }
        }

        /// <summary>Stops the staging; the next probe after the retry delay begins again. Each cause logs once.</summary>
        private void AbortTurretConsoleStaging(string reason)
        {
            if (!_turretConsoleStageActive)
                return;

            TurretConsoleStage stage = _turretConsoleStageNext;
            FinishTurretConsoleStaging();
            _turretConsoleRetryAt = Time.unscaledTime + TurretConsoleRetrySeconds;
            if (string.Equals(_turretConsoleLastStopReason, reason, System.StringComparison.Ordinal))
                return;

            _turretConsoleLastStopReason = reason;
            ShipSystemsBootstrap.Log.LogInfo(
                $"[LGUShipSystems.TurretConsole] Staged turret console ensure stopped at {stage}: {reason}.");
        }

        private void FinishTurretConsoleStaging()
        {
            _turretConsoleStageActive = false;
            _turretConsoleStageShip = null;
            _turretConsoleStageConsole = null;
        }

        /// <summary>
        /// The ship world is loaded and the ship parked, the readiness the staging waits for. The
        /// console's first-ready truth log and its layout-change re-level wait for it too.
        /// </summary>
        internal static bool IsTurretConsoleShipReady()
        {
            return IsShipWorldReady() && ExternalBatteryStation.IsShipAtRest();
        }

        /// <summary>
        /// Host: the default the staging's follow holds for this console on this ship
        /// (<see cref="FollowTurretConsoleDefault"/> compares the held pose with it), for the layout-change re-level's
        /// <see cref="TurretConsolePlacement.LayoutRelevelLeftToFollow"/>. False when the follow does not own the console
        /// (not the one the host configured, or a default for another ship).
        /// </summary>
        internal static bool TryGetTurretConsoleFollowDefault(TurretConsole console, out Vector3 root, out float yaw)
        {
            ShipSystemsController controller = Instance;
            StartOfRound sor = StartOfRound.Instance;
            bool owns = controller != null && sor != null && console != null && ReferenceEquals(console, controller._turretConsoleConfigured) &&
                        controller._turretConsoleDefaultShip != null && controller._turretConsoleDefaultShip == sor.elevatorTransform;
            root = owns ? controller._turretConsoleDefault.RootLocal : default;
            yaw = owns ? controller._turretConsoleDefault.RootYaw : 0f;
            return owns;
        }
    }
}
