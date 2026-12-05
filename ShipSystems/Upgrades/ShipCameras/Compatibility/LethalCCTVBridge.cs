using System;
using System.Reflection;
using BepInEx.Bootstrap;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.ShipCameras.Compatibility
{
    internal static class LethalCCTVBridge
    {
        private static bool _resolved;
        private static Func<Component, string, bool> _register;
        private static Func<Component, bool> _unregister;
        private static bool _registerWarning;
        private static bool _unregisterWarning;

        internal static bool Register(Component cameraRoot, string label)
        {
            if (cameraRoot == null)
                return false;
            Resolve();
            if (_register == null)
                return false;

            try
            {
                return _register(cameraRoot, label);
            }
            catch (Exception exception)
            {
                if (!_registerWarning)
                {
                    _registerWarning = true;
                    ModuleLog.ShipSystems.LogWarning($"[ShipSystems.ShipCameras] LethalCCTV Register failed: {exception.Message}");
                }
                return false;
            }
        }

        internal static bool Unregister(Component cameraRoot)
        {
            if (cameraRoot == null)
                return false;
            Resolve();
            if (_unregister == null)
                return false;

            try
            {
                return _unregister(cameraRoot);
            }
            catch (Exception exception)
            {
                if (!_unregisterWarning)
                {
                    _unregisterWarning = true;
                    ModuleLog.ShipSystems.LogWarning($"[ShipSystems.ShipCameras] LethalCCTV Unregister failed: {exception.Message}");
                }
                return false;
            }
        }

        private static void Resolve()
        {
            if (_resolved)
                return;
            _resolved = true;

            if (!ShipUpgradeCatalog.TryGet(ShipUpgradeId.ShipCameras, out ShipUpgradeDefinition definition)
                || !RefitModPresence.IsPluginLoaded(definition.RequiredModGuid))
                return;

            try
            {
                Type api = Type.GetType("LethalCCTV.Api.ShipCameraFeeds, LethalCCTV", false);
                MethodInfo register = api?.GetMethod("Register", BindingFlags.Public | BindingFlags.Static,
                    null, new[] { typeof(Component), typeof(string) }, null);
                MethodInfo unregister = api?.GetMethod("Unregister", BindingFlags.Public | BindingFlags.Static,
                    null, new[] { typeof(Component) }, null);
                if (register == null || unregister == null || register.ReturnType != typeof(bool)
                    || unregister.ReturnType != typeof(bool) || register.ContainsGenericParameters || unregister.ContainsGenericParameters)
                {
                    WarnUnavailable(definition.RequiredModGuid, "the required ShipCameraFeeds API is missing");
                    return;
                }

                // Resolve once, then invoke typed delegates without per-call argument arrays.
                var registerCall = (Func<Component, string, bool>)Delegate.CreateDelegate(typeof(Func<Component, string, bool>), register);
                var unregisterCall = (Func<Component, bool>)Delegate.CreateDelegate(typeof(Func<Component, bool>), unregister);
                _register = registerCall;
                _unregister = unregisterCall;
            }
            catch (Exception exception)
            {
                WarnUnavailable(definition.RequiredModGuid, exception.Message);
            }
        }

        private static void WarnUnavailable(string pluginGuid, string reason)
        {
            string version = "unknown";
            try
            {
                if (Chainloader.PluginInfos.TryGetValue(pluginGuid, out BepInEx.PluginInfo plugin)
                    && plugin.Metadata != null && plugin.Metadata.Version != null)
                    version = plugin.Metadata.Version.ToString();
            }
            catch
            {
                // The optional plugin registry may not be available during teardown.
            }
            ModuleLog.ShipSystems.LogWarning($"[ShipSystems.ShipCameras] LethalCCTV {version}: {reason}; hull camera feeds are unavailable.");
        }
    }
}
