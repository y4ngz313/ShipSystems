using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// The one definition of a ship-owned collider (#1560), the colliders that never block an
    /// enemy's contact line to the battery socket.
    ///
    /// <para>Ship-owned: everything in the ship's hierarchy (<c>HangarShip</c>, which is
    /// <c>StartOfRound.elevatorTransform</c>), so the Vanilla, Wider and TwoStory hulls, the rails
    /// and the battery station itself; furniture that follows the ship by offset through
    /// <c>AutoParentToShip</c> and may sit at the scene root, such as the battery furniture anchor
    /// and the fuel chute; and every collider on vanilla's PlaceableShipObjects layer
    /// (<see cref="ShipFurnitureUnlockable.PlaceableObjectLayer"/>), build mode's selection
    /// colliders.</para>
    ///
    /// <para>Never ship-owned: world geometry that merely sits inside the ship's bounds (moon
    /// rocks, walls, trees) still blocks. The sabotage stand is a position, not a collider, so it
    /// never reaches this check. Engine types only, so a regression fixture can link this file
    /// against stubs.</para>
    /// </summary>
    internal static class ShipOwnedColliders
    {
        /// <summary>
        /// True when <paramref name="collider"/> belongs to the ship under
        /// <paramref name="shipRoot"/> (null skips the hierarchy rule) or to its furniture.
        /// </summary>
        internal static bool IsShipOwned(Collider collider, Transform shipRoot)
        {
            if (collider == null) return false;
            // Furniture selection colliders (vanilla PlaceableShipObjects layer).
            if (collider.gameObject.layer == ShipFurnitureUnlockable.PlaceableObjectLayer) return true;
            // Anything under the ship: hulls of every layout, rails, the battery station.
            if (shipRoot != null && collider.transform.IsChildOf(shipRoot)) return true;
            // Furniture that follows the ship by offset and may sit at the scene root.
            return collider.GetComponentInParent<AutoParentToShip>() != null;
        }
    }
}
