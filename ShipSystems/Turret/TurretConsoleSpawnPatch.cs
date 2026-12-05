using HarmonyLib;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// Before every vanilla <c>StartOfRound.SpawnUnlockable</c> of the console, the save-load one included,
    /// stamps the console's list index on its template
    /// (<see cref="TurretConsoleFurnitureRegistry.StampVanillaSpawnIndex"/>), so the clone and vanilla's
    /// saved-pose <c>PlaceShipObject</c> inside the spawn use the console's own entry. Other unlockables pass
    /// through untouched.
    /// </summary>
    [HarmonyPatch(typeof(StartOfRound), "SpawnUnlockable")]
    internal static class TurretConsoleSpawnPatch
    {
        [HarmonyPrefix]
        private static void StampConsoleIndex(int unlockableIndex)
        {
            TurretConsoleFurnitureRegistry.StampVanillaSpawnIndex(unlockableIndex);
        }
    }
}
