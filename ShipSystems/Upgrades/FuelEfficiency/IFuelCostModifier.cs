namespace Y4NGZCompany.ShipSystems.Upgrades.FuelEfficiency
{
    /// <summary>Quote adjustment before affordability; only the host reserves and debits fuel.</summary>
    internal interface IFuelCostModifier
    {
        void ModifyFuelCosts(ref float entryCost, ref float moonCost);
    }
}
