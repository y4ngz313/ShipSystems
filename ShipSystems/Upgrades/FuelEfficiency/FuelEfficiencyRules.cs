using System;

namespace Y4NGZCompany.ShipSystems.Upgrades.FuelEfficiency
{
    internal static class FuelEfficiencyRules
    {
        internal const int MaxLevel = 3;
        internal static int CutForLevel(int level)
        {
            return Math.Max(0, Math.Min(MaxLevel, level)) * 10;
        }

        internal static float ApplyCut(float baseCost, int percent)
        {
            if (baseCost <= 0f || percent <= 0)
                return baseCost;

            int cut = Math.Min(90, percent);
            float discounted = (float)Math.Round((double)baseCost * (100 - cut) / 100d,
                MidpointRounding.AwayFromZero);
            return baseCost >= 1f ? Math.Max(1f, discounted) : discounted;
        }
    }
}
