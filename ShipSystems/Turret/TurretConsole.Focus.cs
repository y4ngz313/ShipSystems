using System;
using GameNetcodeStuff;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Bindings;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7a2 focus: the local player operates the console like the vanilla terminal. The
    /// trigger's special animation (configured by the furniture) locks the body on
    /// <see cref="OperatorStand"/> and blocks movement, items, emotes and interact; this partial adds
    /// the look lock, the camera blend onto <see cref="OperatorAnchor"/> with the terminal's FOV, the
    /// claim (sent from Update once the body arrived, never from an event), every way out, and the
    /// trigger's interactability and tips on every peer. <see cref="TurretConsoleFocusMachine"/> owns
    /// the state; <see cref="TurretConsoleFocusPolicy"/> the per-frame decisions.
    /// </summary>
    // 10000 (whole class, so Update too): the camera write must come after every default-order (0)
    // LateUpdate that moves the gameplay camera in the same frame: PlayerControllerB.LateUpdate
    // (PlayerLookInput sets the camera's local rotation, and the camera container follows) and
    // InteractTrigger.LateUpdate (the 20/s body lock carries the camera's parents).
    // TickFocus then also runs after PlayerControllerB.Update, so it sees this frame's death,
    // animation and chat flags. It stays below the 32000 of the CCTV camera stabiliser, which only
    // runs after a CCTV monitor exit and never while this console is focused.
    [DefaultExecutionOrder(10000)]
    internal sealed partial class TurretConsole
    {
        private const string FocusTipHeader = "Turret";
        private const string FocusLogPrefix = "[ShipSystems.TurretConsole] ";

        // The control tips, composed from the bound keys and written straight into
        // HUDManager.controlTipLines: fire (ActivateItem), the gun switch (previous and next gun; left out
        // while neither is bound, as on a controller) and quit (OpenMenu). Each text is rebuilt only when
        // one of the labels it was composed from changes reference.
        private static string _tipFireToken;
        private static string _tipPreviousLabel;
        private static string _tipNextLabel;
        private static string _tipQuitToken;
        private static string _tipFire;
        private static string _tipSwitch;
        private static string _tipQuit;

        // The operate hint and the Interact token it was composed from.
        private static string _operateToken;
        private static string _operateHint;

        // Vanilla subscribes the same actions through InputSystem.actions (PlayerControllerB.OnEnable);
        // legacy UnityEngine.Input is disabled. Resolved once per process.
        private static InputAction _focusOpenMenuAction;
        private static InputAction _focusInteractAction;
        private static InputAction _focusActivateItemAction;
        private static bool _focusInputResolved;

        // #1560 U2: the console whose focus last published the HUD's turret focus, so a scene
        // unload can tell a live focus from a flag its console left behind. Null while none.
        private static TurretConsole _focusSignalOwner;

        private readonly TurretConsoleFocusMachine _focusMachine = new TurretConsoleFocusMachine();
        private readonly TurretConsoleCameraBlend _camBlend = new TurretConsoleCameraBlend();
        private readonly TurretConsoleBodyMask _bodyMask = new TurretConsoleBodyMask();

        private UnityAction<PlayerControllerB> _focusBeginHandler;
        private UnityAction<PlayerControllerB> _focusCancelHandler;
        private Action<ShotResult> _focusShotHandler;
        private bool _focusSubscribed;
        private float _focusNextTriggerRefreshAt;
        private float _focusStaleTriggerSince = float.NaN;

        // The focus in flight; null while Idle.
        private PlayerControllerB _focusPlayer;
        private bool _focusClaimSent;
        private bool _focusCancelled;
        private bool _focusTypedLastFrame;
        private bool _focusLookLocked;
        private bool _focusSavedDisableLook;
        private bool _focusShotRefusalPending;
        private ShipTurretShotReason _focusShotRefusal;
        private bool _focusTipsPending;

        // The camera blend outlives the focus by the return blend.
        private PlayerControllerB _camPlayer;
        private Camera _camCamera;
        private Transform _camTransform;
        private Vector3 _camSavedLocalPosition;
        private float _camSavedEulerY;
        private float _camSavedEulerZ;
        private float _camFov;

        // The player the body mask was applied to; the camera references can be gone before the mask.
        private PlayerControllerB _bodyPlayer;

        private static float FocusNow => Time.unscaledTime;

        /// <summary>
        /// The quick menu stays shut while any console is focused and for vanilla's 0.25 s after the
        /// quit (PlayerControllerB.OpenMenu_performed), so the menu press that quits does not open it.
        /// </summary>
        internal static bool SuppressesQuickMenu()
        {
            float now = FocusNow;
            for (int i = 0; i < Enabled.Count; i++)
            {
                TurretConsole console = Enabled[i];
                if (console != null && console._focusMachine.SuppressQuickMenu(now))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// #1560 U2: the stranded-flag guard for the HUD's turret focus, as
        /// <c>TerminalInputDriver.EndIfTerminalGone</c> is for the terminal. Leaving the game destroys
        /// the console, and an exit that threw before <see cref="ApplyFocusStep"/> skips its publish,
        /// so the scene unload resets a flag whose console is gone or no longer focused. A live,
        /// focused console keeps it.
        /// </summary>
        internal static void EndFocusSignalIfConsoleGone()
        {
            if (!Y4NGZCore.Modules.Hud.TurretFocusSignal.IsFocused)
                return;

            TurretConsole owner = _focusSignalOwner;
            if (owner != null && TurretConsoleFocusPolicy.SignalsFocus(owner._focusMachine.State))
                return;

            _focusSignalOwner = null;
            Y4NGZCore.Modules.Hud.TurretFocusSignal.Reset();
        }

        partial void InitializeFocus()
        {
            EnsureFocusHandlers();
            InteractTrigger trigger = Trigger;
            if (trigger != null)
            {
                if (trigger.onInteractEarly == null)
                    trigger.onInteractEarly = new InteractEvent();
                if (trigger.onCancelAnimation == null)
                    trigger.onCancelAnimation = new InteractEvent();
                // InteractTrigger.specialInteractAnimation invokes onInteractEarly(null) on the
                // interacting client only. StopSpecialAnimation invokes onCancelAnimation for every end
                // of the animation (PlayerControllerB.KillPlayer, TeleportPlayer, the firing cutscene in
                // StartOfRound.FirePlayersAfterDeadlineClientRpc, another user's
                // UpdateUsedByPlayerClientRpc, our own stop).
                trigger.onInteractEarly.AddListener(_focusBeginHandler);
                trigger.onCancelAnimation.AddListener(_focusCancelHandler);
            }

            RefreshFocusTrigger(FocusNow, true);
        }

        partial void TickFocus()
        {
            float now = FocusNow;
            EnsureFocusSubscribed();
            RefreshFocusTrigger(now, false);
            if (_focusMachine.State == TurretConsoleFocusState.Idle)
            {
                _focusShotRefusalPending = false;
                return;
            }

            PlayerControllerB player = _focusPlayer;
            if (player == null)
            {
                ApplyFocusStep(_focusMachine.Abort(TurretConsoleExit.Cancelled, now), now);
                return;
            }

            bool typing = player.isTypingChat;
            bool chatHoldsInput = TurretConsoleFocusPolicy.ChatHoldsInput(typing, _focusTypedLastFrame);
            _focusTypedLastFrame = typing;

            StartOfRound round = StartOfRound.Instance;
            TurretConsoleExit abort = TurretConsoleFocusPolicy.ResolveAbort(
                player.isPlayerDead,
                round != null && round.shipIsLeaving,
                round == null || round.inShipPhase,
                round != null && round.firingPlayersCutsceneRunning,
                _focusCancelled || !InFocusAnimation(player));
            if (abort != TurretConsoleExit.None)
            {
                ApplyFocusStep(_focusMachine.Abort(abort, now), now);
                return;
            }

            // InteractTrigger.specialInteractAnimation clears the tips right after onInteractEarly,
            // inside the same input callback, so the console's go up on the first Update that follows.
            if (_focusTipsPending)
            {
                _focusTipsPending = false;
                ShowFocusControlTips();
            }
            else if (ComposeFocusTips())
            {
                // A rebind in the quick menu or a device switch while focused.
                HUDManager hud = HUDManager.Instance;
                if (hud != null)
                    WriteFocusControlTips(hud);
            }

            if (TurretConsoleFocusPolicy.AcceptsQuitInput(_focusMachine.State, chatHoldsInput) && QuitPressed(now))
            {
                ApplyFocusStep(_focusMachine.Quit(now), now);
                return;
            }

            if (!_focusClaimSent)
            {
                if (!TurretConsoleFocusPolicy.ShouldSendClaim(false, now - _focusMachine.FocusStartedAt, DistanceToStand(player)))
                    return;

                _focusClaimSent = true;
                TurretConsoleStep sent = _focusMachine.ClaimSent(ShipTurretApi.TryClaimOperator(), now);
                if (sent.Unfocus)
                {
                    ApplyFocusStep(sent, now);
                    return;
                }
            }

            ApplyFocusStep(_focusMachine.Tick(now, ShipTurretApi.View != null, ShipTurret.LocalClaimActive), now);
            if (_focusMachine.State == TurretConsoleFocusState.Idle)
                return;

            TickAim(player, chatHoldsInput);
            if (_focusShotRefusalPending)
            {
                _focusShotRefusalPending = false;
                ShowFocusTip(TurretConsoleRules.ShotRefusalText(_focusShotRefusal));
            }
        }

        partial void LateTickFocus()
        {
            bool focused = _focusMachine.State != TurretConsoleFocusState.Idle;
            if (!focused && !_camBlend.Active)
                return;

            Transform cam = _camTransform;
            PlayerControllerB player = _camPlayer;
            Transform anchor = OperatorAnchor;
            if (cam == null || player == null || anchor == null)
            {
                EndCameraBlend();
                return;
            }

            // The head pose: the camera's own local position under its current (animated) parent, and
            // vanilla's look rotation (cameraUp pitch from PlayerControllerB.CalculateNormalLookingInput,
            // eased to 0 by PlayerControllerB.Update in a special animation), so the return blend
            // lands where vanilla's next look write continues.
            Transform parent = cam.parent;
            Quaternion headLocalRotation = Quaternion.Euler(player.cameraUp, _camSavedEulerY, _camSavedEulerZ);
            Vector3 headPosition = parent != null ? parent.TransformPoint(_camSavedLocalPosition) : _camSavedLocalPosition;
            Quaternion headRotation = parent != null ? parent.rotation * headLocalRotation : headLocalRotation;
            Vector3 anchorPosition = anchor.position;

            float dt = Time.deltaTime;
            TurretConsoleCameraAction action =
                !focused && TurretConsoleFocusPolicy.ShouldSnapReturn(player.isPlayerDead, Vector3.Distance(headPosition, anchorPosition))
                    ? _camBlend.End()
                    : _camBlend.Step(focused, dt);

            if (action == TurretConsoleCameraAction.Blend)
            {
                HideLocalBody(player);
                float weight = _camBlend.Weight;
                cam.SetPositionAndRotation(
                    Vector3.Lerp(headPosition, anchorPosition, weight),
                    Quaternion.Slerp(headRotation, anchor.rotation, weight));
            }
            else if (action == TurretConsoleCameraAction.Restore)
            {
                RestoreCamera();
                return;
            }

            // PlayerControllerB.Update eases fieldOfView toward targetFOV; this later write wins while
            // focused. After unfocus vanilla eases it back to 66 at 6/s from where this left it.
            if (focused && _camCamera != null)
            {
                _camFov = TurretConsoleFocusPolicy.StepFov(_camFov, dt);
                _camCamera.fieldOfView = _camFov;
            }
        }

        partial void ShutdownFocus()
        {
            float now = FocusNow;
            ApplyFocusStep(_focusMachine.Abort(TurretConsoleExit.Despawned, now), now);

            // Every peer: a host despawn means StopUsingClientRpc never comes, so another player's use
            // of the trigger ends here and their held item shows again. The trigger is only being
            // disabled or destroyed; the reset is local field writes, no RPC.
            InteractTrigger trigger = Trigger;
            if (trigger != null && trigger.isPlayingSpecialAnimation)
                ResetTriggerAnimation(trigger);
            _focusStaleTriggerSince = float.NaN;

            // LateTickFocus stops with this component: the camera goes home now.
            EndCameraBlend();
            UnsubscribeFocus();
        }

        private void EnsureFocusHandlers()
        {
            if (_focusBeginHandler != null)
                return;

            _focusBeginHandler = OnFocusInteractEarly;
            _focusCancelHandler = OnFocusCancelAnimation;
            _focusShotHandler = OnFocusShotResolved;
        }

        // Re-subscribed on the first Update after every enable; ShutdownFocus runs on disable too.
        private void EnsureFocusSubscribed()
        {
            if (_focusSubscribed)
                return;

            EnsureFocusHandlers();
            ShipTurretApi.ShotResolved += _focusShotHandler;
            _focusSubscribed = true;
        }

        private void UnsubscribeFocus()
        {
            if (!_focusSubscribed)
                return;

            ShipTurretApi.ShotResolved -= _focusShotHandler;
            _focusSubscribed = false;
        }

        private void OnFocusInteractEarly(PlayerControllerB ignored)
        {
            GameNetworkManager network = GameNetworkManager.Instance;
            PlayerControllerB player = network != null ? network.localPlayerController : null;
            if (player == null || player.gameplayCamera == null)
                return;

            float now = FocusNow;
            if (!_focusMachine.TryBeginFocus(now))
                return;

            _focusPlayer = player;
            _focusSignalOwner = this;
            Y4NGZCore.Modules.Hud.TurretFocusSignal.Set(TurretConsoleFocusPolicy.SignalsFocus(_focusMachine.State));
            _focusClaimSent = false;
            _focusCancelled = false;
            _focusShotRefusalPending = false;
            _focusTipsPending = true;
            _focusTypedLastFrame = player.isTypingChat;

            _focusSavedDisableLook = player.disableLookInput;
            player.disableLookInput = true;
            _focusLookLocked = true;

            BeginCameraFocus(player);
            RefreshFocusTrigger(now, true);
        }

        // Records only. Death and the firing cutscene set their flags before they cancel
        // (PlayerControllerB.KillPlayer sets isPlayerDead first;
        // StartOfRound.FirePlayersAfterDeadlineClientRpc sets firingPlayersCutsceneRunning first),
        // so the next TickFocus names the reason. Our own StopSpecialAnimation re-enters here after
        // the machine went Idle: a no-op.
        private void OnFocusCancelAnimation(PlayerControllerB ignored)
        {
            if (_focusMachine.State == TurretConsoleFocusState.Idle)
                return;
            _focusCancelled = true;
        }

        // S7a1 raises ShotResolved synchronously inside RequestShot on the host: record only, never
        // call the API back.
        private void OnFocusShotResolved(ShotResult result)
        {
            if (result.Accepted)
                return;
            _focusShotRefusal = result.Reason;
            _focusShotRefusalPending = true;
        }

        private void ApplyFocusStep(TurretConsoleStep step, float now)
        {
            // #1560 U2: first, before the operator release and UnfocusLocal can throw, so no exit
            // leaves the HUD dimmed. Every unfocusing step has already put the machine in Idle, so
            // this publishes unfocused.
            if (step.Unfocus)
            {
                if (ReferenceEquals(_focusSignalOwner, this))
                    _focusSignalOwner = null;
                Y4NGZCore.Modules.Hud.TurretFocusSignal.Set(TurretConsoleFocusPolicy.SignalsFocus(_focusMachine.State));
            }

            if (step.StartedOperating)
                SeedAimFromTurret();
            if (step.CallRelease)
                ShipTurretApi.ReleaseOperator();
            if (!step.Unfocus)
                return;

            UnfocusLocal(step.Exit, now);
            ModuleLog.ShipSystems.LogInfo($"{FocusLogPrefix}Left the console: {step.Exit}.");
            if (TurretConsoleFocusPolicy.ShowsRefusalTip(step.Exit))
                ShowFocusTip(TurretConsoleRules.RefusalText(CurrentFocusBlock()));
        }

        private void UnfocusLocal(TurretConsoleExit exit, float now)
        {
            PlayerControllerB player = _focusPlayer;
            _focusPlayer = null;
            _focusClaimSent = false;
            _focusCancelled = false;
            _focusShotRefusalPending = false;
            _focusTipsPending = false;

            if (player != null)
            {
                // A despawning console's trigger is no longer spawned: its own OnDestroy stops the
                // animation without the StopUsing RPC (InteractTrigger.OnDestroy sets isGettingDestroyed).
                bool canStop = exit != TurretConsoleExit.Despawned || (NetObject != null && NetObject.IsSpawned);
                InteractTrigger trigger = Trigger;
                if (canStop && trigger != null && trigger.lockedPlayer != null && trigger.lockedPlayer == player.transform)
                    trigger.StopSpecialAnimation();

                if (_focusLookLocked)
                    player.disableLookInput = _focusSavedDisableLook;

                RestoreControlTips(player);
            }

            _focusLookLocked = false;

            RefreshFocusTrigger(now, true);
        }

        private void BeginCameraFocus(PlayerControllerB player)
        {
            Camera camera = player.gameplayCamera;
            Transform cam = camera.transform;
            if (_camBlend.Active && _camTransform != cam)
                EndCameraBlend();

            // A re-focus during the return blend keeps the head pose saved before the first focus;
            // the camera's current local pose is still the blend's.
            if (!_camBlend.Active)
            {
                _camSavedLocalPosition = cam.localPosition;
                Vector3 euler = cam.localEulerAngles;
                _camSavedEulerY = euler.y;
                _camSavedEulerZ = euler.z;
            }

            _camPlayer = player;
            _camCamera = camera;
            _camTransform = cam;
            _camFov = camera.fieldOfView;
        }

        private void EndCameraBlend()
        {
            if (_camBlend.End() == TurretConsoleCameraAction.Restore)
                RestoreCamera();
            else
                ClearCameraReferences();
        }

        // The saved local position exactly, and the local rotation vanilla's next look write keeps
        // (cameraUp pitch with the saved yaw and roll, PlayerControllerB.CalculateNormalLookingInput),
        // so the hand-back is seamless.
        private void RestoreCamera()
        {
            RestoreLocalBody();
            Transform cam = _camTransform;
            if (cam != null)
            {
                float pitch = _camPlayer != null ? _camPlayer.cameraUp : 0f;
                cam.localPosition = _camSavedLocalPosition;
                cam.localRotation = Quaternion.Euler(pitch, _camSavedEulerY, _camSavedEulerZ);
            }

            ClearCameraReferences();
        }

        private void ClearCameraReferences()
        {
            if (_camBlend.Active)
                return;
            RestoreLocalBody();
            _camPlayer = null;
            _camCamera = null;
            _camTransform = null;
        }

        // Vanilla keeps the owner's body out of its own camera with the body ShadowsOnly and the arms
        // on (PlayerControllerB.cs:5280-5283). The console camera sits on the player's own axis at
        // 1.45 m, inside the body, so the arms (and any renderer another mod showed) would block the
        // screen: the arms go off too. Re-asserted every blend frame because another writer may undo it.
        private void HideLocalBody(PlayerControllerB player)
        {
            if (_bodyMask.Hidden && _bodyPlayer != player)
                RestoreLocalBody();

            _bodyPlayer = player;
            TurretConsoleBodyState state = ReadBodyState(player);
            TurretConsoleBodyState masked = _bodyMask.Hide(state);
            WriteBodyState(player, masked);
        }

        private void RestoreLocalBody()
        {
            PlayerControllerB player = _bodyPlayer;
            _bodyPlayer = null;
            if (!_bodyMask.Hidden)
                return;

            if (player == null)
            {
                _bodyMask.Restore(default(TurretConsoleBodyState), false);
                return;
            }

            GameNetworkManager network = GameNetworkManager.Instance;
            bool armsAllowed = network != null && network.localPlayerController == player
                && player.isPlayerControlled && !player.isPlayerDead;
            WriteBodyState(player, _bodyMask.Restore(ReadBodyState(player), armsAllowed));
        }

        // A null renderer reads as the masked state, so Restore leaves its field alone.
        private static TurretConsoleBodyState ReadBodyState(PlayerControllerB player)
        {
            return new TurretConsoleBodyState
            {
                ArmsEnabled = player.thisPlayerModelArms != null && player.thisPlayerModelArms.enabled,
                BodyShadow = player.thisPlayerModel != null ? (int)player.thisPlayerModel.shadowCastingMode : TurretConsoleBodyMask.ShadowsOnly,
                Lod1Shadow = player.thisPlayerModelLOD1 != null ? (int)player.thisPlayerModelLOD1.shadowCastingMode : TurretConsoleBodyMask.ShadowsOnly,
                Lod2Shadow = player.thisPlayerModelLOD2 != null ? (int)player.thisPlayerModelLOD2.shadowCastingMode : TurretConsoleBodyMask.ShadowsOnly,
            };
        }

        private static void WriteBodyState(PlayerControllerB player, TurretConsoleBodyState state)
        {
            if (player.thisPlayerModelArms != null)
                player.thisPlayerModelArms.enabled = state.ArmsEnabled;
            if (player.thisPlayerModel != null)
                player.thisPlayerModel.shadowCastingMode = (UnityEngine.Rendering.ShadowCastingMode)state.BodyShadow;
            if (player.thisPlayerModelLOD1 != null)
                player.thisPlayerModelLOD1.shadowCastingMode = (UnityEngine.Rendering.ShadowCastingMode)state.Lod1Shadow;
            if (player.thisPlayerModelLOD2 != null)
                player.thisPlayerModelLOD2.shadowCastingMode = (UnityEngine.Rendering.ShadowCastingMode)state.Lod2Shadow;
        }

        private bool InFocusAnimation(PlayerControllerB player)
        {
            return Trigger != null && player.inSpecialInteractAnimation && player.currentTriggerInAnimationWith == Trigger;
        }

        // The host measures reach from the player's feet to the stand (ShipTurret.BuildSenderFacts).
        private float DistanceToStand(PlayerControllerB player)
        {
            Transform stand = OperatorStand;
            if (stand == null)
                return float.MaxValue;

            Vector3 offset = player.transform.position - stand.position;
            Vector3 up = stand.up;
            offset -= up * Vector3.Dot(offset, up);
            return offset.magnitude;
        }

        /// <summary>
        /// The operate hint with the player's bound Interact key; the same string instance until that key's
        /// token changes, so the 10 Hz trigger refresh allocates nothing.
        /// </summary>
        internal static string OperateHintText()
        {
            ResolveFocusInput();
            string token = BindingLabel.Token(_focusInteractAction);
            if (!ReferenceEquals(token, _operateToken))
            {
                _operateToken = token;
                _operateHint = TurretConsoleFocusPolicy.OperateHint(token);
            }

            return _operateHint;
        }

        private bool QuitPressed(float now)
        {
            ResolveFocusInput();
            if (_focusOpenMenuAction != null && _focusOpenMenuAction.WasPressedThisFrame())
                return true;
            return _focusInteractAction != null
                && _focusInteractAction.WasPressedThisFrame()
                && _focusMachine.InteractShouldQuit(now);
        }

        private static void ResolveFocusInput()
        {
            if (_focusInputResolved)
                return;

            InputActionAsset actions = InputSystem.actions;
            if (actions == null)
                return;

            _focusOpenMenuAction = actions.FindAction("OpenMenu");
            _focusInteractAction = actions.FindAction("Interact");
            _focusActivateItemAction = actions.FindAction("ActivateItem");
            _focusInputResolved = true;
        }

        /// <summary>
        /// At most 10 Hz on every peer, and at once on focus changes: interactable only when idle and
        /// free, the hint (with the bound Interact key) for the free console and the reason
        /// otherwise; no tip and no hand while this peer is focused (every exit restores both on its
        /// forced refresh); the placeable in use while anyone uses the console; and a trigger left
        /// "in use" by nobody reset.
        /// </summary>
        private void RefreshFocusTrigger(float now, bool force)
        {
            InteractTrigger trigger = Trigger;
            if (trigger == null)
                return;
            if (!force && now < _focusNextTriggerRefreshAt)
                return;

            _focusNextTriggerRefreshAt = now + TurretConsoleRules.IndicatorIntervalSeconds;
            bool turretOperated = ShipTurretApi.OperatorClientId != ShipTurretAuthority.NoOperator;
            TurretConsoleFocusState state = _focusMachine.State;

            // The trigger stays "in use" for good when its user disconnects (no vanilla cleanup), or
            // on the user's own peer when their UpdateUsedByPlayerClientRpc echo lands after an early
            // quit (StopUsingClientRpc skips the local player). InteractTrigger.Interact then ignores
            // everyone. Reset it once nobody has held it for the grace period. Only a playing trigger
            // can be stale, so the player scan runs only then.
            bool playing = trigger.isPlayingSpecialAnimation;
            bool stale = TurretConsoleFocusPolicy.TriggerLooksStale(
                state, playing, playing && AnyPlayerHoldsTrigger(trigger), turretOperated);
            if (TurretConsoleFocusPolicy.ShouldClearStaleTrigger(stale, now, ref _focusStaleTriggerSince))
            {
                ResetTriggerAnimation(trigger);
                ModuleLog.ShipSystems.LogInfo($"{FocusLogPrefix}Reset the console trigger: nobody was using it.");
            }

            TurretConsoleBlock block = CurrentFocusBlock();
            trigger.interactable = TurretConsoleFocusPolicy.TriggerInteractable(state, block);
            trigger.hoverTip = OperateHintText();
            trigger.disabledHoverTip = TurretConsoleFocusPolicy.DisabledHoverTip(state, block);
            if (TurretConsoleFocusPolicy.TriggerHoverHidden(state))
                trigger.disabledHoverIcon = null;
            else if (trigger.hoverIcon == null || trigger.disabledHoverIcon == null)
                ApplyFocusIcons(trigger);

            // Terminal.SetTerminalInUseClientRpc keeps the terminal's placeable in use on every peer;
            // ShipBuildModeManager.PlayerMeetsConditionsToBuild refuses and cancels build mode on it,
            // so nobody moves the console out from under its user.
            PlaceableShipObject placeable = Placeable;
            if (placeable != null)
                placeable.inUse = state != TurretConsoleFocusState.Idle || turretOperated || trigger.isPlayingSpecialAnimation;
        }

        /// <summary>
        /// Whether a player really is in this trigger's animation, from the fields each peer can
        /// trust: see <see cref="TurretConsoleFocusPolicy.PlayerHoldsTrigger"/>. Unknown (no round)
        /// counts as held, so nothing is reset.
        /// </summary>
        private static bool AnyPlayerHoldsTrigger(InteractTrigger trigger)
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || round.allPlayerScripts == null)
                return true;

            GameNetworkManager network = GameNetworkManager.Instance;
            PlayerControllerB local = network != null ? network.localPlayerController : null;
            PlayerControllerB[] players = round.allPlayerScripts;
            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player == null)
                    continue;
                if (TurretConsoleFocusPolicy.PlayerHoldsTrigger(
                        player == local,
                        player.currentTriggerInAnimationWith == trigger,
                        player.inSpecialInteractAnimation,
                        player.isPlayerControlled,
                        player.isPlayerDead))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Vanilla's reset (InteractTrigger.SetInteractTriggerNotInAnimation), given the user
        /// explicitly for each player still pointing at this trigger: their held item shown again and
        /// their pointer cleared. Never the no-argument form: it falls back to the trigger's
        /// playerUsingId, which is 0 (the host's slot) unless a user held an item, and is never
        /// cleared on the user's own peer, so it could touch an unrelated player. With no such
        /// player only the trigger's own state is cleared. Local field writes only; no RPC.
        /// </summary>
        private static void ResetTriggerAnimation(InteractTrigger trigger)
        {
            trigger.isPlayingSpecialAnimation = false;
            trigger.playerUsingId = -1;

            StartOfRound round = StartOfRound.Instance;
            PlayerControllerB[] players = round != null ? round.allPlayerScripts : null;
            if (players == null)
                return;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player != null && player.currentTriggerInAnimationWith == trigger)
                    trigger.SetInteractTriggerNotInAnimation(i);
            }
        }

        private static TurretConsoleBlock CurrentFocusBlock()
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            StartOfRound round = StartOfRound.Instance;
            ulong operatorClientId = ShipTurretApi.OperatorClientId;
            TurretConsoleBlock block = TurretConsoleRules.ResolveBlock(
                ShipTurretApi.IsUnlocked,
                ShipTurret.IsSpawned,
                ShipSystemsApi.IsShipPowerOnline(),
                controller != null && controller.EmergencyProtocolActive,
                round == null || round.inShipPhase,
                operatorClientId != ShipTurretAuthority.NoOperator && !ShipTurretApi.LocalIsOperator);
            return TurretConsoleFocusPolicy.EffectiveBlock(block, ShipTurretApi.IsAvailable);
        }

        // The grab icon, as the battery trigger uses; a no-op until the local player exists.
        private static void ApplyFocusIcons(InteractTrigger trigger)
        {
            GameNetworkManager network = GameNetworkManager.Instance;
            PlayerControllerB player = network != null ? network.localPlayerController : null;
            if (player == null && StartOfRound.Instance != null)
                player = StartOfRound.Instance.localPlayerController;
            if (player == null || player.grabItemIcon == null)
                return;

            trigger.hoverIcon = player.grabItemIcon;
            trigger.disabledHoverIcon = player.grabItemIcon;
        }

        private static void ShowFocusTip(string body)
        {
            HUDManager hud = HUDManager.Instance;
            if (hud != null && !string.IsNullOrEmpty(body))
                hud.DisplayTip(FocusTipHeader, body);
        }

        // True when a label reference changed since the tips were composed: first use, a rebind or the
        // player switching between keyboard and controller. BindingLabel hands back the same string
        // instance until then, so the per-tick check allocates nothing.
        private static bool ComposeFocusTips()
        {
            ResolveFocusInput();
            TurretConsoleInputActions select = TurretConsoleInputActions.Instance;
            string fire = BindingLabel.Token(_focusActivateItemAction);
            string previous = BindingLabel.Of(select.SelectPreviousGun);
            string next = BindingLabel.Of(select.SelectNextGun);
            string quit = BindingLabel.Token(_focusOpenMenuAction);
            if (ReferenceEquals(fire, _tipFireToken) && ReferenceEquals(previous, _tipPreviousLabel)
                && ReferenceEquals(next, _tipNextLabel) && ReferenceEquals(quit, _tipQuitToken))
                return false;

            _tipFireToken = fire;
            _tipPreviousLabel = previous;
            _tipNextLabel = next;
            _tipQuitToken = quit;
            _tipFire = "Fire turret : " + fire;
            _tipSwitch = previous == BindingLabel.Unbound && next == BindingLabel.Unbound
                ? null
                : "Switch gun : [" + previous + "/" + next + "]";
            _tipQuit = "Quit turret : " + quit;
            return true;
        }

        private static void ShowFocusControlTips()
        {
            HUDManager hud = HUDManager.Instance;
            if (hud == null)
                return;

            ComposeFocusTips();
            WriteFocusControlTips(hud);
        }

        // Straight into the lines, never through ChangeControlTip*: Y4NGZUI rewrites only the lines vanilla last
        // set, and these already name the bound keys. Enabled as ChangeControlTipMultiple enables its lines.
        private static void WriteFocusControlTips(HUDManager hud)
        {
            TextMeshProUGUI[] lines = hud.controlTipLines;
            if (lines == null)
                return;

            hud.ClearControlTips();
            int row = WriteControlTipLine(lines, 0, _tipFire);
            row = WriteControlTipLine(lines, row, _tipSwitch);
            WriteControlTipLine(lines, row, _tipQuit);
        }

        // Writes the line at row and returns the next row; a null text writes nothing.
        private static int WriteControlTipLine(TextMeshProUGUI[] lines, int row, string text)
        {
            if (text == null || row >= lines.Length || lines[row] == null)
                return row;

            lines[row].text = text;
            lines[row].enabled = true;
            return row + 1;
        }

        // Terminal.QuitTerminal's hand-back: the held item's tips, else none.
        private static void RestoreControlTips(PlayerControllerB player)
        {
            HUDManager hud = HUDManager.Instance;
            if (hud == null)
                return;

            GrabbableObject held = player.currentlyHeldObjectServer;
            if (player.isHoldingObject && held != null)
                held.SetControlTipsForItem();
            else
                hud.ClearControlTips();
        }
    }
}
