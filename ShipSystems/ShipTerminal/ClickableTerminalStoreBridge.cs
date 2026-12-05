using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// #1904 S7: ShipSystems upgrades in Davesco's ClickableTerminal. Its store builds SHIP UPGRADES
    /// only from vanilla unlockables, so a postfix on its <c>StorePage.Sections</c> adds one row per
    /// upgrade (<see cref="ClickableTerminalUpgradeRows"/>), and a buyable row's facts name our
    /// direct purchase node as its confirm node. ClickableTerminal's own BUY then loads that node
    /// through vanilla <c>LoadNewNodeIfAffordable</c>, which a first prefix sends straight to
    /// <c>LoadNewNode</c>; our <c>LoadNewNode</c> prefix buys the level through the host seam. A
    /// typed CONFIRM or DENY of our request also closes the CONFIRM window ClickableTerminal opened
    /// for it, showing the result.
    ///
    /// <para>Applied only while ClickableTerminal is installed, by name and without an assembly
    /// reference. Every member is bound once; a missing or reshaped one is one warning and no patch
    /// at all, and the patches go on together or not at all: rows without the bypass would buy
    /// through vanilla's affordability check, the bypass without rows has nothing to load. No patch
    /// body throws into ClickableTerminal.</para>
    /// </summary>
    internal static class ClickableTerminalStoreBridge
    {
        private const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const string LogPrefix = "[ShipUpgrades.ClickableTerminal] ";
        private const string WindowTitle = "CONFIRM";

        private static bool _attempted;

        // ClickableTerminal 0.2.0's members, bound once by Apply.
        private static Type _sectionType, _menuEntryType, _factsType, _targetType, _windowType;
        private static FieldInfo _about;
        private static FieldInfo _sectionGroup, _sectionTitle, _sectionRows;
        private static FieldInfo _entryLabel, _entrySub, _entryCommand, _entryDim, _entryCells, _entryKeys;
        private static FieldInfo _factsName, _factsText, _factsKind, _factsPrice, _factsTarget;
        private static FieldInfo _targetCommand, _targetPrice, _targetConfirm;
        private static FieldInfo _windowTitle, _windowText;
        private static PropertyInfo _windowOpen;
        private static MethodInfo _windowShow, _windowTidy;

        private static readonly HashSet<string> Reported = new HashSet<string>(StringComparer.Ordinal);
        // Reused by every store build (a click, not a frame).
        private static readonly List<ShipUpgradeRow> Offered = new List<ShipUpgradeRow>();
        private static readonly List<ClickableTerminalUpgradeRows.Row> Rows = new List<ClickableTerminalUpgradeRows.Row>();
        private static readonly List<string> Titles = new List<string>();

        /// <summary>Binds ClickableTerminal's store and window and patches them; once per session.</summary>
        internal static void Apply(Harmony harmony)
        {
            if (_attempted || harmony == null)
                return;
            _attempted = true;

            MethodInfo sections, affordable, load;
            try
            {
                var missing = new List<string>();
                sections = Bind(missing);
                affordable = AccessTools.Method(typeof(Terminal), nameof(Terminal.LoadNewNodeIfAffordable), new[] { typeof(TerminalNode) });
                load = AccessTools.Method(typeof(Terminal), nameof(Terminal.LoadNewNode), new[] { typeof(TerminalNode) });
                if (affordable == null)
                    missing.Add("Terminal.LoadNewNodeIfAffordable(TerminalNode)");
                if (load == null)
                    missing.Add("Terminal.LoadNewNode(TerminalNode)");
                if (missing.Count > 0)
                {
                    Unsupported("its store has changed (missing " + string.Join(", ", missing) + ")");
                    return;
                }
            }
            catch (Exception e)
            {
                Unsupported("its store could not be read (" + e.Message + ")");
                return;
            }

            var applied = new List<KeyValuePair<MethodBase, MethodInfo>>();
            try
            {
                Patch(harmony, applied, sections, nameof(SectionsPostfix), prefix: false, Priority.Normal);
                Patch(harmony, applied, affordable, nameof(AffordablePrefix), prefix: true, Priority.First);
                // After ClickableTerminal's own LoadNewNode postfix, so the result window is the one left open.
                Patch(harmony, applied, load, nameof(LoadNewNodePostfix), prefix: false, Priority.Last);
            }
            catch (Exception e)
            {
                for (int i = applied.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        harmony.Unpatch(applied[i].Key, applied[i].Value);
                    }
                    catch (Exception undo)
                    {
                        TerminalBootstrap.Log?.LogWarning(LogPrefix + "Could not remove the patch on " + applied[i].Key.Name + ": " + undo.Message);
                    }
                }
                Unsupported("its store could not be patched (" + e.Message + ")");
            }
        }

        // Every ClickableTerminal member the patches touch, checked against the shape they expect;
        // a member that is missing or reshaped is named in `missing`. Returns StorePage.Sections.
        private static MethodInfo Bind(List<string> missing)
        {
            Assembly assembly = Chainloader.PluginInfos.TryGetValue(ClickableTerminalCompat.PluginGuid, out BepInEx.PluginInfo info)
                && info?.Instance != null ? info.Instance.GetType().Assembly : null;
            if (assembly == null)
            {
                missing.Add("plugin assembly");
                return null;
            }

            Type storePage = assembly.GetType("ClickableTerminal.StorePage");
            _menuEntryType = assembly.GetType("ClickableTerminal.MenuEntry");
            _targetType = assembly.GetType("ClickableTerminal.Target");
            _windowType = assembly.GetType("ClickableTerminal.Window");
            _sectionType = storePage?.GetNestedType("Section", BindingFlags.Public | BindingFlags.NonPublic);
            _factsType = storePage?.GetNestedType("Facts", BindingFlags.Public | BindingFlags.NonPublic);
            NeedType(storePage, "StorePage", missing);
            NeedType(_menuEntryType, "MenuEntry", missing);
            NeedType(_targetType, "Target", missing);
            NeedType(_windowType, "Window", missing);
            NeedType(_sectionType, "StorePage.Section", missing);
            NeedType(_factsType, "StorePage.Facts", missing);
            if (missing.Count > 0)
                return null;

            Type entries = typeof(List<>).MakeGenericType(_menuEntryType);
            MethodInfo sections = storePage.GetMethod("Sections", StaticMembers, null, new[] { typeof(Terminal) }, null);
            if (sections == null || sections.ReturnType != typeof(List<>).MakeGenericType(_sectionType))
                missing.Add("StorePage.Sections(Terminal)");
            _about = storePage.GetField("About", StaticMembers);
            if (_about == null || _about.FieldType != typeof(Dictionary<,>).MakeGenericType(_menuEntryType, _factsType))
                missing.Add("StorePage.About");

            _sectionGroup = Field(_sectionType, "Group", typeof(string), missing);
            _sectionTitle = Field(_sectionType, "Title", typeof(string), missing);
            _sectionRows = Field(_sectionType, "Rows", entries, missing);
            _entryLabel = Field(_menuEntryType, "Label", typeof(string), missing);
            _entrySub = Field(_menuEntryType, "Sub", typeof(string), missing);
            _entryCommand = Field(_menuEntryType, "Command", typeof(string), missing);
            _entryDim = Field(_menuEntryType, "Dim", typeof(bool), missing);
            _entryCells = Field(_menuEntryType, "Cells", typeof(string[]), missing);
            _entryKeys = Field(_menuEntryType, "Keys", typeof(IComparable[]), missing);
            _factsName = Field(_factsType, "Name", typeof(string), missing);
            _factsText = Field(_factsType, "Text", typeof(string), missing);
            _factsKind = Field(_factsType, "Kind", typeof(string), missing);
            _factsPrice = Field(_factsType, "Price", typeof(string), missing);
            _factsTarget = Field(_factsType, "Target", _targetType, missing);
            _targetCommand = Field(_targetType, "Command", typeof(string), missing);
            _targetPrice = Field(_targetType, "Price", typeof(int), missing);
            _targetConfirm = Field(_targetType, "Confirm", typeof(TerminalNode), missing);
            _windowTitle = Field(_windowType, "Title", typeof(string), missing);
            _windowText = Field(_windowType, "Text", typeof(string), missing);

            _windowOpen = _windowType.GetProperty("Open", StaticMembers);
            if (_windowOpen == null || _windowOpen.PropertyType != _windowType || _windowOpen.GetGetMethod(nonPublic: true) == null)
                missing.Add("Window.Open");
            _windowShow = _windowType.GetMethod("Show", StaticMembers, null, new[] { _windowType }, null);
            if (_windowShow == null)
                missing.Add("Window.Show(Window)");
            _windowTidy = _windowType.GetMethod("Tidy", StaticMembers, null, new[] { typeof(string), typeof(string) }, null);
            if (_windowTidy == null || _windowTidy.ReturnType != typeof(string))
                missing.Add("Window.Tidy(string, string)");

            foreach (Type made in new[] { _sectionType, _menuEntryType, _factsType, _targetType, _windowType })
            {
                if (made.GetConstructor(InstanceMembers, null, Type.EmptyTypes, null) == null)
                    missing.Add(made.Name + "()");
            }
            return sections;
        }

        private static void NeedType(Type type, string name, List<string> missing)
        {
            if (type == null)
                missing.Add(name);
        }

        private static FieldInfo Field(Type owner, string name, Type type, List<string> missing)
        {
            FieldInfo field = owner.GetField(name, InstanceMembers);
            if (field != null && field.FieldType == type)
                return field;
            missing.Add(owner.Name + "." + name);
            return null;
        }

        private static void Patch(Harmony harmony, List<KeyValuePair<MethodBase, MethodInfo>> applied, MethodBase original,
            string patchName, bool prefix, int priority)
        {
            MethodInfo patch = AccessTools.Method(typeof(ClickableTerminalStoreBridge), patchName);
            var method = new HarmonyMethod(patch) { priority = priority };
            if (prefix)
                harmony.Patch(original, prefix: method);
            else
                harmony.Patch(original, postfix: method);
            applied.Add(new KeyValuePair<MethodBase, MethodInfo>(original, patch));
        }

        // ---- ClickableTerminal StorePage.Sections ----

        // The rows the upgrades page lists join SHIP UPGRADES (made before DECORATIONS and SUITS
        // when ClickableTerminal has none). Only a buyable row gets facts, so only it has a BUY.
        private static void SectionsPostfix(Terminal __0, object __result)
        {
            try
            {
                if (__0 == null || !(__result is IList sections))
                    return;

                IVanillaUpgradesHost host = VanillaUpgradesGameHost.Instance;
                if (!host.HasHostState)
                    return;
                VanillaUpgradesCommand.ReadOfferedRows(host, Offered);
                ClickableTerminalUpgradeRows.Build(Offered, host.TryGetLevelPrice, __0.groupCredits, Rows);
                if (Rows.Count == 0)
                    return;

                var entries = new List<object>(Rows.Count);
                var facts = new List<KeyValuePair<object, object>>();
                for (int i = 0; i < Rows.Count; i++)
                {
                    ClickableTerminalUpgradeRows.Row row = Rows[i];
                    object entry = Activator.CreateInstance(_menuEntryType, nonPublic: true);
                    _entryLabel.SetValue(entry, row.Label);
                    _entrySub.SetValue(entry, row.Sub);
                    _entryCommand.SetValue(entry, row.Command);
                    _entryDim.SetValue(entry, row.Dim);
                    _entryCells.SetValue(entry, new[] { row.OwnedCell, row.PriceCell });
                    _entryKeys.SetValue(entry, new IComparable[] { row.Label, row.OwnedLevel, row.Price });
                    entries.Add(entry);

                    if (!row.Buyable)
                        continue;
                    TerminalNode confirm = VanillaUpgradesCommand.DirectPurchaseNode(__0, row.Id, row.Level);
                    if (confirm == null)
                        continue;
                    object target = Activator.CreateInstance(_targetType, nonPublic: true);
                    _targetCommand.SetValue(target, row.Command);
                    _targetPrice.SetValue(target, row.Price);
                    _targetConfirm.SetValue(target, confirm);
                    object about = Activator.CreateInstance(_factsType, nonPublic: true);
                    _factsName.SetValue(about, row.Label);
                    _factsText.SetValue(about, row.Text);
                    _factsKind.SetValue(about, ClickableTerminalUpgradeRows.Kind);
                    _factsPrice.SetValue(about, row.PriceCell);
                    _factsTarget.SetValue(about, target);
                    facts.Add(new KeyValuePair<object, object>(entry, about));
                }

                IList list = ShipUpgradesRows(sections);
                for (int i = 0; i < entries.Count; i++)
                    list.Add(entries[i]);
                var aboutTable = (IDictionary)_about.GetValue(null);
                for (int i = 0; i < facts.Count; i++)
                    aboutTable[facts[i].Key] = facts[i].Value;
            }
            catch (Exception e)
            {
                ReportOnce("rows", "Listing ShipSystems upgrades in ClickableTerminal's store failed; type UPGRADES and BUY <upgrade> instead: " + e.Message);
            }
        }

        // SHIP UPGRADES' row list, the section made when ClickableTerminal has none.
        private static IList ShipUpgradesRows(IList sections)
        {
            Titles.Clear();
            for (int i = 0; i < sections.Count; i++)
                Titles.Add(sections[i] != null ? _sectionTitle.GetValue(sections[i]) as string : null);

            object section;
            int at = ClickableTerminalRules.FindShipUpgradesSection(Titles, out int insertAt);
            if (at >= 0)
            {
                section = sections[at];
            }
            else
            {
                section = Activator.CreateInstance(_sectionType, nonPublic: true);
                _sectionGroup.SetValue(section, ClickableTerminalRules.ShipUpgradesSection);
                _sectionTitle.SetValue(section, ClickableTerminalRules.ShipUpgradesSection);
                sections.Insert(insertAt, section);
            }

            if (!(_sectionRows.GetValue(section) is IList rows))
            {
                rows = (IList)Activator.CreateInstance(_sectionRows.FieldType);
                _sectionRows.SetValue(section, rows);
            }
            return rows;
        }

        // ---- vanilla Terminal.LoadNewNodeIfAffordable ----

        // First, and only for our direct nodes: ClickableTerminal's BUY loads the node straight away.
        // Vanilla's check would refuse it on a credits cooldown, price it from the last purchase's
        // stale total and debit that total from local credits; every other node runs vanilla's.
        private static bool AffordablePrefix(Terminal __instance, TerminalNode node)
        {
            if (!VanillaUpgradesCommand.IsDirectPurchaseNode(node))
                return true;

            try
            {
                __instance.LoadNewNode(node);
            }
            catch (Exception e)
            {
                ReportOnce("buy", "Buying a ShipSystems upgrade from ClickableTerminal's store failed: " + e.Message);
            }
            return false;
        }

        // ---- vanilla Terminal.LoadNewNode ----

        // A typed CONFIRM or DENY of our request leaves ClickableTerminal's CONFIRM window open (only
        // its own buttons close it); the window is replaced by one showing what was answered.
        private static void LoadNewNodePostfix(Terminal __instance, TerminalNode node)
        {
            try
            {
                string text = VanillaUpgradesCommand.TypedAnswerText(__instance, node);
                if (text == null || _windowOpen.GetValue(null) == null)
                    return;

                object window = Activator.CreateInstance(_windowType, nonPublic: true);
                _windowTitle.SetValue(window, WindowTitle);
                _windowText.SetValue(window, _windowTidy.Invoke(null, new object[] { text, WindowTitle }));
                _windowShow.Invoke(null, new[] { window });
            }
            catch (Exception e)
            {
                ReportOnce("window", "Closing ClickableTerminal's CONFIRM window after a typed answer failed: " + e.Message);
            }
        }

        // ---- logging ----

        private static void Unsupported(string reason)
        {
            ReportOnce("bind", "ClickableTerminal " + ClickableTerminalCompat.Version + ": " + reason
                + "; ShipSystems upgrades are not listed in its store. Type UPGRADES and BUY <upgrade> instead.");
        }

        private static void ReportOnce(string key, string message)
        {
            if (Reported.Add(key))
                TerminalBootstrap.Log?.LogWarning(LogPrefix + message);
        }
    }
}
