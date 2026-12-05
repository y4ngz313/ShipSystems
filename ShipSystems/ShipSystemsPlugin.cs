using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Lifecycle;

namespace Y4NGZCompany.ShipSystems
{
    /// <summary>
    /// The Ship Systems plugin: fuel, power and the battery, the Wider Ship / Two-Story Ship
    /// layout refits, and the custom keyboard terminal.
    ///
    /// <para><b>Own plugin.</b> This is the <see cref="BepInPlugin"/> of its own assembly, and
    /// the body of <see cref="Awake"/> is three <c>InitializeModule</c> calls in order, plus
    /// the lifecycle of its own: its own Harmony owner, its own host object, its
    /// own config file, and its own log channels.</para>
    ///
    /// <para><b>Namespace, not assembly.</b> Everything in this assembly keeps the
    /// <c>Y4NGZCompany.*</c> namespaces — companion mods resolve those by
    /// string and the plan freezes them.</para>
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    // Hard: this assembly compiles against Y4NGZCore (the module contract layer, the monitor
    // arbiter, the UI theme substrate, the shared facility audio loader, the outline module the
    // turret feed draws hostile outlines with, and the turret-focus signal TurretConsole publishes
    // while piloting; both from Core 1.0.13) and must load after it. Core 1.0.14
    // releases every monitor lease on disconnect, which this plugin relies on. Core 1.0.16
    // supplies BindingLabel, which names the player's bound keys in the turret, fuel chute and
    // battery socket prompts.
    [BepInDependency("com.y4ngz.core", "1.0.16")]
    // Hard: the turret's gun switch is two InputUtils actions, listed under Change Keybinds.
    [BepInDependency("com.rune580.LethalCompanyInputUtils", BepInDependency.DependencyFlags.HardDependency)]
    // Hard: DawnLib is a compile-time reference of the moon-catalogue integration.
    [BepInDependency("com.github.teamxiaolan.dawnlib", BepInDependency.DependencyFlags.HardDependency)]
    // NO dependency on com.y4ngz.company is declared here, and none may be added. Contracted
    // declares the mirror-image soft dependency on this plugin
    // (Y4NGZCompany/Plugin.cs). BepInEx 5 counts SOFT dependencies as edges in the chainloader's
    // topological sort, so the pair is a two-node cycle: Chainloader.Start throws
    //   "Cyclic Dependency: com.y4ngz.company.shipsystems / com.y4ngz.company / ..."
    // and no plugin in the profile loads.
    //
    // Contracted's edge is the one declared, so the order is Core -> Ship Systems ->
    // Contracted whenever both are installed. Ship Systems does not need Contracted to
    // chainload first "so the UI theme it publishes into Y4NGZCore is already bound before
    // the first monitor-row page is drawn", on both counts:
    //
    //   * Nothing in this assembly reads the theme, at Awake or later. The custom terminal's
    //     palette derives from the terminal screen's own text colour, captured when a session
    //     opens (TerminalPalette), and never from the HUD colour preset Y4NGZCore publishes.
    //   * The first monitor-row page cannot be drawn before a lobby exists.
    //     MonitorRowDirector is constructed in ShipSystemsController.EnsureWorldSystems, which
    //     runs only once IsShipWorldReady() sees StartOfRound.Instance.elevatorTransform in a
    //     loaded, active scene — many seconds after every plugin's Awake.
    //
    // So loading after Contracted buys nothing this plugin needs, and a cycle costs every plugin in the
    // profile. Do not reintroduce the attribute:
    // ModuleLifecycleRegression.NoDependencyCycleAmongTheY4NGZPlugins parses all six shipped
    // plugin sources and fails if any cycle among our own GUIDs is ever declared again.
    //
    // Soft: fuel prefab and item registration goes through LethalLib by reflection
    // (FuelRuntimeUtility), so it degrades cleanly, but it must chainload first to be found.
    [BepInDependency("evaisa.lethallib", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("imabatby.lethallevelloader", BepInDependency.DependencyFlags.SoftDependency)]
    // Soft: optional terminal integrations the custom terminal and its constellation map read
    // when installed, so they must chainload first.
    [BepInDependency("darmuh.TerminalStuff", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.github.darmuh.LethalConstellations", BepInDependency.DependencyFlags.SoftDependency)]
    // Soft: ClickableTerminal draws the whole terminal. It must chainload first so the
    // Awake-time check that keeps the custom terminal off and lists the ship upgrades in its store
    // sees it. A literal, as the lifecycle suite's dependency parser reads it.
    [BepInDependency("dev.davesco.ClickableTerminal", BepInDependency.DependencyFlags.SoftDependency)]
    // Soft: Wider Ship Mod and 2 Story Ship own the layout bundles the refits borrow, and
    // CustomPosters snapshots installed ship mods. They exist so ShipLayoutModIntegration can
    // find those bundles and strip their auto-apply patches.
    [BepInDependency(Layout.ShipLayoutModIntegration.WiderShipModGuid, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Layout.ShipLayoutModIntegration.TwoStoryShipModGuid, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Layout.ShipLayoutModIntegration.CustomPostersModGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class ShipSystemsPlugin : BaseUnityPlugin
    {
        /// <summary>
        /// This plugin's BepInEx GUID, which is also the Harmony owner id every Ship Systems
        /// patch is applied under. Aliased to the Core table so the three shipped GUIDs are
        /// declared in one place; the literal is frozen.
        /// </summary>
        public const string Guid = ModuleHarmonyIds.ShipSystems;

        /// <summary>
        /// Plugin display name — what BepInEx prints in the chainloader banner. NOT the config
        /// file's name: BepInEx 5 names <c>BaseUnityPlugin.Config</c> after the plugin GUID, so
        /// this plugin's file is <c>com.y4ngz.company.shipsystems.cfg</c>. See the config note in
        /// <see cref="Awake"/>.
        /// </summary>
        public const string Name = "ShipSystems";

        /// <summary>Plugin version.</summary>
        public const string Version = "1.0.3";

        /// <summary>
        /// The wire-protocol revision this build of Ship Systems speaks, advertised through
        /// <see cref="Y4NGZCore.Modules.Net.ModuleHandshakeService"/>. A peer running Ship Systems
        /// at a different revision is refused with a message naming both.
        ///
        /// <para><b>What it covers:</b> the nineteen fuel/power <c>LGUShipSystems.*</c> named
        /// messages, the five refit <c>Y4NGZShipSystems.Refit*</c> names
        /// (<c>RefitStateRequest</c>, <c>RefitState</c>, <c>RefitPurchaseRequest</c>,
        /// <c>RefitPurchaseResult</c>, <c>RefitTransition</c>), the six
        /// turret names, with their payload layouts. That is
        /// the whole wire surface: the assembly declares no NetworkBehaviour, RPC or
        /// NetworkVariable.</para>
        ///
        /// <para><b>When to bump it:</b> only when one of those payloads, or the host-authoritative
        /// meaning of one, changes such that a peer on the previous revision would misread it.
        /// <b>Not</b> for a <see cref="Version"/> change — bumping per release would make every
        /// patch refuse to play with itself, which is the failure mode this exists to avoid, not
        /// the one it exists to catch.</para>
        /// </summary>
        public const int ShipSystemsProtocolRevision = 14;

        /// <summary>The Harmony owner id, an alias of <see cref="Guid"/> for call sites that read it.</summary>
        internal const string HarmonyId = Guid;

        /// <summary>
        /// Name of the GameObject that owns <see cref="ShipSystemsHost"/>. Every per-frame tick
        /// and every teardown this plugin performs hangs off that object's lifetime.
        /// </summary>
        internal const string HostObjectName = "Y4NGZShipSystems_Host";

        internal static ShipSystemsPlugin Instance { get; private set; }

        /// <summary>
        /// The MonoBehaviour anything in this assembly should run a coroutine on. Never the
        /// plugin component itself: that lives on BepInEx's shared, externally destroyable
        /// manager object, while this is our own. Same reasoning as Contracted's note in Plugin.Awake.
        /// </summary>
        internal static MonoBehaviour CoroutineHost { get; private set; }

        private Harmony _harmony;
        private ShipSystemsHost _host;

        /// <summary>
        /// Set by this component's own <c>OnApplicationQuit</c>, which Unity raises on every
        /// active MonoBehaviour before it starts destroying them. Read by
        /// <see cref="OnDestroy"/> only to choose the log line — never to change what is torn
        /// down. <see cref="ShipSystemsHost"/> keeps its own copy of the same flag because the
        /// two components can be destroyed in either order.
        /// </summary>
        private bool _applicationQuitting;

        private void Awake()
        {
            Instance = this;

            // Bind only this plugin's own three channels. Contracted binds its own, Monitor
            // Takeover binds its own. The three below carry this plugin's
            // BepInEx prefix and the other three carry theirs, with no edit at any call site.
            //
            // On a profile with no Contracted installed, the Contracts/Bundy/Takeover channels
            // are never bound at all. That is why ModuleLog's accessors return a null-safe
            // fallback rather than null: nothing in this assembly writes to those channels, but a
            // shared Core service reached from here must not throw because a channel its other
            // caller owns has no source.
            ModuleLog.ShipSystems = Logger;
            ModuleLog.Store = Logger;
            ModuleLog.Terminal = Logger;
            Y4NGZCompany.ShipSystems.Layout.RefitEffects.WarningSink = message => Logger.LogWarning(message);

            SplitAssemblyDiagnostics.Report(Logger);

            Turret.TurretConsoleInputActions.Instance = new Turret.TurretConsoleInputActions();

            // The host lives on its own hidden object, not on BepInEx's shared manager object,
            // which any mod's Find-based cleanup can destroy.
            _host = ShipSystemsHost.Create(HostObjectName);
            CoroutineHost = _host;

            // The cross-plugin module handshake. Published before anything can
            // join, so the first client to connect is compared against a complete manifest.
            //
            // No NetcodeRuntimeBootstrap.Initialize call here: this assembly declares no
            // NetworkBehaviour, RPC or NetworkVariable, is not netcode-patched, and so has no
            // generated runtime initializer; that helper's requireInitializers guard would take
            // this plugin down at Awake.
            //
            // The revision is the WIRE protocol, not the build: it covers the frozen
            // LGUShipSystems.* names on ShipSystemsController and the Y4NGZShipSystems.Refit*
            // names on ShipCommandController. Bump it only when one of those payloads or its
            // host-authoritative meaning changes; do NOT bump it for a Version change, or every
            // patch release would refuse to play with itself.
            Y4NGZCore.Modules.Net.ModuleHandshakeService.Publish(
                Y4NGZCore.Lifecycle.ModuleIds.ShipSystems,
                ShipSystemsProtocolRevision,
                Version);

            _harmony = new Harmony(Guid);

            Initialize(Config, Logger, _harmony, InitializeModule);

            // Only now that every module is initialized does the host start ticking and become
            // responsible for teardown.
            _host.Activate(_harmony, Logger);

            Logger.LogInfo($"{Name} v{Version} loaded.");

            // Last statement: Core prints the receipt at the first scene load, once every plugin is loaded.
            // Bridged by GUID without a BepInDependency: LGU, Y4NGZUI, LethalCCTV, GeneralImprovements and the
            // two terminal mods ExternalTerminalApps reads.
            LoadReceipt.Register(
                this,
                Logger,
                "ShipSystems.Receipt",
                ReceiptBundles,
                Store.LguUpgradeSource.PluginGuid,
                ModuleHarmonyIds.Ui,
                "com.y4ngz.company.lethalcctv",
                Fuel.FuelMonitorHost.GeneralImprovementsGuid,
                ShipTerminal.ExternalTerminalApps.InteractiveTerminalApiGuid,
                ShipTerminal.ExternalTerminalApps.OpenLibGuid);
        }

        // The sidecars runtime-bundles.txt ships under Assets/<folder>/.
        private static readonly string[] SidecarBundleFiles =
        {
            "y4ngz-ship-battery.bundle",
            "y4ngz-fuel-items.bundle",
            "y4ngz-ship-paint.bundle",
            "y4ngz-ship-shield.bundle",
            "y4ngz-ship-fuel-efficiency.bundle",
            "y4ngz-ship-cameras.bundle",
            "y4ngz-ship-shelf.bundle",
            "y4ngz-ship-turret.bundle",
            "y4ngz-turret-console.bundle",
        };

        // Asked once at print time; reads state and loads nothing.
        private static IEnumerable<KeyValuePair<string, BundleState>> ReceiptBundles()
        {
            foreach (string file in SidecarBundleFiles)
                yield return new KeyValuePair<string, BundleState>(file, Assets.SidecarBundle.ReceiptState(file));
            yield return new KeyValuePair<string, BundleState>(
                Fuel.FuelChuteAssetLoader.BundleFileName, Fuel.FuelChuteAssetLoader.ReceiptState());
        }

        /// <summary>
        /// Safety net only, and it must stay one. The real teardown lives on
        /// <see cref="ShipSystemsHost"/>; this runs the same sequence solely for the two cases
        /// that host cannot cover — see the three reachable branches below.
        ///
        /// <para><b>It must NOT tear down while the host is alive.</b> This
        /// component rides on BepInEx's shared <c>BepInEx_Manager</c> object, which with the
        /// BepInEx default <c>Chainloader/HideManagerGameObject=false</c> has no hide flags and
        /// is reachable by <c>GameObject.Find("BepInEx_Manager")</c>. Another mod's Find-based
        /// cleanup destroys it and every plugin component on it — which is
        /// exactly why <see cref="ShipSystemsHost"/> lives on its own hide-flagged object in the
        /// first place.</para>
        ///
        /// <para>Tearing down on that destroy would be silent and fatal: <see cref="ShipSystemsHost.TearDown"/>
        /// would call <c>ModuleTickRegistry.RunTeardown(ShipSystems)</c> — which removes this
        /// owner's tick registrations and latches the owner so <c>Add</c> refuses any
        /// re-registration — plus <c>Harmony.UnpatchSelf</c>, while the host object survives and
        /// goes on pumping the registry all session with this plugin's subscribers no longer in
        /// it. Result: no monitor row, no power display, no fuel chute, and not one line of log
        /// to say why, because the loud "host destroyed" message lives on
        /// <see cref="PluginHost{THost}.OnDestroy"/>, which never ran.</para>
        ///
        /// <para><b>The three reachable branches, exactly.</b></para>
        /// <list type="number">
        /// <item><description><see cref="ShipSystemsHost.HasTornDown"/> — the host already ran the
        /// shutdown (normal application quit, or its own object was destroyed). Nothing to do.</description></item>
        /// <item><description>A host that exists <em>and</em> is activated — the plugin is running
        /// normally and something destroyed BepInEx's shared object out from under it. Warn once
        /// and leave every patch and registration applied. This is what LethalCCTV (no
        /// <c>OnDestroy</c> at all), BetterArmory and Y4NGZUpgrades already do.</description></item>
        /// <item><description>Everything else — no host, or a host that was created but never
        /// activated. The second half is not hypothetical: <see cref="Awake"/> assigns
        /// <c>_host</c> before <c>ModuleHandshakeService.Publish</c> and the module
        /// <c>Initialize</c> calls, so a throw in any of them leaves a live,
        /// unactivated host. <see cref="PluginHost{THost}.OnDestroy"/> returns at its
        /// <c>!_activated</c> early-out in that state, so this branch is the only path that can
        /// unwind whatever the partial <c>Awake</c> managed to apply. <c>TearDown</c> tolerates
        /// a null Harmony, which is the shape a pre-<c>Activate</c> failure leaves
        /// behind.</description></item>
        /// </list>
        /// </summary>
        private void OnApplicationQuit()
        {
            _applicationQuitting = true;
        }

        private void OnDestroy()
        {
            if (ShipSystemsHost.HasTornDown)
                return;

            // Unity's overloaded null: a destroyed host compares equal to null and falls through
            // to the real teardown below. So does a host that exists but never reached Activate -
            // nothing else will ever tear that state down. Only a LIVE, ACTIVATED host means "the
            // plugin is still running and this is not a shutdown".
            if (_host != null && _host.IsActivated)
            {
                // Same branch, two very different situations. On an ordinary application quit
                // Unity may destroy BepInEx's manager object — and this component with it —
                // before it reaches the host, so this branch is on the normal exit path too.
                // Warning about "mid-session" destruction and "gameplay continues normally"
                // there would put a false alarm in every log the mod ever produces, which is
                // how a real one stops being read. The teardown decision is unchanged either
                // way: the host is alive and will run the shutdown from its own OnDestroy.
                if (_applicationQuitting)
                {
                    Logger.LogDebug(
                        $"[Y4NGZShipSystems] Plugin component destroyed during application quit; "
                        + $"'{HostObjectName}' is still alive and owns the shutdown.");
                    return;
                }

                Logger.LogWarning(
                    "[Y4NGZShipSystems] The plugin component's GameObject was destroyed mid-session "
                    + $"(frame={Time.frameCount}; BepInEx [Chainloader] HideManagerGameObject is "
                    + "false, so BepInEx_Manager is destroyable by any mod's Find-based cleanup). "
                    + $"'{HostObjectName}' is alive, so nothing was torn down: the tick "
                    + "registrations and every Harmony patch this plugin applied remain ACTIVE and "
                    + "gameplay continues normally.");
                return;
            }

            ShipSystemsHost.TearDown(_harmony, Logger);
        }

        /// <summary>
        /// Initialise Ship Systems, the ship layout refits and the custom terminal, in that order.
        ///
        /// <para>A separate method taking its collaborators as parameters, rather than
        /// inlined into <see cref="Awake"/>, so a module that throws is isolated from the others
        /// and the method stays callable from an off-engine harness. Ship Systems goes first
        /// because its <c>BindConfig</c> binds every key of this plugin — including the
        /// <c>Terminal</c> and <c>Ship Upgrades</c> keys the other two read — before its
        /// <c>General</c> / <c>Enabled</c> early return. The layout refits and the terminal do not
        /// depend on that key, and run in the order layout, then
        /// terminal.</para>
        /// </summary>
        internal static void Initialize(
            BepInEx.Configuration.ConfigFile config,
            ManualLogSource logger,
            Harmony harmony,
            Action<string, Action> isolate)
        {
            isolate("Ship Systems", () => Bootstrap.ShipSystemsBootstrap.Initialize(config, logger, harmony));
            isolate("Ship Layout", () => Bootstrap.ShipLayoutBootstrap.Initialize(logger, harmony));
            isolate("Terminal", () => Bootstrap.TerminalBootstrap.Initialize(logger, harmony));

            // Registered here rather than from the bootstraps so they are registered whether or
            // not a bootstrap returned early on a disabled config toggle. Ascending order:
            // ship systems, layout refits, terminal.
            ModuleTickRegistry.RegisterTeardown(
                ModuleHarmonyIds.ShipSystems,
                ModuleTeardownOrder.ShipSystems,
                "ShipSystemsBootstrap",
                Bootstrap.ShipSystemsBootstrap.Shutdown);
            ModuleTickRegistry.RegisterTeardown(
                ModuleHarmonyIds.ShipSystems,
                Bootstrap.ShipLayoutBootstrap.TeardownOrder,
                "ShipLayoutBootstrap",
                Bootstrap.ShipLayoutBootstrap.Shutdown);
            ModuleTickRegistry.RegisterTeardown(
                ModuleHarmonyIds.ShipSystems,
                ModuleTeardownOrder.Terminal,
                "TerminalBootstrap",
                Bootstrap.TerminalBootstrap.Shutdown);
        }

        /// <summary>
        /// Per-module isolation, identical in shape and wording to Contracted's. A module that
        /// throws during init must not stop the other two from initialising.
        /// </summary>
        internal static void InitializeModule(string label, Action initialize)
        {
            try
            {
                initialize();
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems?.LogError(
                    $"Y4NGZShipSystems module '{label}' failed to initialize: {ex}");
            }
        }
    }

    /// <summary>
    /// Runtime host for the Ship Systems plugin: pumps the module tick registry and tears down the
    /// <see cref="ModuleHarmonyIds.ShipSystems"/> owner. See <see cref="PluginHost{THost}"/>.
    /// </summary>
    internal sealed class ShipSystemsHost : PluginHost<ShipSystemsHost>
    {
        private const string PackageName = "Y4NGZShipSystems";

        protected override string Package => PackageName;

        protected override string DestroyedEffect =>
            "Ship systems, the terminal and every Harmony patch this plugin applied are going down with it.";

        protected override void TearDownPlugin(Harmony harmony, ManualLogSource log) => TearDown(harmony, log);

        /// <summary>
        /// Idempotent: the first caller (this host or the plugin's safety-net OnDestroy) wins.
        /// Tears down exactly one owner, <see cref="ModuleHarmonyIds.ShipSystems"/>, and unpatches
        /// exactly one Harmony id; the registry latches teardown per owner, so no other plugin's
        /// host stops this plugin's subscribers and this host stops no other plugin's.
        /// </summary>
        internal static void TearDown(Harmony harmony, ManualLogSource log)
        {
            if (!BeginTearDown())
                return;

            ModuleTickRegistry.RunTeardown(ModuleHarmonyIds.ShipSystems);
            UnpatchSelf(harmony, log, PackageName);
        }
    }
}
