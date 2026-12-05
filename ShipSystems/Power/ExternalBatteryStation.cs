using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.AI;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal sealed partial class ExternalBatteryStation
    {
        private static readonly Vector3 SabotageStandLocalPosition = new Vector3(0f, -1.1f, 2.25f);
        private const float PlacementRefreshIntervalSeconds = 2f;
        private const float SabotageNavMeshSampleIntervalSeconds = 2f;
        private const float SabotageNavMeshMoveEpsilon = 0.05f;
        private const float SabotageNavMeshMoveEpsilonSqr = SabotageNavMeshMoveEpsilon * SabotageNavMeshMoveEpsilon;

        private struct CachedPlacement
        {
            internal ShipLayoutType Layout;
            // The side of the Wider hull the mount was probed on, Both when none.
            internal WiderShipSide HullSide;
            internal BatteryMountSource Source;
            internal string Anchor;
            internal Vector3 LocalPosition;
            internal Quaternion LocalRotation;
            internal Vector3 LocalScale;
        }

        private static readonly List<MeshFilter> MountMeshFilters = new List<MeshFilter>();
        private static Type _bundySiegeBaseType;
        private static MethodInfo _bundySiegeSwingPulseMethod;
        private static MethodInfo _bundySiegeAnimationStoppedMethod;
        private static bool _bundySiegeMethodsResolved;

        private readonly ShipSystemsController _controller;
        private GameObject _root;
        private GameObject _batteryBody;
        // _batteryBody's replaceable cell (CellB), which falls, makes way for a docked
        // apparatus and repairs; the Bay and CellA stay on the hull.
        private GameObject _replaceableCell;
        private GameObject _socketObject;
        private GameObject _standMarker;
        private GameObject _apparatusVisual;
        private GameObject _brokenBatteryDrop;
        private ParticleSystem _brokenBatterySmoke;
        private InteractTrigger _socketTrigger;
        private Collider _socketTriggerCollider;
        private bool _criticalAnnounced;
        // Entering the broken state flips the cell and builds the falling drop on a later frame,
        // inside the controller's FailureStages budget, and the drop's smoke on the stage after it; a
        // restore or a teardown before then drops whatever has not run.
        private bool _brokenVisualPending;
        private float _brokenVisualRequestedAt;
        private bool _brokenSmokePending;
        private float _nextSmokeSourceResolveAt;
        private const float SabotageHitDecaySeconds = 25f;
        private Vector3 _socketWorldPosition;
        private Vector3 _sabotageWorldPosition;
        private int _sabotageHits;
        private float _lastSabotageHitAt;
        private float _nextMaskedAttackAnimAt;
        private float _nextPlacementRefreshAt;
        private double _placementLayoutMilliseconds, _placementRoomMilliseconds;
        private float _nextSabotageNavMeshSampleAt;
        private bool _hasCachedPlacement;
        private CachedPlacement _cachedPlacement;
        private bool _hasSabotageNavMeshSample;
        private bool _loggedMissingSabotageStand;
        // The last stand search's probe counts, for the Battery.Stage.StandSearch receipt.
        private BatterySabotagePosition.ProbeStats _standSearchStats;
        private Vector3 _lastSabotageRawPosition;
        private bool? _lastVisualBroken;
        private bool _loggedPlacement;
        private BatteryMountSource _currentPlacementSource;
        private string _currentPlacementAnchor;
        private bool _placementRearExtentDirty;
        // A Fallback mount re-probes the hull no sooner than this, whatever else asks for a refresh.
        private float _nextMountRetryAt;
        private string _loggedMountFallback;
        private ShipLayoutType _currentPlacementLayout = (ShipLayoutType)(-1);
        private readonly List<EnemyAI> _activeSaboteurs = new List<EnemyAI>();
        private readonly List<EnemyAI> _currentSaboteurs = new List<EnemyAI>();
        private AudioSource _workingLoopSource;
        private AudioSource _brokenLoopSource;
        private ParticleSystem _workingSparkParticle;
        private float _workingLoopDuckUntil;
        private bool _batteryAudioRequested;
        // The staged first-time build (see BatteryStationBuildPlan) and its timing.
        private readonly BatteryStationBuildPlan _buildPlan;
        private Transform _buildParent;
        private Transform _buildFaultedParent;
        private int _buildLastAdvancedFrame = -1;
        private int _buildFrames;
        private bool _pendingDockedRestoreVisual;
        private readonly double[] _buildStepMilliseconds = new double[BatteryStationBuildPlan.StepCount];
        private double _buildCreateVisualMilliseconds;
        private double _buildMilliseconds;
        private double _buildLargestFrameMilliseconds;
        private bool _buildReportPending;

        internal ExternalBatteryStation(ShipSystemsController controller)
        {
            _controller = controller;
            _buildPlan = new BatteryStationBuildPlan(RunBuildStep);
        }

        /// <summary>
        /// The 0.4 s world probe. With no station it begins the staged build: the first row, the
        /// root created inactive under the ship. A build in progress belongs to <see cref="Tick"/>,
        /// one row a frame, so a probe never starts a second one.
        /// </summary>
        internal void Ensure()
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.elevatorTransform == null || !sor.elevatorTransform.gameObject.activeInHierarchy)
            {
                Destroy();
                return;
            }

            // A tree that went with an old ship (lobby reload), finished or half-built, is dropped
            // and built again under the new one: never two roots.
            if (_buildPlan.Started && (_root == null || _buildParent != sor.elevatorTransform))
                Destroy();

            if (_buildPlan.IsComplete)
            {
                ApplyCurrentLayoutPlacement();
                return;
            }

            if (_buildPlan.Started || _buildFaultedParent == sor.elevatorTransform)
                return;

            _buildParent = sor.elevatorTransform;
            _buildFrames = 0;
            Array.Clear(_buildStepMilliseconds, 0, _buildStepMilliseconds.Length);
            _buildCreateVisualMilliseconds = 0d;
            _buildMilliseconds = 0d;
            _buildLargestFrameMilliseconds = 0d;
            RunBuild(toCompletion: false);
        }

        /// <summary>A staged build has begun and not finished.</summary>
        internal bool IsBuilding => _buildPlan.Started && !_buildPlan.IsComplete;

        /// <summary>This frame ran a row of the staged build, from <see cref="Ensure"/> or <see cref="Tick"/>.</summary>
        internal bool BuildAdvancedThisFrame => _buildLastAdvancedFrame == Time.frameCount;

        private bool IsBuilt => _root != null && _buildPlan.InteractionReachable;

        internal void Tick()
        {
            if (IsBuilding)
            {
                AdvanceBuild();
                return;
            }

            if (!IsBuilt) return;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            _placementLayoutMilliseconds = 0d;
            _placementRoomMilliseconds = 0d;
            ApplyCurrentLayoutPlacement();
            ReportBatteryTickPlacement(ref start);
            UpdateWorldPositions();
            ReportBatteryTickStage("StandSearch", ref start);
            TickLocalRestoreInteraction();
            UpdateSocketTriggerState();
            UpdateDamageReceiver();
            ReportBatteryTickStage("Interaction", ref start);

            if (NetworkRole.IsServerFlagSet())
                TickSabotage();
            ReportBatteryTickStage("Sabotage", ref start);

            RefreshVisuals();
            TickBrokenVisualStages();
            TickSteamSmokeSource();
            ReportBatteryTickStage("Visuals", ref start);
            TickBatteryLoops();
            ReportBatteryTickStage("AudioAndArcs", ref start);
        }

        // The Placement stage's receipt names which of its parts took the time: the layout resolve (a
        // 2 s refresh) and the ship-room bounds (only a moved or live-placed pose reads them).
        private void ReportBatteryTickPlacement(ref long start)
        {
            double milliseconds = ElapsedMilliseconds(start);
            if (milliseconds >= 8d)
                ShipSystemsBootstrap.Log.LogWarning(
                    $"[LGUShipSystems.Perf] Battery.Tick.Placement frame={Time.frameCount} took {milliseconds:0.00}ms " +
                    $"(layoutResolve={_placementLayoutMilliseconds:0.00}ms, shipRoomBounds={_placementRoomMilliseconds:0.00}ms).");
            start = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        private static void ReportBatteryTickStage(string stage, ref long start)
        {
            double milliseconds = ElapsedMilliseconds(start);
            if (milliseconds >= 8d)
                ShipSystemsBootstrap.Log.LogWarning(
                    $"[LGUShipSystems.Perf] Battery.Tick.{stage} frame={Time.frameCount} took {milliseconds:0.00}ms.");
            start = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        // One row a frame, and never a second row on the frame Ensure began the build.
        private void AdvanceBuild()
        {
            if (BuildAdvancedThisFrame)
                return;

            StartOfRound sor = StartOfRound.Instance;
            if (_root == null || sor == null || sor.elevatorTransform != _buildParent)
            {
                // The half-built tree went with an old ship; the next probe begins again.
                Destroy();
                return;
            }

            RunBuild(toCompletion: false);
        }

        private void RunBuild(bool toCompletion)
        {
            _buildLastAdvancedFrame = Time.frameCount;
            _buildFrames++;
            _standSearchSynchronous = toCompletion;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (_standSearch.Pending)
                    AdvanceStandSearch();
                if (toCompletion)
                    _buildPlan.RunToCompletion();
                else if (_standSearchLastFrame != Time.frameCount)
                    _buildPlan.Advance();
            }
            catch (Exception ex)
            {
                // A throwing step would throw again every frame: drop the partial tree and stay
                // down until this ship is replaced or the station is torn down.
                Transform parent = _buildParent;
                ShipSystemsBootstrap.Log.LogError(
                    $"[LGUShipSystems.Battery] Exterior battery build failed at {_buildPlan.PendingStep}; the battery stays down on this ship. {ex}");
                Destroy();
                _buildFaultedParent = parent;
                return;
            }
            finally
            {
                _standSearchSynchronous = false;
            }

            double frameMilliseconds = ElapsedMilliseconds(start);
            _buildMilliseconds += frameMilliseconds;
            if (frameMilliseconds > _buildLargestFrameMilliseconds)
                _buildLargestFrameMilliseconds = frameMilliseconds;
            if (_buildPlan.IsComplete)
                _buildReportPending = true;
        }

        private void RunBuildStep(BatteryStationBuildPlan.Step step)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            switch (step)
            {
                case BatteryStationBuildPlan.Step.CreateRoot:
                    _root = new GameObject("LGUShipSystems_ExteriorBattery");
                    _root.SetActive(false);
                    _root.transform.SetParent(_buildParent, worldPositionStays: false);
                    break;
                case BatteryStationBuildPlan.Step.BuildVisuals:
                    BuildBatteryVisuals();
                    break;
                case BatteryStationBuildPlan.Step.BuildScanNode:
                    BuildScanNode();
                    break;
                case BatteryStationBuildPlan.Step.BuildSocketInteract:
                    BuildSocketInteract();
                    break;
                case BatteryStationBuildPlan.Step.ResolveSparkSource:
                    // The live weather only; the once-per-process Resources fallback waits for
                    // a post-build working tick. With no StormyWeather yet, the arcs retry every 3 s.
                    if (!TryResolveNativeArcSource(allowFallbackScan: false))
                        _nextArcResolveAt = Time.unscaledTime + 3f;
                    break;
                case BatteryStationBuildPlan.Step.StandSearch:
                    // The first six casts run at the layout pose; continuation frames keep
                    // using that snapshot while the root waits at its identity build pose.
                    PlaceForStandSearch();
                    break;
                case BatteryStationBuildPlan.Step.PrepareWorkingAudio:
                    PrepareWorkingAudio();
                    break;
                case BatteryStationBuildPlan.Step.PrepareAlarmAudio:
                    PrepareAlarmAudio();
                    break;
                case BatteryStationBuildPlan.Step.PrepareBrokenAudio:
                    PrepareBrokenAudio();
                    break;
                case BatteryStationBuildPlan.Step.ActivateRoot:
                    _root.SetActive(true);
                    break;
                case BatteryStationBuildPlan.Step.BuildDamageReceiver:
                    // Measured on the active root at its identity pose under the ship, before PlaceRoot.
                    BuildDamageReceiver();
                    // The receiver's sibling order: right after the restore anchor.
                    _damageCollider.transform.SetSiblingIndex(_socketObject.transform.GetSiblingIndex() + 1);
                    break;
                case BatteryStationBuildPlan.Step.AttachWorkingSpark:
                    // The copy and its particle setup stay out of the completion row, which keeps
                    // PlaceRoot as its one heavy step: with a source in hand the first working
                    // tick after completion attaches it, on an active root.
                    if (_nativeArcSource != null)
                        _nextArcResolveAt = 0f;
                    break;
                case BatteryStationBuildPlan.Step.PlaceRoot:
                    // The pose StandSearch computed, then the socket for it; the stand sample is
                    // fresh for that socket, so it is kept unless the ship moved since.
                    ApplySearchedPlacement();
                    break;
                case BatteryStationBuildPlan.Step.RefreshVisuals:
                    // Converge on the state held now: broken/online from the controller, and a dock
                    // that arrived during the build unless the battery broke since.
                    RefreshVisuals();
                    if (_pendingDockedRestoreVisual)
                    {
                        _pendingDockedRestoreVisual = false;
                        if (!_controller.BatteryBroken)
                            ShowDockedRestoreVisual();
                    }
                    break;
            }

            double stepMilliseconds = ElapsedMilliseconds(start);
            _buildStepMilliseconds[(int)step] += stepMilliseconds;
            if (step == BatteryStationBuildPlan.Step.PrepareWorkingAudio || step == BatteryStationBuildPlan.Step.PrepareAlarmAudio ||
                step == BatteryStationBuildPlan.Step.PrepareBrokenAudio)
            {
                ShipSystemsBootstrap.Log.LogWarning(
                    $"[LGUShipSystems.Perf] Battery.Stage.{step} frame={Time.frameCount} took {stepMilliseconds:0.00}ms.");
            }
        }

        /// <summary>
        /// Once per finished staged build: its main-thread total across every row. The world probe
        /// reports it together with the fuel chute's ensure.
        /// </summary>
        internal bool TryTakeBuildTiming(out double totalMilliseconds)
        {
            totalMilliseconds = _buildMilliseconds;
            if (!_buildReportPending)
                return false;

            _buildReportPending = false;
            return true;
        }

        /// <summary>The last build's frames and per-step figures for the [LGUShipSystems.Perf] line.</summary>
        internal string FormatBuildTiming()
        {
            int largest = 0;
            for (int i = 1; i < _buildStepMilliseconds.Length; i++)
            {
                if (_buildStepMilliseconds[i] > _buildStepMilliseconds[largest])
                    largest = i;
            }

            var text = new System.Text.StringBuilder(320);
            text.Append("over ").Append(_buildFrames).Append(" frame(s) (largestFrame=")
                .Append(_buildLargestFrameMilliseconds.ToString("0.00")).Append("ms; largest=")
                .Append((BatteryStationBuildPlan.Step)largest).Append(' ')
                .Append(_buildStepMilliseconds[largest].ToString("0.00")).Append("ms;");
            for (int i = 0; i < _buildStepMilliseconds.Length; i++)
            {
                var step = (BatteryStationBuildPlan.Step)i;
                text.Append(' ').Append(step).Append('=').Append(_buildStepMilliseconds[i].ToString("0.00"));
                // CreateBatteryVisual includes the first-ever BatteryAssetLoader.EnsureLoaded.
                if (step == BatteryStationBuildPlan.Step.BuildVisuals)
                    text.Append(" (CreateBatteryVisual=").Append(_buildCreateVisualMilliseconds.ToString("0.00")).Append(')');
            }

            return text.Append(')').ToString();
        }

        private static double ElapsedMilliseconds(long startTicks)
        {
            return (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
        }

        internal void ResetStation()
        {
            ResetBatteryAudio("reset");
            ResetStandSearch();
            _sabotageHits = 0;
            _criticalAnnounced = false;
            _nextMaskedAttackAnimAt = 0f;
            ResetSaboteurTracking();
            if (_apparatusVisual != null)
                UnityEngine.Object.Destroy(_apparatusVisual);
            _apparatusVisual = null;
            DestroyBrokenDrop();
            // A round reset drops any broken-visual stage the last outage had not run.
            _brokenVisualPending = false;
            _lastVisualBroken = null;
            _pendingDockedRestoreVisual = false;
            RefreshVisuals();
        }

        internal void ShowBrokenState()
        {
            StopSabotageAlarm("break");
            // A break during the staged build drops any earlier mid-build dock, so
            // completion replays only a dock that arrived after the last break.
            if (_controller.BatteryBroken)
                _pendingDockedRestoreVisual = false;
            RefreshVisuals();
        }

        internal void Destroy()
        {
            DisposeBatteryAudio();
            DestroyBrokenDrop();
            if (_root != null)
                UnityEngine.Object.Destroy(_root);
            _root = null;
            _batteryBody = null;
            _replaceableCell = null;
            _socketObject = null;
            _standMarker = null;
            _apparatusVisual = null;
            _brokenBatteryDrop = null;
            _brokenBatterySmoke = null;
            _socketTrigger = null;
            _socketTriggerCollider = null;
            _workingLoopSource = null;
            _brokenLoopSource = null;
            _workingSparkParticle = null;
            _workingLoopDuckUntil = 0f;
            _criticalAnnounced = false;
            _activeSaboteurs.Clear();
            _contactGraceAttackers.Clear();
            _currentSaboteurs.Clear();
            _attackerScan.Reset();
            _sabotageHits = 0;
            _nextMaskedAttackAnimAt = 0f;
            _nextPlacementRefreshAt = 0f;
            _hasCachedPlacement = false;
            _placementRearExtentDirty = false;
            _nextMountRetryAt = 0f;
            ResetStandSearch();
            _lastVisualBroken = null;
            _damageCollider = null;
            _buildPlan.Reset();
            _buildParent = null;
            _buildFaultedParent = null;
            _pendingDockedRestoreVisual = false;
            _brokenVisualPending = false;
            _nextSmokeSourceResolveAt = 0f;
            _buildReportPending = false;
            // The anchor is vanilla's NGO-owned furniture; teardown only lets go of it.
            DropFurnitureState();
        }

        internal bool TryGetSocketWorldPosition(out Vector3 position)
        {
            position = _socketWorldPosition;
            return IsBuilt;
        }

        // A soft refresh still has a usable stand; only an unpublished search holds movement.
        internal bool IsSabotageSearchPending => IsBuilt && _standSearch.Pending && !_hasSabotageNavMeshSample;

        internal bool TryGetSabotageWorldPosition(out Vector3 position)
        {
            position = _sabotageWorldPosition;
            return IsBuilt && _hasSabotageNavMeshSample &&
                TryGetShipInnerRoomBounds(out Bounds room) &&
                !BatteryExteriorPlacement.IsInsideShipRoom(room, position);
        }

        private void DecaySabotageHits()
        {
            if (_sabotageHits > 0 && Time.unscaledTime - _lastSabotageHitAt >= SabotageHitDecaySeconds)
            {
                _sabotageHits = 0;
                _criticalAnnounced = false;
            }
        }

        private int GetRequiredSabotageHits()
        {
            int hits = ShipSystemsBootstrap.BatteryHitsToBreak?.Value ?? 6;
            return Mathf.Max(1, hits);
        }


        private void PlaySabotageAnimation(EnemyAI enemy, bool sendPoseRpc, bool triggerAttack)
        {
            if (!(enemy is MaskedPlayerEnemy) &&
                enemy != null &&
                !enemy.isEnemyDead &&
                triggerAttack &&
                TryGetBundySiegeMethods(enemy, out MethodInfo swingPulseMethod, out _) &&
                swingPulseMethod != null)
            {
                try
                {
                    swingPulseMethod.Invoke(enemy, new object[] { _socketWorldPosition });
                    if (ShipSystemsBootstrap.VerboseLogging?.Value == true)
                        ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems] Drove Bundy battery siege swing pulse at {_socketWorldPosition}.");
                }
                catch
                {
                    // If Bundy is mid-state-change, skip this pulse.
                }

                return;
            }

            if (!(enemy is MaskedPlayerEnemy masked) || masked.isEnemyDead)
                return;

            try
            {
                masked.transform.LookAt(new Vector3(_socketWorldPosition.x, masked.transform.position.y, _socketWorldPosition.z));
                masked.transform.eulerAngles = new Vector3(0f, masked.transform.eulerAngles.y, 0f);

                if (sendPoseRpc)
                {
                    masked.SetRunningClientRpc(false);
                    masked.SetHandsOutClientRpc(true);
                }

                if (triggerAttack)
                {
                    Animator animator = masked.GetComponentInChildren<Animator>();
                    animator?.SetTrigger("HitEnemy");
                }
            }
            catch
            {
                // If the masked enemy is mid-state-change, skip this pulse.
            }
        }

        private static void StopSabotageAnimation(EnemyAI enemy)
        {
            if (!(enemy is MaskedPlayerEnemy) &&
                enemy != null &&
                !enemy.isEnemyDead &&
                TryGetBundySiegeMethods(enemy, out _, out MethodInfo animationStoppedMethod) &&
                animationStoppedMethod != null)
            {
                try
                {
                    animationStoppedMethod.Invoke(enemy, null);
                }
                catch
                {
                    // Ignore teardown failures during despawn/state transitions.
                }

                return;
            }

            if (!(enemy is MaskedPlayerEnemy masked) || masked.isEnemyDead)
                return;

            try
            {
                masked.SetHandsOutClientRpc(false);
            }
            catch
            {
                // Ignore teardown failures during despawn/state transitions.
            }
        }

        private static bool TryGetBundySiegeMethods(
            EnemyAI enemy,
            out MethodInfo swingPulseMethod,
            out MethodInfo animationStoppedMethod)
        {
            swingPulseMethod = null;
            animationStoppedMethod = null;
            if (enemy == null)
                return false;

            Type bundyBaseType = enemy.GetType();
            while (bundyBaseType != null &&
                   !string.Equals(bundyBaseType.Name, "BundyAIBase", StringComparison.Ordinal))
            {
                bundyBaseType = bundyBaseType.BaseType;
            }

            if (bundyBaseType == null)
                return false;

            if (!_bundySiegeMethodsResolved || _bundySiegeBaseType != bundyBaseType)
            {
                _bundySiegeMethodsResolved = true;
                _bundySiegeBaseType = bundyBaseType;
                _bundySiegeSwingPulseMethod = null;
                _bundySiegeAnimationStoppedMethod = null;

                try
                {
                    _bundySiegeSwingPulseMethod = bundyBaseType.GetMethod(
                        "OnBatterySiegeSwingPulse",
                        BindingFlags.Instance | BindingFlags.Public,
                        binder: null,
                        types: new[] { typeof(Vector3) },
                        modifiers: null);
                    _bundySiegeAnimationStoppedMethod = bundyBaseType.GetMethod(
                        "OnBatterySiegeAnimationStopped",
                        BindingFlags.Instance | BindingFlags.Public,
                        binder: null,
                        types: Type.EmptyTypes,
                        modifiers: null);
                }
                catch
                {
                    // Older Bundy builds do not expose the battery siege animation contract.
                }
            }

            swingPulseMethod = _bundySiegeSwingPulseMethod;
            animationStoppedMethod = _bundySiegeAnimationStoppedMethod;
            return true;
        }

        private readonly Vector3[] _dropGroundCandidates = new Vector3[BatteryDropSearch.LegacyCandidateCount];
        private readonly BatteryDropCandidate[] _dropRayHits = new BatteryDropCandidate[BatteryDropSearch.CandidateCount];

        private float _nextArcResolveAt, _nextArcAt, _arcStopAt;
        private bool _arcUnavailableLogged;
        private static ParticleSystem _nativeArcSource;
        // Set once the Resources.FindObjectsOfTypeAll<StormyWeather> fallback has run;
        // never reset, so the sweep costs at most one post-build tick per process.
        private static bool _arcFallbackScanDone;
        // The layout markers are direct children of the ship: a miss costs one name lookup, never a walk of the ship's hierarchy.
        private static bool HasActiveChild(Transform root, string name)
        {
            Transform child = root.Find(name);
            return child != null && child.gameObject.activeInHierarchy;
        }

        private static Transform FindChildByName(Transform root, string name)
        {
            if (root == null || string.IsNullOrWhiteSpace(name))
                return null;

            Transform exact = root.Find(name);
            if (exact != null)
                return exact;

            Transform[] all = root.GetComponentsInChildren<Transform>(includeInactive: true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform child = all[i];
                if (child != null &&
                    string.Equals(child.name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return child;
                }
            }

            return null;
        }

        private static string GetEnemyName(EnemyAI enemy)
        {
            if (enemy == null) return "enemy";
            if (enemy.enemyType != null && !string.IsNullOrWhiteSpace(enemy.enemyType.enemyName))
                return enemy.enemyType.enemyName;
            return enemy.name ?? "enemy";
        }

        // Cached shader lookups: Shader.Find walks the whole shader table, so each
        // result is resolved once and kept.
        private static Shader _unlitColorShader;
        private static bool _unlitColorShaderResolved;
        private static Shader _particleShader;
        private static bool _particleShaderResolved;

        // The station's static-coloured primitives never mutate their colour, so one shared
        // material per colour is enough (renderer.material would clone one per primitive per
        // landing). The two lights that do change colour (status light, beacon) take an
        // instance through the out-renderer overload below.
        private static readonly Dictionary<Color, Material> _sharedMaterials = new Dictionary<Color, Material>();

    }
}
