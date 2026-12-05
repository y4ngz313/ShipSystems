using BepInEx.Configuration;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.BatteryShield
{
    /// <summary>#1525 S7c host protection and local presentation config bindings.</summary>
    internal static class BatteryShieldConfig
    {
        private const string Section = "Ship Upgrades: Battery Shield";

        internal static ConfigEntry<float> DamageFactor;
        internal static ConfigEntry<float> AttackIntervalFactor;
        internal static ConfigEntry<bool> FieldVisible;
        internal static ConfigEntry<float> HumVolume;

        internal static void Bind(ConfigFile config)
        {
            DamageFactor = config.Bind(Section, "Damage Factor", BatteryShieldSettings.DefaultDamageFactor,
                new ConfigDescription("Host multiplier on every hit to the external battery while the Battery Shield upgrade is owned and enabled (0.1-1); results round up, so a hit never drops to zero.",
                    new AcceptableValueRange<float>(BatteryShieldSettings.MinDamageFactor, BatteryShieldSettings.MaxDamageFactor)));
            AttackIntervalFactor = config.Bind(Section, "Attack Interval Factor", BatteryShieldSettings.DefaultAttackIntervalFactor,
                new ConfigDescription("Host multiplier on the seconds between monster damage pulses on the battery while the Battery Shield upgrade is owned and enabled (1-5); scales Battery/Monster Hit Interval.",
                    new AcceptableValueRange<float>(BatteryShieldSettings.MinAttackIntervalFactor, BatteryShieldSettings.MaxAttackIntervalFactor)));
            FieldVisible = config.Bind(Section, "Field Visible", BatteryShieldSettings.DefaultFieldVisible,
                "Locally show the translucent shield field and its hit pulse around the battery; the emitter, its hum and the host's protection stay either way.");
            HumVolume = config.Bind(Section, "Hum Volume", BatteryShieldSettings.DefaultHumVolume,
                new ConfigDescription("Local volume of the shield emitter's looping hum (0-1); zero mutes it.",
                    new AcceptableValueRange<float>(BatteryShieldSettings.MinHumVolume, BatteryShieldSettings.MaxHumVolume)));

            ConfigEntry<bool> enabledEntry = ShipSystemsBootstrap.GetRefitEnabledEntry(ShipUpgradeId.BatteryShield);
            BatteryShieldSettings.Enabled = () => enabledEntry?.Value ?? true;
            BatteryShieldSettings.DamageFactor = () => DamageFactor.Value;
            BatteryShieldSettings.AttackIntervalFactor = () => AttackIntervalFactor.Value;
            BatteryShieldSettings.FieldVisible = () => FieldVisible.Value;
            BatteryShieldSettings.HumVolume = () => HumVolume.Value;
        }
    }
}
