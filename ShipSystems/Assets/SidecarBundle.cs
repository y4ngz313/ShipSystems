using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Assets
{
    internal static class SidecarBundle
    {
        private static readonly Dictionary<string, AssetBundle> Bundles =
            new Dictionary<string, AssetBundle>(StringComparer.Ordinal);
        private static readonly Dictionary<AssetBundle, Dictionary<string, GameObject>> Prefabs =
            new Dictionary<AssetBundle, Dictionary<string, GameObject>>();

        internal static bool TryLoad(string bundleFileName, out AssetBundle bundle)
        {
            if (Bundles.TryGetValue(bundleFileName, out bundle))
                return bundle != null;

            // A failed sidecar stays failed for the session, including validation failures.
            Bundles.Add(bundleFileName, null);
            try
            {
                string path = FindPath(bundleFileName, out string assets);
                if (path == null)
                    throw new FileNotFoundException($"No immediate subfolder of '{assets}' contains '{bundleFileName}'.");

                bundle = AssetBundle.LoadFromFile(path);
                if (bundle == null)
                    throw new InvalidOperationException($"Could not load '{path}'.");

                Bundles[bundleFileName] = bundle;
                ShipSystemsBootstrap.Log?.LogInfo($"[ShipSystems.SidecarBundle] Loaded {bundleFileName} from Assets/{Path.GetFileName(Path.GetDirectoryName(path))}");
                return true;
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log?.LogWarning($"[ShipSystems.SidecarBundle] Failed loading {bundleFileName}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// The first immediate subfolder of <c>Assets</c> (ordinal order) that holds
        /// <paramref name="bundleFileName"/>, or null. <paramref name="assets"/> is the Assets folder searched.
        /// </summary>
        private static string FindPath(string bundleFileName, out string assets)
        {
            string directory = Path.GetDirectoryName(typeof(SidecarBundle).Assembly.Location);
            assets = Path.Combine(directory ?? Directory.GetCurrentDirectory(), "Assets");
            string[] folders = Directory.GetDirectories(assets);
            Array.Sort(folders, StringComparer.Ordinal);
            foreach (string folder in folders)
            {
                string path = Path.Combine(folder, bundleFileName);
                if (File.Exists(path))
                    return path;
            }

            return null;
        }

        /// <summary>
        /// The load receipt's view of a sidecar, with no load: held now (Loaded); tried and refused
        /// (a null entry: Failed when its file is present, Missing when not); not tried yet (Later
        /// when its file is present, Missing when it is not).
        /// </summary>
        internal static BundleState ReceiptState(string bundleFileName)
        {
            bool tried = Bundles.TryGetValue(bundleFileName, out AssetBundle bundle);
            if (tried && bundle != null)
                return BundleState.Loaded;

            bool present;
            try
            {
                present = FindPath(bundleFileName, out _) != null;
            }
            catch (Exception)
            {
                // No readable Assets folder holds no sidecar.
                present = false;
            }

            if (!present)
                return BundleState.Missing;
            return tried ? BundleState.Failed : BundleState.Later;
        }

        internal static bool TryInstantiate(AssetBundle bundle, string address, Transform parent, out GameObject instance)
        {
            instance = null;
            if (bundle == null)
                return false;

            if (!Prefabs.TryGetValue(bundle, out Dictionary<string, GameObject> prefabs))
            {
                prefabs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
                Prefabs.Add(bundle, prefabs);
            }
            if (!prefabs.TryGetValue(address, out GameObject prefab))
            {
                prefab = bundle.LoadAsset<GameObject>(address);
                prefabs.Add(address, prefab);
            }
            if (prefab == null)
                return false;

            instance = UnityEngine.Object.Instantiate(prefab, parent, false);
            return true;
        }

        internal static void Unload(string bundleFileName)
        {
            Bundles.TryGetValue(bundleFileName, out AssetBundle bundle);
            Bundles[bundleFileName] = null;
            if (bundle == null)
                return;

            Prefabs.Remove(bundle);
            bundle.Unload(true);
        }
    }
}
