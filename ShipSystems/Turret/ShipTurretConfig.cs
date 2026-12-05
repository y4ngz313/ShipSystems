using System;
using BepInEx.Configuration;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 TURRET settings; the Enabled/Price pair comes from the catalogue. The host's values
    /// decide every claim and shot; a client's own values are never read for a decision.
    /// </summary>
    internal static class ShipTurretConfig
    {
        private const string Section = "Turret";
        // #1760 W15-A: 7 s (was 4) for the explosive shell; an existing config keeps its value.
        private const float DefaultShotCooldownSeconds = 7f;
        private const float MinShotCooldownSeconds = 1f;
        private const float MaxShotCooldownSeconds = 30f;
        private const float DefaultConsoleReachMetres = 1.5f;
        private const float MinConsoleReachMetres = 0.5f;
        private const float MaxConsoleReachMetres = 4f;

        private static ConfigEntry<float> _shotCooldownSeconds;
        private static ConfigEntry<float> _consoleReachMetres;

        /// <summary>Seconds between one gun's accepted shots; the default until <see cref="Bind"/> runs.</summary>
        internal static float ShotCooldownSeconds =>
            _shotCooldownSeconds == null
                ? DefaultShotCooldownSeconds
                : Clamp(_shotCooldownSeconds.Value, MinShotCooldownSeconds, MaxShotCooldownSeconds);

        /// <summary>How far the operator may stand from a console anchor; the default until <see cref="Bind"/> runs.</summary>
        internal static float ConsoleReachMetres =>
            _consoleReachMetres == null
                ? DefaultConsoleReachMetres
                : Clamp(_consoleReachMetres.Value, MinConsoleReachMetres, MaxConsoleReachMetres);

        internal static void Bind(ConfigFile config)
        {
            _shotCooldownSeconds = config.Bind(Section, "Shot Cooldown Seconds", DefaultShotCooldownSeconds,
                new ConfigDescription("Host setting: seconds each turret gun waits between its shots. Clients use the host's value.",
                    new AcceptableValueRange<float>(MinShotCooldownSeconds, MaxShotCooldownSeconds)));
            _consoleReachMetres = config.Bind(Section, "Console Reach Metres", DefaultConsoleReachMetres,
                new ConfigDescription("Host setting: how close, in metres, the operator must stand to a turret console to take it over and fire. Clients use the host's value.",
                    new AcceptableValueRange<float>(MinConsoleReachMetres, MaxConsoleReachMetres)));
        }

        private static float Clamp(float value, float min, float max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
