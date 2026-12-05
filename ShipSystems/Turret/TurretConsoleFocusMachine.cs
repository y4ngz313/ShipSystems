namespace Y4NGZCompany.ShipSystems.Turret
{
    internal enum TurretConsoleFocusState : byte
    {
        Idle = 0,
        Claiming = 1,
        Operating = 2,
    }

    /// <summary>Why the local player left the console.</summary>
    internal enum TurretConsoleExit : byte
    {
        None = 0,
        Quit = 1,
        Refused = 2,
        ClaimFailed = 3,
        ClaimTimedOut = 4,
        HostReleased = 5,
        Died = 6,
        ShipLeaving = 7,
        RoundReset = 8,
        Despawned = 9,
        Cancelled = 10,
    }

    /// <summary>What the caller must do after one focus machine call.</summary>
    internal readonly struct TurretConsoleStep
    {
        internal static readonly TurretConsoleStep None = new TurretConsoleStep(false, false, false, TurretConsoleExit.None);

        internal readonly bool StartedOperating;
        internal readonly bool CallRelease;
        internal readonly bool Unfocus;
        internal readonly TurretConsoleExit Exit;

        internal TurretConsoleStep(bool startedOperating, bool callRelease, bool unfocus, TurretConsoleExit exit)
        {
            StartedOperating = startedOperating;
            CallRelease = callRelease;
            Unfocus = unfocus;
            Exit = exit;
        }
    }

    /// <summary>
    /// #1560 S7a2: the local player's focus on the turret console (Idle, Claiming, Operating) as a
    /// pure state machine. The caller polls it each frame with what it observes (the turret view,
    /// the local claim intent) and acts on the returned step; it never moves on an S7a1 event, so an
    /// intermediate "no operator" during a quick re-claim cannot end a focus.
    /// </summary>
    internal sealed class TurretConsoleFocusMachine
    {
        internal TurretConsoleFocusState State { get; private set; }

        internal float FocusStartedAt { get; private set; }

        internal float LastExitAt { get; private set; } = float.NegativeInfinity;

        /// <summary>Idle to Claiming; false and unchanged when a focus is already running.</summary>
        internal bool TryBeginFocus(float now)
        {
            if (State != TurretConsoleFocusState.Idle)
                return false;
            State = TurretConsoleFocusState.Claiming;
            FocusStartedAt = now;
            return true;
        }

        /// <summary>Result of the claim request the caller sent right after beginning focus.</summary>
        internal TurretConsoleStep ClaimSent(bool sent, float now)
        {
            if (sent || State != TurretConsoleFocusState.Claiming)
                return TurretConsoleStep.None;
            return Leave(TurretConsoleExit.ClaimFailed, now, false);
        }

        internal TurretConsoleStep Tick(float now, bool viewPresent, bool claimActive)
        {
            switch (State)
            {
                case TurretConsoleFocusState.Claiming:
                    if (viewPresent)
                    {
                        State = TurretConsoleFocusState.Operating;
                        return new TurretConsoleStep(true, false, false, TurretConsoleExit.None);
                    }

                    if (!claimActive)
                        return Leave(TurretConsoleExit.Refused, now, true);
                    if (now - FocusStartedAt > TurretConsoleRules.ClaimTimeoutSeconds)
                        return Leave(TurretConsoleExit.ClaimTimedOut, now, true);
                    return TurretConsoleStep.None;

                case TurretConsoleFocusState.Operating:
                    return viewPresent
                        ? TurretConsoleStep.None
                        : Leave(TurretConsoleExit.HostReleased, now, true);

                default:
                    return TurretConsoleStep.None;
            }
        }

        /// <summary>Leave from any non-Idle state for a local reason; idempotent in Idle.</summary>
        internal TurretConsoleStep Abort(TurretConsoleExit reason, float now)
        {
            if (State == TurretConsoleFocusState.Idle)
                return TurretConsoleStep.None;
            return Leave(reason, now, true);
        }

        internal TurretConsoleStep Quit(float now)
        {
            return Abort(TurretConsoleExit.Quit, now);
        }

        /// <summary>The Interact press that focused the console must not also quit it.</summary>
        internal bool InteractShouldQuit(float now)
        {
            return State != TurretConsoleFocusState.Idle
                && now - FocusStartedAt >= TurretConsoleRules.InteractQuitGuardSeconds;
        }

        internal bool SuppressQuickMenu(float now)
        {
            return State != TurretConsoleFocusState.Idle
                || now - LastExitAt < TurretConsoleRules.QuickMenuGuardSeconds;
        }

        private TurretConsoleStep Leave(TurretConsoleExit reason, float now, bool callRelease)
        {
            State = TurretConsoleFocusState.Idle;
            LastExitAt = now;
            return new TurretConsoleStep(false, callRelease, true, reason);
        }
    }
}
