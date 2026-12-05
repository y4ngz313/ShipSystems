namespace Y4NGZCompany.ShipSystems.Upgrades.Beacon
{
    /// <summary>#1560 Brighter Floodlights look: how much brighter the roof floodlights get and how fast they sweep.</summary>
    internal readonly struct BeaconTuning
    {
        internal readonly float IntensityMultiplier;
        internal readonly float RangeMultiplier;
        internal readonly float SpinRpm;

        internal BeaconTuning(float intensityMultiplier, float rangeMultiplier, float spinRpm)
        {
            IntensityMultiplier = intensityMultiplier;
            RangeMultiplier = rangeMultiplier;
            SpinRpm = spinRpm;
        }

        internal static BeaconTuning Default => new BeaconTuning(2f, 1.5f, 12f);
    }

    /// <summary>#1560 Brighter Floodlights rules. Unity-free: linked into the regression suites.</summary>
    internal static class BeaconRules
    {
        /// <summary>Level 1: the floodlights are brighter.</summary>
        internal const int BrightLevel = 1;

        /// <summary>Level 2: the lamp head also sweeps.</summary>
        internal const int SweepLevel = 2;

        /// <summary>Name prefix of the lamp heads under the vanilla light post.</summary>
        internal const string LampPrefix = "Floodlight";

        /// <summary>The light post's cross-bar, which sweeps with the lamp heads.</summary>
        internal const string CrossBarName = "Cube.006";

        private const float DegreesPerRpmSecond = 6f; // 360 degrees / 60 seconds

        /// <summary>The boost only shows while the ship lights are on and the ship has power.</summary>
        internal static bool IsBright(int level, bool lightsOn, bool powerOnline)
        {
            return level >= BrightLevel && lightsOn && powerOnline;
        }

        internal static bool IsSweeping(int level, bool lightsOn, bool powerOnline)
        {
            return level >= SweepLevel && IsBright(level, lightsOn, powerOnline);
        }

        /// <summary>The yaw advanced by <paramref name="spinRpm"/> turns per minute over <paramref name="deltaTime"/>, wrapped into [0, 360).</summary>
        internal static float AdvanceYaw(float yawDegrees, float spinRpm, float deltaTime)
        {
            if (deltaTime <= 0f || spinRpm <= 0f)
                return yawDegrees;

            float next = (yawDegrees + spinRpm * DegreesPerRpmSecond * deltaTime) % 360f;
            if (next < 0f)
                next += 360f;
            // A tiny negative remainder rounds up to exactly 360 in float.
            return next >= 360f ? 0f : next;
        }
    }
}
