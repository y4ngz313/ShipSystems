using System;
namespace Y4NGZCompany.ShipSystems.Fuel
{
    // Presentation only: rises show at once; falls count down one unit per step.
    internal sealed class FuelReadoutAnimation
    {
        internal const float StepSeconds = 1f / 30f;
        internal float Value { get; private set; }
        private float _target, _nextStepAt;
        private bool _initialized;
        internal bool IsInitialized => _initialized;
        internal float Sample(float fuel, float capacity, float now)
        {
            if (float.IsNaN(fuel) || float.IsInfinity(fuel) || float.IsNaN(capacity)
                || float.IsInfinity(capacity) || capacity <= 0f) return Value;
            float target = Math.Max(0f, Math.Min(fuel, capacity));
            if (!_initialized) { Value = _target = target; _initialized = true; return Value; }
            Value = Math.Min(Value, capacity);
            if (target != _target) { _target = target; _nextStepAt = now; }
            if (_target > Value) Value = _target;
            else if (Value > _target && now + .00001f >= _nextStepAt)
            {
                Value = Math.Max(_target, Value - 1f);
                _nextStepAt = now + StepSeconds;
            }
            return Value;
        }
        internal void Reset() { _initialized = false; }
    }
}
