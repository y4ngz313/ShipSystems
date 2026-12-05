using System;
using Vector3 = UnityEngine.Vector3;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>#1760 W14-D: where <see cref="TurretWire"/> writes; NGO's FastBufferWriter in game, a byte buffer in the suites.</summary>
    internal interface ITurretWireWriter
    {
        void WriteByte(byte value);

        void WriteFloat(float value);

        void WriteULong(ulong value);
    }

    /// <summary>#1760 W14-D: where <see cref="TurretWire"/> reads from; every read is false past the end of the payload.</summary>
    internal interface ITurretWireReader
    {
        bool TryReadByte(out byte value);

        bool TryReadFloat(out float value);

        bool TryReadULong(out ulong value);
    }

    /// <summary>The op byte of a <c>TurretOperatorRequest</c>.</summary>
    internal enum TurretOperatorOp : byte
    {
        Claim = 1,
        Release = 2,
        Select = 3,
    }

    /// <summary><c>TurretOperatorRequest</c> (client to host): <c>[byte op, byte side]</c>.</summary>
    internal readonly struct TurretOperatorRequestWire
    {
        public readonly TurretOperatorOp Op;

        /// <summary>Claim: the first gun; Select: the new gun; Release: always Port (sent as 0, ignored).</summary>
        public readonly TurretSide Side;

        public TurretOperatorRequestWire(TurretOperatorOp op, TurretSide side)
        {
            Op = op;
            Side = op == TurretOperatorOp.Release ? TurretSide.Port : side;
        }
    }

    /// <summary><c>TurretAim</c> (operator to host): <c>[byte side, float yaw, float pitch]</c>, the operator's aim for its gun.</summary>
    internal readonly struct TurretAimWire
    {
        public readonly TurretSide Side;
        public readonly float Yaw;
        public readonly float Pitch;

        public TurretAimWire(TurretSide side, float yaw, float pitch)
        {
            Side = side;
            Yaw = yaw;
            Pitch = pitch;
        }
    }

    /// <summary><c>TurretShotRequest</c> (operator to host): <c>[byte side, float yaw, float pitch]</c>, an aim hint, never a ray.</summary>
    internal readonly struct TurretShotRequestWire
    {
        public readonly TurretSide Side;
        public readonly float YawHint;
        public readonly float PitchHint;

        public TurretShotRequestWire(TurretSide side, float yawHint, float pitchHint)
        {
            Side = side;
            YawHint = yawHint;
            PitchHint = pitchHint;
        }
    }

    /// <summary>One gun's part of a <c>TurretState</c>: <c>[float yaw, float pitch, float cooldownRemaining]</c>.</summary>
    internal readonly struct TurretGunWire
    {
        public readonly float Yaw;
        public readonly float Pitch;
        public readonly float CooldownRemaining;

        public TurretGunWire(float yaw, float pitch, float cooldownRemaining)
        {
            Yaw = yaw;
            Pitch = pitch;
            CooldownRemaining = cooldownRemaining;
        }
    }

    /// <summary>
    /// <c>TurretState</c> (host to one client or everyone, and the late-join snapshot):
    /// <c>[ulong operator, byte selectedSide, Port gun, Starboard gun, ulong replyTo]</c>, each gun a <see cref="TurretGunWire"/>.
    /// </summary>
    internal readonly struct TurretStateWire
    {
        public readonly ulong OperatorClientId;
        public readonly TurretSide SelectedSide;
        public readonly TurretGunWire Port;
        public readonly TurretGunWire Starboard;

        /// <summary>The claimant this state answers; <see cref="ShipTurretAuthority.NoOperator"/> when it answers nobody.</summary>
        public readonly ulong ReplyTo;

        public TurretStateWire(ulong operatorClientId, TurretSide selectedSide, in TurretGunWire port, in TurretGunWire starboard, ulong replyTo)
        {
            OperatorClientId = operatorClientId;
            SelectedSide = selectedSide;
            Port = port;
            Starboard = starboard;
            ReplyTo = replyTo;
        }
    }

    /// <summary><c>TurretAimState</c> (host to everyone): <c>[byte side, float yaw, float pitch]</c>, one gun's stored aim.</summary>
    internal readonly struct TurretAimStateWire
    {
        public readonly TurretSide Side;
        public readonly float Yaw;
        public readonly float Pitch;

        public TurretAimStateWire(TurretSide side, float yaw, float pitch)
        {
            Side = side;
            Yaw = yaw;
            Pitch = pitch;
        }
    }

    /// <summary>
    /// <c>TurretShotResult</c> (host to the requester or everyone): <c>[ulong requester, byte side, bool accepted, byte reason,
    /// byte hitKind, Vector3 origin, Vector3 direction, double launchServerTime, float flightSeconds, Vector3 burstPoint,
    /// Vector3 burstNormal, float cooldownRemaining]</c>. #1760 W15-A: an accepted result launches a shell every peer flies
    /// from <see cref="Origin"/> along <see cref="Direction"/> (<see cref="ShipTurretShell.PositionAt"/>); it bursts at
    /// <see cref="BurstPoint"/> <see cref="FlightSeconds"/> after <see cref="LaunchServerTime"/>, unless
    /// <see cref="HitKind"/> is None (the fuse ran out there).
    /// </summary>
    internal readonly struct TurretShotResultWire
    {
        public readonly ulong Requester;
        public readonly TurretSide Side;
        public readonly bool Accepted;
        public readonly ShipTurretShotReason Reason;
        public readonly ShipTurretHitKind HitKind;
        public readonly Vector3 Origin;
        public readonly Vector3 Direction;

        /// <summary>The host's <c>NetworkManager.ServerTime.Time</c> at the launch; on the wire as its IEEE 754 bits in a ulong.</summary>
        public readonly double LaunchServerTime;

        /// <summary>Seconds from the launch to the burst (or the fuse), 0 to <see cref="ShipTurretShell.MaxFlightSeconds"/>.</summary>
        public readonly float FlightSeconds;

        public readonly Vector3 BurstPoint;
        public readonly Vector3 BurstNormal;
        public readonly float CooldownRemaining;

        public TurretShotResultWire(
            ulong requester,
            TurretSide side,
            bool accepted,
            ShipTurretShotReason reason,
            ShipTurretHitKind hitKind,
            Vector3 origin,
            Vector3 direction,
            double launchServerTime,
            float flightSeconds,
            Vector3 burstPoint,
            Vector3 burstNormal,
            float cooldownRemaining)
        {
            Requester = requester;
            Side = side;
            Accepted = accepted;
            Reason = reason;
            HitKind = hitKind;
            Origin = origin;
            Direction = direction;
            LaunchServerTime = launchServerTime;
            FlightSeconds = flightSeconds;
            BurstPoint = burstPoint;
            BurstNormal = burstNormal;
            CooldownRemaining = cooldownRemaining;
        }
    }

    /// <summary>
    /// #1760 W14-D: the six turret payloads of Ship Systems protocol revision 13 (#1760 W15-A reshaped the shot result),
    /// encoded and decoded over a struct writer or reader (generic, so nothing boxes or allocates). A decode is false on a
    /// short payload or any field a receiver must not index or apply: a side byte that names no gun
    /// (<see cref="TurretSides.IsValid(byte)"/>), an unknown op, a bool byte other than 0 or 1, a reason or hit kind out of
    /// range, a float, double or vector that is not finite in a host message, or a shell flight time out of range. The
    /// operator's own aim and shot-hint floats pass through: <see cref="ShipTurretAuthority"/> judges them (a non-finite aim
    /// is not stored; a shot with a non-finite hint is judged from the stored aim). A Vector3 is three floats; a double is
    /// its IEEE 754 bits as one ulong. Free of Unity calls (<see cref="Vector3"/> only passes through), so the regression
    /// suites link it (with <see cref="ShipTurretShell"/>, whose fuse bounds the flight time).
    /// </summary>
    internal static class TurretWire
    {
        internal const int OperatorRequestBytes = sizeof(byte) * 2;
        internal const int AimBytes = sizeof(byte) + sizeof(float) * 2;
        internal const int ShotRequestBytes = sizeof(byte) + sizeof(float) * 2;
        internal const int StateBytes = sizeof(ulong) * 2 + sizeof(byte) + sizeof(float) * 3 * TurretSides.Count;
        internal const int AimStateBytes = sizeof(byte) + sizeof(float) * 2;
        internal const int ShotResultBytes = sizeof(ulong) + sizeof(byte) * 4 + sizeof(float) * 3 * 4 + sizeof(ulong) + sizeof(float) * 2;

        internal static void Write<TW>(ref TW w, in TurretOperatorRequestWire message) where TW : struct, ITurretWireWriter
        {
            w.WriteByte((byte)message.Op);
            w.WriteByte((byte)message.Side);
        }

        /// <summary>A Release reads with Side Port whatever its side byte; a Claim or Select needs a side that names a gun.</summary>
        internal static bool TryRead<TR>(ref TR r, out TurretOperatorRequestWire message) where TR : struct, ITurretWireReader
        {
            message = default;
            if (!r.TryReadByte(out byte op) || !r.TryReadByte(out byte side))
                return false;

            if (op == (byte)TurretOperatorOp.Release)
            {
                message = new TurretOperatorRequestWire(TurretOperatorOp.Release, TurretSide.Port);
                return true;
            }

            if ((op != (byte)TurretOperatorOp.Claim && op != (byte)TurretOperatorOp.Select) || !TurretSides.IsValid(side))
                return false;

            message = new TurretOperatorRequestWire((TurretOperatorOp)op, (TurretSide)side);
            return true;
        }

        internal static void Write<TW>(ref TW w, in TurretAimWire message) where TW : struct, ITurretWireWriter
        {
            WriteSideAim(ref w, message.Side, message.Yaw, message.Pitch);
        }

        /// <summary>The side must name a gun; the floats pass through to the authority.</summary>
        internal static bool TryRead<TR>(ref TR r, out TurretAimWire message) where TR : struct, ITurretWireReader
        {
            message = default;
            if (!TryReadSide(ref r, out TurretSide side) || !r.TryReadFloat(out float yaw) || !r.TryReadFloat(out float pitch))
                return false;

            message = new TurretAimWire(side, yaw, pitch);
            return true;
        }

        internal static void Write<TW>(ref TW w, in TurretShotRequestWire message) where TW : struct, ITurretWireWriter
        {
            WriteSideAim(ref w, message.Side, message.YawHint, message.PitchHint);
        }

        /// <summary>The side must name a gun; the hints pass through to the authority.</summary>
        internal static bool TryRead<TR>(ref TR r, out TurretShotRequestWire message) where TR : struct, ITurretWireReader
        {
            message = default;
            if (!TryReadSide(ref r, out TurretSide side) || !r.TryReadFloat(out float yawHint) || !r.TryReadFloat(out float pitchHint))
                return false;

            message = new TurretShotRequestWire(side, yawHint, pitchHint);
            return true;
        }

        internal static void Write<TW>(ref TW w, in TurretStateWire message) where TW : struct, ITurretWireWriter
        {
            w.WriteULong(message.OperatorClientId);
            w.WriteByte((byte)message.SelectedSide);
            WriteGun(ref w, in message.Port);
            WriteGun(ref w, in message.Starboard);
            w.WriteULong(message.ReplyTo);
        }

        /// <summary>The selected side must name a gun and every gun float must be finite.</summary>
        internal static bool TryRead<TR>(ref TR r, out TurretStateWire message) where TR : struct, ITurretWireReader
        {
            message = default;
            if (!r.TryReadULong(out ulong operatorClientId)
                || !TryReadSide(ref r, out TurretSide selectedSide)
                || !TryReadGun(ref r, out TurretGunWire port)
                || !TryReadGun(ref r, out TurretGunWire starboard)
                || !r.TryReadULong(out ulong replyTo))
                return false;

            message = new TurretStateWire(operatorClientId, selectedSide, in port, in starboard, replyTo);
            return true;
        }

        internal static void Write<TW>(ref TW w, in TurretAimStateWire message) where TW : struct, ITurretWireWriter
        {
            WriteSideAim(ref w, message.Side, message.Yaw, message.Pitch);
        }

        /// <summary>The side must name a gun and both angles must be finite.</summary>
        internal static bool TryRead<TR>(ref TR r, out TurretAimStateWire message) where TR : struct, ITurretWireReader
        {
            message = default;
            if (!TryReadSide(ref r, out TurretSide side) || !TryReadFinite(ref r, out float yaw) || !TryReadFinite(ref r, out float pitch))
                return false;

            message = new TurretAimStateWire(side, yaw, pitch);
            return true;
        }

        internal static void Write<TW>(ref TW w, in TurretShotResultWire message) where TW : struct, ITurretWireWriter
        {
            w.WriteULong(message.Requester);
            w.WriteByte((byte)message.Side);
            w.WriteByte(message.Accepted ? (byte)1 : (byte)0);
            w.WriteByte((byte)message.Reason);
            w.WriteByte((byte)message.HitKind);
            WriteVector(ref w, message.Origin);
            WriteVector(ref w, message.Direction);
            w.WriteULong(unchecked((ulong)BitConverter.DoubleToInt64Bits(message.LaunchServerTime)));
            w.WriteFloat(message.FlightSeconds);
            WriteVector(ref w, message.BurstPoint);
            WriteVector(ref w, message.BurstNormal);
            w.WriteFloat(message.CooldownRemaining);
        }

        /// <summary>
        /// The side must name a gun, the accepted byte be 0 or 1, the reason at most <see cref="ShipTurretShotReason.SideNotSelected"/>,
        /// the hit kind at most <see cref="ShipTurretHitKind.Enemy"/>, the launch time finite, the flight time finite and within
        /// 0 to <see cref="ShipTurretShell.MaxFlightSeconds"/>, and every vector and the cooldown finite.
        /// </summary>
        internal static bool TryRead<TR>(ref TR r, out TurretShotResultWire message) where TR : struct, ITurretWireReader
        {
            message = default;
            if (!r.TryReadULong(out ulong requester)
                || !TryReadSide(ref r, out TurretSide side)
                || !r.TryReadByte(out byte accepted)
                || !r.TryReadByte(out byte reason)
                || !r.TryReadByte(out byte hitKind)
                || !TryReadVector(ref r, out Vector3 origin)
                || !TryReadVector(ref r, out Vector3 direction)
                || !r.TryReadULong(out ulong launchBits)
                || !TryReadFinite(ref r, out float flightSeconds)
                || !TryReadVector(ref r, out Vector3 burstPoint)
                || !TryReadVector(ref r, out Vector3 burstNormal)
                || !TryReadFinite(ref r, out float cooldownRemaining))
                return false;

            if (accepted > 1 || reason > (byte)ShipTurretShotReason.SideNotSelected || hitKind > (byte)ShipTurretHitKind.Enemy)
                return false;

            double launchServerTime = BitConverter.Int64BitsToDouble(unchecked((long)launchBits));
            if (double.IsNaN(launchServerTime) || double.IsInfinity(launchServerTime)
                || flightSeconds < 0f || flightSeconds > ShipTurretShell.MaxFlightSeconds)
                return false;

            message = new TurretShotResultWire(
                requester, side, accepted == 1, (ShipTurretShotReason)reason, (ShipTurretHitKind)hitKind,
                origin, direction, launchServerTime, flightSeconds, burstPoint, burstNormal, cooldownRemaining);
            return true;
        }

        private static void WriteSideAim<TW>(ref TW w, TurretSide side, float yaw, float pitch) where TW : struct, ITurretWireWriter
        {
            w.WriteByte((byte)side);
            w.WriteFloat(yaw);
            w.WriteFloat(pitch);
        }

        private static void WriteGun<TW>(ref TW w, in TurretGunWire gun) where TW : struct, ITurretWireWriter
        {
            w.WriteFloat(gun.Yaw);
            w.WriteFloat(gun.Pitch);
            w.WriteFloat(gun.CooldownRemaining);
        }

        private static bool TryReadGun<TR>(ref TR r, out TurretGunWire gun) where TR : struct, ITurretWireReader
        {
            gun = default;
            if (!TryReadFinite(ref r, out float yaw)
                || !TryReadFinite(ref r, out float pitch)
                || !TryReadFinite(ref r, out float cooldownRemaining))
                return false;

            gun = new TurretGunWire(yaw, pitch, cooldownRemaining);
            return true;
        }

        private static void WriteVector<TW>(ref TW w, Vector3 value) where TW : struct, ITurretWireWriter
        {
            w.WriteFloat(value.x);
            w.WriteFloat(value.y);
            w.WriteFloat(value.z);
        }

        private static bool TryReadVector<TR>(ref TR r, out Vector3 value) where TR : struct, ITurretWireReader
        {
            value = default;
            if (!TryReadFinite(ref r, out float x) || !TryReadFinite(ref r, out float y) || !TryReadFinite(ref r, out float z))
                return false;

            value = new Vector3(x, y, z);
            return true;
        }

        private static bool TryReadSide<TR>(ref TR r, out TurretSide side) where TR : struct, ITurretWireReader
        {
            side = TurretSide.Port;
            if (!r.TryReadByte(out byte wire) || !TurretSides.IsValid(wire))
                return false;

            side = (TurretSide)wire;
            return true;
        }

        private static bool TryReadFinite<TR>(ref TR r, out float value) where TR : struct, ITurretWireReader
        {
            return r.TryReadFloat(out value) && !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
