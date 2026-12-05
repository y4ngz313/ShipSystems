using System.Collections.Generic;
using HarmonyLib;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Lifecycle;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    /// <summary>
    /// The fuel chute furniture's vanilla hook and its run-reset reaction. Every
    /// <c>StartOfRound.SpawnUnlockable</c> of the chute runs with its inactive prefab woken, or not at
    /// all with the host's fuel system off (<see cref="FuelChuteFurnitureRegistry.BeginVanillaSpawn"/>);
    /// after the fired sequence's <c>StartOfRound.ResetShip</c> (Core's <see cref="RoundEvent.RunReset"/>)
    /// the chute's colliders come back on every peer and the host re-decides its pose.
    /// </summary>
    [HarmonyPatch]
    internal static class FuelChuteFurniturePatches
    {
        [HarmonyPatch(typeof(StartOfRound), "SpawnUnlockable")]
        [HarmonyPrefix]
        private static bool SpawnUnlockablePrefix(int unlockableIndex, out bool __state)
        {
            FuelChuteSpawnGate gate = FuelChuteFurnitureRegistry.BeginVanillaSpawn(unlockableIndex);
            __state = gate == FuelChuteSpawnGate.Wake;
            return gate != FuelChuteSpawnGate.Skip;
        }

        // A finalizer, not a postfix: a spawn that throws must not leave the prefab awake.
        [HarmonyPatch(typeof(StartOfRound), "SpawnUnlockable")]
        [HarmonyFinalizer]
        private static void SpawnUnlockableFinalizer(bool __state)
        {
            FuelChuteFurnitureRegistry.EndVanillaSpawn(__state);
        }

        // Subscribed once, from ShipSystemsBootstrap.Initialize. Order 400: after Core's run-reset
        // subscribers and Contracted's (100, 200).
        internal static void SubscribeRoundEvents()
        {
            RoundEvents.Subscribe(RoundEvent.RunReset, ModuleHarmonyIds.ShipSystems, 400,
                "FuelChuteFurniturePatches.OnRunReset", OnRunReset);
        }

        // Runs on every peer: the fired coroutine (StartOfRound.playersFiredGameOver) calls ResetShip everywhere.
        private static void OnRunReset()
        {
            IReadOnlyList<FuelChuteController> chutes = FuelChuteController.EnabledChutes;
            for (int i = 0; i < chutes.Count; i++)
            {
                if (chutes[i] != null)
                    chutes[i].RestoreCollidersAfterFiring();
            }

            ShipSystemsController controller = ShipSystemsController.Instance;
            if (controller != null)
                controller.OnFuelChuteShipReset();
        }
    }
}
