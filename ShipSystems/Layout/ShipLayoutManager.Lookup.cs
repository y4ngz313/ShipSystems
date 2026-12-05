using System;
using System.IO;
using Unity.AI.Navigation;
using UnityEngine;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal static partial class ShipLayoutManager
    {
        // ─────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────

        private static GameObject LoadPrefab(AssetBundle bundle, string name)
        {
            if (bundle == null) return null;
            try
            {
                GameObject direct = bundle.LoadAsset<GameObject>(name);
                if (direct != null) return direct;

                if (!name.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string assetName in bundle.GetAllAssetNames())
                    {
                        if (assetName.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase) ||
                            assetName.EndsWith("\\" + name, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(Path.GetFileName(assetName), name, StringComparison.OrdinalIgnoreCase))
                        {
                            direct = bundle.LoadAsset<GameObject>(assetName);
                            if (direct != null) return direct;
                        }
                    }
                }

                return null;
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] Failed to load prefab '{name}': {ex.Message}");
                return null;
            }
        }

        private static void DestroyOldIfExists(string name)
        {
            GameObject old = FindSceneObjectByName(name);
            if (old != null)
            {
                ShipLayoutBootstrap.Log?.LogInfo($"[ShipLayout] Destroying old layout object: {name}");
                old.SetActive(false);
                UnityEngine.Object.Destroy(old);
            }
        }

        private static GameObject FindSceneObjectByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;

            _refitLookups++;

            // Only a placement pass caches. A pass reads the scene without creating or
            // destroying anything, so a name resolved once stays resolved for its duration;
            // the apply path does mutate the scene, so it always resolves live.
            if (_refitPassActive && PassResolvedObjects.TryGetValue(name, out GameObject cached))
            {
                _refitPassCacheHits++;
                return cached != null ? cached : null;
            }

            GameObject resolved = GameObject.Find(name);
            if (resolved == null && GetSceneIndex().TryGetValue(name, out GameObject indexed) && indexed != null)
                resolved = indexed;

            if (_refitPassActive)
                PassResolvedObjects[name] = resolved;
            return resolved;
        }

        private static void CacheCatwalkMaterial(GameObject catwalk)
        {
            if (catwalk == null || CachedCatwalkMaterial != null) return;

            MeshRenderer renderer = catwalk.GetComponent<MeshRenderer>();
            if (renderer == null || renderer.sharedMaterials == null || renderer.sharedMaterials.Length == 0) return;

            Material material = renderer.sharedMaterials[0];
            if (material == null) return;

            CachedCatwalkMaterial = material;
            ShipLayoutBootstrap.Log?.LogInfo($"[ShipLayout] Cached vanilla catwalk material '{material.name}' for 2Story combo refits.");
        }

        private static GameObject Find(Transform ship, string path)
        {
            if (ship == null) return null;

            // Try direct descendant path first (Transform.Find supports nested paths with slashes)
            Transform t = ship.Find(path);
            if (t != null)
            {
                ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayout] Find(ship, '{path}') found under ship directly.");
                return t.gameObject;
            }

            // Try common nested prefixes that upstream mod uses
            string[] prefixes = new[]
            {
                "ShipModels2b/",
                "AnimatedShipDoor/",
                "ShipElectricLights/",
                "ShipModels2b/MonitorWall/",
                "ReverbTriggers/",
                "ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"
            };
            foreach (var prefix in prefixes)
            {
                t = ship.Find(prefix + path);
                if (t != null)
                {
                    ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayout] Find(ship, '{path}') found under {prefix}{path}.");
                    return t.gameObject;
                }
            }

            // Try global find with HangarShip prefix
            GameObject go = GameObject.Find($"Environment/HangarShip/{path}");
            if (go != null)
            {
                ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayout] Find(ship, '{path}') found via global 'Environment/HangarShip/{path}'.");
                return go;
            }

            // Last resort: global scene search
            go = GameObject.Find(path);
            if (go != null)
            {
                ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayout] Find(ship, '{path}') found via global '{path}' (last resort).");
                return go;
            }

            ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] Find(ship, '{path}') FAILED — object not found.");
            return null;
        }

        private static void Deactivate(GameObject go)
        {
            if (go != null) go.SetActive(false);
        }

        private static void SetLocalPosition(GameObject go, Vector3 localPos)
        {
            if (go != null) go.transform.localPosition = localPos;
        }

        private static void AddLocalPosition(GameObject go, Vector3 delta)
        {
            if (go != null) go.transform.localPosition += delta;
        }

        private static void SetLocalScale(GameObject go, Vector3 localScale)
        {
            if (go != null) go.transform.localScale = localScale;
        }

        private static void SetLocalAngles(GameObject go, Vector3 angles)
        {
            if (go != null) go.transform.localEulerAngles = angles;
        }

        private static void RotateInPlace(GameObject go, Vector3 axis, float angle)
        {
            if (go != null) go.transform.RotateAround(go.transform.position, axis, angle);
        }

        internal static BoxCollider FindCollider(Transform ship, string path)
        {
            GameObject go = Find(ship, path);
            if (go == null) return null;
            return go.GetComponent<BoxCollider>();
        }
    }
}
