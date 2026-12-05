using System;
using System.Collections.Generic;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Store;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// The live game's answers to <see cref="StoreCatalog"/>'s lookups, for one terminal session.
    /// Read-only: every purchase goes through vanilla (a <c>buy</c> submit, or an unlockable's own
    /// shop node loaded as that submit would load it), so vanilla's <c>LoadNewNodeIfAffordable</c>
    /// and the host's RPCs own credits and delivery.
    /// </summary>
    internal sealed class ShopDataProvider : IStoreLookups
    {
        // The override config whose rejected entries were last logged: one warning per value.
        private static string _warnedOverrideConfig;

        private readonly Terminal _terminal;
        private LethalLibStoreHints _hints = LethalLibStoreHints.Empty;
        private bool _warnedHintsUnreadable;

        internal ShopDataProvider(Terminal terminal)
        {
            _terminal = terminal;
        }

        /// <summary>
        /// Replaces <paramref name="into"/> with every vanilla <c>buy</c> noun this terminal sells, and every mod
        /// ship unlockable sold only through its own shop node.
        /// </summary>
        internal void Discover(StoreClassificationOverrides overrides, List<StoreEntry> into)
        {
            _hints = LethalLibStoreHints.Load();
            if (!_hints.Readable && !_warnedHintsUnreadable)
            {
                _warnedHintsUnreadable = true;
                TerminalBootstrap.Log?.LogWarning("[Store] LethalLib's unlockable StoreType could not be read; "
                    + "modded unlockables fall back to the placeable and always-in-stock rule.");
            }

            TerminalNodesList nodes = _terminal != null ? _terminal.terminalNodes : null;
            StoreCatalog.Discover(nodes != null ? nodes.allKeywords : null, this, overrides, into);
            // #1760 W18-A: the vanilla-terminal upgrade nouns are SHIP UPGRADES refits, not store rows.
            into.RemoveAll(static entry => VanillaUpgradesCommand.IsOwnNode(entry.Node));
        }

        /// <summary>
        /// The local <c>Terminal</c> / <c>Upgrade Classification Overrides</c> key. Entries it cannot
        /// read are warned about once per config value, not once per terminal open.
        /// </summary>
        internal static StoreClassificationOverrides ParseOverrides()
        {
            string config = ShipSystemsBootstrap.UpgradeClassificationOverrides?.Value;
            if (string.IsNullOrWhiteSpace(config))
                return StoreClassificationOverrides.Empty;

            var rejected = new List<string>();
            StoreClassificationOverrides overrides = StoreClassificationOverrides.Parse(config, rejected);
            if (rejected.Count > 0 && !string.Equals(config, _warnedOverrideConfig, StringComparison.Ordinal))
            {
                _warnedOverrideConfig = config;
                TerminalBootstrap.Log?.LogWarning("[Store] Upgrade Classification Overrides ignored "
                    + string.Join(", ", rejected)
                    + "; each entry must be Name=Upgrade, Name=Furniture or Name=Hide.");
            }

            return overrides;
        }

        public int UnlockableCount
        {
            get
            {
                List<UnlockableItem> unlockables = CurrentUnlockables();
                return unlockables != null ? unlockables.Count : 0;
            }
        }

        public bool TryGetShopNode(int unlockableId, out TerminalNode shopNode, out bool alreadyUnlocked)
        {
            shopNode = null;
            alreadyUnlocked = false;
            List<UnlockableItem> unlockables = CurrentUnlockables();
            if (unlockables == null || unlockableId < 0 || unlockableId >= unlockables.Count)
                return false;

            UnlockableItem unlockable = unlockables[unlockableId];
            if (unlockable == null)
                return false;

            shopNode = unlockable.shopSelectionNode;
            alreadyUnlocked = unlockable.alreadyUnlocked;
            return true;
        }

        public bool TryGetUnlockable(int unlockableId, TerminalNode node, out StoreUnlockableFacts facts)
        {
            facts = default;
            List<UnlockableItem> unlockables = CurrentUnlockables();
            if (unlockables == null || unlockableId < 0 || unlockableId >= unlockables.Count)
                return false;

            UnlockableItem unlockable = unlockables[unlockableId];
            if (unlockable == null)
                return false;

            bool placeable = unlockable.IsPlaceable
                || (unlockable.spawnPrefab
                    && unlockable.prefabObject != null
                    && unlockable.prefabObject.GetComponentInChildren<PlaceableShipObject>(true) != null);
            facts = new StoreUnlockableFacts(
                unlockable.unlockableName,
                unlockable.alwaysInStock,
                placeable,
                isSuit: unlockable.unlockableType == 0,
                owned: unlockable.hasBeenUnlockedByPlayer || unlockable.alreadyUnlocked,
                inStorage: unlockable.inStorage,
                inStock: unlockable.alwaysInStock || InDecorRotation(unlockable.shopSelectionNode) || InDecorRotation(node),
                hint: _hints.Lookup(unlockable),
                unlockableId: unlockableId);
            return true;
        }

        public bool TryGetItem(int buyItemIndex, out StoreItemFacts facts)
        {
            facts = default;
            Item[] items = _terminal != null ? _terminal.buyableItemsList : null;
            if (items == null || buyItemIndex < 0 || buyItemIndex >= items.Length)
                return false;

            Item item = items[buyItemIndex];
            if (item == null || !QuotaStoreItemGate.IsUnlocked(item.itemName))
                return false;

            // Vanilla's display and charge formula (Terminal.cs TextPostProcess and LoadNewNodeIfAffordable).
            facts = new StoreItemFacts(item.itemName, (int)((float)item.creditsWorth * ((float)SalePercent(buyItemIndex) / 100f)));
            return true;
        }

        public bool TryGetVehicle(int buyVehicleIndex, TerminalNode node, out StoreVehicleFacts facts)
        {
            facts = default;
            BuyableVehicle[] vehicles = _terminal != null ? _terminal.buyableVehicles : null;
            if (vehicles == null || node == null || buyVehicleIndex < 0 || buyVehicleIndex >= vehicles.Length)
                return false;

            BuyableVehicle vehicle = vehicles[buyVehicleIndex];
            if (vehicle == null)
                return false;

            // The sale slot after the items, as LoadNewNodeIfAffordable charges it.
            Item[] items = _terminal.buyableItemsList;
            int saleIndex = (items != null ? items.Length : 0) + buyVehicleIndex;
            facts = new StoreVehicleFacts(vehicle.vehicleDisplayName, (int)((float)node.itemCost * ((float)SalePercent(saleIndex) / 100f)));
            return true;
        }

        /// <summary>The game's ship unlockables; null in the menu or before a client's ship has loaded.</summary>
        private static List<UnlockableItem> CurrentUnlockables()
        {
            StartOfRound round = StartOfRound.Instance;
            UnlockablesList list = round != null ? round.unlockablesList : null;
            return list != null ? list.unlockables : null;
        }

        private bool InDecorRotation(TerminalNode node)
        {
            List<TerminalNode> decor = _terminal != null ? _terminal.ShipDecorSelection : null;
            return node != null && decor != null && decor.Contains(node);
        }

        /// <summary>The terminal's sale percentage for a slot; full price for a slot vanilla never sized.</summary>
        private int SalePercent(int index)
        {
            int[] percentages = _terminal != null ? _terminal.itemSalesPercentages : null;
            return percentages != null && index >= 0 && index < percentages.Length ? percentages[index] : 100;
        }
    }
}
