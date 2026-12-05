using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core.Compat;
using Y4NGZCompany.Facility.Shared;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCompany.ShipSystems.Upgrades.SurgeGuard;
using Y4NGZCore.Modules.Environment;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed partial class ShipSystemsController
    {
        // Host-authoritative battery targets. The set goes server -> clients; a client owner's
        // force/clear request goes client -> server and is validated there.
        private const string MsgBatteryTargets = "LGUShipSystems.BatteryTargets";
        private const string MsgBatteryTargetRequest = "LGUShipSystems.BatteryTargetRequest";
        private const int MaxReplicatedBatteryTargets = 64;
        // Reused id buffer: the server fills it to send the set, a client to apply one.
        private readonly List<ulong> _batteryTargetIds = new List<ulong>(MaxReplicatedBatteryTargets);
        private int? _sentBatteryTargetVersion;
        private bool _warnedBatteryTargetCap;

        // Host -> the one client whose docked restore item the host consumed: [int slot, ulong NetworkObjectId].
        private const string MsgRestoreItemConsumed = "LGUShipSystems.RestoreItemConsumed.v1";
        // Host -> all, the Surge Guard arc: [ulong enemy NetworkObjectId, Vector3 socket, Vector3 enemy point, byte outcome].
        private const string MsgBatteryShock = "LGUShipSystems.BatteryShock.v1";
        // Where the arc meets an enemy body the view cannot resolve (the enemy point sent with it).
        private const float BatteryShockBodyHeight = 1f;

        /// <summary>
        /// Builds the fuel/power named-message latch. FuelState.v2 adds the host master
        /// policy; StateRequest.v1 lets a joining client request it after its handlers exist.
        ///
        /// <para>The latch keys on the messaging manager, not on a remembered <see cref="NetworkManager"/>:
        /// NGO builds a <em>fresh</em> <see cref="CustomMessagingManager"/> on every
        /// <c>StartHost</c>/<c>StartClient</c> while <c>NetworkManager.Singleton</c> lives for the whole
        /// process, so a latch on the <c>NetworkManager</c> would say "already registered" on the
        /// <em>second</em> lobby of a session, re-attach nothing, and all nineteen of these messages
        /// (power state, fuel state, the requisition vote, upgrade purchases and refit transitions) would
        /// stop arriving with no error anywhere. The unregister half reads the messaging manager it
        /// registered on, never the current <see cref="NetworkManager"/>'s, which may be a new one.</para>
        ///
        /// <para><see cref="NamedMessageRegistration"/> is the single copy of that latch and keys
        /// on the messaging manager, which is where handlers actually live.</para>
        /// </summary>
        private NamedMessageRegistration BuildNetworkHandlers()
        {
            var registration = new NamedMessageRegistration(
                "ship systems",
                new NamedMessageHandler(MsgPowerState, OnReceivePowerState),
                new NamedMessageHandler(MsgLeverDepartureRefused, OnReceiveLeverDepartureRefused),
                new NamedMessageHandler(MsgFuelState, OnReceiveFuelState),
                new NamedMessageHandler(MsgStateRequest, OnReceiveStateRequest),
                new NamedMessageHandler(MsgFuelRouteDenied, OnReceiveFuelRouteDenied),
                new NamedMessageHandler(MsgFuelChuteFeedback, OnReceiveFuelChuteFeedback),
                new NamedMessageHandler(MsgFuelChuteToggleRequest, OnReceiveFuelChuteToggleRequest),
                new NamedMessageHandler(MsgFuelChuteState, OnReceiveFuelChuteState),
                new NamedMessageHandler(MsgAbilityEvent, OnReceiveAbilityEvent),
                new NamedMessageHandler(MsgBatteryRestore, OnReceiveBatteryRestore),
                new NamedMessageHandler(MsgTechnicianRepair, OnReceiveTechnicianRepair),
                new NamedMessageHandler(MsgChuteTransfer, OnReceiveChuteTransfer),
                new NamedMessageHandler(MsgBatteryDamage, OnReceiveBatteryDamage),
                new NamedMessageHandler(MsgBatteryDamageFeedback, OnReceiveBatteryDamageFeedback),
                new NamedMessageHandler(MsgBatteryTargets, OnReceiveBatteryTargets),
                new NamedMessageHandler(MsgBatteryTargetRequest, OnReceiveBatteryTargetRequest),
                new NamedMessageHandler(MsgBatteryVoiceNoise, OnReceiveBatteryVoiceNoise),
                new NamedMessageHandler(MsgRestoreItemConsumed, OnReceiveRestoreItemConsumed),
                new NamedMessageHandler(MsgBatteryShock, OnReceiveBatteryShock));

            registration.Registered += manager =>
            {
                manager.OnClientConnectedCallback += OnPolicyClientConnected;
                ResetFuelPolicy();
                RequestInitialState();
                LogVerbose("Network handlers registered.");
            };
            registration.Unregistering += manager =>
            {
                manager.OnClientConnectedCallback -= OnPolicyClientConnected;
                ResetReplicatedStateShadows();
            };
            return registration;
        }

        private void OnPolicyClientConnected(ulong clientId)
        {
            NetworkManager manager = NetworkManager.Singleton;
            if (manager == null)
                return;
            if (NetworkRole.IsListeningServer())
            {
                BroadcastFuelState(clientId);
                BroadcastPowerState(clientId);
            }
            else if (clientId == manager.LocalClientId)
                RequestInitialState();
        }

        /// <summary>
        /// Safe to call every frame; the latch decides whether anything happens.
        /// </summary>
        private NamedMessageRegistration NetworkHandlers =>
            _networkHandlers ?? (_networkHandlers = BuildNetworkHandlers());

        private void EnsureNetworkHandlers()
        {
            NetworkHandlers.EnsureRegistered();
        }

        private void UnregisterNetworkHandlers()
        {
            NetworkHandlers.Detach();
        }

        /// <summary>
        /// Drops the client-side de-duplication shadows of host-replicated state when a session
        /// ends.
        ///
        /// <para>Each of these fields exists to suppress a redundant visual re-apply: "the last
        /// power state I was told was online, so don't rebuild the lights". Carried across a
        /// disconnect they suppress the <em>first</em> message of the next lobby whenever the new
        /// host's value happens to equal the old one's, and the ship then sits on last session's
        /// visuals until something changes. They are pure shadows of replicated state, so
        /// forgetting them is always safe: the worst case is one redundant re-apply.</para>
        /// </summary>
        private void ResetReplicatedStateShadows()
        {
            ResetFuelPolicy();
            _appliedPowerVisualOnline = null;
            _appliedEmergencyProtocolActive = null;
            _lastReceivedPowerOnline = null;
            _lastReceivedBatteryBroken = null;
            _restoreRecoveryActionableInOrbit = false;
            // The replicated battery targets end with the session; the next host session resends its set.
            BatterySabotageDirector.ClearReplicatedTargets();
            _sentBatteryTargetVersion = null;
            ResetBatteryNoiseState();
        }

        private void BroadcastPowerState(ulong? targetClientId = null)
        {
            MarkPowerDisplayDirty();
            if (!NetworkRole.IsListeningServer()) return;
            RefreshRestoreRecoveryActionability();
            ShipPowerSnapshot snapshot = CapturePowerSnapshot();
            int payloadSize = sizeof(float) * 2 + sizeof(bool) * 6;
            using (FastBufferWriter writer = new FastBufferWriter(payloadSize, Allocator.Temp))
            {
                writer.WriteValueSafe(snapshot.Power);
                writer.WriteValueSafe(snapshot.Capacity);
                writer.WriteValueSafe(snapshot.Online);
                writer.WriteValueSafe(snapshot.Broken);
                writer.WriteValueSafe(snapshot.RestoreObjective);
                writer.WriteValueSafe(snapshot.UsesSpareBattery);
                // The seventh value; a client that reads only the first six values ignores it.
                writer.WriteValueSafe(snapshot.FreeRepair);
                // Written last; a client that stops at FreeRepair ignores it.
                writer.WriteValueSafe(snapshot.ShockSpent);
                if (targetClientId.HasValue)
                    NamedMessages.SendToClient(MsgPowerState, targetClientId.Value, writer);
                else
                    NamedMessages.SendToAll(MsgPowerState, writer);
            }
            // Every power snapshot carries the battery targets to the same peers, so a late joiner,
            // a state request and the periodic self-heal all deliver the set.
            BroadcastBatteryTargets(targetClientId);
        }

        /// <summary>
        /// Server: sends the battery-target set to one client or to all. Every power snapshot carries
        /// it, and the slow tick sends it to all whenever the director's target version moved since the last
        /// send to all. Capped at <see cref="MaxReplicatedBatteryTargets"/> with a one-time warning.
        /// </summary>
        private void BroadcastBatteryTargets(ulong? targetClientId = null)
        {
            if (!NetworkRole.IsListeningServer()) return;

            BatterySabotageDirector.CollectReplicatedTargets(_batteryTargetIds);
            int count = _batteryTargetIds.Count;
            if (count > MaxReplicatedBatteryTargets)
            {
                if (!_warnedBatteryTargetCap)
                {
                    _warnedBatteryTargetCap = true;
                    ShipSystemsBootstrap.Log.LogWarning(
                        $"[LGUShipSystems] {count} battery targets exceed the replicated cap of {MaxReplicatedBatteryTargets}; clients receive the first {MaxReplicatedBatteryTargets}.");
                }
                count = MaxReplicatedBatteryTargets;
            }

            using (FastBufferWriter writer = new FastBufferWriter(sizeof(int) + count * sizeof(ulong), Allocator.Temp))
            {
                writer.WriteValueSafe(count);
                for (int i = 0; i < count; i++)
                    writer.WriteValueSafe(_batteryTargetIds[i]);
                if (targetClientId.HasValue)
                    NamedMessages.SendToClient(MsgBatteryTargets, targetClientId.Value, writer);
                else
                    NamedMessages.SendToAll(MsgBatteryTargets, writer);
            }

            if (!targetClientId.HasValue)
                _sentBatteryTargetVersion = BatterySabotageDirector.TargetVersion;
        }

        /// <summary>Server slow tick: sends the battery-target set to every client when it changed.</summary>
        private void ServerTickBatteryTargetReplication()
        {
            if (_sentBatteryTargetVersion != BatterySabotageDirector.TargetVersion)
                BroadcastBatteryTargets();
        }

        /// <summary>
        /// Client: asks the host to force (<paramref name="target"/> true) or clear the battery target of the
        /// enemy with <paramref name="networkObjectId"/>. The director throttles the calls.
        /// </summary>
        internal void SendBatteryTargetRequest(ulong networkObjectId, bool target)
        {
            if (NetworkRole.IsListeningServer()) return;

            using (FastBufferWriter writer = new FastBufferWriter(sizeof(ulong) + sizeof(bool), Allocator.Temp))
            {
                writer.WriteValueSafe(networkObjectId);
                writer.WriteValueSafe(target);
                NamedMessages.SendToServer(MsgBatteryTargetRequest, writer);
            }
        }


        private void BroadcastFuelRouteDenied(string denialText)
        {
            if (!NetworkRole.IsListeningServer())
                return;

            FixedString128Bytes message = string.IsNullOrWhiteSpace(denialText)
                ? "Insufficient ship fuel for that route."
                : denialText;
            using (FastBufferWriter writer = new FastBufferWriter(160, Allocator.Temp))
            {
                writer.WriteValueSafe(message);
                NamedMessages.SendToAll(MsgFuelRouteDenied, writer);
            }
        }

        private void BroadcastAbilityEvent(int ability)
        {
            if (!NetworkRole.IsListeningServer()) return;
            using (FastBufferWriter writer = new FastBufferWriter(sizeof(int), Allocator.Temp))
            {
                writer.WriteValueSafe(ability);
                NamedMessages.SendToAll(MsgAbilityEvent, writer);
            }
        }

        private void SendBatteryRestoreRequest(bool usedApparatus)
        {
            using (FastBufferWriter writer = new FastBufferWriter(sizeof(bool), Allocator.Temp))
            {
                writer.WriteValueSafe(usedApparatus);
                NamedMessages.SendToServer(MsgBatteryRestore, writer);
            }
        }

        private void SendTechnicianRepairRequest()
        {
            using (FastBufferWriter writer = new FastBufferWriter(1, Allocator.Temp))
            {
                NamedMessages.SendToServer(MsgTechnicianRepair, writer);
            }
        }

        /// <summary>
        /// Server: tells the client <paramref name="clientId"/> that its docked restore item in
        /// <paramref name="slot"/> was consumed. Sent only to that item's owner.
        /// </summary>
        private void SendRestoreItemConsumed(ulong clientId, int slot, ulong networkObjectId)
        {
            using (FastBufferWriter writer = new FastBufferWriter(sizeof(int) + sizeof(ulong), Allocator.Temp))
            {
                writer.WriteValueSafe(slot);
                writer.WriteValueSafe(networkObjectId);
                NamedMessages.SendToClient(MsgRestoreItemConsumed, clientId, writer);
            }
        }

        /// <summary>Server: tells the client <paramref name="clientId"/> that its lever departure was refused.</summary>
        private void SendLeverDepartureRefused(ulong clientId)
        {
            using (FastBufferWriter writer = new FastBufferWriter(1, Allocator.Temp))
            {
                NamedMessages.SendToClient(MsgLeverDepartureRefused, clientId, writer);
            }
        }

        /// <summary>
        /// Host: plays the Surge Guard arc here, then sends it to every client. An unspawned attacker
        /// sends id 0, so clients draw the arc to the enemy point.
        /// </summary>
        internal void BroadcastBatteryShock(EnemyAI attacker, Vector3 socket, SurgeGuardOutcome outcome)
        {
            if (!NetworkRole.IsServerOrNotListening() || attacker == null) return;

            Transform target = attacker.transform;
            Vector3 enemyPoint = target.position + Vector3.up * BatteryShockBodyHeight;
            SurgeGuardArc.Play(socket, target, enemyPoint);
            ulong networkObjectId = attacker.IsSpawned ? attacker.NetworkObjectId : 0UL;
            using (FastBufferWriter writer = new FastBufferWriter(sizeof(ulong) + sizeof(float) * 6 + sizeof(byte), Allocator.Temp))
            {
                writer.WriteValueSafe(networkObjectId);
                writer.WriteValueSafe(socket);
                writer.WriteValueSafe(enemyPoint);
                writer.WriteValueSafe((byte)outcome);
                NamedMessages.SendToAll(MsgBatteryShock, writer);
            }
        }

        private void OnReceivePowerState(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkRole.IsListeningServer() || !SystemsEnabled || !NamedMessages.IsServerMessage(senderClientId)) return;

            try
            {
                float power;
                float capacity;
                bool online;
                bool broken;
                bool objective;
                bool spareBattery;
                bool freeRepair = false;
                bool shockSpent = false;

                reader.ReadValueSafe(out power);
                reader.ReadValueSafe(out capacity);
                reader.ReadValueSafe(out online);
                reader.ReadValueSafe(out broken);
                reader.ReadValueSafe(out objective);
                reader.ReadValueSafe(out spareBattery);
                // A host without the seventh value sends six; its outage reads as item-only.
                if (reader.Length - reader.Position >= sizeof(bool))
                    reader.ReadValueSafe(out freeRepair);
                // A host without the eighth value sends seven; its Surge Guard reads as ready.
                if (reader.Length - reader.Position >= sizeof(bool))
                    reader.ReadValueSafe(out shockSpent);

                ApplyReceivedPowerSnapshot(new ShipPowerSnapshot(power, capacity, online, broken, objective, spareBattery, freeRepair, shockSpent));
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed power state: {ex.Message}");
            }
        }

        private void OnReceiveLeverDepartureRefused(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkRole.IsListeningServer() || !NamedMessages.IsServerMessage(senderClientId)) return;

            ApplyLeverDepartureRefused();
        }

        /// <summary>
        /// Client: the host's battery-target set. A count outside 0..<see cref="MaxReplicatedBatteryTargets"/>
        /// or longer than the payload drops the whole message. Applied whatever the local ship-systems policy,
        /// so an emptied set always lands.
        /// </summary>
        private void OnReceiveBatteryTargets(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkRole.IsListeningServer() || !NamedMessages.IsServerMessage(senderClientId)) return;

            try
            {
                int count;
                reader.ReadValueSafe(out count);
                if (count < 0 || count > MaxReplicatedBatteryTargets ||
                    reader.Length - reader.Position < count * sizeof(ulong))
                {
                    ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed battery targets: count={count}.");
                    return;
                }

                _batteryTargetIds.Clear();
                for (int i = 0; i < count; i++)
                {
                    ulong networkObjectId;
                    reader.ReadValueSafe(out networkObjectId);
                    _batteryTargetIds.Add(networkObjectId);
                }
                BatterySabotageDirector.ApplyReplicatedTargets(_batteryTargetIds);
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed battery targets: {ex.Message}");
            }
        }

        /// <summary>
        /// Server: a client owner's battery-target force/clear request. The director honours it only
        /// from the enemy's owner, for a living saboteur, while the battery is available.
        /// </summary>
        private void OnReceiveBatteryTargetRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsListeningServer() || !SystemsEnabled || senderClientId == NetworkManager.ServerClientId) return;

            try
            {
                ulong networkObjectId;
                bool target;
                reader.ReadValueSafe(out networkObjectId);
                reader.ReadValueSafe(out target);
                BatterySabotageDirector.HandleTargetRequest(senderClientId, networkObjectId, target);
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed battery target request: {ex.Message}");
            }
        }

        private void OnReceiveFuelChuteToggleRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsListeningServer())
                return;

            SetFuelChuteOpen(!FuelChuteOpen, broadcast: true, resetIdleTimer: true);
        }

        private void OnReceiveFuelChuteState(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkRole.IsListeningServer() || !NamedMessages.IsServerMessage(senderClientId)) return;
            try
            {
                bool open;
                reader.ReadValueSafe(out open);
                _fuelChuteOpen = open;
                _fuelChute?.SetOpenLocal(open, immediate: false);
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed chute state: {ex.Message}");
            }
        }
        private void OnReceiveFuelRouteDenied(ulong senderClientId, FastBufferReader reader)
        {
            if (!NamedMessages.IsServerMessage(senderClientId)) return;

            try
            {
                FixedString128Bytes message;
                reader.ReadValueSafe(out message);
                HUDManager.Instance?.DisplayTip("SHIP FUEL LOW", message.ToString(), isWarning: true);

                Terminal terminal = FindObjectOfType<Terminal>();
                if (terminal != null)
                    terminal.useCreditsCooldown = false;
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed fuel denial: {ex.Message}");
            }
        }

        private void OnReceiveFuelChuteFeedback(ulong senderClientId, FastBufferReader reader)
        {
            if (!NamedMessages.IsServerMessage(senderClientId) || NetworkRole.IsListeningServer()) return;

            try
            {
                int added;
                int requested;
                reader.ReadValueSafe(out added);
                reader.ReadValueSafe(out requested);
                _fuelChute?.PlaySwallowLocal(added, requested);
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed chute feedback: {ex.Message}");
            }
        }

        private void OnReceiveAbilityEvent(ulong senderClientId, FastBufferReader reader)
        {
            if (!SystemsEnabled || !NamedMessages.IsServerMessage(senderClientId)) return;

            int ability;
            reader.ReadValueSafe(out ability);
            switch (ability)
            {
                case AbilityBatteryFailureSequence:
                    _batteryStation?.ShowBrokenState();
                    StartBatteryFailureLocalEffects();
                    break;
                case AbilityBatteryBroken:
                    _batteryStation?.ShowBrokenState();
                    ForceHangarDoorOpenLocal();
                    break;
                case AbilityBatteryCritical:
                    PlayBatteryCriticalLocal();
                    break;
                case AbilityBatteryRestoredSpare:
                    OnBatteryRestoredLocal(usedApparatus: false);
                    SetShipAlarmAnimation(active: false);
                    break;
                case AbilityBatterySabotageHit:
                    Vector3 sourcePosition;
                    if (!TryGetBatterySocketPosition(out sourcePosition))
                    {
                        StartOfRound sor = StartOfRound.Instance;
                        sourcePosition = sor != null && sor.elevatorTransform != null
                            ? sor.elevatorTransform.position
                            : Vector3.zero;
                    }
                    PlayBatterySabotageFeedbackLocal(sourcePosition, 1);
                    break;
                case AbilityBatteryRestored:
                    OnBatteryRestoredLocal(usedApparatus: true);
                    SetShipAlarmAnimation(active: false);
                    break;
                case AbilityBatterySabotageHitCritical:
                    Vector3 criticalSourcePosition;
                    if (!TryGetBatterySocketPosition(out criticalSourcePosition))
                    {
                        StartOfRound criticalSor = StartOfRound.Instance;
                        criticalSourcePosition = criticalSor != null && criticalSor.elevatorTransform != null
                            ? criticalSor.elevatorTransform.position
                            : Vector3.zero;
                    }
                    PlayBatterySabotageFeedbackLocal(criticalSourcePosition, 1, critical: true);
                    break;
                case AbilityBatteryAlarmStop:
                    // The host already ended its own alarm before sending, so its
                    // self-delivered copy finds nothing to stop.
                    _batteryStation?.EndSabotageAlarm("host-stop");
                    break;
            }
        }

        private void OnReceiveBatteryRestore(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsListeningServer()) return;

            // The payload's apparatus flag is not read: the server derives the item from the
            // sender's held slot, and refuses the request rather than restoring on trust.
            ServerHandleBatteryRestoreRequest(senderClientId, FindPlayerByClientId(senderClientId));
        }

        private void OnReceiveTechnicianRepair(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsListeningServer()) return;
            ServerHandleTechnicianRepairRequest(senderClientId, FindPlayerByClientId(senderClientId));
        }

        /// <summary>
        /// Client: the host consumed this client's docked restore item. Accepted only from the
        /// server and applied to the local player only, whatever the local ship-systems policy, since the
        /// host already took the item.
        /// </summary>
        private void OnReceiveRestoreItemConsumed(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkRole.IsListeningServer() || !NamedMessages.IsServerMessage(senderClientId)) return;

            int slot;
            ulong networkObjectId;
            try
            {
                reader.ReadValueSafe(out slot);
                reader.ReadValueSafe(out networkObjectId);
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed restore item consumed: {ex.Message}");
                return;
            }

            ApplyRestoreItemConsumedLocal(slot, networkObjectId);
        }

        /// <summary>
        /// Client: the host's Surge Guard discharge. Plays the arc toward the enemy this peer has
        /// spawned under the sent id, else toward the sent enemy point.
        /// </summary>
        private void OnReceiveBatteryShock(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkRole.IsListeningServer() || !SystemsEnabled || !NamedMessages.IsServerMessage(senderClientId)) return;

            ulong networkObjectId;
            Vector3 socket;
            Vector3 enemyPoint;
            byte outcome;
            try
            {
                reader.ReadValueSafe(out networkObjectId);
                reader.ReadValueSafe(out socket);
                reader.ReadValueSafe(out enemyPoint);
                reader.ReadValueSafe(out outcome);
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed battery shock: {ex.Message}");
                return;
            }

            Transform target = null;
            NetworkManager manager = NetworkManager.Singleton;
            if (networkObjectId != 0UL && manager != null && manager.SpawnManager != null &&
                manager.SpawnManager.SpawnedObjects.TryGetValue(networkObjectId, out NetworkObject enemyObject) &&
                enemyObject != null)
                target = enemyObject.transform;
            SurgeGuardArc.Play(socket, target, enemyPoint);
            LogVerbose($"Battery shock from the host: {(SurgeGuardOutcome)outcome}, enemy {networkObjectId} {(target != null ? "found" : "not spawned here")}.");
        }

    }
}
