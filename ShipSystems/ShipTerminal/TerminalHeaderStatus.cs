using System;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal readonly struct TerminalHeaderStatus : IEquatable<TerminalHeaderStatus>
    {
        internal TerminalHeaderStatus(int credits, bool fuelShown, float fuel)
        {
            Credits = credits;
            FuelShown = fuelShown;
            Fuel = fuel;
        }

        internal int Credits { get; }
        internal bool FuelShown { get; }
        internal float Fuel { get; }
        internal string FuelText => FuelShown ? FuelPresentation.Amount(Fuel) : null;

        internal static TerminalHeaderStatus Read(Terminal terminal)
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            bool fuelShown = ShipSystemsApi.IsFuelSystemEnabled() && controller != null;
            return new TerminalHeaderStatus(terminal != null ? terminal.groupCredits : 0,
                fuelShown, fuelShown ? controller.Fuel : 0f);
        }

        public bool Equals(TerminalHeaderStatus other)
        {
            return Credits == other.Credits && FuelShown == other.FuelShown
                && (!FuelShown || DisplayFuel(Fuel).Equals(DisplayFuel(other.Fuel)));
        }

        public override bool Equals(object obj) => obj is TerminalHeaderStatus other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Credits * 397 ^ FuelShown.GetHashCode();
                return FuelShown ? hash * 397 ^ DisplayFuel(Fuel).GetHashCode() : hash;
            }
        }

        // Compare the displayed precision without formatting a string on each Update.
        private static double DisplayFuel(float fuel)
            => float.IsNaN(fuel) || float.IsInfinity(fuel) ? double.NaN : Math.Round(fuel * 1000d);
    }
}
