using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>How the broken exterior battery lands (#1461).</summary>
    internal enum BatteryDropPose
    {
        /// <summary>On its back: rear plate down, front face up, top toward the hull, long axis along the wall.</summary>
        OnBack,

        /// <summary>Standing on its bottom as it hung on the wall, long axis along the wall.</summary>
        Upright,

        /// <summary>No candidate passed every check: the pre-search ground point, posed Upright.</summary>
        Fallback,
    }

    /// <summary>One drop-search down-ray: the walkable ground it met, if any.</summary>
    internal struct BatteryDropCandidate
    {
        internal bool Hit;
        internal Vector3 Point;
        internal Vector3 Normal;
    }

    /// <summary>The scene queries behind the drop search: physics in the game, fixtures in the regression suite.</summary>
    internal interface IBatteryDropProbe
    {
        /// <summary>True when the oriented box overlaps a solid obstacle (hull, railing, prop); triggers never count.</summary>
        bool Overlaps(Vector3 centre, Vector3 halfExtents, Quaternion rotation);

        /// <summary>A straight-down ray onto walkable ground within <paramref name="distance"/>: the first hit's height.</summary>
        bool TryGroundHeight(Vector3 origin, float distance, out float height);
    }

    /// <summary>The drop search's answer: the landed root pose, and how many pose/candidate pairs each rule rejected first.</summary>
    internal struct BatteryDropResult
    {
        internal BatteryDropPose Pose;

        /// <summary>True when the landing passed every check; false for <see cref="BatteryDropPose.Fallback"/>.</summary>
        internal bool Clear;

        /// <summary>The ground point the landing stands on.</summary>
        internal Vector3 Ground;

        /// <summary>The drop root's landed position: horizontally on <see cref="Ground"/>, lowest corner just above it.</summary>
        internal Vector3 End;

        internal Quaternion Rotation;

        /// <summary>Down-rays that met walkable ground.</summary>
        internal int Candidates;

        internal int RejectedRoom;
        internal int RejectedBlocked;

        /// <summary>Too steep a ground hit, or a footprint corner without ground near the hit's height.</summary>
        internal int RejectedSupport;

        internal int RejectedPath;
    }

    /// <summary>
    /// Where the broken exterior battery lands (#1461): on walkable ground outside the ship room, clear of
    /// every solid collider (the catwalk railing included), supported under all four footprint corners, after
    /// a fall whose sampled poses clear the same colliders. Engine-free apart from Unity's vector types so the
    /// regression suite links it directly; the station casts the rays and answers the probe with physics.
    /// The drop is cosmetic: each client runs the same deterministic search over its own local scene queries.
    /// The masks are vanilla walkableSurfacesMask (also Player and Vehicle layers) and collidersAndRoomMaskAndDefault
    /// | Railing (also Vehicle), not static-only: clients agree only while those layers hold the same objects in place.
    /// </summary>
    internal static class BatteryDropSearch
    {
        /// <summary>Down-rays start this far above the socket and reach this far down.</summary>
        internal const float RayLift = .6f;
        internal const float RayLength = 8f;

        /// <summary>Ray distances out from the socket along the hull outward: .90 to 2.60 m in .05 m steps.</summary>
        internal const float MinDistance = .9f;
        internal const float DistanceStep = .05f;
        internal const int DistanceCount = 35;

        /// <summary>Ray offsets along the hull, nearest the socket first.</summary>
        private static readonly float[] LateralOffsets = { 0f, -.45f, .45f, -.9f, .9f };
        internal const int LateralCount = 5;
        internal const int CandidateCount = DistanceCount * LateralCount;

        /// <summary>The pre-search pattern the fallback still chooses from: 1.1, 1.6 and 2.2 m, each at laterals 0, -.45 and +.45.</summary>
        private static readonly int[] LegacyDistanceIndices = { 4, 14, 26 };
        internal const int LegacyLateralCount = 3;
        internal const int LegacyCandidateCount = 9;

        internal const float MinGroundNormalY = .65f;

        /// <summary>The landed box's lowest corner sits this far above the ground hit.</summary>
        internal const float GroundClearance = .015f;

        /// <summary>The overlap boxes shrink by this much per side, so resting contact is not a collision.</summary>
        internal const float BoxSkin = .02f;

        /// <summary>Support rays sit this far in from the footprint corners and accept ground this close to the hit's height.</summary>
        internal const float SupportInset = .05f;
        internal const float SupportTolerance = .1f;

        /// <summary>Support rays start inside the landed box, which the overlap check has already cleared.</summary>
        private const float SupportProbeLift = .25f;

        /// <summary>Fall-path samples, in <see cref="BatteryDropMotion"/>'s normalized time.</summary>
        private static readonly float[] PathSampleTimes = { .25f, .5f, .75f };

        private static readonly Quaternion OnBackTurn = Quaternion.Euler(0f, 90f, 0f);

        /// <summary>Candidates are stored lateral-major, nearest distance first.</summary>
        internal static int CandidateIndex(int lateral, int distance)
        {
            return lateral * DistanceCount + distance;
        }

        /// <summary>The down-ray origin for one candidate; <paramref name="outward"/> is horizontal and unit length.</summary>
        internal static Vector3 RayOrigin(Vector3 socket, Vector3 outward, int lateral, int distance)
        {
            Vector3 side = new Vector3(-outward.z, 0f, outward.x);
            return socket + outward * (MinDistance + distance * DistanceStep) + side * LateralOffsets[lateral] + Vector3.up * RayLift;
        }

        /// <summary>
        /// The landed rotation from the mounted root rotation (root +X into the hull, +Y along it, +Z up it). OnBack turns
        /// the root's rear (+X) down and its top (+Z) toward the hull; both poses keep the long axis along the hull.
        /// </summary>
        internal static Quaternion PoseRotation(BatteryDropPose pose, Quaternion mounted)
        {
            return pose == BatteryDropPose.OnBack ? mounted * OnBackTurn : mounted;
        }

        /// <summary>The root position that stands the box over <paramref name="ground"/> with its lowest corner just above it.</summary>
        internal static Vector3 LandedEnd(Bounds localBounds, Vector3 scale, Quaternion rotation, Vector3 ground)
        {
            Vector3 extents = ScaledExtents(localBounds, scale);
            float halfHeight = Mathf.Abs((rotation * Vector3.right).y) * extents.x +
                               Mathf.Abs((rotation * Vector3.up).y) * extents.y +
                               Mathf.Abs((rotation * Vector3.forward).y) * extents.z;
            float centreHeight = (rotation * Vector3.Scale(localBounds.center, scale)).y;
            return new Vector3(ground.x, ground.y + GroundClearance + halfHeight - centreHeight, ground.z);
        }

        /// <summary>The overlap box for the root at a pose: the scaled bounds, shrunk by <see cref="BoxSkin"/> per side.</summary>
        internal static void BoxAt(Bounds localBounds, Vector3 scale, Vector3 position, Quaternion rotation,
            out Vector3 centre, out Vector3 halfExtents)
        {
            centre = position + rotation * Vector3.Scale(localBounds.center, scale);
            Vector3 extents = ScaledExtents(localBounds, scale);
            halfExtents = new Vector3(
                Mathf.Max(0f, extents.x - BoxSkin),
                Mathf.Max(0f, extents.y - BoxSkin),
                Mathf.Max(0f, extents.z - BoxSkin));
        }

        /// <summary>
        /// The support ray origin under one of the landed box's four bottom corners (<paramref name="corner"/> 0-3), inset by
        /// <see cref="SupportInset"/>, starting inside the box above <paramref name="groundY"/>.
        /// </summary>
        internal static Vector3 SupportProbeOrigin(Bounds localBounds, Vector3 scale, Vector3 end, Quaternion rotation,
            float groundY, int corner)
        {
            Vector3 extents = ScaledExtents(localBounds, scale);
            Vector3 axisX = rotation * Vector3.right;
            Vector3 axisY = rotation * Vector3.up;
            Vector3 axisZ = rotation * Vector3.forward;
            float verticalX = Mathf.Abs(axisX.y);
            float verticalY = Mathf.Abs(axisY.y);
            float verticalZ = Mathf.Abs(axisZ.y);

            // The two axes nearest horizontal span the bottom face.
            Vector3 first, second;
            float firstExtent, secondExtent;
            if (verticalX >= verticalY && verticalX >= verticalZ)
            {
                first = axisY; firstExtent = extents.y;
                second = axisZ; secondExtent = extents.z;
            }
            else if (verticalY >= verticalZ)
            {
                first = axisX; firstExtent = extents.x;
                second = axisZ; secondExtent = extents.z;
            }
            else
            {
                first = axisX; firstExtent = extents.x;
                second = axisY; secondExtent = extents.y;
            }

            float firstOffset = Mathf.Max(0f, firstExtent - SupportInset) * ((corner & 1) == 0 ? -1f : 1f);
            float secondOffset = Mathf.Max(0f, secondExtent - SupportInset) * ((corner & 2) == 0 ? -1f : 1f);
            Vector3 origin = end + rotation * Vector3.Scale(localBounds.center, scale) + first * firstOffset + second * secondOffset;
            origin.y = groundY + SupportProbeLift;
            return origin;
        }

        /// <summary>
        /// Picks the landing: OnBack before Upright, then laterals nearest first, then distances nearest first. The first
        /// pair to pass every rule wins; each failing pair counts once, under the first rule it failed. With none, the
        /// pre-search choice stands (<see cref="LegacyGround"/>), Upright and not clear.
        /// </summary>
        internal static BatteryDropResult Resolve<TProbe>(ref TProbe probe, BatteryDropCandidate[] candidates,
            Bounds localBounds, Vector3 scale, Vector3 start, Quaternion mounted,
            bool hasRoom, Bounds room, Vector3 socketGround, Vector3 outward, Vector3[] legacyBuffer)
            where TProbe : IBatteryDropProbe
        {
            BatteryDropResult result = default;
            for (int i = 0; i < CandidateCount; i++)
            {
                if (candidates[i].Hit)
                    result.Candidates++;
            }

            for (int poseIndex = 0; poseIndex < 2; poseIndex++)
            {
                BatteryDropPose pose = poseIndex == 0 ? BatteryDropPose.OnBack : BatteryDropPose.Upright;
                Quaternion rotation = PoseRotation(pose, mounted);
                for (int lateral = 0; lateral < LateralCount; lateral++)
                {
                    for (int distance = 0; distance < DistanceCount; distance++)
                    {
                        BatteryDropCandidate candidate = candidates[CandidateIndex(lateral, distance)];
                        if (!candidate.Hit)
                            continue;
                        if (hasRoom && BatteryExteriorPlacement.IsInsideFootprint(room, candidate.Point, BatteryExteriorPlacement.DropRoomMargin))
                        {
                            result.RejectedRoom++;
                            continue;
                        }
                        if (candidate.Normal.y < MinGroundNormalY)
                        {
                            result.RejectedSupport++;
                            continue;
                        }

                        Vector3 end = LandedEnd(localBounds, scale, rotation, candidate.Point);
                        BoxAt(localBounds, scale, end, rotation, out Vector3 centre, out Vector3 halfExtents);
                        if (probe.Overlaps(centre, halfExtents, rotation))
                        {
                            result.RejectedBlocked++;
                            continue;
                        }
                        if (!IsSupported(ref probe, localBounds, scale, end, rotation, candidate.Point.y))
                        {
                            result.RejectedSupport++;
                            continue;
                        }
                        if (IsPathBlocked(ref probe, localBounds, scale, start, mounted, end, rotation))
                        {
                            result.RejectedPath++;
                            continue;
                        }

                        result.Pose = pose;
                        result.Clear = true;
                        result.Ground = candidate.Point;
                        result.End = end;
                        result.Rotation = rotation;
                        return result;
                    }
                }
            }

            int legacyCount = CopyLegacyHits(candidates, legacyBuffer);
            result.Pose = BatteryDropPose.Fallback;
            result.Clear = false;
            result.Ground = LegacyGround(legacyBuffer, legacyCount, hasRoom, room, socketGround, outward);
            result.Rotation = PoseRotation(BatteryDropPose.Upright, mounted);
            result.End = LandedEnd(localBounds, scale, result.Rotation, result.Ground);
            return result;
        }

        /// <summary>The pre-search pattern's hits, in its ring-major order, into <paramref name="destination"/> (length 9).</summary>
        internal static int CopyLegacyHits(BatteryDropCandidate[] candidates, Vector3[] destination)
        {
            int count = 0;
            for (int ring = 0; ring < LegacyDistanceIndices.Length; ring++)
            {
                for (int lateral = 0; lateral < LegacyLateralCount; lateral++)
                {
                    BatteryDropCandidate candidate = candidates[CandidateIndex(lateral, LegacyDistanceIndices[ring])];
                    if (candidate.Hit)
                        destination[count++] = candidate.Point;
                }
            }
            return count;
        }

        /// <summary>The pre-search ground choice: the first hit outside the room footprint, else a push past it.</summary>
        internal static Vector3 LegacyGround(Vector3[] hits, int count, bool hasRoom, Bounds room, Vector3 socketGround, Vector3 outward)
        {
            if (count > 0)
                socketGround.y = hits[0].y;
            if (!hasRoom)
                return count > 0 ? hits[0] : socketGround + outward * 1.1f;
            return BatteryExteriorPlacement.ChooseDropPoint(hits, count, room, socketGround, outward);
        }

        private static bool IsSupported<TProbe>(ref TProbe probe, Bounds localBounds, Vector3 scale, Vector3 end,
            Quaternion rotation, float groundY)
            where TProbe : IBatteryDropProbe
        {
            for (int corner = 0; corner < 4; corner++)
            {
                Vector3 origin = SupportProbeOrigin(localBounds, scale, end, rotation, groundY, corner);
                if (!probe.TryGroundHeight(origin, SupportProbeLift + SupportTolerance, out float height) ||
                    height > groundY + SupportTolerance)
                    return false;
            }
            return true;
        }

        private static bool IsPathBlocked<TProbe>(ref TProbe probe, Bounds localBounds, Vector3 scale, Vector3 start,
            Quaternion from, Vector3 end, Quaternion to)
            where TProbe : IBatteryDropProbe
        {
            for (int i = 0; i < PathSampleTimes.Length; i++)
            {
                BatteryDropMotion.Evaluate(start, from, end, to, PathSampleTimes[i], out Vector3 position, out Quaternion rotation);
                BoxAt(localBounds, scale, position, rotation, out Vector3 centre, out Vector3 halfExtents);
                if (probe.Overlaps(centre, halfExtents, rotation))
                    return true;
            }
            return false;
        }

        private static Vector3 ScaledExtents(Bounds localBounds, Vector3 scale)
        {
            Vector3 extents = localBounds.extents;
            return new Vector3(Mathf.Abs(extents.x * scale.x), Mathf.Abs(extents.y * scale.y), Mathf.Abs(extents.z * scale.z));
        }
    }
}
