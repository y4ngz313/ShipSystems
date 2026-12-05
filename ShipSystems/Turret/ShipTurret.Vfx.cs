using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Y4NGZCore.Diagnostics;
using Y4NGZCompany.ShipSystems.Assets;

namespace Y4NGZCompany.ShipSystems.Turret
{
    internal static partial class ShipTurret
    {
        private const float RotateCueMaxSeconds = 0.38f;
        private const float AudioDirectionResetSeconds = 0.55f;
        private const float RecoilDurationSeconds = 0.34f;
        // Metres at the asset's authored scale: the Gun node slides back, the turret view less.
        private const float RecoilDistance = 0.12f;
        private const float RecoilPitchKick = -4.6f;
        private const float CameraRecoilDistance = 0.03f;
        private const float CameraRecoilPitch = -3.4f;

        private static Material _impactDustMaterial;
        private static Material _muzzleFlashMaterial;
        private static Material _muzzleSmokeMaterial;
        private static bool _muzzleSmokeMaterialResolved;
        private static bool _smokeUsesFlipbook;
        private const string SmokeMaterialAddress =
            "assets/y4ngz/shipsystems/shipturret/m_shipturret_smoke.mat";
        private static Texture2D _softParticleTexture;
        private static Shader _effectShader;
        private static bool _effectShaderResolved;
        private static bool _smokeUsesRendererAlpha;
        private static Gradient _smokeAlphaGradient;
        private static AnimationCurve _smokeSizeCurve;
        private static readonly AnimationCurve SmokeFrameCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
        private static MaterialPropertyBlock _smokeProperties;
        // Two guns at the minimum one-second shot cooldown permit at most six overlapping puffs.
        private static readonly SmokePuff[] ActiveSmoke = new SmokePuff[8];
        private static readonly ParticleSystem.Burst[] SmokeBurst =
            { new ParticleSystem.Burst(0f, ShipTurretShotVfxProfile.SmokeCount) };
        private static readonly ParticleSystem.Burst[] FlashBurst =
            { new ParticleSystem.Burst(0f, ShipTurretShotVfxProfile.FlashCount) };
        private static readonly int SmokeUnlitColorId = Shader.PropertyToID("_UnlitColor");
        private static readonly int SmokeBaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int SmokeColorId = Shader.PropertyToID("_Color");

        private struct SmokePuff
        {
            internal ParticleSystemRenderer Renderer;
            internal float StartedAt;
            internal float Alpha;
        }

        private static void TickAudioCues()
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < Guns.Length; i++)
            {
                TurretGun gun = Guns[i];
                if (gun.RotateSource != null && gun.RotateSource.isPlaying && now >= gun.RotateCueStopAt)
                    gun.RotateSource.Stop();
                if (gun.LastRotateDirection != 0 && now - gun.LastRotateAt > AudioDirectionResetSeconds)
                    gun.LastRotateDirection = 0;
            }

            TickMuzzleSmoke(Time.time);
        }

        /// <summary>The local operator's turn sound: a short cue each time the dominant turn direction changes.</summary>
        private static void PlayRotateCue(TurretGun gun, Vector2 delta)
        {
            float now = Time.unscaledTime;
            gun.LastRotateAt = now;
            int direction = ResolveDominantDirection(delta);
            if (direction == 0 || direction == gun.LastRotateDirection)
                return;

            gun.LastRotateDirection = direction;
            gun.RotateCueStopAt = now + RotateCueMaxSeconds;
            EnsureAudioSources(gun);
            PlayShortCue(gun.RotateSource, _rotateClip, 0.34f);
        }

        private static void TriggerRecoil(TurretGun gun)
        {
            gun.RecoilStartedAt = Time.unscaledTime;
            ApplyAim(gun);
        }

        private static float GetCurrentRecoil01(TurretGun gun)
        {
            float elapsed = Time.unscaledTime - gun.RecoilStartedAt;
            if (elapsed < 0f || elapsed >= RecoilDurationSeconds)
                return 0f;

            float t = elapsed / RecoilDurationSeconds;
            if (t < 0.14f)
                return Mathf.Lerp(0f, 1f, t / 0.14f);

            float settle = Mathf.Clamp01((t - 0.14f) / 0.86f);
            return 1f - Mathf.SmoothStep(0f, 1f, settle);
        }

        private static void PlayShortCue(AudioSource source, AudioClip clip, float volume)
        {
            if (source == null || clip == null) return;
            source.Stop();
            source.clip = clip;
            source.volume = volume;
            source.loop = false;
            source.time = 0f;
            source.Play();
        }

        private static int ResolveDominantDirection(Vector2 delta)
        {
            if (delta.sqrMagnitude < 0.0001f) return 0;
            if (Mathf.Abs(delta.x) >= Mathf.Abs(delta.y))
                return delta.x >= 0f ? 1 : -1;
            return delta.y >= 0f ? 2 : -2;
        }

        private static void PlayFireAudio(TurretGun gun)
        {
            EnsureAudioSources(gun);
            if (gun.FireSource == null) return;
            AudioClip clip = null;
            if (_fireClips != null && _fireClips.Length > 0)
                clip = _fireClips[UnityEngine.Random.Range(0, _fireClips.Length)];
            if (clip != null)
                gun.FireSource.PlayOneShot(clip, 0.88f);
        }

        /// <summary>#1760 W15-A: the burst's guaranteed-visible part on the feed (layer 0), beside vanilla's explosion prefab.</summary>
        private static void SpawnBurstDust(Vector3 point, Vector3 normal)
        {
            GameObject dust = CreateFallbackDust(point, normal, ShipTurretShotVfxProfile.BurstDustScale);
            if (dust != null)
                UnityEngine.Object.Destroy(dust, 4f);
        }

        // From the host's muzzle origin on the wire: the gun the result names, at its authoritative aim.
        private static void SpawnMuzzleEffects(Vector3 origin, Vector3 direction)
        {
            Vector3 forward = direction.sqrMagnitude > 0.001f ? direction.normalized : Vector3.forward;
            Vector3 muzzle = origin;
            Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);

            GameObject flash = CreateMuzzleFlash(muzzle + forward * 0.22f, rotation);
            if (flash != null)
                UnityEngine.Object.Destroy(flash, ShipTurretShotVfxProfile.FlashDestroyDelay);

            GameObject smoke = CreateMuzzleSmoke(muzzle + forward * 0.38f, rotation);
            if (smoke != null)
                UnityEngine.Object.Destroy(smoke, ShipTurretShotVfxProfile.SmokeDestroyDelay);
        }

        private static GameObject CreateMuzzleFlash(Vector3 position, Quaternion rotation)
        {
            var go = new GameObject("Y4NGZ_ShipTurretMuzzleFlash");
            go.transform.SetPositionAndRotation(position, rotation);

            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ParticleSystem.MainModule main = ps.main;
            main.duration = ShipTurretShotVfxProfile.FlashEmissionDuration;
            main.startLifetime = new ParticleSystem.MinMaxCurve(
                ShipTurretShotVfxProfile.FlashLifetimeMin, ShipTurretShotVfxProfile.FlashLifetimeMax);
            main.startSpeed = new ParticleSystem.MinMaxCurve(
                ShipTurretShotVfxProfile.FlashSpeedMin, ShipTurretShotVfxProfile.FlashSpeedMax);
            main.startSize = new ParticleSystem.MinMaxCurve(
                ShipTurretShotVfxProfile.FlashSizeMin, ShipTurretShotVfxProfile.FlashSizeMax);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.92f, 0.48f, 0.95f),
                new Color(1f, 0.34f, 0.06f, 0.72f));
            main.loop = false;
            main.playOnAwake = false;
            main.maxParticles = ShipTurretShotVfxProfile.FlashCount;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(FlashBurst);
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 17f;
            shape.radius = 0.06f;
            ParticleSystemRenderer renderer = go.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                renderer.sharedMaterial = GetMuzzleFlashMaterial();
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
                renderer.sortingFudge = 8f;
                renderer.maxParticleSize = 2f;
            }

            var lightObject = new GameObject("Y4NGZ_ShipTurretMuzzleLight");
            lightObject.transform.SetParent(go.transform, false);
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(1f, 0.72f, 0.28f, 1f);
            light.range = ShipTurretShotVfxProfile.FlashLightRange;
            light.shadows = LightShadows.None;
            HDAdditionalLightData hdLight = lightObject.GetComponent<HDAdditionalLightData>();
            if (hdLight == null)
                hdLight = lightObject.AddComponent<HDAdditionalLightData>();
            if (hdLight != null)
                hdLight.SetIntensity(ShipTurretShotVfxProfile.FlashLightLumens, LightUnit.Lumen);
            // HDRP owns the Light component too: expire the child, never just the required component.
            UnityEngine.Object.Destroy(lightObject, ShipTurretShotVfxProfile.FlashLightDuration);
            ps.Play();
            return go;
        }

        private static GameObject CreateMuzzleSmoke(Vector3 position, Quaternion rotation)
        {
            var go = new GameObject("Y4NGZ_ShipTurretMuzzleSmoke");
            go.transform.SetPositionAndRotation(position, rotation);

            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ParticleSystem.MainModule main = ps.main;
            main.duration = ShipTurretShotVfxProfile.SmokeEmissionDuration;
            main.startLifetime = new ParticleSystem.MinMaxCurve(
                ShipTurretShotVfxProfile.SmokeLifetimeMin, ShipTurretShotVfxProfile.SmokeLifetimeMax);
            main.startSpeed = new ParticleSystem.MinMaxCurve(
                ShipTurretShotVfxProfile.SmokeSpeedMin, ShipTurretShotVfxProfile.SmokeSpeedMax);
            main.startSize = new ParticleSystem.MinMaxCurve(
                ShipTurretShotVfxProfile.SmokeSizeMin, ShipTurretShotVfxProfile.SmokeSizeMax);
            main.startColor = Color.white;
            main.loop = false;
            main.playOnAwake = false;
            main.maxParticles = ShipTurretShotVfxProfile.SmokeCount;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(SmokeBurst);
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 26f;
            shape.radius = 0.08f;
            EnsureSmokeCurves();
            ParticleSystem.ColorOverLifetimeModule colour = ps.colorOverLifetime;
            colour.enabled = true;
            colour.color = new ParticleSystem.MinMaxGradient(_smokeAlphaGradient);
            ParticleSystem.SizeOverLifetimeModule size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, _smokeSizeCurve);
            ParticleSystem.VelocityOverLifetimeModule velocity = ps.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.y = ShipTurretShotVfxProfile.SmokeUpwardDrift;
            ParticleSystem.LimitVelocityOverLifetimeModule drag = ps.limitVelocityOverLifetime;
            drag.enabled = true;
            drag.dampen = 0f;
            drag.drag = ShipTurretShotVfxProfile.SmokeDrag;
            drag.multiplyDragByParticleVelocity = true;
            ParticleSystemRenderer renderer = go.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                renderer.sharedMaterial = GetMuzzleSmokeMaterial();
                if (_smokeUsesFlipbook)
                {
                    main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
                    ParticleSystem.TextureSheetAnimationModule sheet = ps.textureSheetAnimation;
                    sheet.enabled = true;
                    sheet.numTilesX = 4;
                    sheet.numTilesY = 4;
                    sheet.animation = ParticleSystemAnimationType.WholeSheet;
                    sheet.cycleCount = 1;
                    sheet.frameOverTime = new ParticleSystem.MinMaxCurve(1f, SmokeFrameCurve);
                }
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
                renderer.sortingFudge = 5f;
                renderer.maxParticleSize = 1.3f;
                TrackMuzzleSmoke(renderer);
            }

            ps.Play();
            return go;
        }

        /// <summary>Use the same profile for particle-aware fallbacks and HDRP's renderer-wide fade.</summary>
        private static void EnsureSmokeCurves()
        {
            if (_smokeAlphaGradient != null) return;
            _smokeAlphaGradient = new Gradient();
            _smokeAlphaGradient.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(ShipTurretShotVfxProfile.SmokeAlpha(0f), 0f),
                    new GradientAlphaKey(
                        ShipTurretShotVfxProfile.SmokeAlpha(ShipTurretShotVfxProfile.SmokeAlphaPeakTime),
                        ShipTurretShotVfxProfile.SmokeAlphaPeakTime),
                    new GradientAlphaKey(ShipTurretShotVfxProfile.SmokeAlpha(1f), 1f),
                });
            _smokeSizeCurve = AnimationCurve.Linear(
                0f, ShipTurretShotVfxProfile.SmokeSizeMultiplier(0f),
                1f, ShipTurretShotVfxProfile.SmokeSizeMultiplier(1f));
        }

        private static void TrackMuzzleSmoke(ParticleSystemRenderer renderer)
        {
            int slot = 0;
            for (int i = 0; i < ActiveSmoke.Length; i++)
            {
                if (ActiveSmoke[i].Renderer == null)
                {
                    slot = i;
                    break;
                }
                if (ActiveSmoke[i].StartedAt < ActiveSmoke[slot].StartedAt)
                    slot = i;
            }
            if (ActiveSmoke[slot].Renderer != null)
                UnityEngine.Object.Destroy(ActiveSmoke[slot].Renderer.gameObject);
            ActiveSmoke[slot] = new SmokePuff { Renderer = renderer, StartedAt = Time.time, Alpha = 0f };
            if (_smokeUsesRendererAlpha)
            {
                if (_smokeProperties == null)
                    _smokeProperties = new MaterialPropertyBlock();
                ApplyMuzzleSmokeAlpha(renderer, 0f);
            }
        }

        /// <summary>HDRP/Unlit does not consume particle vertex alpha; fade each burst without material clones.</summary>
        private static void TickMuzzleSmoke(float now)
        {
            for (int i = 0; i < ActiveSmoke.Length; i++)
            {
                ref SmokePuff puff = ref ActiveSmoke[i];
                if (puff.Renderer == null)
                {
                    puff = default;
                    continue;
                }
                if (!_smokeUsesRendererAlpha)
                    continue;
                float alpha = ShipTurretShotVfxProfile.SmokeAlpha(
                    (now - puff.StartedAt) / ShipTurretShotVfxProfile.SmokeLifetimeMax);
                if (alpha == puff.Alpha)
                    continue;
                puff.Alpha = alpha;
                ApplyMuzzleSmokeAlpha(puff.Renderer, alpha);
            }
        }

        private static void ApplyMuzzleSmokeAlpha(ParticleSystemRenderer renderer, float alpha)
        {
            var colour = new Color(ShipTurretShotVfxProfile.SmokeRed, ShipTurretShotVfxProfile.SmokeGreen,
                ShipTurretShotVfxProfile.SmokeBlue, ShipTurretShotVfxProfile.SmokeOpacity * alpha);
            _smokeProperties.SetColor(SmokeUnlitColorId, colour);
            _smokeProperties.SetColor(SmokeBaseColorId, colour);
            _smokeProperties.SetColor(SmokeColorId, colour);
            renderer.SetPropertyBlock(_smokeProperties);
        }

        /// <summary>
        /// #1760 W15-A: one shell's moving streak in the old tracer's additive material and colours (bright head, clear
        /// tail), on layer 0 so the feed renders it. <see cref="UpdateShellStreak"/> places it every tick.
        /// </summary>
        private static LineRenderer CreateShellStreak()
        {
            var go = new GameObject("Y4NGZ_ShipTurretShell");
            LineRenderer line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = ShipTurretShotVfxProfile.ShellStreakPoints;
            line.widthMultiplier = ShipTurretShotVfxProfile.ShellStreakWidth;
            line.numCapVertices = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            Material material = GetMuzzleFlashMaterial();
            if (material != null)
                line.sharedMaterial = material;
            line.startColor = new Color(1f, 0.92f, 0.52f, 0.82f);
            line.endColor = new Color(1f, 0.45f, 0.04f, 0f);
            // A backstop only: the shell's burst, fuse or clear destroys it long before.
            UnityEngine.Object.Destroy(go, ShipTurretShell.MaxFlightSeconds + 1f);
            return line;
        }

        /// <summary>The streak's head at the shell's position <paramref name="flightSeconds"/> into its flight, its points sampled back along the arc.</summary>
        private static void UpdateShellStreak(in ShellFlight shell, float flightSeconds)
        {
            LineRenderer streak = shell.Streak;
            if (streak == null)
                return;

            int last = ShipTurretShotVfxProfile.ShellStreakPoints - 1;
            for (int i = 0; i <= last; i++)
            {
                float t = flightSeconds - ShipTurretShotVfxProfile.ShellStreakSeconds * i / last;
                streak.SetPosition(i, ShipTurretShell.PositionAt(shell.Origin, shell.Direction, shell.Gravity, t));
            }
        }

        private static void DestroyShellStreak(LineRenderer streak)
        {
            if (streak != null)
                UnityEngine.Object.Destroy(streak.gameObject);
        }

        private static GameObject CreateFallbackDust(Vector3 point, Vector3 normal, float scale)
        {
            var go = new GameObject("Y4NGZ_ShipTurretImpactDust");
            Vector3 hitNormal = normal.sqrMagnitude > 0.001f ? normal.normalized : Vector3.up;
            go.transform.position = point + hitNormal * 0.08f;
            go.transform.rotation = Quaternion.LookRotation(hitNormal);
            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = ps.main;
            main.duration = 1.0f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.45f, 1.05f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(4.2f * scale, 8.0f * scale);
            main.startSize = new ParticleSystem.MinMaxCurve(0.35f * scale, 0.95f * scale);
            main.startColor = new Color(0.54f, 0.47f, 0.36f, 0.82f);
            main.gravityModifier = 0.85f;
            main.maxParticles = 120;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.loop = false;
            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 72) });
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 58f;
            shape.radius = 0.34f * scale;
            ParticleSystemRenderer renderer = go.GetComponent<ParticleSystemRenderer>();
            Material material = GetImpactDustMaterial();
            if (renderer != null && material != null)
            {
                renderer.sharedMaterial = material;
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
                renderer.sortingFudge = 5f;
                renderer.maxParticleSize = 2.5f;
            }
            ps.Play();
            return go;
        }

        private static Material GetImpactDustMaterial()
        {
            if (_impactDustMaterial != null) return _impactDustMaterial;
            _impactDustMaterial = CreateSoftParticleMaterial(
                "Y4NGZ_ShipTurretDustMaterial",
                new Color(0.52f, 0.46f, 0.34f, 0.58f),
                additive: false);
            return _impactDustMaterial;
        }

        private static Material GetMuzzleFlashMaterial()
        {
            if (_muzzleFlashMaterial != null) return _muzzleFlashMaterial;
            _muzzleFlashMaterial = CreateSoftParticleMaterial(
                "Y4NGZ_ShipTurretMuzzleFlashMaterial",
                new Color(1f, 0.72f, 0.16f, 0.86f),
                additive: true);
            return _muzzleFlashMaterial;
        }

        private static Material GetMuzzleSmokeMaterial()
        {
            if (_muzzleSmokeMaterialResolved) return _muzzleSmokeMaterial;
            _muzzleSmokeMaterialResolved = true;
            if (SidecarBundle.TryLoad(ShipTurretRigContract.BundleFileName, out AssetBundle bundle) &&
                bundle.Contains(SmokeMaterialAddress))
            {
                Material authored = bundle.LoadAsset<Material>(SmokeMaterialAddress);
                if (authored != null && authored.shader != null &&
                    authored.HasProperty("_UnlitColorMap") &&
                    authored.GetTexture("_UnlitColorMap") is Texture2D atlas &&
                    atlas.width == 1024 && atlas.height == 1024)
                {
                    // Own only the clone; the bundle keeps its material and atlas across round resets.
                    _muzzleSmokeMaterial = new Material(authored)
                    {
                        name = "Y4NGZ_ShipTurretMuzzleSmokeMaterial",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    _smokeUsesFlipbook = true;
                    _smokeUsesRendererAlpha = true;
                    return _muzzleSmokeMaterial;
                }
            }
            _muzzleSmokeMaterial = CreateSoftParticleMaterial(
                "Y4NGZ_ShipTurretMuzzleSmokeMaterial",
                new Color(ShipTurretShotVfxProfile.SmokeRed, ShipTurretShotVfxProfile.SmokeGreen,
                    ShipTurretShotVfxProfile.SmokeBlue, ShipTurretShotVfxProfile.SmokeOpacity),
                additive: false);
            // These two fallbacks multiply vertex colour; the remaining candidates need the renderer fade.
            _smokeUsesRendererAlpha = _effectShader != null &&
                _effectShader.name != ShipTurretShotVfxProfile.SpritesDefaultShader &&
                _effectShader.name != ShipTurretShotVfxProfile.LegacyAlphaBlendedShader;
            return _muzzleSmokeMaterial;
        }

        private static Material CreateSoftParticleMaterial(string name, Color color, bool additive)
        {
            if (!_effectShaderResolved)
            {
                _effectShaderResolved = true;
                ShipTurretShotVfxProfile.Resolve(TryCacheEffectShader);
            }
            Shader shader = _effectShader;
            if (shader == null) return null;

            var material = new Material(shader)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3100
            };
            Texture2D texture = GetSoftParticleTexture();
            if (texture != null)
            {
                if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
                if (material.HasProperty("_BaseColorMap")) material.SetTexture("_BaseColorMap", texture);
                if (material.HasProperty("_UnlitColorMap")) material.SetTexture("_UnlitColorMap", texture);
            }
            SetColor(material, color);
            if (material.HasProperty("_TintColor")) material.SetColor("_TintColor", color);
            if (additive)
            {
                Color emission = color * ShipTurretShotVfxProfile.FlashEmissionMultiplier;
                if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", emission);
                if (material.HasProperty("_EmissiveColor")) material.SetColor("_EmissiveColor", emission);
            }
            SetEffectFloat(material, "_SurfaceType", 1f);
            SetEffectFloat(material, "_BlendMode", additive ? 1f : 0f);
            SetEffectFloat(material, "_Mode", 2f);
            SetEffectFloat(material, "_AlphaCutoffEnable", 0f);
            SetEffectFloat(material, "_ZWrite", 0f);
            SetEffectFloat(material, "_TransparentZWrite", 0f);
            SetEffectFloat(material, "_SrcBlend", (float)BlendMode.SrcAlpha);
            SetEffectFloat(material, "_DstBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            SetEffectFloat(material, "_AlphaSrcBlend", (float)BlendMode.SrcAlpha);
            SetEffectFloat(material, "_AlphaDstBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            SetEffectFloat(material, "_CullMode", (float)CullMode.Off);
            SetEffectFloat(material, "_TransparentCullMode", (float)CullMode.Off);
            SetEffectFloat(material, "_DoubleSidedEnable", 1f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.EnableKeyword(additive ? "_BLENDMODE_ADD" : "_BLENDMODE_ALPHA");
            material.DisableKeyword(additive ? "_BLENDMODE_ALPHA" : "_BLENDMODE_ADD");
            material.EnableKeyword("_ENABLE_FOG_ON_TRANSPARENT");
            material.EnableKeyword("_ALPHABLEND_ON");
            material.DisableKeyword("_ALPHATEST_ON");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            if (shader.name == ShipTurretShotVfxProfile.HdrpUnlitShader)
            {
                try
                {
                    HDMaterial.ValidateMaterial(material);
                }
                catch (Exception ex)
                {
                    ModuleLog.ShipSystems.LogWarning(LogPrefix + "Shot material validation skipped: " + ex.Message);
                }
            }
            return material;
        }

        private static bool TryCacheEffectShader(string name)
        {
            _effectShader = Shader.Find(name);
            return _effectShader != null;
        }

        private static void SetEffectFloat(Material material, string property, float value)
        {
            if (material.HasProperty(property))
                material.SetFloat(property, value);
        }

        private static Texture2D GetSoftParticleTexture()
        {
            if (_softParticleTexture != null) return _softParticleTexture;

            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: true, linear: false)
            {
                name = "Y4NGZ_ShipTurretSoftParticle",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            var pixels = new Color[size * size];
            Vector2 center = new Vector2((size - 1) * 0.5f, (size - 1) * 0.5f);
            float radius = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = Vector2.Distance(new Vector2(x, y), center) / radius;
                    float alpha = Mathf.Clamp01(1f - dist);
                    alpha = alpha * alpha * (3f - 2f * alpha);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            texture.SetPixels(pixels);
            texture.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            _softParticleTexture = texture;
            return _softParticleTexture;
        }

        private static void ReleaseEffectAssets()
        {
            for (int i = 0; i < ActiveSmoke.Length; i++)
            {
                if (ActiveSmoke[i].Renderer != null)
                    UnityEngine.Object.Destroy(ActiveSmoke[i].Renderer.gameObject);
                ActiveSmoke[i] = default;
            }
            if (_impactDustMaterial != null)
                UnityEngine.Object.Destroy(_impactDustMaterial);
            if (_muzzleFlashMaterial != null)
                UnityEngine.Object.Destroy(_muzzleFlashMaterial);
            if (_muzzleSmokeMaterial != null)
                UnityEngine.Object.Destroy(_muzzleSmokeMaterial);
            if (_softParticleTexture != null)
                UnityEngine.Object.Destroy(_softParticleTexture);
            _impactDustMaterial = null;
            _muzzleFlashMaterial = null;
            _muzzleSmokeMaterial = null;
            _muzzleSmokeMaterialResolved = false;
            _smokeUsesFlipbook = false;
            _softParticleTexture = null;
            _effectShader = null;
            _effectShaderResolved = false;
            _smokeUsesRendererAlpha = false;
            _smokeAlphaGradient = null;
            _smokeSizeCurve = null;
            _smokeProperties = null;
        }
    }
}
