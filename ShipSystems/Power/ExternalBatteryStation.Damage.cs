using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Modules.Net;
namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>Host-only battery damage and monster swing scaling.</summary>
    internal interface IBatteryDamageModifier
    {
        int ModifyDamage(int damage);
        float ModifyHitInterval(float seconds);
    }

    internal sealed partial class ExternalBatteryStation
    {
        /// <summary>Host-only modifier; null preserves unmodified damage and intervals.</summary>
        internal static IBatteryDamageModifier DamageModifier;
        /// <summary>Local presentation pulse for each accepted battery hit.</summary>
        internal static event System.Action HitPresented;
        /// <summary>Notifies local shield presentation without changing host damage.</summary>
        internal void NotifyHitPresented() => HitPresented?.Invoke();

        private static readonly RaycastHit[] s_coverHits = new RaycastHit[16];
        private BoxCollider _damageCollider;
        internal Vector3 DamagePoint(Vector3 origin) => _damageCollider != null ? _damageCollider.ClosestPoint(origin) : _socketWorldPosition;
        internal bool DamageAvailable => _root != null && _damageCollider != null && _damageCollider.enabled;
        private void BuildDamageReceiver()
        {
            var hit = new GameObject("BatteryDamageReceiver");
            hit.transform.SetParent(_root.transform, false);
            hit.layer = 19; // Vanilla shovel/knife hit mask, without an EnemyAI impostor.
            _damageCollider = hit.AddComponent<BoxCollider>();
            _damageCollider.isTrigger = true;
            if (BatteryAssetLoader.TryGetLocalRendererBounds(_root.transform, _batteryBody, out Bounds bounds))
            { _damageCollider.center = bounds.center; _damageCollider.size = bounds.size; }
            hit.AddComponent<BatteryDamageReceiver>().Station = this;
            UpdateDamageReceiver();
        }
        private void UpdateDamageReceiver()
        {
            if (_damageCollider != null) _damageCollider.enabled = !_controller.BatteryBroken;
        }
        internal bool CanHitFrom(Vector3 origin, float reach, bool blast = false)
        {
            if (!DamageAvailable || !IsFinite(origin)) return false;
            Vector3 end = DamagePoint(origin);
            float length = Vector3.Distance(origin, end);
            if (length > reach) return false;
            int mask = StartOfRound.Instance != null ? StartOfRound.Instance.collidersAndRoomMaskAndDefault : ~0;
            if (!Physics.Linecast(origin, end, mask, QueryTriggerInteraction.Ignore)) return true;
            Transform shipRoot = _buildParent;
            if (!blast || shipRoot == null || ShipHullIsCover(
                !TryGetShipInnerRoomBounds(out Bounds room) || room.Contains(origin),
                origin, end, BatteryHullMount.MountOutward(_root.transform.rotation))) return false;
            Vector3 direction = length > 0f ? (end - origin) * (1f / length) : Vector3.zero;
            int count = Physics.RaycastNonAlloc(origin, direction, s_coverHits, length, mask, QueryTriggerInteraction.Ignore);
            if (count == s_coverHits.Length) return false;
            for (int i = 0; i < count; i++)
            {
                Collider collider = s_coverHits[i].collider;
                if (collider == null || !collider.transform.IsChildOf(shipRoot)) return false;
            }
            return true;
        }
        /// <summary>Hull-cover exemption for overhead and own-face hits is for explosions only; player melee and shotgun keep every collider as cover.</summary>
        internal static bool ShipHullIsCover(bool originInsideShipRoom, Vector3 origin, Vector3 damagePoint, Vector3 mountOutward)
        {
            if (originInsideShipRoom) return true;
            Vector3 d = origin - damagePoint;
            if (Vector3.Dot(d, mountOutward) >= 0f) return false;
            float horizontal = Mathf.Sqrt(d.x * d.x + d.z * d.z);
            if (d.y > 0f && d.y >= horizontal) return false;
            return true;
        }
        private static bool IsFinite(Vector3 p) => !float.IsNaN(p.x) && !float.IsNaN(p.y) && !float.IsNaN(p.z)
            && !float.IsInfinity(p.x) && !float.IsInfinity(p.y) && !float.IsInfinity(p.z);
        /// <summary>Lethal blasts deal 100; lesser positive damage scales to 1..10 durability.</summary>
        internal static int ExplosionDamage(float distance, float killRange, int nonLethalDamage)
        {
            if (distance <= killRange) return 100;
            return nonLethalDamage > 0 ? Mathf.Clamp(Mathf.CeilToInt(nonLethalDamage / 20f), 1, 10) : 0;
        }
        /// <summary>Applies an in-range, uncovered explosion through host battery damage.</summary>
        internal bool HitFromExplosion(Vector3 origin, float killRange, float damageRange, int nonLethalDamage)
        {
            if (damageRange <= 0f || !CanHitFrom(origin, Mathf.Max(killRange, damageRange), blast: true)) return false;
            int amount = ExplosionDamage(Vector3.Distance(origin, DamagePoint(origin)), killRange, nonLethalDamage);
            return amount > 0 && ApplyDamage(amount, "explosion");
        }
        /// <summary>
        /// Host-only battery hit. <paramref name="attacker"/> is the credited saboteur of a swing pulse;
        /// when that swing would break the battery, a ready Surge Guard cancels it and holds the battery on its last point.
        /// </summary>
        internal bool ApplyDamage(int damage, string reason, bool sabotage = false, EnemyAI attacker = null)
        {
            // A battery that spent its breaks this landing takes no further hit until the ship leaves.
            if (!NetworkRole.IsServerOrNotListening() || !DamageAvailable || damage <= 0 ||
                _controller.BatteryBreakSpentThisRound) return false;
            int applied = DamageModifier?.ModifyDamage(damage) ?? damage;
            DecaySabotageHits();
            int hit = Mathf.Clamp(applied, 1, 100);
            int required = GetRequiredSabotageHits();
            // A save keeps the swing timers, adds no break and skips the hit feedback and critical announce.
            if (sabotage && attacker != null && _sabotageHits + hit >= required &&
                _controller.TryDischargeSurgeGuard(attacker, _socketWorldPosition, required))
            {
                _sabotageHits = Mathf.Max(0, required - 1);
                _lastSabotageHitAt = Time.unscaledTime;
                ClearContactGrace();
                return true;
            }
            _sabotageHits += hit;
            _lastSabotageHitAt = Time.unscaledTime;
            ClearContactGrace(); // A counted hit restarts the 5 s quiet rule; the grace is over.
            bool critical = _sabotageHits * 2 >= required;
            ShipSystemsBootstrap.Log?.LogInfo(applied == damage
                ? $"[LGUShipSystems.BatteryDamage] {reason}: damage={applied}, accumulated={_sabotageHits}/{required}, critical={critical}."
                : $"[LGUShipSystems.BatteryDamage] {reason}: damage={applied}, accumulated={_sabotageHits}/{required}, critical={critical}, shield {damage}->{applied}.");
            if (sabotage) _controller.PlayBatterySabotageFeedback(_socketWorldPosition, _currentSaboteurs.Count, critical);
            else _controller.PlayBatteryDamageFeedback(critical);
            if (!_criticalAnnounced && critical)
            { _criticalAnnounced = true; _controller.NotifyBatteryCriticalFromServer(); }
            if (_sabotageHits >= required)
            {
                _sabotageHits = 0;
                _controller.BreakBattery(reason);
                UpdateDamageReceiver();
                ResetSaboteurTracking();
            }
            return true;
        }
        private static float GetHitIntervalSeconds()
        {
            float seconds = Mathf.Max(0.8f, ShipSystemsBootstrap.BatteryHitIntervalSeconds?.Value ?? 1.6f);
            return DamageModifier?.ModifyHitInterval(seconds) ?? seconds;
        }
    }
}
