using GameNetcodeStuff;
using HarmonyLib;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1760 W15-A: inside the turret's own <c>Landmine.SpawnExplosion</c> call, vanilla hits every enemy this peer owns
    /// within 4.5 m for 6; that hit is skipped (<see cref="ShipTurretBlast.SuppressesEnemyHit"/>), so the host's blast table
    /// is the only enemy damage. Vanilla's <c>HitFromExplosion</c> reaction in the same loop still runs.
    /// </summary>
    [HarmonyPatch]
    internal static class ShipTurretBlastPatches
    {
        [HarmonyPrefix, HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.HitEnemyOnLocalClient))]
        private static bool SkipVanillaBlastHit(PlayerControllerB playerWhoHit, int hitID)
        {
            // The flag first: this prefix runs on every enemy hit in the game.
            return !ShipTurretBlast.SuppressVanillaEnemyHit || !ShipTurretBlast.SuppressesEnemyHit(playerWhoHit != null, hitID);
        }
    }
}
