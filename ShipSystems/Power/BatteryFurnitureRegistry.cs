using System.Collections.Generic;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// The exterior battery as hidden, always-owned vanilla furniture. Its network prefab is a
    /// lightweight anchor (no battery visuals or gameplay colliders) that vanilla build mode (B) picks
    /// up and places; the unlockable's placed pose is the furniture pose every peer renders the
    /// station at (<see cref="ExternalBatteryStation"/>), its layout hull mount the default. Registered
    /// unconditionally and in the same order on every peer, right after the fuel chute, so the
    /// unlockables-list index agrees across the session whatever each peer's config says.
    /// </summary>
    internal static class BatteryFurnitureRegistry
    {
        /// <summary>Stable forever: it names the vanilla save keys (ShipUnlockMoved_/Pos_/Rot_).</summary>
        internal const string UnlockableName = "Exterior Battery";
        private const string PrefabName = "LGUShipSystems_ExteriorBatteryFurniture";
        private const string DawnNamespace = "lgu_ship_systems";
        private const string DawnUnlockableKey = "exterior_battery";
        private const string LogLabel = "exterior battery";

        /// <summary>
        /// The bay in root-local metres: +X into the wall (0.36 m deep), +Y along it (2.53 m), +Z up
        /// it (1.18 m), at the station's mount scale.
        /// </summary>
        private static readonly Vector3 BaySize = new Vector3(0.36f, 2.53f, 1.18f) * BatteryHullMount.MountScale;

        /// <summary>Build mode rests a floor-placed root this far up: half the bay's height and 1 cm of clearance.</summary>
        private const float FloorYOffset = BatteryHullMount.BayHalfHeight * BatteryHullMount.MountScale + 0.01f;

        private static GameObject _prefab;
        private static UnlockableItem _unlockable;
        private static bool _dawnUnlockableDefined;
        private static int _unlockableId = -1;
        private static AudioClip _placeObjectSfx;
        private static StartOfRound _placeObjectSfxSearchedIn;

        internal static int UnlockableId => _unlockableId;

        /// <summary>
        /// Battery placements made through vanilla's PlaceShipObject on this peer, counted by
        /// <see cref="BatteryFurnitureBuildModePatch"/>. Only the host reads it, to see a placement that
        /// left the net pose unchanged. Monotonic; only compared for equality, so wrapping is harmless.
        /// </summary>
        internal static int PlacementSerial { get; private set; }

        internal static void NotePlacement()
        {
            PlacementSerial = unchecked(PlacementSerial + 1);
        }

        /// <summary>The outcome of <see cref="TrySpawnPreparedAnchor"/>.</summary>
        internal enum HostSpawnResult
        {
            Spawned,
            // An anchor exists now (a saved one restored, or one vanilla tracks): it is adopted, not spawned again.
            AnchorAppeared,
            // Vanilla's spawn could not be used: the battery keeps its default mount.
            Failed,
        }

        internal static void EnsureRegistered()
        {
            EnsurePrefabBuilt();
            FuelRuntimeUtility.RegisterNetworkPrefab(_prefab);
            EnsureUnlockableDefined();
            EnsureUnlockableRegistered();
            ShipFurnitureUnlockable.StampUnlockableId(_prefab, _unlockableId);
        }

        internal static bool IsBatteryPlaceable(PlaceableShipObject placeable)
        {
            return placeable != null && _unlockableId >= 0 && placeable.unlockableID == _unlockableId;
        }

        /// <summary>
        /// The unlockable's placed pose (vanilla world space; zero position when never moved or reset),
        /// read straight from its list entry: O(1), no allocation. False before registration, or when the
        /// entry at the registered index is no longer this unlockable.
        /// </summary>
        internal static bool TryGetPlacedPose(out Vector3 placedPosition, out Vector3 placedEuler)
        {
            placedPosition = Vector3.zero;
            placedEuler = Vector3.zero;
            UnlockableItem item = _unlockable;
            if (item == null || !ReferenceEquals(ShipFurnitureUnlockable.GetListEntry(StartOfRound.Instance, _unlockableId), item))
                return false;

            placedPosition = item.placedPosition;
            placedEuler = item.placedRotation;
            return true;
        }

        /// <summary>
        /// The host's FindAndPrepare stage after a lookup found no anchor: marks the hidden unlockable
        /// unlocked and out of storage. Its placed pose is left alone, so vanilla's spawn restores an
        /// in-memory or saved placement. False when this machine may not spawn or the entry is unusable.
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
            return true;
        }

        /// <summary>
        /// The host's VanillaSpawnUnlockable stage: <c>StartOfRound.SpawnUnlockable(id, useSavedPositionData:
        /// false)</c>, unchanged (Instantiate, the in-memory or ES3 placement, the NGO spawn and
        /// SpawnedShipUnlockables), and the anchor it spawned. An anchor that appeared since wins.
        /// </summary>
        internal static HostSpawnResult TrySpawnPreparedAnchor(out BatteryFurnitureAnchor anchor)
        {
            anchor = null;
            StartOfRound start = StartOfRound.Instance;
            if (start == null || _unlockableId < 0 || !NetworkRole.IsServerOrNoManager())
                return HostSpawnResult.Failed;

            if (TryFindSpawnedAnchor(out anchor))
                return HostSpawnResult.AnchorAppeared;

            // A live entry that carries no anchor: vanilla's spawn would throw on the duplicate key.
            if (!ShipFurnitureUnlockable.TryClearStaleSpawnedEntry(start, _unlockableId))
                return HostSpawnResult.Failed;

            if (!ShipFurnitureUnlockable.TryInvokeSpawnUnlockable(start, _unlockableId, _prefab, LogLabel))
                return HostSpawnResult.Failed;

            return TryFindSpawnedAnchor(out anchor) ? HostSpawnResult.Spawned : HostSpawnResult.Failed;
        }

        /// <summary>
        /// The anchor already in the world: the instance vanilla tracks for the unlockable (host), else an
        /// enabled anchor whose handle carries the unlockable id (a client's replica). Never a scene-wide
        /// FindObjectsOfType: the enabled-anchor list holds one or two entries.
        /// </summary>
        internal static bool TryFindSpawnedAnchor(out BatteryFurnitureAnchor anchor)
        {
            anchor = null;
            if (ShipFurnitureUnlockable.TryGetSpawnedInstance(_unlockableId, out GameObject spawned))
            {
                anchor = spawned.GetComponent<BatteryFurnitureAnchor>();
                if (anchor != null)
                    return true;
            }

            IReadOnlyList<BatteryFurnitureAnchor> anchors = BatteryFurnitureAnchor.EnabledAnchors;
            for (int i = 0; i < anchors.Count; i++)
            {
                BatteryFurnitureAnchor candidate = anchors[i];
                if (candidate == null || candidate.gameObject == _prefab || !IsBatteryPlaceable(candidate.Placeable))
                    continue;

                anchor = candidate;
                return true;
            }

            anchor = null;
            return false;
        }

        /// <summary>The enabled, unparked anchor the local build mode can pick up, if any.</summary>
        internal static bool TryGetActiveAnchor(out BatteryFurnitureAnchor anchor)
        {
            IReadOnlyList<BatteryFurnitureAnchor> anchors = BatteryFurnitureAnchor.EnabledAnchors;
            for (int i = 0; i < anchors.Count; i++)
            {
                BatteryFurnitureAnchor candidate = anchors[i];
                if (candidate == null || candidate.gameObject == _prefab || candidate.Parent == null ||
                    candidate.Parent.disableObject || !IsBatteryPlaceable(candidate.Placeable))
                {
                    continue;
                }

                anchor = candidate;
                return true;
            }

            anchor = null;
            return false;
        }

        /// <summary>
        /// The station's adoption of an anchor, on the host after its spawn stage and on a client from the
        /// world probe: the id stamp, the guard, and the station's own default as the pose vanilla resets
        /// to. The placed pose is not touched; the station snaps the offsets to its effective pose.
        /// </summary>
        internal static void ConfigureSpawnedAnchor(BatteryFurnitureAnchor anchor, Vector3 defaultLocalPosition,
            Quaternion defaultLocalRotation, float wallOffset)
        {
            if (anchor == null)
                return;

            GameObject root = anchor.gameObject;
            // Vanilla's own load-time spawn instantiates the inactive prefab as it is; furniture is never
            // deactivated by vanilla, so an inactive instance is only that.
            if (!root.activeSelf)
                root.SetActive(true);

            ShipFurnitureUnlockable.StampUnlockableId(root, _unlockableId);
            anchor.CacheComponents();
            if (root.GetComponent<BatteryFurniturePlacementGuard>() == null)
                root.AddComponent<BatteryFurniturePlacementGuard>();

            AutoParentToShip parent = anchor.Parent;
            if (parent != null)
            {
                parent.overrideOffset = true;
                parent.startingPosition = defaultLocalPosition;
                parent.startingRotation = defaultLocalRotation.eulerAngles;
            }

            PlaceableShipObject placeable = anchor.Placeable;
            if (placeable != null)
            {
                placeable.unlockableID = _unlockableId;
                placeable.wallOffset = wallOffset;
                if (placeable.placeObjectSFX == null)
                    placeable.placeObjectSFX = FindVanillaPlaceObjectSfx();
            }
        }

        // Once per ship scene, at adoption: any vanilla placeable's clip, so confirming a placement
        // sounds like the rest of the ship's furniture. Left null when there is none.
        private static AudioClip FindVanillaPlaceObjectSfx()
        {
            if (_placeObjectSfx != null)
                return _placeObjectSfx;

            StartOfRound start = StartOfRound.Instance;
            if (start == null || ReferenceEquals(start, _placeObjectSfxSearchedIn))
                return null;

            _placeObjectSfxSearchedIn = start;
            PlaceableShipObject[] placeables = Object.FindObjectsOfType<PlaceableShipObject>();
            for (int i = 0; i < placeables.Length; i++)
            {
                PlaceableShipObject placeable = placeables[i];
                if (placeable != null && placeable.placeObjectSFX != null && !IsBatteryPlaceable(placeable))
                {
                    _placeObjectSfx = placeable.placeObjectSFX;
                    break;
                }
            }

            return _placeObjectSfx;
        }

        private static void EnsurePrefabBuilt()
        {
            if (_prefab != null)
                return;

            // The surveyed Vanilla mount is the prefab's default offset; the station replaces it with the
            // live layout's default (and the placed pose) as soon as it adopts the anchor.
            BatteryMountSpec vanilla = BatteryHullMount.GetSpec("Vanilla", WiderShipSide.Both);
            BatteryHullMount.ComputePose(BatteryHullMount.SpotFromLadder(vanilla, vanilla.LadderX), BatteryHullMount.FallbackOutwardNormal,
                Vector3.up, BatteryHullMount.DefaultRearExtent, BatteryHullMount.MountScale,
                out Vector3 localPosition, out Quaternion localRotation);

            GameObject root = new GameObject(PrefabName);
            AutoParentToShip parent = ShipFurnitureUnlockable.ConfigurePrefabRoot(root, PrefabName, localPosition, localRotation.eulerAngles);
            root.AddComponent<BatteryFurnitureAnchor>();
            ConfigurePlaceableHandle(root, parent);
            root.AddComponent<BatteryFurniturePlacementGuard>();
            _prefab = root;
        }

        // The handle sits at the root origin with identity rotation, so vanilla's placement maths
        // (placedPosition = ghost = collider = root) keeps the root on the placed pose.
        private static void ConfigurePlaceableHandle(GameObject root, AutoParentToShip parent)
        {
            GameObject handle = new GameObject("ExteriorBattery_PlaceableHandle");
            handle.transform.SetParent(root.transform, false);
            handle.transform.localPosition = Vector3.zero;
            handle.transform.localRotation = Quaternion.identity;
            handle.transform.localScale = Vector3.one;
            handle.layer = ShipFurnitureUnlockable.PlaceableObjectLayer;
            FuelRuntimeUtility.SetTagSafe(handle, "PlaceableObject");

            BoxCollider placementCollider = handle.AddComponent<BoxCollider>();
            placementCollider.isTrigger = true;
            placementCollider.center = Vector3.zero;
            placementCollider.size = BaySize;

            // Vanilla's selection ray ignores triggers: a solid box over the bay on the placeable layer,
            // which no player interact, weapon, stand-search or drop-search mask includes.
            BoxCollider selectionCollider = handle.AddComponent<BoxCollider>();
            selectionCollider.isTrigger = false;
            selectionCollider.center = Vector3.zero;
            selectionCollider.size = BaySize;

            AudioSource audio = handle.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 1f;
            audio.dopplerLevel = 0f;
            audio.minDistance = 1f;
            audio.maxDistance = 12f;

            MeshFilter mesh = CreatePlacementMeshProxy(root.transform);
            PlaceableShipObject placeable = handle.AddComponent<PlaceableShipObject>();
            placeable.unlockableID = _unlockableId;
            placeable.parentObject = parent;
            placeable.mainMesh = mesh;
            placeable.mainTransform = mesh.transform;
            placeable.placeObjectCollider = placementCollider;
            placeable.yOffset = FloorYOffset;
            placeable.AllowPlacementOnWalls = true;
            placeable.overrideWallOffset = true;
            placeable.wallOffset = BatteryHullMount.DefaultRearExtent * BatteryHullMount.MountScale;
            placeable.AllowPlacementOnCounters = false;
            placeable.doCollisionPointCheck = false;
        }

        // The ghost and selection outline copy this hidden box: the bay's size, centred on the root.
        private static MeshFilter CreatePlacementMeshProxy(Transform parent)
        {
            GameObject proxy = GameObject.CreatePrimitive(PrimitiveType.Cube);
            proxy.name = "ExteriorBattery_PlacementMeshProxy";
            proxy.transform.SetParent(parent, false);
            proxy.transform.localPosition = Vector3.zero;
            proxy.transform.localRotation = Quaternion.identity;
            proxy.transform.localScale = BaySize;
            Collider collider = proxy.GetComponent<Collider>();
            if (collider != null)
                Object.Destroy(collider);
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
                _dawnUnlockableDefined = ShipFurnitureUnlockable.TryDefineDawnUnlockable(_unlockable, DawnNamespace, DawnUnlockableKey, LogLabel);
        }

        private static void EnsureUnlockableRegistered()
        {
            StartOfRound start = StartOfRound.Instance;
            if (start == null || start.unlockablesList == null || start.unlockablesList.unlockables == null)
                return;

            EnsureUnlockableDefined();
            _unlockableId = ShipFurnitureUnlockable.RegisterInList(start.unlockablesList.unlockables, UnlockableName, _prefab, LogLabel, ref _unlockable);
        }
    }
}
