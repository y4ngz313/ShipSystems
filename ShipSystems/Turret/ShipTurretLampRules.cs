namespace Y4NGZCompany.ShipSystems.Turret
{
    internal enum ShipTurretLampState : byte
    {
        Off = 0,
        Ready = 1,
        Cooling = 2,
        Fault = 3,
    }

    /// <summary>
    /// #1560 S7e: the status lamp on a turret gun follows the console LEDs' rules for that gun (#1760 W14-D: its own
    /// cooldown), so a player at the console and a player beside the gun read the same state. Free of Unity calls.
    /// </summary>
    internal static class ShipTurretLampRules
    {
        /// <summary>Fault beats Cooling beats Ready; none lit gives Off.</summary>
        internal static ShipTurretLampState Resolve(bool unlocked, bool available, float cooldownRemaining)
        {
            TurretConsoleLeds leds = TurretConsoleRules.ResolveLeds(unlocked, available, cooldownRemaining);
            if (leds.Fault)
                return ShipTurretLampState.Fault;
            if (leds.Cooldown)
                return ShipTurretLampState.Cooling;
            return leds.Ready ? ShipTurretLampState.Ready : ShipTurretLampState.Off;
        }

        /// <summary>The console LED colours (TurretConsole.Indicators fallbacks); Off is black.</summary>
        internal static void Colour(ShipTurretLampState state, out float r, out float g, out float b)
        {
            switch (state)
            {
                case ShipTurretLampState.Ready:
                    r = 0.10f; g = 0.80f; b = 0.12f;
                    break;
                case ShipTurretLampState.Cooling:
                    r = 0.85f; g = 0.38f; b = 0.04f;
                    break;
                case ShipTurretLampState.Fault:
                    r = 0.90f; g = 0.06f; b = 0.03f;
                    break;
                default:
                    r = 0f; g = 0f; b = 0f;
                    break;
            }
        }
    }
}
