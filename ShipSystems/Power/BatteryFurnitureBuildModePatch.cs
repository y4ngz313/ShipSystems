using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// #1560: vanilla build mode needs the local player inside the ship room; the exterior battery is
    /// on the hull. While the battery is being placed by a player within <see cref="PlacingReach"/> of
    /// it, or when B is pressed outside the room facing its handle within <see cref="SelectReach"/>,
    /// the player counts as in the ship room for this one call. Every other vanilla condition still
    /// applies, and every other furniture (the fuel chute included) is unaffected. The host's echo of
    /// a battery pose a peer already holds places it silently.
    /// </summary>
    [HarmonyPatch]
    internal static class BatteryFurnitureBuildModePatch
    {
        private const float PlacingReach = 12f;
        private const float SelectReach = 6f;
        private const float SelectRay = 4f;
        private const int PlaceableObjectsMask = 1 << ShipFurnitureUnlockable.PlaceableObjectLayer;
        // A placement this close to the battery's current list pose (1 mm / 0.1 degree) is a repeat.
        private const float RepeatPositionToleranceSqr = 0.001f * 0.001f;
        private const float RepeatAngleDegrees = 0.1f;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(ShipBuildModeManager), "PlayerMeetsConditionsToBuild")]
        private static void EnterFromHullPrefix(ShipBuildModeManager __instance, bool log, out PlayerControllerB __state)
        {
            __state = null;
            GameNetworkManager network = GameNetworkManager.Instance;
            PlayerControllerB player = network != null ? network.localPlayerController : null;
            if (player == null || player.isInHangarShipRoom || !BatteryFurnitureRegistry.TryGetActiveAnchor(out BatteryFurnitureAnchor anchor))
                return;

            float distanceSqr = (player.transform.position - anchor.transform.position).sqrMagnitude;
            bool allow = __instance.InBuildMode
                ? distanceSqr <= PlacingReach * PlacingReach &&
                  BatteryFurnitureRegistry.IsBatteryPlaceable(ShipFurnitureUnlockable.GetPlacingObject(__instance))
                // Entering build mode is the logged call (EnterBuildMode); Update's per-frame check is
                // unlogged and only cancels an active build mode, so no ray is cast every frame.
                : log && distanceSqr <= SelectReach * SelectReach && CameraFacesHandle(player, anchor);
            if (!allow)
                return;

            player.isInHangarShipRoom = true;
            __state = player;
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(ShipBuildModeManager), "PlayerMeetsConditionsToBuild")]
        private static void EnterFromHullFinalizer(PlayerControllerB __state)
        {
            if (__state != null)
                __state.isInHangarShipRoom = false;
        }

        /// <summary>
        /// The host echoes every accepted battery pose to all peers, the mover included, so they converge
        /// on its final pose (ExternalBatteryStation.EnforceLivePlacement). A peer that already holds the
        /// incoming pose places it without the placement sound; nothing else changes, and no other
        /// furniture is touched.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(ShipBuildModeManager), nameof(ShipBuildModeManager.PlaceShipObject))]
        private static void SilenceRepeatedPlacementPrefix(Vector3 placementPosition, Vector3 placementRotation,
            PlaceableShipObject placeableObject, ref bool placementSFX)
        {
            if (!placementSFX || !BatteryFurnitureRegistry.IsBatteryPlaceable(placeableObject) ||
                !BatteryFurnitureRegistry.TryGetPlacedPose(out Vector3 placedPosition, out Vector3 placedEuler))
            {
                return;
            }

            if ((placedPosition - placementPosition).sqrMagnitude <= RepeatPositionToleranceSqr &&
                Quaternion.Angle(Quaternion.Euler(placedEuler), Quaternion.Euler(placementRotation)) <= RepeatAngleDegrees)
            {
                placementSFX = false;
            }
        }

        /// <summary>
        /// Every battery placement on this peer (a local confirm, a relayed or echoed ClientRpc, the host's
        /// own restore) bumps <see cref="BatteryFurnitureRegistry.PlacementSerial"/>, so the host enforces
        /// placement events, not only net pose changes between its ticks. No other furniture is counted.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(ShipBuildModeManager), nameof(ShipBuildModeManager.PlaceShipObject))]
        private static void CountPlacementPostfix(PlaceableShipObject placeableObject)
        {
            if (BatteryFurnitureRegistry.IsBatteryPlaceable(placeableObject))
                BatteryFurnitureRegistry.NotePlacement();
        }

        // Vanilla's own selection ray: the camera forward on the placeable layer, triggers ignored.
        private static bool CameraFacesHandle(PlayerControllerB player, BatteryFurnitureAnchor anchor)
        {
            Camera camera = player.gameplayCamera;
            if (camera == null)
                return false;

            Transform view = camera.transform;
            if (!Physics.Raycast(view.position, view.forward, out RaycastHit hit, SelectRay, PlaceableObjectsMask, QueryTriggerInteraction.Ignore))
                return false;

            PlaceableShipObject placeable = hit.collider.GetComponent<PlaceableShipObject>();
            return placeable != null && placeable == anchor.Placeable;
        }
    }
}
