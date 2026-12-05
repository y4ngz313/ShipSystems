namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>What the idle presentation owner does after one evaluation.</summary>
    internal enum TerminalIdleAction
    {
        /// <summary>Nothing changes: the idle screen is never rewritten every frame.</summary>
        None,
        /// <summary>Draw the custom home as the idle screen: a takeover, or a refresh of the screen it owns.</summary>
        Draw,
        /// <summary>Hand the screen to its new owner (our session, a vanilla page, another mod's app) as it is.</summary>
        Release,
        /// <summary>The switch went off: hand the screen back and show vanilla's start page.</summary>
        ReleaseToStartPage,
    }

    /// <summary>The facts one idle evaluation decides on; the Unity-facing owner reads them from the terminal.</summary>
    internal readonly struct TerminalIdleInputs
    {
        internal TerminalIdleInputs(bool enabled, bool localInUse, bool externalAppOwns, bool statusChanged, bool screenOverwritten)
        {
            Enabled = enabled;
            LocalInUse = localInUse;
            ExternalAppOwns = externalAppOwns;
            StatusChanged = statusChanged;
            ScreenOverwritten = screenOverwritten;
        }

        /// <summary><c>Terminal</c> / <c>Enable Custom Terminal</c> is on.</summary>
        internal bool Enabled { get; }

        /// <summary>The local player uses the terminal, or our input machine still owns a session.</summary>
        internal bool LocalInUse { get; }

        /// <summary>Another terminal mod's app (Interactive Terminal API, OpenLib menu) owns the screen.</summary>
        internal bool ExternalAppOwns { get; }

        /// <summary>The header's credits or fuel differ from what the idle frame last drew.</summary>
        internal bool StatusChanged { get; }

        /// <summary>The screen text is no longer the idle frame's last write: a foreign idle write.</summary>
        internal bool ScreenOverwritten { get; }
    }

    /// <summary>
    /// D33 (#1560): decides who presents a terminal nobody uses. While the custom terminal is on and
    /// no session, vanilla page or other mod's app owns the screen, the custom home is the idle
    /// screen; it is drawn on a takeover and redrawn only when the header changed or someone else
    /// wrote the screen. It also owns vanilla's top-right credits numeral while it holds the screen:
    /// hidden on every draw, restored on every release. No Unity calls, so the regression suite
    /// runs it against stub terminals.
    /// </summary>
    internal sealed class TerminalIdleOwnership
    {
        private Terminal _terminal;

        /// <summary>The idle screen is ours.</summary>
        internal bool Owned { get; private set; }

        /// <summary>The terminal whose idle screen is ours; null when nothing is owned.</summary>
        internal Terminal Terminal => _terminal;

        /// <summary>
        /// One evaluation. A different terminal than the owned one (a replacement) releases the old one
        /// first. Off: release to vanilla's start page, never draw or hide. In use or owned by another
        /// app: release. Otherwise take the screen over, or redraw it when the header changed or the
        /// screen was overwritten.
        /// </summary>
        internal TerminalIdleAction Evaluate(Terminal terminal, TerminalIdleInputs inputs)
        {
            if (terminal == null)
                return Forget();

            if (Owned && !ReferenceEquals(terminal, _terminal))
                Forget();

            if (!inputs.Enabled)
                return Owned ? Drop(TerminalIdleAction.ReleaseToStartPage) : TerminalIdleAction.None;

            if (inputs.LocalInUse || inputs.ExternalAppOwns)
                return Owned ? Drop(TerminalIdleAction.Release) : TerminalIdleAction.None;

            if (!Owned)
            {
                Owned = true;
                _terminal = terminal;
                TerminalCreditsReadout.Hide(terminal);
                return TerminalIdleAction.Draw;
            }

            if (!inputs.StatusChanged && !inputs.ScreenOverwritten)
                return TerminalIdleAction.None;

            TerminalCreditsReadout.Hide(terminal);
            return TerminalIdleAction.Draw;
        }

        /// <summary>
        /// Drops ownership without asking anything: the terminal was destroyed, its scene unloaded, it
        /// was replaced, or a hook failed. Release when something was owned, else None.
        /// </summary>
        internal TerminalIdleAction Forget()
        {
            return Owned ? Drop(TerminalIdleAction.Release) : TerminalIdleAction.None;
        }

        private TerminalIdleAction Drop(TerminalIdleAction action)
        {
            Owned = false;
            _terminal = null;
            TerminalCreditsReadout.Restore();
            return action;
        }
    }
}
