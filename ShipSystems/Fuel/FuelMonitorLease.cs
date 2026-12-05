using System;
using Y4NGZCore.Modules.Monitor;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    /// <summary>
    /// The fuel readout's one claim on <c>monitor.power</c> (#1433). Engine-free so the
    /// regression suite runs it against the real arbiter.
    ///
    /// <para><b>A held lease is kept, winning or not.</b> When a stronger claimant takes the
    /// surface (the battery warning, at <see cref="MonitorPriority.Safety"/>), the arbiter keeps
    /// this lease as a suspended holder and hands the surface back on its own when that claimant
    /// leaves. Acquiring again while suspended is the #1433 leak: every new lease joined the
    /// holder list, the oldest one won once the warning ended, the newest never did, and the
    /// display re-acquired every frame for the rest of the session. So only a lease the arbiter
    /// no longer holds is replaced.</para>
    /// </summary>
    internal sealed class FuelMonitorLease
    {
        internal const string OwnerId = "Y4NGZShipSystems:FuelMonitor";

        // Immutable, so built once: re-acquiring after a session reset allocates nothing here.
        private readonly MonitorLeaseRequest _request;
        private MonitorLease _lease;

        internal FuelMonitorLease(Action displaced)
        {
            _request = new MonitorLeaseRequest(
                OwnerId,
                MonitorSurfaces.PowerMonitor,
                MonitorPriority.Ambient,
                reason: "ship fuel readout",
                displaced: displaced);
        }

        /// <summary>The current claim, or null when none is held or the surface is absent.</summary>
        internal MonitorLease Lease => _lease;

        /// <summary>
        /// True while the lease is held but a stronger claimant owns <c>monitor.power</c>. The
        /// readout stands down for exactly this long and resumes when the arbiter promotes the
        /// lease back to winner.
        /// </summary>
        internal bool OutrankedByStrongerClaimant =>
            _lease != null && _lease.IsHeld && !_lease.IsWinner;

        /// <summary>
        /// Acquires when there is no lease or the arbiter has dropped it (a session reset, a
        /// release). A Deferred lease is kept: it is the one that resumes.
        /// </summary>
        internal void Ensure()
        {
            if (_lease != null && _lease.IsHeld) return;

            _lease = MonitorArbiter.Acquire(_request, out MonitorLeaseOutcome outcome);
            if (outcome != MonitorLeaseOutcome.Granted && outcome != MonitorLeaseOutcome.Deferred)
                _lease = null;
        }

        /// <summary>
        /// Drops the current lease and any other lease this owner still holds, so no orphan of
        /// the fuel readout can outlive it on any surface.
        /// </summary>
        internal void ReleaseAll()
        {
            if (_lease != null)
            {
                MonitorArbiter.Release(_lease);
                _lease = null;
            }

            // Runs every frame while the readout is disabled, so the sweep (which allocates its
            // reconcile list) only runs when something of this owner is actually left.
            if (MonitorArbiter.HoldsAnyLease(OwnerId))
                MonitorArbiter.ReleaseAll(OwnerId);
        }
    }
}
