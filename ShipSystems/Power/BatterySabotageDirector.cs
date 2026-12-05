using System;
using System.Collections.Generic;
using System.Text;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core.Compat;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal static class BatterySabotageDirector
    {
        private const int MaskedIdleState = 0;
        private const int MaskedChaseState = 1;
        private const float EntranceTeleportDistance = 1.25f;
        private const float AmbientRollInterval = 1.5f;
        private const float HandBackShipInterestDelay = 30f;
        private const int HandBackPathAttempts = 4;
        // EnemyAI.destination still holds the drive's battery point within this squared distance (0.1 m).
        private const float BatteryDestinationMatchSquared = .01f;
        // A client owner asks the host to force or clear a target at most this often per enemy and direction.
        private const float TargetRequestInterval = 1f;
        // Vanilla states that pause a battery target's contact (IsContactSuspended); the owner routes
        // hand the enemy back to vanilla on the same states. MouthDogAI.Update: 2 chases a heard noise and
        // 3 lunges (MouthDogAI.cs:288-349). BaboonBirdAI.DoAIInterval: 2 focuses a threat.
        internal const int DogChaseState = 2;
        internal const int HawkThreatState = 2;

        /// <summary>
        /// The most battery targets the server holds at once, so one replicated snapshot always
        /// carries the whole set. Equal to <c>ShipSystemsController.MaxReplicatedBatteryTargets</c>
        /// (<c>ShipSystemsController.Networking.cs</c>), the snapshot's wire cap; change both together.
        /// </summary>
        internal const int MaxBatteryTargets = 64;

        private sealed class SabotageState
        {
            internal EnemyAI Enemy;
            internal bool Rolled;
            internal bool TargetBattery;
            internal bool MaskedMovementHeld;
            // The owner prefix stopped this Masked's agent on the stand; every route out of the drive restarts it.
            internal bool AgentStoppedByDirector;
            // The battery point the owner prefix last stored in EnemyAI.destination, dropped when the drive ends.
            internal Vector3 BatteryDestination;
            internal bool HasBatteryDestination;
            internal bool LoggedUnavailable;
            internal PlayerControllerB InterruptTarget;
            internal bool HandBackPending;
            internal float SuppressShipInterestUntil;
            internal bool LoggedHandBack;
            internal float NextForceRequestAt;
            internal float NextClearRequestAt;
            // The owner's one-shot after-break lines (LogWatchedMaskedEvents), re-armed by WatchMasked.
            internal bool DiagnosticsWatched;
            internal bool BrokenWhenWatched;
            internal bool LoggedAfterRestore;
            internal bool LoggedEnteredShipRoom;
            internal bool LoggedSharesShipRoom;
        }

        private static readonly Dictionary<int, SabotageState> States = new Dictionary<int, SabotageState>();
        private static float _nextAmbientRollAt;
        private static Vector3[] _handBackNodes = Array.Empty<Vector3>();
        // Reused by CleanupDeadEnemies, so a cull allocates nothing once it has grown.
        private static readonly List<int> DeadStateKeys = new List<int>();
        // Class-name classification per concrete enemy type; Type.Name is read once per type.
        private static readonly Dictionary<Type, BatterySaboteurKind> TypeKinds = new Dictionary<Type, BatterySaboteurKind>();
        // Client: the host-replicated targets (NetworkObjectIds). Swapped with the incoming buffer on apply.
        private static HashSet<ulong> _replicatedTargets = new HashSet<ulong>();
        private static HashSet<ulong> _incomingTargets = new HashSet<ulong>();
        private static int _targetVersion;
        private static bool _loggedTargetCap;

        /// <summary>
        /// Moves with every battery-target change. The server's controller resends the replicated
        /// set whenever it differs from the version it last sent to every client.
        /// </summary>
        internal static int TargetVersion => _targetVersion;

        internal static bool HasActiveBatterySabotage
        {
            get
            {
                ShipSystemsController controller = ShipSystemsController.Instance;
                if (controller == null || !controller.TryGetBatterySabotagePosition(out Vector3 batteryPosition))
                    return false;

                foreach (SabotageState state in States.Values)
                {
                    if (state?.Enemy == null || state.Enemy.isEnemyDead ||
                        !state.TargetBattery || state.InterruptTarget != null)
                        continue;
                    if (IsEnemySabotagingAtBattery(state.Enemy, batteryPosition, out _))
                        return true;
                }

                // Target rolls are server-owned, but enemy transforms are
                // already network-synchronised. Clients can therefore surface
                // the same pre-critical warning without another message by
                // treating a live saboteur physically inside the attack radius
                // as an active battery threat.
                List<EnemyAI> enemies = RoundManager.Instance?.SpawnedEnemies;
                float radius = Mathf.Max(
                    0.1f,
                    ShipSystemsBootstrap.BatterySabotageRadius?.Value ?? 4.2f);
                float radiusSquared = radius * radius;
                if (enemies != null)
                {
                    for (int i = 0; i < enemies.Count; i++)
                    {
                        EnemyAI enemy = enemies[i];
                        if ((IsSaboteurType(enemy) || IsAdditionalAttacker(enemy)) &&
                            (enemy.transform.position - batteryPosition).sqrMagnitude <= radiusSquared)
                            return true;
                    }
                }
                return false;
            }
        }

        internal static void TickServer()
        {
            if (!NetworkRole.IsListeningServer() || Time.realtimeSinceStartup < _nextAmbientRollAt)
                return;
            _nextAmbientRollAt = Time.realtimeSinceStartup + AmbientRollInterval;

            CleanupDeadEnemies();
            if (!CanHoldBatteryTargets(ShipSystemsController.Instance))
            {
                // A battery that cannot be sabotaged, or already broke this round, holds no
                // target on any peer; the emptied set reaches the clients on the controller's next slow tick.
                if (HasAnyBatteryTarget())
                {
                    ClearAllBatteryTargets();
                    ShipSystemsController.LogVerbose("Ship battery unavailable; cleared every battery target.");
                }
                return;
            }

            // A pending stand search keeps the targets it has but defers new rolls.
            if (!IsBatteryAvailable())
                return;

            RoundManager round = RoundManager.Instance;
            List<EnemyAI> enemies = round != null ? round.SpawnedEnemies : null;
            if (enemies == null)
                return;

            bool doorClosedPressure = IsPlayerHidingBehindClosedShipDoor();
            float retargetChance01 = Mathf.Clamp01((ShipSystemsBootstrap.BatteryDoorClosedRetargetChancePercent?.Value ?? 0.35f) / 100f);
            for (int i = 0; i < enemies.Count; i++)
            {
                EnemyAI enemy = enemies[i];
                if (!IsSaboteurType(enemy))
                    continue;

                SabotageState state = GetOrCreateState(enemy);
                if (!state.Rolled)
                {
                    TryRollBatteryTarget(enemy);
                    continue;
                }

                // Players hiding in the ship with the door closed slowly tempt
                // saboteurs that originally ignored the battery.
                if (doorClosedPressure &&
                    !state.TargetBattery &&
                    retargetChance01 > 0f &&
                    UnityEngine.Random.value < retargetChance01 &&
                    TryAddTarget(state))
                {
                    state.InterruptTarget = null;
                    ShipSystemsController.LogVerbose($"{GetEnemyName(enemy)} re-rolled onto the ship battery (door-closed pressure).");
                }
            }
        }

        internal static bool IsPlayerHidingBehindClosedShipDoor()
        {
            StartOfRound sor = StartOfRound.Instance;
            return sor != null && sor.hangarDoorsClosed && IsAnyPlayerInShipRoom(sor);
        }

        private static bool IsAnyPlayerInShipRoom(StartOfRound sor)
        {
            if (sor.allPlayerScripts == null)
                return false;

            for (int i = 0; i < sor.allPlayerScripts.Length; i++)
            {
                PlayerControllerB player = sor.allPlayerScripts[i];
                if (player != null && player.isPlayerControlled && !player.isPlayerDead && player.isInHangarShipRoom)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Server: rolls <paramref name="enemy"/>'s battery-target die once per arming; a round reset re-arms
        /// it, a battery restore does not. A client never rolls: it answers with the host-replicated target.
        /// </summary>
        internal static bool TryRollBatteryTarget(EnemyAI enemy)
        {
            if (!NetworkRole.IsListeningServer())
                return IsBatteryTargetActive(enemy);

            if (!IsSaboteurType(enemy))
                return false;

            SabotageState state = GetOrCreateState(enemy);
            if (state.Rolled)
                return IsBatteryTargetActive(enemy);

            if (!IsBatteryAvailable())
            {
                if (!state.LoggedUnavailable)
                {
                    state.LoggedUnavailable = true;
                    ShipSystemsController.LogVerbose($"{GetEnemyName(enemy)} battery sabotage roll deferred; ship battery is not ready.");
                }

                return false;
            }

            state.Rolled = true;
            float chance01 = Mathf.Clamp01((ShipSystemsBootstrap.BatterySabotageTargetChancePercent?.Value ?? 25f) / 100f);
            if (IsPlayerHidingBehindClosedShipDoor())
                chance01 = Mathf.Clamp01(chance01 * Mathf.Max(1f, ShipSystemsBootstrap.BatteryDoorClosedTargetChanceMultiplier?.Value ?? 2f));
            if (UnityEngine.Random.value < chance01)
                TryAddTarget(state);
            else
                SetTargetBattery(state, false);

            ShipSystemsBootstrap.Log?.LogInfo($"[LGUShipSystems.BatterySabotage] {GetEnemyName(enemy)} id={enemy.GetInstanceID()} chose {(state.TargetBattery ? "battery" : "normal targeting")} (chance={chance01 * 100f:0.##}%).");

            return state.TargetBattery;
        }

        /// <summary>
        /// Server: targets <paramref name="enemy"/> without a roll (Bundy's blocked-ship siege, the noise trigger,
        /// a client owner's request), refused for a new target at <see cref="MaxBatteryTargets"/>. On a client the
        /// owner sends the host a throttled request instead and gets the replicated target back.
        /// </summary>
        internal static bool TryForceBatteryTarget(EnemyAI enemy)
        {
            if (!IsSaboteurType(enemy))
                return false;

            if (!NetworkRole.IsListeningServer())
            {
                if (IsBatteryTargetActive(enemy))
                    return true;

                RequestServerTarget(enemy, target: true);
                return false;
            }

            SabotageState state = GetOrCreateState(enemy);
            if (!IsBatteryAvailable())
            {
                if (!state.LoggedUnavailable)
                {
                    state.LoggedUnavailable = true;
                    ShipSystemsController.LogVerbose($"{GetEnemyName(enemy)} forced battery sabotage deferred; ship battery is not ready.");
                }

                return false;
            }

            if (!TryAddTarget(state))
                return false;

            state.Rolled = true;
            state.InterruptTarget = null;
            ShipSystemsController.LogVerbose($"{GetEnemyName(enemy)} forced ship battery sabotage target.");
            return true;
        }

        /// <summary>
        /// Whether <paramref name="enemy"/> is targeting the battery. The server reads its own targets; a client
        /// reads the host-replicated set. Either side drops the target while its battery cannot hold
        /// one, handing a Masked back to vanilla when the battery broke, already broke this round or ship
        /// systems were disabled, and restarting an agent the owner prefix stopped on the stand.
        /// </summary>
        internal static bool IsBatteryTargetActive(EnemyAI enemy)
        {
            if (enemy == null || enemy.isEnemyDead)
                return false;

            SabotageState state;
            if (NetworkRole.IsListeningServer())
            {
                state = GetState(enemy);
                if (state == null || !state.TargetBattery)
                    return false;
            }
            else
            {
                if (!_replicatedTargets.Contains(enemy.NetworkObjectId))
                    return false;
                state = GetOrCreateState(enemy);
            }

            ShipSystemsController controller = ShipSystemsController.Instance;
            if (!CanHoldBatteryTargets(controller))
            {
                if (controller != null &&
                    (controller.BatteryBroken || !controller.SystemsEnabled || controller.BatteryBreakSpentThisRound))
                    MarkHandBackPending(state);
                SetTargetBattery(state, false);
                state.InterruptTarget = null;
                ReleaseAgentStop(state);
                return false;
            }

            // A client marks what it routes, so the enemy leaving the replicated set hands it back.
            AcquireTarget(state);
            return true;
        }

        internal static bool IsBatteryInterruptActive(EnemyAI enemy)
        {
            SabotageState state = GetState(enemy);
            return state != null && state.InterruptTarget != null;
        }

        internal static bool TryGetBatteryDestination(EnemyAI enemy, out Vector3 destination)
        {
            return TryGetBatteryDestination(enemy, out destination, out _);
        }

        /// <summary>
        /// The battery target's next destination: an entrance-crossing route point while the enemy is still
        /// inside, else the sabotage stand. <paramref name="isSabotageStand"/> is true only for the stand.
        /// </summary>
        internal static bool TryGetBatteryDestination(EnemyAI enemy, out Vector3 destination, out bool isSabotageStand)
        {
            destination = Vector3.zero;
            isSabotageStand = false;
            if (!IsBatteryTargetActive(enemy))
                return false;

            ShipSystemsController controller = ShipSystemsController.Instance;
            if (controller == null || controller.IsBatterySabotageSearchPending)
                return false;

            if (TryRouteAcrossMainEntrance(enemy, out destination))
                return true;

            isSabotageStand = controller.TryGetBatterySabotagePosition(out destination);
            return isSabotageStand;
        }

        internal static bool TryGetInterruptTarget(EnemyAI enemy, out PlayerControllerB player)
        {
            player = null;
            if (!IsBatteryTargetActive(enemy))
                return false;

            SabotageState state = GetState(enemy);
            if (state == null)
                return false;

            if (IsInterruptTargetValid(enemy, state.InterruptTarget))
            {
                player = state.InterruptTarget;
                return true;
            }

            state.InterruptTarget = null;
            player = FindInterruptPlayer(enemy);
            if (player == null)
                return false;

            state.InterruptTarget = player;
            ShipSystemsController.LogVerbose($"{GetEnemyName(enemy)} battery sabotage interrupted by {PlayerLabel(player)}.");
            return true;
        }

        internal static bool ShouldReleaseInterrupt(EnemyAI enemy, PlayerControllerB player)
        {
            if (enemy == null || player == null || player.isPlayerDead)
                return true;

            if (!enemy.PlayerIsTargetable(player, cannotBeInShip: false, overrideInsideFactoryCheck: false, checkForMineshaftStartTile: false))
                return true;

            float releaseDistance = Mathf.Max(
                GetInterruptRange(enemy),
                ShipSystemsBootstrap.BatterySabotageReleaseDistance?.Value ?? 15f);
            return Vector3.Distance(enemy.transform.position, player.transform.position) >= releaseDistance;
        }

        internal static void ClearInterrupt(EnemyAI enemy)
        {
            SabotageState state = GetState(enemy);
            if (state == null)
                return;

            state.InterruptTarget = null;
        }

        internal static bool IsEnemySabotagingAtBattery(EnemyAI enemy, Vector3 batteryPosition, out float distance)
        {
            distance = float.PositiveInfinity;
            if (IsAdditionalAttacker(enemy) && IsBatteryAvailable())
            {
                distance = Vector3.Distance(enemy.transform.position, batteryPosition);
                return distance <= Mathf.Max(.1f, ShipSystemsBootstrap.BatterySabotageRadius?.Value ?? 4.2f);
            }
            if (!IsBatteryTargetActive(enemy))
                return false;

            distance = Vector3.Distance(enemy.transform.position, batteryPosition);
            if (distance > Mathf.Max(0.1f, ShipSystemsBootstrap.BatterySabotageRadius?.Value ?? 4.2f))
                return false;

            // Judged only inside the approach radius, so its line-of-sight work never runs for the rest.
            return !IsContactSuspended(enemy);
        }

        /// <summary>
        /// Whether a battery target's contact is paused. It keeps its target and resumes the battery
        /// once the pause ends: stunned, in a special animation, a Dog chasing or lunging
        /// (<see cref="DogChaseState"/>), a Hawk focusing a threat (<see cref="HawkThreatState"/>), or distracted
        /// by a player. The server applies the drivers' distraction rule (interrupt range, resume distance)
        /// itself to an enemy a client owns, so damage never waits on that client's route state; for its own
        /// enemies, and on a client, the owning driver's interrupt (kept with the same rule) answers.
        /// </summary>
        internal static bool IsContactSuspended(EnemyAI enemy)
        {
            if (enemy == null || enemy.stunNormalizedTimer > 0f || enemy.inSpecialAnimation)
                return true;

            BatterySaboteurKind kind = GetSaboteurKind(enemy);
            if ((kind == BatterySaboteurKind.Dog && enemy.currentBehaviourStateIndex >= DogChaseState) ||
                (kind == BatterySaboteurKind.Hawk && enemy.currentBehaviourStateIndex == HawkThreatState))
                return true;

            if (!NetworkRole.IsListeningServer() || enemy.IsOwner)
                return IsBatteryInterruptActive(enemy);

            // The drivers' semantics: a held distraction suspends; one past the resume distance is cleared.
            if (!TryGetInterruptTarget(enemy, out PlayerControllerB player))
                return false;
            if (!ShouldReleaseInterrupt(enemy, player))
                return true;

            ClearInterrupt(enemy);
            return false;
        }

        internal static void HoldMaskedMovement(MaskedPlayerEnemy masked)
        {
            SabotageState state = GetState(masked);
            if (state == null)
                return;

            state.MaskedMovementHeld = true;
            if (masked.searchForPlayers != null && masked.searchForPlayers.inProgress)
                masked.StopSearch(masked.searchForPlayers);
            masked.moveTowardsDestination = false;
            masked.movingTowardsTargetPlayer = false;
            if (masked.agent != null && masked.agent.enabled && masked.agent.isOnNavMesh)
                masked.agent.ResetPath();
        }

        /// <summary>
        /// Owner prefix, driving: ends a held pause (the battery point just stored reopened movement) and records
        /// that point, so the drive's end can tell it from a destination vanilla chose since.
        /// </summary>
        internal static void RecordMaskedBatteryDestination(MaskedPlayerEnemy masked)
        {
            SabotageState state = GetState(masked);
            if (state == null)
                return;

            ReleaseMaskedMovementHold(state, masked);
            state.BatteryDestination = masked.destination;
            state.HasBatteryDestination = true;
        }

        /// <summary>Owner prefix, driving: stops <paramref name="masked"/> on the stand or walks it on, recording a stop as the director's.</summary>
        internal static void SetMaskedStandStop(MaskedPlayerEnemy masked, bool stopped)
        {
            masked.agent.isStopped = stopped;
            SabotageState state = GetState(masked);
            if (state != null)
                state.AgentStoppedByDirector = stopped;
        }

        /// <summary>
        /// Owner prefix, on every interval it does not drive the battery: nothing the drive applied
        /// outlives it, whatever ended it (hand-back, player interrupt, cleared or dropped target). Restarts an
        /// agent it stopped on the stand, ends a held pause and replaces a battery point still stored as the
        /// destination with the Masked's own position, so vanilla's base interval cannot resubmit the battery
        /// path. The movement gate stays open: a chase vanilla starts next (SetMovingTowardsTargetPlayer never
        /// opens it) still moves. A chase already running keeps its destination.
        /// </summary>
        internal static void ReleaseMaskedBatteryDrive(MaskedPlayerEnemy masked)
        {
            SabotageState state = GetState(masked);
            if (state == null)
                return;

            ReleaseAgentStop(state);
            ReleaseMaskedMovementHold(state, masked);
            if (!state.HasBatteryDestination)
                return;

            state.HasBatteryDestination = false;
            if (!masked.IsOwner || masked.isEnemyDead || masked.movingTowardsTargetPlayer ||
                (masked.destination - state.BatteryDestination).sqrMagnitude >= BatteryDestinationMatchSquared)
                return;

            // The held-pause release's neutral seed: stand here, gate open, until vanilla picks the next destination.
            masked.SetDestinationToPosition(masked.transform.position, checkForPath: false);
        }

        /// <summary>
        /// Restarts an agent the owner prefix stopped on the stand (<see cref="SetMaskedStandStop"/>); vanilla never
        /// touches a Masked's <c>isStopped</c>, so a stop left behind would freeze it for good. Retried while the
        /// agent cannot take it, like the Dog and Hawk routes' release.
        /// </summary>
        private static void ReleaseAgentStop(SabotageState state)
        {
            if (!state.AgentStoppedByDirector)
                return;

            NavMeshAgent agent = state.Enemy != null ? state.Enemy.agent : null;
            if (agent == null || !agent.enabled || !agent.isOnNavMesh)
                return;

            agent.isStopped = false;
            state.AgentStoppedByDirector = false;
        }

        /// <summary>A target dropped owner-side: the stand stop and a held pause end with it.</summary>
        private static void ReleaseDroppedTarget(SabotageState state)
        {
            ReleaseAgentStop(state);
            if (state.Enemy is MaskedPlayerEnemy masked)
                ReleaseMaskedMovementHold(state, masked);
        }

        private static void ReleaseMaskedMovementHold(SabotageState state, MaskedPlayerEnemy masked)
        {
            if (!state.MaskedMovementHeld)
                return;

            state.MaskedMovementHeld = false;
            if (!masked.IsOwner || masked.isEnemyDead || masked.moveTowardsDestination)
                return;

            // SetMovingTowardsTargetPlayer alone does not reopen vanilla's movement gate.
            // Seed a fresh chase destination, or stay here until vanilla chooses its next one;
            // never reopen the gate with the invalidated battery destination still stored.
            PlayerControllerB player = masked.movingTowardsTargetPlayer ? masked.targetPlayer : null;
            if (player != null && !player.isPlayerDead)
            {
                masked.SetDestinationToPosition(player.transform.position, checkForPath: false);
                masked.SetMovingTowardsTargetPlayer(player);
            }
            else
            {
                masked.SetDestinationToPosition(masked.transform.position, checkForPath: false);
            }

            // ResetPath leaves vanilla's prevDestination cache intact. Even an unchanged
            // chase or current-position anchor needs its path submitted again after a hold.
            if (masked.agent != null && masked.agent.enabled && masked.agent.isOnNavMesh)
                masked.agent.SetDestination(masked.destination);
        }

        /// <summary>
        /// Server: drops <paramref name="enemy"/>'s battery target. On a client the owner asks the host to drop
        /// it (throttled); the replicated set then clears it here.
        /// </summary>
        internal static void ClearBatteryTarget(EnemyAI enemy)
        {
            if (!NetworkRole.IsListeningServer())
            {
                if (enemy != null && _replicatedTargets.Contains(enemy.NetworkObjectId))
                    RequestServerTarget(enemy, target: false);
                return;
            }

            SabotageState state = GetState(enemy);
            if (state == null)
                return;

            SetTargetBattery(state, false);
            state.InterruptTarget = null;
            ReleaseDroppedTarget(state);
        }

        /// <summary>
        /// Drops every target. With <paramref name="handBackToVanilla"/> each targeted Masked is handed back, and a
        /// broken battery (the server's break and ambient clear) also arms the after-break lines for every living
        /// Masked, one that never targeted the battery included. Without it the pending hand-backs,
        /// their ship-interest suppression and the after-break watch are forgotten.
        /// </summary>
        internal static void ClearAllBatteryTargets(bool handBackToVanilla = true)
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            bool watchEveryMasked = handBackToVanilla && controller != null && controller.BatteryBroken;
            foreach (SabotageState state in States.Values)
            {
                if (handBackToVanilla)
                {
                    MarkHandBackPending(state);
                    if (watchEveryMasked && state.Enemy != null && !state.Enemy.isEnemyDead && state.Enemy is MaskedPlayerEnemy)
                        WatchMasked(state);
                }
                else
                {
                    state.HandBackPending = false;
                    state.SuppressShipInterestUntil = 0f;
                    state.LoggedHandBack = false;
                    state.DiagnosticsWatched = false;
                }
                SetTargetBattery(state, false);
                state.InterruptTarget = null;
                ReleaseDroppedTarget(state);
            }
        }

        private static void MarkHandBackPending(SabotageState state)
        {
            if (!state.TargetBattery || !(state.Enemy is MaskedPlayerEnemy))
                return;

            state.HandBackPending = true;
            state.SuppressShipInterestUntil = Time.realtimeSinceStartup + HandBackShipInterestDelay;
            WatchMasked(state);
        }

        /// <summary>
        /// (Re)arms the owner's one-shot after-break lines for a Masked handed back or alive at a break,
        /// noting whether the battery was broken then (the restore line needs that).
        /// </summary>
        private static void WatchMasked(SabotageState state)
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            state.DiagnosticsWatched = true;
            state.BrokenWhenWatched = controller != null && controller.BatteryBroken;
            state.LoggedAfterRestore = false;
            state.LoggedEnteredShipRoom = false;
            state.LoggedSharesShipRoom = false;
        }

        internal static bool TryHandBackMaskedToVanilla(MaskedPlayerEnemy masked)
        {
            if (masked == null || !masked.IsOwner || masked.isEnemyDead)
                return false;

            SabotageState state = GetState(masked);
            if (state == null)
                return false;

            if (state.DiagnosticsWatched)
                LogWatchedMaskedEvents(masked, state);
            if (Time.realtimeSinceStartup < state.SuppressShipInterestUntil)
                masked.interestInShipCooldown = 0f;
            if (!state.HandBackPending || !masked.isOutside)
                return false;
            if (masked.agent == null || !masked.agent.enabled || !masked.agent.isOnNavMesh)
                return true;

            masked.agent.isStopped = false;
            state.AgentStoppedByDirector = false;
            // Never redirect a vanilla chase. Finish the roaming hand-back if
            // that chase ends outdoors; its ship-interest deadline is unchanged.
            if (masked.currentBehaviourStateIndex == MaskedChaseState)
                return true;

            StartOfRound sor = StartOfRound.Instance;
            RoundManager round = RoundManager.Instance;
            if (sor == null || sor.elevatorTransform == null || round == null)
                return true;

            if (masked.currentBehaviourStateIndex != MaskedIdleState)
                masked.SwitchToBehaviourState(MaskedIdleState);
            masked.interestInShipCooldown = 0f;
            masked.targetPlayer = null;
            masked.movingTowardsTargetPlayer = false;
            masked.moveTowardsDestination = false;
            masked.agent.ResetPath();
            // Vanilla state 2's pair; a stare at a player must not outlive the hand-back on any peer.
            if (masked.stareAtTransform != null)
            {
                masked.stareAtTransform = null;
                masked.StopLookingAtTransformServerRpc();
            }

            GameObject[] nodes = round.outsideAINodes;
            int count = 0;
            if (nodes != null)
            {
                if (_handBackNodes.Length < nodes.Length)
                    Array.Resize(ref _handBackNodes, nodes.Length);
                for (int i = 0; i < nodes.Length; i++)
                {
                    if (nodes[i] != null)
                        _handBackNodes[count++] = nodes[i].transform.position;
                }
            }

            Vector3 ship = sor.elevatorTransform.position;
            Vector3 searchStart = masked.transform.position;
            // Stand here with the movement gate open, as vanilla would; an accepted node replaces this.
            // With none, the battery point never stays the destination and a chase vanilla starts still moves.
            masked.SetDestinationToPosition(searchStart, checkForPath: false);
            for (int attempt = 0; attempt < HandBackPathAttempts && count > 0; attempt++)
            {
                int index = BatteryExteriorPlacement.ChooseHandBackNode(_handBackNodes, count, ship, masked.transform.position);
                Vector3 candidate = _handBackNodes[index];
                _handBackNodes[index] = _handBackNodes[--count];
                if (masked.SetDestinationToPosition(candidate, checkForPath: true))
                {
                    searchStart = candidate;
                    break;
                }
            }

            // No reachable outside node: still release the stopped agent and
            // let vanilla search locally rather than retain the battery path.
            masked.StartSearch(searchStart, masked.searchForPlayers);
            state.HandBackPending = false;
            if (!state.LoggedHandBack)
            {
                state.LoggedHandBack = true;
                float shipDistance = Mathf.Sqrt(BatteryExteriorPlacement.HorizontalDistanceSquared(searchStart, ship));
                // Logged after the reset, so it shows what vanilla inherits.
                LogMaskedDiagnostic(masked, state,
                    $"handed back to vanilla AI: node={searchStart}, shipDistance={shipDistance:0.##};");
            }
            return true;
        }

        /// <summary>
        /// Owner AI interval of a watched Masked: one line each when the battery is restored, when it
        /// first stands in the ship room and when it first shares that room with a player, so a playtest log
        /// tells whether this code, Debug Tools mob-ignore, closed hangar doors or vanilla sight decided what it
        /// did. The watch ends once every line that can still fire has fired.
        /// </summary>
        private static void LogWatchedMaskedEvents(MaskedPlayerEnemy masked, SabotageState state)
        {
            if (state.BrokenWhenWatched && !state.LoggedAfterRestore)
            {
                ShipSystemsController controller = ShipSystemsController.Instance;
                if (controller != null && controller.SystemsEnabled && !controller.BatteryBroken)
                {
                    state.LoggedAfterRestore = true;
                    LogMaskedDiagnostic(masked, state, "after battery restore:");
                }
            }

            if ((!state.LoggedEnteredShipRoom || !state.LoggedSharesShipRoom) && IsInShipInnerRoom(masked.transform.position))
            {
                if (!state.LoggedEnteredShipRoom)
                {
                    state.LoggedEnteredShipRoom = true;
                    LogMaskedDiagnostic(masked, state, "entered the ship room after the battery broke:");
                }

                if (!state.LoggedSharesShipRoom && IsAnyPlayerInShipRoom(StartOfRound.Instance))
                {
                    state.LoggedSharesShipRoom = true;
                    LogMaskedDiagnostic(masked, state, "shares the ship room with a player:");
                }
            }

            if ((state.LoggedAfterRestore || !state.BrokenWhenWatched) && state.LoggedEnteredShipRoom && state.LoggedSharesShipRoom)
                state.DiagnosticsWatched = false;
        }

        /// <summary>Whether <paramref name="position"/> is inside the raw ship room bounds; a missing or zero-size room contains nothing.</summary>
        private static bool IsInShipInnerRoom(Vector3 position)
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.shipInnerRoomBounds == null)
                return false;

            Bounds bounds = sor.shipInnerRoomBounds.bounds;
            return bounds.size.x > 0f && bounds.size.y > 0f && bounds.size.z > 0f && bounds.Contains(position);
        }

        /// <summary>
        /// One owner-side line, <c>Masked &lt;id&gt; &lt;lead&gt; &lt;Masked state&gt;; &lt;player views&gt;</c>.
        /// Only a one-shot event formats it, and a formatting failure never reaches the AI interval.
        /// </summary>
        private static void LogMaskedDiagnostic(MaskedPlayerEnemy masked, SabotageState state, string lead)
        {
            try
            {
                ShipSystemsBootstrap.Log?.LogInfo(
                    $"[LGUShipSystems.BatterySabotage] Masked {masked.GetInstanceID()} {lead} {DescribeMasked(masked, state)}; {DescribePlayerViews(masked)}");
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log?.LogWarning(
                    $"[LGUShipSystems.BatterySabotage] Masked {masked.GetInstanceID()} {lead} diagnostics failed: {ex.Message}");
            }
        }

        /// <summary>The Masked's AI state an after-break line carries, read at log time.</summary>
        private static string DescribeMasked(MaskedPlayerEnemy masked, SabotageState state)
        {
            NavMeshAgent agent = masked.agent;
            string stopped = agent != null && agent.enabled && agent.isOnNavMesh ? agent.isStopped.ToString() : "n/a";
            string target = masked.targetPlayer != null ? masked.targetPlayer.playerClientId.ToString() : "none";
            string stare = masked.stareAtTransform != null ? masked.stareAtTransform.name : "none";
            float suppressedFor = Mathf.Max(0f, state.SuppressShipInterestUntil - Time.realtimeSinceStartup);
            string destToStand = "n/a";
            string focusToStand = "n/a";
            ShipSystemsController controller = ShipSystemsController.Instance;
            if (controller != null && controller.TryGetBatterySabotagePosition(out Vector3 stand))
            {
                destToStand = Vector3.Distance(masked.destination, stand).ToString("0.##");
                focusToStand = Vector3.Distance(masked.focusOnPosition, stand).ToString("0.##");
            }

            return $"id={masked.GetInstanceID()} state={masked.currentBehaviourStateIndex} pos={masked.transform.position} " +
                   $"dest={masked.destination} moveToDest={masked.moveTowardsDestination} target={target} " +
                   $"movingToTarget={masked.movingTowardsTargetPlayer} stopped={stopped} stare={stare} " +
                   $"lookTimer={masked.lookAtPositionTimer:0.##} headPitch={masked.verticalLookAngle:0.#} crouch={masked.crouching} " +
                   $"insideShip={masked.isInsidePlayerShip} outside={masked.isOutside} interest={masked.interestInShipCooldown:0.#} " +
                   $"prefixDrives={state.TargetBattery} handBackPending={state.HandBackPending} " +
                   $"interestSuppressedFor={suppressedFor:0.#} destToStand={destToStand} focusToStand={focusToStand}";
        }

        /// <summary>
        /// The hangar doors and, per controlled living player, what vanilla targeting sees: with the
        /// doors closed an outside enemy targets only a player whose ship-room flag matches its own
        /// <c>isInsidePlayerShip</c>. Debug Tools mob-ignore is host state, so a client prints n/a.
        /// </summary>
        private static string DescribePlayerViews(MaskedPlayerEnemy masked)
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null)
                return "doorsClosed=n/a";

            StringBuilder text = new StringBuilder("doorsClosed=").Append(sor.hangarDoorsClosed);
            PlayerControllerB[] players = sor.allPlayerScripts;
            if (players == null)
                return text.ToString();

            bool server = NetworkRole.IsListeningServer();
            Vector3 position = masked.transform.position;
            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player == null || !player.isPlayerControlled || player.isPlayerDead)
                    continue;

                text.Append(" p").Append(player.playerClientId)
                    .Append("(inShipRoom=").Append(player.isInHangarShipRoom)
                    .Append(" dist=").Append(Vector3.Distance(position, player.transform.position).ToString("0.#"))
                    .Append(" targetable=").Append(masked.PlayerIsTargetable(player))
                    .Append(" mobIgnored=").Append(server ? MobIgnoreBridge.IsIgnored(player).ToString() : "n/a")
                    .Append(')');
            }

            return text.ToString();
        }

        /// <summary>
        /// Drops every entry whose enemy is gone or dead; a targeted entry's removal moves
        /// <see cref="TargetVersion"/>. Allocation-free once <see cref="DeadStateKeys"/> has grown to the
        /// largest cull.
        /// </summary>
        internal static void CleanupDeadEnemies()
        {
            if (States.Count == 0)
                return;

            DeadStateKeys.Clear();
            foreach (KeyValuePair<int, SabotageState> pair in States)
            {
                SabotageState state = pair.Value;
                if (state.Enemy != null && !state.Enemy.isEnemyDead)
                    continue;

                SetTargetBattery(state, false);
                DeadStateKeys.Add(pair.Key);
            }

            for (int i = 0; i < DeadStateKeys.Count; i++)
                States.Remove(DeadStateKeys[i]);
            DeadStateKeys.Clear();
        }

        /// <summary>
        /// A round boundary (controller run-state reset, the ship leaving the moon). Clears every
        /// target, re-arms every roll, forgets the replicated set and the after-break watch, and drops entries
        /// whose enemy is gone.
        /// </summary>
        internal static void OnRoundReset(bool handBackToVanilla = true)
        {
            ClearAllBatteryTargets(handBackToVanilla);
            // A hand-back marked just above (the ship leaving a broken battery) watches nothing past the round.
            foreach (SabotageState state in States.Values)
                state.DiagnosticsWatched = false;
            int rearmed = RearmRolls();
            _replicatedTargets.Clear();
            CleanupDeadEnemies();
            ShipSystemsController.LogVerbose($"Battery targets reset for the round; re-armed {rearmed} battery target roll(s).");
        }

        private static int RearmRolls()
        {
            int rearmed = 0;
            foreach (SabotageState state in States.Values)
            {
                if (state.Rolled)
                    rearmed++;
                state.Rolled = false;
                state.LoggedUnavailable = false;
            }
            return rearmed;
        }

        /// <summary>
        /// Server: the replicated target set, every living targeted enemy's <c>NetworkObjectId</c>,
        /// into <paramref name="into"/> (cleared first). Empty on a client and while the battery cannot hold
        /// targets.
        /// </summary>
        internal static void CollectReplicatedTargets(List<ulong> into)
        {
            into.Clear();
            if (!NetworkRole.IsListeningServer() || !CanHoldBatteryTargets(ShipSystemsController.Instance))
                return;

            foreach (SabotageState state in States.Values)
            {
                EnemyAI enemy = state.Enemy;
                if (state.TargetBattery && enemy != null && !enemy.isEnemyDead)
                    into.Add(enemy.NetworkObjectId);
            }
        }

        /// <summary>
        /// Client: replaces the host-replicated target set with <paramref name="ids"/>. An enemy this
        /// peer was routing that is no longer listed loses its target and, if Masked, is handed back to
        /// vanilla exactly as a server clear would. Ignored on the server, whose own targets are the truth.
        /// </summary>
        internal static void ApplyReplicatedTargets(List<ulong> ids)
        {
            if (NetworkRole.IsListeningServer())
                return;

            _incomingTargets.Clear();
            if (ids != null)
            {
                for (int i = 0; i < ids.Count; i++)
                    _incomingTargets.Add(ids[i]);
            }

            bool changed = _incomingTargets.Count != _replicatedTargets.Count;
            if (!changed)
            {
                foreach (ulong id in _incomingTargets)
                {
                    if (!_replicatedTargets.Contains(id))
                    {
                        changed = true;
                        break;
                    }
                }
            }

            HashSet<ulong> previous = _replicatedTargets;
            _replicatedTargets = _incomingTargets;
            _incomingTargets = previous;
            _incomingTargets.Clear();
            ReleaseUnlistedTargets();
            // Clients run no server tick, so the apply is where their dead entries are culled.
            CleanupDeadEnemies();
            if (changed)
                ShipSystemsController.LogVerbose($"Battery targets replicated from the host: {_replicatedTargets.Count} target(s).");
        }

        /// <summary>
        /// Client: forgets the host-replicated set (session end); targets this peer was routing are
        /// released as if the host had cleared them. On the server only the unused set is emptied.
        /// </summary>
        internal static void ClearReplicatedTargets()
        {
            _replicatedTargets.Clear();
            if (!NetworkRole.IsListeningServer())
                ReleaseUnlistedTargets();
        }

        private static void ReleaseUnlistedTargets()
        {
            foreach (SabotageState state in States.Values)
            {
                EnemyAI enemy = state.Enemy;
                if (!state.TargetBattery || enemy == null || _replicatedTargets.Contains(enemy.NetworkObjectId))
                    continue;

                MarkHandBackPending(state);
                SetTargetBattery(state, false);
                state.InterruptTarget = null;
                ReleaseDroppedTarget(state);
            }
        }

        /// <summary>
        /// Server: a client's battery-target request. Honoured only from the enemy's current owner, for
        /// a living built-in saboteur. A force needs a battery that takes a new target, then runs the server
        /// force (which <see cref="MaxBatteryTargets"/> can still refuse); a clear only drops a target, so it is
        /// honoured in any battery state, a same-round restore included. Returns whether it was honoured.
        /// </summary>
        internal static bool HandleTargetRequest(ulong senderClientId, ulong networkObjectId, bool target)
        {
            if (!NetworkRole.IsListeningServer())
                return false;

            EnemyAI enemy = FindSpawnedEnemy(networkObjectId);
            string rejection = null;
            if (enemy == null)
                rejection = "no such spawned enemy";
            else if (enemy.OwnerClientId != senderClientId)
                rejection = "sender does not own the enemy";
            else if (!IsSaboteurType(enemy))
                rejection = "not a living battery saboteur";
            else if (target && !IsBatteryAvailable())
                rejection = "ship battery unavailable";

            string action = target ? "force" : "clear";
            if (rejection != null)
            {
                if (IsVerbose)
                    ShipSystemsController.LogVerbose($"Battery target {action} request from client {senderClientId} for enemy {networkObjectId} rejected: {rejection}.");
                return false;
            }

            bool honoured = true;
            if (target)
                honoured = TryForceBatteryTarget(enemy);
            else
                ClearBatteryTarget(enemy);
            if (IsVerbose)
                ShipSystemsController.LogVerbose($"Battery target {action} request from client {senderClientId} for {GetEnemyName(enemy)} {networkObjectId} {(honoured ? "accepted" : "refused at the target cap")}.");
            return honoured;
        }

        /// <summary>
        /// Client owner: asks the host to force (<paramref name="target"/> true) or clear the battery target, at
        /// most once per <see cref="TargetRequestInterval"/> per enemy and direction. Only the owner asks,
        /// because the host honours nobody else.
        /// </summary>
        private static void RequestServerTarget(EnemyAI enemy, bool target)
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            if (enemy == null || !enemy.IsOwner || controller == null)
                return;

            SabotageState state = GetOrCreateState(enemy);
            float now = Time.realtimeSinceStartup;
            if (now < (target ? state.NextForceRequestAt : state.NextClearRequestAt))
                return;
            if (target)
                state.NextForceRequestAt = now + TargetRequestInterval;
            else
                state.NextClearRequestAt = now + TargetRequestInterval;

            controller.SendBatteryTargetRequest(enemy.NetworkObjectId, target);
            if (IsVerbose)
                ShipSystemsController.LogVerbose($"{GetEnemyName(enemy)} battery target {(target ? "force" : "clear")} requested from the host.");
        }

        private static EnemyAI FindSpawnedEnemy(ulong networkObjectId)
        {
            RoundManager round = RoundManager.Instance;
            List<EnemyAI> enemies = round != null ? round.SpawnedEnemies : null;
            if (enemies == null)
                return null;

            for (int i = 0; i < enemies.Count; i++)
            {
                EnemyAI enemy = enemies[i];
                if (enemy != null && enemy.NetworkObjectId == networkObjectId)
                    return enemy;
            }
            return null;
        }

        private static bool TryRouteAcrossMainEntrance(EnemyAI enemy, out Vector3 destination)
        {
            destination = Vector3.zero;
            if (enemy == null || enemy.isOutside)
                return false;

            destination = RoundManager.FindMainEntrancePosition(getTeleportPosition: true, enemy.isOutside);
            if (Vector3.Distance(enemy.transform.position, destination) > EntranceTeleportDistance)
                return true;

            Vector3 exitPosition = RoundManager.FindMainEntrancePosition(getTeleportPosition: true, !enemy.isOutside);
            if (enemy is MaskedPlayerEnemy masked && masked.IsOwner)
            {
                masked.TeleportMaskedEnemyAndSync(exitPosition, !enemy.isOutside);
            }
            else
            {
                TeleportEnemyAcrossEntrance(enemy, exitPosition, !enemy.isOutside);
            }

            destination = exitPosition;
            return false;
        }

        private static void TeleportEnemyAcrossEntrance(EnemyAI enemy, Vector3 position, bool outside)
        {
            if (enemy == null)
                return;

            Vector3 navPosition = RoundManager.Instance != null
                ? RoundManager.Instance.GetNavMeshPosition(position)
                : position;

            if (enemy.agent != null && enemy.agent.enabled)
            {
                enemy.agent.enabled = false;
                enemy.transform.position = navPosition;
                enemy.agent.enabled = true;
                if (enemy.agent.isOnNavMesh)
                    enemy.agent.Warp(navPosition);
            }
            else
            {
                enemy.transform.position = navPosition;
            }

            enemy.serverPosition = navPosition;
            enemy.SetEnemyOutside(outside);
        }

        private static PlayerControllerB FindInterruptPlayer(EnemyAI enemy)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null || enemy == null)
                return null;

            PlayerControllerB closest = null;
            float closestDistance = Mathf.Max(0.5f, GetInterruptRange(enemy));
            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (!IsInterruptCandidate(enemy, player, closestDistance, out float distance))
                    continue;

                closest = player;
                closestDistance = distance;
            }

            return closest;
        }

        private static bool IsInterruptTargetValid(EnemyAI enemy, PlayerControllerB player)
        {
            return player != null && !ShouldReleaseInterrupt(enemy, player);
        }

        private static bool IsInterruptCandidate(EnemyAI enemy, PlayerControllerB player, float maxDistance, out float distance)
        {
            distance = float.PositiveInfinity;
            if (enemy == null || player == null || player.isPlayerDead)
                return false;

            // A player in the ship room distracts while the hangar doors are open. With the doors closed,
            // vanilla's same-side test keeps only players on the enemy's side of the door, so an enemy outside
            // ignores them and one that followed them in keeps them.
            if (!enemy.PlayerIsTargetable(player, cannotBeInShip: false, overrideInsideFactoryCheck: false, checkForMineshaftStartTile: false))
                return false;

            distance = Vector3.Distance(enemy.transform.position, player.transform.position);
            if (distance > maxDistance)
                return false;

            Vector3 lookPosition = player.gameplayCamera != null
                ? player.gameplayCamera.transform.position
                : player.transform.position + Vector3.up * 1.6f;

            int range = Mathf.CeilToInt(Mathf.Max(maxDistance + 2f, GetInterruptRange(enemy)));
            return enemy.CheckLineOfSightForPosition(lookPosition, 80f, range, 0f);
        }

        private static float GetInterruptRange(EnemyAI enemy)
        {
            float configured = Mathf.Max(0.5f, ShipSystemsBootstrap.BatterySabotageInterruptRange?.Value ?? 8f);
            string name = GetEnemyName(enemy);
            if (name.IndexOf("bundy", StringComparison.OrdinalIgnoreCase) >= 0)
                return Mathf.Min(configured, 5f);
            return configured;
        }

        /// <summary>
        /// Whether a new target can roll or be forced: sabotage is available, the stand is published and
        /// the battery has breaks left this landing, so a restore after its last break
        /// draws no attacker back.
        /// </summary>
        private static bool IsBatteryAvailable()
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            return controller != null &&
                   controller.IsBatterySabotageAvailable() &&
                   !controller.BatteryBreakSpentThisRound &&
                   controller.TryGetBatterySabotagePosition(out _);
        }

        /// <summary>
        /// Whether the battery can hold targets: sabotage is available, the stand is published or still being
        /// searched, and the battery has breaks left this landing, so a restore after its
        /// last break holds no target either. A target survives a pending search (the Masked holds still);
        /// rolls wait for <see cref="IsBatteryAvailable"/>. The latch is host state: a client reads it false
        /// and follows the host's emptied replicated set.
        /// </summary>
        private static bool CanHoldBatteryTargets(ShipSystemsController controller) =>
            controller != null && controller.IsBatterySabotageAvailable() && !controller.BatteryBreakSpentThisRound &&
            (controller.IsBatterySabotageSearchPending || controller.TryGetBatterySabotagePosition(out _));

        private static bool HasAnyBatteryTarget()
        {
            foreach (SabotageState state in States.Values)
            {
                if (state.TargetBattery)
                    return true;
            }
            return false;
        }

        /// <summary>Sets a target flag; a change moves <see cref="TargetVersion"/>.</summary>
        private static void SetTargetBattery(SabotageState state, bool target)
        {
            if (state.TargetBattery == target)
                return;

            state.TargetBattery = target;
            unchecked { _targetVersion++; }
        }

        /// <summary>
        /// Makes <paramref name="state"/> a battery target, the server's own (<see cref="TryAddTarget"/>) or a
        /// client's mirror of the host-replicated set. A hand-back still pending from an earlier drop is
        /// retired with its ship-interest suppression, so the enemy is driven exactly like a first-time target:
        /// the owner prefix does not leave it to vanilla before the interrupt check, so a vanilla chase is
        /// recorded as the interrupt and contact stays suspended through it. The driver's own route (state 0,
        /// which clears a vanilla stare on every peer, a fresh battery destination and stand stop) replaces
        /// what the hand-back would have reset. An existing target is left alone.
        /// </summary>
        private static void AcquireTarget(SabotageState state)
        {
            if (state.TargetBattery)
                return;

            state.HandBackPending = false;
            state.SuppressShipInterestUntil = 0f;
            SetTargetBattery(state, true);
        }

        /// <summary>
        /// Server: makes <paramref name="state"/> a battery target unless it would be one more than
        /// <see cref="MaxBatteryTargets"/>, so every target the server holds fits the replicated set.
        /// An existing target stays. The first refusal is logged once. Returns whether the enemy is a target.
        /// </summary>
        private static bool TryAddTarget(SabotageState state)
        {
            if (!state.TargetBattery && CountLivingTargets() >= MaxBatteryTargets)
            {
                if (!_loggedTargetCap)
                {
                    _loggedTargetCap = true;
                    ShipSystemsBootstrap.Log?.LogWarning(
                        $"[LGUShipSystems.BatterySabotage] {MaxBatteryTargets} battery targets held, the most one replicated set carries; further targets are refused until one clears.");
                }
                return false;
            }

            AcquireTarget(state);
            return true;
        }

        /// <summary>The targets <see cref="CollectReplicatedTargets"/> sends: living enemies with a battery target.</summary>
        private static int CountLivingTargets()
        {
            int count = 0;
            foreach (SabotageState state in States.Values)
            {
                EnemyAI enemy = state.Enemy;
                if (state.TargetBattery && enemy != null && !enemy.isEnemyDead)
                    count++;
            }
            return count;
        }

        private static SabotageState GetOrCreateState(EnemyAI enemy)
        {
            int key = enemy.GetInstanceID();
            if (!States.TryGetValue(key, out SabotageState state))
            {
                state = new SabotageState { Enemy = enemy };
                States[key] = state;
            }
            return state;
        }

        private static SabotageState GetState(EnemyAI enemy)
        {
            if (enemy == null)
                return null;

            States.TryGetValue(enemy.GetInstanceID(), out SabotageState state);
            return state;
        }

        /// <summary>
        /// True when the director has ever tracked <paramref name="enemy"/> (rolled, forced or
        /// deferred a battery target). Only saboteur types get an entry; the station's scan keeps
        /// such an enemy as a candidate whatever its name says.
        /// </summary>
        internal static bool HasSabotageState(EnemyAI enemy) => GetState(enemy) != null;

        private static bool IsAdditionalAttacker(EnemyAI enemy) => enemy != null && !enemy.isEnemyDead && enemy.stunNormalizedTimer <= 0f &&
            BatteryAttackerNames.Matches(ShipSystemsBootstrap.AdditionalBatteryAttackers?.Value, GetEnemyName(enemy), enemy.GetType().Name);

        private static bool IsSaboteurType(EnemyAI enemy) =>
            enemy != null && !enemy.isEnemyDead && GetSaboteurKind(enemy) != BatterySaboteurKind.None;

        /// <summary>
        /// Which built-in saboteur <paramref name="enemy"/> is: its class or any base class by
        /// <see cref="BatteryAttackerEligibility.ClassifyTypeName"/> (cached per type, so a call allocates
        /// nothing), else its display name by <see cref="BatteryAttackerEligibility.ClassifyEnemyName"/>.
        /// </summary>
        internal static BatterySaboteurKind GetSaboteurKind(EnemyAI enemy)
        {
            if (enemy == null)
                return BatterySaboteurKind.None;

            Type type = enemy.GetType();
            if (!TypeKinds.TryGetValue(type, out BatterySaboteurKind kind))
            {
                kind = BatterySaboteurKind.None;
                for (Type candidate = type;
                     candidate != null && candidate != typeof(EnemyAI) && kind == BatterySaboteurKind.None;
                     candidate = candidate.BaseType)
                {
                    kind = BatteryAttackerEligibility.ClassifyTypeName(candidate.Name);
                }
                TypeKinds[type] = kind;
            }

            return kind != BatterySaboteurKind.None
                ? kind
                : BatteryAttackerEligibility.ClassifyEnemyName(GetEnemyName(enemy));
        }

        private static string GetEnemyName(EnemyAI enemy)
        {
            if (enemy == null) return "enemy";
            if (enemy.enemyType != null && !string.IsNullOrWhiteSpace(enemy.enemyType.enemyName))
                return enemy.enemyType.enemyName;
            return enemy.name ?? "enemy";
        }

        private static string PlayerLabel(PlayerControllerB player)
        {
            if (player == null) return "<null>";
            return !string.IsNullOrWhiteSpace(player.playerUsername)
                ? player.playerUsername
                : $"player {player.playerClientId}";
        }

        private static bool IsVerbose => ShipSystemsBootstrap.VerboseLogging?.Value == true;
    }

    [HarmonyPatch]
    internal static class BatterySabotagePatches
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(MaskedPlayerEnemy), "DoAIInterval")]
        private static bool DriveMaskedBatteryTarget(MaskedPlayerEnemy __instance)
        {
            bool drivingBattery = false;
            try
            {
                drivingBattery = TryDriveMaskedBatteryTarget(__instance);
                // Suppressing DoAIInterval also suppresses its base, the owner's only steady-state position
                // sync (EnemyAI.cs:540-561,596); without it every other peer sees this Masked frozen.
                if (drivingBattery)
                    __instance.SyncPositionToClients();
                return !drivingBattery;
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] Masked battery routing failed: {ex.Message}");
                return true;
            }
            finally
            {
                // Nothing the drive applied outlives it (stand stop, held pause, battery destination).
                if (!drivingBattery)
                    BatterySabotageDirector.ReleaseMaskedBatteryDrive(__instance);
            }
        }

        private static bool TryDriveMaskedBatteryTarget(MaskedPlayerEnemy masked)
        {
            if (masked == null || !masked.IsOwner || masked.isEnemyDead)
                return false;

            bool targetingBattery = BatterySabotageDirector.IsBatteryTargetActive(masked);
            if (BatterySabotageDirector.TryHandBackMaskedToVanilla(masked))
                return false;

            // The server's ambient tick is the only roller; an untargeted Masked stays vanilla.
            if (!targetingBattery)
                return false;

            if (ShipSystemsController.Instance?.IsBatterySabotageSearchPending == true)
            {
                // Keep ownership of the disabled movement flags until a fresh route takes over.
                BatterySabotageDirector.HoldMaskedMovement(masked);
                return true;
            }

            if (BatterySabotageDirector.TryGetInterruptTarget(masked, out PlayerControllerB interruptPlayer))
            {
                if (BatterySabotageDirector.ShouldReleaseInterrupt(masked, interruptPlayer))
                {
                    BatterySabotageDirector.ClearInterrupt(masked);
                    masked.targetPlayer = null;
                    masked.movingTowardsTargetPlayer = false;
                }
                else
                {
                    masked.SetMovingTowardsTargetPlayer(interruptPlayer);
                    masked.SwitchToBehaviourState(1);
                    return false;
                }
            }

            if (!BatterySabotageDirector.TryGetBatteryDestination(masked, out Vector3 destination, out bool isSabotageStand))
                return false;

            if (masked.searchForPlayers != null && masked.searchForPlayers.inProgress)
                masked.StopSearch(masked.searchForPlayers);

            masked.targetPlayer = null;
            masked.movingTowardsTargetPlayer = false;
            masked.SwitchToBehaviourState(0);
            masked.SetDestinationToPosition(destination, checkForPath: false);
            BatterySabotageDirector.RecordMaskedBatteryDestination(masked);

            if (masked.agent != null && masked.agent.enabled && masked.agent.isOnNavMesh)
            {
                float distance = Vector3.Distance(masked.transform.position, destination);
                // Walk all the way onto the sabotage stand so the HitEnemy swing visibly
                // lands on the battery. Another Masked nearer the stand, or an entrance
                // route point, keeps the shared two-agent-radius stop.
                float stopRadius = isSabotageStand && !IsAnotherMaskedNearer(masked, destination, distance)
                    ? BatteryExteriorPlacement.StandArrivalRadius
                    : BatteryExteriorPlacement.SharedStandArrivalRadius;
                if (distance <= stopRadius)
                {
                    BatterySabotageDirector.SetMaskedStandStop(masked, stopped: true);
                    masked.agent.ResetPath();
                }
                else
                {
                    BatterySabotageDirector.SetMaskedStandStop(masked, stopped: false);
                    masked.agent.speed = distance > 12f ? 7.5f : 3.8f;
                    masked.agent.SetDestination(destination);
                }
            }

            return true;
        }

        /// <summary>Whether a live Masked other than <paramref name="masked"/> stands nearer <paramref name="destination"/> than <paramref name="distance"/>.</summary>
        private static bool IsAnotherMaskedNearer(MaskedPlayerEnemy masked, Vector3 destination, float distance)
        {
            RoundManager round = RoundManager.Instance;
            List<EnemyAI> enemies = round != null ? round.SpawnedEnemies : null;
            if (enemies == null)
                return false;

            float distanceSquared = distance * distance;
            for (int i = 0; i < enemies.Count; i++)
            {
                if (!(enemies[i] is MaskedPlayerEnemy other) || other == null || ReferenceEquals(other, masked) || other.isEnemyDead)
                    continue;
                if ((other.transform.position - destination).sqrMagnitude < distanceSquared)
                    return true;
            }
            return false;
        }
    }
}
