using System;
using UnityEngine;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 the TURRET refit for console furniture and other callers; #1760 W14-D two wall guns
    /// (<see cref="TurretSide"/>: T01 port, T02 starboard) behind one console and one operator. The
    /// host decides every claim, gun selection and shot; this surface only asks, predicts the local
    /// operator's gun choice and aim, and reports. Members without a side mean the selected gun
    /// (<see cref="SelectedSide"/>).
    ///
    /// <para>Aim is degrees per gun, relative to its wall mount. Yaw turns about the ship's up axis,
    /// 0 straight out of the gun's wall, positive toward the bow on the port gun and toward the stern
    /// on the starboard gun, clamped into ±<see cref="YawLimitDeg"/> of that gun (no wrap). Pitch is
    /// elevation: positive aims up, clamped into [<see cref="PitchMinDeg"/>, <see cref="PitchMaxDeg"/>]; at some
    /// yaws on some layouts a gun's floor is higher (the Wider port gun stops at -40 beyond yaw +75).</para>
    /// </summary>
    public static class ShipTurretApi
    {
        /// <summary>The applied host-effective TURRET level is at least 1.</summary>
        public static bool IsUnlocked => ShipTurret.IsUnlocked;

        /// <summary>Unlocked, ship power online, no emergency protocol, landed, and the guns spawned.</summary>
        public static bool IsAvailable => ShipTurret.IsAvailable;

        /// <summary>Whether <paramref name="side"/>'s gun stands on this peer.</summary>
        public static bool IsGunSpawned(TurretSide side) => ShipTurret.IsGunSpawned(side);

        /// <summary>The operator's transport client id; <see cref="ulong.MaxValue"/> when none.</summary>
        public static ulong OperatorClientId => ShipTurret.OperatorClientId;

        /// <summary>
        /// The replicated operator is this peer. It lags this peer's own intent by a round trip:
        /// right after <see cref="ReleaseOperator"/>, or while a late acceptance is handed back, it
        /// is still true while <see cref="View"/> is null and aim and shot calls refuse. Use
        /// <c>View != null</c> for "this peer is operating now".
        /// </summary>
        public static bool LocalIsOperator => ShipTurret.LocalIsOperator;

        /// <summary>
        /// The gun the operator aims and fires: this peer's own (predicted) choice while it operates, the
        /// host's replicated selection otherwise. Port after a reset.
        /// </summary>
        public static TurretSide SelectedSide => ShipTurret.SelectedSide;

        /// <summary>Seconds until the host accepts the selected gun's next shot, as last replicated.</summary>
        public static float CooldownRemaining => ShipTurret.CooldownRemaining;

        /// <summary>Seconds until the host accepts <paramref name="side"/>'s next shot, as last replicated.</summary>
        public static float GetCooldownRemaining(TurretSide side) => ShipTurret.GetCooldownRemaining(side);

        /// <summary>
        /// The selected gun's camera at 512x384, rendered at most 30 times a second. Null unless this peer
        /// is operating: <see cref="LocalIsOperator"/>, not released since its claim, and the
        /// gun spawned. Non-null is the signal to show the operator screen and accept input. A gun
        /// switch replaces it with the new gun's view.
        /// </summary>
        public static RenderTexture View => ShipTurret.View;

        /// <summary><see cref="View"/> when <paramref name="side"/> is the operated gun; null for the other gun (only one camera renders).</summary>
        public static RenderTexture GetView(TurretSide side) => ShipTurret.GetView(side);

        /// <summary>The selected gun's (yaw, pitch): the local prediction for the operator, the replicated target otherwise.</summary>
        public static Vector2 Aim => ShipTurret.Aim;

        /// <summary><paramref name="side"/>'s (yaw, pitch): the local prediction while this peer operates that gun, the replicated target otherwise.</summary>
        public static Vector2 GetAim(TurretSide side) => ShipTurret.GetAim(side);

        /// <summary>Degrees either side of straight out of the wall that <paramref name="side"/> turns (port 90, starboard 95).</summary>
        public static float YawLimitDeg(TurretSide side) => TurretWallMount.YawLimitDeg(side);

        /// <summary>Degrees. The lowest pitch anywhere (-46); a gun's floor is higher at some yaws on some layouts.</summary>
        public static float PitchMinDeg => ShipTurretAuthority.PitchMinDeg;

        /// <summary>Degrees. The highest pitch (+25).</summary>
        public static float PitchMaxDeg => ShipTurretAuthority.PitchMaxDeg;

        /// <summary>Adds a console's operator anchor (where the operator stands). Idempotent; null is ignored.</summary>
        public static void RegisterConsole(Transform operatorAnchor) => ShipTurret.RegisterConsole(operatorAnchor);

        public static void UnregisterConsole(Transform operatorAnchor) => ShipTurret.UnregisterConsole(operatorAnchor);

        /// <summary>
        /// Asks the host for the turret; false when it is locally known impossible. The verdict
        /// arrives through <see cref="OperatorChanged"/>. The claim stands until
        /// <see cref="ReleaseOperator"/>, a refusal, or a host release (the operator died, left, walked
        /// out of Console Reach plus slack, the ship returned to orbit, or the turret despawned).
        /// </summary>
        public static bool TryClaimOperator() => ShipTurret.TryClaimOperator();

        /// <summary>
        /// Gives the turret back and drops <see cref="View"/> at once. Also cancels a claim still
        /// awaiting the host: a late acceptance is handed straight back.
        /// </summary>
        public static void ReleaseOperator() => ShipTurret.ReleaseOperator();

        /// <summary>Operator only: the selected gun's aim to predict and send (at most 20 times a second), clamped for that gun.</summary>
        public static void SetLocalAim(float yawDeg, float pitchDeg) => ShipTurret.SetLocalAim(yawDeg, pitchDeg);

        /// <summary>
        /// Picks the gun this peer aims and fires; predicted at once, sent to the host while this peer holds or awaits a
        /// claim, else kept for its next claim. The new gun's aim continues from where the host has it. False for an
        /// undefined side or when the request could not be sent.
        /// </summary>
        public static bool Select(TurretSide side) => ShipTurret.Select(side);

        /// <summary>Operator only: fires the selected gun; false when locally unavailable, cooling down or awaiting a verdict; the host decides through <see cref="ShotResolved"/>.</summary>
        public static bool RequestShot() => ShipTurret.RequestShot();

        /// <summary>The new operator id, on every peer when it changes, and on a claimant when the host answers its claim.</summary>
        public static event Action<ulong> OperatorChanged;

        /// <summary>Every peer for an accepted shot; only the requester for a refusal.</summary>
        public static event Action<ShotResult> ShotResolved;

        internal static void RaiseOperatorChanged(ulong operatorClientId)
        {
            Action<ulong> handlers = OperatorChanged;
            if (handlers == null)
                return;

            foreach (Delegate handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<ulong>)handler)(operatorClientId);
                }
                catch (Exception ex)
                {
                    ModuleLog.ShipSystems.LogWarning($"[ShipSystems.Turret] OperatorChanged subscriber threw: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        internal static void RaiseShotResolved(ShotResult result)
        {
            Action<ShotResult> handlers = ShotResolved;
            if (handlers == null)
                return;

            foreach (Delegate handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<ShotResult>)handler)(result);
                }
                catch (Exception ex)
                {
                    ModuleLog.ShipSystems.LogWarning($"[ShipSystems.Turret] ShotResolved subscriber threw: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
    }

    /// <summary>The host's verdict on one turret shot.</summary>
    public readonly struct ShotResult
    {
        public ShotResult(bool accepted, ShipTurretShotReason reason, ShipTurretHitKind hitKind, Vector3 hitPoint, TurretSide side)
        {
            Accepted = accepted;
            Reason = reason;
            HitKind = hitKind;
            HitPoint = hitPoint;
            Side = side;
        }

        public bool Accepted { get; }

        public ShipTurretShotReason Reason { get; }

        /// <summary><see cref="ShipTurretHitKind.None"/> for a refusal or a miss.</summary>
        public ShipTurretHitKind HitKind { get; }

        /// <summary>#1760 W15-A: where the shell will burst, or where its flight ends on a miss; raised at the launch.</summary>
        public Vector3 HitPoint { get; }

        /// <summary>The gun the shot was requested from (and, when accepted, fired).</summary>
        public TurretSide Side { get; }
    }
}
