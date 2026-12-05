using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed partial class ShipSystemsController
    {
        private const string MsgBatteryVoiceNoise = "LGUShipSystems.BatteryVoiceNoise";
        private const float BatteryVoiceShipDistance = 8f;
        private readonly BatteryNoiseCooldown _batteryNoiseCooldown = new BatteryNoiseCooldown();
        private readonly BatteryNoiseCooldown _batteryVoiceSendCooldown = new BatteryNoiseCooldown();
        private readonly BatteryDoorNoiseWatch _batteryDoorNoiseWatch = new BatteryDoorNoiseWatch();
        private readonly BatteryNoiseSenderThrottle _batteryNoiseSenderThrottle = new BatteryNoiseSenderThrottle();
        private readonly List<BatteryNoiseListener> _batteryNoiseListeners = new List<BatteryNoiseListener>(64);
        private readonly List<EnemyAI> _batteryNoiseEnemies = new List<EnemyAI>(64);
        private bool _batteryNoiseLandedLastTick;
        private StartOfRound _batteryNoiseDoorShip;
        private HangarShipDoor _batteryNoiseDoor;
        private bool _warnedBatteryVoiceRequest;

        private static float BatteryNoiseHearingRange => ShipSystemsBootstrap.BatteryNoiseHearingRange?.Value ?? 30f;
        private static float BatteryNoiseTriggerCooldown => ShipSystemsBootstrap.BatteryNoiseTriggerCooldown?.Value ?? 20f;

        private void ServerTickBatteryNoise()
        {
            if (!NetworkRole.IsListeningServer()) return;

            StartOfRound ship = StartOfRound.Instance;
            bool landed = IsLandedOnMoon() && !ship.shipIsLeaving;
            if (_batteryNoiseLandedLastTick && !landed)
                ResetBatteryNoiseState();
            _batteryNoiseLandedLastTick = landed;

            bool armedContext = landed && IsBatterySabotageAvailable();
            bool doorsClosed = ship != null && ship.hangarDoorsClosed;
            if (!_batteryDoorNoiseWatch.Observe(doorsClosed, armedContext, Time.realtimeSinceStartup))
                return;

            TriggerBatteryNoise(GetBatteryDoorNoisePosition(ship), new BatteryNoiseEvent
            {
                Range = BatteryNoiseHearingRange,
                Loudness = 0.9f,
                InsideClosedShip = false
            }, "door");
        }

        private Vector3 GetBatteryDoorNoisePosition(StartOfRound ship)
        {
            // The existing emergency-door path uses this component too. Cache even a missing result:
            // a ship without it uses the elevator rather than searching the scene every slow tick.
            if (_batteryNoiseDoorShip != ship)
            {
                _batteryNoiseDoorShip = ship;
                _batteryNoiseDoor = FindObjectOfType<HangarShipDoor>();
            }
            if (_batteryNoiseDoor != null)
                return _batteryNoiseDoor.outsideDoorPoint != null
                    ? _batteryNoiseDoor.outsideDoorPoint.position
                    : _batteryNoiseDoor.transform.position;
            return ship.elevatorTransform != null ? ship.elevatorTransform.position : ship.transform.position;
        }

        internal void OnLocalVoiceNoise(Vector3 position, float range, float loudness, bool insideClosedShip)
        {
            if (!IsLandedOnMoon())
            {
                _batteryVoiceSendCooldown.Reset();
                return;
            }
            StartOfRound ship = StartOfRound.Instance;
            if (!SystemsEnabled || ship.shipIsLeaving) return;

            GameNetworkManager game = GameNetworkManager.Instance;
            PlayerControllerB player = game != null ? game.localPlayerController : null;
            if (!IsBatteryVoicePlayerNearShip(player, ship)) return;

            if (NetworkRole.IsListeningServer())
            {
                TriggerBatteryNoise(position, new BatteryNoiseEvent
                {
                    Range = range,
                    Loudness = loudness,
                    InsideClosedShip = insideClosedShip
                }, "voice");
                return;
            }

            NetworkManager manager = NetworkManager.Singleton;
            if (manager == null || !manager.IsListening || !manager.IsClient || manager.CustomMessagingManager == null)
                return;
            float now = Time.realtimeSinceStartup;
            if (!_batteryVoiceSendCooldown.IsReady(now)) return;
            _batteryVoiceSendCooldown.Consume(now, BatteryNoiseTriggerCooldown);
            using var writer = new FastBufferWriter(sizeof(float) * 2, Allocator.Temp);
            writer.WriteValueSafe(range);
            writer.WriteValueSafe(loudness);
            NamedMessages.SendToServer(MsgBatteryVoiceNoise, writer);
        }

        private void OnReceiveBatteryVoiceNoise(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsListeningServer() || !SystemsEnabled || senderClientId == NetworkManager.ServerClientId || !IsLandedOnMoon())
                return;
            StartOfRound ship = StartOfRound.Instance;
            if (ship.shipIsLeaving) return;
            PlayerControllerB player = FindPlayerByClientId(senderClientId);
            if (!IsBatteryVoicePlayerNearShip(player, ship)) return;

            float now = Time.realtimeSinceStartup;
            if (!_batteryNoiseSenderThrottle.TryAccept(senderClientId, now, BatteryNoiseTriggerCooldown)) return;
            if (!reader.TryBeginRead(sizeof(float) * 2)) return;
            try
            {
                reader.ReadValueSafe(out float range);
                reader.ReadValueSafe(out float loudness);
                // Mathf.Clamp leaves NaN unchanged; it is not a vanilla voice amplitude.
                if (float.IsNaN(range) || float.IsNaN(loudness)) return;
                TriggerBatteryNoise(player.transform.position, new BatteryNoiseEvent
                {
                    Range = Mathf.Clamp(range, 3f, 36f),
                    Loudness = Mathf.Clamp(loudness, 0.6f, 0.9f),
                    InsideClosedShip = ship.hangarDoorsClosed && player.isInHangarShipRoom
                }, "voice");
            }
            catch (Exception ex)
            {
                if (_warnedBatteryVoiceRequest) return;
                _warnedBatteryVoiceRequest = true;
                ModuleLog.ShipSystems.LogWarning($"[LGUShipSystems] Battery voice noise request failed: {ex.Message}");
            }
        }

        private static bool IsBatteryVoicePlayerNearShip(PlayerControllerB player, StartOfRound ship)
        {
            if (player == null || player.isPlayerDead || !player.isPlayerControlled || ship == null)
                return false;
            return player.isInHangarShipRoom || (ship.shipInnerRoomBounds != null &&
                ship.shipInnerRoomBounds.bounds.SqrDistance(player.transform.position) <= BatteryVoiceShipDistance * BatteryVoiceShipDistance);
        }

        private void TriggerBatteryNoise(Vector3 position, BatteryNoiseEvent noise, string source)
        {
            if (!NetworkRole.IsListeningServer() || !IsBatterySabotageAvailable()) return;
            StartOfRound ship = StartOfRound.Instance;
            if (ship == null || ship.shipIsLeaving) return;
            float now = Time.realtimeSinceStartup;
            if (!_batteryNoiseCooldown.IsReady(now)) return;
            RoundManager round = RoundManager.Instance;
            if (round == null || round.SpawnedEnemies == null) return;

            _batteryNoiseListeners.Clear();
            _batteryNoiseEnemies.Clear();
            float dispatchRange = noise.InsideClosedShip ? noise.Range * 0.5f : noise.Range;
            for (int i = 0; i < round.SpawnedEnemies.Count; i++)
            {
                EnemyAI enemy = round.SpawnedEnemies[i];
                if (enemy == null) continue;
                BatterySaboteurKind kind = BatterySabotageDirector.GetSaboteurKind(enemy);
                PlayerControllerB target = enemy.targetPlayer;
                bool reachablePlayer = target != null && !target.isPlayerDead && target.isPlayerControlled &&
                    !(target.isInHangarShipRoom && ship.hangarDoorsClosed);
                float distance = Vector3.Distance(enemy.transform.position, position);
                _batteryNoiseListeners.Add(new BatteryNoiseListener
                {
                    Kind = kind,
                    Alive = !enemy.isEnemyDead,
                    Outdoor = enemy.isOutside,
                    AlreadyTargeted = BatterySabotageDirector.IsBatteryTargetActive(enemy),
                    HasReachablePlayerTarget = BatteryNoiseTrigger.HasReachablePlayerTarget(kind, enemy.currentBehaviourStateIndex, reachablePlayer),
                    Distance = distance,
                    Occluded = kind == BatterySaboteurKind.Dog && distance <= dispatchRange &&
                        Physics.Linecast(enemy.transform.position, position, 256)
                });
                _batteryNoiseEnemies.Add(enemy);
            }

            int selected = BatteryNoiseTrigger.SelectTarget(_batteryNoiseListeners, in noise, BatteryNoiseHearingRange);
            if (selected < 0) return;
            EnemyAI chosen = _batteryNoiseEnemies[selected];
            if (!BatterySabotageDirector.TryForceBatteryTarget(chosen)) return;

            _batteryNoiseCooldown.Consume(now, BatteryNoiseTriggerCooldown);
            BatteryNoiseListener listener = _batteryNoiseListeners[selected];
            string enemyName = chosen.enemyType != null ? chosen.enemyType.enemyName : chosen.name;
            ModuleLog.ShipSystems.LogInfo($"Battery noise trigger: {source} at {position} -> {enemyName} ({listener.Kind}, {listener.Distance:0.0} m)");
        }

        private void ResetBatteryNoiseState()
        {
            _batteryNoiseCooldown.Reset();
            _batteryVoiceSendCooldown.Reset();
            _batteryDoorNoiseWatch.Reset();
            _batteryNoiseSenderThrottle.Reset();
            _batteryNoiseListeners.Clear();
            _batteryNoiseEnemies.Clear();
            _batteryNoiseLandedLastTick = false;
            _batteryNoiseDoorShip = null;
            _batteryNoiseDoor = null;
        }
    }
}
