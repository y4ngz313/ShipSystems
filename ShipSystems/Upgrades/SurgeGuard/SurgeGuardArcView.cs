using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Y4NGZCompany.ShipSystems.Upgrades.SurgeGuard
{
    /// <summary>
    /// #1760 S3 driver of <see cref="SurgeGuardArc"/>: three world-space strands (a main arc and two thinner
    /// branches) re-jittered every 0.035 s, a point-light flash and the zap one-shot. All buffers are built once
    /// in <see cref="Build"/>; <see cref="Update"/> allocates nothing. The root stays active only while the arc,
    /// flash or sound is still running.
    /// </summary>
    internal sealed class SurgeGuardArcView : MonoBehaviour
    {
        internal static readonly Color ArcColor = new Color(0.6f, 0.85f, 1f, 1f);
        /// <summary>HDR multiplier on the additive emissive colour; same idea as the turret flash (x6 on particles).</summary>
        internal const float Emission = 4f;

        private const int Strands = 3;
        private const int MainPoints = 10;
        private const int BranchPoints = 8;
        private const float ArcSeconds = 0.45f;
        private const float JitterInterval = 0.035f;
        private const float MainWidth = 0.07f;
        private const float BranchWidth = 0.035f;
        private const float MainJitterMetres = 0.22f;
        private const float BranchJitterMetres = 0.12f;
        private const float FlashSeconds = 0.2f;
        // Fraction of the flash spent rising to the peak before the quadratic decay.
        private const float FlashRise = 0.15f;
        private const float FlashPeakLumens = 3000f;
        private const float FlashRange = 6f;
        private const float AudioMinDistance = 4f;
        private const float AudioMaxDistance = 30f;
        private const float FallbackBodyHeight = 1f;

        private static readonly int UnlitColorId = Shader.PropertyToID("_UnlitColor");
        private static readonly int EmissiveColorId = Shader.PropertyToID("_EmissiveColor");
        // Reused at Play to read the target's colliders; never touched per frame.
        private static readonly List<Collider> ColliderBuffer = new List<Collider>(16);

        private readonly LineRenderer[] _lines = new LineRenderer[Strands];
        private readonly Vector3[][] _points = new Vector3[Strands][];
        // Per strand and point, a unit-disc offset in the strand's side/normal plane; the sin envelope scales it.
        private readonly Vector2[][] _offsets = new Vector2[Strands][];
        // Branch b hangs off main point _branchIndex[b], reaching _branchForward[b] of the arc length ahead and _branchSide[b] metres aside.
        private readonly int[] _branchIndex = new int[Strands - 1];
        private readonly float[] _branchForward = new float[Strands - 1];
        private readonly Vector2[] _branchSide = new Vector2[Strands - 1];
        private MaterialPropertyBlock _block;
        private Light _light;
        private HDAdditionalLightData _lightData;
        private AudioSource _audio;

        private Vector3 _socket;
        private Transform _target;
        private Vector3 _bodyLocal;
        private Vector3 _fallback;
        private bool _hdrp;
        private bool _beams;
        private bool _arcLive;
        private bool _flashLive;
        private float _age;
        private float _nextJitter;
        private float _flicker = 1f;
        private float _busyUntil;

        /// <summary>Creates the strands, light and audio source. Runs once, while the root is still inactive.</summary>
        internal void Build()
        {
            _block = new MaterialPropertyBlock();
            for (int i = 0; i < Strands; i++)
            {
                int count = i == 0 ? MainPoints : BranchPoints;
                _points[i] = new Vector3[count];
                _offsets[i] = new Vector2[count];

                var obj = new GameObject(i == 0 ? "ArcMain" : "ArcBranch" + i);
                obj.transform.SetParent(transform, false);
                LineRenderer line = obj.AddComponent<LineRenderer>();
                line.useWorldSpace = true;
                line.positionCount = count;
                line.numCapVertices = 2;
                line.numCornerVertices = 1;
                line.alignment = LineAlignment.View;
                line.textureMode = LineTextureMode.Stretch;
                line.shadowCastingMode = ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.widthMultiplier = i == 0 ? MainWidth : BranchWidth;
                line.startColor = ArcColor;
                line.endColor = ArcColor;
                line.enabled = false;
                _lines[i] = line;
            }

            // The turret muzzle flash's HDRP point-light pattern (ShipTurret.Vfx.cs:196-207).
            var lightObject = new GameObject("ArcFlash");
            lightObject.transform.SetParent(transform, false);
            _light = lightObject.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.color = ArcColor;
            _light.range = FlashRange;
            _light.shadows = LightShadows.None;
            _lightData = lightObject.GetComponent<HDAdditionalLightData>();
            if (_lightData == null)
                _lightData = lightObject.AddComponent<HDAdditionalLightData>();
            _light.enabled = false;

            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.loop = false;
            _audio.spatialBlend = 1f;
            _audio.dopplerLevel = 0f;
            _audio.rolloffMode = AudioRolloffMode.Linear;
            _audio.minDistance = AudioMinDistance;
            _audio.maxDistance = AudioMaxDistance;
        }

        /// <summary>
        /// One activate/deactivate cycle within a frame, run by warm-up: the strands, light and audio source
        /// run their Awake/OnEnable now, not on the first hit. Nothing renders or plays: the strands are
        /// empty, the light sits at 0 lm and playOnAwake is off.
        /// </summary>
        internal void Warm()
        {
            gameObject.SetActive(true);
            for (int i = 0; i < Strands; i++)
                _lines[i].enabled = true;
            _lightData.SetIntensity(0f, LightUnit.Lumen);
            _light.enabled = true;
            for (int i = 0; i < Strands; i++)
                _lines[i].enabled = false;
            _light.enabled = false;
            gameObject.SetActive(false);
        }

        /// <summary>Starts (or restarts) the arc. The root must already be active.</summary>
        internal void Begin(Vector3 socketWorld, Transform target, Vector3 fallbackWorld, Material material, bool hdrp,
            AudioClip clip, AudioMixerGroup mixer)
        {
            _socket = socketWorld;
            _fallback = fallbackWorld;
            _target = target;
            _bodyLocal = target != null ? ResolveBodyLocal(target) : Vector3.zero;
            _hdrp = hdrp;
            _beams = material != null;
            _age = 0f;
            _nextJitter = 0f;
            _arcLive = true;
            _flashLive = true;
            transform.position = socketWorld;

            for (int i = 0; i < Strands; i++)
            {
                LineRenderer line = _lines[i];
                line.sharedMaterial = material;
                line.enabled = _beams;
            }

            _light.enabled = true;
            float busy = ArcSeconds;
            if (clip != null)
            {
                _audio.outputAudioMixerGroup = mixer;
                _audio.PlayOneShot(clip);
                if (clip.length > busy)
                    busy = clip.length;
            }

            _busyUntil = busy + 0.1f;
            Tick();
        }

        private void Update()
        {
            _age += Time.deltaTime;
            Tick();
        }

        private void Tick()
        {
            if (_arcLive)
            {
                if (_age >= ArcSeconds)
                {
                    _arcLive = false;
                    for (int i = 0; i < Strands; i++)
                        _lines[i].enabled = false;
                }
                else if (_beams)
                {
                    DrawArc(_age / ArcSeconds);
                }
            }

            if (_flashLive)
            {
                if (_age >= FlashSeconds)
                {
                    _flashLive = false;
                    _lightData.SetIntensity(0f, LightUnit.Lumen);
                    _light.enabled = false;
                }
                else
                {
                    float x = _age / FlashSeconds;
                    float k = x < FlashRise ? x / FlashRise : (1f - x) / (1f - FlashRise);
                    _lightData.SetIntensity(FlashPeakLumens * k * k, LightUnit.Lumen);
                }
            }

            if (!_arcLive && !_flashLive && _age >= _busyUntil)
                gameObject.SetActive(false);
        }

        private void DrawArc(float t)
        {
            if (_age >= _nextJitter)
            {
                _nextJitter = _age + JitterInterval;
                Rejitter();
            }

            Vector3 end = _target != null ? _target.TransformPoint(_bodyLocal) : _fallback;
            Vector3 axis = end - _socket;
            float length = axis.magnitude;
            Vector3 direction = length > 0.0001f ? axis / length : Vector3.down;
            Vector3 side = Vector3.Cross(direction, Vector3.up);
            if (side.sqrMagnitude < 0.0001f)
                side = Vector3.Cross(direction, Vector3.right);
            side.Normalize();
            Vector3 normal = Vector3.Cross(side, direction);

            Vector3[] main = _points[0];
            Vector2[] mainOffsets = _offsets[0];
            float mainAmplitude = Mathf.Min(MainJitterMetres, length * 0.15f);
            int last = MainPoints - 1;
            for (int p = 0; p < MainPoints; p++)
            {
                float u = p / (float)last;
                float envelope = Mathf.Sin(u * Mathf.PI) * mainAmplitude;
                main[p] = _socket + axis * u + side * (mainOffsets[p].x * envelope) + normal * (mainOffsets[p].y * envelope);
            }

            main[0] = _socket;
            main[last] = end;
            _lines[0].SetPositions(main);

            float branchAmplitude = Mathf.Min(BranchJitterMetres, length * 0.1f);
            for (int b = 0; b < Strands - 1; b++)
            {
                Vector3[] points = _points[b + 1];
                Vector2[] offsets = _offsets[b + 1];
                Vector3 start = main[_branchIndex[b]];
                Vector2 lateral = _branchSide[b];
                Vector3 branchAxis = direction * (length * _branchForward[b]) + side * lateral.x + normal * lateral.y;
                int branchLast = BranchPoints - 1;
                for (int p = 0; p < BranchPoints; p++)
                {
                    float u = p / (float)branchLast;
                    float envelope = Mathf.Sin(u * Mathf.PI) * branchAmplitude;
                    points[p] = start + branchAxis * u + side * (offsets[p].x * envelope) + normal * (offsets[p].y * envelope);
                }

                _lines[b + 1].SetPositions(points);
            }

            float fade = 1f - t * t;
            float alpha = fade * _flicker;
            float widthScale = 0.35f + 0.65f * fade;
            Color tint = new Color(ArcColor.r, ArcColor.g, ArcColor.b, alpha);
            if (_hdrp)
            {
                // HDRP/Unlit ignores vertex colour: fade through the shared property block, no material clone.
                _block.SetColor(UnlitColorId, tint);
                _block.SetColor(EmissiveColorId, ArcColor * (Emission * alpha));
            }

            for (int i = 0; i < Strands; i++)
            {
                LineRenderer line = _lines[i];
                line.widthMultiplier = (i == 0 ? MainWidth : BranchWidth) * widthScale;
                line.startColor = tint;
                line.endColor = tint;
                if (_hdrp)
                    line.SetPropertyBlock(_block);
            }
        }

        /// <summary>New jitter offsets, branch anchors and a flicker level for the next 0.035 s.</summary>
        private void Rejitter()
        {
            for (int s = 0; s < Strands; s++)
            {
                Vector2[] offsets = _offsets[s];
                for (int p = 0; p < offsets.Length; p++)
                    offsets[p] = Random.insideUnitCircle;
            }

            for (int b = 0; b < Strands - 1; b++)
            {
                _branchIndex[b] = Random.Range(2, MainPoints - 3);
                _branchForward[b] = Random.Range(0.12f, 0.25f);
                _branchSide[b] = Random.insideUnitCircle.normalized * Random.Range(0.35f, 0.8f);
            }

            _flicker = Random.Range(0.7f, 1f);
        }

        /// <summary>
        /// The target's body point in its own space, taken once at Play: the combined bounds centre of its
        /// enabled solid colliders, else 1 m above its origin.
        /// </summary>
        private static Vector3 ResolveBodyLocal(Transform target)
        {
            ColliderBuffer.Clear();
            target.GetComponentsInChildren(false, ColliderBuffer);
            bool found = false;
            Bounds bounds = default;
            for (int i = 0; i < ColliderBuffer.Count; i++)
            {
                Collider collider = ColliderBuffer[i];
                if (collider == null || !collider.enabled || collider.isTrigger)
                    continue;

                if (found)
                {
                    bounds.Encapsulate(collider.bounds);
                }
                else
                {
                    bounds = collider.bounds;
                    found = true;
                }
            }

            ColliderBuffer.Clear();
            Vector3 world = found ? bounds.center : target.position + Vector3.up * FallbackBodyHeight;
            return target.InverseTransformPoint(world);
        }
    }
}
