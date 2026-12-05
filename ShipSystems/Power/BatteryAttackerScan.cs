using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// The battery station's enemy scan, split in two (#1433). A full walk of the spawned list
    /// runs at most every <see cref="IntervalSeconds"/> and keeps only live enemies that could
    /// ever touch the battery; every frame in between visits just those. A killed enemy stays in
    /// <c>RoundManager.SpawnedEnemies</c> as a dead entry, so the walk grows with the round while
    /// the candidate list does not.
    ///
    /// <para>Engine-free and generic so the regression suite drives it with fake enemies. The
    /// null test here is a reference test; Unity's destroyed-object check belongs in the
    /// caller's <c>isLive</c>.</para>
    /// </summary>
    internal sealed class BatteryAttackerScan<T> where T : class
    {
        internal const float IntervalSeconds = 0.25f;

        private readonly List<T> _candidates = new List<T>();
        private float _nextScanAt;
        private bool _scanDue = true;

        /// <summary>What the last scan kept, in spawn order. Rebuilt in place, never reallocated.</summary>
        internal IReadOnlyList<T> Candidates => _candidates;

        /// <summary>Full walks begun so far.</summary>
        internal int ScanCount { get; private set; }

        /// <summary>
        /// True when a full walk is due: the first call, the first call after <see cref="Reset"/>,
        /// or <see cref="IntervalSeconds"/> after the previous walk.
        /// </summary>
        internal bool TryBeginScan(float now)
        {
            if (!_scanDue && now < _nextScanAt) return false;
            _scanDue = false;
            _nextScanAt = now + IntervalSeconds;
            ScanCount++;
            return true;
        }

        /// <summary>Replaces the candidates with the live, eligible entries of <paramref name="spawned"/>.</summary>
        internal void Rebuild(List<T> spawned, Func<T, bool> isLive, Func<T, bool> isEligible)
        {
            _candidates.Clear();
            if (spawned == null) return;

            for (int i = 0; i < spawned.Count; i++)
            {
                T entry = spawned[i];
                if (entry == null || !isLive(entry) || !isEligible(entry)) continue;
                _candidates.Add(entry);
            }
        }

        /// <summary>Drops every candidate and makes the next <see cref="TryBeginScan"/> fire.</summary>
        internal void Reset()
        {
            _candidates.Clear();
            _scanDue = true;
        }
    }
}
