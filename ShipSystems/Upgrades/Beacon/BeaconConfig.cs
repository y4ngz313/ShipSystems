using BepInEx.Configuration;

namespace Y4NGZCompany.ShipSystems.Upgrades.Beacon
{
    /// <summary>
    /// #1560 Brighter Floodlights look settings (config stem Beacon); the Enabled/Price pair comes from the catalogue. Visual only, so
    /// each player's own value applies and nothing is synced from the host.
    /// </summary>
    internal static class BeaconConfig
    {
        private const string Section = "Ship Upgrades";

        private static ConfigEntry<float> _intensityMultiplier;
        private static ConfigEntry<float> _rangeMultiplier;
        private static ConfigEntry<float> _spinRpm;

        /// <summary>The bound values; <see cref="BeaconTuning.Default"/> until <see cref="Bind"/> runs.</summary>
        internal static BeaconTuning Current =>
            _intensityMultiplier == null || _rangeMultiplier == null || _spinRpm == null
                ? BeaconTuning.Default
                : new BeaconTuning(_intensityMultiplier.Value, _rangeMultiplier.Value, _spinRpm.Value);

        internal static void Bind(ConfigFile config)
        {
            BeaconTuning defaults = BeaconTuning.Default;
            _intensityMultiplier = config.Bind(Section, "Beacon Intensity Multiplier", defaults.IntensityMultiplier,
                new ConfigDescription("Brighter Floodlights level 1+: multiplies the roof floodlights' intensity. Visual only; each player's own value applies (not synced from the host).",
                    new AcceptableValueRange<float>(1f, 8f)));
            _rangeMultiplier = config.Bind(Section, "Beacon Range Multiplier", defaults.RangeMultiplier,
                new ConfigDescription("Brighter Floodlights level 1+: multiplies the roof floodlights' range. Visual only; each player's own value applies (not synced from the host).",
                    new AcceptableValueRange<float>(1f, 4f)));
            _spinRpm = config.Bind(Section, "Beacon Spin RPM", defaults.SpinRpm,
                new ConfigDescription("Brighter Floodlights level 2: sweep speed of the roof floodlights in turns per minute; 0 keeps them still. Visual only; each player's own value applies (not synced from the host).",
                    new AcceptableValueRange<float>(0f, 60f)));
        }
    }
}
