using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7a2: the turret console furniture, on the generated network prefab root
    /// (<see cref="TurretConsoleFurnitureRegistry"/>). Every peer's instance resolves its parts by child
    /// name, keeps <see cref="OperatorStand"/> on the floor under <see cref="OperatorAnchor"/> and
    /// registers it as the turret's console (the host measures claim reach from the player's feet).
    /// Focus/input (<c>TurretConsole.Focus*.cs</c>) and the screen and LEDs
    /// (<c>TurretConsole.Screen*.cs</c>, <c>TurretConsole.Indicators.cs</c>) plug in through the
    /// partial hooks below. The template never wakes (the registry keeps it under an inactive holder), so
    /// every enabled console is a spawned instance.
    /// </summary>
    internal sealed partial class TurretConsole : MonoBehaviour
    {
        /// <summary>Enabled spawned instances (never the prefab). One, or none, in a session.</summary>
        internal static readonly List<TurretConsole> Enabled = new List<TurretConsole>(2);

        internal Transform VisualRoot;
        internal Renderer ScreenRenderer;
        internal Transform GripLeft, GripRight, FireButton, AuxButton;
        internal Renderer LedReady, LedCooldown, LedFault;
        internal Transform OperatorAnchor;
        internal Transform OperatorStand;
        internal Transform WallSnap;
        internal InteractTrigger Trigger;
        internal PlaceableShipObject Placeable;

        private readonly TurretConsoleRegistration _registration = new TurretConsoleRegistration();
        private AutoParentToShip _parent;
        private NetworkObject _netObject;
        private Collider _placementCollider;
        private Collider _selectionCollider;
        private Collider _triggerCollider;
        // The exact transform handed to ShipTurretApi, so the matching unregister removes it even
        // after the child is destroyed.
        private Transform _registeredStand;
        private int _interactLayer;
        private bool _referencesResolved;
        private bool _hooksInitialized;
        private bool _standDirty;

        internal AutoParentToShip Parent => _parent;
        internal NetworkObject NetObject => _netObject;

        /// <summary>
        /// After vanilla placed this console (build mode, a relayed placement, the host's spawn pose):
        /// re-projects <see cref="OperatorStand"/> and registers it again.
        /// </summary>
        internal void NotifyMoved()
        {
            if (!_referencesResolved)
                return;

            _standDirty = true;
            ProjectStand();
            Apply(_registration.Moved());
        }

        private void OnEnable()
        {
            if (!Enabled.Contains(this))
                Enabled.Add(this);

            ResolveReferences();
            TurretConsoleFurnitureRegistry.ConfigureSpawned(this);
            if (!_hooksInitialized)
            {
                _hooksInitialized = true;
                InitializeFocus();
                InitializePresentation();
            }

            // Projected on the next Update, when the spawn pose has landed.
            _standDirty = true;
            Apply(_registration.Adopt());
        }

        private void OnDisable()
        {
            Enabled.Remove(this);
            ShutdownFocus();
            Apply(_registration.Disable());
            ResetTruthOnDisable();
        }

        private void OnDestroy()
        {
            Enabled.Remove(this);
            ShutdownFocus();
            Apply(_registration.Destroy());
            ShutdownPresentation();
        }

        private void Update()
        {
            // ReXuvination "optimises" InteractTrigger collider layers; heal ours. The trigger's
            // interactable, tips and icons are the focus partial's.
            if (Trigger != null && Trigger.gameObject.layer != _interactLayer)
                Trigger.gameObject.layer = _interactLayer;

            RestoreCollidersAfterFiring();
            if (_standDirty)
                ProjectStand();
            TickTruth();

            TickFocus();
            TickPresentation();
        }

        private void LateUpdate()
        {
            LateTickFocus();
        }

        private void ResolveReferences()
        {
            if (_referencesResolved)
                return;

            _parent = GetComponent<AutoParentToShip>();
            _netObject = GetComponent<NetworkObject>();
            _interactLayer = FuelRuntimeUtility.InteractLayer;

            VisualRoot = transform.Find(TurretConsoleSpec.VisualChild);
            ScreenRenderer = FindRenderer(TurretConsoleSpec.ScreenPath);
            GripLeft = FindPart(TurretConsoleSpec.GripLeftPath);
            GripRight = FindPart(TurretConsoleSpec.GripRightPath);
            FireButton = FindPart(TurretConsoleSpec.FireButtonPath);
            AuxButton = FindPart(TurretConsoleSpec.AuxButtonPath);
            LedReady = FindRenderer(TurretConsoleSpec.LedReadyPath);
            LedCooldown = FindRenderer(TurretConsoleSpec.LedCooldownPath);
            LedFault = FindRenderer(TurretConsoleSpec.LedFaultPath);
            OperatorAnchor = FindPart(TurretConsoleSpec.OperatorAnchorPath);
            WallSnap = FindPart(TurretConsoleSpec.WallSnapPath);
            OperatorStand = transform.Find(TurretConsoleSpec.OperatorStandChild);

            Transform handle = transform.Find(TurretConsoleSpec.PlaceableHandleChild);
            if (handle != null)
            {
                Placeable = handle.GetComponent<PlaceableShipObject>();
                BoxCollider[] boxes = handle.GetComponents<BoxCollider>();
                _placementCollider = boxes.Length > 0 ? boxes[0] : null;
                _selectionCollider = boxes.Length > 1 ? boxes[1] : null;
            }

            Transform trigger = transform.Find(TurretConsoleSpec.InteractTriggerChild);
            if (trigger != null)
            {
                Trigger = trigger.GetComponent<InteractTrigger>();
                _triggerCollider = trigger.GetComponent<Collider>();
            }

            _referencesResolved = true;
        }

        // Bundle parts live under Visual; the generated fallbacks for a part the bundle lacks sit there too.
        private Transform FindPart(string path)
        {
            return VisualRoot != null ? VisualRoot.Find(path) : null;
        }

        private Renderer FindRenderer(string path)
        {
            Transform part = FindPart(path);
            return part != null ? part.GetComponent<Renderer>() : null;
        }

        private void Apply(TurretConsoleRegistrationCall call)
        {
            switch (call)
            {
                case TurretConsoleRegistrationCall.Register:
                    if (OperatorStand == null)
                        return;
                    if (!ReferenceEquals(_registeredStand, OperatorStand))
                    {
                        if (!ReferenceEquals(_registeredStand, null))
                            ShipTurretApi.UnregisterConsole(_registeredStand);
                        _registeredStand = OperatorStand;
                    }

                    ShipTurretApi.RegisterConsole(_registeredStand);
                    return;
                case TurretConsoleRegistrationCall.Unregister:
                    if (!ReferenceEquals(_registeredStand, null))
                        ShipTurretApi.UnregisterConsole(_registeredStand);
                    _registeredStand = null;
                    return;
            }
        }

        /// <summary>
        /// Drops <see cref="OperatorStand"/> straight down from <see cref="OperatorAnchor"/> onto the ship
        /// floor (same yaw), from the pose the root is about to take: vanilla's PlaceShipObject writes the
        /// AutoParentToShip offsets now and the root follows in its LateUpdate. Waits out the fired
        /// sequence's suck-out.
        /// </summary>
        private void ProjectStand()
        {
            if (OperatorAnchor == null || OperatorStand == null)
            {
                _standDirty = false;
                return;
            }

            StartOfRound sor = StartOfRound.Instance;
            if (sor != null && sor.suckingFurnitureOutOfShip)
                return;

            Transform root = transform;
            Vector3 rootPosition = root.position;
            Quaternion rootRotation = root.rotation;
            Transform ship = sor != null ? sor.elevatorTransform : null;
            if (_parent != null && ship != null && !_parent.disableObject)
            {
                // AutoParentToShip.MoveToOffset, without moving anything.
                rootRotation = ship.rotation * Quaternion.Euler(_parent.rotationOffset);
                rootPosition = ship.position + ship.rotation * _parent.positionOffset;
            }

            Vector3 anchorLocal = root.InverseTransformPoint(OperatorAnchor.position);
            Vector3 anchorForward = Quaternion.Inverse(root.rotation) * OperatorAnchor.forward;
            float anchorYaw = Mathf.Atan2(anchorForward.x, anchorForward.z) * Mathf.Rad2Deg;

            Vector3 anchorWorld = rootPosition + rootRotation * anchorLocal;
            bool hit = TurretConsoleFurnitureRegistry.TryProbeShipFloor(anchorWorld, ship, TurretConsoleSpec.StandProbeMetres, transform,
                out Vector3 floorWorld);
            float distance = hit ? Vector3.Dot(anchorWorld - floorWorld, ship.up) : 0f;
            TurretConsolePlacement.ProjectStand(anchorLocal, anchorYaw, hit, anchorLocal.y - distance,
                out Vector3 standLocal, out float standYaw);

            OperatorStand.localPosition = standLocal;
            OperatorStand.localRotation = Quaternion.Euler(0f, standYaw, 0f);
            _standDirty = false;
        }

        /// <summary>
        /// Vanilla's fired sequence disables every collider of spawned furniture; this console's generated
        /// handle and trigger come back once it ends, unless this peer is placing it (build mode's own
        /// disable). The Visual carries no collider.
        /// </summary>
        private void RestoreCollidersAfterFiring()
        {
            if (IsOn(_placementCollider) && IsOn(_selectionCollider) && IsOn(_triggerCollider))
                return;

            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.suckingFurnitureOutOfShip || IsLocallyPlacing())
                return;

            Enable(_placementCollider);
            Enable(_selectionCollider);
            Enable(_triggerCollider);
        }

        internal bool IsLocallyPlacing()
        {
            ShipBuildModeManager manager = ShipBuildModeManager.Instance;
            return manager != null && manager.InBuildMode && Placeable != null &&
                   ShipFurnitureUnlockable.GetPlacingObject(manager) == Placeable;
        }

        private static bool IsOn(Collider collider) => collider == null || collider.enabled;

        private static void Enable(Collider collider)
        {
            if (collider != null && !collider.enabled)
                collider.enabled = true;
        }

        // T3 (TurretConsole.Focus*.cs): focus, input and camera.
        partial void InitializeFocus();
        partial void TickFocus();
        partial void LateTickFocus();
        partial void ShutdownFocus();

        // T4 (TurretConsole.Screen*.cs, TurretConsole.Indicators.cs): screen, LEDs and press.
        partial void InitializePresentation();
        partial void TickPresentation();
        partial void ShutdownPresentation();
    }
}
