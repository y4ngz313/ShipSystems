using System;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.InputSystem;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCore.Bindings;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal sealed partial class ExternalBatteryStation
    {
        private void TickLocalRestoreInteraction()
        {
            if (!_controller.RestoreObjectiveActive && !_controller.BatteryBroken && _controller.ShipPowerOnline) return;

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
            if (player == null || player.isPlayerDead)
                return;

            // The socket InteractTrigger owns the hold-to-dock and hold-to-repair interaction and
            // its own hover/hold tips. No HUD tip spam and no UnityEngine.Input
            // reads here — the legacy Input Manager is disabled in this game.
        }

        private void BuildSocketInteract()
        {
            if (_root == null || _socketTrigger != null)
                return;

            GameObject triggerObject = new GameObject("BatterySocketInteract");
            triggerObject.transform.SetParent(_root.transform, false);
            // Centred on the dock (Bay/ApparatusDock, CellB's cradle): docking
            // happens exactly where the cell is meant to sit.
            triggerObject.transform.localPosition = BatteryHullMount.SocketLocalPosition;
            triggerObject.layer = FuelRuntimeUtility.InteractLayer;
            FuelRuntimeUtility.SetTagSafe(triggerObject, "InteractTrigger");

            BoxCollider collider = triggerObject.AddComponent<BoxCollider>();
            collider.isTrigger = true;
            collider.size = new Vector3(1.8f, 1.5f, 1.2f);
            _socketTriggerCollider = collider;

            _socketTrigger = triggerObject.AddComponent<InteractTrigger>();
            ConfigureHoldTrigger(_socketTrigger, ShipSystemsBootstrap.BatteryRestoreHoldSeconds.Value);
            _socketTrigger.onInteract.AddListener(OnSocketInteract);
            _socketTrigger.interactable = false;
            _socketTriggerAction = BatterySocketAction.None;
            collider.enabled = false;
        }

        /// <summary>#1560 B1: the station's own interact trigger, which the outage's ship-control lockout leaves alone.</summary>
        internal bool OwnsInteractTrigger(Transform target)
        {
            return target != null && _socketTrigger != null && target == _socketTrigger.transform;
        }

        private static void ConfigureHoldTrigger(InteractTrigger trigger, float holdSeconds)
        {
            trigger.interactable = true;
            trigger.oneHandedItemAllowed = true;
            trigger.twoHandedItemAllowed = true;
            trigger.holdInteraction = true;
            trigger.timeToHold = Mathf.Max(0.5f, holdSeconds);
            trigger.timeToHoldSpeedMultiplier = 1f;
            trigger.interactCooldown = true;
            trigger.cooldownTime = 0.5f;
            trigger.disableTriggerMesh = true;
            if (trigger.onInteract == null) trigger.onInteract = new InteractEvent();
            if (trigger.onInteractEarly == null) trigger.onInteractEarly = new InteractEvent();
            if (trigger.onInteractEarlyOtherClients == null) trigger.onInteractEarlyOtherClients = new InteractEvent();
            if (trigger.onStopInteract == null) trigger.onStopInteract = new InteractEvent();
            if (trigger.onCancelAnimation == null) trigger.onCancelAnimation = new InteractEvent();
            if (trigger.holdingInteractEvent == null) trigger.holdingInteractEvent = new InteractEventFloat();
            ApplyInteractionIcons(trigger);
        }

        private static void ApplyInteractionIcons(InteractTrigger trigger)
        {
            if (trigger == null || trigger.hoverIcon != null)
                return;

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController
                                       ?? StartOfRound.Instance?.localPlayerController;
            if (player?.grabItemIcon == null)
                return;

            trigger.hoverIcon = player.grabItemIcon;
            trigger.disabledHoverIcon = player.grabItemIcon;
        }

        // #1560 B1: the action the socket's hold is timing, from the prompt last applied to the trigger.
        private BatterySocketAction _socketTriggerAction;
        private InputAction _socketInteractAction;
        private string _socketHoverPrefix;
        private string _socketHoverToken;
        private string _socketHoverTip;

        private void UpdateSocketTriggerState()
        {
            if (_socketTrigger == null)
                return;

            bool emergency = _controller.BatteryBroken || !_controller.ShipPowerOnline;
            if (!emergency)
            {
                _socketTrigger.interactable = false;
                _socketTriggerAction = BatterySocketAction.None;
                if (_socketTriggerCollider != null)
                    _socketTriggerCollider.enabled = false;
                return;
            }

            if (_socketTriggerCollider != null)
                _socketTriggerCollider.enabled = true;

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
            BatterySocketPrompt prompt = EvaluateSocketPrompt(player);
            if (prompt.Action != _socketTriggerAction)
            {
                _socketTriggerAction = prompt.Action;
                // A switch between docking and repairing restarts a hold in progress, so each action
                // takes its own full hold; vanilla only resets the fill when the trigger turns off.
                if (player != null && player.hoveringOverTrigger == _socketTrigger && HUDManager.Instance != null)
                    HUDManager.Instance.holdFillAmount = 0f;
            }

            _socketTrigger.timeToHold = prompt.UsesTechnicianRepairHold
                ? Mathf.Max(1f, ShipSystemsBootstrap.TechnicianRepairHoldSeconds.Value)
                : Mathf.Max(0.5f, ShipSystemsBootstrap.BatteryRestoreHoldSeconds.Value);
            _socketTrigger.interactable = prompt.Interactable;
            string hoverTip = SocketHoverTip(prompt.HoverTip);
            if (!ReferenceEquals(_socketTrigger.hoverTip, hoverTip))
                _socketTrigger.hoverTip = hoverTip;
            if (!ReferenceEquals(_socketTrigger.holdTip, prompt.HoldTip))
                _socketTrigger.holdTip = prompt.HoldTip;
            if (!ReferenceEquals(_socketTrigger.disabledHoverTip, prompt.DisabledHoverTip))
                _socketTrigger.disabledHoverTip = prompt.DisabledHoverTip;
        }

        // The prompt's prefix with the bound Interact key's token appended. BindingLabel returns the same token
        // instance until the binding or device kind changes, and the prefixes are constants, so the composed text is
        // rebuilt only then and the per-frame call allocates nothing.
        private string SocketHoverTip(string prefix)
        {
            _socketInteractAction ??= BindingLabel.Vanilla("Interact");
            string token = BindingLabel.Token(_socketInteractAction);
            if (!ReferenceEquals(prefix, _socketHoverPrefix) || !ReferenceEquals(token, _socketHoverToken))
            {
                _socketHoverPrefix = prefix;
                _socketHoverToken = token;
                _socketHoverTip = prefix + token;
            }

            return _socketHoverTip;
        }

        /// <summary>
        /// The socket prompt for <paramref name="player"/>. Gathers the inputs, the outage's free-repair
        /// rule, the restore item in hand and the Field Mechanic III entitlement, and leaves the
        /// decision to <see cref="BatterySocketPrompt.Decide"/>.
        /// </summary>
        private BatterySocketPrompt EvaluateSocketPrompt(PlayerControllerB player)
        {
            bool broken = _controller.BatteryBroken;
            bool socketActive = broken || !_controller.ShipPowerOnline;
            bool freeRepair = _controller.BatteryFreeRepairAvailable;
            bool living = player != null && !player.isPlayerDead;
            BatterySocketHeldItem held = socketActive && living
                ? _controller.GetHeldSocketItem(player)
                : BatterySocketHeldItem.None;

            // Upgrades is asked only when its answer can change the prompt.
            bool entitled = BatterySocketPrompt.NeedsTechnicianEntitlement(socketActive, broken, freeRepair, living, held) &&
                TechnicianUpgradeBridge.CanRepairBatteries(player);
            return BatterySocketPrompt.Decide(socketActive, broken, freeRepair, living, held, entitled);
        }

        public void OnSocketInteract(PlayerControllerB player)
        {
            if (player == null || player != GameNetworkManager.Instance?.localPlayerController)
                return;

            // Decided again at completion, and honoured only for the action the hold was timing: when the
            // item in hand or the entitlement changed after this frame's tick, the player holds again for
            // the new action.
            BatterySocketPrompt prompt = EvaluateSocketPrompt(player);
            if (prompt.Action != _socketTriggerAction)
                return;

            if (prompt.Action == BatterySocketAction.Dock)
                _controller.RequestBatteryRestoreFromLocalPlayer();
            else if (prompt.Action == BatterySocketAction.TechnicianRepair)
                _controller.RequestTechnicianBatteryRepairFromLocalPlayer();
        }

        // #883 D10 (S8 follow-up): only the replaceable cell falls; the dark bay and CellA stay on the hull.
        // #1515: a failure stage of its own (TickBrokenVisualStages), so it runs on a frame after the break;
        // elapsedSeconds is the fall time already gone, and the smoke follows as the next stage. Returns the
        // stage receipt's detail, or null when no drop is built.
        private string SpawnBrokenBatteryDrop(float elapsedSeconds)
        {
            if (_brokenBatteryDrop != null || _replaceableCell == null)
                return null;

            long cloneStart = System.Diagnostics.Stopwatch.GetTimestamp();
            Transform cell = _replaceableCell.transform;
            _brokenBatteryDrop = UnityEngine.Object.Instantiate(_replaceableCell, cell.position, cell.rotation);
            _brokenBatteryDrop.name = "BrokenShipBatteryDrop";
            _brokenBatteryDrop.transform.localScale = cell.lossyScale;
            _brokenBatteryDrop.SetActive(true);
            BatteryAssetLoader.SetWorking(_brokenBatteryDrop, false);
            SetLayerRecursive(_brokenBatteryDrop, ResolveLayer("Props", 6));
            double cloneMilliseconds = ElapsedMilliseconds(cloneStart);

            long landingStart = System.Diagnostics.Stopwatch.GetTimestamp();
            Vector3 start = cell.position;
            Quaternion startRotation = cell.rotation;
            // #1461: the drop's visible meshes size the landing search. It carries no colliders (it clones the body
            // DisableCollision stripped a staged frame earlier), so the search's box queries cannot meet the drop itself.
            Transform drop = _brokenBatteryDrop.transform;
            Bounds dropBounds = TryMeasureLocalMeshExtremes(drop, _brokenBatteryDrop, false, out Vector3 dropMin, out Vector3 dropMax)
                ? new Bounds((dropMin + dropMax) * .5f, dropMax - dropMin)
                : default;
            BatteryDropResult landing = ResolveDropLanding(start, startRotation, dropBounds, drop.lossyScale);
            _brokenBatteryDrop.AddComponent<BatteryDropMotion>().Initialize(start, startRotation, landing.End, landing.Rotation, elapsedSeconds);
            double landingMilliseconds = ElapsedMilliseconds(landingStart);

            _brokenSmokePending = true;
            bool insideShipRoom = TryGetShipInnerRoomBounds(out Bounds room) &&
                BatteryExteriorPlacement.IsInsideShipRoom(room, landing.End, BatteryExteriorPlacement.DropRoomMargin);
            ShipSystemsBootstrap.Log?.LogInfo(
                $"[LGUShipSystems.Battery] Broken battery drop: ground={landing.Ground}, end={landing.End}, insideShipRoom={insideShipRoom}, " +
                $"pose={landing.Pose}, clear={landing.Clear}, candidates={landing.Candidates}, rejectedRoom={landing.RejectedRoom}, " +
                $"rejectedBlocked={landing.RejectedBlocked}, rejectedSupport={landing.RejectedSupport}, rejectedPath={landing.RejectedPath}.");
            return $"clone={cloneMilliseconds:0.00}ms, landing={landingMilliseconds:0.00}ms, fallElapsed={elapsedSeconds:0.000}s";
        }

        /// <summary>Vanilla's Railing layer: the catwalk rails are solid boxes collidersAndRoomMaskAndDefault leaves out.</summary>
        private const int RailingLayerFallback = 28;

        private Vector3 MountFallbackOutward()
        {
            return _root != null ? BatteryHullMount.MountOutward(_root.transform.rotation) : Vector3.forward;
        }

        // #1461: casts the drop search's down-rays from the socket and lets BatteryDropSearch pick a landing on walkable
        // ground outside the room, clear of the hull, rails and props, supported, after a clear fall. Cosmetic: every
        // client resolves it alone from the same static geometry, so nothing here is networked.
        private BatteryDropResult ResolveDropLanding(Vector3 start, Quaternion mounted, Bounds localBounds, Vector3 scale)
        {
            bool hasRoom = TryGetShipInnerRoomBounds(out Bounds room);
            Vector3 forward = MountFallbackOutward();
            forward.y = 0f;
            forward = forward.sqrMagnitude > .0001f ? forward.normalized : Vector3.forward;
            Vector3 outward = hasRoom
                ? BatteryExteriorPlacement.OutwardDirection(room, _socketWorldPosition, forward)
                : forward;
            Array.Clear(_dropRayHits, 0, _dropRayHits.Length);
            StartOfRound sor = StartOfRound.Instance;
            int obstacleMask = 0;
            int walkableMask = 0;
            try
            {
                if (sor != null)
                {
                    obstacleMask = sor.collidersAndRoomMaskAndDefault | (1 << ResolveLayer("Railing", RailingLayerFallback));
                    walkableMask = sor.walkableSurfacesMask;
                    for (int lateral = 0; lateral < BatteryDropSearch.LateralCount; lateral++)
                    {
                        for (int distance = 0; distance < BatteryDropSearch.DistanceCount; distance++)
                        {
                            Vector3 origin = BatteryDropSearch.RayOrigin(_socketWorldPosition, outward, lateral, distance);
                            if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, BatteryDropSearch.RayLength, walkableMask, QueryTriggerInteraction.Ignore))
                                _dropRayHits[BatteryDropSearch.CandidateIndex(lateral, distance)] = new BatteryDropCandidate { Hit = true, Point = hit.point, Normal = hit.normal };
                        }
                    }
                }
            }
            catch
            {
                // Keep any collected floor hits, otherwise use the station's ground plane.
            }

            Vector3 socketGround = _root != null
                ? _root.transform.TransformPoint(new Vector3(BatteryHullMount.SocketLocalPosition.x, SabotageStandLocalPosition.y, BatteryHullMount.SocketLocalPosition.z))
                : _socketWorldPosition + Vector3.down * .9f;
            socketGround.x = _socketWorldPosition.x;
            socketGround.z = _socketWorldPosition.z;
            var probe = new PhysicsDropProbe(obstacleMask, walkableMask);
            return BatteryDropSearch.Resolve(ref probe, _dropRayHits, localBounds, scale, start, mounted,
                hasRoom, room, socketGround, outward, _dropGroundCandidates);
        }

        /// <summary>The drop search's scene queries: solid non-trigger obstacles, and walkable ground below.</summary>
        private readonly struct PhysicsDropProbe : IBatteryDropProbe
        {
            private readonly int _obstacleMask;
            private readonly int _walkableMask;

            internal PhysicsDropProbe(int obstacleMask, int walkableMask)
            {
                _obstacleMask = obstacleMask;
                _walkableMask = walkableMask;
            }

            public bool Overlaps(Vector3 centre, Vector3 halfExtents, Quaternion rotation)
            {
                return Physics.CheckBox(centre, halfExtents, rotation, _obstacleMask, QueryTriggerInteraction.Ignore);
            }

            public bool TryGroundHeight(Vector3 origin, float distance, out float height)
            {
                if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, distance, _walkableMask, QueryTriggerInteraction.Ignore))
                {
                    height = hit.point.y;
                    return true;
                }
                height = 0f;
                return false;
            }
        }

        private void DestroyBrokenDrop()
        {
            // The prewarmed source belongs to the station, not the replaceable drop.
            if (_brokenLoopSource != null)
            {
                _brokenLoopSource.Stop();
                _brokenLoopSource.transform.SetParent(_root != null ? _root.transform : null, false);
            }
            if (_brokenBatteryDrop != null)
                UnityEngine.Object.Destroy(_brokenBatteryDrop);
            _brokenBatteryDrop = null;
            _brokenBatterySmoke = null;
            _brokenSmokePending = false;
        }

    }
}
