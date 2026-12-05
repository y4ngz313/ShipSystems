using BepInEx.Logging;
using HarmonyLib;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Upgrades.DoorCapacitor;

namespace Y4NGZCompany.Bootstrap
{
    /// <summary>
    /// The ship layout refits (Wider Ship and Two-Story Ship), bought from the custom terminal.
    /// Always initialised: <c>General</c> / <c>Enabled</c> switches fuel and the battery only,
    /// and the refit prices are <see cref="ShipSystemsBootstrap"/>'s <c>Ship Upgrades</c> keys.
    /// </summary>
    internal static class ShipLayoutBootstrap
    {
        internal const string PluginName = "Ship Layout";

        /// <summary>
        /// The layout/refit controller's tick slot, between the Core <c>ModuleTickOrder</c> slots
        /// of ship systems (300) and the gameplay-UI publish (400).
        /// </summary>
        internal const int TickOrder = 350;

        /// <summary>
        /// The layout/refit controller's teardown slot, between the Core <c>ModuleTeardownOrder</c>
        /// slots of ship systems (100) and the terminal (200).
        /// </summary>
        internal const int TeardownOrder = 120;

        internal static ManualLogSource Log { get; private set; }

        /// <summary>
        /// Every handler and provider the layout module registers, released by
        /// <see cref="Shutdown"/>.
        /// </summary>
        internal static RefitRegistrations Registrations { get; } = new RefitRegistrations();

        internal static void Initialize(ManualLogSource Logger, Harmony harmony)
        {
            Log = Logger;

            // Registered first, mirroring the fuel/power bootstrap, so a throw further down still
            // leaves the controller ticking.
            Y4NGZCore.Lifecycle.ModuleTickRegistry.RegisterTick(
                Y4NGZCore.Lifecycle.ModuleHarmonyIds.ShipSystems,
                TickOrder,
                "ShipLayoutBootstrap",
                Tick);

            Harmony patcher = harmony ?? new Harmony(ShipSystemsBootstrap.PluginGuid);

            // The ship-layout fan-out is a publication; this assembly's layout
            // consumers subscribe before the first refit can publish.
            ShipLayoutRefresh.EnsureSubscriptions(Registrations);

            patcher.PatchAll(typeof(CommandPatches));
            CommandPatches.SubscribeRoundEvents();
            patcher.PatchAll(typeof(DoorCapacitorPatches));

            // Only after our own PatchAll, so Wider Ship Mod / 2 Story Ship's soft
            // dependency ordering never races us for the ship-layout patch sites.
            ShipLayoutModIntegration.NeutralizeInstalledShipModPatches();
            ShipLayoutModIntegration.InstallCustomPostersLayoutBridge(patcher);

            ShipCommandController.EnsureInstance();

            ShipSystemsModuleProviders.EnsureLayoutProvidersRegistered(Registrations);

            // Every IRefitEffect class in this assembly registers itself, so a new
            // upgrade adds no line here. Released with the rest of the refit scope.
            int effects = RefitEffects.RegisterFromAssembly(typeof(RefitEffects).Assembly);
            Registrations.Add("refit effects", RefitEffects.Clear);
            Log.LogInfo($"[ShipSystems.Refit] Registered {effects} refit effect(s).");

            Log.LogInfo($"{PluginName} loaded.");
        }

        internal static void Shutdown()
        {
            ShipCommandController.Instance?.Shutdown();
            Registrations.ReleaseAll((name, ex) =>
                Log?.LogError($"[ShipLayout] Releasing {name} failed: {ex.GetType().Name}: {ex.Message}"));
        }

        internal static void Tick()
        {
            ShipCommandController.EnsureInstance();
            ShipCommandController.Instance?.Tick();
        }
    }
}
