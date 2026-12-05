using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// One ship upgrade (#1525 S7p): its terminal text, its levels and the two host config keys
    /// generated from it. Everything an upgrade needs from shared code is here, so adding one is
    /// an enum member plus an entry in <see cref="ShipUpgradeCatalog"/>. Unity-free: linked into
    /// the regression suites.
    ///
    /// <para>Used IDs: WiderShip = 1, TwoStoryShip = 2, PaintJobs = 3, ShipCameras = 4,
    /// BatteryShield = 5, FlashlightShelf = 6, FuelEfficiency = 7, Beacon = 9 (the Brighter
    /// Floodlights refit, #1560; its config stem stays Beacon), Turret = 10 (the roof turret,
    /// #1560), SurgeGuard = 11 (#1760 S3), ReserveCell = 12 (#1760 W13-S2), DoorCapacitor = 13
    /// (#1760 W13-S4). ID 8 (<c>EmpPulse</c>) is reserved: the refit was cut in #1760, and a save
    /// that owns it loads without it.</para>
    /// </summary>
    internal sealed class ShipUpgradeDefinition
    {
        /// <summary>The purchase refusal for a missing mod when no mod name is known.</summary>
        internal const string UnnamedMissingModText = "REQUIRED MOD NOT INSTALLED.";

        private static readonly IReadOnlyList<float> SinglePriceMultiplier = Array.AsReadOnly(new[] { 1f });

        internal ShipUpgradeId Id { get; }
        internal string Title { get; }
        internal string ShortDescription { get; }
        internal string Flavor { get; }
        internal string IconCode { get; }

        /// <summary>The <c>Ship Upgrades</c> key stem: <c>"&lt;ConfigName&gt; Enabled"</c> and <c>"&lt;ConfigName&gt; Price"</c>.</summary>
        internal string ConfigName { get; }

        /// <summary>Default of the <c>Price</c> key: the level-one price in credits.</summary>
        internal int DefaultPrice { get; }

        /// <summary>Default of the <c>Enabled</c> key.</summary>
        internal bool DefaultEnabled { get; }

        /// <summary>
        /// The upstream mod the upgrade needs, named in both config descriptions; null when it
        /// needs none.
        /// </summary>
        internal string RequiredModName { get; }

        /// <summary>
        /// The BepInEx plugin GUID of that mod; null or empty when it needs none. While the mod
        /// is not loaded the upgrade is neither offered, sold nor listed
        /// (<see cref="RefitModPresence.IsRequiredModPresent"/>).
        /// </summary>
        internal string RequiredModGuid { get; }

        /// <summary>
        /// The purchase refusal while that mod is not loaded: <c>"REQUIRES &lt;NAME&gt; MOD."</c>
        /// from <see cref="RequiredModName"/>, or <see cref="UnnamedMissingModText"/>.
        /// </summary>
        internal string MissingModText { get; }

        /// <summary>Highest level; 1 for a one-shot upgrade.</summary>
        internal int MaxLevel { get; }

        /// <summary>
        /// False: levels are bought in order, one at a time. True: the first purchase (level 0 to
        /// any level) is paid once; after that any other level may be chosen for free, including
        /// back to level 1 (see <see cref="RefitPurchaseRules.IsRequestableLevel"/>).
        /// </summary>
        internal bool SelectableLevels { get; }

        /// <summary>
        /// Sequential: the price of level L is the level-one price × entry
        /// <c>min(L - 1, Count - 1)</c>. Selectable: exactly one entry, the first-purchase
        /// multiplier (the constructor throws otherwise); later selections are free. A 0 entry is
        /// free. See <see cref="RefitPricing.PriceFor"/>.
        /// </summary>
        internal IReadOnlyList<float> LevelPriceMultipliers { get; }

        /// <summary>Display names per level (full names in the terminal sub-rows); null means "Level 1".."Level N".</summary>
        internal IReadOnlyList<string> LevelNames { get; }

        internal ShipUpgradeDefinition(
            ShipUpgradeId id,
            string title,
            string shortDescription,
            string flavor,
            string iconCode,
            string configName,
            int defaultPrice,
            bool defaultEnabled = true,
            string requiredModName = null,
            string requiredModGuid = null,
            int maxLevel = 1,
            bool selectableLevels = false,
            IReadOnlyList<float> levelPriceMultipliers = null,
            IReadOnlyList<string> levelNames = null)
        {
            if (maxLevel < 1)
                throw new ArgumentOutOfRangeException(nameof(maxLevel), maxLevel, "An upgrade has at least one level.");

            Id = id;
            Title = title;
            ShortDescription = shortDescription;
            Flavor = flavor;
            IconCode = iconCode;
            ConfigName = configName;
            DefaultPrice = defaultPrice;
            DefaultEnabled = defaultEnabled;
            RequiredModName = requiredModName;
            RequiredModGuid = requiredModGuid;
            MissingModText = BuildMissingModText(requiredModName);
            MaxLevel = maxLevel;
            SelectableLevels = selectableLevels;
            // Copied so a caller's list cannot change a catalogue entry afterwards.
            LevelPriceMultipliers = levelPriceMultipliers == null || levelPriceMultipliers.Count == 0
                ? SinglePriceMultiplier
                : Array.AsReadOnly(Copy(levelPriceMultipliers));
            if (SelectableLevels && LevelPriceMultipliers.Count != 1)
                throw new ArgumentException($"Upgrade '{id}' ({configName}): a selectable entry needs exactly one price multiplier.", nameof(levelPriceMultipliers));
            LevelNames = levelNames == null ? null : Array.AsReadOnly(Copy(levelNames));
        }

        /// <summary>The display name of <paramref name="level"/>; "Level N" when none is set.</summary>
        internal string LevelName(int level)
        {
            if (LevelNames != null && level >= 1 && level <= LevelNames.Count && !string.IsNullOrEmpty(LevelNames[level - 1]))
                return LevelNames[level - 1];
            return "Level " + level.ToString(CultureInfo.InvariantCulture);
        }

        // "Wider Ship Mod" -> "REQUIRES WIDER SHIP MOD."; "2 Story Ship" -> "REQUIRES 2 STORY SHIP MOD.".
        private static string BuildMissingModText(string requiredModName)
        {
            if (string.IsNullOrEmpty(requiredModName))
                return UnnamedMissingModText;

            string name = requiredModName.ToUpperInvariant();
            return "REQUIRES " + name + (name.EndsWith(" MOD", StringComparison.Ordinal) ? string.Empty : " MOD") + ".";
        }

        private static T[] Copy<T>(IReadOnlyList<T> source)
        {
            var copy = new T[source.Count];
            for (int i = 0; i < copy.Length; i++)
                copy[i] = source[i];
            return copy;
        }
    }

    internal static class ShipUpgradeCatalog
    {
        private static readonly ShipUpgradeDefinition[] ShippedDefinitions =
        {
            new ShipUpgradeDefinition(
                ShipUpgradeId.WiderShip,
                "WIDER SHIP",
                "Widens the hull for more floor space.",
                "Hull extension plates.",
                "WS",
                configName: "Wider Ship",
                defaultPrice: 500,
                requiredModName: "Wider Ship Mod",
                requiredModGuid: ShipLayoutModIntegration.WiderShipModGuid),

            new ShipUpgradeDefinition(
                ShipUpgradeId.TwoStoryShip,
                "2-STORY SHIP",
                "Adds an upper deck above the crew quarters.",
                "Vertical expansion kit.",
                "2S",
                configName: "Two-Story Ship",
                defaultPrice: 600,
                requiredModName: "2 Story Ship",
                requiredModGuid: ShipLayoutModIntegration.TwoStoryShipModGuid),

            new ShipUpgradeDefinition(
                ShipUpgradeId.PaintJobs,
                "PAINT JOBS",
                "Repaints the exterior and interior. Once bought, you can switch colors for free.",
                "Eight schemes, from Company Standard to Safety Yellow. Same ship, fresh coat.",
                "PJ",
                configName: "Paint Jobs",
                defaultPrice: 250,
                // ShipPaintScheme.MaxLevel; #1760 W13-S5 added the last four.
                maxLevel: 8,
                selectableLevels: true,
                levelNames: new[]
                {
                    "Company Standard", "Hazard Orange", "Deep Navy", "Matte Black",
                    "Forest Green", "Arctic White", "Crimson Red", "Safety Yellow",
                }),

            new ShipUpgradeDefinition(
                ShipUpgradeId.BatteryShield,
                "BATTERY SHIELD",
                "A shield around the external battery that softens every hit.",
                "Monsters swing slower; gunfire, blasts and crew hits do less. The battery still breaks, it just takes longer.",
                "SH",
                configName: "Battery Shield",
                defaultPrice: 400),

            // #1760 S3: one battery-saving counterattack per landing.
            new ShipUpgradeDefinition(
                ShipUpgradeId.SurgeGuard,
                "SURGE GUARD",
                "Once per landing, kills the monster whose blow would break the battery.",
                "The battery holds on its last point instead of breaking, and the guard re-arms each landing. Creatures that cannot die survive the jolt, but the battery is still saved. Gunfire and blasts are not stopped.",
                "SG",
                configName: "Surge Guard",
                defaultPrice: 500,
                maxLevel: 1),

            // #1760 W13-S2: a third battery break per landing; it repairs like the second.
            new ShipUpgradeDefinition(
                ShipUpgradeId.ReserveCell,
                "RESERVE CELL",
                "Allows one extra battery break per landing.",
                "A backup cell lets the battery break a third time each landing; the third break still needs an apparatus, a spare battery or a Field Mechanic III.",
                "RC",
                configName: "Reserve Cell",
                defaultPrice: 600,
                maxLevel: 1),

            new ShipUpgradeDefinition(
                ShipUpgradeId.FuelEfficiency,
                "FUEL EFFICIENCY",
                "Cuts route fuel costs by 10%, 20% or 30% across three levels.",
                "Auxiliary recovery tank. Less fuel burned between constellation entry and moon approach.",
                "FE",
                configName: "Fuel Efficiency",
                defaultPrice: 400,
                maxLevel: 3,
                levelPriceMultipliers: new[] { 1f, 1.6f, 2.4f }),

            new ShipUpgradeDefinition(
                ShipUpgradeId.DoorCapacitor,
                "DOOR CAPACITOR",
                "Holds doors shut 1.5x, 2x or 2.5x as long across three levels.",
                "Auxiliary charge bank. The same charge lasts about 30, 40 or 50 seconds instead of 20.",
                "DC",
                configName: "Door Capacitor",
                defaultPrice: 300,
                maxLevel: 3,
                levelPriceMultipliers: new[] { 1f, 1.6f, 2.4f }),

            new ShipUpgradeDefinition(
                ShipUpgradeId.ShipCameras,
                "SHIP CAMERAS",
                "Four cameras mounted on the exterior of the ship.",
                "Sealed exterior cameras watch the door, the rear and both flanks.",
                "SC",
                configName: "Ship Cameras",
                defaultPrice: 300,
                requiredModName: "LethalCCTV",
                requiredModGuid: "com.y4ngz.company.lethalcctv"),

            new ShipUpgradeDefinition(
                ShipUpgradeId.FlashlightShelf,
                "FLASHLIGHT SHELF",
                "Stocks four basic flashlights on a wall shelf.",
                "Lost shelf flashlights come back when refill is on. Flashlights you carry are never replaced.",
                "FS",
                configName: "Flashlight Shelf",
                defaultPrice: 200),

            new ShipUpgradeDefinition(
                ShipUpgradeId.Beacon,
                "BRIGHTER FLOODLIGHTS",
                "Stronger, wider roof floodlights. Level 2 makes them sweep.",
                "So a crew lost in the dark can find the ship. Off with the ship lights or during an outage.",
                "FL",
                configName: "Beacon",
                defaultPrice: 250,
                maxLevel: 2,
                levelPriceMultipliers: new[] { 1f, 1.6f }),

            new ShipUpgradeDefinition(
                ShipUpgradeId.Turret,
                "TURRET",
                "Mounted heavy weaponry, fired from the wall console inside the ship.",
                "A salvaged deck gun. One round every few seconds but does nothing without ship power.",
                "TU",
                configName: "Turret",
                defaultPrice: 900,
                maxLevel: 1),
        };

        private static ShipUpgradeDefinition[] _definitions = ShippedDefinitions;
        private static Dictionary<ShipUpgradeId, ShipUpgradeDefinition> _byId = Index(ShippedDefinitions);

        internal static IReadOnlyList<ShipUpgradeDefinition> All => _definitions;

        internal static bool TryGet(ShipUpgradeId id, out ShipUpgradeDefinition definition)
        {
            return _byId.TryGetValue(id, out definition);
        }

        internal static bool IsActive(ShipUpgradeId id)
        {
            return _byId.ContainsKey(id);
        }

        /// <summary>The highest level of <paramref name="id"/>; 0 for an unknown or inactive id.</summary>
        internal static int MaxLevelOf(ShipUpgradeId id)
        {
            return _byId.TryGetValue(id, out ShipUpgradeDefinition definition) ? definition.MaxLevel : 0;
        }

        /// <summary>
        /// Test seam: the catalogue is exactly <paramref name="definitions"/> until the returned
        /// handle is disposed, which restores the previous table. Test IDs are casts such as
        /// <c>(ShipUpgradeId)90</c>, so no enum member exists only for tests.
        /// </summary>
        internal static IDisposable OverrideForTests(params ShipUpgradeDefinition[] definitions)
        {
            var restore = new CatalogRestore(_definitions, _byId);
            ShipUpgradeDefinition[] replacement = definitions == null
                ? Array.Empty<ShipUpgradeDefinition>()
                : (ShipUpgradeDefinition[])definitions.Clone();
            _definitions = replacement;
            _byId = Index(replacement);
            return restore;
        }

        private static Dictionary<ShipUpgradeId, ShipUpgradeDefinition> Index(ShipUpgradeDefinition[] definitions)
        {
            var byId = new Dictionary<ShipUpgradeId, ShipUpgradeDefinition>(definitions.Length);
            for (int i = 0; i < definitions.Length; i++)
                byId[definitions[i].Id] = definitions[i];
            return byId;
        }

        private sealed class CatalogRestore : IDisposable
        {
            private ShipUpgradeDefinition[] _definitions;
            private readonly Dictionary<ShipUpgradeId, ShipUpgradeDefinition> _byId;

            internal CatalogRestore(ShipUpgradeDefinition[] definitions, Dictionary<ShipUpgradeId, ShipUpgradeDefinition> byId)
            {
                _definitions = definitions;
                _byId = byId;
            }

            public void Dispose()
            {
                // A second Dispose must not undo an override taken after the first.
                if (_definitions == null)
                    return;

                ShipUpgradeCatalog._definitions = _definitions;
                ShipUpgradeCatalog._byId = _byId;
                _definitions = null;
            }
        }
    }
}
