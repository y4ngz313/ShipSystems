using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Power;

internal enum BatteryPoseVerdict { Valid, Interior, OffHull, OutOfRange, NoRoomBounds }
internal enum BatteryPoseSource { Default, Saved }

/// <summary>
/// #1560: Keeps saved furniture poses and the layout hull mount in the same ship-local frame.
/// Geometry is shared by every peer; only placement uses the host's configurable distance limit.
/// </summary>
internal static class BatteryFurniturePose
{
    internal const float ExteriorFaceClearance = 0.75f;
    internal const float InteriorDepthLimit = 0.6f;
    internal const float HullReach = 1.5f;
    internal const float DefaultMaxPlacementDistance = 30f, MinPlacementDistance = 2f, MaxPlacementDistanceLimit = 60f;

    /// <summary>Vanilla saves placed furniture in world space, including Euler rotation degrees.</summary>
    internal static void ToSaved(Vector3 localPosition, Quaternion localRotation, Vector3 shipPosition, Quaternion shipRotation,
        out Vector3 savedPosition, out Vector3 savedEuler)
    {
        savedPosition = shipPosition + shipRotation * localPosition;
        savedEuler = (shipRotation * localRotation).eulerAngles;
    }

    /// <summary>Undo the ship frame before evaluating a vanilla saved pose against local hull bounds.</summary>
    internal static void FromSaved(Vector3 savedPosition, Vector3 savedEuler, Vector3 shipPosition, Quaternion shipRotation,
        out Vector3 localPosition, out Quaternion localRotation)
    {
        Quaternion inverse = Quaternion.Inverse(shipRotation);
        localPosition = inverse * (savedPosition - shipPosition);
        localRotation = inverse * Quaternion.Euler(savedEuler);
    }

    /// <summary>Match vanilla's placed-position sentinel rather than inventing a separate save flag.</summary>
    internal static bool IsMoved(Vector3 savedPosition) => savedPosition != Vector3.zero;

    /// <summary>
    /// #1560: The room box overshoots the rear hull by about 0.46 m, enclosing the authored root.
    /// Reject deep roots and inward-facing machines, not every root inside that approximate box.
    /// </summary>
    internal static BatteryPoseVerdict EvaluateGeometry(Vector3 localPosition, Quaternion localRotation, Bounds roomLocal, bool hasRoom)
    {
        Vector3 size = roomLocal.size;
        if (!hasRoom || size.x <= 0f || size.y <= 0f || size.z <= 0f)
            return BatteryPoseVerdict.NoRoomBounds;

        Vector3 min = roomLocal.min;
        Vector3 max = roomLocal.max;
        if (localPosition.y < min.y)
            return BatteryPoseVerdict.OffHull;
        if (localPosition.x < min.x - HullReach || localPosition.x > max.x + HullReach ||
            localPosition.z < min.z - HullReach || localPosition.z > max.z + HullReach ||
            localPosition.y > max.y + HullReach)
            return BatteryPoseVerdict.OffHull;

        if (roomLocal.Contains(localPosition))
        {
            float depth = Mathf.Min(
                Mathf.Min(localPosition.x - min.x, max.x - localPosition.x),
                Mathf.Min(Mathf.Min(localPosition.y - min.y, max.y - localPosition.y),
                    Mathf.Min(localPosition.z - min.z, max.z - localPosition.z)));
            if (depth > InteriorDepthLimit)
                return BatteryPoseVerdict.Interior;
        }

        Vector3 face = localPosition + BatteryHullMount.MountOutward(localRotation) * ExteriorFaceClearance;
        return roomLocal.Contains(face) ? BatteryPoseVerdict.Interior : BatteryPoseVerdict.Valid;
    }

    /// <summary>Geometry takes precedence so a distance setting can never permit ground or interior placement.</summary>
    internal static BatteryPoseVerdict EvaluatePlacement(Vector3 localPosition, Quaternion localRotation,
        Vector3 defaultLocalPosition, Bounds roomLocal, bool hasRoom, float maxDistance)
    {
        BatteryPoseVerdict verdict = EvaluateGeometry(localPosition, localRotation, roomLocal, hasRoom);
        if (verdict != BatteryPoseVerdict.Valid)
            return verdict;

        float distance = ClampMaxDistance(maxDistance);
        return (localPosition - defaultLocalPosition).sqrMagnitude > distance * distance
            ? BatteryPoseVerdict.OutOfRange : BatteryPoseVerdict.Valid;
    }

    /// <summary>Invalid config numbers use the hull-covering default instead of disabling the distance guard.</summary>
    internal static float ClampMaxDistance(float maxDistance) => float.IsNaN(maxDistance) || float.IsInfinity(maxDistance)
        ? DefaultMaxPlacementDistance : Mathf.Clamp(maxDistance, MinPlacementDistance, MaxPlacementDistanceLimit);

    /// <summary>
    /// #1560: Retain a saved pose while room bounds are unavailable. Rendering never consults distance:
    /// clients do not share the host's placement limit, and must render the same accepted furniture pose.
    /// </summary>
    internal static BatteryPoseSource Resolve(bool moved, Vector3 savedLocalPosition, Quaternion savedLocalRotation,
        Vector3 defaultLocalPosition, Quaternion defaultLocalRotation, Bounds roomLocal, bool hasRoom,
        out Vector3 localPosition, out Quaternion localRotation, out BatteryPoseVerdict verdict)
    {
        verdict = moved ? EvaluateGeometry(savedLocalPosition, savedLocalRotation, roomLocal, hasRoom) : BatteryPoseVerdict.Valid;
        if (moved && (verdict == BatteryPoseVerdict.Valid || verdict == BatteryPoseVerdict.NoRoomBounds))
        {
            localPosition = savedLocalPosition;
            localRotation = savedLocalRotation;
            return BatteryPoseSource.Saved;
        }

        localPosition = defaultLocalPosition;
        localRotation = defaultLocalRotation;
        return BatteryPoseSource.Default;
    }

    /// <summary>Sabotage stand searches follow the actual dock/socket, not the old layout mount.</summary>
    internal static Vector3 SocketLocal(Vector3 rootLocalPosition, Quaternion rootLocalRotation, float scale) =>
        rootLocalPosition + rootLocalRotation * (BatteryHullMount.SocketLocalPosition * scale);
}
