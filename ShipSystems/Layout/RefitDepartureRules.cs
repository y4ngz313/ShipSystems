namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>What the host does with a start-lever departure request (#1560 D43).</summary>
    internal enum LeverStartDecision
    {
        // Let vanilla start the round.
        Proceed = 0,
        // Veto the start and run the due layout refit; the departure resumes when it succeeds.
        BeginRefit = 1,
        // Veto the start: a refit transition is already on screen.
        HoldActive = 2,
    }

    /// <summary>What the host does once a held refit departure has an outcome.</summary>
    internal enum RefitHoldAction
    {
        None = 0,
        // Re-run the vanilla lever start once.
        ResumeDeparture = 1,
        // Return the lever un-pulled and interactable on every machine.
        ResetLever = 2,
        // ResetLever for a refit that never reported an outcome; the host also marks it
        // failed, so the next pull departs.
        ResetLeverAfterLostRefit = 3,
    }

    /// <summary>
    /// One lever pull = refit + departure (#1560 D43). Pure decisions for the start-lever
    /// seam in <c>CommandPatches</c>; the controller supplies the vanilla and refit state.
    /// </summary>
    internal static class RefitDepartureRules
    {
        /// <summary>
        /// Mirrors the <c>StartMatchLever.StartGame</c> gates (StartMatchLever.cs:213-238): true
        /// only when vanilla would go on to call <c>StartOfRound.StartGame</c>.
        /// </summary>
        public static bool HostLeverWouldStart(
            bool travellingToNewLevel,
            bool inShipPhase,
            bool beganLoadingNewLevel,
            bool extraScenesLoaded,
            bool dungeonGenerating,
            bool enoughPlayers,
            bool allPlayersLoaded)
        {
            return !travellingToNewLevel
                && inShipPhase
                && !beganLoadingNewLevel
                && !extraScenesLoaded
                && !dungeonGenerating
                && enoughPlayers
                && allPlayersLoaded;
        }

        /// <summary>Mirrors the <c>StartOfRound.StartGameServerRpc</c> gate (StartOfRound.cs:2761).</summary>
        public static bool ServerRpcWouldStart(bool allPlayersLoaded, bool travellingToNewLevel)
        {
            return allPlayersLoaded && !travellingToNewLevel;
        }

        /// <summary>
        /// The host's verdict on a departure request. A client never decides; a pull vanilla
        /// would refuse anyway is left to vanilla.
        /// </summary>
        public static LeverStartDecision Decide(
            bool isServer,
            bool inOrbit,
            bool vanillaWouldStart,
            bool refitActive,
            bool refitDue)
        {
            if (!isServer)
                return LeverStartDecision.Proceed;
            if (refitActive)
                return LeverStartDecision.HoldActive;
            if (!inOrbit || !vanillaWouldStart)
                return LeverStartDecision.Proceed;
            return refitDue ? LeverStartDecision.BeginRefit : LeverStartDecision.Proceed;
        }

        /// <summary>
        /// After the host re-ran the vanilla start: nothing more when the departure began or a
        /// new hold took over, otherwise the lever is reset.
        /// </summary>
        public static RefitHoldAction AfterResume(bool departureBegan, bool newHoldStarted)
        {
            return departureBegan || newHoldStarted ? RefitHoldAction.None : RefitHoldAction.ResetLever;
        }
    }

    /// <summary>
    /// Host: the departure held for one lever refit, from the veto until its outcome is
    /// acted on. An outcome never reported (exception, abandoned coroutine) counts as failed.
    /// </summary>
    internal sealed class RefitDepartureHold
    {
        // Null while the outcome is pending.
        private bool? _succeeded;

        public bool IsHolding { get; private set; }

        public ShipLayoutType Layout { get; private set; } = ShipLayoutType.Vanilla;

        /// <summary>A new hold with its outcome pending; replaces any previous hold.</summary>
        public void Begin(ShipLayoutType layout)
        {
            IsHolding = true;
            Layout = layout;
            _succeeded = null;
        }

        /// <summary>Ignored unless this hold is for <paramref name="layout"/>.</summary>
        public void ReportOutcome(ShipLayoutType layout, bool succeeded)
        {
            if (!IsHolding || layout != Layout)
                return;

            _succeeded = succeeded;
        }

        /// <summary>
        /// Nothing while there is no hold or the transition still runs (the hold is kept).
        /// Otherwise clears the hold, exactly once, and returns: nothing when the ship has left
        /// orbit, the resume on success, the lever reset on a reported failure, and the lever
        /// reset after a lost refit when no outcome was ever reported.
        /// </summary>
        public RefitHoldAction Resolve(bool transitionRunning, bool stillInOrbit)
        {
            if (!IsHolding || transitionRunning)
                return RefitHoldAction.None;

            bool? outcome = _succeeded;
            Clear();

            if (!stillInOrbit)
                return RefitHoldAction.None;
            if (outcome == true)
                return RefitHoldAction.ResumeDeparture;
            if (outcome == false)
                return RefitHoldAction.ResetLever;
            return RefitHoldAction.ResetLeverAfterLostRefit;
        }

        /// <summary>Disconnect and StartOfRound.Awake.</summary>
        public void Clear()
        {
            IsHolding = false;
            Layout = ShipLayoutType.Vanilla;
            _succeeded = null;
        }
    }
}
