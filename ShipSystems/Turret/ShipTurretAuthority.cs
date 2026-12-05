using System;
using Y4NGZCompany.ShipSystems.Layout;
using Vector3 = UnityEngine.Vector3;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>Why the host accepted or refused one turret shot. Wire value: one byte.</summary>
    public enum ShipTurretShotReason : byte
    {
        Accepted = 0,
        NotOperator = 1,
        NotUnlocked = 2,
        NotSpawned = 3,
        OperatorDead = 4,
        NoConsole = 5,
        OutOfReach = 6,
        InOrbit = 7,
        PowerOffline = 8,
        EmergencyProtocol = 9,
        CoolingDown = 10,
        /// <summary>#1760 W14-D: the shot names a gun that is not the operator's selected one (or no gun).</summary>
        SideNotSelected = 11,
    }

    /// <summary>What an accepted turret shot struck. Wire value: one byte.</summary>
    public enum ShipTurretHitKind : byte
    {
        None = 0,
        World = 1,
        Enemy = 2,
    }

    /// <summary>Why the host accepted or refused one operator claim.</summary>
    internal enum TurretClaimReason : byte
    {
        Accepted = 0,
        NotUnlocked = 1,
        NotSpawned = 2,
        OperatorDead = 3,
        Occupied = 4,
        NoConsole = 5,
        OutOfReach = 6,
        /// <summary>#1760 W14-D: the claim named no gun as its first selection.</summary>
        InvalidSide = 7,
    }

    /// <summary>The host's view of the ship at the moment of a request.</summary>
    internal struct TurretShipFacts
    {
        public int Level;
        public bool Spawned;
        public bool PowerOnline;
        public bool Emergency;
        public bool InShipPhase;
    }

    /// <summary>The host's view of the requesting player, resolved from the transport sender id.</summary>
    internal struct TurretSenderFacts
    {
        public bool Alive;
        public bool HasConsole;
        public float ConsoleDistance;
    }

    /// <summary>The host's config values for one request.</summary>
    internal struct TurretSettings
    {
        public float CooldownSeconds;
        public float ReachMetres;
    }

    /// <summary>The host's muzzles: the shot ray of one gun for an aim, false when that gun is gone.</summary>
    internal interface ITurretMuzzle
    {
        bool TryGetRay(TurretSide side, float yawDeg, float pitchDeg, out Vector3 origin, out Vector3 direction);
    }

    /// <summary>One <see cref="ShipTurretAuthority.TryShoot"/> verdict; the ray is meaningful only when accepted.</summary>
    internal readonly struct TurretShotOutcome
    {
        public readonly ShipTurretShotReason Reason;
        public readonly Vector3 Origin;
        public readonly Vector3 Direction;

        public TurretShotOutcome(ShipTurretShotReason reason, Vector3 origin, Vector3 direction)
        {
            Reason = reason;
            Origin = origin;
            Direction = direction;
        }

        public static TurretShotOutcome Refused(ShipTurretShotReason reason)
        {
            return new TurretShotOutcome(reason, default, default);
        }
    }

    /// <summary>
    /// #1560 the TURRET refit's host rules; #1760 W14-D two wall guns behind one lease: who operates, which gun the
    /// operator has selected, where each gun aims and when each may fire. One instance lives on the host; clients never
    /// call its mutators and mirror its state from <c>TurretState</c>. Free of Unity calls (<see cref="Vector3"/> only
    /// passes through), so the regression suites link it with a Vector3 stub.
    ///
    /// <para>Aim is degrees per gun, relative to its mount, through <see cref="TurretWallMount.ClampAim"/> for the
    /// <see cref="MountedLayout"/>: yaw is clamped into ±<see cref="TurretWallMount.YawLimitDeg"/> of its side (no wrap);
    /// pitch is elevation, positive up, clamped into [<see cref="TurretWallMount.PitchMinDeg"/> at that yaw,
    /// <see cref="PitchMaxDeg"/>]. Only the selected gun takes aim and shots.</para>
    /// </summary>
    internal sealed class ShipTurretAuthority
    {
        public const ulong NoOperator = ulong.MaxValue;
        // #1760 W13-S7: below about -46.5 the gun housing meets the yaw ring (offline mesh check). The lowest pitch anywhere;
        // TurretWallMount.PitchFloors raise it for some guns, layouts and yaws.
        public const float PitchMinDeg = -46f;
        public const float PitchMaxDeg = 25f;

        /// <summary>Metres beyond Console Reach an operator may drift before the host releases them.</summary>
        public const float ReleaseSlackMetres = 1f;

        // Per gun, indexed by TurretSide.
        private readonly float[] _yaw = new float[TurretSides.Count];
        private readonly float[] _pitch = new float[TurretSides.Count];
        private readonly float[] _nextShotAt = new float[TurretSides.Count];

        /// <summary>The claimed operator's transport client id; <see cref="NoOperator"/> when none.</summary>
        public ulong OperatorClientId { get; private set; } = NoOperator;

        /// <summary>The gun the operator aims and fires: set by a claim and by <see cref="TrySelect"/>; Port after a reset.</summary>
        public TurretSide SelectedSide { get; private set; } = TurretSide.Port;

        /// <summary>
        /// #1760 W14-D: the layout both guns stand on, whose pitch floors every aim is clamped to. The mounts' own fact, set by
        /// each peer's refit pass (<see cref="SetMountedLayout"/>); <see cref="Reset"/> keeps it, as the mounts outlive a session.
        /// </summary>
        public ShipLayoutType MountedLayout { get; private set; } = ShipLayoutType.Vanilla;

        /// <summary>Authoritative yaw of <paramref name="side"/>, clamped; 0 for an undefined side.</summary>
        public float Yaw(TurretSide side)
        {
            return TurretSides.IsValid(side) ? _yaw[(int)side] : 0f;
        }

        /// <summary>Authoritative pitch of <paramref name="side"/>, clamped; 0 for an undefined side.</summary>
        public float Pitch(TurretSide side)
        {
            return TurretSides.IsValid(side) ? _pitch[(int)side] : 0f;
        }

        /// <summary>Host clock (realtime seconds) from which <paramref name="side"/> may fire again; 0 for an undefined side.</summary>
        public float NextShotAt(TurretSide side)
        {
            return TurretSides.IsValid(side) ? _nextShotAt[(int)side] : 0f;
        }

        /// <summary>
        /// The guns now stand on <paramref name="layout"/>'s mounts: both stored aims are re-clamped for it. True when either
        /// gun's stored aim moved (the host then replicates it).
        /// </summary>
        public bool SetMountedLayout(ShipLayoutType layout)
        {
            MountedLayout = layout;
            bool moved = false;
            for (int i = 0; i < TurretSides.Count; i++)
            {
                TurretWallMount.ClampAim((TurretSide)i, layout, _yaw[i], _pitch[i], out float yaw, out float pitch);
                moved |= yaw != _yaw[i] || pitch != _pitch[i];
                _yaw[i] = yaw;
                _pitch[i] = pitch;
            }

            return moved;
        }

        public float CooldownRemaining(TurretSide side, float now)
        {
            return Math.Max(0f, NextShotAt(side) - now);
        }

        /// <summary>
        /// Claims are allowed in orbit and with power offline; only firing needs them. An accepted claim also selects
        /// <paramref name="side"/>, the claimant's first gun.
        /// </summary>
        public TurretClaimReason TryClaim(ulong sender, in TurretShipFacts ship, in TurretSenderFacts who, float reachMetres, TurretSide side)
        {
            if (ship.Level < 1)
                return TurretClaimReason.NotUnlocked;
            if (!ship.Spawned)
                return TurretClaimReason.NotSpawned;
            if (!who.Alive)
                return TurretClaimReason.OperatorDead;
            if (OperatorClientId != NoOperator && OperatorClientId != sender)
                return TurretClaimReason.Occupied;
            if (!who.HasConsole)
                return TurretClaimReason.NoConsole;
            if (who.ConsoleDistance > reachMetres)
                return TurretClaimReason.OutOfReach;
            if (!TurretSides.IsValid(side))
                return TurretClaimReason.InvalidSide;

            OperatorClientId = sender;
            SelectedSide = side;
            return TurretClaimReason.Accepted;
        }

        /// <summary>Only the current operator can release; true when it was released. The selection stays for the next claim to replace.</summary>
        public bool TryRelease(ulong sender)
        {
            if (OperatorClientId == NoOperator || sender != OperatorClientId)
                return false;

            OperatorClientId = NoOperator;
            return true;
        }

        /// <summary>Host lifecycle release; true when someone was released.</summary>
        public bool ForceRelease()
        {
            if (OperatorClientId == NoOperator)
                return false;

            OperatorClientId = NoOperator;
            return true;
        }

        /// <summary>
        /// Host lifecycle: the operator is dead, has no console, or has walked more than
        /// <see cref="ReleaseSlackMetres"/> past <paramref name="reachMetres"/>. Claims and shots
        /// keep the strict reach; only this auto-release gets the slack.
        /// </summary>
        public static bool ShouldRelease(in TurretSenderFacts operatorFacts, float reachMetres)
        {
            if (!operatorFacts.Alive)
                return true;
            if (!operatorFacts.HasConsole)
                return true;
            return operatorFacts.ConsoleDistance > reachMetres + ReleaseSlackMetres;
        }

        /// <summary>The operator picks the gun it aims and fires; true when stored (also when it was already selected).</summary>
        public bool TrySelect(ulong sender, TurretSide side)
        {
            if (OperatorClientId == NoOperator || sender != OperatorClientId)
                return false;
            if (!TurretSides.IsValid(side))
                return false;

            SelectedSide = side;
            return true;
        }

        /// <summary>Stores the operator's aim for the selected gun, clamped for that gun; true when stored.</summary>
        public bool TryApplyAim(ulong sender, TurretSide side, float yawDeg, float pitchDeg)
        {
            if (OperatorClientId == NoOperator || sender != OperatorClientId)
                return false;
            // SelectedSide is always a gun, so this also refuses every undefined side.
            if (side != SelectedSide)
                return false;
            if (!IsFinite(yawDeg) || !IsFinite(pitchDeg))
                return false;

            TurretWallMount.ClampAim(side, MountedLayout, yawDeg, pitchDeg, out _yaw[(int)side], out _pitch[(int)side]);
            return true;
        }

        /// <summary>
        /// Host debug only (the Pilot's turret proof): aims <paramref name="side"/> while nobody holds the lease, clamped as an
        /// operator's aim; false while someone operates, for an undefined side or a value that is not finite. No message
        /// reaches it.
        /// </summary>
        public bool TryDebugAim(TurretSide side, float yawDeg, float pitchDeg)
        {
            if (OperatorClientId != NoOperator || !TurretSides.IsValid(side))
                return false;
            if (!IsFinite(yawDeg) || !IsFinite(pitchDeg))
                return false;

            TurretWallMount.ClampAim(side, MountedLayout, yawDeg, pitchDeg, out _yaw[(int)side], out _pitch[(int)side]);
            return true;
        }

        /// <summary>The verdict a shot by <paramref name="sender"/> from <paramref name="side"/> would get now; changes nothing.</summary>
        public ShipTurretShotReason EvaluateShot(ulong sender, TurretSide side, in TurretShipFacts ship, in TurretSenderFacts who, TurretSettings s, float now)
        {
            if (OperatorClientId == NoOperator || sender != OperatorClientId)
                return ShipTurretShotReason.NotOperator;
            // SelectedSide is always a gun, so this also refuses every undefined side before it indexes anything.
            if (side != SelectedSide)
                return ShipTurretShotReason.SideNotSelected;
            if (ship.Level < 1)
                return ShipTurretShotReason.NotUnlocked;
            if (!ship.Spawned)
                return ShipTurretShotReason.NotSpawned;
            if (!who.Alive)
                return ShipTurretShotReason.OperatorDead;
            if (!who.HasConsole)
                return ShipTurretShotReason.NoConsole;
            if (who.ConsoleDistance > s.ReachMetres)
                return ShipTurretShotReason.OutOfReach;
            if (ship.InShipPhase)
                return ShipTurretShotReason.InOrbit;
            if (!ship.PowerOnline)
                return ShipTurretShotReason.PowerOffline;
            if (ship.Emergency)
                return ShipTurretShotReason.EmergencyProtocol;
            if (now < _nextShotAt[(int)side])
                return ShipTurretShotReason.CoolingDown;
            return ShipTurretShotReason.Accepted;
        }

        /// <summary>
        /// The aim hint is applied exactly like an aim message, then the shot is judged; the ray comes from that gun's
        /// stored aim, never the raw hint. That gun's cooldown starts only on acceptance; the other gun's is untouched.
        /// </summary>
        public TurretShotOutcome TryShoot(
            ulong sender,
            TurretSide side,
            float yawHint,
            float pitchHint,
            in TurretShipFacts ship,
            in TurretSenderFacts who,
            TurretSettings s,
            float now,
            ITurretMuzzle muzzle)
        {
            TryApplyAim(sender, side, yawHint, pitchHint);

            ShipTurretShotReason reason = EvaluateShot(sender, side, in ship, in who, s, now);
            if (reason != ShipTurretShotReason.Accepted)
                return TurretShotOutcome.Refused(reason);

            int index = (int)side;
            if (muzzle == null || !muzzle.TryGetRay(side, _yaw[index], _pitch[index], out Vector3 origin, out Vector3 direction))
                return TurretShotOutcome.Refused(ShipTurretShotReason.NotSpawned);

            _nextShotAt[index] = now + s.CooldownSeconds;
            return new TurretShotOutcome(ShipTurretShotReason.Accepted, origin, direction);
        }

        /// <summary>Session reset: no operator, Port selected, both guns at aim (0, 0) with the cooldown ready; the mounted layout stays.</summary>
        public void Reset()
        {
            OperatorClientId = NoOperator;
            SelectedSide = TurretSide.Port;
            for (int i = 0; i < TurretSides.Count; i++)
            {
                _yaw[i] = 0f;
                _pitch[i] = 0f;
                _nextShotAt[i] = 0f;
            }
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
