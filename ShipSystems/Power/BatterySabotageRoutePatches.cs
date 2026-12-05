using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// #1560: owner-side battery routes for the Eyeless Dog and the Baboon Hawk. The enemy's owner
    /// walks a battery target to the sabotage stand and holds it there; the station's shared contact
    /// pulse does the damage. Vanilla keeps the enemy while it is engaged (chasing, fighting, stunned,
    /// in a special animation), distracted by a nearby player or has no stand, and gets it back for
    /// good once the target clears.
    /// </summary>
    [HarmonyPatch]
    internal static class BatterySabotageRoutePatches
    {
        private const string DogKind = "Dog";
        private const string HawkKind = "Hawk";

        // MouthDogAI.Update: 0 roams and restarts roamPlanet, 1 is alerted with no search and
        // drops back to 0 once its suspicion decays to 1, 2 chases a heard noise, 3 lunges.
        private const int DogRoamingState = 0;
        private const int DogAlertedState = 1;
        private const int DogChaseState = BatterySabotageDirector.DogChaseState;
        private const int DogRouteSuspicion = 3;

        // BaboonBirdAI.DoAIInterval: 0 scouts, 1 returns to camp, 2 focuses a threat.
        private const int HawkScoutingState = 0;
        private const int HawkCampState = 1;
        private const int HawkThreatState = BatterySabotageDirector.HawkThreatState;
        // Vanilla hawk travel speeds are 9 to 12; 9 is its walk back to camp and toward a threat.
        private const float HawkTravelSpeed = 9f;

        // EnemyAI.Update forgets the applied destination every 15 s so the base interval resubmits it.
        private const float DestinationRefreshSeconds = 15f;
        // A routed hawk's agent heading further than this from the route destination gets it again.
        private const float DestinationToleranceSquared = .5f * .5f;

        private enum RouteMode
        {
            Idle,
            Routing,
            Released
        }

        private sealed class RouteState
        {
            internal RouteMode Mode;
            internal bool Stopped;
            internal bool PathRequested;
            internal bool HasAppliedDestination;
            internal Vector3 AppliedDestination;
            internal float RefreshDestinationAt;
            internal bool LoggedIncompletePath;
        }

        // Weak keys: an entry lives exactly as long as its enemy, so nothing needs culling.
        private static readonly ConditionalWeakTable<EnemyAI, RouteState> Routes = new ConditionalWeakTable<EnemyAI, RouteState>();
        private static bool _loggedDogFailure;
        private static bool _loggedHawkFailure;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MouthDogAI), "DoAIInterval")]
        private static bool DriveDogBatteryTarget(MouthDogAI __instance)
        {
            try
            {
                DriveDog(__instance);
            }
            catch (Exception ex)
            {
                if (!_loggedDogFailure)
                {
                    _loggedDogFailure = true;
                    ShipSystemsBootstrap.Log?.LogWarning($"[LGUShipSystems] Dog battery routing failed: {ex.Message}");
                }
            }

            // The dog's own interval is only the base destination apply and position sync, which
            // a route needs too; its state machine runs in Update.
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(BaboonBirdAI), "DoAIInterval")]
        private static bool DriveHawkBatteryTarget(BaboonBirdAI __instance)
        {
            try
            {
                return !DriveHawk(__instance);
            }
            catch (Exception ex)
            {
                if (!_loggedHawkFailure)
                {
                    _loggedHawkFailure = true;
                    ShipSystemsBootstrap.Log?.LogWarning($"[LGUShipSystems] Hawk battery routing failed: {ex.Message}");
                }

                return true;
            }
        }

        private static void DriveDog(MouthDogAI dog)
        {
            if (dog == null)
                return;

            RouteState route = GetRouteForTarget(dog, DogKind);
            if (route == null)
                return;

            string hold = GetDogEngagement(dog) ?? (IsDistracted(dog) ? "player distraction" : null);
            Vector3 stand = Vector3.zero;
            bool isStand = false;
            if (hold == null && !BatterySabotageDirector.TryGetBatteryDestination(dog, out stand, out isStand))
                hold = "no battery stand";
            if (hold != null)
            {
                SoftRelease(dog, route, DogKind, hold);
                return;
            }

            BeginRoute(dog, route, DogKind);

            // Alerted is the one calm state without a roaming search to overwrite the destination.
            if (dog.currentBehaviourStateIndex == DogRoamingState)
                dog.SwitchToBehaviourState(DogAlertedState);
            if (dog.roamPlanet != null && dog.roamPlanet.inProgress)
                dog.StopSearch(dog.roamPlanet);

            // Keep the alerted decay off 1 (the drop back to roaming) but never calm the dog:
            // a noise can still raise it into a chase, which hands the dog to vanilla.
            if (dog.suspicionLevel < DogRouteSuspicion)
                dog.suspicionLevel = DogRouteSuspicion;

            dog.SetDestinationToPosition(stand, checkForPath: false);
            float distance = Vector3.Distance(dog.transform.position, stand);
            HoldAtStand(dog, route, DogKind, distance, GetStopRadius(dog, stand, distance, isStand));

            // Vanilla's base interval runs next and submits the destination to the agent.
            route.PathRequested = true;
        }

        /// <returns>True when the route drove this interval, so vanilla's interval must not run.</returns>
        private static bool DriveHawk(BaboonBirdAI hawk)
        {
            if (hawk == null)
                return false;

            RouteState route = GetRouteForTarget(hawk, HawkKind);
            if (route == null)
                return false;

            string hold = GetHawkEngagement(hawk) ?? (IsDistracted(hawk) ? "player distraction" : null);
            Vector3 stand = Vector3.zero;
            bool isStand = false;
            if (hold == null && !BatterySabotageDirector.TryGetBatteryDestination(hawk, out stand, out isStand))
                hold = "no battery stand";
            if (hold != null)
            {
                SoftRelease(hawk, route, HawkKind, hold);
                return false;
            }

            BeginRoute(hawk, route, HawkKind);

            if (hawk.currentBehaviourStateIndex == HawkCampState)
                hawk.SwitchToBehaviourState(HawkScoutingState);
            if (hawk.scoutingSearchRoutine != null && hawk.scoutingSearchRoutine.inProgress)
                hawk.StopSearch(hawk.scoutingSearchRoutine);
            StandHawkUp(hawk);

            // Vanilla's interval is skipped from here, base included: apply the destination, the
            // travel speed and the position sync it would have.
            hawk.SetDestinationToPosition(stand, checkForPath: false);
            float distance = Vector3.Distance(hawk.transform.position, stand);
            float stopRadius = GetStopRadius(hawk, stand, distance, isStand);
            ApplyHawkDestination(hawk, route, distance > stopRadius);
            bool arrived = HoldAtStand(hawk, route, HawkKind, distance, stopRadius);
            if (!arrived && IsAgentUsable(hawk.agent))
                hawk.agent.speed = HawkTravelSpeed;

            route.PathRequested = true;
            hawk.SyncPositionToClients();
            return true;
        }

        /// <summary>
        /// The hand-back gates shared by both routes: only the owner routes, and only a living,
        /// outdoor battery target. When one fails, a routed enemy goes back to vanilla and the
        /// result is null.
        /// </summary>
        private static RouteState GetRouteForTarget(EnemyAI enemy, string kind)
        {
            string reason = !enemy.IsOwner ? "not owner"
                : enemy.isEnemyDead ? "dead"
                : !enemy.isOutside ? "not outside"
                : !BatterySabotageDirector.IsBatteryTargetActive(enemy) ? "target cleared"
                : null;
            if (reason == null)
                return GetOrCreateRoute(enemy);

            if (Routes.TryGetValue(enemy, out RouteState route))
                HandBack(enemy, route, kind, reason);
            return null;
        }

        private static string GetDogEngagement(MouthDogAI dog)
        {
            if (dog.currentBehaviourStateIndex >= DogChaseState)
                return "chasing";
            if (dog.inSpecialAnimation)
                return "special animation";
            if (dog.stunNormalizedTimer > 0f)
                return "stunned";
            return null;
        }

        private static string GetHawkEngagement(BaboonBirdAI hawk)
        {
            if (hawk.currentBehaviourStateIndex == HawkThreatState)
                return "focusing a threat";
            if (hawk.inSpecialAnimation)
                return "special animation";
            if (hawk.stunNormalizedTimer > 0f)
                return "stunned";
            return null;
        }

        /// <summary>
        /// The Masked driver's distraction rule: a visible player within the distraction range holds
        /// the route until it walks past the resume distance.
        /// </summary>
        private static bool IsDistracted(EnemyAI enemy)
        {
            if (!BatterySabotageDirector.TryGetInterruptTarget(enemy, out PlayerControllerB player))
                return false;
            if (!BatterySabotageDirector.ShouldReleaseInterrupt(enemy, player))
                return true;

            BatterySabotageDirector.ClearInterrupt(enemy);
            return false;
        }

        /// <summary>
        /// Vanilla's scouting get-up (state 0 of the hawk's interval), so a hawk resting at camp
        /// does not slide to the battery seated.
        /// </summary>
        private static void StandHawkUp(BaboonBirdAI hawk)
        {
            Animator animator = hawk.creatureAnimator;
            if (animator == null || !animator.GetBool("sit"))
                return;

            hawk.EnemyGetUpServerRpc();
            animator.SetBool("sit", false);
        }

        /// <summary>
        /// The base interval's destination apply: submit a changed destination, plus vanilla's 15 s refresh.
        /// The applied cache is not trusted on its own: this owner-only prefix never runs while another peer
        /// owns the hawk (EnemyAI.cs:1735-1753), and vanilla disables a non-owner's agent
        /// (EnemyAI.cs:2298-2301), so a reacquired hawk can hold the cache with no path. An agent with no path
        /// and none pending short of the stand, or one heading elsewhere, gets the destination again.
        /// </summary>
        private static void ApplyHawkDestination(BaboonBirdAI hawk, RouteState route, bool outsideArrival)
        {
            NavMeshAgent agent = hawk.agent;
            if (!IsAgentUsable(agent))
                return;

            Vector3 destination = hawk.destination;
            float now = Time.realtimeSinceStartup;
            bool agentLostDestination = (outsideArrival && !agent.hasPath && !agent.pathPending) ||
                (agent.destination - destination).sqrMagnitude > DestinationToleranceSquared;
            if (route.HasAppliedDestination && route.AppliedDestination == destination &&
                now < route.RefreshDestinationAt && !agentLostDestination)
                return;
            if (!agent.SetDestination(destination))
                return;

            route.HasAppliedDestination = true;
            route.AppliedDestination = destination;
            route.RefreshDestinationAt = now + DestinationRefreshSeconds;
        }

        /// <summary>
        /// The Masked driver's arrival radii: the stand's own radius, or the shared radius when another enemy
        /// stands nearer the stand or the destination is an entrance route point.
        /// </summary>
        private static float GetStopRadius(EnemyAI enemy, Vector3 stand, float distance, bool isStand) =>
            isStand && !IsAnotherEnemyNearer(enemy, stand, distance)
                ? BatteryExteriorPlacement.StandArrivalRadius
                : BatteryExteriorPlacement.SharedStandArrivalRadius;

        /// <summary>
        /// Stops the agent within <paramref name="stopRadius"/> of the stand, and logs once per enemy when
        /// its agent has no complete path there.
        /// </summary>
        /// <returns>True when the enemy is within the arrival radius.</returns>
        private static bool HoldAtStand(EnemyAI enemy, RouteState route, string kind, float distance, float stopRadius)
        {
            NavMeshAgent agent = enemy.agent;
            if (!IsAgentUsable(agent))
                return false;

            bool arrived = distance <= stopRadius;
            agent.isStopped = arrived;
            route.Stopped = arrived;

            if (!arrived && route.PathRequested && !route.LoggedIncompletePath &&
                !agent.pathPending && agent.pathStatus != NavMeshPathStatus.PathComplete)
            {
                route.LoggedIncompletePath = true;
                ShipSystemsBootstrap.Log?.LogInfo(
                    $"[LGUShipSystems.BatterySabotage] {kind} {enemy.GetInstanceID()} has no complete path to the battery stand " +
                    $"(pathStatus={agent.pathStatus}, agentTypeID={agent.agentTypeID}, distance={distance:0.##}); it stops where its path ends.");
            }

            return arrived;
        }

        /// <summary>Whether a live enemy other than <paramref name="enemy"/> stands nearer <paramref name="stand"/> than <paramref name="distance"/>.</summary>
        private static bool IsAnotherEnemyNearer(EnemyAI enemy, Vector3 stand, float distance)
        {
            RoundManager round = RoundManager.Instance;
            List<EnemyAI> enemies = round != null ? round.SpawnedEnemies : null;
            if (enemies == null)
                return false;

            float distanceSquared = distance * distance;
            for (int i = 0; i < enemies.Count; i++)
            {
                EnemyAI other = enemies[i];
                if (other == null || ReferenceEquals(other, enemy) || other.isEnemyDead)
                    continue;
                if ((other.transform.position - stand).sqrMagnitude < distanceSquared)
                    return true;
            }

            return false;
        }

        private static void BeginRoute(EnemyAI enemy, RouteState route, string kind)
        {
            if (route.Mode == RouteMode.Routing)
                return;

            route.Mode = RouteMode.Routing;
            route.PathRequested = false;
            route.HasAppliedDestination = false;
            LogRoute(enemy, kind, "started", "walking to the stand");
        }

        /// <summary>Gives a battery target back to vanilla for as long as it stays engaged, distracted or without a stand.</summary>
        private static void SoftRelease(EnemyAI enemy, RouteState route, string kind, string reason)
        {
            ReleaseAgent(enemy, route);
            if (route.Mode == RouteMode.Released)
                return;

            route.Mode = RouteMode.Released;
            LogRoute(enemy, kind, "released to vanilla", reason);
        }

        /// <summary>
        /// Gives an enemy that stopped being a routable battery target back to vanilla. Its state
        /// machine stays where it is: an alerted dog decays back to roaming, a hawk resumes scouting.
        /// </summary>
        private static void HandBack(EnemyAI enemy, RouteState route, string kind, string reason)
        {
            ReleaseAgent(enemy, route);
            if (route.Mode == RouteMode.Idle)
                return;

            route.Mode = RouteMode.Idle;
            LogRoute(enemy, kind, "handed back to vanilla", reason);
        }

        /// <summary>Restarts an agent this route stopped on the stand; retried while the agent cannot take it.</summary>
        private static void ReleaseAgent(EnemyAI enemy, RouteState route)
        {
            if (!route.Stopped || !IsAgentUsable(enemy.agent))
                return;

            enemy.agent.isStopped = false;
            route.Stopped = false;
        }

        private static bool IsAgentUsable(NavMeshAgent agent) => agent != null && agent.enabled && agent.isOnNavMesh;

        private static RouteState GetOrCreateRoute(EnemyAI enemy)
        {
            if (!Routes.TryGetValue(enemy, out RouteState route))
            {
                route = new RouteState();
                Routes.Add(enemy, route);
            }

            return route;
        }

        private static void LogRoute(EnemyAI enemy, string kind, string transition, string reason)
        {
            if (ShipSystemsBootstrap.VerboseLogging?.Value == true)
                ShipSystemsBootstrap.Log?.LogInfo($"[LGUShipSystems] {kind} {enemy.GetInstanceID()} battery route {transition} ({reason}).");
        }
    }
}
