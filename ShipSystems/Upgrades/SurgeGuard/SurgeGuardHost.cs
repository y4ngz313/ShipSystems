using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.SurgeGuard
{
    /// <summary>#1760 S3 enables the battery counterattack only for an owning host.</summary>
    internal static class SurgeGuardHost
    {
        internal static bool Installed { get; private set; }

        internal static void Apply(int level, bool isHost)
        {
            bool installed = isHost && level >= 1;
            if (Installed == installed) return;
            Installed = installed;

            if (Installed)
                ModuleLog.ShipSystems.LogInfo($"[ShipSystems.SurgeGuard] Host surge guard installed (level {level}).");
            else
                ModuleLog.ShipSystems.LogInfo("[ShipSystems.SurgeGuard] Host surge guard removed.");
        }
    }
}
