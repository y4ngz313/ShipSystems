using System;
using System.Collections.Generic;
using System.Linq;
using Y4NGZCompany.Bootstrap;
using Y4NGZCore.Moons;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    internal static class ShipFuelConstellationMap
    {
        private static List<ConstellationListing> _cachedEntries;
        private static DateTime _cachedWriteTimeUtc;

        internal static bool TryResolveRoute(
            int routeIndex,
            SelectableLevel level,
            SelectableLevel[] levels,
            out string constellationKey,
            out string constellationName,
            out int[] routeIndexes)
        {
            constellationKey = string.Empty;
            constellationName = string.Empty;
            routeIndexes = Array.Empty<int>();
            if (level == null)
                return false;

            List<ConstellationListing> entries = Load();
            for (int i = 0; i < entries.Count; i++)
            {
                ConstellationListing entry = entries[i];
                if (!MoonMatches(level, entry.Moons))
                    continue;

                constellationKey = entry.Key;
                constellationName = entry.DisplayName;
                routeIndexes = BuildRouteIndexes(levels, entry.Moons);
                if (routeIndexes.Length == 0 && routeIndex >= 0)
                    routeIndexes = new[] { routeIndex };
                FuelRouteConstellationIndexCache.Remember(constellationKey, routeIndexes);
                return true;
            }

            return false;
        }

        private static List<ConstellationListing> Load()
        {
            if (!ConstellationConfigFile.NeedsRead(_cachedEntries != null, _cachedWriteTimeUtc, out DateTime writeTime, out _))
                return _cachedEntries;

            List<ConstellationListing> entries = null;
            try
            {
                entries = ConstellationConfigFile.ReadSegments(ShipFuelConfig.NormalizeKey);
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log?.LogWarning($"[LGUShipSystems.Fuel] Failed to read constellation map: {ex.Message}");
            }

            _cachedEntries = entries ?? new List<ConstellationListing>();
            _cachedWriteTimeUtc = writeTime;
            return _cachedEntries;
        }

        private static int[] BuildRouteIndexes(SelectableLevel[] levels, List<string> moonNames)
        {
            if (levels == null || moonNames == null)
                return Array.Empty<int>();

            List<int> routeIndexes = new List<int>();
            for (int i = 0; i < levels.Length; i++)
            {
                SelectableLevel level = levels[i];
                if (level != null && MoonMatches(level, moonNames))
                    routeIndexes.Add(i);
            }

            return routeIndexes.Distinct().OrderBy(index => index).ToArray();
        }

        private static bool MoonMatches(SelectableLevel level, List<string> moonNames)
        {
            if (level == null || moonNames == null)
                return false;

            string planet = ShipFuelConfig.NormalizeKey(level.PlanetName);
            foreach (string rawMoon in moonNames)
            {
                string moon = ShipFuelConfig.NormalizeKey(rawMoon);
                if (moon.Length > 0 && (planet.Contains(moon) || moon.Contains(planet)))
                    return true;
            }

            return false;
        }
    }
}
