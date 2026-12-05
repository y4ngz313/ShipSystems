using UnityEngine;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// Saboteur contact: whether an enemy at the socket can land a hit, the host nudge toward the
    /// stand, and the swing each peer plays on a damage pulse. A partial of its own so a regression
    /// fixture can compile the real contact rules against stubs.
    /// </summary>
    internal sealed partial class ExternalBatteryStation
    {
        // #1560: every hit on the contact line, reused, so ship-owned colliders can be skipped.
        private static readonly RaycastHit[] s_contactHits = new RaycastHit[16];

        /// <summary>
        /// Reach plus an unobstructed line from the enemy's swing height to the socket. Battery
        /// targets and configured nearby attackers take the same line check (#1560): a wall
        /// between an enemy and the socket means no damage. The enemy's own body, the station and
        /// every ship-owned collider (<see cref="ShipOwnedColliders.IsShipOwned"/>: the hull of
        /// every layout, ship furniture, selection colliders) never block; any other collider on
        /// the line does, even behind one of those. A line that fills the hit buffer counts as
        /// blocked, so a dropped hit can never allow a swing.
        /// </summary>
        private bool IsEnemyAbleToHitBattery(EnemyAI enemy)
        {
            if (enemy == null || _root == null)
                return false;

            // Contact range: swings must land on the battery, not from metres
            // away. The configured radius only governs the approach.
            float configuredRadius = ShipSystemsBootstrap.BatterySabotageRadius?.Value ?? 4.2f;
            float hitRange = Mathf.Clamp(configuredRadius * 0.65f, 2.4f, 3.2f);
            Vector3 attackOrigin = enemy.transform.position + Vector3.up * 1.35f;
            Vector3 socket = _socketWorldPosition;
            if (Vector3.Distance(attackOrigin, socket) > hitRange)
                return false;

            int mask = StartOfRound.Instance != null
                ? StartOfRound.Instance.collidersAndRoomMaskAndDefault
                : Physics.DefaultRaycastLayers;

            try
            {
                if (!Physics.Linecast(attackOrigin, socket, mask, QueryTriggerInteraction.Ignore)) return true;

                Vector3 line = socket - attackOrigin;
                float length = line.magnitude;
                Vector3 direction = length > 0f ? line * (1f / length) : Vector3.zero;
                int count = Physics.RaycastNonAlloc(attackOrigin, direction, s_contactHits, length, mask, QueryTriggerInteraction.Ignore);
                // A full buffer may have dropped a blocker: fail closed, never a false allow.
                if (count >= s_contactHits.Length) return false;

                // RaycastNonAlloc results are unsorted, and any hit that is not skipped blocks
                // wherever it lies on the segment, so no sort is needed.
                for (int i = 0; i < count; i++)
                {
                    Collider hitCollider = s_contactHits[i].collider;
                    if (hitCollider == null) continue;

                    Transform hitTransform = hitCollider.transform;
                    bool skipped = IsDescendantOf(hitTransform, enemy.transform)
                        || IsDescendantOf(hitTransform, _root.transform)
                        || ShipOwnedColliders.IsShipOwned(hitCollider, _buildParent);
                    if (skipped) continue;

                    return false;
                }
            }
            catch
            {
                return true;
            }

            return true;
        }

        private void TryNudgeEnemyToBattery(EnemyAI enemy)
        {
            if (enemy == null || enemy.agent == null) return;

            // #1560: the Dog's and the Hawk's owner routes walk them to the stand
            // (BatterySabotageRoutePatches); a host destination write would hijack a vanilla chase.
            if (enemy is MouthDogAI || enemy is BaboonBirdAI) return;

            try
            {
                enemy.SetDestinationToPosition(_sabotageWorldPosition, checkForPath: false);
            }
            catch
            {
                // Enemy subclasses can veto movement during special states.
            }
        }

        internal void PlayLocalSaboteurSwing(Vector3 socketPosition)
        {
            RoundManager round = RoundManager.Instance;
            if (round == null || round.SpawnedEnemies == null)
                return;

            for (int i = 0; i < round.SpawnedEnemies.Count; i++)
            {
                EnemyAI enemy = round.SpawnedEnemies[i];
                if (enemy is BaboonBirdAI hawk)
                {
                    PlayLocalHawkSwing(hawk, socketPosition);
                    continue;
                }

                if (!(enemy is MaskedPlayerEnemy masked) || masked.isEnemyDead)
                    continue;
                if (Vector3.Distance(masked.transform.position, socketPosition) > 6.5f)
                    continue;

                try
                {
                    masked.transform.LookAt(new Vector3(socketPosition.x, masked.transform.position.y, socketPosition.z));
                    masked.transform.eulerAngles = new Vector3(0f, masked.transform.eulerAngles.y, 0f);
                    Animator animator = masked.creatureAnimator != null
                        ? masked.creatureAnimator
                        : masked.GetComponentInChildren<Animator>();
                    animator?.SetTrigger("HitEnemy");
                }
                catch
                {
                    // Masked mid-state-change can skip one swing pulse.
                }
            }
        }

        /// <summary>
        /// #1560: a Baboon Hawk on the battery strikes it with the trigger vanilla plays when it
        /// hits a player (<c>BaboonBirdAI.OnCollideWithPlayer</c>), within the Masked swing radius.
        /// Only a battery target whose contact is not suspended swings
        /// (<see cref="BatterySabotageDirector.IsContactSuspended"/>: stunned, in a special animation,
        /// focusing a threat or distracted), so a hawk merely passing the ship does not.
        /// The Eyeless Dog has no targetless attack (its lunge travels 17 m), so it only stands.
        /// </summary>
        private static void PlayLocalHawkSwing(BaboonBirdAI hawk, Vector3 socketPosition)
        {
            if (hawk.isEnemyDead || Vector3.Distance(hawk.transform.position, socketPosition) > 6.5f)
                return;
            if (!BatterySabotageDirector.IsBatteryTargetActive(hawk) || BatterySabotageDirector.IsContactSuspended(hawk))
                return;

            try
            {
                hawk.transform.LookAt(new Vector3(socketPosition.x, hawk.transform.position.y, socketPosition.z));
                hawk.transform.eulerAngles = new Vector3(0f, hawk.transform.eulerAngles.y, 0f);
                Animator animator = hawk.creatureAnimator;
                if (animator == null)
                    return;

                animator.ResetTrigger("Hit");
                animator.SetTrigger("Hit");
            }
            catch
            {
                // A hawk mid-state-change can skip one swing pulse.
            }
        }

        private static bool IsDescendantOf(Transform child, Transform parent)
        {
            Transform current = child;
            while (current != null)
            {
                if (current == parent)
                    return true;

                current = current.parent;
            }

            return false;
        }
    }
}
