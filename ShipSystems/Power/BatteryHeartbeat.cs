using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using Y4NGZCompany.Bootstrap;
namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// #1479: the working battery's running motion, driven per material slot of the r3 model. Every 2.4 s beat
    /// the amber status lamp blinks, the green charge bars swell and shimmer, and a glow travels along the
    /// three conduit flow-seam rings toward the hull. Each part (#883 D10/D11, S8 follow-up) carries its own heartbeat on
    /// the same clock: the Bay drives the lamp, its amber light and the flow rings; CellA and CellB each drive their
    /// charge bars and one green spill light. Broken, every slot goes dark and the lights go off.
    /// </summary>
    internal sealed class BatteryHeartbeat : MonoBehaviour
    {
        private const float Period = 2.4f;
        private const string LampSlot = "ShipBattery_Lamp";
        private const string ChargeSlot = "ShipBattery_Charge";
        private const string FlowSlot = "ShipBattery_Flow";
        private static readonly int EmissiveColorId = Shader.PropertyToID("_EmissiveColor");
        // Zero-exposure-weight emission, the same nominal levels ShipBatteryBuild bakes into the slot materials.
        private static readonly Color LampColor = new Color(.80f, .30f, .04f);
        private static readonly Color ChargeColor = new Color(.16f, .62f, .07f);
        private static readonly Color FlowColor = new Color(.05f, .22f, .025f);
        private static int _loggedParts;

        private Renderer _renderer;
        private int _lamp = -1;
        private int _charge = -1;
        private readonly int[] _flow = { -1, -1, -1 };
        private bool _working = true;
        private MaterialPropertyBlock _block;
        // [0] the green charge-bar light (a cell), [1] the amber lamp light (the Bay).
        private readonly Light[] _lights = new Light[2];
        private readonly HDAdditionalLightData[] _lightData = new HDAdditionalLightData[2];

        private void Awake() { EnsureInitialized(); }

        private void EnsureInitialized()
        {
            if (_block != null) return;
            _block = new MaterialPropertyBlock();
            _renderer = GetComponent<Renderer>();
            var filter = GetComponent<MeshFilter>();
            if (_renderer == null || filter == null || filter.sharedMesh == null) return;
            var materials = _renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                string name = materials[i] != null ? materials[i].name : null;
                if (name == null) continue;
                if (name.StartsWith(LampSlot, System.StringComparison.Ordinal)) _lamp = i;
                else if (name.StartsWith(ChargeSlot, System.StringComparison.Ordinal)) _charge = i;
                else if (name.StartsWith(FlowSlot, System.StringComparison.Ordinal) && name.Length > FlowSlot.Length)
                {
                    int ring = name[FlowSlot.Length] - '0';
                    if (ring >= 0 && ring < _flow.Length) _flow[ring] = i;
                }
            }
            Mesh mesh = filter.sharedMesh;
            Vector3[] vertices = mesh.vertices;
            // One green spill light inside each cell's charge bars (two cells, so the station keeps three lights).
            if (_charge >= 0)
                EnsureLight(0, SlotBounds(mesh, vertices, _charge).center, new Color(.3f, .85f, .12f), .6f);
            // The amber light stands just in front of the lamp (the model's front is local -X).
            if (_lamp >= 0)
                EnsureLight(1, SlotBounds(mesh, vertices, _lamp).center + Vector3.left * .05f, new Color(1f, .55f, .15f), .5f);
        }

        private static Bounds SlotBounds(Mesh mesh, Vector3[] vertices, int slot)
        {
            int[] indices = mesh.GetIndices(slot);
            if (indices.Length == 0) return new Bounds();
            var bounds = new Bounds(vertices[indices[0]], Vector3.zero);
            foreach (int index in indices) bounds.Encapsulate(vertices[index]);
            return bounds;
        }

        private void EnsureLight(int i, Vector3 localPosition, Color color, float range)
        {
            string name = "BatteryHeartbeatLight" + i;
            Transform existing = transform.Find(name);
            GameObject go = existing != null ? existing.gameObject : new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPosition;
            _lights[i] = go.GetComponent<Light>();
            if (_lights[i] == null) _lights[i] = go.AddComponent<Light>();
            _lights[i].type = LightType.Point;
            _lights[i].color = color;
            _lights[i].range = range;
            _lights[i].shadows = LightShadows.None;
            _lightData[i] = go.GetComponent<HDAdditionalLightData>();
            if (_lightData[i] == null) _lightData[i] = go.AddComponent<HDAdditionalLightData>();
        }

        private void Update()
        {
            ApplyAt(Time.time);
            // One line per kind of part once it animates: 1 = charge bars (a cell), 2 = lamp or flow rings (Bay).
            if (_loggedParts == 3 || !_working) return;
            int rings = 0;
            foreach (int slot in _flow) if (slot >= 0) rings++;
            int kind = (_charge >= 0 ? 1 : 0) | (_lamp >= 0 || rings > 0 ? 2 : 0);
            if (kind == 0 || (_loggedParts & kind) == kind) return;
            _loggedParts |= kind;
            int lights = 0;
            foreach (var light in _lights) if (light != null) lights++;
            string part = transform.parent != null ? transform.parent.name : name;
            ShipSystemsBootstrap.Log?.LogInfo($"[LGUShipSystems.BatteryAsset] Heartbeat animating on {part}: lamp={_lamp >= 0}, charge bars={_charge >= 0}, {rings} flow rings, {Period:0.0}s beat, lights={lights}.");
        }

        internal void SetWorking(bool working) { EnsureInitialized(); _working = working; ApplyAt(Time.time); enabled = working; }
        private void OnDisable() { foreach (var light in _lights) if (light != null) light.enabled = false; }

        private static float Pulse(float phase, float center, float width) => Mathf.Exp(-Mathf.Pow((phase - center) / width, 2f));

        internal void ApplyAt(float seconds)
        {
            EnsureInitialized();
            if (_renderer == null) return;
            float phase = Mathf.Repeat(seconds, Period);
            float beat = Pulse(phase, .18f, .10f) + .45f * Pulse(phase, .43f, .12f);
            // Lamp: on for the first second of each beat with short fades, a faint ember otherwise.
            float lamp = Mathf.Clamp01(phase / .06f) * Mathf.Clamp01((1f - phase) / .12f);
            SetSlot(_lamp, LampColor * (.1f + .9f * lamp));
            SetSlot(_charge, ChargeColor * (.85f + .35f * beat + .05f * Mathf.Sin(seconds * 23f)));
            // A glow leaves the unit after the beat and reaches the hull junction by about 0.75 s.
            for (int ring = 0; ring < _flow.Length; ring++)
                SetSlot(_flow[ring], FlowColor * (.6f + 2.6f * Pulse(phase, .30f + .22f * ring, .12f)));
            for (int i = 0; i < _lights.Length; i++)
            {
                if (_lights[i] == null) continue;
                _lights[i].enabled = _working;
                float lumen = i == 0 ? .35f + .15f * beat : .45f * lamp;
                _lightData[i].SetIntensity(_working ? lumen : 0f, LightUnit.Lumen);
            }
        }

        private void SetSlot(int slot, Color working)
        {
            if (slot < 0) return;
            _renderer.GetPropertyBlock(_block, slot);
            _block.SetColor(EmissiveColorId, _working ? working : Color.black);
            _renderer.SetPropertyBlock(_block, slot);
        }
    }
}
