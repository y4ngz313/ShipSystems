using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Netcode;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// Run-state resets: the round reset every peer runs (Awake, the host disabling ship systems,
    /// disconnect), the ship leaving a moon, which ends a battery outage and removes every Spare
    /// Battery, and the crew-loss boundary, where every player dead or the crew
    /// fired returns the ship to healthy on the host and every client.
    /// </summary>
    internal sealed partial class ShipSystemsController
    {
        private enum CrewLossReason
        {
            AllPlayersDead,
            CrewFired
        }

        // The server's landed state on the previous slow tick, for the ship-leave boundary.
        private bool _batteryTargetsLandedLastTick;

        // Every peer: this peer applied an outage's emergency protocol, and neither a restore nor
        // a reset has cleared its station since. The host's healthy snapshot can reach a client before
        // that client's own ShipHasLeft, so the departure reads this as well as the mirror.
        private bool _outageEmergencyApplied;

        /// <summary>
        /// Server slow tick: the ship leaving the moon is a round boundary for battery targets.
        /// <c>StartOfRound.ShipLeave</c> clears <c>shipHasLanded</c> on every peer, for the lever and the
        /// automatic leave alike (StartOfRound.cs:2723,3010,3017-3018), so the landed falling edge clears
        /// every target with a hand-back and re-arms every roll. The break count keeps its own landed
        /// memory: a landing or a leave starts a fresh count, which ends the break latch, so
        /// the battery can break again on the next landing. A break also syncs the count itself, so one
        /// made before this tick sees the touchdown keeps counting.
        /// </summary>
        private void ServerTickBatteryTargetLifecycle()
        {
            bool landed = IsLandedOnMoon();
            SyncBatteryBreakCountWithLanding();
            if (_batteryTargetsLandedLastTick && !landed)
                BatterySabotageDirector.OnRoundReset();
            _batteryTargetsLandedLastTick = landed;
        }

        /// <summary>
        /// Every peer, from the <c>StartOfRound.ShipHasLeft</c> postfix, for survivors and a crew
        /// wipe alike. It is an animation event, so each peer runs it on its own frame. Leaving a moon
        /// ends a battery outage. The host first despawns every Spare Battery in the world, outage or
        /// not: SetShipReadyToLand saves every item in allItemsList, the spare included, so none may be
        /// left by then. It then returns an outage to a repaired battery at full power and broadcasts
        /// that once. A client clears its own failure effects and station, which the power snapshot does
        /// not carry; the host's snapshot stays authoritative. The round's battery targets and break
        /// count stay with the landed falling edge (<see cref="ServerTickBatteryTargetLifecycle"/>). A
        /// healthy ship with no spare has nothing to do, and a repeat finds nothing.
        /// </summary>
        internal void OnShipHasLeft()
        {
            bool server = NetworkRole.IsListeningServer();
            GrabbableObject[] items = GetRestoreItemCandidates(forceRefresh: true);
            RemoveSpareBatteriesFromBeltBags(items);
            int despawned = server ? DespawnEverySpareBattery(items) : 0;

            bool broken = _batteryBroken;
            bool online = _shipPowerOnline;
            bool objective = _restoreObjectiveActive;
            bool spare = _restoreUsesSpareBattery;
            bool outage = broken || !online || objective || spare;
            // A client may already hold the host's healthy snapshot, yet still carry the outage's
            // station residue.
            if (outage || _outageEmergencyApplied)
            {
                _power = GetPowerCapacity();
                ClearBatteryOutage();
                _batteryStation?.ResetStation();
            }

            if (!server)
                return;

            if (despawned > 0)
                ShipSystemsBootstrap.Log?.LogInfo(
                    $"[LGUShipSystems.SpareBattery] Ship left the moon: despawned {despawned} spare " +
                    (despawned == 1 ? "battery." : "batteries."));
            if (!outage)
                return;

            BroadcastPowerState();
            ShipSystemsBootstrap.Log?.LogInfo(
                "[LGUShipSystems.Battery] Ship left the moon: outage cleared, power restored to full " +
                $"(broken={broken} online={online} objective={objective} spare={spare})");
        }

        /// <summary>
        /// Host: despawns every spawned Spare Battery in <paramref name="items"/>, tracked or
        /// not, and returns how many it removed. A spare a player holds leaves only its own hotbar
        /// slot, through the docked-item consumption, so the holder keeps everything else. A spare an
        /// enemy carries is left to vanilla: the enemy keeps using its reference, and
        /// RoundManager.DespawnPropsAtEndOfRound removes every prop that no player holds and that is
        /// outside the ship room before the save. One removal that throws is logged and skipped, so
        /// the other spares and the outage clear after this still run.
        /// </summary>
        private int DespawnEverySpareBattery(GrabbableObject[] items)
        {
            int despawned = 0;
            for (int i = 0; i < items.Length; i++)
            {
                GrabbableObject item = items[i];
                if (!IsShipSystemsSpareBattery(item) || IsCarriedByEnemy(item))
                    continue;

                // The registry's prefab is never spawned.
                NetworkObject networkObject = item.NetworkObject;
                if (!IsSpawnedObjectAlive(networkObject))
                    continue;

                try
                {
                    PlayerControllerB holder = item.isHeld ? item.playerHeldBy : null;
                    if (holder == null)
                        networkObject.Despawn(true);
                    else if (!ConsumeRestoreItem(holder, item))
                        continue;
                    despawned++;
                }
                catch (Exception ex)
                {
                    if (LogGate.Once("ShipSystems.Battery.spareDespawnAtDeparture"))
                        ShipSystemsBootstrap.Log?.LogWarning(
                            "[LGUShipSystems.SpareBattery] Despawning a spare battery as the ship left the moon failed; it stays in the world and may be saved with the ship; " +
                            "turn on General > Verbose Logging for the detail.");
                    LogVerbose($"Could not despawn a spare battery as the ship left the moon: {ex.Message}");
                }
            }

            _spawnedSpareBatteryNetworkObject = null;
            _spareBatterySpawnedForEmergency = false;
            return despawned;
        }

        // This mod's Spare Battery only, by the Item the registry built for it. The name match
        // the socket uses (SpareBatteryItemRegistry.IsSpareBatteryObject) would also take another
        // mod's item named like a battery, which the departure must never destroy.
        private static bool IsShipSystemsSpareBattery(GrabbableObject item)
        {
            Item spare = SpareBatteryItemRegistry.ItemProperties;
            return item != null && spare != null && item.itemProperties == spare;
        }

        // An enemy's grab points the item's parentObject at the enemy, and not every enemy sets
        // isHeldByEnemy: the hoarding bug does not (HoarderBugAI.cs:924-945).
        private static bool IsCarriedByEnemy(GrabbableObject item)
        {
            return item.isHeldByEnemy ||
                   (item.parentObject != null && item.parentObject.GetComponentInParent<EnemyAI>() != null);
        }

        /// <summary>
        /// Every peer: takes each of this mod's Spare Batteries, and each entry Unity has
        /// already destroyed, out of every belt bag's list, whether the host's despawn reaches this
        /// peer before or after. Vanilla never prunes that list, so a despawned entry would keep its
        /// slot and break the server's BeltBagItem.OnDisable (BeltBagItem.cs:258-271).
        /// </summary>
        private static void RemoveSpareBatteriesFromBeltBags(GrabbableObject[] items)
        {
            for (int i = 0; i < items.Length; i++)
            {
                BeltBagItem bag = items[i] as BeltBagItem;
                if (bag == null || bag.objectsInBag == null)
                    continue;

                List<GrabbableObject> bagged = bag.objectsInBag;
                for (int j = bagged.Count - 1; j >= 0; j--)
                {
                    GrabbableObject entry = bagged[j];
                    if (entry == null || IsShipSystemsSpareBattery(entry))
                        bagged.RemoveAt(j);
                }
            }
        }

        /// <summary>
        /// Every peer, from the <c>StartOfRound.EndOfGameClientRpc</c> postfix. For survivors the
        /// outage already ended at <see cref="OnShipHasLeft"/>. The host runs the postfix twice (the
        /// RPC's send stage and its own execute stage) and Contracted re-invokes the RPC, so a repeat
        /// must find nothing to clear.
        /// </summary>
        internal void OnEndOfGame(bool allPlayersDead)
        {
            if (!allPlayersDead)
                return;

            ResetAfterCrewLoss(CrewLossReason.AllPlayersDead);
        }

        /// <summary>
        /// Every peer, from the <c>StartOfRound.EndPlayersFiredSequenceClientRpc</c> postfix: the
        /// first point after vanilla's firing cinematic stops writing the ship lights. Quota failure
        /// and the terminal's manual eject both end here. The host also refills the fuel tank to full
        /// (a new run starts with a full tank); clients get it through the fuel-state broadcast.
        /// </summary>
        internal void OnCrewFired()
        {
            if (NetworkRole.IsListeningServer())
                ResetFuelForQuota();

            ResetAfterCrewLoss(CrewLossReason.CrewFired);
        }

        private void ResetAfterCrewLoss(CrewLossReason reason)
        {
            if (!SystemsEnabled)
                return;

            ResetBatteryBreaksThisRound();
            // A crew loss ends the alarm on every peer, a healthy restored battery included.
            _batteryStation?.EndSabotageAlarm("crew-loss");

            bool broken = _batteryBroken;
            bool online = _shipPowerOnline;
            bool objective = _restoreObjectiveActive;
            bool spare = _restoreUsesSpareBattery;
            // A healthy ship has nothing to clear, so repeated postfixes are no-ops.
            if (!broken && online && !objective && !spare)
                return;

            // A client resets locally too: the power snapshot does not carry the station, alarm and
            // failure-effect residue. The host's healthy snapshot follows on the same reliable
            // channel and stays authoritative, as does its late-join snapshot.
            bool server = NetworkRole.IsListeningServer();
            if (server && _spawnedSpareBatteryNetworkObject != null)
                DespawnTrackedSpareBattery();
            ResetRunState(fullPower: true);
            if (!server)
                return;

            BroadcastPowerState();
            ShipSystemsBootstrap.Log?.LogInfo(
                $"[LGUShipSystems.Battery] {(reason == CrewLossReason.CrewFired ? "Crew fired" : "Crew lost")}: " +
                $"outage cleared (broken={broken} online={online} objective={objective} spare={spare}) -> healthy");
        }

        private void ResetRunState(bool fullPower, bool handBackToVanilla = false)
        {
            StopShipAudio();
            _batteryWarnings.Stop();
            _lastPlayerBatteryHit.Clear();
            ResetBatteryNoiseState();
            // A new round rebuilds the ship world, so nothing we applied last
            // round is still on screen: forget the change-guard caches first so
            // the ApplyEmergencyProtocol(false) in ClearBatteryOutage always re-applies once.
            _appliedPowerVisualOnline = null;
            _appliedEmergencyProtocolActive = null;
            _lastReceivedPowerOnline = null;
            _lastReceivedBatteryBroken = null;
            _nextPowerDeltaBroadcastAt = 0f;
            ResetBatteryBreaksThisRound();
            // The rebuilt world invalidates last round's item snapshot outright.
            InvalidateRestoreItemCandidates();
            _lastBatteryFeedbackAt = 0f;
            if (fullPower || _power <= 0f)
                _power = GetPowerCapacity();
            ClearBatteryOutage();
            BatterySabotageDirector.OnRoundReset(handBackToVanilla);
            _batteryStation?.ResetStation();
        }

        /// <summary>
        /// Ends the current outage on this peer: a working battery with no restore objective, spare
        /// mode or tracked spare, the failure sequences and the alarm animation stopped, and the
        /// emergency protocol released (off the moon that leaves the lever and the door buttons to
        /// vanilla). The run reset and the departure share it; neither the round's battery targets nor
        /// the break count are touched here.
        /// </summary>
        private void ClearBatteryOutage()
        {
            _batteryBroken = false;
            _shipPowerOnline = true;
            _restoreObjectiveActive = false;
            _restoreUsesSpareBattery = false;
            _restoreRecoveryActionableInOrbit = false;
            _spareBatterySpawnedForEmergency = false;
            _spawnedSpareBatteryNetworkObject = null;
            _nextRestoreItemFallbackCheckAt = 0f;
            _outageEmergencyApplied = false;
            ClearBatteryRecoveryOutageState();
            StopBatteryFailureSequences();
            SetShipAlarmAnimation(active: false);
            MarkPowerDisplayDirty();
            ApplyEmergencyProtocol(active: false);
        }
    }
}
