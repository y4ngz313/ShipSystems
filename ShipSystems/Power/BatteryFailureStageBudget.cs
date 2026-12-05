using UnityEngine;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// #1515: the per-frame budget the local battery-failure cosmetics share: the broken drop and
    /// its smoke (the station), the cue, light surge, light-list refresh, flicker and first
    /// blackout of the failure sequence, and the monitor-wall power-off census (the controller).
    /// The frame that enters an outage runs none of them, so the authoritative break, its
    /// broadcasts and the power state keep that frame to themselves. A later frame runs stages
    /// until they have spent <see cref="FrameBudgetMilliseconds"/> between them, and always runs
    /// at least one, so a stage heavier than the budget runs alone on its frame. Every stage, and
    /// the break's unstaged ItemSearch and Break steps, logs one
    /// <c>Battery.Tick.Sabotage.&lt;stage&gt;</c> receipt so a break's cost is apportioned.
    /// </summary>
    internal sealed class BatteryFailureStageBudget
    {
        internal const double FrameBudgetMilliseconds = 2.5d;

        private int _frame = -1;
        private int _deferredFrame = -1;
        private double _spentMilliseconds;

        /// <summary>No stage runs on this frame: it is the frame that entered the outage.</summary>
        internal void DeferThisFrame()
        {
            _deferredFrame = Time.frameCount;
        }

        /// <summary>True when a stage may start now; <paramref name="start"/> is then its start timestamp.</summary>
        internal bool TryBegin(out long start)
        {
            start = 0L;
            int frame = Time.frameCount;
            if (frame == _deferredFrame)
                return false;

            if (frame != _frame)
            {
                _frame = frame;
                _spentMilliseconds = 0d;
            }
            else if (_spentMilliseconds >= FrameBudgetMilliseconds)
            {
                return false;
            }

            start = System.Diagnostics.Stopwatch.GetTimestamp();
            return true;
        }

        /// <summary>Charges a finished stage to this frame's budget and logs its receipt.</summary>
        internal void End(string stage, long start, string detail = null)
        {
            _spentMilliseconds += Report(stage, start, detail);
        }

        /// <summary>Logs one stage receipt; also used for the parts of a break that are timed but not staged.</summary>
        internal static double Report(string stage, long start, string detail = null)
        {
            double milliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency;
            ShipSystemsBootstrap.Log?.LogInfo(detail == null
                ? $"[LGUShipSystems.Perf] Battery.Tick.Sabotage.{stage} frame={Time.frameCount} took {milliseconds:0.00}ms."
                : $"[LGUShipSystems.Perf] Battery.Tick.Sabotage.{stage} frame={Time.frameCount} took {milliseconds:0.00}ms ({detail}).");
            return milliseconds;
        }
    }
}
