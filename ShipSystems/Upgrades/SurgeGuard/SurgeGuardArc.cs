using System;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.SurgeGuard
{
    /// <summary>
    /// #1760 S3 the Surge Guard's local one-shot presentation: a code-built electric arc from the battery
    /// socket to the attacker, a short point-light flash at the socket and the vanilla charging-station zap.
    /// No networking: the host path and the network handler call <see cref="Play"/> on every peer.
    /// One root (<c>Y4NGZ_SurgeGuardArc</c>) is created lazily, stays inactive between plays and is rebuilt
    /// on demand if a scene unload destroyed it.
    /// </summary>
    internal static class SurgeGuardArc
    {
        private const string RootName = "Y4NGZ_SurgeGuardArc";
        private const string LogPrefix = "[ShipSystems.SurgeGuard] ";
        private const string HdrpUnlitShader = "HDRP/Unlit";

        private static GameObject _root;
        private static SurgeGuardArcView _view;
        private static Material _material;
        private static bool _materialWarned;
        private static bool _materialHdrp;
        private static ItemCharger _charger;
        private static float _pendingAt;
        private static bool _audioWarned;
        private static bool _coldWarned;
        private static bool _wanted;
        private static float _nextChargerSearch;
        // One pending Play for a cold arc, served by the presentation tick (no allocation: plain fields).
        private static bool _pending;
        private static Vector3 _pendingSocket;
        private static Transform _pendingTarget;
        private static Vector3 _pendingFallback;

        private const float ChargerRetrySeconds = 5f;
        private const float PendingMaxSeconds = 1f;

        /// <summary>True while the refit is installed on this peer; the presentation tick only maintains the arc then.</summary>
        internal static bool Wanted
        {
            get => _wanted;
            set => _wanted = value;
        }

        /// <summary>
        /// Idempotent warm-up: root, view, strands, light, audio source, material and the cached charger zap.
        /// Runs from refit apply and the presentation tick, never from the hit path.
        /// </summary>
        internal static void Prepare()
        {
            EnsureView();
            ResolveMaterial();
            if (_charger == null)
                SearchCharger(Time.unscaledTime);
        }

        /// <summary>
        /// Plays the arc from <paramref name="socketWorld"/> to <paramref name="target"/>'s body, or to
        /// <paramref name="targetFallbackWorld"/> once the target is null or destroyed. Restarts a running arc.
        /// Builds and searches nothing: a cold arc keeps one pending request for <see cref="Tick"/>.
        /// </summary>
        internal static void Play(Vector3 socketWorld, Transform target, Vector3 targetFallbackWorld)
        {
            if (_root == null || _view == null)
            {
                // Only a wanted arc keeps a request; the tick drops it once it is stale.
                if (!_wanted)
                    return;

                _pending = true;
                _pendingAt = Time.unscaledTime;
                _pendingSocket = socketWorld;
                _pendingTarget = target;
                _pendingFallback = targetFallbackWorld;
                return;
            }

            Begin(socketWorld, target, targetFallbackWorld);
        }

        /// <summary>Presentation tick: re-prepares a lost root, serves the pending Play, retries a missing charger every 5 s.</summary>
        internal static void Tick(float unscaledNow)
        {
            if (!_wanted)
                return;

            // A late arc reads as a glitch: a request older than a second is dropped, not played.
            if (_pending && unscaledNow - _pendingAt > PendingMaxSeconds)
            {
                _pending = false;
                _pendingTarget = null;
            }

            if (_root == null || _view == null)
            {
                Prepare();
                if (_pending && !_coldWarned)
                {
                    _coldWarned = true;
                    ModuleLog.ShipSystems.LogWarning(LogPrefix + "Arc was cold; rebuilt on the presentation tick.");
                }
            }
            else if (_charger == null && unscaledNow >= _nextChargerSearch)
            {
                SearchCharger(unscaledNow);
            }

            if (_pending && _root != null && _view != null)
            {
                _pending = false;
                Transform target = _pendingTarget;
                _pendingTarget = null;
                Begin(_pendingSocket, target, _pendingFallback);
            }
        }

        /// <summary>Destroys the root and the shared material and clears every reference. Safe to call twice.</summary>
        internal static void Teardown()
        {
            _pendingAt = 0f;
            _wanted = false;
            _pending = false;
            _pendingTarget = null;
            if (_root != null)
                UnityEngine.Object.Destroy(_root);
            if (_material != null)
                UnityEngine.Object.Destroy(_material);
            _root = null;
            _view = null;
            _material = null;
            _materialWarned = false;
            _materialHdrp = false;
            _charger = null;
            _nextChargerSearch = 0f;
        }

        private static void Begin(Vector3 socketWorld, Transform target, Vector3 targetFallbackWorld)
        {
            // The cached charger only: a missing or destroyed one plays silent until the tick finds it again.
            AudioSource zap = _charger != null ? _charger.zapAudio : null;
            AudioClip clip = zap != null ? zap.clip : null;
            AudioMixerGroup mixer = clip != null ? zap.outputAudioMixerGroup : null;
            _root.SetActive(true);
            _view.Begin(socketWorld, target, targetFallbackWorld, _material, _materialHdrp, clip, mixer);
        }

        private static void EnsureView()
        {
            if (_root != null && _view != null)
                return;

            if (_root != null)
                UnityEngine.Object.Destroy(_root);
            _root = new GameObject(RootName);
            _root.SetActive(false);
            _view = _root.AddComponent<SurgeGuardArcView>();
            _view.Build();
            // Run Awake/OnEnable of every component now, so the first hit does not.
            _view.Warm();
        }

        /// <summary>The one scene search for the vanilla charging station; logs once when it has no zap clip.</summary>
        private static void SearchCharger(float unscaledNow)
        {
            _nextChargerSearch = unscaledNow + ChargerRetrySeconds;
            _charger = UnityEngine.Object.FindObjectOfType<ItemCharger>();
            AudioSource zap = _charger != null ? _charger.zapAudio : null;
            if ((zap == null || zap.clip == null) && !_audioWarned)
            {
                _audioWarned = true;
                ModuleLog.ShipSystems.LogWarning(LogPrefix +
                    "No ItemCharger zapAudio clip found; the arc plays silent.");
            }
        }

        /// <summary>
        /// Additive transparent HDRP/Unlit with the turret flash recipe (ShipTurret.Vfx.cs:473-537, fog-on-transparent
        /// keyword included so HDRP keeps the transparent variant), sprite/unlit fallbacks for other pipelines.
        /// Built once per session; <see cref="SurgeGuardArcView"/> fades it per strand through a property block.
        /// </summary>
        private static Material ResolveMaterial()
        {
            if (_material != null)
                return _material;

            Shader shader = Shader.Find(HdrpUnlitShader)
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Color")
                ?? Shader.Find("Standard");
            if (shader == null)
            {
                if (!_materialWarned)
                {
                    _materialWarned = true;
                    ModuleLog.ShipSystems.LogWarning(LogPrefix + "No unlit shader found; the arc plays without beams.");
                }
                return null;
            }

            Color core = SurgeGuardArcView.ArcColor;
            var material = new Material(shader)
            {
                name = "Y4NGZ_SurgeGuardArc",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3100
            };
            SetColorIfPresent(material, "_UnlitColor", core);
            SetColorIfPresent(material, "_BaseColor", core);
            SetColorIfPresent(material, "_Color", core);
            SetColorIfPresent(material, "_EmissiveColor", core * SurgeGuardArcView.Emission);
            SetFloatIfPresent(material, "_SurfaceType", 1f);
            SetFloatIfPresent(material, "_BlendMode", 1f);
            SetFloatIfPresent(material, "_AlphaCutoffEnable", 0f);
            SetFloatIfPresent(material, "_ZWrite", 0f);
            SetFloatIfPresent(material, "_TransparentZWrite", 0f);
            SetFloatIfPresent(material, "_SrcBlend", (float)BlendMode.SrcAlpha);
            SetFloatIfPresent(material, "_DstBlend", (float)BlendMode.One);
            SetFloatIfPresent(material, "_AlphaSrcBlend", (float)BlendMode.SrcAlpha);
            SetFloatIfPresent(material, "_AlphaDstBlend", (float)BlendMode.One);
            SetFloatIfPresent(material, "_CullMode", (float)CullMode.Off);
            SetFloatIfPresent(material, "_TransparentCullMode", (float)CullMode.Off);
            SetFloatIfPresent(material, "_DoubleSidedEnable", 1f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.EnableKeyword("_BLENDMODE_ADD");
            material.DisableKeyword("_BLENDMODE_ALPHA");
            material.EnableKeyword("_ENABLE_FOG_ON_TRANSPARENT");
            material.EnableKeyword("_ALPHABLEND_ON");
            material.DisableKeyword("_ALPHATEST_ON");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            _materialHdrp = shader.name == HdrpUnlitShader;
            if (_materialHdrp)
            {
                try
                {
                    HDMaterial.ValidateMaterial(material);
                }
                catch (Exception ex)
                {
                    ModuleLog.ShipSystems.LogWarning(LogPrefix + "Arc material validation skipped: " + ex.Message);
                }
            }

            _material = material;
            return material;
        }

        private static void SetColorIfPresent(Material material, string property, Color value)
        {
            if (material.HasProperty(property))
                material.SetColor(property, value);
        }

        private static void SetFloatIfPresent(Material material, string property, float value)
        {
            if (material.HasProperty(property))
                material.SetFloat(property, value);
        }
    }
}
