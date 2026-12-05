using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Y4NGZCompany.Bootstrap;
using Y4NGZCore.Assets;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    internal static class FuelChuteAssetLoader
    {
        // NOT ".lethalbundle": LethalLevelLoader auto-loads every *.lethalbundle in the
        // plugins folder, which double-loads this bundle and hard-fails the game load.
        internal const string BundleFileName = "y4ngz-fuel-chute.bundle";
        internal const string ChutePrefabName = "FuelChute_Sliding";
        internal const string OpenCloseClipName = "FuelChute_OpenClose";
        internal const string HissLoopClipName = "FuelChute_ConstantHiss";
        internal const string FlameConsume1ClipName = "FuelChute_FlameConsume1";
        internal const string FlameConsume2ClipName = "FuelChute_FlameConsume2";

        // Plugin folders probed after the DLL's own directory, in order: both Gale layout
        // names of this package, then the Upgrades folder, where a profile that has not
        // redeployed may still hold the payload. The plugins root comes last.
        private static readonly string[] BundleFolderNames =
        {
            "Y4NGZShipSystems",
            "y4ngz-Y4NGZShipSystems",
            "y4ngz-Y4NGZUpgrades",
        };

        private static bool _loaded;
        private static AssetBundle _bundle;
        private static GameObject _chutePrefab;
        private static AudioClip _openCloseClip;
        private static AudioClip _hissLoopClip;
        private static AudioClip _flameConsumeClip1;
        private static AudioClip _flameConsumeClip2;
        private static Transform _vanillaFlameSource;

        /// <summary>
        /// The load receipt's view of the chute bundle, with no load: held now (Loaded); its file
        /// absent (Missing); its file present but the one attempt held no bundle (Failed); its file
        /// present and not tried yet (Later).
        /// </summary>
        internal static BundleState ReceiptState()
        {
            if (_loaded && _bundle != null)
                return BundleState.Loaded;

            string path = PluginAssets.FindFile(
                typeof(ShipSystemsBootstrap).Assembly, BundleFileName, BundleFolderNames, probePluginRoot: true);
            if (string.IsNullOrWhiteSpace(path))
                return BundleState.Missing;
            return _loaded ? BundleState.Failed : BundleState.Later;
        }

        internal static GameObject TryInstantiateChuteVisual(Transform parent)
        {
            EnsureLoaded();
            if (_chutePrefab == null)
                return null;

            GameObject instance = UnityEngine.Object.Instantiate(_chutePrefab, parent, false);
            instance.name = ChutePrefabName + "_Visual";
            return instance;
        }

        internal static AudioClip TryGetOpenCloseClip()
        {
            EnsureLoaded();
            return _openCloseClip;
        }

        internal static AudioClip TryGetHissLoopClip()
        {
            EnsureLoaded();
            return _hissLoopClip;
        }

        internal static AudioClip TryGetConsumeClip(int index)
        {
            EnsureLoaded();
            return (index % 2) == 0 ? _flameConsumeClip1 : _flameConsumeClip2;
        }

        internal static GameObject TryInstantiateVanillaFlame(Transform parent)
        {
            EnsureLoaded();
            if (parent == null)
                return null;

            Transform source = FindBestVanillaFlameSource();
            if (source == null)
                return null;

            var instance = new GameObject("FuelChute_VanillaThruster");
            instance.transform.SetParent(parent, false);
            try
            {
                var flame = instance.AddComponent<VanillaChuteFlame>();
                flame.Initialize(source);
                ShipSystemsBootstrap.Log?.LogInfo($"[LGUShipSystems.FuelChute] Native SpriteRenderer: source={source.name}, shader={flame.NativeShader}, controller={source.GetComponent<Animator>().runtimeAnimatorController.name}; original material drawn through stencil state.");
                return instance;
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log?.LogWarning("[LGUShipSystems.FuelChute] Vanilla thruster setup failed: " + ex.Message);
                UnityEngine.Object.Destroy(instance); return null;
            }
        }

        /// <summary>
        /// The host's staged chute spawn calls this a frame before vanilla's
        /// SpawnUnlockable, so the clone's Awake reuses the remembered source instead of
        /// walking the whole ship hierarchy inside the spawn frame.
        /// </summary>
        internal static void WarmVanillaFlameSource()
        {
            FindBestVanillaFlameSource();
        }

        private static Transform FindBestVanillaFlameSource()
        {
            // Verified in the installed game: HangarShip/ThrusterBackLeft/Flame (2)/ThrusterFlame.
            // Restrict the source to the player's ship; moon landing craft and fireplaces
            // also have flames, but are not this effect. Include inactive landed thrusters.
            Transform ship = StartOfRound.Instance?.elevatorTransform;
            if (ship == null) return null;
            // The first match is remembered while it is still under this ship, so a
            // ship walks its hierarchy until it has a thruster flame and not after.
            if (_vanillaFlameSource != null && _vanillaFlameSource.IsChildOf(ship))
                return _vanillaFlameSource;
            _vanillaFlameSource = null;
            foreach (Transform candidate in ship.GetComponentsInChildren<Transform>(true))
                if (candidate.name.StartsWith("ThrusterFlame", StringComparison.OrdinalIgnoreCase)
                    && !IsFuelChuteTransform(candidate) && candidate.GetComponent<SpriteRenderer>() != null
                    && candidate.GetComponent<Animator>() != null)
                    return _vanillaFlameSource = candidate;
            return null;
        }

        private static bool ParentChainContains(Transform transform, string fragment)
        {
            for (Transform current = transform; current != null; current = current.parent)
            {
                if ((current.name ?? string.Empty).IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static bool IsFuelChuteTransform(Transform transform)
        {
            return ParentChainContains(transform, "FuelChute") || ParentChainContains(transform, "LGUShipSystems_FuelChute");
        }

        private static void EnsureLoaded()
        {
            if (_loaded)
                return;

            _loaded = true;
            _bundle = PluginAssets.FindLoadedBundle(
                bundle => bundle.Contains(ChutePrefabName) || BundleHasMatchingAsset(bundle, ChutePrefabName));
            if (_bundle == null)
            {
                string bundlePath = PluginAssets.FindFile(
                    typeof(ShipSystemsBootstrap).Assembly, BundleFileName, BundleFolderNames, probePluginRoot: true);
                if (string.IsNullOrWhiteSpace(bundlePath))
                {
                    ShipSystemsBootstrap.Log?.LogWarning($"[LGUShipSystems.FuelChute] Optional bundle '{BundleFileName}' was not found; using generated fallback chute visuals.");
                    return;
                }

                _bundle = AssetBundle.LoadFromFile(bundlePath);
                if (_bundle == null)
                {
                    ShipSystemsBootstrap.Log?.LogWarning($"[LGUShipSystems.FuelChute] AssetBundle.LoadFromFile returned null for '{bundlePath}'; using generated fallback chute visuals.");
                    return;
                }

                ShipSystemsBootstrap.Log?.LogInfo($"[LGUShipSystems.FuelChute] Loaded fuel chute bundle from '{bundlePath}'.");
            }

            _chutePrefab = LoadAssetByName<GameObject>(_bundle, ChutePrefabName);
            _openCloseClip = LoadAssetByName<AudioClip>(_bundle, OpenCloseClipName);
            _hissLoopClip = LoadAssetByName<AudioClip>(_bundle, HissLoopClipName);
            _flameConsumeClip1 = LoadAssetByName<AudioClip>(_bundle, FlameConsume1ClipName);
            _flameConsumeClip2 = LoadAssetByName<AudioClip>(_bundle, FlameConsume2ClipName);

            if (_chutePrefab == null)
                ShipSystemsBootstrap.Log?.LogWarning($"[LGUShipSystems.FuelChute] Bundle did not contain '{ChutePrefabName}'; using generated fallback chute mesh.");
        }

        private static bool BundleHasMatchingAsset(AssetBundle bundle, string assetName)
        {
            string[] names = GetBundleAssetNames(bundle);
            for (int i = 0; i < names.Length; i++)
            {
                if (AssetNameMatches(names[i], assetName))
                    return true;
            }

            return false;
        }

        private static T LoadAssetByName<T>(AssetBundle bundle, string assetName) where T : UnityEngine.Object
        {
            if (bundle == null || string.IsNullOrWhiteSpace(assetName))
                return null;

            try
            {
                T direct = bundle.LoadAsset<T>(assetName);
                if (direct != null)
                    return direct;
            }
            catch
            {
                // Fall through to path/name scan.
            }

            string[] names = GetBundleAssetNames(bundle);
            for (int i = 0; i < names.Length; i++)
            {
                string candidate = names[i];
                if (!AssetNameMatches(candidate, assetName))
                    continue;

                try
                {
                    T asset = bundle.LoadAsset<T>(candidate);
                    if (asset != null)
                        return asset;
                }
                catch
                {
                    // Keep scanning.
                }
            }

            return null;
        }

        private static string[] GetBundleAssetNames(AssetBundle bundle)
        {
            try { return bundle != null ? bundle.GetAllAssetNames() : Array.Empty<string>(); }
            catch { return Array.Empty<string>(); }
        }

        private static bool AssetNameMatches(string bundleAssetName, string requestedName)
        {
            if (string.IsNullOrWhiteSpace(bundleAssetName) || string.IsNullOrWhiteSpace(requestedName))
                return false;

            string bundleLeaf = Path.GetFileNameWithoutExtension(bundleAssetName).Replace('\\', '/');
            string requestLeaf = Path.GetFileNameWithoutExtension(requestedName).Replace('\\', '/');
            return string.Equals(bundleLeaf, requestLeaf, StringComparison.OrdinalIgnoreCase)
                   || bundleAssetName.EndsWith("/" + requestedName, StringComparison.OrdinalIgnoreCase)
                   || bundleAssetName.EndsWith("/" + requestLeaf, StringComparison.OrdinalIgnoreCase);
        }
    }
}
