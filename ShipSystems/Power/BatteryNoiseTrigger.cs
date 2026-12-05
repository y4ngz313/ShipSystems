using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal struct BatteryNoiseListener
    {
        internal BatterySaboteurKind Kind;
        internal bool Alive;
        internal bool Outdoor;
        internal bool AlreadyTargeted;
        internal bool HasReachablePlayerTarget;
        internal float Distance;
        internal bool Occluded;
    }

    internal struct BatteryNoiseEvent
    {
        internal float Range;
        internal float Loudness;
        internal bool InsideClosedShip;
    }

    /// <summary>Engine-free hearing and target selection for ship voice/door noise (#1560).</summary>
    internal static class BatteryNoiseTrigger
    {
        internal static bool CanHear(in BatteryNoiseListener l, in BatteryNoiseEvent n, float hearingRange)
        {
            // RoundManager.PlayAudibleNoise filters quiet closed-ship noise before dispatch.
            if (n.InsideClosedShip && n.Loudness < 0.9f && l.Outdoor)
                return false;

            float range = l.Kind == BatterySaboteurKind.Dog ? n.Range : hearingRange;
            if (n.InsideClosedShip)
                range *= 0.5f;
            if (!(l.Distance <= range))
                return false;

            // MouthDogAI.DetectNoise halves loudness behind layer-8 walls, then rejects < 0.25.
            return l.Kind != BatterySaboteurKind.Dog ||
                   (l.Occluded ? n.Loudness * 0.5f : n.Loudness) >= 0.25f;
        }

        internal static int SelectTarget(List<BatteryNoiseListener> listeners, in BatteryNoiseEvent n, float hearingRange)
        {
            int selected = -1;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < listeners.Count; i++)
            {
                BatteryNoiseListener listener = listeners[i];
                if (listener.Kind != BatterySaboteurKind.Masked && listener.Kind != BatterySaboteurKind.Bundy &&
                    listener.Kind != BatterySaboteurKind.Dog && listener.Kind != BatterySaboteurKind.Hawk)
                    continue;
                if (!listener.Alive || !listener.Outdoor || listener.AlreadyTargeted ||
                    listener.HasReachablePlayerTarget || listener.Distance >= nearest ||
                    !CanHear(in listener, in n, hearingRange))
                    continue;

                selected = i;
                nearest = listener.Distance;
            }
            return selected;
        }

        internal static bool HasReachablePlayerTarget(BatterySaboteurKind kind, int behaviourState, bool hasReachableTargetPlayer)
        {
            switch (kind)
            {
                case BatterySaboteurKind.Dog:
                    return behaviourState >= 2 || hasReachableTargetPlayer;
                case BatterySaboteurKind.Hawk:
                    return behaviourState == 2 || hasReachableTargetPlayer;
                case BatterySaboteurKind.Masked:
                    return behaviourState == 1 && hasReachableTargetPlayer;
                default:
                    return hasReachableTargetPlayer;
            }
        }
    }

    internal sealed class BatteryNoiseCooldown
    {
        private float _readyAt;

        internal bool IsReady(float now) => now >= _readyAt;
        internal void Consume(float now, float seconds) => _readyAt = now + seconds;
        internal void Reset() => _readyAt = 0f;
    }

    internal sealed class BatteryDoorNoiseWatch
    {
        internal const float ArmGraceSeconds = 5f;
        private bool _armed;
        private bool _doorsClosed;
        private float _armedAt;

        internal bool Observe(bool doorsClosed, bool armedContext, float now)
        {
            if (!armedContext)
            {
                _armed = false;
                _doorsClosed = doorsClosed;
                return false;
            }
            if (!_armed)
            {
                _armed = true;
                _armedAt = now;
                _doorsClosed = doorsClosed;
                return false;
            }

            bool changed = doorsClosed != _doorsClosed;
            _doorsClosed = doorsClosed;
            // Changes during landing/restore grace are observed, never queued for later.
            return now - _armedAt >= ArmGraceSeconds && changed;
        }

        internal void Reset()
        {
            _armed = false;
            _doorsClosed = false;
            _armedAt = 0f;
        }
    }

    internal sealed class BatteryNoiseSenderThrottle
    {
        private readonly Dictionary<ulong, float> _readyAt = new Dictionary<ulong, float>(64);

        internal bool TryAccept(ulong sender, float now, float seconds)
        {
            if (_readyAt.TryGetValue(sender, out float readyAt) && now < readyAt)
                return false;
            _readyAt[sender] = now + seconds;
            return true;
        }

        internal void Reset() => _readyAt.Clear();
    }
}
