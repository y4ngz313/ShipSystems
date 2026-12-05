using System;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Rendering.Outlines;

namespace Y4NGZCompany.ShipSystems.Turret
{
    internal static partial class ShipTurret
    {
        // One per wall gun, indexed by TurretSide.
        private static readonly TurretGun[] Guns = { new TurretGun(TurretSide.Port), new TurretGun(TurretSide.Starboard) };

        /// <summary>The gun of <paramref name="side"/>; null for an undefined side.</summary>
        private static TurretGun GunOrNull(TurretSide side)
        {
            return TurretSides.IsValid(side) ? Guns[(int)side] : null;
        }

        /// <summary>
        /// One wall gun's state on this peer: its model, view, outline, lamp, audio, recoil, the mirror of the
        /// host's aim and cooldown, this peer's prediction and the host's aim broadcast. The asset caches, the lease mirror
        /// and the host authority stay shared on <see cref="ShipTurret"/>.
        /// </summary>
        private sealed class TurretGun
        {
            internal readonly TurretSide Side;

            internal TurretGun(TurretSide side)
            {
                Side = side;
            }

            // The spawned model, bound by name through ShipTurretRigContract; null while despawned.
            internal Transform Mount;
            internal Transform YawPivot;
            internal Transform PitchPivot;
            internal Transform GunNode;
            internal Transform Muzzle;
            internal Camera Camera;
            // The Room-layer collider proxies added to the model; empty while despawned.
            internal BoxCollider[] Proxies = Array.Empty<BoxCollider>();
            // The authored rest pose: aim and recoil are applied on top of it.
            internal Quaternion YawRestRotation = Quaternion.identity;
            internal Quaternion PitchRestRotation = Quaternion.identity;
            internal Vector3 GunRestPosition;
            // The gun's own -Z in its parent's units, so the recoil is metres whatever the parent scale.
            internal Vector3 GunRecoilAxis = Vector3.back;

            // The local view; only the gun the screen shows has one.
            internal RenderTexture View;
            internal float NextViewRenderAt;

            // The hostile outline on Camera; null until this gun's first local scan.
            internal OutlineEffect Outline;
            internal float NextOutlineScanAt;
            // False until the current view's first scan, which re-checks the effect's lease and always logs.
            internal bool OutlineViewScanned;

            // The status lamp, written through a property block only when its state changes.
            internal Renderer StatusLamp;
            internal float LampIntensity = 1f;
            internal ShipTurretLampState LampState;
            internal bool LampWritten;

            internal AudioSource FireSource;
            internal AudioSource RotateSource;
            internal float LastRotateAt;
            internal float RotateCueStopAt;
            internal int LastRotateDirection;
            internal float RecoilStartedAt = -100f;

            // Every peer's mirror of the host's state for this gun; the host applies its own state directly.
            internal float TargetYaw;
            internal float TargetPitch;
            internal float CooldownEndsAt;
            // What the model shows: the local prediction while this peer operates this gun, else eased toward the target.
            internal float VisualYaw;
            internal float VisualPitch;

            // The local operator's prediction.
            internal float LocalYaw;
            internal float LocalPitch;
            internal bool LocalAimDirty;
            internal float NextAimSendAt;
            internal float ShotPendingUntil;

            // Host only.
            internal bool HostAimDirty;
            internal float NextAimBroadcastAt;

            /// <summary>The mount and muzzle exist on this peer.</summary>
            internal bool IsSpawned => Mount != null && Muzzle != null;

            internal float CooldownRemaining => Math.Max(0f, CooldownEndsAt - Time.realtimeSinceStartup);

            /// <summary>Despawn: forgets the model and everything bound to it; the aim and cooldown mirrors stay.</summary>
            internal void ForgetModel()
            {
                Mount = null;
                YawPivot = null;
                PitchPivot = null;
                GunNode = null;
                Muzzle = null;
                Camera = null;
                Proxies = Array.Empty<BoxCollider>();
                FireSource = null;
                RotateSource = null;
                LastRotateDirection = 0;
                RecoilStartedAt = -100f;
                ShotPendingUntil = 0f;
            }

            /// <summary>Session reset: aim (0, 0), cooldown ready, nothing pending or due.</summary>
            internal void ResetSession()
            {
                TargetYaw = 0f;
                TargetPitch = 0f;
                CooldownEndsAt = 0f;
                VisualYaw = 0f;
                VisualPitch = 0f;
                LocalYaw = 0f;
                LocalPitch = 0f;
                LocalAimDirty = false;
                NextAimSendAt = 0f;
                ShotPendingUntil = 0f;
                HostAimDirty = false;
                NextAimBroadcastAt = 0f;
            }
        }
    }
}
