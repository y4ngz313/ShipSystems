using System;
using System.IO;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Assets;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    internal static class FuelLootAssetLoader
    {
        // Never .lethalbundle: LethalLevelLoader would load a second copy.
        internal const string BundleFileName = "y4ngz-fuel-items.bundle";
        private static readonly GameObject[] Prefabs = new GameObject[3];
        private static bool _loaded;

        internal static string AssetStem(string size)
        {
            switch (size)
            {
                case "Small": return "light-fuel";
                case "Medium": return "dense-fuel";
                case "Large": return "natural-fuel";
                default: throw new ArgumentOutOfRangeException(nameof(size), size, "Unknown fuel size");
            }
        }

        internal static MeshRenderer TryCreate(Transform parent, string size)
        {
            string stem = AssetStem(size);
            EnsureLoaded();
            GameObject prefab = Prefabs[size == "Small" ? 0 : size == "Medium" ? 1 : 2];
            if (prefab == null) return null;
            GameObject instance = UnityEngine.Object.Instantiate(prefab, parent, false);
            instance.name = stem + "-visual";
            FuelRuntimeUtility.PrepareAuthoredVisual(instance, FuelRuntimeUtility.PropsLayer);
            MeshRenderer renderer = FuelRuntimeUtility.GetUsableMeshRenderer(instance);
            if (renderer == null) UnityEngine.Object.DestroyImmediate(instance);
            return renderer;
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!SidecarBundle.TryLoad(BundleFileName, out AssetBundle bundle))
                    throw new InvalidDataException("Fuel bundle could not be loaded");
                string[] sizes = { "Small", "Medium", "Large" };
                for (int i = 0; i < sizes.Length; i++)
                {
                    string stem = AssetStem(sizes[i]);
                    Prefabs[i] = bundle.LoadAsset<GameObject>("assets/y4ngz/shipsystems/fuel/" + stem + ".prefab");
                    if (Prefabs[i] == null)
                        ShipSystemsBootstrap.Log?.LogWarning("[LGUShipSystems.Fuel] Missing " + stem + " prefab; using generated fallback.");
                }
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log?.LogWarning("[LGUShipSystems.Fuel] Authored fuel bundle unavailable; using generated fallback: " + ex.Message);
            }
        }
    }
}
