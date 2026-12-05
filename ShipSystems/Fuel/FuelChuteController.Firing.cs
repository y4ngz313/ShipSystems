using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    internal sealed partial class FuelChuteController
    {
        /// <summary>
        /// #1904 S2 A2, every peer after vanilla's <c>StartOfRound.ResetShip</c>: the fired sequence
        /// (<c>StartOfRound.playersFiredGameOver</c>) disables every collider on a spawned furniture's
        /// active objects, and vanilla never turns them back on for one it keeps, like this
        /// always-unlocked chute. Every collider the chute builds is on by design (the placeable handle
        /// and its selection boxes, the scan node, the interact trigger's boxes), as vanilla's
        /// CancelBuildMode leaves them, except two it derives: the trigger keeps only the boxes its
        /// geometry uses, and the lid support follows the doors. Those two are re-derived here.
        /// </summary>
        internal void RestoreCollidersAfterFiring()
        {
            // Active objects only: the set vanilla disabled.
            Collider[] colliders = GetComponentsInChildren<Collider>();
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null && !colliders[i].enabled)
                    colliders[i].enabled = true;
            }

            ConfigureInteractTrigger();
            ApplyDoorPositions(_doorOpenAmount);
        }
    }
}
