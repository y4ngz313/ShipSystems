using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.DoorCapacitor
{
    /// <summary>
    /// #1760 W13-S4 scales the ship door's hold time; discovered by the refit registry. Runs on
    /// every peer, host and client alike: vanilla <c>HangarShipDoor.Update</c> drains and refills
    /// <c>doorPower</c> locally on each machine from <c>doorPowerDuration</c>, so a host-only
    /// change would leave clients' door meters and button locks on the vanilla timing.
    /// </summary>
    internal sealed class DoorCapacitorEffect : IRefitEffect
    {
        public ShipUpgradeId Id => ShipUpgradeId.DoorCapacitor;

        // Registered whatever level ever runs: Apply(0) and the door's Start still track a door.
        internal DoorCapacitorEffect()
        {
            ShipLayoutBootstrap.Registrations.Add("door capacitor", Teardown);
        }

        public void Apply(int level, RefitEffectContext context)
        {
            DoorCapacitorDoor.Apply(context.HostEnabled ? DoorCapacitorRules.ClampLevel(level) : 0);
        }

        private static void Teardown()
        {
            DoorCapacitorDoor.Release();
        }
    }
}
