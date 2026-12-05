using System;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// One wall gun's mount in ship-local metres and degrees: the turret prefab's root (the wall plate's back-face centre,
    /// flush on the hull) stands at (<see cref="X"/>, <see cref="Y"/>, <see cref="Z"/>) under the ship root, turned
    /// <see cref="YawDeg"/> about the ship's up axis so the root's +Z points out of the hull.
    /// </summary>
    internal readonly struct TurretWallPose
    {
        internal readonly float X, Y, Z;
        internal readonly float YawDeg;

        internal TurretWallPose(float x, float y, float z, float yawDeg)
        {
            X = x;
            Y = y;
            Z = z;
            YawDeg = yawDeg;
        }
    }

    /// <summary>One solid box of a gun's wall bracket, in the turret model root's local metres.</summary>
    internal readonly struct TurretBracketBox
    {
        /// <summary>The collider child is named <c>ColliderProxy_Bracket</c> + Name.</summary>
        internal readonly string Name;

        internal readonly float CenterX, CenterY, CenterZ;
        internal readonly float SizeX, SizeY, SizeZ;

        internal TurretBracketBox(string name, float cx, float cy, float cz, float sx, float sy, float sz)
        {
            Name = name;
            CenterX = cx;
            CenterY = cy;
            CenterZ = cz;
            SizeX = sx;
            SizeY = sy;
            SizeZ = sz;
        }
    }

    /// <summary>
    /// One raised pitch floor: on <see cref="Layout"/>, <see cref="Side"/>'s gun may not pitch below <see cref="MinPitchDeg"/>
    /// while its clamped yaw is above <see cref="YawAboveDeg"/> and at most <see cref="YawUpToDeg"/>.
    /// </summary>
    internal readonly struct TurretPitchFloor
    {
        internal readonly TurretSide Side;
        internal readonly ShipLayoutType Layout;
        internal readonly float YawAboveDeg, YawUpToDeg;
        internal readonly float MinPitchDeg;

        internal TurretPitchFloor(TurretSide side, ShipLayoutType layout, float yawAboveDeg, float yawUpToDeg, float minPitchDeg)
        {
            Side = side;
            Layout = layout;
            YawAboveDeg = yawAboveDeg;
            YawUpToDeg = yawUpToDeg;
            MinPitchDeg = minPitchDeg;
        }
    }

    /// <summary>
    /// #1760 W14-D: the TURRET refit's two wall guns, and every number the wall-bracket art may move, in one table: the
    /// mount pose per gun and layout, the yaw limits, the pitch floors, the yaw pivot's offset from the mount and the
    /// bracket's collision boxes. Ship-local frame = the ship root the mounts hang under: bow +X, port +Z, starboard -Z. A
    /// mount's yaw 0 looks along +Z; each gun's aim yaw is relative to its mount, 0 straight out of its wall, positive turning
    /// toward the bow on the port gun and toward the stern on the starboard gun (its mount is turned 180). Free of Unity
    /// calls, so the regression suites link it.
    /// </summary>
    internal static class TurretWallMount
    {
        // #1760 W14-F: the root is the wall plate on the hull face, and the pitch pivot sits 0.64 above it, so both roots
        // keep W14-E's pitch-pivot height 3.30. Z is the hull face (PortZ, StarboardZ).
        // P16 on the port wall.
        private const float PortX = 7.00f;
        private const float PortY = 2.66f;
        private const float PortYawDeg = 0f;

        // S7 on the starboard wall, mirroring P16 across the ship and turned to look out of its wall. The battery is not in
        // this gun's sight (Lawson's call); neither gun covers it.
        private const float StarboardX = 7.00f;
        private const float StarboardY = 2.66f;
        private const float StarboardYawDeg = 180f;

        /// <summary>Port aim yaw limit either side of straight out.</summary>
        internal const float PortYawLimitDeg = 90f;

        /// <summary>Starboard aim yaw limit either side of straight out.</summary>
        internal const float StarboardYawLimitDeg = 95f;

        /// <summary>The bracket's yaw pivot above the mount root (W14-F); the stand-in's YawPivot and the bearing post's top.</summary>
        internal const float YawPivotHeightMetres = 0.42f;

        /// <summary>The bracket's yaw axis out from the hull face (W14-F); the stand-in's YawPivot and the bearing post's axis.</summary>
        internal const float YawPivotOutMetres = 0.60f;

        /// <summary>
        /// The wall bracket's solid boxes on the model root (root-local, the root has unit scale), from the part bounds in
        /// docs/assets/32-ship-turret-asset.md, Mount point: the hull plate; the knee arm, collar, bearing cap and seat as one
        /// box up to the yaw pivot; the bearing post on the yaw axis; and the bounds of the 45-degree brace under the arm (a
        /// solid 0.18 x 0.40 x 0.40 m gusset below Y 0.15). The yaw ring, housing and barrels have their own proxies under the
        /// pivots.
        /// </summary>
        internal static readonly TurretBracketBox[] BracketBoxes =
        {
            new TurretBracketBox("Plate", 0f, 0f, 0.0175f, 0.60f, 0.72f, 0.035f),
            new TurretBracketBox("Arm", 0f, 0.285f, 0.4175f, 0.40f, 0.27f, 0.765f),
            new TurretBracketBox("Post", 0f, 0.22f, YawPivotOutMetres, 0.15f, 0.40f, 0.15f),
            new TurretBracketBox("Brace", 0f, -0.05f, 0.2325f, 0.18f, 0.40f, 0.395f),
        };

        /// <summary>
        /// Pitch floors above <see cref="ShipTurretAuthority.PitchMinDeg"/>, per gun, layout and yaw band; the highest matching
        /// entry wins. #1760 W14-F risk 2: on Wider, SideMachineryLeft (top at ship-local Y 2.37, outboard face Z -2.13) meets
        /// the port gun's Barrels proxy at pitch -46/-45 for yaw +77..+90. A Pilot SweepClearance(0, 1) at root Z -2.78 found
        /// -44 and above clear at every yaw (12942 allowed poses, no contact), so -40 above +75 keeps a 4 degree margin.
        /// WiderAndTwoStory's port sweep (13032 poses) had no contact. The starboard gun has no entry yet.
        /// </summary>
        internal static readonly TurretPitchFloor[] PitchFloors =
        {
            new TurretPitchFloor(TurretSide.Port, ShipLayoutType.Wider, 75f, float.PositiveInfinity, -40f),
        };

        /// <summary>The mount of <paramref name="side"/> on <paramref name="layout"/>; an undefined layout reads as Vanilla.</summary>
        internal static TurretWallPose Get(TurretSide side, ShipLayoutType layout)
        {
            return side == TurretSide.Starboard
                ? new TurretWallPose(StarboardX, StarboardY, StarboardZ(layout), StarboardYawDeg)
                : new TurretWallPose(PortX, PortY, PortZ(layout), PortYawDeg);
        }

        /// <summary>How far, in degrees, <paramref name="side"/> turns either side of straight out of its wall.</summary>
        internal static float YawLimitDeg(TurretSide side)
        {
            return side == TurretSide.Starboard ? StarboardYawLimitDeg : PortYawLimitDeg;
        }

        /// <summary>Clamps a mount-relative yaw into ±<see cref="YawLimitDeg"/> of <paramref name="side"/>; NaN reads as 0 (straight out).</summary>
        internal static float ClampYaw(TurretSide side, float yawDeg)
        {
            if (float.IsNaN(yawDeg))
                return 0f;

            float limit = YawLimitDeg(side);
            return Math.Max(-limit, Math.Min(limit, yawDeg));
        }

        /// <summary>
        /// The lowest pitch of <paramref name="side"/> on <paramref name="layout"/> at the clamped yaw <paramref name="yawDeg"/>:
        /// <see cref="ShipTurretAuthority.PitchMinDeg"/> unless a <see cref="PitchFloors"/> entry raises it. An undefined layout
        /// reads as Vanilla.
        /// </summary>
        internal static float PitchMinDeg(TurretSide side, ShipLayoutType layout, float yawDeg)
        {
            ShipLayoutType known = KnownOrVanilla(layout);
            float floor = ShipTurretAuthority.PitchMinDeg;
            for (int i = 0; i < PitchFloors.Length; i++)
            {
                TurretPitchFloor entry = PitchFloors[i];
                if (entry.Side == side && entry.Layout == known && yawDeg > entry.YawAboveDeg && yawDeg <= entry.YawUpToDeg)
                    floor = Math.Max(floor, entry.MinPitchDeg);
            }

            return floor;
        }

        /// <summary>
        /// The one aim clamp every peer applies (host authority, client mirror, console look, local prediction): yaw through
        /// <see cref="ClampYaw"/>, then pitch into [<see cref="PitchMinDeg"/> at that yaw, <see cref="ShipTurretAuthority.PitchMaxDeg"/>].
        /// A NaN pitch stays NaN; callers refuse non-finite aims first.
        /// </summary>
        internal static void ClampAim(TurretSide side, ShipLayoutType layout, float yawDeg, float pitchDeg, out float yaw, out float pitch)
        {
            yaw = ClampYaw(side, yawDeg);
            pitch = Math.Max(PitchMinDeg(side, layout, yaw), Math.Min(ShipTurretAuthority.PitchMaxDeg, pitchDeg));
        }

        // The hull face each gun's plate sits on, every value measured in the Pilot (lc_los across ship X 6.5..7.5 and Y
        // 2.17..3.47, the ship root at world (1.2715, 0.2784, -7.50) on every layout). On Wider the port face stays at -2.78:
        // SideMachineryLeft, a box from the hull out to Z -2.13 (top Y 2.37, X 6.9..7.5+), sits outboard of it, and the plate's
        // bottom edge (Y 2.30) overlaps its top by 7 cm over X 6.9..7.3 (accepted look; the brace clears it by 4 cm). On
        // TwoStory and WiderAndTwoStory the hull's WallOut collider has a gap at X ~5.2..7.3 at the guns' height on both
        // sides; a Clip collider on another layer fills it in the same face plane, and the wall looks solid from outside.
        private static float PortZ(ShipLayoutType layout)
        {
            switch (layout)
            {
                case ShipLayoutType.Wider: return -2.78f;
                case ShipLayoutType.TwoStory: return -0.78f;
                case ShipLayoutType.WiderAndTwoStory: return 2.22f;
                default: return -2.78f;
            }
        }

        private static float StarboardZ(ShipLayoutType layout)
        {
            switch (layout)
            {
                case ShipLayoutType.Wider: return -10.51f;
                case ShipLayoutType.TwoStory: return -10.51f;
                case ShipLayoutType.WiderAndTwoStory: return -15.51f;
                default: return -10.51f;
            }
        }

        private static ShipLayoutType KnownOrVanilla(ShipLayoutType layout)
        {
            switch (layout)
            {
                case ShipLayoutType.Wider:
                case ShipLayoutType.TwoStory:
                case ShipLayoutType.WiderAndTwoStory:
                    return layout;
                default:
                    return ShipLayoutType.Vanilla;
            }
        }
    }
}
