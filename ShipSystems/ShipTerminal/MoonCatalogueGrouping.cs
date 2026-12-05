using System;
using System.Collections.Generic;
using Y4NGZCore.Moons;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed class MoonGroupPlan
    {
        internal string Key;
        internal string DisplayName;
        internal List<int> Members;
        internal bool IsFlat;
        internal bool IsLeftover;
        internal bool IsSpecial;
    }

    internal struct MoonSourceAccess
    {
        internal bool Unlocked;
        internal string LockedConstellationName;
    }

    internal static class MoonCatalogueGrouping
    {
        internal const string UngroupedKey = "frontier";
        internal const string LeftoverDisplayName = "Other";

        internal static string NormalizeKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            string lower = value.ToLowerInvariant();
            int firstRemoved = 0;
            while (firstRemoved < lower.Length && (char.IsLetterOrDigit(lower[firstRemoved]) || lower[firstRemoved] == '/'))
                firstRemoved++;
            if (firstRemoved == lower.Length)
                return lower;

            char[] characters = lower.ToCharArray();
            int length = firstRemoved;
            for (int i = firstRemoved + 1; i < characters.Length; i++)
            {
                char character = characters[i];
                if (char.IsLetterOrDigit(character) || character == '/')
                    characters[length++] = character;
            }

            return new string(characters, 0, length);
        }

        /// <summary>Configuration order wins over auto-detected names; exclusions always win.</summary>
        internal static List<int> OrderSpecials(
            IReadOnlyList<IReadOnlyList<string>> routeNames, IReadOnlyList<bool> autoDetected, string config)
        {
            var included = new List<string>();
            var excluded = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in (config ?? string.Empty).Split(','))
            {
                string token = raw.Trim();
                bool remove = token.StartsWith("-", StringComparison.Ordinal);
                string key = NormalizeSpecialConfigName(remove ? token.Substring(1) : token);
                if (key.Length == 0)
                    continue;
                if (remove)
                    excluded.Add(key);
                else if (!included.Contains(key))
                    included.Add(key);
            }

            var ranked = new List<(int Index, int Rank, string Name)>();
            for (int i = 0; i < (routeNames?.Count ?? 0); i++)
            {
                IReadOnlyList<string> names = routeNames[i];
                string display = NormalizeKey(names != null && names.Count > 1 ? names[1] : null);
                string noun = NormalizeKey(names != null && names.Count > 2 ? names[2] : null);
                if (excluded.Contains(display) || excluded.Contains(noun))
                    continue;
                int rank = included.IndexOf(display);
                if (rank < 0)
                    rank = included.IndexOf(noun);
                if (rank < 0 && (autoDetected == null || i >= autoDetected.Count || !autoDetected[i]))
                    continue;
                ranked.Add((i, display == "gordion" ? -1 : rank >= 0 ? rank : included.Count, display));
            }
            ranked.Sort((left, right) =>
            {
                int compare = left.Rank.CompareTo(right.Rank);
                if (compare == 0)
                    compare = string.Compare(left.Name, right.Name, StringComparison.Ordinal);
                return compare != 0 ? compare : left.Index.CompareTo(right.Index);
            });
            var ordered = new List<int>(ranked.Count);
            foreach (var entry in ranked)
                ordered.Add(entry.Index);
            return ordered;
        }

        // Config accepts the same spelling as a level's PlanetName ("71 Gordion", "84-2 Roart"): a leading
        // word made only of digits and '-' with at least one digit is dropped when text follows it. This
        // mirrors MoonRouteInfo.CleanPlanetName (MoonModels.cs), which this file cannot call because the
        // regression project compiles it without MoonModels.cs; keep the two rules identical. Only
        // special-list tokens lose that prefix; constellation matching continues to use NormalizeKey's
        // existing identity rules.
        private static string NormalizeSpecialConfigName(string name)
        {
            name = name.TrimStart();
            int prefixEnd = 0;
            bool digit = false;
            while (prefixEnd < name.Length && (char.IsDigit(name[prefixEnd]) || name[prefixEnd] == '-'))
            {
                digit |= char.IsDigit(name[prefixEnd]);
                prefixEnd++;
            }
            if (digit && prefixEnd < name.Length && char.IsWhiteSpace(name[prefixEnd]))
            {
                string rest = name.Substring(prefixEnd).TrimStart();
                if (rest.Length > 0)
                    name = rest;
            }
            return NormalizeKey(name);
        }

        /// <summary>
        /// Each route supplies [planet name, display name with its numeric prefix already stripped, noun word].
        /// Null names are allowed; only the noun slot permits a reverse-contains match, preserving configured aliases.
        /// </summary>
        internal static List<MoonGroupPlan> Plan(
            IReadOnlyList<IReadOnlyList<string>> routeNames,
            bool constellationsPluginLoaded,
            Func<IReadOnlyList<ConstellationListing>> loadListings,
            IReadOnlyList<int> specialOrder = null)
        {
            int routeCount = routeNames?.Count ?? 0;
            if (routeCount == 0)
                return new List<MoonGroupPlan>();

            var special = new bool[routeCount];
            var specialMembers = new List<int>();
            if (specialOrder != null)
            {
                foreach (int index in specialOrder)
                {
                    if (index < 0 || index >= routeCount || special[index])
                        continue;
                    special[index] = true;
                    specialMembers.Add(index);
                }
            }

            List<MoonGroupPlan> result = specialMembers.Count > 0
                ? new List<MoonGroupPlan> { new MoonGroupPlan
                    { Key = "special", DisplayName = "Special Moons", Members = specialMembers, IsSpecial = true } }
                : new List<MoonGroupPlan>();

            if (!constellationsPluginLoaded)
            {
                result.Add(FlatPlan(routeCount, special));
                return result;
            }

            IReadOnlyList<ConstellationListing> listings = loadListings();
            if (listings == null || listings.Count == 0)
            {
                result.Add(FlatPlan(routeCount, special));
                return result;
            }

            var names = new RouteNames[routeCount];
            for (int i = 0; i < routeCount; i++)
                names[i] = new RouteNames(routeNames[i]);

            var matched = new bool[routeCount];
            var order = new int[routeCount];
            Comparison<int> compare = (left, right) =>
            {
                int position = order[left].CompareTo(order[right]);
                return position != 0 ? position : left.CompareTo(right);
            };
            var groups = new List<MoonGroupPlan>(listings.Count + 1);
            for (int listingIndex = 0; listingIndex < listings.Count; listingIndex++)
            {
                ConstellationListing listing = listings[listingIndex];
                int moonCount = listing.Moons?.Count ?? 0;
                var moons = new string[moonCount];
                for (int i = 0; i < moonCount; i++)
                    moons[i] = NormalizeKey(listing.Moons[i]);

                var members = new List<int>();
                for (int routeIndex = 0; routeIndex < routeCount; routeIndex++)
                {
                    if (special[routeIndex])
                        continue;
                    if (!MoonMatches(names[routeIndex], moons))
                        continue;

                    members.Add(routeIndex);
                    matched[routeIndex] = true;
                    order[routeIndex] = GetOrder(names[routeIndex], moons);
                }
                members.Sort(compare);
                groups.Add(new MoonGroupPlan { Key = listing.Key, DisplayName = listing.DisplayName, Members = members });
            }

            List<int> leftovers = null;
            for (int i = 0; i < routeCount; i++)
            {
                if (special[i])
                    continue;
                if (matched[i])
                    continue;

                if (leftovers == null)
                    leftovers = new List<int>();
                leftovers.Add(i);
            }

            if (leftovers != null)
            {
                groups.Add(new MoonGroupPlan
                {
                    Key = UngroupedKey,
                    DisplayName = LeftoverDisplayName,
                    Members = leftovers,
                    IsLeftover = true,
                });
            }

            result.AddRange(groups);
            return result;
        }

        // A special display group can contain routes from several real constellations.
        // Preserve the original gate for each route; when listings overlap, an unlocked
        // source remains a valid way to reach that route.
        internal static MoonSourceAccess[] GetSourceAccess(
            int routeCount, IReadOnlyList<MoonGroupPlan> sourceGroups, Func<string, bool> isUnlocked)
        {
            var access = new MoonSourceAccess[routeCount];
            foreach (MoonGroupPlan group in sourceGroups)
            {
                bool unlocked = group.IsFlat || group.IsLeftover || isUnlocked(group.DisplayName);
                foreach (int member in group.Members)
                {
                    if (unlocked)
                    {
                        access[member].Unlocked = true;
                        access[member].LockedConstellationName = null;
                    }
                    else if (!access[member].Unlocked && access[member].LockedConstellationName == null)
                    {
                        access[member].LockedConstellationName = group.DisplayName;
                    }
                }
            }

            return access;
        }

        private static MoonGroupPlan FlatPlan(int routeCount, bool[] special)
        {
            var members = new List<int>(routeCount);
            for (int i = 0; i < routeCount; i++)
            {
                if (!special[i])
                    members.Add(i);
            }
            return new MoonGroupPlan { Key = UngroupedKey, DisplayName = string.Empty, Members = members, IsFlat = true };
        }

        private static bool MoonMatches(RouteNames names, string[] moons)
        {
            for (int i = 0; i < moons.Length; i++)
            {
                if (moons[i].Length > 0 && Matches(names, moons[i]))
                    return true;
            }

            return false;
        }

        private static int GetOrder(RouteNames names, string[] moons)
        {
            for (int i = 0; i < moons.Length; i++)
            {
                if (Matches(names, moons[i]))
                    return i;
            }

            return 9999;
        }

        private static bool Matches(RouteNames names, string moon)
        {
            return names.Display.Contains(moon)
                || names.Planet.Contains(moon)
                || (names.Noun.Length > 0 && (names.Noun.Contains(moon) || moon.Contains(names.Noun)));
        }

        private readonly struct RouteNames
        {
            internal readonly string Planet;
            internal readonly string Display;
            internal readonly string Noun;

            internal RouteNames(IReadOnlyList<string> names)
            {
                int count = names?.Count ?? 0;
                Planet = NormalizeKey(count > 0 ? names[0] : null);
                Display = NormalizeKey(count > 1 ? names[1] : null);
                Noun = NormalizeKey(count > 2 ? names[2] : null);
            }
        }
    }

    /// <summary>
    /// The scroll arithmetic the moons page's route table and constellation rail share: a
    /// cursor that visits every entry with wrap, and a window of fixed height that follows it.
    /// </summary>
    internal static class MoonListWindow
    {
        /// <summary>
        /// The window's first entry after the cursor moved: scrolled just far enough to show
        /// the cursor, so a wrap from the last entry to the first (or back) carries the window
        /// with it, and clamped so a list that shrank never leaves blank rows at the bottom.
        /// </summary>
        internal static int Follow(int top, int cursor, int count, int rows)
        {
            if (count <= 0 || rows <= 0)
                return 0;

            cursor = Math.Min(Math.Max(cursor, 0), count - 1);
            if (cursor < top)
                top = cursor;
            else if (cursor >= top + rows)
                top = cursor - rows + 1;

            return Math.Min(Math.Max(top, 0), Math.Max(0, count - rows));
        }

        /// <summary>The cursor moved by <paramref name="delta"/>, wrapping at both ends.</summary>
        internal static int Step(int cursor, int count, int delta)
        {
            if (count <= 0)
                return 0;

            int next = (cursor + delta) % count;
            return next < 0 ? next + count : next;
        }
    }
}
