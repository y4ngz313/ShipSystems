using System;
using UnityEngine;

using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// D33 (#1560): while <c>Terminal</c> / <c>Enable Custom Terminal</c> is on, the custom home is
    /// also the terminal's idle screen. It is drawn when the terminal starts and after the player
    /// quits, redrawn after any foreign idle write and when credits or fuel change, and released
    /// (vanilla's text style back, vanilla's credits numeral shown again) the moment the local player
    /// uses the terminal or another mod's app owns it. Turning the switch off hands the screen back
    /// with vanilla's start page. The decisions are <see cref="TerminalIdleOwnership"/>'s; this class
    /// reads their inputs from the live terminal and carries the actions out through an idle
    /// presenter (<see cref="TerminalSession.CreateIdlePresenter"/>). Local presentation only:
    /// nothing is networked, and idle is not "in use" (<c>TerminalUseSignal</c> never hears of
    /// it).
    /// </summary>
    internal static class TerminalIdlePresentation
    {
        // Backstop for changes no hook reports (credits, fuel, the switch, an app closing, a direct
        // write): four checks a second, nothing allocated while nothing changed.
        private const float TickInterval = 0.25f;

        private static readonly TerminalIdleOwnership Ownership = new TerminalIdleOwnership();
        private static TerminalSession _presenter;
        private static float _nextTick;
        // A terminal whose idle draw or release threw: vanilla and other mods keep its idle screen
        // until it is replaced, instead of a failing redraw every tick.
        private static Terminal _failed;

        /// <summary>The idle screen is being written: vanilla <c>TextChanged</c> must not count it as typing.</summary>
        internal static bool IsWriting => _presenter != null && _presenter.IsRendering;

        /// <summary>
        /// Evaluates the idle screen of <paramref name="terminal"/> now. <paramref name="hook"/> names
        /// the caller for the warning a failure logs; a failure releases the screen.
        /// </summary>
        internal static void Evaluate(Terminal terminal, string hook)
        {
            // A hook raised by our own idle write (another mod's TextChanged listener) waits for it.
            if (terminal == null || ReferenceEquals(terminal, _failed) || IsWriting)
                return;

            try
            {
                bool enabled = TerminalBootstrap.CustomPresentationEnabled;
                // Off and nothing held: vanilla and other terminal mods keep their screen untouched.
                if (!enabled && !Ownership.Owned)
                    return;

                Apply(terminal, Ownership.Evaluate(terminal, Inputs(terminal, enabled)));
            }
            catch (Exception e)
            {
                Fail(terminal, hook, e);
            }
        }

        /// <summary>The Update postfix: at most one evaluation every <see cref="TickInterval"/> seconds.</summary>
        internal static void Tick(Terminal terminal)
        {
            float now = Time.unscaledTime;
            if (now < _nextTick)
                return;

            _nextTick = now + TickInterval;
            Evaluate(terminal, "Update");
        }

        /// <summary>
        /// Scene unload: forgets an idle screen whose terminal was destroyed (leaving the game), which
        /// shows vanilla's credits numeral again; the style restore only touches a screen that still
        /// exists. A moon unloading under the ship's live terminal changes nothing.
        /// </summary>
        internal static void ForgetIfTerminalGone()
        {
            try
            {
                // Unity null checks: true for a destroyed terminal.
                if (Ownership.Owned && Ownership.Terminal == null)
                    Release();
                if (_failed == null)
                    _failed = null;
            }
            catch (Exception e)
            {
                _presenter = null;
                TerminalBootstrap.Log?.LogWarning($"[Terminal] Releasing the idle screen on scene unload failed: {e.Message}");
            }
        }

        /// <summary>Module shutdown: releases whatever is held.</summary>
        internal static void Forget()
        {
            _failed = null;
            try
            {
                Release();
            }
            catch (Exception e)
            {
                _presenter = null;
                TerminalBootstrap.Log?.LogWarning($"[Terminal] Releasing the idle screen failed: {e.Message}");
            }
        }

        /// <summary>
        /// In use: the local player's flag (vanilla's own test) or our input machine still holding a
        /// session. The app query, the header read and the overwrite check only run when their answer
        /// can matter, and allocate nothing.
        /// </summary>
        private static TerminalIdleInputs Inputs(Terminal terminal, bool enabled)
        {
            bool inUse = terminal.terminalInUse || TerminalInputDriver.Machine.State != TerminalInputState.Inactive;
            bool appOwns = enabled && !inUse && ExternalTerminalApps.IsAppOpen();
            bool drawn = DrawnOn(terminal);
            bool statusChanged = drawn && !TerminalHeaderStatus.Read(terminal).Equals(_presenter.Header);
            bool overwritten = !drawn || !ReferenceEquals(ScreenText(terminal), _presenter.IdleText);
            return new TerminalIdleInputs(enabled, inUse, appOwns, statusChanged, overwritten);
        }

        private static bool DrawnOn(Terminal terminal)
        {
            return _presenter != null && _presenter.Presents(terminal);
        }

        private static string ScreenText(Terminal terminal)
        {
            return terminal.screenText != null ? terminal.screenText.text : null;
        }

        private static void Apply(Terminal terminal, TerminalIdleAction action)
        {
            switch (action)
            {
                case TerminalIdleAction.Draw:
                    if (!DrawnOn(terminal))
                    {
                        DropPresenter();
                        _presenter = TerminalSession.CreateIdlePresenter(terminal);
                    }
                    _presenter.DrawIdle(TerminalHeaderStatus.Read(terminal));
                    break;
                case TerminalIdleAction.ReleaseToStartPage:
                {
                    // Vanilla's start page replaces our frame only; a write already there (vanilla's
                    // or another mod's open, a foreign page) stays. The switch is off and nothing is
                    // held now, so the LoadNewNode postfix this raises does nothing.
                    bool ownFrameShown = DrawnOn(terminal) && ReferenceEquals(ScreenText(terminal), _presenter.IdleText);
                    DropPresenter();
                    if (ownFrameShown)
                        TerminalInputDriver.LoadStartNode(terminal);
                    break;
                }
                default:
                    // Release, or a replaced terminal the ownership let go of before deciding.
                    if (!Ownership.Owned)
                        DropPresenter();
                    break;
            }
        }

        private static void Release()
        {
            Ownership.Forget();
            DropPresenter();
        }

        private static void DropPresenter()
        {
            TerminalSession presenter = _presenter;
            _presenter = null;
            presenter?.ReleaseIdle();
        }

        private static void Fail(Terminal terminal, string hook, Exception e)
        {
            _failed = terminal;
            TerminalBootstrap.Log?.LogWarning($"[Terminal] Idle screen ({hook}) failed; vanilla and other mods keep this terminal's idle screen: {e.Message}");
            try
            {
                Release();
            }
            catch (Exception cleanup)
            {
                _presenter = null;
                TerminalBootstrap.Log?.LogWarning($"[Terminal] Releasing the idle screen failed: {cleanup.Message}");
            }
        }
    }
}
