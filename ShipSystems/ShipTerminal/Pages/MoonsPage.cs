using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Contracts._Shared;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed partial class TerminalSession
    {
        // The list the keys drive. LethalConstellations adds its constellations as a
        // second list beside the moons; without the mod the page has only the moon list.
        private enum MoonMenuFocus
        {
            Moons,
            Constellations,
        }

        private enum MoonPanelLineTone
        {
            Normal,
            Header,
            Disabled,
            Warning,
            // Already carries its own per-segment colour markup; emit verbatim.
            Raw,
        }

        // The page is one 60-column table: the moon list or, with LethalConstellations,
        // the constellation list. The moon name column has no constant of its own: it
        // takes whatever the table width leaves after the other columns are paid for (see
        // MoonRouteNameWidth). CONTRACT, COST and FUEL are paid for only while they show.
        private const int MoonRouteTableWidth = 60;
        private const int MoonWeatherColumnWidth = 11;
        private const int MoonContractColumnWidth = 11;
        private const int MoonRiskColumnWidth = 5;
        private const int MoonCostColumnWidth = 6;
        private const int MoonFuelColumnWidth = 5;
        // The moon in orbit keeps its [brackets] and says this where COST and FUEL would be,
        // right-aligned across both columns and the gap between them; narrower than the word
        // (no such span), only the brackets show.
        private const string MoonInOrbitText = "IN ORBIT";
        // One column at each end of every route row, occupied by the selection markers.
        // Reserved on every row - not just the selected one - so nothing shifts sideways
        // as the highlight moves.
        private const int MoonRouteMarkerWidth = 1;
        // Seven route rows fit the scrollable 31-line page with its 15-line detail.
        // An unscrolling table can still use all eight rows.
        private const int MoonRouteViewportRows = 7;
        private const int MoonRouteUnscrolledRows = 8;
        private const int MoonDetailBoxWidth = MoonRouteTableWidth;
        // The detail zone is ruled top and bottom but has no side borders: two columns of
        // indent buy more usable width than a drawn frame did, and the rules alone are
        // enough to fence the zone off from the tables above it.
        private const int MoonDetailIndentWidth = 2;
        private const int MoonDetailBoxContentWidth = MoonDetailBoxWidth - MoonDetailIndentWidth;
        private const int MoonDetailContractLines = 3;
        private const int MoonDetailDescriptionLines = 5;
        // The brief and the description share these rows (a blank one between them when both fit).
        private const int MoonDetailTextLines = MoonDetailContractLines + MoonDetailDescriptionLines;
        private const int MoonDetailStatusLines = 2;
        // Panel rows, zero-based: rule 0, value rows 1-2, blank 3, text rows 4-11, status rows
        // 12-13, rule 14: fifteen lines.
        private const int MoonDetailStatusStart = 1 + 2 + 1 + MoonDetailTextLines;
        private const int MoonDetailFramedLines = MoonDetailStatusStart + MoonDetailStatusLines + 1;

        // The constellation list's own columns, in page columns like the moon table's:
        // marker 0, name 1-16, MOONS 18-22, ARRIVE AT 25-39. COST and FUEL keep the moon table's
        // places, the last twelve columns before the right marker, where IN ORBIT and LOCKED sit.
        private const int ConstellationNameWidth = 16;
        private const int ConstellationMoonsWidth = 5;
        private const int ConstellationArriveWidth = 15;
        private const int ConstellationTailWidth = MoonCostColumnWidth + 1 + MoonFuelColumnWidth;
        private const int ConstellationTailGap = MoonRouteTableWidth - (MoonRouteMarkerWidth * 2)
            - ConstellationNameWidth - 1 - ConstellationMoonsWidth - 2 - ConstellationArriveWidth - ConstellationTailWidth;
        private const string ConstellationLockedText = "LOCKED";
        private const string ConstellationRosterLabel = "MOONS:";
        // The constellation panel's roster and info rows take the moon panel's text rows, so
        // both panels are the same fifteen lines.
        private const int ConstellationBodyLines = MoonDetailTextLines;

        // The two value rows are three fixed blocks, the same place on every moon
        // and in every state: inside a block both labels start in the label column and both
        // values in the value column, and an absent value leaves its whole place empty, label
        // included. Columns count from the box's body, which sits two columns in.
        private readonly struct MoonValueBlock
        {
            internal readonly int LabelColumn;
            internal readonly int ValueColumn;
            internal readonly int ValueWidth;

            internal MoonValueBlock(int labelColumn, int valueColumn, int valueWidth)
            {
                LabelColumn = labelColumn;
                ValueColumn = valueColumn;
                ValueWidth = valueWidth;
            }
        }

        // RISK / WEATHER, COST / FUEL (IN ORBIT takes the COST place), REWARD / SECURITY: the
        // pair present most often sits left. A constellation's panel fills the same
        // blocks: ARRIVE / WEATHER, COST / FUEL (IN ORBIT or LOCKED in the COST place), MOONS.
        private static readonly MoonValueBlock MoonLeftBlock = new MoonValueBlock(0, 8, 15);
        private static readonly MoonValueBlock MoonMiddleBlock = new MoonValueBlock(24, 29, 6);
        private static readonly MoonValueBlock MoonRightBlock = new MoonValueBlock(36, 45, 13);
        // A paragraph of the moon description opens with its label ("POPULATION:").
        private static readonly System.Text.RegularExpressions.Regex MoonDescriptionLabel =
            new System.Text.RegularExpressions.Regex("^[A-Z][A-Z ]*:", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private struct MoonPanelLine
        {
            internal readonly string Text;
            internal readonly MoonPanelLineTone Tone;

            internal MoonPanelLine(string text, MoonPanelLineTone tone = MoonPanelLineTone.Normal)
            {
                Text = text ?? string.Empty;
                Tone = tone;
            }
        }

        private MoonMenuFocus _moonMenuFocus = MoonMenuFocus.Moons;
        private int _selectedMoonIndex;
        // First physical row, including the special/ordinary separator.
        private int _moonRouteTop;
        private int _expandedMoonRouteIndex = -1;
        private int _inlineMoonResultRouteIndex = -1;
        // The provider's catalogue for the page: one group, the moon list.
        private List<ConstellationInfo> _constellations = new List<ConstellationInfo>();
        private bool _moonRoutesArePriced;
        private bool _moonRoutesHaveContracts;
        // Rows both lists reserve, and whether either overflows them: one table height for the
        // page, so the detail zone never moves while arrowing or switching lists.
        private int _moonTableRows;
        private bool _moonTableScrolls;
        // Read once per render, so the header and every row agree on the FUEL column.
        private bool _moonFuelShown;
        // Read once per render with LethalConstellations, so every constellation row and the
        // panel agree on what a route costs in credits (nothing under Fuel Only Travel).
        private bool _moonFuelOnlyTravel;
        // The moons left out for want of a usable route do not change while the terminal is
        // open, so the reason is logged on the first rebuild that has one, not on every rebuild.
        private bool _moonSkipLogWritten;

        // Quotes for one page draw: the header, the rows and the detail zone of a frame agree,
        // and the next frame asks the gate again. A route attempt clears them as well.
        private readonly Dictionary<int, ShipFuelQuote> _fuelQuotes = new Dictionary<int, ShipFuelQuote>();
        // The inline status row shows a refused route (not enough credits), in Warning colour,
        // instead of vanilla's answer to a confirmed one.
        private bool _moonResultIsRefusal;

        // LethalConstellations' constellations as its own menu lists them, in its
        // order; read on opening the page, on switching lists and after a route. Empty without
        // the mod, which leaves only the moon list.
        private List<ConstellationsModBridge.LiveConstellation> _listedConstellations =
            new List<ConstellationsModBridge.LiveConstellation>();
        // The mod's current constellation, which names the moon list's tab.
        private string _currentConstellationName;
        private int _selectedListedConstellation;
        private int _constellationListTop;
        // The constellation whose status rows show _lastResultText (a refusal, the armed prompt
        // or a route's answer), and whether its next ENTER routes.
        private string _constellationStatusName;
        private bool _constellationRouteArmed;

        // Seams. Null in the game, where the page asks LethalConstellations (through
        // the bridge), the host's fuel gate and Fuel Only Travel itself; a regression row sets
        // them to run the page on the built DLL without the mod, a controller or a host.
#pragma warning disable CS0649
        private Func<ConstellationsModBridge.LiveSnapshot> _constellationSnapshotSource;
        private Func<int, ShipFuelQuote> _levelFuelQuoteSource;
        private Func<bool> _fuelOnlyTravelSource;
        // Routes to the named constellation: null when the route went through, else why not.
        private Func<string, string> _constellationRouteCall;
#pragma warning restore CS0649

        private void OpenMoons()
        {
            _view = View.Moons;
            _selected = 0;
            _top = 0;
            _moonMenuFocus = MoonMenuFocus.Moons;
            _selectedMoonIndex = 0;
            _moonRouteTop = 0;
            _expandedMoonRouteIndex = -1;
            _inlineMoonResultRouteIndex = -1;
            _lastResultText = null;
            _moonResultIsRefusal = false; // a refusal never survives leaving the page
            _listedConstellations = null;
            _constellationListTop = 0;
            _constellationStatusName = null;
            _constellationRouteArmed = false;
            // Opened through one of LethalConstellations' words, the page opens on the
            // constellation list, its cursor on the constellation the ship is in.
            ReadConstellationList();
            if (MoonsOpenedByConstellationWord && MoonConstellationsListed)
                _moonMenuFocus = MoonMenuFocus.Constellations;
            MoonDataProvider.RefreshContractAssignments();
            RebuildMoonRows();
            Render();
        }

        private void RebuildMoonRows()
        {
            _rows.Clear();

            List<ConstellationInfo> catalogue = MoonDataProvider.BuildConstellations(
                _terminal, out string skipLog, forMoonsPage: true) ?? new List<ConstellationInfo>();
            if (skipLog != null && !_moonSkipLogWritten)
            {
                _moonSkipLogWritten = true;
                TerminalBootstrap.Log?.LogInfo(skipLog);
            }

            // The provider plans the page as one group: every route the catalogue
            // lists, or the finale's single target.
            List<ConstellationInfo> visible = catalogue
                .Where(constellation => constellation != null)
                .ToList();

            _constellations = visible;
            _moonRoutesArePriced = visible.Any(constellation => constellation.Routes != null
                && constellation.Routes.Any(route => route != null && route.Price > 0));
            _moonRoutesHaveContracts = visible.Any(constellation => constellation.Routes != null
                && constellation.Routes.Any(route => route != null && MoonDataProvider.GetContractTag(route).Length > 0));
            SizeMoonTables();
            CoerceMoonMasterDetailSelection();
        }

        /// <summary>
        /// Reads LethalConstellations' list again, never cached across opens. The
        /// cursor stays on its constellation while that is still listed, else it goes to the
        /// current one. Nothing listed (no mod, or the bridge off) leaves only the moon list.
        /// </summary>
        private void ReadConstellationList()
        {
            string selectedName = GetSelectedListedConstellation()?.Name;
            ConstellationsModBridge.LiveSnapshot snapshot = ReadConstellationSnapshot();
            int credits = _terminal != null ? _terminal.groupCredits : 0;
            _listedConstellations = snapshot != null
                ? snapshot.Listed(credits, MoonFuelOnlyTravelActive())
                : new List<ConstellationsModBridge.LiveConstellation>();
            _currentConstellationName = snapshot?.Current?.Name ?? snapshot?.CurrentName;

            int index = selectedName == null
                ? -1
                : _listedConstellations.FindIndex(constellation => string.Equals(constellation.Name, selectedName, StringComparison.Ordinal));
            if (index < 0)
                index = _listedConstellations.FindIndex(constellation => constellation.IsCurrent);
            _selectedListedConstellation = Math.Max(0, index);
            if (_listedConstellations.Count == 0)
                _moonMenuFocus = MoonMenuFocus.Moons;
            SizeMoonTables();
        }

        private ConstellationsModBridge.LiveSnapshot ReadConstellationSnapshot()
        {
            if (_constellationSnapshotSource != null)
                return _constellationSnapshotSource();

            return ConstellationsModBridge.TryReadSnapshot(out ConstellationsModBridge.LiveSnapshot snapshot) ? snapshot : null;
        }

        private bool MoonFuelOnlyTravelActive()
        {
            return _fuelOnlyTravelSource != null ? _fuelOnlyTravelSource() : ShipSystemsController.IsFuelOnlyTravelActive();
        }

        // One table height for both lists, so the detail zone never moves when LEFT/RIGHT
        // switches between them.
        private void SizeMoonTables()
        {
            ConstellationInfo moons = GetSelectedConstellation();
            int longestTable = Math.Max(
                (moons?.Routes?.Count ?? 0) + (HasSpecialRouteSpacer(moons) ? 1 : 0),
                _listedConstellations?.Count ?? 0);
            _moonTableScrolls = longestTable > MoonRouteUnscrolledRows;
            _moonTableRows = _moonTableScrolls
                ? MoonRouteViewportRows
                : Mathf.Clamp(longestTable, 1, MoonRouteUnscrolledRows);
        }

        private bool MoonConstellationsListed => _listedConstellations != null && _listedConstellations.Count > 0;

        /// <summary>
        /// The width COST and FUEL (and the gap between them) take together: where IN ORBIT is
        /// drawn for the current route. Zero unless both columns show.
        /// </summary>
        private int MoonInOrbitSpan => MoonCostColumnVisible && MoonFuelColumnVisible
            ? MoonCostColumnWidth + 1 + MoonFuelColumnWidth
            : 0;

        // Every table has the same height: its reserved rows plus, when any table
        // scrolls, the indicator line above and below them.
        private int MoonRouteTableHeight => _moonTableRows + (_moonTableScrolls ? 2 : 0);

        // Free-route modpacks never see COST.
        private bool MoonCostColumnVisible => _moonRoutesArePriced;

        private bool MoonFuelColumnVisible => _moonFuelShown;

        private bool MoonContractColumnVisible => _moonRoutesHaveContracts;

        private int MoonRouteNameWidth => MoonRouteTableWidth
            - (MoonRouteMarkerWidth * 2)
            - (1 + MoonWeatherColumnWidth)
            - (MoonContractColumnVisible ? 1 + MoonContractColumnWidth : 0)
            - (1 + MoonRiskColumnWidth)
            - (MoonCostColumnVisible ? 1 + MoonCostColumnWidth : 0)
            - (MoonFuelColumnVisible ? 1 + MoonFuelColumnWidth : 0);

        /// <summary>
        /// Fuel figures show only when the host runs fuel and this machine's
        /// <c>Terminal / Show Fuel Costs</c> is on - the binding the vanilla moon screens
        /// obey. The fuel denial on a route attempt is gameplay and ignores it.
        /// </summary>
        private static bool IsMoonFuelShown()
        {
            return ShipSystemsApi.IsFuelSystemEnabled() && Patches.ShowFuelOnMoonScreens;
        }

        private void CoerceMoonMasterDetailSelection()
        {
            if (_constellations == null)
                _constellations = new List<ConstellationInfo>();
            if (_listedConstellations == null)
                _listedConstellations = new List<ConstellationsModBridge.LiveConstellation>();

            if (_listedConstellations.Count == 0)
            {
                _moonMenuFocus = MoonMenuFocus.Moons;
                _selectedListedConstellation = 0;
                _constellationListTop = 0;
            }
            else
            {
                _selectedListedConstellation = Mathf.Clamp(_selectedListedConstellation, 0, _listedConstellations.Count - 1);
                _constellationListTop = MoonListWindow.Follow(_constellationListTop, _selectedListedConstellation,
                    _listedConstellations.Count, _moonTableRows);
            }

            ConstellationInfo selected = GetSelectedConstellation();
            int routeCount = GetSelectableRouteCount(selected);
            if (routeCount <= 0)
            {
                _selectedMoonIndex = 0;
                _moonRouteTop = 0;
                return;
            }

            _selectedMoonIndex = Mathf.Clamp(_selectedMoonIndex, 0, routeCount - 1);
            bool spacer = HasSpecialRouteSpacer(selected);
            int selectedRow = _selectedMoonIndex + (spacer && _selectedMoonIndex >= selected.SpecialRouteCount ? 1 : 0);
            _moonRouteTop = MoonListWindow.Follow(_moonRouteTop, selectedRow,
                routeCount + (spacer ? 1 : 0), _moonTableRows);
        }

        private void MoveMoonMenuSelection(int direction)
        {
            if (direction == 0)
                return;

            CoerceMoonMasterDetailSelection();
            if (_moonMenuFocus == MoonMenuFocus.Constellations)
            {
                // The cursor visits locked constellations too, so the crew can read what each
                // one is; only routing one is refused (SubmitConstellationSelection).
                _selectedListedConstellation = MoonListWindow.Step(_selectedListedConstellation, _listedConstellations.Count, direction);
                ClearMoonRoutePreview();
                CoerceMoonMasterDetailSelection();
                return;
            }

            int routeCount = GetSelectableRouteCount(GetSelectedConstellation());
            if (routeCount <= 0)
                return;

            _selectedMoonIndex = MoonListWindow.Step(_selectedMoonIndex, routeCount, direction);
            ClearMoonRoutePreview();
            CoerceMoonMasterDetailSelection();
        }

        /// <summary>
        /// LEFT opens the moon list, RIGHT LethalConstellations' list; each keeps its
        /// own cursor, and the mod's list is read again. Without the mod there is nothing to
        /// switch to.
        /// </summary>
        private void SwitchMoonMenuFocus(int direction)
        {
            if (direction == 0 || !MoonConstellationsListed)
                return;

            MoonMenuFocus next = direction < 0 ? MoonMenuFocus.Moons : MoonMenuFocus.Constellations;
            if (next == _moonMenuFocus)
                return;

            ClearMoonRoutePreview();
            _moonMenuFocus = next;
            ReadConstellationList();
            CoerceMoonMasterDetailSelection();
        }

        private void SubmitMoonMenuSelection()
        {
            CoerceMoonMasterDetailSelection();
            if (_moonMenuFocus == MoonMenuFocus.Constellations)
            {
                SubmitConstellationSelection();
                return;
            }

            MoonRouteInfo route = GetSelectedMoonRoute();
            if (route == null || route.SourceConstellationLocked)
                return;

            if (_expandedMoonRouteIndex == route.RouteIndex)
            {
                RouteMoonInline(route);
                return;
            }

            // A route the crew cannot pay for is refused at once, in our own words: arming it
            // would only lead to vanilla's refusal after the second ENTER.
            if (_terminal != null && !MoonDataProvider.IsCurrentRoute(route)
                && route.Price > 0 && _terminal.groupCredits < route.Price)
            {
                _expandedMoonRouteIndex = -1;
                _inlineMoonResultRouteIndex = route.RouteIndex;
                _lastResultText = "NOT ENOUGH CREDITS: THIS ROUTE COSTS $" + route.Price
                    + ", YOU HAVE $" + _terminal.groupCredits + ".";
                _moonResultIsRefusal = true;
                return;
            }

            _expandedMoonRouteIndex = route.RouteIndex;
            _inlineMoonResultRouteIndex = -1;
            _lastResultText = null;
            _moonResultIsRefusal = false;
        }

        /// <summary>
        /// ENTER on a constellation arms its route and says what it costs; the second
        /// ENTER routes it through LethalConstellations. The constellation the ship is in is never
        /// routed; a locked one, one whose arrival moon the host would refuse, one the crew cannot
        /// pay for and one the ship cannot fuel are refused at once, in Warning colour, and nothing
        /// is sent.
        /// </summary>
        private void SubmitConstellationSelection()
        {
            ConstellationsModBridge.LiveConstellation constellation = GetSelectedListedConstellation();
            if (constellation == null)
                return;

            if (constellation.IsCurrent)
            {
                ShowConstellationStatus(constellation, "ALREADY IN " + constellation.Name.ToUpperInvariant() + ".", false, false);
                return;
            }

            bool armed = _constellationRouteArmed
                && string.Equals(_constellationStatusName, constellation.Name, StringComparison.Ordinal);
            // Asked again on the second ENTER: credits and fuel move in between.
            string refusal = RefuseConstellationRoute(constellation, out int price, out ShipFuelQuote fuel);
            if (refusal != null)
            {
                ShowConstellationStatus(constellation, refusal, true, false);
                return;
            }

            if (!armed)
            {
                ShowConstellationStatus(constellation, FormatConstellationArmedText(constellation, price, fuel), false, true);
                return;
            }

            RouteConstellation(constellation);
        }

        /// <summary>
        /// Why a route to <paramref name="constellation"/> cannot go now, or null. The arrival moon
        /// is held to a moon route's locks: the host refuses a level change the forced route or a
        /// quota milestone locks out, while LethalConstellations would still charge for it and mark it
        /// bought. The price and the fuel are the ones its row shows: the credits after Fuel Only
        /// Travel, and the host gate's quote for the moon the route lands on, refused in a moon
        /// route's own words.
        /// </summary>
        private string RefuseConstellationRoute(
            ConstellationsModBridge.LiveConstellation constellation, out int price, out ShipFuelQuote fuel)
        {
            price = ConstellationsModBridge.EffectivePrice(constellation.Price, MoonFuelOnlyTravelActive());
            fuel = default;
            if (constellation.IsLocked)
                return constellation.Name.ToUpperInvariant() + " IS LOCKED.";

            RouteResult? arrivalLock = MoonDataProvider.CheckArrivalLock(constellation.DefaultLevelId,
                FindLevel(constellation.DefaultLevelId)?.PlanetName ?? constellation.DefaultMoon);
            if (arrivalLock.HasValue)
                return MoonDataProvider.RouteResultToText(arrivalLock.Value, ArrivalName(constellation), constellation.DefaultLevelId);

            int credits = _terminal != null ? _terminal.groupCredits : 0;
            if (price > credits)
                return "NOT ENOUGH CREDITS: THIS ROUTE COSTS $" + price + ", YOU HAVE $" + credits + ".";

            fuel = GetLevelFuelQuote(constellation.DefaultLevelId);
            if (fuel.FuelSystemAvailable && !fuel.IsAffordable)
            {
                return string.IsNullOrWhiteSpace(fuel.DenialText)
                    ? MoonDataProvider.RouteResultToText(RouteResult.NotEnoughFuel, ArrivalName(constellation))
                    : fuel.DenialText;
            }

            return null;
        }

        // "ENTER AGAIN TO ROUTE TO CANYON: $1400 NOW, FUEL ◊26 ON LANDING AT SELECTOR." A part
        // the row leaves blank (no credits, no fuel shown) is left out.
        private string FormatConstellationArmedText(ConstellationsModBridge.LiveConstellation constellation, int price, ShipFuelQuote fuel)
        {
            var parts = new List<string>(2);
            if (price > 0)
                parts.Add("$" + price + " NOW");
            if (_moonFuelShown && TryFormatFuelValue(fuel, out string icon, out string amount, out _))
                parts.Add("FUEL " + icon + amount + " ON LANDING AT " + ArrivalName(constellation).ToUpperInvariant());

            return "ENTER AGAIN TO ROUTE TO " + constellation.Name.ToUpperInvariant()
                + (parts.Count > 0 ? ": " + string.Join(", ", parts) : string.Empty) + ".";
        }

        /// <summary>
        /// The second ENTER: a moon route's ship-side pre-checks, then LethalConstellations' own
        /// route through the bridge (vanilla's ChangeLevelServerRpc to the default moon; the
        /// host's fuel gate reserves the fuel). The answer shows in the status rows; after a route
        /// the mod's list and the moon list are read again.
        /// </summary>
        private void RouteConstellation(ConstellationsModBridge.LiveConstellation constellation)
        {
            string arrival = ArrivalName(constellation);
            RouteResult? refusal = MoonDataProvider.CheckConstellationRoute(_terminal);
            if (refusal.HasValue)
            {
                ShowConstellationStatus(constellation, MoonDataProvider.RouteResultToText(refusal.Value, arrival), false, false);
                return;
            }

            // A client's route waits on the host's fuel gate, as a moon's does. The host's own
            // ChangeLevelServerRpc runs inside the call, so its route went only if the ship is
            // travelling now; else a prefix refused the level change, a moon route's "declined".
            StartOfRound start = StartOfRound.Instance;
            string resultText = CallConstellationRoute(constellation.Name);
            if (resultText == null)
            {
                RouteResult sent = !start.IsServer ? RouteResult.RequestSent
                    : start.travellingToNewLevel ? RouteResult.Success : RouteResult.RouteRejected;
                resultText = MoonDataProvider.RouteResultToText(sent, arrival);
            }

            // A route spends fuel and moves the ship: every cached quote is stale now, and the
            // mod's current constellation (and the moons it lists) may have changed.
            _fuelQuotes.Clear();
            ReadConstellationList();
            RebuildMoonRows();
            ShowConstellationStatus(constellation, resultText, false, false);
        }

        private string CallConstellationRoute(string name)
        {
            if (_constellationRouteCall != null)
                return _constellationRouteCall(name);

            if (ConstellationsModBridge.TryRouteConstellation(name, out string failureText))
                return null;
            return string.IsNullOrWhiteSpace(failureText)
                ? MoonDataProvider.RouteResultToText(RouteResult.RouteRejected, name)
                : failureText;
        }

        private void ShowConstellationStatus(ConstellationsModBridge.LiveConstellation constellation, string text, bool refusal, bool armed)
        {
            _expandedMoonRouteIndex = -1;
            _inlineMoonResultRouteIndex = -1;
            _constellationStatusName = constellation.Name;
            _constellationRouteArmed = armed;
            _lastResultText = text;
            _moonResultIsRefusal = refusal;
        }

        private void ClearMoonRoutePreview()
        {
            _expandedMoonRouteIndex = -1;
            _inlineMoonResultRouteIndex = -1;
            _lastResultText = null;
            _moonResultIsRefusal = false;
            _constellationStatusName = null;
            _constellationRouteArmed = false;
        }

        /// <summary>
        /// ESC on the MOONS page: true when it cleared what the status rows showed (an armed
        /// route, a refusal, a constellation's prompt or result), which keeps the page open.
        /// </summary>
        private bool ClearMoonStatusOnBack()
        {
            bool armed = _expandedMoonRouteIndex >= 0;
            if (!armed && !_moonResultIsRefusal && _constellationStatusName == null)
                return false;

            ClearMoonRoutePreview();
            // Only an armed moon route had its rows rebuilt by the result, so only it needs them again.
            if (armed)
                RebuildMoonRows();
            return true;
        }

        // A locked group lists no reachable moon.
        private static int GetSelectableRouteCount(ConstellationInfo constellation)
        {
            return constellation != null && constellation.Unlocked ? constellation.Routes?.Count ?? 0 : 0;
        }

        private static bool HasSpecialRouteSpacer(ConstellationInfo constellation)
        {
            return constellation != null && constellation.SpecialRouteCount > 0
                && constellation.Routes != null && constellation.Routes.Count > constellation.SpecialRouteCount;
        }

        // The moon list's group: the provider plans the page as one.
        private ConstellationInfo GetSelectedConstellation()
        {
            return _constellations != null && _constellations.Count > 0 ? _constellations[0] : null;
        }

        private MoonRouteInfo GetSelectedMoonRoute()
        {
            ConstellationInfo constellation = GetSelectedConstellation();
            if (_selectedMoonIndex < 0 || _selectedMoonIndex >= GetSelectableRouteCount(constellation))
                return null;

            return constellation.Routes[_selectedMoonIndex];
        }

        private ConstellationsModBridge.LiveConstellation GetSelectedListedConstellation()
        {
            if (_listedConstellations == null
                || _selectedListedConstellation < 0
                || _selectedListedConstellation >= _listedConstellations.Count)
                return null;

            return _listedConstellations[_selectedListedConstellation];
        }

        private void RouteMoonInline(MoonRouteInfo route)
        {
            MoonDataProvider.AttemptRoute(_terminal, route, out string resultText);
            // A route spends fuel and moves the ship: every cached quote is stale now.
            _fuelQuotes.Clear();
            _lastResultText = resultText;
            _moonResultIsRefusal = false;
            _expandedMoonRouteIndex = route.RouteIndex;
            _inlineMoonResultRouteIndex = route.RouteIndex;
            RebuildMoonRows();
        }

        private void ApplyMoonMenuTextStyle()
        {
            FuelTerminalSprite.Install(_terminal);
        }

        /// <summary>
        /// The page below its header line: line 2 (blank, or with LethalConstellations the tabs
        /// of its two lists), the open list's table and the detail zone with its footer.
        /// </summary>
        private void AppendMoonMasterDetail(StringBuilder sb)
        {
            // A quote is only good for the frame that asked: fuel moves between draws.
            _fuelQuotes.Clear();
            CoerceMoonMasterDetailSelection();
            _moonFuelShown = IsMoonFuelShown();
            bool lists = MoonConstellationsListed;
            if (lists)
                _moonFuelOnlyTravel = MoonFuelOnlyTravelActive();
            sb.AppendLine(lists ? BuildMoonTabLine() : string.Empty);

            if (_moonMenuFocus == MoonMenuFocus.Constellations)
            {
                AppendMoonPanelLine(sb, new MoonPanelLine(
                    PadPanelText(FormatConstellationHeader(), MoonRouteTableWidth),
                    MoonPanelLineTone.Normal));
                foreach (MoonPanelLine line in BuildConstellationListLines())
                    AppendMoonPanelLine(sb, line);

                AppendMoonDetailZone(sb);
                return;
            }

            if (_constellations == null || _constellations.Count == 0)
            {
                sb.AppendLine(TerminalPalette.WhiteText("  NO CONSTELLATIONS FOUND"));
                return;
            }

            List<MoonPanelLine> moonLines = BuildMoonPanelLines(GetSelectedConstellation());
            AppendMoonPanelLine(sb, new MoonPanelLine(
                PadPanelText(FormatMoonPanelHeader(), MoonRouteTableWidth),
                MoonPanelLineTone.Normal));
            foreach (MoonPanelLine line in moonLines)
                AppendMoonPanelLine(sb, line);

            AppendMoonDetailZone(sb);
        }

        /// <summary>
        /// Line 2 with LethalConstellations, the tabs of the page's two lists:
        /// "&lt;CURRENT&gt; MOONS", three spaces, "CONSTELLATIONS". The open list's tab is White
        /// and underlined (TMP's &lt;u&gt;), the other Accent.
        /// </summary>
        private string BuildMoonTabLine()
        {
            const string moons = "MOONS";
            const string constellations = "CONSTELLATIONS";
            int nameRoom = MoonRouteTableWidth - 1 - (1 + moons.Length) - 3 - constellations.Length;
            string current = string.IsNullOrWhiteSpace(_currentConstellationName)
                ? string.Empty
                : TerminalText.Trim(_currentConstellationName.Trim().ToUpperInvariant(), nameRoom) + " ";
            bool constellationsOpen = _moonMenuFocus == MoonMenuFocus.Constellations;
            return " " + MoonTab(current + moons, !constellationsOpen) + "   " + MoonTab(constellations, constellationsOpen);
        }

        private static string MoonTab(string label, bool open)
        {
            return open
                ? "<u>" + TerminalPalette.WhiteText(label) + "</u>"
                : TerminalPalette.AccentText(label);
        }

        private void AppendMoonPanelLine(StringBuilder sb, MoonPanelLine line)
        {
            sb.Append(ColorMoonPanelLine(line));
            sb.AppendLine();
        }

        /// <summary>
        /// The ruled detail zone begins immediately after the table and ends with the key-hint
        /// footer that closes the page body.
        /// </summary>
        private void AppendMoonDetailZone(StringBuilder sb)
        {
            foreach (MoonPanelLine boxLine in BuildMoonDetailBoxLines())
                AppendMoonPanelLine(sb, boxLine);

            sb.Append(MoonKeyHintFooter(!MoonConstellationsListed));
            sb.AppendLine();
        }

        private static string ToneColor(MoonPanelLineTone tone)
        {
            switch (tone)
            {
                case MoonPanelLineTone.Header:
                    return TerminalPalette.Chrome;
                case MoonPanelLineTone.Disabled:
                    return TerminalPalette.Grey;
                case MoonPanelLineTone.Warning:
                    return TerminalPalette.Warning;
                default:
                    return TerminalPalette.Accent;
            }
        }

        /// <summary>
        /// The route table, always <see cref="MoonRouteTableHeight"/> lines: a window of at
        /// most <see cref="MoonRouteViewportRows"/> rows around the selection, padded with
        /// blank rows, between two scroll lines whenever the table overflows.
        /// </summary>
        private List<MoonPanelLine> BuildMoonPanelLines(ConstellationInfo constellation)
        {
            int width = MoonRouteTableWidth;
            var lines = new List<MoonPanelLine>(MoonRouteTableHeight);

            string message = constellation == null
                ? " Select a constellation."
                : !constellation.Unlocked
                    ? " Constellation locked."
                    : constellation.Routes == null || constellation.Routes.Count == 0
                        ? " No moon routes found."
                        : null;
            if (message != null)
            {
                lines.Add(new MoonPanelLine(PadPanelText(message, width), MoonPanelLineTone.Disabled));
                PadMoonTable(lines, MoonRouteTableHeight, width);
                return lines;
            }

            int routeCount = constellation.Routes.Count;
            bool spacer = HasSpecialRouteSpacer(constellation);
            int physicalCount = routeCount + (spacer ? 1 : 0);
            int selectedRow = _selectedMoonIndex + (spacer && _selectedMoonIndex >= constellation.SpecialRouteCount ? 1 : 0);
            int top = MoonListWindow.Follow(_moonRouteTop, selectedRow, physicalCount, _moonTableRows);
            int end = Mathf.Min(physicalCount, top + _moonTableRows);
            if (_moonTableScrolls)
                lines.Add(BuildMoonScrollLine(TerminalGlyphs.ArrowUp,
                    top - (spacer && top > constellation.SpecialRouteCount ? 1 : 0), width));

            for (int row = top; row < end; row++)
            {
                if (spacer && row == constellation.SpecialRouteCount)
                {
                    lines.Add(new MoonPanelLine(new string(' ', width), MoonPanelLineTone.Disabled));
                    continue;
                }
                int i = row - (spacer && row > constellation.SpecialRouteCount ? 1 : 0);
                MoonRouteInfo route = constellation.Routes[i];
                bool selected = i == _selectedMoonIndex && _moonMenuFocus == MoonMenuFocus.Moons;
                bool current = MoonDataProvider.IsCurrentRoute(route);

                // A selected row stays one uniform white block: per-cell colour would
                // fight the highlight. Everything else is coloured cell by cell.
                if (selected)
                {
                    lines.Add(BuildSelectedMoonRow(
                        PadPanelText(FormatMoonPanelRouteLine(route, current, false), width)));
                    continue;
                }

                // The current route keeps its [brackets] but stays accent-coloured:
                // white is reserved for the highlight so the two never compete.
                lines.Add(new MoonPanelLine(
                    FormatMoonPanelRouteLine(route, current, true),
                    MoonPanelLineTone.Raw));
            }

            PadMoonTable(lines, (_moonTableScrolls ? 1 : 0) + _moonTableRows, width);
            if (_moonTableScrolls)
                lines.Add(BuildMoonScrollLine(TerminalGlyphs.ArrowDown,
                    routeCount - end + (spacer && end > constellation.SpecialRouteCount ? 1 : 0), width));

            return lines;
        }

        /// <summary>
        /// LethalConstellations' list, the same <see cref="MoonRouteTableHeight"/> lines
        /// as the moon table: a window around the cursor between the two scroll lines.
        /// </summary>
        private List<MoonPanelLine> BuildConstellationListLines()
        {
            int width = MoonRouteTableWidth;
            var lines = new List<MoonPanelLine>(MoonRouteTableHeight);
            int count = _listedConstellations.Count;
            int top = MoonListWindow.Follow(_constellationListTop, _selectedListedConstellation, count, _moonTableRows);
            int end = Mathf.Min(count, top + _moonTableRows);
            if (_moonTableScrolls)
                lines.Add(BuildMoonScrollLine(TerminalGlyphs.ArrowUp, top, width));

            for (int i = top; i < end; i++)
            {
                ConstellationsModBridge.LiveConstellation constellation = _listedConstellations[i];
                lines.Add(i == _selectedListedConstellation
                    ? BuildSelectedMoonRow(PadPanelText(FormatConstellationRow(constellation, false), width))
                    : new MoonPanelLine(FormatConstellationRow(constellation, true), MoonPanelLineTone.Raw));
            }

            PadMoonTable(lines, (_moonTableScrolls ? 1 : 0) + _moonTableRows, width);
            if (_moonTableScrolls)
                lines.Add(BuildMoonScrollLine(TerminalGlyphs.ArrowDown, count - end, width));

            return lines;
        }

        private static void PadMoonTable(List<MoonPanelLine> lines, int count, int width)
        {
            while (lines.Count < count)
                lines.Add(new MoonPanelLine(new string(' ', width), MoonPanelLineTone.Disabled));
        }

        /// <summary>
        /// "↑ 3 more" above the window or "↓ 20 more" below it, in chrome; the arrows fall
        /// back to ^ and v with the rest of the probed glyph set. Blank when nothing is
        /// hidden that way: the line is reserved either way so the table keeps its height.
        /// </summary>
        private static MoonPanelLine BuildMoonScrollLine(string arrow, int hidden, int width)
        {
            string text = hidden > 0 ? " " + arrow + " " + hidden + " more" : string.Empty;
            return new MoonPanelLine(PadPanelText(text, width), MoonPanelLineTone.Header);
        }

        /// <summary>
        /// Column labels for the route table. The leading space is the selection marker's
        /// reserved column, so the labels sit over the cells they name.
        /// </summary>
        private string FormatMoonPanelHeader()
        {
            var header = new StringBuilder(MoonRouteTableWidth);
            header.Append(' ', MoonRouteMarkerWidth);
            header.Append("MOON".PadRight(MoonRouteNameWidth));
            header.Append(' ').Append("WEATHER".PadRight(MoonWeatherColumnWidth));
            if (MoonContractColumnVisible)
                header.Append(' ').Append("CONTRACT".PadRight(MoonContractColumnWidth));
            header.Append(' ').Append("RISK".PadRight(MoonRiskColumnWidth));
            if (MoonCostColumnVisible)
                header.Append(' ').Append("COST".PadLeft(MoonCostColumnWidth));
            if (MoonFuelColumnVisible)
                header.Append(' ').Append("FUEL".PadLeft(MoonFuelColumnWidth));
            return header.ToString();
        }

        /// <summary>
        /// Column labels for the constellation list, over the cells they name. COST
        /// stays under Fuel Only Travel (its cells are blank); without FUEL it ends at the
        /// right edge, as in the moon table.
        /// </summary>
        private string FormatConstellationHeader()
        {
            var header = new StringBuilder(MoonRouteTableWidth);
            header.Append(' ', MoonRouteMarkerWidth);
            header.Append("CONSTELLATION".PadRight(ConstellationNameWidth));
            header.Append(' ').Append("MOONS".PadLeft(ConstellationMoonsWidth));
            header.Append("  ").Append("ARRIVE AT".PadRight(ConstellationArriveWidth));
            header.Append(' ', ConstellationTailGap);
            header.Append(_moonFuelShown
                ? "COST".PadLeft(MoonCostColumnWidth) + " " + "FUEL".PadLeft(MoonFuelColumnWidth)
                : "COST".PadLeft(ConstellationTailWidth));
            return header.ToString();
        }

        /// <summary>
        /// The highlighted route row. The background tint is a TMP &lt;mark&gt; tag, which
        /// the vanilla terminal's TMP_InputField may or may not honour, so the row is
        /// *also* fenced by edge markers and printed in white. If the tag is ignored the
        /// row still reads as selected; the tag is pure markup and never enters the
        /// width arithmetic, which already ran on the plain text passed in here.
        /// </summary>
        private static MoonPanelLine BuildSelectedMoonRow(string plainRow)
        {
            string body = plainRow ?? string.Empty;
            int markerRoom = MoonRouteMarkerWidth;
            string inner = body.Length > markerRoom * 2
                ? body.Substring(markerRoom, body.Length - (markerRoom * 2))
                : body;

            string marked = "<mark=" + TerminalPalette.SelectionMark + ">"
                + TerminalPalette.WhiteText(TerminalGlyphs.SelectionLeft + inner + TerminalGlyphs.SelectionRight)
                + "</mark>";
            return new MoonPanelLine(marked, MoonPanelLineTone.Raw);
        }

        /// <summary>
        /// One route row. All padding is measured on the plain cell text, so the
        /// coloured variant lines up byte for byte with the uncoloured one.
        /// </summary>
        private string FormatMoonPanelRouteLine(MoonRouteInfo route, bool current, bool colorize)
        {
            int nameWidth = MoonRouteNameWidth;
            string routeName = route?.DisplayName ?? "Unknown";
            if (current)
                routeName = "[" + TerminalText.Trim(routeName, nameWidth - 2) + "]";

            string routeCell = TerminalText.Trim(routeName, nameWidth).PadRight(nameWidth);
            string weather = MoonDataProvider.FormatWeather(route?.Level);
            string weatherCell = TerminalText.Trim(weather, MoonWeatherColumnWidth).PadRight(MoonWeatherColumnWidth);
            if (colorize)
            {
                routeCell = TerminalPalette.Colorize(routeCell, TerminalPalette.Accent);
                weatherCell = TerminalPalette.Colorize(
                    weatherCell,
                    MoonDataProvider.IsFlaggedWeather(weather) ? TerminalPalette.Warning : TerminalPalette.Accent);
            }

            // Both marker columns are blank here. The selected row is rebuilt by
            // BuildSelectedMoonRow, which swaps those two columns for the edge markers;
            // reserving them on every row is what stops the table shifting sideways.
            var line = new StringBuilder(MoonRouteTableWidth * 2);
            line.Append(' ', MoonRouteMarkerWidth).Append(routeCell).Append(' ').Append(weatherCell);

            if (MoonContractColumnVisible)
            {
                // One word per contract; blank for a moon with no contract to show.
                string tag = MoonDataProvider.GetContractTag(route);
                string contractCell = TerminalText.Trim(tag, MoonContractColumnWidth)
                    .PadRight(MoonContractColumnWidth);
                line.Append(' ').Append(colorize ? TerminalPalette.Colorize(contractCell, TerminalPalette.Accent) : contractCell);
            }

            line.Append(' ').Append(FormatRiskCell(route, colorize, MoonRiskColumnWidth));

            int orbitSpan = MoonInOrbitSpan;
            if (current && orbitSpan >= MoonInOrbitText.Length)
            {
                string orbitCell = MoonInOrbitText.PadLeft(orbitSpan);
                line.Append(' ').Append(colorize ? TerminalPalette.Colorize(orbitCell, TerminalPalette.Accent) : orbitCell);
            }
            else
            {
                if (MoonCostColumnVisible)
                {
                    string costCell = FormatRouteCostCell(route, current);
                    line.Append(' ').Append(colorize ? TerminalPalette.Colorize(costCell, TerminalPalette.Accent) : costCell);
                }

                if (MoonFuelColumnVisible)
                    line.Append(' ').Append(FormatRouteFuelCell(route, current, colorize));
            }

            line.Append(' ', MoonRouteMarkerWidth);
            return line.ToString();
        }

        /// <summary>
        /// One constellation row, padded on the plain cells like a moon row: its name
        /// ([brackets] for the one the ship is in), its moon count, the moon a route there lands
        /// on, then COST and FUEL in the moon table's places, or IN ORBIT / LOCKED across both.
        /// </summary>
        private string FormatConstellationRow(ConstellationsModBridge.LiveConstellation constellation, bool colorize)
        {
            string name = constellation.Name;
            if (constellation.IsCurrent)
                name = "[" + TerminalText.Trim(name, ConstellationNameWidth - 2) + "]";

            string moonCount = constellation.ShownMoons.Count.ToString(CultureInfo.InvariantCulture);
            string lead = TerminalText.Trim(name, ConstellationNameWidth).PadRight(ConstellationNameWidth)
                + " " + TerminalText.Trim(moonCount, ConstellationMoonsWidth).PadLeft(ConstellationMoonsWidth)
                + "  " + TerminalText.Trim(ArrivalName(constellation), ConstellationArriveWidth).PadRight(ConstellationArriveWidth);

            var line = new StringBuilder(MoonRouteTableWidth * 2);
            line.Append(' ', MoonRouteMarkerWidth)
                .Append(colorize ? TerminalPalette.Colorize(lead, TerminalPalette.Accent) : lead)
                .Append(' ', ConstellationTailGap)
                .Append(FormatConstellationTail(constellation, colorize))
                .Append(' ', MoonRouteMarkerWidth);
            return line.ToString();
        }

        // The row's last twelve columns. A zero price (every price under Fuel Only Travel) and a
        // zero fuel bill are blank cells, as in the moon table.
        private string FormatConstellationTail(ConstellationsModBridge.LiveConstellation constellation, bool colorize)
        {
            string text;
            string color = TerminalPalette.Accent;
            if (constellation.IsCurrent)
            {
                text = MoonInOrbitText.PadLeft(ConstellationTailWidth);
            }
            else if (constellation.IsLocked)
            {
                text = ConstellationLockedText.PadLeft(ConstellationTailWidth);
                color = TerminalPalette.Warning;
            }
            else
            {
                int price = ConstellationsModBridge.EffectivePrice(constellation.Price, _moonFuelOnlyTravel);
                string cost = TerminalText.Trim(price > 0 ? "$" + price : string.Empty, MoonCostColumnWidth);
                if (_moonFuelShown)
                {
                    string costCell = cost.PadLeft(MoonCostColumnWidth);
                    return (colorize ? TerminalPalette.Colorize(costCell, TerminalPalette.Accent) : costCell)
                        + " " + FormatFuelCell(GetLevelFuelQuote(constellation.DefaultLevelId), colorize);
                }

                text = cost.PadLeft(ConstellationTailWidth);
            }

            return colorize ? TerminalPalette.Colorize(text, color) : text;
        }

        // The moon a constellation route lands on, by the moon rows' name rule (no catalogue number).
        private static string ArrivalName(ConstellationsModBridge.LiveConstellation constellation)
        {
            return MoonRouteInfo.CleanPlanetName(constellation.DefaultMoon);
        }

        private static string FormatRouteCostCell(MoonRouteInfo route, bool current)
        {
            // The route already under the ship is free everywhere else - detail zone,
            // AttemptRoute - so the table must not quote a price. A zero price is a blank cell.
            int price = current ? 0 : route?.Price ?? 0;
            return TerminalText.Trim(price > 0 ? "$" + price : string.Empty, MoonCostColumnWidth)
                .PadLeft(MoonCostColumnWidth);
        }

        /// <summary>
        /// The route's whole fuel bill (jump plus landing) as the host's gate would charge
        /// it. Blank for the route under the ship, for a quote that did not resolve and for a
        /// bill of zero.
        /// </summary>
        private string FormatRouteFuelCell(MoonRouteInfo route, bool current, bool colorize)
        {
            return FormatFuelCell(current ? default : GetFuelQuote(route), colorize);
        }

        private static string FormatFuelCell(ShipFuelQuote fuel, bool colorize)
        {
            string amount = fuel.FuelSystemAvailable ? FormatFuelAmount(fuel.TotalFuelCost) : string.Empty;
            if (amount.Length == 0 || amount == "0")
                return new string(' ', MoonFuelColumnWidth);

            string icon = FuelTerminalSprite.Icon;
            if (icon == "FUEL")
                icon = string.Empty;
            string trimmed = TerminalText.Trim(amount, MoonFuelColumnWidth - (icon.Length > 0 ? 1 : 0));
            string cell = TerminalCompatibility.MoonCatalogueColumns.FixedFuelCell(trimmed, icon, MoonFuelColumnWidth);
            return colorize
                ? TerminalPalette.Colorize(cell, fuel.IsAffordable ? TerminalPalette.Accent : TerminalPalette.Warning)
                : cell;
        }

        /// <summary>
        /// Persistent detail box drawn full-width under the table. It redraws on every
        /// selection change, describes the open list's selection, and is always
        /// <see cref="MoonDetailFramedLines"/> lines tall.
        /// </summary>
        private List<MoonPanelLine> BuildMoonDetailBoxLines()
        {
            var lines = new List<MoonPanelLine>(MoonDetailFramedLines) { BuildBoxRule() };

            if (_moonMenuFocus == MoonMenuFocus.Constellations && MoonConstellationsListed)
                AppendConstellationBoxBody(lines, GetSelectedListedConstellation());
            else
                AppendMoonBoxBody(lines, GetSelectedMoonRoute());

            int bodyEnd = MoonDetailFramedLines - 1;
            PadBoxBody(lines, bodyEnd);
            if (lines.Count > bodyEnd)
                lines.RemoveRange(bodyEnd, lines.Count - bodyEnd);

            lines.Add(BuildBoxRule());
            return lines;
        }

        private void AppendMoonBoxBody(List<MoonPanelLine> lines, MoonRouteInfo route)
        {
            if (route == null)
            {
                lines.Add(BuildBoxLine(("Select a moon route.", TerminalPalette.Grey)));
                return;
            }

            AppendMoonValueRows(lines, route);
            lines.Add(BuildBoxLine());
            AppendMoonTextRows(lines, route);
            AppendMoonBoxStatus(lines, route);
        }

        /// <summary>Appends blank rows until the panel has <paramref name="count"/> lines.</summary>
        private static void PadBoxBody(List<MoonPanelLine> lines, int count)
        {
            while (lines.Count < count)
                lines.Add(BuildBoxLine());
        }

        /// <summary>
        /// The two value rows at the top of the panel, three fixed blocks each: RISK,
        /// COST, REWARD; then WEATHER, FUEL, SECURITY. Every label is Accent and every value
        /// White, except the fuel value when the ship cannot afford it, the RISK value (its tier
        /// colour) and a flagged weather (Warning). A missing value leaves its whole place
        /// empty, label included, and never moves the others.
        /// </summary>
        private void AppendMoonValueRows(List<MoonPanelLine> lines, MoonRouteInfo route)
        {
            bool current = MoonDataProvider.IsCurrentRoute(route);
            int price = Mathf.Max(0, route.Price);
            string risk = MoonDataProvider.FormatRiskForDisplay(route.Level);
            string weather = MoonDataProvider.FormatWeather(route.Level);

            string fuelIcon = null;
            string fuelValue = null;
            string fuelColor = TerminalPalette.White;
            // Nothing to pay for the moon already under the ship, so no fuel either; an
            // unresolved quote and a bill of zero are blank places too.
            if (_moonFuelShown && !current)
                TryFormatFuelValue(GetFuelQuote(route), out fuelIcon, out fuelValue, out fuelColor);

            var row1 = new List<(string Text, string Color)>(8);
            int used1 = 0;
            AppendMoonValueCell(row1, ref used1, MoonLeftBlock, "RISK", null, risk, TerminalPalette.RiskTier(risk));
            // The moon under the ship costs nothing, so its COST place is empty like any absent value.
            AppendMoonValueCell(row1, ref used1, MoonMiddleBlock, "COST", null,
                !current && price > 0 ? "$" + price : null, TerminalPalette.White);
            AppendMoonValueCell(row1, ref used1, MoonRightBlock, "REWARD", null,
                ContractEffectSummaryFit.Shorten(MoonDataProvider.GetContractRewardSummary(route), MoonRightBlock.ValueWidth, more: false),
                TerminalPalette.White);
            lines.Add(BuildBoxLine(row1.ToArray()));

            var row2 = new List<(string Text, string Color)>(8);
            int used2 = 0;
            AppendMoonValueCell(row2, ref used2, MoonLeftBlock, "WEATHER", null, weather,
                MoonDataProvider.IsFlaggedWeather(weather) ? TerminalPalette.Warning : TerminalPalette.White);
            AppendMoonValueCell(row2, ref used2, MoonMiddleBlock, "FUEL", fuelIcon, fuelValue, fuelColor);
            AppendMoonValueCell(row2, ref used2, MoonRightBlock, "SECURITY", null,
                MoonDataProvider.GetSecuritySummary(route), TerminalPalette.White);
            lines.Add(BuildBoxLine(row2.ToArray()));
        }

        /// <summary>
        /// A panel's FUEL value for <paramref name="fuel"/>: the amount behind the one-cell sprite
        /// (when installed), White, or Warning when the ship cannot afford it. False for a quote
        /// that did not resolve and for a bill of zero, whose place stays empty.
        /// </summary>
        private static bool TryFormatFuelValue(ShipFuelQuote fuel, out string icon, out string value, out string color)
        {
            icon = null;
            value = null;
            color = TerminalPalette.White;
            string amount = fuel.FuelSystemAvailable ? FormatFuelAmount(fuel.TotalFuelCost) : string.Empty;
            if (amount.Length == 0 || amount == "0")
                return false;

            string sprite = FuelTerminalSprite.Icon;
            icon = sprite == FuelTerminalSprite.IconMarkup ? sprite : null;
            value = amount;
            color = fuel.IsAffordable ? TerminalPalette.White : TerminalPalette.Warning;
            return true;
        }

        /// <summary>Pads the row with blanks up to <paramref name="column"/> (never backwards).</summary>
        private static void AppendMoonGap(List<(string Text, string Color)> parts, ref int used, int column)
        {
            if (column > used)
            {
                parts.Add((new string(' ', column - used), null));
                used = column;
            }
        }

        /// <summary>
        /// One block's cell: the Accent label at the block's label column, the value at its
        /// value column (behind the one-cell sprite <paramref name="icon"/> when given), trimmed
        /// to the block's value width. Only plain text is trimmed, never sprite markup. An
        /// absent value adds nothing at all, so its label does not show either.
        /// </summary>
        private static void AppendMoonValueCell(
            List<(string Text, string Color)> parts, ref int used, MoonValueBlock block,
            string label, string icon, string value, string color)
        {
            if (string.IsNullOrEmpty(value))
                return;

            int iconWidth = string.IsNullOrEmpty(icon) ? 0 : 1;
            string text = TerminalText.Trim(value, Mathf.Max(1, block.ValueWidth - iconWidth));
            AppendMoonGap(parts, ref used, block.LabelColumn);
            parts.Add((label, TerminalPalette.Accent));
            used += label.Length;
            AppendMoonGap(parts, ref used, block.ValueColumn);
            parts.Add((iconWidth > 0 ? icon + text : text, color));
            used += iconWidth + text.Length;
        }

        /// <summary>
        /// Routing is a two-step ENTER (preview, then confirm). The two status lines say
        /// which step you are on, and after the confirm what vanilla answered.
        /// </summary>
        private void AppendMoonBoxStatus(List<MoonPanelLine> lines, MoonRouteInfo route)
        {
            if (route.SourceConstellationLocked)
            {
                lines.Add(BuildBoxLine(
                    ("LOCKED: " + (route.LockedConstellationName ?? "Source constellation"), TerminalPalette.Warning)));
                lines.Add(BuildBoxLine(("This constellation has not been unlocked yet.", TerminalPalette.Grey)));
                return;
            }

            if (_inlineMoonResultRouteIndex == route.RouteIndex && !string.IsNullOrWhiteSpace(_lastResultText))
            {
                string color = _moonResultIsRefusal ? TerminalPalette.Warning : TerminalPalette.White;
                foreach (string wrapped in WrapForBox(_lastResultText, MoonDetailStatusLines, true))
                    lines.Add(BuildBoxLine((wrapped, color)));
                return;
            }
            if (_expandedMoonRouteIndex != route.RouteIndex)
                return;

            lines.Add(BuildBoxLine((MoonDataProvider.IsCurrentRoute(route)
                ? "CURRENT ROUTE"
                : "ENTER AGAIN TO CONFIRM ROUTE", TerminalPalette.White)));
        }

        /// <summary>
        /// The constellation panel, in the moon panel's frame. ARRIVE, COST (or LOCKED)
        /// and MOONS; then the arrival moon's WEATHER and FUEL; a blank row; its moons and
        /// LethalConstellations' info text in the eight rows the moon panel gives its brief and
        /// description; then the two status rows.
        /// </summary>
        private void AppendConstellationBoxBody(List<MoonPanelLine> lines, ConstellationsModBridge.LiveConstellation constellation)
        {
            if (constellation == null)
            {
                lines.Add(BuildBoxLine(("Select a constellation.", TerminalPalette.Grey)));
                return;
            }

            AppendConstellationValueRows(lines, constellation);
            lines.Add(BuildBoxLine());
            foreach (var row in BuildConstellationRoster(constellation))
                lines.Add(BuildLabelledBoxLine(row.Text, row.LabelLength));
            PadBoxBody(lines, MoonDetailStatusStart);

            if (string.Equals(_constellationStatusName, constellation.Name, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(_lastResultText))
            {
                string color = _moonResultIsRefusal ? TerminalPalette.Warning : TerminalPalette.White;
                foreach (string wrapped in WrapStatusForBox(_lastResultText))
                    lines.Add(BuildBoxLine((wrapped, color)));
            }
        }

        private void AppendConstellationValueRows(List<MoonPanelLine> lines, ConstellationsModBridge.LiveConstellation constellation)
        {
            // A locked constellation cannot be bought and says so in the COST place; the one the
            // ship is in costs nothing, so that place stays empty. Neither quotes fuel.
            bool routable = !constellation.IsCurrent && !constellation.IsLocked;
            var row1 = new List<(string Text, string Color)>(8);
            int used1 = 0;
            AppendMoonValueCell(row1, ref used1, MoonLeftBlock, "ARRIVE", null, ArrivalName(constellation), TerminalPalette.White);
            if (routable)
            {
                int price = ConstellationsModBridge.EffectivePrice(constellation.Price, _moonFuelOnlyTravel);
                AppendMoonValueCell(row1, ref used1, MoonMiddleBlock, "COST", null,
                    price > 0 ? "$" + price : null, TerminalPalette.White);
            }
            else if (!constellation.IsCurrent)
            {
                AppendMoonGap(row1, ref used1, MoonMiddleBlock.LabelColumn);
                row1.Add((ConstellationLockedText, TerminalPalette.Warning));
                used1 += ConstellationLockedText.Length;
            }

            AppendMoonValueCell(row1, ref used1, MoonRightBlock, "MOONS", null,
                constellation.ShownMoons.Count.ToString(CultureInfo.InvariantCulture), TerminalPalette.White);
            lines.Add(BuildBoxLine(row1.ToArray()));

            string fuelIcon = null;
            string fuelValue = null;
            string fuelColor = TerminalPalette.White;
            if (routable && _moonFuelShown)
                TryFormatFuelValue(GetLevelFuelQuote(constellation.DefaultLevelId), out fuelIcon, out fuelValue, out fuelColor);

            SelectableLevel arrival = FindLevel(constellation.DefaultLevelId);
            string weather = arrival != null ? MoonDataProvider.FormatWeather(arrival) : null;
            var row2 = new List<(string Text, string Color)>(8);
            int used2 = 0;
            AppendMoonValueCell(row2, ref used2, MoonLeftBlock, "WEATHER", null, weather,
                MoonDataProvider.IsFlaggedWeather(weather) ? TerminalPalette.Warning : TerminalPalette.White);
            AppendMoonValueCell(row2, ref used2, MoonMiddleBlock, "FUEL", fuelIcon, fuelValue, fuelColor);
            lines.Add(BuildBoxLine(row2.ToArray()));
        }

        // "MOONS: Vow, March, ..." (the moons the mod's menu lists, none when it hides them all) wrapped
        // at the panel width, then the mod's info text, after a blank row when a roster comes before it:
        // at most ConstellationBodyLines rows, the last ending in "..." when cut.
        private static List<(string Text, int LabelLength)> BuildConstellationRoster(ConstellationsModBridge.LiveConstellation constellation)
        {
            var all = new List<(string Text, int LabelLength)>();
            if (constellation.ShownMoons.Count > 0)
            {
                bool first = true;
                foreach (string line in TerminalText.Wrap(
                    ConstellationRosterLabel + " " + string.Join(", ", constellation.ShownMoons), MoonDetailBoxContentWidth))
                {
                    all.Add((line, first ? Math.Min(ConstellationRosterLabel.Length, line.Length) : 0));
                    first = false;
                }
            }

            if (!string.IsNullOrWhiteSpace(constellation.InfoText))
            {
                if (all.Count > 0)
                    all.Add((string.Empty, 0));
                foreach (string line in TerminalText.Wrap(constellation.InfoText, MoonDetailBoxContentWidth))
                    all.Add((line, 0));
            }

            return FitBoxRows(all, ConstellationBodyLines);
        }

        // The moon a constellation route lands on, for its weather; null without that level.
        private static SelectableLevel FindLevel(int levelId)
        {
            SelectableLevel[] levels = StartOfRound.Instance != null ? StartOfRound.Instance.levels : null;
            if (levels == null || levelId < 0)
                return null;

            foreach (SelectableLevel level in levels)
            {
                if (level != null && level.levelID == levelId)
                    return level;
            }

            return null;
        }

        /// <summary>
        /// The moon panel's text rows: the contract brief (what the crew has to do, up to three
        /// lines), one blank row only when there is a brief and a description and both fit in
        /// <see cref="MoonDetailTextLines"/> rows with it, then the moon description (up to five
        /// lines), then blank rows down to the status rows. Without Contracted the
        /// brief is empty and the description starts the text rows: WrapForBox would print the
        /// moon screen's "no survey notes" line for empty text.
        /// </summary>
        private void AppendMoonTextRows(List<MoonPanelLine> lines, MoonRouteInfo route)
        {
            string brief = TerminalText.SquashWhitespace(MoonDataProvider.GetContractGameplayDescription(route));
            List<string> briefRows = brief.Length == 0
                ? new List<string>()
                : WrapForBox(brief, MoonDetailContractLines, true);
            List<(string Text, int LabelLength)> descriptionRows =
                WrapDescriptionForBox(route.Level?.LevelDescription, MoonDetailDescriptionLines);

            foreach (string wrapped in briefRows)
                lines.Add(BuildBoxLine((wrapped, TerminalPalette.White)));
            if (briefRows.Count > 0 && descriptionRows.Count > 0
                && briefRows.Count + 1 + descriptionRows.Count <= MoonDetailTextLines)
            {
                lines.Add(BuildBoxLine());
            }

            foreach (var wrapped in descriptionRows)
                lines.Add(BuildLabelledBoxLine(wrapped.Text, wrapped.LabelLength));

            PadBoxBody(lines, MoonDetailStatusStart);
        }

        /// <summary>
        /// Wraps to the box's content width into at most <paramref name="maxLines"/> lines, so
        /// the caller can pack them. With <paramref name="markTruncation"/> the last line ends
        /// in an ellipsis when the text did not fit, so a cut sentence reads as cut rather than
        /// as the whole brief. Text that fits is left untouched.
        /// </summary>
        private static List<string> WrapForBox(string text, int maxLines, bool markTruncation = false)
        {
            List<string> all = TerminalText.Wrap(text, MoonDetailBoxContentWidth).ToList();
            List<string> wrapped = all.Take(maxLines).ToList();
            if (markTruncation && all.Count > maxLines && wrapped.Count > 0)
                wrapped[wrapped.Count - 1] = AppendEllipsis(wrapped[wrapped.Count - 1]);

            return wrapped;
        }

        /// <summary>
        /// The status rows' <see cref="WrapForBox"/>, counting the fuel sprite of a constellation's
        /// armed prompt as the one cell it draws: it wraps as a placeholder character and is put
        /// back afterwards.
        /// </summary>
        private static IEnumerable<string> WrapStatusForBox(string text)
        {
            const string slot = "\u0001";
            string sprite = FuelTerminalSprite.IconMarkup;
            bool hasSprite = text.IndexOf(sprite, StringComparison.Ordinal) >= 0;
            foreach (string line in WrapForBox(hasSprite ? text.Replace(sprite, slot) : text, MoonDetailStatusLines, true))
                yield return hasSprite ? line.Replace(slot, sprite) : line;
        }

        /// <summary>
        /// The moon description, wrapped like <see cref="WrapForBox"/> but one paragraph at a
        /// time and without blank paragraphs, in at most <paramref name="maxLines"/> lines. A
        /// paragraph's leading label ("POPULATION:") is reported by length so the caller can
        /// colour it; text that does not fit ends in "...".
        /// </summary>
        private static List<(string Text, int LabelLength)> WrapDescriptionForBox(string text, int maxLines)
        {
            var all = new List<(string Text, int LabelLength)>();
            foreach (string paragraph in (text ?? string.Empty).Replace("\r", string.Empty).Split('\n'))
            {
                string squashed = TerminalText.SquashWhitespace(paragraph);
                if (squashed.Length == 0)
                    continue;

                bool first = true;
                foreach (string line in TerminalText.Wrap(squashed, MoonDetailBoxContentWidth))
                {
                    // The label is read off the wrapped line itself, so it can never be longer than that line.
                    all.Add((line, first ? MoonDescriptionLabel.Match(line).Length : 0));
                    first = false;
                }
            }

            if (all.Count == 0)
            {
                // Nothing to say: the moon screen's "no survey notes" line.
                foreach (string line in TerminalText.Wrap(null, MoonDetailBoxContentWidth))
                    all.Add((line, 0));
            }

            return FitBoxRows(all, maxLines);
        }

        // At most maxLines rows: the first ones, the last ending in "..." when rows were cut.
        private static List<(string Text, int LabelLength)> FitBoxRows(List<(string Text, int LabelLength)> all, int maxLines)
        {
            var wrapped = all.Take(maxLines).ToList();
            if (all.Count > maxLines && wrapped.Count > 0)
            {
                string last = AppendEllipsis(wrapped[wrapped.Count - 1].Text);
                wrapped[wrapped.Count - 1] = (last, Math.Min(wrapped[wrapped.Count - 1].LabelLength, last.Length));
            }

            return wrapped;
        }

        // A body row whose first LabelLength characters are a label: Accent, the rest White.
        private static MoonPanelLine BuildLabelledBoxLine(string text, int labelLength)
        {
            return labelLength > 0
                ? BuildBoxLine(
                    (text.Substring(0, labelLength), TerminalPalette.Accent),
                    (text.Substring(labelLength), TerminalPalette.White))
                : BuildBoxLine((text, TerminalPalette.White));
        }

        /// <summary>Appends "..." to a box line, freeing room for it if needed.</summary>
        private static string AppendEllipsis(string line, int width = MoonDetailBoxContentWidth)
        {
            string body = (line ?? string.Empty).TrimEnd();
            if (body.Length + 3 > width)
                body = body.Substring(0, Mathf.Max(0, width - 3)).TrimEnd();

            return body + "...";
        }

        /// <summary>
        /// Trims a box title so the right-aligned <paramref name="trailing"/> group
        /// always fits, leaving at least one space between the two.
        /// </summary>
        private static string TrimTitleForBox(string title, string trailing)
        {
            int room = Mathf.Max(1, MoonDetailBoxContentWidth - (trailing?.Length ?? 0) - 1);
            return TerminalText.Trim(title ?? string.Empty, room);
        }

        private static string BuildBoxGap(int consumed, string trailing)
        {
            return new string(' ', Mathf.Max(1, MoonDetailBoxContentWidth - consumed - (trailing?.Length ?? 0)));
        }

        private static MoonPanelLine BuildBoxRule()
        {
            // A full-width rule, not a boxed corner: dropping the side borders is what
            // gives the detail zone the four extra columns the header line needs.
            return new MoonPanelLine(
                TerminalPalette.ChromeText(TerminalGlyphs.Rule(MoonDetailBoxWidth)),
                MoonPanelLineTone.Raw);
        }

        /// <summary>
        /// Builds one bordered row. Padding is measured on the plain text before any
        /// colour markup is applied, so per-segment colouring cannot break alignment.
        /// </summary>
        private static MoonPanelLine BuildBoxLine(params (string Text, string Color)[] parts)
        {
            var body = new StringBuilder();
            int used = 0;
            foreach ((string Text, string Color) part in parts ?? Array.Empty<(string, string)>())
            {
                if (string.IsNullOrEmpty(part.Text))
                    continue;

                int room = MoonDetailBoxContentWidth - used;
                if (room <= 0)
                    break;

                int visible = TerminalFuelSprite.VisibleLength(part.Text);
                string text = visible > room ? TerminalFuelSprite.PadRightVisible(part.Text, room) : part.Text;
                body.Append(TerminalPalette.Colorize(text, part.Color));
                used += Math.Min(visible, room);
            }

            return new MoonPanelLine(
                new string(' ', MoonDetailIndentWidth)
                    + body
                    + new string(' ', Mathf.Max(0, MoonDetailBoxContentWidth - used)),
                MoonPanelLineTone.Raw);
        }

        private static string PadPanelText(string content, int width)
        {
            int contentWidth = Mathf.Max(1, width);
            return TerminalFuelSprite.PadRightVisible(content ?? string.Empty, contentWidth);
        }

        private static string ColorMoonPanelLine(MoonPanelLine line)
        {
            // Chrome recedes: panel titles, column labels and rules are scaffolding, so
            // white can stay reserved for "what am I pointed at".
            return line.Tone == MoonPanelLineTone.Raw
                ? line.Text
                : TerminalPalette.Colorize(line.Text, ToneColor(line.Tone));
        }

        /// <summary>One gate-priced quote per route per page draw (or route attempt).</summary>
        private ShipFuelQuote GetFuelQuote(MoonRouteInfo route)
        {
            if (route == null)
                return default;

            if (!_fuelQuotes.TryGetValue(route.RouteIndex, out ShipFuelQuote quote))
            {
                quote = MoonDataProvider.GetRouteFuelQuote(route);
                _fuelQuotes[route.RouteIndex] = quote;
            }

            return quote;
        }

        /// <summary>
        /// The gate's quote for a LethalConstellations route, by the level id of the
        /// moon it lands on - what the host checks and reserves for that route. Cached with the
        /// moon routes' quotes, whose route index is the same level id.
        /// </summary>
        private ShipFuelQuote GetLevelFuelQuote(int levelId)
        {
            if (levelId < 0)
                return default;

            if (!_fuelQuotes.TryGetValue(levelId, out ShipFuelQuote quote))
            {
                quote = _levelFuelQuoteSource != null
                    ? _levelFuelQuoteSource(levelId)
                    : MoonDataProvider.GetLevelFuelQuote(levelId);
                _fuelQuotes[levelId] = quote;
            }

            return quote;
        }

        private static string FormatFuelAmount(float value)
        {
            return Mathf.Max(0f, value).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string FormatRiskCell(MoonRouteInfo route, bool colorize, int width)
        {
            string fullRisk = MoonDataProvider.FormatRiskForDisplay(route?.Level);
            string risk = TerminalText.Trim(fullRisk, width);
            string padding = new string(' ', Mathf.Max(0, width - TerminalFuelSprite.VisibleLength(risk)));
            string body = colorize && risk.Length > 0 ? TerminalPalette.Colorize(risk, TerminalPalette.RiskTier(fullRisk)) : risk;

            return body + padding;
        }
    }
}
