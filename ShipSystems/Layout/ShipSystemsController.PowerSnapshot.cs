using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The host's power state as one <c>LGUShipSystems.PowerState</c> payload, in wire order. The
    /// networking partial keeps the Netcode reader and writer; this is what they carry.
    /// </summary>
    internal readonly struct ShipPowerSnapshot
    {
        internal readonly float Power;
        internal readonly float Capacity;
        internal readonly bool Online;
        internal readonly bool Broken;
        internal readonly bool RestoreObjective;
        internal readonly bool UsesSpareBattery;
        // #1760: the outage is the landing's first break, so any living player repairs it bare-handed.
        internal readonly bool FreeRepair;
        // #1760 S3: the host's Surge Guard discharged this landing.
        internal readonly bool ShockSpent;

        internal ShipPowerSnapshot(float power, float capacity, bool online, bool broken, bool restoreObjective, bool usesSpareBattery, bool freeRepair, bool shockSpent)
        {
            Power = power;
            Capacity = capacity;
            Online = online;
            Broken = broken;
            RestoreObjective = restoreObjective;
            UsesSpareBattery = usesSpareBattery;
            FreeRepair = freeRepair;
            ShockSpent = shockSpent;
        }
    }

    internal sealed partial class ShipSystemsController
    {
        /// <summary>Host: the power state <see cref="BroadcastPowerState"/> sends.</summary>
        private ShipPowerSnapshot CapturePowerSnapshot()
        {
            return new ShipPowerSnapshot(
                _power,
                GetPowerCapacity(),
                _shipPowerOnline,
                _batteryBroken,
                _restoreObjectiveActive,
                _restoreUsesSpareBattery,
                BatteryFreeRepairAvailable,
                _batteryShockSpent);
        }

        /// <summary>
        /// Client: applies the host's power state. A broken-to-healthy edge needs no repair event:
        /// it releases the emergency protocol here, as the host's crew-loss reset does (#1560 D32).
        /// The host never applies a snapshot (OnReceivePowerState returns on the server), so its own
        /// free-repair rule stays authoritative.
        /// </summary>
        private void ApplyReceivedPowerSnapshot(in ShipPowerSnapshot snapshot)
        {
            _power = Mathf.Clamp(snapshot.Power, 0f, Mathf.Max(1f, snapshot.Capacity));
            _shipPowerOnline = snapshot.Online;
            _batteryBroken = snapshot.Broken;
            _restoreObjectiveActive = snapshot.RestoreObjective;
            _restoreUsesSpareBattery = snapshot.UsesSpareBattery;
            // #1760: set before the actionability refresh, which reads it; the socket prompt and the
            // HUD poll it every frame, so the emergency-protocol edge below does not gate it.
            _batteryFreeRepairThisOutage = snapshot.FreeRepair;
            // #1760 S3: the host's latch, for the client's reading of BatterySurgeGuardSpent.
            _batteryShockSpentMirror = snapshot.ShockSpent;
            RefreshRestoreRecoveryActionability();
            MarkPowerDisplayDirty();
            // Only the binary flags drive the emergency protocol; the power
            // float alone must not re-run it. Nulls on first receipt mean a
            // late joiner's opening payload always applies full state.
            if (_lastReceivedPowerOnline != snapshot.Online || _lastReceivedBatteryBroken != snapshot.Broken)
            {
                _lastReceivedPowerOnline = snapshot.Online;
                _lastReceivedBatteryBroken = snapshot.Broken;
                ApplyEmergencyProtocol(active: !snapshot.Online || snapshot.Broken);
            }
        }
    }
}
