using System;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>Where the exterior battery's applied pose came from.</summary>
    internal enum BatteryMountSource
    {
        /// <summary>Computed from the layout's named hull geometry and the exterior ladder anchor.</summary>
        Authored,

        /// <summary>The geometry was missing; the layout's measured hull line stands in.</summary>
        Fallback,
    }

    /// <summary>
    /// The named ship geometry one layout mounts the exterior battery on. All numbers are
    /// HangarShip-local and come from the offline ship-geometry survey of the shipped prefabs.
    /// </summary>
    internal sealed class BatteryMountSpec
    {
        /// <summary>"Vanilla", "Wider", "TwoStory" or "WiderAndTwoStory".</summary>
        internal readonly string Layout;

        /// <summary>The hull MeshCollider under the ship root: first segment found by name, the rest by path.</summary>
        internal readonly string HullColliderPath;

        /// <summary>The render-only hull skin over the collider, or null when the layout has none.</summary>
        internal readonly string SkinRendererName;

        /// <summary>How far the visible skin sits outside the collider face, along the outward normal.</summary>
        internal readonly float SkinOutset;

        /// <summary>Ship-local z of the visible face, used when the geometry cannot be probed.</summary>
        internal readonly float FallbackFaceZ;

        /// <summary>Surveyed ship-local x of the exterior ladder anchor on this layout.</summary>
        internal readonly float LadderX;

        /// <summary>Ship-local y of the catwalk floor under the saboteur's stand.</summary>
        internal readonly float StandFloorY;

        internal BatteryMountSpec(string layout, string hullColliderPath, string skinRendererName, float skinOutset, float fallbackFaceZ,
            float ladderX, float standFloorY)
        {
            Layout = layout;
            HullColliderPath = hullColliderPath;
            SkinRendererName = skinRendererName;
            SkinOutset = skinOutset;
            FallbackFaceZ = fallbackFaceZ;
            LadderX = ladderX;
            StandFloorY = standFloorY;
        }
    }

    /// <summary>
    /// The exterior battery's authored ship mount: the -Z hull wall over the ship's exterior
    /// catwalk (so a saboteur stands on the catwalk outside the ship room), flush with the visible
    /// hull. The bay centres on the exterior ladder where the wall allows, else slides toward it until
    /// its -X edge meets the wall corner; its height puts the cell band at the Masked swing's
    /// hand peak. Engine-free apart from Unity's vector types so the regression suite links it
    /// directly; the station supplies the probed geometry.
    /// </summary>
    internal static class BatteryHullMount
    {
        /// <summary>The vanilla exterior ladder's InteractTrigger under the ship root; the layout manager moves LadderShort (1) per layout.</summary>
        internal const string LadderAnchorPath = "LadderShort (1)/LadderTrigger";

        /// <summary>How far the live ladder x may sit from the surveyed x; Vanilla and Wider differ by 0.07 m.</summary>
        internal const float LadderAgreementTolerance = 0.03f;

        /// <summary>Ship-local x of the -Z hull wall collider's -X end on every layout.</summary>
        internal const float HullWallEdgeX = -7.507f;

        /// <summary>Gap kept between the bay's -X edge and the wall corner.</summary>
        internal const float WallEdgeMargin = 0.02f;

        /// <summary>Half the bay's root-local Y extent (along the wall), half of the authored 2.53 m.</summary>
        internal const float BayHalfWidth = 1.265f;

        /// <summary>Half the bay's root-local Z extent (up the wall), half of 1.18 m.</summary>
        internal const float BayHalfHeight = 0.59f;

        /// <summary>Root-local Z of CellA's bottom: the cell band's lower edge.</summary>
        internal const float CellBandMinLocalZ = -0.36f;

        /// <summary>Root-local Z of CellB's top: the cell band's upper edge.</summary>
        internal const float CellBandMaxLocalZ = 0.24f;

        /// <summary>Root-local Z of the cell band's centre.</summary>
        internal const float CellBandCentreLocalZ = -0.06f;

        /// <summary>The vanilla Masked HitMaskedPlayer clip's hand IK target peak above its feet.</summary>
        internal const float MaskedSwingHandHeight = 2.05f;

        internal static readonly Vector3 FallbackOutwardNormal = new Vector3(0f, 0f, -1f);

        internal const float MountScale = 0.70f;

        /// <summary>The r3 model's rear plate on root-local +X, used only when no mesh bounds are available.</summary>
        internal const float DefaultRearExtent = 0.179f;

        /// <summary>
        /// Root-local -X of the bay's front face: the r3 model is 0.36 m deep and centred on the root, with its rear
        /// plate at +0.179 (<see cref="DefaultRearExtent"/>), so the front face sits 0.181 out along the hull normal.
        /// </summary>
        internal const float BayFrontExtent = 0.181f;

        /// <summary>Bay/ApparatusDock in root-local space: CellB's cradle centre.</summary>
        internal static readonly Vector3 SocketLocalPosition = new Vector3(-0.011f, -0.195f, 0.105f);

        /// <summary>How far the socket sits behind the bay's front face along the outward normal, in metres at <see cref="MountScale"/> (0.119 m).</summary>
        internal static readonly float SocketToBayFront = (BayFrontExtent + SocketLocalPosition.x) * MountScale;

        internal const float HullProbeDistance = 12f;

        private static readonly BatteryMountSpec VanillaSpec =
            new BatteryMountSpec("Vanilla", "ShipInside", "ShipHull", 0.0584f, -9.7073f, -6.59394f, -0.0694f);
        // A Right-only Wider hull leaves the -Z face where vanilla has it but turns ShipInside's collider off. Its
        // own hull stands there instead: ShipRight's -Z outer face is at z -9.649, the vanilla collider's, under the same
        // ShipHull skin, and the ladder stays where vanilla has it.
        private static readonly BatteryMountSpec VanillaOnRightHullSpec =
            new BatteryMountSpec("Vanilla", "ShipInsideRight/ship", "ShipHull", 0.0584f, -9.7073f, -6.59394f, -0.0694f);
        private static readonly BatteryMountSpec WiderSpec =
            new BatteryMountSpec("Wider", "ShipInsideBoth/ship", null, 0f, -14.649f, -6.52394f, -0.0679f);
        // A Left-only Wider hull extends the -Z face as Both does (face z -14.649, the ladder moved as on Both).
        private static readonly BatteryMountSpec WiderLeftSpec =
            new BatteryMountSpec("Wider", "ShipInsideLeft/ship", null, 0f, -14.649f, -6.52394f, -0.0679f);
        private static readonly BatteryMountSpec TwoStorySpec =
            new BatteryMountSpec("TwoStory", "MelanieShip_LGU/WallOut", "ShipHull", 0.0584f, -9.7073f, -8.59394f, -0.2124f);
        private static readonly BatteryMountSpec WiderAndTwoStorySpec =
            new BatteryMountSpec("WiderAndTwoStory", "MelanieShip_LGU/WallOut", null, 0f, -14.649f, -8.59394f, -0.2124f);

        /// <summary>
        /// The layout the battery takes its mount from on a <paramref name="hullLayout"/> hull extending
        /// <paramref name="hullSide"/>: the bay hangs on the -Z (Left) face, so a Wider hull that does not
        /// extend that face mounts it in its Vanilla place.
        /// </summary>
        internal static ShipLayoutType MountLayout(ShipLayoutType hullLayout, WiderShipSide hullSide)
        {
            return WiderShipSideRules.FixtureLayout(hullLayout, hullSide, HullFace.Left);
        }

        /// <summary>
        /// The mount geometry of <paramref name="layout"/>, the battery's fixture layout (an unknown or blank layout
        /// mounts as Vanilla), on the hull standing under the ship: <paramref name="hullSide"/> is the side of the
        /// standing Wider hull, Both when there is none. Wider on a Left hull probes that hull's
        /// <c>ShipInsideLeft/ship</c>; Vanilla on a Right hull probes <c>ShipInsideRight/ship</c>.
        /// </summary>
        internal static BatteryMountSpec GetSpec(string layout, WiderShipSide hullSide)
        {
            if (string.Equals(layout, WiderSpec.Layout, StringComparison.OrdinalIgnoreCase))
                return hullSide == WiderShipSide.Left ? WiderLeftSpec : WiderSpec;
            if (string.Equals(layout, TwoStorySpec.Layout, StringComparison.OrdinalIgnoreCase))
                return TwoStorySpec;
            if (string.Equals(layout, WiderAndTwoStorySpec.Layout, StringComparison.OrdinalIgnoreCase))
                return WiderAndTwoStorySpec;
            return hullSide == WiderShipSide.Right ? VanillaOnRightHullSpec : VanillaSpec;
        }

        /// <summary>Ship-local mount centre x: on the ladder, or slid toward it until the bay's -X edge meets the wall corner.</summary>
        internal static float MountCentreX(float ladderX)
        {
            return Math.Max(ladderX, HullWallEdgeX + WallEdgeMargin + BayHalfWidth * MountScale);
        }

        /// <summary>Ship-local mount centre y: the cell band's centre at the Masked swing's hand peak above the stand floor.</summary>
        internal static float MountCentreY(BatteryMountSpec spec)
        {
            return spec.StandFloorY + MaskedSwingHandHeight - CellBandCentreLocalZ * MountScale;
        }

        /// <summary>The mount spot in ship-local space, on the layout's measured hull line.</summary>
        internal static Vector3 SpotFromLadder(BatteryMountSpec spec, float ladderX)
        {
            return new Vector3(MountCentreX(ladderX), MountCentreY(spec), spec.FallbackFaceZ);
        }

        /// <summary>Whether the live ladder x is the layout's surveyed one, i.e. the layout manager has moved it.</summary>
        internal static bool LadderAgrees(BatteryMountSpec spec, float liveLadderX)
        {
            return Math.Abs(liveLadderX - spec.LadderX) <= LadderAgreementTolerance;
        }

        /// <summary>The hull probe's ship-local origin: half the probe distance outside the spot.</summary>
        internal static Vector3 ProbeOrigin(Vector3 spot)
        {
            return spot + FallbackOutwardNormal * (HullProbeDistance * .5f);
        }

        /// <summary>The hull probe's ship-local direction: back toward the wall.</summary>
        internal static Vector3 ProbeDirection => -FallbackOutwardNormal;

        /// <summary>The visible hull face: the collider hit pushed out by the render skin's outset.</summary>
        internal static Vector3 VisibleFace(Vector3 colliderHit, Vector3 outwardNormal, float skinOutset)
        {
            return colliderHit + outwardNormal.normalized * skinOutset;
        }

        /// <summary>
        /// The root's ship-local pose that puts the model's rear plane on the face: root +X points into
        /// the hull, +Z up the wall, +Y along it, and the origin stands off the face by the scaled rear extent.
        /// </summary>
        internal static void ComputePose(Vector3 face, Vector3 outwardNormal, Vector3 shipUp, float rearExtent, float scale,
            out Vector3 localPosition, out Quaternion localRotation)
        {
            Vector3 n = outwardNormal.normalized;
            Vector3 inward = -n;
            Vector3 wallUp = (shipUp - n * Vector3.Dot(shipUp, n)).normalized;
            localRotation = Quaternion.LookRotation(wallUp, Vector3.Cross(wallUp, inward));
            localPosition = face + n * (rearExtent * scale);
        }

        /// <summary>ComputePose uses root +X inward and +Z wall-up, so root -X is the hull outward normal.</summary>
        internal static Vector3 OutwardFromRootRotation(Quaternion rootRotation)
        {
            return rootRotation * Vector3.left;
        }

        /// <summary>Root forward at least this close to vertical (45 degrees) marks a hull-style pose like ComputePose's +Z wall-up.</summary>
        internal const float HullPoseForwardVerticalMin = .7071f;

        /// <summary>
        /// The mount's outward direction from its live pose alone, so authored and build-mode placed poses resolve it the
        /// same way whether or not the station placed an authored pose first: a hull-style pose (root forward near vertical,
        /// as ComputePose builds) faces out along root -X; an upright pose faces out along its forward.
        /// </summary>
        internal static Vector3 MountOutward(Quaternion rootRotation)
        {
            Vector3 forward = rootRotation * Vector3.forward;
            return Math.Abs(forward.y) >= HullPoseForwardVerticalMin ? OutwardFromRootRotation(rootRotation) : forward;
        }
    }
}
