using System;
using GameNetcodeStuff;
using Unity.Netcode;
using Y4NGZCompany.Bootstrap;
using Y4NGZCore.Modules;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// #1560 B1: taking a docked restore item out of the docking player's hands. Vanilla's
    /// DespawnHeldObject never clears control tips (PlayerControllerB.cs:2682-2706), and from the host
    /// for a remote player its owner-only ServerRpc refuses to run (:2737-2746), so the item stayed in
    /// that client's hand. Consumption goes through vanilla's slot destroy instead.
    ///
    /// <para>The host's own player: DestroyItemInSlotAndSync, which is owner-only (:7072-7084), clears
    /// the slot, despawns the item and syncs every peer. A client's player: the host first tells that
    /// client alone (MsgRestoreItemConsumed) to run the owner half of DestroyItemInSlot, because
    /// DestroyItemInSlotClientRpc skips the owner (:7134); the ClientRpc then runs it on every other
    /// peer, the host included, which despawns (:7191-7194). Afterwards only the consuming player's
    /// control tips are rebuilt from what they now hold. Wire I/O lives in
    /// ShipSystemsController.Networking.cs.</para>
    /// </summary>
    internal sealed partial class ShipSystemsController
    {
        /// <summary>
        /// Server: removes <paramref name="item"/>, which <paramref name="player"/> docked, from their hands.
        /// False when there was nothing to remove or the removal threw (logged as a warning).
        /// </summary>
        private bool ConsumeRestoreItem(PlayerControllerB player, GrabbableObject item)
        {
            if (player == null || item == null)
                return false;

            try
            {
                int slot = FindItemSlot(player, item);
                if (slot < 0)
                {
                    DespawnUnslottedRestoreItem(item);
                    return true;
                }

                GameNetworkManager game = GameNetworkManager.Instance;
                if (game != null && player == game.localPlayerController)
                {
                    player.DestroyItemInSlotAndSync(slot);
                    RefreshControlTips(player);
                    return true;
                }

                SendRestoreItemConsumed(player.actualClientId, slot, item.NetworkObjectId);
                player.DestroyItemInSlotClientRpc(slot);
                return true;
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] Could not consume the docked restore item: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Client: the host consumed the restore item in hotbar <paramref name="slot"/> of the local player.
        /// Runs the owner half of vanilla's slot destroy while that slot still holds the item, then rebuilds
        /// the local control tips.
        /// </summary>
        private void ApplyRestoreItemConsumedLocal(int slot, ulong networkObjectId)
        {
            GameNetworkManager game = GameNetworkManager.Instance;
            PlayerControllerB player = game != null ? game.localPlayerController : null;
            if (player == null)
                return;

            GrabbableObject[] slots = player.ItemSlots;
            if (slots != null && slot >= 0 && slot < slots.Length && IsConsumedRestoreItem(slots[slot], networkObjectId))
            {
                try
                {
                    player.DestroyItemInSlot(slot);
                }
                catch (Exception ex)
                {
                    ShipSystemsBootstrap.Log.LogWarning(
                        $"[LGUShipSystems] Could not clear the docked restore item from slot {slot}: {ex.Message}");
                }
            }

            RefreshControlTips(player);
        }

        // The named item while it lives, or a reference Unity already destroyed: the host's despawn can
        // arrive before this message, and GrabbableObject has no despawn hook and an OnDestroy that only
        // drops its radar icon (GrabbableObject.cs:806-813), so the slot still holds the dead item. An
        // empty slot has nothing left to destroy.
        private static bool IsConsumedRestoreItem(GrabbableObject item, ulong networkObjectId)
        {
            if (ReferenceEquals(item, null))
                return false;
            if (item == null)
                return true;
            return item.NetworkObjectId == networkObjectId;
        }

        // The hotbar slot holding the item, the selected slot first.
        private static int FindItemSlot(PlayerControllerB player, GrabbableObject item)
        {
            GrabbableObject[] slots = player.ItemSlots;
            if (slots == null)
                return -1;

            int selected = player.currentItemSlot;
            if (selected >= 0 && selected < slots.Length && slots[selected] == item)
                return selected;

            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] == item)
                    return i;
            }

            return -1;
        }

        // In no hotbar slot of its holder: the host despawns it, so a restore never leaves the item behind.
        private static void DespawnUnslottedRestoreItem(GrabbableObject item)
        {
            ModuleDiagnostics.WarnOnce(
                "shipsystems.battery.restoreItemNotSlotted",
                "[LGUShipSystems] A docked restore item was in no hotbar slot of its holder; the host despawned it directly.");
            NetworkObject networkObject = item.NetworkObject;
            if (networkObject != null && networkObject.IsSpawned)
                networkObject.Despawn(true);
            else if (item.gameObject != null)
                UnityEngine.Object.Destroy(item.gameObject);
        }

        // Vanilla's hand-back after the terminal: the held item's tips, else none.
        private static void RefreshControlTips(PlayerControllerB player)
        {
            HUDManager hud = HUDManager.Instance;
            if (hud == null)
                return;

            GrabbableObject held = player.currentlyHeldObjectServer;
            if (player.isHoldingObject && held != null)
                held.SetControlTipsForItem();
            else
                hud.ClearControlTips();
        }
    }
}
