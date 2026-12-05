using System;
using Vector3 = UnityEngine.Vector3;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1760 W15-A: the turret shell's flight. It leaves the muzzle at <see cref="MuzzleSpeedMetresPerSecond"/>, flies flat
    /// for its first <see cref="FlatTravelMetres"/>, then drops at <see cref="DropGravityScale"/> times gravity, so a level
    /// shot stays within the blast radius of its aim line out to about 70 m and the operator aims over beyond that. The
    /// path is a closed form of (origin, direction, time): the host's simulation and every peer's moving shell read the same
    /// arc. Free of Unity calls (<see cref="Vector3"/> is only built and read by field), so the regression suites link it.
    /// </summary>
    internal static class ShipTurretShell
    {
        /// <summary>30 + 62.5 * sqrt(2 * 5 / 24.525) = 69.9 m: a level shot's drop reaches the 5 m blast radius there.</summary>
        internal const float MuzzleSpeedMetresPerSecond = 62.5f;

        internal const float FlatTravelMetres = 30f;
        internal const float DropGravityScale = 2.5f;

        /// <summary>The host sweeps the arc in steps of this many seconds (1/50 s, 1.25 m of travel).</summary>
        internal const float StepSeconds = 0.02f;

        /// <summary>The fuse: a shell that struck nothing by now ends without a burst.</summary>
        internal const float MaxFlightSeconds = 4f;

        /// <summary>A shell that struck nothing within this much path travel ends without a burst.</summary>
        internal const float MaxTravelMetres = 150f;

        /// <summary>The flat part of the flight in seconds (0.48 s).</summary>
        internal const float FlatSeconds = FlatTravelMetres / MuzzleSpeedMetresPerSecond;

        /// <summary>
        /// Where the shell is <paramref name="seconds"/> after leaving <paramref name="origin"/> along
        /// <paramref name="direction"/> (normalised here; a zero direction only drops): straight at the muzzle speed, plus
        /// half of <see cref="DropGravityScale"/> times <paramref name="gravity"/> times the square of the time past
        /// <see cref="FlatSeconds"/>. A negative or NaN time reads as the launch.
        /// </summary>
        internal static Vector3 PositionAt(Vector3 origin, Vector3 direction, Vector3 gravity, float seconds)
        {
            float t = seconds > 0f ? seconds : 0f;
            Unit(direction, out float dx, out float dy, out float dz);
            float travel = MuzzleSpeedMetresPerSecond * t;
            float fall = t > FlatSeconds ? t - FlatSeconds : 0f;
            float drop = 0.5f * DropGravityScale * fall * fall;
            return new Vector3(
                origin.x + dx * travel + gravity.x * drop,
                origin.y + dy * travel + gravity.y * drop,
                origin.z + dz * travel + gravity.z * drop);
        }

        /// <summary>
        /// How long a shell along <paramref name="direction"/> may fly: the time its path travel, summed over
        /// <see cref="StepSeconds"/> steps and interpolated inside the last one, reaches <see cref="MaxTravelMetres"/>, or
        /// <see cref="MaxFlightSeconds"/>, whichever comes first.
        /// </summary>
        internal static float LifetimeSeconds(Vector3 direction, Vector3 gravity)
        {
            var launch = new Vector3(0f, 0f, 0f);
            Vector3 previous = launch;
            float travelled = 0f;
            for (int i = 0; ; i++)
            {
                float t0 = StepTime(i, MaxFlightSeconds);
                if (t0 >= MaxFlightSeconds)
                    return MaxFlightSeconds;

                float t1 = StepTime(i + 1, MaxFlightSeconds);
                Vector3 next = PositionAt(launch, direction, gravity, t1);
                float segment = Distance(previous, next);
                if (segment > 0f && travelled + segment >= MaxTravelMetres)
                    return t0 + (MaxTravelMetres - travelled) / segment * (t1 - t0);

                travelled += segment;
                previous = next;
            }
        }

        /// <summary>
        /// The time of step boundary <paramref name="index"/> on a flight of <paramref name="lifetimeSeconds"/>: index times
        /// <see cref="StepSeconds"/>, the lifetime itself once within a hundredth of a step of it, so float drift never
        /// leaves a sliver step at the end.
        /// </summary>
        internal static float StepTime(int index, float lifetimeSeconds)
        {
            float t = index * StepSeconds;
            return t >= lifetimeSeconds - StepSeconds * 0.01f ? lifetimeSeconds : t;
        }

        /// <summary>
        /// A client's flight time when the host's result arrives: the host's clock now (<paramref name="serverNow"/>) less
        /// the launch on it, clamped to [0, <paramref name="flightSeconds"/>]; a NaN difference reads as the launch.
        /// </summary>
        internal static float ElapsedOnArrival(double serverNow, double launchServerTime, float flightSeconds)
        {
            double elapsed = serverNow - launchServerTime;
            if (!(elapsed > 0d))
                return 0f;
            return elapsed < flightSeconds ? (float)elapsed : flightSeconds;
        }

        private static void Unit(Vector3 direction, out float x, out float y, out float z)
        {
            double length = Math.Sqrt((double)direction.x * direction.x + (double)direction.y * direction.y + (double)direction.z * direction.z);
            if (!(length >= 1e-5) || double.IsInfinity(length))
            {
                x = 0f;
                y = 0f;
                z = 0f;
                return;
            }

            x = (float)(direction.x / length);
            y = (float)(direction.y / length);
            z = (float)(direction.z / length);
        }

        private static float Distance(Vector3 a, Vector3 b)
        {
            double dx = b.x - a.x;
            double dy = b.y - a.y;
            double dz = b.z - a.z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}
