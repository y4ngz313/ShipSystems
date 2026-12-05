using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>Cosmetic fall into a measured ground pose; the fallen cell is visual only (repair happens at the socket).</summary>
    internal sealed class BatteryDropMotion : MonoBehaviour
    {
        /// <summary>The fall's length in seconds.</summary>
        internal const float DurationSeconds = .65f;

        private Vector3 _start, _end;
        private Quaternion _from, _to;
        private float _elapsed;
        /// <param name="elapsedSeconds">Fall time already gone when the drop is built (#1515): a drop
        /// staged a frame after the break still lands, and stops moving, when it would have
        /// unstaged.</param>
        internal void Initialize(Vector3 start, Quaternion rotation, Vector3 end, Quaternion target, float elapsedSeconds)
        {
            _start = start; _end = end; _from = rotation; _to = target;
            _elapsed = Mathf.Min(Mathf.Max(elapsedSeconds, 0f), DurationSeconds);
            Evaluate(_start, _from, _end, _to, _elapsed / DurationSeconds, out Vector3 position, out Quaternion pose);
            transform.SetPositionAndRotation(position, pose);
        }
        private void Update()
        {
            _elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(_elapsed / DurationSeconds);
            Evaluate(_start, _from, _end, _to, t, out Vector3 position, out Quaternion rotation);
            transform.SetPositionAndRotation(position, rotation);
            if (t >= 1f) enabled = false;
        }

        /// <summary>The pose at normalized time <paramref name="t"/>: straight across in XZ, falling with t squared, turning by slerp.</summary>
        internal static void Evaluate(Vector3 start, Quaternion from, Vector3 end, Quaternion to, float t,
            out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.Lerp(start, end, t);
            position.y = Mathf.Lerp(start.y, end.y, t * t);
            rotation = Quaternion.Slerp(from, to, t);
        }
    }
}
