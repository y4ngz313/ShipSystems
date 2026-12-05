using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Turret;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The command controller: the upgrade/refit half of ship systems, owning the five refit
    /// wire names. The fuel/power
    /// half is <see cref="ShipSystemsController"/>; the two exchange nothing directly — the
    /// battery station reads upgrade levels and the layout through the Y4NGZCore
    /// <c>ShipUpgradeState</c> seam.
    ///
    /// <para>The host owns, saves and decides the refits; a client mirrors the host's
    /// <see cref="RefitStateMessage"/> and renders the host's applied layout.</para>
    /// </summary>
    internal sealed class ShipCommandController : MonoBehaviour
    {

        // The five refit wire names. The fuel/power names are ShipSystemsController's.
        private const string MsgRefitStateRequest = "Y4NGZShipSystems.RefitStateRequest";
        private const string MsgRefitState = "Y4NGZShipSystems.RefitState";
        private const string MsgRefitPurchaseRequest = "Y4NGZShipSystems.RefitPurchaseRequest";
        private const string MsgRefitPurchaseResult = "Y4NGZShipSystems.RefitPurchaseResult";
        private const string MsgRefitTransition = "Y4NGZShipSystems.RefitTransition";
        private const float SlowTickIntervalSeconds = 0.1f;
        // The SHIP REFIT FAILED tip, from a refit that failed under the blackout or never started.
        private const string RefitFailedTip = "Structural retrofit failed. The previous layout remains active.";

        internal static ShipCommandController Instance { get; private set; }

        /// <summary>
        /// Client: the host's verdict on this machine's refit purchase request (upgrade, the
        /// requested level, the text the HUD tip shows). Raised on the main thread by the
        /// RefitPurchaseResult handler; the terminal's ship-upgrade page listens while a session
        /// is open.
        /// </summary>
        internal static event Action<ShipUpgradeId, int, string> RefitPurchaseResultReceived;

        // Host: the owned refit levels (saved). Client: the host's levels from the last RefitState.
        private readonly RefitLedger _owned = new RefitLedger();
        private readonly RefitJoinSync _joinSync = new RefitJoinSync();
        // When the refit effects run against _owned. Built lazily like the network
        // handlers: a field initialiser may not reference _owned or an instance method.
        private RefitEffectLifecycle _effects;
        // Host: the Ship Upgrades Enabled keys watched for a runtime toggle. Attached and
        // released with the named-message handlers.
        private readonly List<ConfigEntry<bool>> _watchedEnabledEntries = new List<ConfigEntry<bool>>();

        /// <summary>
        /// The five refit named-message handlers, the turret's six and their latch.
        /// See <see cref="BuildNetworkHandlers"/> for how the latch is keyed.
        ///
        /// <para>Built lazily rather than in a field initialiser: the handler list is five
        /// instance method groups, which a field initialiser may not reference, and a
        /// <c>MonoBehaviour</c> constructor is the wrong place to do work Unity may run on the
        /// loading thread.</para>
        /// </summary>
        private NamedMessageRegistration _networkHandlers;

        private bool _lastInShipPhase = true;
        private bool _loadedSaveThisSession;
        private string _loadedSaveName;
        // Host: moves whenever the refit ledger starts over - a save (re)load, the fired reset,
        // a session end - so the ship_upgrade reward provider forgets the actions it granted
        // Static: a replaced controller must not restart it at a value already seen.
        private static int _refitLedgerGeneration;
        private float _nextSlowTickAt;

        private ShipLayoutType _appliedLayoutThisSession = ShipLayoutType.Vanilla;
        // The Wider Ship side of the hull built this scene load, Both when none. Host: sent
        // in RefitState; client: compared with the host's side to converge.
        private WiderShipSide _appliedWiderSideThisSession = WiderShipSide.Both;
        // Host: the 2 Story Ship fallback to a Both hull was logged this session.
        private bool _twoStorySideFallbackLogged;
        private bool _deferLayoutApply;
        private bool _refitTransitionQueued;
        // Host: the departure held for the lever refit until its outcome is acted on in the
        // slow tick.
        private readonly RefitDepartureHold _hold = new RefitDepartureHold();
        // This machine's lever was left pulled for a refit, so the next vanilla CancelStartGame
        // enables it again. Host: set when the refit begins; client: when RefitTransition arrives.
        private bool _refitLeverArmed;
        // Host: the target of the last lever refit that failed this scene load (Vanilla = none).
        // It is not retried until the next clean ship load, so a failing refit cannot hold the
        // lever forever.
        private ShipLayoutType _failedRefitTarget = ShipLayoutType.Vanilla;
        // Host: the refit-active flag the last broadcast carried. The slow tick broadcasts again
        // when it changes, so clients see the flag fall when the blackout ends.
        private bool _lastBroadcastRefitActive;
        // Client: the last RefitState the host sent (owned set, offer, layouts, refit flag);
        // null before the first one arrives and after a disconnect or clean ship load.
        private RefitStateMessage _hostState;
        // Client: the Wider Ship side the host's last RefitState carried; set and cleared with
        // _hostState.
        private WiderShipSide _hostWiderSide = WiderShipSide.Both;
        // Client: a host side that differs from the standing Wider hull's was logged this scene
        // load. The standing hull is kept until the next clean ship load.
        private bool _replicatedSideMismatchLogged;
        // Client-side retry gate for rendering the host's applied layout. The host sends state
        // only when it changes, so the client's slow tick retries a failed apply (scene not
        // ready yet) at this cadence without hammering the geometry rebuild.
        private float _nextReplicatedLayoutApplyAt;
        // A host layout that arrived while the crew was on a moon. Applying it there
        // would run the safeguard teleport (30 m above the ship, CharacterController
        // disabled) mid-round, so it is held until the ship is back in orbit.
        private ShipLayoutType _deferredReplicatedLayout = ShipLayoutType.Vanilla;
        // Layout the host is running that this machine can never build because the
        // upstream mod is not installed here. Latched so the warning is logged exactly
        // once and the apply is not attempted.
        private ShipLayoutType _replicatedLayoutBlockedByMissingMod = ShipLayoutType.Vanilla;

        internal static void EnsureInstance()
        {
            if (Instance != null) return;

            GameObject go = new GameObject("LGUShipSystems_CommandController");
            DontDestroyOnLoad(go);
            go.AddComponent<ShipCommandController>();
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            ResetRunState();
        }

        internal void Shutdown()
        {
            UnregisterNetworkHandlers();
            if (Instance == this) Instance = null;
        }

        // Disabling or destroying this component stops DelayedLayoutObjectRefresh
        // without running its finally, so the refit scope has to be closed from here too.
        // Aborting an in-flight scope is harmless on its own - the remaining lookups simply
        // go uncached - and it is the only thing standing between a scene unload and a cache
        // full of destroyed objects.
        private void OnDisable()
        {
            ShipLayoutManager.ResetRefitScopeState();
        }

        private void OnDestroy()
        {
            ShipLayoutManager.ResetRefitScopeState();
            ReleaseEnabledWatch();
        }

        internal void Tick()
        {
            if (Time.unscaledTime >= _nextSlowTickAt)
            {
                _nextSlowTickAt = Time.unscaledTime + SlowTickIntervalSeconds;
                RunSlowTick();
            }
        }

        private void RunSlowTick()
        {
            EnsureNetworkHandlers();
            EnsureSaveLoaded();
            TrackShipPhaseReset();

            // The queued flag only bridges the call that starts the transition (Begin sets it
            // running at once); it must never outlive the overlay, or the lever reads a refit
            // as active forever.
            if (_refitTransitionQueued && !ShipRefitTransition.IsRunning)
                _refitTransitionQueued = false;

            if (NetworkRole.IsServerOrNotListening())
                ResolveDepartureHold();

            if (NetworkRole.IsServerFlagSet())
            {
                BroadcastRefitActiveEdge();
            }
            else if (!NetworkRole.IsServerOrNotListening())
            {
                RequestHostRefitState();
                ApplyReplicatedLayout();
            }
        }

        internal void OnShipReadyToLand()
        {
            ResetRunState();

            // The host reconciles effects once after its save check, which runs no pass of its own.
            // Clients get their one pass from the host's ship-ready snapshot.
            if (NetworkRole.IsServerOrNotListening())
            {
                Effects.AfterLedgerChange(() =>
                {
                    LoadOwnedRefits(force: false);
                    BroadcastRefitState();
                });
            }

            if (IsRefitQueued())
            {
                HUDManager.Instance?.DisplayTip(
                    "SHIP REFIT QUEUED",
                    "Structural changes will apply when you next depart for a moon.",
                    isWarning: false);
            }
        }

        internal void OnDisconnected()
        {
            // DelayedLayoutObjectRefresh closes the refit scope in a coroutine
            // finally, and Unity skips those when a coroutine is aborted. Disconnecting
            // inside the ~6.7s placement window is exactly that case, so clear the scope
            // here rather than let the next session inherit an index of dead objects.
            ShipLayoutManager.ResetRefitScopeState();
            UnregisterNetworkHandlers();

            // The owned set belongs to the session: the next host reloads its save and the
            // next client asks its host again.
            _joinSync.Reset();
            _loadedSaveThisSession = false;
            AdvanceRefitLedgerGeneration();
            _loadedSaveName = null;
            _failedRefitTarget = ShipLayoutType.Vanilla;
            _twoStorySideFallbackLogged = false;
            // A refit cut off by the disconnect never reports; nothing of it may
            // reach the next session.
            ShipRefitTransition.Cancel();
            _refitTransitionQueued = false;
            _hold.Clear();
            _refitLeverArmed = false;
            ClearHostMirror();
            ShipTurret.ResetSession();
            TurretConsoleFurnitureRegistry.ResetSession();
            // Level 0 everywhere before any subscriber can reuse this session's effects.
            if (Effects.ClearLedger())
                NotifyLevelsChanged();
        }

        /// <summary>
        /// Host: vanilla reset its save because the crew was fired. The owned refits reset with
        /// it, to the host's Starting Upgrades. Geometry built this session stays and an
        /// in-session refit only adds parts to it (<see cref="RefitLayoutRules"/>); the next clean
        /// ship load builds the layout the reset ledger owns.
        /// </summary>
        internal void OnSavedGameValuesReset()
        {
            if (!NetworkRole.IsServerOrNotListening()) return;

            StartingUpgrades.ResetLedgerForFiredCrew(_owned, ConfiguredStartingUpgrades(), StartingUpgradeGateOf, ReportStartingUpgrade);
            AdvanceRefitLedgerGeneration();
            SaveOwnedRefits();
            NotifyLevelsChanged();
            Effects.AfterLedgerChange(null);
            BroadcastRefitState();
            ShipLayoutBootstrap.Log.LogInfo($"[LGUShipSystems] Crew fired; owned ship refits reset to '{RefitSaveCodec.Encode(_owned)}'.");
        }

        /// <summary>
        /// Host-authoritative: the verdict on a departure request vanilla is about
        /// to act on. Side-effecting: <see cref="LeverStartDecision.BeginRefit"/> begins the due
        /// refit and holds the departure until <see cref="ResolveDepartureHold"/> acts on its
        /// outcome. A client always gets <see cref="LeverStartDecision.Proceed"/>: running this
        /// there would start a local-only refit and swallow its own start-lever RPC.
        /// </summary>
        internal LeverStartDecision DecideShipStart(StartOfRound sor, bool vanillaWouldStart)
        {
            if (!NetworkRole.IsServerOrNotListening())
                return LeverStartDecision.Proceed;

            EnsureSaveLoaded();
            ShipLayoutType target = GetComputedLayout();
            LeverStartDecision decision = RefitDepartureRules.Decide(
                isServer: true,
                // In orbit and not already departing: a request vanilla is past is vanilla's.
                inOrbit: sor != null && sor.inShipPhase && !sor.beganLoadingNewLevel,
                vanillaWouldStart: vanillaWouldStart,
                refitActive: IsRefitInProgress(),
                refitDue: IsHostRefitDue(target));

            if (decision == LeverStartDecision.BeginRefit)
            {
                BeginLeverRefit(target);
            }
            else if (decision == LeverStartDecision.HoldActive && !_hold.IsHolding)
            {
                // A transition with no departure held (a stale start): hold this request too,
                // so the lever it leaves pulled is reset when the transition ends.
                _hold.Begin(target);
                _refitLeverArmed = true;
            }

            return decision;
        }

        /// <summary>
        /// Client: whether the host reports a refit running, for the send-stage hint. A refit
        /// that is only due is not a hold: the pull itself runs it.
        /// </summary>
        internal bool HasReplicatedShipStartHold()
        {
            return IsRefitInProgress();
        }

        internal string GetShipLockReason()
        {
            return IsRefitInProgress()
                ? "Ship refit is in progress. Structural systems are rebooting."
                : "Ship systems are not cleared.";
        }

        /// <summary>
        /// Every machine (CancelStartGame postfix): vanilla's cancel left the lever un-pulled but
        /// disabled. When the pull was held for a refit, enable it again with vanilla's own rule
        /// (<c>IsServer || gameHasStarted</c>, StartMatchLever.cs:311-315, StartOfRound.cs:4473),
        /// in orbit only: travel and landing enable it themselves.
        /// </summary>
        internal void OnLeverStartCancelled(StartMatchLever lever)
        {
            if (!_refitLeverArmed)
                return;
            _refitLeverArmed = false;

            StartOfRound sor = lever != null ? lever.playersManager : null;
            if (sor == null || !sor.inShipPhase || sor.travellingToNewLevel || lever.triggerScript == null)
                return;

            lever.triggerScript.interactable = lever.IsServer
                || (GameNetworkManager.Instance != null && GameNetworkManager.Instance.gameHasStarted);
        }

        /// <summary>The owned level of <paramref name="upgrade"/>: 0 when not owned, up to its catalogue MaxLevel.</summary>
        internal int GetUpgradeLevel(ShipUpgradeId upgrade)
        {
            return _owned.LevelOf(upgrade);
        }

        private static bool _widerShipModMissingWarned;
        private static bool _twoStoryShipModMissingWarned;

        internal ShipLayoutType GetComputedLayout()
        {
            bool widerInstalled = ShipLayoutModIntegration.WiderShipInstalled;
            bool twoStoryInstalled = ShipLayoutModIntegration.TwoStoryShipInstalled;

            // An owned layout refit whose mod is not installed degrades to vanilla for
            // layout purposes only - ownership stays in save data so the layout resumes if the
            // mod comes back.
            if (!widerInstalled && !_widerShipModMissingWarned && _owned.Owns(ShipUpgradeId.WiderShip))
            {
                _widerShipModMissingWarned = true;
                ShipLayoutBootstrap.Log.LogWarning("[LGUShipSystems] Wider Ship upgrade purchased but Wider Ship Mod is not installed; layout degraded to vanilla.");
            }

            if (!twoStoryInstalled && !_twoStoryShipModMissingWarned && _owned.Owns(ShipUpgradeId.TwoStoryShip))
            {
                _twoStoryShipModMissingWarned = true;
                ShipLayoutBootstrap.Log.LogWarning("[LGUShipSystems] 2-Story Ship upgrade purchased but 2 Story Ship is not installed; layout degraded to vanilla.");
            }

            return _owned.ComputeLayout(widerInstalled, twoStoryInstalled);
        }

        internal void RefreshUpgradeStateForTerminal()
        {
            EnsureNetworkHandlers();
            EnsureSaveLoaded();
        }

        /// <summary>
        /// Host: what <paramref name="level"/> of <paramref name="upgrade"/> costs, from its own
        /// Price key through <see cref="RefitPricing"/>. 0 for an unknown upgrade.
        /// </summary>
        internal int GetUpgradePurchaseCost(ShipUpgradeId upgrade, int level)
        {
            return ShipUpgradeCatalog.TryGet(upgrade, out ShipUpgradeDefinition definition)
                ? RefitPricing.PriceFor(definition, GetLevelOnePrice(upgrade), _owned.LevelOf(upgrade), level)
                : 0;
        }

        // Host: the upgrade's Price key (its level-one price), or the catalogue default before
        // config binds. 0 for an unknown upgrade.
        private static int GetLevelOnePrice(ShipUpgradeId upgrade)
        {
            return ShipUpgradeCatalog.TryGet(upgrade, out ShipUpgradeDefinition definition)
                ? Mathf.Max(0, ShipSystemsBootstrap.GetRefitPriceEntry(upgrade)?.Value ?? definition.DefaultPrice)
                : 0;
        }

        /// <summary>
        /// The terminal listing's gate verdict for the first requestable level, or NotAvailable
        /// when none may be requested. Terminal and credits are left neutral; the host checks
        /// them when the purchase is made.
        /// </summary>
        internal ShipUpgradePurchaseResult GetUpgradeAvailability(ShipUpgradeId upgrade)
        {
            EnsureSaveLoaded();
            if (!ShipUpgradeCatalog.TryGet(upgrade, out ShipUpgradeDefinition definition))
                return ShipUpgradePurchaseResult.NotAvailable;

            // Every gate but the level is level-independent, so the first requestable level
            // answers for all of them.
            int current = _owned.LevelOf(upgrade);
            for (int level = 1; level <= definition.MaxLevel; level++)
            {
                if (RefitPurchaseRules.IsRequestableLevel(definition, current, level))
                {
                    return EvaluatePurchase(upgrade, level, terminalPresent: true, cost: 0, credits: 0);
                }
            }

            return ShipUpgradePurchaseResult.NotAvailable;
        }

        /// <summary>
        /// True when this machine can list refits: the host (or offline), or a client that has the
        /// host's RefitState. False on a client before it arrives and after a disconnect.
        /// </summary>
        internal bool HasHostRefitState => NetworkRole.IsServerOrNotListening() || _hostState != null;

        /// <summary>
        /// The terminal's refit listing: true when the refit is offered, with the price of
        /// <paramref name="level"/> to show. Host / solo: its own Enabled key, installed mod and
        /// Price key. Client: the host's last RefitState level-one offer; nothing is offered
        /// before it arrives. Both scale through <see cref="RefitPricing"/>, so they agree.
        /// </summary>
        internal bool TryGetRefitPrice(ShipUpgradeId upgrade, int level, out int price)
        {
            price = 0;
            if (!ShipUpgradeCatalog.TryGet(upgrade, out ShipUpgradeDefinition definition)
                || !TryGetOfferedLevelOnePrice(upgrade, out int levelOnePrice))
            {
                return false;
            }

            price = RefitPricing.PriceFor(definition, levelOnePrice, _owned.LevelOf(upgrade), level);
            return true;
        }

        private bool TryGetOfferedLevelOnePrice(ShipUpgradeId upgrade, out int levelOnePrice)
        {
            levelOnePrice = 0;
            if (!NetworkRole.IsServerOrNotListening())
                return _hostState != null && _hostState.TryGetOffer(upgrade, out levelOnePrice);

            IReadOnlyList<RefitOffer> offers = BuildHostOffers();
            for (int i = 0; i < offers.Count; i++)
            {
                if (offers[i].Id == upgrade)
                {
                    levelOnePrice = offers[i].Price;
                    return true;
                }
            }
            return false;
        }

        internal ShipUpgradePurchaseResult TryPurchaseUpgradeFromTerminal(
            ShipUpgradeId upgrade,
            int level,
            Terminal terminal,
            out int cost)
        {
            // The price shown with a client's RequestSent is the host's offer.
            TryGetRefitPrice(upgrade, level, out cost);
            EnsureNetworkHandlers();

            if (NetworkRole.IsServerFlagSet())
                return ServerPurchaseUpgrade(upgrade, level, terminal, out cost);

            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || nm.CustomMessagingManager == null || !nm.IsClient || !nm.IsListening)
                return ShipUpgradePurchaseResult.NetworkUnavailable;

            SendRefitPurchaseRequest(upgrade, level);
            return ShipUpgradePurchaseResult.RequestSent;
        }

        private ShipUpgradePurchaseResult EvaluatePurchase(
            ShipUpgradeId upgrade,
            int requestedLevel,
            bool terminalPresent,
            int cost,
            int credits)
        {
            var context = new RefitPurchaseContext(
                upgrade: upgrade,
                // A client has no Enabled key of its own; the host's offer stands in for it.
                enabled: NetworkRole.IsServerOrNotListening()
                    ? IsRefitEnabled(upgrade)
                    : _hostState != null && _hostState.TryGetOffer(upgrade, out _),
                quotaUnlocked: IsQuotaUnlocked(upgrade),
                inOrbit: IsInOrbit(),
                modInstalled: RefitModPresence.IsRequiredModPresent(upgrade),
                currentLevel: _owned.LevelOf(upgrade),
                requestedLevel: requestedLevel,
                terminalPresent: terminalPresent,
                cost: cost,
                credits: credits);
            return RefitPurchaseRules.Evaluate(in context);
        }

        // Host: EvaluatePurchase's gates from the same host sources, minus the terminal
        // and credits. The level granted is the ledger's next one, never the caller's.
        private ShipUpgradeGrantResult EvaluateGrant(ShipUpgradeId upgrade, out int grantLevel)
        {
            var context = new RefitGrantContext(
                upgrade: upgrade,
                enabled: IsRefitEnabled(upgrade),
                quotaUnlocked: IsQuotaUnlocked(upgrade),
                inOrbit: IsInOrbit(),
                modInstalled: RefitModPresence.IsRequiredModPresent(upgrade),
                currentLevel: _owned.LevelOf(upgrade));
            return RefitPurchaseRules.EvaluateGrant(in context, out grantLevel);
        }

        private static bool IsQuotaUnlocked(ShipUpgradeId upgrade)
        {
            int completedQuotas = TimeOfDay.Instance != null ? Mathf.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
            return Y4NGZCore.Modules.Quota.QuotaUnlockGates.IsFeatureUnlocked(
                Y4NGZCore.Modules.Quota.QuotaUnlockCategories.ShipUpgrade,
                upgrade.ToString(),
                completedQuotas);
        }

        // Host setting (the upgrade's `Ship Upgrades` Enabled key, or its catalogue default
        // before config binds): a disabled refit is refused and not offered. An unknown upgrade
        // is never enabled.
        private static bool IsRefitEnabled(ShipUpgradeId upgrade)
        {
            return ShipUpgradeCatalog.TryGet(upgrade, out ShipUpgradeDefinition definition)
                && (ShipSystemsBootstrap.GetRefitEnabledEntry(upgrade)?.Value ?? definition.DefaultEnabled);
        }

        // Host: the Starting Upgrades list, read from this host's config at each save
        // load and fired reset. A client never reads its own list; it mirrors the host's ledger.
        private static IReadOnlyList<RefitLevel> ConfiguredStartingUpgrades()
        {
            return StartingUpgrades.Parse(ShipSystemsBootstrap.StartingUpgrades?.Value, WarnStartingUpgrade);
        }

        // Host: a starting upgrade's gates from the same host sources a purchase reads.
        private static StartingUpgradeGate StartingUpgradeGateOf(ShipUpgradeId upgrade)
        {
            return new StartingUpgradeGate(IsRefitEnabled(upgrade), RefitModPresence.IsRequiredModPresent(upgrade), IsQuotaUnlocked(upgrade));
        }

        private static void WarnStartingUpgrade(string message)
        {
            ShipLayoutBootstrap.Log.LogWarning("[ShipSystems.Refit] " + message);
        }

        private static void ReportStartingUpgrade(string message)
        {
            ShipLayoutBootstrap.Log.LogInfo("[ShipSystems.Refit] " + message);
        }

        // Host: the refits this host sells, at their level-one prices. Rebuilt for every
        // RefitState, so a config change reaches clients with the next broadcast. A refit
        // whose upstream mod (catalogue RequiredModGuid) is not loaded is not offered.
        private IReadOnlyList<RefitOffer> BuildHostOffers()
        {
            return RefitPurchaseRules.BuildOffers(IsRefitEnabled, RefitModPresence.IsRequiredModPresent, GetLevelOnePrice);
        }

        // Host: the one place a refit level changes outside a save load or firing reset.
        private void SetRefitLevel(ShipUpgradeId upgrade, int level)
        {
            if (!_owned.SetLevel(upgrade, level))
                return;

            SaveOwnedRefits();

            // ShipUpgradeState consumers in other plugins follow this signal.
            NotifyLevelsChanged();
            // A layout refit is only queued below; the lever transition brackets its rebuild.
            Effects.AfterLedgerChange(null);

            ShipLayoutType target = GetComputedLayout();
            if (IsHostRefitDue(target))
            {
                ShipLayoutBootstrap.Log.LogInfo($"[LGUShipSystems] Layout upgrade {upgrade} level {level} purchased; layout {target} applies at the next start-lever pull or clean ship load.");
                HUDManager.Instance?.DisplayTip("SHIP REFIT AUTHORISED", "Pull the start lever to refit the ship and depart.", isWarning: false);
            }

            BroadcastRefitState();
        }

        // Host: the requested level is judged against this host's own ledger and catalogue and
        // priced from its own config; nothing but the ID and level comes from the buyer.
        private ShipUpgradePurchaseResult ServerPurchaseUpgrade(
            ShipUpgradeId upgrade,
            int requestedLevel,
            Terminal terminal,
            out int cost)
        {
            cost = 0;
            if (!NetworkRole.IsServerFlagSet()) return ShipUpgradePurchaseResult.NetworkUnavailable;

            EnsureSaveLoaded();
            cost = GetUpgradePurchaseCost(upgrade, requestedLevel);
            if (terminal == null)
                terminal = FindObjectOfType<Terminal>();

            ShipUpgradePurchaseResult verdict = EvaluatePurchase(
                upgrade,
                requestedLevel,
                terminalPresent: terminal != null,
                cost: cost,
                credits: terminal != null ? terminal.groupCredits : 0);
            if (verdict != ShipUpgradePurchaseResult.Success)
                return verdict;

            try
            {
                terminal.groupCredits = Mathf.Max(0, terminal.groupCredits - cost);
                try
                {
                    // Vanilla's own replication step. SyncGroupCreditsServerRpc is
                    // declared [ServerRpc] with default ownership, so NGO drops it for anyone but
                    // the Terminal's owner; the host broadcasts with the ClientRpc instead. Solo /
                    // offline needs no replication - the local write above is already the truth.
                    NetworkManager creditsManager = NetworkManager.Singleton;
                    if (terminal.IsSpawned
                        && creditsManager != null
                        && creditsManager.IsListening
                        && creditsManager.IsServer)
                    {
                        terminal.SyncGroupCreditsClientRpc(terminal.groupCredits, terminal.numberOfItemsInDropship);
                    }
                }
                catch (Exception syncEx)
                {
                    if (LogGate.Once("ShipSystems.Refit.creditsSync"))
                        ShipLayoutBootstrap.Log.LogWarning("[LGUShipSystems] Credit sync to clients after a ship upgrade purchase failed; clients may show stale credits until the terminal updates again.");
                    ShipLayoutBootstrap.Log.LogDebug($"[LGUShipSystems] Credit sync after ship upgrade purchase failed: {syncEx.Message}");
                }

                SetRefitLevel(upgrade, requestedLevel);
                ShipLayoutBootstrap.Log.LogInfo($"[LGUShipSystems] Purchased ship upgrade {upgrade} level {requestedLevel} for ${cost}.");
                return ShipUpgradePurchaseResult.Success;
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] Upgrade purchase failed: {ex.Message}");
                return ShipUpgradePurchaseResult.UnknownError;
            }
        }

        /// <summary>
        /// Host: grants the next level of the upgrade named <paramref name="upgradeId"/>
        /// for free. The name, level and gates are judged against this host's own catalogue,
        /// config, phase and ledger as a purchase is; the level then lands through
        /// <see cref="SetRefitLevel"/>, the purchase path (save, level notification, effects, the
        /// refit-due tip and the RefitState broadcast late joiners are answered from). No
        /// terminal, credits or client message is involved, and a layout upgrade only queues its
        /// layout for the start lever. A selectable upgrade (Paint Jobs) is granted ownership only
        /// and never has its selection changed. Granted only once the host ledger holds the level.
        /// </summary>
        internal ShipUpgradeGrantResult ServerGrantUpgrade(string upgradeId)
        {
            if (!NetworkRole.IsServerFlagSet())
            {
                ShipSystemsController.LogVerbose($"Ship upgrade grant '{upgradeId}' ignored: not the host.");
                return ShipUpgradeGrantResult.NotHost;
            }

            EnsureSaveLoaded();
            int grantLevel = 0;
            ShipUpgradeGrantResult result = RefitPurchaseRules.TryResolveUpgradeName(upgradeId, out ShipUpgradeId upgrade)
                ? EvaluateGrant(upgrade, out grantLevel)
                : ShipUpgradeGrantResult.UnknownUpgrade;

            if (result == ShipUpgradeGrantResult.Granted)
            {
                try
                {
                    SetRefitLevel(upgrade, grantLevel);
                }
                catch (Exception ex)
                {
                    // The ledger write is SetRefitLevel's first step; the ledger below decides,
                    // so a level that landed is never reported owed and granted twice.
                    ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] Ship upgrade grant {upgrade} level {grantLevel} failed after the ledger write: {ex.Message}");
                }

                if (_owned.LevelOf(upgrade) != grantLevel)
                    result = ShipUpgradeGrantResult.Unavailable;
            }

            ShipLayoutBootstrap.Log.LogInfo(result == ShipUpgradeGrantResult.Granted
                ? $"[LGUShipSystems] Granted ship upgrade {upgrade} level {grantLevel} for free."
                : $"[LGUShipSystems] Ship upgrade grant '{upgradeId}' not granted: {result}.");
            return result;
        }

        private void ResetRunState()
        {
            // A refit cannot still be placing objects across a round boundary; if the scope
            // is somehow still open its caches point at the previous round's scene.
            ShipLayoutManager.ResetRefitScopeState();
        }

        private void TrackShipPhaseReset()
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null) return;

            bool inShipPhase = sor.inShipPhase;
            if (inShipPhase && !_lastInShipPhase)
            {
                ResetRunState();
                // Rising edge into the ship phase is the safe window a mid-round host
                // layout was waiting for.
                ApplyDeferredReplicatedLayout();
                // A lever armed for a refit whose departure went ahead must not
                // re-enable a later cancel's lever. A held refit resolves on its own.
                _refitLeverArmed = false;
            }
            _lastInShipPhase = inShipPhase;
        }

        /// <summary>
        /// Host only: loads the owned refits from the host save once per save file, then runs the
        /// effects' current pass when it loaded. Clients never read refit save data; their set is
        /// the host's RefitState.
        /// </summary>
        private void EnsureSaveLoaded()
        {
            if (LoadOwnedRefits(force: false))
                Effects.AfterLedgerChange(null);
        }

        /// <summary>
        /// Host only: <see cref="EnsureSaveLoaded"/> without the effect pass, for ship-ready and
        /// the clean ship load, which run their own. <paramref name="force"/> reloads a save already
        /// loaded. True when the ledger was read from the save (or cleared for no save).
        /// </summary>
        private bool LoadOwnedRefits(bool force)
        {
            if (!NetworkRole.IsServerOrNotListening()) return false;

            string saveName = CurrentSaveFileName();
            if (!force && _loadedSaveThisSession && _loadedSaveName == saveName)
                return false;

            _loadedSaveThisSession = true;
            AdvanceRefitLedgerGeneration();
            _loadedSaveName = saveName;

            bool changed;
            if (string.IsNullOrEmpty(saveName))
            {
                changed = _owned.Clear();
            }
            else
            {
                try
                {
                    string raw = ES3.Load<string>(RefitSaveCodec.SaveKey, saveName, defaultValue: string.Empty);
                    changed = _owned.ReplaceWith(RefitSaveCodec.Decode(raw));
                    ShipLayoutBootstrap.Log.LogInfo($"[ShipSystems.Refit] Loaded OwnedRefits '{raw}' from {saveName} as '{RefitSaveCodec.Encode(_owned)}'.");
                }
                catch (Exception ex)
                {
                    ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] Failed to load owned refits: {ex.Message}");
                    return false;
                }

                // The host's Starting Upgrades raise the loaded levels, free, at every
                // save load, folded into changed so clients hear of it even when the save already
                // matched the ledger in memory. Saved at once only to a slot vanilla has saved:
                // vanilla writes FileGameVers only in its own save (GameNetworkManager.SaveGameValues)
                // and the save menu flags a slot without it as "may not be compatible", so a
                // brand-new slot is first written by the next load's raise, a purchase or the
                // fired reset. The clean ship load builds its layout from this ledger after this
                // returns (ApplyOwnedLayoutAtAwake).
                if (StartingUpgrades.Raise(_owned, ConfiguredStartingUpgrades(), StartingUpgradeGateOf, ReportStartingUpgrade))
                {
                    changed = true;
                    if (ES3.KeyExists("FileGameVers", saveName))
                        SaveOwnedRefits();
                }
            }

            if (changed)
            {
                NotifyLevelsChanged();
                BroadcastRefitState();
            }

            return true;
        }

        private void SaveOwnedRefits()
        {
            // A client's currentSaveFileName is their own solo slot; the host's refits must
            // never land there.
            if (!NetworkRole.IsServerOrNotListening()) return;

            string saveName = CurrentSaveFileName();
            if (string.IsNullOrEmpty(saveName)) return;

            try
            {
                string encoded = RefitSaveCodec.Encode(_owned);
                ES3.Save<string>(RefitSaveCodec.SaveKey, encoded, saveName);
                ShipLayoutBootstrap.Log.LogInfo($"[ShipSystems.Refit] Saved OwnedRefits '{encoded}' to {saveName}.");
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] Failed to save owned refits: {ex.Message}");
            }
        }

        // Host: the lever refit. The departure waits in _hold; the transition's
        // own tip stands in for a start warning.
        private void BeginLeverRefit(ShipLayoutType target)
        {
            _hold.Begin(target);
            _refitLeverArmed = true;

            // The side is read once for this refit and carried to every machine with it.
            WiderShipSide side = LatchHostWiderSide(target);
            if (!StartLocalRefitTransition(target, side))
            {
                // Like a refit that failed under the blackout: not retried before the next
                // clean ship load, and the next resolution resets the lever.
                MarkHostRefitFailed(target);
                _hold.ReportOutcome(target, succeeded: false);
                BroadcastRefitState();
                HUDManager.Instance?.DisplayTip("SHIP REFIT FAILED", RefitFailedTip, isWarning: true);
                ShipLayoutBootstrap.Log.LogWarning($"[ShipRefit] Refit transition for layout {target} did not start; it is not retried before the next clean ship load.");
                return;
            }

            ShipLayoutBootstrap.Log.LogInfo($"[LGUShipSystems] Started ship refit transition for layout {target} (side {side}); the departure waits for it.");
            BroadcastRefitTransition(target, side);
            BroadcastRefitState();
        }

        /// <summary>
        /// Host slow tick: once the held refit's transition has ended, acts on its
        /// outcome exactly once. Success re-runs the vanilla lever start, which the start prefix
        /// lets through because the refit is no longer due; a failed or missing outcome, or
        /// a start vanilla refuses, returns the lever un-pulled on every machine.
        /// </summary>
        private void ResolveDepartureHold()
        {
            if (!_hold.IsHolding)
                return;

            StartOfRound sor = StartOfRound.Instance;
            ShipLayoutType layout = _hold.Layout;
            // Travel does not count as leaving: vanilla refuses a start mid-travel, and the
            // lever reset is what clears the pulled lever and its start effects.
            bool stillInOrbit = sor != null && sor.inShipPhase && !sor.beganLoadingNewLevel;
            RefitHoldAction action = _hold.Resolve(ShipRefitTransition.IsRunning, stillInOrbit);
            if (_hold.IsHolding)
                return;

            if (action == RefitHoldAction.None)
            {
                ShipLayoutBootstrap.Log.LogInfo($"[ShipRefit] Refit {layout} hold released: the ship is no longer waiting in orbit.");
                return;
            }

            if (action == RefitHoldAction.ResetLeverAfterLostRefit)
            {
                // Like a reported failure, so the next pull departs instead of re-running a refit
                // that may be half applied. The lever reset below must run even if the broadcast
                // or tip throws; a layout that did install is not announced as failed.
                MarkHostRefitFailed(layout);
                try
                {
                    BroadcastRefitState();
                    if (_appliedLayoutThisSession == layout)
                    {
                        ShipLayoutBootstrap.Log.LogWarning($"[ShipRefit] Refit {layout} installed but ended without an outcome; start lever reset.");
                    }
                    else
                    {
                        HUDManager.Instance?.DisplayTip("SHIP REFIT FAILED", RefitFailedTip, isWarning: true);
                        ShipLayoutBootstrap.Log.LogWarning($"[ShipRefit] Refit {layout} ended without an outcome; it is not retried before the next clean ship load.");
                    }
                }
                catch (Exception ex)
                {
                    ShipLayoutBootstrap.Log.LogWarning($"[ShipRefit] Lost refit {layout} bookkeeping failed: {ex.Message}");
                }
            }

            StartMatchLever lever = FindObjectOfType<StartMatchLever>();
            if (lever == null)
            {
                ShipLayoutBootstrap.Log.LogWarning($"[ShipRefit] Refit {layout} hold released with no start lever to {(action == RefitHoldAction.ResumeDeparture ? "resume" : "reset")}.");
                return;
            }

            if (action == RefitHoldAction.ResumeDeparture)
            {
                string error = string.Empty;
                try
                {
                    lever.StartGame();
                }
                catch (Exception ex)
                {
                    // A throw past beganLoadingNewLevel (a foreign StartGame patch) still departs.
                    error = $" ({ex.GetType().Name}: {ex.Message})";
                }

                if (RefitDepartureRules.AfterResume(sor.beganLoadingNewLevel, _hold.IsHolding) == RefitHoldAction.None)
                {
                    ShipLayoutBootstrap.Log.LogInfo(_hold.IsHolding
                        ? $"[ShipRefit] Refit {layout} installed; refit {_hold.Layout} now holds the departure{error}."
                        : $"[ShipRefit] Refit {layout} installed; departure resumed{error}.");
                    return;
                }

                ShipLayoutBootstrap.Log.LogWarning($"[ShipRefit] Refit {layout} installed but vanilla refused the departure{error}; start lever reset.");
            }
            else
            {
                ShipLayoutBootstrap.Log.LogInfo($"[ShipRefit] Refit {layout} did not install; start lever reset.");
            }

            // Vanilla's own cancel RPC: every machine, the host included, runs CancelStartGame,
            // and the CancelStartGame postfix enables the lever wherever it was held.
            try
            {
                lever.CancelStartGameClientRpc();
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log.LogWarning($"[ShipRefit] Start lever reset failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Clean ship load. Each StartOfRound.Awake is a fresh scene with vanilla
        /// geometry; the host builds its owned target here, retrying once at Start.
        /// </summary>
        internal void ApplyOwnedLayoutAtAwake(StartOfRound sor)
        {
            // ShipCommandController is DontDestroyOnLoad, so its per-scene state persists
            // across main-menu transitions and is reset here.
            _appliedLayoutThisSession = ShipLayoutType.Vanilla;
            _appliedWiderSideThisSession = WiderShipSide.Both;
            _replicatedSideMismatchLogged = false;
            _failedRefitTarget = ShipLayoutType.Vanilla;
            _deferLayoutApply = false;
            _refitTransitionQueued = false;
            _hold.Clear();
            _refitLeverArmed = false;
            _nextReplicatedLayoutApplyAt = 0f;
            _deferredReplicatedLayout = ShipLayoutType.Vanilla;
            _replicatedLayoutBlockedByMissingMod = ShipLayoutType.Vanilla;
            // The scene reloaded with vanilla ship geometry, so the cached layout id has
            // to follow it back to Vanilla or a host-after-client session keeps reporting
            // the previous session's layout to the wall/monitor placement code.
            ShipLayoutManager.CurrentLayout = ShipLayoutType.Vanilla;
            ShipLayoutManager.CurrentWiderSide = WiderShipSide.Both;

            // A client's refits and geometry are the host's: drop whatever this
            // machine held and ask the host again.
            if (!NetworkRole.IsServerOrNotListening())
            {
                ClearHostMirror();
                _joinSync.Reset();
                if (Effects.ClearLedger())
                    NotifyLevelsChanged();
                return;
            }

            // The clean load's effect pass follows its layout below, or the Start retry's.
            LoadOwnedRefits(force: true);

            if (sor == null || sor.elevatorTransform == null)
            {
                ShipLayoutBootstrap.Log.LogWarning("[LGUShipSystems] StartOfRound not ready at Awake; will retry at Start.");
                _deferLayoutApply = true;
                return;
            }

            // A fresh ship scene the effects have not seen: the bracket when the owned layout
            // builds, otherwise one current pass.
            Effects.AfterLedgerChange(() =>
            {
                if (!TryApplyOwnedLayoutAtCleanLoad(sor, "Awake"))
                {
                    ShipLayoutBootstrap.Log.LogWarning("[LGUShipSystems] Owned layout apply failed at Awake; will retry at Start.");
                    _deferLayoutApply = true;
                }
            });
        }

        internal void ApplyOwnedLayoutAtStart(StartOfRound sor)
        {
            if (!_deferLayoutApply) return;
            _deferLayoutApply = false;
            if (!NetworkRole.IsServerOrNotListening()) return;

            // The deferred clean load's effect pass, as at Awake.
            Effects.AfterLedgerChange(() =>
            {
                if (sor == null || sor.elevatorTransform == null)
                {
                    ShipLayoutBootstrap.Log.LogWarning("[LGUShipSystems] StartOfRound not ready at Start; the owned layout waits for the start-lever refit.");
                    return;
                }

                if (!TryApplyOwnedLayoutAtCleanLoad(sor, "Start"))
                    ShipLayoutBootstrap.Log.LogWarning("[LGUShipSystems] Owned layout apply failed at Start; the start-lever refit will retry it.");
            });
        }

        private bool TryApplyOwnedLayoutAtCleanLoad(StartOfRound sor, string phase)
        {
            ShipLayoutType target = GetComputedLayout();
            if (target == ShipLayoutType.Vanilla)
                return true;

            WiderShipSide side = LatchHostWiderSide(target);
            ShipLayoutBootstrap.Log.LogInfo($"[LGUShipSystems] Applying owned layout {target} (side {side}) at {phase}.");
            if (!Effects.RunLayoutOperation(() => ShipLayoutManager.TryApplyLayoutWithSafeguards(target, side, sor)))
                return false;

            _appliedLayoutThisSession = target;
            _appliedWiderSideThisSession = ShipLayoutManager.CurrentWiderSide;
            StartCoroutine(DelayedLayoutObjectRefresh(target, _appliedWiderSideThisSession));
            BroadcastRefitState();
            return true;
        }

        /// <summary>
        /// Host: the Wider Ship side a build of <paramref name="layout"/> extends, read once per
        /// build from Wider Ship's own Extended Side. 2 Story Ship has no one-side wider hull, so the
        /// combined layout builds Both; that fallback is logged once a session.
        /// </summary>
        private WiderShipSide LatchHostWiderSide(ShipLayoutType layout)
        {
            if (layout != ShipLayoutType.Wider && layout != ShipLayoutType.WiderAndTwoStory)
                return WiderShipSide.Both;

            WiderShipSide configured = ShipLayoutModIntegration.ReadConfiguredWiderSide();
            if (layout == ShipLayoutType.WiderAndTwoStory && configured != WiderShipSide.Both && !_twoStorySideFallbackLogged)
            {
                _twoStorySideFallbackLogged = true;
                ShipLayoutBootstrap.Log.LogWarning(
                    $"[LGUShipSystems] Wider Ship's Extended Side is {configured}, but 2 Story Ship needs the hull wide on both sides; the combined refit builds Both.");
            }

            return WiderShipSideRules.Effective(layout, configured);
        }

        /// <summary>
        /// Builds this controller's named-message latch: the five refit handlers, then the
        /// turret's (<see cref="ShipTurret.NetworkHandlers"/>), so a client that sends
        /// <c>RefitStateRequest</c> can already read the <c>TurretState</c> in the reply.
        ///
        /// <para><see cref="NamedMessageRegistration"/> is the single copy of the latch. It keys on the
        /// <see cref="CustomMessagingManager"/>, which NGO builds fresh on every
        /// <c>StartHost</c>/<c>StartClient</c> while <c>NetworkManager.Singleton</c> lives for the
        /// whole process, so the handlers attach again in each lobby of a session.</para>
        ///
        /// <para>The detach and the log subscription are released with the layout module's
        /// <see cref="ShipLayoutBootstrap.Registrations"/> on teardown.</para>
        /// </summary>
        private NamedMessageRegistration BuildNetworkHandlers()
        {
            var handlers = new List<NamedMessageHandler>
            {
                new NamedMessageHandler(MsgRefitStateRequest, OnReceiveRefitStateRequest),
                new NamedMessageHandler(MsgRefitState, OnReceiveRefitState),
                new NamedMessageHandler(MsgRefitPurchaseRequest, OnReceiveRefitPurchaseRequest),
                new NamedMessageHandler(MsgRefitPurchaseResult, OnReceiveRefitPurchaseResult),
                new NamedMessageHandler(MsgRefitTransition, OnReceiveRefitTransition),
            };
            handlers.AddRange(ShipTurret.NetworkHandlers);
            var registration = new NamedMessageRegistration("ship command", handlers.ToArray());

            Action<NetworkManager> onRegistered = _ => ShipSystemsController.LogVerbose("Network handlers registered.");
            registration.Registered += onRegistered;

            ShipLayoutBootstrap.Registrations.Add("ship refit named messages", () =>
            {
                registration.Registered -= onRegistered;
                registration.Detach();
                if (ReferenceEquals(_networkHandlers, registration))
                    _networkHandlers = null;
            });
            return registration;
        }

        /// <summary>
        /// Safe to call every frame; the latch decides whether anything happens.
        /// </summary>
        private NamedMessageRegistration NetworkHandlers =>
            _networkHandlers ?? (_networkHandlers = BuildNetworkHandlers());

        private void EnsureNetworkHandlers()
        {
            NetworkHandlers.EnsureRegistered();
            EnsureEnabledWatch();
        }

        private void UnregisterNetworkHandlers()
        {
            _networkHandlers?.Detach();
            ReleaseEnabledWatch();
        }

        /// <summary>
        /// Host: follows each upgrade's Enabled key, so toggling it moves that upgrade's effect
        /// to its host-effective level at once. Safe to call every slow tick; a
        /// client holds no watch.
        /// </summary>
        private void EnsureEnabledWatch()
        {
            if (!NetworkRole.IsServerOrNotListening())
            {
                ReleaseEnabledWatch();
                return;
            }

            if (_watchedEnabledEntries.Count > 0)
                return;

            IReadOnlyList<ShipUpgradeDefinition> upgrades = ShipUpgradeCatalog.All;
            for (int i = 0; i < upgrades.Count; i++)
            {
                ConfigEntry<bool> entry = ShipSystemsBootstrap.GetRefitEnabledEntry(upgrades[i].Id);
                if (entry == null)
                    continue;

                entry.SettingChanged += OnRefitEnabledChanged;
                _watchedEnabledEntries.Add(entry);
            }
        }

        private void ReleaseEnabledWatch()
        {
            for (int i = 0; i < _watchedEnabledEntries.Count; i++)
                _watchedEnabledEntries[i].SettingChanged -= OnRefitEnabledChanged;
            _watchedEnabledEntries.Clear();
        }

        // Host: the ledger keeps its levels; only what the host offers moved. Clients follow from
        // the broadcast's offers.
        private void OnRefitEnabledChanged(object sender, EventArgs args)
        {
            if (!NetworkRole.IsServerOrNotListening()) return;

            Effects.AfterLedgerChange(null);
            BroadcastRefitState();
        }

        private void BroadcastRefitState()
        {
            SendRefitState(null);
        }

        /// <summary>
        /// Host: sends the full refit state to one client (a join reply) or to everyone (a
        /// change). Payload: <c>int length</c>, then <see cref="RefitStateMessage.ToWire"/>, then
        /// the side of the Wider hull built here (<see cref="RefitSideWire"/>).
        /// </summary>
        private void SendRefitState(ulong? targetClientId)
        {
            if (!NetworkRole.IsServerFlagSet()) return;

            ShipLayoutType target = GetComputedLayout();
            RefitStateMessage state = RefitStateMessage.FromHost(
                _owned, BuildHostOffers(), _appliedLayoutThisSession, target, IsLocalRefitActive(), IsHostRefitDue(target));
            int[] wire = state.ToWire();
            using (FastBufferWriter writer = new FastBufferWriter(sizeof(int) * (wire.Length + 1) + RefitSideWire.Size, Allocator.Temp))
            {
                writer.WriteValueSafe(wire.Length);
                for (int i = 0; i < wire.Length; i++)
                    writer.WriteValueSafe(wire[i]);
                writer.WriteValueSafe(RefitSideWire.Encode(_appliedWiderSideThisSession));

                if (targetClientId.HasValue)
                {
                    NamedMessages.SendToClient(MsgRefitState, targetClientId.Value, writer);
                }
                else
                {
                    _lastBroadcastRefitActive = state.RefitActive;
                    NamedMessages.SendToAll(MsgRefitState, writer);
                }
            }
        }

        // The refit-active flag falls when the blackout transition ends, after the refit's own
        // finish broadcast; this sends that edge.
        private void BroadcastRefitActiveEdge()
        {
            if (IsLocalRefitActive() != _lastBroadcastRefitActive)
                BroadcastRefitState();
        }

        /// <summary>Host: starts the refit blackout everywhere. Payload: the layout int, then the side it builds.</summary>
        private void BroadcastRefitTransition(ShipLayoutType layout, WiderShipSide side)
        {
            if (!NetworkRole.IsServerFlagSet()) return;

            using (FastBufferWriter writer = new FastBufferWriter(sizeof(int) + RefitSideWire.Size, Allocator.Temp))
            {
                writer.WriteValueSafe((int)layout);
                writer.WriteValueSafe(RefitSideWire.Encode(side));
                NamedMessages.SendToAll(MsgRefitTransition, writer);
            }
        }

        /// <summary>
        /// Client: asks the host for its refit state until the first answer arrives (join, and
        /// again after each StartOfRound.Awake or disconnect), paced by <see cref="RefitJoinSync"/>.
        /// </summary>
        private void RequestHostRefitState()
        {
            if (_joinSync.HasHostState) return;

            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || nm.IsServer || !nm.IsListening || !nm.IsConnectedClient) return;
            if (!NetworkHandlers.IsRegistered) return;
            if (!_joinSync.ShouldRequest(Time.unscaledTime)) return;

            using (FastBufferWriter writer = new FastBufferWriter(1, Allocator.Temp))
            {
                NamedMessages.SendToServer(MsgRefitStateRequest, writer);
            }
        }

        // Wire: [id, requestedLevel].
        private void SendRefitPurchaseRequest(ShipUpgradeId upgrade, int requestedLevel)
        {
            using (FastBufferWriter writer = new FastBufferWriter(sizeof(int) * 2, Allocator.Temp))
            {
                int id = (int)upgrade;
                writer.WriteValueSafe(id);
                writer.WriteValueSafe(requestedLevel);
                NamedMessages.SendToServer(MsgRefitPurchaseRequest, writer);
            }
        }

        // Wire: [result, id, level, cost, credits].
        private void SendRefitPurchaseResult(
            ulong targetClientId,
            ShipUpgradePurchaseResult result,
            int upgradeId,
            int level,
            int cost,
            int credits)
        {
            using (FastBufferWriter writer = new FastBufferWriter(sizeof(int) * 5, Allocator.Temp))
            {
                writer.WriteValueSafe((int)result);
                writer.WriteValueSafe(upgradeId);
                writer.WriteValueSafe(level);
                writer.WriteValueSafe(cost);
                writer.WriteValueSafe(credits);
                NamedMessages.SendToClient(MsgRefitPurchaseResult, targetClientId, writer);
            }
        }

        private void OnReceiveRefitStateRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsServerFlagSet()) return;

            EnsureSaveLoaded();
            SendRefitState(senderClientId);
            ShipTurret.SendStateTo(senderClientId);
        }

        private void OnReceiveRefitState(ulong senderClientId, FastBufferReader reader)
        {
            // The host authored this state; its own broadcast loops back and is ignored.
            if (!NamedMessages.IsServerMessage(senderClientId) || NetworkRole.IsServerOrNotListening()) return;

            int[] payload;
            WiderShipSide hostSide;
            try
            {
                reader.ReadValueSafe(out int length);
                if (length < 0 || length > RefitStateMessage.MaxWireLength)
                {
                    ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] Ignored refit state with {length} values.");
                    return;
                }

                payload = new int[length];
                for (int i = 0; i < length; i++)
                    reader.ReadValueSafe(out payload[i]);

                // The host's Wider side follows the counted ints; a payload without it reads as Both.
                bool sidePresent = RefitSideWire.IsPresent(reader.Length - reader.Position);
                int rawSide = 0;
                if (sidePresent)
                    reader.ReadValueSafe(out rawSide);
                hostSide = RefitSideWire.Decode(sidePresent, rawSide);
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] malformed refit state: {ex.Message}");
                return;
            }

            if (!RefitStateMessage.TryFromWire(payload, out RefitStateMessage state))
            {
                ShipLayoutBootstrap.Log.LogWarning("[LGUShipSystems] Ignored invalid refit state.");
                return;
            }

            bool changed = _owned.ReplaceWith(state.Owned);
            _hostState = state;
            _hostWiderSide = hostSide;
            _joinSync.OnHostState();

            // The host's state is the client's only source of levels; the battery
            // station follows the same signal the host raises.
            if (changed)
                NotifyLevelsChanged();
            // The replicated build's bracket when the snapshot builds the layout now, otherwise
            // one current pass.
            Effects.AfterLedgerChange(ApplyReplicatedLayout);
        }

        /// <summary>
        /// Client-side convergence on the host's applied layout and Wider side. Idempotent:
        /// the pair applied on this scene load is tracked in <see cref="_appliedLayoutThisSession"/>
        /// and <see cref="_appliedWiderSideThisSession"/> (reset in StartOfRound.Awake), so a repeated
        /// state never rebuilds geometry twice. Runs on each RefitState and from the client's slow
        /// tick, which retries a failed apply.
        /// </summary>
        private void ApplyReplicatedLayout()
        {
            // The host authored this state; it must not re-apply its own layout.
            if (NetworkRole.IsServerOrNotListening()) return;

            ShipLayoutType hostApplied = _hostState != null ? _hostState.Applied : ShipLayoutType.Vanilla;
            WiderShipSide hostSide = WiderShipSideRules.Effective(hostApplied, _hostWiderSide);
            if (hostApplied == ShipLayoutType.Vanilla
                || (hostApplied == _appliedLayoutThisSession && hostSide == _appliedWiderSideThisSession))
            {
                // Nothing outstanding: either the host has no layout to replicate or this
                // machine already matches it.
                _deferredReplicatedLayout = ShipLayoutType.Vanilla;
                return;
            }

            // The host's hull is this one on another side. The standing hull stays until the
            // next clean ship load (no rebuild in place, no safeguard teleport); logged once.
            if (hostApplied == _appliedLayoutThisSession)
            {
                WarnReplicatedSideMismatch(hostApplied, hostSide);
                _deferredReplicatedLayout = ShipLayoutType.Vanilla;
                return;
            }

            // An in-lobby refit owns the apply: it runs under the blackout transition
            // started by RefitTransition. Let it finish rather than rebuilding
            // geometry underneath it.
            if ((_hostState != null && _hostState.RefitActive) || IsLocalRefitActive()) return;

            // Permanent failure, not a transient one: this machine does not have the mod
            // whose bundle the layout is built from, so no number of retries will ever
            // build it. Warn once, keep the vanilla ship, and stop attempting.
            if (ShipLayoutManager.TryGetMissingLayoutMod(hostApplied, out string missingModName))
            {
                WarnHostLayoutNeedsMissingMod(hostApplied, missingModName);
                return;
            }
            _replicatedLayoutBlockedByMissingMod = ShipLayoutType.Vanilla;

            // Every host-side apply path runs at a scene load or in orbit, never
            // mid-round: TryApplyLayoutWithSafeguards teleports the crew 30 m above the
            // ship and disables their CharacterController, which is catastrophic while
            // they are on a moon. A host layout that arrives mid-round is held until the
            // next ship phase.
            if (!IsInOrbit())
            {
                if (_deferredReplicatedLayout != hostApplied)
                {
                    _deferredReplicatedLayout = hostApplied;
                    ShipLayoutBootstrap.Log.LogInfo(
                        $"[LGUShipSystems] Replicated host layout {hostApplied} deferred: the ship is not in orbit. " +
                        "It will be applied when the ship next returns to orbit.");
                }
                return;
            }

            if (Time.realtimeSinceStartup < _nextReplicatedLayoutApplyAt) return;

            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.elevatorTransform == null)
            {
                _nextReplicatedLayoutApplyAt = Time.realtimeSinceStartup + 2f;
                return;
            }

            _deferredReplicatedLayout = ShipLayoutType.Vanilla;
            _nextReplicatedLayoutApplyAt = Time.realtimeSinceStartup + 5f;
            ShipLayoutBootstrap.Log.LogInfo($"[LGUShipSystems] Applying replicated host layout {hostApplied} (side {hostSide}) on this client.");
            if (Effects.RunLayoutOperation(() => ShipLayoutManager.TryApplyLayoutWithSafeguards(hostApplied, hostSide, sor)))
            {
                _appliedLayoutThisSession = hostApplied;
                _appliedWiderSideThisSession = ShipLayoutManager.CurrentWiderSide;
                ShipLayoutManager.CurrentLayout = hostApplied;
                ShipLayoutRefresh.RefreshAllLguReferences();
                StartCoroutine(DelayedLayoutObjectRefresh(hostApplied, _appliedWiderSideThisSession));
                ShipLayoutBootstrap.Log.LogInfo($"[LGUShipSystems] Replicated layout {hostApplied} (side {_appliedWiderSideThisSession}) applied.");
            }
            else
            {
                ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] Replicated layout {hostApplied} failed to apply; retrying in 5 s.");
            }
        }

        private void WarnReplicatedSideMismatch(ShipLayoutType layout, WiderShipSide hostSide)
        {
            if (_replicatedSideMismatchLogged) return;
            _replicatedSideMismatchLogged = true;
            ShipLayoutBootstrap.Log.LogWarning(
                $"[LGUShipSystems] The host's {layout} hull extends {hostSide}, but this machine's extends {_appliedWiderSideThisSession}; keeping it until the next clean ship load.");
        }

        /// <summary>
        /// Drains the host layout that <see cref="ApplyReplicatedLayout"/> held back because it
        /// arrived mid-round. Called on the rising edge into the ship phase, which is the same
        /// window the host's own apply paths use.
        /// </summary>
        private void ApplyDeferredReplicatedLayout()
        {
            if (NetworkRole.IsServerOrNotListening()) return;
            if (_deferredReplicatedLayout == ShipLayoutType.Vanilla) return;

            ShipLayoutBootstrap.Log.LogInfo($"[LGUShipSystems] Ship reached orbit; applying deferred host layout {_deferredReplicatedLayout}.");
            _nextReplicatedLayoutApplyAt = 0f;
            ApplyReplicatedLayout();
        }

        private void WarnHostLayoutNeedsMissingMod(ShipLayoutType hostLayout, string missingModName)
        {
            if (_replicatedLayoutBlockedByMissingMod == hostLayout) return;

            _replicatedLayoutBlockedByMissingMod = hostLayout;
            ShipLayoutBootstrap.Log.LogWarning(
                $"[LGUShipSystems] The host is running ship layout {hostLayout}, which requires \"{missingModName}\". " +
                "That mod is not installed on this client, so the vanilla ship layout is kept here. " +
                $"Install {missingModName} to match the host's ship.");
        }

        /// <summary>
        /// Host: a client's terminal purchase, <c>[id, requestedLevel]</c>. Every request gets a
        /// result; an unknown ID or a level this host's ledger and catalogue do not allow is
        /// NotAvailable, and a malformed request reads as level 0, which is never requestable.
        /// </summary>
        private void OnReceiveRefitPurchaseRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsServerFlagSet()) return;

            int idValue = 0;
            int requestedLevel = 0;
            try
            {
                reader.ReadValueSafe(out idValue);
                reader.ReadValueSafe(out requestedLevel);
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] malformed purchase request from client {senderClientId}: {ex.Message}");
            }

            Terminal terminal = FindObjectOfType<Terminal>();
            ShipUpgradePurchaseResult result = ServerPurchaseUpgrade((ShipUpgradeId)idValue, requestedLevel, terminal, out int cost);
            int credits = terminal != null ? terminal.groupCredits : 0;
            SendRefitPurchaseResult(senderClientId, result, idValue, requestedLevel, cost, credits);
        }

        private void OnReceiveRefitPurchaseResult(ulong senderClientId, FastBufferReader reader)
        {
            if (!NamedMessages.IsServerMessage(senderClientId)) return;

            try
            {
                reader.ReadValueSafe(out int resultValue);
                reader.ReadValueSafe(out int idValue);
                reader.ReadValueSafe(out int level);
                reader.ReadValueSafe(out int cost);
                reader.ReadValueSafe(out int credits);

                ShipUpgradePurchaseResult result = Enum.IsDefined(typeof(ShipUpgradePurchaseResult), resultValue)
                    ? (ShipUpgradePurchaseResult)resultValue
                    : ShipUpgradePurchaseResult.UnknownError;
                ShipUpgradeId upgrade = (ShipUpgradeId)idValue;
                bool success = result == ShipUpgradePurchaseResult.Success;
                string text = FormatPurchaseResult(result, upgrade, cost, credits);
                HUDManager.Instance?.DisplayTip(
                    success ? "UPGRADE INSTALLED" : "UPGRADE DENIED",
                    text,
                    isWarning: !success);
                RefitPurchaseResultReceived?.Invoke(upgrade, level, text);
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] malformed purchase result: {ex.Message}");
            }
        }

        private void OnReceiveRefitTransition(ulong senderClientId, FastBufferReader reader)
        {
            // The host started its own transition before broadcasting it.
            if (!NamedMessages.IsServerMessage(senderClientId) || NetworkRole.IsServerOrNotListening()) return;

            // The host held its lever pull for this refit, and every lever is pulled
            // and disabled with it. Armed whatever this machine renders, so the host's lever
            // reset enables it here too.
            _refitLeverArmed = true;

            int raw;
            WiderShipSide side;
            try
            {
                reader.ReadValueSafe(out raw);

                // The side the host builds follows the layout; a message without it reads as Both.
                bool sidePresent = RefitSideWire.IsPresent(reader.Length - reader.Position);
                int rawSide = 0;
                if (sidePresent)
                    reader.ReadValueSafe(out rawSide);
                side = RefitSideWire.Decode(sidePresent, rawSide);
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] malformed refit transition message: {ex.Message}");
                return;
            }

            if (!Enum.IsDefined(typeof(ShipLayoutType), raw))
            {
                ShipLayoutBootstrap.Log.LogWarning($"[LGUShipSystems] Ignored refit transition for unknown layout {raw}.");
                return;
            }

            ShipLayoutType layout = (ShipLayoutType)raw;

            // Only the ship phase may rebuild geometry; outside it the state broadcast after
            // the refit carries the result.
            if (!IsInOrbit())
            {
                ShipLayoutBootstrap.Log.LogInfo($"[LGUShipSystems] Refit transition to {layout} ignored: the ship is not in orbit.");
                return;
            }

            if (ShipLayoutManager.TryGetMissingLayoutMod(layout, out string missingModName))
            {
                WarnHostLayoutNeedsMissingMod(layout, missingModName);
                return;
            }

            StartLocalRefitTransition(layout, side);
        }

        // True when the transition is running on return. side: the Wider Ship side the refit builds.
        private bool StartLocalRefitTransition(ShipLayoutType layout, WiderShipSide side)
        {
            // A transition already on screen owns the apply; the host's state carries the result.
            if (ShipRefitTransition.IsRunning)
                return false;

            _refitTransitionQueued = true;
            try
            {
                ShipRefitTransition.Begin(layout, () => RunLocalRefit(layout, side));
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log.LogError($"[ShipRefit] Refit transition failed to start: {ex.Message}");
            }

            // Begin sets the transition running before it returns (the first step of its
            // coroutine runs inside StartCoroutine), so not running here means it never started.
            if (!ShipRefitTransition.IsRunning)
            {
                _refitTransitionQueued = false;
                return false;
            }

            // The tip belongs on the local start path, which the host reaches
            // directly and clients reach through OnReceiveRefitTransition, alongside the
            // COMPLETE/FAILED tips that already fire on both.
            HUDManager.Instance?.DisplayTip("SHIP REFIT", "Structural retrofit in progress. The ship departs when it is done.", isWarning: false);
            return true;
        }

        private IEnumerator RunLocalRefit(ShipLayoutType layout, WiderShipSide side)
        {
            yield return new WaitForSecondsRealtime(0.1f);

            if (layout == ShipLayoutType.Vanilla)
            {
                ShipLayoutBootstrap.Log.LogWarning("[ShipRefit] Refit transition requested vanilla layout; nothing to apply.");
                _refitTransitionQueued = false;
                yield break;
            }

            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.elevatorTransform == null)
            {
                ShipLayoutBootstrap.Log.LogWarning("[ShipRefit] Refit aborted: StartOfRound or elevatorTransform unavailable.");
                _refitTransitionQueued = false;
                MarkHostRefitFailed(layout);
                ReportHeldRefitOutcome(layout, succeeded: false);
                BroadcastRefitState();
                yield return new WaitForSecondsRealtime(1.0f);
                yield break;
            }

            bool success = false;
            try
            {
                ShipLayoutBootstrap.Log.LogInfo($"[ShipRefit] Applying layout {layout} (side {side}) under blackout without scene reload.");
                success = Effects.RunLayoutOperation(() => ShipLayoutManager.TryApplyLayoutWithSafeguards(layout, side, sor));
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log.LogError($"[ShipRefit] Refit layout apply threw: {ex.Message}");
                ShipLayoutBootstrap.Log.LogError(ex.StackTrace);
            }

            RestorePlayersAfterRefit(sor);
            _refitTransitionQueued = false;

            if (success)
            {
                _appliedLayoutThisSession = layout;
                _appliedWiderSideThisSession = ShipLayoutManager.CurrentWiderSide;
                ShipLayoutManager.CurrentLayout = layout;
                ShipLayoutRefresh.RefreshAllLguReferences();
                StartCoroutine(DelayedLayoutObjectRefresh(layout, _appliedWiderSideThisSession));
                ReportHeldRefitOutcome(layout, succeeded: true);
                BroadcastRefitState();
                HUDManager.Instance?.DisplayTip("SHIP REFIT COMPLETE", "Structural retrofit installed.", isWarning: false);
                ShipLayoutBootstrap.Log.LogInfo($"[ShipRefit] Layout {layout} applied successfully without scene reload.");
                yield return new WaitForSecondsRealtime(0.75f);
            }
            else
            {
                MarkHostRefitFailed(layout);
                ReportHeldRefitOutcome(layout, succeeded: false);
                BroadcastRefitState();
                HUDManager.Instance?.DisplayTip("SHIP REFIT FAILED", RefitFailedTip, isWarning: true);
                ShipLayoutBootstrap.Log.LogWarning($"[ShipRefit] Layout {layout} failed; it is not retried before the next clean ship load.");
                yield return new WaitForSecondsRealtime(1.25f);
            }
        }

        private IEnumerator DelayedLayoutObjectRefresh(ShipLayoutType layout, WiderShipSide side)
        {
            // The five passes share one resolve scope, so each ship object is looked
            // up once per pass and the heap scan behind a miss runs once for the whole refit
            // instead of once per missing name per pass. The scope also collapses the
            // per-object placement chatter into a single summary line when it closes.
            ShipLayoutManager.BeginRefitScope();
            try
            {
                yield return null;
                RefreshLayoutObjectPlacements(layout, side);

                yield return new WaitForSecondsRealtime(0.35f);
                RefreshLayoutObjectPlacements(layout, side);

                yield return new WaitForSecondsRealtime(1.0f);
                RefreshLayoutObjectPlacements(layout, side);

                yield return new WaitForSecondsRealtime(2.0f);
                RefreshLayoutObjectPlacements(layout, side);

                yield return new WaitForSecondsRealtime(3.0f);
                RefreshLayoutObjectPlacements(layout, side);
            }
            finally
            {
                ShipLayoutManager.EndRefitScope();
            }
        }

        private static void RefreshLayoutObjectPlacements(ShipLayoutType layout, WiderShipSide side)
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null || sor.elevatorTransform == null) return;
            ShipLayoutManager.RefreshLayoutObjectPlacements(layout, side, sor);
        }

        private static void RestorePlayersAfterRefit(StartOfRound sor)
        {
            PlayerControllerB[] players = sor != null ? sor.allPlayerScripts : null;
            if (players == null) return;

            PlayerControllerB localPlayer = GameNetworkManager.Instance != null
                ? GameNetworkManager.Instance.localPlayerController
                : null;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player == null || player.isPlayerDead) continue;

                try
                {
                    CharacterController cc = player.GetComponent<CharacterController>();
                    if (cc != null)
                    {
                        cc.detectCollisions = true;
                        cc.enabled = true;
                    }

                    if (player.thisController != null)
                    {
                        player.thisController.detectCollisions = true;
                        player.thisController.enabled = true;
                    }

                    if (player == localPlayer || player.IsOwner)
                    {
                        player.disableMoveInput = false;
                        player.inSpecialInteractAnimation = false;
                        player.isMovementHindered = 0;
                    }
                }
                catch (Exception ex)
                {
                    ShipLayoutBootstrap.Log.LogWarning($"[ShipRefit] Player restore failed for {player.playerUsername}: {ex.Message}");
                }
            }
        }

        private bool IsLocalRefitActive()
        {
            return _refitTransitionQueued || ShipRefitTransition.IsRunning;
        }

        // Host: its own transition, or a departure still held for one. Client: the host's
        // RefitActive.
        private bool IsRefitInProgress()
        {
            return NetworkRole.IsServerOrNotListening()
                ? IsLocalRefitActive() || _hold.IsHolding
                : _hostState != null && _hostState.RefitActive;
        }

        // Host: its own refit-due rule. Client: the host's RefitDue.
        private bool IsRefitQueued()
        {
            return NetworkRole.IsServerOrNotListening()
                ? IsHostRefitDue(GetComputedLayout())
                : _hostState != null && _hostState.RefitDue;
        }

        private bool IsHostRefitDue(ShipLayoutType target)
        {
            return RefitLayoutRules.IsRefitDue(_appliedLayoutThisSession, target, _failedRefitTarget);
        }

        // Clients run the same refit from RefitTransition but never decide whether it is due.
        private void MarkHostRefitFailed(ShipLayoutType layout)
        {
            if (NetworkRole.IsServerOrNotListening())
                _failedRefitTarget = layout;
        }

        // Host: the lever refit's outcome for the held departure. A client's run reports nothing;
        // the host's own run decides the departure.
        private void ReportHeldRefitOutcome(ShipLayoutType layout, bool succeeded)
        {
            if (NetworkRole.IsServerOrNotListening())
                _hold.ReportOutcome(layout, succeeded);
        }

        private void ClearHostMirror()
        {
            _hostState = null;
            _hostWiderSide = WiderShipSide.Both;
            _lastBroadcastRefitActive = false;
        }

        /// <summary>
        /// The host refit ledger's generation: changes on every save (re)load, fired reset and
        /// session end. The value itself means nothing.
        /// </summary>
        internal static int RefitLedgerGeneration => _refitLedgerGeneration;

        private static void AdvanceRefitLedgerGeneration()
        {
            unchecked { _refitLedgerGeneration++; }
        }

        private static void NotifyLevelsChanged()
        {
            Y4NGZCore.Modules.ShipSystems.ShipUpgradeState.NotifyLevelsChanged();
        }

        private RefitEffectLifecycle Effects =>
            _effects ?? (_effects = new RefitEffectLifecycle(_owned, IsOfferedByHost, BuildRefitEffectContext));

        // Whether the host offers the upgrade, so its effect runs at the owned level rather than
        // 0. Host: its own Enabled key and installed mod, the BuildOffers filter.
        // Client: the host's last offers, never its own config.
        private bool IsOfferedByHost(ShipUpgradeId upgrade)
        {
            return NetworkRole.IsServerOrNotListening()
                ? IsRefitEnabled(upgrade) && RefitModPresence.IsRequiredModPresent(upgrade)
                : _hostState != null && _hostState.TryGetOffer(upgrade, out _);
        }

        /// <summary>
        /// The live ship for one effect pass, read again for every pass because a rebuild can
        /// replace the layout and <c>ShipInside</c>. The layout is
        /// <see cref="ShipLayoutManager.CurrentLayout"/>, which the guarded layout call sets on
        /// success on host and client alike and the clean ship load resets to Vanilla.
        /// </summary>
        private static RefitEffectContext BuildRefitEffectContext()
        {
            // No effect registered: skip the scene lookup.
            if (RefitEffects.All.Count == 0)
                return default;

            StartOfRound sor = StartOfRound.Instance;
            Transform shipRoot = sor != null ? sor.elevatorTransform : null;
            GameObject shipInside = null;
            if (shipRoot != null)
            {
                Transform inside = shipRoot.Find("ShipInside");
                if (inside != null)
                    shipInside = inside.gameObject;
            }

            return new RefitEffectContext(NetworkRole.IsServerOrNotListening(), shipRoot, shipInside, ShipLayoutManager.CurrentLayout);
        }

        private static string CurrentSaveFileName()
        {
            return GameNetworkManager.Instance != null
                ? GameNetworkManager.Instance.currentSaveFileName
                : null;
        }

        private static bool IsInOrbit()
        {
            StartOfRound sor = StartOfRound.Instance;
            return sor != null && sor.inShipPhase;
        }

        internal static string FormatPurchaseResult(
            ShipUpgradePurchaseResult result,
            ShipUpgradeId upgrade,
            int cost,
            int credits)
        {
            string title = ShipUpgradeCatalog.TryGet(upgrade, out ShipUpgradeDefinition definition)
                ? definition.Title
                : "UNKNOWN UPGRADE";
            switch (result)
            {
                case ShipUpgradePurchaseResult.Success:
                    return $"{title} installed for ${cost}. Credits remaining: ${credits}.";
                case ShipUpgradePurchaseResult.RequestSent:
                    return $"Purchase request sent for {title}.";
                case ShipUpgradePurchaseResult.NotEnoughCredits:
                    return $"Insufficient credits for {title}. Required: ${cost}.";
                case ShipUpgradePurchaseResult.NotAvailable:
                    return $"{title} is already installed or at maximum level.";
                case ShipUpgradePurchaseResult.NotInOrbit:
                    return $"{title} can only be purchased while the ship is in orbit.";
                case ShipUpgradePurchaseResult.ModNotInstalled:
                    return definition != null ? definition.MissingModText : ShipUpgradeDefinition.UnnamedMissingModText;
                case ShipUpgradePurchaseResult.NoTerminal:
                    return "Terminal unavailable.";
                case ShipUpgradePurchaseResult.NetworkUnavailable:
                    return "Company purchasing relay is unavailable.";
                default:
                    return $"Purchase failed for {title}.";
            }
        }
    }
}
