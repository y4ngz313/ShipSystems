namespace Y4NGZCompany.ShipSystems.Layout
{
    // The upgrade-grant entry (#1702). Its own file: the CCTV power regression compiles
    // ShipSystemsApi.cs on its own against stubs that have no refit controller.
    public static partial class ShipSystemsApi
    {
        /// <summary>
        /// <b>Host only.</b> Grants the next level of the ship upgrade named
        /// <paramref name="upgradeId"/> for free: no price, no credits and no terminal involved.
        /// The ID is the upgrade's enum name (<c>"WiderShip"</c>, <c>"FuelEfficiency"</c>, ...),
        /// trimmed, in any case; a number or an unknown name is
        /// <see cref="ShipUpgradeGrantResult.UnknownUpgrade"/>. The host's own catalogue, Enabled
        /// key, quota unlock, required mod and ledger decide, as for a purchase, and the ship must
        /// be in orbit. The level then lands like a purchase: saved, broadcast to every client
        /// (late joiners included) and applied to the upgrade's effect. A layout upgrade (Wider
        /// Ship, 2-Story Ship) is only queued; the ship is rebuilt at the next start-lever pull.
        /// A selectable upgrade (Paint Jobs) is granted ownership only: level 1 when unowned, and
        /// once owned the crew's chosen selection is never changed. An upgrade with no next level,
        /// or an owned selectable one, answers <see cref="ShipUpgradeGrantResult.AlreadyOwned"/>;
        /// a client answers <see cref="ShipUpgradeGrantResult.NotHost"/> and changes nothing, and
        /// before the upgrade controller exists the answer is
        /// <see cref="ShipUpgradeGrantResult.Unavailable"/>.
        /// </summary>
        public static ShipUpgradeGrantResult ServerGrantUpgrade(string upgradeId)
        {
            ShipCommandController controller = ShipCommandController.Instance;
            return controller != null
                ? controller.ServerGrantUpgrade(upgradeId)
                : ShipUpgradeGrantResult.Unavailable;
        }
    }
}
