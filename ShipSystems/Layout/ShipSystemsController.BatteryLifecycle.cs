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
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Environment;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed partial class ShipSystemsController
    {
        internal bool IsSabotageEligible()
        {
            return SystemsEnabled;
        }

        internal bool IsBatterySabotageAvailable()
        {
            return IsLandedOnMoon() && IsSabotageEligible() && !_batteryBroken && _shipPowerOnline;
        }

        internal bool TryGetBatterySocketPosition(out Vector3 position)
        {
            position = Vector3.zero;
            return SystemsEnabled && _batteryStation != null && _batteryStation.TryGetSocketWorldPosition(out position);
        }

        internal bool IsBatterySabotageSearchPending =>
            SystemsEnabled && _batteryStation != null && _batteryStation.IsSabotageSearchPending;

        internal bool TryGetBatterySabotagePosition(out Vector3 position)
        {
            position = Vector3.zero;
            return SystemsEnabled && _batteryStation != null && _batteryStation.TryGetSabotageWorldPosition(out position);
        }

        /// <summary>This peer's exterior battery station for its build-mode furniture, or null.</summary>
        internal ExternalBatteryStation ExteriorBatteryStation => SystemsEnabled ? _batteryStation : null;

        internal void PlayBatterySabotageFeedback(Vector3 sourcePosition, int hitCount, bool critical = false)
        {
            if (!SystemsEnabled)
                return;

            if (NetworkRole.IsListeningServer())
                BroadcastAbilityEvent(critical ? AbilityBatterySabotageHitCritical : AbilityBatterySabotageHit);

            PlayBatterySabotageFeedbackLocal(sourcePosition, hitCount, critical);
        }

        /// <summary>The host's alarm stop reaches every client; a client's call does nothing.</summary>
        internal void BroadcastBatteryAlarmStop()
        {
            if (NetworkRole.IsListeningServer())
                BroadcastAbilityEvent(AbilityBatteryAlarmStop);
        }

        private void PlayBatterySabotageFeedbackLocal(Vector3 sourcePosition, int hitCount, bool critical = false)
        {
            if (!SystemsEnabled || _batteryBroken || !_shipPowerOnline)
                return;
            GetBatteryAudioStation().StartSabotageAlarm("monster-hit");
            if (Time.unscaledTime - _lastBatteryFeedbackAt < 0.2f)
                return;

            _lastBatteryFeedbackAt = Time.unscaledTime;
            EnsureBatteryAudioClips();
            int clampedHits = Mathf.Clamp(hitCount, 1, 6);
            float thudVolume = Mathf.Clamp(0.65f + clampedHits * 0.08f, 0.7f, 1f);
            PlayShipAudibleOneShot(_batteryThudClip, thudVolume);
            // Layer the user's monster-impact clip on top of the electric hit.
            PlayShipAudibleOneShot(_batteryHitMonsterClip, thudVolume * 0.9f);
            _batteryStation?.DuckWorkingLoop(1f);
            if (_batteryStation != null) _batteryStation.NotifyHitPresented();
            _batteryStation?.PlayLocalSaboteurSwing(sourcePosition);

            _batteryWarnings.Pulse(critical);

            // AlarmRinging remains the vanilla break-sequence animation; the sabotage
            // warning uses its own spatial loop rather than toggling that animation.
        }

        internal void BreakBattery(string reason)
        {
            if (!SystemsEnabled || _batteryBroken) return;

            _batteryBroken = true;
            _restoreObjectiveActive = true;
            ClearBatteryRecoveryOutageState();
            // Counts the break and fixes this outage's repair rule before the first broadcast below.
            NoteBatteryBreakForRepairRules();
            MarkPowerDisplayDirty();
            // The apparatus check takes the break's one fresh item snapshot and the spare
            // search shares it (GetRestoreItemCandidates). Both stay on this tick: a spare is spawned
            // and its availability broadcast before the failure sequence starts.
            long stageStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _restoreItemScanSharedForBreak = true;
            _restoreItemScanTakenForBreak = false;
            _restoreItemScansForBreak = 0;
            try
            {
                EnsureRestoreItemAvailabilityForEmergency();
            }
            finally
            {
                _restoreItemScanSharedForBreak = false;
                _restoreItemScanTakenForBreak = false;
            }
            BatteryFailureStageBudget.Report("ItemSearch", stageStart,
                $"scans={_restoreItemScansForBreak}, items={_outageItemScan.Length}, " +
                $"restoreItem={(_restoreUsesSpareBattery ? "spare battery" : "apparatus")}");

            stageStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _batteryStation?.ShowBrokenState();
            BroadcastPowerState();
            BroadcastAbilityEvent(AbilityBatteryFailureSequence);
            StartBatteryFailureLocalEffects();

            if (_batteryFailureServerCoroutine != null)
                StopCoroutine(_batteryFailureServerCoroutine);
            _batteryFailureServerCoroutine = StartCoroutine(CompleteBatteryBreakAfterSequence(reason));

            ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems] Battery broken: {reason}");
            BatterySabotageDirector.ClearAllBatteryTargets();
            BatterySabotageDirector.CleanupDeadEnemies();
            BatteryFailureStageBudget.Report("Break", stageStart);
        }

        private IEnumerator CompleteBatteryBreakAfterSequence(string reason)
        {
            yield return new WaitForSecondsRealtime(1.45f);

            SetPowerOffline(reason);
            ForceHangarDoorOpenServer();
            ApplyEmergencyProtocol(active: true);
            BroadcastPowerState();
            BroadcastAbilityEvent(AbilityBatteryBroken);
            ForceHangarDoorOpenLocal();
            _batteryFailureServerCoroutine = null;
        }

        private static void ForceHangarDoorOpenServer()
        {
            try
            {
                StartOfRound sor = StartOfRound.Instance;
                if (sor != null && sor.hangarDoorsClosed)
                    sor.SetShipDoorsClosed(closed: false);
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Battery.hangarDoorOpen"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems] The battery failure could not open the hangar doors; they stay as they are; check the host log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems] Forced hangar door state change failed: {ex}");
            }
        }

        private static void ForceHangarDoorOpenLocal()
        {
            // Bypass HangarShipDoor.PlayDoorAnimation because emergency
            // protocol disables the door buttons before this runs.
            HangarShipDoor hangarDoor = FindObjectOfType<HangarShipDoor>();
            if (hangarDoor != null && hangarDoor.shipDoorsAnimator != null)
                hangarDoor.shipDoorsAnimator.SetBool("Closed", false);
        }

        private bool TrySpawnSpareBatteryFallback(bool forceRefresh)
        {
            if (!NetworkRole.IsListeningServer())
                return false;

            if (TryFindExistingSpareBattery(out NetworkObject existing, forceRefresh))
            {
                _spawnedSpareBatteryNetworkObject = existing;
                _spareBatterySpawnedForEmergency = true;
                return true;
            }

            if (!TryGetSpareBatterySpawnPoint(out Vector3 position, out Quaternion rotation, out bool shipRoomSpawn))
            {
                LogVerbose("Spare battery fallback spawn delayed; no interior node was available yet.");
                return false;
            }

            // A ship-room spare (the Company) goes under the ship as vanilla loads ship items
            // (StartOfRound.LoadShipGrabbableItems, StartOfRound.cs:1353-1374); a facility spare keeps
            // propsContainer.
            StartOfRound sor = StartOfRound.Instance;
            Transform parent = sor == null ? null : shipRoomSpawn ? sor.elevatorTransform : sor.propsContainer;
            bool spawned = SpareBatteryItemRegistry.TrySpawn(position, rotation, parent, out NetworkObject spawnedObject);
            if (!spawned)
                return false;
            if (shipRoomSpawn)
                MarkSpareBatteryAboardShip(spawnedObject, parent);

            _spawnedSpareBatteryNetworkObject = spawnedObject;
            _spareBatterySpawnedForEmergency = true;
            if (_batteryBroken)
            {
                BroadcastPowerState();
            }
            return true;
        }

        internal void EnsureInteriorSpareBatteryForRound()
        {
            if (!NetworkRole.IsListeningServer() || !SystemsEnabled || !IsLandedOnMoon() || IsCompanyMoon())
                return;

            if (HasUsableApparatusInWorld(forceRefresh: true))
                return;

            if (TryFindExistingSpareBattery(out NetworkObject existing, forceRefresh: false))
            {
                _spawnedSpareBatteryNetworkObject = existing;
                return;
            }

            if (TrySpawnSpareBatteryFallback(forceRefresh: false))
                ShipSystemsBootstrap.Log.LogInfo("[LGUShipSystems] No apparatus on this interior; guaranteed spare battery spawned inside.");
        }

        private bool TryGetSpareBatterySpawnPoint(out Vector3 position, out Quaternion rotation, out bool shipRoomSpawn)
        {
            rotation = Quaternion.identity;
            position = Vector3.zero;
            shipRoomSpawn = false;
            var ship = StartOfRound.Instance;
            // Every caller is on the moon. The Company has no facility, so its spare goes in the ship
            // room and a failure there stays repairable; no spare spawns off the moon.
            if (ship != null && ship.elevatorTransform != null && IsCompanyMoon())
            {
                Vector3 point = ship.middleOfShipNode != null ? ship.middleOfShipNode.position : ship.elevatorTransform.TransformPoint(new Vector3(0f,1f,-3f));
                position = point + Vector3.up*.25f;
                if (Physics.Raycast(position,Vector3.down,out RaycastHit floor,3f,268437760,QueryTriggerInteraction.Ignore))
                    position=floor.point+Vector3.up*.35f;
                rotation=ship.elevatorTransform.rotation;
                shipRoomSpawn = true;
                return true;
            }

            GameObject[] nodes = RoundManager.Instance != null ? RoundManager.Instance.insideAINodes : null;
            if (nodes == null || nodes.Length == 0)
                nodes = GameObject.FindGameObjectsWithTag("AINode");
            if (nodes == null || nodes.Length == 0)
                return false;

            Vector3 shipPosition = StartOfRound.Instance != null && StartOfRound.Instance.elevatorTransform != null
                ? StartOfRound.Instance.elevatorTransform.position
                : Vector3.zero;

            GameObject best = null;
            float bestScore = float.NegativeInfinity;
            for (int i = 0; i < nodes.Length; i++)
            {
                GameObject node = nodes[i];
                if (node == null || !node.activeInHierarchy)
                    continue;

                float distance = Vector3.Distance(node.transform.position, shipPosition);
                float score = distance + Mathf.Abs(Mathf.Sin((i + 1) * 12.9898f)) * 6f;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = node;
                }
            }

            if (best == null)
                return false;

            Vector3 raw = best.transform.position + Vector3.up * 0.35f;
            if (RoundManager.Instance != null)
            {
                Vector3 sampled = RoundManager.Instance.GetNavMeshPosition(raw, default(UnityEngine.AI.NavMeshHit), 4f);
                if (RoundManager.Instance.GotNavMeshPositionResult)
                    raw = sampled + Vector3.up * 0.35f;
            }

            position = raw;
            rotation = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f);
            return true;
        }

        /// <summary>
        /// Snapshot of every <see cref="GrabbableObject"/> in the world, shared by the two
        /// emergency-restore scans. <paramref name="forceRefresh"/> is for the one-shot entry
        /// points that must see the live world; the 2s outage tick reuses the snapshot until
        /// <see cref="OutageItemScanLifetimeSeconds"/> has passed. Inside a break's
        /// restore-item setup the first scan is the live one and every later check reuses it.
        /// </summary>
        private static GrabbableObject[] GetRestoreItemCandidates(bool forceRefresh)
        {
            if (_restoreItemScanTakenForBreak)
                return _outageItemScan;

            if (!forceRefresh && Time.realtimeSinceStartup < _outageItemScanExpiresAt)
                return _outageItemScan;

            _outageItemScan = FindObjectsOfType<GrabbableObject>(includeInactive: true) ?? Array.Empty<GrabbableObject>();
            _outageItemScanExpiresAt = Time.realtimeSinceStartup + OutageItemScanLifetimeSeconds;
            if (_restoreItemScanSharedForBreak)
            {
                _restoreItemScanTakenForBreak = true;
                _restoreItemScansForBreak++;
            }
            return _outageItemScan;
        }

        private static void InvalidateRestoreItemCandidates()
        {
            _outageItemScan = Array.Empty<GrabbableObject>();
            _outageItemScanExpiresAt = float.NegativeInfinity;
        }

        private static bool IsInLoadedScene(GrabbableObject item)
        {
            return item.gameObject.scene.IsValid() && item.gameObject.scene.isLoaded;
        }

        /// <summary>
        /// A ship-room spare (the Company) is flagged as a ship item, as
        /// LoadShipGrabbableItems flags one (StartOfRound.cs:1360-1361); PrepareSpawned marks a spare
        /// as in the factory. StartOfRound.ShipHasLeft despawns it with every other spare.
        ///
        /// <para>The flags follow the parent. NetworkObject.Spawn detaches the instantiate-time
        /// parent of a prefab with AutoObjectParentSync on, and TrySpawn's TrySetParent puts it back
        /// only when the parent carries a spawned NetworkObject, as HangarShip does (CCTVStickyNoteItem);
        /// NGO then replicates the parent to every peer and to late joiners. A spare that did
        /// not end up under the ship keeps the factory flags.</para>
        ///
        /// <para>GrabbableObject.Start runs on a later frame than this spawn, so its fall target is
        /// taken under the ship: startFallingPosition and the floor hit are converted with the
        /// parent's InverseTransformPoint (GrabbableObject.cs:133-139, 199-207), the same space
        /// Update writes back to localPosition (:634).</para>
        /// </summary>
        private static void MarkSpareBatteryAboardShip(NetworkObject spawnedObject, Transform ship)
        {
            GrabbableObject item = spawnedObject != null ? spawnedObject.GetComponent<GrabbableObject>() : null;
            if (item == null || ship == null)
                return;

            if (item.transform.parent != ship)
            {
                ShipSystemsBootstrap.Log.LogWarning(
                    "[LGUShipSystems] Spare battery could not be parented to the ship; it will not travel with it.");
                return;
            }

            item.isInShipRoom = true;
            item.isInElevator = true;
            item.isInFactory = false;
        }

        /// <summary>Server: removes the tracked spare the way DespawnPropsAtEndOfRound removes a prop.</summary>
        private void DespawnTrackedSpareBattery()
        {
            NetworkObject networkObject = _spawnedSpareBatteryNetworkObject;
            _spawnedSpareBatteryNetworkObject = null;
            _spareBatterySpawnedForEmergency = false;
            if (networkObject == null)
                return;

            try
            {
                GrabbableObject item = networkObject.GetComponent<GrabbableObject>();
                if (item != null && item.isHeld && item.playerHeldBy != null)
                    item.playerHeldBy.DropAllHeldItemsAndSyncNonexact();
                if (networkObject.IsSpawned)
                    networkObject.Despawn(destroy: true);
                else if (networkObject.gameObject != null)
                    Destroy(networkObject.gameObject);
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Battery.spareDespawn"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems] Could not despawn the tracked spare battery; it stays in the world; check the host log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems] Could not despawn the tracked spare battery: {ex}");
            }
        }

        private static bool TryFindExistingSpareBattery(out NetworkObject networkObject, bool forceRefresh)
        {
            networkObject = null;
            GrabbableObject[] objects = GetRestoreItemCandidates(forceRefresh);
            if (objects == null)
                return false;

            for (int i = 0; i < objects.Length; i++)
            {
                GrabbableObject item = objects[i];
                if (item == null || item.gameObject == SpareBatteryItemRegistry.Prefab)
                    continue;
                if (!IsInLoadedScene(item))
                    continue;
                if (!SpareBatteryItemRegistry.IsSpareBatteryObject(item))
                    continue;

                NetworkObject candidate = item.NetworkObject != null
                    ? item.NetworkObject
                    : item.GetComponent<NetworkObject>();
                // A spare despawned this frame is still a live GameObject until the frame ends.
                if (!IsSpawnedObjectAlive(candidate))
                    continue;

                networkObject = candidate;
                return true;
            }

            return false;
        }

        private static bool IsSpawnedObjectAlive(NetworkObject networkObject)
        {
            return networkObject != null && networkObject.IsSpawned && networkObject.gameObject != null;
        }

        internal void RequestBatteryRestoreFromLocalPlayer()
        {
            if (!_batteryBroken && _shipPowerOnline) return;

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
            if (player == null) return;

            if (!TryGetHeldRestoreItem(player, out GrabbableObject restoreItem)) return;

            // The host's own dock goes through the same server check as a client's request.
            if (NetworkRole.IsListeningServer())
            {
                ServerHandleBatteryRestoreRequest(NetworkManager.ServerClientId, player);
                return;
            }

            // The wire keeps its apparatus flag for compatibility; the server derives the item itself.
            SendBatteryRestoreRequest(IsApparatusObject(restoreItem));
        }

        internal void RequestTechnicianBatteryRepairFromLocalPlayer()
        {
            if (!_batteryBroken) return;

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
            if (player == null) return;

            // The host's own repair goes through the same server check as a client's request.
            if (NetworkRole.IsListeningServer())
            {
                ServerHandleTechnicianRepairRequest(NetworkManager.ServerClientId, player);
                return;
            }

            // The server judges the outage's free-repair rule or the sender's own Field Mechanic rank, and
            // the reach; the request carries nothing.
            SendTechnicianRepairRequest();
        }

        internal void NotifyBatteryCriticalFromServer()
        {
            if (!NetworkRole.IsListeningServer()) return;

            BroadcastAbilityEvent(AbilityBatteryCritical);
            PlayBatteryCriticalLocal();
        }

        private void PlayBatteryCriticalLocal()
        {
            // A late critical event must never fire once the local failure
            // sequence has started — client _batteryBroken can lag the events.
            if (_batteryBroken || !_shipPowerOnline || _batteryFailureLocalEffectsCoroutine != null)
                return;

            _batteryWarnings.Pulse(true);
        }

        private void RestoreBatteryPower(bool usedApparatus, PlayerControllerB restoredBy = null)
        {
            _batteryBroken = false;
            _restoreObjectiveActive = false;
            _restoreUsesSpareBattery = false;
            _spareBatterySpawnedForEmergency = false;
            _spawnedSpareBatteryNetworkObject = null;
            _nextRestoreItemFallbackCheckAt = 0f;
            ClearBatteryRecoveryOutageState();
            _shipPowerOnline = true;
            _power = Mathf.Max(_power, GetPowerCapacity() * 0.55f);
            MarkPowerDisplayDirty();
            _lastBatteryFeedbackAt = 0f;
            // A pending CompleteBatteryBreakAfterSequence never applied the host's lockout, so no lockout release runs;
            // the lever a refused pull or another player's lever effects left in the outage goes back to landed here.
            bool lockoutPending = _batteryFailureServerCoroutine != null;
            StopBatteryFailureSequences();
            SetShipAlarmAnimation(active: false);
            ApplyEmergencyProtocol(active: false);
            if (lockoutPending)
                ReleaseLeverAfterOutage(FindObjectOfType<StartMatchLever>());
            OnBatteryRestoredLocal(usedApparatus);
            BroadcastPowerState();
            BroadcastAbilityEvent(usedApparatus ? AbilityBatteryRestored : AbilityBatteryRestoredSpare);
            ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems] Ship power restored by {(usedApparatus ? "apparatus" : "spare battery")}.");

            // Bundy noise bus. The restore is the counterplay moment of the battery
            // siege -- the whole ship slams back to life, and the docker was just at the socket.
            // Only runs on the server, which is the only client whose bus acts anyway.
            if (TryGetBatterySocketPosition(out Vector3 restoreNoisePosition))
                ReportWorldNoise(EnvironmentalNoiseKinds.BatteryRestore, restoreNoisePosition, restoredBy);
            else if (restoredBy != null)
                ReportWorldNoise(EnvironmentalNoiseKinds.BatteryRestore, restoredBy.transform.position, restoredBy);
        }

        /// <summary>
        /// Publishes one world-noise report onto the Y4NGZCore bus.
        ///
        /// <para>The kind is a stable string, so this side neither knows nor cares whether
        /// anything is listening — <see cref="EnvironmentalNoise.Report"/> is a documented
        /// no-op with no listener registered, so the call is unconditional and its return value
        /// is deliberately ignored.</para>
        ///
        /// <para>The client ID is <c>actualClientId</c>, not <c>playerClientId</c>: the two are
        /// different numbers that coincide only in single player, and the contract requires the
        /// transport ID so a listener can search for the right crew member.</para>
        /// </summary>
        private static void ReportWorldNoise(string noiseKind, Vector3 position, PlayerControllerB causedBy)
        {
            EnvironmentalNoise.Report(
                noiseKind,
                position.x,
                position.y,
                position.z,
                causedBy != null
                    ? causedBy.actualClientId
                    : EnvironmentalNoiseEvent.UnknownPlayerClientId);
        }

        private void OnBatteryRestoredLocal(bool usedApparatus)
        {
            _batteryStation?.ResetBatteryAudio("restore");
            // A restore ends this peer's outage effects, so the departure leaves the station as it is.
            _outageEmergencyApplied = false;
            EnsureBatteryAudioClips();
            if (usedApparatus)
                _batteryStation?.ShowDockedRestoreVisual();
            if (TryGetBatterySocketPosition(out Vector3 socket))
                PlayWorldOneShot(_batteryDockClip, socket, 0.9f, 30f);
            else
                PlayShipAudibleOneShot(_batteryDockClip, 0.9f);
        }

        /// <summary>
        /// Whether a living player carries a restore item, which the power-failure objective reads as the
        /// part recovered and answers with an install step. A free-repair outage has no install
        /// step (the socket offers the repair whatever is carried), so it reports false for the whole
        /// outage; the flag is set with the break on the host and arrives with it in the client snapshot.
        /// </summary>
        internal bool IsAnyPlayerHoldingRestoreItem()
        {
            if (BatteryFreeRepairAvailable)
                return false;

            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null)
                return false;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player == null || !player.isPlayerControlled || player.isPlayerDead)
                    continue;
                if (IsCarryingRestoreItem(player))
                    return true;
            }

            return false;
        }

        private static bool IsApparatusObject(GrabbableObject item)
        {
            if (item == null)
                return false;

            if (item is LungProp)
                return true;

            string itemName = item.itemProperties != null ? item.itemProperties.itemName : item.name;
            if (string.IsNullOrWhiteSpace(itemName))
                return false;

            return itemName.IndexOf("apparatus", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("lung", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// The player a transport client id controls, through vanilla's ClientPlayerList map, with a
        /// controlled player of that actualClientId as the fallback. playerClientId is a slot index,
        /// not a transport id, so it is never matched: a request must resolve to its own sender.
        /// </summary>
        private static PlayerControllerB FindPlayerByClientId(ulong clientId)
        {
            StartOfRound sor = StartOfRound.Instance;
            PlayerControllerB[] players = sor != null ? sor.allPlayerScripts : null;
            if (players == null)
                return null;

            if (sor.ClientPlayerList != null
                && sor.ClientPlayerList.TryGetValue(clientId, out int slot)
                && slot >= 0 && slot < players.Length)
                return players[slot];

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player != null && player.isPlayerControlled && player.actualClientId == clientId)
                    return player;
            }

            return null;
        }

    }
}
