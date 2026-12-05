// ShipLayoutModIntegration.cs
//
// Soft-dependency bridge to the real Wider Ship Mod and 2 Story Ship mods.
// This mod used to ship its own copies of their asset bundles and apply the
// layouts itself unconditionally; now it borrows the loaded bundle from the
// real mod when installed and gates the Wider Ship / 2-Story Ship upgrades
// behind that mod's presence instead. CustomPosters is also told which layout
// is actually active, because its own installed-mod snapshot cannot see that
// Y4NGZCompany removed the third-party auto-apply patches.
//
// No hard reference to either mod. Reflection only. No-op when neither is
// installed.

using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal static partial class ShipLayoutModIntegration
    {
        private const string WiderShipPluginTypeName = "WiderShipMod.WiderShipPlugin";
        private const string WiderShipBundleFieldName = "mainAssetBundle";
        private const string WiderShipBundleFileName = "newship";
        private const string WiderShipConfigTypeName = "WiderShipMod.WiderShipConfig";
        private const string WiderShipExtendedSideFieldName = "extendedSide";

        private const string TwoStoryShipPluginTypeName = "MelMel2SS.Plugin";
        private const string TwoStoryShipBundleFieldName = "bundle";
        private const string TwoStoryShipBundleFileName = "melanieship2story";

        private const string CustomPostersPluginTypeName = "CustomPosters.Plugin";
        private const string CustomPostersServiceTypeName = "CustomPosters.PosterService";
        private const string CustomPostersLayoutProviderTypeName = "CustomPosters.Data.PosterLayoutProvider";

        private static bool _customPostersLayoutBridgeInstalled;
        private static bool _customPostersSyncFailureLogged;
        private static ShipLayoutType? _lastCustomPostersLayoutLogged;
        private static WiderShipSide? _lastCustomPostersSideLogged;
        private static bool _widerSideReadFailureLogged;
        private static PropertyInfo _customPostersServiceProperty;
        private static FieldInfo _customPostersWiderInstalledField;
        private static FieldInfo _customPostersTwoStoryInstalledField;
        private static FieldInfo _customPostersWiderSideField;

        // Same per-GUID answer that gates offers, purchases and the terminal listing.
        internal static bool WiderShipInstalled => RefitModPresence.IsPluginLoaded(WiderShipModGuid);

        internal static bool TwoStoryShipInstalled => RefitModPresence.IsPluginLoaded(TwoStoryShipModGuid);

        /// <summary>
        /// Strips the real mods' own auto-apply Harmony patches once this plugin can gate their
        /// layouts itself. Race-free: both GUIDs are declared soft dependencies on
        /// <see cref="Y4NGZCompany.ShipSystems.ShipSystemsPlugin"/>, which guarantees they have
        /// already chainloaded and run PatchAll by the time this runs, and neither mod's rebuild
        /// patches fire before scene load - so nothing has applied yet for this call to interrupt.
        ///
        /// <para>#613 task 2.1: those two attributes were on Contracted's plugin until the split
        /// and are now on this feature's own, which is the only place they can be - Contracted no
        /// longer references this assembly and cannot name the GUID constants above. The
        /// guarantee is unchanged; the plugin declaring it is not.</para>
        /// </summary>
        internal static void NeutralizeInstalledShipModPatches()
        {
            if (WiderShipInstalled)
                UnpatchMod(WiderShipModGuid, "Wider Ship Mod");

            if (TwoStoryShipInstalled)
                UnpatchMod(TwoStoryShipModGuid, "2 Story Ship");
        }

        /// <summary>
        /// CustomPosters 4.x chooses its layout from a startup snapshot of which ship mods are
        /// installed. Y4NGZCompany deliberately leaves those mods installed for their bundles but
        /// removes their auto-apply patches, so presence no longer describes the visible ship.
        /// Patch the provider immediately before each layout choice and replace only those cached
        /// compatibility flags with the layout that Company successfully applied.
        /// </summary>
        internal static void InstallCustomPostersLayoutBridge(Harmony harmony)
        {
            if (_customPostersLayoutBridgeInstalled || harmony == null) return;
            if (!Chainloader.PluginInfos.ContainsKey(CustomPostersModGuid)) return;

            try
            {
                Type pluginType = AccessTools.TypeByName(CustomPostersPluginTypeName);
                Type serviceType = AccessTools.TypeByName(CustomPostersServiceTypeName);
                Type layoutProviderType = AccessTools.TypeByName(CustomPostersLayoutProviderTypeName);
                MethodInfo layoutResolver = AccessTools.Method(layoutProviderType, "GetLayout");

                _customPostersServiceProperty = AccessTools.Property(pluginType, "Service");
                _customPostersWiderInstalledField = AccessTools.Field(serviceType, "<IsWiderShipModInstalled>k__BackingField");
                _customPostersTwoStoryInstalledField = AccessTools.Field(serviceType, "<Is2StoryShipModInstalled>k__BackingField");
                _customPostersWiderSideField = AccessTools.Field(serviceType, "<WiderShipExtendedSide>k__BackingField");

                if (layoutResolver == null
                    || _customPostersServiceProperty == null
                    || _customPostersWiderInstalledField == null
                    || _customPostersTwoStoryInstalledField == null
                    || _customPostersWiderSideField == null)
                {
                    ShipLayoutBootstrap.Log?.LogWarning(
                        "[ShipLayoutModIntegration] CustomPosters is installed, but its 4.x layout contract could not be resolved; compatibility bridge is inactive.");
                    return;
                }

                HarmonyMethod prefix = new HarmonyMethod(
                    typeof(ShipLayoutModIntegration),
                    nameof(SyncCustomPostersLayoutFlags));
                harmony.Patch(layoutResolver, prefix: prefix);
                _customPostersLayoutBridgeInstalled = true;
                ShipLayoutBootstrap.Log?.LogInfo(
                    "[ShipLayoutModIntegration] CustomPosters layout choices now follow Y4NGZCompany's active ship layout.");
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log?.LogWarning(
                    $"[ShipLayoutModIntegration] Failed to install CustomPosters layout bridge: {ex.Message}");
            }
        }

        private static void SyncCustomPostersLayoutFlags()
        {
            try
            {
                object service = _customPostersServiceProperty?.GetValue(null);
                if (service == null) return;

                ShipLayoutType layout = ShipLayoutManager.CurrentLayout;
                WiderShipSide side = ShipLayoutManager.CurrentWiderSide;
                bool widerActive = layout == ShipLayoutType.Wider || layout == ShipLayoutType.WiderAndTwoStory;
                bool twoStoryActive = layout == ShipLayoutType.TwoStory || layout == ShipLayoutType.WiderAndTwoStory;

                _customPostersWiderInstalledField.SetValue(service, widerActive);
                _customPostersTwoStoryInstalledField.SetValue(service, twoStoryActive);
                // #1904 B5: the side this machine's hull was built with, not CustomPosters' own snapshot.
                if (widerActive)
                    _customPostersWiderSideField.SetValue(service, WiderShipSideRules.CustomPostersName(side));

                if (_lastCustomPostersLayoutLogged != layout || _lastCustomPostersSideLogged != side)
                {
                    _lastCustomPostersLayoutLogged = layout;
                    _lastCustomPostersSideLogged = side;
                    ShipLayoutBootstrap.Log?.LogInfo(
                        $"[ShipLayoutModIntegration] CustomPosters active layout={layout}, wider={widerActive}, twoStory={twoStoryActive}, side={side}.");
                }
            }
            catch (Exception ex)
            {
                if (_customPostersSyncFailureLogged) return;
                _customPostersSyncFailureLogged = true;
                ShipLayoutBootstrap.Log?.LogWarning(
                    $"[ShipLayoutModIntegration] Failed to synchronize CustomPosters layout flags: {ex.Message}");
            }
        }

        private static void UnpatchMod(string modHarmonyId, string label)
        {
            // #612 task 1.4 (D1): all three Y4NGZ Harmony owners, not just Contracted's. This
            // compared against Y4NGZCompany.Plugin.Guid, which was every Y4NGZ id there was when
            // it was written. It is not any more, and after the split this method runs inside
            // Ship Systems — so guarding Contracted's id alone would let a caller passing Ship
            // Systems' or Monitor Takeover's id straight through to Harmony.UnpatchID and strip
            // our own patches, silently. Equivalent in the monolith, where all three ids are
            // ours; strictly safer after.
            if (string.IsNullOrEmpty(modHarmonyId)
                || Y4NGZCore.Lifecycle.ModuleHarmonyIds.IsY4NGZOwned(modHarmonyId))
            {
                return;
            }

            try
            {
                Harmony.UnpatchID(modHarmonyId);
                ShipLayoutBootstrap.Log?.LogInfo(
                    $"[ShipLayoutModIntegration] Removed {label}'s auto-apply Harmony patches; " +
                    "Y4NGZCompany gates this layout behind its own ship upgrades instead.");
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayoutModIntegration] Failed to unpatch {label}: {ex.Message}");
            }
        }

        internal static AssetBundle GetWiderBundle() =>
            GetBundle(WiderShipModGuid, WiderShipPluginTypeName, WiderShipBundleFieldName, WiderShipBundleFileName, "Wider Ship Mod");

        internal static AssetBundle GetTwoStoryBundle() =>
            GetBundle(TwoStoryShipModGuid, TwoStoryShipPluginTypeName, TwoStoryShipBundleFieldName, TwoStoryShipBundleFileName, "2 Story Ship");

        /// <summary>
        /// Host (#1904): the Extended Side set in Wider Ship's own config (<c>WiderShipConfig.extendedSide</c>,
        /// section General, key Extended Side), read live from the entry at each call. Wider Ship stays a
        /// soft dependency: a missing mod, type, field or entry, or an unknown value, reads as Both.
        /// </summary>
        internal static WiderShipSide ReadConfiguredWiderSide()
        {
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(WiderShipModGuid, out PluginInfo info) || info?.Instance == null)
                    return WiderShipSide.Both;

                Type configType = info.Instance.GetType().Assembly.GetType(WiderShipConfigTypeName, false);
                FieldInfo field = configType?.GetField(WiderShipExtendedSideFieldName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                object boxed = (field?.GetValue(null) as ConfigEntryBase)?.BoxedValue;
                if (boxed == null)
                {
                    LogWiderSideReadFailure($"{WiderShipConfigTypeName}.{WiderShipExtendedSideFieldName} was not found");
                    return WiderShipSide.Both;
                }

                return WiderShipSideRules.FromRaw(Convert.ToInt32(boxed));
            }
            catch (Exception ex)
            {
                LogWiderSideReadFailure(ex.Message);
                return WiderShipSide.Both;
            }
        }

        private static void LogWiderSideReadFailure(string reason)
        {
            if (_widerSideReadFailureLogged) return;
            _widerSideReadFailureLogged = true;
            ShipLayoutBootstrap.Log?.LogWarning(
                $"[ShipLayoutModIntegration] Wider Ship's Extended Side could not be read ({reason}); the wider hull extends both sides.");
        }

        private static AssetBundle GetBundle(string modGuid, string pluginTypeName, string fieldName, string bundleFileName, string label)
        {
            AssetBundle bundle = TryReadPluginBundleField(modGuid, pluginTypeName, fieldName);
            if (bundle != null)
                return bundle;

            bundle = FindLoadedBundleByName(bundleFileName);
            if (bundle == null)
                ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayoutModIntegration] {label} is installed but its asset bundle could not be obtained.");

            return bundle;
        }

        private static AssetBundle TryReadPluginBundleField(string modGuid, string pluginTypeName, string fieldName)
        {
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(modGuid, out PluginInfo info) || info?.Instance == null)
                    return null;

                Assembly asm = info.Instance.GetType().Assembly;
                Type pluginType = asm.GetType(pluginTypeName, false);
                FieldInfo field = pluginType?.GetField(fieldName, BindingFlags.Public | BindingFlags.Static);
                return field?.GetValue(null) as AssetBundle;
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayoutModIntegration] Reflection read of {pluginTypeName}.{fieldName} failed: {ex.Message}");
                return null;
            }
        }

        // Never call AssetBundle.LoadFromFile for a bundle the other mod already loaded - Unity
        // throws on a duplicate load of the same file. This scan is the only fallback path.
        private static AssetBundle FindLoadedBundleByName(string bundleFileName)
        {
            AssetBundle[] loaded = AssetBundle.GetAllLoadedAssetBundles().ToArray();
            for (int i = 0; i < loaded.Length; i++)
            {
                AssetBundle candidate = loaded[i];
                if (candidate == null) continue;
                if (string.Equals(candidate.name, bundleFileName, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
            return null;
        }
    }
}
