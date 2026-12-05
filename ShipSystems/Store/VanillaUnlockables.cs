using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Store
{
    /// <summary>The game's own ship unlockables: its first 34 list slots or a vanilla name; any other unlockable was added by a mod.</summary>
    internal static class VanillaUnlockables
    {
        // Source: the game's UnlockablesList asset, 34 entries, read 2026-11-09.
        private static readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Orange suit", "Green suit", "Hazard suit", "Pajama suit", "Cozy lights", "Teleporter",
            "Television", "Cupboard", "File Cabinet", "Toilet", "Shower", "Light switch", "Record player",
            "Table", "Romantic table", "Bunkbeds", "Terminal", "Signal translator", "Loud horn",
            "Inverse Teleporter", "JackOLantern", "Welcome mat", "Goldfish", "Plushie pajama man",
            "Purple Suit", "Bee Suit", "Bunny Suit", "Disco Ball", "Microwave", "Sofa chair", "Fridge",
            "Classic painting", "Electric chair", "Dog house",
        };

        /// <summary>How many slots at the start of the game's unlockables list are the game's own (ids 0-33).</summary>
        internal const int Count = 34;

        /// <summary>True when <paramref name="name"/>, trimmed and in any case, names a vanilla unlockable.</summary>
        internal static bool Contains(string name) => name != null && Names.Contains(name.Trim());

        /// <summary>
        /// True for one of the game's first <see cref="Count"/> list slots or a vanilla name, so a translation
        /// mod that renames a vanilla unlockable keeps it vanilla. An id below zero is unknown: name only.
        /// </summary>
        internal static bool IsVanilla(int unlockableId, string name)
            => (unlockableId >= 0 && unlockableId < Count) || Contains(name);
    }
}
