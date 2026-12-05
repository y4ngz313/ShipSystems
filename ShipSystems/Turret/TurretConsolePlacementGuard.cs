using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// The local build-mode rules while this turret console is the placing object. The
    /// console mounts on a wall only: the wall the camera faces takes its back plate flush, turned out
    /// along the face, with the screen centre <see cref="TurretConsoleSpec.ScreenCentreHeight"/> above the
    /// ship floor in front of it (the default pose's own rule), wherever on the wall the camera looked.
    /// Floors, ceilings, a wall with no ship floor in reach or no wall behind the mounted height refuse; so
    /// do vanilla's blockers and the ship's inner room.
    /// </summary>
    internal sealed class TurretConsolePlacementGuard : MonoBehaviour
    {
        // Vanilla's camera reach in build mode.
        private const float CameraReach = 4f;
        // Vanilla's ghost blocker box: the placement collider's half size, shrunk.
        private const float BlockerBoxShrink = 0.57f;
        // The mounted back plate is confirmed against a wall this far either side of the face.
        private const float WallConfirmBack = 0.5f;
        private const float WallConfirmReach = 0.5f;

        private TurretConsole _console;

        private void LateUpdate()
        {
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            if (manager == null || !manager.InBuildMode)
                return;

            if (_console == null)
                _console = GetComponent<TurretConsole>();
            PlaceableShipObject placingObject = ShipFurnitureUnlockable.GetPlacingObject(manager);
            if (_console == null || placingObject == null || placingObject != _console.Placeable)
                return;

            Transform ghost = manager.ghostObject;
            StartOfRound sor = StartOfRound.Instance;
            Transform ship = sor != null ? sor.elevatorTransform : null;
            if (ghost == null || ship == null)
                return;

            bool mounted = TryMountOnFacedWall(manager, ship, out Vector3 handlePosition, out Quaternion rotation);
            if (mounted)
                ghost.SetPositionAndRotation(handlePosition, rotation);

            BoxCollider box = placingObject.placeObjectCollider as BoxCollider;
            bool blocked = box != null && Physics.CheckBox(ghost.position, box.size * 0.5f * BlockerBoxShrink, ghost.rotation,
                ShipFurnitureUnlockable.GetPlacementMaskAndBlockers(manager), QueryTriggerInteraction.Ignore);
            bool inRoom = sor.shipInnerRoomBounds == null || sor.shipInnerRoomBounds.bounds.Contains(ghost.position);
            bool canConfirm = mounted && !blocked && inRoom;
            ShipFurnitureUnlockable.SetCanConfirmPosition(manager, canConfirm);
            ShipFurnitureUnlockable.SetGhostMaterial(manager, canConfirm);
        }

        private bool TryMountOnFacedWall(ShipBuildModeManager manager, Transform ship, out Vector3 handlePosition, out Quaternion rotation)
        {
            handlePosition = Vector3.zero;
            rotation = Quaternion.identity;
            GameNetworkManager network = GameNetworkManager.Instance;
            PlayerControllerB player = network != null ? network.localPlayerController : null;
            Camera camera = player != null ? player.gameplayCamera : null;
            if (camera == null)
                return false;

            int mask = ShipFurnitureUnlockable.GetPlacementMask(manager);
            Transform view = camera.transform;
            if (!TurretConsoleFurnitureRegistry.TryNearestHit(view.position, view.forward, CameraReach, mask, transform, out RaycastHit faced))
                return false;

            Vector3 facedNormal = ship.InverseTransformDirection(faced.normal);
            if (!TurretConsolePlacement.IsWallNormal(facedNormal))
                return false;

            // The ship floor where the operator will stand, in front of the faced point.
            Vector3 outward = faced.normal;
            outward -= ship.up * Vector3.Dot(outward, ship.up);
            outward.Normalize();
            Vector3 floorProbeOrigin = faced.point + outward * TurretConsoleSpec.OperatorAnchorLocal.z + ship.up * TurretConsolePlacement.LevelProbeRise;
            if (!TurretConsoleFurnitureRegistry.TryProbeShipFloor(floorProbeOrigin, ship,
                    TurretConsoleFurnitureRegistry.GuardFloorProbeMetres + TurretConsolePlacement.LevelProbeRise, transform, out Vector3 floorWorld))
            {
                return false;
            }

            // The wall behind the back plate at the mounted height, in AutoParentToShip's frame (metres, no scale).
            TurretConsoleElevatorFrame elevator = TurretConsoleFurnitureRegistry.ElevatorFrame(ship);
            Vector3 facedLocal = TurretConsolePlacement.ToAutoParentOffset(elevator, faced.point);
            float floorLocalY = TurretConsolePlacement.ToAutoParentOffset(elevator, floorWorld).y;
            Vector3 mountedLocal = TurretConsolePlacement.MountOnWall(facedLocal, floorLocalY);
            Vector3 mountedWorld = TurretConsolePlacement.FromAutoParentOffset(elevator, mountedLocal);
            if (!TurretConsoleFurnitureRegistry.TryNearestHit(mountedWorld + outward * WallConfirmBack, -outward, WallConfirmBack + WallConfirmReach,
                    mask, transform, out RaycastHit wall))
            {
                return false;
            }

            if (!TurretConsolePlacement.SnapToWall(mountedLocal, TurretConsolePlacement.YawOf(facedNormal), true,
                    TurretConsolePlacement.ToAutoParentOffset(elevator, wall.point),
                    ship.InverseTransformDirection(wall.normal), out Vector3 rootLocal, out float rootYaw))
            {
                return false;
            }

            handlePosition = TurretConsolePlacement.FromAutoParentOffset(elevator, TurretConsolePlacement.HandlePosition(rootLocal, rootYaw));
            rotation = ship.rotation * Quaternion.Euler(0f, rootYaw, 0f);
            return true;
        }
    }

    /// <summary>
    /// Every placement of the turret console through vanilla's PlaceShipObject on this peer (a
    /// local confirm, the host's ServerRpc and its ClientRpc relay, the host's own spawn pose,
    /// StartOfRound.SpawnUnlockable's save restore, a late joiner's SyncShipUnlockablesClientRpc, a client's
    /// AutoParentToShip.Awake) is re-levelled to D29's screen height on this peer
    /// (<see cref="TurretConsoleFurnitureRegistry.TryEnforceScreenHeight"/>), then re-projects its operator stand,
    /// registers it again with the turret and queues one truth log line for the end of the frame. No other
    /// furniture is touched.
    /// </summary>
    [HarmonyPatch]
    internal static class TurretConsoleBuildModePatch
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(ShipBuildModeManager), nameof(ShipBuildModeManager.PlaceShipObject))]
        private static void NotifyConsoleMovedPostfix(ShipBuildModeManager __instance, PlaceableShipObject placeableObject)
        {
            if (!TurretConsoleFurnitureRegistry.IsConsolePlaceable(placeableObject) || placeableObject.parentObject == null)
                return;

            // Before NotifyMoved, so the stand is projected from the levelled pose.
            AutoParentToShip parent = placeableObject.parentObject;
            bool levelled = TurretConsoleFurnitureRegistry.TryEnforceScreenHeight(parent, out float fromY, out float toY);
            TurretConsole console = parent.GetComponent<TurretConsole>();
            if (console == null)
                return;

            console.NotifyMoved();
            console.NotePlacement(PlacementReason(__instance, placeableObject), levelled, fromY, toY);
        }

        // The host's own placements name themselves; otherwise the local confirm, or vanilla's own call on this peer.
        private static string PlacementReason(ShipBuildModeManager manager, PlaceableShipObject placeable)
        {
            string reason = TurretConsoleFurnitureRegistry.CurrentPlacementReason;
            if (reason != null)
                return reason;

            if (manager != null && manager.InBuildMode && ShipFurnitureUnlockable.GetPlacingObject(manager) == placeable)
                return "build mode";

            return NetworkRole.IsServerOrNoManager() ? "vanilla" : "relayed";
        }
    }
}
