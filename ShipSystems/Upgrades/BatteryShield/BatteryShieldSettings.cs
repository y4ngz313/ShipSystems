using System;

namespace Y4NGZCompany.ShipSystems.Upgrades.BatteryShield
{
    /// <summary>#1525 S7c live settings shared by host protection and local presentation.</summary>
    internal static class BatteryShieldSettings
    {
        internal const bool DefaultEnabled = true;
        internal const float DefaultDamageFactor = 0.5f;
        internal const float MinDamageFactor = 0.1f;
        internal const float MaxDamageFactor = 1f;
        internal const float DefaultAttackIntervalFactor = 1.5f;
        internal const float MinAttackIntervalFactor = 1f;
        internal const float MaxAttackIntervalFactor = 5f;
        internal const bool DefaultFieldVisible = true;
        internal const float DefaultHumVolume = 0.35f;
        internal const float MinHumVolume = 0f;
        internal const float MaxHumVolume = 1f;

        internal static Func<bool> Enabled;
        internal static Func<float> DamageFactor;
        internal static Func<float> AttackIntervalFactor;
        internal static Func<bool> FieldVisible;
        internal static Func<float> HumVolume;

        static BatteryShieldSettings()
        {
            Reset();
        }

        internal static void Reset()
        {
            Enabled = () => DefaultEnabled;
            DamageFactor = () => DefaultDamageFactor;
            AttackIntervalFactor = () => DefaultAttackIntervalFactor;
            FieldVisible = () => DefaultFieldVisible;
            HumVolume = () => DefaultHumVolume;
        }
    }
}
