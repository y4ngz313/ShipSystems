using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core.Compat;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCore.Modules.Environment;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed partial class ShipSystemsController : MonoBehaviour
    {
        // Fuel and power named messages are owned by this controller.
        private const string MsgPowerState = "LGUShipSystems.PowerState";
        // Host -> the one client whose lever departure the host refused for an outage; no payload.
        private const string MsgLeverDepartureRefused = "LGUShipSystems.LeverDepartureRefused.v1";
        private const string MsgFuelRouteDenied = "LGUShipSystems.FuelRouteDenied";
        private const string MsgFuelChuteFeedback = "LGUShipSystems.FuelChuteFeedback";
        private const string MsgFuelChuteToggleRequest = "LGUShipSystems.FuelChuteToggleRequest";
        private const string MsgFuelChuteState = "LGUShipSystems.FuelChuteState";
        private const string MsgAbilityEvent = "LGUShipSystems.AbilityEvent";
        private const string MsgBatteryRestore = "LGUShipSystems.BatteryRestore";
        private const string MsgTechnicianRepair = "LGUShipSystems.TechnicianRepair";
        private const float WorldProbeReadyIntervalSeconds = 0.4f;
        private const float WorldProbeMissingShipIntervalSeconds = 1.5f;
        private const float SlowTickIntervalSeconds = 0.1f;
        private const float SlowTickPerfReportIntervalSeconds = 30f;
        // The report is a warning, so it is emitted only when there is something to warn about.
        //
        // Derivation of the two thresholds, neither of them a round number picked to be quiet:
        // 5 ms/s is 0.5 % of a one-second budget, the point at which a background pass stops being
        // free and starts being a share of the frame time worth naming; and 4 ms in one call is a
        // quarter of a 16.7 ms frame at 60 fps, which is the same figure BlacksiteLandingSearch
        // budgets a whole search slice at. Below both, the window is closed and re-armed silently:
        // nothing is accumulated across a quiet window, so a later busy window still measures only
        // itself.
        private const double SlowTickPerfReportRateMillisecondsPerSecond = 5d;
        private const double SlowTickPerfReportSingleCallMilliseconds = 4d;
        private static readonly string[] SlowTickPerfStepNames =
        {
            "EnsureNetworkHandlers",
            "TrackShipPhaseReset",
            "ServerMaintenance",
            "IsShipWorldReady",
            "EnsureWorldSystems"
        };
        // The controller Tick's own sub-steps are timed every frame (one timestamp per step
        // boundary, no allocation) and a Tick over this budget names its largest, at most once per
        // interval. 20 ms is the frame budget held for the lobby hitch.
        private const double TickPerfReportMilliseconds = 20d;
        private const float TickPerfReportIntervalSeconds = 30f;
        private static readonly string[] TickPerfStepNames =
        {
            "BatteryWarnings",
            "RunSlowTick",
            "ServerTickFuelChute",
            "BatteryStation",
            "FuelChuteStage",
            "FuelMonitor"
        };
        // The station build and the fuel chute's first ensure are reported together once both ran.
        private const double WorldFirstBuildPerfReportMilliseconds = 20d;

        private const int AbilityBatteryBroken = 3;
        private const int AbilityBatteryFailureSequence = 4;
        private const int AbilityBatterySabotageHit = 5;
        private const int AbilityBatteryRestored = 6;
        private const int AbilityBatteryCritical = 7;
        private const int AbilityBatteryRestoredSpare = 8;
        private const int AbilityBatterySabotageHitCritical = 10;
        private const int AbilityBatteryAlarmStop = 11;

        internal static ShipSystemsController Instance { get; private set; }

        /// <summary>
        /// The fuel/power <c>LGUShipSystems.*</c> named-message handlers and their latch.
        /// See <see cref="BuildNetworkHandlers"/> for how the latch is keyed.
        ///
        /// <para>Built lazily rather than in a field initialiser: the handler list uses
        /// instance method groups, which a field initialiser may not reference, and a
        /// <c>MonoBehaviour</c> constructor is the wrong place to do work Unity may run on the
        /// loading thread.</para>
        /// </summary>
        private NamedMessageRegistration _networkHandlers;

        private float _nextStateBroadcastAt;
        private float _nextWorldProbeAt;
        private bool _lastInShipPhase = true;
        private float _nextSlowTickAt;
        private bool _shipWorldReady;
        private readonly double[] _slowTickPerfStepTotals = new double[SlowTickPerfStepNames.Length];
        private readonly double[] _slowTickPerfStepMaxima = new double[SlowTickPerfStepNames.Length];
        private double _slowTickPerfTotalMilliseconds;
        private int _slowTickPerfCalls;
        // The slowest single pass in the window, which is the half of the threshold the per-step
        // maxima cannot answer: a pass can be cheap in every step and still be expensive as a whole.
        private double _slowTickPerfMaxPassMilliseconds;
        private float _slowTickPerfWindowStartedAt = -1f;
        private float _nextSlowTickPerfReportAt;
        private readonly long[] _tickPerfStamps = new long[TickPerfStepNames.Length + 1];
        private float _nextTickPerfReportAt;
        // Set on a frame that already paid first-time world work (the ship world became
        // ready, a battery build row ran, or a fuel chute ensure stage ran), so the fuel readout's
        // first tick lands on another frame. Cleared at the top of every Tick.
        private bool _firstTimeWorldWorkThisFrame;
        private bool _fuelMonitorStarted;

        private float _power;
        private float _fuel;
        private bool _fuelInitialized;
        private float _reservedRouteFuel;
        private ShipFuelRouteRequest _reservedFuelRoute;
        private string _reservedFuelRouteKey = string.Empty;
        private string _currentFuelConstellationKey = string.Empty;
        private bool _pendingRouteFuelAuthorization;
        private int _pendingRouteFuelRouteIndex = -1;
        private int _pendingRouteFuelPreviousLevelIndex = -1;
        private string _pendingRouteFuelRouteKey = string.Empty;
        private bool _shipPowerOnline = true;
        private bool _batteryBroken;
        private bool _restoreObjectiveActive;
        private bool _restoreUsesSpareBattery;
        private bool _spareBatterySpawnedForEmergency;
        private NetworkObject _spawnedSpareBatteryNetworkObject;
        private float _nextRestoreItemFallbackCheckAt;
        // The emergency restore fallback's candidate set barely moves between ticks, so its
        // FindObjectsOfType<GrabbableObject>(true) heap walk is snapshotted here and reused; the
        // periodic tick refreshes at most every 10s, and the one-shot entry points force a fresh
        // scan so a just-dropped apparatus counts.
        private const float OutageItemScanLifetimeSeconds = 10f;
        private static GrabbableObject[] _outageItemScan = Array.Empty<GrabbableObject>();
        private static float _outageItemScanExpiresAt = float.NegativeInfinity;
        // Set for the length of a break's restore-item setup. Its first scan is the fresh,
        // forced one; the spare search after it shares that snapshot instead of walking the heap again.
        private static bool _restoreItemScanSharedForBreak;
        private static bool _restoreItemScanTakenForBreak;
        private static int _restoreItemScansForBreak;
        // The takeover/presentation scopes live in Core's ShipPresentationScopes so
        // they coordinate both split ship plugins. This side keeps only its own deferral
        // shadows below and subscribes to the scope-change events in Awake.
        private bool _primaryMapScreenPowerDeferred;
        private bool _deferredPrimaryMapScreenPowerOnline;
        // Power-visual requests that arrived while the full-wall takeover owned
        // the monitors. Vanilla SwitchScreenOn rewrites the Cube.001 material
        // slot outright, so replaying it mid-takeover snaps the large monitor
        // back to the vanilla map view; we hold the request and apply it once
        // the takeover releases the wall.
        private bool _powerVisualDeferred;
        private bool _deferredPowerVisualOnline;
        // Change-guards. These track what was last *applied* to the
        // world / last *received* off the wire, not what was requested, so the
        // periodic 2.5 s broadcast and a late joiner's first payload still land:
        // a null cache means "unknown", which always applies once. Anything that
        // can desync the visuals from the cache (round reset, monitor takeover)
        // invalidates them instead of trusting the last value.
        private bool? _appliedPowerVisualOnline;
        private bool? _appliedEmergencyProtocolActive;
        private bool? _appliedEmergencyInteractionLockout;
        private bool? _lastReceivedPowerOnline;
        private bool? _lastReceivedBatteryBroken;
        private float _nextPowerDeltaBroadcastAt;
        private float _lastBatteryFeedbackAt;
        private Coroutine _batteryFailureServerCoroutine;
        private Coroutine _batteryFailureLocalEffectsCoroutine;
#pragma warning disable CS0649, CS0169
        private AudioClip _batteryAlarmClip;
        private AudioClip _batteryThudClip;
        private AudioClip _batteryFaultClip;
        private AudioClip _batteryPowerDownClip;
        private AudioClip _batteryDockClip;
        private AudioClip _batteryWorkingLoopClip;
        private AudioClip _batteryBrokenLoopClip;
        private AudioClip _batteryHitMonsterClip;
        private bool _batteryAudioLoadStarted;
        private AudioSource _shipCueSource;
#pragma warning restore CS0649, CS0169
        private bool _loggedMonitorWallState;
        private readonly List<MeshRenderer> _shipScreenRenderers = new List<MeshRenderer>();
        private readonly List<Material[]> _shipScreenOriginalMaterials = new List<Material[]>();
        private readonly List<Material[]> _shipScreenBlackMaterials = new List<Material[]>();
        private Material _shipScreenBlackMaterial;
        private bool _shipScreenPowerOff;
        // The monitor wall's renderers, walked once on a working frame and reused by the
        // screen blackout and the power-off census until the wall or one of them is destroyed.
        private const float MonitorWallPrewarmIntervalSeconds = 2f;
        private const string MonitorWallPath = "Environment/HangarShip/ShipModels2b/MonitorWall";
        private Transform _monitorWallRoot;
        private MeshRenderer[] _monitorWallRenderers = Array.Empty<MeshRenderer>();
        private float _nextMonitorWallPrewarmAt;
        // Bit 1: the blackout material step has logged its first run; bit 2: the wall walk has.
        private int _monitorWallPrewarmLoggedSteps;
        private bool _monitorWallCensusPending;
        // The per-frame budget the local battery-failure cosmetics share (station drop/smoke,
        // failure-sequence cue, surge, light list, flicker, first blackout, census).
        private readonly BatteryFailureStageBudget _failureStages = new BatteryFailureStageBudget();

        private ExternalBatteryStation _batteryStation;
        private FuelChuteController _fuelChute;
        private bool _fuelChuteOpen;
        private float _fuelChuteIdleCloseAt;

        internal float Power => _power;
        internal BatteryFailureStageBudget FailureStages => _failureStages;
        internal float Fuel
        {
            get
            {
                EnsureFuelInitialized();
                return _fuel;
            }
        }

        private float _replicatedFuelCapacity;
        internal float FuelCapacity => !NetworkRole.IsListeningServer() && HasReceivedFuelState ? Mathf.Max(1f, _replicatedFuelCapacity) : ShipFuelConfig.TankSize;
        private readonly BatteryWarningDisplay _batteryWarnings = new BatteryWarningDisplay();
        internal float ReservedRouteFuel => _reservedRouteFuel;
        internal bool FuelChuteOpen => _fuelChuteOpen;
        internal bool ShipPowerOnline => !SystemsEnabled || _shipPowerOnline;
        internal bool BatteryBroken => SystemsEnabled && _batteryBroken;
        internal bool EmergencyProtocolActive => SystemsEnabled && (_batteryBroken || !_shipPowerOnline);
        internal bool RestoreObjectiveActive => SystemsEnabled && _restoreObjectiveActive;

        internal static void EnsureInstance()
        {
            if (Instance != null) return;

            GameObject go = new GameObject("LGUShipSystems_Controller");
            DontDestroyOnLoad(go);
            go.AddComponent<ShipSystemsController>();
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            ResetRunState(fullPower: true);
            // Preload battery SFX now: the working loop must already be playing
            // the moment the ship lands, not 1-2 s later while clips stream in.
            EnsureBatteryAudioClips();

            // The presentation scopes live in Core. This side's stake in them is
            // the deferred power visuals: replay them the moment a takeover releases the wall.
            Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.ExternalTakeoverChanged +=
                OnExternalTakeoverScopeChanged;
            Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.PrimaryTakeoverChanged +=
                OnPrimaryTakeoverScopeChanged;
        }

        internal void Shutdown()
        {
            StopShipAudio();
            UnregisterNetworkHandlers();
            Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.ExternalTakeoverChanged -=
                OnExternalTakeoverScopeChanged;
            Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.PrimaryTakeoverChanged -=
                OnPrimaryTakeoverScopeChanged;
            _appliedPowerVisualOnline = null;
            _appliedEmergencyProtocolActive = null;
            _lastReceivedPowerOnline = null;
            _lastReceivedBatteryBroken = null;
            StopBatteryFailureSequences();
            SetShipAlarmAnimation(active: false);
            // Before the battery teardown: the abort's first-build line still holds its build figures.
            AbortFuelChuteStaging("controller shutdown");
            AbortBatteryFurnitureStaging("controller shutdown");
            AbortTurretConsoleStaging("controller shutdown");
            _batteryStation?.Destroy();
            if (_fuelChute != null)
                Destroy(_fuelChute.gameObject);
            _fuelChute = null;
            // Hands the GI slot back and tears the offscreen rig down. Registrations
            // outlive the session by design; only leases and hardware bindings are dropped.
            FuelMonitorDisplay.Shutdown();
            _batteryWarnings.Destroy();
            if (Instance == this) Instance = null;
        }

        internal void Tick()
        {
            long[] stamps = _tickPerfStamps;
            stamps[0] = System.Diagnostics.Stopwatch.GetTimestamp();
            _firstTimeWorldWorkThisFrame = false;
            _batteryWarnings.Tick(BatteryBroken);
            stamps[1] = System.Diagnostics.Stopwatch.GetTimestamp();
            if (Time.unscaledTime >= _nextSlowTickAt)
            {
                _nextSlowTickAt = Time.unscaledTime + SlowTickIntervalSeconds;
                RunSlowTick();
            }

            stamps[2] = System.Diagnostics.Stopwatch.GetTimestamp();
            if (NetworkRole.IsListeningServer())
            {
                ServerTickFuelChute();
            }

            stamps[3] = System.Diagnostics.Stopwatch.GetTimestamp();
            stamps[4] = stamps[3];
            stamps[5] = stamps[3];
            bool fuelMonitorFirstTick = false;
            if (_shipWorldReady && SystemsEnabled)
            {
                _batteryStation?.Tick();
                if (_batteryStation != null && _batteryStation.BuildAdvancedThisFrame)
                    _firstTimeWorldWorkThisFrame = true;
                TickMonitorWallPrewarm();
                TickMonitorWallCensus();
                // The host's staged battery furniture anchor, one stage on a frame with no
                // other first-time world work.
                TickBatteryFurnitureStaging();
                stamps[4] = System.Diagnostics.Stopwatch.GetTimestamp();

                // The host's staged fuel chute ensure, one stage on a frame with no other
                // first-time world work.
                TickFuelChuteStaging();
                // The host keeps the placed chute inside the hull after layout changes and a firing.
                TickFuelChutePlacement();
                stamps[5] = System.Diagnostics.Stopwatch.GetTimestamp();

                if (!_fuelMonitorStarted && CanStartFuelMonitor())
                {
                    _fuelMonitorStarted = true;
                    fuelMonitorFirstTick = true;
                }

                if (_fuelMonitorStarted && (!_firstTimeWorldWorkThisFrame || FuelMonitorDisplay.Instance?.FirstBuildComplete == true))
                    TickFuelMonitor();
            }

            // The host's turret console furniture follows the TURRET refit, ship systems on
            // or off; a stage runs only on a frame with no other first-time world work.
            TickTurretConsoleStaging();

            stamps[6] = System.Diagnostics.Stopwatch.GetTimestamp();
            ReportSlowControllerTick(fuelMonitorFirstTick);
        }

        /// <summary>
        /// The fuel readout builds its tank sprite, host and audio source one stage per
        /// frame, starting only after the battery is built and never sharing another first-time
        /// world-work frame. Once ready, its live readout continues during later world work.
        /// </summary>
        private bool CanStartFuelMonitor()
        {
            return !_firstTimeWorldWorkThisFrame && _batteryStation != null && !_batteryStation.IsBuilding;
        }

        private void ReportSlowControllerTick(bool fuelMonitorFirstTick)
        {
            long[] stamps = _tickPerfStamps;
            double totalMilliseconds = StopwatchTicksToMilliseconds(stamps[stamps.Length - 1] - stamps[0]);
            if (totalMilliseconds <= TickPerfReportMilliseconds || Time.unscaledTime < _nextTickPerfReportAt)
                return;

            _nextTickPerfReportAt = Time.unscaledTime + TickPerfReportIntervalSeconds;
            int largest = 0;
            double largestMilliseconds = -1d;
            var steps = new System.Text.StringBuilder(160);
            for (int i = 0; i < TickPerfStepNames.Length; i++)
            {
                double milliseconds = StopwatchTicksToMilliseconds(stamps[i + 1] - stamps[i]);
                if (milliseconds > largestMilliseconds)
                {
                    largestMilliseconds = milliseconds;
                    largest = i;
                }

                if (i > 0)
                    steps.Append(' ');
                steps.Append(TickPerfStepNames[i]).Append('=').Append(milliseconds.ToString("0.00"));
            }

            ShipSystemsBootstrap.Log.LogWarning(
                $"[LGUShipSystems.Perf] Controller Tick {totalMilliseconds:0.00}ms: " +
                $"largest={TickPerfStepNames[largest]} {largestMilliseconds:0.00}ms ({steps}; " +
                $"firstTimeWorldWork={_firstTimeWorldWorkThisFrame}, fuelMonitorFirstTick={fuelMonitorFirstTick}).");
        }

        private static double StopwatchTicksToMilliseconds(long ticks)
        {
            return ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        /// <summary>
        /// Drives the fuel readout. Deliberately not a field on this class: the display owns its
        /// own static instance. Which monitor it lands on — a GeneralImprovements
        /// screen or a cloned stock one — is the display's own auto-detection, and its Tick is a
        /// no-op on a profile where neither host is available.
        /// </summary>
        private static void TickFuelMonitor()
        {
            FuelMonitorDisplay.EnsureInstance();
            FuelMonitorDisplay.Instance?.Tick();
        }

        private void OnExternalTakeoverScopeChanged(bool active, object takeoverTexture)
        {
            if (active)
            {
                ShipSystemsBootstrap.Log.LogInfo(
                    "[LGUShipSystems] External monitor takeover started; power visuals defer.");
                return;
            }

            ShipSystemsBootstrap.Log.LogInfo(
                "[LGUShipSystems] External monitor takeover ended.");
            if (_powerVisualDeferred)
            {
                bool online = _deferredPowerVisualOnline;
                _powerVisualDeferred = false;
                ShipSystemsBootstrap.Log.LogInfo(
                    $"[LGUShipSystems] Replaying deferred ship power visual state (online={online}).");
                ApplyShipPowerVisualState(online);
            }
        }

        private void OnPrimaryTakeoverScopeChanged(bool active)
        {
            if (active || !_primaryMapScreenPowerDeferred)
                return;

            bool online = _deferredPrimaryMapScreenPowerOnline;
            _primaryMapScreenPowerDeferred = false;
            ShipSystemsBootstrap.Log.LogInfo(
                $"[LGUShipSystems] Replaying deferred primary map-screen power state (online={online}).");
            ApplyPrimaryMapScreenPower(StartOfRound.Instance, online);
        }

        private void RunSlowTick()
        {
            long passStart = System.Diagnostics.Stopwatch.GetTimestamp();
            long stepStart = passStart;
            EnsureNetworkHandlers();
            RecordSlowTickPerfStep(0, stepStart);

            stepStart = System.Diagnostics.Stopwatch.GetTimestamp();
            TrackShipPhaseReset();
            RecordSlowTickPerfStep(1, stepStart);

            stepStart = System.Diagnostics.Stopwatch.GetTimestamp();
            ApplySystemsEnabledState();
            if (NetworkRole.IsListeningServer())
            {
                ServerTickPeriodicState();
                // The ship leaving the moon re-arms every battery target roll.
                ServerTickBatteryTargetLifecycle();
                if (SystemsEnabled)
                {
                    ServerTickRestoreItemFallback();
                    BatterySabotageDirector.TickServer();
                }
                ServerTickBatteryNoise();
                // A target change since the last send to all reaches every client now.
                ServerTickBatteryTargetReplication();
            }
            // Parks or unparks the battery's furniture anchor, ship systems on or off.
            SyncBatteryFurnitureParking();
            RecordSlowTickPerfStep(2, stepStart);

            if (!SystemsEnabled)
            {
                RecordSlowTickPerfPass(passStart);
                return;
            }

            stepStart = System.Diagnostics.Stopwatch.GetTimestamp();
            bool shipWorldReady = IsShipWorldReady();
            RecordSlowTickPerfStep(3, stepStart);
            // The frame the world becomes ready pays no other first-time work; a world
            // that is gone re-stages the fuel readout's first tick when it comes back.
            if (shipWorldReady && !_shipWorldReady)
                _firstTimeWorldWorkThisFrame = true;
            else if (!shipWorldReady)
            {
                _fuelMonitorStarted = false;
                AbortFuelChuteStaging("ship world gone");
                AbortBatteryFurnitureStaging("ship world gone");
            }
            _shipWorldReady = shipWorldReady;
            if (Time.unscaledTime >= _nextWorldProbeAt)
            {
                _nextWorldProbeAt = Time.unscaledTime + (shipWorldReady
                    ? WorldProbeReadyIntervalSeconds
                    : WorldProbeMissingShipIntervalSeconds);

                if (shipWorldReady)
                {
                    stepStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    EnsureWorldSystems();
                    RecordSlowTickPerfStep(4, stepStart);
                }
            }

            RecordSlowTickPerfPass(passStart);
        }

        private static double SlowTickElapsedMilliseconds(long startTicks)
        {
            return (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
        }

        private void RecordSlowTickPerfStep(int index, long startTicks)
        {
            if (index < 0 || index >= _slowTickPerfStepTotals.Length)
                return;

            double elapsed = SlowTickElapsedMilliseconds(startTicks);
            _slowTickPerfStepTotals[index] += elapsed;
            if (elapsed > _slowTickPerfStepMaxima[index])
                _slowTickPerfStepMaxima[index] = elapsed;
        }

        private void RecordSlowTickPerfPass(long passStart)
        {
            float now = Time.unscaledTime;
            if (_slowTickPerfWindowStartedAt < 0f)
            {
                _slowTickPerfWindowStartedAt = now;
                _nextSlowTickPerfReportAt = now + SlowTickPerfReportIntervalSeconds;
            }

            double passMilliseconds = SlowTickElapsedMilliseconds(passStart);
            _slowTickPerfTotalMilliseconds += passMilliseconds;
            if (passMilliseconds > _slowTickPerfMaxPassMilliseconds)
                _slowTickPerfMaxPassMilliseconds = passMilliseconds;
            _slowTickPerfCalls++;
            if (now < _nextSlowTickPerfReportAt)
                return;

            double windowSeconds = Math.Max(0.001d, now - _slowTickPerfWindowStartedAt);
            // A quiet window closes without a line.
            if (_slowTickPerfTotalMilliseconds / windowSeconds <= SlowTickPerfReportRateMillisecondsPerSecond
                && _slowTickPerfMaxPassMilliseconds <= SlowTickPerfReportSingleCallMilliseconds)
            {
                ResetSlowTickPerfWindow(now);
                return;
            }

            int dominantIndex = 0;
            for (int i = 1; i < _slowTickPerfStepTotals.Length; i++)
            {
                if (_slowTickPerfStepTotals[i] > _slowTickPerfStepTotals[dominantIndex])
                    dominantIndex = i;
            }

            ShipSystemsBootstrap.Log.LogWarning(
                $"[LGUShipSystems.Perf] RunSlowTick window={windowSeconds:0.0}s calls={_slowTickPerfCalls} " +
                $"total={_slowTickPerfTotalMilliseconds:0.00}ms " +
                $"rate={_slowTickPerfTotalMilliseconds / windowSeconds:0.00}ms/s " +
                $"average={(_slowTickPerfCalls > 0 ? _slowTickPerfTotalMilliseconds / _slowTickPerfCalls : 0d):0.000}ms/call " +
                $"dominant={SlowTickPerfStepNames[dominantIndex]}:" +
                $"{_slowTickPerfStepTotals[dominantIndex]:0.00}ms total/" +
                $"{_slowTickPerfStepMaxima[dominantIndex]:0.00}ms max.");

            ResetSlowTickPerfWindow(now);
        }

        // One window reset, used by the report and by the silent close above, so
        // a quiet window cannot leave a counter behind for the next one to attribute to itself.
        private void ResetSlowTickPerfWindow(float now)
        {
            Array.Clear(_slowTickPerfStepTotals, 0, _slowTickPerfStepTotals.Length);
            Array.Clear(_slowTickPerfStepMaxima, 0, _slowTickPerfStepMaxima.Length);
            _slowTickPerfTotalMilliseconds = 0d;
            _slowTickPerfMaxPassMilliseconds = 0d;
            _slowTickPerfCalls = 0;
            _slowTickPerfWindowStartedAt = now;
            _nextSlowTickPerfReportAt = now + SlowTickPerfReportIntervalSeconds;
        }

        // The external/primary takeover and quota-presentation scopes are Core state.
        private static bool ExternalMonitorTakeoverActive =>
            Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.ExternalTakeoverActive;

        private static bool PrimaryMonitorTakeoverActiveScope =>
            Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.PrimaryTakeoverActive;

        private void MarkPowerDisplayDirty()
        {
            Y4NGZCore.Modules.ShipSystems.ShipStatusSignals.PublishStatusDisplayDirty();
        }

        internal bool CanFireTurret() => !EmergencyProtocolActive;

        private bool _systemsActive;

        private void ApplySystemsEnabledState()
        {
            bool enabled = SystemsEnabled;
            if (_systemsActive == enabled)
                return;

            _systemsActive = enabled;
            _nextWorldProbeAt = 0f;
            if (enabled)
                return;

            ResetRunState(fullPower: true, handBackToVanilla: true);
            AbortFuelChuteStaging("host disabled ship systems");
            AbortBatteryFurnitureStaging("host disabled ship systems");
            _batteryStation?.Destroy();
            _batteryStation = null;
            _shipWorldReady = false;
            _fuelMonitorStarted = false;
            FuelMonitorDisplay.Shutdown();
        }

        private void EnsureWorldSystems()
        {
            if (!SystemsEnabled || !IsShipWorldReady())
                return;


            if (_batteryStation == null)
                _batteryStation = new ExternalBatteryStation(this);
            _batteryStation.Ensure();

            // The station builds one row per frame from its own Tick; while it builds, and on
            // the probe that began it, the chute's ensure waits for a later probe so the two
            // first-time costs never share a frame.
            if (_batteryStation.IsBuilding || _batteryStation.BuildAdvancedThisFrame)
            {
                _firstTimeWorldWorkThisFrame = true;
                return;
            }

            // The battery's build-mode anchor once the station's default pose exists. The host
            // only begins its staging here; Tick runs the stages.
            EnsureBatteryFurniture();

            // A staged fuel chute ensure owns the chute until it ends. Tick runs its stages
            // and reports the first build when the last one has run.
            if (_fuelStageActive)
                return;

            bool fuelChuteFirstEnsure = _fuelChute == null && FuelSystemEnabled;
            long fuelStart = System.Diagnostics.Stopwatch.GetTimestamp();
            bool fuelStaged = EnsureFuelChute();
            double fuelMilliseconds = SlowTickElapsedMilliseconds(fuelStart);
            if (fuelChuteFirstEnsure)
                _firstTimeWorldWorkThisFrame = true;

            if (!fuelStaged)
                ReportWorldFirstBuild(fuelMilliseconds, fuelChuteFirstEnsure ? "(client adopt)" : "(not staged)");

            // The CCTV Terminal unlocks access to the vanilla monitor station; no separate
            // furniture monitor is spawned.
        }

        /// <summary>
        /// One world-probe ensure of the fuel chute. A client adopts the host's replicated chute
        /// once it arrives and never spawns; the host (or an offline process) begins the staged
        /// ensure, whose first stage runs in this call. True when it began the staged ensure.
        /// </summary>
        private bool EnsureFuelChute()
        {
            if (!FuelSystemEnabled)
                return false;
            if (_fuelChute != null || StartOfRound.Instance?.elevatorTransform == null)
                return false;

            NetworkManager manager = NetworkManager.Singleton;
            if (manager != null && manager.IsListening && !manager.IsServer)
            {
                AdoptReplicatedFuelChute();
                return false;
            }

            BeginFuelChuteStaging();
            return true;
        }

        private void AdoptReplicatedFuelChute()
        {
            FuelChuteFurnitureRegistry.EnsureRegistered();
            // Netcode spawns this peer's replica from its inactive prefab, which TryFindSpawnedChute
            // (active chutes) never sees: the spawned objects are walked for it, rate-limited.
            if (!FuelChuteFurnitureRegistry.TryFindSpawnedChute(out GameObject root, out FuelChuteController controller) &&
                !TryFindFuelChuteReplica(out root, out controller))
            {
                return;
            }

            FuelChuteFurnitureRegistry.ConfigureSpawnedChute(root, controller);
            _fuelChute = controller;
            controller.Configure(this, _fuelChuteOpen, Fuel / Mathf.Max(1f, FuelCapacity));
        }

        /// <summary>
        /// Once per finished battery build, together with whatever the fuel chute's ensure cost:
        /// the staged stages' breakdown, or this probe's own call when nothing was staged.
        /// </summary>
        private void ReportWorldFirstBuild(double fuelMilliseconds, string fuelDetail)
        {
            if (_batteryStation == null
                || !_batteryStation.TryTakeBuildTiming(out double batteryMilliseconds)
                || batteryMilliseconds + fuelMilliseconds <= WorldFirstBuildPerfReportMilliseconds)
            {
                return;
            }

            ShipSystemsBootstrap.Log.LogWarning(
                $"[LGUShipSystems.Perf] EnsureWorldSystems first build: battery={batteryMilliseconds:0.00}ms " +
                $"{_batteryStation.FormatBuildTiming()} fuel={fuelMilliseconds:0.00}ms {fuelDetail}.");
        }

        private static bool IsShipWorldReady()
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.elevatorTransform == null)
                return false;

            GameObject elevator = sor.elevatorTransform.gameObject;
            return elevator != null
                && elevator.scene.IsValid()
                && elevator.scene.isLoaded
                && elevator.activeInHierarchy;
        }

        private void SetPowerOffline(string reason)
        {
            _batteryStation?.StopSabotageAlarm("power-offline");
            _shipPowerOnline = false;
            _power = 0f;
            MarkPowerDisplayDirty();
            ApplyShipPowerVisualState(powerOnline: false);
        }

        internal bool CanBootTerminal() => !IsLandedOnMoon() || !EmergencyProtocolActive;

        internal bool ShouldBlockShipInteraction(Transform target)
        {
            if (!EmergencyProtocolActive) return false;
            // The battery station's socket is how an outage ends; its own prompt and hold stay live.
            if (_batteryStation != null && _batteryStation.OwnsInteractTrigger(target)) return false;
            // Allow emergency landing/routing to reach an exterior repair socket.
            if (!IsLandedOnMoon() && target != null &&
                (target.GetComponentInParent<StartMatchLever>() != null || target.GetComponentInParent<Terminal>() != null))
                return false;

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
            if (player == null || player.isPlayerDead || !player.isInHangarShipRoom)
                return false;

            if (target == null)
                return true;

            StartOfRound sor = StartOfRound.Instance;
            if (sor == null)
                return true;

            if (sor.shipInnerRoomBounds != null && sor.shipInnerRoomBounds.bounds.Contains(target.position))
                return true;

            if (sor.shipBounds != null && sor.shipBounds.bounds.Contains(target.position))
                return true;

            return sor.elevatorTransform != null && target.IsChildOf(sor.elevatorTransform);
        }

        private float GetPowerCapacity()
        {
            return 100f;
        }

        private static bool IsLandedOnMoon()
        {
            StartOfRound sor = StartOfRound.Instance;
            return sor != null && sor.shipHasLanded && !sor.inShipPhase;
        }

        private static bool IsCompanyMoon()
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.currentLevel == null) return false;
            if (sor.currentLevel.levelID == 3) return true;

            string name = sor.currentLevel.PlanetName ?? string.Empty;
            return name.IndexOf("company", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static void LogVerbose(string message)
        {
            if (ShipSystemsBootstrap.VerboseLogging != null && ShipSystemsBootstrap.VerboseLogging.Value)
                ShipSystemsBootstrap.Log.LogInfo("[LGUShipSystems] " + message);
        }
    }
}
