using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    internal static class FuelChuteFurnitureRegistry
    {
        internal const string UnlockableName = "Fuel Chute";
        private const string PrefabName = "LGUShipSystems_FuelChuteFurniture";
        private static readonly Vector3 PlacementColliderSize = new Vector3(1.35f, 0.02f, 1.35f);
        private static readonly Vector3 SelectionHandleLongSize = new Vector3(1.32f, 0.035f, 0.16f);
        private static readonly Vector3 SelectionHandleSideSize = new Vector3(0.16f, 0.035f, 1.32f);
        private static readonly Vector3 SelectionHandleNorthPosition = new Vector3(0f, 0.026f, 0.66f);
        private static readonly Vector3 SelectionHandleSouthPosition = new Vector3(0f, 0.026f, -0.66f);
        private static readonly Vector3 SelectionHandleEastPosition = new Vector3(0.66f, 0.026f, 0f);
        private static readonly Vector3 SelectionHandleWestPosition = new Vector3(-0.66f, 0.026f, 0f);

        private const string DawnNamespace = "lgu_ship_systems";
        private const string DawnUnlockableKey = "fuel_chute";

        private static GameObject _prefab;
        private static UnlockableItem _unlockable;
        private static bool _dawnUnlockableDefined;
        private static int _unlockableId = -1;

        internal static int UnlockableId => _unlockableId;

        internal static void EnsureRegistered()
        {
            EnsurePrefabBuilt();
            FuelRuntimeUtility.RegisterNetworkPrefab(_prefab);
            EnsureUnlockableDefined();
            EnsureUnlockableRegistered();
            ShipFurnitureUnlockable.StampUnlockableId(_prefab, _unlockableId);
        }

        /// <summary>The outcome of <see cref="TrySpawnPreparedChute"/>.</summary>
        internal enum HostSpawnResult
        {
            Spawned,
            // A chute exists now (a saved one restored, or one vanilla tracks): no second spawn.
            ChuteAppeared,
            // Vanilla's spawn could not be used; the caller's factory fallback applies.
            Failed,
        }

        /// <summary>
        /// The host's FindAndPrepare stage after a lookup found no chute: marks the hidden
        /// unlockable unlocked and out of storage and warms the lookup the clone's Awake makes. The
        /// saved pose is left as it is: vanilla's spawn applies a saved one, and
        /// <see cref="ConfigureSpawnedChute"/> decides it. False when this machine may not spawn the
        /// chute or the unlockable is unusable (the caller's factory fallback applies).
        /// </summary>
        internal static bool TryPrepareHostSpawn()
        {
            StartOfRound start = StartOfRound.Instance;
            if (start == null || _unlockableId < 0 || !NetworkRole.IsServerOrNoManager())
                return false;

            if (!ShipFurnitureUnlockable.TryClearStaleSpawnedEntry(start, _unlockableId))
                return false;

            UnlockableItem item = ShipFurnitureUnlockable.GetListEntry(start, _unlockableId);
            if (item == null)
                return false;

            item.hasBeenUnlockedByPlayer = true;
            item.alreadyUnlocked = true;
            item.inStorage = false;
            FuelChuteAssetLoader.WarmVanillaFlameSource();
            return true;
        }

        /// <summary>
        /// The host's VanillaSpawnUnlockable stage: vanilla's own
        /// <c>StartOfRound.SpawnUnlockable</c> (Instantiate, PlaceShipObject, the host's
        /// NetworkObject.Spawn and SpawnedShipUnlockables), unchanged, and the instance it spawned.
        /// A chute that appeared since FindAndPrepare wins: vanilla's spawn would add a second one.
        /// </summary>
        internal static HostSpawnResult TrySpawnPreparedChute(out GameObject root, out FuelChuteController controller)
        {
            root = null;
            controller = null;
            StartOfRound start = StartOfRound.Instance;
            if (start == null || _unlockableId < 0 || !NetworkRole.IsServerOrNoManager())
                return HostSpawnResult.Failed;

            if (TryFindSpawnedChute(out _, out _) || !ShipFurnitureUnlockable.TryClearStaleSpawnedEntry(start, _unlockableId))
                return HostSpawnResult.ChuteAppeared;

            if (!ShipFurnitureUnlockable.TryInvokeSpawnUnlockable(start, _unlockableId, _prefab, "fuel chute"))
                return HostSpawnResult.Failed;

            return TryFindSpawnedChute(out root, out controller) ? HostSpawnResult.Spawned : HostSpawnResult.Failed;
        }

        /// <summary>
        /// From the <c>StartOfRound.SpawnUnlockable</c> prefix (<see cref="FuelChuteFurniturePatches"/>):
        /// vanilla instantiates the entry's prefab, and the chute's is inactive, so a spawn that does not wake it
        /// (DawnLib's save load spawns the chute's saved row on every load after the first) leaves a clone nobody
        /// can use. The entry is matched by its prefab, which is what vanilla instantiates, and its index stamped
        /// on the prefab, as the turret console's spawn does; then rule 1a decides. Wake: the prefab stays active
        /// until <see cref="EndVanillaSpawn"/>. Skip: the caller skips vanilla's spawn.
        /// </summary>
        internal static FuelChuteSpawnGate BeginVanillaSpawn(int unlockableIndex)
        {
            UnlockableItem entry = ShipFurnitureUnlockable.GetListEntry(StartOfRound.Instance, unlockableIndex);
            bool chuteEntry = _prefab != null && entry != null && ReferenceEquals(entry.prefabObject, _prefab);
            if (chuteEntry)
                ShipFurnitureUnlockable.StampUnlockableId(_prefab, unlockableIndex);

            // Vanilla spawns unlockables on the server only, so this is the host's fuel policy.
            FuelChuteSpawnGate gate = FuelChutePlacementRules.ResolveSpawnGate(chuteEntry,
                chuteEntry && ShipSystemsController.IsFuelSystemEnabled(), _prefab != null && _prefab.activeSelf);
            if (gate == FuelChuteSpawnGate.Wake)
                _prefab.SetActive(true);
            else if (gate == FuelChuteSpawnGate.Skip)
                ShipSystemsBootstrap.Log?.LogInfo("[LGUShipSystems.FuelChute] Fuel chute not spawned: the host's fuel system is off.");
            return gate;
        }

        /// <summary>From the SpawnUnlockable finalizer: a prefab woken for the call sleeps again, thrown or not.</summary>
        internal static void EndVanillaSpawn(bool woke)
        {
            if (woke && _prefab != null)
                _prefab.SetActive(false);
        }

        /// <summary>
        /// Every peer, as its controller takes the chute: the furniture chute is made live and set up
        /// as placeable furniture; then the host (or an offline process) decides its pose
        /// (<see cref="PlaceHostChute"/>), while a client keeps the pose the host's spawn, pose sync and
        /// ClientRpcs give it. The factory chute (no AutoParentToShip) only logs where it is.
        /// </summary>
        internal static void ConfigureSpawnedChute(GameObject root, FuelChuteController controller)
        {
            if (root == null)
                return;

            EnsureRegistered();
            // Netcode builds a client's replica from that client's inactive prefab, and a clone spawned
            // without the wake is inactive too: neither runs AutoParentToShip or the controller until activated.
            if (!root.activeSelf)
                root.SetActive(true);
            // Clones copy the prefab's HideAndDontSave. Vanilla's FindObjectsOfType sweeps (the late-join pose
            // sync, the fired suck-out) skip DontSave objects, and a DontSave object outlives its scene.
            root.hideFlags = HideFlags.None;
            ShipFurnitureUnlockable.StampUnlockableId(root, _unlockableId);
            EnsureGroundFloorGuard(root);

            AutoParentToShip parent = root.GetComponent<AutoParentToShip>();
            if (parent != null)
            {
                parent.overrideOffset = true;
                parent.startingPosition = ResolveDefaultLocalPosition();
                parent.startingRotation = FuelChutePlacementRules.DefaultEuler;
                parent.disableObject = false;
            }

            PlaceableShipObject[] placeables = root.GetComponentsInChildren<PlaceableShipObject>(true);
            for (int i = 0; i < placeables.Length; i++)
            {
                PlaceableShipObject placeable = placeables[i];
                if (placeable == null)
                    continue;

                placeable.unlockableID = _unlockableId;
                placeable.AllowPlacementOnWalls = false;
                placeable.AllowPlacementOnCounters = false;
                placeable.yOffset = 0.025f;
            }

            if (parent == null)
            {
                LogPlacement(root, "configured", "factory");
            }
            else if (NetworkRole.IsServerOrNoManager())
            {
                PlaceHostChute(root, "configured");
            }
            else
            {
                parent.MoveToOffset();
                LogPlacement(root, "configured", "host");
            }
        }

        /// <summary>
        /// Host: the chute keeps the saved placement vanilla's spawn applied when rule 1b accepts
        /// it, and otherwise takes the current layout's default on every peer (a firing's zeroed pose
        /// included). The entry stays unlocked (DawnLib's load and vanilla's ResetUnlockablesListValues clear
        /// the flag), the chute moves now, and the placement is logged with its source.
        /// </summary>
        internal static void PlaceHostChute(GameObject root, string phase)
        {
            StartOfRound start = StartOfRound.Instance;
            Transform ship = start != null ? start.elevatorTransform : null;
            AutoParentToShip parent = root != null ? root.GetComponent<AutoParentToShip>() : null;
            UnlockableItem item = ShipFurnitureUnlockable.GetListEntry(start, _unlockableId);
            if (ship == null || parent == null || item == null)
                return;

            // PlaceShipObject writes the pose it applied back to the entry, so after vanilla's spawn the entry
            // holds the saved pose it used (DawnLib's row or the ES3 keys), or zero for none.
            FuelChutePoseSource source = FuelChutePlacementRules.ResolvePoseSource(item.placedPosition, item.placedRotation,
                IsInsideShipBounds(item.placedPosition), ship.InverseTransformPoint(item.placedPosition).y);
            string sourceName = "saved";
            if (source == FuelChutePoseSource.Default)
                sourceName = PlaceAtLayoutDefault(root, ResolveChuteLayout()) ? "default" : "default unplaced (no build-mode manager)";

            item.hasBeenUnlockedByPlayer = true;
            parent.MoveToOffset();
            LogPlacement(root, phase, sourceName);
        }

        /// <summary>
        /// Host: a hull change runs no chute code, so the host's probe asks rule 1d once a new
        /// layout holds; Follow places the chute at the new layout's default on every peer. True when it moved.
        /// </summary>
        internal static bool FollowHullLayout(GameObject root, ShipLayoutType previousLayout, ShipLayoutType layout)
        {
            StartOfRound start = StartOfRound.Instance;
            Transform ship = start != null ? start.elevatorTransform : null;
            AutoParentToShip parent = root != null ? root.GetComponent<AutoParentToShip>() : null;
            if (ship == null || parent == null)
                return false;

            // PlaceShipObject leaves the root's ship-frame pose in the offsets AutoParentToShip holds it at.
            Vector3 held = parent.positionOffset;
            Vector3 forward = Quaternion.Euler(parent.rotationOffset) * Vector3.forward;
            float heldYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            // MoveToOffset's world position for the held offset.
            bool heldInside = IsInsideShipBounds(ship.position + ship.rotation * held);
            FuelChuteHullFollow follow = FuelChutePlacementRules.ResolveHullFollow(held, heldYaw,
                FuelChutePlacementRules.DefaultLocal(previousLayout), FuelChutePlacementRules.DefaultLocal(layout), heldInside);
            if (follow != FuelChuteHullFollow.Follow || !PlaceAtLayoutDefault(root, layout))
                return false;

            parent.MoveToOffset();
            LogPlacement(root, "layout " + previousLayout + " to " + layout, "follow");
            return true;
        }

        /// <summary>True while this peer's build mode is placing the chute: that confirm owns the pose.</summary>
        internal static bool IsLocallyPlacing()
        {
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            return manager != null && manager.InBuildMode && IsFuelChutePlaceable(ShipFurnitureUnlockable.GetPlacingObject(manager));
        }

        /// <summary>
        /// Host: places the chute at <paramref name="layout"/>'s default with vanilla's PlaceShipObject
        /// (the offsets, and the entry's in-memory pose DawnLib saves and the late-join sync sends) and relays it
        /// with PlaceShipObjectClientRpc, as the turret console's PlaceEverywhere does; the mover's id keeps the
        /// host from applying it twice. False without a build-mode manager or the chute's handle.
        /// </summary>
        private static bool PlaceAtLayoutDefault(GameObject root, ShipLayoutType layout)
        {
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            Transform ship = StartOfRound.Instance != null ? StartOfRound.Instance.elevatorTransform : null;
            PlaceableShipObject placeable = root != null ? root.GetComponentInChildren<PlaceableShipObject>(true) : null;
            if (manager == null || ship == null || placeable == null || placeable.parentObject == null)
                return false;

            // The handle and the placement mesh sit at the root's origin, so the placement pose is the root's.
            Vector3 position = ship.TransformPoint(FuelChutePlacementRules.DefaultLocal(layout));
            Vector3 euler = (ship.rotation * Quaternion.Euler(FuelChutePlacementRules.DefaultEuler)).eulerAngles;
            manager.PlaceShipObject(position, euler, placeable, placementSFX: false);

            NetworkObject networkObject = root.GetComponent<NetworkObject>();
            GameNetworkManager network = GameNetworkManager.Instance;
            if (networkObject != null && networkObject.IsSpawned && network != null && network.localPlayerController != null)
                manager.PlaceShipObjectClientRpc(position, euler, new NetworkObjectReference(networkObject), (int)network.localPlayerController.playerClientId);
            return true;
        }

        internal static bool IsFuelChutePlaceable(PlaceableShipObject placeable)
        {
            return placeable != null && _unlockableId >= 0 && placeable.unlockableID == _unlockableId;
        }

        /// <summary>
        /// The build-mode guard's test, rule 1b's location test: a ghost the next load
        /// would reset to the default (outside the hull, or off the lower floor) is refused.
        /// </summary>
        internal static bool IsGroundFloorPosition(Vector3 worldPosition)
        {
            Transform ship = StartOfRound.Instance != null ? StartOfRound.Instance.elevatorTransform : null;
            if (ship == null)
                return IsInsideShipBounds(worldPosition);

            return FuelChutePlacementRules.IsGroundFloorPlacement(IsInsideShipBounds(worldPosition), ship.InverseTransformPoint(worldPosition).y);
        }

        private static bool IsInsideShipBounds(Vector3 worldPosition)
        {
            StartOfRound start = StartOfRound.Instance;
            if (start == null)
                return true;
            if (start.shipInnerRoomBounds != null)
                return start.shipInnerRoomBounds.bounds.Contains(worldPosition);
            return start.shipBounds != null && start.shipBounds.bounds.Contains(worldPosition);
        }

        /// <summary>
        /// The hull layout the chute's default belongs to, the fixture layout of the +Z (Right) face
        /// (<see cref="ShipLayoutManager.FixtureLayout"/>, from the applied <see cref="ShipLayoutManager.CurrentLayout"/>
        /// and <see cref="ShipLayoutManager.CurrentWiderSide"/>, set by the guarded rebuild on host and client): the
        /// modded default at z -4.1 lies past the vanilla +Z inner wall, so a Left-only Wider hull keeps the vanilla
        /// default. The one place a side-aware hull answers for the chute.
        /// </summary>
        internal static ShipLayoutType ResolveChuteLayout()
        {
            return ShipLayoutManager.FixtureLayout(HullFace.Right);
        }

        /// <summary>The shipped rest pose for the applied hull (rule 1c).</summary>
        private static Vector3 ResolveDefaultLocalPosition()
        {
            return FuelChutePlacementRules.DefaultLocal(ResolveChuteLayout());
        }

        /// <summary>
        /// One line per placement so a future re-tune needs no save decryption:
        /// reports the pose in the ship frame, which is the frame the defaults are written in,
        /// and where it came from.
        /// </summary>
        private static void LogPlacement(GameObject root, string phase, string source)
        {
            if (root == null)
                return;

            Transform ship = StartOfRound.Instance != null ? StartOfRound.Instance.elevatorTransform : null;
            Vector3 local = ship != null
                ? ship.InverseTransformPoint(root.transform.position)
                : root.transform.position;
            Vector3 localEuler = ship != null
                ? (Quaternion.Inverse(ship.rotation) * root.transform.rotation).eulerAngles
                : root.transform.rotation.eulerAngles;

            ShipSystemsBootstrap.Log?.LogInfo(
                $"[LGUShipSystems.FuelChute] Placed at ship-local ({local.x:F4}, {local.y:F4}, {local.z:F4}) " +
                $"euler ({localEuler.x:F1}, {localEuler.y:F1}, {localEuler.z:F1}) " +
                $"phase={phase} source={source} layout={ResolveChuteLayout()}.");
        }

        private static void EnsurePrefabBuilt()
        {
            if (_prefab != null)
                return;

            GameObject root = FuelChuteControllerFactory.CreateRuntimeObject(PrefabName);
            // Prefab build can run before StartOfRound exists; ResolveDefaultLocalPosition then
            // reports the vanilla hull, and the host decides the real pose at configure.
            Vector3 prefabLocal = ResolveDefaultLocalPosition();
            AutoParentToShip parent = ShipFurnitureUnlockable.ConfigurePrefabRoot(root, PrefabName, prefabLocal, FuelChutePlacementRules.DefaultEuler);

            ConfigurePlaceableHandle(root, parent);
            EnsureGroundFloorGuard(root);
            _prefab = root;
        }

        private static void ConfigurePlaceableHandle(GameObject root, AutoParentToShip parent)
        {
            Transform existing = root.transform.Find("FuelChute_PlaceableHandle");
            GameObject handle = existing != null ? existing.gameObject : new GameObject("FuelChute_PlaceableHandle");
            handle.transform.SetParent(root.transform, false);
            handle.transform.localPosition = Vector3.zero;
            handle.transform.localRotation = Quaternion.identity;
            handle.transform.localScale = Vector3.one;
            handle.layer = ShipFurnitureUnlockable.PlaceableObjectLayer;
            FuelRuntimeUtility.SetTagSafe(handle, "PlaceableObject");

            BoxCollider placementCollider = handle.GetComponent<BoxCollider>() ?? handle.AddComponent<BoxCollider>();
            placementCollider.isTrigger = true;
            placementCollider.center = Vector3.zero;
            placementCollider.size = PlacementColliderSize;

            AudioSource audio = handle.GetComponent<AudioSource>() ?? handle.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 1f;
            audio.dopplerLevel = 0f;
            audio.minDistance = 1f;
            audio.maxDistance = 12f;

            MeshFilter mesh = CreatePlacementMeshProxy(root.transform);
            ConfigurePlaceableComponent(handle, parent, mesh, placementCollider);
            CreateSelectionColliderHandles(handle, placementCollider);
        }

        private static void CreateSelectionColliderHandles(GameObject handle, BoxCollider placementCollider)
        {
            if (handle == null)
                return;

            BoxCollider[] colliders = handle.GetComponents<BoxCollider>();
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null && colliders[i] != placementCollider)
                    UnityEngine.Object.Destroy(colliders[i]);
            }

            CreateSelectionColliderHandle(handle, "FuelChute_SelectHandle_North", SelectionHandleNorthPosition, SelectionHandleLongSize);
            CreateSelectionColliderHandle(handle, "FuelChute_SelectHandle_South", SelectionHandleSouthPosition, SelectionHandleLongSize);
            CreateSelectionColliderHandle(handle, "FuelChute_SelectHandle_East", SelectionHandleEastPosition, SelectionHandleSideSize);
            CreateSelectionColliderHandle(handle, "FuelChute_SelectHandle_West", SelectionHandleWestPosition, SelectionHandleSideSize);
        }

        private static void CreateSelectionColliderHandle(GameObject handle, string label, Vector3 center, Vector3 size)
        {
            _ = label;
            BoxCollider selectorCollider = handle.AddComponent<BoxCollider>();
            selectorCollider.isTrigger = false;
            selectorCollider.center = center;
            selectorCollider.size = size;
        }

        private static PlaceableShipObject ConfigurePlaceableComponent(GameObject handle, AutoParentToShip parent, MeshFilter mesh, BoxCollider placementCollider)
        {
            PlaceableShipObject placeable = handle.GetComponent<PlaceableShipObject>() ?? handle.AddComponent<PlaceableShipObject>();
            placeable.unlockableID = _unlockableId;
            placeable.parentObject = parent;
            placeable.mainMesh = mesh;
            placeable.mainTransform = mesh != null ? mesh.transform : handle.transform;
            placeable.placeObjectCollider = placementCollider;
            placeable.yOffset = 0.025f;
            placeable.overrideWallOffset = false;
            placeable.wallOffset = 0f;
            placeable.AllowPlacementOnWalls = false;
            placeable.AllowPlacementOnCounters = false;
            placeable.doCollisionPointCheck = false;
            return placeable;
        }

        private static MeshFilter CreatePlacementMeshProxy(Transform parent)
        {
            GameObject proxy = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            proxy.name = "FuelChute_PlacementMeshProxy";
            proxy.transform.SetParent(parent, false);
            proxy.transform.localPosition = Vector3.zero;
            proxy.transform.localRotation = Quaternion.identity;
            proxy.transform.localScale = new Vector3(1.4f, 0.05f, 1.4f);
            Collider collider = proxy.GetComponent<Collider>();
            if (collider != null)
                UnityEngine.Object.Destroy(collider);
            Renderer renderer = proxy.GetComponent<Renderer>();
            if (renderer != null)
                renderer.enabled = false;
            return proxy.GetComponent<MeshFilter>();
        }

        // DawnLib owns the ship-unlockable save file; see ShipFurnitureUnlockable.TryDefineDawnUnlockable.
        private static void EnsureUnlockableDefined()
        {
            if (_unlockable != null)
                return;

            _unlockable = new UnlockableItem();
            ShipFurnitureUnlockable.ConfigureUnlockable(_unlockable, UnlockableName, _prefab);
            if (!_dawnUnlockableDefined)
                _dawnUnlockableDefined = ShipFurnitureUnlockable.TryDefineDawnUnlockable(_unlockable, DawnNamespace, DawnUnlockableKey, "fuel chute");
        }

        private static void EnsureUnlockableRegistered()
        {
            StartOfRound start = StartOfRound.Instance;
            if (start == null || start.unlockablesList == null || start.unlockablesList.unlockables == null)
                return;

            EnsureUnlockableDefined();
            _unlockableId = ShipFurnitureUnlockable.RegisterInList(start.unlockablesList.unlockables, UnlockableName, _prefab, "fuel chute", ref _unlockable);
        }

        /// <summary>
        /// The chute already in the world: the instance vanilla tracks for the unlockable (host),
        /// else an enabled chute whose placeable handle carries the unlockable id (a client's
        /// replica, or a host chute vanilla does not track).
        /// </summary>
        internal static bool TryFindSpawnedChute(out GameObject root, out FuelChuteController controller)
        {
            root = null;
            controller = null;
            if (ShipFurnitureUnlockable.TryGetSpawnedInstance(_unlockableId, out GameObject spawned))
            {
                root = spawned;
                controller = spawned.GetComponentInChildren<FuelChuteController>(true);
                return controller != null;
            }

            // Not a scene-wide FindObjectsOfType<PlaceableShipObject>. The ship's children
            // would not do: AutoParentToShip furniture sits at the scene root and follows the ship
            // by offset, and the unlockables list holds no instances. The enabled-chute list holds
            // the same chutes FindObjectsOfType saw (active GameObjects only, never the inactive
            // prefab) for a walk over one or two entries.
            IReadOnlyList<FuelChuteController> chutes = FuelChuteController.EnabledChutes;
            for (int i = 0; i < chutes.Count; i++)
            {
                FuelChuteController candidate = chutes[i];
                if (candidate == null || candidate.gameObject == _prefab)
                    continue;

                PlaceableShipObject placeable = candidate.GetComponentInChildren<PlaceableShipObject>();
                if (!IsFuelChutePlaceable(placeable))
                    continue;

                root = placeable.parentObject != null ? placeable.parentObject.gameObject : placeable.gameObject;
                controller = root != null ? root.GetComponentInChildren<FuelChuteController>(true) : null;
                if (controller != null)
                    return true;
            }

            root = null;
            return false;
        }

        /// <summary>
        /// Client: the host's chute as Netcode spawned it here, from this peer's inactive prefab,
        /// so it is inactive and absent from <see cref="FuelChuteController.EnabledChutes"/>. A walk over the
        /// spawned NetworkObjects, never a scene-wide search; the caller rate-limits it.
        /// </summary>
        internal static bool TryFindSpawnedReplica(out GameObject root, out FuelChuteController controller)
        {
            root = null;
            controller = null;
            NetworkManager manager = NetworkManager.Singleton;
            NetworkSpawnManager spawns = manager != null ? manager.SpawnManager : null;
            if (spawns == null || _unlockableId < 0)
                return false;

            foreach (NetworkObject networkObject in spawns.SpawnedObjectsList)
            {
                if (networkObject == null || ReferenceEquals(networkObject.gameObject, _prefab))
                    continue;

                FuelChuteController candidate = networkObject.GetComponent<FuelChuteController>();
                if (candidate == null || !IsFuelChutePlaceable(candidate.GetComponentInChildren<PlaceableShipObject>(true)))
                    continue;

                root = networkObject.gameObject;
                controller = candidate;
                return true;
            }

            return false;
        }

        private static void EnsureGroundFloorGuard(GameObject root)
        {
            if (root != null && root.GetComponent<FuelChuteFurniturePlacementGuard>() == null)
                root.AddComponent<FuelChuteFurniturePlacementGuard>();
        }
    }

    internal sealed class FuelChuteFurniturePlacementGuard : MonoBehaviour
    {
        private void LateUpdate()
        {
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            if (manager == null || !manager.InBuildMode)
                return;

            PlaceableShipObject placingObject = ShipFurnitureUnlockable.GetPlacingObject(manager);
            if (!FuelChuteFurnitureRegistry.IsFuelChutePlaceable(placingObject))
                return;

            Transform ghost = manager.ghostObject;
            if (ghost == null || FuelChuteFurnitureRegistry.IsGroundFloorPosition(ghost.position))
                return;

            ShipFurnitureUnlockable.SetCanConfirmPosition(manager, false);
            ShipFurnitureUnlockable.SetGhostMaterial(manager, false);
        }
    }
}