using System;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    /// <summary>#1904 S2: what a vanilla or DawnLib <c>StartOfRound.SpawnUnlockable</c> call does with the chute's entry.</summary>
    internal enum FuelChuteSpawnGate
    {
        /// <summary>Vanilla runs unchanged: another entry, or the chute's prefab is already awake (the host's staged spawn wakes it).</summary>
        Leave,
        /// <summary>The host's fuel system is off: the chute is not spawned, so no peer gets one (A6).</summary>
        Skip,
        /// <summary>The inactive prefab is woken for the call and put back after, so the clone spawns active.</summary>
        Wake,
    }

    /// <summary>#1904 S2: where the host takes the chute's pose from when it configures the chute.</summary>
    internal enum FuelChutePoseSource
    {
        /// <summary>The current layout's default, placed on every peer.</summary>
        Default,
        /// <summary>The saved placement vanilla's spawn already applied.</summary>
        Saved,
    }

    /// <summary>#1904 S2: what a hull layout change does to the placed chute.</summary>
    internal enum FuelChuteHullFollow
    {
        Unchanged,
        /// <summary>Placed at the new layout's default on every peer.</summary>
        Follow,
    }

    /// <summary>
    /// #1904 S2: the fuel chute furniture's placement decisions, free of Unity runtime state so
    /// <c>tests/FuelChuteRegression</c> runs them. Positions are ship-local (the HangarShip frame
    /// AutoParentToShip holds furniture in, +Y up); yaw is degrees about +Y.
    /// </summary>
    internal static class FuelChutePlacementRules
    {
        /// <summary>The lower floor's ship-local height band for the chute's pivot; above it is the 2-Story upper floor.</summary>
        internal const float LowerFloorMinLocalY = -0.35f;
        internal const float LowerFloorMaxLocalY = 1.25f;

        /// <summary>
        /// Fallback ship-local rest pose, used for every non-vanilla chute layout (#677): the fixture layout
        /// of the +Z (Right) face, so a Left-only Wider hull takes the vanilla spot instead (#1904).
        /// Wider / TwoStory hulls move the floor and the back wall, so the vanilla-tuned
        /// spot below is not safe there; this stays where it has always been.
        /// </summary>
        internal static readonly Vector3 DefaultLocalPosition = new Vector3(-2.65f, 0.025f, -4.1f);

        /// <summary>
        /// The shipped default for the VANILLA hull only (#677) - Lawson's own placement,
        /// recovered from the host save rather than eyeballed.
        ///
        /// <para>Provenance: <c>LCSaveFile2</c> (ES3/AES, the game's own
        /// <c>ES3Defaults</c> password) held
        /// <c>ShipUnlockPos_Fuel Chute = (5.436916, 0.266714, -16.13004)</c> with
        /// <c>ShipUnlockRot_Fuel Chute = (0, 180, 0)</c> - vanilla stores unlockable
        /// placements in WORLD space, so it has to be rebased into the ship frame.
        /// <c>HangarShip</c> rests at world <c>(1.27, 0.28, -7.50)</c> with identity
        /// rotation; that offset is corroborated twice over - once by the delta recorded
        /// in <c>CCTVTerminalUnlockable</c> (#561), and once by this module's own default
        /// pose, which the same session logged as world <c>(-1.38, 0.30, -11.60)</c> for
        /// <see cref="DefaultLocalPosition"/>. Subtracting gives the value below.</para>
        ///
        /// <para>The Y sits ~33 mm under the old default because the ship floor is really
        /// at world Y 0.2417, not 0.275: build mode rests the pivot at
        /// <c>floor + yOffset(0.025)</c>, so this is true floor contact and the old value
        /// was the one floating.</para>
        /// </summary>
        internal static readonly Vector3 VanillaDefaultLocalPosition = new Vector3(4.1669f, -0.0083f, -8.63f);

        /// <summary>The default ship-local euler on every layout.</summary>
        internal static readonly Vector3 DefaultEuler = new Vector3(0f, 180f, 0f);

        /// <summary>A chute within this of a default is held at it (the turret console's follow tolerances).</summary>
        internal const float HeldAtDefaultMetres = 0.01f;
        internal const float HeldAtDefaultDegrees = 0.5f;

        // Unity's Vector3 == compares the squared distance with this, so a pose vanilla's
        // SpawnUnlockable calls zero is zero here too.
        private const float ZeroSqrMagnitude = 9.99999944E-11f;

        /// <summary>
        /// 1a. Not the chute's entry: leave it. The host's fuel system off: skip the spawn, so no
        /// peer has a chute. Prefab asleep: wake it for the call; already awake: leave it.
        /// </summary>
        internal static FuelChuteSpawnGate ResolveSpawnGate(bool chuteEntry, bool hostFuelSystemEnabled, bool prefabAwake)
        {
            if (!chuteEntry)
                return FuelChuteSpawnGate.Leave;
            if (!hostFuelSystemEnabled)
                return FuelChuteSpawnGate.Skip;
            return prefabAwake ? FuelChuteSpawnGate.Leave : FuelChuteSpawnGate.Wake;
        }

        /// <summary>
        /// 1b. The saved world pose is kept when vanilla would have applied it (position and
        /// rotation both non-zero, SpawnUnlockable's test) and it lies inside the current hull on
        /// the lower floor; anything else takes the layout's default.
        /// </summary>
        internal static FuelChutePoseSource ResolvePoseSource(Vector3 placedPosition, Vector3 placedEuler, bool insideRoom, float shipLocalY)
        {
            if (IsZero(placedPosition) || IsZero(placedEuler) || !IsGroundFloorPlacement(insideRoom, shipLocalY))
                return FuelChutePoseSource.Default;
            return FuelChutePoseSource.Saved;
        }

        /// <summary>
        /// Rule 1b's location test, shared with the build-mode guard so build mode refuses exactly
        /// what a load would reset: inside the hull's inner room, pivot on the lower floor.
        /// </summary>
        internal static bool IsGroundFloorPlacement(bool insideRoom, float shipLocalY)
        {
            return insideRoom && IsLowerFloorHeight(shipLocalY);
        }

        /// <summary>True when a ship-local pivot height is on the lower floor (both band edges included).</summary>
        internal static bool IsLowerFloorHeight(float shipLocalY)
        {
            return shipLocalY >= LowerFloorMinLocalY && shipLocalY <= LowerFloorMaxLocalY;
        }

        /// <summary>
        /// 1c. The vanilla hull's recovered placement; every other layout the historical spot. <paramref name="layout"/>
        /// is the chute's fixture layout (the +Z face's, #1904): a Left-only Wider hull passes Vanilla.
        /// </summary>
        internal static Vector3 DefaultLocal(ShipLayoutType layout)
        {
            return layout == ShipLayoutType.Vanilla ? VanillaDefaultLocalPosition : DefaultLocalPosition;
        }

        /// <summary>
        /// 1d. A chute held at the previous layout's default follows a default that moved; one
        /// elsewhere follows when it is outside the new hull or off its lower floor, and otherwise
        /// stays where a player put it.
        /// </summary>
        internal static FuelChuteHullFollow ResolveHullFollow(Vector3 heldLocal, float heldYaw, Vector3 previousDefault, Vector3 newDefault, bool heldInsideNewHull)
        {
            if (IsHeldAt(heldLocal, heldYaw, previousDefault))
                return IsHeldAt(newDefault, DefaultEuler.y, previousDefault) ? FuelChuteHullFollow.Unchanged : FuelChuteHullFollow.Follow;

            return heldInsideNewHull && IsLowerFloorHeight(heldLocal.y) ? FuelChuteHullFollow.Unchanged : FuelChuteHullFollow.Follow;
        }

        /// <summary>
        /// The host resolves a layout change once the probed layout held for a second probe (as the
        /// turret console's ShouldResolveDefault does), so the hull's colliders have settled.
        /// </summary>
        internal static bool ShouldResolveLayout(ShipLayoutType probed, ref ShipLayoutType lastSeen, ShipLayoutType resolved)
        {
            bool settled = probed == lastSeen;
            lastSeen = probed;
            return settled && probed != resolved;
        }

        private static bool IsHeldAt(Vector3 heldLocal, float heldYaw, Vector3 defaultLocal)
        {
            float dx = heldLocal.x - defaultLocal.x;
            float dy = heldLocal.y - defaultLocal.y;
            float dz = heldLocal.z - defaultLocal.z;
            return dx * dx + dy * dy + dz * dz <= HeldAtDefaultMetres * HeldAtDefaultMetres &&
                   Math.Abs(DeltaDegrees(heldYaw, DefaultEuler.y)) <= HeldAtDefaultDegrees;
        }

        private static float DeltaDegrees(float a, float b)
        {
            float delta = (a - b) % 360f;
            if (delta > 180f)
                delta -= 360f;
            else if (delta < -180f)
                delta += 360f;
            return delta;
        }

        private static bool IsZero(Vector3 value)
        {
            return value.x * value.x + value.y * value.y + value.z * value.z < ZeroSqrMagnitude;
        }
    }
}
