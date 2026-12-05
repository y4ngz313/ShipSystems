using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Assets;
using Y4NGZCompany.ShipSystems.Upgrades.PaintJobs;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Turret
{
    internal static partial class ShipTurret
    {
        // The generated stand-in's colours; its paint slots show steel until a PAINT JOBS colour applies.
        private static readonly Color StandInMetalColor = new Color(0.36f, 0.37f, 0.38f, 1f);
        private static readonly Color StandInLampColor = new Color(0.05f, 0.05f, 0.05f, 1f);

        // Materials made for the spawned model; destroyed with it.
        private static readonly List<Material> SpawnedMaterials = new List<Material>();

        // PAINT JOBS on the model's M_ShipTurret_Paint* slots: one cloned material per authored material (steel until a
        // PAINT JOBS colour is bought), so the bundle's shared materials are never written.
        private static readonly ShipTurretPaintSlots<Material> PaintSlots = new ShipTurretPaintSlots<Material>(
            PaintMaterialName, ClonePaintMaterial, ApplyPaintLook, DestroyPaintMaterial);

        private static AudioClip[] _fireClips;
        private static AudioClip _rotateClip;
        private static GameObject _visualPrefab;
        private static bool _assetsLoadAttempted;
        private static bool _colliderParentMissingLogged;

        // Scratch block for the guns' status lamps.
        private static MaterialPropertyBlock _lampBlock;

        /// <summary>An unlit material in <paramref name="color"/>; null when no usable shader exists.</summary>
        private static Material CreateFlatMaterial(string name, Color color)
        {
            Shader shader = Shader.Find("HDRP/Unlit") ?? Shader.Find("Standard");
            if (shader == null)
                return null;

            var material = new Material(shader) { name = name };
            SetColor(material, color);
            return material;
        }

        /// <summary>
        /// One gun's model under <paramref name="mount"/> at local identity: the bundle prefab when it carries every
        /// contract node, else the generated stand-in. Either has every node in
        /// <see cref="ShipTurretRigContract.RequiredNodePaths"/>. Its own colliders are stripped and the Room-layer
        /// <see cref="ShipTurretRigContract.ColliderProxies"/> added (kept on <paramref name="gun"/>), so the body is solid (#1760).
        /// </summary>
        private static Transform BuildVisual(TurretGun gun, Transform mount)
        {
            GameObject model = InstantiatePrefab(mount) ?? BuildStandIn(mount);
            Transform root = model.transform;
            root.localPosition = Vector3.zero;
            root.localRotation = Quaternion.identity;
            root.localScale = Vector3.one;
            StripColliders(root);
            gun.Proxies = AddColliderProxies(root);
            return root;
        }

        // One solid, non-trigger box per recipe entry under its contract node, on the Room layer so players and items collide
        // with it (the console's PlaceableObject layer is excluded from the player's masks). The proxies live under the mount, so
        // the turret's own shot casts and target scan skip them.
        private static BoxCollider[] AddColliderProxies(Transform root)
        {
            int room = LayerMask.NameToLayer("Room");
            int layer = room >= 0 ? room : ShipTurretRigContract.RoomLayerFallback;
            var added = new List<BoxCollider>(ShipTurretRigContract.ColliderProxies.Length);
            ShipTurretRigContract.ColliderProxy[] proxies = ShipTurretRigContract.ColliderProxies;
            for (int i = 0; i < proxies.Length; i++)
            {
                ShipTurretRigContract.ColliderProxy proxy = proxies[i];
                Transform parent = proxy.ParentPath == ShipTurretRigContract.RootPath ? root : root.Find(proxy.ParentPath);
                if (parent == null)
                {
                    if (!_colliderParentMissingLogged)
                    {
                        _colliderParentMissingLogged = true;
                        ModuleLog.ShipSystems.LogWarning(
                            $"{LogPrefix}Collider proxy {proxy.Name} skipped: the model has no node {proxy.ParentPath}.");
                    }

                    continue;
                }

                var go = new GameObject(ShipTurretRigContract.ColliderProxyPrefix + proxy.Name);
                go.layer = layer;
                go.transform.SetParent(parent, worldPositionStays: false);
                BoxCollider box = go.AddComponent<BoxCollider>();
                box.isTrigger = false;
                box.center = new Vector3(proxy.CenterX, proxy.CenterY, proxy.CenterZ);
                box.size = new Vector3(proxy.SizeX, proxy.SizeY, proxy.SizeZ);
                added.Add(box);
            }

            return added.ToArray();
        }

        private static GameObject InstantiatePrefab(Transform mount)
        {
            if (_visualPrefab == null)
                return null;

            GameObject instance = UnityEngine.Object.Instantiate(_visualPrefab, mount, false);
            instance.hideFlags = HideFlags.None;
            Transform root = instance.transform;
            List<string> missing = ShipTurretRigContract.FindMissingNodes(path => root.Find(path) != null);
            if (missing.Count == 0)
                return instance;

            // The prefab will not grow the nodes: every later spawn this session goes straight to the stand-in.
            ModuleLog.ShipSystems.LogError(
                $"{LogPrefix}{ShipTurretRigContract.PrefabAddress} lacks {string.Join(", ", missing)}; using the generated stand-in turret.");
            _visualPrefab = null;
            // Hidden at once: Destroy waits for the frame end.
            instance.SetActive(false);
            UnityEngine.Object.Destroy(instance);
            return null;
        }

        // The contract hierarchy, names included, from FallbackParts (parents listed before children), with
        // Unity primitives on the mesh nodes.
        private static GameObject BuildStandIn(Transform mount)
        {
            var model = new GameObject("ShipTurret");
            Transform root = model.transform;
            root.SetParent(mount, worldPositionStays: false);

            // Indexed by FallbackMaterial; each made once per stand-in.
            var materials = new Material[4];
            ShipTurretRigContract.FallbackPart[] parts = ShipTurretRigContract.FallbackParts;
            for (int i = 0; i < parts.Length; i++)
            {
                ShipTurretRigContract.FallbackPart part = parts[i];
                int slash = part.Path.LastIndexOf('/');
                Transform parent = slash < 0 ? root : root.Find(part.Path.Substring(0, slash));
                GameObject node = part.Shape == ShipTurretRigContract.FallbackShape.Empty
                    ? new GameObject()
                    : GameObject.CreatePrimitive(ToPrimitive(part.Shape));
                node.name = slash < 0 ? part.Path : part.Path.Substring(slash + 1);

                Transform nodeTransform = node.transform;
                nodeTransform.SetParent(parent != null ? parent : root, worldPositionStays: false);
                nodeTransform.localPosition = new Vector3(part.PosX, part.PosY, part.PosZ);
                nodeTransform.localRotation = Quaternion.Euler(part.EulerX, 0f, 0f);
                nodeTransform.localScale = new Vector3(part.ScaleX, part.ScaleY, part.ScaleZ);

                Renderer renderer = node.GetComponent<Renderer>();
                if (renderer == null || part.Material == ShipTurretRigContract.FallbackMaterial.None)
                    continue;

                int slot = (int)part.Material;
                if (materials[slot] == null)
                    materials[slot] = CreateStandInMaterial(part.Material);
                if (materials[slot] != null)
                    renderer.sharedMaterial = materials[slot];
            }

            return model;
        }

        private static PrimitiveType ToPrimitive(ShipTurretRigContract.FallbackShape shape)
        {
            switch (shape)
            {
                case ShipTurretRigContract.FallbackShape.Cylinder: return PrimitiveType.Cylinder;
                case ShipTurretRigContract.FallbackShape.Sphere: return PrimitiveType.Sphere;
                default: return PrimitiveType.Cube;
            }
        }

        // Named as the asset's materials, so the paint slots and the lamp treat the stand-in like the asset.
        private static Material CreateStandInMaterial(ShipTurretRigContract.FallbackMaterial kind)
        {
            string name;
            Color color;
            switch (kind)
            {
                case ShipTurretRigContract.FallbackMaterial.Paint:
                    name = ShipTurretRigContract.PaintMaterialPrefix;
                    color = StandInMetalColor;
                    break;
                case ShipTurretRigContract.FallbackMaterial.Lamp:
                    name = ShipTurretRigContract.LampMaterialName;
                    color = StandInLampColor;
                    break;
                default:
                    name = ShipTurretRigContract.MetalMaterialName;
                    color = StandInMetalColor;
                    break;
            }

            Shader lit = Shader.Find("HDRP/Lit");
            if (lit == null)
                return Track(CreateFlatMaterial(name, color));

            var material = new Material(lit) { name = name };
            SetColor(material, color);
            return Track(material);
        }

        // Disabled first: Destroy is deferred to the frame end, and a shot this frame must not hit the turret.
        private static void StripColliders(Transform root)
        {
            Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                colliders[i].enabled = false;
                UnityEngine.Object.Destroy(colliders[i]);
            }
        }

        private static void SetColor(Material material, Color color)
        {
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_UnlitColor")) material.SetColor("_UnlitColor", color);
        }

        // Palette bytes are sRGB, which is what SetColor expects.
        private static Color ToColor(ShipPaintScheme.Rgb rgb)
        {
            return new Color32(rgb.R, rgb.G, rgb.B, 255);
        }

        /// <summary>Every renderer of the model joins the paint slots; the model follows PAINT JOBS from now on.</summary>
        private static void BindPaint(Transform model)
        {
            Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                PaintSlots.Register(renderer.sharedMaterials, materials =>
                {
                    // The lifecycle destroys the mount before OnDespawn releases the slots.
                    if (renderer != null)
                        renderer.sharedMaterials = materials;
                });
            }

            // Removed first, so a respawn after a layout rebuild never subscribes twice.
            ShipPaintScheme.AppliedLevelChanged -= OnPaintLevelChanged;
            ShipPaintScheme.AppliedLevelChanged += OnPaintLevelChanged;
            PaintSlots.Apply(ShipPaintScheme.AppliedLevel);
        }

        private static void OnPaintLevelChanged(int level)
        {
            PaintSlots.Apply(level);
        }

        /// <summary>Authored materials back on any live renderer, every paint clone destroyed, no subscription.</summary>
        private static void ReleasePaint()
        {
            ShipPaintScheme.AppliedLevelChanged -= OnPaintLevelChanged;
            PaintSlots.Release();
        }

        private static string PaintMaterialName(Material material)
        {
            return material != null ? material.name : null;
        }

        private static Material ClonePaintMaterial(Material material)
        {
            return new Material(material) { name = material.name };
        }

        private static void ApplyPaintLook(Material material, ShipTurretPaintLook look)
        {
            if (material == null)
                return;

            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", ToColor(look.BaseColor));
            if (material.HasProperty("_MetallicRemapMin"))
                material.SetFloat("_MetallicRemapMin", look.MetallicRemapMin);
            if (material.HasProperty("_SmoothnessRemapMin"))
                material.SetFloat("_SmoothnessRemapMin", look.SmoothnessRemapMin);
        }

        private static void DestroyPaintMaterial(Material material)
        {
            if (material != null)
                UnityEngine.Object.Destroy(material);
        }

        // The asset's authored emission carries the lamp's brightness; a lamp authored dark shows the state at 1.
        private static void BindLamp(TurretGun gun, Transform lampNode)
        {
            ResetLamp(gun);
            gun.StatusLamp = lampNode != null ? lampNode.GetComponentInChildren<Renderer>(true) : null;
            Material authored = gun.StatusLamp != null ? gun.StatusLamp.sharedMaterial : null;
            if (authored == null || !authored.HasProperty("_EmissiveColor"))
                return;

            Color emissive = authored.GetColor("_EmissiveColor");
            float peak = Mathf.Max(emissive.r, Mathf.Max(emissive.g, emissive.b));
            if (peak >= 0.01f)
                gun.LampIntensity = peak;
        }

        /// <summary>A gun's status lamp shows the console LEDs' state for that gun; local only, written only when the state changes.</summary>
        private static void TickLamp(TurretGun gun)
        {
            if (gun.StatusLamp == null)
                return;

            ShipTurretLampState state = ShipTurretLampRules.Resolve(IsUnlocked, IsAvailable, gun.CooldownRemaining);
            if (gun.LampWritten && state == gun.LampState)
                return;

            gun.LampState = state;
            gun.LampWritten = true;
            ShipTurretLampRules.Colour(state, out float r, out float g, out float b);
            if (_lampBlock == null)
                _lampBlock = new MaterialPropertyBlock();
            float intensity = gun.LampIntensity;
            gun.StatusLamp.GetPropertyBlock(_lampBlock);
            _lampBlock.SetColor("_EmissiveColor", new Color(r * intensity, g * intensity, b * intensity, 1f));
            gun.StatusLamp.SetPropertyBlock(_lampBlock);
        }

        private static void ResetLamp(TurretGun gun)
        {
            gun.StatusLamp = null;
            gun.LampIntensity = 1f;
            gun.LampState = ShipTurretLampState.Off;
            gun.LampWritten = false;
        }

        private static void EnsureAudioSources(TurretGun gun)
        {
            if (gun.Mount == null) return;

            if (gun.FireSource == null)
                gun.FireSource = CreateAudioSource(gun.Mount, "TurretFireAudio", spatial: true);
            if (gun.RotateSource == null)
                gun.RotateSource = CreateAudioSource(gun.Mount, "TurretRotateAudio", spatial: false);
        }

        private static AudioSource CreateAudioSource(Transform mount, string name, bool spatial)
        {
            var go = new GameObject(name);
            go.transform.SetParent(mount, worldPositionStays: false);
            go.transform.localPosition = Vector3.zero;
            AudioSource source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = false;
            source.spatialBlend = spatial ? 1f : 0f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 4f;
            source.maxDistance = 85f;
            return source;
        }

        private static void EnsureAssetsLoaded()
        {
            if (_assetsLoadAttempted) return;
            _assetsLoadAttempted = true;

            if (!SidecarBundle.TryLoad(ShipTurretRigContract.BundleFileName, out AssetBundle bundle))
            {
                ModuleLog.ShipSystems.LogWarning(
                    $"{LogPrefix}{ShipTurretRigContract.BundleFileName} unavailable; using the generated stand-in turret, without turret audio.");
                return;
            }

            try
            {
                _visualPrefab = bundle.LoadAsset<GameObject>(ShipTurretRigContract.PrefabAddress);
                if (_visualPrefab != null)
                    KeepPrefabAlive(_visualPrefab);
                else
                    ModuleLog.ShipSystems.LogWarning(
                        $"{LogPrefix}{ShipTurretRigContract.BundleFileName} has no prefab {ShipTurretRigContract.PrefabAddress}; using the generated stand-in turret.");

                string[] names = bundle.GetAllAssetNames();
                _fireClips = names
                    .Where(n => n.IndexOf("cannon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                n.IndexOf("firing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                n.IndexOf("blast", StringComparison.OrdinalIgnoreCase) >= 0)
                    .Select(n => bundle.LoadAsset<AudioClip>(n))
                    .Where(c => c != null)
                    .ToArray();
                _rotateClip = LoadFirst<AudioClip>(bundle, names, "zoom");
                if (_fireClips.Length == 0 && _rotateClip == null)
                    ModuleLog.ShipSystems.LogWarning(
                        $"{LogPrefix}{ShipTurretRigContract.BundleFileName} has no firing (cannon/firing/blast) or turn (zoom) clips; the turret is silent.");

                ModuleLog.ShipSystems.LogInfo(
                    $"{LogPrefix}Bundle loaded prefab={_visualPrefab != null} fireClips={_fireClips.Length} rotate={_rotateClip != null}.");
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Bundle asset load failed: {ex.Message}");
            }
        }

        // Keep the prefab and its baked dependencies alive across scene unloads (#716), as the turret
        // console and BatteryAssetLoader do.
        private static void KeepPrefabAlive(GameObject prefab)
        {
            prefab.hideFlags = HideFlags.HideAndDontSave;
            MeshFilter[] filters = prefab.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                if (filters[i].sharedMesh != null)
                    filters[i].sharedMesh.hideFlags = HideFlags.HideAndDontSave;
            }

            Renderer[] renderers = prefab.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Material[] materials = renderers[i].sharedMaterials;
                for (int m = 0; m < materials.Length; m++)
                {
                    if (materials[m] != null)
                        materials[m].hideFlags = HideFlags.HideAndDontSave;
                }
            }
        }

        private static T LoadFirst<T>(AssetBundle bundle, IEnumerable<string> names, params string[] tokens) where T : UnityEngine.Object
        {
            if (names == null) return null;
            foreach (string name in names)
            {
                if (string.IsNullOrEmpty(name)) continue;
                bool match = false;
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (name.IndexOf(tokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        match = true;
                        break;
                    }
                }
                if (!match) continue;
                T asset = bundle.LoadAsset<T>(name);
                if (asset != null) return asset;
            }
            return null;
        }

        private static Material Track(Material material)
        {
            if (material != null)
                SpawnedMaterials.Add(material);
            return material;
        }

        private static void DestroySpawnedMaterials()
        {
            for (int i = 0; i < SpawnedMaterials.Count; i++)
            {
                if (SpawnedMaterials[i] != null)
                    UnityEngine.Object.Destroy(SpawnedMaterials[i]);
            }
            SpawnedMaterials.Clear();
        }

        /// <summary>Teardown: generated effect assets; the sidecar bundle stays cached by <see cref="SidecarBundle"/>.</summary>
        private static void ReleaseAssets()
        {
            DestroySpawnedMaterials();
            ReleaseEffectAssets();
            _visualPrefab = null;
            _fireClips = null;
            _rotateClip = null;
            _assetsLoadAttempted = false;
        }
    }
}
