namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1760 W14-D: one of the TURRET refit's two wall guns. The byte value is the side id on every side-bearing turret
    /// message (since protocol revision 12): never renumber.
    /// </summary>
    public enum TurretSide : byte
    {
        /// <summary>T01, on the port (+Z) wall.</summary>
        Port = 0,

        /// <summary>T02, on the starboard (-Z) wall.</summary>
        Starboard = 1,
    }

    /// <summary>
    /// #1760 W14-D: helpers for <see cref="TurretSide"/>. An undefined value reads as <see cref="TurretSide.Port"/>
    /// wherever a gun must be named, as an undefined layout reads as Vanilla. Free of Unity calls.
    /// </summary>
    internal static class TurretSides
    {
        /// <summary>How many guns the refit mounts; side ids run 0..Count-1.</summary>
        internal const int Count = 2;

        /// <summary>Whether a received side byte names a gun.</summary>
        internal static bool IsValid(byte wire)
        {
            return wire < Count;
        }

        internal static bool IsValid(TurretSide side)
        {
            return (byte)side < Count;
        }

        /// <summary>The console's name for the gun: "T01 PORT" or "T02 STBD".</summary>
        internal static string Tag(TurretSide side)
        {
            return side == TurretSide.Starboard ? "T02 STBD" : "T01 PORT";
        }

        internal static TurretSide Other(TurretSide side)
        {
            return side == TurretSide.Starboard ? TurretSide.Port : TurretSide.Starboard;
        }
    }
}
