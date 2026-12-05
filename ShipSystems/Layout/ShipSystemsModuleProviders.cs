// ShipSystemsModuleProviders.cs — #611 task 1.3.
//
// Ship Systems' registrations into the Y4NGZCore module contract layer.
//
// Three separate callers used to reach ShipSystemsApi through
// Type.GetType("Y4NGZCompany.ShipSystems.Layout.ShipSystemsApi, Y4NGZCompany") and a fistful of
// cached MethodInfo handles:
//
//   * the Bundy escalation, for battery-sabotage direction (BundyShipSystemsBridge);
//   * the ship-power escalation objective and battery-failure card, for power-status reads
//     (ShipPowerEscalationObjectiveState and ContractHUDManager);
//   * the monitor takeover, to hand the wall over (ShipSystemsTakeoverBridge).
//
// Every one of those strings names the *monolith*. After the split each resolves to null, the
// bridge caches the failure, and the feature behind it silently stops working with no log line
// and no crash — the worst possible failure mode, because nothing distinguishes it from "the
// feature is off". These providers replace all three with compile-time contracts that fail
// loudly at build time instead.

using System;
using System.Collections.Generic;
using System.Linq;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZCore.Modules;
using Y4NGZCore.Modules.Quota;
using Y4NGZCore.Modules.ShipSystems;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// Registers Ship Systems' providers into the Core module contract layer: the fuel/power
    /// set from <see cref="EnsureRegistered"/> (<c>ShipSystemsBootstrap.Initialize</c>, behind
    /// <c>General</c> / <c>Enabled</c>) and the ship-upgrade set from
    /// <see cref="EnsureLayoutProvidersRegistered"/> (<c>ShipLayoutBootstrap.Initialize</c>,
    /// unconditional).
    /// </summary>
    internal static class ShipSystemsModuleProviders
    {
        private static PowerStatusProvider _power;
        private static BatterySabotageCoordinator _sabotage;
        private static ShipFuelRewardProvider _fuelReward;
        private static ShipUpgradeRewardProvider _upgradeReward;
        private static UpgradeStateProvider _upgradeState;
        private static TerminalConstellationUnlockSource _externalUnlocks;
        private static Func<IReadOnlyList<string>> _upgradeCatalog;

        /// <summary>Idempotent: a second call replaces this module's own registrations.</summary>
        internal static void EnsureRegistered()
        {
            if (_power != null)
                return;

            _power = new PowerStatusProvider();
            _sabotage = new BatterySabotageCoordinator();
            _fuelReward = new ShipFuelRewardProvider();
            // Free host grants through the refit ledger; the ledger's generation is the session
            // key that lets the provider forget what it granted.
            _upgradeReward = new ShipUpgradeRewardProvider(
                ShipSystemsApi.ServerGrantUpgrade,
                () => ShipCommandController.RefitLedgerGeneration);

            ModuleCapabilityRegistry.Register(ModuleCapabilities.ShipPowerStatus, _power);
            ModuleCapabilityRegistry.Register(ModuleCapabilities.BatterySabotage, _sabotage);
            // The monitor-takeover sink and presentation coordinator are Core's
            // ShipPresentationScopes (registered from CorePlugin). The constellation unlock
            // source and the ship-upgrade catalogue are EnsureLayoutProvidersRegistered's.

            // Registering the ship_fuel reward provider with the broker is what re-offers every
            // ship_fuel milestone the ledger is still holding deferred: the broker raises
            // RewardProviderAvailable off this call, and the milestone owner replays what it
            // owes. That is how turning the fuel system on mid-save pays out the milestones
            // already passed.
            QuotaRewardBroker.RegisterProvider(_fuelReward);
            // The ship_upgrade provider has the fuel provider's lifetime, and its registration
            // re-offers deferred ship_upgrade actions the same way.
            QuotaRewardBroker.RegisterProvider(_upgradeReward);
        }

        /// <summary>
        /// The upgrade ledger other plugins read upgrade levels and the current layout from, the
        /// terminal's constellation unlock rules for the reward screen, and the ship-upgrade
        /// catalogue for the milestone owner. Registered whether or not <c>General</c> /
        /// <c>Enabled</c> is on: that key switches fuel and the battery, and the refits and the
        /// custom terminal never depended on it. Idempotent until <paramref name="scope"/> is
        /// released, which unregisters all three and lets the next call register again.
        /// </summary>
        internal static void EnsureLayoutProvidersRegistered(RefitRegistrations scope)
        {
            if (_upgradeState != null)
                return;

            _upgradeState = new UpgradeStateProvider();
            _externalUnlocks = new TerminalConstellationUnlockSource();
            // The milestone owner has to enumerate every ship upgrade to build its authoritative
            // unlock snapshot, and the enum is ours. It reads the catalogue instead of the type.
            _upgradeCatalog = BuildShipUpgradeCatalog;

            // Added first so it is released last, after the three unregistrations.
            scope.Add("layout provider guard", () =>
            {
                _upgradeState = null;
                _externalUnlocks = null;
                _upgradeCatalog = null;
            });
            RefitProviderRegistration.Register(scope, _upgradeState, _externalUnlocks, _upgradeCatalog);
        }

        /// <summary>
        /// Every ship-upgrade ID, as the stable strings the milestone configuration uses — the
        /// enum member names, which is what players type into the config file.
        /// </summary>
        private static IReadOnlyList<string> BuildShipUpgradeCatalog() =>
            ShipUpgradeCatalog.All
                .Select(definition => definition.Id.ToString())
                .ToArray();

        /// <summary>
        /// The upgrade ledger, keyed by the enum member names — the same strings the
        /// reflected <c>ShipSystemsApi.HasUpgrade(string)</c> surface has always taken.
        /// </summary>
        private sealed class UpgradeStateProvider : IShipUpgradeStateProvider
        {
            public int GetUpgradeLevel(string upgradeKey)
            {
                if (string.IsNullOrWhiteSpace(upgradeKey) ||
                    !Enum.TryParse(upgradeKey, ignoreCase: true, out ShipUpgradeId id) ||
                    !ShipUpgradeCatalog.IsActive(id))
                {
                    return 0;
                }

                ShipCommandController controller = ShipCommandController.Instance;
                return controller != null ? controller.GetUpgradeLevel(id) : 0;
            }

            public string CurrentLayoutName
            {
                get
                {
                    // Applied layout when one is known this session, computed otherwise —
                    // the same fallback chain the battery station's two direct reads made
                    // before the split.
                    ShipLayoutType current = ShipLayoutManager.CurrentLayout;
                    if (current != ShipLayoutType.Vanilla)
                        return current.ToString();

                    ShipCommandController controller = ShipCommandController.Instance;
                    return (controller != null ? controller.GetComputedLayout() : ShipLayoutType.Vanilla)
                        .ToString();
                }
            }
        }

        /// <summary>
        /// The terminal's own constellation unlock rules, as an external quota-unlock source.
        ///
        /// <para>These come from a companion mod's config file and can unlock a constellation at
        /// a quota the milestone configuration has never heard of, so the reward screen cannot
        /// derive them — it used to read <c>ConstellationUnlockRules</c> directly, which is the
        /// milestone owner reaching into the terminal. Only the constellation category is
        /// answered; anything else gets an empty list, which is the contract's absent
        /// behaviour.</para>
        /// </summary>
        private sealed class TerminalConstellationUnlockSource : IExternalQuotaUnlockSource
        {
            private static readonly string[] Empty = new string[0];

            public IReadOnlyList<string> GetUnlockedAtQuota(string category, int completedQuotas)
            {
                if (category != QuotaUnlockCategories.Constellation)
                    return Empty;

                return ShipTerminal.ConstellationUnlockRules
                    .ComputeUnlockedAtQuota(completedQuotas)
                    .ToArray();
            }
        }

        /// <summary>
        /// Pays the <see cref="QuotaRewardKinds.ShipFuel"/> milestone reward.
        ///
        /// <para><b>The three return values are the whole point of this class.</b> The pre-#608
        /// code recorded a fuel milestone as paid whenever the fuel system happened to be on,
        /// and <c>AddFuel</c> returns what it actually added — which is zero on a full tank, and
        /// the rollover refill always runs first. Every fuel milestone in every save was
        /// therefore written as paid without a drop of fuel changing hands.</para>
        ///
        /// <list type="bullet">
        /// <item><description><b>Deferred</b> — the fuel system is off or the controller has not
        /// spawned. Nobody could pay; the milestone stays owed and is re-offered when the
        /// provider or the system comes back.</description></item>
        /// <item><description><b>NoHeadroom</b> — we are the right owner and the tank is full.
        /// Also still owed, and the distinction exists so the log can say which it
        /// was.</description></item>
        /// <item><description><b>Granted</b> — fuel actually landed. The only outcome that
        /// consumes the ledger action.</description></item>
        /// </list>
        /// </summary>
        private sealed class ShipFuelRewardProvider : IQuotaRewardProvider
        {
            public string RewardKind => QuotaRewardKinds.ShipFuel;

            public QuotaRewardResult TryGrant(QuotaRewardGrant grant)
            {
                if (!ShipSystemsController.IsFuelSystemEnabled() ||
                    ShipSystemsController.Instance == null)
                {
                    return QuotaRewardResult.Deferred;
                }

                float added = ShipSystemsController.Instance.AddFuel(
                    (float)grant.Amount, $"quota {grant.Quota} milestone");
                return added > 0f ? QuotaRewardResult.Granted : QuotaRewardResult.NoHeadroom;
            }
        }

        private sealed class PowerStatusProvider : IShipPowerStatusProvider
        {
            public bool IsRestoreObjectiveActive => ShipSystemsApi.IsRestoreObjectiveActive();
            public bool IsBatteryBroken => ShipSystemsApi.IsBatteryBroken();
            public bool IsShipPowerOnline => ShipSystemsApi.IsShipPowerOnline();
            public bool IsRestoreRecoveryActionableInOrbit
            {
                get
                {
                    ShipSystemsController controller = ShipSystemsController.Instance;
                    return controller != null && controller.IsRestoreRecoveryActionableInOrbit;
                }
            }
            public string RestoreRecoveryObjectiveText =>
                ShipSystemsApi.GetRestoreRecoveryObjectiveText() ?? string.Empty;
            public bool IsAnyPlayerHoldingRestoreItem =>
                ShipSystemsApi.IsAnyPlayerHoldingRestoreItem();
        }

        /// <summary>
        /// The engine-typed half of <see cref="IBatterySabotageCoordinator"/>.
        ///
        /// <para>The contract takes <see cref="object"/> because the whole
        /// <c>Y4NGZCore.Modules</c> layer is plain BCL so the off-engine harnesses can execute
        /// it. Every member therefore begins with an <c>as</c> cast, and an argument that is
        /// not the expected engine type is answered exactly as an unknown enemy is: no target,
        /// no destination, release the interrupt. That is the contract's stated rule, and it is
        /// also the only answer that cannot strand an AI.</para>
        /// </summary>
        private sealed class BatterySabotageCoordinator : IBatterySabotageCoordinator
        {
            public bool TryForceTarget(object enemy) =>
                enemy is EnemyAI ai && ShipSystemsApi.TryForceBatterySabotageTarget(ai);

            public bool IsTargetActive(object enemy) =>
                enemy is EnemyAI ai && ShipSystemsApi.IsBatterySabotageTargetActive(ai);

            public bool TryGetDestination(object enemy, out float x, out float y, out float z)
            {
                x = 0f;
                y = 0f;
                z = 0f;
                if (!(enemy is EnemyAI ai) ||
                    !ShipSystemsApi.TryGetBatterySabotageDestination(ai, out Vector3 destination))
                {
                    return false;
                }

                x = destination.x;
                y = destination.y;
                z = destination.z;
                return true;
            }

            public object TryGetInterruptTarget(object enemy)
            {
                if (!(enemy is EnemyAI ai))
                    return null;

                return ShipSystemsApi.TryGetBatterySabotageInterruptTarget(
                    ai, out PlayerControllerB player)
                    ? player
                    : null;
            }

            public bool ShouldReleaseInterrupt(object enemy, object player)
            {
                // True is the safe answer, and the one an unrecognised argument gets.
                if (!(enemy is EnemyAI ai) || !(player is PlayerControllerB controller))
                    return true;

                return ShipSystemsApi.ShouldReleaseBatterySabotageInterrupt(ai, controller);
            }

            public void ClearInterrupt(object enemy)
            {
                if (enemy is EnemyAI ai)
                    ShipSystemsApi.ClearBatterySabotageInterrupt(ai);
            }
        }

    }
}
