using HarmonyLib;

namespace Y4NGZCompany.ShipSystems.Upgrades.DoorCapacitor
{
    /// <summary>
    /// #1760 W13-S4: a ship door that appears after the last refit pass (a scene load, or a
    /// client's door starting before the host's snapshot) takes the current capacitor level
    /// when it starts. No refit pass runs for a new door on its own.
    /// </summary>
    internal static class DoorCapacitorPatches
    {
        [HarmonyPatch(typeof(HangarShipDoor), "Start")]
        [HarmonyPostfix]
        private static void OnHangarShipDoorStart(HangarShipDoor __instance)
        {
            DoorCapacitorDoor.Adopt(__instance);
        }
    }
}
