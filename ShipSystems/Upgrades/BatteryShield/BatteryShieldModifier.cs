using System;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.BatteryShield
{
    /// <summary>#1525 S7c Unity-free host damage and monster swing scaling.</summary>
    internal sealed class BatteryShieldModifier : IBatteryDamageModifier
    {
        private float _lastLoggedInterval = float.NaN;

        internal static int ScaleDamage(int damage, float factor)
        {
            if (damage <= 0) return damage;
            factor = Math.Max(BatteryShieldSettings.MinDamageFactor, Math.Min(BatteryShieldSettings.MaxDamageFactor, factor));
            // Exact decimal math: (decimal)float keeps the 7 significant digits the config holds.
            decimal scaled = damage * (decimal)factor;
            return Math.Max(1, (int)Math.Ceiling(scaled));
        }

        internal static float ScaleInterval(float seconds, float factor)
        {
            factor = Math.Max(BatteryShieldSettings.MinAttackIntervalFactor, Math.Min(BatteryShieldSettings.MaxAttackIntervalFactor, factor));
            return seconds * factor;
        }

        public int ModifyDamage(int damage)
        {
            return BatteryShieldSettings.Enabled() ? ScaleDamage(damage, BatteryShieldSettings.DamageFactor()) : damage;
        }

        public float ModifyHitInterval(float seconds)
        {
            if (!BatteryShieldSettings.Enabled()) return seconds;
            float factor = BatteryShieldSettings.AttackIntervalFactor();
            float result = ScaleInterval(seconds, factor);
            if (result != seconds && result != _lastLoggedInterval)
            {
                _lastLoggedInterval = result;
                factor = Math.Max(BatteryShieldSettings.MinAttackIntervalFactor, Math.Min(BatteryShieldSettings.MaxAttackIntervalFactor, factor));
                ModuleLog.ShipSystems.LogInfo($"[ShipSystems.BatteryShield] Monster swing interval {seconds:0.00}s -> {result:0.00}s (x{factor:0.00}).");
            }
            return result;
        }
    }
}
