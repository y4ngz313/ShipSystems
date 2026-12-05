using System;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Power;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// #1498 — the fuel chute's first ensure, staged on the host. It ran as one 51.11 ms call in
    /// Playtest 5 (<c>furnitureSpawn</c>). The world probe begins it once the battery station has
    /// finished building and runs its first stage; <see cref="Tick"/> runs the rest, one stage a
    /// frame, each on a frame with no other first-time world work:
    /// <list type="number">
    /// <item><c>PrefabReady</c>: the network prefab and the hidden unlockable, registered once.</item>
    /// <item><c>FindAndPrepare</c>: a chute already in the world is taken as it is; otherwise the
    /// unlockable is readied for vanilla's spawn (unlocked, out of storage, its saved pose kept).</item>
    /// <item><c>VanillaSpawnUnlockable</c>: vanilla's own <c>StartOfRound.SpawnUnlockable</c>,
    /// unchanged, which instantiates the chute and makes the host's NGO spawn and unlockable
    /// bookkeeping. Host only: a client never begins the staging, and the registry refuses the
    /// call off the server.</item>
    /// <item><c>Instantiate</c>: only when vanilla's spawn cannot be used, the local factory chute,
    /// created inactive.</item>
    /// <item><c>ConfigurePlacement</c>: the chute made live, its pose (a valid saved placement or
    /// the layout's default, #1904 S2) and the PlaceShipObject guard, publication, then the
    /// interact trigger last.</item>
    /// </list>
    /// Every stage first checks the staging still holds: the same ship world, a ship that has not
    /// started leaving since, fuel still on, still the host; and waits while the ship is not parked
    /// or the fired suck-out runs (#1904 S2). A stage that finds a chute appeared (a
    /// saved one restored) stops it too. Stopping destroys an unpublished factory chute, which is
    /// ours alone; a chute vanilla spawned is vanilla's furniture, held in SpawnedShipUnlockables,
    /// and the next ensure takes it. The next probe starts again at <c>PrefabReady</c>.
    /// </summary>
    internal sealed partial class ShipSystemsController
    {
        private enum FuelChuteStage
        {
            PrefabReady,
            FindAndPrepare,
            VanillaSpawnUnlockable,
            Instantiate,
            ConfigurePlacement,
        }

        private const int FuelChuteStageCount = (int)FuelChuteStage.ConfigurePlacement + 1;

        private static readonly string[] FuelChuteStageReceipts =
        {
            "LGUShipSystems.FuelStage.PrefabReady",
            "LGUShipSystems.FuelStage.FindAndPrepare",
            "LGUShipSystems.FuelStage.VanillaSpawnUnlockable",
            "LGUShipSystems.FuelStage.Instantiate",
            "LGUShipSystems.FuelStage.ConfigurePlacement",
        };

        private bool _fuelStageActive;
        private FuelChuteStage _fuelStageNext;
        private int _fuelStageLastFrame = -1;
        private Transform _fuelStageShip;
        private bool _fuelStageShipWasLeaving;
        private GameObject _fuelStageRoot;
        private FuelChuteController _fuelStageController;
        // The factory chute is this staging's to destroy until ConfigurePlacement publishes it.
        private bool _fuelStageOwnsFactoryChute;
        private readonly double[] _fuelStageMilliseconds = new double[FuelChuteStageCount];
        private double _fuelStageTotalMilliseconds;
        private double _fuelStageLargestFrameMilliseconds;
        private int _fuelStageFrames;

        /// <summary>Host or offline only, from the world probe: begins the staging and runs <c>PrefabReady</c>.</summary>
        private void BeginFuelChuteStaging()
        {
            StartOfRound sor = StartOfRound.Instance;
            _fuelStageActive = true;
            _fuelStageNext = FuelChuteStage.PrefabReady;
            _fuelStageShip = sor.elevatorTransform;
            _fuelStageShipWasLeaving = sor.shipIsLeaving;
            _fuelStageRoot = null;
            _fuelStageController = null;
            _fuelStageOwnsFactoryChute = false;
            Array.Clear(_fuelStageMilliseconds, 0, _fuelStageMilliseconds.Length);
            _fuelStageTotalMilliseconds = 0d;
            _fuelStageLargestFrameMilliseconds = 0d;
            _fuelStageFrames = 0;
            RunFuelChuteStage();
        }

        private void TickFuelChuteStaging()
        {
            if (!_fuelStageActive || _firstTimeWorldWorkThisFrame || _fuelStageLastFrame == Time.frameCount)
                return;

            if (RunFuelChuteStage())
                _firstTimeWorldWorkThisFrame = true;
        }

        /// <summary>One stage, or nothing while it holds; true when a stage ran or the staging stopped.</summary>
        private bool RunFuelChuteStage()
        {
            _fuelStageLastFrame = Time.frameCount;
            string abortReason = FuelChuteStagingAbortReason();
            if (abortReason != null)
            {
                AbortFuelChuteStaging(abortReason);
                return true;
            }

            // #1904 S2: vanilla's spawn and PlaceShipObject read and write world poses, valid only with the
            // ship parked, and PlaceShipObject would end the fired suck-out.
            StartOfRound sor = StartOfRound.Instance;
            if (!ExternalBatteryStation.IsShipAtRest() || sor.suckingFurnitureOutOfShip)
                return false;

            FuelChuteStage stage = _fuelStageNext;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            string detail;
            bool finished;
            string stageAbortReason;
            try
            {
                detail = RunFuelChuteStageStep(stage, out finished, out stageAbortReason);
            }
            catch
            {
                // Retrying a throwing stage would throw every frame: the next probe starts over,
                // and the error surfaces as the one-call ensure's did.
                RecordFuelChuteStage(stage, SlowTickElapsedMilliseconds(start));
                AbortFuelChuteStaging("stage " + stage + " threw");
                throw;
            }

            double milliseconds = SlowTickElapsedMilliseconds(start);
            RecordFuelChuteStage(stage, milliseconds);
            ShipSystemsBootstrap.Log.LogWarning(
                $"[LGUShipSystems.Perf] {FuelChuteStageReceipts[(int)stage]} frame={Time.frameCount} took {milliseconds:0.00}ms ({detail}).");

            if (stageAbortReason != null)
                AbortFuelChuteStaging(stageAbortReason);
            else if (finished)
                ReportWorldFirstBuild(_fuelStageTotalMilliseconds, FormatFuelChuteStageTiming(null));
            return true;
        }

        private void RecordFuelChuteStage(FuelChuteStage stage, double milliseconds)
        {
            _fuelStageMilliseconds[(int)stage] += milliseconds;
            _fuelStageTotalMilliseconds += milliseconds;
            _fuelStageFrames++;
            if (milliseconds > _fuelStageLargestFrameMilliseconds)
                _fuelStageLargestFrameMilliseconds = milliseconds;
        }

        private string FuelChuteStagingAbortReason()
        {
            if (!FuelSystemEnabled)
                return "fuel system disabled";

            NetworkManager manager = NetworkManager.Singleton;
            if (manager != null && manager.IsListening && !manager.IsServer)
                return "no longer the host";

            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.elevatorTransform != _fuelStageShip || !IsShipWorldReady())
                return "ship world gone";

            if (sor.shipIsLeaving && !_fuelStageShipWasLeaving)
                return "ship leaving";

            return null;
        }

        private string RunFuelChuteStageStep(FuelChuteStage stage, out bool finished, out string abortReason)
        {
            finished = false;
            abortReason = null;
            switch (stage)
            {
                case FuelChuteStage.PrefabReady:
                    FuelChuteFurnitureRegistry.EnsureRegistered();
                    _fuelStageNext = FuelChuteStage.FindAndPrepare;
                    return "unlockableId=" + FuelChuteFurnitureRegistry.UnlockableId;

                case FuelChuteStage.FindAndPrepare:
                    if (FuelChuteFurnitureRegistry.TryFindSpawnedChute(out GameObject existingRoot, out FuelChuteController existing))
                    {
                        _fuelStageRoot = existingRoot;
                        _fuelStageController = existing;
                        _fuelStageNext = FuelChuteStage.ConfigurePlacement;
                        return "existing chute";
                    }

                    if (FuelChuteFurnitureRegistry.TryPrepareHostSpawn())
                    {
                        _fuelStageNext = FuelChuteStage.VanillaSpawnUnlockable;
                        return "no chute, vanilla spawn prepared";
                    }

                    _fuelStageNext = FuelChuteStage.Instantiate;
                    return "no chute, vanilla spawn unavailable";

                case FuelChuteStage.VanillaSpawnUnlockable:
                    switch (FuelChuteFurnitureRegistry.TrySpawnPreparedChute(out GameObject spawnedRoot, out FuelChuteController spawned))
                    {
                        case FuelChuteFurnitureRegistry.HostSpawnResult.Spawned:
                            _fuelStageRoot = spawnedRoot;
                            _fuelStageController = spawned;
                            _fuelStageNext = FuelChuteStage.ConfigurePlacement;
                            return "spawned";
                        case FuelChuteFurnitureRegistry.HostSpawnResult.ChuteAppeared:
                            abortReason = "a chute appeared before vanilla's spawn";
                            return "chute appeared, not spawned";
                        default:
                            _fuelStageNext = FuelChuteStage.Instantiate;
                            return "vanilla spawn failed";
                    }

                case FuelChuteStage.Instantiate:
                    if (FuelChuteFurnitureRegistry.TryFindSpawnedChute(out _, out _))
                    {
                        abortReason = "a chute appeared before the factory fallback";
                        return "chute appeared, not created";
                    }

                    InstantiateFactoryFuelChute();
                    _fuelStageNext = FuelChuteStage.ConfigurePlacement;
                    return "factory chute";

                default:
                    if (_fuelStageRoot == null || _fuelStageController == null)
                    {
                        abortReason = "the staged chute was destroyed";
                        return "chute gone";
                    }

                    string source = _fuelStageOwnsFactoryChute ? "factory chute" : "furniture chute";
                    PublishStagedFuelChute();
                    finished = true;
                    return source;
            }
        }

        // The local chute for a host whose vanilla spawn failed, or an offline process. Clients never
        // see it, which the error below says when any are connected.
        private void InstantiateFactoryFuelChute()
        {
            NetworkManager manager = NetworkManager.Singleton;
            if (manager != null && manager.IsListening && manager.IsServer && manager.ConnectedClientsList != null && manager.ConnectedClientsList.Count > 1)
                ShipSystemsBootstrap.Log.LogError("[LGUShipSystems.Fuel] Fuel chute furniture spawn failed; using local factory fallback, but connected clients will not see the fuel chute. Probable vanilla signature drift in StartOfRound.SpawnUnlockable.");

            GameObject chute = FuelChuteControllerFactory.Create();
            // Hidden until ConfigurePlacement publishes it.
            chute.SetActive(false);
            chute.transform.SetParent(_fuelStageShip, false);
            chute.transform.localPosition = new Vector3(-2.65f, 0.02f, -4.1f);
            chute.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            _fuelStageRoot = chute;
            _fuelStageController = chute.GetComponent<FuelChuteController>();
            _fuelStageOwnsFactoryChute = true;
        }

        private void PublishStagedFuelChute()
        {
            GameObject root = _fuelStageRoot;
            FuelChuteController controller = _fuelStageController;
            if (_fuelStageOwnsFactoryChute)
                root.SetActive(true);

            FuelChuteFurnitureRegistry.ConfigureSpawnedChute(root, controller);
            RecordFuelChuteResolved(_fuelStageShip);
            _fuelChute = controller;
            _fuelStageOwnsFactoryChute = false;
            controller.Configure(this, _fuelChuteOpen, Fuel / Mathf.Max(1f, FuelCapacity));
            FinishFuelChuteStaging();
        }

        /// <summary>
        /// Stops the staging. The work it did so far still reports: the first-build line (with the
        /// battery build it waited on) prints with the stages run and the stage it stopped at, before
        /// the caller tears the battery down and before a retry's Begin clears the figures.
        /// </summary>
        private void AbortFuelChuteStaging(string reason)
        {
            if (!_fuelStageActive)
                return;

            FuelChuteStage stage = _fuelStageNext;
            if (_fuelStageOwnsFactoryChute && _fuelStageRoot != null)
                Destroy(_fuelStageRoot);
            FinishFuelChuteStaging();
            ShipSystemsBootstrap.Log.LogInfo(
                $"[LGUShipSystems.Fuel] Staged fuel chute ensure stopped at {stage}: {reason}; the next ensure starts again at PrefabReady.");
            ReportWorldFirstBuild(_fuelStageTotalMilliseconds, FormatFuelChuteStageTiming("ABORTED at " + stage + " (" + reason + ")"));
        }

        private void FinishFuelChuteStaging()
        {
            _fuelStageActive = false;
            _fuelStageShip = null;
            _fuelStageRoot = null;
            _fuelStageController = null;
            _fuelStageOwnsFactoryChute = false;
        }

        /// <summary>
        /// The staging's frames and per-stage figures for the first-build [LGUShipSystems.Perf] line;
        /// <paramref name="outcome"/> names an abort, null for a finished staging.
        /// </summary>
        private string FormatFuelChuteStageTiming(string outcome)
        {
            int largest = 0;
            for (int i = 1; i < _fuelStageMilliseconds.Length; i++)
            {
                if (_fuelStageMilliseconds[i] > _fuelStageMilliseconds[largest])
                    largest = i;
            }

            var text = new System.Text.StringBuilder(320);
            text.Append("over ").Append(_fuelStageFrames).Append(" frame(s)");
            if (outcome != null)
                text.Append(' ').Append(outcome);
            text.Append(" (largestFrame=")
                .Append(_fuelStageLargestFrameMilliseconds.ToString("0.00")).Append("ms; largest=")
                .Append((FuelChuteStage)largest).Append(' ')
                .Append(_fuelStageMilliseconds[largest].ToString("0.00")).Append("ms;");
            for (int i = 0; i < _fuelStageMilliseconds.Length; i++)
                text.Append(' ').Append((FuelChuteStage)i).Append('=').Append(_fuelStageMilliseconds[i].ToString("0.00"));

            return text.Append(')').ToString();
        }
    }
}
