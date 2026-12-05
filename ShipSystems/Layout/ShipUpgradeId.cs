namespace Y4NGZCompany.ShipSystems.Layout
{
    internal enum ShipUpgradeId
    {
        WiderShip = 1,
        TwoStoryShip = 2,
        PaintJobs = 3,
        ShipCameras = 4,
        BatteryShield = 5,
        FlashlightShelf = 6,
        FuelEfficiency = 7,
        // Retired (#1760): the EMP refit was cut. The value stays reserved so old refit saves still
        // parse; never reuse it.
        EmpPulse = 8,
        Beacon = 9,
        Turret = 10,
        SurgeGuard = 11,
        // #1760 W13-S2: one extra battery break per landing.
        ReserveCell = 12,
        // #1760 W13-S4: longer door hold time on the same charge.
        DoorCapacitor = 13,
    }
}
