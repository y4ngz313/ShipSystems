using System;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Power;

namespace Y4NGZCompany.ShipSystems.Layout
{
    public static partial class ShipSystemsApi
    {
        /// <summary>
        /// The version of this class's by-name contract. Y4NGZUpgrades binds <see cref="IsBatteryBroken"/>
        /// and <see cref="IsShipPowerOnline"/> and reads this constant; older LethalCCTV builds bind the
        /// power reads and the monitor-takeover scope members below. A change to the meaning or
        /// signature of a public member of this class that another mod binds by name bumps it; adding a
        /// member does not.
        /// </summary>
        public const int ProtocolVersion = 1;

        public static bool HasUpgrade(string upgradeName)
        {
            // LethalCCTV <= 1.3.1 builds its own roof turret, fired with client-trusted
            // shots, whenever this answers true for "Turret". The TURRET refit mounts the
            // host-validated turret here, so that probe always hears false and cannot add a
            // second gun. Core's ShipUpgradeState.GetLevel/Has("Turret") still report the real level.
            if (upgradeName != null && string.Equals(upgradeName.Trim(), "Turret", StringComparison.OrdinalIgnoreCase))
                return false;

            // Upgrade levels are published through Core, keyed by the upgrade enum names.
            return Y4NGZCore.Modules.ShipSystems.ShipUpgradeState.Has(upgradeName);
        }

        public static bool IsShipPowerOnline()
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            return controller == null || (controller.ShipPowerOnline && !controller.BatteryBroken);
        }

        public static bool IsRestoreObjectiveActive()
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            return controller != null && controller.RestoreObjectiveActive;
        }

        public static bool IsBatteryBroken()
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            return controller != null && controller.BatteryBroken;
        }

        public static string GetRestoreRecoveryObjectiveText()
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            return controller != null ? controller.RestoreRecoveryObjectiveText : "Recover the apparatus";
        }

        public static bool IsAnyPlayerHoldingRestoreItem()
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            return controller != null && controller.IsAnyPlayerHoldingRestoreItem();
        }

        public static bool IsFuelSystemEnabled()
        {
            return ShipSystemsController.IsFuelSystemEnabled();
        }

        public static bool TryForceBatterySabotageTarget(EnemyAI enemy)
        {
            return BatterySabotageDirector.TryForceBatteryTarget(enemy);
        }

        public static bool IsBatterySabotageTargetActive(EnemyAI enemy)
        {
            return BatterySabotageDirector.IsBatteryTargetActive(enemy);
        }

        public static bool TryGetBatterySabotageDestination(EnemyAI enemy, out Vector3 destination)
        {
            return BatterySabotageDirector.TryGetBatteryDestination(enemy, out destination);
        }

        public static bool TryGetBatterySabotageInterruptTarget(EnemyAI enemy, out PlayerControllerB player)
        {
            return BatterySabotageDirector.TryGetInterruptTarget(enemy, out player);
        }

        public static bool ShouldReleaseBatterySabotageInterrupt(EnemyAI enemy, PlayerControllerB player)
        {
            return BatterySabotageDirector.ShouldReleaseInterrupt(enemy, player);
        }

        public static void ClearBatterySabotageInterrupt(EnemyAI enemy)
        {
            BatterySabotageDirector.ClearInterrupt(enemy);
        }

        // The scopes below are Core state (ShipPresentationScopes) so they keep
        // coordinating whichever subset of the split ship plugins is installed. This
        // surface stays here, name-stable, because older LethalCCTV builds resolve it.
        public static void BeginExternalMonitorTakeover()
        {
            BeginExternalMonitorTakeover(null);
        }

        public static void BeginExternalMonitorTakeover(Texture takeoverTexture)
        {
            Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.SetExternalTakeover(true, takeoverTexture);
        }

        public static void EndExternalMonitorTakeover()
        {
            Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.SetExternalTakeover(false, null);
        }

        public static bool IsExternalMonitorTakeoverActive()
        {
            return Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.ExternalTakeoverActive;
        }

        // Large-monitors-only (Cube.001) takeover. Unlike the full-wall variant above, this
        // leaves the fuel/quota/deadline physical overlays on the small monitors running.
        // LethalCCTV sets this scope through Core ShipSystemsServices.SetPrimaryMonitorTakeoverActive.
        public static bool IsPrimaryMonitorTakeoverActive()
        {
            return Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.PrimaryTakeoverActive;
        }

        public static bool IsQuotaPresentationActive()
        {
            return Y4NGZCore.Modules.ShipSystems.ShipPresentationScopes.QuotaPresentationActive;
        }
    }
}
