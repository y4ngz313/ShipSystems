using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Dawn;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCompany.ShipSystems.Turret;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The item-independent half of a hidden, always-owned ship furniture unlockable that players
    /// move with vanilla build mode (B). The fuel chute, the exterior battery and the turret console
    /// each keep their own names, prefab, pose rules and guard, and call these for the shared
    /// mechanics: the inactive network prefab root, the DawnLib definition, the unlockables-list
    /// entry and its lookups, vanilla's own <c>StartOfRound.SpawnUnlockable</c> and the private
    /// build-mode fields a guard reads.
    /// </summary>
    internal static class ShipFurnitureUnlockable
    {
        /// <summary>Vanilla's PlaceableShipObjects layer, the only layer build mode's selection ray hits.</summary>
        internal const int PlaceableObjectLayer = 26;

        // ShipBuildModeManager's masks until the first manager is read.
        private const int VanillaPlacementMask = 2305;
        private const int VanillaPlacementMaskAndBlockers = 134220033;

        private static ShipBuildModeManager _maskSource;
        private static int _placementMask = VanillaPlacementMask;
        private static int _placementMaskAndBlockers = VanillaPlacementMaskAndBlockers;

        /// <summary>
        /// The prefab root: inactive (so nothing on it wakes before StartOfRound exists), hidden,
        /// kept across scenes, with the NetworkObject flags and stable hash both peers derive from
        /// <paramref name="prefabName"/>, and an AutoParentToShip that keeps the given ship-local
        /// offsets as its default.
        /// </summary>
        internal static AutoParentToShip ConfigurePrefabRoot(GameObject root, string prefabName, Vector3 localPosition, Vector3 localEuler)
        {
            root.SetActive(false);
            root.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(root);

            NetworkObject networkObject = root.GetComponent<NetworkObject>() ?? root.AddComponent<NetworkObject>();
            networkObject.SynchronizeTransform = true;
            networkObject.SceneMigrationSynchronization = true;
            networkObject.SpawnWithObservers = true;
            networkObject.DontDestroyWithOwner = true;
            networkObject.AutoObjectParentSync = true;
            FuelRuntimeUtility.AssignStableNetworkHash(networkObject, prefabName);

            AutoParentToShip parent = root.GetComponent<AutoParentToShip>() ?? root.AddComponent<AutoParentToShip>();
            parent.overrideOffset = true;
            parent.positionOffset = localPosition;
            parent.rotationOffset = localEuler;
            parent.startingPosition = localPosition;
            parent.startingRotation = localEuler;
            parent.disableObject = false;
            return parent;
        }

        // DawnLib owns the ship-unlockable save file. An UnlockableItem that is only pushed into
        // StartOfRound.unlockablesList has no DawnUnlockableInfo attached, which makes DawnLib log
        // "<name> doesn't have a DawnUnlockableInfo ... cannot be committed to the savefile" on every
        // save and drops the furniture's placement between sessions. Defining it through DawnLib at
        // plugin load (before StartOfRound exists) attaches that info to the very same UnlockableItem
        // instance the list registration reuses, so host and clients agree on one entry no matter
        // which of the two paths inserts it into the list first.
        /// <returns>True when DawnLib accepted the definition.</returns>
        internal static bool TryDefineDawnUnlockable(UnlockableItem item, string dawnNamespace, string dawnKey, string label)
        {
            try
            {
                DefineDawnUnlockableCore(item, dawnNamespace, dawnKey);
                ShipSystemsBootstrap.Log?.LogInfo($"[LGUShipSystems] Registered {label} furniture with DawnLib ({dawnNamespace}/{dawnKey}).");
                return true;
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log?.LogWarning($"[LGUShipSystems] DawnLib unlockable registration skipped or failed for the {label}; DawnLib may be absent: {ex.Message}");
                return false;
            }
        }

        // NoInlining keeps the typed Dawn.* references out of TryDefineDawnUnlockable's JIT scope,
        // so a missing DawnLib assembly lands in the catch above instead of killing plugin startup.
        // Mirrors FuelRuntimeUtility.RegisterDawnItemCore.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DefineDawnUnlockableCore(UnlockableItem item, string dawnNamespace, string dawnKey)
        {
            NamespacedKey<DawnUnlockableItemInfo> key =
                NamespacedKey<DawnUnlockableItemInfo>.From(dawnNamespace, dawnKey);
            DawnLib.DefineUnlockable(key, item, builder => { });
        }

        /// <summary>
        /// Registers the hidden furniture in one order on every peer, the fuel chute, the battery, then the turret
        /// console, each failure logged on its own: an entry DawnLib did not insert is appended in that order, so
        /// the list indices agree. Runs from the StartOfRound.Start prefix.
        /// </summary>
        internal static void EnsureAllRegistered()
        {
            try { FuelChuteFurnitureRegistry.EnsureRegistered(); }
            catch (Exception ex) { ShipSystemsBootstrap.Log?.LogError("Fuel chute furniture registration failed before StartOfRound.Start: " + ex); }
            try { BatteryFurnitureRegistry.EnsureRegistered(); }
            catch (Exception ex) { ShipSystemsBootstrap.Log?.LogError("Battery furniture registration failed before StartOfRound.Start: " + ex); }
            try { TurretConsoleFurnitureRegistry.EnsureRegistered(); }
            catch (Exception ex) { ShipSystemsBootstrap.Log?.LogError("Turret console furniture registration failed before StartOfRound.Start: " + ex); }
        }

        /// <summary>
        /// From the scene's StartOfRound and Terminal Awake postfixes, and from a console copy that enables with no index
        /// yet: once DawnLib's Terminal.Awake hook has inserted the turret console's entry, the console registers, so its
        /// template carries the entry's own index before Netcode makes a joiner's copy. Nothing is appended here: a
        /// missing entry waits for the StartOfRound.Start prefix, as do the fuel chute and the battery. Does nothing
        /// until StartOfRound.Instance exists.
        /// </summary>
        internal static void EnsureConsoleRegisteredIfInserted()
        {
            StartOfRound start = StartOfRound.Instance;
            if (start == null || start.unlockablesList == null || start.unlockablesList.unlockables == null)
                return;

            try { if (IndexOfEntry(start.unlockablesList.unlockables, TurretConsoleSpec.UnlockableName) >= 0) TurretConsoleFurnitureRegistry.EnsureRegistered(); }
            catch (Exception ex) { ShipSystemsBootstrap.Log?.LogError("Turret console furniture registration failed after a scene Awake: " + ex); }
        }

        /// <summary>
        /// The list index of the entry named <paramref name="unlockableName"/> (case-insensitive):
        /// an entry DawnLib or an earlier lobby inserted is reused and reconfigured, and becomes
        /// <paramref name="item"/>; otherwise <paramref name="item"/> is appended. Every peer runs
        /// this unconditionally and in the same order, so the index agrees across the session.
        /// </summary>
        internal static int RegisterInList(List<UnlockableItem> unlockables, string unlockableName, GameObject prefab, string label, ref UnlockableItem item)
        {
            int index = IndexOfEntry(unlockables, unlockableName);
            if (index >= 0)
            {
                item = unlockables[index];
                ConfigureUnlockable(item, unlockableName, prefab);
                return index;
            }

            unlockables.Add(item);
            int id = unlockables.Count - 1;
            StampUnlockableId(prefab, id);
            ShipSystemsBootstrap.Log?.LogInfo($"[LGUShipSystems] Registered hidden {label} furniture unlockable id {id}.");
            return id;
        }

        // The index of the entry named unlockableName (case-insensitive), else -1.
        private static int IndexOfEntry(List<UnlockableItem> unlockables, string unlockableName)
        {
            for (int i = 0; i < unlockables.Count; i++)
            {
                UnlockableItem existing = unlockables[i];
                if (existing != null && string.Equals(existing.unlockableName, unlockableName, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        /// <summary>A hidden, always-owned, never-stored placeable that vanilla spawns from <paramref name="prefab"/>.</summary>
        internal static void ConfigureUnlockable(UnlockableItem item, string unlockableName, GameObject prefab)
        {
            if (item == null)
                return;

            item.unlockableName = unlockableName;
            item.prefabObject = prefab;
            item.unlockableType = 1;
            item.IsPlaceable = true;
            item.hasBeenUnlockedByPlayer = true;
            item.alreadyUnlocked = true;
            item.canBeStored = false;
            item.inStorage = false;
            item.spawnPrefab = true;
            item.maxNumber = 1;
            item.luckValue = 0f;
        }

        internal static void StampUnlockableId(GameObject root, int id)
        {
            if (root == null || id < 0)
                return;

            AutoParentToShip parent = root.GetComponent<AutoParentToShip>();
            if (parent != null)
                parent.unlockableID = id;

            PlaceableShipObject[] placeables = root.GetComponentsInChildren<PlaceableShipObject>(true);
            for (int i = 0; i < placeables.Length; i++)
            {
                if (placeables[i] != null)
                    placeables[i].unlockableID = id;
            }
        }

        /// <summary>The unlockables-list entry at <paramref name="unlockableId"/>; null with no list or an id outside it.</summary>
        internal static UnlockableItem GetListEntry(StartOfRound start, int unlockableId)
        {
            List<UnlockableItem> unlockables = start != null && start.unlockablesList != null ? start.unlockablesList.unlockables : null;
            return unlockables != null && unlockableId >= 0 && unlockableId < unlockables.Count ? unlockables[unlockableId] : null;
        }

        /// <summary>The live instance vanilla's SpawnUnlockable tracks for <paramref name="unlockableId"/>, if any.</summary>
        internal static bool TryGetSpawnedInstance(int unlockableId, out GameObject spawned)
        {
            spawned = null;
            StartOfRound start = StartOfRound.Instance;
            return start != null && start.SpawnedShipUnlockables != null && unlockableId >= 0 &&
                   start.SpawnedShipUnlockables.TryGetValue(unlockableId, out spawned) && spawned != null;
        }

        // Vanilla's SpawnUnlockable adds the id to SpawnedShipUnlockables and throws on a duplicate
        // key after it has spawned the clone: a destroyed entry is dropped, a live one refuses.
        internal static bool TryClearStaleSpawnedEntry(StartOfRound start, int unlockableId)
        {
            if (start.SpawnedShipUnlockables == null || !start.SpawnedShipUnlockables.TryGetValue(unlockableId, out GameObject staleSpawned))
                return true;

            if (staleSpawned != null)
                return false;

            start.SpawnedShipUnlockables.Remove(unlockableId);
            return true;
        }

        /// <summary>
        /// Vanilla's own <c>StartOfRound.SpawnUnlockable(id, useSavedPositionData: false)</c>: an
        /// in-memory placed pose wins when both its position and rotation are set, else the ES3
        /// <c>ShipUnlockMoved_</c> keys. The inactive prefab is active for the call so the clone and
        /// its NetworkObject spawn active.
        /// </summary>
        internal static bool TryInvokeSpawnUnlockable(StartOfRound start, int unlockableId, GameObject prefab, string label)
        {
            try
            {
                bool restorePrefabInactive = prefab != null && !prefab.activeSelf;
                if (restorePrefabInactive)
                    prefab.SetActive(true);

                try
                {
                    start.SpawnUnlockable(unlockableId, useSavedPositionData: false);
                }
                finally
                {
                    if (restorePrefabInactive && prefab != null)
                        prefab.SetActive(false);
                }

                return true;
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log?.LogWarning($"[LGUShipSystems] Failed to spawn {label} furniture unlockable: {ex.Message}");
                return false;
            }
        }

        internal static PlaceableShipObject GetPlacingObject(ShipBuildModeManager manager) => manager.placingObject;

        internal static void SetCanConfirmPosition(ShipBuildModeManager manager, bool value) => manager.CanConfirmPosition = value;

        /// <summary>The ghost's green (placeable) or red (refused) material.</summary>
        internal static void SetGhostMaterial(ShipBuildModeManager manager, bool valid)
        {
            MeshRenderer renderer = manager.ghostObjectRenderer;
            Material material = valid ? manager.ghostObjectGreen : manager.ghostObjectRed;
            if (renderer != null && material != null)
                renderer.sharedMaterial = material;
        }

        /// <summary>Build mode's surface mask (vanilla 2305), read once per manager.</summary>
        internal static int GetPlacementMask(ShipBuildModeManager manager)
        {
            ReadPlacementMasks(manager);
            return _placementMask;
        }

        /// <summary>Build mode's blocker mask for the ghost's CheckBox (vanilla 134220033), read once per manager.</summary>
        internal static int GetPlacementMaskAndBlockers(ShipBuildModeManager manager)
        {
            ReadPlacementMasks(manager);
            return _placementMaskAndBlockers;
        }

        private static void ReadPlacementMasks(ShipBuildModeManager manager)
        {
            if (manager == null || ReferenceEquals(manager, _maskSource))
                return;

            _maskSource = manager;
            _placementMask = manager.placementMask;
            _placementMaskAndBlockers = manager.placementMaskAndBlockers;
        }
    }
}
