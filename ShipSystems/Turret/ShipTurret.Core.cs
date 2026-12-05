using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Rendering;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// The TURRET refit's two wall guns (<see cref="TurretSide"/>) on every peer, behind one
    /// console and one operator lease. The host owns <see cref="Authority"/> and decides every claim, gun selection and
    /// shot; every peer, the host included, mirrors the host's operator, selected gun and both guns' aim and cooldown from
    /// <c>TurretState</c>/<c>TurretAimState</c>, eases both models toward the replicated aim, and plays shot effects on the
    /// gun a <c>TurretShotResult</c> names. The local operator predicts its own gun selection and that gun's aim.
    /// <see cref="TurretEffect"/> spawns and despawns both models on their wall mounts; <see cref="ShipTurretApi"/> is the
    /// public surface.
    /// </summary>
    internal static partial class ShipTurret
    {
        private const ulong NoOperator = ShipTurretAuthority.NoOperator;
        // The feed camera's far clip and the hostile outline's reach; not the shot's range.
        private const float ViewDistanceMetres = 260f;
        private const float CameraFieldOfView = 72f;
        private const float CameraNearClip = 0.03f;
        private static readonly Color CameraFallbackBackground = new Color(0.06f, 0.08f, 0.10f, 1f);
        private const int ViewWidth = 512;
        private const int ViewHeight = 384;
        // HDRP copies the scene depth into the view's depth buffer and the outline depth-tests
        // against it; 32 bits keep reversed-Z precision out to the 260 m far clip.
        private const int ViewDepthBits = 32;
        private const float ViewIntervalSeconds = 1f / 30f;
        // The whole target, set before every render.
        private static readonly Rect FullViewport = new Rect(0f, 0f, 1f, 1f);
        private const float AimSendIntervalSeconds = 0.05f;
        private const float ShotPendingSeconds = 1f;
        private const float AimEasePerSecond = 12f;

        // Host decisions. Clients never call its mutators, except SetMountedLayout: the layout their own mounts stand on.
        private static readonly ShipTurretAuthority Authority = new ShipTurretAuthority();
        // Operator anchors registered by console furniture on this peer.
        private static readonly List<Transform> Consoles = new List<Transform>();

        // The applied host-effective TURRET level, from TurretEffect.
        private static int _level;

        // One tick on the always-active ship root drives both guns.
        private static ShipTurretTick _tick;
        // The local debug preview (SetDebugPreview) and the gun it shows; never sent anywhere.
        private static bool _debugPreview;
        private static TurretSide _debugPreviewSide;

        // Every peer's mirror of the host's lease and selection; the host applies its own state directly.
        private static ulong _operator = NoOperator;
        private static TurretSide _hostSide;
        private static bool _hasState;

        // The gun this peer aims and fires while it operates: predicted on Select and sent to the host.
        // The mirrored _hostSide never overwrites it.
        private static TurretSide _localSide;
        // This peer claimed the turret and has not released it since; a late acceptance without
        // it is handed straight back.
        private static bool _localClaimIntent;
        /// <summary>True from a local claim until it is refused, released or force-released. It stays true while a newer claim awaits its verdict, so an intermediate OperatorChanged(none) during a quick re-claim does not clear it.</summary>
        internal static bool LocalClaimActive => _localClaimIntent;
        // Claims this peer sent that the host has not answered yet. The host answers each with
        // exactly one TurretState carrying replyTo = this peer; while any is unanswered, an older
        // answer or a release cannot end the newest claim. Kept across a despawn: the answers
        // still arrive.
        private static int _pendingClaims;

        // Host only.
        private static bool _lastInShipPhase = true;

        internal static bool IsUnlocked => _level >= 1;

        /// <summary>A gun's mount and muzzle exist on this peer (the refit builds both together).</summary>
        internal static bool IsSpawned => Guns[(int)TurretSide.Port].IsSpawned || Guns[(int)TurretSide.Starboard].IsSpawned;

        internal static bool IsGunSpawned(TurretSide side)
        {
            TurretGun gun = GunOrNull(side);
            return gun != null && gun.IsSpawned;
        }

        internal static bool IsAvailable
        {
            get
            {
                if (!IsUnlocked || !IsSpawned || !ShipSystemsApi.IsShipPowerOnline())
                    return false;
                ShipSystemsController controller = ShipSystemsController.Instance;
                if (controller != null && controller.EmergencyProtocolActive)
                    return false;
                return !InShipPhase();
            }
        }

        internal static ulong OperatorClientId => _operator;

        internal static bool LocalIsOperator => _operator != NoOperator && _operator == LocalClientId();

        /// <summary>The host names this peer operator and this peer still wants the turret.</summary>
        private static bool LocalOperating => LocalIsOperator && _localClaimIntent;

        /// <summary>The selected gun: this peer's own choice while it operates, else the host's.</summary>
        internal static TurretSide SelectedSide => TurretPeerRules.DisplayedSide(LocalOperating, _localSide, _hostSide);

        /// <summary>The host's selected gun as last replicated, whoever operates.</summary>
        internal static TurretSide HostSelectedSide => _hostSide;

        /// <summary>This peer's own gun choice (its next claim's first gun, and its gun while it operates).</summary>
        internal static TurretSide LocalSelectedSide => _localSide;

        /// <summary>The gun whose view <see cref="ScreenView"/> shows: the operator's choice, else the debug preview's gun.</summary>
        internal static TurretSide ScreenSide => LocalOperating ? _localSide : _debugPreviewSide;

        /// <summary>The selected gun's cooldown, as last replicated.</summary>
        internal static float CooldownRemaining => GetCooldownRemaining(SelectedSide);

        internal static float GetCooldownRemaining(TurretSide side)
        {
            TurretGun gun = GunOrNull(side);
            return gun != null ? gun.CooldownRemaining : 0f;
        }

        /// <summary>The selected gun's view while this peer operates it; null otherwise.</summary>
        internal static RenderTexture View => GetView(_localSide);

        /// <summary>The view of <paramref name="side"/> while this peer operates that gun; only the selected gun has one.</summary>
        internal static RenderTexture GetView(TurretSide side)
        {
            TurretGun gun = GunOrNull(side);
            return gun != null && LocalOperating && side == _localSide && gun.IsSpawned ? gun.View : null;
        }

        /// <summary>
        /// What the console screen shows: <see cref="View"/>, or the debug preview's view (of
        /// <see cref="ScreenSide"/>). Only the screen's source selection reads it; focus and every other consumer keep
        /// <see cref="View"/>.
        /// </summary>
        internal static RenderTexture ScreenView
        {
            get
            {
                if (!LocalOperating && !_debugPreview)
                    return null;
                TurretGun gun = Guns[(int)ScreenSide];
                return gun.IsSpawned ? gun.View : null;
            }
        }

        /// <summary>The debug preview is on and its gun is spawned.</summary>
        internal static bool DebugPreviewActive => _debugPreview && IsGunSpawned(_debugPreviewSide);

        /// <summary>The selected gun's (yaw, pitch): the local prediction for the operator, the replicated target otherwise.</summary>
        internal static Vector2 Aim => GetAim(SelectedSide);

        /// <summary>(yaw, pitch) of <paramref name="side"/>: the local prediction while this peer operates that gun, else the replicated target.</summary>
        internal static Vector2 GetAim(TurretSide side)
        {
            TurretGun gun = GunOrNull(side);
            if (gun == null)
                return Vector2.zero;
            return LocalOperating && side == _localSide
                ? new Vector2(gun.LocalYaw, gun.LocalPitch)
                : new Vector2(gun.TargetYaw, gun.TargetPitch);
        }

        internal static void SetLevel(int level)
        {
            _level = Math.Max(0, level);
        }

        /// <summary>
        /// The layout both guns stand on on this peer; every aim clamp here (the host authority, the client mirror,
        /// the console's look and the local prediction) uses its pitch floors.
        /// </summary>
        internal static ShipLayoutType MountedLayout => Authority.MountedLayout;

        /// <summary>
        /// The refit pass built or kept both guns on <paramref name="layout"/>'s mounts. On the host a stored aim the new
        /// layout's floors move is replicated from the tick.
        /// </summary>
        internal static void SetMountedLayout(ShipLayoutType layout)
        {
            if (!Authority.SetMountedLayout(layout) || !NetworkRole.IsListeningServer())
                return;
            for (int i = 0; i < Guns.Length; i++)
                Guns[i].HostAimDirty = true;
        }

        /// <summary>
        /// A local debug preview for Debug Tools. While on, the tick renders <paramref name="side"/>'s view as if
        /// this peer operated it (<see cref="ScreenView"/> returns it, the console screen shows it) without claiming, aiming
        /// or sending anything; <see cref="View"/> stays operator-only. Ignored while that gun is despawned; a despawn or
        /// session reset turns it off. Off releases the view on the next tick unless the local player operates.
        /// </summary>
        internal static void SetDebugPreview(bool on, TurretSide side)
        {
            _debugPreview = on && IsGunSpawned(side);
            if (_debugPreview)
                _debugPreviewSide = side;
        }

        internal static void RegisterConsole(Transform operatorAnchor)
        {
            if (operatorAnchor == null || Consoles.Contains(operatorAnchor))
                return;
            Consoles.Add(operatorAnchor);
        }

        internal static void UnregisterConsole(Transform operatorAnchor)
        {
            // A destroyed anchor compares equal to null but must still be removable.
            if (ReferenceEquals(operatorAnchor, null))
                return;
            Consoles.Remove(operatorAnchor);
        }

        /// <summary>
        /// Builds <paramref name="side"/>'s model under <paramref name="mount"/>, binds its named nodes and makes sure the
        /// one tick runs on the always-active ship root.
        /// </summary>
        internal static void Spawn(TurretSide side, Transform mount, Transform shipRoot)
        {
            TurretGun gun = GunOrNull(side);
            if (gun == null || mount == null || shipRoot == null)
                return;

            EnsureAssetsLoaded();
            gun.Mount = mount;

            // BuildVisual guarantees every contract node.
            Transform model = BuildVisual(gun, mount);
            gun.YawPivot = model.Find(ShipTurretRigContract.YawPivotPath);
            gun.PitchPivot = model.Find(ShipTurretRigContract.PitchPivotPath);
            gun.GunNode = model.Find(ShipTurretRigContract.GunPath);
            gun.Muzzle = model.Find(ShipTurretRigContract.MuzzlePath);
            gun.YawRestRotation = gun.YawPivot.localRotation;
            gun.PitchRestRotation = gun.PitchPivot.localRotation;
            gun.GunRestPosition = gun.GunNode.localPosition;
            // As the console's fire button: the gun's own -Z, rotated into its parent and in parent units.
            Transform gunParent = gun.GunNode.parent;
            float parentScale = gunParent != null ? Mathf.Abs(gunParent.lossyScale.z) : 1f;
            if (parentScale < 1e-6f)
                parentScale = 1f;
            gun.GunRecoilAxis = gun.GunNode.localRotation * Vector3.back / parentScale;

            CreateCamera(gun, model.Find(ShipTurretRigContract.CameraPath));
            BindLamp(gun, model.Find(ShipTurretRigContract.StatusLampPath));
            BindPaint(model);
            EnsureAudioSources(gun);

            gun.VisualYaw = gun.TargetYaw;
            gun.VisualPitch = gun.TargetPitch;
            ApplyAim(gun);

            EnsureTick(shipRoot);
            _lastInShipPhase = InShipPhase();
        }

        // The operator's view looks out of the prefab's Camera node (+Z out); the recoil moves only this child.
        private static void CreateCamera(TurretGun gun, Transform cameraNode)
        {
            var cameraGo = new GameObject("TurretCamera");
            cameraGo.transform.SetParent(cameraNode, worldPositionStays: false);
            cameraGo.transform.localPosition = Vector3.zero;
            cameraGo.transform.localRotation = Quaternion.identity;
            Camera camera = cameraGo.AddComponent<Camera>();
            camera.enabled = false;
            // Clear to the skybox; the outline and scanline passes do not depend on the background.
            camera.clearFlags = CameraClearFlags.Skybox;
            camera.backgroundColor = CameraFallbackBackground;
            camera.cullingMask = TurretCameraRecipe.CullingMask(LayerMask.NameToLayer);
            camera.nearClipPlane = CameraNearClip;
            camera.farClipPlane = ViewDistanceMetres;
            camera.fieldOfView = CameraFieldOfView;
            // HDRP camera data waits for the first view (PromoteCamera), as on LethalCCTV's feed cameras.
            gun.Camera = camera;
        }

        /// <summary>
        /// Both mounts were torn down (level 0, a layout rebuild, teardown): ends this peer's claim, releases the views,
        /// forgets both models and, on the host, releases any other operator, which every peer hears as a
        /// <c>TurretState</c>.
        /// </summary>
        internal static void OnDespawn()
        {
            ReleaseOperator();
            _debugPreview = false;
            // Shells in flight end without a burst.
            ClearShells();
            for (int i = 0; i < Guns.Length; i++)
            {
                // Unconditional: the tick that would release it goes with the model.
                ReleaseView(Guns[i]);
                // Before the camera is forgotten: the effect lives on the camera's GameObject.
                DestroyOutline(Guns[i]);
            }

            DestroyTick();
            // After the mounts' Destroy: the slots skip dead renderers and still destroy every clone.
            ReleasePaint();
            DestroySpawnedMaterials();
            for (int i = 0; i < Guns.Length; i++)
            {
                ResetLamp(Guns[i]);
                Guns[i].ForgetModel();
            }

            if (NetworkRole.IsListeningServer())
                HostForceRelease();
        }

        /// <summary>Disconnect: no operator, Port selected, both guns at aim (0, 0) with the cooldown ready, no view, no outline effect, no shell in flight, nothing pending.</summary>
        internal static void ResetSession()
        {
            ulong previous = _operator;
            Authority.Reset();
            _operator = NoOperator;
            _hostSide = TurretSide.Port;
            _localSide = TurretSide.Port;
            _hasState = false;
            _localClaimIntent = false;
            _pendingClaims = 0;
            _lastInShipPhase = true;
            // The host shot log (pending result lines, the no-enemy summary) and every shell in flight,
            // dropped without a burst.
            Array.Clear(ShotResultEnemies, 0, ShotResultEnemies.Length);
            _shotResultEnemyCount = 0;
            _shotResultLogAt = 0f;
            _nextShotSummaryLogAt = 0f;
            _shotsBurstSinceSummary = 0;
            _shotsNoneSinceSummary = 0;
            ClearShells();
            _debugPreview = false;
            _debugPreviewSide = TurretSide.Port;
            for (int i = 0; i < Guns.Length; i++)
            {
                Guns[i].ResetSession();
                ReleaseView(Guns[i]);
                // The camera may outlive the session until the ledger clear despawns it.
                DestroyOutline(Guns[i]);
            }

            if (previous != NoOperator)
                ShipTurretApi.RaiseOperatorChanged(NoOperator);
        }

        /// <summary>Plugin teardown, after the mounts are gone: the session state, the tick and every generated asset.</summary>
        internal static void Teardown()
        {
            ResetSession();
            // A tick a shell put on the ship root without standing guns (EnsureShellTick) has no despawn to remove it.
            DestroyTick();
            Consoles.Clear();
            ReleasePaint();
            ReleaseAssets();
        }

        internal static void Tick()
        {
            float now = Time.realtimeSinceStartup;
            if (NetworkRole.IsListeningServer())
                HostTick(now);
            // Before the view renders, so the feed shows each shell where it is this frame.
            TickShells(Time.time);
            TickLocalOperator(now);
            float deltaTime = Time.unscaledDeltaTime;
            for (int i = 0; i < Guns.Length; i++)
            {
                TickVisual(Guns[i], deltaTime);
                TickLamp(Guns[i]);
            }

            TickAudioCues();
        }

        /// <summary>The operator's aim for the selected gun, clamped for that gun on the mounted layout; sent from the tick.</summary>
        internal static void SetLocalAim(float yawDeg, float pitchDeg)
        {
            if (!LocalOperating || !IsFinite(yawDeg) || !IsFinite(pitchDeg))
                return;

            TurretGun gun = Guns[(int)_localSide];
            TurretWallMount.ClampAim(_localSide, MountedLayout, yawDeg, pitchDeg, out float yaw, out float pitch);
            Vector2 delta = new Vector2(yaw - gun.LocalYaw, pitch - gun.LocalPitch);
            gun.LocalYaw = yaw;
            gun.LocalPitch = pitch;
            if (delta.sqrMagnitude <= 0f)
                return;

            gun.LocalAimDirty = true;
            PlayRotateCue(gun, delta);
        }

        /// <summary>
        /// This peer picks the gun it aims and fires. Predicted at once; while this peer holds or awaits a claim it
        /// is sent to the host (<c>Select</c>, after the old gun's unsent aim on the same ordered channel), else it is kept as
        /// the next claim's first gun. The new gun's aim continues from where the host last had it, and while this peer
        /// operates the view moves to it at once, so <see cref="View"/> never reads null across the switch. False for an
        /// undefined side or when the request could not be sent.
        /// </summary>
        internal static bool Select(TurretSide side)
        {
            if (!TurretSides.IsValid(side))
                return false;
            if (side == _localSide)
                return true;

            TurretGun previous = Guns[(int)_localSide];
            bool operating = LocalOperating;
            if (_localClaimIntent)
            {
                // The host takes aim only for its selected gun, so the old gun's last aim goes first.
                if (operating && previous.LocalAimDirty)
                {
                    previous.LocalAimDirty = false;
                    SendAim(previous.Side, previous.LocalYaw, previous.LocalPitch);
                }

                if (!SendSelect(side))
                    return false;
            }

            _localSide = side;
            TurretGun next = Guns[(int)side];
            next.LocalYaw = next.TargetYaw;
            next.LocalPitch = next.TargetPitch;
            next.LocalAimDirty = false;
            if (operating)
            {
                previous.LocalAimDirty = false;
                ReleaseView(previous);
                EnsureView(next);
            }

            return true;
        }

        private static void TickLocalOperator(float now)
        {
            bool operating = LocalOperating;
            if (!operating && !DebugPreviewActive)
            {
                for (int i = 0; i < Guns.Length; i++)
                {
                    Guns[i].LocalAimDirty = false;
                    ReleaseView(Guns[i]);
                }

                return;
            }

            TurretGun gun = Guns[(int)ScreenSide];
            // Only the screen's gun renders; the other gun's camera stays idle and holds no view (a gun switch drops it here).
            TurretGun other = Guns[(int)TurretSides.Other(gun.Side)];
            if (other.View != null)
                ReleaseView(other);

            // The debug preview renders without operating: nothing to send.
            if (operating && gun.LocalAimDirty && now >= gun.NextAimSendAt)
            {
                gun.LocalAimDirty = false;
                gun.NextAimSendAt = now + AimSendIntervalSeconds;
                SendAim(gun.Side, gun.LocalYaw, gun.LocalPitch);
            }

            EnsureView(gun);
            Camera camera = gun.Camera;
            if (camera == null || now < gun.NextViewRenderAt || !camera.gameObject.activeInHierarchy)
                return;
            gun.NextViewRenderAt = now + ViewIntervalSeconds;
            // Rate-limited inside; before the render, so this frame's composite draws fresh targets.
            ScanOutlineTargets(gun, now);
            camera.targetTexture = gun.View;
            // The whole view, and the volumes the local player's camera blends, before every render.
            camera.rect = FullViewport;
            FollowGameplayVolumes(camera);
            camera.Render();
            // Right after the render, into the same texture, before anything else draws into it.
            CompositeOutline(gun);
        }

        private static void TickVisual(TurretGun gun, float deltaTime)
        {
            if (LocalOperating && gun.Side == _localSide)
            {
                gun.VisualYaw = gun.LocalYaw;
                gun.VisualPitch = gun.LocalPitch;
            }
            else
            {
                // Yaw is clamped, never wrapped, so it eases straight to the target.
                float t = 1f - Mathf.Exp(-AimEasePerSecond * deltaTime);
                gun.VisualYaw = Mathf.Lerp(gun.VisualYaw, gun.TargetYaw, t);
                gun.VisualPitch = Mathf.Lerp(gun.VisualPitch, gun.TargetPitch, t);
            }
            ApplyAim(gun);
        }

        // Pitch is elevation (positive up); a positive Euler X turns the barrel down. Both turns sit on
        // the asset's authored rest pose; the recoil slides the gun back along its own -Z.
        private static void ApplyAim(TurretGun gun)
        {
            float recoil = GetCurrentRecoil01(gun);
            if (gun.YawPivot != null)
                gun.YawPivot.localRotation = gun.YawRestRotation * Quaternion.Euler(0f, gun.VisualYaw, 0f);
            if (gun.PitchPivot != null)
                gun.PitchPivot.localRotation = gun.PitchRestRotation * Quaternion.Euler(-gun.VisualPitch + RecoilPitchKick * recoil, 0f, 0f);
            if (gun.GunNode != null)
                gun.GunNode.localPosition = gun.GunRestPosition + gun.GunRecoilAxis * (RecoilDistance * recoil);
            if (gun.Camera != null)
            {
                gun.Camera.transform.localPosition = new Vector3(0f, 0f, -CameraRecoilDistance * recoil);
                gun.Camera.transform.localRotation = Quaternion.Euler(CameraRecoilPitch * recoil, 0f, 0f);
            }
        }

        /// <summary>The gun's local view (operating or the debug preview); never while that gun is despawned.</summary>
        private static void EnsureView(TurretGun gun)
        {
            if (gun.View != null || !gun.IsSpawned)
                return;

            gun.View = new RenderTexture(ViewWidth, ViewHeight, ViewDepthBits, RenderTextureFormat.ARGB32)
            {
                name = gun.Side == TurretSide.Starboard ? "Y4NGZ_ShipTurretView_Starboard" : "Y4NGZ_ShipTurretView_Port",
                useMipMap = false,
                autoGenerateMips = false
            };
            gun.View.Create();
            gun.NextViewRenderAt = 0f;
            if (gun.Camera != null)
            {
                PromoteCamera(gun.Camera);
                gun.Camera.targetTexture = gun.View;
            }
        }

        /// <summary>
        /// LethalCCTV's feed-camera recipe, which renders in game, applied when a view first needs
        /// the camera. As on CCTV the HDRP camera data waits until now (data on a disabled spawned camera
        /// leaked stripped frame settings into HDRP's probe and volume sampling); Core's feed profile then
        /// strips post-processing, exposure, custom passes, motion vectors and the other passes a feed
        /// rendered by hand does not need (custom passes blacked CCTV feeds out). Volumetrics stay on for the
        /// turret (<see cref="TurretCameraRecipe.Volumetrics"/>), so volumetric fog shows on the
        /// console. Runs before the first outline scan attaches the effect, so its overlay lease lands on a
        /// promoted feed camera. Idempotent; the profile lives as long as the camera.
        /// </summary>
        private static void PromoteCamera(Camera camera)
        {
            HDAdditionalCameraData hdrp = camera.GetComponent<HDAdditionalCameraData>();
            if (hdrp == null)
                hdrp = camera.gameObject.AddComponent<HDAdditionalCameraData>();
            // Clear to the moon's sky; the fallback only shows when HDRP has no valid sky.
            hdrp.clearColorMode = HDAdditionalCameraData.ClearColorMode.Sky;
            hdrp.backgroundColorHDR = CameraFallbackBackground;
            CameraRenderProfile.ApplyFeedProfile(
                camera, TurretCameraRecipe.ShadowMaps, TurretCameraRecipe.AmbientOcclusion, TurretCameraRecipe.Volumetrics);
        }

        /// <summary>
        /// The turret blends the volumes the local gameplay camera blends: its volume layer mask
        /// (<see cref="TurretCameraRecipe.FeedVolumeLayerMask"/>) and its transform as the anchor for local
        /// volumes. Exposure and post stay the feed profile's. Re-resolved before every render, so the anchor
        /// never outlives the player's camera.
        /// </summary>
        private static void FollowGameplayVolumes(Camera camera)
        {
            HDAdditionalCameraData data = camera.GetComponent<HDAdditionalCameraData>();
            if (data == null)
                return;

            Camera gameplay = LocalGameplayCamera();
            HDAdditionalCameraData gameplayData = gameplay != null ? gameplay.GetComponent<HDAdditionalCameraData>() : null;
            data.volumeLayerMask = TurretCameraRecipe.FeedVolumeLayerMask(
                gameplayData != null, gameplayData != null ? gameplayData.volumeLayerMask.value : 0);
            data.volumeAnchorOverride = gameplay != null ? gameplay.transform : null;
        }

        private static Camera LocalGameplayCamera()
        {
            GameNetworkManager game = GameNetworkManager.Instance;
            PlayerControllerB player = game != null ? game.localPlayerController : null;
            return player != null ? player.gameplayCamera : null;
        }

        private static void ReleaseView(TurretGun gun)
        {
            // Every path that drops a view (quit, release, force release, despawn, reset, a gun switch) drops its outline targets.
            ReleaseOutline(gun);
            if (gun.View == null)
                return;

            // The camera must not hold the texture it is about to lose.
            if (gun.Camera != null)
                gun.Camera.targetTexture = null;
            gun.View.Release();
            UnityEngine.Object.Destroy(gun.View);
            gun.View = null;
        }

        // One tick drives both guns and every shell; a spawn keeps the tick already on this root.
        private static void EnsureTick(Transform shipRoot)
        {
            if (_tick != null && _tick.gameObject == shipRoot.gameObject)
                return;

            // Shells advance only on a live tick, so any still in flight without one (the tick went with its
            // root) are stale: they end here without a burst instead of all bursting late on the new tick.
            if (_tick == null)
                ClearShells();
            DestroyTick();
            _tick = shipRoot.gameObject.AddComponent<ShipTurretTick>();
        }

        /// <summary>
        /// Shells fly on the tick, which a peer without built guns (its refit not applied yet, or a rebuild under
        /// way) lacks. This puts it on the ship root a spawn uses (<c>StartOfRound.elevatorTransform</c>; the spawn then keeps
        /// it), so that peer's shell bursts and hurts its player on time; <see cref="Tick"/> runs with either gun absent.
        /// False when there is no tick and no ship root to put one on.
        /// </summary>
        private static bool EnsureShellTick()
        {
            if (_tick != null)
                return true;
            StartOfRound round = StartOfRound.Instance;
            Transform shipRoot = round != null ? round.elevatorTransform : null;
            if (shipRoot == null)
                return false;
            EnsureTick(shipRoot);
            return true;
        }

        private static void DestroyTick()
        {
            if (_tick != null)
                UnityEngine.Object.Destroy(_tick);
            _tick = null;
        }

        private static bool InShipPhase()
        {
            StartOfRound round = StartOfRound.Instance;
            return round == null || round.inShipPhase;
        }

        private static bool IsAlive(PlayerControllerB player)
        {
            return player != null && player.isPlayerControlled && !player.isPlayerDead;
        }

        private static bool LocalPlayerAlive()
        {
            GameNetworkManager game = GameNetworkManager.Instance;
            return game != null && IsAlive(game.localPlayerController);
        }

        private static ulong LocalClientId()
        {
            NetworkManager nm = NetworkManager.Singleton;
            return nm != null && nm.IsListening ? nm.LocalClientId : NoOperator;
        }

        private static bool HasLiveConsole()
        {
            PruneConsoles();
            return Consoles.Count > 0;
        }

        private static void PruneConsoles()
        {
            for (int i = Consoles.Count - 1; i >= 0; i--)
            {
                if (Consoles[i] == null)
                    Consoles.RemoveAt(i);
            }
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }

    /// <summary>
    /// Drives <see cref="ShipTurret.Tick"/> while the guns are spawned or a shell flies. It sits on the always-active
    /// ship root rather than a mount, which a layout rebuild replaces, so the host's operator
    /// checks and every shell run whatever happens to the models.
    /// </summary>
    internal sealed class ShipTurretTick : MonoBehaviour
    {
        private void Update()
        {
            ShipTurret.Tick();
        }
    }
}
