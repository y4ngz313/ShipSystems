using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core.Compat;
using Y4NGZCompany.Facility.Shared;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Power;
using Y4NGZCore.Modules.Environment;
using Y4NGZCore.Modules.Net;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed partial class ShipSystemsController
    {
        // A call that did not advance the fulfilled-quota count (another mod skipped the rollover)
        // keeps the fuel, the reservation and the constellation state as they are.
        internal void OnProfitQuotaRolledOver(int timesFulfilledBefore, int timesFulfilledAfter)
        {
            if (!QuotaRolloverCheck.QuotaAdvanced(timesFulfilledBefore, timesFulfilledAfter))
                return;

            ResetFuelForQuota();
            LogVerbose("Profit quota rolled over; ship fuel refilled.");
        }

        internal void OnShipReadyToLand()
        {
            // An outage that began in orbit stays until it is repaired or the ship next leaves a moon.
            if (!_batteryBroken) _power = GetPowerCapacity();
            ResetRouteAuthorizationStateForOrbit();
            _fuelChuteOpen = false;
            _fuelChuteIdleCloseAt = 0f;
            BroadcastFuelState();
            BroadcastPowerState();
        }

        internal void OnDisconnected()
        {
            _lastBatteryFeedbackAt = 0f;
            _fuelInitialized = false;
            ResetFuelPolicy();
            _fuel = 0f;
            // Pending unlanded route fuel is session-only. Because visible fuel is
            // not debited until landing, disconnect/reload safely drops the hold.
            ClearReservedFuelRoute(refundFuel: false, broadcast: false);
            _currentFuelConstellationKey = string.Empty;
            ClearPendingRouteFuelAuthorization();
            FuelRouteConstellationIndexCache.Clear();
            _fuelChuteOpen = false;
            _fuelChuteIdleCloseAt = 0f;
            StopBatteryFailureSequences();
            SetShipAlarmAnimation(active: false);
            UnregisterNetworkHandlers();
            ResetRunState(fullPower: true);
            // Before the battery teardown: the abort's first-build line still holds its build figures.
            AbortFuelChuteStaging("disconnected");
            AbortBatteryFurnitureStaging("disconnected");
            _batteryStation?.Destroy();
            _batteryStation = null;
            _systemsActive = false;
            _shipWorldReady = false;
            _fuelMonitorStarted = false;
            FuelMonitorDisplay.Shutdown();
        }

        private void ResetRouteAuthorizationStateForOrbit()
        {
            StartOfRound start = StartOfRound.Instance;
            bool clearedStartFlags = false;
            if (start != null)
            {
                if (start.travellingToNewLevel)
                {
                    start.travellingToNewLevel = false;
                    clearedStartFlags = true;
                }

                if (start.beganLoadingNewLevel)
                {
                    start.beganLoadingNewLevel = false;
                    clearedStartFlags = true;
                }
            }

            RoundManager round = RoundManager.Instance;
            bool clearedDungeonFlag = false;
            if (round != null && round.dungeonIsGenerating)
            {
                round.dungeonIsGenerating = false;
                clearedDungeonFlag = true;
            }

            bool hadReservation = _reservedRouteFuel > 0f || !string.IsNullOrEmpty(_reservedFuelRouteKey);
            bool hadPendingAuthorization = _pendingRouteFuelAuthorization ||
                _pendingRouteFuelRouteIndex >= 0 ||
                !string.IsNullOrEmpty(_pendingRouteFuelRouteKey);

            ClearReservedFuelRoute(refundFuel: false, broadcast: false);
            ClearPendingRouteFuelAuthorization();
            ResetTerminalRouteCooldown();

            if (clearedStartFlags || clearedDungeonFlag || hadReservation || hadPendingAuthorization)
            {
                ShipSystemsBootstrap.Log.LogInfo(
                    "[LGUShipSystems.Fuel] Cleared stale route state at orbit: " +
                    $"startFlags={clearedStartFlags}, dungeon={clearedDungeonFlag}, " +
                    $"reservation={hadReservation}, pending={hadPendingAuthorization}.");
            }
        }

        internal bool TryReserveFuelForRoute(ShipFuelRouteRequest request, int[] constellationRouteIndexes, out ShipFuelQuote quote)
        {
            if (!FuelSystemEnabled)
            {
                quote = DisabledFuelQuote();
                return true;
            }

            EnsureFuelInitialized();
            quote = GetFuelQuote(request, constellationRouteIndexes);
            if (string.Equals(_reservedFuelRouteKey, request.RouteKey, StringComparison.Ordinal) &&
                Mathf.Abs(_reservedRouteFuel - quote.TotalFuelCost) <= 0.001f)
            {
                return quote.IsAffordable;
            }

            ClearReservedFuelRoute(refundFuel: false, broadcast: false);
            quote = GetFuelQuote(request, constellationRouteIndexes);
            if (!quote.IsAffordable)
            {
                BroadcastFuelState();
                return false;
            }

            _reservedRouteFuel = Mathf.Max(0f, quote.TotalFuelCost);
            _reservedFuelRoute = request;
            _reservedFuelRouteKey = request.RouteKey;
            MarkPowerDisplayDirty();
            BroadcastFuelState();
            LogVerbose($"Route fuel {_reservedRouteFuel:0.0} pending landing for route {request.MoonName}. Visible fuel={_fuel:0.0}.");
            return true;
        }

        internal bool CommitReservedFuelRoute(ShipFuelRouteRequest request)
        {
            EnsureFuelInitialized();
            bool matchedReservation = string.Equals(_reservedFuelRouteKey, request.RouteKey, StringComparison.Ordinal);
            if (matchedReservation)
            {
                BroadcastFuelState();
                return true;
            }

            return false;
        }

        internal void CancelReservedFuelRoute()
        {
            ClearReservedFuelRoute(refundFuel: false, broadcast: true);
        }

        internal float AddFuel(float amount, string source)
        {
            if (!FuelSystemEnabled)
                return 0f;

            EnsureFuelInitialized();
            if (amount <= 0f)
                return 0f;

            float before = _fuel;
            _fuel = Mathf.Clamp(_fuel + amount, 0f, FuelCapacity);
            float added = _fuel - before;
            if (added > 0f)
            {
                MarkPowerDisplayDirty();
                BroadcastFuelState();
                LogVerbose($"Added {added:0.0} fuel from {source}. Fuel={_fuel:0.0}/{FuelCapacity:0.0}.");
            }

            return added;
        }

        internal bool CommitReservedFuelRouteIndex(int routeIndex)
        {
            EnsureFuelInitialized();
            if (_reservedFuelRouteKey.Length == 0 || _reservedFuelRoute.RouteIndex != routeIndex)
                return false;

            return CommitReservedFuelRoute(_reservedFuelRoute);
        }

        internal bool TryAuthorizeRouteChangeFromServer(int routeIndex, out string denialText)
        {
            denialText = string.Empty;
            if (!NetworkRole.IsListeningServer() || !FuelSystemEnabled)
                return true;

            if (!TryBuildServerRouteRequest(routeIndex, out ShipFuelRouteRequest request, out int[] constellationRouteIndexes))
                return true;

            StartOfRound start = StartOfRound.Instance;
            if (start != null && start.currentLevelID == routeIndex)
                return true;

            if (!TryReserveFuelForRoute(request, constellationRouteIndexes, out ShipFuelQuote quote))
            {
                denialText = quote.DenialText;
                ResetTerminalRouteCooldown();
                BroadcastFuelRouteDenied(denialText);
                return false;
            }

            _pendingRouteFuelAuthorization = true;
            _pendingRouteFuelRouteIndex = routeIndex;
            _pendingRouteFuelPreviousLevelIndex = start != null ? start.currentLevelID : -1;
            _pendingRouteFuelRouteKey = request.RouteKey;
            return true;
        }

        internal void CompleteAuthorizedRouteChangeFromServer(int routeIndex, bool originalRan)
        {
            if (!NetworkRole.IsListeningServer() || !_pendingRouteFuelAuthorization || _pendingRouteFuelRouteIndex != routeIndex)
                return;

            bool accepted = originalRan &&
                string.Equals(_reservedFuelRouteKey, _pendingRouteFuelRouteKey, StringComparison.Ordinal) &&
                RouteRpcStartedTravel(routeIndex);
            if (accepted)
            {
                CommitReservedFuelRoute(_reservedFuelRoute);
                ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems.Fuel] Route fuel pending landing for route {routeIndex}: charge={_reservedRouteFuel:0.0}, visible={_fuel:0.0}/{FuelCapacity:0.0}.");
            }
            else
            {
                ClearReservedFuelRoute(refundFuel: false, broadcast: true);
                ResetTerminalRouteCooldown();
                ShipSystemsBootstrap.Log.LogInfo($"[LGUShipSystems.Fuel] Dropped pending route fuel for route {routeIndex}; vanilla route change was not accepted.");
            }

            ClearPendingRouteFuelAuthorization();
        }

        private bool RouteRpcStartedTravel(int routeIndex)
        {
            StartOfRound start = StartOfRound.Instance;
            if (start == null)
                return false;

            if (start.travellingToNewLevel)
                return true;

            return start.currentLevelID == routeIndex &&
                _pendingRouteFuelPreviousLevelIndex != routeIndex;
        }

        internal void BroadcastFuelChuteFeedback(int added, int requested)
        {
            if (!NetworkRole.IsListeningServer())
                return;

            // Play host presentation directly; network delivery is for observers.
            _fuelChute?.PlaySwallowLocal(added, requested);
            using (FastBufferWriter writer = new FastBufferWriter(sizeof(int) * 2, Allocator.Temp))
            {
                writer.WriteValueSafe(added);
                writer.WriteValueSafe(requested);
                NamedMessages.SendToAll(MsgFuelChuteFeedback, writer);
            }
        }

        internal void RequestFuelChuteToggle()
        {
            if (!FuelSystemEnabled)
                return;

            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || nm.IsServer)
            {
                SetFuelChuteOpen(!FuelChuteOpen, broadcast: nm != null && nm.IsListening, resetIdleTimer: true);
                return;
            }

            using (FastBufferWriter writer = new FastBufferWriter(1, Allocator.Temp))
            {
                NamedMessages.SendToServer(MsgFuelChuteToggleRequest, writer);
            }
        }

        internal void NotifyFuelChuteFuelDeposited()
        {
            if (!NetworkRole.IsListeningServer() || !_fuelChuteOpen)
                return;

            _fuelChuteIdleCloseAt = Time.realtimeSinceStartup + FuelChuteController.IdleCloseSeconds;
            BroadcastFuelChuteState();
        }

        private void ServerTickFuelChute()
        {
            // Still ticked while fuel is disabled: a hatch restored open from an older
            // save has to be closed rather than left swallowing items for no fuel.
            if (_fuelChuteOpen && !FuelSystemEnabled)
            {
                SetFuelChuteOpen(false, broadcast: true, resetIdleTimer: false);
                return;
            }

            if (!_fuelChuteOpen || _fuelChuteIdleCloseAt <= 0f)
                return;

            if (Time.realtimeSinceStartup >= _fuelChuteIdleCloseAt)
                SetFuelChuteOpen(false, broadcast: true, resetIdleTimer: false);
        }

        private void SetFuelChuteOpen(bool open, bool broadcast, bool resetIdleTimer)
        {
            // A chute left over from a save made with fuel enabled must go inert, not
            // stay a hatch that swallows items for zero fuel.
            if (open && !FuelSystemEnabled)
                open = false;

            if (open)
                _fuelChuteIdleCloseAt = Time.realtimeSinceStartup + FuelChuteController.IdleCloseSeconds;
            else
                _fuelChuteIdleCloseAt = 0f;

            bool changed = _fuelChuteOpen != open;
            _fuelChuteOpen = open;
            _fuelChute?.SetOpenLocal(open, immediate: false);

            if (broadcast && (changed || resetIdleTimer))
                BroadcastFuelChuteState();
        }

        private void BroadcastFuelChuteState()
        {
            using (FastBufferWriter writer = new FastBufferWriter(1, Allocator.Temp))
            {
                writer.WriteValueSafe(_fuelChuteOpen);
                NamedMessages.SendToAll(MsgFuelChuteState, writer);
            }
        }
        private ShipFuelQuote DisabledFuelQuote()
        {
            return new ShipFuelQuote(
                fuelSystemAvailable: false,
                isAffordable: true,
                isCurrentConstellation: true,
                fuelAvailable: FuelCapacity,
                fuelCapacity: FuelCapacity,
                reservedFuel: 0f,
                entryFuelCost: 0f,
                moonFuelCost: 0f,
                routeKey: string.Empty,
                constellationKey: string.Empty,
                constellationName: string.Empty,
                denialText: string.Empty);
        }

        internal ShipFuelQuote GetServerRouteQuote(int routeIndex)
        {
            if (!FuelSystemEnabled)
                return DisabledFuelQuote();

            return TryBuildServerRouteRequest(routeIndex, out ShipFuelRouteRequest request, out int[] constellationRouteIndexes)
                ? GetFuelQuote(request, constellationRouteIndexes)
                : new ShipFuelQuote(
                    fuelSystemAvailable: false,
                    isAffordable: true,
                    isCurrentConstellation: true,
                    fuelAvailable: FuelCapacity,
                    fuelCapacity: FuelCapacity,
                    reservedFuel: 0f,
                    entryFuelCost: 0f,
                    moonFuelCost: 0f,
                    routeKey: string.Empty,
                    constellationKey: string.Empty,
                    constellationName: string.Empty,
                    denialText: string.Empty);
        }

        private static SelectableLevel ResolveSelectableLevel(SelectableLevel[] levels, int routeIndex)
        {
            if (levels == null)
                return null;
            if (routeIndex >= 0 && routeIndex < levels.Length)
                return levels[routeIndex];
            for (int i = 0; i < levels.Length; i++)
            {
                SelectableLevel level = levels[i];
                if (level != null && level.levelID == routeIndex)
                    return level;
            }

            return null;
        }

        private void EnsureFuelInitialized()
        {
            if (_fuelInitialized)
                return;

            _fuelInitialized = true;
            _fuel = FuelCapacity;
            _reservedRouteFuel = 0f;
            _reservedFuelRoute = default;
            _reservedFuelRouteKey = string.Empty;
            _currentFuelConstellationKey = string.Empty;
            MarkPowerDisplayDirty();
        }

        private void ResetFuelForQuota()
        {
            _fuelInitialized = true;
            _fuel = FuelCapacity;
            ClearReservedFuelRoute(refundFuel: false, broadcast: false);
            _currentFuelConstellationKey = string.Empty;
            FuelRouteConstellationIndexCache.Clear();
            MarkPowerDisplayDirty();
            BroadcastFuelState();
            LogVerbose("Quota completed; ship fuel refilled.");
        }

        private void ClearReservedFuelRoute(bool refundFuel, bool broadcast)
        {
            // Reservations are bookkeeping holds only. Fuel is charged by
            // ApplyReservedRouteFuelChargeOnLanding, so cancellation never refunds.
            _reservedRouteFuel = 0f;
            _reservedFuelRoute = default;
            _reservedFuelRouteKey = string.Empty;

            if (broadcast)
            {
                MarkPowerDisplayDirty();
                BroadcastFuelState();
            }
        }

        private void ClearPendingRouteFuelAuthorization()
        {
            _pendingRouteFuelAuthorization = false;
            _pendingRouteFuelRouteIndex = -1;
            _pendingRouteFuelPreviousLevelIndex = -1;
            _pendingRouteFuelRouteKey = string.Empty;
        }

        private static void ResetTerminalRouteCooldown()
        {
            Terminal terminal = FindObjectOfType<Terminal>();
            if (terminal != null)
                terminal.useCreditsCooldown = false;
        }

    }
}
