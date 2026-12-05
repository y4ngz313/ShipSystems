using System.Collections.Generic;
using System.Linq;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed class MoonRouteInfo
    {
        internal SelectableLevel Level;
        internal TerminalNode Node;
        // The node vanilla's ROUTE ... CONFIRM step hands to LoadNewNodeIfAffordable, resolved
        // once with the route list so routing never has to rediscover it from Node.
        internal TerminalNode ConfirmNode;
        internal TerminalKeyword NounKeyword;
        internal int RouteIndex;
        internal int Price;
        internal int SortIndex;
        // Only the MOONS presentation uses these: a displayed special route retains the
        // gate of its real source constellation, rather than inheriting the synthetic group.
        internal bool SourceConstellationLocked;
        internal string LockedConstellationName;

        internal string DisplayName => CleanPlanetName(Level?.PlanetName ?? NounKeyword?.word);

        // A modded moon's catalogue number is not part of its name: the leading word made only
        // of digits and '-' with at least one digit ("84-2 Roart", "-42 Hyx") is dropped when
        // text follows it. "Asteroid-13" and "Fission-C" keep theirs. The MOONS page's
        // ARRIVE AT cell cleans LethalConstellations' default moon with it too.
        internal static string CleanPlanetName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "Unknown";

            string trimmed = value.Trim();
            int firstSpace = trimmed.IndexOf(' ');
            if (firstSpace > 0)
            {
                string word = trimmed.Substring(0, firstSpace);
                if (word.All(c => char.IsDigit(c) || c == '-') && word.Any(char.IsDigit))
                {
                    string rest = trimmed.Substring(firstSpace + 1).Trim();
                    if (rest.Length > 0)
                        trimmed = rest;
                }
            }

            return string.IsNullOrWhiteSpace(trimmed) ? "Unknown" : trimmed;
        }
    }

    internal sealed class ConstellationInfo
    {
        internal string Name;
        internal List<string> MoonNames = new List<string>();
        internal List<MoonRouteInfo> Routes = new List<MoonRouteInfo>();
        internal bool Unlocked;
        // Synthetic catch-all: every route in one group, built when the LethalConstellations
        // plugin is not loaded (whether or not its cfg file exists) and always
        // for the MOONS page, whose moon list is one table.
        internal bool IsFallback;
        // Synthetic special group (or the leading portion of a flat catalogue).
        internal bool IsSpecial;
        internal int SpecialRouteCount;
    }

    internal enum RouteResult
    {
        Success,
        AlreadyOrbiting,
        ShipBusy,
        CreditsBusy,
        ChallengeFile,
        RouteLocked,
        NoTerminal,
        NoRoute,
        NotEnoughFuel,
        // Vanilla's purchase step loaded one of its own denial nodes (credits, challenge
        // moon, ...); the attempt's result text is that node's text.
        TerminalDenied,
        RouteRejected,
        RequestSent,
    }
}
