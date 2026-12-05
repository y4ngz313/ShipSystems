using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// The exterior battery as build-mode furniture. The layout hull mount (or the developer
    /// placement) is the default pose; the battery unlockable's placed pose, when moved and still on
    /// the hull, is the effective pose every peer renders the root at, so the socket, the stand search
    /// and the Masked hold/resume follow it. The host owns the placed pose: a live move its rules
    /// refuse is put back through vanilla's own placement calls and RPC.
    /// </summary>
    internal sealed partial class ExternalBatteryStation
    {
        private const float AnchorSnapPositionEpsilonSqr = 0.001f * 0.001f;
        private const float AnchorSnapAngleDegrees = 0.1f;
        // A default that moved more than this (1 mm / 0.1 degree) is a refit or a layout settle.
        private const float DefaultChangePositionEpsilonSqr = 0.001f * 0.001f;
        private const float DefaultChangeDegrees = 0.1f;
        // A moved pose this close to the previous default (1 cm / 0.5 degree) is the battery held at the mount.
        private const float FollowMountPositionToleranceSqr = 0.01f * 0.01f;
        private const float FollowMountDegrees = 0.5f;
        private static readonly int ShipIdleTagHash = Animator.StringToHash("ShipIdle");

        // Never destroyed here: the anchor is vanilla's NGO-owned furniture; teardown drops the reference.
        private BatteryFurnitureAnchor _furnitureAnchor;
        // The visual's rear plane as last measured for the authored mount; build mode's wall offset.
        private float _mountRearExtent = BatteryHullMount.DefaultRearExtent;
        // One bit per (verdict, layout) whose saved-pose fallback has been logged this session.
        private int _loggedPoseFallbacks;
        // Host enforcement: the last list pose seen, and the last moved pose the host accepted.
        private bool _furnitureObserved;
        private Vector3 _observedPlacedPosition;
        private Vector3 _observedPlacedEuler;
        private bool _hasAcceptedMove;
        private Vector3 _acceptedPlacedPosition;
        private Vector3 _acceptedPlacedEuler;
        // The battery's placement serial (BatteryFurnitureRegistry.PlacementSerial) the host last enforced:
        // a placement that left the net pose unchanged (A, B, A within one tick) is still a placement.
        private int _seenPlacementSerial;
        // Follow-mount: the default the host last enforced against, in the ship frame.
        private Vector3 _enforcedDefaultPosition;
        private Quaternion _enforcedDefaultRotation;
        // The list pose converted into the ship frame, and the list values it was converted from.
        private bool _hasPlacedLocal;
        private Vector3 _placedLocalKeyPosition;
        private Vector3 _placedLocalKeyEuler;
        private Vector3 _placedLocalPosition;
        private Quaternion _placedLocalRotation;
        // Build mode's wall snap: the active layout's named hull collider and its render skin, resolved
        // once per computed default (CacheCurrentPlacement clears it), never searched per frame.
        private bool _snapHullResolved;
        private Collider _snapHullCollider;
        private Renderer _snapSkinRenderer;
        private float _snapSkinOutset;

        internal bool HasFurnitureAnchor => _furnitureAnchor != null;

        /// <summary>Built, with its default pose: the anchor may be adopted and unparked.</summary>
        internal bool IsFurnitureReady => _root != null && _buildPlan.IsComplete && _hasCachedPlacement;

        internal float MountRearExtent => _mountRearExtent;

        internal Transform RootTransform => _root != null ? _root.transform : null;

        /// <summary>
        /// The station adopts the furniture anchor (host after its staged spawn, client from the world
        /// probe). The next tick snaps it to the effective pose; the host's first look at the placed pose
        /// after this is the saved or replicated one, which is rendered (or ignored) but never rewritten.
        /// </summary>
        internal void AdoptFurnitureAnchor(BatteryFurnitureAnchor anchor)
        {
            if (anchor == null || !_hasCachedPlacement)
                return;

            BatteryFurnitureRegistry.ConfigureSpawnedAnchor(anchor, _cachedPlacement.LocalPosition, _cachedPlacement.LocalRotation,
                _mountRearExtent * BatteryHullMount.MountScale);
            _furnitureAnchor = anchor;
            _furnitureObserved = false;
            _hasAcceptedMove = false;
            _seenPlacementSerial = 0;
        }

        /// <summary>The ship frame, this peer's default mount and the ship room in ship-local space, for build mode.</summary>
        internal bool TryGetFurnitureFrame(out Transform ship, out Vector3 defaultLocalPosition, out Bounds roomLocal, out bool hasRoom)
        {
            ship = _buildParent;
            defaultLocalPosition = _cachedPlacement.LocalPosition;
            hasRoom = TryGetShipRoomLocal(ship, out roomLocal);
            return ship != null && IsFurnitureReady;
        }

        private void DropFurnitureState()
        {
            _furnitureAnchor = null;
            _furnitureObserved = false;
            _hasAcceptedMove = false;
            _seenPlacementSerial = 0;
            _hasPlacedLocal = false;
            _snapHullResolved = false;
            _snapHullCollider = null;
            _snapSkinRenderer = null;
            _loggedPoseFallbacks = 0;
            _mountRearExtent = BatteryHullMount.DefaultRearExtent;
        }

        /// <summary>
        /// Build mode's wall snap: the visible skin's outset when <paramref name="hit"/> is the active
        /// layout's named hull collider and its skin renders, as the authored mount applies it
        /// (<see cref="ProbeHull"/>). False for any other surface, which has no skin over it.
        /// </summary>
        internal bool TryGetHullSkinOutset(Collider hit, out float skinOutset)
        {
            skinOutset = 0f;
            Transform ship = _buildParent;
            if (hit == null || ship == null || !_hasCachedPlacement)
                return false;

            if (!_snapHullResolved)
            {
                _snapHullResolved = true;
                BatteryMountSpec spec = BatteryHullMount.GetSpec(NormalizeLayoutName(_cachedPlacement.Layout.ToString()), _cachedPlacement.HullSide);
                _snapHullCollider = FindHullCollider(ship, spec.HullColliderPath);
                Transform skin = string.IsNullOrEmpty(spec.SkinRendererName) ? null : ship.Find(spec.SkinRendererName);
                _snapSkinRenderer = skin != null ? skin.GetComponent<Renderer>() : null;
                _snapSkinOutset = spec.SkinOutset;
            }

            if (_snapHullCollider == null || hit != _snapHullCollider || _snapSkinRenderer == null ||
                !_snapSkinRenderer.enabled || !_snapSkinRenderer.gameObject.activeInHierarchy)
            {
                return false;
            }

            skinOutset = _snapSkinOutset;
            return true;
        }

        /// <summary>
        /// The unlockable's placed pose (vanilla world space) and the same pose in the ship frame. The
        /// conversion runs only when the list pose changes and the ship is at rest, as vanilla's own
        /// PlaceShipObject converts once into AutoParentToShip.positionOffset: poses change with the ship
        /// idle (build mode needs ShipIdle; loads and syncs run in orbit), while the ship's transform moves
        /// through its landing and take-off animations, where a per-tick conversion would hold the battery
        /// in the air. False while a changed moved pose waits for the ship to settle.
        /// </summary>
        private bool TryGetPlacedPose(Transform ship, out Vector3 placedPosition, out Vector3 placedEuler,
            out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero;
            localRotation = Quaternion.identity;
            if (!BatteryFurnitureRegistry.TryGetPlacedPose(out placedPosition, out placedEuler) || ship == null)
                return false;

            if (!BatteryFurniturePose.IsMoved(placedPosition))
                return true;

            if (!_hasPlacedLocal || !placedPosition.Equals(_placedLocalKeyPosition) || !placedEuler.Equals(_placedLocalKeyEuler))
            {
                if (!IsShipAtRest())
                    return false;

                BatteryFurniturePose.FromSaved(placedPosition, placedEuler, ship.position, ship.rotation,
                    out _placedLocalPosition, out _placedLocalRotation);
                _placedLocalKeyPosition = placedPosition;
                _placedLocalKeyEuler = placedEuler;
                _hasPlacedLocal = true;
            }

            localPosition = _placedLocalPosition;
            localRotation = _placedLocalRotation;
            return true;
        }

        // Vanilla build mode's own test that the ship is parked (ShipBuildModeManager.PlayerMeetsConditionsToBuild).
        internal static bool IsShipAtRest()
        {
            StartOfRound sor = StartOfRound.Instance;
            Animator animator = sor != null ? sor.shipAnimator : null;
            return animator == null || animator.GetCurrentAnimatorStateInfo(0).tagHash == ShipIdleTagHash;
        }

        /// <summary>
        /// The per-tick pose path after the default is known: host enforcement of a live move, then the
        /// effective pose (a valid placed pose, else the default) written to the root only where it
        /// differs, and the anchor snapped onto it. True when the root moved.
        /// </summary>
        private bool ApplyEffectivePlacement()
        {
            if (_root == null || !_hasCachedPlacement)
                return false;

            Transform ship = _buildParent;
            if (_furnitureAnchor != null && NetworkRole.IsServerFlagSet())
                EnforceFurniturePlacement(ship);

            ResolveFurniturePose(ship, out Vector3 localPosition, out Quaternion localRotation);
            // Unity's tolerant operators, not Equals: the targets are computed rather than read back from
            // this transform, so a stored rotation that differs in its last bit must not rewrite every frame.
            Transform root = _root.transform;
            bool changed = false;
            if (root.localPosition != localPosition)
            {
                root.localPosition = localPosition;
                changed = true;
            }
            if (root.localRotation != localRotation)
            {
                root.localRotation = localRotation;
                changed = true;
            }
            if (root.localScale != _cachedPlacement.LocalScale)
            {
                root.localScale = _cachedPlacement.LocalScale;
                changed = true;
            }

            SyncFurnitureAnchor(localPosition, localRotation);
            return changed;
        }

        // The ship room's bounds read the room collider, which makes Unity sync every pending collider
        // transform first; only a moved or live-placed pose needs them, so the default pose never reads them.
        private bool ReadShipRoomLocal(Transform ship, out Bounds roomLocal)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            bool hasRoom = TryGetShipRoomLocal(ship, out roomLocal);
            _placementRoomMilliseconds += ElapsedMilliseconds(start);
            return hasRoom;
        }

        private void ResolveFurniturePose(Transform ship, out Vector3 localPosition, out Quaternion localRotation)
        {
            Vector3 defaultPosition = _cachedPlacement.LocalPosition;
            Quaternion defaultRotation = _cachedPlacement.LocalRotation;
            localPosition = defaultPosition;
            localRotation = defaultRotation;
            if (!TryGetPlacedPose(ship, out Vector3 placedPosition, out _, out Vector3 savedPosition, out Quaternion savedRotation) ||
                !BatteryFurniturePose.IsMoved(placedPosition))
            {
                return;
            }

            bool hasRoom = ReadShipRoomLocal(ship, out Bounds roomLocal);
            BatteryPoseSource source = BatteryFurniturePose.Resolve(true, savedPosition, savedRotation, defaultPosition, defaultRotation,
                roomLocal, hasRoom, out localPosition, out localRotation, out BatteryPoseVerdict verdict);
            if (source == BatteryPoseSource.Default)
                LogSavedPoseFallbackOnce(savedPosition, verdict);
        }

        private void LogSavedPoseFallbackOnce(Vector3 savedLocalPosition, BatteryPoseVerdict verdict)
        {
            int layout = (int)_cachedPlacement.Layout;
            if (layout < 0 || layout > 3)
                layout = 0;
            int bit = 1 << ((int)verdict * 4 + layout);
            if ((_loggedPoseFallbacks & bit) != 0)
                return;

            _loggedPoseFallbacks |= bit;
            ShipSystemsBootstrap.Log.LogInfo(
                $"[LGUShipSystems.BatteryPlacement] Saved exterior battery pose {FormatLocal(savedLocalPosition)} is {verdict} on the {(ShipLayoutType)layout} hull; using the default hull mount.");
        }

        // Keeps the build-mode handle on the battery, and vanilla's reset pose on this peer's default.
        private void SyncFurnitureAnchor(Vector3 localPosition, Quaternion localRotation)
        {
            BatteryFurnitureAnchor anchor = _furnitureAnchor;
            if (anchor == null)
                return;

            AutoParentToShip parent = anchor.Parent;
            if (parent != null)
            {
                if ((parent.positionOffset - localPosition).sqrMagnitude > AnchorSnapPositionEpsilonSqr)
                    parent.positionOffset = localPosition;
                if (Quaternion.Angle(Quaternion.Euler(parent.rotationOffset), localRotation) > AnchorSnapAngleDegrees)
                    parent.rotationOffset = localRotation.eulerAngles;

                Vector3 defaultPosition = _cachedPlacement.LocalPosition;
                Quaternion defaultRotation = _cachedPlacement.LocalRotation;
                if ((parent.startingPosition - defaultPosition).sqrMagnitude > AnchorSnapPositionEpsilonSqr)
                    parent.startingPosition = defaultPosition;
                if (Quaternion.Angle(Quaternion.Euler(parent.startingRotation), defaultRotation) > AnchorSnapAngleDegrees)
                    parent.startingRotation = defaultRotation.eulerAngles;
            }

            PlaceableShipObject placeable = anchor.Placeable;
            float wallOffset = _mountRearExtent * BatteryHullMount.MountScale;
            if (placeable != null && placeable.wallOffset != wallOffset)
                placeable.wallOffset = wallOffset;
        }

        /// <summary>
        /// Host only, after the anchor and the default exist. The first look is the saved/loaded pose:
        /// kept as it is (only <see cref="FollowMountIfHeld"/> may move it), since Resolve already renders
        /// the default when it is off the hull and a later layout settle can make it valid again. Any later
        /// placement event (BatteryFurnitureRegistry.PlacementSerial) or change of the list pose is a live
        /// placement, checked against the host's rules; a refused one is restored on every peer. A change to
        /// zero (vanilla's reset on being fired) is accepted.
        /// </summary>
        private void EnforceFurniturePlacement(Transform ship)
        {
            if (!TryGetPlacedPose(ship, out Vector3 placedPosition, out Vector3 placedEuler, out Vector3 localPosition, out Quaternion localRotation))
                return;

            if (!_furnitureObserved)
            {
                _furnitureObserved = true;
                _observedPlacedPosition = placedPosition;
                _observedPlacedEuler = placedEuler;
                _hasAcceptedMove = BatteryFurniturePose.IsMoved(placedPosition);
                _acceptedPlacedPosition = placedPosition;
                _acceptedPlacedEuler = placedEuler;
                _enforcedDefaultPosition = _cachedPlacement.LocalPosition;
                _enforcedDefaultRotation = _cachedPlacement.LocalRotation;
                _seenPlacementSerial = BatteryFurnitureRegistry.PlacementSerial;
                return;
            }

            int placementSerial = BatteryFurnitureRegistry.PlacementSerial;
            if (placementSerial != _seenPlacementSerial || placedPosition != _observedPlacedPosition || placedEuler != _observedPlacedEuler)
            {
                _seenPlacementSerial = placementSerial;
                EnforceLivePlacement(ship, placedPosition, placedEuler, localPosition, localRotation);
            }

            FollowMountIfHeld(ship);
        }

        private void EnforceLivePlacement(Transform ship, Vector3 placedPosition, Vector3 placedEuler,
            Vector3 localPosition, Quaternion localRotation)
        {
            _observedPlacedPosition = placedPosition;
            _observedPlacedEuler = placedEuler;
            if (!BatteryFurniturePose.IsMoved(placedPosition))
            {
                _hasAcceptedMove = false;
                return;
            }

            float maxDistance = ShipSystemsBootstrap.BatteryMaxPlacementDistance?.Value ?? BatteryFurniturePose.DefaultMaxPlacementDistance;
            bool hasRoom = ReadShipRoomLocal(ship, out Bounds roomLocal);
            BatteryPoseVerdict verdict = BatteryFurniturePose.EvaluatePlacement(localPosition, localRotation, _cachedPlacement.LocalPosition,
                roomLocal, hasRoom, BatteryFurniturePose.ClampMaxDistance(maxDistance));
            if (verdict == BatteryPoseVerdict.Valid)
            {
                _hasAcceptedMove = true;
                _acceptedPlacedPosition = placedPosition;
                _acceptedPlacedEuler = placedEuler;
                // The host reacts to every placement event (the placement serial), not
                // only to a net pose change, and every change it makes to or accepts into the battery's list
                // pose (this echo, a refusal's restore, a follow-mount) is broadcast to all peers, the mover
                // included (host id), in the order the host's pose changed. NGO delivers these reliable
                // ClientRpcs of one NetworkObject in order and the host's last broadcast carries its final
                // pose, so every peer ends on it whatever its own placements crossed in flight. An echo of
                // a pose a peer already holds is silent (BatteryFurnitureBuildModePatch).
                BroadcastFurniturePose(ShipBuildModeManager.Instance, placedPosition, placedEuler);
                return;
            }

            RefuseFurniturePlacement(ship, localPosition, verdict);
        }

        // The previous accepted move, else the host's default as a moved pose: vanilla has no RPC that
        // zeroes a pose on clients, so every peer holds the same moved-at-default state instead, which
        // FollowMountIfHeld keeps on the mount through refits.
        private void RefuseFurniturePlacement(Transform ship, Vector3 refusedLocalPosition, BatteryPoseVerdict verdict)
        {
            Vector3 restoredPosition;
            Vector3 restoredEuler;
            string restored;
            if (_hasAcceptedMove)
            {
                restoredPosition = _acceptedPlacedPosition;
                restoredEuler = _acceptedPlacedEuler;
                restored = "previous";
            }
            else
            {
                BatteryFurniturePose.ToSaved(_cachedPlacement.LocalPosition, _cachedPlacement.LocalRotation, ship.position, ship.rotation,
                    out restoredPosition, out restoredEuler);
                restored = "default";
            }

            if (!PlaceFurnitureEverywhere(restoredPosition, restoredEuler))
                return;

            ShipSystemsBootstrap.Log.LogInfo(
                $"[LGUShipSystems.BatteryPlacement] Refused exterior battery placement {FormatLocal(refusedLocalPosition)}: {verdict}; restored {restored}.");
        }

        /// <summary>
        /// Host only: when a refit or a layout settle moves the default (beyond 1 mm / 0.1 degree) with the
        /// ship at rest, a battery held at the previous default as a moved pose (within 1 cm / 0.5 degree;
        /// a refusal's restore, or a player who put it back there) is placed at the new default on every
        /// peer. Any other moved pose stays where it is.
        /// </summary>
        private void FollowMountIfHeld(Transform ship)
        {
            Vector3 defaultPosition = _cachedPlacement.LocalPosition;
            Quaternion defaultRotation = _cachedPlacement.LocalRotation;
            if (!PoseDiffers(defaultPosition, defaultRotation, _enforcedDefaultPosition, _enforcedDefaultRotation,
                    DefaultChangePositionEpsilonSqr, DefaultChangeDegrees))
            {
                return;
            }

            // Vanilla's PlaceShipObject also ends the fired suck-out; it waits, like a moving ship.
            StartOfRound sor = StartOfRound.Instance;
            if (!IsShipAtRest() || (sor != null && sor.suckingFurnitureOutOfShip))
                return;

            Vector3 previousPosition = _enforcedDefaultPosition;
            Quaternion previousRotation = _enforcedDefaultRotation;
            _enforcedDefaultPosition = defaultPosition;
            _enforcedDefaultRotation = defaultRotation;
            if (!BatteryFurniturePose.IsMoved(_observedPlacedPosition))
                return;

            BatteryFurniturePose.FromSaved(_observedPlacedPosition, _observedPlacedEuler, ship.position, ship.rotation,
                out Vector3 heldPosition, out Quaternion heldRotation);
            if (PoseDiffers(heldPosition, heldRotation, previousPosition, previousRotation, FollowMountPositionToleranceSqr, FollowMountDegrees))
                return;

            BatteryFurniturePose.ToSaved(defaultPosition, defaultRotation, ship.position, ship.rotation,
                out Vector3 placedPosition, out Vector3 placedEuler);
            if (PlaceFurnitureEverywhere(placedPosition, placedEuler))
                ShipSystemsBootstrap.Log.LogInfo(
                    $"[LGUShipSystems.BatteryPlacement] Exterior battery at the previous hull mount follows the {_cachedPlacement.Layout} mount.");
        }

        /// <summary>
        /// Vanilla's own placement on the host (no sound), then its ClientRpc with the host's id, which the
        /// host skips, so the mover and onlookers hold the same pose. The host records it as observed and
        /// accepted.
        /// </summary>
        private bool PlaceFurnitureEverywhere(Vector3 placedPosition, Vector3 placedEuler)
        {
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            PlaceableShipObject placeable = _furnitureAnchor != null ? _furnitureAnchor.Placeable : null;
            if (manager == null || placeable == null)
                return false;

            manager.PlaceShipObject(placedPosition, placedEuler, placeable, placementSFX: false);
            // Already broadcast below: the host's own placement is not a live move to enforce again.
            _seenPlacementSerial = BatteryFurnitureRegistry.PlacementSerial;
            _observedPlacedPosition = placedPosition;
            _observedPlacedEuler = placedEuler;
            _hasAcceptedMove = true;
            _acceptedPlacedPosition = placedPosition;
            _acceptedPlacedEuler = placedEuler;
            BroadcastFurniturePose(manager, placedPosition, placedEuler);
            return true;
        }

        private void BroadcastFurniturePose(ShipBuildModeManager manager, Vector3 placedPosition, Vector3 placedEuler)
        {
            NetworkObject networkObject = _furnitureAnchor != null ? _furnitureAnchor.NetObject : null;
            GameNetworkManager network = GameNetworkManager.Instance;
            if (manager == null || networkObject == null || !networkObject.IsSpawned || network == null || network.localPlayerController == null)
                return;

            manager.PlaceShipObjectClientRpc(placedPosition, placedEuler, new NetworkObjectReference(networkObject),
                (int)network.localPlayerController.playerClientId);
        }

        private static bool PoseDiffers(Vector3 positionA, Quaternion rotationA, Vector3 positionB, Quaternion rotationB,
            float positionToleranceSqr, float angleToleranceDegrees)
        {
            return (positionA - positionB).sqrMagnitude > positionToleranceSqr ||
                   Quaternion.Angle(rotationA, rotationB) > angleToleranceDegrees;
        }

        /// <summary>The ship room's world box in the ship frame <see cref="BatteryFurniturePose.FromSaved"/> uses.</summary>
        private static bool TryGetShipRoomLocal(Transform ship, out Bounds roomLocal)
        {
            roomLocal = default;
            if (ship == null || !TryGetShipInnerRoomBounds(out Bounds room))
                return false;

            Quaternion inverse = Quaternion.Inverse(ship.rotation);
            Vector3 shipPosition = ship.position;
            Vector3 min = room.min;
            Vector3 max = room.max;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 local = inverse * (new Vector3(
                    (corner & 4) == 0 ? min.x : max.x,
                    (corner & 2) == 0 ? min.y : max.y,
                    (corner & 1) == 0 ? min.z : max.z) - shipPosition);
                if (corner == 0)
                    roomLocal = new Bounds(local, Vector3.zero);
                else
                    roomLocal.Encapsulate(local);
            }

            return true;
        }

        private static string FormatLocal(Vector3 local)
        {
            return "(" + local.x.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + ", " +
                   local.y.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + ", " +
                   local.z.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + ")";
        }
    }
}
