using System;
using BepInEx.Logging;
using System.Linq;
using HarmonyLib;
using UnityEngine.SceneManagement;
using Y4NGZCompany.ShipSystems.ShipTerminal;

namespace Y4NGZCompany.Bootstrap
{
    /// <summary>
    /// The custom keyboard terminal. Always initialised, independent of <c>General</c> /
    /// <c>Enabled</c>; whether the arrow-key screen replaces the vanilla one is
    /// <see cref="CustomPresentationEnabled"/>, read live by every terminal hook, so turning it off
    /// mid-session hands the terminal straight back to vanilla. Its store and upgrade pages buy
    /// through vanilla's own <c>buy</c> submit, so it owns no purchase transport.
    /// </summary>
    internal static class TerminalBootstrap
    {
        public const string PluginName = "Y4NGZCompany Terminal";
        public const string PluginVersion = Y4NGZCompany.ShipSystems.ShipSystemsPlugin.Version;

        internal static ManualLogSource Log { get; private set; }

        private static bool _sceneUnloadHooked;
        private static bool _clickableTerminalNoticeLogged;

        /// <summary>
        /// <c>Terminal</c> / <c>Enable Custom Terminal</c>, bound by
        /// <see cref="ShipSystemsBootstrap"/>. An unbound entry reads as off, the key's default.
        /// Off while ClickableTerminal is installed, which draws the terminal itself; the
        /// saved value is never written.
        /// </summary>
        internal static bool CustomPresentationEnabled =>
            ClickableTerminalRules.EffectiveCustomTerminal(
                ShipSystemsBootstrap.EnableCustomTerminal?.Value == true, ClickableTerminalCompat.Installed);

        internal static void Initialize(ManualLogSource Logger, Harmony harmony)
        {
            Log = Logger;

            Harmony patcher = harmony ?? new Harmony(ShipSystemsBootstrap.PluginGuid);
            patcher.PatchAll(typeof(BeginUsingTerminalPatch));
            patcher.PatchAll(typeof(QuitTerminalPatch));
            patcher.PatchAll(typeof(TerminalStartPatch));
            patcher.PatchAll(typeof(TerminalLoadNewNodePatch));
            patcher.PatchAll(typeof(TerminalUpdatePatch));
            patcher.PatchAll(typeof(TerminalPressEscPatch));
            patcher.PatchAll(typeof(TerminalSubmitPatch));
            patcher.PatchAll(typeof(TerminalTextChangedPatch));
            // Ship upgrades on the vanilla terminal; always patched, like the eight above.
            patcher.PatchAll(typeof(VanillaUpgradesStartPatch));
            patcher.PatchAll(typeof(VanillaUpgradesParsePatch));
            patcher.PatchAll(typeof(VanillaUpgradesLoadPatch));
            patcher.PatchAll(typeof(VanillaUpgradesTextPatch));

            // With ClickableTerminal the custom terminal stays off (CustomPresentationEnabled)
            // and the ship upgrades join its store. Patched only while it is installed; a store that
            // changed shape is one warning and no patch.
            if (ClickableTerminalCompat.Installed)
            {
                if (!_clickableTerminalNoticeLogged)
                {
                    _clickableTerminalNoticeLogged = true;
                    Log.LogInfo(ClickableTerminalRules.OffNotice(ShipSystemsBootstrap.EnableCustomTerminal?.Value == true));
                }
                ClickableTerminalStoreBridge.Apply(patcher);
            }

            // Leaving the game destroys the terminal without QuitTerminal; the unloaded scene is
            // where a custom session or idle screen that outlived its terminal ends (no extra Harmony patch).
            if (!_sceneUnloadHooked)
            {
                SceneManager.sceneUnloaded += OnSceneUnloaded;
                _sceneUnloadHooked = true;
            }

            // Sales-table safety is registered by Core, independently of this optional UI.

            LogCompatibilitySummary();
            Log.LogInfo($"{PluginName} v{PluginVersion} loaded; custom presentation="
                        + (CustomPresentationEnabled ? "enabled" : "disabled") + ".");
        }

        private static void LogCompatibilitySummary()
        {
            string[] compatibilityAssemblies =
            {
                "darmuhsTerminalStuff",
                "TerminalUtils",
                "TerminalFormatter",
                "GeneralImprovements",
                "LethalMoonUnlocks",
            };

            string detected = string.Join(", ", compatibilityAssemblies.Where(candidate =>
                AppDomain.CurrentDomain.GetAssemblies().Any(assembly => string.Equals(
                    assembly.GetName().Name, candidate, StringComparison.OrdinalIgnoreCase))));
            Log.LogInfo("[Terminal.Compat] detected=" + (detected.Length > 0 ? detected : "none") + ".");
        }

        private static void OnSceneUnloaded(Scene scene)
        {
            try
            {
                TerminalIdlePresentation.ForgetIfTerminalGone();
                TerminalInputDriver.EndIfTerminalGone();
            }
            catch (Exception e)
            {
                Log?.LogWarning($"[Terminal] Ending the custom terminal on scene unload failed: {e.Message}");
            }

            // Leaving the game destroys the turret console too; a HUD turret-focus flag
            // its console left behind ends here. Separate, so a terminal failure cannot skip it.
            try
            {
                Y4NGZCompany.ShipSystems.Turret.TurretConsole.EndFocusSignalIfConsoleGone();
            }
            catch (Exception e)
            {
                Log?.LogWarning($"[ShipSystems.TurretConsole] Ending the HUD turret focus on scene unload failed: {e.Message}");
            }
        }

        internal static void Shutdown()
        {
            try
            {
                if (_sceneUnloadHooked)
                {
                    SceneManager.sceneUnloaded -= OnSceneUnloaded;
                    _sceneUnloadHooked = false;
                }

                // Drops the keyboard text-input handler if a session is still open.
                TerminalInputDriver.Shutdown();
            }
            catch (Exception e)
            {
                Log?.LogWarning($"Failed to shut down Y4NGZCompany terminal module: {e.Message}");
            }
        }
    }
}
