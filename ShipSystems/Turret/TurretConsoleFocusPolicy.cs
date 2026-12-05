namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7a2: the console focus decisions the Unity partials (<c>TurretConsole.Focus.cs</c>,
    /// <c>TurretConsole.Aim.cs</c>) take each frame, without Unity types so the regression project
    /// links this file directly.
    /// </summary>
    internal static class TurretConsoleFocusPolicy
    {
        /// <summary>The body counts as arrived at the operator stand this close (horizontal metres).</summary>
        internal const float ClaimArriveMetres = 0.25f;

        /// <summary>The claim goes out this long after focus even if the body has not arrived.</summary>
        internal const float ClaimMaxWaitSeconds = 0.6f;

        /// <summary>
        /// A return blend farther than this from the anchor (a teleport moved the body) snaps instead
        /// of sweeping the camera across the map.
        /// </summary>
        internal const float ReturnSnapMetres = 3f;

        /// <summary>
        /// A trigger must look stale this long before it is reset: longer than the round trip that
        /// brings a new remote user's or a quitting user's RPCs in.
        /// </summary>
        internal const float StaleTriggerGraceSeconds = 1f;

        /// <summary>
        /// The host measures claim reach from the player's feet to the operator stand, and the
        /// trigger's body lock (InteractTrigger.LateUpdate, 20/s) needs a moment to get there, so the
        /// claim waits for arrival or <see cref="ClaimMaxWaitSeconds"/>, and is sent once.
        /// </summary>
        internal static bool ShouldSendClaim(bool claimSent, float secondsSinceFocus, float horizontalDistanceToStand)
        {
            if (claimSent)
                return false;
            return horizontalDistanceToStand <= ClaimArriveMetres || secondsSinceFocus >= ClaimMaxWaitSeconds;
        }

        /// <summary>
        /// Why a running focus must end now, in precedence order: death, the firing cutscene (round
        /// reset), take-off or orbit, then any other cancel of the trigger's special animation
        /// (teleport, another user, a missed cancel). None keeps the focus.
        /// </summary>
        internal static TurretConsoleExit ResolveAbort(
            bool playerDead, bool shipLeaving, bool inShipPhase, bool firingCutscene, bool cancelledByTrigger)
        {
            if (playerDead)
                return TurretConsoleExit.Died;
            if (firingCutscene)
                return TurretConsoleExit.RoundReset;
            if (shipLeaving || inShipPhase)
                return TurretConsoleExit.ShipLeaving;
            if (cancelledByTrigger)
                return TurretConsoleExit.Cancelled;
            return TurretConsoleExit.None;
        }

        /// <summary>A turret that is not available with no named reason is shown as offline.</summary>
        internal static TurretConsoleBlock EffectiveBlock(TurretConsoleBlock block, bool available)
        {
            return block == TurretConsoleBlock.None && !available ? TurretConsoleBlock.Offline : block;
        }

        /// <summary>Only an idle console with nothing blocking it can be used; never while this peer focuses it.</summary>
        internal static bool TriggerInteractable(TurretConsoleFocusState state, TurretConsoleBlock block)
        {
            return state == TurretConsoleFocusState.Idle && TurretConsoleRules.CanOperate(block);
        }

        /// <summary>
        /// The local operator's own console trigger shows no hover tip and no hand cursor for as long
        /// as this peer is focused (Claiming or Operating): the tip would offer the operator the
        /// console they are already using. Every other peer, and the idle local peer, keep theirs.
        /// </summary>
        internal static bool TriggerHoverHidden(TurretConsoleFocusState state)
        {
            return state != TurretConsoleFocusState.Idle;
        }

        /// <summary>
        /// #1560 U2: what the console publishes to the HUD's turret-focus signal
        /// (<c>Y4NGZCore.Modules.Hud.TurretFocusSignal</c>): focused for as long as this peer is
        /// Claiming or Operating, so the HUD dims from the interact on, before the claim lands;
        /// every exit returns the machine to Idle, which publishes unfocused.
        /// </summary>
        internal static bool SignalsFocus(TurretConsoleFocusState state)
        {
            return state != TurretConsoleFocusState.Idle;
        }

        /// <summary>
        /// The non-interactable trigger's tip (what vanilla shows on the hovered trigger while it
        /// cannot be used): the block's reason, or <see cref="string.Empty"/> while the hover is
        /// hidden. Never null: vanilla runs string replaces on the text it copies.
        /// </summary>
        internal static string DisabledHoverTip(TurretConsoleFocusState state, TurretConsoleBlock block)
        {
            return TriggerHoverHidden(state) ? string.Empty : TurretConsoleRules.HoverText(block);
        }

        /// <summary>
        /// The trigger's operate hint: the action, then the bound Interact key's token (<c>[E]</c>, <c>[Left Mouse]</c>,
        /// <c>[unbound]</c>) as <c>BindingLabel.Token</c> names it. The token is a resolved key, never vanilla's
        /// interact placeholder, so the hover table passes it unchanged on a keyboard and a controller.
        /// </summary>
        internal static string OperateHint(string token)
        {
            return TurretConsoleRules.OperateLabel + " : " + token;
        }

        /// <summary>The exits that tell the player why the turret was not theirs.</summary>
        internal static bool ShowsRefusalTip(TurretConsoleExit exit)
        {
            return exit == TurretConsoleExit.Refused
                || exit == TurretConsoleExit.ClaimFailed
                || exit == TurretConsoleExit.ClaimTimedOut;
        }

        /// <summary>
        /// Chat holds the keys while it is open, and on the frame after it closed: vanilla's chat
        /// ESC (HUDManager.OpenMenu_performed) clears isTypingChat in the input callback, before the
        /// console polls the same press.
        /// </summary>
        internal static bool ChatHoldsInput(bool typingChat, bool typedChatLastFrame)
        {
            return typingChat || typedChatLastFrame;
        }

        internal static bool AcceptsQuitInput(TurretConsoleFocusState state, bool chatHoldsInput)
        {
            return state != TurretConsoleFocusState.Idle && !chatHoldsInput;
        }

        internal static bool AcceptsAimInput(TurretConsoleFocusState state, bool chatHoldsInput, bool quickMenuOpen)
        {
            return state == TurretConsoleFocusState.Operating && !chatHoldsInput && !quickMenuOpen;
        }

        /// <summary>
        /// #1760 W14-D: a gun-select press switches guns under the aim gate (<see cref="AcceptsAimInput"/>), and only to a
        /// gun that stands: a gun that is not spawned has no view to switch to (the focus would end on the missing view).
        /// </summary>
        internal static bool AcceptsSideSelect(
            TurretConsoleFocusState state, bool chatHoldsInput, bool quickMenuOpen, bool requestedSpawned)
        {
            return AcceptsAimInput(state, chatHoldsInput, quickMenuOpen) && requestedSpawned;
        }

        /// <summary>The terminal's FOV (PlayerControllerB.Update): toward 60 at 6/s.</summary>
        internal static float StepFov(float fov, float dt)
        {
            return TurretConsoleRules.Ease(fov, TurretConsoleRules.TerminalFov, TurretConsoleRules.FovEaseRate, dt);
        }

        /// <summary>The return blend snaps for a dead player or a head far from the anchor.</summary>
        internal static bool ShouldSnapReturn(bool playerDead, float headToAnchorMetres)
        {
            return playerDead || headToAnchorMetres > ReturnSnapMetres;
        }

        /// <summary>
        /// Whether one player really is in the console trigger's animation, from the fields each peer
        /// can trust. The local player: inSpecialInteractAnimation, which the trigger sets and clears
        /// with its own animation (a late UpdateUsedByPlayerClientRpc echo re-points
        /// currentTriggerInAnimationWith after a quit). A remote player: currentTriggerInAnimationWith,
        /// which arrives with the trigger's own UpdateUsedByPlayerClientRpc and is cleared by its
        /// StopUsingClientRpc (their inSpecialInteractAnimation comes over a separate PlayerControllerB
        /// RPC and can lag), while they are still controlled (a disconnect clears isPlayerControlled
        /// and nothing else) and alive.
        /// </summary>
        internal static bool PlayerHoldsTrigger(
            bool isLocal, bool pointsAtTrigger, bool inSpecialAnimation, bool controlled, bool dead)
        {
            if (!pointsAtTrigger)
                return false;
            return isLocal ? inSpecialAnimation : controlled && !dead;
        }

        /// <summary>
        /// The trigger says it is playing (so InteractTrigger.Interact refuses everyone) while this
        /// peer is not focused, nobody holds it and nobody holds the turret.
        /// </summary>
        internal static bool TriggerLooksStale(
            TurretConsoleFocusState state, bool triggerPlaying, bool anyoneHoldsTrigger, bool turretOperated)
        {
            return state == TurretConsoleFocusState.Idle && triggerPlaying && !anyoneHoldsTrigger && !turretOperated;
        }

        /// <summary>
        /// Advances the stale timer (<paramref name="staleSince"/>, NaN while not stale). True once,
        /// when the trigger has looked stale for the whole <see cref="StaleTriggerGraceSeconds"/>, so a
        /// user whose RPCs are still arriving is never reset.
        /// </summary>
        internal static bool ShouldClearStaleTrigger(bool stale, float now, ref float staleSince)
        {
            if (!stale)
            {
                staleSince = float.NaN;
                return false;
            }

            if (float.IsNaN(staleSince))
            {
                staleSince = now;
                return false;
            }

            if (now - staleSince < StaleTriggerGraceSeconds)
                return false;

            staleSince = float.NaN;
            return true;
        }
    }
}
