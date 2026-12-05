using System;
using System.Collections.Generic;
using Y4NGZCompany.ShipSystems.Fuel;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed class ResolvedMoonRoute
    {
        internal TerminalKeyword NounKeyword;
        internal TerminalNode InfoNode;
        internal TerminalNode ConfirmNode;
        internal int RouteIndex;
        // The credits the route costs: its confirm node's price, or none while Fuel Only Travel is on (#1904 D7).
        internal int Price;
        internal int SortIndex;
    }

    internal sealed class MoonRouteResolution
    {
        internal readonly List<ResolvedMoonRoute> Routes = new List<ResolvedMoonRoute>();
        internal readonly List<string> Skipped = new List<string>();

        internal string FormatSkipLog()
        {
            return Skipped.Count == 0
                ? null
                : $"[Moons] Not listing {Skipped.Count} moon(s) without a usable route: {string.Join("; ", Skipped)}.";
        }
    }

    internal static class MoonRouteResolver
    {
        internal const string RouteVerb = "route";

        internal static MoonRouteResolution Resolve(IReadOnlyList<TerminalKeyword> allKeywords, IReadOnlyList<string> levelNames, bool fuelOnlyTravel)
        {
            var resolution = new MoonRouteResolution();
            int levelCount = levelNames?.Count ?? 0;
            var resolved = new bool[levelCount];
            int keywordCount = allKeywords?.Count ?? 0;
            for (int keywordIndex = 0; keywordIndex < keywordCount; keywordIndex++)
            {
                TerminalKeyword keyword = allKeywords[keywordIndex];
                if (keyword == null || !keyword.isVerb
                    || !string.Equals(keyword.word?.Trim(), RouteVerb, StringComparison.OrdinalIgnoreCase))
                    continue;

                CompatibleNoun[] nouns = keyword.compatibleNouns;
                if (nouns == null)
                    continue;

                for (int nounIndex = 0; nounIndex < nouns.Length; nounIndex++)
                {
                    CompatibleNoun noun = nouns[nounIndex];
                    if (noun == null || noun.noun == null || noun.result == null)
                        continue;

                    TerminalNode info = noun.result;
                    TerminalNode confirm = FindConfirmNode(info);
                    if (confirm == null)
                    {
                        resolution.Skipped.Add($"{noun.noun.word} (route noun has no confirm node)");
                        continue;
                    }

                    int index = confirm.buyRerouteToMoon;
                    if (index >= levelCount || string.IsNullOrWhiteSpace(levelNames[index]))
                    {
                        resolution.Skipped.Add($"{noun.noun.word} (route target {index} has no level)");
                        continue;
                    }

                    if (resolved[index])
                        continue;

                    resolved[index] = true;
                    resolution.Routes.Add(new ResolvedMoonRoute
                    {
                        NounKeyword = noun.noun,
                        InfoNode = info,
                        ConfirmNode = confirm,
                        RouteIndex = index,
                        Price = FuelOnlyTravelPolicy.EffectiveRouteCredits(confirm.itemCost, fuelOnlyTravel),
                        SortIndex = resolution.Routes.Count,
                    });
                }
            }

            for (int i = 0; i < levelCount; i++)
            {
                if (!resolved[i] && !string.IsNullOrWhiteSpace(levelNames[i]))
                    resolution.Skipped.Add($"{levelNames[i]} (no route noun)");
            }

            return resolution;
        }

        internal static TerminalNode FindConfirmNode(TerminalNode infoNode)
        {
            if (infoNode == null)
                return null;

            if (infoNode.buyRerouteToMoon >= 0 && !infoNode.isConfirmationNode)
                return infoNode;

            CompatibleNoun[] options = infoNode.terminalOptions;
            if (options == null)
                return null;

            TerminalNode first = null;
            TerminalNode sameIndex = null;
            for (int i = 0; i < options.Length; i++)
            {
                CompatibleNoun option = options[i];
                TerminalNode candidate = option?.result;
                if (candidate == null || candidate.buyRerouteToMoon < 0 || candidate.isConfirmationNode)
                    continue;

                if (option.noun != null && string.Equals(option.noun.word?.Trim(), "confirm", StringComparison.OrdinalIgnoreCase))
                    return candidate;

                if (first == null)
                    first = candidate;
                if (sameIndex == null && infoNode.buyRerouteToMoon >= 0
                    && candidate.buyRerouteToMoon == infoNode.buyRerouteToMoon)
                    sameIndex = candidate;
            }

            return sameIndex ?? first;
        }
    }
}
