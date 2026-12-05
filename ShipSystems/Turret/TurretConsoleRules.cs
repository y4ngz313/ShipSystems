using System;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>Why the turret console cannot be operated right now; None means it can.</summary>
    internal enum TurretConsoleBlock : byte
    {
        None = 0,
        NotInstalled = 1,
        InUse = 2,
        InOrbit = 3,
        NoPower = 4,
        Emergency = 5,
        Offline = 6,
    }

    /// <summary>What the console's sight layer shows (#1560 U1): the live sight, or one of three test cards.</summary>
    internal enum TurretConsoleSightMode : byte
    {
        /// <summary>Nobody operates and the turret is available: the card with the idle caption.</summary>
        Idle = 0,

        /// <summary>The local view is live: the full green sight over the turret camera.</summary>
        Operating = 1,

        /// <summary>Another peer operates.</summary>
        InUse = 2,

        /// <summary>Nobody operates and the turret is unavailable.</summary>
        Offline = 3,
    }

    /// <summary>The three console status LEDs, packed as bits Ready=1, Cooldown=2, Fault=4.</summary>
    internal readonly struct TurretConsoleLeds
    {
        internal readonly bool Ready;
        internal readonly bool Cooldown;
        internal readonly bool Fault;

        internal TurretConsoleLeds(bool ready, bool cooldown, bool fault)
        {
            Ready = ready;
            Cooldown = cooldown;
            Fault = fault;
        }

        internal int Bits => (Ready ? 1 : 0) | (Cooldown ? 2 : 0) | (Fault ? 4 : 0);
    }

    /// <summary>
    /// #1560 S7a2: the turret console's pure rules (availability precedence, texts, LED and screen
    /// mapping, look scaling, per-gun yaw clamp and pitch clamp, the gun-select press's gun, button and grip curves). No Unity types, so
    /// the regression project links this file directly.
    /// </summary>
    internal static class TurretConsoleRules
    {
        /// <summary>Terminal camera FOV and its ease rate: PlayerControllerB.Update (the inTerminalMenu camera branch).</summary>
        internal const float TerminalFov = 60f;
        internal const float FovEaseRate = 6f;

        /// <summary>Body and camera lock lerp rate per second: InteractTrigger.LateUpdate.</summary>
        internal const float PoseEaseRate = 20f;

        /// <summary>Vanilla ignores OpenMenu for this long after a terminal exit: PlayerControllerB.OpenMenu_performed.</summary>
        internal const float QuickMenuGuardSeconds = 0.25f;

        /// <summary>An Interact press this soon after focusing is the press that focused, not a quit.</summary>
        internal const float InteractQuitGuardSeconds = 0.3f;

        internal const float ClaimTimeoutSeconds = 5f;
        internal const float IndicatorIntervalSeconds = 0.1f;

        /// <summary>
        /// Raw look delta to degrees-per-sensitivity scale. #1760 W15-B (D4): 0.65 of the S8 scale 0.0056, which was itself
        /// 30 % below vanilla's 0.008 (PlayerControllerB.PlayerLookInput), so the turret turns slower than the head.
        /// </summary>
        internal const float LookScale = 0.00364f;

        /// <summary>
        /// #1760 W15-B (D4): per-axis cap on the operator's look turn, in degrees per second, applied on the operator's
        /// client. The surplus of a larger flick is dropped, not queued; the host clamps limits only.
        /// </summary>
        internal const float MaxSlewDegreesPerSecond = 90f;

        internal const float FireButtonTravelMetres = 0.006f;
        internal const float FireButtonPressSeconds = 0.12f;
        internal const float GripRecoilDegrees = 2f;
        internal const float GripRecoilEaseRate = 12f;

        /// <summary>The operate hint's action, without its key: the hint names the bound key after it.</summary>
        internal const string OperateLabel = "Operate turret";

        /// <summary>First blocking reason in precedence order; None when the console is operable.</summary>
        internal static TurretConsoleBlock ResolveBlock(
            bool unlocked, bool spawned, bool powerOnline, bool emergency, bool inOrbit, bool otherOperator)
        {
            if (!unlocked)
                return TurretConsoleBlock.NotInstalled;
            if (otherOperator)
                return TurretConsoleBlock.InUse;
            if (inOrbit)
                return TurretConsoleBlock.InOrbit;
            if (!powerOnline)
                return TurretConsoleBlock.NoPower;
            if (emergency)
                return TurretConsoleBlock.Emergency;
            if (!spawned)
                return TurretConsoleBlock.Offline;
            return TurretConsoleBlock.None;
        }

        internal static bool CanOperate(TurretConsoleBlock block)
        {
            return block == TurretConsoleBlock.None;
        }

        internal static string HoverText(TurretConsoleBlock block)
        {
            switch (block)
            {
                case TurretConsoleBlock.None: return OperateLabel;
                case TurretConsoleBlock.NotInstalled: return "TURRET not installed";
                case TurretConsoleBlock.InUse: return "Turret in use";
                case TurretConsoleBlock.InOrbit: return "Ship in orbit";
                case TurretConsoleBlock.NoPower: return "No power";
                case TurretConsoleBlock.Emergency: return "Emergency protocol";
                default: return "Turret offline";
            }
        }

        /// <summary>HUD tip after a claim the host did not accept; the API gives no reason, so it is inferred.</summary>
        internal static string RefusalText(TurretConsoleBlock block)
        {
            return block == TurretConsoleBlock.None ? "Turret unavailable" : HoverText(block);
        }

        internal static string ShotRefusalText(ShipTurretShotReason reason)
        {
            switch (reason)
            {
                case ShipTurretShotReason.Accepted: return string.Empty;
                case ShipTurretShotReason.NotOperator: return "Not operating the turret";
                case ShipTurretShotReason.NotUnlocked: return "TURRET not installed";
                case ShipTurretShotReason.NotSpawned: return "Turret offline";
                case ShipTurretShotReason.OperatorDead: return "Operator is dead";
                case ShipTurretShotReason.NoConsole: return "No console registered";
                case ShipTurretShotReason.OutOfReach: return "Too far from the console";
                case ShipTurretShotReason.InOrbit: return "Ship in orbit";
                case ShipTurretShotReason.PowerOffline: return "No power";
                case ShipTurretShotReason.EmergencyProtocol: return "Emergency protocol";
                case ShipTurretShotReason.CoolingDown: return "Cooling down";
                case ShipTurretShotReason.SideNotSelected: return "Gun not selected";
                default: return "Shot refused";
            }
        }

        internal static TurretConsoleLeds ResolveLeds(bool unlocked, bool available, float cooldownRemaining)
        {
            return new TurretConsoleLeds(
                available && cooldownRemaining <= 0f,
                cooldownRemaining > 0f,
                unlocked && !available);
        }

        /// <summary>A live local view first, then another peer operating, then availability.</summary>
        internal static TurretConsoleSightMode ResolveSightMode(bool viewCreated, bool available, bool otherOperator)
        {
            if (viewCreated)
                return TurretConsoleSightMode.Operating;
            if (otherOperator)
                return TurretConsoleSightMode.InUse;
            return available ? TurretConsoleSightMode.Idle : TurretConsoleSightMode.Offline;
        }

        /// <summary>
        /// Integer that changes whenever the sight's state slot (TurretConsoleScreenText.WriteSlot) does:
        /// 0 ready, 1..999 tenths of a second of cooldown (rounded up), 1000 + block when blocked.
        /// </summary>
        internal static int StatusKey(TurretConsoleBlock block, float cooldownRemaining)
        {
            if (block != TurretConsoleBlock.None)
                return 1000 + (int)block;
            if (cooldownRemaining > 0f)
            {
                int tenths = (int)Math.Ceiling(cooldownRemaining * 10f - 1e-4f);
                return Math.Max(1, Math.Min(999, tenths));
            }

            return 0;
        }

        /// <summary>
        /// Vanilla look scaling (PlayerControllerB.PlayerLookInput): flipCamera negates x, invertY negates y. #1760 W15-B:
        /// each axis is then capped at <see cref="MaxSlewDegreesPerSecond"/> x <paramref name="dt"/> degrees (no turn when
        /// dt is zero or negative), so a fast flick turns at the cap and the surplus is dropped.
        /// </summary>
        internal static void ScaleLook(
            float rawX, float rawY, float sensitivity, bool flipCamera, bool invertY, float dt, out float dx, out float dy)
        {
            dx = rawX * LookScale * sensitivity;
            dy = rawY * LookScale * sensitivity;
            if (flipCamera)
                dx = -dx;
            if (invertY)
                dy = -dy;

            float cap = MaxSlewDegreesPerSecond * Math.Max(dt, 0f);
            dx = Math.Max(-cap, Math.Min(cap, dx));
            dy = Math.Max(-cap, Math.Min(cap, dy));
        }

        /// <summary>
        /// One look step of <paramref name="side"/>'s gun on <paramref name="layout"/>: through
        /// <see cref="TurretWallMount.ClampAim"/>, as the host authority and every peer's mirror clamp (#1760 W14-D: each
        /// wall gun stops at its own yaw limit, no wrap, and at its pitch floor for that yaw). True when the aim moved.
        /// </summary>
        internal static bool ApplyLook(
            TurretSide side, ShipLayoutType layout, float yaw, float pitch, float dx, float dy, out float newYaw, out float newPitch)
        {
            TurretWallMount.ClampAim(side, layout, yaw + dx, pitch + dy, out newYaw, out newPitch);
            return newYaw != yaw || newPitch != pitch;
        }

        /// <summary>
        /// #1760 W14-D: the gun a gun-select press names, cycling endlessly through the guns from <paramref name="selected"/>:
        /// the previous-gun press the previous gun, the next-gun press the next (non-negative modulo of
        /// <see cref="TurretSides.Count"/>), so a press is never a no-op. False with neither pressed, or with both pressed
        /// on the same frame (neither wins).
        /// </summary>
        internal static bool SideForSelect(TurretSide selected, bool previousPressed, bool nextPressed, out TurretSide side)
        {
            int step = nextPressed ? 1 : -1;
            side = (TurretSide)(((int)selected + step + TurretSides.Count) % TurretSides.Count);
            return previousPressed != nextPressed;
        }

        internal static float FireButtonDepth(float secondsSinceShot)
        {
            return secondsSinceShot >= 0f && secondsSinceShot < FireButtonPressSeconds
                ? FireButtonTravelMetres
                : 0f;
        }

        internal static float GripRecoil(float secondsSinceShot)
        {
            if (!(secondsSinceShot >= 0f))
                return 0f;
            float degrees = GripRecoilDegrees * (float)Math.Exp(-GripRecoilEaseRate * secondsSinceShot);
            return degrees < 0.01f ? 0f : degrees;
        }

        /// <summary>Unity Lerp semantics: the step fraction is clamped to [0, 1], so a long frame never overshoots.</summary>
        internal static float Ease(float current, float target, float rate, float dt)
        {
            float t = rate * dt;
            if (t < 0f)
                t = 0f;
            else if (t > 1f)
                t = 1f;
            return current + (target - current) * t;
        }
    }
}
