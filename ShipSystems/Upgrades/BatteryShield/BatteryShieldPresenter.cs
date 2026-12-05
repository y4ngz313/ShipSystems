using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Assets;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.BatteryShield
{
    /// <summary>
    /// #1525 S7c local shield presentation on host and clients, with no gameplay decisions: the
    /// bundled emitter and field beside the exterior battery's visual, the emitter's hum while the
    /// station's working loop could play, and a field pulse for every hit the station presents.
    /// </summary>
    internal sealed class BatteryShieldPresenter : MonoBehaviour
    {
        private const string PresenterName = "Y4NGZ_BatteryShieldPresenter";
        private const string InstanceName = "Y4NGZ_BatteryShield";
        // The station root (ExternalBatteryStation.cs:315) under StartOfRound.elevatorTransform and its
        // battery visual (ExternalBatteryStation.Visuals.cs:521). Placement only moves the root; the debug
        // editor reparents it, and only back under elevatorTransform, so this path always finds it.
        private const string StationRootName = "LGUShipSystems_ExteriorBattery";
        private const string BatteryVisualName = "BatteryCoreVisual";
        private const string BatteryVisualPath = StationRootName + "/" + BatteryVisualName;
        // Only the authored battery prefab has its Bay part (BatteryAssetLoader.cs:17); the fallback cube
        // (BatteryAssetLoader.cs:37-41,147-154) has no frame the shield was authored in.
        private const string AuthoredBayPartName = "Bay";
        private const string BundleFileName = "y4ngz-ship-shield.bundle";
        private const string PrefabAddress = "assets/y4ngz/shipsystems/shield/shieldemitter.prefab";
        private const string HumClipAddress = "assets/y4ngz/shipsystems/shield/shieldhum.wav";
        private const string EmitterChildName = "Emitter";
        private const string FieldChildName = "Field";
        // FuelItemSounds' donor: the big bolt's prefab source carries the vanilla item SFX mixer group.
        private const string MixerDonorItemName = "BigBolt";
        private const float AttachIntervalSeconds = 0.5f;
        private const float HumMinDistance = 1.5f;
        private const float HumMaxDistance = 14f;
        private const float PulseSeconds = 0.6f;
        private const float PulseMaxAlpha = 0.6f;
        private const float PulseAlphaGain = 4f;
        private const float PulseEmissiveGain = 8f;
        // The exterior battery's stage receipt threshold (ExternalBatteryStation.cs ReportBatteryTickStage):
        // an attach step that takes this long is named in an [LGUShipSystems.Perf] line.
        private const double SlowAttachStepMilliseconds = 8d;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissiveColorId = Shader.PropertyToID("_EmissiveColor");

        // #1525: the first attach in a session cost one 54-60 ms frame when one Update loaded the bundle
        // and prefab, instantiated it, loaded the hum clip and swept every loaded Item. Like the exterior
        // battery's staged build (BatteryStationBuildPlan) it runs one step a frame; the prefab and the
        // clip load async and are polled.
        private enum AttachStage
        {
            None,
            LoadBundle,
            RequestPrefab,
            WaitPrefab,
            Instantiate,
            RequestHum,
            WaitHum,
            CreateHum,
        }

        private static BatteryShieldPresenter _presenter;
        // Session-wide like SidecarBundle's own cache: a missing bundle, a broken prefab or the fallback
        // battery cube logs once and ends the attach attempts; a missing hum clip warns once and leaves
        // the emitter silent.
        private static bool _attachUnavailable;
        private static bool _humClipWarned;
        // Kept once loaded, so a re-attach (battery rebuild, layout pass) loads neither again.
        private static GameObject _prefab;
        private static AudioClip _humClip;
        private static AudioMixerGroup _humMixerGroup;
        private static bool _humMixerResolved;

        private bool _attached;
        private Transform _stationRoot;
        private Transform _visual;
        private GameObject _instance;
        private Transform _emitter;
        private Renderer _field;
        private AudioSource _hum;
        private float _nextAttachAt;
        private bool _fieldShown;
        private bool _humPlaying;
        private MaterialPropertyBlock _block;
        private bool _hasBaseColor;
        private bool _hasEmissive;
        private Color _baseColor;
        private Color _baseEmissive;
        private float _pulseAlpha;
        private float _pulseStartedAt;
        private bool _pulsing;
        private bool _removed;
        // The staged attach: its step, the bundle and station LoadBundle probed, and the pending loads.
        private AttachStage _attachStage;
        private AssetBundle _bundle;
        private Transform _stagedStationRoot;
        private AssetBundleRequest _prefabRequest;
        private AssetBundleRequest _humRequest;

        /// <summary>
        /// Shows (one presenter, attaching as soon as the battery exists) or removes the presentation.
        /// Idempotent: a repeated call with the same value changes and logs nothing.
        /// </summary>
        internal static void Apply(bool present)
        {
            if (present)
            {
                if (_presenter == null)
                    Create();
                return;
            }

            BatteryShieldPresenter presenter = _presenter;
            _presenter = null;
            if (presenter == null)
                return;

            presenter.Remove();
            UnityEngine.Object.Destroy(presenter.gameObject);
        }

        private static void Create()
        {
            // A plain scene root, never DontDestroyOnLoad, so unloading the ship's scene removes it. It
            // joins the ship's scene when a moon is the active one, so a moon unload never takes it.
            var go = new GameObject(PresenterName);
            StartOfRound sor = StartOfRound.Instance;
            if (sor != null && sor.gameObject.scene.IsValid() && go.scene != sor.gameObject.scene)
                SceneManager.MoveGameObjectToScene(go, sor.gameObject.scene);
            _presenter = go.AddComponent<BatteryShieldPresenter>();
        }

        private void Awake()
        {
            ExternalBatteryStation.HitPresented += OnHitPresented;
        }

        private void OnDestroy()
        {
            Remove();
        }

        private void Update()
        {
            // Removed ahead of its deferred Destroy (Apply(false), teardown): never attach again.
            if (_removed)
                return;

            // Rebuilt or torn down with its ship: the instance died with the station root.
            if (_attached && _instance == null)
                LoseAttachment();

            if (_attachStage != AttachStage.None)
            {
                RunAttachStage();
            }
            else if (!_attached && !_attachUnavailable && Time.unscaledTime >= _nextAttachAt)
            {
                _nextAttachAt = Time.unscaledTime + AttachIntervalSeconds;
                _attachStage = AttachStage.LoadBundle;
                RunAttachStage();
            }

            if (!_attached)
                return;

            ShipSystemsController controller = ShipSystemsController.Instance;
            bool broken = controller != null && controller.BatteryBroken;
            TickField(broken);
            TickHum(broken);
        }

        /// <summary>
        /// Runs the pending attach step; Update calls it at most once a frame. LoadBundle probes the
        /// finished, authored station and takes the bundle handle, RequestPrefab starts the prefab
        /// load, WaitPrefab polls it, Instantiate attaches the field, then RequestHum, WaitHum and
        /// CreateHum give the attached emitter its hum. A prefab or clip already loaded skips its
        /// request and wait.
        /// </summary>
        private void RunAttachStage()
        {
            AttachStage stage = _attachStage;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                switch (stage)
                {
                    case AttachStage.LoadBundle:
                        LoadBundle();
                        break;
                    case AttachStage.RequestPrefab:
                        RequestPrefab();
                        break;
                    case AttachStage.WaitPrefab:
                        WaitPrefab();
                        break;
                    case AttachStage.Instantiate:
                        InstantiateEmitter();
                        break;
                    case AttachStage.RequestHum:
                        RequestHum();
                        break;
                    case AttachStage.WaitHum:
                        WaitHum();
                        break;
                    case AttachStage.CreateHum:
                        CreateHum();
                        break;
                }
            }
            catch
            {
                // Retrying a throwing step would throw every frame: the next probe starts over.
                ResetAttachStaging();
                throw;
            }
            finally
            {
                ReportAttachStage(stage, start);
            }
        }

        private void LoadBundle()
        {
            Transform visual = FindFinishedBatteryVisual();
            if (visual == null)
            {
                _attachStage = AttachStage.None;
                return;
            }
            if (IsFallbackCube(visual))
                return;
            if (!SidecarBundle.TryLoad(BundleFileName, out _bundle))
            {
                Unavailable(BundleFileName + " did not load");
                return;
            }

            _stagedStationRoot = visual.parent;
            _attachStage = _prefab != null ? AttachStage.Instantiate : AttachStage.RequestPrefab;
        }

        private void RequestPrefab()
        {
            if (!StagedStationStands())
                return;
            _prefabRequest = _bundle.LoadAssetAsync<GameObject>(PrefabAddress);
            _attachStage = AttachStage.WaitPrefab;
        }

        private void WaitPrefab()
        {
            if (!StagedStationStands() || !_prefabRequest.isDone)
                return;
            _prefab = _prefabRequest.asset as GameObject;
            _prefabRequest = null;
            if (_prefab == null)
            {
                Unavailable(BundleFileName + " lacks " + PrefabAddress);
                return;
            }
            _attachStage = AttachStage.Instantiate;
        }

        private void InstantiateEmitter()
        {
            // Found again now: only the station LoadBundle probed, still standing and finished, takes
            // the prefab; a replaced one starts over at the next probe.
            Transform visual = FindFinishedBatteryVisual();
            if (visual == null || visual.parent != _stagedStationRoot)
            {
                CancelAttach("battery station replaced");
                return;
            }
            if (IsFallbackCube(visual))
                return;

            // A sibling of the battery visual, never its child: every renderer-bounds measure over the
            // visual (damage receiver, mount rear extent, broken-cell drop, apparatus fit) stays bare.
            Transform stationRoot = visual.parent;
            GameObject instance = UnityEngine.Object.Instantiate(_prefab, stationRoot, false);
            bool attached = false;
            try
            {
                instance.name = InstanceName;
                // Authored in the battery visual's local frame: the visual's own pose places it.
                Transform root = instance.transform;
                root.localPosition = visual.localPosition;
                root.localRotation = visual.localRotation;
                root.localScale = visual.localScale;
                SetLayer(root, visual.gameObject.layer);
                Transform emitter = root.Find(EmitterChildName);
                Transform fieldChild = root.Find(FieldChildName);
                Renderer field = fieldChild != null ? fieldChild.GetComponent<Renderer>() : null;
                if (emitter == null || field == null)
                {
                    Unavailable(PrefabAddress + " lacks its " + EmitterChildName + " child or a rendered " + FieldChildName + " child");
                    return;
                }

                ReadFieldBaselines(field.sharedMaterial);
                _attached = true;
                _stationRoot = stationRoot;
                _visual = visual;
                _instance = instance;
                _emitter = emitter;
                _field = field;
                _fieldShown = field.enabled;
                attached = true;
            }
            finally
            {
                // Never a half-built copy: a rejected or throwing attach destroys its own.
                if (!attached)
                    UnityEngine.Object.Destroy(instance);
            }

            _stagedStationRoot = null;
            _attachStage = _humClip != null ? AttachStage.CreateHum : AttachStage.RequestHum;
            ModuleLog.ShipSystems.LogInfo($"[ShipSystems.BatteryShield] Emitter attached under {PathOf(stationRoot)} beside {BatteryVisualName} (field visible {BatteryShieldSettings.FieldVisible()}, hum volume {BatteryShieldSettings.HumVolume():0.00}).");
        }

        private void RequestHum()
        {
            _humRequest = _bundle.LoadAssetAsync<AudioClip>(HumClipAddress);
            _attachStage = AttachStage.WaitHum;
        }

        private void WaitHum()
        {
            if (!_humRequest.isDone)
                return;
            _humClip = _humRequest.asset as AudioClip;
            _humRequest = null;
            if (_humClip != null)
            {
                _attachStage = AttachStage.CreateHum;
                return;
            }

            ResetAttachStaging();
            if (!_humClipWarned)
            {
                _humClipWarned = true;
                ModuleLog.ShipSystems.LogWarning($"[ShipSystems.BatteryShield] {BundleFileName} lacks {HumClipAddress}; the shield emitter stays silent.");
            }
        }

        private void CreateHum()
        {
            ResetAttachStaging();
            _hum = CreateHumSource(_emitter.gameObject);
        }

        // The finished station's battery visual; null while none stands or it is still building.
        private static Transform FindFinishedBatteryVisual()
        {
            StartOfRound sor = StartOfRound.Instance;
            Transform ship = sor != null ? sor.elevatorTransform : null;
            Transform visual = ship != null ? ship.Find(BatteryVisualPath) : null;
            // The root turns active in the staged build's last row: attach to the finished station only.
            return visual != null && visual.parent.gameObject.activeSelf ? visual : null;
        }

        private bool IsFallbackCube(Transform visual)
        {
            if (visual.Find(AuthoredBayPartName) != null)
                return false;

            _attachUnavailable = true;
            ResetAttachStaging();
            ModuleLog.ShipSystems.LogInfo($"[ShipSystems.BatteryShield] {BatteryVisualName} is the fallback cube (battery bundle unavailable); no shield emitter, field or hum this session.");
            return true;
        }

        // Every step before the instantiate first checks the station LoadBundle probed still stands.
        private bool StagedStationStands()
        {
            if (_stagedStationRoot != null)
                return true;
            CancelAttach("battery station removed");
            return false;
        }

        private void CancelAttach(string reason)
        {
            ModuleLog.ShipSystems.LogInfo($"[ShipSystems.BatteryShield] Attach stopped at {_attachStage} ({reason}); the next probe starts over.");
            ResetAttachStaging();
        }

        // Drops the staging and its pending loads. Unity cannot cancel an AssetBundleRequest: an
        // abandoned one only finishes loading its asset into the bundle, and nothing instantiates it.
        private void ResetAttachStaging()
        {
            _attachStage = AttachStage.None;
            _bundle = null;
            _stagedStationRoot = null;
            _prefabRequest = null;
            _humRequest = null;
        }

        private void Unavailable(string reason)
        {
            _attachUnavailable = true;
            ResetAttachStaging();
            ModuleLog.ShipSystems.LogWarning($"[ShipSystems.BatteryShield] {reason}; no shield emitter, field or hum this session.");
        }

        private static void ReportAttachStage(AttachStage stage, long start)
        {
            double milliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
            if (milliseconds >= SlowAttachStepMilliseconds)
                ModuleLog.ShipSystems.LogWarning(
                    $"[LGUShipSystems.Perf] BatteryShield.Attach.{stage} frame={Time.frameCount} took {milliseconds:0.00}ms.");
        }

        private bool BatteryVisible => _stationRoot.gameObject.activeInHierarchy && _visual.gameObject.activeInHierarchy;

        private void ReadFieldBaselines(Material material)
        {
            _hasBaseColor = material != null && material.HasProperty(BaseColorId);
            _hasEmissive = material != null && material.HasProperty(EmissiveColorId);
            _baseColor = _hasBaseColor ? material.GetColor(BaseColorId) : Color.clear;
            _baseEmissive = _hasEmissive ? material.GetColor(EmissiveColorId) : Color.black;
            _pulseAlpha = Mathf.Min(PulseMaxAlpha, _baseColor.a * PulseAlphaGain);
            if (_block == null)
                _block = new MaterialPropertyBlock();
        }

        private static AudioSource CreateHumSource(GameObject emitter)
        {
            AudioSource source = emitter.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.clip = _humClip;
            source.loop = true;
            source.spatialBlend = 1f;
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = HumMinDistance;
            source.maxDistance = HumMaxDistance;
            source.volume = BatteryShieldSettings.HumVolume();
            source.outputAudioMixerGroup = ResolveHumMixerGroup();
            return source;
        }

        // Once found, kept: the donor is a vanilla item asset, looked up in the game's item list rather
        // than a sweep of every loaded Item. Null (Unity's default output) without one.
        private static AudioMixerGroup ResolveHumMixerGroup()
        {
            if (_humMixerResolved)
                return _humMixerGroup;

            StartOfRound sor = StartOfRound.Instance;
            List<Item> items = sor != null && sor.allItemsList != null ? sor.allItemsList.itemsList : null;
            if (items == null)
                return null;
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (item == null || item.name != MixerDonorItemName || item.spawnPrefab == null)
                    continue;
                AudioSource donor = item.spawnPrefab.GetComponent<AudioSource>();
                if (donor == null)
                    continue;
                _humMixerGroup = donor.outputAudioMixerGroup;
                _humMixerResolved = true;
                break;
            }
            return _humMixerGroup;
        }

        private void TickField(bool broken)
        {
            bool show = !broken && BatteryVisible && BatteryShieldSettings.FieldVisible();
            if (show != _fieldShown)
            {
                _fieldShown = show;
                _field.enabled = show;
                if (!show)
                    EndPulse();
            }

            if (_pulsing)
                TickPulse();
        }

        private void OnHitPresented()
        {
            if (!_attached || _instance == null || !_fieldShown || (!_hasBaseColor && !_hasEmissive))
                return;

            // A hit during a pulse restarts it.
            _pulseStartedAt = Time.unscaledTime;
            _pulsing = true;
            if (ShipSystemsBootstrap.VerboseLogging?.Value == true)
                ModuleLog.ShipSystems.LogInfo("[ShipSystems.BatteryShield] Field pulse.");
        }

        private void TickPulse()
        {
            float t = (Time.unscaledTime - _pulseStartedAt) / PulseSeconds;
            if (t >= 1f)
            {
                EndPulse();
                return;
            }

            // Ease-out: the flash falls fastest right after the hit and settles into the baseline.
            float k = (1f - t) * (1f - t);
            if (_hasBaseColor)
            {
                Color color = _baseColor;
                color.a = Mathf.Lerp(_baseColor.a, _pulseAlpha, k);
                _block.SetColor(BaseColorId, color);
            }
            if (_hasEmissive)
                _block.SetColor(EmissiveColorId, _baseEmissive * (1f + PulseEmissiveGain * k));
            _field.SetPropertyBlock(_block);
        }

        private void EndPulse()
        {
            if (!_pulsing)
                return;
            _pulsing = false;
            if (_field != null)
                _field.SetPropertyBlock(null);
        }

        private void TickHum(bool broken)
        {
            if (_hum == null)
                return;

            float volume = BatteryShieldSettings.HumVolume();
            string stopReason = HumStopReason(broken, volume);
            bool play = stopReason == null;
            if (play && _hum.volume != volume)
                _hum.volume = volume;
            if (play == _humPlaying)
                return;

            _humPlaying = play;
            if (play)
            {
                _hum.Play();
                ModuleLog.ShipSystems.LogInfo($"[ShipSystems.BatteryShield] Hum playing (clip {_hum.clip.name}, volume {volume:0.00}, linear {HumMinDistance:0.#}-{HumMaxDistance:0.#} m).");
            }
            else
            {
                _hum.Stop();
                ModuleLog.ShipSystems.LogInfo($"[ShipSystems.BatteryShield] Hum stopped ({stopReason}).");
            }
        }

        private string HumStopReason(bool broken, float volume)
        {
            // The station's working-loop condition (ExternalBatteryStation.Audio.cs:153).
            StartOfRound ship = StartOfRound.Instance;
            if (ship == null || !ship.shipHasLanded || ship.inShipPhase)
                return "ship not landed";
            if (broken)
                return "battery broken";
            if (!BatteryVisible)
                return "battery hidden";
            if (volume <= 0f)
                return "volume 0";
            return null;
        }

        private void LoseAttachment()
        {
            if (_humPlaying)
                ModuleLog.ShipSystems.LogInfo("[ShipSystems.BatteryShield] Hum stopped (battery station removed).");
            ClearAttachment();
        }

        private void ClearAttachment()
        {
            ResetAttachStaging();
            _attached = false;
            _stationRoot = null;
            _visual = null;
            _instance = null;
            _emitter = null;
            _field = null;
            _hum = null;
            _fieldShown = false;
            _humPlaying = false;
            _pulsing = false;
        }

        /// <summary>Full removal, safe from <see cref="OnDestroy"/>; logs only the first time.</summary>
        private void Remove()
        {
            if (_removed)
                return;
            _removed = true;

            ExternalBatteryStation.HitPresented -= OnHitPresented;
            if (_hum != null)
                _hum.Stop();
            if (_humPlaying)
                ModuleLog.ShipSystems.LogInfo("[ShipSystems.BatteryShield] Hum stopped (presentation removed).");
            if (_instance != null)
                UnityEngine.Object.Destroy(_instance);
            ClearAttachment();
            if (ReferenceEquals(_presenter, this))
                _presenter = null;
            ModuleLog.ShipSystems.LogInfo("[ShipSystems.BatteryShield] Presentation removed.");
        }

        private static void SetLayer(Transform transform, int layer)
        {
            transform.gameObject.layer = layer;
            for (int i = 0; i < transform.childCount; i++)
                SetLayer(transform.GetChild(i), layer);
        }

        private static string PathOf(Transform transform)
        {
            var path = new StringBuilder(transform.name);
            for (Transform parent = transform.parent; parent != null; parent = parent.parent)
                path.Insert(0, '/').Insert(0, parent.name);
            return path.ToString();
        }
    }
}
