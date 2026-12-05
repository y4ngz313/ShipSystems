namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 U3, #1760 D6: which enemies the turret feed outlines in red, which of their renderers, and how
    /// often it looks. Local presentation for the local operator only. Free of Unity calls, so
    /// ShipTurretRegression links it.
    /// </summary>
    internal static class ShipTurretOutlineRules
    {
        /// <summary>The target rescan cadence, the CCTV feed's.</summary>
        internal const float ScanIntervalSeconds = 0.20f;

        /// <summary>The outline colour channel of a hostile: Core's halo channel 0, hostile red (255,10,0).</summary>
        internal const int HostileChannel = 0;

        /// <summary>The overlay lease the turret's outline effect holds on the turret camera.</summary>
        internal const string LeaseName = "turret-outline";

        /// <summary>#1760 D6: the outline's line offset in view texels on the 512x384 feed, whatever the screen size.</summary>
        internal const float LineTexels = 2f;

        /// <summary>
        /// #1760 D6: every live EnemyAI within reach counts as hostile; the turret has no objective split.
        /// Liveness mirrors LethalCCTV's <c>CctvTargetCache.AddHostileTarget</c> (alive and active in the
        /// hierarchy). Location is no longer a rule: the outline is depth-tested against the feed's scene
        /// depth, so an enemy indoors, in the ship or behind a wall gets no line because the camera cannot
        /// see it. Reach is <paramref name="distanceSq"/> &lt;= <paramref name="radius"/> squared; a
        /// non-finite distance, or a radius that is not a finite positive number, never matches.
        /// </summary>
        internal static bool IsHostileTarget(bool dead, bool activeInHierarchy, float distanceSq, float radius)
        {
            if (dead || !activeInHierarchy)
                return false;
            if (!IsFinite(radius) || radius <= 0f || !IsFinite(distanceSq))
                return false;
            return distanceSq <= radius * radius;
        }

        /// <summary>
        /// #1760 D6: the renderer's <paramref name="layer"/> is one the turret camera draws
        /// (<paramref name="feedCullingMask"/>). A renderer the feed never draws (a radar icon, a scan node)
        /// has no scene depth of its own, so its mask would test against whatever stands behind it.
        /// </summary>
        internal static bool IsFeedVisibleLayer(int layer, int feedCullingMask)
        {
            if (layer < 0 || layer > 31)
                return false;
            return (feedCullingMask & (1 << layer)) != 0;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
