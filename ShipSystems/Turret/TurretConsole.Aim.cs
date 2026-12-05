using System.Globalization;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7a2 aim and fire: while the local player operates the turret from this console (the
    /// quick menu closed, chat not holding the keys) the vanilla look input turns the selected gun instead
    /// of the head, and the item-use button fires it. #1760 W14-D: the previous-gun and next-gun actions
    /// (<see cref="TurretConsoleInputActions"/>, Left and Right arrow by default) cycle through the
    /// guns (a press toward a gun that is not spawned is refused). The host decides every shot and every switch.
    /// </summary>
    internal sealed partial class TurretConsole
    {
        // The local operator's aim of the selected gun in degrees, clamped for that gun on the mounted layout (#1760 W14-D).
        private float _aimYaw;
        private float _aimPitch;

        /// <summary>Operating began, or the operator switched guns: continue from where the selected gun points now.</summary>
        private void SeedAimFromTurret()
        {
            Vector2 aim = ShipTurretApi.Aim;
            TurretWallMount.ClampAim(ShipTurretApi.SelectedSide, ShipTurret.MountedLayout, aim.x, aim.y, out _aimYaw, out _aimPitch);
        }

        private void TickAim(PlayerControllerB player, bool chatHoldsInput)
        {
            bool quickMenuOpen = QuickMenuOpen(player);
            if (!TurretConsoleFocusPolicy.AcceptsAimInput(_focusMachine.State, chatHoldsInput, quickMenuOpen))
                return;

            // #1760 W14-D: the switch comes first, so this frame's look already turns the new gun.
            TurretConsoleInputActions select = TurretConsoleInputActions.Instance;
            if (TurretConsoleRules.SideForSelect(
                    ShipTurretApi.SelectedSide, select.SelectPreviousGun.WasPressedThisFrame(), select.SelectNextGun.WasPressedThisFrame(), out TurretSide side))
                TrySelectGun(side, chatHoldsInput, quickMenuOpen);

            // The same read and scaling vanilla's PlayerControllerB.PlayerLookInput uses; the player's
            // own look is off (disableLookInput) while focused.
            IngamePlayerSettings settings = IngamePlayerSettings.Instance;
            if (settings != null && settings.settings != null && player.playerActions != null)
            {
                Vector2 raw = player.playerActions.Movement.Look.ReadValue<Vector2>();
                TurretConsoleRules.ScaleLook(raw.x, raw.y, settings.settings.lookSensitivity,
                    settings.flipCamera, settings.settings.invertYAxis, Time.deltaTime, out float dx, out float dy);
                TurnSelectedGun(dx, dy);
            }

            // ActivateItem (left mouse, right trigger) is the vanilla use button; a held item cannot
            // use it during the special animation (PlayerControllerB.CanUseItem).
            ResolveFocusInput();
            if (_focusActivateItemAction != null && _focusActivateItemAction.WasPressedThisFrame())
                ShipTurretApi.RequestShot();
        }

        private static bool QuickMenuOpen(PlayerControllerB player)
        {
            QuickMenuManager menu = player.quickMenuManager;
            return menu != null && menu.isMenuOpen;
        }

        /// <summary>One look step of the selected gun: its yaw stops and pitch floor on the mounted layout, then the prediction the turret sends.</summary>
        private void TurnSelectedGun(float dx, float dy)
        {
            if (!TurretConsoleRules.ApplyLook(ShipTurretApi.SelectedSide, ShipTurret.MountedLayout, _aimYaw, _aimPitch, dx, dy, out float yaw, out float pitch))
                return;
            _aimYaw = yaw;
            _aimPitch = pitch;
            ShipTurretApi.SetLocalAim(yaw, pitch);
        }

        /// <summary>
        /// #1760 W14-D: switches the operated gun (a gun-select press, or Debug Tools' ConsoleSelect) when
        /// <see cref="TurretConsoleFocusPolicy.AcceptsSideSelect"/> allows it. The turret moves the view to the new gun
        /// at once, so the focus keeps a view across the switch; the aim continues from where the new gun points, so the
        /// sight does not jump. False when the gate refuses or the switch could not be sent.
        /// </summary>
        private bool TrySelectGun(TurretSide side, bool chatHoldsInput, bool quickMenuOpen)
        {
            if (!TurretConsoleFocusPolicy.AcceptsSideSelect(
                    _focusMachine.State, chatHoldsInput, quickMenuOpen, ShipTurretApi.IsGunSpawned(side)))
                return false;
            if (!ShipTurretApi.Select(side))
                return false;

            SeedAimFromTurret();
            ModuleLog.ShipSystems.LogInfo(FocusLogPrefix + "Switched to " + TurretSides.Tag(side) + ".");
            return true;
        }

        /// <summary>
        /// #1760 W14-D debug (Debug Tools, local only): the gun-select press for gun <paramref name="sideId"/> (0 port,
        /// 1 starboard), through the same gate and switch with this frame's chat and quick-menu state. Refused unless
        /// the local player operates from a console.
        /// </summary>
        internal static string DebugConsoleSelect(int sideId)
        {
            if (sideId < 0 || sideId >= TurretSides.Count)
                return DebugConsoleResult("console select refused: side " + sideId + " names no gun");
            TurretConsole console = FocusedOperatorConsole();
            if (console == null)
                return DebugConsoleResult("console select refused: the local player is not operating from a console");

            var side = (TurretSide)sideId;
            PlayerControllerB player = console._focusPlayer;
            bool chatHoldsInput = TurretConsoleFocusPolicy.ChatHoldsInput(player.isTypingChat, console._focusTypedLastFrame);
            bool quickMenuOpen = QuickMenuOpen(player);
            TurretSide before = ShipTurretApi.SelectedSide;
            bool spawned = ShipTurretApi.IsGunSpawned(side);
            if (spawned && side == before && !chatHoldsInput && !quickMenuOpen)
                return DebugConsoleResult("console select " + TurretSides.Tag(side) + ": already selected");
            if (!console.TrySelectGun(side, chatHoldsInput, quickMenuOpen))
            {
                string reason = chatHoldsInput ? "chat holds the keys"
                    : quickMenuOpen ? "the quick menu is open"
                    : !spawned ? "gun not spawned"
                    : side != before ? "the host kept the selection"
                    : "the switch was not sent";
                return DebugConsoleResult("console select " + TurretSides.Tag(side) + " refused: " + reason);
            }

            return DebugConsoleResult("console select " + TurretSides.Tag(side) + " side=" + sideId
                + " (was " + TurretSides.Tag(before) + ") aim=" + DebugAimText(console._aimYaw, console._aimPitch));
        }

        /// <summary>
        /// #1760 W14-D debug (Debug Tools, local only): solves the selected gun's yaw and pitch toward a world point and
        /// turns it there as mouse look does (the console's aim, the gun's yaw stops and the pitch clamp, then the
        /// prediction the turret sends). Refused unless the local player operates from a console with the keys free.
        /// </summary>
        internal static string DebugConsoleAimAt(float wx, float wy, float wz)
        {
            TurretConsole console = FocusedOperatorConsole();
            if (console == null)
                return DebugConsoleResult("console aim refused: the local player is not operating from a console");
            if (!IsFiniteNumber(wx) || !IsFiniteNumber(wy) || !IsFiniteNumber(wz))
                return DebugConsoleResult("console aim refused: non-finite point");

            PlayerControllerB player = console._focusPlayer;
            bool chatHoldsInput = TurretConsoleFocusPolicy.ChatHoldsInput(player.isTypingChat, console._focusTypedLastFrame);
            if (!TurretConsoleFocusPolicy.AcceptsAimInput(console._focusMachine.State, chatHoldsInput, QuickMenuOpen(player)))
                return DebugConsoleResult("console aim refused: chat or the quick menu holds the keys");

            TurretSide side = ShipTurretApi.SelectedSide;
            if (!ShipTurret.TrySolveAim(side, new Vector3(wx, wy, wz), out float yaw, out float pitch)
                || !IsFiniteNumber(yaw) || !IsFiniteNumber(pitch))
                return DebugConsoleResult("console aim " + TurretSides.Tag(side) + " refused: no solution");

            console.TurnSelectedGun(yaw - console._aimYaw, pitch - console._aimPitch);
            return DebugConsoleResult("console aim " + TurretSides.Tag(side) + " side=" + (int)side
                + " solved=" + DebugAimText(yaw, pitch) + " applied=" + DebugAimText(console._aimYaw, console._aimPitch));
        }

        /// <summary>The console the local player operates from (focused, Operating, holding the view); null when none.</summary>
        private static TurretConsole FocusedOperatorConsole()
        {
            if (ShipTurretApi.View == null)
                return null;
            for (int i = 0; i < Enabled.Count; i++)
            {
                TurretConsole console = Enabled[i];
                if (console != null && console._focusPlayer != null
                    && console._focusMachine.State == TurretConsoleFocusState.Operating)
                    return console;
            }

            return null;
        }

        private static bool IsFiniteNumber(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static string DebugAimText(float yaw, float pitch)
        {
            return "(" + yaw.ToString("0.###", CultureInfo.InvariantCulture)
                + ", " + pitch.ToString("0.###", CultureInfo.InvariantCulture) + ")";
        }

        private static string DebugConsoleResult(string message)
        {
            string line = "Debug: " + message;
            ModuleLog.ShipSystems.LogInfo(FocusLogPrefix + line);
            return line;
        }
    }
}
