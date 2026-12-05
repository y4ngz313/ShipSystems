using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.FlashlightShelf
{
    /// <summary>
    /// Four ordinary vanilla flashlights, with session-only slot identities. Only the framework's
    /// level persists: saved ship objects are adopted after vanilla finishes loading them (#1525).
    /// </summary>
    internal sealed partial class FlashlightShelfEffect : IRefitEffect
    {
        private readonly NetworkObjectReference[] _slots = new NetworkObjectReference[FlashlightShelfRules.SlotCount];
        private readonly bool[] _bound = new bool[FlashlightShelfRules.SlotCount];
        private readonly bool[] _restore = new bool[FlashlightShelfRules.SlotCount];
        private readonly int[] _restoreCharge = new int[FlashlightShelfRules.SlotCount];
        private readonly FlashlightShelfPresentation _presentation = new FlashlightShelfPresentation();
        private StartOfRound _round;
        private Transform _shipRoot;
        private bool _hostContext;
        private bool _enabled;
        private bool _startupInProgress;
        private bool _itemsLoaded;
        private bool _activated;
        private bool _initialPending;
        private bool _freshPurchase;
        private bool _disposed;

        public ShipUpgradeId Id => ShipUpgradeId.FlashlightShelf;

        internal FlashlightShelfEffect()
        {
            FlashlightShelfPatches.Install(this);
            ShipLayoutBootstrap.Registrations.Add("flashlight shelf", Dispose);
        }

        public void Apply(int level, RefitEffectContext context)
        {
            if (_disposed)
                return;

            EnsureSession(StartOfRound.Instance, context.ShipRoot);
            _hostContext = context.IsHost;
            bool enabled = level > 0 && context.HostEnabled && InSession() && _shipRoot != null;
            if (!enabled)
            {
                RemoveRackItems();
                _enabled = false;
                _presentation.Remove();
                return;
            }

            _enabled = true;
            if (!_activated)
            {
                _activated = true;
                _initialPending = true;
                // Awake (or its Start retry) applies saved ownership during scene startup.
                // A later first activation is a purchase with its initial supply included.
                _freshPurchase = _itemsLoaded && !_startupInProgress;
            }

            // #1904: the rack's own face decides; a Right-only Wider hull keeps the Vanilla panel.
            ShipLayoutType rackLayout = WiderShipSideRules.FixtureLayout(context.LayoutType, ShipLayoutManager.CurrentWiderSide,
                FlashlightShelfPose.Face);
            if (!_presentation.Ensure(_shipRoot, rackLayout, this))
                return;

            if (IsHost() && _itemsLoaded)
            {
                InitializeSlots();
                RestoreRemovedSlots();
            }
            _presentation.Refresh();
        }

        internal void OnRoundStarting(StartOfRound round)
        {
            if (_disposed || round == null || round != StartOfRound.Instance)
                return;
            EnsureSession(round, round.elevatorTransform);
            _startupInProgress = true;
        }

        internal void OnRoundStarted(StartOfRound round)
        {
            if (round == _round)
                _startupInProgress = false;
        }

        internal void OnItemsLoaded(StartOfRound round)
        {
            if (_disposed || round == null || round != StartOfRound.Instance)
                return;

            EnsureSession(round, round.elevatorTransform);
            if (!_itemsLoaded)
            {
                _itemsLoaded = true;
                // Saved ownership can be deferred until controller Start. Capture before any
                // rack exists so its first Ensure consumes loaded origins BEFORE slot binding.
                _presentation.CollectCandidates(round.elevatorTransform);
            }
            if (_enabled && IsHost() && _presentation.IsReady)
            {
                InitializeSlots();
                RestoreRemovedSlots();
            }
        }

        internal void OnShipReady(StartOfRound round)
        {
            // This callback runs after the controller's effect pass. Never infer completion
            // from inShipPhase: it is already true while saved objects are still being loaded.
            if (_disposed || round != _round || !_enabled || !_itemsLoaded || !IsHost() || !_presentation.IsReady)
                return;

            InitializeSlots();
            RestoreRemovedSlots();
            if (!FlashlightShelfConfig.HostRefillEnabled)
                return;

            for (int i = 0; i < _slots.Length; i++)
            {
                GrabbableObject item = ResolveSlot(i);
                bool held = item != null && !IsUnheld(item);
                if (!FlashlightShelfRules.ShouldReplace(item != null, held, IsInsideShip(item)))
                    continue;

                // A recoverable stray is removed before its replacement is spawned. Carried
                // items (including pocketed items outside the ship) never reach this branch.
                if (item != null && !TryDespawn(item))
                    continue;
                ClearSlot(i);
                TrySpawnSlot(i, 100);
            }
        }

        internal void OnItemStarted(GrabbableObject item)
        {
            if (_disposed || !InSession() || !IsBasicFlashlight(item))
                return;
            StartOfRound round = StartOfRound.Instance;
            if (round.elevatorTransform == null)
                return;
            EnsureSession(round, round.elevatorTransform);
            // Observe before the host-level snapshot too; vanilla join synchronization can
            // change the parent without converting the original start-fall coordinates.
            _presentation.ObserveStartup(item, round.elevatorTransform);
        }

        internal void RefreshPresentation()
        {
            if (_disposed || !_enabled)
                return;
            if (!InSession() || _round != StartOfRound.Instance || _shipRoot == null)
            {
                ResetSession();
                return;
            }
            _presentation.Tick();
        }

        internal void OnCrewFired()
        {
            if (!IsHost())
                return;
            // The controller's pass has already applied the reset ledger: zero, or the shelf
            // again when it is one of the host's Starting Upgrades (#1904). Either way the rack's
            // stock goes, as everything aboard does in vanilla's ResetShip right after, and with it
            // restoration receipts and carried identities. Keep the completed load gate: this ship
            // scene remains alive. A shelf the ledger still owns keeps its rack, as clients do;
            // its next pass (ship-ready at the latest) supplies it as a fresh purchase.
            bool stillOwned = _enabled;
            RemoveRackItems();
            ClearOwnership(keepRack: stillOwned);
        }

        internal void ResetSession()
        {
            RemoveRackItems();
            ClearOwnership();
            _basicItem = null;
            _itemsLoaded = false;
            _startupInProgress = false;
            _hostContext = false;
            _shipRoot = null;
            _round = null;
        }

        private void EnsureSession(StartOfRound round, Transform root)
        {
            if (_round == round && _shipRoot == root)
                return;
            bool starting = round != null && _round == round && _startupInProgress;
            ResetSession();
            _round = round;
            _shipRoot = root;
            _startupInProgress = starting;
        }

        // keepRack: the shelf stays enabled and presented but not activated, so its next Apply
        // activates it afresh on the kept rack, whose candidates follow item Start meanwhile.
        private void ClearOwnership(bool keepRack = false)
        {
            _enabled = keepRack;
            _activated = false;
            _initialPending = false;
            _freshPurchase = false;
            for (int i = 0; i < _slots.Length; i++)
            {
                ClearSlot(i);
                _restore[i] = false;
                _restoreCharge[i] = 0;
            }
            if (!keepRack)
                _presentation.Remove();
            _presentation.ClearStartupObservations();
        }

        private static bool InSession()
        {
            NetworkManager network = NetworkManager.Singleton;
            return StartOfRound.Instance != null && network != null && network.IsListening;
        }

        private bool IsHost()
        {
            NetworkManager network = NetworkManager.Singleton;
            return _hostContext && InSession() && network.IsServer && _round == StartOfRound.Instance;
        }

        private void Dispose()
        {
            if (_disposed)
                return;
            ResetSession();
            _disposed = true;
            FlashlightShelfPatches.Uninstall(this);
        }
    }
}
