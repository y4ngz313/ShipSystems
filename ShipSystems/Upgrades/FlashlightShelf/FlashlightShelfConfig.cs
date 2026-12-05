using BepInEx.Configuration;

namespace Y4NGZCompany.ShipSystems.Upgrades.FlashlightShelf
{
    /// <summary>#1525 S7d host refill policy; availability and price come from the upgrade catalogue.</summary>
    internal static class FlashlightShelfConfig
    {
        private const string Section = "Ship Upgrades: Flashlight Shelf";

        private static ConfigEntry<bool> _refill;

        /// <summary>Read by the host only; clients follow the host's spawned flashlights.</summary>
        internal static bool HostRefillEnabled => _refill?.Value ?? true;

        internal static void Bind(ConfigFile config)
        {
            _refill = config.Bind(Section, "Refill", true,
                "Host: replace lost shelf flashlights while the upgrade is owned and enabled; never replace flashlights carried by any player. When false, missing slots stay empty after loading an owned shelf; a new purchase still supplies four basic flashlights.");
        }
    }
}
