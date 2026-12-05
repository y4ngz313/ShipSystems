using System;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Net;
using Y4NGZCore.Players;
namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed partial class ShipSystemsController
    {
        private void TrackShipPhaseReset()
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null) return;

            bool inShipPhase = sor.inShipPhase;
            if (inShipPhase && !_lastInShipPhase && NetworkRole.IsListeningServer())
            {
                // Reaching orbit recharges a working battery to full (a repair on the moon leaves it at
                // 55%). One that broke after StartOfRound.ShipHasLeft stays broken until it is repaired
                // or the ship next leaves a moon.
                if (!_batteryBroken)
                {
                    _power = GetPowerCapacity();
                    BroadcastPowerState();
                }
            }
            _lastInShipPhase = inShipPhase;
            // Once the failure sequence has finished, refresh phase-dependent
            // controls without resetting durability or shortening the sequence.
            if (_appliedEmergencyProtocolActive == true && !_shipPowerOnline)
                ApplyEmergencyProtocol(active: true);
        }

        /// <summary>The landed lever's disabled tip and the cursor tip on every ship control an outage blocks.</summary>
        internal const string NoShipPowerTip = "No ship power";
        // The lever's disabled tip when the landed lockout took it over, put back on release.
        private string _leverHoverTipBeforeLockout;

        private void ApplyEmergencyProtocol(bool active)
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null) return;

            // Guard on the applied value: the TV lookup below is a
            // FindObjectOfType and the lever/door writes are pure state, so an
            // unchanged request has nothing to do. The visual call keeps its own
            // guard, so an invalidated visual cache still re-applies through it.
            bool landed = IsLandedOnMoon();
            bool lockout = active && landed;
            if (_appliedEmergencyProtocolActive == active && _appliedEmergencyInteractionLockout == lockout)
            {
                ApplyShipPowerVisualState(powerOnline: !active);
                return;
            }

            bool releasingLockout = _appliedEmergencyInteractionLockout == true && !lockout;
            _appliedEmergencyProtocolActive = active;
            _appliedEmergencyInteractionLockout = lockout;
            // This peer shows an outage; a restore or a reset of its station ends that.
            if (active)
                _outageEmergencyApplied = true;
            ApplyShipPowerVisualState(powerOnline: !active);

            if (active && NetworkRole.IsListeningServer())
            {
                try
                {
                    TVScript tv = FindObjectOfType<TVScript>();
                    if (tv != null && tv.tvOn)
                        tv.TurnOffTVServerRpc();
                }
                catch (Exception ex)
                {
                    if (LogGate.Once("ShipSystems.Battery.tvPowerDown"))
                        ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems.Battery] Turning off the ship TV for a power outage failed; the TV stays on; check the host log at debug level for the detail.");
                    ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems.Battery] Ship TV power-down failed: {ex}");
                }
            }

            // Off the moon vanilla owns the lever and the door buttons. It disables the
            // lever at departure and enables it again at SetShipReadyToLand or landing, and keeps the
            // door buttons disabled from ShipHasLeft until the landing doors open
            // (StartOfRound.cs:2721,2883,2923,2986,3028,3857). The lever is written only to lock it on
            // the moon and, on release while the ship is still there and not leaving, to put it back landed
            // and usable; the door buttons are disabled for an outage and enabled again only on the moon.
            try
            {
                StartMatchLever lever = FindObjectOfType<StartMatchLever>();
                if (lever != null && lever.triggerScript != null)
                {
                    InteractTrigger trigger = lever.triggerScript;
                    if (lockout)
                    {
                        trigger.interactable = false;
                        if (trigger.disabledHoverTip != NoShipPowerTip)
                        {
                            _leverHoverTipBeforeLockout = trigger.disabledHoverTip;
                            trigger.disabledHoverTip = NoShipPowerTip;
                        }
                    }
                    else if (releasingLockout)
                    {
                        ReleaseLeverAfterOutage(lever);
                        // Vanilla's hover path calls Replace on this tip, so it is never left null.
                        if (trigger.disabledHoverTip == NoShipPowerTip)
                            trigger.disabledHoverTip = _leverHoverTipBeforeLockout ?? string.Empty;
                        _leverHoverTipBeforeLockout = null;
                    }
                }

                HangarShipDoor hangarDoor = FindObjectOfType<HangarShipDoor>();
                if (hangarDoor != null)
                {
                    if (active)
                        hangarDoor.SetDoorButtonsEnabled(doorButtonsEnabled: false);
                    else if (landed)
                        hangarDoor.SetDoorButtonsEnabled(doorButtonsEnabled: true);
                }
            }
            catch (Exception ex)
            {
                if (LogGate.Once("ShipSystems.Battery.emergencyControls"))
                    ShipSystemsBootstrap.Log.LogWarning("[LGUShipSystems.Battery] Applying the ship power state to the lever and the door buttons failed; they may not follow the outage this round; check the log at debug level for the detail.");
                ShipSystemsBootstrap.Log.LogDebug($"[LGUShipSystems.Battery] Emergency protocol lever and door sync failed: {ex}");
            }
        }

        private bool ShouldBlockShipDeparture()
        {
            return EmergencyProtocolActive;
        }

        private string GetShipLockReason()
        {
            if (EmergencyProtocolActive)
                return "Ship power is offline. Dock the apparatus into the exterior battery socket.";
            return "Ship systems are not cleared.";
        }

        /// <summary>
        /// Every peer, the <c>StartMatchLever.LeverAnimation</c> prefix: false skips vanilla. On the moon
        /// during an outage the lever stays where it is here and on every other peer (no
        /// <c>PlayLeverPullEffectsServerRpc</c> goes out), so vanilla's <c>PullLever</c> then takes its
        /// <c>StartGame</c> branch, which does nothing off orbit.
        /// </summary>
        internal bool AllowLeverAnimation(StartMatchLever lever)
        {
            StartOfRound sor = lever != null ? lever.playersManager : null;
            if (sor == null || !sor.shipHasLanded || !ShouldBlockShipDeparture())
                return true;

            ShowShipLockedTip();
            return false;
        }

        /// <summary>
        /// Every peer, the <c>StartMatchLever.EndGame</c> prefix: false skips vanilla. Where vanilla would
        /// mark this landed ship leaving during an outage (a direct call, or a battery that broke after
        /// the lever was pulled), the lever goes back to its landed state instead, locked until power
        /// returns and makes it usable again (<see cref="ReleaseLeverAfterOutage"/>).
        /// </summary>
        internal bool AllowLeverEndGame(StartMatchLever lever)
        {
            StartOfRound sor = lever != null ? lever.playersManager : null;
            if (sor == null || !sor.shipHasLanded || sor.shipIsLeaving || sor.shipLeftAutomatically || !ShouldBlockShipDeparture())
                return true;

            ReturnLeverToLanded(lever, interactable: false);
            ShowShipLockedTip();
            return false;
        }

        /// <summary>
        /// The <c>StartOfRound.EndGameServerRpc</c> prefix, on the caller's send stage and the host's
        /// execute stage: false refuses the departure. The game that refuses its own player's request takes
        /// that departure back itself, since a caller like vanilla's <c>EndGame</c> marks the ship leaving
        /// before it sends. Another player's request reached the host from a game that had not yet applied
        /// the outage; the host tells that player's client to take the departure back and shows nothing itself.
        /// </summary>
        internal bool AllowEndGameServerRpc(int playerClientId)
        {
            if (!ShouldBlockShipDeparture())
                return true;

            PlayerControllerB requester = PlayerLookup.BySlot(playerClientId);
            if (NetworkRole.IsListeningServer() && requester != GameNetworkManager.Instance?.localPlayerController)
            {
                if (requester != null && (requester.isPlayerControlled || requester.isPlayerDead))
                    SendLeverDepartureRefused(requester.actualClientId);
            }
            else if (!ApplyLeverDepartureRefused())
            {
                ShowShipLockedTip();
            }
            return false;
        }

        /// <summary>
        /// This game's lever departure was refused, by the host's message or by this game's own RPC prefix.
        /// Unless the ship is already on its way (a departure the host accepted, or the day-end auto-leave),
        /// this game stops treating the ship as leaving, the lever returns to its landed state and the SHIP
        /// LOCKED tip shows. The lever is usable while this game's outage does not block departure and
        /// locked while it does, until power returns and makes it usable again. Returns whether it acted.
        /// </summary>
        private bool ApplyLeverDepartureRefused()
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || !sor.shipIsLeaving || !sor.shipHasLanded || sor.shipLeftAutomatically)
                return false;

            sor.shipIsLeaving = false;
            StartMatchLever lever = FindObjectOfType<StartMatchLever>();
            if (lever != null)
                ReturnLeverToLanded(lever, interactable: !ShouldBlockShipDeparture());
            ShowShipLockedTip();
            return true;
        }

        // The lever as the ship lands with it: pulled, so the next pull sends the ship away.
        private static void ReturnLeverToLanded(StartMatchLever lever, bool interactable)
        {
            lever.leverHasBeenPulled = true;
            if (lever.leverAnimatorObject != null)
                lever.leverAnimatorObject.SetBool("pullLever", true);
            if (lever.triggerScript != null)
                lever.triggerScript.interactable = interactable;
        }

        // Power is back on the moon: the lever as the ship landed it and usable on this peer, whatever a refused
        // pull or another player's lever effects left in the outage. Off the moon or once the ship is leaving,
        // vanilla owns the lever.
        private static void ReleaseLeverAfterOutage(StartMatchLever lever)
        {
            StartOfRound sor = StartOfRound.Instance;
            if (lever == null || sor == null || !IsLandedOnMoon() || sor.shipIsLeaving || sor.shipLeftAutomatically)
                return;
            ReturnLeverToLanded(lever, interactable: true);
        }

        private void ShowShipLockedTip()
        {
            HUDManager.Instance?.DisplayTip("SHIP LOCKED", GetShipLockReason(), isWarning: true);
        }
    }
}
