using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.BatteryShield
{
    /// <summary>#1525 S7c installs protection only for an owning host, never over another modifier on removal.</summary>
    internal static class BatteryShieldHost
    {
        private static readonly BatteryShieldModifier Modifier = new BatteryShieldModifier();

        internal static bool Installed => ReferenceEquals(ExternalBatteryStation.DamageModifier, Modifier);

        internal static void Apply(int level, bool isHost)
        {
            bool wasInstalled = Installed;
            if (isHost && level >= 1)
                ExternalBatteryStation.DamageModifier = Modifier;
            else if (wasInstalled)
                ExternalBatteryStation.DamageModifier = null;

            if (Installed == wasInstalled) return;
            if (Installed)
                ModuleLog.ShipSystems.LogInfo($"[ShipSystems.BatteryShield] Host shield installed (level {level}): damage x{BatteryShieldSettings.DamageFactor():0.00}, swing interval x{BatteryShieldSettings.AttackIntervalFactor():0.00}.");
            else
                ModuleLog.ShipSystems.LogInfo("[ShipSystems.BatteryShield] Host shield removed.");
        }
    }
}
