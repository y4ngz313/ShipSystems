using System;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1760 W15-A: the shell's blast. Enemies within <see cref="RadiusMetres"/> take <see cref="CentreDamage"/> at the
    /// centre falling linearly to <see cref="EdgeDamage"/> at the edge, once each, from the host. Players die inside
    /// <see cref="PlayerKillRangeMetres"/> and take <see cref="PlayerDamage"/> inside <see cref="PlayerDamageRangeMetres"/>
    /// through vanilla's <c>Landmine.SpawnExplosion</c>, which every peer runs for its own player; vanilla's own enemy hit
    /// inside that call is suppressed (<see cref="SuppressVanillaEnemyHit"/>), so enemy damage is only this table. Free of
    /// Unity calls, so the regression suites link it.
    /// </summary>
    internal static class ShipTurretBlast
    {
        internal const float RadiusMetres = 5f;
        internal const int CentreDamage = 10;
        internal const int EdgeDamage = 5;
        internal const float PlayerKillRangeMetres = 2f;
        internal const float PlayerDamageRangeMetres = 5f;
        internal const int PlayerDamage = 40;

        /// <summary>True only inside the turret's own <c>Landmine.SpawnExplosion</c> call (set and reset around it in a try/finally).</summary>
        internal static bool SuppressVanillaEnemyHit;

        /// <summary>
        /// An enemy's blast damage at <paramref name="distanceMetres"/> from the burst (its nearest hitbox point): 0 when
        /// the line of sight is blocked, the distance is NaN or beyond <see cref="RadiusMetres"/>; <see cref="CentreDamage"/>
        /// at or inside 0; else the linear fall to <see cref="EdgeDamage"/>, rounded half away from zero (0 m 10, 2.5 m 8,
        /// 5 m 5, 5.01 m 0).
        /// </summary>
        internal static int EnemyDamage(float distanceMetres, bool lineOfSightBlocked)
        {
            if (lineOfSightBlocked || float.IsNaN(distanceMetres) || distanceMetres > RadiusMetres)
                return 0;
            if (distanceMetres <= 0f)
                return CentreDamage;

            double damage = CentreDamage - (CentreDamage - EdgeDamage) * (double)distanceMetres / RadiusMetres;
            return (int)Math.Round(damage, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Whether a vanilla enemy hit is skipped: only inside the turret's own explosion call, and only vanilla's
        /// explosion hit (no player, hit id -1); the turret's own hits carry their hit id and always land.
        /// </summary>
        internal static bool SuppressesEnemyHit(bool hasPlayerWhoHit, int hitId)
        {
            return SuppressVanillaEnemyHit && hitId == -1 && !hasPlayerWhoHit;
        }
    }
}
