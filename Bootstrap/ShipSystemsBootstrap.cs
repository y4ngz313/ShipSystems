using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Power;

namespace Y4NGZCompany.Bootstrap
{
    internal static partial class ShipSystemsBootstrap
    {
        // Ship Systems' own Harmony owner id, not the shared com.y4ngz.company; Initialize
        // falls back to it when Plugin.Awake passes no Harmony instance.
        internal const string PluginGuid = Y4NGZCore.Lifecycle.ModuleHarmonyIds.ShipSystems;
        internal const string PluginName = "ShipSystems";
        internal const string PluginVersion = Y4NGZCompany.ShipSystems.ShipSystemsPlugin.Version;

        internal static ManualLogSource Log { get; private set; }

        /// <summary>
        /// The module's own config file, kept so the launch-time moon detection can bind
        /// generated per-moon and per-constellation price entries once the game's level list is
        /// final. Nothing else may bind through it after <see cref="BindConfig"/> returns.
        /// </summary>
        internal static ConfigFile ConfigFile { get; private set; }

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> VerboseLogging;
        internal static ConfigEntry<bool> FuelSystemEnabled;
        internal static ConfigEntry<float> FuelTankSize;
        internal static ConfigEntry<string> MoonFuelCostByTier;
        internal static ConfigEntry<float> DefaultConstellationEntryFuelCost;
        internal static ConfigEntry<string> EmergencyMoonNameContains;
        internal static ConfigEntry<float> EmergencyMoonFuelCost;
        internal static ConfigEntry<string> FuelBlacklistedMoons;
        internal static ConfigEntry<bool> FuelOnlyTravel;
        internal static ConfigEntry<bool> ShowFuelInMoonCatalogue;
        internal static ConfigEntry<bool> EnableFuelLootSpawnInjection;
        internal static ConfigEntry<bool> FuelMonitorEnabled;
        internal static ConfigEntry<string> FuelMonitorGeneralImprovementsSlot;
        internal static ConfigEntry<int> BatteryHitsToBreak;
        internal static ConfigEntry<float> BatteryHitIntervalSeconds;
        internal static ConfigEntry<float> BatterySabotageRadius;
        internal static ConfigEntry<float> BatteryRestoreHoldSeconds;
        internal static ConfigEntry<float> TechnicianRepairHoldSeconds;
        internal static ConfigEntry<float> BatteryMaxPlacementDistance;
        internal static ConfigEntry<float> BatteryDoorClosedTargetChanceMultiplier;
        internal static ConfigEntry<float> BatteryDoorClosedRetargetChancePercent;
        internal static ConfigEntry<float> BatterySabotageTargetChancePercent;
        internal static ConfigEntry<float> BatterySabotageInterruptRange;
        internal static ConfigEntry<float> BatterySabotageReleaseDistance;
        internal static ConfigEntry<float> BatteryNoiseHearingRange;
        internal static ConfigEntry<float> BatteryNoiseTriggerCooldown;
        // The host's list of ship upgrades every save starts with (Ship Upgrades section).
        internal static ConfigEntry<string> StartingUpgrades;
        private static Harmony _harmony;

        internal static void Initialize(ConfigFile Config, ManualLogSource Logger, Harmony harmony)
        {
            Log = Logger;

            // Registration and item indices must agree even when peers' config values differ.
            // The controller keeps networking alive while the host disables gameplay.
            Y4NGZCore.Lifecycle.ModuleTickRegistry.RegisterTick(
                Y4NGZCore.Lifecycle.ModuleHarmonyIds.ShipSystems,
                Y4NGZCore.Lifecycle.ModuleTickOrder.ShipSystems,
                "ShipSystemsBootstrap",
                Tick);

            // Before the first Bind: each Bind saves the whole file, unbound entries included.
            ShipSystemsConfigPrune.PruneSafely(Config);
            BindConfig(Config);

            _harmony = harmony ?? new Harmony(PluginGuid);
            EnsureFuelRuntimePrefabsRegistered();

            _harmony.PatchAll(typeof(Y4NGZCompany.ShipSystems.Layout.Patches));
            Y4NGZCompany.ShipSystems.Layout.Patches.SubscribeRoundEvents();
            MoonFuelOptionalTerminalCompatibility.Initialize(_harmony);
            MoonsPlusFuelLabelPatch.Apply(_harmony);
            // A no-op without LethalConstellations (soft dependency: it chainloads first).
            ConstellationsModBridge.InstallPagePatch(_harmony);
            _harmony.PatchAll(typeof(BatterySabotagePatches));
            _harmony.PatchAll(typeof(BatterySabotageRoutePatches));
            _harmony.PatchAll(typeof(BatteryNoisePatches));
            _harmony.PatchAll(typeof(BatteryDamagePatches));
            _harmony.PatchAll(typeof(Y4NGZCompany.ShipSystems.Fuel.FuelChuteGrabPatch));
            _harmony.PatchAll(typeof(Y4NGZCompany.ShipSystems.Fuel.FuelScanDisplayPatch));
            _harmony.PatchAll(typeof(BatteryFurnitureBuildModePatch));
            _harmony.PatchAll(typeof(Y4NGZCompany.ShipSystems.Turret.TurretConsoleInputPatches));
            _harmony.PatchAll(typeof(Y4NGZCompany.ShipSystems.Turret.TurretConsoleBuildModePatch));
            _harmony.PatchAll(typeof(Y4NGZCompany.ShipSystems.Turret.TurretConsoleSpawnPatch));
            _harmony.PatchAll(typeof(Y4NGZCompany.ShipSystems.Fuel.FuelChuteFurniturePatches));
            Y4NGZCompany.ShipSystems.Fuel.FuelChuteFurniturePatches.SubscribeRoundEvents();
            _harmony.PatchAll(typeof(Y4NGZCompany.ShipSystems.Turret.ShipTurretBlastPatches));

            ShipSystemsController.EnsureInstance();

            // The fuel flag for the Core presentation coordinator. The scope holder
            // lives in Core; this probe is the one feature answer the fuel owner supplies.
            Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.FuelSystemEnabledProbe =
                ShipSystemsController.IsFuelSystemEnabled;

            // Everything another feature asks of Ship Systems — power status,
            // battery-sabotage direction, the monitor-wall handoff, the ship-fuel reward — is
            // published through Y4NGZCore, so no caller resolves a type by name.
            // Providers remain registered; their runtime answers use the host policy.
            Y4NGZCompany.ShipSystems.Layout.ShipSystemsModuleProviders.EnsureRegistered();

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded.");
        }

        internal static void Shutdown()
        {
            Y4NGZCompany.ShipSystems.Turret.TurretFocusStockHudFallback.Shutdown();
            ShipSystemsController.Instance?.Shutdown();
        }

        internal static void Tick()
        {
            ShipSystemsController.EnsureInstance();
            ShipSystemsController.Instance?.Tick();

            // Turret-focus HUD dim for profiles without Y4NGZUI; idle cost is one bool read.
            Y4NGZCompany.ShipSystems.Turret.TurretFocusStockHudFallback.Tick();
        }

        internal static void EnsureFuelRuntimePrefabsRegistered()
        {
            SpareBatteryItemRegistry.EnsureRegistered();
            FuelLootRegistry.EnsureRegistered();
            FuelChuteFurnitureRegistry.EnsureRegistered();
            BatteryFurnitureRegistry.EnsureRegistered();
            Y4NGZCompany.ShipSystems.Turret.TurretConsoleFurnitureRegistry.EnsureRegistered();
        }

    }
}
