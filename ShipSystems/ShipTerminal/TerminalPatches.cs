using System;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// Opens the custom terminal for the local player. Vanilla loads its start node, then
    /// other mods' open listeners run. This last-priority postfix first releases the idle screen
    /// (D33, #1560), which hands vanilla's text style back so the session captures vanilla's style
    /// and not the idle frame's, then renders the home in the same call, before vanilla shows the
    /// canvas at end of frame, so the first visible frame is the custom home when the presentation
    /// switch allows us to own it.
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "BeginUsingTerminal")]
    internal static class BeginUsingTerminalPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Terminal __instance)
        {
            TerminalIdlePresentation.Evaluate(__instance, "BeginUsingTerminal");
            try
            {
                Y4NGZCore.Modules.Hud.TerminalUseSignal.Set(true);
                if (!TerminalInputDriver.Machine.Acts(TerminalHook.BeginUsingTerminal, TerminalBootstrap.CustomPresentationEnabled))
                {
                    TerminalInputDriver.End();
                    return;
                }

                if (__instance != null && __instance.terminalInUse)
                    TerminalInputDriver.Begin(__instance);
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Terminal] BeginUsingTerminal patch failed: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Ends the custom session when the player leaves, then gives the idle screen to the custom home
    /// (D33, #1560). Last priority, so the idle frame is drawn after every other mod's quit listener.
    /// Vanilla <c>QuitTerminal</c> (Terminal.cs:1659-1700) resets the control tips itself (1687-1694)
    /// and writes no screen text, so this never touches the tips.
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "QuitTerminal")]
    internal static class QuitTerminalPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Terminal __instance)
        {
            Y4NGZCore.Modules.Hud.TerminalUseSignal.Set(false);
            TerminalInputDriver.OnQuit(__instance);
            TerminalIdlePresentation.Evaluate(__instance, "QuitTerminal");
        }
    }

    /// <summary>
    /// Draws the custom home as the idle screen when the terminal starts: ship load and late join
    /// (D33, #1560). Vanilla <c>Start</c> (Terminal.cs:1422-1474) writes no screen text and schedules
    /// the canvas inactive at end of frame; TerminalStuff keeps it on while idle.
    /// #1760 F1: also hands every route noun to Core's SpecialMoonRule. This is the first point the
    /// terminal's keywords are final (last postfix, after other mods' Start postfixes add theirs), and
    /// it runs at every ship load, before any orbit's SetShipReadyToLand roll in Contracted.
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "Start")]
    internal static class TerminalStartPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Terminal __instance)
        {
            TerminalIdlePresentation.Evaluate(__instance, "Start");
            MoonDataProvider.RememberRouteNouns(__instance);
        }
    }

    /// <summary>
    /// Repairs a foreign write to the idle screen in the same call, before the frame renders (D33,
    /// #1560): TerminalStuff's delayed start page and a client's node sync, OpenLib's HomePage load
    /// after quit. Vanilla <c>LoadNewNode</c> (Terminal.cs:220-257) is the screen's writer. While the
    /// terminal is in use, or the switch is off and nothing is held, this does nothing.
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "LoadNewNode")]
    internal static class TerminalLoadNewNodePatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Terminal __instance)
        {
            TerminalIdlePresentation.Evaluate(__instance, "LoadNewNode");
        }
    }

    /// <summary>
    /// Runs after vanilla <c>Update</c> (Terminal.cs:155-200): polls at most one menu or bar key per
    /// frame, watches for an external app that opens just after a submit, and watches an external
    /// app's handoff until the app closes. Every 0.25 s it also ticks the idle screen (D33, #1560):
    /// a credits or fuel change, the switch turned off, an app closed, a foreign write missed by the
    /// <c>LoadNewNode</c> postfix.
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "Update")]
    internal static class TerminalUpdatePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Terminal __instance)
        {
            if (TerminalInputDriver.Admit(TerminalHook.Update, __instance, out _))
                TerminalInputDriver.OnUpdate();
            TerminalIdlePresentation.Tick(__instance);
        }
    }

    /// <summary>
    /// Skips vanilla's quit on <c>OpenMenu</c> for the keyboard only, while our menu or bar owns
    /// input. <c>OpenMenu</c> is bound to <c>&lt;Keyboard&gt;/escape</c>, <c>&lt;Keyboard&gt;/tab</c>
    /// and <c>&lt;Gamepad&gt;/start</c> (PlayerActions.cs:408); vanilla subscribes <c>PressESC</c> in
    /// OnEnable (Terminal.cs:1702-1705) and quits in it (1713-1719). The Update postfix reads Escape
    /// and Tab from the keyboard and decides back, quit or bar, so a keyboard press skips vanilla.
    /// A controller's Start (or a press with no control) runs vanilla: that is the quit vanilla
    /// advertises as <c>"Quit terminal : [Start]"</c> (1622-1629), and the player's own pause
    /// handler ignores the press while <c>inTerminalMenu</c> (PlayerControllerB.cs:3372), so nothing
    /// else would let a controller player leave. Nothing here rebinds or consumes the action, so its
    /// other subscribers still see the press.
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "PressESC")]
    internal static class TerminalPressEscPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Terminal __instance, InputAction.CallbackContext context)
        {
            return TerminalInputDriver.OnPressEsc(__instance, context);
        }
    }

    /// <summary>
    /// Enter. Vanilla <c>OnSubmit</c> (Terminal.cs:586-648) returns while <c>textAdded</c> is 0
    /// (592-597), feeds an <c>acceptAnything</c> node directly (598-601), otherwise parses the
    /// <c>textAdded</c> suffix (ParsePlayerSentence, 1067-1070) and loads the result
    /// (LoadNewNode, 220-257), or strips the suffix on a null parse (632-639). The prefix opens our
    /// row, or writes that suffix shape and lets vanilla run unchanged; the postfix classifies what
    /// vanilla did and the input machine picks the next owner.
    /// Vanilla wires <c>OnSubmit</c> to the input field's <c>onEndEdit</c>, not <c>onSubmit</c>
    /// (the scene's TMP_InputField keeps the call in <c>m_OnEndEdit</c>). TMP raises that event
    /// from <c>ReleaseSelection</c> on Enter, but also when Escape cancels the edit
    /// (<c>wasCanceled</c>), when <c>QuitTerminal</c> releases the field and when the field just
    /// loses focus, so the prefix only treats Enter or Numpad Enter pressed this frame as Enter.
    /// The one other submit is the driver's own call for a page's Back (an armed page submit).
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "OnSubmit")]
    internal static class TerminalSubmitPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Terminal __instance, out TerminalSubmitState __state)
        {
            __state = default;
            if (!TerminalInputDriver.Admit(TerminalHook.OnSubmit, __instance, out _))
                return true;

            return TerminalInputDriver.BeforeSubmit(ref __state);
        }

        [HarmonyPostfix]
        private static void Postfix(Terminal __instance, TerminalSubmitState __state)
        {
            TerminalInputDriver.AfterSubmit(__instance, __state);
        }
    }

    /// <summary>
    /// Vanilla <c>TextChanged</c> (Terminal.cs:1355-1381) counts typed characters into
    /// <c>textAdded</c>. While our menu or bar is on screen nothing is typed through it: typed text
    /// comes from the keyboard's text input, so any other write to the screen text (the input
    /// field's own echo, another mod's command-history recall) is undone by redrawing our screen.
    /// The idle screen's own write skips vanilla, as the session's renders do, so its
    /// <c>currentText</c> and <c>textAdded</c> stay as written instead of being counted as typing.
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "TextChanged")]
    internal static class TerminalTextChangedPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Terminal __instance)
        {
            if (TerminalIdlePresentation.IsWriting)
                return false;

            if (!TerminalInputDriver.Admit(TerminalHook.TextChanged, __instance, out bool handedOff))
                return !handedOff;

            return TerminalInputDriver.OnTextChanged();
        }
    }

    /// <summary>Carries one OnSubmit from the prefix to the postfix (Harmony <c>__state</c>).</summary>
    internal struct TerminalSubmitState
    {
        /// <summary>Vanilla runs a submit whose result the postfix must classify.</summary>
        internal bool ResolveDue;

        /// <summary>Interactive Terminal API opens an app for the submitted text.</summary>
        internal bool ExternalClaim;

        /// <summary>Vanilla's current node before the submit.</summary>
        internal TerminalNode PreviousNode;

        /// <summary>The screen text without the submitted suffix: what vanilla's null parse leaves.</summary>
        internal string StrippedText;
    }

    /// <summary>
    /// Executes the input machine's commands on the live terminal. It owns the machine, the keyboard
    /// text subscription, Backspace repeat, the quit tip and the submit bookkeeping; the patches
    /// above only admit a hook and forward here. All of it is local presentation: purchases and
    /// routes still run through the session's existing controller paths.
    /// </summary>
    internal static class TerminalInputDriver
    {
        private const float BackspaceRepeatDelay = 0.4f;
        private const float BackspaceRepeatInterval = 0.05f;
        private const string EscapeQuitTip = "Quit terminal : [ESC]";
        private const string VanillaQuitTip = "Quit terminal : [TAB]";

        // OpenLib opens its menus (darmuh's More, MoonsPlus, StorePlus) from a coroutine started in
        // its ParsePlayerSentence postfix: InMenu turns true only after a WaitForEndOfFrame
        // (BetterMenu.cs:524-529,565-588), after the submit has already resolved here. Half a second
        // at 60 fps covers that delay with room for slow frames.
        private const int ExternalAppWatchFrames = 30;

        // OpenLib's MenuClose clears InMenu at one end-of-frame and runs ExitAction at the next
        // (BetterMenu.cs:536-555). ExitAction loads its home page, a route or purchase confirmation,
        // or opens another menu. A close reads as open for this many frames, so that node lands
        // under the handoff instead of under a redraw of our menu.
        private const int ExternalAppCloseGraceFrames = 10;

        /// <summary>The local input owner; every hook asks it before doing anything.</summary>
        internal static readonly TerminalInputMachine Machine = new TerminalInputMachine();

        private static readonly Action<char> TextInputHandler = OnTextInput;
        private static Terminal _terminal;
        private static Keyboard _textInputKeyboard;
        private static int _stateChangedFrame = -1;
        // Who changed the state in _stateChangedFrame; read only by the verbose log.
        private static string _stateChangedBy;
        private static TerminalInputCommand _stateChangedCommand;
        private static float _backspaceRepeatAt = -1f;
        private static bool _escapeTipShown;
        private static bool _submitInFlight;
        // Frames left to look for an external app after a submit resolved into our menu or bar.
        private static int _externalAppWatchFrames;
        // Closed polls of an external-app handoff still read as open, once the app was seen open.
        private static int _externalAppCloseGrace;

        /// <summary>
        /// The gate each hook runs first: the machine must admit the hook for this terminal, then the
        /// live switch is ticked. A switch turned off mid-session hands the terminal back here
        /// (<paramref name="handedOff"/> true when our screen was replaced) and the hook leaves
        /// vanilla alone.
        /// </summary>
        internal static bool Admit(TerminalHook hook, Terminal terminal, out bool handedOff)
        {
            handedOff = false;
            bool enabled = TerminalBootstrap.CustomPresentationEnabled;
            if (!Machine.Acts(hook, enabled) || !ReferenceEquals(terminal, _terminal))
                return false;

            TerminalHandoffReason reasonBefore = Machine.HandoffReason;
            if (Machine.Tick(enabled) == TerminalInputCommand.HandOff)
            {
                MarkStateChanged("switch off", TerminalInputCommand.HandOff);
                HandOffDisabled();
                handedOff = true;
                return false;
            }

            if (reasonBefore != TerminalHandoffReason.Disabled && Machine.HandoffReason == TerminalHandoffReason.Disabled)
            {
                // Switched off while an external app or a vanilla prompt owns input: that owner
                // keeps the screen, and our page is never coming back.
                End();
                return false;
            }

            if (!Machine.Acts(hook, enabled))
                return false;

            if (TerminalSession.Active == null)
            {
                // A session that failed to open must never leave a hook blocking vanilla.
                End();
                return false;
            }

            return true;
        }

        /// <summary>Starts a session before the screen is shown, while the player is still here.</summary>
        internal static void Begin(Terminal terminal)
        {
            End();
            if (Machine.Begin(TerminalBootstrap.CustomPresentationEnabled) != TerminalInputCommand.ShowMenu)
                return;

            _terminal = terminal;
            try
            {
                MarkStateChanged("session open", TerminalInputCommand.ShowMenu);
                ClearVanillaMedia(terminal);
                Arm();
                CaptureScreenColour(terminal);
                TerminalSession.Open(terminal);
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Terminal] Custom terminal failed to open: {e.Message}");
                RestoreVanillaTip();
                End();
                LoadStartNode(terminal);
            }
        }

        /// <summary>
        /// Forgets the session: no subscription, no session, machine Inactive, every static field
        /// reset. Safe when the terminal, its screen text or the HUD are already destroyed: nothing
        /// here touches a Unity object except through a Unity null check.
        /// </summary>
        internal static void End()
        {
            UnsubscribeTextInput();
            TerminalSession.Clear();
            Machine.End();
            _terminal = null;
            _stateChangedFrame = -1;
            _stateChangedBy = null;
            _stateChangedCommand = TerminalInputCommand.None;
            _submitInFlight = false;
            _externalAppWatchFrames = 0;
            _externalAppCloseGrace = 0;
            _backspaceRepeatAt = -1f;
            _escapeTipShown = false;
        }

        /// <summary>
        /// Every exit that finds the terminal gone or no longer in use: the Update and text-input
        /// fallbacks (the player left without our QuitTerminal postfix running) and a scene unload.
        /// Leaving the game (<c>GameNetworkManager.Disconnect</c>, GameNetworkManager.cs:713-768)
        /// destroys the terminal without <c>QuitTerminal</c>, and a destroyed terminal never runs the
        /// Update fallback, so the unloaded scene ends that session. A held terminal also publishes
        /// the HUD's terminal-use signal as false. A moon unloading under a player still at the
        /// ship's terminal changes nothing.
        /// </summary>
        internal static void EndIfTerminalGone()
        {
            Terminal terminal = _terminal;
            if (terminal != null && terminal.terminalInUse)
                return;

            bool held = !ReferenceEquals(terminal, null);
            End();
            if (held)
                Y4NGZCore.Modules.Hud.TerminalUseSignal.Set(false);
        }

        /// <summary>
        /// Returns whether vanilla <c>PressESC</c> (the quit) runs: skipped only for a keyboard press
        /// while our menu or bar owns input.
        /// </summary>
        internal static bool OnPressEsc(Terminal terminal, InputAction.CallbackContext context)
        {
            bool tracked = Machine.State != TerminalInputState.Inactive && ReferenceEquals(terminal, _terminal);
            bool admitted = Admit(TerminalHook.PressEsc, terminal, out _);
            bool keyboard = IsKeyboardPress(context);
            bool runVanilla = !admitted || !keyboard;
            if (tracked && Verbose)
                LogVerbose($"PressESC: admitted={admitted}, keyboard={keyboard}, vanilla quit {(runVanilla ? "runs" : "skipped")}.");
            return runVanilla;
        }

        /// <summary>
        /// The <c>OpenMenu</c> press came from the keyboard (Escape or Tab), which the Update postfix
        /// reads itself. A controller's Start, or a press with no control, is not ours.
        /// </summary>
        internal static bool IsKeyboardPress(InputAction.CallbackContext context)
        {
            InputControl control = context.control;
            return control != null && control.device is Keyboard;
        }

        internal static void OnQuit(Terminal terminal)
        {
            bool enabled = TerminalBootstrap.CustomPresentationEnabled;
            if (!Machine.Acts(TerminalHook.QuitTerminal, enabled) || !ReferenceEquals(terminal, _terminal))
                return;

            if (Machine.Tick(enabled) == TerminalInputCommand.HandOff)
                HandOffDisabled();
            End();
        }

        internal static void OnUpdate()
        {
            Terminal terminal = _terminal;
            if (!terminal.terminalInUse)
            {
                // The player left without our QuitTerminal postfix running.
                EndIfTerminalGone();
                return;
            }

            if (_submitInFlight)
            {
                // Vanilla OnSubmit threw before its postfix ran; nothing resolved that submit, and a
                // page's claim on it must not capture the next one.
                _submitInFlight = false;
                TerminalSession.Active.ClearSubmitResultClaim();
                Execute(Machine.Resolve(TerminalSubmitOutcome.NoResult), "stale submit");
            }

            if (Machine.State == TerminalInputState.Handoff)
            {
                PollExternalAppHandoff(terminal);
                return;
            }

            if (_externalAppWatchFrames > 0 && WatchForExternalApp())
                return;

            TerminalSession.Active?.RefreshHeader(TerminalHeaderStatus.Read(terminal));

            // The input field drops focus on Escape and after its own submit; Enter only reaches
            // OnSubmit while it is focused.
            TMP_InputField field = terminal.screenText;
            if (field != null && !field.isFocused)
                field.ActivateInputField();

            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
                return;

            if (!ReferenceEquals(keyboard, _textInputKeyboard))
                SubscribeTextInput();

            // The key that changed the state this frame (an external app's Escape, a typed letter,
            // Enter) is not read a second time.
            if (_stateChangedFrame == Time.frameCount)
            {
                if (Verbose)
                    LogSkippedKey(keyboard);
                return;
            }

            if (Machine.State == TerminalInputState.Menu)
                PollMenuKey(keyboard);
            else if (Machine.State == TerminalInputState.Typed)
                PollTypedKey(keyboard);
        }

        /// <summary>
        /// Counts down the watch a resolved submit armed. True when an external app opened and took
        /// input: an OpenLib menu opens a frame or more after its command resolved here, then reads
        /// every key itself while our TextChanged prefix would undo its writes.
        /// </summary>
        private static bool WatchForExternalApp()
        {
            _externalAppWatchFrames--;
            if (!ExternalTerminalApps.IsAppOpen())
                return false;

            if (Verbose)
                LogVerbose($"An external app opened {ExternalAppWatchFrames - _externalAppWatchFrames} frame(s) after a submit resolved in {Machine.State}: handing off.");
            Execute(Machine.ExternalAppDetected(), "external app");
            // The app was seen open, so its close gets the same grace as one seen by the handoff poll (HandOffToOwner clears it).
            if (Machine.State == TerminalInputState.Handoff)
                _externalAppCloseGrace = ExternalAppCloseGraceFrames;
            return true;
        }

        /// <summary>
        /// Polls an external app's handoff. Once the app was seen open, a close reads as open for
        /// <see cref="ExternalAppCloseGraceFrames"/> frames; after that, a confirmation or prompt the
        /// app left current keeps vanilla's input chain, anything else returns to our menu.
        /// </summary>
        private static void PollExternalAppHandoff(Terminal terminal)
        {
            bool open = ExternalTerminalApps.IsAppOpen();
            if (open)
            {
                _externalAppCloseGrace = ExternalAppCloseGraceFrames;
            }
            else if (_externalAppCloseGrace > 0)
            {
                _externalAppCloseGrace--;
                open = true;
            }

            TerminalNode node = open ? null : terminal.currentNode;
            TerminalInputCommand command = Machine.PollExternalApp(open, OwnsInput(node));
            if (Verbose && Machine.HandoffReason == TerminalHandoffReason.InputOwningNode)
                LogVerbose($"External app closed and left node {node.name} awaiting an answer: vanilla keeps input.");
            Execute(command, "external app");
        }

        /// <summary>Returns whether vanilla OnSubmit should run.</summary>
        internal static bool BeforeSubmit(ref TerminalSubmitState state)
        {
            TerminalSession session = TerminalSession.Active;
            TerminalInputState inputState = Machine.State;
            TerminalInputCommand command = TerminalInputCommand.None;
            if (inputState == TerminalInputState.Menu || inputState == TerminalInputState.Typed)
            {
                TMP_InputField field = _terminal.screenText;
                bool canceled = field != null && field.wasCanceled;
                bool inUse = _terminal.terminalInUse;
                bool submitKey = SubmitKeyPressed();
                command = Machine.EndEdit(canceled, inUse, session.IsAtRoot, submitKey);
                if (command == TerminalInputCommand.None && (canceled || !inUse || !submitKey))
                {
                    if (Verbose)
                        LogVerbose($"OnSubmit in {inputState} ignored: {(canceled ? "Escape cancelled the edit" : !inUse ? "the terminal is quitting" : "the field lost focus without Enter")}.");
                    return false;
                }
            }

            switch (inputState)
            {
                case TerminalInputState.Menu:
                {
                    if (command == TerminalInputCommand.SubmitToVanilla)
                    {
                        // The driver's own call for a page's Back: the armed page submit.
                        if (Verbose)
                            LogVerbose($"OnSubmit in Menu: the page's Back submits '{Machine.SubmitText}' to vanilla.");
                        return PrepareSubmit(session, ref state);
                    }

                    if (command != TerminalInputCommand.OpenSelected)
                        return false;

                    string word = session.OpenSelected();
                    if (word == null && session.TryTakeQueuedSubmit(out string queued))
                    {
                        // The row's Action queued a vanilla submit; its claim receives the result.
                        if (Machine.RunKeyword(queued) != TerminalInputCommand.SubmitToVanilla)
                        {
                            session.ClearSubmitResultClaim();
                            return false;
                        }

                        if (Verbose)
                            LogVerbose($"OnSubmit in Menu: our row's action submits '{queued}' to vanilla.");
                        return PrepareSubmit(session, ref state);
                    }

                    if (word == null || Machine.RunKeyword(word) != TerminalInputCommand.SubmitToVanilla)
                    {
                        if (Verbose)
                            LogVerbose("OnSubmit in Menu: opened our row.");
                        return false;
                    }

                    if (Verbose)
                        LogVerbose($"OnSubmit in Menu: row submits '{word}' to vanilla.");
                    return PrepareSubmit(session, ref state);
                }
                case TerminalInputState.Typed:
                {
                    if (command != TerminalInputCommand.SubmitToVanilla)
                    {
                        if (Verbose)
                            LogVerbose("OnSubmit in Typed: empty bar, nothing submitted.");
                        return false;
                    }

                    if (Verbose)
                        LogVerbose($"OnSubmit in Typed ({Machine.Backdrop} backdrop): bar submits '{Machine.SubmitText}' to vanilla.");
                    return PrepareSubmit(session, ref state);
                }
                default:
                    NoteVanillaSubmit(ref state);
                    if (Verbose)
                        LogVerbose($"OnSubmit in Handoff ({Machine.HandoffReason}): vanilla's prompt answers, resolve due={state.ResolveDue}.");
                    return true;
            }
        }

        /// <summary>Classifies vanilla's result of a submit the prefix let run, then picks the next owner.</summary>
        internal static void AfterSubmit(Terminal terminal, TerminalSubmitState state)
        {
            if (!state.ResolveDue)
                return;

            _submitInFlight = false;
            if (!Admit(TerminalHook.OnSubmit, terminal, out _))
                return;

            TerminalSession session = TerminalSession.Active;
            TerminalNode node = terminal.currentNode;
            bool ownSubmit = Machine.State == TerminalInputState.Menu || Machine.State == TerminalInputState.Typed;
            TerminalSubmitOutcome outcome = Classify(terminal, node, state, session);
            TerminalInputCommand command = Machine.Resolve(outcome);
            // Our command came back to the menu or bar: an OpenLib menu it asked for opens a frame or
            // more from now, so OnUpdate watches for one.
            if (ownSubmit && (Machine.State == TerminalInputState.Menu || Machine.State == TerminalInputState.Typed))
                _externalAppWatchFrames = ExternalAppWatchFrames;
            if (Verbose)
                LogVerbose($"Submit resolved: {outcome} -> {command} (node {(node != null ? node.name : "none")}).");
            if (command == TerminalInputCommand.ShowMenu && outcome == TerminalSubmitOutcome.RenderedPage)
            {
                EnterMenu("submit result");
                // A page's claim hears null when vanilla answered nothing, as its contract says.
                session.OpenOwnPageFor(session.HasSubmitResultClaim && IsUnanswered(terminal, node, state) ? null : node);
                return;
            }

            // A claim belongs to this submit alone: one that did not render (an external app took the
            // submit) is dropped, so it never captures a later, unrelated submit.
            if (session.HasSubmitResultClaim)
                session.ClearSubmitResultClaim();

            if (command == TerminalInputCommand.ShowMenu && outcome == TerminalSubmitOutcome.ShortResponse)
                session.SetResponseNote(terminal.screenText != null ? terminal.screenText.text : null);

            Execute(command, "submit result");
        }

        /// <summary>Returns whether vanilla TextChanged should run.</summary>
        internal static bool OnTextChanged()
        {
            TerminalSession session = TerminalSession.Active;
            if (session.IsRendering)
                return false;

            // Vanilla's own writes during a submit we started: its LoadNewNode sets modifyingText
            // and relies on its TextChanged to clear it again.
            if (_submitInFlight)
                return true;

            if (Verbose)
                LogVerbose($"TextChanged in {Machine.State}: a write to the screen text was undone by a redraw.");
            session.Redraw();
            return false;
        }

        internal static void Shutdown()
        {
            End();
            TerminalIdlePresentation.Forget();
        }

        private static bool PrepareSubmit(TerminalSession session, ref TerminalSubmitState state)
        {
            string command = Machine.SubmitText;
            TerminalNode previous = _terminal.currentNode;
            state.ResolveDue = true;
            state.PreviousNode = previous;
            state.ExternalClaim = ClaimedByExternalApp(command, previous);
            state.StrippedText = TerminalSession.VanillaSubmitPrefix;
            session.WriteVanillaSubmit(command);
            _submitInFlight = true;
            return true;
        }

        /// <summary>
        /// A page's Back (Escape or Backspace, read in Update) queued a vanilla submit: arm it and
        /// run vanilla <c>OnSubmit</c> here, so it takes the path of an Enter submit (the prefix's
        /// PrepareSubmit, vanilla's TextChanged while in flight, the postfix's classification and
        /// the page's claim). An arm no end-edit took (another prefix skipped ours) is dropped with
        /// its claim, so nothing later submits it or answers to it.
        /// </summary>
        private static void SubmitForPage(TerminalSession session, string text)
        {
            Terminal terminal = _terminal;
            if (terminal == null || !Machine.ArmPageSubmit(text))
            {
                session.ClearSubmitResultClaim();
                return;
            }

            if (Verbose)
                LogVerbose($"Back queued '{text}' for vanilla: the driver submits it.");
            try
            {
                terminal.OnSubmit();
            }
            catch (Exception e)
            {
                // OnUpdate resolves the stale submit; its claim must not wait for the next one.
                session.ClearSubmitResultClaim();
                TerminalBootstrap.Log?.LogWarning($"[Terminal] Page submit '{text}' failed: {e.Message}");
            }

            if (Machine.DisarmPageSubmit())
            {
                session.ClearSubmitResultClaim();
                if (Verbose)
                    LogVerbose($"Back's submit '{text}' never reached our OnSubmit prefix: nothing was submitted.");
            }
        }

        /// <summary>
        /// A vanilla prompt owns typing: read its suffix the way ParsePlayerSentence does, only to
        /// classify the result afterwards.
        /// </summary>
        private static void NoteVanillaSubmit(ref TerminalSubmitState state)
        {
            TMP_InputField field = _terminal.screenText;
            string text = field != null ? field.text : null;
            int added = _terminal.textAdded;
            if (text == null || added <= 0 || added > text.Length)
                return; // vanilla returns without submitting (Terminal.cs:592-597)

            TerminalNode previous = _terminal.currentNode;
            state.ResolveDue = true;
            state.PreviousNode = previous;
            state.ExternalClaim = ClaimedByExternalApp(text.Substring(text.Length - added), previous);
            state.StrippedText = text.Substring(0, text.Length - added);
        }

        private static bool ClaimedByExternalApp(string command, TerminalNode current)
        {
            // An acceptAnything node never reaches ParsePlayerSentence (Terminal.cs:598-601), where
            // Interactive Terminal API's postfix opens its apps.
            return (current == null || !current.acceptAnything) && ExternalTerminalApps.ContainsApplication(command);
        }

        private static TerminalSubmitOutcome Classify(
            Terminal terminal, TerminalNode node, TerminalSubmitState state, TerminalSession session)
        {
            if (state.ExternalClaim)
                return TerminalSubmitOutcome.ExternalApp;

            // A page asked for this submit: whatever vanilla answered (a confirmation, a result, a
            // denial or nothing) renders in our frame instead of handing input to the node.
            if (session.HasSubmitResultClaim)
                return TerminalSubmitOutcome.RenderedPage;

            // A node that owns the next answer (a purchase confirmation, a free-text prompt) keeps
            // input even when vanilla rejected this one: that null parse leaves the prompt current.
            if (OwnsInput(node))
                return TerminalSubmitOutcome.InputOwningNode;

            if (IsUnanswered(terminal, node, state))
                return TerminalSubmitOutcome.NoResult;

            if (session.IsOwnPageNode(node))
                return TerminalSubmitOutcome.RenderedPage;

            return node.clearPreviousText ? TerminalSubmitOutcome.VanillaPage : TerminalSubmitOutcome.ShortResponse;
        }

        /// <summary>
        /// Vanilla answered nothing: no node, or a null parse that left the node and stripped the
        /// screen back to the text before the command (Terminal.cs:632-639).
        /// </summary>
        private static bool IsUnanswered(Terminal terminal, TerminalNode node, TerminalSubmitState state)
        {
            string text = terminal.screenText != null ? terminal.screenText.text : null;
            return node == null || (node == state.PreviousNode && string.Equals(text, state.StrippedText, StringComparison.Ordinal));
        }

        /// <summary>The node takes the next typed answer itself: a confirmation or free-text prompt.</summary>
        internal static bool OwnsInput(TerminalNode node)
        {
            return node != null && (node.acceptAnything || node.overrideOptions || node.isConfirmationNode);
        }

        /// <summary>
        /// Enter or Numpad Enter went down this frame: the only keys whose end-edit is a submit.
        /// Read from the same Input System keyboard the key polls use.
        /// </summary>
        private static bool SubmitKeyPressed()
        {
            Keyboard keyboard = Keyboard.current;
            return keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame);
        }

        private static void PollMenuKey(Keyboard keyboard)
        {
            TerminalKey key;
            if (keyboard.upArrowKey.wasPressedThisFrame)
                key = TerminalKey.Up;
            else if (keyboard.downArrowKey.wasPressedThisFrame)
                key = TerminalKey.Down;
            else if (keyboard.leftArrowKey.wasPressedThisFrame)
                key = TerminalKey.Left;
            else if (keyboard.rightArrowKey.wasPressedThisFrame)
                key = TerminalKey.Right;
            else if (keyboard.backspaceKey.wasPressedThisFrame)
                key = TerminalKey.Backspace;
            else if (keyboard.escapeKey.wasPressedThisFrame)
                key = TerminalKey.Escape;
            else if (keyboard.tabKey.wasPressedThisFrame)
                key = TerminalKey.Tab;
            else
                return;

            bool atRoot = TerminalSession.Active.IsAtRoot;
            TerminalInputCommand command = Machine.Key(key, atRoot);
            if (Verbose)
                LogVerbose($"Menu key {key} (at root: {atRoot}) -> {command}.");
            Execute(command, "menu key");
        }

        /// <summary>Escape, Tab and Backspace only: arrows never edit or leave the bar.</summary>
        private static void PollTypedKey(Keyboard keyboard)
        {
            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                ExecuteTypedKey(TerminalKey.Escape);
                return;
            }

            if (keyboard.tabKey.wasPressedThisFrame)
            {
                ExecuteTypedKey(TerminalKey.Tab);
                return;
            }

            KeyControl backspace = keyboard.backspaceKey;
            float now = Time.unscaledTime;
            if (backspace.wasPressedThisFrame)
            {
                _backspaceRepeatAt = now + BackspaceRepeatDelay;
                TerminalInputCommand erased = Machine.Erase(1);
                if (Verbose)
                    LogVerbose($"Bar key Backspace -> {erased} (repeats while held are not logged).");
                Execute(erased, "bar key");
            }
            else if (!backspace.isPressed)
            {
                _backspaceRepeatAt = -1f;
            }
            else if (_backspaceRepeatAt >= 0f && now >= _backspaceRepeatAt)
            {
                _backspaceRepeatAt = now + BackspaceRepeatInterval;
                Execute(Machine.Erase(1), "bar key");
            }
        }

        private static void ExecuteTypedKey(TerminalKey key)
        {
            int barLength = Machine.BarText.Length;
            TerminalInputCommand command = Machine.Key(key, TerminalSession.Active.IsAtRoot);
            if (Verbose)
                LogVerbose($"Bar key {key} (bar length {barLength}) -> {command}.");
            Execute(command, "bar key");
        }

        /// <summary>
        /// Carries out one machine command. <paramref name="source"/> names what produced it, for the
        /// verbose log of a key the per-frame guard did not read.
        /// </summary>
        private static void Execute(TerminalInputCommand command, string source)
        {
            TerminalSession session = TerminalSession.Active;
            switch (command)
            {
                case TerminalInputCommand.MoveUp:
                    session?.MoveSelection(-1);
                    break;
                case TerminalInputCommand.MoveDown:
                    session?.MoveSelection(1);
                    break;
                case TerminalInputCommand.PageLeft:
                    session?.SwitchPanel(-1);
                    break;
                case TerminalInputCommand.PageRight:
                    session?.SwitchPanel(1);
                    break;
                case TerminalInputCommand.Back:
                    if (session != null)
                    {
                        session.Back();
                        if (session.TryTakeQueuedSubmit(out string queued))
                            SubmitForPage(session, queued);
                    }
                    break;
                case TerminalInputCommand.Quit:
                    MarkStateChanged(source, command);
                    QuitFromMenu();
                    break;
                case TerminalInputCommand.ShowBar:
                    MarkStateChanged(source, command);
                    session?.Redraw();
                    break;
                case TerminalInputCommand.ShowMenu:
                    EnterMenu(source);
                    session?.Render();
                    break;
                case TerminalInputCommand.ShowVanillaPage:
                    MarkStateChanged(source, command);
                    Arm();
                    if (session != null)
                    {
                        session.CaptureVanillaBackdrop();
                        session.Redraw();
                    }
                    break;
                case TerminalInputCommand.HandOff:
                    MarkStateChanged(source, command);
                    if (Machine.HandoffReason == TerminalHandoffReason.Disabled)
                        HandOffDisabled();
                    else
                        HandOffToOwner();
                    break;
            }
        }

        /// <summary>Entering Menu from anywhere: our frame never sits over vanilla's picture.</summary>
        private static void EnterMenu(string source)
        {
            MarkStateChanged(source, TerminalInputCommand.ShowMenu);
            ClearVanillaMedia(_terminal);
            Arm();
        }

        /// <summary>Our menu or bar owns input again: collect typed text, Escape quits.</summary>
        private static void Arm()
        {
            SubscribeTextInput();
            if (_escapeTipShown || !CanShowKeyboardTip())
                return;

            HUDManager.Instance.ChangeControlTip(0, EscapeQuitTip, clearAllOther: true);
            _escapeTipShown = true;
        }

        /// <summary>
        /// An external app or a vanilla prompt owns input and the screen; Escape and Tab quit as in vanilla.
        /// The compact custom typography is handed back so the new owner draws in vanilla's text style.
        /// </summary>
        private static void HandOffToOwner()
        {
            UnsubscribeTextInput();
            _backspaceRepeatAt = -1f;
            _externalAppWatchFrames = 0;
            _externalAppCloseGrace = 0;
            TerminalSession.Active?.RestoreTerminalTextStyle();
            TerminalSession.Active?.RestoreVanillaCaret();
            TerminalCreditsReadout.Restore();
            RestoreVanillaTip();
        }

        /// <summary>
        /// The switch went off: never leave our frame on screen. Vanilla gets its start page and the
        /// session is forgotten, so no hook acts again until the next BeginUsingTerminal.
        /// </summary>
        private static void HandOffDisabled()
        {
            Terminal terminal = _terminal;
            RestoreVanillaTip();
            End();
            LoadStartNode(terminal);
        }

        private static void RestoreVanillaTip()
        {
            if (!_escapeTipShown)
                return;

            _escapeTipShown = false;
            if (CanShowKeyboardTip())
                HUDManager.Instance.ChangeControlTip(0, VanillaQuitTip, clearAllOther: true);
        }

        /// <summary>Keyboard players in the terminal only; vanilla's controller tip is never replaced.</summary>
        private static bool CanShowKeyboardTip()
        {
            return _terminal != null
                && _terminal.terminalInUse
                && HUDManager.Instance != null
                && StartOfRound.Instance != null
                && !StartOfRound.Instance.localPlayerUsingController;
        }

        /// <summary>
        /// What vanilla <c>LoadTerminalImage</c> (Terminal.cs:525-572) does for a node without media,
        /// plus dropping a persistent image (the radar of VIEW MONITOR), which vanilla would keep
        /// drawing over the next page. The session's open and the idle screen's draw both start here.
        /// </summary>
        internal static void ClearVanillaMedia(Terminal terminal)
        {
            if (terminal == null)
                return;

            if (terminal.videoPlayer != null)
                terminal.videoPlayer.enabled = false;
            if (terminal.terminalImage != null)
                terminal.terminalImage.enabled = false;
            terminal.displayingPersistentImage = null;
        }

        /// <summary>
        /// The accent follows the screen's own text colour (vanilla green, or another mod's recolour),
        /// captured as the session opens and as the idle screen draws.
        /// </summary>
        internal static void CaptureScreenColour(Terminal terminal)
        {
            TerminalPalette.CaptureScreenColour(
                terminal != null && terminal.screenText != null && terminal.screenText.textComponent != null
                    ? terminal.screenText.textComponent.color
                    : (Color?)null);
        }

        /// <summary>
        /// Vanilla's start page, as BeginUsingTerminal picks it (Terminal.cs:1594-1605): the switch
        /// went off under our session or under the idle screen, or the session failed to open.
        /// </summary>
        internal static void LoadStartNode(Terminal terminal)
        {
            if (terminal == null)
                return;

            try
            {
                TerminalNodesList nodes = terminal.terminalNodes;
                TerminalNode node = null;
                if (nodes != null && nodes.specialNodes != null)
                {
                    if (nodes.specialNodes.Count > 13)
                        node = nodes.specialNodes[13];
                    else if (nodes.specialNodes.Count > 1)
                        node = nodes.specialNodes[1];
                }

                if (node != null)
                    terminal.LoadNewNode(node);
                else
                    TerminalBootstrap.Log?.LogWarning("[Terminal] Could not find vanilla's start node.");

                if (terminal.terminalInUse && terminal.screenText != null)
                {
                    terminal.screenText.interactable = true;
                    terminal.screenText.ActivateInputField();
                    terminal.screenText.Select();
                }
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Terminal] Failed to restore vanilla's start page: {e.Message}");
            }
        }

        private static void QuitFromMenu()
        {
            Terminal terminal = _terminal;
            if (terminal == null)
            {
                End();
                return;
            }

            try
            {
                terminal.QuitTerminal();
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Terminal] Quit failed: {e.Message}");
            }
        }

        private static void SubscribeTextInput()
        {
            Keyboard keyboard = Keyboard.current;
            if (ReferenceEquals(keyboard, _textInputKeyboard))
                return;

            UnsubscribeTextInput();
            if (keyboard == null)
                return;

            keyboard.onTextInput += TextInputHandler;
            _textInputKeyboard = keyboard;
        }

        private static void UnsubscribeTextInput()
        {
            if (_textInputKeyboard == null)
                return;

            _textInputKeyboard.onTextInput -= TextInputHandler;
            _textInputKeyboard = null;
        }

        /// <summary>Typed characters, subscribed only while our menu or bar owns input.</summary>
        private static void OnTextInput(char character)
        {
            Terminal terminal = _terminal;
            if (terminal == null || !terminal.terminalInUse)
            {
                EndIfTerminalGone();
                return;
            }

            if (Machine.Tick(TerminalBootstrap.CustomPresentationEnabled) == TerminalInputCommand.HandOff)
            {
                MarkStateChanged("switch off", TerminalInputCommand.HandOff);
                HandOffDisabled();
                return;
            }

            if (TerminalSession.Active == null)
                return;

            TerminalInputCommand command = Machine.TypeChar(character);
            if (Verbose)
                LogVerbose($"Text input U+{(int)character:X4} in {Machine.State} -> {command}.");
            Execute(command, "text input");
        }

        private static void MarkStateChanged(string source, TerminalInputCommand command)
        {
            _stateChangedFrame = Time.frameCount;
            _stateChangedBy = source;
            _stateChangedCommand = command;
        }

        /// <summary>Verbose only: names a navigation key the per-frame guard left unread.</summary>
        private static void LogSkippedKey(Keyboard keyboard)
        {
            string key;
            if (keyboard.escapeKey.wasPressedThisFrame)
                key = "Escape";
            else if (keyboard.tabKey.wasPressedThisFrame)
                key = "Tab";
            else if (keyboard.backspaceKey.wasPressedThisFrame)
                key = "Backspace";
            else if (keyboard.upArrowKey.wasPressedThisFrame)
                key = "Up";
            else if (keyboard.downArrowKey.wasPressedThisFrame)
                key = "Down";
            else if (keyboard.leftArrowKey.wasPressedThisFrame)
                key = "Left";
            else if (keyboard.rightArrowKey.wasPressedThisFrame)
                key = "Right";
            else
                return;

            LogVerbose($"{key} not read in {Machine.State}: the state already changed this frame ({_stateChangedBy} -> {_stateChangedCommand}).");
        }

        /// <summary>
        /// <c>General</c> / <c>Verbose Logging</c>. Checked before a message is built, and only on a
        /// key press or a hook event, never on an idle frame.
        /// </summary>
        private static bool Verbose => ShipSystemsBootstrap.VerboseLogging?.Value == true;

        private static void LogVerbose(string message)
        {
            TerminalBootstrap.Log?.LogInfo("[Terminal.Input] " + message);
        }
    }
}
