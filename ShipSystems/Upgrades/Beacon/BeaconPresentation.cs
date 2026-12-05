using System;

namespace Y4NGZCompany.ShipSystems.Upgrades.Beacon
{
    /// <summary>
    /// #1560 the scene side of Brighter Floodlights, seen from the rules: the roof floodlights and the sweeping
    /// lamp head. Unity-free so the presentation links into the regression suites.
    /// </summary>
    internal interface IBeaconRig
    {
        /// <summary>False once any captured scene object is destroyed.</summary>
        bool IsValid { get; }

        /// <summary>False while the light post is inactive (the ship Animator hides it in flight).</summary>
        bool IsShown { get; }

        int LampCount { get; }

        float GetRange(int lamp);

        float GetIntensity(int lamp);

        /// <summary>Writes the lamp values, skipping a destroyed lamp.</summary>
        void SetLamp(int lamp, float range, float intensity);

        /// <summary>Skips destroyed members; 0 restores each survivor's captured vanilla pose exactly (no math).</summary>
        void SetYaw(float degrees);
    }

    /// <summary>
    /// #1560 drives an <see cref="IBeaconRig"/> from the host-effective level, the ship light switch
    /// and ship power. Every written value derives from the captured vanilla baseline, so repeated
    /// calls never compound and level 0 restores the baseline bit-exactly.
    /// </summary>
    internal sealed class BeaconPresentation
    {
        private IBeaconRig _rig;
        private float[] _baseRange;
        private float[] _baseIntensity;
        private float _writtenIntensityMultiplier = 1f;
        private float _writtenRangeMultiplier = 1f;

        /// <summary>A rig is attached and its scene objects still exist.</summary>
        internal bool HasLiveRig => _rig != null && _rig.IsValid;

        internal int Level { get; private set; }

        /// <summary>The current sweep angle in degrees; 0 is the vanilla pose.</summary>
        internal float Yaw { get; private set; }

        internal void Attach(IBeaconRig rig)
        {
            if (rig != null && ReferenceEquals(rig, _rig))
                return;

            Restore();
            if (rig == null)
                return;

            int count = rig.LampCount;
            _baseRange = new float[count];
            _baseIntensity = new float[count];
            for (int i = 0; i < count; i++)
            {
                _baseRange[i] = rig.GetRange(i);
                _baseIntensity[i] = rig.GetIntensity(i);
            }
            _rig = rig;
            Yaw = 0f;
            _writtenIntensityMultiplier = 1f;
            _writtenRangeMultiplier = 1f;
        }

        internal void Apply(int level, bool lightsOn, bool powerOnline, BeaconTuning tuning)
        {
            Level = Math.Max(0, level);
            Tick(0f, lightsOn, powerOnline, tuning);
        }

        internal void Tick(float deltaTime, bool lightsOn, bool powerOnline, BeaconTuning tuning)
        {
            IBeaconRig rig = _rig;
            if (rig == null)
                return;
            if (!rig.IsValid)
            {
                Restore();
                return;
            }
            // Hidden post: keep the state; the next shown frame catches up.
            if (!rig.IsShown)
                return;

            bool bright = BeaconRules.IsBright(Level, lightsOn, powerOnline);
            float intensityMultiplier = bright ? tuning.IntensityMultiplier : 1f;
            float rangeMultiplier = bright ? tuning.RangeMultiplier : 1f;
            if (intensityMultiplier != _writtenIntensityMultiplier || rangeMultiplier != _writtenRangeMultiplier)
            {
                for (int i = 0; i < _baseRange.Length; i++)
                {
                    // A multiplier of 1 writes the captured value itself, not baseline * 1.
                    float range = rangeMultiplier == 1f ? _baseRange[i] : _baseRange[i] * rangeMultiplier;
                    float intensity = intensityMultiplier == 1f ? _baseIntensity[i] : _baseIntensity[i] * intensityMultiplier;
                    rig.SetLamp(i, range, intensity);
                }
                _writtenIntensityMultiplier = intensityMultiplier;
                _writtenRangeMultiplier = rangeMultiplier;
            }

            if (BeaconRules.IsSweeping(Level, lightsOn, powerOnline) && tuning.SpinRpm > 0f)
            {
                float next = BeaconRules.AdvanceYaw(Yaw, tuning.SpinRpm, deltaTime);
                if (next != Yaw)
                {
                    Yaw = next;
                    rig.SetYaw(next);
                }
            }
            else if (Yaw != 0f)
            {
                Yaw = 0f;
                rig.SetYaw(0f);
            }
        }

        /// <summary>Puts the vanilla values and pose back, then forgets the rig. Idempotent.</summary>
        internal void Restore()
        {
            IBeaconRig rig = _rig;
            if (rig != null)
            {
                for (int i = 0; i < _baseRange.Length; i++)
                    rig.SetLamp(i, _baseRange[i], _baseIntensity[i]);
                rig.SetYaw(0f);
            }

            _rig = null;
            _baseRange = null;
            _baseIntensity = null;
            _writtenIntensityMultiplier = 1f;
            _writtenRangeMultiplier = 1f;
            Level = 0;
            Yaw = 0f;
        }
    }
}
