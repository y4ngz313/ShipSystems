using System;
using System.Collections.Generic;
using UnityEngine;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// Host-only saboteur tracking: who is at the socket this frame, the swing pulse, and the
    /// enemy scan that feeds both. A partial of its own so the damage regression fixture can
    /// compile the real tick against stubs.
    /// </summary>
    internal sealed partial class ExternalBatteryStation
    {
        private static readonly Func<EnemyAI, bool> IsLiveEnemy = enemy => enemy != null && !enemy.isEnemyDead;
        private static readonly Func<EnemyAI, bool> CouldEverReachBatteryFilter = CouldEverReachBattery;

        private readonly BatteryAttackerScan<EnemyAI> _attackerScan = new BatteryAttackerScan<EnemyAI>();
        // #1560 D36: an attacker at the socket keeps the host's alarm alive; only the host fills the list.
        // A grace-pending attacker (just left contact) counts too, so the 5 s quiet rule never runs in that second.
        private bool HasTrackedAttackers => _activeSaboteurs.Count > 0 || _contactGraceAttackers.Count > 0;

        private const float AttackerContactGraceSeconds = 1f;
        private readonly List<EnemyAI> _contactGraceAttackers = new List<EnemyAI>();
        private float _contactGraceUntil;

        internal static bool TryGetShipInnerRoomBounds(out Bounds bounds)
        {
            StartOfRound sor = StartOfRound.Instance;
            bounds = sor != null && sor.shipInnerRoomBounds != null ? sor.shipInnerRoomBounds.bounds : default;
            return bounds.size.x > 0f && bounds.size.y > 0f && bounds.size.z > 0f;
        }

        private void TickSabotage()
        {
            if (!_controller.IsSabotageEligible() || _controller.BatteryBroken || !_controller.ShipPowerOnline)
            {
                ResetSaboteurTracking();
                DecaySabotageHits();
                return;
            }

            FindSaboteurs(_currentSaboteurs);
            if (_currentSaboteurs.Count == 0)
            {
                TickWithoutContact();
                DecaySabotageHits();
                return;
            }

            ClearContactGrace(); // re-contact: the attacker came back inside the grace

            StopRemovedSaboteurAnimations(_currentSaboteurs);
            // The first swing waits one full interval after saboteurs arrive, so
            // an unupgraded break takes hits × interval (~9.6 s), not hits-1.
            if (_activeSaboteurs.Count == 0 && Time.unscaledTime >= _nextMaskedAttackAnimAt)
            {
                _nextMaskedAttackAnimAt = Time.unscaledTime + GetHitIntervalSeconds();
                for (int i = 0; i < _currentSaboteurs.Count; i++)
                    PlaySabotageAnimation(_currentSaboteurs[i], true, false);
                _activeSaboteurs.AddRange(_currentSaboteurs);
                return;
            }

            bool poseRpcPulse = Time.unscaledTime >= _nextMaskedAttackAnimAt;
            if (poseRpcPulse)
                _nextMaskedAttackAnimAt = Time.unscaledTime + GetHitIntervalSeconds();

            for (int i = 0; i < _currentSaboteurs.Count; i++)
            {
                EnemyAI enemy = _currentSaboteurs[i];
                bool newlyActive = !_activeSaboteurs.Contains(enemy);
                PlaySabotageAnimation(enemy, newlyActive || poseRpcPulse, poseRpcPulse);
            }

            _activeSaboteurs.Clear();
            _activeSaboteurs.AddRange(_currentSaboteurs);

            // Discrete hit model: each swing pulse lands exactly one hit on the
            // battery, no matter how many saboteurs are swinging. Breaking takes
            // BatteryHitsToBreak swings spaced BatteryHitIntervalSeconds apart.
            if (!poseRpcPulse)
                return;

            // #1760 S3: the credited saboteur is the attacker a Surge Guard discharge answers.
            EnemyAI attacker = _currentSaboteurs[0];
            ApplyDamage(1, GetEnemyName(attacker) + " sabotage", sabotage: true, attacker: attacker);
        }

        /// <summary>
        /// Nobody is at the socket this frame. An attacker that merely left contact gets
        /// <see cref="AttackerContactGraceSeconds"/> to return before the alarm ends; death, roster
        /// removal or the director releasing it ends the alarm at once.
        /// </summary>
        private void TickWithoutContact()
        {
            // #1560 D36: the grace opens when the last tracked attacker leaves and at least one can still return.
            if (_activeSaboteurs.Count > 0 && TryBeginContactGrace())
                return;

            if (_contactGraceAttackers.Count == 0)
            {
                ClearActiveSaboteurs();
                return;
            }

            for (int i = _contactGraceAttackers.Count - 1; i >= 0; i--)
            {
                if (!CanStillReturnToBattery(_contactGraceAttackers[i]))
                    _contactGraceAttackers.RemoveAt(i);
            }

            if (_contactGraceAttackers.Count == 0 || Time.unscaledTime >= _contactGraceUntil)
            {
                _contactGraceAttackers.Clear();
                EndSabotageAlarm("attackers-gone");
            }
        }

        private bool TryBeginContactGrace()
        {
            _contactGraceAttackers.Clear();
            for (int i = 0; i < _activeSaboteurs.Count; i++)
            {
                if (CanStillReturnToBattery(_activeSaboteurs[i]))
                    _contactGraceAttackers.Add(_activeSaboteurs[i]);
            }

            if (_contactGraceAttackers.Count == 0)
                return false;

            _contactGraceUntil = Time.unscaledTime + AttackerContactGraceSeconds;
            for (int i = 0; i < _activeSaboteurs.Count; i++)
                StopSabotageAnimation(_activeSaboteurs[i]);

            _activeSaboteurs.Clear();
            _currentSaboteurs.Clear();
            return true;
        }

        // Alive, still in the roster and still a director battery target: it left contact, it did not leave the fight.
        private static bool CanStillReturnToBattery(EnemyAI enemy)
        {
            if (enemy == null || enemy.isEnemyDead)
                return false;

            RoundManager round = RoundManager.Instance;
            return round != null && round.SpawnedEnemies != null && round.SpawnedEnemies.Contains(enemy) &&
                   BatterySabotageDirector.IsBatteryTargetActive(enemy);
        }

        /// <summary>Drops a pending contact grace without ending the alarm (re-contact, a counted hit, a reset).</summary>
        private void ClearContactGrace()
        {
            _contactGraceAttackers.Clear();
        }

        private void ClearActiveSaboteurs()
        {
            bool hadAttackers = _activeSaboteurs.Count > 0 || _contactGraceAttackers.Count > 0;
            for (int i = 0; i < _activeSaboteurs.Count; i++)
                StopSabotageAnimation(_activeSaboteurs[i]);

            _activeSaboteurs.Clear();
            _currentSaboteurs.Clear();
            _contactGraceAttackers.Clear();
            // Keep _nextMaskedAttackAnimAt: saboteurs flickering in and out of
            // range must not earn instant extra swings.
            // #1560 D36: this ends the alarm at once: the last attacker died, despawned or was released by the
            // director, or a lifecycle boundary (ship no longer a target) closed the fight. An attacker that only
            // left contact is held by TickWithoutContact's 1 s grace instead. A broken or offline battery leaves
            // it to TickSabotageAlarm's terminal stop, which keeps the outage latch.
            if (hadAttackers && !_controller.BatteryBroken && _controller.ShipPowerOnline)
                EndSabotageAlarm("attackers-gone");
        }

        /// <summary>
        /// <see cref="ClearActiveSaboteurs"/> for a lifecycle boundary (#1433): the battery broke
        /// or stopped being a target, the round reset. Also drops the scan's candidates, so no
        /// enemy reference outlives the round, and makes the next eligible frame scan at once.
        /// Not for the frame-to-frame "nobody at the socket" case, which must keep the candidates
        /// or the scan would run every frame again.
        /// </summary>
        private void ResetSaboteurTracking()
        {
            ClearActiveSaboteurs();
            _attackerScan.Reset();
        }

        private void StopRemovedSaboteurAnimations(List<EnemyAI> currentSaboteurs)
        {
            for (int i = 0; i < _activeSaboteurs.Count; i++)
            {
                EnemyAI enemy = _activeSaboteurs[i];
                if (enemy != null && !currentSaboteurs.Contains(enemy))
                    StopSabotageAnimation(enemy);
            }
        }

        /// <summary>
        /// The per-frame contact pass. The full <c>SpawnedEnemies</c> walk runs only when the
        /// scan's cadence fires (#1433); every frame then visits the kept candidates with the
        /// same per-enemy body as before, so contact, the line-of-sight check, the nudge and the
        /// swing pulse all still run every frame for any enemy that can act on the battery.
        /// </summary>
        private void FindSaboteurs(List<EnemyAI> saboteurs)
        {
            saboteurs.Clear();
            if (IsSabotageSearchPending) return;

            RoundManager round = RoundManager.Instance;
            if (round == null || round.SpawnedEnemies == null) return;

            if (_attackerScan.TryBeginScan(Time.unscaledTime))
                _attackerScan.Rebuild(round.SpawnedEnemies, IsLiveEnemy, CouldEverReachBatteryFilter);

            // A target may still be routing out through the doorway. Its feet
            // must clear the ship room before any of its swings can deal damage.
            bool hasShipRoom = TryGetShipInnerRoomBounds(out Bounds shipRoom);

            IReadOnlyList<EnemyAI> candidates = _attackerScan.Candidates;
            for (int i = 0; i < candidates.Count; i++)
            {
                EnemyAI enemy = candidates[i];
                if (enemy == null || enemy.isEnemyDead) continue;

                if (BatterySabotageDirector.IsEnemySabotagingAtBattery(enemy, _sabotageWorldPosition, out float distance) &&
                    hasShipRoom && !BatteryExteriorPlacement.IsInsideShipRoom(shipRoom, enemy.transform.position) &&
                    IsEnemyAbleToHitBattery(enemy))
                {
                    saboteurs.Add(enemy);
                    continue;
                }

                distance = Vector3.Distance(enemy.transform.position, _sabotageWorldPosition);

                if (BatterySabotageDirector.IsBatteryTargetActive(enemy) &&
                    !BatterySabotageDirector.IsBatteryInterruptActive(enemy) &&
                    distance <= 180f)
                {
                    TryNudgeEnemyToBattery(enemy);
                }
            }
        }

        /// <summary>
        /// The scan filter: could the per-enemy body in <see cref="FindSaboteurs"/> ever do
        /// anything with this enemy? That body acts only when
        /// <c>IsEnemySabotagingAtBattery</c> accepts it (a configured additional attacker, or a
        /// director battery target) or when the director holds an active battery target for it
        /// (the nudge). A battery target needs a director entry, and the director creates entries
        /// only for saboteur types, so a saboteur type, a configured name or an existing entry
        /// covers every enemy the body can touch.
        /// </summary>
        private static bool CouldEverReachBattery(EnemyAI enemy)
        {
            return enemy is MaskedPlayerEnemy ||
                   BatteryAttackerEligibility.CanEverAttack(
                       GetEnemyName(enemy),
                       enemy.GetType().Name,
                       ShipSystemsBootstrap.AdditionalBatteryAttackers?.Value) ||
                   BatterySabotageDirector.HasSabotageState(enemy);
        }
    }
}
