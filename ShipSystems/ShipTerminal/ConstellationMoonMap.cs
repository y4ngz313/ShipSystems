using System;
using System.Collections.Generic;

using Y4NGZCompany.Bootstrap;
using Y4NGZCore.Moons;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal static class ConstellationMoonMap
    {
        private static List<ConstellationListing> _cached;
        private static DateTime _cachedWriteTimeUtc;

        /// <summary>
        /// LethalConstellations' manual listings, in file order, re-read only when the cfg's
        /// write time changes. Shared with every caller: copy a listing before changing it.
        /// </summary>
        internal static IReadOnlyList<ConstellationListing> LoadListings()
        {
            if (!ConstellationConfigFile.NeedsRead(_cached != null, _cachedWriteTimeUtc, out DateTime writeTime, out _))
                return _cached;

            List<ConstellationListing> result = null;
            try
            {
                result = ConstellationConfigFile.ReadListings(MoonCatalogueGrouping.NormalizeKey);
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Moons] Failed to read constellation moon map: {e.Message}");
            }

            _cached = result ?? new List<ConstellationListing>();
            _cachedWriteTimeUtc = writeTime;
            return _cached;
        }
    }
}
