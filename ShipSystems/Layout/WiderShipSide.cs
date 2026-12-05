namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The side the Wider Ship hull extends (#1904). The values are Wider Ship 1.4.3's own
    /// <c>WiderShipMod.Side</c>, so its config value and the wire carry the same number.
    /// </summary>
    internal enum WiderShipSide
    {
        Left = 0,
        Right = 1,
        Both = 2,
    }

    /// <summary>A long face of the hull in ship-local space: Left is the -z face, Right the +z face (#1904).</summary>
    internal enum HullFace
    {
        Left,
        Right,
    }

    /// <summary>
    /// The per-side rules of the Wider Ship refit (#1904). Pure: the hull build, the fixtures and
    /// the regression suite share them.
    /// </summary>
    internal static class WiderShipSideRules
    {
        private const string LeftName = "Left";
        private const string RightName = "Right";
        private const string BothName = "Both";

        /// <summary>The side a raw config or wire value names; anything but 0, 1 or 2 is Both.</summary>
        internal static WiderShipSide FromRaw(int raw)
        {
            switch (raw)
            {
                case (int)WiderShipSide.Left:
                    return WiderShipSide.Left;
                case (int)WiderShipSide.Right:
                    return WiderShipSide.Right;
                default:
                    return WiderShipSide.Both;
            }
        }

        /// <summary>
        /// The side a build of <paramref name="layout"/> extends: the configured side for Wider, Both
        /// for every other layout (2 Story Ship has no one-side wider hull).
        /// </summary>
        internal static WiderShipSide Effective(ShipLayoutType layout, WiderShipSide configured)
        {
            return layout == ShipLayoutType.Wider ? FromRaw((int)configured) : WiderShipSide.Both;
        }

        /// <summary>True when <paramref name="layout"/> has the Wider hull and it extends <paramref name="face"/>.</summary>
        internal static bool Extends(ShipLayoutType layout, WiderShipSide side, HullFace face)
        {
            bool widerHull = layout == ShipLayoutType.Wider || layout == ShipLayoutType.WiderAndTwoStory;
            if (!widerHull)
                return false;

            return side == WiderShipSide.Both
                || (side == WiderShipSide.Left && face == HullFace.Left)
                || (side == WiderShipSide.Right && face == HullFace.Right);
        }

        /// <summary>
        /// The layout a fixture on <paramref name="face"/> takes its place from: a fixture on an extended
        /// face uses its Both place, one on a face that is not extended its vanilla place.
        /// </summary>
        internal static ShipLayoutType FixtureLayout(ShipLayoutType layout, WiderShipSide side, HullFace face)
        {
            return layout == ShipLayoutType.Wider && !Extends(layout, side, face)
                ? ShipLayoutType.Vanilla
                : layout;
        }

        /// <summary>The name of the hull root this mod instantiates for <paramref name="side"/>.</summary>
        internal static string RootName(WiderShipSide side)
        {
            switch (side)
            {
                case WiderShipSide.Left:
                    return "ShipLeft_LGU";
                case WiderShipSide.Right:
                    return "ShipRight_LGU";
                default:
                    return "ShipBoth_LGU";
            }
        }

        /// <summary>True for the three hull root names <see cref="RootName"/> gives.</summary>
        internal static bool IsWiderRootName(string name)
        {
            return name == RootName(WiderShipSide.Left)
                || name == RootName(WiderShipSide.Right)
                || name == RootName(WiderShipSide.Both);
        }

        /// <summary>The hull prefab in Wider Ship's <c>newship</c> bundle.</summary>
        internal static string PrefabName(WiderShipSide side)
        {
            return "Ship" + SideName(side) + ".prefab";
        }

        /// <summary>The poster mesh in Wider Ship's <c>newship</c> bundle.</summary>
        internal static string PosterMeshName(WiderShipSide side)
        {
            return "Plane.001" + SideName(side) + ".fbx";
        }

        /// <summary>Wider Ship's <c>Walls.CreateWalls</c>: the left inner wall for Left or Both.</summary>
        internal static bool BuildsLeftWall(WiderShipSide side, bool twoStoryActive)
        {
            return side == WiderShipSide.Left || side == WiderShipSide.Both;
        }

        /// <summary>Wider Ship's <c>Walls.CreateWalls</c>: the right inner wall for Right or Both, never with 2 Story Ship.</summary>
        internal static bool BuildsRightWall(WiderShipSide side, bool twoStoryActive)
        {
            return (side == WiderShipSide.Right || side == WiderShipSide.Both) && !twoStoryActive;
        }

        /// <summary>The value CustomPosters 4.x reads as its Wider Ship extended side.</summary>
        internal static string CustomPostersName(WiderShipSide side)
        {
            return SideName(side);
        }

        private static string SideName(WiderShipSide side)
        {
            switch (side)
            {
                case WiderShipSide.Left:
                    return LeftName;
                case WiderShipSide.Right:
                    return RightName;
                default:
                    return BothName;
            }
        }
    }

    /// <summary>
    /// The side's place on the wire (#1904, protocol revision 14): one int32 after <c>RefitState</c>'s
    /// counted ints and after <c>RefitTransition</c>'s layout int. A reader reads it only when enough
    /// bytes remain; an absent or unknown side is Both.
    /// </summary>
    internal static class RefitSideWire
    {
        /// <summary>The bytes the side takes.</summary>
        internal const int Size = sizeof(int);

        internal static int Encode(WiderShipSide side)
        {
            return (int)WiderShipSideRules.FromRaw((int)side);
        }

        /// <summary>True when <paramref name="remainingBytes"/> still hold a side.</summary>
        internal static bool IsPresent(int remainingBytes)
        {
            return remainingBytes >= Size;
        }

        /// <summary>The side a payload carries; absent (<paramref name="present"/> false) or unknown is Both.</summary>
        internal static WiderShipSide Decode(bool present, int raw)
        {
            return present ? WiderShipSideRules.FromRaw(raw) : WiderShipSide.Both;
        }
    }
}
