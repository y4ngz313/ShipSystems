using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.ReserveCell
{
    /// <summary>#1760 W13-S2 allows the extra battery break per landing only for an owning host.</summary>
    internal static class ReserveCellHost
    {
        internal static bool Installed { get; private set; }

        internal static void Apply(int level, bool isHost)
        {
            bool installed = isHost && level >= 1;
            if (Installed == installed) return;
            Installed = installed;

            if (Installed)
                ModuleLog.ShipSystems.LogInfo($"[ShipSystems.ReserveCell] Host reserve cell installed (level {level}).");
            else
                ModuleLog.ShipSystems.LogInfo("[ShipSystems.ReserveCell] Host reserve cell removed.");
        }
    }
}
