using Y4NGZCompany.ShipSystems.Turret;

namespace Y4NGZCompany.ShipSystems.Surveillance
{
    /// <summary>
    /// Debug Tools' DebugGUI turret tab reflects these names and signatures. Placement buttons log both wall
    /// mounts (table against standing), and preview buttons control the local console view. Keep this surface
    /// reflection-only, with no Debug Tools reference.
    /// SetScanlines, SetScanlineKeyword, SetScanlineFloat and DescribeScreen are the scanline
    /// isolation surface; DescribeGuns, SolveAim, PreviewGun, AimGun, SweepClearance, ConsoleSelect and ConsoleAimAt the
    /// two-gun proof surface, reached by the Debug Tools <c>turret_debug</c> bus command. Gun ids: 0 = T01 PORT,
    /// 1 = T02 STBD.
    /// </summary>
    public static class ShipTurretDebugApi
    {
        /// <summary>Logs both guns' table mounts for the current layout against the mounts that stand.</summary>
        public static void StartPlacement()
        {
            ShipTurret.DebugDescribeMounts();
        }

        /// <summary>Logs both guns' table mounts for a layout name (ShipLayoutType, case-insensitive).</summary>
        public static void StartPlacement(string layoutName)
        {
            ShipTurret.DebugDescribeMounts(layoutName);
        }

        /// <summary>Local preview of the selected gun's view on the console screen; nothing is sent.</summary>
        public static void ShowPreview()
        {
            ShipTurret.DebugSetPreview(true);
        }

        public static void ClearPreview()
        {
            ShipTurret.DebugSetPreview(false);
        }

        /// <summary>Local preview of gun <paramref name="side"/> (0 port, 1 starboard) on the console screen; nothing is sent.</summary>
        public static void PreviewGun(int side)
        {
            ShipTurret.DebugPreviewGun(side);
        }

        /// <summary>Unlock, spawn, layout, both guns in brief, the lease and the selection.</summary>
        public static string GetStatus()
        {
            return ShipTurret.DebugGetStatus();
        }

        /// <summary>
        /// Per gun: mount (ship-local and world), yaw and pitch pivots, muzzle and camera in world space, every aim, the yaw
        /// limit, the cooldown and each collider proxy's name, layer, enabled, isTrigger and world bounds; then the operator,
        /// the host's and this peer's selected gun and the layout.
        /// </summary>
        public static string DescribeGuns()
        {
            return ShipTurret.DebugDescribeGuns();
        }

        /// <summary>The mount-relative yaw and pitch that point gun <paramref name="side"/>'s muzzle at a world point, and whether that aim is inside its clamps; aims nothing.</summary>
        public static string SolveAim(int side, float wx, float wy, float wz)
        {
            return ShipTurret.DebugSolveAim(side, wx, wy, wz);
        }

        /// <summary>Host only, while nobody operates: aims gun <paramref name="side"/> through the host authority's clamps and replicates it.</summary>
        public static string AimGun(int side, float yawDeg, float pitchDeg)
        {
            return ShipTurret.DebugAimGun(side, yawDeg, pitchDeg);
        }

        /// <summary>
        /// Host only, while nobody operates: sweeps gun <paramref name="side"/> over its whole yaw and pitch envelope in
        /// <paramref name="stepDeg"/> steps (at least 1; the limits and the pitch floor always included) and overlaps its
        /// YawRing, Housing and Barrels proxies with the scene, ignoring triggers, both turret mounts, players and the
        /// ScanNode/NavigationSurface helpers. Returns the layout, the envelope, the poses tested and every contact as
        /// <c>yaw/pitch proxy collider@layer</c> (at most 40 lines) or <c>clear</c>, with the contacts below the pitch floor
        /// listed apart. Restores the gun's pose; nothing is sent.
        /// </summary>
        public static string SweepClearance(int side, float stepDeg)
        {
            return ShipTurret.DebugSweepClearance(side, stepDeg);
        }

        /// <summary>
        /// The console's Left (<paramref name="side"/> 0) or Right (1) arrow press: the same gate and gun switch, local only.
        /// Refused unless the local player operates from the console; returns the result with the seeded aim.
        /// </summary>
        public static string ConsoleSelect(int side)
        {
            return TurretConsole.DebugConsoleSelect(side);
        }

        /// <summary>
        /// Turns the selected gun toward a world point through the console's own aim, as mouse look does (the gun's yaw
        /// stops and the pitch clamp, then the prediction sent to the host). Refused unless the local player operates from
        /// the console; returns the solved and applied yaw and pitch.
        /// </summary>
        public static string ConsoleAimAt(float wx, float wy, float wz)
        {
            return TurretConsole.DebugConsoleAimAt(wx, wy, wz);
        }

        /// <summary>Hides (false) or restores (true) the console's scanline overlay; hidden stays hidden across view rebinds.</summary>
        public static void SetScanlines(bool on)
        {
            ShipTurret.DebugSetScanlines(on);
        }

        /// <summary>Enables or disables a shader keyword on the live scanline material.</summary>
        public static void SetScanlineKeyword(string keyword, bool on)
        {
            ShipTurret.DebugSetScanlineKeyword(keyword, on);
        }

        /// <summary>Sets a float property on the live scanline material; logs a warning when the property is absent.</summary>
        public static void SetScanlineFloat(string property, float value)
        {
            ShipTurret.DebugSetScanlineFloat(property, value);
        }

        /// <summary>Multi-line dump of the live screen, scanline and sight-line materials and renderers.</summary>
        public static string DescribeScreen()
        {
            return ShipTurret.DebugDescribeScreen();
        }
    }
}
