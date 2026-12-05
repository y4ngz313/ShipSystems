using System;
using System.Collections.Generic;
using System.Linq;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    internal static class FuelRouteConstellationIndexCache
    {
        private static readonly Dictionary<string, int[]> RouteIndexesByConstellation = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<int, string> ConstellationKeyByRouteIndex = new Dictionary<int, string>();

        internal static void Remember(string constellationKey, int[] routeIndexes)
        {
            string key = ShipFuelConfig.NormalizeKey(constellationKey);
            if (string.IsNullOrWhiteSpace(key) || routeIndexes == null || routeIndexes.Length == 0)
                return;

            RouteIndexesByConstellation[key] = routeIndexes.Where(index => index >= 0).Distinct().OrderBy(index => index).ToArray();
            int[] normalizedRouteIndexes = RouteIndexesByConstellation[key];
            for (int i = 0; i < normalizedRouteIndexes.Length; i++)
                ConstellationKeyByRouteIndex[normalizedRouteIndexes[i]] = key;
        }

        internal static int[] GetRouteIndexes(string constellationKey)
        {
            string key = ShipFuelConfig.NormalizeKey(constellationKey);
            return key.Length > 0 && RouteIndexesByConstellation.TryGetValue(key, out int[] routeIndexes)
                ? routeIndexes
                : Array.Empty<int>();
        }

        internal static bool TryGetConstellationKeyForRoute(int routeIndex, out string constellationKey)
        {
            return ConstellationKeyByRouteIndex.TryGetValue(routeIndex, out constellationKey);
        }

        internal static int[] GetKnownRouteIndexesOrFallback(SelectableLevel[] levels)
        {
            int[] known = ConstellationKeyByRouteIndex.Keys.OrderBy(index => index).ToArray();
            if (known.Length > 0)
                return known;

            if (levels == null)
                return Array.Empty<int>();

            return levels
                .Select((level, index) => level != null ? index : -1)
                .Where(index => index >= 0)
                .ToArray();
        }

        internal static void Clear()
        {
            RouteIndexesByConstellation.Clear();
            ConstellationKeyByRouteIndex.Clear();
        }
    }
}
