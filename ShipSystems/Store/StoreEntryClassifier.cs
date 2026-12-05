namespace Y4NGZCompany.ShipSystems.Store
{
    /// <summary>Which vanilla index (if any) owns a <c>buy</c> noun's result node.</summary>
    internal enum StoreNounSource
    {
        ShipUnlockable,
        Item,
        Vehicle,
        Other,
    }

    /// <summary>
    /// Chooses the section of the custom terminal's store for one <c>buy</c> entry; it never changes the
    /// entry's noun, name, price or the <c>buy &lt;noun&gt;</c> text vanilla receives. First matching rule wins:
    /// <list type="number">
    /// <item>Override Hide: not listed.</item>
    /// <item>Override Upgrade: Upgrade; override Furniture: Furniture (any source).</item>
    /// <item>Vehicle source: Vehicle (STORE / VEHICLES).</item>
    /// <item>Item source: Item (STORE / ITEMS).</item>
    /// <item>Other source (a buy noun no vanilla index owns): Item.</item>
    /// <item>Ship unlockable: see <see cref="ClassifyUnlockable"/>.</item>
    /// </list>
    /// Ship unlockable rules: suit is Furniture; LethalLib ShipUpgrade hint is Upgrade; LethalLib Decor hint is
    /// Furniture; always in stock is Upgrade; placeable is Furniture; otherwise Upgrade.
    /// The result is always one of Upgrade, Furniture, Item or Vehicle. A ship unlockable these rules make an
    /// Upgrade that is neither one of the game's first 34 unlockable slots nor a vanilla name is another mod's
    /// ship upgrade: SHIP UPGRADES lists it under SHIP instead of SYSTEMS (#1878). An override never does.
    /// </summary>
    internal static class StoreEntryClassifier
    {
        /// <summary>
        /// False when the override hides the entry; otherwise <paramref name="kind"/> is its section and
        /// <paramref name="listUnderShip"/> says whether it is another mod's ship upgrade.
        /// </summary>
        internal static bool TryClassify(StoreNounSource source, in StoreUnlockableFacts unlockable,
            StoreClassificationOverride classification, out StoreEntryKind kind, out bool listUnderShip)
        {
            listUnderShip = false;
            if (classification == StoreClassificationOverride.Hide)
            {
                kind = StoreEntryKind.Item;
                return false;
            }

            if (classification == StoreClassificationOverride.Upgrade)
            {
                kind = StoreEntryKind.Upgrade;
                return true;
            }

            if (classification == StoreClassificationOverride.Furniture)
            {
                kind = StoreEntryKind.Furniture;
                return true;
            }

            switch (source)
            {
                case StoreNounSource.Vehicle:
                    kind = StoreEntryKind.Vehicle;
                    return true;
                case StoreNounSource.Item:
                    kind = StoreEntryKind.Item;
                    return true;
                case StoreNounSource.Other:
                    kind = StoreEntryKind.Item;
                    return true;
                case StoreNounSource.ShipUnlockable:
                default:
                    kind = ClassifyUnlockable(in unlockable);
                    listUnderShip = kind == StoreEntryKind.Upgrade
                        && !VanillaUnlockables.IsVanilla(unlockable.UnlockableId, unlockable.Name);
                    return true;
            }
        }

        internal static StoreEntryKind ClassifyUnlockable(in StoreUnlockableFacts facts)
        {
            if (facts.IsSuit)
                return StoreEntryKind.Furniture;
            if (facts.Hint == StoreModHint.ShipUpgrade)
                return StoreEntryKind.Upgrade;
            if (facts.Hint == StoreModHint.Decor)
                return StoreEntryKind.Furniture;
            if (facts.AlwaysInStock)
                return StoreEntryKind.Upgrade;
            if (facts.Placeable)
                return StoreEntryKind.Furniture;
            return StoreEntryKind.Upgrade;
        }
    }
}
