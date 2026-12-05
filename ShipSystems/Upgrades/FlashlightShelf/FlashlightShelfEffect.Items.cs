using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.FlashlightShelf
{
    internal sealed partial class FlashlightShelfEffect
    {
        private Item _basicItem;

        private void InitializeSlots()
        {
            if (!_initialPending)
                return;

            _initialPending = false;
            // Complete the socket pass for ALL slots before adopting a shipwide candidate.
            // Otherwise an earlier empty socket could steal a later socket's saved flashlight.
            for (int i = 0; i < _slots.Length; i++)
            {
                if (ResolveSlot(i) != null)
                    continue;
                GrabbableObject item = FindCandidate(i, atSocketOnly: true);
                if (item != null)
                {
                    BindSlot(i, item);
                    _presentation.SettleAtSocket(item, i);
                }
            }
            for (int i = 0; i < _slots.Length; i++)
            {
                if (ResolveSlot(i) != null)
                    continue;
                GrabbableObject item = FindCandidate(i, atSocketOnly: false);
                if (item != null)
                {
                    // Deliberately includes player-bought basic flashlights. Adopting an item
                    // elsewhere aboard records its identity; it does NOT teleport it to the rack.
                    BindSlot(i, item);
                }
                else if (_freshPurchase || FlashlightShelfConfig.HostRefillEnabled)
                {
                    TrySpawnSlot(i, 100);
                }
            }
        }

        private GrabbableObject FindCandidate(int slot, bool atSocketOnly)
        {
            List<GrabbableObject> candidates = _presentation.Candidates;
            GrabbableObject nearest = null;
            float nearestDistance = float.MaxValue;
            Vector3 socket = _presentation.Socket(slot).position;
            for (int i = 0; i < candidates.Count; i++)
            {
                GrabbableObject item = candidates[i];
                if (!IsBasicFlashlight(item) || !IsUnheld(item) || !IsInsideShip(item)
                    || item.NetworkObject == null || !item.NetworkObject.IsSpawned || IsBound(item))
                    continue;
                float distance = (item.transform.position - socket).sqrMagnitude;
                if (atSocketOnly && !FlashlightShelfRules.IsRackHeld(true, distance))
                    continue;
                if (distance < nearestDistance)
                {
                    nearest = item;
                    nearestDistance = distance;
                }
            }
            return nearest;
        }

        private void RestoreRemovedSlots()
        {
            for (int i = 0; i < _restore.Length; i++)
            {
                if (!_restore[i])
                    continue;
                if (ResolveSlot(i) != null || TrySpawnSlot(i, _restoreCharge[i]))
                    _restore[i] = false;
            }
        }

        private void RemoveRackItems()
        {
            if (!_enabled || !IsHost() || !_presentation.IsReady)
                return;

            // Only tracked shelf stock belongs to this effect. Preserve carried identities,
            // items elsewhere aboard, and unrelated player-bought lights resting at a socket.
            List<GrabbableObject> candidates = _presentation.Candidates;
            for (int slot = 0; slot < _slots.Length; slot++)
            {
                Vector3 socket = _presentation.Socket(slot).position;
                for (int j = 0; j < candidates.Count; j++)
                {
                    GrabbableObject item = candidates[j];
                    if (!IsBasicFlashlight(item) || item.NetworkObject == null || !item.NetworkObject.IsSpawned
                        || !FlashlightShelfRules.IsRackHeld(IsUnheld(item), (item.transform.position - socket).sqrMagnitude))
                        continue;

                    int charge = item.insertedBattery != null ? Mathf.RoundToInt(item.insertedBattery.charge * 100f) : 100;
                    // Resolve before Despawn invalidates the reference, including a tracked
                    // light returned to a different socket by a player.
                    int boundSlot = BoundSlot(item);
                    if (boundSlot < 0)
                        continue;
                    if (!TryDespawn(item))
                        continue;
                    ClearSlot(boundSlot);
                    _restore[boundSlot] = true;
                    _restoreCharge[boundSlot] = charge;
                }
            }
        }

        private bool TrySpawnSlot(int slot, int charge)
        {
            if (!IsHost() || !_enabled || !_itemsLoaded || !_presentation.IsReady)
                return false;

            if (_basicItem == null && _round.allItemsList != null && _round.allItemsList.itemsList != null)
            {
                List<Item> items = _round.allItemsList.itemsList;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] != null && string.Equals(items[i].itemName, "Flashlight", StringComparison.OrdinalIgnoreCase))
                    {
                        _basicItem = items[i];
                        break;
                    }
                }
            }
            if (_basicItem == null || _basicItem.spawnPrefab == null)
                return false;

            Transform socket = _presentation.Socket(slot);
            GameObject instance = UnityEngine.Object.Instantiate(_basicItem.spawnPrefab, socket.position, socket.rotation, _shipRoot);
            GrabbableObject item = instance.GetComponent<GrabbableObject>();
            NetworkObject networkObject = instance.GetComponent<NetworkObject>();
            if (!IsBasicFlashlight(item) || networkObject == null)
            {
                UnityEngine.Object.Destroy(instance);
                return false;
            }

            instance.SetActive(true);
            item.isInElevator = true;
            item.isInShipRoom = true;
            item.isInFactory = false;
            // The vanilla Item and prefab are never mutated. In particular, preserve the basic
            // flashlight's authored root scale and ordinary pickup/drop/sell behaviour.
            _presentation.SettleAtSocket(item, slot);
            networkObject.Spawn();
            BindSlot(slot, item);
            _presentation.ObserveStarted(item);
            // Preserve charge across rebuilds with the existing vanilla ClientRpc; no shelf
            // message or additional replicated state is introduced.
            if (charge != 100)
                item.SyncBatteryClientRpc(Mathf.Clamp(charge, 0, 100));
            return true;
        }

        private static bool TryDespawn(GrabbableObject item)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsListening || !network.IsServer || item == null || !IsUnheld(item))
                return false;
            NetworkObject networkObject = item.NetworkObject;
            if (networkObject == null || !networkObject.IsSpawned)
                return false;
            try
            {
                networkObject.Despawn(true);
                return true;
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"[ShipSystems.FlashlightShelf] Could not remove flashlight: {ex.Message}");
                return false;
            }
        }

        private GrabbableObject ResolveSlot(int slot)
        {
            if (!_bound[slot] || !_slots[slot].TryGet(out NetworkObject networkObject)
                || networkObject == null || !networkObject.IsSpawned)
                return null;
            return networkObject.GetComponent<GrabbableObject>();
        }

        private void BindSlot(int slot, GrabbableObject item)
        {
            _slots[slot] = new NetworkObjectReference(item.NetworkObject);
            _bound[slot] = true;
        }

        private void ClearSlot(int slot)
        {
            _slots[slot] = default;
            _bound[slot] = false;
        }

        private bool IsBound(GrabbableObject item) => BoundSlot(item) >= 0;

        private int BoundSlot(GrabbableObject item)
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                if (ResolveSlot(i) == item)
                    return i;
            }
            return -1;
        }

        private bool IsInsideShip(GrabbableObject item)
        {
            return item != null && _round != null && _round.shipBounds != null
                && _round.shipBounds.bounds.Contains(item.transform.position);
        }

        internal static bool IsBasicFlashlight(GrabbableObject item)
        {
            return item is FlashlightItem && item != null && item.itemProperties != null
                && string.Equals(item.itemProperties.itemName, "Flashlight", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsUnheld(GrabbableObject item)
        {
            return item != null && item.playerHeldBy == null && !item.isHeld && !item.isHeldByEnemy && item.parentObject == null;
        }
    }
}
