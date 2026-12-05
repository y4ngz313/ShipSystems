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
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Environment;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed partial class ShipSystemsController
    {
        private void StartBatteryFailureLocalEffects()
        {
            GetBatteryAudioStation().StopSabotageAlarm("failure");
            if (_batteryFailureLocalEffectsCoroutine != null)
                return;

            // The sequence's first stage waits for a frame after the one entering the outage;
            // its flicker keeps the timeline from this moment.
            _failureStages.DeferThisFrame();
            _batteryFailureLocalEffectsCoroutine = StartCoroutine(RunBatteryFailureLocalEffects(Time.realtimeSinceStartup));
        }

        private void StopBatteryFailureSequences()
        {
            if (_batteryFailureServerCoroutine != null)
            {
                StopCoroutine(_batteryFailureServerCoroutine);
                _batteryFailureServerCoroutine = null;
            }

            if (_batteryFailureLocalEffectsCoroutine != null)
            {
                StopCoroutine(_batteryFailureLocalEffectsCoroutine);
                _batteryFailureLocalEffectsCoroutine = null;
            }

            // A census the outage had not logged yet is dropped with the sequence.
            _monitorWallCensusPending = false;
        }

        /// <summary>
        /// The sequence's opening runs as stages of the shared failure budget, none on the
        /// frame that entered the outage and each named in its own receipt: the cue, the vanilla
        /// surge, the powered-light list when vanilla has none, the light flicker and the blackout
        /// cadence. The cadence keeps its original timeline from <paramref name="startedAt"/>: steps
        /// the staging outlasted are skipped, so it ends 0.93 s after the failure began on every peer
        /// whatever its staging cost. Stopping the coroutine (restore, round reset, shutdown) drops
        /// what has not run, and so does a stage or step that finds the outage restored or past its
        /// authoritative cutoff (see <see cref="EndFailureSequenceIfStale"/>).
        /// </summary>
        private IEnumerator RunBatteryFailureLocalEffects(float startedAt)
        {
            long start;
            while (!_failureStages.TryBegin(out start))
                yield return null;
            if (EndFailureSequenceIfStale())
                yield break;
            EnsureBatteryAudioClips();
            _batteryStation?.ShowBrokenState();
            // Physical monitors carry hit warnings; Contracted owns the failure objective.
            _batteryWarnings.Pulse(true);
            SetShipAlarmAnimation(active: true);
            PlayShipAudibleOneShot(_batteryPowerDownClip != null ? _batteryPowerDownClip : _batteryFaultClip, 0.85f);
            _failureStages.End("Cue", start);

            while (!_failureStages.TryBegin(out start))
                yield return null;
            if (EndFailureSequenceIfStale())
                yield break;
            SurgeShipPowerLocal();
            _failureStages.End("Surge", start);

            bool lightsListed = true;
            if (PoweredLightsListMissing())
            {
                while (!_failureStages.TryBegin(out start))
                    yield return null;
                if (EndFailureSequenceIfStale())
                    yield break;
                lightsListed = RefreshPoweredLightsList();
                _failureStages.End("LightsList", start);
            }

            if (lightsListed)
            {
                while (!_failureStages.TryBegin(out start))
                    yield return null;
                if (EndFailureSequenceIfStale())
                    yield break;
                FlickerPoweredLights();
                _failureStages.End("Flicker", start);
            }

            while (!_failureStages.TryBegin(out start))
                yield return null;
            float[] flickerCadence = { 0.08f, 0.10f, 0.07f, 0.16f, 0.09f, 0.13f, 0.18f, 0.12f };
            float stepEndsAt = startedAt;
            bool stageLogged = false;
            for (int i = 0; i < flickerCadence.Length; i++)
            {
                stepEndsAt += flickerCadence[i];
                float remaining = stepEndsAt - Time.realtimeSinceStartup;
                if (remaining <= 0f)
                    continue;
                if (EndFailureSequenceIfStale())
                    yield break;

                // Even steps go dark, odd steps relight.
                SetShipPowerVisualStateLocal(powerOnline: (i & 1) == 1);
                if (!stageLogged)
                {
                    stageLogged = true;
                    _failureStages.End("Blackout", start, $"skippedSteps={i}");
                }
                yield return new WaitForSecondsRealtime(remaining);
            }

            if (EndFailureSequenceIfStale())
                yield break;
            SetShipPowerVisualStateLocal(powerOnline: false);
            if (!stageLogged)
                _failureStages.End("Blackout", start, $"skippedSteps={flickerCadence.Length}");
            SetShipAlarmAnimation(active: false);
            _batteryFailureLocalEffectsCoroutine = null;
        }

        // True, and the sequence is over, when the outage was restored (a client's restore does
        // not stop the coroutine) or authoritative power is already offline (the 1.45 s cutoff ran, on
        // the host or in this client's power snapshot). Past the cutoff the ship is left dark and the
        // alarm animation stops, as the cadence's own end would have, until a repair or the ship next
        // leaves a moon.
        private bool EndFailureSequenceIfStale()
        {
            if (_batteryBroken && _shipPowerOnline)
                return false;

            if (_batteryBroken)
            {
                SetShipPowerVisualStateLocal(powerOnline: false);
                SetShipAlarmAnimation(active: false);
            }

            _batteryFailureLocalEffectsCoroutine = null;
            return true;
        }

        private static void SurgeShipPowerLocal()
        {
            try
            {
                StartOfRound sor = StartOfRound.Instance;
                if (sor != null)
                    sor.PowerSurgeShip();
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Power.surge"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems] The ship power surge effect failed; the surge is skipped this round; check the log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems] Ship power surge effect skipped: {ex}");
            }
        }

        private static bool PoweredLightsListMissing()
        {
            RoundManager round = RoundManager.Instance;
            return round != null && (round.allPoweredLightsAnimators == null || round.allPoweredLightsAnimators.Count == 0);
        }

        // False when vanilla's refresh threw, which skips the flicker.
        private static bool RefreshPoweredLightsList()
        {
            try
            {
                RoundManager round = RoundManager.Instance;
                if (round != null)
                    round.RefreshLightsList();
                return true;
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Power.lightsRefresh"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems] Refreshing the powered light list failed; the power-failure flicker is skipped this round; check the log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems] Powered light flicker skipped: {ex}");
                return false;
            }
        }

        private static void FlickerPoweredLights()
        {
            try
            {
                RoundManager round = RoundManager.Instance;
                if (round != null)
                    round.FlickerLights(flickerFlashlights: true);
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Power.lightFlicker"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems] The powered light flicker failed; the lights stay as they are this round; check the log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems] Powered light flicker skipped: {ex}");
            }
        }

        private void SetShipPowerVisualStateLocal(bool powerOnline)
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null) return;

            if (DeferPowerVisualDuringTakeover(powerOnline)) return;

            try
            {
                ApplyPrimaryMapScreenPower(sor, powerOnline);
                sor.shipRoomLights?.SetShipLightsOnLocalClientOnly(setLightsOn: powerOnline);
                Y4NGZCore.Modules.ShipSystems.ShipStatusSignals.PublishPowerVisual(powerOnline);
                SetVanillaShipScreensPoweredLocal(powerOnline);
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Power.localVisualSync"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems] The local ship power visual could not be applied; the ship lights and screens may not follow the power state this round; check the log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems] Local ship power visual sync failed: {ex}");
            }
        }

        private static void SetShipAlarmAnimation(bool active)
        {
            try
            {
                NetworkObject alarmObject = StartOfRound.Instance?.shipAnimatorObject;
                Animator animator = alarmObject != null ? alarmObject.GetComponent<Animator>() : null;
                animator?.SetBool("AlarmRinging", active);
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Power.alarmAnimation"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems] The ship alarm animation could not be switched; the alarm animation stays as it is this round; check the log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems] Ship alarm animation sync failed: {ex}");
            }
        }

        private void EnsureBatteryAudioClips()
        {
            if (_batteryThudClip == null)
                _batteryThudClip = CreateImpactThudClip();
            if (_batteryFaultClip == null)
                _batteryFaultClip = CreateElectricalFaultClip();

            if (!_batteryAudioLoadStarted)
            {
                _batteryAudioLoadStarted = true;
                StartCoroutine(LoadBatteryAudioClipsStaged());
            }
        }

        internal AudioClip BatteryWorkingLoopClip => _batteryWorkingLoopClip;
        internal AudioClip BatteryBrokenLoopClip => _batteryBrokenLoopClip;
        internal AudioClip BatteryAlarmClip => _batteryAlarmClip;
        internal void RequestBatteryAudioClips() => EnsureBatteryAudioClips();

        private ExternalBatteryStation GetBatteryAudioStation()
        {
            // Feedback can precede the staged world build. Preserve its audio state without
            // forcing that build synchronously or dropping the first hit/failure event.
            if (_batteryStation == null)
                _batteryStation = new ExternalBatteryStation(this);
            return _batteryStation;
        }

        private string _batteryAudioLoadStage;

        /// <summary>The decoder for a shipped battery cue, by extension: .wav, .ogg, otherwise MP3.</summary>
        private static AudioType BatteryAudioType(string fileName)
        {
            if (fileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                return AudioType.WAV;
            return fileName.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ? AudioType.OGGVORBIS : AudioType.MPEG;
        }

        /// <summary>
        /// Battery clips load through one sequenced coroutine, one load started per
        /// frame. Prioritize the sabotage alarm and working loop, then the hit thud and remaining
        /// shipped cues. Every main-thread step is timed, including <c>GetContent</c>.
        /// </summary>
        private IEnumerator LoadBatteryAudioClipsStaged()
        {
            // Nothing on the frame the load is started: Awake already paid the procedural fallbacks.
            yield return null;

            var loads = new (string File, Action<AudioClip> Assign)[]
            {
                ("alarm_distant_1.ogg", clip => _batteryAlarmClip = clip),
                ("WorkingBatteryLoop.mp3", clip => _batteryWorkingLoopClip = clip),
                ("BatteryHit.mp3", clip => _batteryThudClip = clip),
                ("BrokenBatteryLoop.mp3", clip => _batteryBrokenLoopClip = clip),
                ("ShipPowerDown.mp3", clip => _batteryPowerDownClip = clip),
                ("BatteryDock.mp3", clip => _batteryDockClip = clip),
                ("BatteryHitMonster.mp3", clip => _batteryHitMonsterClip = clip),
            };

            int resolved = 0;
            int frames = 1;
            double cpuMilliseconds = 0d;
            double maxStepMilliseconds = 0d;
            string maxStepFile = "none";
            for (int i = 0; i < loads.Length; i++)
            {
                if (i > 0)
                {
                    yield return null;
                    frames++;
                }

                string file = loads[i].File;
                Action<AudioClip> assign = loads[i].Assign;
                IEnumerator load = LoadBatteryAudioClipFromDisk(file, clip =>
                {
                    assign(clip);
                    resolved++;
                });
                while (true)
                {
                    long stepStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    bool more;
                    try
                    {
                        more = load.MoveNext();
                    }
                    catch (Exception ex)
                    {
                        // One failing clip leaves its existing fallback (if any); the rest still load.
                        ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] Battery audio load threw for {file}; retaining existing clip: {ex.Message}");
                        more = false;
                    }

                    double stepMilliseconds = SlowTickElapsedMilliseconds(stepStart);
                    ShipSystemsBootstrap.Log.LogInfo(
                        $"[LGUShipSystems.Perf] Battery.AudioStage.{_batteryAudioLoadStage} frame={Time.frameCount} took {stepMilliseconds:0.00}ms ({file}).");
                    cpuMilliseconds += stepMilliseconds;
                    if (stepMilliseconds > maxStepMilliseconds)
                    {
                        maxStepMilliseconds = stepMilliseconds;
                        maxStepFile = file + " " + _batteryAudioLoadStage;
                    }

                    if (!more)
                        break;

                    yield return load.Current;
                    frames++;
                }
            }

            ShipSystemsBootstrap.Log.LogInfo(
                $"[LGUShipSystems.Perf] Battery audio staged: {resolved}/{loads.Length} clip(s) over {frames} frame(s), " +
                $"mainThreadCpu={cpuMilliseconds:0.00}ms, maxStep={maxStepMilliseconds:0.00}ms ({maxStepFile}).");
        }

        private IEnumerator LoadBatteryAudioClipFromDisk(string fileName, Action<AudioClip> assign)
        {
            _batteryAudioLoadStage = "ResolvePath";
            string path = ResolveBatteryAudioPath(fileName);
            if (string.IsNullOrEmpty(path))
            {
                ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems] Battery audio missing: {fileName}; retaining existing clip if available.");
                yield break;
            }

            yield return null;
            _batteryAudioLoadStage = "Request";
            using (UnityEngine.Networking.UnityWebRequest request =
                UnityEngine.Networking.UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, BatteryAudioType(fileName)))
            {
                // Stream decoding runs on the audio thread instead of decompressing the whole
                // MP3 or Ogg on GetContent's main-thread step. Still await the full local-file transfer
                // before publishing it; live battery state, not the loader, owns playback.
                var handler = (UnityEngine.Networking.DownloadHandlerAudioClip)request.downloadHandler;
                handler.streamAudio = BatteryAudioType(fileName) != AudioType.WAV;
                yield return null;
                _batteryAudioLoadStage = "Send";
                yield return request.SendWebRequest();
                _batteryAudioLoadStage = "ClipReady";
                if (request.result != UnityEngine.Networking.UnityWebRequest.Result.Success)
                {
                    ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems] Failed loading battery audio '{path}': {request.error}");
                    yield break;
                }

                AudioClip clip = UnityEngine.Networking.DownloadHandlerAudioClip.GetContent(request);
                if (clip == null)
                    yield break;

                clip.name = "LGUShipSystems_" + fileName;
                assign(clip);
                yield return null;
                _batteryAudioLoadStage = "Release";
            }
        }

        private static string ResolveBatteryAudioPath(string fileName)
        {
            string assemblyDir = System.IO.Path.GetDirectoryName(typeof(ShipSystemsBootstrap).Assembly.Location) ?? string.Empty;
            string[] candidates =
            {
                !string.IsNullOrWhiteSpace(assemblyDir) ? System.IO.Path.Combine(assemblyDir, "Audio", fileName) : null,
                // This feature ships in its own package, so the plugin directory holding the
                // payload is named after it. Both Gale layouts are listed for the same reason
                // the deploy target lists both.
                System.IO.Path.Combine(BepInEx.Paths.PluginPath, "Y4NGZShipSystems", "Audio", fileName),
                System.IO.Path.Combine(BepInEx.Paths.PluginPath, "y4ngz-Y4NGZShipSystems", "Audio", fileName),
                System.IO.Path.Combine(BepInEx.Paths.PluginPath, "Audio", fileName),
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                string candidate = candidates[i];
                if (!string.IsNullOrWhiteSpace(candidate) && System.IO.File.Exists(candidate))
                    return candidate;
            }

            return null;
        }

        private void PlayShipAudibleOneShot(AudioClip clip, float volume)
        {
            if (clip == null) return;

            Transform parent = _batteryStation != null ? _batteryStation.AudioRoot : null;
            StartOfRound sor = StartOfRound.Instance;
            if (parent == null && sor != null)
                parent = sor.elevatorTransform;
            if (parent == null || !parent.gameObject.activeInHierarchy) return;

            if (_shipCueSource == null)
            {
                GameObject go = new GameObject("LGUShipSystems_ShipCueAudio");
                _shipCueSource = go.AddComponent<AudioSource>();
                ExternalBatteryStation.ConfigureShipCueSource(_shipCueSource);
                _shipCueSource.loop = false;
                _shipCueSource.volume = 1f;
            }
            if (_shipCueSource.transform.parent != parent)
                _shipCueSource.transform.SetParent(parent, false);
            if (!_shipCueSource.gameObject.activeSelf)
                _shipCueSource.gameObject.SetActive(true);
            _shipCueSource.PlayOneShot(clip, Mathf.Clamp01(volume));
        }

        private void StopShipAudio()
        {
            if (_shipCueSource == null) return;
            _shipCueSource.Stop();
            UnityEngine.Object.Destroy(_shipCueSource.gameObject);
            _shipCueSource = null;
        }

        private void PlayWorldOneShot(AudioClip clip, Vector3 position, float volume, float maxDistance)
        {
            if (clip == null) return;

            GameObject go = new GameObject("LGUShipSystems_BatteryImpactAudio");
            StartOfRound sor = StartOfRound.Instance;
            if (sor != null && sor.elevatorTransform != null)
                go.transform.SetParent(sor.elevatorTransform, false);
            go.transform.position = position;
            AudioSource source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = false;
            source.spatialBlend = 1f;
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 4f;
            source.maxDistance = Mathf.Max(12f, maxDistance);
            source.volume = Mathf.Clamp01(volume);
            source.PlayOneShot(clip);
            Destroy(go, clip.length + 0.25f);
        }



        // Held while the full-wall takeover owns the monitors. Deliberately NOT
        // gated on _primaryMonitorTakeoverActive — CCTV scopes itself to the two
        // large lower monitors and expects these power visuals to keep running.
        private bool DeferPowerVisualDuringTakeover(bool powerOnline)
        {
            if (!ExternalMonitorTakeoverActive) return false;

            _powerVisualDeferred = true;
            _deferredPowerVisualOnline = powerOnline;
            // The takeover repaints the monitor faces itself, so whatever we
            // last applied is no longer what is on screen. Forget it, or the
            // replay once the takeover ends would be swallowed by the guard.
            _appliedPowerVisualOnline = null;
            LogVerbose($"Ship power visual deferred during external monitor takeover (online={powerOnline}).");
            return true;
        }

        private void ApplyPrimaryMapScreenPower(StartOfRound sor, bool powerOnline)
        {
            if (PrimaryMonitorTakeoverActiveScope)
            {
                _primaryMapScreenPowerDeferred = true;
                _deferredPrimaryMapScreenPowerOnline = powerOnline;
                LogVerbose($"Primary map-screen power deferred during monitor takeover (online={powerOnline}).");
                return;
            }

            sor?.mapScreen?.SwitchScreenOn(on: powerOnline);
        }

        private void ApplyShipPowerVisualState(bool powerOnline)
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null) return;

            // Defer check first: it invalidates the applied cache, so a takeover
            // that matches the currently applied state still replays afterwards.
            if (DeferPowerVisualDuringTakeover(powerOnline)) return;

            // Change-guard. Everything below is idempotent world
            // state, and SetShipLightsServerRpc is a network call that vanilla
            // also persists; re-issuing it on every drain broadcast would be an
            // RPC storm. A null cache (fresh round, post-takeover) applies once.
            if (_appliedPowerVisualOnline == powerOnline) return;
            _appliedPowerVisualOnline = powerOnline;

            try
            {
                ApplyPrimaryMapScreenPower(sor, powerOnline);
                if (sor.IsServer)
                    sor.shipRoomLights?.SetShipLightsServerRpc(setLightsOn: powerOnline);
                else
                    sor.shipRoomLights?.SetShipLightsOnLocalClientOnly(setLightsOn: powerOnline);
                Y4NGZCore.Modules.ShipSystems.ShipStatusSignals.PublishPowerVisual(powerOnline);
                SetVanillaShipScreensPoweredLocal(powerOnline);
                if (!powerOnline)
                    RequestMonitorWallCensus();
                else
                    _monitorWallCensusPending = false;
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Power.visualSync"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems] The ship power visual could not be applied; the ship lights and screens may not follow the power state this round; check the log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems] Ship power visual sync failed: {ex}");
            }
        }

        // The census identified the screens that stay lit after power-off:
        // vanilla 'Cube' slot ShipScreen1Mat and 'SingleScreen' ShipScreen2Mat
        // (both emissive). Swap those slots to a black material while power is
        // off — swap references only, never mutate the vanilla materials.
        private void SetVanillaShipScreensPoweredLocal(bool powerOnline)
        {
            bool off = !powerOnline;
            if (_shipScreenPowerOff == off)
                return;
            _shipScreenPowerOff = off;

            try
            {
                if (off)
                    BuildShipScreenPowerCacheIfNeeded();

                for (int i = 0; i < _shipScreenRenderers.Count; i++)
                {
                    MeshRenderer renderer = _shipScreenRenderers[i];
                    if (renderer == null)
                        continue;
                    renderer.sharedMaterials = off ? _shipScreenBlackMaterials[i] : _shipScreenOriginalMaterials[i];
                }
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Power.screenBlackout"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems] The vanilla ship screens could not be swapped to their power-off material; they may stay lit during an outage this round; check the log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems] Vanilla ship screen power swap failed: {ex}");
            }
        }

        private void BuildShipScreenPowerCacheIfNeeded()
        {
            bool valid = _shipScreenRenderers.Count > 0;
            for (int i = 0; valid && i < _shipScreenRenderers.Count; i++)
            {
                if (_shipScreenRenderers[i] == null)
                    valid = false;
            }

            if (valid)
                return;

            _shipScreenRenderers.Clear();
            _shipScreenOriginalMaterials.Clear();
            _shipScreenBlackMaterials.Clear();

            // This cache blacks out screens by swapping whole
            // sharedMaterials arrays on MonitorWall/Cube and SingleScreen. Under
            // GeneralImprovements' UseBetterMonitors both of those renderers are
            // disabled, so the swap would black out nothing; retargeting it onto
            // GI's screens is worse still, because GI adopts a foreign
            // sharedMaterial as an "OverwrittenMaterial" and re-applies it on
            // every power toggle and group rebuild — the blackout would outlive
            // the power cut. GI runs its own monitor power handling; leave it to it.
            if (GeneralImprovementsMonitors.BetterMonitorsActive)
            {
                GeneralImprovementsMonitors.LogStandDown(
                    ShipSystemsBootstrap.Log,
                    "the ship-screen power blackout",
                    "GI disabled the vanilla screen meshes and owns monitor power for its own; " +
                    "a sharedMaterial swap onto GI screens would be adopted permanently");
                return;
            }

            EnsureShipScreenBlackMaterial();
            MeshRenderer[] renderers = GetMonitorWallRenderers();
            if (_monitorWallRoot == null)
                return;

            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer renderer = renderers[i];
                if (renderer == null)
                    continue;
                string rendererName = renderer.gameObject.name;
                if (rendererName != "Cube" && rendererName != "SingleScreen")
                    continue;

                Material[] original = renderer.sharedMaterials;
                Material[] black = (Material[])original.Clone();
                bool any = false;
                for (int m = 0; m < black.Length; m++)
                {
                    string materialName = black[m] != null ? black[m].name ?? string.Empty : string.Empty;
                    if (materialName.StartsWith("ShipScreen", StringComparison.OrdinalIgnoreCase))
                    {
                        black[m] = _shipScreenBlackMaterial;
                        any = true;
                    }
                }

                if (!any)
                    continue;

                _shipScreenRenderers.Add(renderer);
                _shipScreenOriginalMaterials.Add(original);
                _shipScreenBlackMaterials.Add(black);
            }
        }

        private void EnsureShipScreenBlackMaterial()
        {
            if (_shipScreenBlackMaterial != null)
                return;

            Shader shader = Shader.Find("HDRP/Unlit") ?? Shader.Find("Standard");
            _shipScreenBlackMaterial = new Material(shader) { name = "LGUShipSystems_ScreenOffBlack" };
            _shipScreenBlackMaterial.color = Color.black;
            if (_shipScreenBlackMaterial.HasProperty("_UnlitColor"))
                _shipScreenBlackMaterial.SetColor("_UnlitColor", Color.black);
            if (_shipScreenBlackMaterial.HasProperty("_BaseColor"))
                _shipScreenBlackMaterial.SetColor("_BaseColor", Color.black);
        }

        /// <summary>
        /// The monitor wall's renderers, inactive ones included, from one cached walk. The
        /// wall is found and walked again only once it or one of the cached renderers is destroyed.
        /// </summary>
        private MeshRenderer[] GetMonitorWallRenderers()
        {
            if (MonitorWallSnapshotValid())
                return _monitorWallRenderers;

            GameObject wall = GameObject.Find(MonitorWallPath);
            _monitorWallRoot = wall != null ? wall.transform : null;
            _monitorWallRenderers = wall != null ? wall.GetComponentsInChildren<MeshRenderer>(true) : Array.Empty<MeshRenderer>();
            return _monitorWallRenderers;
        }

        private bool MonitorWallSnapshotValid()
        {
            if (_monitorWallRoot == null)
                return false;

            for (int i = 0; i < _monitorWallRenderers.Length; i++)
            {
                if (_monitorWallRenderers[i] == null)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Makes the blackout material, then walks the monitor wall, one step per frame and never on
        /// a frame that already ran first-time world work, on a frame with working power, so a
        /// power-off transition (the failure flicker, a critical blip, the census) only swaps and
        /// reads cached references. Re-checked every two seconds; a step runs again only when stale.
        /// </summary>
        private void TickMonitorWallPrewarm()
        {
            if (_batteryBroken || !_shipPowerOnline || _firstTimeWorldWorkThisFrame ||
                (_batteryStation != null && _batteryStation.IsBuilding) ||
                Time.unscaledTime < _nextMonitorWallPrewarmAt)
                return;

            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            string step = null;
            try
            {
                if (!GeneralImprovementsMonitors.BetterMonitorsActive && _shipScreenBlackMaterial == null)
                {
                    step = "BlackMaterial";
                    EnsureShipScreenBlackMaterial();
                }
                else if (!MonitorWallSnapshotValid())
                {
                    step = "WallWalk";
                    GetMonitorWallRenderers();
                }
            }
            catch (Exception ex)
            {
                step = null;
                LogVerbose($"Monitor wall prewarm failed: {ex.Message}");
            }

            if (step == null)
            {
                _nextMonitorWallPrewarmAt = Time.unscaledTime + MonitorWallPrewarmIntervalSeconds;
                return;
            }

            // The material step hands the next frame to the wall walk; a walk that finds no wall waits the interval.
            _nextMonitorWallPrewarmAt = step == "BlackMaterial" ? 0f : Time.unscaledTime + MonitorWallPrewarmIntervalSeconds;
            _firstTimeWorldWorkThisFrame = true;
            double milliseconds = SlowTickElapsedMilliseconds(start);
            int stepBit = step == "BlackMaterial" ? 1 : 2;
            bool firstRun = (_monitorWallPrewarmLoggedSteps & stepBit) == 0;
            _monitorWallPrewarmLoggedSteps |= stepBit;
            string receipt = $"[LGUShipSystems.Perf] MonitorWall.Prewarm.{step} frame={Time.frameCount} took {milliseconds:0.00}ms.";
            if (milliseconds >= 8d)
                ShipSystemsBootstrap.Log.LogWarning(receipt);
            else if (firstRun)
                ShipSystemsBootstrap.Log.LogInfo(receipt);
        }

        // The one-shot census is staged: requested by the power-off transition, logged by a
        // failure stage on a later frame while the screens are dark, dropped when power returns first.
        private void RequestMonitorWallCensus()
        {
            if (_loggedMonitorWallState)
                return;

            _monitorWallCensusPending = true;
            _failureStages.DeferThisFrame();
        }

        private void TickMonitorWallCensus()
        {
            if (!_monitorWallCensusPending || !_shipScreenPowerOff || !_failureStages.TryBegin(out long start))
                return;

            _monitorWallCensusPending = false;
            int logged = LogMonitorWallStateOnce();
            _failureStages.End("Census", start, $"renderers={logged}");
        }

        // One-shot power-off census of the monitor wall so the next Player.log
        // identifies which screen (the beige neighbour) stays lit in the dark.
        private int LogMonitorWallStateOnce()
        {
            if (_loggedMonitorWallState)
                return 0;
            _loggedMonitorWallState = true;

            int logged = 0;
            try
            {
                MeshRenderer[] renderers = GetMonitorWallRenderers();
                if (_monitorWallRoot == null || !_monitorWallRoot.gameObject.activeInHierarchy)
                {
                    ShipSystemsBootstrap.Log.LogInfo("[LGUShipSystems.PowerOff] MonitorWall not found for census.");
                    return 0;
                }

                for (int i = 0; i < renderers.Length; i++)
                {
                    MeshRenderer r = renderers[i];
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    Material[] mats = r.sharedMaterials;
                    string matNames = string.Empty;
                    for (int m = 0; m < mats.Length; m++)
                    {
                        Material mat = mats[m];
                        if (mat == null) continue;
                        bool emissive = mat.HasProperty("_EmissiveColor") && mat.GetColor("_EmissiveColor").maxColorComponent > 0.01f;
                        matNames += $"{mat.name}(emissive={emissive}); ";
                    }
                    ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems.PowerOff] MonitorWall renderer '{r.gameObject.name}': {matNames}");
                    logged++;
                }
            }
            catch (Exception ex)
            {
                LogVerbose($"Monitor wall census failed: {ex.Message}");
            }

            return logged;
        }

        private static AudioClip CreateImpactThudClip()
        {
            int sampleRate = 44100;
            float duration = 0.34f;
            int samples = Mathf.Max(1, Mathf.RoundToInt(duration * sampleRate));
            float[] data = new float[samples];
            float phase = 0f;
            float filteredNoise = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)samples;
                float hz = Mathf.Lerp(78f, 38f, t);
                phase += hz / sampleRate;
                float envelope = Mathf.Exp(-t * 10.5f);
                filteredNoise += 0.12f * ((UnityEngine.Random.value * 2f - 1f) - filteredNoise);
                float body = Mathf.Sin(phase * Mathf.PI * 2f) * 0.95f;
                data[i] = (body + filteredNoise * 0.35f) * envelope * 0.9f;
            }

            AudioClip clip = AudioClip.Create("LGUShipSystems_BatteryImpact", samples, 1, sampleRate, stream: false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateElectricalFaultClip()
        {
            int sampleRate = 44100;
            float duration = 1.35f;
            int samples = Mathf.Max(1, Mathf.RoundToInt(duration * sampleRate));
            float[] data = new float[samples];
            float lowPass = 0f;
            float thumpPhase = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)samples;
                float white = UnityEngine.Random.value * 2f - 1f;
                lowPass += 0.06f * (white - lowPass);
                thumpPhase += 45f / sampleRate;
                float thump = Mathf.Sin(thumpPhase * Mathf.PI * 2f) * Mathf.Exp(-t * 7.5f) * 0.62f;
                float crackle = lowPass * (1.2f + Mathf.Sin(t * Mathf.PI * 36f) * 0.2f);
                float envelope = Mathf.Clamp01(1f - t * t);
                data[i] = (crackle * 0.45f + thump) * envelope * 0.68f;
            }

            AudioClip clip = AudioClip.Create("LGUShipSystems_BatteryFailure", samples, 1, sampleRate, stream: false);
            clip.SetData(data, 0);
            return clip;
        }

    }
}
