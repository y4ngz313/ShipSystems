using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Fuel;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed partial class TerminalSession
    {
        private enum View
        {
            Home,
            Moons,
            Store,
            ShipUpgrades,
            Other,
        }

        // Written before vanilla OnSubmit runs, so the suffix vanilla parses is exactly the command.
        internal const string VanillaSubmitPrefix = "\n> ";
        private const int ResponseNoteMaxLines = 4;
        // A word no page or vanilla list reserves; see PassesCommandFilters.
        private const string FilterProbeWord = "y4ngz-filter-probe";

        /// <summary>
        /// Rows the stock terminal window shows at ShipSystems typography, used until the live
        /// window is measured. Offline read of level3: 3270-Regular SDF (face line height 98.1, point
        /// size 90, scale 1, ascent 72, descent -18) at font size 15.6 x 0.82 = 12.792 with line
        /// spacing 0 - 8 = -8, so one row is (98.1 / 90 - 0.08) x 12.792 = 12.920 high and the first
        /// row's glyph extent is (72 + 18) / 90 x 12.792 = 12.792. The input field adds 13 of insets
        /// (7 top, 6 bottom) and scrolls inside a 416.8 high ScrollRect viewport: 31 rows need
        /// 30 x 12.920 + 12.792 + 13 = 413.4 and fit; 32 rows need 426.3 and would scroll.
        /// </summary>
        internal const int FixtureScreenRows = 31;

        /// <summary>Minimum blank rows between the page's last line and the prompt.</summary>
        internal const int PromptGapRows = 1;

        /// <summary>Rows of the one-line [TAB] hint, or the typed bar, every page but Home ends on.</summary>
        internal const int TabHintRows = 1;

        /// <summary>Rows of Home's box: top rule, interior, bottom rule.</summary>
        internal const int HomeBoxRows = 3;

        /// <summary>One row of the fixture font (see <see cref="FixtureScreenRows"/>): 98.1 / 90 - 0.08 = 1.01 em.</summary>
        internal static readonly float FixtureRowPitchEm = RowPitchEm(98.1f, 90f, 1f, -8f, 0f);

        // Lines Home's frame always adds around its list: blank, title, blank, the blank
        // after the list and the key-hint footer.
        private const int HomeListFixedRows = 5;
        // Lines OTHER's frame always adds around its list: blank, title, blank and the blank after it.
        private const int OtherListFixedRows = 4;

        internal static TerminalSession Active { get; private set; }

        private readonly Terminal _terminal;
        private List<MenuRow> _rows = new List<MenuRow>();

        private View _view = View.Home;
        private int _selected;
        private int _top;
        private string _lastResultText;
        private bool _rendering;
        private bool _terminalTextStyleCaptured;
        private TerminalTypography _typography = new TerminalTypography();
        private bool _originalTerminalRichText;
        private TMP_SpriteAsset _originalTerminalSpriteAsset;
        private Vector4 _originalTerminalMargin;
        // Resolved once per session open from the terminal's keywords and the external apps.
        private TerminalKeywordCatalog _catalogue;
        private readonly List<MenuRow> _homeRows = new List<MenuRow>();
        private readonly List<MenuRow> _otherRows = new List<MenuRow>();
        // Vanilla's own moons/store page nodes: a typed "moons" or "store" opens our page instead.
        private TerminalNode _moonsNode;
        private TerminalNode _storeNode;
        // Frame cache: Render() rebuilds the body; bar edits and undoing foreign text writes
        // redraw from it.
        private string _frameBody;
        private string _noteBlock;
        private TerminalHeaderStatus _header;
        // Body and notes pinned above the prompt (see PinPrompt): every page but Home includes its
        // gap rows here; Home's gap sits in its prompt block, after the footer.
        private string _screenHead;
        private int _homeGapRows;
        private string _menuPrompt;
        // Live window rows and row pitch, refreshed on every style apply; 0 until measured, then
        // ScreenRows and ScreenRowPitchEm fall back to the fixture.
        private int _screenRows;
        private float _rowPitchEm;
        // The ScrollRect the screen text scrolls in, resolved once per session.
        private ScrollRect _screenScroll;
        private bool _screenScrollResolved;
        private List<string> _responseNote = new List<string>(ResponseNoteMaxLines);
        // Vanilla's page text while the bar is typed under it.
        private string _vanillaBackdrop;
        private readonly int _vanillaCaretWidth;
        private readonly float _vanillaCaretBlinkRate;
        // Idle presenter only: its last write as the screen stores it (the foreign-write check).
        private string _idleText;

        private TerminalSession(Terminal terminal)
        {
            _terminal = terminal;
            _vanillaCaretWidth = terminal.screenText.caretWidth;
            _vanillaCaretBlinkRate = terminal.screenText.caretBlinkRate;
        }

        internal bool IsActive { get; private set; }
        internal bool IsRendering => _rendering;

        /// <summary>
        /// The home view: Escape there quits and Backspace does nothing. No other view is a root,
        /// so Back never quits.
        /// </summary>
        internal bool IsAtRoot => _view == View.Home;

        /// <summary>
        /// The last command this session submitted was one of LethalConstellations'
        /// words, sent to vanilla as <c>moons</c> so our MOONS page opens instead of the mod's
        /// menu, and Home has not been shown since. The MOONS page reads it to open on the
        /// constellation list.
        /// </summary>
        internal bool MoonsOpenedByConstellationWord { get; private set; }

        /// <summary>
        /// Opens the home menu for a terminal the input driver has just moved to Menu. The keyword
        /// catalogue, the home rows and the own-page nodes are resolved here, once per open.
        /// </summary>
        internal static void Open(Terminal terminal)
        {
            Active = new TerminalSession(terminal);
            Active.IsActive = true;
            Active._header = TerminalHeaderStatus.Read(terminal);
            Active.SubscribeRefitResults();
            Active.BuildCatalogue();
            Active.OpenHome();
        }

        /// <summary>
        /// Drops the session and hands the screen's text style back to vanilla. Safe on a destroyed
        /// terminal (leaving the game): the session is forgotten first and the style restore only
        /// touches a screen that still exists.
        /// </summary>
        internal static void Clear()
        {
            TerminalSession session = Active;
            if (session == null)
                return;

            Active = null;
            session.IsActive = false;
            session.UnsubscribeRefitResults();
            session.ClearSubmitResultClaim();
            session.RestoreTerminalTextStyle();
            session.RestoreVanillaCaret();
            TerminalCreditsReadout.Restore();
        }

        /// <summary>
        /// A presenter that draws the custom home as the idle screen of a terminal nobody
        /// uses (see <see cref="TerminalIdlePresentation"/>). It is never <see cref="Active"/> and
        /// <see cref="IsActive"/> stays false, so every in-use path (<see cref="Render"/>,
        /// <see cref="RefreshHeader"/>, the hooks) ignores it; it subscribes to nothing and never
        /// touches the input machine.
        /// </summary>
        internal static TerminalSession CreateIdlePresenter(Terminal terminal)
        {
            if (terminal == null || terminal.screenText == null)
                throw new InvalidOperationException("the terminal has no screen text");

            return new TerminalSession(terminal);
        }

        /// <summary>This session or presenter draws on <paramref name="terminal"/>.</summary>
        internal bool Presents(Terminal terminal)
        {
            return ReferenceEquals(_terminal, terminal);
        }

        /// <summary>The credits and fuel the frame last drew.</summary>
        internal TerminalHeaderStatus Header => _header;

        /// <summary>The idle presenter's last write as the screen stores it; null before the first draw.</summary>
        internal string IdleText => _idleText;

        /// <summary>
        /// Draws what a session open shows first (Home, first row selected, top of the list) with
        /// <paramref name="status"/> in the header. The catalogue and home rows are rebuilt, since
        /// keywords and apps may register after the last draw. The screen colour and vanilla node
        /// media are handled as a session open does them. The text is written in vanilla's shape
        /// (<c>currentText</c> the same text, <c>textAdded</c> 0) while <see cref="IsRendering"/> keeps
        /// vanilla <c>TextChanged</c> away from it. Nobody is at the terminal, so focus, selection,
        /// <c>interactable</c> and the caret are left alone: activating the field would take the
        /// player's keyboard input.
        /// </summary>
        internal void DrawIdle(TerminalHeaderStatus status)
        {
            TerminalInputDriver.ClearVanillaMedia(_terminal);
            TerminalInputDriver.CaptureScreenColour(_terminal);
            _header = status;
            BuildCatalogue();
            ResetToHome();
            _frameBody = null;
            _noteBlock = null;
            ApplyViewTextStyle();
            // Again on every idle draw, not just at the capture: the capture outlives foreign idle
            // writes, and this frame's header icon must resolve whatever they did to the asset.
            FuelTerminalSprite.Install(_terminal);
            ApplyScreenMargin(null);
            string text = BuildScreenText(null);
            try
            {
                _rendering = true;
                _terminal.screenText.text = text;
                _terminal.currentText = _terminal.screenText.text;
                _terminal.textAdded = 0;
                _idleText = _terminal.currentText;
            }
            finally
            {
                _rendering = false;
            }
        }

        /// <summary>
        /// Hands vanilla's text style back; the idle text stays until the new owner writes. Safe on a
        /// destroyed terminal. Vanilla's credits numeral is <see cref="TerminalIdleOwnership"/>'s.
        /// </summary>
        internal void ReleaseIdle()
        {
            _idleText = null;
            RestoreTerminalTextStyle();
        }

        /// <summary>
        /// Enter on the selected row. Our own pages open here and return null; a keyword row
        /// returns the exact text the input driver submits through vanilla.
        /// </summary>
        internal string OpenSelected()
        {
            ClearResponseNote();
            CoerceSelection();
            if (_view == View.Moons)
            {
                SubmitMoonMenuSelection();
                Render();
                return null;
            }

            if (IsLedgerView)
            {
                string command = OpenLedgerSelection();
                Render();
                return command;
            }

            if (_rows != null && _selected >= 0 && _selected < _rows.Count && _rows[_selected].Enabled)
            {
                MenuRow row = _rows[_selected];
                if (row.Payload is string word)
                    return word;

                row.Action?.Invoke();
            }

            Render();
            return null;
        }

        /// <summary>
        /// True for vanilla's moons or store page node, or the vanilla-terminal upgrade list,
        /// which our own page replaces.
        /// </summary>
        internal bool IsOwnPageNode(TerminalNode node)
        {
            return node != null && (node == _moonsNode || node == _storeNode || VanillaUpgradesCommand.IsPageNode(node));
        }

        /// <summary>
        /// Opens our page in place of vanilla's moons or store node or the upgrade list, or hands a
        /// page's own submit result to the claim that page armed.
        /// </summary>
        internal void OpenOwnPageFor(TerminalNode node)
        {
            if (HasSubmitResultClaim)
            {
                ResolveSubmitResultClaim(node);
                return;
            }

            ClearResponseNote();
            if (node == _moonsNode)
                OpenMoons();
            else if (VanillaUpgradesCommand.IsPageNode(node))
                OpenShipUpgrades();
            else
                OpenStore();
        }

        // A page's own vanilla submits (a purchase, its confirm or deny): the page queues the text,
        // the input driver submits it through vanilla OnSubmit, and the node vanilla lands on comes
        // back to the page instead of the generic handoff, a confirmation node included.
        private string _queuedSubmitText;
        private Action<TerminalNode> _queuedSubmitResult;
        private Action<TerminalNode> _submitResultClaim;
        private bool _submitResultClaimArmed;

        /// <summary>
        /// Queues text for vanilla OnSubmit on behalf of a page row or view: from a row's Action
        /// during Enter, or from <see cref="Back"/> during Escape or Backspace. A later queue replaces
        /// an earlier one. <paramref name="onResult"/> (may be null) receives the node vanilla lands
        /// on after that submit (a confirmation, result or denial node; null if none); the frame is
        /// redrawn after it, so it only has to set the view.
        /// </summary>
        internal void QueueVanillaSubmit(string text, Action<TerminalNode> onResult)
        {
            _queuedSubmitText = text;
            _queuedSubmitResult = onResult;
        }

        /// <summary>Driver side: takes the queued text and arms its result claim. False when nothing is queued.</summary>
        internal bool TryTakeQueuedSubmit(out string text)
        {
            text = _queuedSubmitText;
            Action<TerminalNode> onResult = _queuedSubmitResult;
            _queuedSubmitText = null;
            _queuedSubmitResult = null;
            if (string.IsNullOrEmpty(text))
            {
                text = null;
                return false;
            }

            _submitResultClaim = onResult;
            _submitResultClaimArmed = true;
            return true;
        }

        /// <summary>True while a taken submit's result claim waits for vanilla's answer.</summary>
        internal bool HasSubmitResultClaim => _submitResultClaimArmed;

        /// <summary>
        /// Invokes and clears the claim with the node vanilla landed on, then redraws the frame. The
        /// driver calls this from the RenderedPage path, through <see cref="OpenOwnPageFor"/>.
        /// </summary>
        internal void ResolveSubmitResultClaim(TerminalNode node)
        {
            if (!_submitResultClaimArmed)
                return;

            Action<TerminalNode> onResult = _submitResultClaim;
            _submitResultClaim = null;
            _submitResultClaimArmed = false;
            ClearResponseNote();
            try
            {
                onResult?.Invoke(node);
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Terminal] Page submit result failed: {e.Message}");
            }

            Render();
        }

        /// <summary>
        /// Forgets a queued submit and an armed claim without invoking it: the session ended, an
        /// external app took the submit, or the submit never reached vanilla or never resolved.
        /// </summary>
        internal void ClearSubmitResultClaim()
        {
            _queuedSubmitText = null;
            _queuedSubmitResult = null;
            _submitResultClaim = null;
            _submitResultClaimArmed = false;
        }

        /// <summary>
        /// Keeps vanilla's short answer (a node that does not clear the screen) above the last
        /// line of the menu: the text trimmed, its last few non-blank lines.
        /// </summary>
        internal void SetResponseNote(string vanillaText)
        {
            if (_responseNote == null)
                _responseNote = new List<string>(ResponseNoteMaxLines);
            _responseNote.Clear();
            _noteBlock = null;
            if (string.IsNullOrWhiteSpace(vanillaText))
                return;

            string[] lines = vanillaText.Trim().Split('\n');
            for (int i = lines.Length - 1; i >= 0 && _responseNote.Count < ResponseNoteMaxLines; i--)
            {
                string line = lines[i].TrimEnd();
                if (line.Length > 0)
                    _responseNote.Insert(0, line);
            }
        }

        private void ClearResponseNote()
        {
            if (_responseNote == null || _responseNote.Count == 0)
                return;

            _responseNote.Clear();
            _noteBlock = null;
        }

        /// <summary>Remembers vanilla's page as the backdrop the bar is typed under.</summary>
        internal void CaptureVanillaBackdrop()
        {
            _vanillaBackdrop = _terminal != null && _terminal.screenText != null
                ? _terminal.screenText.text
                : string.Empty;
        }

        /// <summary>
        /// Writes the shape vanilla's parser expects before OnSubmit runs: <c>"\n> " + command</c>
        /// with <c>textAdded</c> the command's length, so ParsePlayerSentence (Terminal.cs:1067-1070)
        /// and every mod reading the same suffix see exactly the command. A moons-page alias
        /// (a LethalConstellations command) is written as <c>moons</c> instead, so vanilla
        /// lands on its moons node and our MOONS page opens; the mod's own menu never runs.
        /// </summary>
        internal void WriteVanillaSubmit(string command)
        {
            ClearResponseNote();
            RestoreTerminalTextStyle();
            MoonsOpenedByConstellationWord = TerminalKeywordClassifier.IsMoonsPageAlias(command);
            if (MoonsOpenedByConstellationWord)
                command = TerminalKeywordClassifier.MoonsWord;
            if (_terminal == null || _terminal.screenText == null)
                return;

            ApplyTerminalText(VanillaSubmitPrefix + command, command.Length);
        }

        /// <summary>
        /// Copies vanilla's keyword facts (plus external app commands and whether Contracted
        /// publishes assignments) into the classifier, which owns every row and OTHER rule.
        /// </summary>
        private void BuildCatalogue()
        {
            TerminalNodesList nodes = _terminal != null ? _terminal.terminalNodes : null;
            TerminalKeyword[] keywords = nodes != null ? nodes.allKeywords : null;
            var infos = new List<TerminalKeywordInfo>(keywords != null ? keywords.Length : 0);
            if (keywords != null)
            {
                var nouns = new HashSet<TerminalKeyword>();
                for (int i = 0; i < keywords.Length; i++)
                {
                    TerminalKeyword verb = keywords[i];
                    if (verb == null || !verb.isVerb || verb.compatibleNouns == null)
                        continue;

                    for (int j = 0; j < verb.compatibleNouns.Length; j++)
                    {
                        CompatibleNoun option = verb.compatibleNouns[j];
                        if (option != null && option.noun != null)
                            nouns.Add(option.noun);
                    }
                }

                for (int i = 0; i < keywords.Length; i++)
                {
                    TerminalKeyword keyword = keywords[i];
                    if (keyword == null)
                        continue;

                    infos.Add(new TerminalKeywordInfo(
                        keyword.word,
                        keyword.isVerb,
                        keyword.defaultVerb != null,
                        nouns.Contains(keyword),
                        keyword.specialKeywordResult != null,
                        keyword.accessTerminalObjects));

                    if (keyword.isVerb || keyword.specialKeywordResult == null)
                        continue;

                    if (_moonsNode == null && string.Equals(keyword.word, "moons", StringComparison.OrdinalIgnoreCase))
                        _moonsNode = keyword.specialKeywordResult;
                    else if (_storeNode == null && string.Equals(keyword.word, "store", StringComparison.OrdinalIgnoreCase))
                        _storeNode = keyword.specialKeywordResult;
                }
            }

            var externalCommands = new List<string>();
            ExternalTerminalApps.Commands(externalCommands);
            bool contractsPublished = Y4NGZCore.Modules.ModuleCapabilityRegistry.TryGet(
                Y4NGZCore.Modules.ModuleCapabilities.MoonAssignments,
                out Y4NGZCore.Modules.Objectives.IMoonAssignmentDirectory _);
            Layout.ConstellationsModBridge.PublishCommandWords();
            _catalogue = TerminalKeywordClassifier.Classify(infos, externalCommands, contractsPublished);
            BuildHomeRows();

            if (ShipSystemsBootstrap.VerboseLogging?.Value == true)
                LogCatalogue(infos);
        }

        /// <summary>
        /// Verbose only: the OTHER list, and every vanilla-list word that the classifier's
        /// verb/noun/code filters would have admitted, so the vanilla list can be checked in game.
        /// </summary>
        private void LogCatalogue(List<TerminalKeywordInfo> infos)
        {
            var dropped = new List<string>();
            for (int i = 0; i < infos.Count; i++)
            {
                if (IsVanillaWord(infos[i].Word) && PassesCommandFilters(infos[i]))
                    dropped.Add(infos[i].Word);
            }

            IReadOnlyList<string> other = _catalogue.Other;
            TerminalBootstrap.Log?.LogInfo("[Terminal] OTHER: "
                + (other.Count > 0 ? string.Join(", ", other) : "none")
                + "; dropped as vanilla words: "
                + (dropped.Count > 0 ? string.Join(", ", dropped) : "none") + ".");
        }

        private static bool IsVanillaWord(string word)
        {
            if (string.IsNullOrWhiteSpace(word))
                return false;

            string trimmed = word.Trim();
            string[] vanillaWords = TerminalKeywordClassifier.VanillaWords;
            for (int i = 0; i < vanillaWords.Length; i++)
            {
                if (string.Equals(trimmed, vanillaWords[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Asks the classifier itself whether these parser roles would reach OTHER, by classifying
        /// them under a word no list reserves, so the filter rule stays in one place.
        /// </summary>
        private static bool PassesCommandFilters(TerminalKeywordInfo info)
        {
            var probe = new[]
            {
                new TerminalKeywordInfo(FilterProbeWord, info.IsVerb, info.HasDefaultVerb,
                    info.IsCompatibleNoun, info.HasResult, info.AccessesTerminalObject),
            };
            return TerminalKeywordClassifier.Classify(probe, Array.Empty<string>(), false).Other.Count == 1;
        }

        private void BuildHomeRows()
        {
            _homeRows.Clear();
            AddPageRow(TerminalMenuPage.Moons, "MOONS", OpenMoons);
            AddPageRow(TerminalMenuPage.ShipUpgrades, "SHIP UPGRADES", OpenShipUpgrades);
            AddPageRow(TerminalMenuPage.Store, "STORE", OpenStore);
            AddKeywordRow(TerminalMenuPage.Contracts, "CONTRACTS");
            AddKeywordRow(TerminalMenuPage.Bestiary, "BESTIARY");
            AddKeywordRow(TerminalMenuPage.Storage, "STORAGE");
            AddKeywordRow(TerminalMenuPage.Scan, "SCAN");
            AddKeywordRow(TerminalMenuPage.ViewMonitor, "VIEW MONITOR");
            AddKeywordRow(TerminalMenuPage.Logs, "LOGS");
            AddPageRow(TerminalMenuPage.Other, "OTHER", OpenOther);

            _otherRows.Clear();
            IReadOnlyList<string> other = _catalogue.Other;
            for (int i = 0; i < other.Count; i++)
                _otherRows.Add(new MenuRow(other[i].ToUpperInvariant(), accent: true, payload: other[i]));
            _otherRows.Add(new MenuRow("BACK", OpenHome));
        }

        private void AddPageRow(TerminalMenuPage page, string label, Action open)
        {
            if (_catalogue.Has(page))
                _homeRows.Add(new MenuRow(label, open, accent: true));
        }

        private void AddKeywordRow(TerminalMenuPage page, string label)
        {
            string word = _catalogue.SubmitWord(page);
            if (word != null)
                _homeRows.Add(new MenuRow(label, accent: true, payload: word));
        }

        private void OpenHome()
        {
            ResetToHome();
            Render();
        }

        /// <summary>Home, its first row selected, scrolled to the top: what an open shows first.</summary>
        private void ResetToHome()
        {
            _confirmRefitId = null;
            _purchaseConfirmPending = false;
            ClearLedgerResult();
            MoonsOpenedByConstellationWord = false;
            _view = View.Home;
            _selected = 0;
            _top = 0;
            if (_rows == null)
                _rows = new List<MenuRow>();
            _rows.Clear();
            if (_homeRows != null)
                _rows.AddRange(_homeRows);
        }

        private void OpenOther()
        {
            _view = View.Other;
            _selected = 0;
            _top = 0;
            _rows.Clear();
            _rows.AddRange(_otherRows);
            Render();
        }

        /// <summary>Back one level. Never quits: Escape at the root quits through the input machine.</summary>
        internal void Back()
        {
            ClearResponseNote();
            if (IsLedgerView)
            {
                if (_purchaseConfirmPending)
                    AnswerPendingPurchase(confirm: false);
                else if (_confirmRefitId.HasValue)
                    _confirmRefitId = null;
                else if (!CollapseRefitDetail())
                    OpenHome();
                Render();
                return;
            }

            switch (_view)
            {
                case View.Home:
                    return;
                case View.Other:
                    OpenHome();
                    return;
                case View.Moons:
                    // The first ESC clears what the status rows show, like a vanilla result: an armed
                    // route, a refusal, a constellation's prompt or result.
                    if (ClearMoonStatusOnBack())
                    {
                        Render();
                        return;
                    }

                    OpenHome();
                    return;
            }
        }

        internal void MoveSelection(int direction)
        {
            if (IsLedgerView && IsLedgerConfirmationPending)
                return;

            if (_view == View.Moons)
            {
                MoveMoonMenuSelection(direction);
                Render();
                return;
            }

            if (_rows == null || _rows.Count == 0)
                return;

            int index = _selected;
            for (int i = 0; i < _rows.Count; i++)
            {
                index = (index + direction + _rows.Count) % _rows.Count;
                if (_rows[index].Enabled)
                {
                    if (IsLedgerView && _selected != index)
                        ClearLedgerResult();
                    _selected = index;
                    EnsureSelectionVisible();
                    Render();
                    return;
                }
            }
        }

        /// <summary>Left/right switches the MOONS page's lists; other pages have no horizontal paging.</summary>
        internal void SwitchPanel(int direction)
        {
            if (_view == View.Moons)
            {
                SwitchMoonMenuFocus(direction);
                Render();
            }
        }

        private void CoerceSelection()
        {
            if (_view == View.Moons)
            {
                CoerceMoonMasterDetailSelection();
                return;
            }

            if (_rows == null || _rows.Count == 0)
            {
                _selected = 0;
                _top = 0;
                return;
            }

            _selected = Mathf.Clamp(_selected, 0, _rows.Count - 1);
            if (_rows[_selected].Enabled)
            {
                EnsureSelectionVisible();
                return;
            }

            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Enabled)
                {
                    _selected = i;
                    EnsureSelectionVisible();
                    return;
                }
            }

            _selected = 0;
            _top = 0;
        }

        private void EnsureSelectionVisible()
        {
            if (IsLedgerView)
            {
                _top = MoonListWindow.Follow(_top, _selected, _rows.Count, LedgerVisibleRows);
                return;
            }

            int visible = ListVisibleRows;
            if (_selected < _top)
                _top = _selected;
            if (_selected >= _top + visible)
                _top = _selected - visible + 1;
            _top = Mathf.Clamp(_top, 0, Mathf.Max(0, _rows.Count - visible));
        }

        /// <summary>Rows the terminal window shows: the live measurement, else <see cref="FixtureScreenRows"/>.</summary>
        internal int ScreenRows => _screenRows > 0 ? _screenRows : FixtureScreenRows;

        /// <summary>
        /// Rows a non-Home page body may use, its key-hint footer included: the window less the gap
        /// and the [TAB] hint (29 on the fixture).
        /// </summary>
        internal int PageRowBudget => ScreenRows - PromptGapRows - TabHintRows;

        /// <summary>
        /// Rows Home's frame body, response note and key-hint footer may use: the window less the gap
        /// and the box (27 on the fixture).
        /// </summary>
        private int HomeRowBudget => ScreenRows - PromptGapRows - HomeBoxRows;

        /// <summary>One natural row of the live font in em (see <see cref="RowPitchEm"/>); the fixture pitch until measured.</summary>
        internal float ScreenRowPitchEm => _rowPitchEm > 0f ? _rowPitchEm : FixtureRowPitchEm;

        /// <summary>
        /// The extra bottom margin a screen needs: one natural row below the caret line while Home's
        /// box is typed, where the box draws its bottom rule, so the text's preferred height and the
        /// input field's clip reach that row (see <see cref="BuildHomePromptBlock"/>); else 0.
        /// </summary>
        internal float TypedBoxMargin(string typedBar, float fontSize)
        {
            return typedBar != null && _view == View.Home ? ScreenRowPitchEm * fontSize : 0f;
        }

        /// <summary>
        /// The Home and OTHER list window, shared by <see cref="AppendRows"/> and
        /// <see cref="EnsureSelectionVisible"/>. Room is the view's row budget less the lines its
        /// frame always adds and the response note. Every row shows when they fit both the config's
        /// Visible Rows and the room; otherwise the window is the smaller of the config and the room
        /// less both scroll lines, at least one row.
        /// </summary>
        private int ListVisibleRows
        {
            get
            {
                int count = _rows != null ? _rows.Count : 0;
                int config = Mathf.Max(1, ShipSystemsBootstrap.TerminalVisibleRows?.Value ?? 14);
                int notes = _responseNote != null ? _responseNote.Count : 0;
                int room = (_view == View.Home ? HomeRowBudget - HomeListFixedRows : PageRowBudget - OtherListFixedRows) - notes;
                if (count <= config && count <= room)
                    return Mathf.Max(1, count);
                return Mathf.Max(1, Mathf.Min(config, room - 2));
            }
        }

        private void ApplyViewTextStyle()
        {
            if (_terminal == null || _terminal.screenText == null)
                return;
            TMP_Text textComponent = _terminal.screenText.textComponent;
            if (textComponent == null)
                return;
            bool capturing = !_terminalTextStyleCaptured;
            CaptureTerminalTextStyle(textComponent);
            // Every view's header can carry the ship_fuel icon, so the sprite must resolve on this
            // text before the first frame. Installed after the capture, so a restore still hands back
            // the asset the screen had; once per capture keeps Install, which retries its build on
            // every call while the sprite shader is missing, off the per-keystroke path.
            if (capturing)
                FuelTerminalSprite.Install(_terminal);
            if (_typography == null)
                _typography = new TerminalTypography();
            if (_typography.TryApply(textComponent.fontSize, textComponent.lineSpacing, out float size, out float spacing))
            {
                textComponent.fontSize = size;
                textComponent.lineSpacing = spacing;
            }
            textComponent.richText = true;
            TerminalGlyphs.Probe(textComponent);
            MeasureScreen(textComponent);
            if (_view == View.Moons)
                ApplyMoonMenuTextStyle();
        }

        /// <summary>
        /// Refreshes the row pitch and the window's row count from the live font and spacing, the
        /// vanilla margins and the ScrollRect viewport; face metrics default to 1 em without a font.
        /// The live bottom margin is the session's while the style is captured
        /// (<see cref="TypedBoxMargin"/>), so a typed frame never changes the count. Without a
        /// ScrollRect or a font, or without a whole row, the count stays unmeasured
        /// (<see cref="FixtureScreenRows"/>). A changed count drops the frame cache, so the list
        /// windows and the gap are rebuilt for it.
        /// </summary>
        private void MeasureScreen(TMP_Text textComponent)
        {
            TMP_FontAsset font = textComponent.font;
            int rows = 0;
            if (font == null)
            {
                _rowPitchEm = RowPitchEm(0f, 0f, 0f, textComponent.lineSpacing, textComponent.paragraphSpacing);
            }
            else
            {
                var face = font.faceInfo;
                _rowPitchEm = RowPitchEm(face.lineHeight, face.pointSize, face.scale, textComponent.lineSpacing, textComponent.paragraphSpacing);
                RectTransform window = ScreenWindow();
                if (window != null)
                {
                    rows = ScreenRowsFor(window.rect.height, ScreenFieldInsets(), _originalTerminalMargin.y, _originalTerminalMargin.w,
                        textComponent.fontSize, _rowPitchEm, FaceExtentEm(face.ascentLine, face.descentLine, face.pointSize, face.scale));
                }
            }

            rows = Mathf.Max(0, rows);
            if (rows == _screenRows)
                return;

            _screenRows = rows;
            _frameBody = null;
        }

        /// <summary>
        /// The visible window: the viewport of the ScrollRect the screen text scrolls in, else that
        /// ScrollRect's own rect; null without one. The screen text's own rect is content-sized, so it
        /// is never the window.
        /// </summary>
        private RectTransform ScreenWindow()
        {
            if (!_screenScrollResolved)
            {
                _screenScroll = _terminal.screenText.GetComponentInParent<ScrollRect>();
                _screenScrollResolved = true;
            }

            if (_screenScroll == null)
                return null;
            return _screenScroll.viewport != null ? _screenScroll.viewport : _screenScroll.transform as RectTransform;
        }

        /// <summary>
        /// The input field's height around its text area (7 top and 6 bottom in vanilla), never
        /// negative; 0 without a text viewport.
        /// </summary>
        private float ScreenFieldInsets()
        {
            TMP_InputField field = _terminal.screenText;
            RectTransform textViewport = field.textViewport;
            RectTransform fieldRect = field.transform as RectTransform;
            if (textViewport == null || fieldRect == null)
                return 0f;
            return Mathf.Max(0f, fieldRect.rect.height - textViewport.rect.height);
        }

        /// <summary>
        /// Whole rows that fit a window <paramref name="windowHeight"/> high: inside the input field's
        /// insets and the text margins, the first row takes the face extent and every later row one
        /// pitch (both in em of <paramref name="fontSize"/>). The 0.01 of slack makes a fit within
        /// float error count as overflow, since an overflowing page scrolls. 0 when the window, the
        /// font size or the pitch is not positive.
        /// </summary>
        internal static int ScreenRowsFor(float windowHeight, float fieldInsets, float marginTop, float marginBottom,
            float fontSize, float rowPitchEm, float faceExtentEm)
        {
            if (windowHeight <= 0f || fontSize <= 0f || rowPitchEm <= 0f)
                return 0;

            float free = windowHeight - fieldInsets - marginTop - marginBottom - faceExtentEm * fontSize - 0.01f;
            return (int)Math.Floor(1f + free / (rowPitchEm * fontSize));
        }

        /// <summary>Captures the remaining rich-text state and the margins alongside shared typography.</summary>
        private void CaptureTerminalTextStyle(TMP_Text textComponent)
        {
            if (_terminalTextStyleCaptured || textComponent == null)
                return;

            _originalTerminalRichText = textComponent.richText;
            _originalTerminalSpriteAsset = textComponent.spriteAsset;
            _originalTerminalMargin = textComponent.margin;
            _terminalTextStyleCaptured = true;
        }

        /// <summary>
        /// Gives the screen text its vanilla font size, line spacing, rich-text flag, sprite asset and
        /// margins. The next custom render captures and applies the compact style again.
        /// </summary>
        internal void RestoreTerminalTextStyle()
        {
            if (!_terminalTextStyleCaptured)
                return;

            TMP_InputField field = _terminal != null ? _terminal.screenText : null;
            TMP_Text textComponent = field != null ? field.textComponent : null;
            if (textComponent == null)
                return;

            if (_typography != null && _typography.TryRestore(out float size, out float spacing))
            {
                textComponent.fontSize = size;
                textComponent.lineSpacing = spacing;
            }
            textComponent.richText = _originalTerminalRichText;
            textComponent.spriteAsset = _originalTerminalSpriteAsset;
            textComponent.margin = _originalTerminalMargin;
            _terminalTextStyleCaptured = false;
        }

        /// <summary>
        /// Rebuilds the frame body (state, selection, page or catalogue changed) and draws the
        /// current screen. Draws nothing while vanilla or another mod owns the screen.
        /// </summary>
        internal void Render()
        {
            _frameBody = null;
            _noteBlock = null;
            if (_terminal != null)
                WriteScreen();
        }

        /// <summary>
        /// Draws the current screen from the cached frame body: bar edits, and undoing a write
        /// another component made to the screen text.
        /// </summary>
        internal void Redraw()
        {
            WriteScreen();
        }

        /// <summary>Refreshes the visible header after credit syncs, fuel changes or a fuel-policy change.</summary>
        internal void RefreshHeader(TerminalHeaderStatus current)
        {
            if (!IsActive || _terminal == null)
                return;

            TerminalInputMachine machine = TerminalInputDriver.Machine;
            if (machine.State != TerminalInputState.Menu
                && (machine.State != TerminalInputState.Typed || machine.Backdrop != TerminalTypedBackdrop.Menu))
                return;

            if (!current.Equals(_header))
            {
                _header = current;
                Render();
            }
        }

        /// <summary>
        /// Keeps vanilla's shape on every write: <c>screenText.text = backdrop + barPrefix + bar</c>,
        /// <c>currentText</c> the same text and <c>textAdded</c> the bar's length (0 in Menu).
        /// </summary>
        private void WriteScreen()
        {
            if (!IsActive || _terminal == null || _terminal.screenText == null)
                return;

            TerminalInputMachine machine = TerminalInputDriver.Machine;
            if (machine.State == TerminalInputState.Typed && machine.Backdrop == TerminalTypedBackdrop.VanillaPage)
            {
                // Vanilla's page exactly as vanilla left it; the bar text follows directly.
                RestoreTerminalTextStyle();
                TerminalCreditsReadout.Restore();
                string pageBar = machine.BarText;
                ApplyTerminalText((_vanillaBackdrop ?? string.Empty) + pageBar, pageBar.Length);
                return;
            }

            if (machine.State != TerminalInputState.Menu && machine.State != TerminalInputState.Typed)
                return;

            ApplyViewTextStyle();
            TerminalCreditsReadout.Hide(_terminal);
            string typedBar = machine.State == TerminalInputState.Typed ? machine.BarText : null;
            ApplyScreenMargin(typedBar);
            ApplyTerminalText(BuildScreenText(typedBar), typedBar?.Length ?? 0);
        }

        /// <summary>
        /// The margin a frame needs, set before its text so the text lays out with it: the captured
        /// vanilla margin plus <see cref="TypedBoxMargin"/> (0 for a menu frame). Nothing before a
        /// style capture.
        /// </summary>
        private void ApplyScreenMargin(string typedBar)
        {
            TMP_Text textComponent = _terminal.screenText.textComponent;
            if (_terminalTextStyleCaptured && textComponent != null)
            {
                Vector4 margin = _originalTerminalMargin;
                textComponent.margin = new Vector4(margin.x, margin.y, margin.z, margin.w + TypedBoxMargin(typedBar, textComponent.fontSize));
            }
        }

        /// <summary>
        /// The cached frame pinned to the window, plus its menu prompt or final, unadorned typed
        /// bytes: the frame body and response note, at least <see cref="PromptGapRows"/> blank rows,
        /// then the prompt on the window's last rows. Home ends on its footer, gap and box
        /// (<see cref="BuildHomePromptBlock"/>), whose typed form draws the bar inside the box; every
        /// other page ends on the [TAB] hint, or <see cref="BarPrefix"/> and the bar in its place.
        /// While typing, the bar is the last text, and a keystroke only rebuilds the prompt.
        /// </summary>
        internal string BuildScreenText(string typedBar)
        {
            if (_frameBody == null)
            {
                CoerceSelection();
                _frameBody = _view == View.Moons || IsLedgerView ? BuildText() : BuildText() + Environment.NewLine;
                _screenHead = null;
            }
            if (_noteBlock == null)
            {
                _noteBlock = BuildNoteBlock();
                _screenHead = null;
            }
            if (_screenHead == null)
                PinPrompt();
            if (typedBar == null)
                return _screenHead + _menuPrompt;
            return _screenHead + (_view == View.Home ? BuildHomePromptBlock(typedBar, ScreenRowPitchEm, _homeGapRows) : BarPrefix + typedBar);
        }

        /// <summary>
        /// Lays the cached body and notes out above the prompt so the prompt ends on the window's
        /// last row: Home's footer and box take <c>1 + HomeBoxRows</c> rows, any other page's hint
        /// <see cref="TabHintRows"/>, and the gap fills the rest, never below
        /// <see cref="PromptGapRows"/>. The box wins: body and notes too tall for that lose exactly
        /// their excess leading lines.
        /// The footer, gap and prompt stay. Rows are counted as '\n' characters; every body and note
        /// line ends with a newline.
        /// </summary>
        private void PinPrompt()
        {
            bool home = _view == View.Home;
            int promptRows = home ? 1 + HomeBoxRows : TabHintRows;
            string head = _frameBody + _noteBlock;
            int bodyRows = CountRows(head);
            int excess = Math.Min(bodyRows, bodyRows + PromptGapRows + promptRows - ScreenRows);
            if (excess > 0)
            {
                int start = SkipLeadingRows(head, excess);
                head = head.Substring(start);
                bodyRows -= excess;
            }

            int gap = Math.Max(PromptGapRows, ScreenRows - bodyRows - promptRows);
            if (home)
            {
                _homeGapRows = gap;
                _menuPrompt = BuildHomePromptBlock(null, ScreenRowPitchEm, gap);
            }
            else
            {
                var pinned = new StringBuilder(head, head.Length + gap * Environment.NewLine.Length);
                for (int i = 0; i < gap; i++)
                    pinned.Append(Environment.NewLine);
                head = pinned.ToString();
                _menuPrompt = BuildTabHint();
            }
            _screenHead = head;
        }

        private static int CountRows(string text)
        {
            int rows = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                    rows++;
            }
            return rows;
        }

        /// <summary>The offset after the first <paramref name="rows"/> line breaks.</summary>
        private static int SkipLeadingRows(string text, int rows)
        {
            int start = 0;
            for (int i = 0; i < rows && start < text.Length; i++)
            {
                int newline = text.IndexOf('\n', start);
                if (newline < 0)
                    return text.Length;
                start = newline + 1;
            }
            return start;
        }

        private string BuildNoteBlock()
        {
            if (_responseNote == null || _responseNote.Count == 0)
                return string.Empty;

            var sb = new StringBuilder();
            for (int i = 0; i < _responseNote.Count; i++)
                sb.AppendLine(TerminalPalette.WhiteText("  " + _responseNote[i]));
            return sb.ToString();
        }

        private void ApplyTerminalText(string text, int textAdded)
        {
            try
            {
                _rendering = true;
                _terminal.screenText.interactable = true;
                _terminal.screenText.text = text;
                _terminal.currentText = _terminal.screenText.text;
                _terminal.textAdded = textAdded;
                _terminal.screenText.caretPosition = text.Length;
                _terminal.screenText.ActivateInputField();
                _terminal.screenText.Select();
                ShowCaret(TerminalInputDriver.Machine.CaretVisible);
            }
            finally
            {
                _rendering = false;
            }
        }

        // A zero blink rate leaves the caret solid, so only a zero width hides it.
        private void ShowCaret(bool visible)
        {
            _terminal.screenText.caretWidth = visible ? _vanillaCaretWidth : 0;
            _terminal.screenText.caretBlinkRate = visible ? _vanillaCaretBlinkRate : 0f;
        }

        /// <summary>Gives the screen vanilla's caret back: after a handoff, and when the session ends.</summary>
        internal void RestoreVanillaCaret()
        {
            if (_terminal != null && _terminal.screenText != null)
                ShowCaret(true);
        }

        private string BuildText()
        {
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine(TerminalText.Header(GetTitle(), _header.Credits, _header.FuelText));
            if (_view == View.Moons)
            {
                // The MOONS page writes line 2 itself: blank, or the tabs of its two lists.
                AppendMoonMasterDetail(sb);
                return sb.ToString();
            }

            sb.AppendLine();
            switch (_view)
            {
                case View.Store:
                case View.ShipUpgrades:
                    AppendLedger(sb);
                    return sb.ToString();
            }

            AppendRows(sb);
            return sb.ToString();
        }

        private string GetTitle()
        {
            string title = ShipSystemsBootstrap.TerminalMenuTitle?.Value ?? "MAIN TERMINAL";
            if (_view == View.Home)
                return title;

            int separator = title.IndexOf("//", StringComparison.Ordinal);
            string brand = separator >= 0 ? title.Substring(0, separator).Trim() : string.Empty;
            if (brand.Length == 0)
                brand = "FORTUNE-93";

            string page;
            switch (_view)
            {
                case View.Moons:
                    page = "MOONS";
                    break;
                case View.Store:
                    page = "STORE";
                    break;
                case View.Other:
                    page = "OTHER";
                    break;
                case View.ShipUpgrades:
                    page = "SHIP UPGRADES";
                    break;
                default:
                    page = "TERMINAL";
                    break;
            }
            return brand + " // " + page;
        }

        private void AppendRows(StringBuilder sb)
        {
            if (_rows == null)
                return;
            int visible = ListVisibleRows;
            int start = Mathf.Clamp(_top, 0, Mathf.Max(0, _rows.Count - 1));
            int end = Mathf.Min(_rows.Count, start + visible);

            if (start > 0)
                sb.AppendLine(TerminalPalette.ChromeText(" " + TerminalGlyphs.ArrowUp + " " + start + " more"));
            for (int i = start; i < end; i++)
                sb.AppendLine(TerminalText.Row(_rows[i].Text, i == _selected, _rows[i].Enabled, _rows[i].Accent, _rows[i].Greyed, _rows[i].WhiteSelectable));

            if (end < _rows.Count)
                sb.AppendLine(TerminalPalette.ChromeText(" " + TerminalGlyphs.ArrowDown + " " + (_rows.Count - end) + " more"));
        }

    }
}
