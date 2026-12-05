using System.Collections.Generic;
using BepInEx.Configuration;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCompany.ShipSystems.Upgrades.BatteryShield;
namespace Y4NGZCompany.Bootstrap
{
    internal static partial class ShipSystemsBootstrap
    {
        internal static ConfigEntry<float> LightFuelUnits, DenseFuelUnits, NaturalFuelUnits;
        internal static ConfigEntry<int> LightFuelSale, DenseFuelSale, NaturalFuelSale;
        internal static ConfigEntry<int> LightFuelWeight, DenseFuelWeight, NaturalFuelWeight;
        internal static ConfigEntry<string> AdditionalBatteryAttackers;
        internal static ConfigEntry<float> FuelMonitorSoundVolume;
        internal static ConfigEntry<int> VanillaFuelMonitorSlot;
        internal static ConfigEntry<bool> EnableCustomTerminal;
        internal static ConfigEntry<string> TerminalMenuTitle;
        internal static ConfigEntry<int> TerminalVisibleRows;
        internal static ConfigEntry<string> TerminalSpecialMoons;
        internal static ConfigEntry<string> UpgradeClassificationOverrides;
        // The Ship Upgrades keys by upgrade ID, rebuilt by every BindConfig.
        private static readonly Dictionary<ShipUpgradeId, ConfigEntry<bool>> RefitEnabledEntries = new Dictionary<ShipUpgradeId, ConfigEntry<bool>>();
        private static readonly Dictionary<ShipUpgradeId, ConfigEntry<int>> RefitPriceEntries = new Dictionary<ShipUpgradeId, ConfigEntry<int>>();

        /// <summary>The <c>Ship Upgrades/&lt;ConfigName&gt; Enabled</c> key of <paramref name="id"/>; null when not bound.</summary>
        internal static ConfigEntry<bool> GetRefitEnabledEntry(ShipUpgradeId id) =>
            RefitEnabledEntries.TryGetValue(id, out ConfigEntry<bool> entry) ? entry : null;

        /// <summary>The <c>Ship Upgrades/&lt;ConfigName&gt; Price</c> key (level-one price) of <paramref name="id"/>; null when not bound.</summary>
        internal static ConfigEntry<int> GetRefitPriceEntry(ShipUpgradeId id) =>
            RefitPriceEntries.TryGetValue(id, out ConfigEntry<int> entry) ? entry : null;

        private static void BindConfig(ConfigFile config)
        {
            ConfigFile = config;
            Enabled = config.Bind("General", "Enabled", true, "Host master switch for fuel and breakable-battery gameplay; clients wait for the host's fuel-state snapshot rather than using their own toggle. Terminal, layout registration and ship upgrades still initialize when off.");
            VerboseLogging = config.Bind("General", "Verbose Logging", false, "Log extra fuel, battery and ship-system diagnostics on this machine; leave off unless troubleshooting.");

            // General/Enabled controls host fuel and battery gameplay, not registration:
            // ShipLayoutBootstrap and TerminalBootstrap initialize either way.
            EnableCustomTerminal = config.Bind("Terminal", "Enable Custom Terminal", true, "Locally replace the vanilla terminal screen with the arrow-key ship terminal (moons, store, ship upgrades). When false, use the vanilla terminal or another terminal mod: type upgrades to list the ship upgrades and buy <upgrade> to buy one. Does not change host gameplay. Turns itself off while ClickableTerminal is installed; the saved value is kept.");
            TerminalMenuTitle = config.Bind("Terminal", "Menu Title", "FORTUNE-93 // MAIN TERMINAL", "Title on this machine's custom terminal home menu; only visible when Enable Custom Terminal is on.");
            TerminalVisibleRows = Int(config, "Terminal", "Visible Rows", 14, 8, 24, "Maximum selectable rows on this machine's custom terminal menu before scrolling (8-24).");
            TerminalSpecialMoons = config.Bind("Terminal", "Special Moons", "Gordion, Galetry, Oxyde", "Local special-moon group in MOONS. A routable moon is included automatically when it spawns no enemies or scrap (spawnEnemiesAndScrap=false), has no interior that can generate (it lists dungeon flows and every rarity is 0; an empty list is not special), or has a scrap drop-off desk (seen while the ship is landed there, remembered for the session); comma-separated moon names add others in listed order. A leading planet number followed by whitespace is ignored (71 Gordion matches Gordion); planet names, display names and route noun aliases then match case-insensitively, keeping only letters, digits and '/'. Prefix a name with '-' to exclude it; exclusions override automatic and named inclusion. Does not change routes; with Contracted installed, the host's list also decides which moons never get a contract.");
            // Core's SpecialMoonRule, shared with Contracted's assignment gate, reads this list.
            TerminalSpecialMoons.SettingChanged -= OnTerminalSpecialMoonsChanged;
            TerminalSpecialMoons.SettingChanged += OnTerminalSpecialMoonsChanged;
            Y4NGZCompany.Core.SpecialMoonRule.Configure(TerminalSpecialMoons.Value);
            ShowFuelInMoonCatalogue = config.Bind("Terminal", "Show Fuel Costs", true, "Locally show the fuel icon and quoted route cost in terminal moon lists and planet information when fuel is enabled; the host still decides actual charges.");
            UpgradeClassificationOverrides = config.Bind("Terminal", "Upgrade Classification Overrides", "", "Local to this machine: comma-separated Name=Upgrade|Furniture|Hide entries override how the custom terminal sorts store entries. Without an override every buy entry is sorted into one of four kinds: Upgrade (SHIP UPGRADES; the game's own under SYSTEMS, other mods' under SHIP), Furniture (SHIP UPGRADES / FURNITURE), Item (STORE / ITEMS) or Vehicle (STORE / VEHICLES). Upgrade lists an entry under SHIP UPGRADES / SYSTEMS and Furniture under SHIP UPGRADES / FURNITURE; Hide removes it from the custom terminal's lists. Names match the store name or buy word, case-insensitive; does not change what the host sells.");

            BindShipUpgradeKeys(config);
            StartingUpgrades = config.Bind("Ship Upgrades", "Starting Upgrades", "", "Host setting. Ship upgrades every save starts with, for free. Comma-separated upgrade names as shown in the terminal or in this section's Enabled keys, for example: Wider Ship, Fuel Efficiency:2. Case, spaces and punctuation do not matter. A name alone gives the highest level; Name:N gives level N, capped at the highest. Paint Jobs alone gives the first color scheme (Company Standard) and Paint Jobs:N gives scheme N, but only while the ship has no paint job; a scheme the crew already owns is never changed. Applied each time the host loads a save, new or existing; when the crew is fired, the ship starts over with just this list. It only adds: an upgrade the save already has at the same or a higher level is left as it is, and nothing is lowered, refunded or charged. Upgrades turned off with their Enabled setting, and upgrades whose required mod is not installed, are skipped. Quota locks do not apply. Unknown names, and levels that are not a whole number of 1 or more, are logged and skipped. Clients follow the host's list; their own value has no effect.");

            FuelSystemEnabled = config.Bind("Fuel", "Enabled", true, "Host fuel-only sub-switch for charges, pickups and chute; battery remains active if General Enabled is on. Clients wait for the host's fuel-state snapshot, never using this local value.");
            FuelTankSize = Float(config, "Fuel", "Tank Capacity", 100, 25, 300, "Host maximum tank capacity in fuel units (25-300); landing deducts the quoted route cost once.");

            DefaultConstellationEntryFuelCost = Float(config, "Fuel Pricing", "Default Constellation Entry Fee", 14, 0, 100, "Host fallback fuel units spent crossing into a real constellation (0-100). Ungrouped moons have no entry fee; detected groups get their own Fuel Constellations entries.");
            EmergencyMoonNameContains = config.Bind("Fuel Pricing", "Emergency Moons", "Experimentation,Assurance,Vow", "Host comma-separated partial moon names eligible for the emergency landing price; these defaults provide free escape routes unless a moon has an explicit override.");
            EmergencyMoonFuelCost = Float(config, "Fuel Pricing", "Emergency Moon Price", 0, 0, 20, "Host landing price in fuel units for Emergency Moons on every visit (0-20), not only when the tank is empty; explicit moon overrides take priority.");
            FuelBlacklistedMoons = config.Bind("Fuel Pricing", "Free Travel Moons", "", "Host comma-separated partial moon names whose routes cost no fuel, including constellation entry; explicitly edited moon prices take priority.");
            FuelOnlyTravel = config.Bind("Fuel Pricing", "Fuel Only Travel", false, "Host setting. When true, routing the ship to any moon costs no credits but still costs fuel. Covers every moon, modded moons included, in both the custom terminal and the vanilla terminal. Needs the fuel system: while General Enabled or Fuel Enabled is off this setting does nothing. Clients use the host's value; their own value has no effect. Set it back to false to restore the normal route prices.");
            MoonFuelCostByTier = config.Bind("Fuel Pricing", "Moon Prices by Risk", "Company=0,D=6,C=10,B=18,A=26,S=34,Unknown=12", "Host default moon landing prices in fuel units by risk tier for newly detected moons. Edit Fuel Moon Prices for a particular moon; persisted overrides are kept.");

            EnableFuelLootSpawnInjection = config.Bind("Fuel Items", "Spawn Fuel Items", true, "Host: add fuel items to each moon's scrap pool. Spawn weights below are relative to all scrap, not percentages or guaranteed counts. Restart after changing item settings.");
            LightFuelUnits = Float(config, "Fuel Items", "Light Fuel - Fuel Units", 4, 0, 300, "Host fuel units added by one Fuel Can (5 L) (0-300); its label does not change with the configured yield.");
            DenseFuelUnits = Float(config, "Fuel Items", "Dense Fuel - Fuel Units", 7, 0, 300, "Host fuel units added by one Fuel Can (10 L) (0-300); its label does not change with the configured yield.");
            NaturalFuelUnits = Float(config, "Fuel Items", "Natural Fuel - Fuel Units", 12, 0, 300, "Host fuel units added by one Fuel Drum (20 L) (0-300); its label does not change with the configured yield.");
            LightFuelSale = Int(config, "Fuel Items", "Light Fuel - Sell Value", 18, 0, 1000, "Host base scrap sale value in credits of Fuel Can (5 L), before the Company's buying rate (0-1000).");
            DenseFuelSale = Int(config, "Fuel Items", "Dense Fuel - Sell Value", 32, 0, 1000, "Host base scrap sale value in credits of Fuel Can (10 L), before the Company's buying rate (0-1000).");
            NaturalFuelSale = Int(config, "Fuel Items", "Natural Fuel - Sell Value", 55, 0, 1000, "Host base scrap sale value in credits of Fuel Drum (20 L), before the Company's buying rate (0-1000).");
            LightFuelWeight = Int(config, "Fuel Items", "Light Fuel - Spawn Weight", 12, 0, 1000, "Host relative scrap spawn weight of Fuel Can (5 L) (0-1000); zero prevents natural spawning.");
            DenseFuelWeight = Int(config, "Fuel Items", "Dense Fuel - Spawn Weight", 7, 0, 1000, "Host relative scrap spawn weight of Fuel Can (10 L) (0-1000); zero prevents natural spawning.");
            NaturalFuelWeight = Int(config, "Fuel Items", "Natural Fuel - Spawn Weight", 3, 0, 1000, "Host relative scrap spawn weight of Fuel Drum (20 L) (0-1000); zero prevents natural spawning.");

            FuelMonitorEnabled = config.Bind("Fuel Display", "Monitor Enabled", true, "Locally show a live ship fuel monitor. Uses GeneralImprovements with Better Monitors enabled or a spare stock screen; does not overwrite GI with Better Monitors off or unknown replacement walls.");
            FuelMonitorGeneralImprovementsSlot = config.Bind("Fuel Display", "Better Monitors Screen", "Screen9", "Local GeneralImprovements Better Monitors screen name, Screen1-Screen12 (or number), dedicated to fuel; default Screen9. Set that GI screen to None; stock walls use Vanilla Screen instead.");
            VanillaFuelMonitorSlot = Int(config, "Fuel Display", "Vanilla Screen", 1, 1, 2, "Local stock wall monitor: 1 is upper-left small screen, 2 the next small screen right. Quota, deadline and camera screens stay untouched. Restart after changing this setting.");
            FuelMonitorSoundVolume = Float(config, "Fuel Display", "Countdown Sound Volume", .35f, 0, 1, "Local fuel-countdown bleep volume at the monitor when landing doors open (0-1); zero mutes it.");

            BatteryHitsToBreak = Int(config, "Battery", "Hits to Break", 6, 1, 30, "Host battery durability in damage units (1-30); player hits and supported monster attacks share it.");
            BatteryHitIntervalSeconds = Float(config, "Battery", "Monster Hit Interval", 1.6f, .8f, 6, "Host seconds between monster damage pulses while in contact (0.8-6); multiple monsters do not multiply this rate.");
            BatteryRestoreHoldSeconds = Float(config, "Battery", "Apparatus Dock Time", 2, .5f, 12, "Local seconds to hold interact to request a host-controlled power restore with an apparatus or spare battery (0.5-12).");
            TechnicianRepairHoldSeconds = Float(config, "Battery", "Technician Repair Time", 6, 1, 30, "Local seconds a player holds interact to repair the battery without an item: anyone on the first break each landing, a Field Mechanic III on later breaks (1-30).");
            BatteryMaxPlacementDistance = Float(config, "Battery", "Max Placement Distance", BatteryFurniturePose.DefaultMaxPlacementDistance, BatteryFurniturePose.MinPlacementDistance, BatteryFurniturePose.MaxPlacementDistanceLimit, "Host maximum distance in metres a moved exterior battery may sit from its default hull mount (2-60). The battery must also stay on the hull and face outside the ship room. This machine's value also colours its own build-mode ghost.");

            BatterySabotageTargetChancePercent = Float(config, "Battery Sabotage", "Sabotage Chance Percent", 25, 0, 100, "Host initial percent chance Masked, Bundy, Eyeless Dog or Baboon Hawk targets the battery (0-100). Zero prevents random selection; noise and Bundy's scripted closed-ship siege can still apply.");
            AdditionalBatteryAttackers = config.Bind("Battery Sabotage", "Additional Nearby Attackers", "", "Host comma-separated exact enemy or AI class names that may damage the battery within reach (e.g. Nutcracker). Built-in attackers are Masked, Bundy, Eyeless Dog and Baboon Hawk; this list only adds contact damage. Does not add navigation or animations.");
            BatteryDoorClosedTargetChanceMultiplier = Float(config, "Battery Sabotage", "Closed Door Chance Multiplier", 2, 1, 6, "Host multiplier on initial sabotage chance when a living player shelters behind the closed ship door (1-6).");
            BatteryDoorClosedRetargetChancePercent = Float(config, "Battery Sabotage", "Closed Door Retry Chance Percent", .35f, 0, 10, "Host percent chance every 1.5 seconds to retry a failed sabotage roll while a player shelters behind the closed door (0-10); 0.35 means 0.35 percent.");
            BatterySabotageRadius = Float(config, "Battery Sabotage", "Approach Radius", 4.2f, 1, 12, "Host radius in metres used to identify a nearby saboteur (1-12); contact and obstruction checks still gate damage.");
            BatterySabotageInterruptRange = Float(config, "Battery Sabotage", "Player Distraction Range", 5, 1, 30, "Host distance in metres within which a visible player distracts an approaching saboteur, including one inside the ship while the hangar doors are open (1-30); Bundy is capped at 5 metres.");
            BatterySabotageReleaseDistance = Float(config, "Battery Sabotage", "Resume Sabotage Distance", 15, 2, 60, "Host distance in metres at which a distracted saboteur resumes approaching the battery, or sooner when the player becomes untargetable or the hangar doors close between them (2-60).");
            BatteryNoiseHearingRange = Float(config, "Battery Sabotage", "Noise Hearing Range", 30, 5, 80, "Host range in metres for ship voice/door noise to draw one Masked, Bundy or Baboon Hawk (5-80); Eyeless Dogs use vanilla hearing.");
            BatteryNoiseTriggerCooldown = Float(config, "Battery Sabotage", "Noise Trigger Cooldown", 20, 5, 120, "Host seconds between successful ship-noise battery targets, also the per-player voice-message throttle (5-120).");
        }
        private static void OnTerminalSpecialMoonsChanged(object sender, System.EventArgs e) =>
            Y4NGZCompany.Core.SpecialMoonRule.Configure(TerminalSpecialMoons?.Value);
        // One Enabled/Price pair per catalogue entry, in catalogue order: a new upgrade gets its
        // keys from its ShipUpgradeDefinition, not from a line here.
        private static void BindShipUpgradeKeys(ConfigFile config)
        {
            RefitEnabledEntries.Clear();
            RefitPriceEntries.Clear();
            IReadOnlyList<ShipUpgradeDefinition> upgrades = ShipUpgradeCatalog.All;
            for (int i = 0; i < upgrades.Count; i++)
            {
                ShipUpgradeDefinition upgrade = upgrades[i];
                string requirement = string.IsNullOrEmpty(upgrade.RequiredModName) ? string.Empty : "; requires " + upgrade.RequiredModName;
                RefitEnabledEntries[upgrade.Id] = config.Bind("Ship Upgrades", upgrade.ConfigName + " Enabled", upgrade.DefaultEnabled, "Host setting for whether the " + upgrade.ConfigName + " upgrade is offered for purchase" + requirement + ". The host controls upgrade ownership.");
                RefitPriceEntries[upgrade.Id] = Int(config, "Ship Upgrades", upgrade.ConfigName + " Price", upgrade.DefaultPrice, 0, 5000, "Host credit price of the " + upgrade.ConfigName + " upgrade when offered in the ship-upgrade catalogue (0-5000)" + requirement + ".");
            }
            // Per-upgrade config sections (one line per upgrade)
            BatteryShieldConfig.Bind(config);
            Y4NGZCompany.ShipSystems.Upgrades.FlashlightShelf.FlashlightShelfConfig.Bind(config);
            Y4NGZCompany.ShipSystems.Upgrades.Beacon.BeaconConfig.Bind(config);
            Y4NGZCompany.ShipSystems.Turret.ShipTurretConfig.Bind(config);
        }
        private static ConfigEntry<float> Float(ConfigFile c,string section,string key,float value,float min,float max,string help) => c.Bind(section,key,value,new ConfigDescription(help,new AcceptableValueRange<float>(min,max)));
        private static ConfigEntry<int> Int(ConfigFile c,string section,string key,int value,int min,int max,string help) => c.Bind(section,key,value,new ConfigDescription(help,new AcceptableValueRange<int>(min,max)));
    }
}
