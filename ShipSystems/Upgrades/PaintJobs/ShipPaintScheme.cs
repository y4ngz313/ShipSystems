using System;

namespace Y4NGZCompany.ShipSystems.Upgrades.PaintJobs
{
    /// <summary>
    /// #1560 S7e: the PAINT JOBS palette as plain colours, plus the level PaintJobsEffect last applied, so other
    /// presentation (the roof turret) can follow the hull without referencing the effect. No UnityEngine usage:
    /// the regression suites link it.
    /// </summary>
    internal static class ShipPaintScheme
    {
        internal readonly struct Rgb
        {
            internal readonly byte R, G, B;

            internal Rgb(byte r, byte g, byte b)
            {
                R = r;
                G = g;
                B = b;
            }
        }

        // The hull donor palette: src/Y4NGZShipSystems/assets/PaintJobs/author-paint.py PALETTES
        // and Textures/inventory.json "colours". #1760 W13-S5 added levels 5..8.
        internal static readonly Rgb HazardOrange = new Rgb(180, 87, 30);
        internal static readonly Rgb DeepNavy = new Rgb(36, 57, 86);
        internal static readonly Rgb MatteBlack = new Rgb(37, 40, 43);
        internal static readonly Rgb ForestGreen = new Rgb(50, 84, 44);
        internal static readonly Rgb ArcticWhite = new Rgb(184, 192, 198);
        internal static readonly Rgb CrimsonRed = new Rgb(150, 30, 40);
        internal static readonly Rgb SafetyYellow = new Rgb(194, 164, 30);

        /// <summary>The first painted level (Hazard Orange). Level 1 is Company Standard: the vanilla materials.</summary>
        internal const int FirstPaintedLevel = 2;

        /// <summary>The highest PAINT JOBS level (Safety Yellow); the catalogue entry's <c>maxLevel</c>.</summary>
        internal const int MaxLevel = 8;

        /// <summary>Painted schemes, levels <see cref="FirstPaintedLevel"/>..<see cref="MaxLevel"/>: one donor set each.</summary>
        internal const int PaintedSchemeCount = MaxLevel - FirstPaintedLevel + 1;

        /// <summary>
        /// Levels 2..8 (Hazard Orange, Deep Navy, Matte Black, Forest Green, Arctic White, Crimson Red, Safety Yellow)
        /// give true and the tint. 0 (unowned or disabled), 1 (Company Standard) and anything else give false: no
        /// palette tint. The hull keeps its authored paint and the roof turret shows steel.
        /// </summary>
        internal static bool TryGetTint(int level, out Rgb tint)
        {
            switch (level)
            {
                case 2: tint = HazardOrange; return true;
                case 3: tint = DeepNavy; return true;
                case 4: tint = MatteBlack; return true;
                case 5: tint = ForestGreen; return true;
                case 6: tint = ArcticWhite; return true;
                case 7: tint = CrimsonRed; return true;
                case 8: tint = SafetyYellow; return true;
                default: tint = default; return false;
            }
        }

        /// <summary>The level PaintJobsEffect last applied (0 until it runs). Read once by the turret when it spawns.</summary>
        internal static int AppliedLevel { get; private set; }

        /// <summary>Raised by <see cref="NotifyApplied"/> only when the level changes.</summary>
        internal static event Action<int> AppliedLevelChanged;

        internal static void NotifyApplied(int level)
        {
            if (level == AppliedLevel)
                return;

            AppliedLevel = level;
            AppliedLevelChanged?.Invoke(level);
        }
    }
}
