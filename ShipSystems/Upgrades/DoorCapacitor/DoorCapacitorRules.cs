using System;

namespace Y4NGZCompany.ShipSystems.Upgrades.DoorCapacitor
{
    /// <summary>
    /// #1760 W13-S4: how long the closed ship doors hold on one charge. Each level adds half the
    /// door's own hold time (x1, x1.5, x2, x2.5), so the same charge drains more slowly.
    /// </summary>
    internal static class DoorCapacitorRules
    {
        internal const int MaxLevel = 3;

        internal static int ClampLevel(int level)
        {
            return Math.Max(0, Math.Min(MaxLevel, level));
        }

        internal static float DurationMultiplier(int level)
        {
            return 1f + 0.5f * ClampLevel(level);
        }

        /// <summary>The door's hold time at <paramref name="level"/>, from its unscaled <paramref name="baseDuration"/>.</summary>
        internal static float DurationFor(float baseDuration, int level)
        {
            return baseDuration * DurationMultiplier(level);
        }
    }
}
