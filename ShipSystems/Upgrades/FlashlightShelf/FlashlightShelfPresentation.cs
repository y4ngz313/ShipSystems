using System.Collections.Generic;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Assets;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.FlashlightShelf
{
    internal sealed class FlashlightShelfPresentation
    {
        internal const string BundleFileName = "y4ngz-ship-shelf.bundle";
        internal const string PrefabAddress = "assets/y4ngz/shipsystems/shelf/flashlightshelf.prefab";
        private readonly Transform[] _sockets = new Transform[FlashlightShelfRules.SlotCount];
        private readonly Renderer[] _lights = new Renderer[FlashlightShelfRules.SlotCount];
        private readonly List<GrabbableObject> _candidates = new List<GrabbableObject>(8);
        private readonly List<PendingSettlement> _pendingSettlements = new List<PendingSettlement>(FlashlightShelfRules.SlotCount);
        private readonly List<StartupObservation> _startupObservations = new List<StartupObservation>(FlashlightShelfRules.SlotCount);
        private GameObject _rack;
        private Transform _parent;
        private ShipLayoutType _layout;
        private bool _unavailable;

        private readonly struct PendingSettlement
        {
            internal readonly GrabbableObject Item;
            internal readonly int Slot;
            internal readonly int Frame;

            internal PendingSettlement(GrabbableObject item, int slot)
            {
                Item = item;
                Slot = slot;
                Frame = Time.frameCount;
            }
        }

        private readonly struct StartupObservation
        {
            internal readonly GrabbableObject Item;
            internal readonly Transform ShipRoot;
            internal readonly Vector3 ShipPosition;
            internal readonly Vector3 FallStart;
            internal readonly bool HasSavedPosition;
            internal readonly Vector3 SavedShipPosition;

            internal StartupObservation(GrabbableObject item, Transform shipRoot)
            {
                Item = item;
                ShipRoot = shipRoot;
                ShipPosition = shipRoot.InverseTransformPoint(item.transform.position);
                FallStart = item.startFallingPosition;
                HasSavedPosition = item.scrapPersistedThroughRounds;
                SavedShipPosition = HasSavedPosition
                    ? shipRoot.InverseTransformPoint(item.transform.position
                        + Vector3.up * (item.itemProperties.verticalOffset - 0.02f))
                    : default;
            }
        }

        internal bool IsReady => _rack != null;
        internal List<GrabbableObject> Candidates => _candidates;
        internal Transform Socket(int slot) => _sockets[slot];

        internal bool Ensure(Transform parent, ShipLayoutType layout, FlashlightShelfEffect effect)
        {
            if (_rack != null && _parent == parent && _layout == layout)
                return true;
            Remove();
            if (parent == null || _unavailable)
                return false;
            if (!SidecarBundle.TryLoad(BundleFileName, out AssetBundle bundle)
                || !SidecarBundle.TryInstantiate(bundle, PrefabAddress, parent, out _rack))
            {
                Fail("Rack sidecar unavailable; no shelf items will be spawned.");
                return false;
            }

            _parent = parent;
            _layout = layout;
            FlashlightShelfPose.Apply(_rack.transform, layout);
            for (int i = 0; i < _sockets.Length; i++)
            {
                _sockets[i] = _rack.transform.Find("Slot" + i);
                Transform lens = _rack.transform.Find("Light" + i);
                _lights[i] = lens != null ? lens.GetComponent<Renderer>() : null;
                if (_sockets[i] == null || _lights[i] == null)
                {
                    Fail("Rack requires direct Slot0..3 and Light0..3 children; shelf disabled for this session.");
                    SidecarBundle.Unload(BundleFileName);
                    return false;
                }
                _lights[i].enabled = false;
            }
            _rack.AddComponent<FlashlightShelfPresentationTick>().Effect = effect;
            CollectCandidates();
            return true;
        }

        internal void CollectCandidates(Transform loadedShipRoot = null)
        {
            _candidates.Clear();
            if (!IsReady && loadedShipRoot == null)
                return;
            // Only lifecycle edges search the scene. Late spawns enter through vanilla Start;
            // the presentation tick uses this cache, never a per-frame scene query.
            GrabbableObject[] items = UnityEngine.Object.FindObjectsOfType<GrabbableObject>();
            for (int i = 0; i < items.Length; i++)
            {
                // Only the completed load and actual Start observe saved positions. Ordinary
                // Apply/layout scans must not reinterpret an item intentionally moved away.
                if (loadedShipRoot != null && items[i].scrapPersistedThroughRounds)
                    ObserveStartup(items[i], loadedShipRoot);
                else
                    ObserveStarted(items[i]);
            }
        }

        internal void ObserveStartup(GrabbableObject item, Transform shipRoot)
        {
            if (!FlashlightShelfEffect.IsBasicFlashlight(item) || shipRoot == null)
                return;
            for (int i = _startupObservations.Count - 1; i >= 0; i--)
            {
                GrabbableObject observed = _startupObservations[i].Item;
                if (observed == null || observed.hasBeenHeld || observed == item)
                    _startupObservations.RemoveAt(i);
            }
            // Capture before vanilla's delayed fall and join-time reparenting. The latter
            // converts targetFloorPosition, but can leave startFallingPosition world-space.
            if (!item.hasBeenHeld && FlashlightShelfEffect.IsUnheld(item))
                _startupObservations.Add(new StartupObservation(item, shipRoot));
            ObserveStarted(item);
        }

        internal void ClearStartupObservations() => _startupObservations.Clear();

        private bool TakeStartupObservation(GrabbableObject item, out StartupObservation observation)
        {
            observation = default;
            for (int i = _startupObservations.Count - 1; i >= 0; i--)
            {
                observation = _startupObservations[i];
                if (observation.Item != item)
                    continue;
                _startupObservations.RemoveAt(i);
                // One observation, one recovery attempt. Never reuse an origin after pickup,
                // a new fall, or a later layout rebuild to pull a displaced item back.
                if (observation.ShipRoot != _parent || item.hasBeenHeld
                    || item.startFallingPosition != observation.FallStart)
                    return false;
                return true;
            }
            return false;
        }

        internal void ObserveStarted(GrabbableObject item)
        {
            if (!IsReady || !FlashlightShelfEffect.IsBasicFlashlight(item))
                return;
            if (!_candidates.Contains(item))
                _candidates.Add(item);
            bool hasStartupPosition = TakeStartupObservation(item, out StartupObservation observation);
            if (!FlashlightShelfEffect.IsUnheld(item))
                return;
            Vector3 startupPosition = hasStartupPosition
                ? _parent.TransformPoint(observation.ShipPosition) : default;
            bool hasSavedPosition = hasStartupPosition && observation.HasSavedPosition;
            Vector3 savedPosition = hasSavedPosition
                ? _parent.TransformPoint(observation.SavedShipPosition) : default;

            for (int i = 0; i < _sockets.Length; i++)
            {
                float distance = (item.transform.position - _sockets[i].position).sqrMagnitude;
                if (!FlashlightShelfRules.IsRackHeld(true, distance) && hasStartupPosition)
                    distance = (startupPosition - _sockets[i].position).sqrMagnitude;
                // DawnLib saves world y - verticalOffset + .02, then loads that coordinate
                // unchanged. Recognize its inverse only from this one-shot saved startup
                // observation; vanilla's unchanged saved position is still checked first.
                if (!FlashlightShelfRules.IsRackHeld(true, distance) && hasSavedPosition)
                    distance = (savedPosition - _sockets[i].position).sqrMagnitude;
                if (FlashlightShelfRules.IsRackHeld(true, distance))
                {
                    SettleAtSocket(item, i);
                    QueueStartupSettlement(item, i);
                    break;
                }
            }
        }

        private void QueueStartupSettlement(GrabbableObject item, int slot)
        {
            if (item.hasBeenHeld)
                return;
            PendingSettlement pending = new PendingSettlement(item, slot);
            for (int i = 0; i < _pendingSettlements.Count; i++)
            {
                if (_pendingSettlements[i].Item == item)
                {
                    _pendingSettlements[i] = pending;
                    return;
                }
            }
            _pendingSettlements.Add(pending);
        }

        private void CompleteStartupSettlements()
        {
            for (int i = _pendingSettlements.Count - 1; i >= 0; i--)
            {
                PendingSettlement pending = _pendingSettlements[i];
                GrabbableObject item = pending.Item;
                // A pickup (even followed by a drop before this tick) or displacement cancels
                // initial placement. This is never a persistent socket attachment.
                if (item == null || item.hasBeenHeld || !FlashlightShelfEffect.IsUnheld(item)
                    || !FlashlightShelfRules.IsRackHeld(true, (item.transform.position - _sockets[pending.Slot].position).sqrMagnitude))
                {
                    _pendingSettlements.RemoveAt(i);
                    continue;
                }
                if (Time.frameCount <= pending.Frame)
                    continue;
                _pendingSettlements.RemoveAt(i);
                // Vanilla Start yields one frame before overwriting the fall target. LateUpdate
                // on that next frame runs after the coroutine and completes placement once.
                SettleAtSocket(item, pending.Slot);
            }
        }

        internal void SettleAtSocket(GrabbableObject item, int slot)
        {
            if (!IsReady || !FlashlightShelfEffect.IsUnheld(item))
                return;
            Transform socket = _sockets[slot];
            // Vanilla basic flashlights disable NGO automatic parent sync. A client receiving
            // a fresh spawn therefore needs the same local elevator parent as the host.
            // Preserve world pose/scale before assigning the socket's local fall coordinates.
            if (item.transform.parent != _parent)
                item.transform.SetParent(_parent, worldPositionStays: true);
            item.transform.position = socket.position;
            item.transform.rotation = socket.rotation;
            // Update writes targetFloorPosition even after reaching the floor. Set all fall
            // fields on every peer; startup observation also queues one next-frame settlement
            // after vanilla's delayed spawn fall. Do not parent to the local rack.
            item.startFallingPosition = item.transform.localPosition;
            item.targetFloorPosition = item.transform.localPosition;
            item.fallTime = 1f;
            item.hasHitGround = true;
            item.reachedFloorTarget = true;
            item.isInElevator = true;
            item.isInShipRoom = true;
            item.isInFactory = false;
        }

        // Called only from the rack's LateUpdate, after vanilla's yield-null continuation.
        // Apply's synchronous presence refresh must never consume a pending startup settle.
        internal void Tick()
        {
            if (!IsReady)
                return;
            CompleteStartupSettlements();
            Refresh();
        }

        internal void Refresh()
        {
            if (!IsReady)
                return;
            for (int i = _candidates.Count - 1; i >= 0; i--)
            {
                if (_candidates[i] == null)
                    _candidates.RemoveAt(i);
            }
            for (int slot = 0; slot < _sockets.Length; slot++)
            {
                bool occupied = false;
                Vector3 socket = _sockets[slot].position;
                for (int i = 0; i < _candidates.Count; i++)
                {
                    GrabbableObject item = _candidates[i];
                    if (item.NetworkObject != null && item.NetworkObject.IsSpawned
                        && FlashlightShelfRules.IsRackHeld(FlashlightShelfEffect.IsUnheld(item), (item.transform.position - socket).sqrMagnitude))
                    {
                        occupied = true;
                        break;
                    }
                }
                // These renderers are only the emissive lens. The authored dark seats remain.
                if (_lights[slot].enabled != occupied)
                    _lights[slot].enabled = occupied;
            }
        }

        internal void Remove()
        {
            if (_rack != null)
            {
                _rack.SetActive(false);
                UnityEngine.Object.Destroy(_rack);
            }
            _rack = null;
            _parent = null;
            _candidates.Clear();
            _pendingSettlements.Clear();
            for (int i = 0; i < _sockets.Length; i++)
            {
                _sockets[i] = null;
                _lights[i] = null;
            }
        }

        private void Fail(string message)
        {
            _unavailable = true;
            Remove();
            ModuleLog.ShipSystems.LogWarning("[ShipSystems.FlashlightShelf] " + message);
        }
    }
}
