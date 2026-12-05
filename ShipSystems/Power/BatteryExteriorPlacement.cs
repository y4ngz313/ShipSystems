using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal static class BatteryExteriorPlacement
    {
        internal const float StandRoomMargin = .15f;
        internal const float DropRoomMargin = .5f;
        internal const float HandBackShipDistance = 30f;
        private const float PushOutClearance = .05f;

        /// <summary>
        /// How far beyond the <see cref="StandRoomMargin"/> footprint the front stand target sits: the
        /// <see cref="StandArrivalRadius"/> a stand must clear plus 0.05 m for the NavMesh sample's snap.
        /// </summary>
        internal const float StandFootprintClearance = .15f;

        /// <summary>
        /// The owner's stop radius on the sabotage stand, so the Masked's HitEnemy swing (hand peak at the cell band
        /// height) lands on the bay. Admissible stands clear the <see cref="StandRoomMargin"/> footprint by this much,
        /// so a Masked stopped anywhere within it keeps its root outside the room.
        /// </summary>
        internal const float StandArrivalRadius = .10f;

        /// <summary>
        /// The legacy owner stop radius, two 0.59 m Masked agent radii: used when another Masked is nearer the stand,
        /// so two Masked do not shove over it, and for entrance-crossing route points.
        /// </summary>
        internal const float SharedStandArrivalRadius = 1.15f;

        /// <summary>
        /// The least root-to-bay-front distance for the front stand: HitMaskedPlayer's recoil kicks the left foot
        /// 0.63 m forward of the root, under the bay toward the hull face 0.252 m behind the bay front
        /// (0.36 m deep x 0.70 mount scale); 0.63 - 0.252 = 0.378, rounded up, keeps the foot out of the hull.
        /// </summary>
        internal const float StandBayClearance = .40f;

        internal static Vector3 OutwardDirection(Bounds room, Vector3 socket, Vector3 fallbackForward)
        {
            Vector3 outward = socket - room.ClosestPoint(socket);
            outward.y = 0f;
            if (outward.sqrMagnitude < .0001f)
            {
                outward = fallbackForward;
                outward.y = 0f;
            }
            return outward.sqrMagnitude < .0001f ? Vector3.forward : outward.normalized;
        }

        internal static bool IsInsideShipRoom(Bounds room, Vector3 position, float margin = StandRoomMargin)
        {
            room.Expand(margin * 2f);
            return room.Contains(position);
        }

        internal static bool IsInsideFootprint(Bounds room, Vector3 position, float margin)
        {
            // Floor hits can sit below the room volume. Keep their XZ footprint
            // outside too, so lifting the dropped model cannot put it in the hull.
            position.y = room.center.y;
            return IsInsideShipRoom(room, position, margin);
        }

        /// <summary>
        /// The horizontal distance along <paramref name="outward"/> (y ignored) from the socket to where it leaves the
        /// room's XZ footprint expanded by <paramref name="margin"/> on each side; 0 when the socket is already outside.
        /// </summary>
        internal static float FootprintExitDistance(Bounds room, Vector3 socket, Vector3 outward, float margin)
        {
            if (!IsInsideFootprint(room, socket, margin))
                return 0f;

            outward.y = 0f;
            outward = outward.sqrMagnitude < .0001f ? Vector3.forward : outward.normalized;
            room.Expand(margin * 2f);
            return ExitDistance(room, socket, outward);
        }

        /// <summary>
        /// How far out from the socket the front stand target sits: clear of the footprint by
        /// <see cref="StandFootprintClearance"/>, and at least <see cref="StandBayClearance"/> in front of the bay face.
        /// </summary>
        internal static float FrontStandDistance(Bounds room, Vector3 socket, Vector3 outward, float socketToBayFront)
        {
            return Mathf.Max(
                FootprintExitDistance(room, socket, outward, StandRoomMargin + StandFootprintClearance),
                socketToBayFront + StandBayClearance);
        }

        /// <summary>
        /// Picks the admissible candidate horizontally nearest <paramref name="frontTarget"/>; exact ties keep the
        /// earliest. A candidate is admissible outside the footprint expanded by StandRoomMargin + StandArrivalRadius,
        /// so stopping anywhere within the arrival radius stays outside the StandRoomMargin footprint.
        /// </summary>
        internal static bool TryChooseStand(Vector3[] candidates, int count, Bounds room,
            Vector3 frontTarget, out Vector3 stand, out int rejectedInsideShip)
        {
            stand = default;
            rejectedInsideShip = 0;
            bool found = false;
            float bestDistance = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                Vector3 candidate = candidates[i];
                if (IsInsideFootprint(room, candidate, StandRoomMargin + StandArrivalRadius))
                {
                    rejectedInsideShip++;
                    continue;
                }

                float distance = HorizontalDistanceSquared(candidate, frontTarget);
                if (found && distance >= bestDistance)
                    continue;

                found = true;
                bestDistance = distance;
                stand = candidate;
            }
            return found;
        }

        internal static Vector3 ChooseDropPoint(Vector3[] candidates, int count, Bounds room,
            Vector3 socketGround, Vector3 outward)
        {
            for (int i = 0; i < count; i++)
            {
                if (!IsInsideFootprint(room, candidates[i], DropRoomMargin))
                    return candidates[i];
            }

            outward.y = 0f;
            outward = outward.sqrMagnitude < .0001f ? Vector3.forward : outward.normalized;
            room.Expand(DropRoomMargin * 2f);
            float exitDistance = ExitDistance(room, socketGround, outward);

            return socketGround + outward * Mathf.Max(1.1f, exitDistance + PushOutClearance);
        }

        internal static int ChooseHandBackNode(Vector3[] nodes, int count, Vector3 ship, Vector3 enemy)
        {
            int best = -1;
            bool foundDistant = false;
            float bestEnemyDistance = float.PositiveInfinity;
            float farthestShipDistance = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                float shipDistance = HorizontalDistanceSquared(nodes[i], ship);
                float enemyDistance = (nodes[i] - enemy).sqrMagnitude;
                bool distant = shipDistance >= HandBackShipDistance * HandBackShipDistance;
                if (distant)
                {
                    if (foundDistant && enemyDistance >= bestEnemyDistance)
                        continue;
                    foundDistant = true;
                }
                else if (foundDistant || shipDistance < farthestShipDistance ||
                    (shipDistance == farthestShipDistance && enemyDistance >= bestEnemyDistance))
                {
                    continue;
                }

                best = i;
                bestEnemyDistance = enemyDistance;
                farthestShipDistance = shipDistance;
            }
            return best;
        }

        /// <summary>Where a horizontal ray from <paramref name="origin"/> along unit <paramref name="direction"/> leaves the box's XZ extent.</summary>
        private static float ExitDistance(Bounds box, Vector3 origin, Vector3 direction)
        {
            float exitDistance = float.PositiveInfinity;
            if (direction.x > 0f)
                exitDistance = (box.max.x - origin.x) / direction.x;
            else if (direction.x < 0f)
                exitDistance = (box.min.x - origin.x) / direction.x;
            if (direction.z > 0f)
                exitDistance = Mathf.Min(exitDistance, (box.max.z - origin.z) / direction.z);
            else if (direction.z < 0f)
                exitDistance = Mathf.Min(exitDistance, (box.min.z - origin.z) / direction.z);
            return exitDistance;
        }

        internal static float HorizontalDistanceSquared(Vector3 a, Vector3 b)
        {
            float x = a.x - b.x;
            float z = a.z - b.z;
            return x * x + z * z;
        }
    }
}
