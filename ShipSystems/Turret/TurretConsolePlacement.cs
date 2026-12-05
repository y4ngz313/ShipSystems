using System;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>The host's console decision for one probe.</summary>
    internal enum TurretConsoleSpawnAction
    {
        None,
        Spawn,
        Despawn,
        /// <summary>Place the console the host placed at the layout default again: vanilla zeroed its saved pose.</summary>
        Repose,
    }

    internal enum TurretConsolePoseSource
    {
        Default,
        Saved,
    }

    /// <summary>The host's answer when it re-resolves the layout default of a placed console.</summary>
    internal enum TurretConsoleDefaultFollow
    {
        /// <summary>The default has not moved.</summary>
        Unchanged,
        /// <summary>The default moved and the console is elsewhere: record the new default, leave the console.</summary>
        Adopt,
        /// <summary>The default moved and the console is held at the previous one: place it at the new default.</summary>
        Follow,
    }

    /// <summary>
    /// One layout's default console mount: a MonitorWall-local point and yaw (Transform.TransformPoint
    /// units), then a HangarShip-local shift for a layout that moves that stretch of wall.
    /// </summary>
    internal readonly struct TurretConsoleWallMount
    {
        internal readonly Vector3 WallLocalPosition;
        internal readonly float WallLocalYawDeg;
        internal readonly Vector3 ShipShift;

        internal TurretConsoleWallMount(Vector3 wallLocalPosition, float wallLocalYawDeg, Vector3 shipShift)
        {
            WallLocalPosition = wallLocalPosition;
            WallLocalYawDeg = wallLocalYawDeg;
            ShipShift = shipShift;
        }
    }

    /// <summary>A layout default's cheap inputs: the layout and its unsnapped mount pose in the ship frame.</summary>
    internal readonly struct TurretConsoleDefaultFrame
    {
        internal readonly ShipLayoutType Layout;
        internal readonly Vector3 UnsnappedLocal;
        internal readonly float UnsnappedYaw;

        internal TurretConsoleDefaultFrame(ShipLayoutType layout, Vector3 unsnappedLocal, float unsnappedYaw)
        {
            Layout = layout;
            UnsnappedLocal = unsnappedLocal;
            UnsnappedYaw = unsnappedYaw;
        }
    }

    /// <summary>One floor-probe hit's facts: its distance, whose collider it is and how far its normal faces ship up.</summary>
    internal readonly struct TurretConsoleFloorCandidate
    {
        internal readonly float Distance;
        internal readonly bool ShipOwned;
        internal readonly bool Furniture;
        internal readonly bool Self;
        internal readonly float NormalUp;

        internal TurretConsoleFloorCandidate(float distance, bool shipOwned, bool furniture, bool self, float normalUp)
        {
            Distance = distance;
            ShipOwned = shipOwned;
            Furniture = furniture;
            Self = self;
            NormalUp = normalUp;
        }
    }

    /// <summary>
    /// #1560 F9: the elevator (HangarShip, <c>StartOfRound.elevatorTransform</c>) as Unity reports it: its world
    /// position, the unit axes of its rotation (<c>Transform.right/up/forward</c>) and its lossy scale. The
    /// AutoParentToShip helpers (<see cref="TurretConsolePlacement.ToAutoParentOffset"/>) use the position and axes
    /// only; the scale is carried for the truth log.
    /// </summary>
    internal readonly struct TurretConsoleElevatorFrame
    {
        internal readonly Vector3 Position;
        internal readonly Vector3 Right;
        internal readonly Vector3 Up;
        internal readonly Vector3 Forward;
        internal readonly Vector3 LossyScale;

        internal TurretConsoleElevatorFrame(Vector3 position, Vector3 right, Vector3 up, Vector3 forward, Vector3 lossyScale)
        {
            Position = position;
            Right = right;
            Up = up;
            Forward = forward;
            LossyScale = lossyScale;
        }
    }

    /// <summary>
    /// #1560 F9: one peer's watch on the console's layout (<c>ShipLayoutManager.FixtureLayout</c> of
    /// <see cref="TurretConsolePlacement.DefaultFace"/>, #1904) for the layout-change re-level: the last layout seen,
    /// and an armed re-level with the physics clock at its edge.
    /// </summary>
    internal struct TurretConsoleLayoutWatch
    {
        internal bool Seen;
        internal ShipLayoutType Layout;
        internal bool Armed;
        internal float EdgeFixedTime;
    }

    /// <summary>
    /// #1560 S7a2: the console's pure placement rules. Poses are in the ship frame, +Y up: AutoParentToShip's
    /// frame of the elevator (its position and rotation, no scale; <see cref="ToAutoParentOffset"/>), the frame
    /// <c>positionOffset</c> is read in. Yaw is degrees about +Y with Unity's convention (yaw 0 faces +Z, 90 faces +X).
    /// </summary>
    internal static class TurretConsolePlacement
    {
        /// <summary>
        /// The hull face the console's default stands on (#1904): the -Z (Left) face beside the Terminal. A Wider hull
        /// that does not extend it (Right-only) keeps the Vanilla default.
        /// </summary>
        internal const HullFace DefaultFace = HullFace.Left;

        /// <summary>|normal.y| below this is a wall (the battery's wall test).</summary>
        internal const float WallNormalMaxUp = 0.5f;
        /// <summary>A restored pose may lean this far before it is not upright any more.</summary>
        internal const float UprightToleranceDeg = 1f;
        /// <summary>A face whose normal.up is at least this is floor (vanilla build mode's Angle(normal, up) &lt; 45).</summary>
        internal const float FloorNormalMinUp = 0.7071068f;
        /// <summary>
        /// A floor probe starts this far above the root (or the faced wall point), so a root saved at or just
        /// under the floor still finds its floor.
        /// </summary>
        internal const float LevelProbeRise = 0.5f;

        // F9: the default back plate at D29's screen height, MonitorWall-local units, from the offline sweep of
        // every renderer and solid collider in level3's HangarShip and the borrowed layout hulls (the console
        // box grown 0.05 m and the operator's body in front clear). Vanilla: the slanted back-wall panel left of
        // the Terminal, ship-local (3.475, 2.3833, -9.5625) yaw 20.96 over a -0.0367 floor, 0.11 m clear of the
        // posters (Plane.001) and 0.69 m of the Terminal. Panel C beside Cube.001, F6's spot, has AirFilterThing
        // across the whole console at 2.42 m.
        internal static readonly Vector3 PanelWallLocal = new Vector3(-4.8367f, -1.8173f, -3.6867f);
        internal const float PanelWallLocalYawDeg = 11.768f;
        /// <summary>
        /// Wider (a Wider hull extending the -Z face: Left-only or Both, #1904): the hull's back wall left of the
        /// Terminal runs 4.5 m further aft, so the console takes its slanted wall beside the Terminal, ship-local
        /// (4.4998, 2.488, -10.1129) yaw -61.86 over a 0.068 floor, 0.14 m clear of Plane.001Both, 0.42 m of
        /// ClipboardManual and 0.78 m of the Terminal (swept on ShipBoth).
        /// </summary>
        internal static readonly Vector3 WiderPanelWallLocal = new Vector3(-3.8851f, -1.7267f, -4.0153f);
        internal const float WiderPanelWallLocalYawDeg = -71.052f;
        /// <summary>
        /// WiderAndTwoStory: the 2-story mod's ShipInsideWider hull moves the Vanilla panel 5 m aft (0.27 m clear
        /// of its stairs). TwoStory's own ShipInside keeps the vanilla back wall, so TwoStory keeps the Vanilla mount.
        /// </summary>
        internal static readonly Vector3 WiderAndTwoStoryShipShift = new Vector3(0f, 0f, -5f);

        // The pre-F9 default (base 1aba81cb, F6): panel C beside Cube.001 on the MonitorWall for Vanilla and Wider,
        // 5 m aft for TwoStory and WiderAndTwoStory. Vanilla saved it like any placement, so an old save untouched at
        // it holds that X/Z, which sits in AirFilterThing at 2.42 m.
        private static readonly TurretConsoleWallMount LegacyPanelMount =
            new TurretConsoleWallMount(new Vector3(-0.845f, -2.665f, -3.408f), -9.19f, new Vector3(0f, 0f, 0f));
        private static readonly TurretConsoleWallMount LegacyTwoStoryPanelMount =
            new TurretConsoleWallMount(new Vector3(-0.845f, -2.665f, -3.408f), -9.19f, new Vector3(0f, 0f, -5f));
        /// <summary>A saved root this close (ship-frame X/Z) and turned this little from a pre-F9 default is at it.</summary>
        internal const float LegacyDefaultMetres = 0.05f;
        internal const float LegacyDefaultDegrees = 1f;

        /// <summary>The wall probe starts this far out from the unsnapped plate and runs this far back along -normal.</summary>
        internal const float WallProbeStandOff = 1f;
        internal const float WallProbeLength = 2.5f;

        // The battery's FollowMountIfHeld tolerances (ExternalBatteryStation.Furniture.cs): a default that moved
        // more than 1 mm / 0.1 degree is a layout change; a console within 1 cm / 0.5 degree of the previous
        // default is held there.
        internal const float DefaultChangeMetres = 0.001f;
        internal const float DefaultChangeDegrees = 0.1f;
        internal const float FollowDefaultMetres = 0.01f;
        internal const float FollowDefaultDegrees = 0.5f;

        private static readonly TurretConsoleWallMount PanelMount =
            new TurretConsoleWallMount(PanelWallLocal, PanelWallLocalYawDeg, new Vector3(0f, 0f, 0f));
        private static readonly TurretConsoleWallMount WiderPanelMount =
            new TurretConsoleWallMount(WiderPanelWallLocal, WiderPanelWallLocalYawDeg, new Vector3(0f, 0f, 0f));
        private static readonly TurretConsoleWallMount WiderAndTwoStoryPanelMount =
            new TurretConsoleWallMount(PanelWallLocal, PanelWallLocalYawDeg, WiderAndTwoStoryShipShift);

        /// <summary>The handle (placed position) sits on the Interact box centre: the wall offset vanilla applies on walls.</summary>
        internal static float WallOffset => TurretConsoleSpec.InteractCentre.z;

        /// <summary>
        /// The handle's height above a floor under vanilla's floor ghost (<c>placeable.yOffset</c>): it puts the
        /// root <see cref="TurretConsoleSpec.ScreenCentreHeight"/> above that floor.
        /// </summary>
        internal static float HandleYOffset => TurretConsoleSpec.ScreenCentreHeight + TurretConsoleSpec.InteractCentre.y;

        /// <summary>
        /// The host spawns a console once TURRET is unlocked and despawns it at level 0, only with the
        /// ship world ready. A client never acts: it adopts the host's object. The console the host placed is
        /// placed at the layout default again once vanilla zeroed its saved pose (<paramref name="savedPoseCleared"/>:
        /// a fired reset that kept TURRET, a challenge round's end), because a late joiner's unlockable sync skips
        /// a zero pose. That waits while the ship is leaving, the fired suck-out runs, the ship is not at rest or
        /// the host is placing the console: vanilla's PlaceShipObject reads world poses and ends the suck-out.
        /// </summary>
        internal static TurretConsoleSpawnAction ResolveSpawnAction(bool isHost, bool worldReady, bool unlocked, bool spawned,
            bool savedPoseCleared, bool shipLeaving, bool suckingOut, bool shipAtRest, bool locallyPlacing)
        {
            if (!isHost || !worldReady)
                return TurretConsoleSpawnAction.None;
            if (unlocked && !spawned)
                return TurretConsoleSpawnAction.Spawn;
            if (!unlocked && spawned)
                return TurretConsoleSpawnAction.Despawn;
            if (spawned && savedPoseCleared && !shipLeaving && !suckingOut && shipAtRest && !locallyPlacing)
                return TurretConsoleSpawnAction.Repose;
            return TurretConsoleSpawnAction.None;
        }

        /// <summary>
        /// The operator stand: straight under the anchor at the floor hit's height, or
        /// <see cref="TurretConsoleSpec.ScreenCentreHeight"/> below the anchor when the probe found no
        /// floor. It keeps the anchor's yaw.
        /// </summary>
        internal static void ProjectStand(Vector3 anchor, float anchorYawDeg, bool floorHit, float floorY,
            out Vector3 stand, out float standYawDeg)
        {
            float y = floorHit ? floorY : anchor.y - TurretConsoleSpec.ScreenCentreHeight;
            stand = new Vector3(anchor.x, y, anchor.z);
            standYawDeg = anchorYawDeg;
        }

        /// <summary>
        /// The layout's default mount, hierarchy-resolved from <c>ShipModels2b/MonitorWall</c> (no layout moves
        /// the wall itself). Vanilla and TwoStory keep the vanilla back-wall panel; Wider takes the extended hull's
        /// slanted wall beside the Terminal; WiderAndTwoStory shifts the panel 5 m aft with its hull. The layout is
        /// the console's fixture layout (<see cref="DefaultFace"/>, #1904). The borrowed hulls were swept offline
        /// from the installed mod bundles and are unverified in game.
        /// </summary>
        internal static TurretConsoleWallMount DefaultWallMount(ShipLayoutType layout)
        {
            switch (layout)
            {
                case ShipLayoutType.Wider:
                    return WiderPanelMount;
                case ShipLayoutType.WiderAndTwoStory:
                    return WiderAndTwoStoryPanelMount;
                default:
                    return PanelMount;
            }
        }

        /// <summary>
        /// The unsnapped default root pose in the ship frame: the wall's TransformPoint of the mount
        /// (uniform wall scale) plus the layout's ship shift, the wall's yaw plus the mount's.
        /// </summary>
        internal static void ComputeDefaultPose(Vector3 wallPosition, float wallYawDeg, float wallScale, TurretConsoleWallMount mount,
            out Vector3 rootPosition, out float rootYawDeg)
        {
            Vector3 offset = mount.WallLocalPosition;
            Vector3 rotated = RotateYaw(new Vector3(offset.x * wallScale, offset.y * wallScale, offset.z * wallScale), wallYawDeg);
            Vector3 shift = mount.ShipShift;
            rootPosition = new Vector3(wallPosition.x + rotated.x + shift.x, wallPosition.y + rotated.y + shift.y,
                wallPosition.z + rotated.z + shift.z);
            rootYawDeg = WrapDegrees(wallYawDeg + mount.WallLocalYawDeg);
        }

        /// <summary>
        /// The default's cheap inputs for <paramref name="layout"/>, the console's fixture layout the caller passes
        /// (<see cref="DefaultFace"/>'s, #1904): its <see cref="DefaultWallMount"/> on the given wall, unsnapped
        /// (<see cref="ComputeDefaultPose"/>).
        /// </summary>
        internal static TurretConsoleDefaultFrame ComputeDefaultFrame(ShipLayoutType layout, Vector3 wallPosition, float wallYawDeg, float wallScale)
        {
            TurretConsoleWallMount mount = DefaultWallMount(layout);
            ComputeDefaultPose(wallPosition, wallYawDeg, wallScale, mount, out Vector3 unsnapped, out float unsnappedYaw);
            return new TurretConsoleDefaultFrame(layout, unsnapped, unsnappedYaw);
        }

        /// <summary>
        /// Lands an unsnapped back plate on the real wall: a wall hit puts it on the hit point (its height
        /// unchanged) and turns the console out along the face's horizontal normal. A miss, or a hit that is
        /// not a wall (|normal.y| at or above <see cref="WallNormalMaxUp"/>), keeps the unsnapped pose.
        /// </summary>
        internal static bool SnapToWall(Vector3 unsnapped, float unsnappedYawDeg, bool wallHit, Vector3 wallPoint, Vector3 wallNormal,
            out Vector3 plate, out float plateYawDeg)
        {
            if (wallHit && IsWallNormal(wallNormal))
            {
                plate = new Vector3(wallPoint.x, unsnapped.y, wallPoint.z);
                plateYawDeg = YawOf(wallNormal);
                return true;
            }

            plate = unsnapped;
            plateYawDeg = unsnappedYawDeg;
            return false;
        }

        /// <summary>The floor probe's point: <see cref="TurretConsoleSpec.OperatorAnchorLocal"/> out from the plate.</summary>
        internal static Vector3 StandPoint(Vector3 plate, float plateYawDeg)
        {
            Vector3 offset = RotateYaw(new Vector3(0f, 0f, TurretConsoleSpec.OperatorAnchorLocal.z), plateYawDeg);
            return new Vector3(plate.x + offset.x, plate.y, plate.z + offset.z);
        }

        /// <summary>A root's ship-floor probe origin: its <see cref="StandPoint"/>, <see cref="LevelProbeRise"/> above the root.</summary>
        internal static Vector3 LevelProbeOrigin(Vector3 root, float rootYawDeg)
        {
            Vector3 stand = StandPoint(root, rootYawDeg);
            return new Vector3(stand.x, root.y + LevelProbeRise, stand.z);
        }

        /// <summary>
        /// The screen centre (root) height: <see cref="TurretConsoleSpec.ScreenCentreHeight"/> above a found ship
        /// floor, else <paramref name="fallbackRootY"/>, which is always the MonitorWall-derived root Y (the default
        /// frame's unsnapped Y), never another hit's.
        /// </summary>
        internal static float ScreenHeight(float fallbackRootY, bool floorHit, float floorY)
        {
            return floorHit ? floorY + TurretConsoleSpec.ScreenCentreHeight : fallbackRootY;
        }

        /// <summary>
        /// Build mode's mounted back plate: the faced wall point, its height replaced by
        /// <see cref="TurretConsoleSpec.ScreenCentreHeight"/> above the ship floor; where on the wall the camera
        /// looked never sets the height.
        /// </summary>
        internal static Vector3 MountOnWall(Vector3 facedLocal, float floorLocalY)
        {
            return new Vector3(facedLocal.x, floorLocalY + TurretConsoleSpec.ScreenCentreHeight, facedLocal.z);
        }

        /// <summary>
        /// A ship floor: a ship-owned face that is neither furniture nor the console itself and faces up at least
        /// <see cref="FloorNormalMinUp"/>.
        /// </summary>
        internal static bool IsShipFloor(TurretConsoleFloorCandidate candidate)
        {
            return candidate.ShipOwned && !candidate.Furniture && !candidate.Self && candidate.NormalUp >= FloorNormalMinUp;
        }

        /// <summary>The index of the nearest ship floor among the first <paramref name="count"/> candidates; -1 when none is.</summary>
        internal static int SelectShipFloor(TurretConsoleFloorCandidate[] candidates, int count)
        {
            int nearest = -1;
            for (int i = 0; i < count; i++)
            {
                if (!IsShipFloor(candidates[i]) || (nearest >= 0 && candidates[i].Distance >= candidates[nearest].Distance))
                    continue;

                nearest = i;
            }

            return nearest;
        }

        internal static bool IsWallNormal(Vector3 normal)
        {
            float length = (float)Math.Sqrt(normal.x * normal.x + normal.y * normal.y + normal.z * normal.z);
            return length > 1e-4f && Math.Abs(normal.y / length) < WallNormalMaxUp;
        }

        /// <summary>
        /// Vanilla's saved placement (the handle's world pose, zero when never moved) is restored only when
        /// it was moved, lies in the ship's inner room (build mode's own confirm rule) and stands upright.
        /// </summary>
        internal static TurretConsolePoseSource ResolvePoseSource(Vector3 placedPosition, Vector3 placedEuler, bool insideRoom)
        {
            bool moved = placedPosition != new Vector3(0f, 0f, 0f);
            bool upright = Math.Abs(WrapDegrees(placedEuler.x)) <= UprightToleranceDeg &&
                           Math.Abs(WrapDegrees(placedEuler.z)) <= UprightToleranceDeg;
            return moved && insideRoom && upright ? TurretConsolePoseSource.Saved : TurretConsolePoseSource.Default;
        }

        /// <summary>The handle's position for a root pose: the Interact box centre in the root frame.</summary>
        internal static Vector3 HandlePosition(Vector3 rootPosition, float rootYawDeg)
        {
            Vector3 offset = RotateYaw(TurretConsoleSpec.InteractCentre, rootYawDeg);
            return new Vector3(rootPosition.x + offset.x, rootPosition.y + offset.y, rootPosition.z + offset.z);
        }

        /// <summary>The root position for a handle (placed) position: the inverse of <see cref="HandlePosition"/>.</summary>
        internal static Vector3 RootFromHandle(Vector3 handle, float yawDeg)
        {
            Vector3 offset = RotateYaw(TurretConsoleSpec.InteractCentre, yawDeg);
            return new Vector3(handle.x - offset.x, handle.y - offset.y, handle.z - offset.z);
        }

        /// <summary>
        /// A layout change that moved the default takes a console still held at the previous default with it;
        /// a console a player put anywhere else stays, and only the new default is recorded. Root poses in
        /// the ship frame.
        /// </summary>
        internal static TurretConsoleDefaultFollow ResolveDefaultFollow(Vector3 heldRoot, float heldYawDeg,
            Vector3 previousDefault, float previousDefaultYawDeg, Vector3 newDefault, float newDefaultYawDeg)
        {
            if (!PoseDiffers(newDefault, newDefaultYawDeg, previousDefault, previousDefaultYawDeg, DefaultChangeMetres, DefaultChangeDegrees))
                return TurretConsoleDefaultFollow.Unchanged;

            return IsHeldAt(heldRoot, heldYawDeg, previousDefault, previousDefaultYawDeg)
                ? TurretConsoleDefaultFollow.Follow
                : TurretConsoleDefaultFollow.Adopt;
        }

        /// <summary>A root within <see cref="FollowDefaultMetres"/> / <see cref="FollowDefaultDegrees"/> of a pose is held at it.</summary>
        internal static bool IsHeldAt(Vector3 heldRoot, float heldYawDeg, Vector3 pose, float poseYawDeg)
        {
            return !PoseDiffers(heldRoot, heldYawDeg, pose, poseYawDeg, FollowDefaultMetres, FollowDefaultDegrees);
        }

        /// <summary>
        /// The default's inputs (layout and the unsnapped mount on the wall) are unchanged: re-resolving it,
        /// which raycasts the hull, would find the same default.
        /// </summary>
        internal static bool SameDefaultFrame(TurretConsoleDefaultFrame a, TurretConsoleDefaultFrame b)
        {
            return a.Layout == b.Layout &&
                   !PoseDiffers(a.UnsnappedLocal, a.UnsnappedYaw, b.UnsnappedLocal, b.UnsnappedYaw, DefaultChangeMetres, DefaultChangeDegrees);
        }

        /// <summary>
        /// A changed default is resolved once it holds for one more probe (the physics step has then synced the
        /// hull colliders the layout moved), and never again while it matches the enforced default.
        /// <paramref name="lastSeen"/> takes <paramref name="probed"/>.
        /// </summary>
        internal static bool ShouldResolveDefault(TurretConsoleDefaultFrame probed, ref TurretConsoleDefaultFrame lastSeen,
            TurretConsoleDefaultFrame enforced)
        {
            bool settled = SameDefaultFrame(probed, lastSeen);
            lastSeen = probed;
            return settled && !SameDefaultFrame(probed, enforced);
        }

        /// <summary>
        /// #1560 F9, D29 after every vanilla placement on every peer: the root vanilla's PlaceShipObject left in
        /// <c>positionOffset</c> (<paramref name="vanillaRootLocal"/>) goes to <see cref="TurretConsoleSpec.ScreenCentreHeight"/>
        /// above the ship floor under its stand (<paramref name="floorLocalY"/>, the same frame), X/Z kept. False, with
        /// <paramref name="levelledLocal"/> the vanilla root, when no ship floor was found or the height already holds
        /// within <see cref="FollowDefaultMetres"/>: nothing to write.
        /// </summary>
        internal static bool TryEnforceScreenHeight(Vector3 vanillaRootLocal, bool floorFound, float floorLocalY, out Vector3 levelledLocal)
        {
            levelledLocal = vanillaRootLocal;
            if (!floorFound)
                return false;

            float screenY = floorLocalY + TurretConsoleSpec.ScreenCentreHeight;
            if (Math.Abs(screenY - vanillaRootLocal.y) <= FollowDefaultMetres)
                return false;

            levelledLocal = new Vector3(vanillaRootLocal.x, screenY, vanillaRootLocal.z);
            return true;
        }

        /// <summary>
        /// A world point in AutoParentToShip's frame of the elevator, <c>Quaternion.Inverse(E.rotation) * (world - E.position)</c>:
        /// the inverse of vanilla's MoveToOffset (AutoParentToShip.cs:95-103, <c>E.position + E.rotation * positionOffset</c>),
        /// which applies no scale. Not <c>E.InverseTransformPoint</c>, which divides by the lossy scale as vanilla's own
        /// PlaceShipObject write does (ShipBuildModeManager.cs:601); HangarShip's scale is 1, so the two agree there.
        /// </summary>
        internal static Vector3 ToAutoParentOffset(TurretConsoleElevatorFrame elevator, Vector3 world)
        {
            Vector3 d = new Vector3(world.x - elevator.Position.x, world.y - elevator.Position.y, world.z - elevator.Position.z);
            return new Vector3(Dot(d, elevator.Right), Dot(d, elevator.Up), Dot(d, elevator.Forward));
        }

        /// <summary>The world point of an AutoParentToShip offset: vanilla's MoveToOffset, <c>E.position + E.rotation * offset</c>.</summary>
        internal static Vector3 FromAutoParentOffset(TurretConsoleElevatorFrame elevator, Vector3 offset)
        {
            Vector3 p = elevator.Position;
            Vector3 r = elevator.Right;
            Vector3 u = elevator.Up;
            Vector3 f = elevator.Forward;
            return new Vector3(p.x + r.x * offset.x + u.x * offset.y + f.x * offset.z,
                p.y + r.y * offset.x + u.y * offset.y + f.y * offset.z,
                p.z + r.z * offset.x + u.z * offset.y + f.z * offset.z);
        }

        /// <summary>
        /// #1560 F9: notes this peer's console layout (the applied layout's fixture layout for <see cref="DefaultFace"/>,
        /// #1904) for the layout-change re-level, from Update and from every vanilla placement (with the layout the
        /// placement levelled against). The first layout seen is the
        /// baseline; a change arms the re-level with <paramref name="fixedTime"/> (<c>Time.fixedTime</c>) at the
        /// edge, and a change while armed re-arms it. A late joiner's placement levels on the vanilla hull before
        /// its replicated layout applies, so that placement's layout, not the first Update's, is the baseline.
        /// </summary>
        internal static void NoteAppliedLayout(ref TurretConsoleLayoutWatch watch, ShipLayoutType layout, float fixedTime)
        {
            if (watch.Seen && watch.Layout == layout)
                return;

            watch.Armed = watch.Seen;
            watch.Seen = true;
            watch.Layout = layout;
            watch.EdgeFixedTime = fixedTime;
        }

        /// <summary>
        /// An armed layout-change re-level fires once: on the first call after a physics step since its edge
        /// (<paramref name="fixedTime"/> past the edge's, so the new hull's colliders are synced), with the ship ready
        /// and the console free (not held in local build mode, sucked out, disabled or stored). It stays armed while
        /// either is not.
        /// </summary>
        internal static bool TakeLayoutRelevel(ref TurretConsoleLayoutWatch watch, float fixedTime, bool shipReady, bool consoleFree)
        {
            if (!watch.Armed || fixedTime <= watch.EdgeFixedTime || !shipReady || !consoleFree)
                return false;

            watch.Armed = false;
            return true;
        }

        /// <summary>
        /// The host's layout-change re-level leaves a console to the staging's default follow when the follow owns
        /// it: the follow holds a default for this ship (<paramref name="followHasDefault"/>) and the console is held
        /// at that cached default (<see cref="IsHeldAt"/>, the follow's own test), so the follow places it at the new
        /// default on every peer. Levelled in place first, it would no longer be held there and the follow would
        /// adopt it where the new hull may have no wall. A client has no follow; it re-levels in place.
        /// </summary>
        internal static bool LayoutRelevelLeftToFollow(bool isHost, bool followHasDefault, Vector3 heldRoot, float heldYawDeg,
            Vector3 followDefaultRoot, float followDefaultYawDeg)
        {
            return isHost && followHasDefault && IsHeldAt(heldRoot, heldYawDeg, followDefaultRoot, followDefaultYawDeg);
        }

        /// <summary>
        /// #1560 F9: a saved root (ship frame) at a pre-F9 default, under any layout (the save may come from
        /// another one): within <see cref="LegacyDefaultMetres"/> in X/Z and <see cref="LegacyDefaultDegrees"/> in yaw
        /// of panel C or its two-story shift on the vanilla MonitorWall. The height is not compared; it was F6's or
        /// anything older. The host places such a console at the current layout's default instead.
        /// </summary>
        internal static bool IsLegacyDefaultPose(Vector3 savedRoot, float savedYawDeg)
        {
            return IsNearDefault(LegacyPanelMount, savedRoot, savedYawDeg) || IsNearDefault(LegacyTwoStoryPanelMount, savedRoot, savedYawDeg);
        }

        private static bool IsNearDefault(TurretConsoleWallMount mount, Vector3 root, float yawDeg)
        {
            ComputeDefaultPose(TurretConsoleSpec.VanillaMonitorWallPosition, TurretConsoleSpec.VanillaMonitorWallYawDeg,
                TurretConsoleSpec.VanillaMonitorWallScale, mount, out Vector3 pose, out float poseYawDeg);
            float dx = root.x - pose.x;
            float dz = root.z - pose.z;
            return dx * dx + dz * dz <= LegacyDefaultMetres * LegacyDefaultMetres &&
                   Math.Abs(WrapDegrees(yawDeg - poseYawDeg)) <= LegacyDefaultDegrees;
        }

        private static bool PoseDiffers(Vector3 a, float aYawDeg, Vector3 b, float bYawDeg, float metres, float degrees)
        {
            float dx = a.x - b.x;
            float dy = a.y - b.y;
            float dz = a.z - b.z;
            return dx * dx + dy * dy + dz * dz > metres * metres || Math.Abs(WrapDegrees(aYawDeg - bYawDeg)) > degrees;
        }

        private static float Dot(Vector3 a, Vector3 b)
        {
            return a.x * b.x + a.y * b.y + a.z * b.z;
        }

        /// <summary>Unity's Quaternion.Euler(0, yaw, 0) * v.</summary>
        internal static Vector3 RotateYaw(Vector3 v, float yawDeg)
        {
            double radians = yawDeg * Math.PI / 180.0;
            float cos = (float)Math.Cos(radians);
            float sin = (float)Math.Sin(radians);
            return new Vector3(v.x * cos + v.z * sin, v.y, v.z * cos - v.x * sin);
        }

        /// <summary>The yaw a horizontal direction faces (Unity: +Z is 0, +X is 90).</summary>
        internal static float YawOf(Vector3 direction)
        {
            return (float)(Math.Atan2(direction.x, direction.z) * 180.0 / Math.PI);
        }

        /// <summary>Degrees into (-180, 180].</summary>
        internal static float WrapDegrees(float degrees)
        {
            float wrapped = degrees % 360f;
            if (wrapped > 180f)
                wrapped -= 360f;
            else if (wrapped <= -180f)
                wrapped += 360f;
            return wrapped;
        }
    }
}
