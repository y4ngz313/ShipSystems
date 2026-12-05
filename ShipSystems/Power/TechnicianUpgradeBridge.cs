using System;
using System.Reflection;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZCore.Modules;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// Soft bridge into the Y4NGZUpgrades skill tree. The Technician-class "Field Mechanic" upgrade
    /// at rank III or higher entitles a player to repair the broken ship battery bare-handed at its
    /// socket (#1560 B1). The answer is per player: Upgrades derives it from the rank it already
    /// syncs for every client, so the local prompt asks about the local player and the host asks
    /// about the player who sent the request, never about itself. Y4NGZUpgrades is optional from
    /// this assembly's perspective; without it, or without the contract method, nobody is entitled.
    /// </summary>
    internal static class TechnicianUpgradeBridge
    {
        private const string AccessorTypeName = "Y4NGZUpgrades.Upgrades.TurretHackerUpgrade, Y4NGZUpgrades";
        private const string AccessorMethodName = "CanRepairBatteries";

        private static Type _accessorType;
        private static Func<PlayerControllerB, bool> _canRepairBatteries;
        private static float _nextResolveAttemptAt;

        /// <summary>
        /// True when Y4NGZUpgrades says <paramref name="player"/> holds Field Mechanic III. Fails closed:
        /// a null player, a missing Upgrades assembly or contract method, or a throwing accessor is false.
        /// </summary>
        public static bool CanRepairBatteries(PlayerControllerB player)
        {
            if (player == null || !Resolve())
                return false;

            try
            {
                return _canRepairBatteries(player);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// The contract accessor on <paramref name="accessorType"/>: a static
        /// <c>bool CanRepairBatteries(PlayerControllerB)</c>, public or not. Any other shape is null.
        /// </summary>
        internal static MethodInfo FindRepairAccessor(Type accessorType)
        {
            if (accessorType == null)
                return null;

            MethodInfo[] methods = accessorType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (!string.Equals(method.Name, AccessorMethodName, StringComparison.Ordinal) ||
                    method.IsGenericMethodDefinition || method.ReturnType != typeof(bool))
                    continue;

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 1 && parameters[0].ParameterType == typeof(PlayerControllerB))
                    return method;
            }

            return null;
        }

        /// <summary>
        /// Test seam (tests/ShipBatteryDamageRegression only): binds <paramref name="accessorType"/> as
        /// the Upgrades accessor in place of the assembly lookup; null forgets the binding.
        /// </summary>
        internal static void BindAccessorForTests(Type accessorType)
        {
            _nextResolveAttemptAt = 0f;
            Bind(accessorType);
        }

        // The type lookup retries every 2 s until Y4NGZUpgrades has loaded; once the type is found its
        // method is bound once, and a type without the contract method stays unentitled.
        private static bool Resolve()
        {
            if (_accessorType != null)
                return _canRepairBatteries != null;

            if (Time.realtimeSinceStartup < _nextResolveAttemptAt)
                return false;

            _nextResolveAttemptAt = Time.realtimeSinceStartup + 2f;
            Type accessorType;
            try
            {
                accessorType = Type.GetType(AccessorTypeName, throwOnError: false);
            }
            catch
            {
                return false;
            }

            if (accessorType == null)
                return false;

            Bind(accessorType);
            return _canRepairBatteries != null;
        }

        private static void Bind(Type accessorType)
        {
            _accessorType = accessorType;
            _canRepairBatteries = null;
            if (accessorType == null)
                return;

            MethodInfo method = FindRepairAccessor(accessorType);
            if (method != null)
            {
                _canRepairBatteries = (Func<PlayerControllerB, bool>)Delegate.CreateDelegate(
                    typeof(Func<PlayerControllerB, bool>), method, throwOnBindFailure: false);
            }

            if (_canRepairBatteries == null)
            {
                ModuleDiagnostics.WarnOnce(
                    "shipsystems.battery.technicianAccessor",
                    $"[LGUShipSystems.Battery] {accessorType.FullName} has no static bool {AccessorMethodName}(PlayerControllerB); " +
                    "the Field Mechanic battery repair stays off.");
            }
        }
    }
}
