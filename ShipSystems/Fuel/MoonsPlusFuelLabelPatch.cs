using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Fuel.Economy;
using Y4NGZCore.Moons;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    /// <summary>
    /// Optional TerminalStuff 3.10.x Moons Plus adapter for the per-moon fuel cost.
    /// Moons Plus rebuilds every row in <c>MoonInfo.AddToMenuName</c> without vanilla's
    /// <c>*</c> row marker, so the <c>TextPostProcess</c> catalogue tags never match it; this
    /// appends the same catalogue cost to the row's suffix instead, right-anchored at the pane's
    /// edge as the vanilla catalogue draws it. Reflection and Harmony only: moon identity, price,
    /// weather and routing stay owned by Moons Plus, and a missing or disabled TerminalStuff is a
    /// quiet no-op.
    /// </summary>
    internal static class MoonsPlusFuelLabelPatch
    {
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic;
        private static Harmony _harmony;
        private static Assembly _attemptedAssembly;
        private static FieldInfo _level, _menuItem, _menu, _menuNode;
        private static PropertyInfo _name, _prefix, _suffix, _enabled, _reels, _showingReel;
        private static Terminal _terminal;
        private static bool _reportedFailure, _reportedRenderFailure, _reportedFit;
        private static readonly Vector3[] ReelCorners = new Vector3[4];

        // Exact LookupKey index over MoonFuelCatalogue.DetectedMoons (append-only), rebuilt when
        // the list grows, and the keys a rescan already failed to find since that rebuild.
        private static readonly Dictionary<string, MoonFuelCatalogueEntry> EntriesByKey =
            new Dictionary<string, MoonFuelCatalogueEntry>(StringComparer.Ordinal);
        private static readonly HashSet<string> MissedKeys = new HashSet<string>(StringComparer.Ordinal);
        private static IReadOnlyList<MoonFuelCatalogueEntry> _indexedMoons;
        private static int _indexedCount = -1;

        // The two-space slack the budget keeps, measured once per text component and font size.
        private static object _slackScreen;
        private static float _slackFontSize = float.NaN, _slack;

        // A missing optional mod must not become a zero-target PatchAll error.
        internal static void Apply(Harmony harmony)
        {
            _harmony = harmony;
            EnsurePatched();
        }

        /// <summary>Binds once per loaded TerminalStuff assembly; later calls only refresh the terminal.</summary>
        internal static void EnsurePatched(Terminal terminal = null)
        {
            if (terminal != null) _terminal = terminal;
            if (_harmony == null) return;
            Assembly assembly = MoonRowText.FindTerminalStuffAssembly();
            if (assembly == null || assembly == _attemptedAssembly) return;
            _attemptedAssembly = assembly;

            try
            {
                Type moon = assembly.GetType("TerminalStuff.MoonsTweaks.MoonInfo");
                Type moonsPlus = assembly.GetType("TerminalStuff.MoonsTweaks.MoonsPlus");
                MethodInfo refresh = moon?.GetMethod("AddToMenuName", Members | BindingFlags.Instance,
                    null, Type.EmptyTypes, null);
                _level = moon?.GetField("Level", Members | BindingFlags.Instance);
                _menuItem = moon?.GetField("MenuItem", Members | BindingFlags.Instance);
                Type item = _menuItem?.FieldType;
                _name = item?.GetProperty("Name", Members | BindingFlags.Instance);
                _prefix = item?.GetProperty("Prefix", Members | BindingFlags.Instance);
                _suffix = item?.GetProperty("Suffix", Members | BindingFlags.Instance);
                _enabled = assembly.GetType("TerminalStuff.Configs.Commands")?
                    .GetProperty("TerminalMoonsPlus", Members | BindingFlags.Static);
                _reels = assembly.GetType("TerminalStuff.Configs.MoonsPlusConfig")?
                    .GetProperty("ShowVideoReels", Members | BindingFlags.Static);
                _showingReel = moonsPlus?.GetProperty("ShowingReel", Members | BindingFlags.Static);
                // OpenLib BetterMenu<MoonMenuItem>: its node carries the clip this page will show.
                _menu = moonsPlus?.GetField("MoonsPlusMenu", Members | BindingFlags.Static);
                _menuNode = _menu?.FieldType.GetField("MenuNode", Members | BindingFlags.Instance);

                var missing = new List<string>();
                void Need(bool present, string member)
                {
                    if (!present) missing.Add(member);
                }
                Need(refresh != null && refresh.ReturnType == typeof(void), "MoonInfo.AddToMenuName()");
                Need(_level?.FieldType == typeof(SelectableLevel), "MoonInfo.Level");
                Need(_menuItem != null, "MoonInfo.MenuItem");
                Need(MoonRowText.IsStringProperty(_name), "MoonMenuItem.Name");
                Need(MoonRowText.IsStringProperty(_prefix), "MoonMenuItem.Prefix");
                Need(MoonRowText.IsStringProperty(_suffix) && _suffix.CanWrite, "MoonMenuItem.Suffix");
                Need(_enabled?.PropertyType == typeof(ConfigEntry<bool>), "Commands.TerminalMoonsPlus");
                Need(_reels?.PropertyType == typeof(ConfigEntry<bool>), "MoonsPlusConfig.ShowVideoReels");
                Need(_showingReel?.PropertyType == typeof(bool), "MoonsPlus.ShowingReel");
                Need(_menu != null, "MoonsPlus.MoonsPlusMenu");
                Need(_menuNode?.FieldType == typeof(TerminalNode), "BetterMenu.MenuNode");
                if (missing.Count > 0)
                {
                    ReportFailure(ref _reportedFailure, "Unsupported TerminalStuff Moons Plus API (missing "
                        + string.Join(", ", missing) + "); Moons Plus rows show no fuel cost.");
                    return;
                }

                // Harmony runs lower priorities later. The anchored cost's <pos> must be the last
                // span on the line, so this runs after Contracted's Priority.Last row postfix
                // (MoonsPlusContractLabelPatch): the contract tag stays inline after the name, and
                // the fuel cost is measured against a row that already carries it.
                _harmony.Patch(refresh, postfix: new HarmonyMethod(
                    AccessTools.Method(typeof(MoonsPlusFuelLabelPatch), nameof(Postfix))) { priority = Priority.Last - 100 });
                ShipSystemsBootstrap.Log?.LogInfo(
                    "[ShipSystems.MoonsPlus] Patched MoonInfo.AddToMenuName (fuel cost per moon row, reel-aware budget).");
            }
            catch (Exception e)
            {
                ReportFailure(ref _reportedFailure, "Could not install the moon-row fuel adapter: " + e.Message);
            }
        }

        private static void Postfix(object __instance)
        {
            try
            {
                if ((_enabled.GetValue(null) as ConfigEntry<bool>)?.Value != true) return;
                var level = _level.GetValue(__instance) as SelectableLevel;
                object item = _menuItem.GetValue(__instance);
                if (level == null || item == null) return;
                string native = _suffix.GetValue(item) as string;
                string suffix = MoonsPlusFuelLabelFormatter.RemoveLabel(native);
                string name = _name.GetValue(item) as string;
                string cost = MoonRowText.IsConcealed(name) ? null : ResolveCost(level);
                if (cost != null && _terminal == null) _terminal = UnityEngine.Object.FindObjectOfType<Terminal>();
                var screen = _terminal?.screenText?.textComponent;
                if (cost == null || screen == null)
                {
                    if (native != null && suffix.Length != native.Length) _suffix.SetValue(item, suffix);
                    return;
                }

                // Moons Plus can build its first page before any TextPostProcess installed the icon.
                FuelTerminalSprite.Install(screen);
                float margins = Mathf.Max(0f, screen.margin.x) + Mathf.Max(0f, screen.margin.z);
                float area = screen.rectTransform.rect.width - margins;
                float width = area;
                if ((_reels.GetValue(null) as ConfigEntry<bool>)?.Value == true && PageShowsReel())
                {
                    // Same reservation as Contracted's row tag: rows are rebuilt after FilterView
                    // chose this page's reel but before the node shows, so keep the left pane
                    // from that choice, narrowed by a reel that is already up.
                    width *= 0.45f;
                    var reel = _terminal.terminalImage?.rectTransform;
                    if (reel != null && (bool)_showingReel.GetValue(null))
                    {
                        reel.GetWorldCorners(ReelCorners);
                        float left = float.PositiveInfinity;
                        for (int i = 0; i < ReelCorners.Length; i++)
                            left = Mathf.Min(left, screen.rectTransform.InverseTransformPoint(ReelCorners[i]).x);
                        width = Mathf.Min(width, left - screen.rectTransform.rect.xMin - Mathf.Max(0f, screen.margin.x));
                    }
                }

                float Measure(string text) => Mathf.Max(0f,
                    screen.GetPreferredValues(text, float.PositiveInfinity, float.PositiveInfinity).x - margins);
                if (!ReferenceEquals(_slackScreen, screen) || !(screen.fontSize == _slackFontSize))
                {
                    _slackScreen = screen;
                    _slackFontSize = screen.fontSize;
                    _slack = Measure("  ");
                }
                _suffix.SetValue(item, MoonsPlusFuelLabelFormatter.AddLabel(_prefix.GetValue(item) as string, name,
                    suffix, FuelTerminalSprite.Icon, cost, width, area, _slack, Measure,
                    out MoonsPlusFuelLabelFit fit, out float rowWidth, out float budget));
                if (fit != MoonsPlusFuelLabelFit.Full && !_reportedFit)
                {
                    _reportedFit = true;
                    ShipSystemsBootstrap.Log?.LogInfo(string.Format(CultureInfo.InvariantCulture,
                        "[ShipSystems.MoonsPlus] A moon row's fuel cost was {0} to fit (row {1:0.#}, budget {2:0.#}).",
                        fit == MoonsPlusFuelLabelFit.Compact ? "compacted" : "omitted", rowWidth, budget));
                }
            }
            catch (Exception e)
            {
                ReportFailure(ref _reportedRenderFailure, "Could not add the fuel cost to a moon row: "
                    + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// The vanilla catalogue's price (<see cref="MoonFuelCatalogue.ResolveCatalogueCost"/>),
        /// found by the row's own level rather than by the text Moons Plus printed: the catalogue
        /// keys each moon by its level's planet name, which also separates packs that share a
        /// display name.
        /// </summary>
        private static string ResolveCost(SelectableLevel level)
        {
            // Re-read every render, as the vanilla path's GetController() does.
            if (!Layout.Patches.ShowFuelOnMoonScreens
                || !Layout.ShipSystemsController.IsFuelSystemEnabled())
                return null;
            string key = MoonFuelConfigKeys.NormalizeLookup(level.PlanetName);
            if (key.Length == 0) return null;
            MoonFuelCatalogueEntry entry = FindEntry(key);
            if (entry == null && !MissedKeys.Contains(key))
            {
                // A moon registered after Terminal.Start: one additive pass per unknown moon, as
                // the vanilla path does, not one per render.
                MoonFuelCatalogue.EnsureBuilt("moons plus row");
                entry = FindEntry(key);
                if (entry == null) MissedKeys.Add(key);
            }
            // Vanilla parity: the catalogue's alias never matches "* The Company building", so the
            // vanilla moon list shows no fuel figure on the Company row; neither does Moons Plus.
            if (entry == null || entry.IsCompanyMoon) return null;
            return MoonsPlusFuelLabelFormatter.CostText(MoonFuelCatalogue.ResolveCatalogueCost(entry));
        }

        private static MoonFuelCatalogueEntry FindEntry(string key)
        {
            IReadOnlyList<MoonFuelCatalogueEntry> moons = MoonFuelCatalogue.DetectedMoons;
            if (!ReferenceEquals(moons, _indexedMoons) || moons.Count != _indexedCount)
            {
                EntriesByKey.Clear();
                MissedKeys.Clear();
                for (int i = 0; i < moons.Count; i++)
                    if (!EntriesByKey.ContainsKey(moons[i].LookupKey)) EntriesByKey.Add(moons[i].LookupKey, moons[i]);
                _indexedMoons = moons;
                _indexedCount = moons.Count;
            }
            return EntriesByKey.TryGetValue(key, out MoonFuelCatalogueEntry entry) ? entry : null;
        }

        private static bool PageShowsReel()
        {
            object menu = _menu.GetValue(null);
            var node = menu == null ? null : _menuNode.GetValue(menu) as TerminalNode;
            return node != null && node.displayVideo != null;
        }

        // Install and render failures each warn once, so a render fault is never hidden by an
        // earlier unsupported-API line (or the reverse).
        private static void ReportFailure(ref bool reported, string message)
        {
            if (reported) return;
            reported = true;
            ShipSystemsBootstrap.Log?.LogWarning("[ShipSystems.MoonsPlus] " + message);
        }
    }
}
