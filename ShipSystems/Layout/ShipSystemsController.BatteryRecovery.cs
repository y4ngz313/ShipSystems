using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCompany.ShipSystems.Upgrades.ReserveCell;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The server's battery-recovery decisions. Which restore item an outage asks for and
    /// when that answer must change, and whether a restore or a technician repair is honoured. The
    /// Unity-side scans and spawns stay in ShipSystemsController.BatteryLifecycle.cs and the item
    /// consumption in ShipSystemsController.RestoreItemConsumption.cs; this file is the decision code
    /// tests/ShipBatteryDamageRegression links and executes.
    ///
    /// <para>Authority: only the server decides. A client asks with MsgBatteryRestore or
    /// MsgTechnicianRepair, and the restore-item mode reaches clients (late joiners included)
    /// through the periodic MsgPowerState snapshot.</para>
    /// </summary>
    internal sealed partial class ShipSystemsController
    {
        /// <summary>
        /// How far, in metres from the player's feet, the server lets a restore or a technician
        /// repair be made from the battery socket. The interact ray reaches
        /// PlayerControllerB.grabDistance (5 m) from the camera; 7 m covers that ray plus position
        /// replication lag and still refuses a request sent from across the map.
        /// </summary>
        internal const float BatteryRecoveryReachMeters = 7f;

        private const float RestoreItemFallbackIntervalSeconds = 2f;

        /// <summary>
        /// The times the battery breaks per landing without RESERVE CELL. The last allowed break
        /// latches it against damage until the ship leaves the moon.
        /// </summary>
        internal const int BaseBatteryBreaksPerRound = 2;

        /// <summary>The extra break per landing a host-owned RESERVE CELL allows.</summary>
        internal const int ReserveCellExtraBreaks = 1;

        /// <summary>
        /// The times the battery breaks per landing before it latches: two, three while
        /// the host owns RESERVE CELL. Only the host installs the refit, so a client reads two.
        /// </summary>
        internal static int BatteryBreaksAllowedThisRound =>
            BaseBatteryBreaksPerRound + (ReserveCellHost.Installed ? ReserveCellExtraBreaks : 0);

        /// <summary>Why the server refused a restore or repair request.</summary>
        internal enum BatteryRecoveryRejection
        {
            None,
            NoOutage,
            BatteryNotBroken,
            UnknownSender,
            SenderNotAlive,
            NoRestoreItemInHand,
            NoTechnicianUpgrade,
            AlreadyRepairedThisOutage,
            BatteryPositionUnavailable,
            TooFarFromBattery
        }

        /// <summary>
        /// How close the best apparatus in the world comes to being usable for a restore. A larger
        /// value is a nearer miss, so the mode-switch log names the most telling reason.
        /// </summary>
        internal enum RestoreApparatusState
        {
            Missing,
            SceneUnloaded,
            Deactivated,
            NotGrabbable,
            // Off the moon and not aboard: only the orbit recovery gate asks, never the mode switch.
            LeftOffShip,
            Usable
        }

        private bool _technicianRepairUsedThisOutage;
        // Host: breaks made in the landed state _batteryBreakCountLanded names; a restore keeps it.
        private int _batteryBreaksThisRound;
        // Host: the landed state the break count belongs to. A change of it starts a fresh count.
        private bool _batteryBreakCountLanded;
        // Host: the current outage is this landing's first break, so any living player repairs it
        // bare-handed. Client: the mirror of ShipPowerSnapshot.FreeRepair.
        private bool _batteryFreeRepairThisOutage;
        // One log line per outage per sender and reason: a held interact can resend every frame.
        private readonly HashSet<(ulong Sender, bool Technician, BatteryRecoveryRejection Reason)> _loggedRecoveryRejections =
            new HashSet<(ulong Sender, bool Technician, BatteryRecoveryRejection Reason)>();

        /// <summary>
        /// The battery broke <see cref="BatteryBreaksAllowedThisRound"/> times this
        /// landing (three with RESERVE CELL) and takes no more damage until the ship leaves. Host state:
        /// a client reads false.
        /// </summary>
        internal bool BatteryBreakSpentThisRound => _batteryBreaksThisRound >= BatteryBreaksAllowedThisRound;

        /// <summary>
        /// The battery is broken and this outage is the landing's first break, so any living
        /// player repairs it by holding interact at the socket, no item needed. Every peer reads it: the
        /// host from its own state, a client from the power snapshot.
        /// </summary>
        public bool BatteryFreeRepairAvailable => _batteryBroken && _batteryFreeRepairThisOutage;

        internal string RestoreItemDisplayName => _restoreUsesSpareBattery ? "spare battery" : "apparatus";
        internal string RestoreRecoveryObjectiveText => BatteryFreeRepairAvailable
            ? "Repair the battery"
            : _restoreUsesSpareBattery ? "Find spare battery" : "Recover the apparatus";
        private bool _restoreRecoveryActionableInOrbit;
        internal bool IsRestoreRecoveryActionableInOrbit => SystemsEnabled && _restoreRecoveryActionableInOrbit;

        private void RefreshRestoreRecoveryActionability()
        {
            // State broadcasts own this scene read; HUD polling only reads the latched result. A
            // free-repair outage needs no item, and the host takes that repair in orbit as it takes a dock.
            // Spare mode never reaches orbit: it is chosen only on the moon, and StartOfRound.ShipHasLeft
            // ends every outage before the ship gets there.
            _restoreRecoveryActionableInOrbit = EmergencyProtocolActive &&
                (BatteryFreeRepairAvailable || HasApparatusOnShip());
        }

        private static bool HasApparatusOnShip()
        {
            GrabbableObject[] items = GetRestoreItemCandidates(forceRefresh: false);
            for (int i = 0; i < items.Length; i++)
            {
                GrabbableObject item = items[i];
                if (item != null && IsApparatusObject(item) &&
                    EvaluateRestoreApparatus(item, shipAwayFromMoon: true) == RestoreApparatusState.Usable)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Clears the per-outage recovery state: the technician-repair latch, the free-repair rule and
        /// the rejection log keys. Runs when an outage starts, when power is restored, and when an
        /// outage is cleared without a repair.
        /// </summary>
        private void ClearBatteryRecoveryOutageState()
        {
            _technicianRepairUsedThisOutage = false;
            _batteryFreeRepairThisOutage = false;
            _loggedRecoveryRejections.Clear();
        }

        /// <summary>
        /// Host, from BreakBattery after <see cref="ClearBatteryRecoveryOutageState"/> and before
        /// the break's first broadcast: counts the break and fixes the outage's repair rule. The count
        /// first follows the landed state at the moment of the break, so a break made before the slow
        /// tick sees a touchdown is never erased by that tick. Only the landing's first break is free to
        /// repair; every later one, a RESERVE CELL third break included, needs a restore item or Field
        /// Mechanic III. The count stops at <see cref="BatteryBreaksAllowedThisRound"/>, which latches
        /// the battery against damage (<see cref="BatteryBreakSpentThisRound"/>).
        /// </summary>
        private void NoteBatteryBreakForRepairRules()
        {
            SyncBatteryBreakCountWithLanding();
            _batteryFreeRepairThisOutage = _batteryBreaksThisRound == 0;
            if (_batteryBreaksThisRound < BatteryBreaksAllowedThisRound)
                _batteryBreaksThisRound++;
        }

        /// <summary>
        /// Host: starts a fresh break count when the ship's landed state differs from the one the
        /// count belongs to, so landing and leaving both begin a new count. Called by the break itself,
        /// the Surge Guard discharge and the server slow tick. An outage in progress keeps the repair rule
        /// it broke with. The same edge re-arms the Surge Guard latch.
        /// </summary>
        private void SyncBatteryBreakCountWithLanding()
        {
            bool landed = IsLandedOnMoon();
            if (landed == _batteryBreakCountLanded)
                return;

            _batteryBreakCountLanded = landed;
            _batteryBreaksThisRound = 0;
            _batteryShockSpent = false;
        }

        /// <summary>
        /// Starts a fresh break count on a crew loss and a run reset, bound to the current
        /// landed state so a later sync never erases a break made after the reset. An outage in
        /// progress keeps the repair rule it broke with. Also re-arms the Surge Guard latch
        /// and clears a client's mirror of it, which the host's next snapshot restates.
        /// </summary>
        private void ResetBatteryBreaksThisRound()
        {
            _batteryBreaksThisRound = 0;
            _batteryBreakCountLanded = IsLandedOnMoon();
            _batteryShockSpent = false;
            _batteryShockSpentMirror = false;
        }

        private void EnsureRestoreItemAvailabilityForEmergency()
        {
            if (!NetworkRole.IsListeningServer())
                return;

            // Entering the outage: scan the live world, not a snapshot from before it.
            if (!IsLandedOnMoon())
            {
                // Off the moon there is no facility to put a spare in, so an outage that begins in
                // orbit or while the ship leaves asks for the apparatus; the landed tick decides again
                // after touchdown. The scan still feeds the orbit actionability this break broadcasts.
                GetRestoreItemCandidates(forceRefresh: true);
                _restoreUsesSpareBattery = false;
                return;
            }

            if (HasUsableApparatusInWorld(forceRefresh: true))
            {
                _restoreUsesSpareBattery = false;
                return;
            }

            _restoreUsesSpareBattery = true;
            TrySpawnSpareBatteryFallback(forceRefresh: true);
        }

        /// <summary>
        /// Server, slow tick, only while the ship is down on a moon. Apparatus mode re-checks every
        /// 2 s (on the cached candidate list) that an apparatus is still usable, and switches
        /// to a spare battery once none is. Spare mode respawns a lost spare and never switches back.
        /// Off the moon (in orbit, or leaving before StartOfRound.ShipHasLeft ends the outage) it
        /// spawns nothing and keeps the mode: there is no facility to put a spare in.
        /// </summary>
        private void ServerTickRestoreItemFallback()
        {
            if (!_restoreObjectiveActive || !IsLandedOnMoon())
                return;
            if (_restoreUsesSpareBattery && _spareBatterySpawnedForEmergency && IsSpawnedObjectAlive(_spawnedSpareBatteryNetworkObject))
                return;

            float now = Time.realtimeSinceStartup;
            if (now < _nextRestoreItemFallbackCheckAt)
                return;

            _nextRestoreItemFallbackCheckAt = now + RestoreItemFallbackIntervalSeconds;
            if (_restoreUsesSpareBattery)
            {
                TrySpawnSpareBatteryFallback(forceRefresh: false);
                return;
            }

            RestoreApparatusState state = FindRestoreApparatusState(forceRefresh: false);
            if (state != RestoreApparatusState.Usable)
                SwitchRestoreItemToSpareBattery(state);
        }

        private void SwitchRestoreItemToSpareBattery(RestoreApparatusState reason)
        {
            _restoreUsesSpareBattery = true;
            ShipSystemsBootstrap.Log.LogInfo(
                $"[LGUShipSystems] Restore item switched to spare battery: {DescribeApparatusState(reason)}.");
            TrySpawnSpareBatteryFallback(forceRefresh: true);
            BroadcastPowerState();
        }

        private static bool HasUsableApparatusInWorld(bool forceRefresh)
        {
            return FindRestoreApparatusState(forceRefresh) == RestoreApparatusState.Usable;
        }

        // On the moon, so every apparatus there counts: the landed break, the landed tick and the
        // landing's interior check are the callers.
        private static RestoreApparatusState FindRestoreApparatusState(bool forceRefresh)
        {
            GrabbableObject[] candidates = GetRestoreItemCandidates(forceRefresh);
            if (candidates == null)
                return RestoreApparatusState.Missing;

            RestoreApparatusState nearest = RestoreApparatusState.Missing;
            for (int i = 0; i < candidates.Length; i++)
            {
                GrabbableObject item = candidates[i];
                // A destroyed apparatus reads as Unity-null, so a loss shows on the cached list too.
                if (item == null || !IsApparatusObject(item))
                    continue;

                RestoreApparatusState state = EvaluateRestoreApparatus(item, shipAwayFromMoon: false);
                if (state == RestoreApparatusState.Usable)
                    return state;
                if (state > nearest)
                    nearest = state;
            }

            return nearest;
        }

        private static RestoreApparatusState EvaluateRestoreApparatus(GrabbableObject item, bool shipAwayFromMoon)
        {
            if (!IsInLoadedScene(item))
                return RestoreApparatusState.SceneUnloaded;
            if (item.deactivated)
                return RestoreApparatusState.Deactivated;

            PlayerControllerB holder = item.isHeld ? item.playerHeldBy : null;
            bool heldByLivingPlayer = IsLivingPlayer(holder);
            // Blacksite Retrieval's soldiers carry the apparatus with grabbable cleared until
            // extraction despawns it; the crew cannot get it back.
            if (!item.grabbable && !heldByLivingPlayer)
                return RestoreApparatusState.NotGrabbable;
            if (!shipAwayFromMoon)
                return RestoreApparatusState.Usable;

            // Off the moon only an apparatus aboard counts (the orbit recovery gate):
            // RoundManager.DespawnPropsAtEndOfRound removes every unheld prop outside the ship room.
            if (item.isInShipRoom || item.isInElevator
                || (heldByLivingPlayer && holder.isInHangarShipRoom)
                || IsInsideShipInnerRoom(item.transform.position))
                return RestoreApparatusState.Usable;

            return RestoreApparatusState.LeftOffShip;
        }

        private static bool IsInsideShipInnerRoom(Vector3 position)
        {
            StartOfRound sor = StartOfRound.Instance;
            return sor != null && sor.shipInnerRoomBounds != null && sor.shipInnerRoomBounds.bounds.Contains(position);
        }

        private static bool IsLivingPlayer(PlayerControllerB player)
        {
            return player != null && player.isPlayerControlled && !player.isPlayerDead;
        }

        private static string DescribeApparatusState(RestoreApparatusState state)
        {
            switch (state)
            {
                case RestoreApparatusState.SceneUnloaded:
                    return "the apparatus's level is no longer loaded";
                case RestoreApparatusState.Deactivated:
                    return "the apparatus is deactivated";
                case RestoreApparatusState.NotGrabbable:
                    return "the apparatus can no longer be picked up";
                default:
                    return "no apparatus is left";
            }
        }

        /// <summary>
        /// The restore item in the player's hand: the held object or the selected hotbar slot. A
        /// restore item pocketed in another slot does not count, so the socket prompt, the local
        /// request and the server's check all agree on what "in hand" means.
        /// </summary>
        internal bool TryGetHeldRestoreItem(PlayerControllerB player, out GrabbableObject restoreItem)
        {
            restoreItem = null;
            if (player == null)
                return false;

            GrabbableObject held = player.currentlyHeldObjectServer;
            if (IsRestoreItem(held))
            {
                restoreItem = held;
                return true;
            }

            GrabbableObject selected = GetSelectedSlotItem(player);
            if (IsRestoreItem(selected))
            {
                restoreItem = selected;
                return true;
            }

            return false;
        }

        /// <summary>The restore item in the player's hand, classified for the socket prompt.</summary>
        internal BatterySocketHeldItem GetHeldSocketItem(PlayerControllerB player)
        {
            if (!TryGetHeldRestoreItem(player, out GrabbableObject restoreItem))
                return BatterySocketHeldItem.None;

            return SpareBatteryItemRegistry.IsSpareBatteryObject(restoreItem)
                ? BatterySocketHeldItem.Spare
                : BatterySocketHeldItem.Apparatus;
        }

        /// <summary>A restore item anywhere on the player, pocketed slots included.</summary>
        private bool IsCarryingRestoreItem(PlayerControllerB player)
        {
            if (TryGetHeldRestoreItem(player, out _))
                return true;

            GrabbableObject[] slots = player != null ? player.ItemSlots : null;
            if (slots == null)
                return false;

            for (int i = 0; i < slots.Length; i++)
            {
                if (IsRestoreItem(slots[i]))
                    return true;
            }

            return false;
        }

        // The socket takes the apparatus or a spare battery in either mode; the mode only
        // picks what the outage asks for.
        private static bool IsRestoreItem(GrabbableObject item)
        {
            if (item == null)
                return false;
            return SpareBatteryItemRegistry.IsSpareBatteryObject(item) || IsApparatusObject(item);
        }

        private static GrabbableObject GetSelectedSlotItem(PlayerControllerB player)
        {
            GrabbableObject[] slots = player.ItemSlots;
            if (slots == null || slots.Length == 0)
                return null;

            return slots[Mathf.Clamp(player.currentItemSlot, 0, slots.Length - 1)];
        }

        /// <summary>
        /// Server: honours a restore only during an outage, for a living sender with the apparatus or
        /// a spare battery in the held slot, within <see cref="BatteryRecoveryReachMeters"/> of the
        /// socket. Apparatus or spare is read from that item, never from the request. A refused
        /// request consumes and restores nothing.
        /// </summary>
        private void ServerHandleBatteryRestoreRequest(ulong senderClientId, PlayerControllerB player)
        {
            if (!NetworkRole.IsListeningServer() || !SystemsEnabled)
                return;

            BatteryRecoveryRejection rejection = EvaluateBatteryRestoreRequest(player, out GrabbableObject restoreItem);
            if (rejection != BatteryRecoveryRejection.None)
            {
                LogRecoveryRejectionOnce(senderClientId, technician: false, rejection);
                return;
            }

            bool usedApparatus = IsApparatusObject(restoreItem);
            ConsumeRestoreItem(player, restoreItem);
            RestoreBatteryPower(usedApparatus, player);
        }

        private BatteryRecoveryRejection EvaluateBatteryRestoreRequest(PlayerControllerB player, out GrabbableObject restoreItem)
        {
            restoreItem = null;
            if (!_batteryBroken && _shipPowerOnline)
                return BatteryRecoveryRejection.NoOutage;
            if (player == null)
                return BatteryRecoveryRejection.UnknownSender;
            if (!IsLivingPlayer(player))
                return BatteryRecoveryRejection.SenderNotAlive;
            if (!TryGetHeldRestoreItem(player, out GrabbableObject heldItem))
                return BatteryRecoveryRejection.NoRestoreItemInHand;
            if (!TryGetBatterySocketPosition(out Vector3 socket))
                return BatteryRecoveryRejection.BatteryPositionUnavailable;
            if (Vector3.Distance(player.transform.position, socket) > BatteryRecoveryReachMeters)
                return BatteryRecoveryRejection.TooFarFromBattery;

            restoreItem = heldItem;
            return BatteryRecoveryRejection.None;
        }

        /// <summary>
        /// Server: honours one bare-handed repair per outage while the battery is broken, for a living
        /// sender within <see cref="BatteryRecoveryReachMeters"/> of the socket. The landing's first
        /// break is free for anyone; a later break needs Field Mechanic III from Y4NGZUpgrades
        /// (the sender's own synced rank, never the host's). The repair restores power through the
        /// restore path with a spare battery's feedback, and consumes nothing.
        /// </summary>
        private void ServerHandleTechnicianRepairRequest(ulong senderClientId, PlayerControllerB player)
        {
            if (!NetworkRole.IsListeningServer() || !SystemsEnabled)
                return;

            BatteryRecoveryRejection rejection = EvaluateTechnicianRepairRequest(player);
            if (rejection != BatteryRecoveryRejection.None)
            {
                LogRecoveryRejectionOnce(senderClientId, technician: true, rejection);
                return;
            }

            ShipSystemsBootstrap.Log.LogInfo(_batteryFreeRepairThisOutage
                ? $"[LGUShipSystems] First-break repair from client {senderClientId} restores ship power at the socket."
                : $"[LGUShipSystems] Field Mechanic repair from client {senderClientId} restores ship power at the socket.");
            RestoreBatteryPower(usedApparatus: false, player);
            _technicianRepairUsedThisOutage = true;
        }

        private BatteryRecoveryRejection EvaluateTechnicianRepairRequest(PlayerControllerB player)
        {
            if (!_batteryBroken)
                return BatteryRecoveryRejection.BatteryNotBroken;
            if (player == null)
                return BatteryRecoveryRejection.UnknownSender;
            if (!IsLivingPlayer(player))
                return BatteryRecoveryRejection.SenderNotAlive;
            // The outage's free-repair rule entitles anyone; otherwise the sender needs Field Mechanic III.
            bool entitled = _batteryFreeRepairThisOutage || TechnicianUpgradeBridge.CanRepairBatteries(player);
            if (!entitled)
                return BatteryRecoveryRejection.NoTechnicianUpgrade;
            if (_technicianRepairUsedThisOutage)
                return BatteryRecoveryRejection.AlreadyRepairedThisOutage;
            if (!TryGetBatterySocketPosition(out Vector3 socket))
                return BatteryRecoveryRejection.BatteryPositionUnavailable;
            if (Vector3.Distance(player.transform.position, socket) > BatteryRecoveryReachMeters)
                return BatteryRecoveryRejection.TooFarFromBattery;

            return BatteryRecoveryRejection.None;
        }

        private void LogRecoveryRejectionOnce(ulong senderClientId, bool technician, BatteryRecoveryRejection reason)
        {
            if (!_loggedRecoveryRejections.Add((senderClientId, technician, reason)))
                return;

            ShipSystemsBootstrap.Log.LogInfo(technician
                ? $"[LGUShipSystems] Rejected technician repair from client {senderClientId}: {DescribeRejection(reason)}."
                : $"[LGUShipSystems] Rejected battery restore from client {senderClientId}: {DescribeRejection(reason)}.");
        }

        private static string DescribeRejection(BatteryRecoveryRejection reason)
        {
            switch (reason)
            {
                case BatteryRecoveryRejection.NoOutage:
                    return "no power outage is active";
                case BatteryRecoveryRejection.BatteryNotBroken:
                    return "the battery is not broken";
                case BatteryRecoveryRejection.UnknownSender:
                    return "no player matches the sender";
                case BatteryRecoveryRejection.SenderNotAlive:
                    return "the sender is dead or not controlling a player";
                case BatteryRecoveryRejection.NoRestoreItemInHand:
                    return "no restore item in the held slot";
                case BatteryRecoveryRejection.NoTechnicianUpgrade:
                    return "the sender does not hold Field Mechanic III";
                case BatteryRecoveryRejection.AlreadyRepairedThisOutage:
                    return "the battery was already repaired this outage";
                case BatteryRecoveryRejection.BatteryPositionUnavailable:
                    return "the battery station is not built on the server";
                case BatteryRecoveryRejection.TooFarFromBattery:
                    return "the sender is out of reach of the battery";
                default:
                    return reason.ToString();
            }
        }
    }
}
