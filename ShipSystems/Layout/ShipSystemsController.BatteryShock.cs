using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCompany.ShipSystems.Upgrades.SurgeGuard;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// SURGE GUARD host path: once per landing, the monster swing that would break the battery is
    /// cancelled, the attacker is killed when it can die, and every peer sees the arc. The host owns the latch;
    /// a client reads the mirror the power snapshot carries.
    /// </summary>
    internal sealed partial class ShipSystemsController
    {
        /// <summary>What a Surge Guard discharge did to the attacker; replicated as one byte.</summary>
        internal enum SurgeGuardOutcome : byte
        {
            Killed,
            CannotDie,
            AlreadyDead,
            NotSpawned,
            Exempt
        }

        // Host: the discharge spent this landing. Re-armed by the landed-state edge and the run/crew-loss reset.
        private bool _batteryShockSpent;
        // Client: the mirror of ShipPowerSnapshot.ShockSpent.
        private bool _batteryShockSpentMirror;

        /// <summary>The Surge Guard discharged this landing. Host: its latch; client: the snapshot mirror.</summary>
        internal bool BatterySurgeGuardSpent => NetworkRole.IsServerOrNotListening() ? _batteryShockSpent : _batteryShockSpentMirror;

        /// <summary>
        /// Whether a discharge may kill <paramref name="enemy"/>. Only the Pest Control rig kills the
        /// Stranger (Bundy); any other kill knocks him down instead, so he is exempt; he is named by the
        /// battery saboteur rule (<see cref="BatteryAttackerEligibility.ClassifyEnemyName"/>).
        /// </summary>
        internal static SurgeGuardOutcome ClassifySurgeGuardTarget(EnemyAI enemy)
        {
            if (enemy == null) return SurgeGuardOutcome.NotSpawned;
            if (enemy.isEnemyDead) return SurgeGuardOutcome.AlreadyDead;
            if (!enemy.IsSpawned) return SurgeGuardOutcome.NotSpawned;
            if (enemy.enemyType == null) return SurgeGuardOutcome.CannotDie;
            if (BatteryAttackerEligibility.ClassifyEnemyName(SurgeGuardEnemyName(enemy)) == BatterySaboteurKind.Bundy)
                return SurgeGuardOutcome.Exempt;
            return enemy.enemyType.canDie ? SurgeGuardOutcome.Killed : SurgeGuardOutcome.CannotDie;
        }

        /// <summary>
        /// Host, from the battery hit that would break it: spends the landing's discharge when the
        /// refit is installed and the latch is ready. Kills only a <see cref="SurgeGuardOutcome.Killed"/> attacker,
        /// through vanilla's all-peer KillEnemyClientRpc; every other outcome still saves the battery.
        /// </summary>
        internal bool TryDischargeSurgeGuard(EnemyAI attacker, Vector3 socket, int required)
        {
            if (!NetworkRole.IsServerOrNotListening() || !SurgeGuardHost.Installed || attacker == null)
                return false;

            // Event-time sync: a swing made before the slow tick sees a landing edge still finds a fresh latch.
            SyncBatteryBreakCountWithLanding();
            if (_batteryShockSpent)
                return false;

            _batteryShockSpent = true;
            SurgeGuardOutcome outcome = ClassifySurgeGuardTarget(attacker);
            if (outcome == SurgeGuardOutcome.Killed)
                attacker.KillEnemyClientRpc(false);
            ShipSystemsBootstrap.Log?.LogInfo(
                $"[LGUShipSystems.BatteryShock] Surge Guard discharged into {SurgeGuardEnemyName(attacker)} ({outcome}); battery held at {Mathf.Max(0, required - 1)}/{required}.");
            BroadcastBatteryShock(attacker, socket, outcome);
            BroadcastPowerState();
            return true;
        }

        private static string SurgeGuardEnemyName(EnemyAI enemy)
        {
            if (enemy == null) return "enemy";
            if (enemy.enemyType != null && !string.IsNullOrWhiteSpace(enemy.enemyType.enemyName))
                return enemy.enemyType.enemyName;
            return enemy.name ?? "enemy";
        }
    }
}
