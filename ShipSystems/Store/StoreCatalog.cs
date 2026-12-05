using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Store
{
    internal enum StoreEntryKind
    {
        Upgrade,
        Furniture,
        Item,
        Vehicle,
    }

    internal enum StoreClassificationOverride
    {
        None,
        Upgrade,
        Furniture,
        Hide,
    }

    /// <summary>LethalLib's <c>StoreType</c> for a registered unlockable, read by <see cref="LethalLibStoreHints"/>.</summary>
    internal enum StoreModHint
    {
        None,
        ShipUpgrade,
        Decor,
    }

    internal readonly struct StoreUnlockableFacts
    {
        internal readonly string Name;
        internal readonly bool AlwaysInStock;
        internal readonly bool Placeable;
        internal readonly bool IsSuit;
        internal readonly bool Owned;
        internal readonly bool InStorage;
        internal readonly bool InStock;
        internal readonly StoreModHint Hint;
        /// <summary>The unlockable's list slot; -1 when unknown, which classifies by name only.</summary>
        internal readonly int UnlockableId;

        internal StoreUnlockableFacts(string name, bool alwaysInStock, bool placeable, bool isSuit,
            bool owned, bool inStorage, bool inStock, StoreModHint hint = StoreModHint.None, int unlockableId = -1)
        {
            Name = name;
            AlwaysInStock = alwaysInStock;
            Placeable = placeable;
            IsSuit = isSuit;
            Owned = owned;
            InStorage = inStorage;
            InStock = inStock;
            Hint = hint;
            UnlockableId = unlockableId;
        }
    }

    internal readonly struct StoreItemFacts
    {
        internal readonly string Name;
        internal readonly int Price;

        internal StoreItemFacts(string name, int price)
        {
            Name = name;
            Price = price;
        }
    }

    internal readonly struct StoreVehicleFacts
    {
        internal readonly string Name;
        internal readonly int Price;

        internal StoreVehicleFacts(string name, int price)
        {
            Name = name;
            Price = price;
        }
    }

    internal interface IStoreLookups
    {
        bool TryGetUnlockable(int unlockableId, TerminalNode node, out StoreUnlockableFacts facts);
        bool TryGetItem(int buyItemIndex, out StoreItemFacts facts);
        bool TryGetVehicle(int buyVehicleIndex, TerminalNode node, out StoreVehicleFacts facts);

        /// <summary>How many ship unlockables the game has; 0 while it has no list (menu, or a client before the ship loads).</summary>
        int UnlockableCount { get; }

        /// <summary>
        /// An unlockable's own shop node (vanilla's <c>shopSelectionNode</c>, null when it has none) and whether
        /// the ship starts with it; false when there is no such unlockable.
        /// </summary>
        bool TryGetShopNode(int unlockableId, out TerminalNode shopNode, out bool alreadyUnlocked);
    }

    internal sealed class StoreEntry
    {
        internal string Name;
        // SubmitText is null when Enter loads Node instead: an unlockable with no buy noun (Noun is null too, #1878), or one
        // whose noun vanilla's parser cannot reach from "buy <noun>" (#1904).
        internal string Noun;
        internal string SubmitText;
        internal StoreEntryKind Kind;
        // #1878: another mod's ship upgrade, listed under SHIP UPGRADES / SHIP after the refits, not under SYSTEMS.
        internal bool ListUnderShip;
        internal int Price;
        internal bool Owned;
        internal bool InStorage;
        internal bool InStock;
        internal int ShipUnlockableId = -1;
        internal int BuyItemIndex = -1;
        internal int BuyVehicleIndex = -1;
        internal TerminalNode Node;
    }

    /// <summary>Local presentation overrides; these never change the vanilla sale or purchase.</summary>
    internal sealed class StoreClassificationOverrides
    {
        internal static readonly StoreClassificationOverrides Empty = new StoreClassificationOverrides(null);
        private readonly Dictionary<string, StoreClassificationOverride> _entries;

        private StoreClassificationOverrides(Dictionary<string, StoreClassificationOverride> entries)
        {
            _entries = entries;
        }

        internal static StoreClassificationOverrides Parse(string config, List<string> rejected = null)
        {
            if (string.IsNullOrWhiteSpace(config))
                return Empty;

            var entries = new Dictionary<string, StoreClassificationOverride>(StringComparer.OrdinalIgnoreCase);
            string[] parts = config.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string entry = parts[i].Trim();
                int separator = entry.IndexOf('=');
                string name = separator >= 0 ? entry.Substring(0, separator).Trim() : string.Empty;
                string value = separator >= 0 ? entry.Substring(separator + 1).Trim() : string.Empty;
                StoreClassificationOverride classification;
                if (string.Equals(value, "Upgrade", StringComparison.OrdinalIgnoreCase))
                    classification = StoreClassificationOverride.Upgrade;
                else if (string.Equals(value, "Furniture", StringComparison.OrdinalIgnoreCase))
                    classification = StoreClassificationOverride.Furniture;
                else if (string.Equals(value, "Hide", StringComparison.OrdinalIgnoreCase))
                    classification = StoreClassificationOverride.Hide;
                else
                    classification = StoreClassificationOverride.None;

                if (name.Length == 0 || classification == StoreClassificationOverride.None)
                {
                    rejected?.Add(entry);
                    continue;
                }

                entries[name] = classification;
            }

            return entries.Count == 0 ? Empty : new StoreClassificationOverrides(entries);
        }

        internal StoreClassificationOverride Lookup(string name, string noun)
        {
            if (_entries == null)
                return StoreClassificationOverride.None;
            if (name != null && _entries.TryGetValue(name, out StoreClassificationOverride classification))
                return classification;
            return noun != null && _entries.TryGetValue(noun, out classification)
                ? classification
                : StoreClassificationOverride.None;
        }
    }

    /// <summary>Discovers buy nouns and shop nodes without owning credits, purchases or any live Unity state.</summary>
    internal static class StoreCatalog
    {
        internal const string BuyVerb = "buy";

        internal static TerminalKeyword FindBuyVerb(TerminalKeyword[] allKeywords)
        {
            if (allKeywords == null)
                return null;

            for (int i = 0; i < allKeywords.Length; i++)
            {
                TerminalKeyword keyword = allKeywords[i];
                if (keyword != null && keyword.isVerb && string.Equals(keyword.word, BuyVerb, StringComparison.OrdinalIgnoreCase))
                    return keyword;
            }

            return null;
        }

        private sealed class NodeReferenceComparer : IEqualityComparer<TerminalNode>
        {
            internal static readonly NodeReferenceComparer Instance = new NodeReferenceComparer();

            public bool Equals(TerminalNode x, TerminalNode y) => ReferenceEquals(x, y);

            public int GetHashCode(TerminalNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        internal static void Discover(TerminalKeyword[] allKeywords, IStoreLookups lookups,
            StoreClassificationOverrides overrides, List<StoreEntry> into)
        {
            into.Clear();
            TerminalKeyword buy = FindBuyVerb(allKeywords);
            if (buy == null || buy.compatibleNouns == null)
                return;

            var unlockables = new HashSet<int>();
            var items = new HashSet<int>();
            var vehicles = new HashSet<int>();
            var others = new HashSet<TerminalNode>(NodeReferenceComparer.Instance);
            CompatibleNoun[] nouns = buy.compatibleNouns;
            for (int i = 0; i < nouns.Length; i++)
            {
                CompatibleNoun compatible = nouns[i];
                if (compatible == null || compatible.noun == null || compatible.result == null)
                    continue;

                TerminalNode node = compatible.result;
                string noun = compatible.noun.word;
                string name;
                StoreNounSource source;
                StoreUnlockableFacts unlockableFacts = default;
                StoreEntryKind kind;
                int price;
                bool owned = false;
                bool inStorage = false;
                bool inStock = true;
                int unlockableId = -1;
                int itemIndex = -1;
                int vehicleIndex = -1;
                if (node.shipUnlockableID >= 0)
                {
                    if (!unlockables.Add(node.shipUnlockableID)
                        || !lookups.TryGetUnlockable(node.shipUnlockableID, node, out StoreUnlockableFacts facts))
                        continue;
                    source = StoreNounSource.ShipUnlockable;
                    unlockableFacts = facts;
                    name = facts.Name;
                    price = node.itemCost;
                    owned = facts.Owned;
                    inStorage = facts.InStorage;
                    inStock = facts.InStock;
                    unlockableId = node.shipUnlockableID;
                }
                else if (node.buyItemIndex >= 0)
                {
                    if (!items.Add(node.buyItemIndex) || !lookups.TryGetItem(node.buyItemIndex, out StoreItemFacts facts))
                        continue;
                    name = facts.Name;
                    source = StoreNounSource.Item;
                    price = facts.Price;
                    itemIndex = node.buyItemIndex;
                }
                else if (node.buyVehicleIndex >= 0)
                {
                    if (!vehicles.Add(node.buyVehicleIndex)
                        || !lookups.TryGetVehicle(node.buyVehicleIndex, node, out StoreVehicleFacts facts))
                        continue;
                    name = facts.Name;
                    source = StoreNounSource.Vehicle;
                    price = facts.Price;
                    vehicleIndex = node.buyVehicleIndex;
                }
                else if (others.Add(node))
                {
                    // A buy noun no vanilla index owns (vanilla's survival kit bundle, or a mod's own buy word): vanilla still
                    // handles it by its noun, so it is listed as written, once per result node.
                    source = StoreNounSource.Other;
                    name = noun;
                    price = node.itemCost;
                }
                else
                {
                    continue;
                }

                // A negative price is not a sale: the ship's starting furniture carries -1 and vanilla never sells it.
                if (price < 0)
                    continue;

                if (string.IsNullOrWhiteSpace(name))
                    name = noun;
                if (!StoreEntryClassifier.TryClassify(source, in unlockableFacts,
                        (overrides ?? StoreClassificationOverrides.Empty).Lookup(name, noun), out kind, out bool listUnderShip))
                    continue;

                into.Add(new StoreEntry
                {
                    Name = name,
                    Noun = noun,
                    // #1904: a ship unlockable vanilla's parse of "buy <noun>" would not reach is bought through its own node.
                    SubmitText = source != StoreNounSource.ShipUnlockable || BuyReachesNoun(allKeywords, nouns, compatible)
                        ? BuyVerb + " " + noun
                        : null,
                    Kind = kind,
                    ListUnderShip = listUnderShip,
                    Price = price,
                    Owned = owned,
                    InStorage = inStorage,
                    InStock = inStock,
                    ShipUnlockableId = unlockableId,
                    BuyItemIndex = itemIndex,
                    BuyVehicleIndex = vehicleIndex,
                    Node = node,
                });
            }

            DiscoverShopNodes(lookups, overrides, unlockables, into);
        }

        /// <summary>
        /// #1904: whether vanilla's parse of <c>buy &lt;word&gt;</c> is sure to reach <paramref name="own"/>'s node. Vanilla
        /// (<c>Terminal.ParsePlayerSentence</c>, <c>ParseWord</c>) lowercases the typed line, removes punctuation, splits
        /// it on spaces, ignores a token shorter than two characters and takes the first keyword whose word equals a token,
        /// else the first whose word starts with a prefix of it; it then answers with the first of buy's compatible nouns
        /// naming that keyword. A word with a capital, punctuation or a space therefore never matches itself, and its
        /// first token can name another keyword: <c>buy ship inventory</c> reached Ship Node Relay's <c>shipnoderelay</c>.
        /// Of two entries sharing one noun, only the first is reached.
        /// </summary>
        private static bool BuyReachesNoun(TerminalKeyword[] allKeywords, CompatibleNoun[] buyNouns, CompatibleNoun own)
        {
            TerminalKeyword noun = own.noun;
            string word = noun.word;
            if (word == null || word.Length < 2)
                return false;

            for (int i = 0; i < word.Length; i++)
            {
                char c = word[i];
                if (char.IsPunctuation(c) || char.IsWhiteSpace(c) || char.IsSurrogate(c) || char.ToLower(c) != c)
                    return false;
            }

            TerminalKeyword parsed = null;
            for (int i = 0; i < allKeywords.Length; i++)
            {
                TerminalKeyword keyword = allKeywords[i];
                if (keyword != null && string.Equals(keyword.word, word, StringComparison.Ordinal))
                {
                    parsed = keyword;
                    break;
                }
            }
            if (!ReferenceEquals(parsed, noun))
                return false;

            for (int i = 0; i < buyNouns.Length; i++)
            {
                CompatibleNoun compatible = buyNouns[i];
                if (compatible != null && ReferenceEquals(compatible.noun, noun))
                    return ReferenceEquals(compatible, own);
            }

            return false;
        }

        /// <summary>
        /// #1878: a mod's ship unlockable with no buy noun, sold only through its own shop node. It is listed
        /// when no buy noun named it, the ship does not start with it, it is neither a suit nor a vanilla
        /// unlockable, its shop node buys this unlockable at a price through a confirmation node (a node that
        /// buys on one Enter is left alone), and it is a mod ship upgrade (SHIP) or
        /// a local Upgrade or Furniture override places it. It has no noun: the page loads its node.
        /// </summary>
        private static void DiscoverShopNodes(IStoreLookups lookups, StoreClassificationOverrides overrides,
            HashSet<int> named, List<StoreEntry> into)
        {
            int count = lookups.UnlockableCount;
            for (int id = 0; id < count; id++)
            {
                if (named.Contains(id)
                    || !lookups.TryGetShopNode(id, out TerminalNode node, out bool alreadyUnlocked)
                    || alreadyUnlocked || node == null || node.shipUnlockableID != id || node.itemCost < 0
                    || !node.isConfirmationNode
                    || !lookups.TryGetUnlockable(id, node, out StoreUnlockableFacts facts)
                    || facts.IsSuit || string.IsNullOrWhiteSpace(facts.Name)
                    || VanillaUnlockables.IsVanilla(facts.UnlockableId, facts.Name))
                    continue;

                StoreClassificationOverride classification = (overrides ?? StoreClassificationOverrides.Empty).Lookup(facts.Name, null);
                if (!StoreEntryClassifier.TryClassify(StoreNounSource.ShipUnlockable, in facts, classification,
                        out StoreEntryKind kind, out bool listUnderShip)
                    || (!listUnderShip && classification == StoreClassificationOverride.None))
                    continue;

                into.Add(new StoreEntry
                {
                    Name = facts.Name,
                    Kind = kind,
                    ListUnderShip = listUnderShip,
                    Price = node.itemCost,
                    Owned = facts.Owned,
                    InStorage = facts.InStorage,
                    InStock = facts.InStock,
                    ShipUnlockableId = id,
                    Node = node,
                });
            }
        }
    }
}
