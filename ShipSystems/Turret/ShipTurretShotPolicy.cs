namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1760 S8: whether a host turret shot strikes an enemy or the world. The host gathers an overlap at the
    /// muzzle and a ray plus a sphere sweep along the barrel; this decides between what they found. Free of
    /// Unity calls, so ShipTurretRegression links it.
    /// </summary>
    internal static class ShipTurretShotPolicy
    {
        /// <summary>The sweep and muzzle-overlap radius, so a shot at an enemy's edge still lands.</summary>
        internal const float EnemyShotRadius = 0.72f;

        /// <summary>A live enemy this far beyond the nearest world hit still wins: it stands in or just behind that cover.</summary>
        internal const float EnemyPriorityLeeway = 1.15f;

        /// <summary>A muzzle-overlap enemy counts when its nearest point lies at most this far behind the muzzle.</summary>
        internal const float OverlapBehindToleranceMetres = 0.05f;

        /// <summary>
        /// A solid collider this close to the muzzle contains it: a world hit at distance 0, fed to
        /// <see cref="Resolve"/> as the nearest world hit. Small, so solids merely beside the barrel never block.
        /// </summary>
        internal const float MuzzleInsideRadius = 0.02f;

        /// <summary>
        /// The kind of hit one shot resolves to. An enemy touching the muzzle (<paramref name="overlapEnemy"/>) is a
        /// distance-0 contact and always wins. Otherwise the nearest live enemy the casts found wins when no world hit
        /// exists or it lies at most <see cref="EnemyPriorityLeeway"/> beyond the nearest world hit; then the world
        /// hit; then nothing.
        /// </summary>
        internal static ShipTurretHitKind Resolve(
            bool overlapEnemy,
            bool castEnemy,
            float castEnemyDistance,
            bool worldHit,
            float worldDistance)
        {
            if (overlapEnemy)
                return ShipTurretHitKind.Enemy;
            if (castEnemy && (!worldHit || castEnemyDistance <= worldDistance + EnemyPriorityLeeway))
                return ShipTurretHitKind.Enemy;
            return worldHit ? ShipTurretHitKind.World : ShipTurretHitKind.None;
        }

        /// <summary>
        /// A muzzle-overlap enemy whose nearest point is <paramref name="alongMetres"/> along the barrel (negative is
        /// behind the muzzle) counts as touching. A collider that contains the muzzle has the muzzle as its nearest
        /// point (0). An enemy wholly behind the muzzle, or a non-finite reading, never counts.
        /// </summary>
        internal static bool IsOverlapAhead(float alongMetres)
        {
            return !float.IsNaN(alongMetres) && !float.IsInfinity(alongMetres) && alongMetres >= -OverlapBehindToleranceMetres;
        }
    }
}
