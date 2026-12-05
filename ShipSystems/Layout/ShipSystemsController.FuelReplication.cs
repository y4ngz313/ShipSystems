using System;
using UnityEngine;
using Unity.Collections;
using Unity.Netcode;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed partial class ShipSystemsController
    {
        private const string MsgFuelState = "LGUShipSystems.FuelState.v2";
        private const string MsgStateRequest = "LGUShipSystems.StateRequest.v1";
        private bool _systemsEnabled;
        private bool _fuelSystemEnabled;
        private bool _fuelOnlyTravel;
        private CustomMessagingManager _fuelStateMessaging;

        // A disconnected client or a fresh messaging manager has no policy. Never fall
        // back to client config, even between connecting and the first host snapshot.
        private bool HasReceivedFuelState
        {
            get
            {
                NetworkManager manager = NetworkManager.Singleton;
                return manager != null && manager.IsListening && _fuelStateMessaging != null &&
                    ReferenceEquals(_fuelStateMessaging, manager.CustomMessagingManager);
            }
        }

        internal bool SystemsEnabled => NetworkRole.IsListeningServer()
            ? ShipSystemsBootstrap.Enabled?.Value ?? true
            : HasReceivedFuelState && _systemsEnabled;

        internal bool FuelSystemEnabled => SystemsEnabled && (NetworkRole.IsListeningServer()
            ? ShipSystemsBootstrap.FuelSystemEnabled?.Value ?? true
            : _fuelSystemEnabled);

        internal static bool IsFuelSystemEnabled()
        {
            ShipSystemsController instance = Instance;
            return instance != null ? instance.FuelSystemEnabled :
                NetworkRole.IsListeningServer() && (ShipSystemsBootstrap.Enabled?.Value ?? true) &&
                (ShipSystemsBootstrap.FuelSystemEnabled?.Value ?? true);
        }

        // The host's Fuel Only Travel. A client follows only the value in the host's
        // snapshot, never its own config; before that snapshot its fuel system reads off, so no
        // route is free.
        internal bool FuelOnlyTravelActive => FuelOnlyTravelPolicy.IsActive(FuelSystemEnabled, NetworkRole.IsListeningServer()
            ? HostFuelOnlyTravelSetting
            : _fuelOnlyTravel);

        // Without a controller only a host reads its fuel system as on, so only a host's setting counts.
        internal static bool IsFuelOnlyTravelActive()
        {
            ShipSystemsController instance = Instance;
            return instance != null ? instance.FuelOnlyTravelActive :
                FuelOnlyTravelPolicy.IsActive(IsFuelSystemEnabled(), HostFuelOnlyTravelSetting);
        }

        /// <summary>
        /// The credit total the host accepts with a route request. Only the host
        /// rewrites it: a client's send stage passes its own total on unchanged, and the host
        /// rewrites it when it executes the request.
        /// </summary>
        internal static int ServerAcceptedRouteCredits(int requestedTotal, int hostCredits) =>
            FuelOnlyTravelPolicy.ServerAcceptedCredits(requestedTotal, hostCredits, NetworkRole.IsListeningServer() && IsFuelOnlyTravelActive());

        private static bool HostFuelOnlyTravelSetting => ShipSystemsBootstrap.FuelOnlyTravel?.Value ?? false;

        private void ResetFuelPolicy()
        {
            _fuelStateMessaging = null;
            _systemsEnabled = false;
            _fuelSystemEnabled = false;
            _fuelOnlyTravel = false;
            _nextStateBroadcastAt = 0f;
        }

        private void RequestInitialState()
        {
            NetworkManager manager = NetworkManager.Singleton;
            if (manager == null || !manager.IsListening || !manager.IsClient || manager.IsServer)
                return;

            using (var writer = new FastBufferWriter(1, Allocator.Temp))
                NamedMessages.SendToServer(MsgStateRequest, writer);
        }

        private void OnReceiveStateRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsListeningServer() || senderClientId == NetworkManager.ServerClientId)
                return;

            // Policy must arrive before the battery snapshot can apply an outage.
            BroadcastFuelState(senderClientId);
            BroadcastPowerState(senderClientId);
        }
        private void ServerTickPeriodicState()
        {
            if (Time.realtimeSinceStartup < _nextStateBroadcastAt) return;
            _nextStateBroadcastAt = Time.realtimeSinceStartup + 2.5f;
            BroadcastFuelState();
            BroadcastPowerState();
        }

        private void BroadcastFuelState(ulong? targetClientId = null)
        {
            if (!NetworkRole.IsListeningServer()) return;
            EnsureFuelInitialized();
            MarkPowerDisplayDirty();
            _fuelChute?.SetFuelLevel01(_fuel / Mathf.Max(1f, FuelCapacity));
            // The key's length prefix and its at most 61 UTF-8 bytes fit in the 96.
            int payloadSize = sizeof(float) * 3 + sizeof(int) + sizeof(bool) * 4 + 96;
            using (var writer = new FastBufferWriter(payloadSize, Allocator.Temp))
            {
                FixedString64Bytes constellationKey = _currentFuelConstellationKey ?? string.Empty;
                writer.WriteValueSafe(SystemsEnabled);
                writer.WriteValueSafe(FuelSystemEnabled);
                writer.WriteValueSafe(_fuel);
                writer.WriteValueSafe(FuelCapacity);
                writer.WriteValueSafe(_reservedRouteFuel);
                writer.WriteValueSafe(_reservedFuelRoute.RouteIndex);
                writer.WriteValueSafe(!string.IsNullOrWhiteSpace(_currentFuelConstellationKey));
                writer.WriteValueSafe(constellationKey);
                // Appended after the key, so the message keeps its v2 name: a client
                // built before Fuel Only Travel stops reading at the key, and OnReceiveFuelState
                // reads this value only when the host sent it.
                writer.WriteValueSafe(HostFuelOnlyTravelSetting);
                if (targetClientId.HasValue)
                    NamedMessages.SendToClient(MsgFuelState, targetClientId.Value, writer);
                else
                    NamedMessages.SendToAll(MsgFuelState, writer);
            }
        }

        private void OnReceiveFuelState(ulong senderClientId, FastBufferReader reader)
        {
            // A host already owns this state. Replaying its free-route snapshot
            // cleared the zero-cost reservation before route acknowledgement.
            NetworkManager manager = NetworkManager.Singleton;
            if (manager == null || !manager.IsListening || NetworkRole.IsListeningServer() || !NamedMessages.IsServerMessage(senderClientId)) return;

            try
            {
                bool systemsEnabled;
                bool fuelSystemEnabled;
                float fuel;
                float capacity;
                float reserved;
                int reservedRouteIndex;
                bool hasConstellation;
                FixedString64Bytes constellationKey;

                reader.ReadValueSafe(out systemsEnabled);
                reader.ReadValueSafe(out fuelSystemEnabled);
                reader.ReadValueSafe(out fuel);
                reader.ReadValueSafe(out capacity);
                reader.ReadValueSafe(out reserved);
                reader.ReadValueSafe(out reservedRouteIndex);
                reader.ReadValueSafe(out hasConstellation);
                reader.ReadValueSafe(out constellationKey);
                // A host built before Fuel Only Travel sends no trailing value, and
                // its routes keep their credit prices.
                bool fuelOnlyTravel = false;
                if (reader.Length - reader.Position >= sizeof(bool))
                    reader.ReadValueSafe(out fuelOnlyTravel);

                _systemsEnabled = systemsEnabled;
                _fuelSystemEnabled = fuelSystemEnabled;
                _fuelOnlyTravel = fuelOnlyTravel;
                _fuelStateMessaging = manager.CustomMessagingManager;
                _fuelInitialized = true;
                _replicatedFuelCapacity = Mathf.Max(1f, capacity);
                _fuel = Mathf.Clamp(fuel, 0f, _replicatedFuelCapacity);
                _reservedRouteFuel = Mathf.Max(0f, reserved);
                if (_reservedRouteFuel <= 0f || reservedRouteIndex < 0)
                    _reservedFuelRouteKey = string.Empty;
                _currentFuelConstellationKey = hasConstellation ? ShipFuelConfig.NormalizeKey(constellationKey.ToString()) : string.Empty;
                ApplySystemsEnabledState();
                MarkPowerDisplayDirty();
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log.LogWarning($"[LGUShipSystems] malformed fuel state: {ex.Message}");
            }
        }

    }
}
