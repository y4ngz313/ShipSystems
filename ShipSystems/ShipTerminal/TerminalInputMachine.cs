using System;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>Identifies whether the local menu, typed bar, or another terminal owner handles input.</summary>
    internal enum TerminalInputState
    {
        /// <summary>No custom terminal session owns input.</summary>
        Inactive,
        /// <summary>The custom menu owns navigation keys.</summary>
        Menu,
        /// <summary>The custom bar collects text for vanilla submission.</summary>
        Typed,
        /// <summary>Vanilla or an external application owns input.</summary>
        Handoff,
    }

    /// <summary>Identifies the screen retained behind the custom typed bar.</summary>
    internal enum TerminalTypedBackdrop
    {
        /// <summary>The custom menu remains behind the bar.</summary>
        Menu,
        /// <summary>Vanilla's result page remains behind the bar.</summary>
        VanillaPage,
    }

    /// <summary>Explains why the custom terminal has relinquished input.</summary>
    internal enum TerminalHandoffReason
    {
        /// <summary>No handoff is active.</summary>
        None,
        /// <summary>An external application owns input until it closes.</summary>
        ExternalApp,
        /// <summary>A vanilla node owns a confirmation or other input chain.</summary>
        InputOwningNode,
        /// <summary>The setting was disabled, so this session must not reclaim input.</summary>
        Disabled,
    }

    /// <summary>Names navigation keys without depending on Unity's input system.</summary>
    internal enum TerminalKey
    {
        /// <summary>Moves the menu selection up, never adding typed text.</summary>
        Up,
        /// <summary>Moves the menu selection down, never adding typed text.</summary>
        Down,
        /// <summary>Pages the menu left, never adding typed text.</summary>
        Left,
        /// <summary>Pages the menu right, never adding typed text.</summary>
        Right,
        /// <summary>Opens a menu row or submits the typed bar to vanilla.</summary>
        Enter,
        /// <summary>Backs out of a submenu; bar erasure arrives separately.</summary>
        Backspace,
        /// <summary>Backs out of typing or a submenu, or quits from the menu root.</summary>
        Escape,
        /// <summary>Enters typing or leaves an empty typed bar.</summary>
        Tab,
    }

    /// <summary>Names the live hooks whose work depends on the current input owner.</summary>
    internal enum TerminalHook
    {
        /// <summary>May start a custom session only while enabled.</summary>
        BeginUsingTerminal,
        /// <summary>May clean up a custom session or a recoverable handoff.</summary>
        QuitTerminal,
        /// <summary>May drive owned input or observe an external application.</summary>
        Update,
        /// <summary>May submit owned input or observe a vanilla confirmation chain.</summary>
        OnSubmit,
        /// <summary>May edit text only while the custom terminal owns input.</summary>
        TextChanged,
        /// <summary>May handle Escape only while the custom terminal owns input.</summary>
        PressEsc,
    }

    /// <summary>Describes vanilla's submission result so the next input owner can be chosen.</summary>
    internal enum TerminalSubmitOutcome
    {
        /// <summary>An external application takes ownership of input.</summary>
        ExternalApp,
        /// <summary>A vanilla node needs further input.</summary>
        InputOwningNode,
        /// <summary>A custom-rendered result can return to the menu.</summary>
        RenderedPage,
        /// <summary>A short vanilla response finishes the input chain.</summary>
        ShortResponse,
        /// <summary>A vanilla page stays visible behind an empty typed bar.</summary>
        VanillaPage,
        /// <summary>No result requires ownership, so the menu resumes.</summary>
        NoResult,
    }

    /// <summary>Requests one live terminal action without performing Unity or vanilla work.</summary>
    internal enum TerminalInputCommand
    {
        /// <summary>The live terminal has nothing to do.</summary>
        None,
        /// <summary>Move the selected menu row up.</summary>
        MoveUp,
        /// <summary>Move the selected menu row down.</summary>
        MoveDown,
        /// <summary>Show the previous menu page.</summary>
        PageLeft,
        /// <summary>Show the next menu page.</summary>
        PageRight,
        /// <summary>Open the selected menu row.</summary>
        OpenSelected,
        /// <summary>Return to the parent menu.</summary>
        Back,
        /// <summary>Ask vanilla to quit the terminal from the menu root.</summary>
        Quit,
        /// <summary>Render the newly entered or edited typed bar.</summary>
        ShowBar,
        /// <summary>Render the custom menu after it regains input.</summary>
        ShowMenu,
        /// <summary>Retain vanilla's page and render an empty typed bar.</summary>
        ShowVanillaPage,
        /// <summary>Submit the exact stored text through vanilla's parser.</summary>
        SubmitToVanilla,
        /// <summary>Leave input to vanilla or another mod.</summary>
        HandOff,
    }

    /// <summary>Tracks local terminal input ownership without calling Unity, vanilla, or other mods.</summary>
    internal sealed class TerminalInputMachine
    {
        /// <summary>Bounds the custom bar without altering submitted keyword text.</summary>
        internal const int MaxBarLength = 64;

        /// <summary>Bounds waiting for an external application that never opens.</summary>
        internal const int ExternalAppOpenTimeoutPolls = 120;

        /// <summary>Remembers whether the external owner has actually opened.</summary>
        private bool _externalAppSeenOpen;

        /// <summary>Counts closed observations before the external owner first opens.</summary>
        private int _externalAppClosedPolls;

        /// <summary>Exact text a page asked the driver to submit without Enter; null when none is armed.</summary>
        private string _pageSubmitText;

        /// <summary>Gets the current local input owner; new sessions start inactive.</summary>
        public TerminalInputState State { get; private set; }

        /// <summary>Gets the screen to retain while the custom bar owns typing.</summary>
        public TerminalTypedBackdrop Backdrop { get; private set; }

        /// <summary>Gets why another owner has input, or None outside a handoff.</summary>
        public TerminalHandoffReason HandoffReason { get; private set; }

        /// <summary>Gets the non-null typed text, empty when the bar does not own input.</summary>
        public string BarText { get; private set; } = string.Empty;

        /// <summary>
        /// False only while our menu owns input: the menu reads arrows and Enter, so a blinking caret
        /// there promises typing that does not happen. The bar, vanilla's pages, a handoff and an ended
        /// session all show vanilla's caret.
        /// </summary>
        public bool CaretVisible => State != TerminalInputState.Menu;

        /// <summary>Gets the non-null exact text awaiting vanilla submission resolution.</summary>
        public string SubmitText { get; private set; } = string.Empty;

        /// <summary>Gets whether vanilla still owes a result for a requested submission.</summary>
        public bool SubmitPending { get; private set; }

        /// <summary>Resets session ownership and opens the custom menu only when enabled.</summary>
        public TerminalInputCommand Begin(bool enabled)
        {
            End();
            return enabled ? ShowMenu() : TerminalInputCommand.None;
        }

        /// <summary>Releases input and forgets all state before the next terminal session.</summary>
        public void End()
        {
            State = TerminalInputState.Inactive;
            Backdrop = TerminalTypedBackdrop.Menu;
            HandoffReason = TerminalHandoffReason.None;
            BarText = string.Empty;
            SubmitText = string.Empty;
            SubmitPending = false;
            _externalAppSeenOpen = false;
            _externalAppClosedPolls = 0;
            _pageSubmitText = null;
        }

        /// <summary>Routes navigation keys according to the owner, never treating arrows as text.</summary>
        public TerminalInputCommand Key(TerminalKey key, bool menuAtRoot)
        {
            if (State == TerminalInputState.Menu)
            {
                switch (key)
                {
                    case TerminalKey.Up: return TerminalInputCommand.MoveUp;
                    case TerminalKey.Down: return TerminalInputCommand.MoveDown;
                    case TerminalKey.Left: return TerminalInputCommand.PageLeft;
                    case TerminalKey.Right: return TerminalInputCommand.PageRight;
                    case TerminalKey.Enter: return TerminalInputCommand.OpenSelected;
                    case TerminalKey.Backspace: return menuAtRoot ? TerminalInputCommand.None : TerminalInputCommand.Back;
                    case TerminalKey.Escape: return menuAtRoot ? TerminalInputCommand.Quit : TerminalInputCommand.Back;
                    case TerminalKey.Tab:
                        State = TerminalInputState.Typed;
                        Backdrop = TerminalTypedBackdrop.Menu;
                        BarText = string.Empty;
                        return TerminalInputCommand.ShowBar;
                }
            }
            else if (State == TerminalInputState.Typed)
            {
                switch (key)
                {
                    case TerminalKey.Enter:
                        return BarText.Length == 0 ? TerminalInputCommand.None : Submit(BarText);
                    case TerminalKey.Escape:
                        return ShowMenu();
                    case TerminalKey.Tab:
                        return BarText.Length == 0 ? ShowMenu() : TerminalInputCommand.None;
                }
            }

            return TerminalInputCommand.None;
        }

        /// <summary>
        /// Guards onEndEdit, which reaches vanilla OnSubmit on Enter but also on Escape's cancel, on
        /// QuitTerminal's ReleaseSelection and on plain focus loss. In Menu or Typed only the submit
        /// key pressed this frame opens a row or submits the bar; an armed page submit is the one
        /// other end-edit that submits, taken by the first end-edit whatever it is.
        /// </summary>
        public TerminalInputCommand EndEdit(bool canceled, bool terminalInUse, bool atRoot, bool submitKeyPressed)
        {
            string pageSubmit = _pageSubmitText;
            _pageSubmitText = null;
            bool owned = State == TerminalInputState.Menu || State == TerminalInputState.Typed;
            if (owned && pageSubmit != null)
                return terminalInUse ? Submit(pageSubmit) : TerminalInputCommand.None;

            if (owned && (canceled || !terminalInUse || !submitKeyPressed))
                return TerminalInputCommand.None;

            return Key(TerminalKey.Enter, atRoot);
        }

        /// <summary>
        /// Arms one submit of exact text that a page queued on Back (Escape or Backspace, never
        /// Enter): the driver runs vanilla OnSubmit itself, and its end-edit submits this text.
        /// Menu only, single use; false when nothing was armed.
        /// </summary>
        public bool ArmPageSubmit(string text)
        {
            if (State != TerminalInputState.Menu || string.IsNullOrEmpty(text))
                return false;

            _pageSubmitText = text;
            return true;
        }

        /// <summary>Drops a page submit no end-edit took; true when one was still armed.</summary>
        public bool DisarmPageSubmit()
        {
            if (_pageSubmitText == null)
                return false;

            _pageSubmitText = null;
            return true;
        }

        /// <summary>
        /// Edits the custom bar while leaving foreign-owned input untouched. In Menu no character
        /// starts typing: only TAB does, so letters never open the bar by accident.
        /// </summary>
        public TerminalInputCommand TypeChar(char c)
        {
            if (State == TerminalInputState.Menu)
                return TerminalInputCommand.None;

            if (State != TerminalInputState.Typed || char.IsControl(c) || BarText.Length >= MaxBarLength)
                return TerminalInputCommand.None;

            BarText += c;
            return TerminalInputCommand.ShowBar;
        }

        /// <summary>Erases trailing bar text only while the custom bar owns typing.</summary>
        public TerminalInputCommand Erase(int count)
        {
            if (State != TerminalInputState.Typed || count <= 0 || BarText.Length == 0)
                return TerminalInputCommand.None;

            BarText = count >= BarText.Length ? string.Empty : BarText.Substring(0, BarText.Length - count);
            return TerminalInputCommand.ShowBar;
        }

        /// <summary>Submits a menu command unchanged, without taking over foreign input.</summary>
        public TerminalInputCommand RunKeyword(string word)
        {
            return State == TerminalInputState.Menu && !string.IsNullOrEmpty(word)
                ? Submit(word)
                : TerminalInputCommand.None;
        }

        /// <summary>Chooses the next owner after vanilla answers a submission or finishes its input chain.</summary>
        public TerminalInputCommand Resolve(TerminalSubmitOutcome outcome)
        {
            bool pending = SubmitPending && (State == TerminalInputState.Menu || State == TerminalInputState.Typed);
            if (!pending && !(State == TerminalInputState.Handoff && HandoffReason == TerminalHandoffReason.InputOwningNode))
                return TerminalInputCommand.None;

            SubmitPending = false;
            SubmitText = string.Empty;
            BarText = string.Empty;
            switch (outcome)
            {
                case TerminalSubmitOutcome.ExternalApp:
                    State = TerminalInputState.Handoff;
                    HandoffReason = TerminalHandoffReason.ExternalApp;
                    _externalAppSeenOpen = false;
                    _externalAppClosedPolls = 0;
                    return TerminalInputCommand.HandOff;
                case TerminalSubmitOutcome.InputOwningNode:
                    State = TerminalInputState.Handoff;
                    HandoffReason = TerminalHandoffReason.InputOwningNode;
                    return TerminalInputCommand.HandOff;
                case TerminalSubmitOutcome.VanillaPage:
                    State = TerminalInputState.Typed;
                    Backdrop = TerminalTypedBackdrop.VanillaPage;
                    HandoffReason = TerminalHandoffReason.None;
                    return TerminalInputCommand.ShowVanillaPage;
                case TerminalSubmitOutcome.RenderedPage:
                case TerminalSubmitOutcome.ShortResponse:
                case TerminalSubmitOutcome.NoResult:
                    return ShowMenu();
                default:
                    return TerminalInputCommand.None;
            }
        }

        /// <summary>
        /// Hands input to an external application found open after a submit already resolved to our
        /// menu or bar. The app was seen open, so its first closed poll returns at once.
        /// </summary>
        public TerminalInputCommand ExternalAppDetected()
        {
            if (State != TerminalInputState.Menu && State != TerminalInputState.Typed)
                return TerminalInputCommand.None;

            State = TerminalInputState.Handoff;
            HandoffReason = TerminalHandoffReason.ExternalApp;
            _externalAppSeenOpen = true;
            _externalAppClosedPolls = 0;
            BarText = string.Empty;
            SubmitText = string.Empty;
            SubmitPending = false;
            return TerminalInputCommand.HandOff;
        }

        /// <summary>
        /// Reclaims the menu after an external application closes or never opens. A confirmation or
        /// prompt the app left on screen keeps vanilla's input chain instead, without a command.
        /// </summary>
        public TerminalInputCommand PollExternalApp(bool open, bool inputOwningNodeShown)
        {
            if (State != TerminalInputState.Handoff || HandoffReason != TerminalHandoffReason.ExternalApp)
                return TerminalInputCommand.None;

            if (open)
            {
                _externalAppSeenOpen = true;
                return TerminalInputCommand.None;
            }

            if (!_externalAppSeenOpen && ++_externalAppClosedPolls < ExternalAppOpenTimeoutPolls)
                return TerminalInputCommand.None;

            if (inputOwningNodeShown)
            {
                HandoffReason = TerminalHandoffReason.InputOwningNode;
                return TerminalInputCommand.None;
            }

            return ShowMenu();
        }

        /// <summary>Disables this session's ownership before a hook can handle more input.</summary>
        public TerminalInputCommand Tick(bool enabled)
        {
            if (enabled) return TerminalInputCommand.None;

            if (State == TerminalInputState.Menu || State == TerminalInputState.Typed)
            {
                State = TerminalInputState.Handoff;
                HandoffReason = TerminalHandoffReason.Disabled;
                BarText = string.Empty;
                SubmitPending = false;
                return TerminalInputCommand.HandOff;
            }

            if (State == TerminalInputState.Handoff &&
                (HandoffReason == TerminalHandoffReason.ExternalApp || HandoffReason == TerminalHandoffReason.InputOwningNode))
                HandoffReason = TerminalHandoffReason.Disabled;

            return TerminalInputCommand.None;
        }

        /// <summary>Allows hooks only for their input owner; an admitted hook must tick the setting first.</summary>
        public static bool Acts(TerminalHook hook, bool enabled, TerminalInputState state, TerminalHandoffReason reason)
        {
            if (hook == TerminalHook.BeginUsingTerminal) return enabled;

            bool owned = state == TerminalInputState.Menu || state == TerminalInputState.Typed;
            switch (hook)
            {
                case TerminalHook.QuitTerminal:
                    return owned || (state == TerminalInputState.Handoff &&
                        (reason == TerminalHandoffReason.ExternalApp || reason == TerminalHandoffReason.InputOwningNode));
                case TerminalHook.Update:
                    return owned || (state == TerminalInputState.Handoff && reason == TerminalHandoffReason.ExternalApp);
                case TerminalHook.OnSubmit:
                    return owned || (state == TerminalInputState.Handoff && reason == TerminalHandoffReason.InputOwningNode);
                case TerminalHook.TextChanged:
                case TerminalHook.PressEsc:
                    return owned;
                default:
                    return false;
            }
        }

        /// <summary>Checks a hook against this session's current input owner.</summary>
        public bool Acts(TerminalHook hook, bool enabled) => Acts(hook, enabled, State, HandoffReason);

        /// <summary>Stores the exact command for vanilla while retaining the current owner until resolution.</summary>
        private TerminalInputCommand Submit(string text)
        {
            SubmitText = text;
            SubmitPending = true;
            return TerminalInputCommand.SubmitToVanilla;
        }

        /// <summary>Restores menu ownership and clears any former bar or handoff reason.</summary>
        private TerminalInputCommand ShowMenu()
        {
            State = TerminalInputState.Menu;
            Backdrop = TerminalTypedBackdrop.Menu;
            HandoffReason = TerminalHandoffReason.None;
            BarText = string.Empty;
            return TerminalInputCommand.ShowMenu;
        }
    }
}
