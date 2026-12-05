using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// #1560: marks the exterior battery's furniture anchor and caches its vanilla parts. The enabled
    /// list replaces a scene-wide search, like <c>FuelChuteController.EnabledChutes</c>
    /// (active GameObjects only, never the inactive prefab).
    /// </summary>
    internal sealed class BatteryFurnitureAnchor : MonoBehaviour
    {
        private static readonly List<BatteryFurnitureAnchor> _enabledAnchors = new List<BatteryFurnitureAnchor>(2);

        internal static IReadOnlyList<BatteryFurnitureAnchor> EnabledAnchors => _enabledAnchors;

        private Collider[] _handleColliders;

        internal AutoParentToShip Parent { get; private set; }
        internal PlaceableShipObject Placeable { get; private set; }
        internal NetworkObject NetObject { get; private set; }

        internal void CacheComponents()
        {
            if (Parent == null)
                Parent = GetComponent<AutoParentToShip>();
            if (Placeable == null)
                Placeable = GetComponentInChildren<PlaceableShipObject>(true);
            if (NetObject == null)
                NetObject = GetComponent<NetworkObject>();
        }

        /// <summary>
        /// Vanilla's fired sequence disables every collider of spawned furniture and only re-enables the
        /// ones it respawns; this always-owned anchor survives it, so its handle comes back here. Build
        /// mode's own disable while this anchor is being placed is the caller's to skip.
        /// </summary>
        internal void EnableHandleColliders()
        {
            _handleColliders ??= GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < _handleColliders.Length; i++)
            {
                Collider collider = _handleColliders[i];
                if (collider != null && !collider.enabled)
                    collider.enabled = true;
            }
        }

        private void Awake()
        {
            CacheComponents();
        }

        private void OnEnable()
        {
            CacheComponents();
            if (!_enabledAnchors.Contains(this))
                _enabledAnchors.Add(this);
        }

        private void OnDisable()
        {
            _enabledAnchors.Remove(this);
        }
    }

    /// <summary>
    /// #1560: the local build-mode rules while the exterior battery is the placing object. A wall the
    /// camera faces takes the bay flush and facing out (the authored mount's own pose maths); floors
    /// and roofs keep vanilla's floor placement. The ghost may be confirmed only when vanilla's blocker
    /// box is clear and <see cref="BatteryFurniturePose.EvaluatePlacement"/> accepts its ship-local pose
    /// with this machine's distance limit; the host re-checks every live move with its own.
    /// </summary>
    internal sealed class BatteryFurniturePlacementGuard : MonoBehaviour
    {
        private const float CameraReach = 4f;
        // |n . up| below this is a wall; vanilla's own floor test is 45 degrees.
        private const float WallNormalMaxUp = 0.5f;
        // Vanilla's ghost blocker box: the placement collider's half size, shrunk.
        private const float BlockerBoxShrink = 0.57f;

        private static readonly RaycastHit[] CameraHits = new RaycastHit[16];

        private void LateUpdate()
        {
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            if (manager == null || !manager.InBuildMode)
                return;

            PlaceableShipObject placingObject = ShipFurnitureUnlockable.GetPlacingObject(manager);
            if (!BatteryFurnitureRegistry.IsBatteryPlaceable(placingObject))
                return;

            Transform ghost = manager.ghostObject;
            if (ghost == null)
                return;

            ShipSystemsController controller = ShipSystemsController.Instance;
            ExternalBatteryStation station = controller != null ? controller.ExteriorBatteryStation : null;
            if (station == null || !station.TryGetFurnitureFrame(out Transform ship, out Vector3 defaultLocalPosition,
                    out Bounds roomLocal, out bool hasRoom))
            {
                ShipFurnitureUnlockable.SetCanConfirmPosition(manager, false);
                ShipFurnitureUnlockable.SetGhostMaterial(manager, false);
                return;
            }

            SnapGhostToWall(manager, ghost, ship, station);

            BoxCollider box = placingObject.placeObjectCollider as BoxCollider;
            bool blocked = box != null && Physics.CheckBox(ghost.position, box.size * 0.5f * BlockerBoxShrink, ghost.rotation,
                ShipFurnitureUnlockable.GetPlacementMaskAndBlockers(manager), QueryTriggerInteraction.Ignore);

            // The same frame conversion the host applies to the pose this ghost would send.
            BatteryFurniturePose.FromSaved(ghost.position, ghost.eulerAngles, ship.position, ship.rotation,
                out Vector3 localPosition, out Quaternion localRotation);
            float maxDistance = ShipSystemsBootstrap.BatteryMaxPlacementDistance?.Value ?? BatteryFurniturePose.DefaultMaxPlacementDistance;
            bool valid = BatteryFurniturePose.EvaluatePlacement(localPosition, localRotation, defaultLocalPosition, roomLocal, hasRoom,
                BatteryFurniturePose.ClampMaxDistance(maxDistance)) == BatteryPoseVerdict.Valid;

            bool canConfirm = !blocked && valid;
            ShipFurnitureUnlockable.SetCanConfirmPosition(manager, canConfirm);
            ShipFurnitureUnlockable.SetGhostMaterial(manager, canConfirm);
        }

        private static void SnapGhostToWall(ShipBuildModeManager manager, Transform ghost, Transform ship, ExternalBatteryStation station)
        {
            GameNetworkManager network = GameNetworkManager.Instance;
            PlayerControllerB player = network != null ? network.localPlayerController : null;
            Camera camera = player != null ? player.gameplayCamera : null;
            if (camera == null)
                return;

            Transform view = camera.transform;
            Transform stationRoot = station.RootTransform;
            int count = Physics.RaycastNonAlloc(view.position, view.forward, CameraHits, CameraReach,
                ShipFurnitureUnlockable.GetPlacementMask(manager), QueryTriggerInteraction.Ignore);
            int nearest = -1;
            float nearestDistance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                Collider collider = CameraHits[i].collider;
                if (collider == null || (stationRoot != null && collider.transform.IsChildOf(stationRoot)))
                    continue;

                if (CameraHits[i].distance < nearestDistance)
                {
                    nearestDistance = CameraHits[i].distance;
                    nearest = i;
                }
            }

            if (nearest < 0)
                return;

            RaycastHit hit = CameraHits[nearest];
            Vector3 normal = hit.normal;
            Vector3 shipUp = ship.up;
            if (Mathf.Abs(Vector3.Dot(normal, shipUp)) >= WallNormalMaxUp)
                return;

            // The layout's named hull collider sits under a render skin; the bay lands on the visible face,
            // as the authored mount does.
            Vector3 face = hit.point;
            if (station.TryGetHullSkinOutset(hit.collider, out float skinOutset))
                face = BatteryHullMount.VisibleFace(face, normal, skinOutset);

            BatteryHullMount.ComputePose(face, normal, shipUp, station.MountRearExtent, BatteryHullMount.MountScale,
                out Vector3 position, out Quaternion rotation);
            ghost.SetPositionAndRotation(position, rotation);
        }
    }
}
