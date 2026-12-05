using System;
using HarmonyLib;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Lifecycle;

namespace Y4NGZCompany.ShipSystems.Upgrades.FlashlightShelf
{
    internal static class FlashlightShelfPatches
    {
        private const string HarmonyId = "Y4NGZShipSystems.FlashlightShelf";
        private static Harmony _harmony;
        private static FlashlightShelfEffect _effect;

        internal static void Install(FlashlightShelfEffect effect)
        {
            _effect = effect;
            if (_harmony != null)
                return;
            _harmony = new Harmony(HarmonyId);
            try
            {
                _harmony.PatchAll(typeof(FlashlightShelfPatches));
                // Hosting peer only. Order 600: after the layout controller's reset (CommandPatches, 500),
                // which resets the ledger and runs the effect pass this reads.
                RoundEvents.Subscribe(RoundEvent.SavedValuesReset, ModuleHarmonyIds.ShipSystems, 600,
                    "FlashlightShelfEffect.OnCrewFired", () => _effect?.OnCrewFired());
            }
            catch (Exception ex)
            {
                _harmony.UnpatchSelf();
                ModuleLog.ShipSystems.LogWarning($"[ShipSystems.FlashlightShelf] Lifecycle patches unavailable: {ex.Message}");
            }
        }

        internal static void Uninstall(FlashlightShelfEffect effect)
        {
            if (!ReferenceEquals(_effect, effect))
                return;
            _effect = null;
            _harmony?.UnpatchSelf();
            _harmony = null;
        }

        // A postfix also runs when a compatible prefix (e.g. DawnLib) replaces vanilla's
        // synchronous loader. A failed load must NOT unlock spawning, so no finalizer here.
        [HarmonyPatch(typeof(StartOfRound), "LoadShipGrabbableItems")]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void AfterItemsLoaded(StartOfRound __instance)
        {
            _effect?.OnItemsLoaded(__instance);
        }

        [HarmonyPatch(typeof(StartOfRound), "Start")]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void BeforeRoundStarted(StartOfRound __instance)
        {
            _effect?.OnRoundStarting(__instance);
        }

        [HarmonyPatch(typeof(StartOfRound), "Start")]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void AfterRoundStarted(StartOfRound __instance)
        {
            // Also covers the framework's saved-layout retry at Start, after the item loader.
            _effect?.OnRoundStarted(__instance);
        }

        [HarmonyPatch(typeof(StartOfRound), "Start")]
        [HarmonyFinalizer]
        private static void FinalizeRoundStart(StartOfRound __instance)
        {
            // Clear only the transient startup bracket; never mark a failed item load complete.
            _effect?.OnRoundStarted(__instance);
        }

        [HarmonyPatch(typeof(StartOfRound), "SetShipReadyToLand")]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void AfterShipReady(StartOfRound __instance)
        {
            // Last: after the layout controller's ShipReadyToLand subscriber reconciles the host-effective
            // level and after Contracted's owed ship-upgrade grant (a default-priority postfix).
            _effect?.OnShipReady(__instance);
        }

        [HarmonyPatch(typeof(GrabbableObject), nameof(GrabbableObject.Start))]
        [HarmonyPostfix]
        private static void AfterItemStarted(GrabbableObject __instance)
        {
            _effect?.OnItemStarted(__instance);
        }

        [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.Disconnect))]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void AfterDisconnect()
        {
            _effect?.ResetSession();
        }
    }
}
