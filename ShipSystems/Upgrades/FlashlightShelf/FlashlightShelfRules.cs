namespace Y4NGZCompany.ShipSystems.Upgrades.FlashlightShelf
{
    internal static class FlashlightShelfRules
    {
        internal const int SlotCount = 4;
        // Less than half the authored socket spacing: a light cannot occupy two sockets.
        internal const float SocketRadius = 0.06f;

        internal static bool ShouldReplace(bool exists, bool playerHeld, bool insideShip)
        {
            return !exists || (!playerHeld && !insideShip);
        }

        internal static bool IsRackHeld(bool unheld, float distanceSquared)
        {
            return unheld && distanceSquared <= SocketRadius * SocketRadius;
        }
    }
}
