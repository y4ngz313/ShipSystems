using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Assets;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// The turret console as hidden vanilla furniture that players move with build mode (B).
    /// Unlike the battery and the chute it exists only while TURRET is unlocked: the host spawns it through
    /// vanilla's own <c>StartOfRound.SpawnUnlockable</c> and despawns it at level 0
    /// (<c>ShipSystemsController.TurretConsoleStaging</c>). Its network prefab is a generated root whose
    /// handle, interact trigger and operator stand never depend on the console bundle, which is only the
    /// <c>Visual</c> child. Registered unconditionally on every peer right after the battery, so the
    /// unlockables-list index agrees across the session.
    /// </summary>
    internal static class TurretConsoleFurnitureRegistry
    {
        // Logged once per process: the default pose found no wall behind its panel.
        private static bool _wallMissLogged;
        // The console's network-prefab warning, once per session.
        private static readonly TurretConsolePrefabWarning PrefabWarning = new TurretConsolePrefabWarning();
        /// <summary>The guard's floor probe reaches from where the camera hits the wall.</summary>
        internal const float GuardFloorProbeMetres = 6f;

        private static readonly RaycastHit[] ProbeHits = new RaycastHit[16];
        private static readonly RaycastHit[] FloorProbeHits = new RaycastHit[16];
        private static readonly TurretConsoleFloorCandidate[] FloorCandidates = new TurretConsoleFloorCandidate[16];
        // Every hull floor (vanilla ShipInside, Wider left/right_vanila, TwoStory Floor0/Floor1) is on the Room
        // layer; resolved once, 8 when the layer has no name.
        private const int RoomLayerFallback = 8;
        private static int _shipFloorMask;

        private static GameObject _prefab;
        private static UnlockableItem _unlockable;
        private static bool _dawnUnlockableDefined;
        private static int _unlockableId = -1;
        private static AudioClip _placeObjectSfx;
        private static StartOfRound _placeObjectSfxSearchedIn;
        // The host's own PlaceShipObject in flight (PlaceEverywhere), named for the truth log.
        private static string _placementReason;
        private static Material _fallbackMaterial;

        internal static int UnlockableId => _unlockableId;

        /// <summary>The outcome of <see cref="TrySpawnPreparedConsole"/>.</summary>
        internal enum HostSpawnResult
        {
            Spawned,
            // A console exists now (a saved one vanilla restored, or one vanilla tracks): no second spawn.
            ConsoleAppeared,
            Failed,
        }

        internal static void EnsureRegistered()
        {
            EnsurePrefabBuilt();
            FuelRuntimeUtility.RegisterNetworkPrefab(_prefab);
            WarnIfNetworkPrefabUnregistered();
            EnsureUnlockableDefined();
            EnsureUnlockableRegistered();
            ShipFurnitureUnlockable.StampUnlockableId(_prefab, _unlockableId);
        }

        /// <summary>
        /// Once per session: a warning when the console's network prefab has no hash or is not in Netcode's
        /// prefab list. Checked only with the ship scene loaded, where a session runs and registration is done:
        /// before it, with no NetworkManager yet, the prefab legitimately waits in LethalLib's own list until
        /// LethalLib's GameNetworkManager.Start hook, and once a NetworkManager exists
        /// <see cref="FuelRuntimeUtility.RegisterNetworkPrefab"/> adds it directly.
        /// </summary>
        private static void WarnIfNetworkPrefabUnregistered()
        {
            if (_prefab == null || StartOfRound.Instance == null)
                return;

            NetworkManager manager = NetworkManager.Singleton;
            NetworkConfig config = manager != null ? manager.NetworkConfig : null;
            if (config == null)
                return;

            NetworkObject networkObject = _prefab.GetComponent<NetworkObject>();
            uint hash = networkObject != null ? networkObject.PrefabIdHash : 0u;
            bool listed = config.Prefabs.Contains(_prefab);
            if (!PrefabWarning.ShouldWarn(hash != 0u, listed))
                return;

            ShipSystemsBootstrap.Log?.LogWarning(
                $"[LGUShipSystems.TurretConsole] Network prefab {TurretConsoleSpec.PrefabName} is not registered with Netcode (hash {hash}, " +
                $"in the prefab list: {listed}); other players will not see the turret console.");
        }

        /// <summary>Disconnect: the next session's network-prefab check may warn again.</summary>
        internal static void ResetSession()
        {
            PrefabWarning.Reset();
        }

        internal static bool IsConsolePlaceable(PlaceableShipObject placeable)
        {
            return placeable != null && _unlockableId >= 0 && placeable.unlockableID == _unlockableId;
        }

        /// <summary>
        /// The console already in the world: the instance vanilla tracks for the unlockable (host), else an
        /// enabled console whose handle carries the unlockable id. Never a scene-wide FindObjectsOfType.
        /// </summary>
        internal static bool TryFindSpawnedConsole(out TurretConsole console)
        {
            console = null;
            if (ShipFurnitureUnlockable.TryGetSpawnedInstance(_unlockableId, out GameObject spawned))
            {
                console = spawned.GetComponent<TurretConsole>();
                if (console != null)
                    return true;
            }

            List<TurretConsole> consoles = TurretConsole.Enabled;
            for (int i = 0; i < consoles.Count; i++)
            {
                TurretConsole candidate = consoles[i];
                if (candidate == null || !IsConsolePlaceable(candidate.Placeable))
                    continue;

                console = candidate;
                return true;
            }

            console = null;
            return false;
        }

        /// <summary>
        /// The host's FindAndPrepare stage after a lookup found no console: marks the hidden unlockable
        /// unlocked (<see cref="ConfigureSpawned"/> takes it out of storage as the spawned console enables).
        /// Its placed pose is left alone, so vanilla's spawn restores an in-memory or saved placement; the
        /// Configure stage validates it.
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
            return true;
        }

        /// <summary>
        /// The host's VanillaSpawnUnlockable stage: <c>StartOfRound.SpawnUnlockable(id, useSavedPositionData:
        /// false)</c>, unchanged (Instantiate, the in-memory or ES3 placement, the NGO spawn and
        /// SpawnedShipUnlockables), and the console it spawned. A console that appeared since wins.
        /// </summary>
        internal static HostSpawnResult TrySpawnPreparedConsole(out TurretConsole console)
        {
            console = null;
            StartOfRound start = StartOfRound.Instance;
            if (start == null || _unlockableId < 0 || !NetworkRole.IsServerOrNoManager())
                return HostSpawnResult.Failed;

            if (TryFindSpawnedConsole(out console))
                return HostSpawnResult.ConsoleAppeared;

            if (!ShipFurnitureUnlockable.TryClearStaleSpawnedEntry(start, _unlockableId))
                return HostSpawnResult.Failed;

            if (!ShipFurnitureUnlockable.TryInvokeSpawnUnlockable(start, _unlockableId, _prefab, TurretConsoleSpec.LogLabel))
                return HostSpawnResult.Failed;

            return TryFindSpawnedConsole(out console) ? HostSpawnResult.Spawned : HostSpawnResult.Failed;
        }

        /// <summary>
        /// Before every vanilla <c>StartOfRound.SpawnUnlockable</c> of the console (the save-load one included):
        /// stamps the entry's list index on the template, which the clone copies. The entry is matched by its
        /// prefab, which is what vanilla instantiates, not the cached id. The scene's Awake postfixes and the
        /// <c>StartOfRound.Start</c> prefix (<c>Layout.Patches</c>) have already stamped the entry's index on the prefab
        /// before the first <c>LoadUnlockables</c>, replacing the index + 1 DawnLib's Terminal.Awake left there; stamping
        /// it again here keeps vanilla's saved-pose <c>PlaceShipObject</c> inside the spawn on this entry.
        /// </summary>
        internal static void StampVanillaSpawnIndex(int unlockableIndex)
        {
            UnlockableItem entry = ShipFurnitureUnlockable.GetListEntry(StartOfRound.Instance, unlockableIndex);
            if (_prefab != null && entry != null && ReferenceEquals(entry.prefabObject, _prefab))
                ShipFurnitureUnlockable.StampUnlockableId(_prefab, unlockableIndex);
        }

        /// <summary>
        /// Every peer, as an instance enables: the hide flags it copied from the template cleared, the id stamp,
        /// the list entry out of storage and vanilla's placement sound.
        /// </summary>
        internal static void ConfigureSpawned(TurretConsole console)
        {
            if (console == null)
                return;

            // No index yet: the console's entry was not in the list at the scene's Awake, and a joiner's copy enables
            // before StartOfRound.Start. Only the console registers here, and only an entry already in the list; the
            // Start prefix registers all three hidden furniture in one order and appends what is missing. With no
            // entry the id stays -1, and nothing below stamps the copy or touches a list entry.
            if (_unlockableId < 0)
                ShipFurnitureUnlockable.EnsureConsoleRegisteredIfInserted();

            // Vanilla's FindObjectsOfType sweeps (storage return, the late-join pose sync) and Netcode's shutdown
            // cleanup skip DontSave objects, and a DontSave object outlives its scene.
            console.gameObject.hideFlags = HideFlags.None;
            ShipFurnitureUnlockable.StampUnlockableId(console.gameObject, _unlockableId);
            // A live console is never stored. A store or a stored save marks the entry on every peer, and a peer
            // still holding the mark refuses vanilla's PlaceShipObjectClientRpc for this console.
            UnlockableItem item = ShipFurnitureUnlockable.GetListEntry(StartOfRound.Instance, _unlockableId);
            if (item != null)
                item.inStorage = false;
            PlaceableShipObject placeable = console.Placeable;
            if (placeable != null && placeable.placeObjectSFX == null)
                placeable.placeObjectSFX = FindVanillaPlaceObjectSfx();
        }

        /// <summary>
        /// The host's Configure stage: a valid saved placement (vanilla's, restored by its spawn) or this
        /// layout's default, placed by vanilla's PlaceShipObject on the host and relayed with its ClientRpc
        /// so every peer (and every later joiner, through vanilla's unlockable sync) holds the same pose.
        /// </summary>
        internal static bool TryPlaceHostConsole(TurretConsole console, out TurretConsoleDefaultPose resolvedDefault, out string detail)
        {
            resolvedDefault = default;
            detail = null;

            StartOfRound start = StartOfRound.Instance;
            Transform ship = start != null ? start.elevatorTransform : null;
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            PlaceableShipObject placeable = console != null ? console.Placeable : null;
            UnlockableItem item = ShipFurnitureUnlockable.GetListEntry(start, _unlockableId);
            if (ship == null || manager == null || placeable == null || item == null)
            {
                detail = "no ship, build mode manager, handle or list entry";
                return false;
            }

            resolvedDefault = ResolveDefaultPose(ship, console.transform);
            TurretConsolePoseSource source = TurretConsolePlacement.ResolvePoseSource(item.placedPosition, item.placedRotation,
                IsInsideShipRoom(start, item.placedPosition));
            if (source == TurretConsolePoseSource.Saved)
            {
                // Vanilla saved the handle's world pose; X/Z and yaw stay, the height is re-levelled.
                Vector3 savedHandle = TurretConsolePlacement.ToAutoParentOffset(ElevatorFrame(ship), item.placedPosition);
                float savedYaw = TurretConsolePlacement.YawOf(ship.InverseTransformDirection(Quaternion.Euler(item.placedRotation) * Vector3.forward));
                Vector3 savedRoot = TurretConsolePlacement.RootFromHandle(savedHandle, savedYaw);
                // Vanilla saves the default placement too: a console saved at the legacy default (panel C, inside
                // AirFilterThing at 2.42 m) takes the current layout's default instead.
                if (TurretConsolePlacement.IsLegacyDefaultPose(savedRoot, savedYaw) && PlaceAtDefault(console, resolvedDefault))
                {
                    console.LogTruth($"legacy-default: saved root {savedRoot:F3} yaw {savedYaw:0.#} -> {resolvedDefault}");
                    detail = $"pre-F9 default save at {savedRoot:F3} yaw {savedYaw:0.#}, placed at the default pose ({resolvedDefault})";
                    return true;
                }

                Vector3 levelled = LevelRoot(ship, savedRoot, savedYaw, resolvedDefault.Frame.UnsnappedLocal.y, console.transform,
                    out bool floorFound);
                SetResetPose(console, resolvedDefault);
                PlaceRootEverywhere(manager, console, placeable, ship, levelled, savedYaw, "saved pose");
                detail = $"saved pose, handle {savedHandle:F3} yaw {savedYaw:0.#}, root y {savedRoot.y:0.000} -> {levelled.y:0.000} " +
                         (floorFound ? "(ship floor)" : "(no ship floor: MonitorWall height)");
                return true;
            }

            PlaceAtDefault(console, resolvedDefault);
            detail = "default pose (" + resolvedDefault + ")";
            return true;
        }

        /// <summary>
        /// The host places the console at a layout default on every peer (and records it as vanilla's reset
        /// pose). False when there is no ship, build-mode manager or handle.
        /// </summary>
        internal static bool PlaceAtDefault(TurretConsole console, TurretConsoleDefaultPose pose)
        {
            StartOfRound start = StartOfRound.Instance;
            Transform ship = start != null ? start.elevatorTransform : null;
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            PlaceableShipObject placeable = console != null ? console.Placeable : null;
            if (ship == null || manager == null || placeable == null)
                return false;

            SetResetPose(console, pose);
            PlaceRootEverywhere(manager, console, placeable, ship, pose.RootLocal, pose.RootYaw, "default");
            return true;
        }

        /// <summary>
        /// The host re-levels a console a player put away from the layout default: its held root (the
        /// AutoParentToShip offsets) goes to <see cref="TurretConsoleSpec.ScreenCentreHeight"/> above the ship
        /// floor under its stand, X/Z and yaw kept, placed on every peer only when the height moves more than
        /// <see cref="TurretConsolePlacement.FollowDefaultMetres"/>. True when it moved; the detail carries the numbers.
        /// </summary>
        internal static bool TryRelevelHeldConsole(TurretConsole console, float fallbackRootY, out string detail)
        {
            detail = null;
            StartOfRound start = StartOfRound.Instance;
            Transform ship = start != null ? start.elevatorTransform : null;
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            PlaceableShipObject placeable = console != null ? console.Placeable : null;
            AutoParentToShip parent = console != null ? console.Parent : null;
            if (ship == null || manager == null || placeable == null || parent == null)
                return false;

            // PlaceShipObject leaves the root's ship-frame pose in the offsets AutoParentToShip holds it at.
            Vector3 held = parent.positionOffset;
            float heldYaw = TurretConsolePlacement.YawOf(Quaternion.Euler(parent.rotationOffset) * Vector3.forward);
            Vector3 levelled = LevelRoot(ship, held, heldYaw, fallbackRootY, console.transform, out bool floorFound);
            if (Mathf.Abs(levelled.y - held.y) <= TurretConsolePlacement.FollowDefaultMetres)
                return false;

            PlaceRootEverywhere(manager, console, placeable, ship, levelled, heldYaw, "relevel");
            detail = $"root {held:F3} yaw {heldYaw:0.#}, y {held.y:0.000} -> {levelled.y:0.000} " +
                     (floorFound ? "(ship floor)" : "(no ship floor: MonitorWall height)");
            return true;
        }

        /// <summary>
        /// A root at <see cref="TurretConsoleSpec.ScreenCentreHeight"/> above the ship floor under its stand
        /// (<see cref="TryProbeFloorUnderStand"/>), X/Z kept; with no ship floor, <paramref name="fallbackRootY"/>
        /// (the MonitorWall-derived height). AutoParentToShip frame.
        /// </summary>
        internal static Vector3 LevelRoot(Transform ship, Vector3 rootLocal, float rootYaw, float fallbackRootY, Transform self, out bool floorFound)
        {
            floorFound = TryProbeFloorUnderStand(ship, rootLocal, rootYaw, self, out float floorLocalY, out _);
            return new Vector3(rootLocal.x, TurretConsolePlacement.ScreenHeight(fallbackRootY, floorFound, floorLocalY), rootLocal.z);
        }

        /// <summary>
        /// The ship floor under a root's operator stand: <see cref="TryProbeShipFloor"/> from
        /// <see cref="TurretConsolePlacement.LevelProbeOrigin"/> down <see cref="TurretConsolePlacement.LevelProbeRise"/> plus
        /// <see cref="TurretConsoleSpec.StandProbeMetres"/>, the root and the floor height in AutoParentToShip's frame
        /// (<see cref="TurretConsolePlacement.ToAutoParentOffset"/>, what <c>positionOffset</c> holds).
        /// </summary>
        internal static bool TryProbeFloorUnderStand(Transform ship, Vector3 rootLocal, float rootYaw, Transform self, out float floorLocalY,
            out Vector3 floorWorld)
        {
            TurretConsoleElevatorFrame elevator = ElevatorFrame(ship);
            Vector3 originWorld = TurretConsolePlacement.FromAutoParentOffset(elevator, TurretConsolePlacement.LevelProbeOrigin(rootLocal, rootYaw));
            bool found = TryProbeShipFloor(originWorld, ship, TurretConsolePlacement.LevelProbeRise + TurretConsoleSpec.StandProbeMetres, self,
                out floorWorld);
            floorLocalY = found ? TurretConsolePlacement.ToAutoParentOffset(elevator, floorWorld).y : 0f;
            return found;
        }

        /// <summary>The elevator's world pose for the AutoParentToShip frame helpers.</summary>
        internal static TurretConsoleElevatorFrame ElevatorFrame(Transform ship)
        {
            return new TurretConsoleElevatorFrame(ship.position, ship.right, ship.up, ship.forward, ship.lossyScale);
        }

        /// <summary>
        /// On this peer after vanilla placed the console (the PlaceShipObject postfix) or its layout
        /// changed: the root vanilla left in <c>positionOffset</c> goes to <see cref="TurretConsoleSpec.ScreenCentreHeight"/>
        /// above the ship floor under its stand (<see cref="TurretConsolePlacement.TryEnforceScreenHeight"/>), X/Z and yaw
        /// kept, moved now (MoveToOffset) so same-frame readers see it, and the list entry's placedPosition moves with
        /// the root so a save (host) and a late joiner's sync carry it. Local only: every peer runs the same rule on
        /// the same handle and hull; no RPC. False, nothing written, with no ship floor, while the
        /// fired sequence sucks furniture out, for a disabled object, or when the height already holds.
        /// </summary>
        internal static bool TryEnforceScreenHeight(AutoParentToShip parent, out float fromY, out float toY)
        {
            fromY = 0f;
            toY = 0f;
            StartOfRound start = StartOfRound.Instance;
            Transform ship = start != null ? start.elevatorTransform : null;
            if (ship == null || parent == null || start.suckingFurnitureOutOfShip || parent.disableObject)
                return false;

            Vector3 vanillaRoot = parent.positionOffset;
            float yaw = TurretConsolePlacement.YawOf(Quaternion.Euler(parent.rotationOffset) * Vector3.forward);
            bool floorFound = TryProbeFloorUnderStand(ship, vanillaRoot, yaw, parent.transform, out float floorLocalY, out _);
            fromY = vanillaRoot.y;
            toY = vanillaRoot.y;
            if (!TurretConsolePlacement.TryEnforceScreenHeight(vanillaRoot, floorFound, floorLocalY, out Vector3 levelled))
                return false;

            // levelled is already Quaternion.Inverse(E.rotation) * (rootWorld - E.position), the frame MoveToOffset reads.
            toY = levelled.y;
            TurretConsoleElevatorFrame elevator = ElevatorFrame(ship);
            Vector3 rootFrom = TurretConsolePlacement.FromAutoParentOffset(elevator, vanillaRoot);
            Vector3 rootTo = TurretConsolePlacement.FromAutoParentOffset(elevator, levelled);
            parent.positionOffset = levelled;
            parent.MoveToOffset();

            // The saved handle moves exactly as the root does (rotation unchanged), so vanilla's next PlaceShipObject
            // from it (a reload, a late joiner's sync) lands the levelled root. Zero is vanilla's never-moved sentinel.
            UnlockableItem item = ShipFurnitureUnlockable.GetListEntry(start, _unlockableId);
            if (item != null && item.placedPosition != Vector3.zero)
                item.placedPosition += rootTo - rootFrom;
            return true;
        }

        /// <summary>The console's unlockable sits in vanilla's storage (packed away, not in the ship).</summary>
        internal static bool IsStored()
        {
            UnlockableItem item = ShipFurnitureUnlockable.GetListEntry(StartOfRound.Instance, _unlockableId);
            return item != null && item.inStorage;
        }

        /// <summary>
        /// Vanilla zeroed the console entry's saved pose (its never-moved value; a fired reset and a challenge
        /// round's end do that), which a late joiner's unlockable sync skips.
        /// </summary>
        internal static bool IsSavedPoseCleared()
        {
            UnlockableItem item = ShipFurnitureUnlockable.GetListEntry(StartOfRound.Instance, _unlockableId);
            return item != null && item.placedPosition == Vector3.zero;
        }

        /// <summary>The host's own placement in flight on this peer (its reason for the truth log), else null.</summary>
        internal static string CurrentPlacementReason => _placementReason;

        // Vanilla's reset (ResetShipObjectToDefaultPosition) returns the console to the layout default.
        private static void SetResetPose(TurretConsole console, TurretConsoleDefaultPose pose)
        {
            AutoParentToShip parent = console.Parent;
            if (parent == null)
                return;

            parent.overrideOffset = true;
            parent.startingPosition = pose.RootLocal;
            parent.startingRotation = new Vector3(0f, pose.RootYaw, 0f);
        }

        // The host's one placement path for a ship-frame root pose: the handle on the Interact box centre, placed
        // by vanilla on the host and relayed to every peer.
        private static void PlaceRootEverywhere(ShipBuildModeManager manager, TurretConsole console, PlaceableShipObject placeable, Transform ship,
            Vector3 rootLocal, float rootYaw, string reason)
        {
            Vector3 placedPosition = TurretConsolePlacement.FromAutoParentOffset(ElevatorFrame(ship), TurretConsolePlacement.HandlePosition(rootLocal, rootYaw));
            Vector3 placedEuler = (ship.rotation * Quaternion.Euler(0f, rootYaw, 0f)).eulerAngles;
            PlaceEverywhere(manager, console, placeable, placedPosition, placedEuler, reason);
        }

        private static void PlaceEverywhere(ShipBuildModeManager manager, TurretConsole console, PlaceableShipObject placeable,
            Vector3 placedPosition, Vector3 placedEuler, string reason)
        {
            _placementReason = reason;
            try
            {
                manager.PlaceShipObject(placedPosition, placedEuler, placeable, placementSFX: false);
            }
            finally
            {
                _placementReason = null;
            }

            NetworkObject networkObject = console.NetObject;
            GameNetworkManager network = GameNetworkManager.Instance;
            if (networkObject != null && networkObject.IsSpawned && network != null && network.localPlayerController != null)
            {
                // Vanilla skips the mover, here the host, which has just placed it.
                manager.PlaceShipObjectClientRpc(placedPosition, placedEuler, new NetworkObjectReference(networkObject),
                    (int)network.localPlayerController.playerClientId);
            }
        }

        /// <summary>
        /// The host's despawn at level 0: ends the host's own build mode on the console, despawns it on every
        /// peer (NGO destroys the replicas; a client placing it cancels in vanilla's ShipBuildModeManager.Update
        /// once its placing object is gone) and drops the SpawnedShipUnlockables entry so a
        /// later unlock spawns afresh. The placed pose stays in the list, so a re-unlock restores it.
        /// </summary>
        internal static void DespawnHostConsole(TurretConsole console)
        {
            if (console != null)
            {
                ShipBuildModeManager manager = ShipBuildModeManager.Instance;
                if (manager != null && console.IsLocallyPlacing())
                    manager.CancelBuildMode();

                NetworkObject networkObject = console.NetObject;
                if (networkObject != null && networkObject.IsSpawned)
                    networkObject.Despawn(true);
                else
                    Object.Destroy(console.gameObject);
            }

            StartOfRound start = StartOfRound.Instance;
            if (start != null && start.SpawnedShipUnlockables != null && _unlockableId >= 0)
                start.SpawnedShipUnlockables.Remove(_unlockableId);
        }

        /// <summary>
        /// The default's cheap inputs, hierarchy reads only: the console's layout and its mount on
        /// <c>ShipModels2b/MonitorWall</c> (the fixture's vanilla wall when the ship lacks it), unsnapped. The layout
        /// is <see cref="ShipLayoutManager.FixtureLayout"/> of <see cref="TurretConsolePlacement.DefaultFace"/> (a
        /// Right-only Wider hull keeps the Vanilla default), from <see cref="ShipLayoutManager.CurrentLayout"/> and
        /// <see cref="ShipLayoutManager.CurrentWiderSide"/>, which the refit sets inside the guarded rebuild before the
        /// refit effect pass. Not the Core seam: it answers the queued, computed layout while Vanilla is applied. Not
        /// hull children: a rebuild leaves the old same-name hull inactive under the ship until Unity destroys it.
        /// </summary>
        internal static TurretConsoleDefaultFrame ResolveDefaultFrame(Transform ship, out bool onMonitorWall)
        {
            Transform wall = ship != null ? ship.Find(TurretConsoleSpec.MonitorWallPath) : null;
            Vector3 wallPosition = TurretConsoleSpec.VanillaMonitorWallPosition;
            float wallYaw = TurretConsoleSpec.VanillaMonitorWallYawDeg;
            float wallScale = TurretConsoleSpec.VanillaMonitorWallScale;
            onMonitorWall = wall != null && ship != null;
            if (onMonitorWall)
            {
                // AutoParentToShip's frame carries no scale, so the wall's TransformPoint units are its lossy scale.
                wallPosition = TurretConsolePlacement.ToAutoParentOffset(ElevatorFrame(ship), wall.position);
                wallYaw = TurretConsolePlacement.YawOf(ship.InverseTransformDirection(wall.forward));
                wallScale = wall.lossyScale.x;
            }

            return TurretConsolePlacement.ComputeDefaultFrame(ShipLayoutManager.FixtureLayout(TurretConsolePlacement.DefaultFace),
                wallPosition, wallYaw, wallScale);
        }

        /// <summary>
        /// This layout's default root pose in AutoParentToShip's frame: the <see cref="ResolveDefaultFrame"/> mount,
        /// snapped onto the live wall by a ray from <see cref="TurretConsolePlacement.WallProbeStandOff"/> out
        /// along -normal, then levelled by <see cref="LevelRoot"/> to <see cref="TurretConsoleSpec.ScreenCentreHeight"/>
        /// above the ship floor under the stand point. A probe that misses keeps that part of the unsnapped pose.
        /// </summary>
        internal static TurretConsoleDefaultPose ResolveDefaultPose(Transform ship, Transform self)
        {
            TurretConsoleDefaultFrame frame = ResolveDefaultFrame(ship, out bool onMonitorWall);
            ShipLayoutType layout = frame.Layout;
            Vector3 unsnapped = frame.UnsnappedLocal;
            float unsnappedYaw = frame.UnsnappedYaw;
            if (ship == null)
                return new TurretConsoleDefaultPose(frame, unsnapped, unsnappedYaw, false, false, false);

            int mask = ShipFurnitureUnlockable.GetPlacementMask(ShipBuildModeManager.Instance);
            TurretConsoleElevatorFrame elevator = ElevatorFrame(ship);
            Vector3 normal = TurretConsolePlacement.RotateYaw(new Vector3(0f, 0f, 1f), unsnappedYaw);
            Vector3 probeOrigin = TurretConsolePlacement.FromAutoParentOffset(elevator, unsnapped + normal * TurretConsolePlacement.WallProbeStandOff);
            bool wallHit = TryNearestHit(probeOrigin, ship.TransformDirection(-normal), TurretConsolePlacement.WallProbeLength, mask, self,
                out RaycastHit hit);
            Vector3 wallPoint = wallHit ? TurretConsolePlacement.ToAutoParentOffset(elevator, hit.point) : unsnapped;
            Vector3 wallNormal = wallHit ? ship.InverseTransformDirection(hit.normal) : new Vector3(0f, 1f, 0f);
            bool wallSnapped = TurretConsolePlacement.SnapToWall(unsnapped, unsnappedYaw, wallHit, wallPoint, wallNormal,
                out Vector3 plate, out float plateYaw);
            if (!wallSnapped && !_wallMissLogged)
            {
                _wallMissLogged = true;
                ShipSystemsBootstrap.Log?.LogWarning(
                    $"[LGUShipSystems.TurretConsole] No wall behind the {layout} default console panel at {unsnapped}; using the unsnapped pose.");
            }

            Vector3 root = LevelRoot(ship, plate, plateYaw, plate.y, self, out bool floorHit);
            return new TurretConsoleDefaultPose(frame, root, plateYaw, onMonitorWall, wallSnapped, floorHit);
        }

        /// <summary>
        /// The ship floor straight down (along -ship.up) from <paramref name="originWorld"/>: the nearest Room-layer
        /// hit that is ship-owned, not furniture, not <paramref name="self"/> and faces up
        /// (<see cref="TurretConsolePlacement.SelectShipFloor"/>). Hulls, furniture tops and the colliders under
        /// the floor never answer.
        /// </summary>
        internal static bool TryProbeShipFloor(Vector3 originWorld, Transform ship, float distance, Transform self, out Vector3 floorWorld)
        {
            floorWorld = originWorld;
            if (ship == null)
                return false;

            if (_shipFloorMask == 0)
            {
                int room = LayerMask.NameToLayer("Room");
                _shipFloorMask = 1 << (room >= 0 ? room : RoomLayerFallback);
            }

            Vector3 up = ship.up;
            int count = Physics.RaycastNonAlloc(originWorld, -up, FloorProbeHits, distance, _shipFloorMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider collider = FloorProbeHits[i].collider;
                if (collider == null)
                {
                    FloorCandidates[i] = default;
                    continue;
                }

                bool furniture = collider.GetComponentInParent<AutoParentToShip>() != null ||
                                 collider.gameObject.layer == ShipFurnitureUnlockable.PlaceableObjectLayer;
                FloorCandidates[i] = new TurretConsoleFloorCandidate(FloorProbeHits[i].distance, ShipOwnedColliders.IsShipOwned(collider, ship),
                    furniture, self != null && collider.transform.IsChildOf(self), Vector3.Dot(FloorProbeHits[i].normal, up));
            }

            int floor = TurretConsolePlacement.SelectShipFloor(FloorCandidates, count);
            if (floor < 0)
                return false;

            floorWorld = FloorProbeHits[floor].point;
            return true;
        }

        internal static bool TryNearestHit(Vector3 origin, Vector3 direction, float distance, int mask, Transform self, out RaycastHit nearest)
        {
            nearest = default;
            int count = Physics.RaycastNonAlloc(origin, direction, ProbeHits, distance, mask, QueryTriggerInteraction.Ignore);
            float nearestDistance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                Collider collider = ProbeHits[i].collider;
                if (collider == null || (self != null && collider.transform.IsChildOf(self)) || ProbeHits[i].distance >= nearestDistance)
                    continue;

                nearestDistance = ProbeHits[i].distance;
                nearest = ProbeHits[i];
            }

            return nearestDistance < float.MaxValue;
        }

        private static bool IsInsideShipRoom(StartOfRound start, Vector3 worldPosition)
        {
            if (start.shipInnerRoomBounds != null)
                return start.shipInnerRoomBounds.bounds.Contains(worldPosition);
            return start.shipBounds != null && start.shipBounds.bounds.Contains(worldPosition);
        }

        // Any vanilla furniture prefab's clip, so placing the console sounds like the rest of the ship's
        // furniture: a walk over the unlockables list's prefabs (assets, which outlive every scene), never a
        // scene-wide FindObjectsOfType. Kept for the process once found; until then looked for once
        // per ship scene. Left null when there is none.
        private static AudioClip FindVanillaPlaceObjectSfx()
        {
            if (_placeObjectSfx != null)
                return _placeObjectSfx;

            StartOfRound start = StartOfRound.Instance;
            List<UnlockableItem> unlockables = start != null && start.unlockablesList != null ? start.unlockablesList.unlockables : null;
            if (unlockables == null || ReferenceEquals(start, _placeObjectSfxSearchedIn))
                return null;

            _placeObjectSfxSearchedIn = start;
            for (int i = 0; i < unlockables.Count; i++)
            {
                GameObject prefab = i != _unlockableId && unlockables[i] != null ? unlockables[i].prefabObject : null;
                PlaceableShipObject placeable = prefab != null ? prefab.GetComponentInChildren<PlaceableShipObject>(true) : null;
                if (placeable != null && placeable.placeObjectSFX != null)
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

            // The vanilla layout's table pose on the fixture's wall: the host places every spawn at the
            // live layout's default (or a saved pose) in its Configure stage.
            TurretConsolePlacement.ComputeDefaultPose(TurretConsoleSpec.VanillaMonitorWallPosition, TurretConsoleSpec.VanillaMonitorWallYawDeg,
                TurretConsoleSpec.VanillaMonitorWallScale, TurretConsolePlacement.DefaultWallMount(ShipLayoutType.Vanilla),
                out Vector3 localPosition, out float localYaw);

            GameObject root = new GameObject(TurretConsoleSpec.PrefabName);
            AutoParentToShip parent = ShipFurnitureUnlockable.ConfigurePrefabRoot(root, TurretConsoleSpec.PrefabName, localPosition,
                new Vector3(0f, localYaw, 0f));
            // Netcode instantiates a registered prefab as it is and never activates the copy, and a NetworkBehaviour
            // inactive at spawn gets no network identity. So the template is active under an inactive holder, as
            // LethalCCTV's InteriorSupportSpawner keeps its exterior camera prefab: the template itself never wakes,
            // and every copy (the host's spawn, a save vanilla restores, a client's replica, a late joiner's) starts active.
            // The NetworkObject's parent sync is off for the move, because it reverts a reparent made outside a spawned
            // server session and the template would stay a scene root that wakes.
            GameObject holder = new GameObject(TurretConsoleSpec.PrefabName + "Holder");
            holder.SetActive(false);
            holder.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(holder);
            NetworkObject networkObject = root.GetComponent<NetworkObject>();
            networkObject.AutoObjectParentSync = false;
            root.transform.SetParent(holder.transform, false);
            networkObject.AutoObjectParentSync = true;
            root.SetActive(true);

            GameObject bundlePrefab = TryLoadBundlePrefab();
            // The contract's Interact box is the one source for the handle, the trigger and every placement
            // (TurretConsolePlacement.HandlePosition); the asset pipeline checks the bundle's box against it.
            Vector3 boxCentre = TurretConsoleSpec.InteractCentre;
            Vector3 boxSize = TurretConsoleSpec.InteractSize;

            Transform stand = CreateOperatorStand(root.transform);
            ConfigurePlaceableHandle(root, parent, boxCentre, boxSize);
            CreateInteractTrigger(root.transform, boxCentre, boxSize, stand);
            CreateVisual(root.transform, bundlePrefab);
            root.AddComponent<TurretConsolePlacementGuard>();
            root.AddComponent<TurretConsole>();
            _prefab = root;
        }

        private static GameObject TryLoadBundlePrefab()
        {
            GameObject prefab = null;
            if (SidecarBundle.TryLoad(TurretConsoleSpec.BundleFileName, out AssetBundle bundle))
                prefab = bundle.LoadAsset<GameObject>(TurretConsoleSpec.PrefabAddress);

            if (prefab == null)
            {
                ShipSystemsBootstrap.Log?.LogError(
                    $"[LGUShipSystems.TurretConsole] {TurretConsoleSpec.BundleFileName} or its prefab {TurretConsoleSpec.PrefabAddress} is missing; " +
                    "the console uses a plain stand-in box with the contract anchors.");
                return null;
            }

            // Keep the prefab and its baked dependencies alive across scene unloads, as BatteryAssetLoader does.
            prefab.hideFlags = HideFlags.HideAndDontSave;
            MeshFilter[] filters = prefab.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                if (filters[i].sharedMesh != null)
                    filters[i].sharedMesh.hideFlags = HideFlags.HideAndDontSave;
            }

            Renderer[] renderers = prefab.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Material[] materials = renderers[i].sharedMaterials;
                for (int m = 0; m < materials.Length; m++)
                {
                    if (materials[m] != null)
                        materials[m].hideFlags = HideFlags.HideAndDontSave;
                }
            }

            return prefab;
        }
        private static Transform CreateOperatorStand(Transform root)
        {
            // Re-projected onto the floor under OperatorAnchor by every instance; this is the contract's miss.
            TurretConsolePlacement.ProjectStand(TurretConsoleSpec.OperatorAnchorLocal, TurretConsoleSpec.OperatorAnchorYawDeg, false, 0f,
                out Vector3 standLocal, out float standYaw);
            GameObject stand = new GameObject(TurretConsoleSpec.OperatorStandChild);
            stand.transform.SetParent(root, false);
            stand.transform.localPosition = standLocal;
            stand.transform.localRotation = Quaternion.Euler(0f, standYaw, 0f);
            return stand.transform;
        }

        // The handle sits on the Interact box centre with identity rotation: vanilla's wall placement puts it
        // wallOffset (the box's depth centre) out from the face, so WallSnap lands on the wall, and its
        // placement maths keeps root = placed position - box centre.
        private static void ConfigurePlaceableHandle(GameObject root, AutoParentToShip parent, Vector3 boxCentre, Vector3 boxSize)
        {
            GameObject handle = new GameObject(TurretConsoleSpec.PlaceableHandleChild);
            handle.transform.SetParent(root.transform, false);
            handle.transform.localPosition = boxCentre;
            handle.transform.localRotation = Quaternion.identity;
            handle.transform.localScale = Vector3.one;
            handle.layer = TurretConsoleSpec.PlaceableLayer;
            FuelRuntimeUtility.SetTagSafe(handle, "PlaceableObject");

            BoxCollider placementCollider = handle.AddComponent<BoxCollider>();
            placementCollider.isTrigger = true;
            placementCollider.center = Vector3.zero;
            placementCollider.size = boxSize;

            // Vanilla's selection ray ignores triggers: a solid copy on the placeable layer, which no player
            // interact, weapon, stand-search or drop-search mask includes.
            BoxCollider selectionCollider = handle.AddComponent<BoxCollider>();
            selectionCollider.isTrigger = false;
            selectionCollider.center = Vector3.zero;
            selectionCollider.size = boxSize;

            AudioSource audio = handle.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 1f;
            audio.dopplerLevel = 0f;
            audio.minDistance = 1f;
            audio.maxDistance = 12f;

            MeshFilter mesh = CreatePlacementMeshProxy(root.transform, boxCentre, boxSize);
            PlaceableShipObject placeable = handle.AddComponent<PlaceableShipObject>();
            placeable.unlockableID = _unlockableId;
            placeable.parentObject = parent;
            placeable.mainMesh = mesh;
            placeable.mainTransform = mesh.transform;
            placeable.placeObjectCollider = placementCollider;
            // A floor ghost (refused by the guard) would still show at the mounted height.
            placeable.yOffset = TurretConsolePlacement.HandleYOffset;
            placeable.AllowPlacementOnWalls = true;
            placeable.overrideWallOffset = true;
            placeable.wallOffset = boxCentre.z;
            placeable.AllowPlacementOnCounters = false;
            placeable.doCollisionPointCheck = false;
        }

        // The ghost and selection outline copy this hidden box: the Interact box, on the handle.
        private static MeshFilter CreatePlacementMeshProxy(Transform root, Vector3 boxCentre, Vector3 boxSize)
        {
            GameObject proxy = GameObject.CreatePrimitive(PrimitiveType.Cube);
            proxy.name = TurretConsoleSpec.PlacementMeshProxyChild;
            proxy.transform.SetParent(root, false);
            proxy.transform.localPosition = boxCentre;
            proxy.transform.localRotation = Quaternion.identity;
            proxy.transform.localScale = boxSize;
            Collider collider = proxy.GetComponent<Collider>();
            if (collider != null)
                Object.Destroy(collider);
            Renderer renderer = proxy.GetComponent<Renderer>();
            if (renderer != null)
                renderer.enabled = false;
            return proxy.GetComponent<MeshFilter>();
        }

        // On the prefab, so NGO lists the InteractTrigger (a NetworkBehaviour whose special animation opens
        // with a ServerRpc) in the NetworkObject's ChildNetworkBehaviours; see PestControlTrapAssembler.
        // The vanilla Terminal's own trigger settings (its InteractTrigger in the offline level3 dump); the
        // focus partial drives interactable, tips and icons.
        private static void CreateInteractTrigger(Transform root, Vector3 boxCentre, Vector3 boxSize, Transform stand)
        {
            GameObject triggerObject = new GameObject(TurretConsoleSpec.InteractTriggerChild);
            triggerObject.transform.SetParent(root, false);
            triggerObject.layer = FuelRuntimeUtility.InteractLayer;
            FuelRuntimeUtility.SetTagSafe(triggerObject, "InteractTrigger");

            BoxCollider collider = triggerObject.AddComponent<BoxCollider>();
            collider.isTrigger = true;
            collider.center = boxCentre;
            collider.size = boxSize;

            InteractTrigger trigger = triggerObject.AddComponent<InteractTrigger>();
            trigger.interactable = false;
            trigger.hoverTip = TurretConsole.OperateHintText();
            trigger.disabledHoverTip = TurretConsoleRules.HoverText(TurretConsoleBlock.Offline);
            trigger.holdTip = string.Empty;
            trigger.oneHandedItemAllowed = true;
            trigger.twoHandedItemAllowed = false;
            trigger.holdInteraction = false;
            trigger.timeToHold = 0.5f;
            trigger.timeToHoldSpeedMultiplier = 1f;
            trigger.interactCooldown = true;
            trigger.cooldownTime = 1f;
            trigger.disableTriggerMesh = true;
            trigger.onInteract = new InteractEvent();
            trigger.onInteractEarly = new InteractEvent();
            trigger.onInteractEarlyOtherClients = new InteractEvent();
            trigger.onStopInteract = new InteractEvent();
            trigger.onCancelAnimation = new InteractEvent();
            trigger.holdingInteractEvent = new InteractEventFloat();
            trigger.specialCharacterAnimation = true;
            trigger.stopAnimationManually = true;
            trigger.stopAnimationString = TurretConsoleSpec.TurretConsoleStopAnimation;
            trigger.hidePlayerItem = true;
            trigger.animationWaitTime = 2f;
            trigger.animationString = TurretConsoleSpec.TurretConsoleTriggerAnimation;
            trigger.lockPlayerPosition = true;
            trigger.playerPositionNode = stand;
            trigger.clampLooking = false;
            trigger.setVehicleAnimation = false;
            trigger.allowUseWhileInAnimation = false;
            trigger.isLadder = false;
        }

        // The console bundle's prefab as the Visual child, presentation only; a plain box with the contract
        // anchors when the bundle is missing.
        private static void CreateVisual(Transform root, GameObject bundlePrefab)
        {
            GameObject visual;
            if (bundlePrefab != null)
            {
                visual = Object.Instantiate(bundlePrefab, root, false);
                visual.hideFlags = HideFlags.None;
                // Vanilla's CancelBuildMode re-enables every collider under the furniture that is not tagged
                // DoNotSet or InteractTrigger, disabled ones included: the bundle's Interact box (its one
                // collider) would come back as a second layer-26 box over the handle's. None is kept.
                Collider[] colliders = visual.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < colliders.Length; i++)
                    Object.Destroy(colliders[i]);
            }
            else
            {
                visual = new GameObject();
                visual.transform.SetParent(root, false);
                CreateFallbackHousing(visual.transform);
            }

            visual.name = TurretConsoleSpec.VisualChild;
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale = Vector3.one;
            EnsureAnchor(visual.transform, TurretConsoleSpec.OperatorAnchorPath, TurretConsoleSpec.OperatorAnchorLocal,
                Quaternion.Euler(0f, TurretConsoleSpec.OperatorAnchorYawDeg, 0f));
            EnsureAnchor(visual.transform, TurretConsoleSpec.WallSnapPath, TurretConsoleSpec.WallSnapLocal, Quaternion.identity);
        }

        private static void EnsureAnchor(Transform visual, string name, Vector3 localPosition, Quaternion localRotation)
        {
            if (visual.Find(name) != null)
                return;

            GameObject anchor = new GameObject(name);
            anchor.transform.SetParent(visual, false);
            anchor.transform.localPosition = localPosition;
            anchor.transform.localRotation = localRotation;
        }

        private static void CreateFallbackHousing(Transform visual)
        {
            GameObject housing = GameObject.CreatePrimitive(PrimitiveType.Cube);
            housing.name = TurretConsoleSpec.FallbackHousingChild;
            housing.transform.SetParent(visual, false);
            housing.transform.localPosition = TurretConsoleSpec.InteractCentre;
            housing.transform.localRotation = Quaternion.identity;
            housing.transform.localScale = TurretConsoleSpec.InteractSize;
            Collider collider = housing.GetComponent<Collider>();
            if (collider != null)
                Object.Destroy(collider);
            Renderer renderer = housing.GetComponent<Renderer>();
            if (renderer != null)
                renderer.sharedMaterial = GetFallbackMaterial();
        }

        private static Material GetFallbackMaterial()
        {
            if (_fallbackMaterial != null)
                return _fallbackMaterial;

            Shader shader = Shader.Find("HDRP/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
            _fallbackMaterial = new Material(shader) { color = new Color(0.16f, 0.18f, 0.17f, 1f), hideFlags = HideFlags.HideAndDontSave };
            if (_fallbackMaterial.HasProperty("_UnlitColor"))
                _fallbackMaterial.SetColor("_UnlitColor", _fallbackMaterial.color);
            if (_fallbackMaterial.HasProperty("_BaseColor"))
                _fallbackMaterial.SetColor("_BaseColor", _fallbackMaterial.color);
            return _fallbackMaterial;
        }

        // DawnLib owns the ship-unlockable save file; see ShipFurnitureUnlockable.TryDefineDawnUnlockable.
        // Its empty builder is what keeps the hidden console out of the terminal store.
        private static void EnsureUnlockableDefined()
        {
            if (_unlockable != null)
                return;

            _unlockable = new UnlockableItem();
            ShipFurnitureUnlockable.ConfigureUnlockable(_unlockable, TurretConsoleSpec.UnlockableName, _prefab);
            if (!_dawnUnlockableDefined)
                _dawnUnlockableDefined = ShipFurnitureUnlockable.TryDefineDawnUnlockable(_unlockable, TurretConsoleSpec.DawnNamespace,
                    TurretConsoleSpec.DawnUnlockableKey, TurretConsoleSpec.LogLabel);
        }

        private static void EnsureUnlockableRegistered()
        {
            StartOfRound start = StartOfRound.Instance;
            if (start == null || start.unlockablesList == null || start.unlockablesList.unlockables == null)
                return;

            EnsureUnlockableDefined();
            _unlockableId = ShipFurnitureUnlockable.RegisterInList(start.unlockablesList.unlockables, TurretConsoleSpec.UnlockableName, _prefab,
                TurretConsoleSpec.LogLabel, ref _unlockable);
        }
    }

    /// <summary>A resolved layout default (root pose in the ship frame), the frame it came from, and how the probes went.</summary>
    internal readonly struct TurretConsoleDefaultPose
    {
        internal readonly TurretConsoleDefaultFrame Frame;
        internal readonly Vector3 RootLocal;
        internal readonly float RootYaw;
        internal readonly bool OnMonitorWall;
        internal readonly bool WallSnapped;
        internal readonly bool FloorSnapped;

        internal TurretConsoleDefaultPose(TurretConsoleDefaultFrame frame, Vector3 rootLocal, float rootYaw, bool onMonitorWall, bool wallSnapped,
            bool floorSnapped)
        {
            Frame = frame;
            RootLocal = rootLocal;
            RootYaw = rootYaw;
            OnMonitorWall = onMonitorWall;
            WallSnapped = wallSnapped;
            FloorSnapped = floorSnapped;
        }

        public override string ToString()
        {
            return Frame.Layout + (OnMonitorWall ? " MonitorWall" : " fixture wall") +
                   (WallSnapped ? ", wall snapped" : ", wall unsnapped") +
                   (FloorSnapped ? ", floor snapped" : ", floor unsnapped") +
                   $", root {RootLocal} yaw {RootYaw:0.#}";
        }
    }
}
