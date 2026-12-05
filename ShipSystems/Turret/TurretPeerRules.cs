using System;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1760 W14-D: how every peer mirrors the host's turret state (the host applies its own state through the same rules):
    /// which gun counts as selected here, and the clamps a <c>TurretState</c>, <c>TurretAimState</c> or shot cooldown passes
    /// through before it is applied: <see cref="TurretWallMount.ClampAim"/> for the layout this peer's guns stand on, as the
    /// host's authority and the console clamp. Free of Unity calls, so the regression suites link it.
    /// </summary>
    internal static class TurretPeerRules
    {
        /// <summary>
        /// The selected gun on this peer: its own (predicted) choice while it operates, so the host's mirrored selection never
        /// flips it back; the host's selection otherwise.
        /// </summary>
        internal static TurretSide DisplayedSide(bool localOperating, TurretSide localSide, TurretSide hostSide)
        {
            return localOperating ? localSide : hostSide;
        }

        /// <summary>A <c>TurretState</c> as a peer applies it: each gun's part through <see cref="Mirror(TurretSide, ShipLayoutType, in TurretGunWire)"/>.</summary>
        internal static TurretStateWire Mirror(ShipLayoutType layout, in TurretStateWire state)
        {
            TurretGunWire port = Mirror(TurretSide.Port, layout, in state.Port);
            TurretGunWire starboard = Mirror(TurretSide.Starboard, layout, in state.Starboard);
            return new TurretStateWire(state.OperatorClientId, state.SelectedSide, in port, in starboard, state.ReplyTo);
        }

        /// <summary><paramref name="side"/>'s gun: its aim clamped for that gun on <paramref name="layout"/>, a negative cooldown read as ready.</summary>
        internal static TurretGunWire Mirror(TurretSide side, ShipLayoutType layout, in TurretGunWire gun)
        {
            TurretWallMount.ClampAim(side, layout, gun.Yaw, gun.Pitch, out float yaw, out float pitch);
            return new TurretGunWire(yaw, pitch, Cooldown(gun.CooldownRemaining));
        }

        /// <summary>A <c>TurretAimState</c> as a peer applies it: its aim clamped for its gun on <paramref name="layout"/>.</summary>
        internal static TurretAimStateWire Mirror(ShipLayoutType layout, in TurretAimStateWire aim)
        {
            TurretWallMount.ClampAim(aim.Side, layout, aim.Yaw, aim.Pitch, out float yaw, out float pitch);
            return new TurretAimStateWire(aim.Side, yaw, pitch);
        }

        /// <summary>A replicated cooldown in seconds; a negative one reads as ready.</summary>
        internal static float Cooldown(float wireSeconds)
        {
            return Math.Max(0f, wireSeconds);
        }
    }
}
