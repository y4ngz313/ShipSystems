using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Modules.Objectives;
using Y4NGZCore.Modules.Security;
using Y4NGZCore.Moons;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal static class MoonDataProvider
    {
        // A finale whose forced target has no usable route lists no moons; logged on entering
        // that state, not on every catalogue build.
        private static int _loggedUnroutableFinaleTarget = -1;

        // Vanilla node text can carry TMP markup (colour, sprites) that the fixed-width
        // detail zone would count as visible characters.
        private static readonly Regex RichTextTag = new Regex("<[^>]*>");

        /// <summary>
        /// Every listed moon carries the node vanilla's ROUTE ... CONFIRM step hands to
        /// <c>LoadNewNodeIfAffordable</c>, resolved from the terminal's own keywords. A moon
        /// without one is not listed: it could only ever answer "Route node unavailable".
        /// Nor is a moon LethalLevelLoader or DawnLib hides from the moons list
        /// (<see cref="MoonRouteVisibility"/>), so the MOONS page never lists a moon those mods
        /// hide; the skip entry names the owners that fired. A route whose level
        /// Core's SpecialMoonRule calls special stays listed when LethalLevelLoader's
        /// <c>IsRouteHidden</c> is its only hider, because LLL flags the Company moon hidden although
        /// vanilla routes there; a DawnLib hide or an LLL removal still drops a special moon. A kept
        /// route is reported in <paramref name="skipLog"/> too. <paramref name="skipLog"/> says
        /// which moons were left out and why, or is null.
        /// </summary>
        private static List<MoonRouteInfo> DiscoverRoutes(Terminal terminal, out string skipLog)
        {
            skipLog = null;
            MoonRouteResolution resolution = ResolveRoutes(terminal, out SelectableLevel[] levels);
            if (resolution == null)
                return new List<MoonRouteInfo>();

            var routes = new List<MoonRouteInfo>(resolution.Routes.Count);
            List<string> keptSpecial = null;
            foreach (ResolvedMoonRoute resolved in resolution.Routes)
            {
                SelectableLevel level = levels[resolved.RouteIndex];
                TerminalKeyword nounKeyword = resolved.NounKeyword;
                string routeNoun = nounKeyword != null ? nounKeyword.word : null;
                if (MoonRouteVisibility.IsDropped(level, routeNoun, out RouteHiders hiders))
                {
                    resolution.Skipped.Add($"{level.PlanetName} (hidden by {MoonRouteVisibility.DescribeHiders(hiders)})");
                    continue;
                }

                if (hiders != RouteHiders.None)
                {
                    // Special, so kept; the log says which owner flagged it and why
                    // the rule overrode the flag, so a playtest log shows a route kept on purpose.
                    Y4NGZCompany.Core.SpecialMoonReason reason = Y4NGZCompany.Core.SpecialMoonRule.Classify(level, routeNoun);
                    (keptSpecial ??= new List<string>()).Add(
                        $"{level.PlanetName} ({MoonRouteVisibility.DescribeHiders(hiders)}; special {reason}; route noun {routeNoun})");
                }

                routes.Add(new MoonRouteInfo
                {
                    Level = level,
                    Node = resolved.InfoNode,
                    ConfirmNode = resolved.ConfirmNode,
                    NounKeyword = resolved.NounKeyword,
                    RouteIndex = resolved.RouteIndex,
                    Price = resolved.Price,
                    SortIndex = resolved.SortIndex,
                });
            }

            skipLog = resolution.FormatSkipLog();
            if (keptSpecial != null)
            {
                string kept = $"[Moons] Listing {keptSpecial.Count} special moon(s) a route owner hides: {string.Join("; ", keptSpecial)}.";
                skipLog = skipLog == null ? kept : skipLog + " " + kept;
            }

            return routes;
        }

        /// <summary>
        /// Records every resolved route's noun with Core's SpecialMoonRule without
        /// building the catalogue. The <c>Terminal.Start</c> postfix runs it, so the host's
        /// assignment roll sees the nouns before the first orbit.
        /// </summary>
        internal static void RememberRouteNouns(Terminal terminal) => ResolveRoutes(terminal, out _);

        // Every moon's route from the terminal's own keywords, or null without StartOfRound levels.
        // Each resolved route's noun goes to SpecialMoonRule (hidden routes included: the noun
        // names the moon either way), so a caller holding only the level, such as Contracted's
        // assignment roll, matches the Special Moons list against the noun the MOONS page passes.
        private static MoonRouteResolution ResolveRoutes(Terminal terminal, out SelectableLevel[] levels)
        {
            levels = StartOfRound.Instance?.levels;
            if (levels == null)
                return null;

            var levelNames = new string[levels.Length];
            for (int i = 0; i < levels.Length; i++)
                levelNames[i] = levels[i]?.PlanetName;

            // The price the MOONS row, its detail panel and the COST column show.
            MoonRouteResolution resolution = MoonRouteResolver.Resolve(terminal?.terminalNodes?.allKeywords, levelNames,
                ShipSystemsController.IsFuelOnlyTravelActive());
            foreach (ResolvedMoonRoute resolved in resolution.Routes)
            {
                TerminalKeyword noun = resolved.NounKeyword;
                Y4NGZCompany.Core.SpecialMoonRule.RememberRouteNoun(levels[resolved.RouteIndex], noun != null ? noun.word : null);
            }

            return resolution;
        }

        /// <summary>
        /// Without <paramref name="forMoonsPage"/> the groups are the real constellation
        /// assignments; only the MOONS page requests the local special-moon presentation.
        /// <paramref name="skipLog"/> names the moons left out for want of a usable
        /// route or because their route's owner hides it, or is null; the caller decides
        /// how often to print it.
        /// </summary>
        internal static List<ConstellationInfo> BuildConstellations(
            Terminal terminal, out string skipLog, bool forMoonsPage = false)
        {
            List<MoonRouteInfo> routes = DiscoverRoutes(terminal, out skipLog);
#if Y4NGZCOMPANY_CUSTOMPASS_PUBLIC
            // Y4NGZCore answers the finale questions, because Ship Systems must build this
            // catalogue on a profile where Monitor Takeover is not installed: see FinaleRoutes,
            // where the absent answer is "nothing hidden, nothing blocked".
            //
            // TryGetForcedRoute is false both when the finale is inactive and when it is active but
            // its target moon is missing. Both reach the else, where IsRouteVisibleInCatalogue
            // fails open for a missing target.
            Y4NGZCore.Modules.Routes.FinaleRoutes.EnsureCatalogueFilterInstalled();
            if (Y4NGZCore.Modules.Routes.FinaleRoutes.TryGetForcedRoute(out int targetIndex, out string endgameConstellationName))
            {
                // Only a resolved route may be listed. A forced target without one would be a
                // row that can never route, so the page shows its no-route state instead.
                MoonRouteInfo targetRoute = routes.FirstOrDefault(route => route.RouteIndex == targetIndex);
                if (targetRoute == null)
                {
                    LogUnroutableFinaleTarget(targetIndex);
                    return new List<ConstellationInfo>();
                }

                _loggedUnroutableFinaleTarget = -1;
                var endgame = new ConstellationInfo
                {
                    Name = endgameConstellationName,
                    MoonNames = new List<string> { targetRoute.DisplayName },
                    Routes = new List<MoonRouteInfo> { targetRoute },
                    Unlocked = true,
                };
                return new List<ConstellationInfo> { endgame };
            }
            else
            {
                _loggedUnroutableFinaleTarget = -1;
                routes = routes
                    .Where(route => Y4NGZCore.Modules.Routes.FinaleRoutes.IsRouteVisibleInCatalogue(route.RouteIndex, route.Level))
                    .ToList();
            }
#endif
            // A moon locked behind a quota milestone is not drawn at all, unlike a locked
            // constellation, which stays listed dimmed. Filtered here rather than in
            // RebuildMoonRows because a route the host will refuse must not reach the fuel
            // quote or the route table either; the constellation itself stays, so its other
            // moons remain reachable.
            routes = routes
                .Where(route => QuotaMoonRouteGate.IsUnlocked(route.Level?.PlanetName ?? route.DisplayName))
                .ToList();

            // Only the MOONS page partitions presentation rows; otherwise the groups are the real
            // constellation assignments.
            // The auto-detected specials are Core's SpecialMoonRule, the same test
            // Contracted's assignment gate uses; OrderSpecials still applies the configured order
            // and the "-Name" exclusions, which SpecialMoonRule already honours.
            var routeNames = new IReadOnlyList<string>[routes.Count];
            var autoSpecial = forMoonsPage ? new bool[routes.Count] : null;
            for (int i = 0; i < routes.Count; i++)
            {
                MoonRouteInfo route = routes[i];
                routeNames[i] = new[] { route.Level?.PlanetName, route.DisplayName, route.NounKeyword?.word };
                if (forMoonsPage)
                    autoSpecial[i] = Y4NGZCompany.Core.SpecialMoonRule.IsSpecial(route.Level, route.NounKeyword?.word);
            }
            List<int> specialOrder = forMoonsPage
                ? MoonCatalogueGrouping.OrderSpecials(routeNames, autoSpecial,
                    ShipSystemsBootstrap.TerminalSpecialMoons?.Value ?? "Gordion, Galetry, Oxyde")
                : null;

            IReadOnlyList<ConstellationListing> listings = null;
            bool listingsLoaded = false;
            Func<IReadOnlyList<ConstellationListing>> loadListings = () =>
            {
                if (!listingsLoaded)
                {
                    listings = ConstellationMoonMap.LoadListings();
                    listingsLoaded = true;
                }
                return listings;
            };
            List<MoonGroupPlan> sourcePlans = MoonCatalogueGrouping.Plan(
                routeNames, ConstellationsModCompat.Installed, loadListings);
            List<MoonGroupPlan> plans = sourcePlans;
            if (forMoonsPage)
            {
                // The MOONS page lists its moons in one table; with LethalConstellations
                // the constellations are its second list, read from the mod itself. Every route
                // keeps the gate of the constellation it really belongs to, so a moon whose
                // constellation is still locked is listed but never routed.
                MoonSourceAccess[] access = MoonCatalogueGrouping.GetSourceAccess(
                    routes.Count, sourcePlans, ConstellationUnlockRules.IsUnlocked);
                for (int index = 0; index < routes.Count; index++)
                {
                    routes[index].SourceConstellationLocked = !access[index].Unlocked;
                    routes[index].LockedConstellationName = access[index].LockedConstellationName;
                }
                plans = MoonCatalogueGrouping.Plan(routeNames, false, loadListings, specialOrder);
            }

            // The flat group has no name: there is no constellation to name. No routes at all
            // plans no groups, and the page shows its "No route data" state.
            var result = new List<ConstellationInfo>(plans.Count);
            foreach (MoonGroupPlan plan in plans)
            {
                var members = new List<MoonRouteInfo>(plan.Members.Count);
                foreach (int member in plan.Members)
                    members.Add(routes[member]);

                ConstellationListing listing = plan.IsFlat || plan.IsLeftover || plan.IsSpecial
                    ? null : FindListing(listings, plan.Key);

#if Y4NGZCOMPANY_CUSTOMPASS_PUBLIC
                // The same three questions, asked of Y4NGZCore. IsHiddenMoonName and
                // IsHiddenConstellationName name what the policy hides. Both read false with no
                // policy installed, which leaves an empty constellation visible instead of
                // silently dropping one this profile has no owner for.
                if (listing != null
                    && !Y4NGZCore.Modules.Routes.FinaleRoutes.IsFinaleActive
                    && members.Count == 0
                    && (Y4NGZCore.Modules.Routes.FinaleRoutes.IsHiddenConstellationName(plan.DisplayName)
                        || listing.Moons.Any(Y4NGZCore.Modules.Routes.FinaleRoutes.IsHiddenMoonName)))
                {
                    continue;
                }
#endif

                result.Add(new ConstellationInfo
                {
                    Name = plan.DisplayName,
                    // A copy: the listing belongs to the map's cache.
                    MoonNames = listing != null
                        ? new List<string>(listing.Moons)
                        : members.Select(route => route.DisplayName).ToList(),
                    Routes = members,
                    Unlocked = plan.IsSpecial || plan.IsFlat || plan.IsLeftover || ConstellationUnlockRules.IsUnlocked(plan.DisplayName),
                    IsFallback = plan.IsFlat,
                    IsSpecial = plan.IsSpecial,
                });
            }

            // The MOONS page's one table keeps its special prefix as a count, not a fake route:
            // cursor, quote and confirmation indices still refer exclusively to genuine
            // destinations.
            if (result.Count == 2 && result[0].IsSpecial && result[1].IsFallback)
            {
                ConstellationInfo flat = result[1];
                flat.SpecialRouteCount = result[0].Routes.Count;
                flat.Routes.InsertRange(0, result[0].Routes);
                flat.MoonNames.InsertRange(0, result[0].MoonNames);
                result.RemoveAt(0);
            }

            return result;
        }

        private static ConstellationListing FindListing(IReadOnlyList<ConstellationListing> listings, string key)
        {
            if (listings == null)
                return null;

            for (int i = 0; i < listings.Count; i++)
            {
                if (string.Equals(listings[i]?.Key, key, StringComparison.Ordinal))
                    return listings[i];
            }

            return null;
        }

        private static void LogUnroutableFinaleTarget(int targetIndex)
        {
            if (_loggedUnroutableFinaleTarget == targetIndex)
                return;

            _loggedUnroutableFinaleTarget = targetIndex;
            SelectableLevel[] levels = StartOfRound.Instance?.levels;
            string name = levels != null && targetIndex >= 0 && targetIndex < levels.Length
                ? levels[targetIndex]?.PlanetName
                : null;
            TerminalBootstrap.Log?.LogWarning(
                $"[Moons] The finale's forced route target {targetIndex} ({name ?? "no level"}) has no usable route noun; listing no moons.");
        }

        /// <summary>
        /// Routes through vanilla's own purchase step and says what happened. A pre-check
        /// refusal answers with <see cref="RouteResultToText"/>; once vanilla has run, the
        /// text is the node it loaded (its confirmation or its denial), so the crew reads the
        /// words ROUTE ... CONFIRM would have printed.
        /// </summary>
        internal static RouteResult AttemptRoute(Terminal terminal, MoonRouteInfo route, out string resultText)
        {
            RouteResult result = TryRoute(terminal, route, out resultText);
            if (string.IsNullOrWhiteSpace(resultText))
                resultText = RouteResultToText(result, route);
            return result;
        }

        private static RouteResult TryRoute(Terminal terminal, MoonRouteInfo route, out string resultText)
        {
            resultText = null;
            StartOfRound start = StartOfRound.Instance;
            if (terminal == null)
                return RouteResult.NoTerminal;
            if (start == null || route == null || route.Level == null || route.RouteIndex < 0)
            {
                TerminalBootstrap.Log?.LogWarning(
                    $"[Moons] Route attempt rejected before node resolution: start={(start == null ? "null" : "ok")}, route={(route == null ? "null" : route.DisplayName)}, level={(route?.Level == null ? "null" : "ok")}, routeIndex={route?.RouteIndex ?? -1}.");
                return RouteResult.NoRoute;
            }
            if (start.isChallengeFile)
                return RouteResult.ChallengeFile;
#if Y4NGZCOMPANY_CUSTOMPASS_PUBLIC
            if (Y4NGZCore.Modules.Routes.FinaleRoutes.ShouldBlockRouteAttempt(route.RouteIndex))
                return RouteResult.RouteLocked;
#endif
            RouteResult? busy = ShipRouteBusy(terminal, start);
            if (busy.HasValue)
                return busy.Value;
            if (IsCurrentRoute(route))
                return RouteResult.AlreadyOrbiting;

            // The gate would refuse this node anyway; refusing here keeps the denial in our
            // frame instead of a HUD tip.
            ShipFuelQuote fuelQuote = GetRouteFuelQuote(route);
            if (fuelQuote.FuelSystemAvailable && !fuelQuote.IsAffordable)
            {
                resultText = fuelQuote.DenialText;
                return RouteResult.NotEnoughFuel;
            }

            TerminalNode purchaseNode = route.ConfirmNode;
            TerminalNode promptNode = route.Node;
            if (purchaseNode == null || promptNode == null)
            {
                // Unreachable for a listed row: DiscoverRoutes lists only moons with both nodes.
                TerminalBootstrap.Log?.LogWarning($"[Moons] Route attempt for {route.DisplayName} has no route or confirm node.");
                return RouteResult.NoRoute;
            }

            // Typed ROUTE ... CONFIRM leaves the route prompt current when vanilla runs, so the
            // page sets it too: patches that read currentNode see the state they expect, and
            // whatever vanilla loads differs from it. That second part matters because vanilla
            // reloads the same denial node object every time, so "changed since before the
            // attempt" cannot tell a repeat denial from a prefix that skipped vanilla.
            TerminalNode nodeBefore = terminal.currentNode;
            terminal.currentNode = promptNode;
            try
            {
                // Use vanilla's purchase seam so LMU, DawnLib, TerminalStuff, fuel,
                // progression, and unknown compatibility patches can approve or deny
                // the same node they observe when a player types ROUTE ... CONFIRM.
                terminal.LoadNewNodeIfAffordable(purchaseNode);
            }
            catch (Exception e)
            {
                terminal.currentNode = nodeBefore;
                TerminalBootstrap.Log?.LogWarning($"[Moons] Standard route purchase failed for {route.DisplayName}: {e.Message}");
                return RouteResult.RouteRejected;
            }

            // Vanilla's last act on every path is LoadNewNode. A one-step route's prompt is
            // its own confirm node, so for it only travel and the credits cooldown (which
            // vanilla starts before asking the host to travel) can show success.
            TerminalNode loaded = terminal.currentNode;
            bool vanillaLoaded = loaded != promptNode;
            if (terminal.useCreditsCooldown || start.travellingToNewLevel || (vanillaLoaded && loaded == purchaseNode))
            {
                resultText = FormatVanillaNodeText(terminal, vanillaLoaded && loaded != null ? loaded : purchaseNode);
                return start.IsServer ? RouteResult.Success : RouteResult.RequestSent;
            }

            if (vanillaLoaded && loaded != null)
            {
                resultText = FormatVanillaNodeText(terminal, loaded);
                return RouteResult.TerminalDenied;
            }

            // Nothing loaded and nothing started: a prefix skipped vanilla's method outright,
            // so the terminal goes back to the node it showed before the attempt. Ship
            // Systems' own fuel gate is one such prefix, and it prices the route at call time.
            terminal.currentNode = nodeBefore;
            ShipFuelQuote gateQuote = GetRouteFuelQuote(route);
            if (gateQuote.FuelSystemAvailable && !gateQuote.IsAffordable)
            {
                resultText = gateQuote.DenialText;
                return RouteResult.NotEnoughFuel;
            }

            return RouteResult.RouteRejected;
        }

        /// <summary>
        /// The refusals a LethalConstellations route from the MOONS page shares with a
        /// moon's (<see cref="TryRoute"/>): no terminal, a challenge file, the ship not idle in
        /// orbit, the credits cooldown. Null when the ship can take a route now.
        /// </summary>
        internal static RouteResult? CheckConstellationRoute(Terminal terminal)
        {
            StartOfRound start = StartOfRound.Instance;
            if (terminal == null)
                return RouteResult.NoTerminal;
            if (start == null)
                return RouteResult.NoRoute;
            if (start.isChallengeFile)
                return RouteResult.ChallengeFile;
            return ShipRouteBusy(terminal, start);
        }

        /// <summary>
        /// <see cref="RouteResult.RouteLocked"/> when the host's <c>ChangeLevelServerRpc</c>
        /// would refuse the level change to <paramref name="levelId"/>, the moon a LethalConstellations
        /// route lands on, else null. That is a route the forced-route lock refuses (as
        /// <see cref="TryRoute"/> refuses a moon's) and a moon a quota milestone still holds back (one
        /// <see cref="BuildConstellations"/> never lists), except the forced moon itself, which the host
        /// lets through even while quota-locked. <paramref name="moonName"/> is the level's PlanetName,
        /// as the catalogue's quota filter passes it.
        /// </summary>
        internal static RouteResult? CheckArrivalLock(int levelId, string moonName)
        {
#if Y4NGZCOMPANY_CUSTOMPASS_PUBLIC
            if (Y4NGZCore.Modules.Routes.FinaleRoutes.ShouldBlockRouteAttempt(levelId))
                return RouteResult.RouteLocked;
            if (Y4NGZCore.Modules.Routes.FinaleRoutes.TryGetForcedRoute(out int forcedLevelId, out _) && forcedLevelId == levelId)
                return null;
#endif
            return QuotaMoonRouteGate.IsUnlocked(moonName) ? (RouteResult?)null : RouteResult.RouteLocked;
        }

        // The ship is not idle in orbit, or the terminal still waits on the last credit change.
        private static RouteResult? ShipRouteBusy(Terminal terminal, StartOfRound start)
        {
            ClearStaleDungeonGenerationFlagForOrbit(start);
            if (!start.inShipPhase || start.travellingToNewLevel || start.beganLoadingNewLevel
                || (RoundManager.Instance != null && RoundManager.Instance.dungeonIsGenerating))
                return RouteResult.ShipBusy;
            if (terminal.useCreditsCooldown)
                return RouteResult.CreditsBusy;
            return null;
        }

        /// <summary>
        /// The fuel quote Ship Systems' route gate (its <c>LoadNewNodeIfAffordable</c> prefix in
        /// <c>Layout/Patches.cs</c>) prices this route with, so the page can never show or
        /// pre-check a figure the gate would not charge. Keyed by route index alone: the page's
        /// own grouping is presentation and never reaches fuel code. Safe on a client, where
        /// the gate runs the same call locally.
        /// </summary>
        internal static ShipFuelQuote GetRouteFuelQuote(MoonRouteInfo route)
            => route == null ? default : GetLevelFuelQuote(route.RouteIndex);

        /// <summary>
        /// <see cref="GetRouteFuelQuote"/> by the level id a route lands on: a route index is its
        /// level id. A LethalConstellations route is quoted by its default moon's.
        /// </summary>
        internal static ShipFuelQuote GetLevelFuelQuote(int levelId)
        {
            // default(ShipFuelQuote) reads as "fuel unavailable"; every caller checks
            // FuelSystemAvailable before anything else.
            if (levelId < 0)
                return default;

            ShipSystemsController.EnsureInstance();
            ShipSystemsController controller = ShipSystemsController.Instance;
            return controller != null ? controller.GetServerRouteQuote(levelId) : default;
        }

        /// <summary>
        /// What vanilla prints for <paramref name="node"/>, through the same post-processing
        /// and every mod's postfix on it, flattened to one markup-free paragraph for the
        /// detail zone. Null when the node has no text, so the caller's generic line shows.
        /// </summary>
        private static string FormatVanillaNodeText(Terminal terminal, TerminalNode node)
        {
            if (node == null || string.IsNullOrWhiteSpace(node.displayText))
                return null;

            string text;
            try
            {
                text = terminal.TextPostProcess(node.displayText, node);
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Moons] Route node text post-processing failed for {node.name}: {e.Message}");
                text = node.displayText;
            }

            return TerminalText.SquashWhitespace(RichTextTag.Replace(text ?? string.Empty, string.Empty));
        }

        private static void ClearStaleDungeonGenerationFlagForOrbit(StartOfRound start)
        {
            RoundManager round = RoundManager.Instance;
            if (start == null || round == null || !round.dungeonIsGenerating)
                return;

            if (start.inShipPhase && !start.travellingToNewLevel && !start.beganLoadingNewLevel)
                round.dungeonIsGenerating = false;
        }

        internal static string RouteResultToText(RouteResult result, MoonRouteInfo route)
            => RouteResultToText(result, route?.DisplayName, route?.RouteIndex ?? -1);

        /// <summary>
        /// <see cref="RouteResultToText(RouteResult, MoonRouteInfo)"/> for a route named by the moon
        /// it lands on. A LethalConstellations route answers with these words too.
        /// </summary>
        internal static string RouteResultToText(RouteResult result, string destination, int routeIndex = -1)
        {
            switch (result)
            {
                case RouteResult.Success:
                    return $"Autopilot routing to {destination}.";
                case RouteResult.RequestSent:
                    return ShipSystemsController.IsFuelSystemEnabled()
                        ? $"Route request sent for {destination}. Awaiting ship fuel authorization."
                        : $"Route request sent for {destination}. Awaiting ship authorization.";
                case RouteResult.AlreadyOrbiting:
                    return "The ship is already in orbit around this moon.";
                case RouteResult.ChallengeFile:
                    return "Routing is disabled during challenge moons.";
                case RouteResult.RouteLocked:
#if Y4NGZCOMPANY_CUSTOMPASS_PUBLIC
                {
                    // An absent finale policy answers with an empty string, which
                    // must never reach the screen: the generic line the non-CUSTOMPASS build
                    // uses below shows instead.
                    string denial = Y4NGZCore.Modules.Routes.FinaleRoutes.GetRouteDenialText(routeIndex);
                    return string.IsNullOrEmpty(denial)
                        ? "That route is currently unavailable."
                        : denial;
                }
#else
                    return "That route is currently unavailable.";
#endif
                case RouteResult.ShipBusy:
                    return "The ship cannot change route right now.";
                case RouteResult.CreditsBusy:
                    return "The terminal is still syncing route authorization.";
                case RouteResult.NoTerminal:
                    return "Terminal unavailable.";
                case RouteResult.NotEnoughFuel:
                    return "Insufficient ship fuel for that route.";
                case RouteResult.TerminalDenied:
                    return "The terminal declined that route.";
                case RouteResult.RouteRejected:
                    return "That route was declined by a terminal or progression rule.";
                default:
                    return "Route node unavailable.";
            }
        }

        internal static bool IsCurrentRoute(MoonRouteInfo route)
        {
            StartOfRound start = StartOfRound.Instance;
            if (start == null || route == null)
                return false;

            return start.currentLevelID == route.RouteIndex
                || (start.currentLevel != null && route.Level != null && start.currentLevel == route.Level);
        }

        internal static string FormatWeather(SelectableLevel level)
        {
            if (IsCompanyMoon(level))
                return "Safe";
            if (level == null)
                return "Unknown";

            return level.currentWeather == LevelWeatherType.None
                ? "Clear"
                : level.currentWeather.ToString();
        }

        internal static string FormatRisk(SelectableLevel level)
        {
            if (IsCompanyMoon(level))
                return "Safe";

            string risk = level?.riskLevel;
            return string.IsNullOrWhiteSpace(risk) ? "Unknown" : risk.Trim();
        }

        /// <summary>
        /// The risk the page prints: empty for the Company's "Safe" and for the "Unknown" an
        /// empty risk level falls back to, so those moons show no RISK at all.
        /// </summary>
        internal static string FormatRiskForDisplay(SelectableLevel level)
        {
            string risk = FormatRisk(level);
            return risk == "Safe" || risk == "Unknown" ? string.Empty : risk;
        }

        internal static void RefreshContractAssignments()
        {
            // Unconditional: a documented no-op with no assignment owner registered.
            MoonAssignments.RefreshAssignments("lgu terminal moons");
        }

        /// <summary>
        /// The CONTRACT cell's word: the assignment's short name, else its display name. Empty
        /// for a moon with no contract to show (<see cref="HasNoContract"/>) and when the moon has
        /// no assignment; the list cell and the detail title use the same word.
        /// </summary>
        internal static string GetContractTag(MoonRouteInfo route)
        {
            if (!TryGetAssignment(route, out MoonAssignmentPresentation assignment)
                || HasNoContract(assignment))
                return string.Empty;

            return MoonContractTags.ShortTag(assignment);
        }

        /// <summary>
        /// The assignment's gameplay description, else its briefing. Empty for a moon with no
        /// contract to show or no assignment, and without Contracted: the three brief rows stay
        /// blank.
        /// </summary>
        internal static string GetContractGameplayDescription(MoonRouteInfo route)
        {
            if (!TryGetAssignment(route, out MoonAssignmentPresentation assignment)
                || HasNoContract(assignment))
                return string.Empty;

            return !string.IsNullOrWhiteSpace(assignment.GameplayDescription)
                ? assignment.GameplayDescription
                : assignment.Briefing;
        }

        /// <summary>
        /// The owner has no contract to show for this moon: it says so (<c>NoAssignment</c>), or it
        /// publishes the "-" placeholder (<see cref="IsPlaceholder"/>).
        /// </summary>
        private static bool HasNoContract(MoonAssignmentPresentation assignment)
        {
            return ReadNoAssignment(assignment) || IsPlaceholder(assignment);
        }

        // MoonAssignmentPresentation.NoAssignment exists from Core 1.0.14; on an older Core the read
        // throws MissingMemberException, remembered here so it is never retried, and only the "-"
        // placeholder rule applies (as with Contracted 1.0.2 and older).
        private static bool _noAssignmentMemberMissing;

        private static bool ReadNoAssignment(MoonAssignmentPresentation assignment)
        {
            if (_noAssignmentMemberMissing)
                return false;

            try
            {
                return ReadNoAssignmentMember(assignment);
            }
            catch (MissingMemberException)
            {
                _noAssignmentMemberMissing = true;
                return false;
            }
        }

        // NoInlining keeps the typed member reference out of ReadNoAssignment's JIT scope, so a
        // missing member lands in its catch (MoonRouteVisibility.IsHiddenPurchase's pattern).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadNoAssignmentMember(MoonAssignmentPresentation assignment)
        {
            return assignment.NoAssignment;
        }

        /// <summary>
        /// An assignment Contracted publishes for a moon that has no contract of its own (a
        /// special moon): a "-" tag or display name, or no title. Every real contract has
        /// a title, so it never matches. Fallback for Contracted 1.0.2 and older, which have no
        /// <c>NoAssignment</c> flag.
        /// </summary>
        private static bool IsPlaceholder(MoonAssignmentPresentation assignment)
        {
            return assignment.ShortName.Trim() == "-"
                || assignment.DisplayName.Trim() == "-"
                || string.IsNullOrWhiteSpace(assignment.Title);
        }

        internal static string GetContractRewardSummary(MoonRouteInfo route)
        {
            return TryGetAssignment(route, out MoonAssignmentPresentation assignment)
                && !HasNoContract(assignment)
                ? TerminalText.SquashWhitespace(assignment.RewardSummary.Trim())
                : string.Empty;
        }

        /// <summary>
        /// A moon that takes no contract. A resolved assignment decides: the
        /// placeholder carries the host's verdict, which a client never re-decides, and a
        /// real assignment is never hidden. Without one (no Contracted, or no presentation for the
        /// moon yet) Core's <c>SpecialMoonRule</c> decides, as LethalCCTV does.
        /// </summary>
        private static bool IsNoContractMoon(MoonRouteInfo route)
        {
            if (route == null)
                return false;

            return TryGetAssignment(route, out MoonAssignmentPresentation assignment)
                ? IsPlaceholder(assignment)
                : Y4NGZCompany.Core.SpecialMoonRule.IsSpecial(route.Level, route.NounKeyword?.word);
        }

        internal static string GetSecuritySummary(MoonRouteInfo route)
        {
            if (IsNoContractMoon(route))
                return string.Empty;

            return MoonSecurityDirectory.TryGet(LevelIdOf(route), out MoonSecurity info)
                ? FormatSecuritySummary(info)
                : string.Empty;
        }

        /// <summary>The SECURITY word: POSSIBLE when the moon's tier can raise it, else NONE. No percentage.</summary>
        internal static string FormatSecuritySummary(MoonSecurity info)
        {
            return info.EnabledForTier ? "POSSIBLE" : "NONE";
        }

        /// <summary>
        /// The one place a moon's assignment is looked up, through Y4NGZCore's
        /// <see cref="MoonAssignments"/> facade (Contracted registers its owner). Level id is
        /// tried before route index: a moon pack's route index can disagree with
        /// <c>StartOfRound.levels</c> ordering, and the id cannot label a different moon than
        /// the row being drawn. An assignment with nothing to show counts as none.
        /// </summary>
        private static bool TryGetAssignment(MoonRouteInfo route, out MoonAssignmentPresentation presentation)
        {
            return MoonContractTags.TryGet(LevelIdOf(route), route?.RouteIndex ?? -1, out presentation);
        }

        private static int LevelIdOf(MoonRouteInfo route)
        {
            return route?.Level != null ? route.Level.levelID : -1;
        }

        internal static bool IsCompanyMoon(SelectableLevel level)
        {
            return IsCompanyMoonName(level?.PlanetName);
        }

        internal static bool IsCompanyMoonName(string name)
        {
            name = name ?? string.Empty;
            return name.IndexOf("Gordion", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Company", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static bool IsFlaggedWeather(string weather)
        {
            if (string.IsNullOrWhiteSpace(weather))
                return false;

            return weather.IndexOf("meteor", StringComparison.OrdinalIgnoreCase) >= 0
                || weather.IndexOf("tornado", StringComparison.OrdinalIgnoreCase) >= 0
                || weather.IndexOf("eclips", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
