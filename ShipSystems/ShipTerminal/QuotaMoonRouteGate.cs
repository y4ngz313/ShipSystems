// QuotaMoonRouteGate.cs — #862.
//
// The terminal's one-line adapter onto Y4NGZCore's neutral quota unlock gate for moons,
// the same shape as QuotaStoreItemGate. Absent gate: unlocked, for the reason that file
// gives — a profile without quota progression has no way to earn a locked moon.

using System;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal static class QuotaMoonRouteGate
    {
        /// <summary>
        /// Whether a moon can be routed to at the current quota. Pass the level's PlanetName
        /// or the terminal display name; the gate owner strips vanilla's numeric prefix.
        /// </summary>
        internal static bool IsUnlocked(string moonName)
        {
            return QuotaUnlockGates.IsFeatureUnlocked(
                QuotaUnlockCategories.Moon,
                moonName,
                TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0);
        }
    }
}
