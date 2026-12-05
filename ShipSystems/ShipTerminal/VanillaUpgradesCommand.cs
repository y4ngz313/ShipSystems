using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEngine;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// The game answers <see cref="VanillaUpgradesCommand"/> needs. Production binds it to the
    /// controller, the mod-presence gate and the custom terminal switch
    /// (<c>VanillaUpgradesGameHost</c>); the terminal regression drives it with a stub.
    /// </summary>
    internal interface IVanillaUpgradesHost
    {
        /// <summary><c>Terminal</c> / <c>Enable Custom Terminal</c>, read live.</summary>
        bool CustomTerminalEnabled { get; }

        /// <summary>True on the host or offline; false on a client.</summary>
        bool IsServer { get; }

        /// <summary>The host, or a client that has the host's refit state.</summary>
        bool HasHostState { get; }

        /// <summary>The upgrade's required mod is loaded (or it needs none).</summary>
        bool IsUpgradePresent(ShipUpgradeId id);

        /// <summary>An Interactive Terminal API application opens for this exact command.</summary>
        bool IsApplicationCommand(string command);

        /// <summary>Replaces <paramref name="into"/> with the rows the host offers right now.</summary>
        void ReadRows(List<ShipUpgradeRow> into);

        bool TryGetLevelPrice(ShipUpgradeId id, int level, out int price);

        /// <summary>The host's verdict on the host, a sent request on a client; never touches credits here.</summary>
        string Purchase(Terminal terminal, ShipUpgradeId id, int level);
    }

    /// <summary>
    /// #1760 W18-A. Ship upgrades on the vanilla terminal: <c>upgrades</c> lists them and
    /// <c>buy &lt;upgrade&gt;</c> asks for CONFIRM or DENY, then buys through the controller's
    /// host-authoritative path. Every node keeps vanilla's buy fields at -1 and no item cost, so
    /// vanilla and other mods never price, debit or deliver them; the purchase runs when the
    /// confirm node loads. The keyword list is shared across ship loads, so every registration is
    /// by name and idempotent. With the custom terminal on, the words open its SHIP UPGRADES page.
    /// Unity-free apart from the terminal types: linked into the terminal regression.
    /// </summary>
    internal static class VanillaUpgradesCommand
    {
        internal const string Word = "upgrades";
        internal const string NamePrefix = "ShipSystemsUpgrades.";
        internal const string KeywordName = NamePrefix + "Keyword";
        internal const string PageName = NamePrefix + "Page";
        internal const string RequestNamePrefix = NamePrefix + "Request.";
        internal const string NounNamePrefix = NamePrefix + "Noun.";
        internal const string ConfirmName = NamePrefix + "Confirm";
        internal const string DenyName = NamePrefix + "Deny";
        internal const string ResultName = NamePrefix + "Result";
        /// <summary>#1904 S7: <c>ShipSystemsUpgrades.Direct.&lt;id&gt;.&lt;level&gt;</c>, the store purchase of one level (<see cref="DirectPurchaseNode"/>).</summary>
        internal const string DirectNamePrefix = NamePrefix + "Direct.";

        /// <summary>The vanilla page the <c>upgrades</c> keyword shows before it is ours.</summary>
        internal const string VanillaUpgradesNodeName = "ShipCosmeticsList";

        internal const string AwaitingHostText = "Awaiting host data. Try again in a moment.";
        internal const string HudResultText = "\nThe result appears on your HUD.";
        private const string NotAvailableYetText = "Not available yet.";
        private const string PageHeading = "SHIP UPGRADES\n";
        private const string HelpHeading = ">UPGRADES\n";
        private const string HelpText = "\n" + HelpHeading + "To see the ship upgrades and buy them.\n";
        private const string StoreHeading = "SHIP UPGRADES:\n";
        private const string StoreLineWord = "* More ship upgrades    //    Type UPGRADES\n";
        private const string StoreLineBuy = "* More ship upgrades    //    Type BUY and the upgrade name\n";
        private const string StoreAppendWord = "\nSHIP UPGRADES: type UPGRADES to see the ship upgrades.\n";
        private const string StoreAppendBuy = "\nSHIP UPGRADES: type BUY and the upgrade name to buy a ship upgrade.\n";
        // Vanilla's own row separator in the store.
        private const string StoreSeparator = "    //    ";
        private const int PageCharacters = 35;

        // The vanilla terminal's text below its three blank top lines, measured on the vanilla
        // terminal (S0 survey shot 05c, #1904): 21 lines, wrapped at word boundaries at 51 columns.
        // The upgrades page starts every row inside them and fits them in its default state.
        internal const int ScreenColumns = 51;
        internal const int ScreenLines = 21;

        private enum NodeKind { Page, Request, Confirm, Deny, Result, Direct }

        private sealed class NodeTag
        {
            internal NodeKind Kind;
            internal ShipUpgradeId Id;
            // The level a Direct node buys.
            internal int Level;
        }

        private readonly struct Alias
        {
            internal readonly string Text;
            internal readonly ShipUpgradeDefinition Definition;

            internal Alias(string text, ShipUpgradeDefinition definition)
            {
                Text = text;
                Definition = definition;
            }
        }

        private sealed class State
        {
            internal TerminalNode Page, Confirm, Deny, Result;
            internal readonly Dictionary<ShipUpgradeId, TerminalNode> Requests = new Dictionary<ShipUpgradeId, TerminalNode>();
            // #1904 S7: the store purchase nodes, made on demand, one per (upgrade, level).
            internal readonly Dictionary<(ShipUpgradeId, int), TerminalNode> Directs = new Dictionary<(ShipUpgradeId, int), TerminalNode>();
            internal readonly List<Alias> Aliases = new List<Alias>();
            internal readonly List<ShipUpgradeRow> Rows = new List<ShipUpgradeRow>();
            internal CompatibleNoun[] Options;
            internal TerminalKeyword FallbackConfirm, FallbackDeny;
            // The upgrades word prints this terminal's page (not foreign-owned at the last Start).
            internal bool OwnsWord;
            // Parsed from the last sentence for the request render that follows it.
            internal bool HasPending;
            internal ShipUpgradeId PendingId;
            internal int PendingLevel;
            // The request on screen that CONFIRM buys.
            internal bool Armed;
            internal ShipUpgradeId ArmedId;
            internal int ArmedLevel;
            // The result node on screen answers a typed CONFIRM (not a store purchase).
            internal bool ResultTyped;
        }

        private static readonly ConditionalWeakTable<Terminal, State> States = new ConditionalWeakTable<Terminal, State>();
        // Every node this class created, on any terminal: identity without Unity's native name.
        private static readonly ConditionalWeakTable<TerminalNode, NodeTag> OwnNodes = new ConditionalWeakTable<TerminalNode, NodeTag>();
        private static readonly HashSet<string> Reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>True for a node this command created (page, request, confirm, deny or result).</summary>
        internal static bool IsOwnNode(TerminalNode node)
        {
            return node != null && OwnNodes.TryGetValue(node, out _);
        }

        /// <summary>True for the upgrade list page of any terminal.</summary>
        internal static bool IsPageNode(TerminalNode node)
        {
            return node != null && OwnNodes.TryGetValue(node, out NodeTag tag) && tag.Kind == NodeKind.Page;
        }

        // ---- Terminal.Start ----

        /// <summary>
        /// Terminal.Start: this terminal's nodes, the <c>upgrades</c> word and one <c>buy</c> noun
        /// per present upgrade. Rebinds what an earlier terminal registered instead of adding more.
        /// </summary>
        internal static void Register(Terminal terminal, IVanillaUpgradesHost host)
        {
            if (terminal == null || terminal.terminalNodes == null || host == null)
                return;

            try
            {
                State state = GetState(terminal);
                var keywords = new List<TerminalKeyword>(terminal.terminalNodes.allKeywords ?? Array.Empty<TerminalKeyword>());

                state.Aliases.Clear();
                var present = new List<ShipUpgradeDefinition>();
                IReadOnlyList<ShipUpgradeDefinition> catalog = ShipUpgradeCatalog.All;
                for (int i = 0; i < catalog.Count; i++)
                {
                    ShipUpgradeDefinition definition = catalog[i];
                    if (definition == null || !host.IsUpgradePresent(definition.Id))
                        continue;

                    present.Add(definition);
                    GetOrCreateRequest(state, definition.Id);
                    AddAlias(state, Normalize(definition.Title), definition);
                    AddAlias(state, Normalize(definition.ConfigName), definition);
                }

                RegisterWord(keywords, state, host);
                RegisterNouns(keywords, FindKeyword(keywords, "buy", verb: true), present, state);
                RegisterOptions(keywords, state);
                terminal.terminalNodes.allKeywords = keywords.ToArray();
            }
            catch (Exception e)
            {
                ReportFailure("registration", e);
            }
        }

        private static State GetState(Terminal terminal)
        {
            State state = States.GetValue(terminal, static _ => new State());
            LivePage(state);
            if (state.Confirm == null)
                state.Confirm = CreateNode(ConfirmName, NodeKind.Confirm, default, clearPreviousText: true);
            if (state.Deny == null)
            {
                state.Deny = CreateNode(DenyName, NodeKind.Deny, default, clearPreviousText: false);
                state.Deny.displayText = "Cancelled order.\n\n";
            }
            return state;
        }

        // Unity destroys a node only this State holds (Resources.UnloadUnusedAssets), and LethalLevelLoader's
        // LoadNewNode prefix then throws reading the name of a destroyed node we hand on (#1904). The result node
        // is always held only here, the page while another owner keeps the upgrades word, and a request while no
        // buy noun holds it (no buy verb, or another keyword owns its title). A destroyed one is replaced before it
        // is handed on.
        private static TerminalNode LivePage(State state)
        {
            if (state.Page == null)
                state.Page = CreateNode(PageName, NodeKind.Page, default, clearPreviousText: true);
            return state.Page;
        }

        private static TerminalNode LiveResult(State state)
        {
            if (state.Result == null)
                state.Result = CreateNode(ResultName, NodeKind.Result, default, clearPreviousText: true);
            return state.Result;
        }

        private static TerminalNode GetOrCreateRequest(State state, ShipUpgradeId id)
        {
            if (!state.Requests.TryGetValue(id, out TerminalNode request) || request == null)
            {
                request = CreateNode(RequestNamePrefix + id, NodeKind.Request, id, clearPreviousText: true);
                state.Requests[id] = request;
            }
            return request;
        }

        // Buy fields stay at the TerminalNode defaults (-1) and itemCost at 0: vanilla OnSubmit then
        // loads the node through LoadNewNode, never LoadNewNodeIfAffordable.
        private static TerminalNode CreateNode(string name, NodeKind kind, ShipUpgradeId id, bool clearPreviousText, int level = 0)
        {
            TerminalNode node = ScriptableObject.CreateInstance<TerminalNode>();
            node.name = name;
            node.clearPreviousText = clearPreviousText;
            node.maxCharactersToType = PageCharacters;
            node.displayText = string.Empty;
            OwnNodes.Add(node, new NodeTag { Kind = kind, Id = id, Level = level });
            return node;
        }

        /// <summary>
        /// #1904 S7: the node ClickableTerminal's store BUY loads to buy <paramref name="level"/> of
        /// <paramref name="id"/> on this terminal, made on first use and kept per terminal (a destroyed
        /// one is replaced). Loading it buys that level once through the host seam, as a typed CONFIRM
        /// buys the armed request, and shows the same result. Its buy fields stay -1 and its cost 0;
        /// vanilla's affordability check would charge a stale total for it, so it is loaded straight
        /// through LoadNewNode (<see cref="IsDirectPurchaseNode"/>).
        /// </summary>
        internal static TerminalNode DirectPurchaseNode(Terminal terminal, ShipUpgradeId id, int level)
        {
            if (terminal == null)
                return null;

            State state = GetState(terminal);
            if (!state.Directs.TryGetValue((id, level), out TerminalNode node) || node == null)
            {
                node = CreateNode(DirectNamePrefix + id + "." + Number(level), NodeKind.Direct, id, clearPreviousText: true, level);
                state.Directs[(id, level)] = node;
            }
            return node;
        }

        /// <summary>#1904 S7: true for a node <see cref="DirectPurchaseNode"/> made, on any terminal; by reference, never by name.</summary>
        internal static bool IsDirectPurchaseNode(TerminalNode node)
        {
            return node != null && OwnNodes.TryGetValue(node, out NodeTag tag) && tag.Kind == NodeKind.Direct;
        }

        /// <summary>
        /// #1904 S7: what a typed CONFIRM or DENY of our request just printed on this terminal (the
        /// result node after CONFIRM, or the deny node); null for any other node, including the
        /// result of a store purchase.
        /// </summary>
        internal static string TypedAnswerText(Terminal terminal, TerminalNode node)
        {
            if (terminal == null || node == null || !States.TryGetValue(terminal, out State state))
                return null;
            if (ReferenceEquals(node, state.Result) && state.ResultTyped)
                return node.displayText;
            return ReferenceEquals(node, state.Deny) ? node.displayText : null;
        }

        private static void AddAlias(State state, string text, ShipUpgradeDefinition definition)
        {
            if (string.IsNullOrEmpty(text))
                return;
            for (int i = 0; i < state.Aliases.Count; i++)
            {
                if (string.Equals(state.Aliases[i].Text, text, StringComparison.Ordinal))
                    return;
            }
            state.Aliases.Add(new Alias(text, definition));
        }

        /// <summary>
        /// The <c>upgrades</c> word. Vanilla's keyword (or one left without a page, or pointing at an
        /// earlier terminal's page) is repointed to this terminal's page; with none we add our own.
        /// Any other owner keeps the word and is logged once.
        /// </summary>
        private static void RegisterWord(List<TerminalKeyword> keywords, State state, IVanillaUpgradesHost host)
        {
            TerminalKeyword own = null;
            TerminalKeyword existing = null;
            for (int i = 0; i < keywords.Count; i++)
            {
                TerminalKeyword keyword = keywords[i];
                if (keyword == null)
                    continue;
                if (keyword.name == KeywordName)
                {
                    if (own == null)
                        own = keyword;
                    continue;
                }
                if (existing == null && string.Equals(keyword.word, Word, StringComparison.OrdinalIgnoreCase))
                    existing = keyword;
            }

            string owner = null;
            if (host.IsApplicationCommand(Word))
                owner = "an Interactive Terminal API application";
            else if (existing != null && !IsRepointable(existing.specialKeywordResult))
                owner = $"terminal keyword '{existing.name}'";

            state.OwnsWord = owner == null;
            if (owner != null)
            {
                ReportOnce("word:" + owner,
                    $"[ShipUpgrades] '{Word}' is owned by {owner}; the vanilla upgrade list stays under 'buy <upgrade>'.");
                keywords.RemoveAll(static keyword => keyword != null && keyword.name == KeywordName);
                return;
            }

            if (existing != null)
            {
                existing.specialKeywordResult = state.Page;
                keywords.RemoveAll(static keyword => keyword != null && keyword.name == KeywordName);
                return;
            }

            if (own == null)
            {
                own = ScriptableObject.CreateInstance<TerminalKeyword>();
                own.name = KeywordName;
                keywords.Add(own);
            }
            own.word = Word;
            own.isVerb = false;
            own.specialKeywordResult = state.Page;
            keywords.RemoveAll(keyword => keyword != null && keyword.name == KeywordName && !ReferenceEquals(keyword, own));
        }

        private static bool IsRepointable(TerminalNode result)
        {
            return result == null || result.name == VanillaUpgradesNodeName || IsPageNode(result);
        }

        /// <summary>
        /// One noun per present upgrade (its title, as vanilla names items), with the <c>buy</c>
        /// verb as its default verb, and one <c>buy</c> compatible noun to this terminal's request
        /// node. A word another keyword already uses keeps its owner; <c>buy &lt;title&gt;</c> still
        /// reaches the upgrade through <see cref="OnParsed"/>.
        /// </summary>
        private static void RegisterNouns(List<TerminalKeyword> keywords, TerminalKeyword buy, List<ShipUpgradeDefinition> present, State state)
        {
            var nouns = new Dictionary<string, TerminalKeyword>(StringComparer.Ordinal);
            var requests = new Dictionary<string, TerminalNode>(StringComparer.Ordinal);
            if (buy == null)
            {
                ReportOnce("buy-verb", "[ShipUpgrades] The terminal has no 'buy' verb; upgrades are bought by their full name only.");
            }
            else
            {
                for (int i = 0; i < present.Count; i++)
                {
                    ShipUpgradeDefinition definition = present[i];
                    // Vanilla strips punctuation from typed words before matching, so the noun is
                    // the normalised title: 2-STORY SHIP is '2story ship', reached by 'buy 2-story'.
                    string word = Normalize(definition.Title);
                    if (word.Length == 0)
                        continue;

                    TerminalKeyword foreign = FindForeignWord(keywords, word);
                    if (foreign != null)
                    {
                        ReportOnce("noun:" + word,
                            $"[ShipUpgrades] '{word}' is owned by terminal keyword '{foreign.name}'; 'buy {word}' still reaches the upgrade.");
                        continue;
                    }

                    string name = NounNamePrefix + definition.Id;
                    TerminalKeyword noun = null;
                    for (int k = 0; k < keywords.Count && noun == null; k++)
                    {
                        if (keywords[k] != null && keywords[k].name == name)
                            noun = keywords[k];
                    }
                    if (noun == null)
                    {
                        noun = ScriptableObject.CreateInstance<TerminalKeyword>();
                        noun.name = name;
                        keywords.Add(noun);
                    }

                    noun.word = word;
                    noun.isVerb = false;
                    noun.defaultVerb = buy;
                    noun.specialKeywordResult = null;
                    noun.accessTerminalObjects = false;
                    nouns[name] = noun;
                    requests[name] = state.Requests[definition.Id];
                }
            }

            // Exactly one keyword per registered noun; stale or duplicate ones go.
            keywords.RemoveAll(keyword => IsOwnNoun(keyword)
                && (!nouns.TryGetValue(keyword.name, out TerminalKeyword kept) || !ReferenceEquals(keyword, kept)));
            if (buy == null)
                return;

            // Our own entries are rebuilt: one per registered noun, bound to this terminal's request.
            var options = new List<CompatibleNoun>(buy.compatibleNouns ?? Array.Empty<CompatibleNoun>());
            options.RemoveAll(static option => option != null && IsOwnNoun(option.noun));
            foreach (KeyValuePair<string, TerminalKeyword> noun in nouns)
                options.Add(new CompatibleNoun(noun.Value, requests[noun.Key]));
            buy.compatibleNouns = options.ToArray();
        }

        private static bool IsOwnNoun(TerminalKeyword keyword)
        {
            return keyword != null && keyword.name != null && keyword.name.StartsWith(NounNamePrefix, StringComparison.Ordinal);
        }

        private static bool IsOwnKeyword(TerminalKeyword keyword)
        {
            return keyword != null && keyword.name != null && keyword.name.StartsWith(NamePrefix, StringComparison.Ordinal);
        }

        private static TerminalKeyword FindForeignWord(IReadOnlyList<TerminalKeyword> keywords, string word)
        {
            if (keywords == null)
                return null;
            for (int i = 0; i < keywords.Count; i++)
            {
                TerminalKeyword keyword = keywords[i];
                if (keyword != null && string.Equals(keyword.word, word, StringComparison.OrdinalIgnoreCase) && !IsOwnKeyword(keyword))
                    return keyword;
            }
            return null;
        }

        private static TerminalKeyword FindKeyword(List<TerminalKeyword> keywords, string word, bool verb)
        {
            for (int i = 0; i < keywords.Count; i++)
            {
                TerminalKeyword keyword = keywords[i];
                if (keyword != null && (!verb || keyword.isVerb) && !IsOwnKeyword(keyword)
                    && string.Equals(keyword.word, word, StringComparison.OrdinalIgnoreCase))
                    return keyword;
            }
            return null;
        }

        /// <summary>CONFIRM and DENY on every request: vanilla's own words, or private ones that never join the keyword list.</summary>
        private static void RegisterOptions(List<TerminalKeyword> keywords, State state)
        {
            TerminalKeyword confirm = FindKeyword(keywords, "confirm", verb: false);
            if (confirm == null)
            {
                if (state.FallbackConfirm == null)
                    state.FallbackConfirm = PrivateWord(NamePrefix + "ConfirmWord", "confirm");
                confirm = state.FallbackConfirm;
            }

            TerminalKeyword deny = FindKeyword(keywords, "deny", verb: false);
            if (deny == null)
            {
                if (state.FallbackDeny == null)
                    state.FallbackDeny = PrivateWord(NamePrefix + "DenyWord", "deny");
                deny = state.FallbackDeny;
            }

            state.Options = new[] { new CompatibleNoun(confirm, state.Confirm), new CompatibleNoun(deny, state.Deny) };
            foreach (TerminalNode request in state.Requests.Values)
            {
                if (request != null)
                    request.terminalOptions = state.Options;
            }
        }

        private static TerminalKeyword PrivateWord(string name, string word)
        {
            TerminalKeyword keyword = ScriptableObject.CreateInstance<TerminalKeyword>();
            keyword.name = name;
            keyword.word = word;
            keyword.isVerb = true;
            return keyword;
        }

        // ---- Terminal.ParsePlayerSentence ----

        /// <summary>
        /// ParsePlayerSentence postfix. <c>[buy ]&lt;title&gt;[ &lt;level&gt;]</c> opens that upgrade's
        /// request, over whatever vanilla matched (<c>buy flashlight shelf</c> is not the
        /// flashlight). The level waits for the request render. With the custom terminal on, a
        /// request opens its SHIP UPGRADES page instead; the confirm node is never redirected.
        /// </summary>
        internal static void OnParsed(Terminal terminal, ref TerminalNode result, IVanillaUpgradesHost host)
        {
            if (terminal == null || host == null || !States.TryGetValue(terminal, out State state))
                return;

            try
            {
                state.HasPending = false;
                TerminalNode current = terminal.currentNode;
                if (current != null && current.overrideOptions)
                    return;

                TerminalNode target = null;
                if (TryMatch(terminal, state, TypedSentence(terminal), out ShipUpgradeDefinition matched, out int level))
                {
                    target = GetOrCreateRequest(state, matched.Id);
                    state.HasPending = true;
                    state.PendingId = matched.Id;
                    state.PendingLevel = level;
                }

                // Vanilla's noun path (buy wider): a request from an earlier terminal is rebound here.
                if (target == null && result != null && OwnNodes.TryGetValue(result, out NodeTag tag) && tag.Kind == NodeKind.Request)
                    state.Requests.TryGetValue(tag.Id, out target);
                if (target == null)
                    return;

                if (host.CustomTerminalEnabled)
                {
                    state.HasPending = false;
                    result = LivePage(state);
                    return;
                }

                if (target != null)
                    result = target;
            }
            catch (Exception e)
            {
                ReportFailure("parse", e);
            }
        }

        private static string TypedSentence(Terminal terminal)
        {
            if (terminal.screenText == null)
                return null;
            string text = terminal.screenText.text;
            int added = terminal.textAdded;
            if (text == null || added <= 0 || added > text.Length)
                return null;
            return text.Substring(text.Length - added);
        }

        /// <summary>Lower case, punctuation removed (as vanilla parses), single spaces.</summary>
        internal static string Normalize(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            var builder = new StringBuilder(text.Length);
            bool space = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsPunctuation(c))
                    continue;
                if (char.IsWhiteSpace(c))
                {
                    space = builder.Length > 0;
                    continue;
                }
                if (space)
                {
                    builder.Append(' ');
                    space = false;
                }
                builder.Append(char.ToLowerInvariant(c));
            }
            return builder.ToString();
        }

        private static bool TryMatch(Terminal terminal, State state, string sentence, out ShipUpgradeDefinition definition, out int level)
        {
            definition = null;
            level = 0;
            string normalized = Normalize(sentence);
            if (normalized.Length == 0)
                return false;

            bool bought = normalized.StartsWith("buy ", StringComparison.Ordinal);
            string body = bought ? normalized.Substring(4) : normalized;

            string alias = null;
            for (int i = 0; i < state.Aliases.Count; i++)
            {
                string candidate = state.Aliases[i].Text;
                if (body.Length < candidate.Length || !body.StartsWith(candidate, StringComparison.Ordinal))
                    continue;
                if (body.Length > candidate.Length && body[candidate.Length] != ' ')
                    continue;
                if (alias == null || candidate.Length > alias.Length)
                {
                    alias = candidate;
                    definition = state.Aliases[i].Definition;
                }
            }
            if (definition == null)
                return false;

            string rest = body.Substring(alias.Length).Trim();
            if (rest.Length > 0)
            {
                bool number = int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out int typed);
                if (definition.SelectableLevels)
                {
                    if (number)
                        level = typed >= 1 && typed <= definition.MaxLevel ? typed : 0;
                    else
                        level = LevelByName(definition, rest);
                }
                else if (!IsDigits(rest))
                {
                    // Words after a one-way upgrade's title are some other command.
                    definition = null;
                    return false;
                }
            }

            // Typed bare, a sentence another keyword spells exactly is that keyword's command.
            if (!bought && FindForeignWord(terminal.terminalNodes != null ? terminal.terminalNodes.allKeywords : null, normalized) != null)
            {
                definition = null;
                level = 0;
                return false;
            }
            return true;
        }

        private static int LevelByName(ShipUpgradeDefinition definition, string typed)
        {
            for (int level = 1; level <= definition.MaxLevel; level++)
            {
                if (string.Equals(Normalize(definition.LevelName(level)), typed, StringComparison.Ordinal))
                    return level;
            }
            return 0;
        }

        private static bool IsDigits(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                    return false;
            }
            return text.Length > 0;
        }

        // ---- Terminal.LoadNewNode ----

        /// <summary>
        /// LoadNewNode prefix: renders the page or a request just before vanilla prints it, and on
        /// the confirm node buys the armed request and prints the verdict in its place. Credits are
        /// the controller's: the host debits and syncs them, a client only sends the request.
        /// </summary>
        internal static void OnLoad(Terminal terminal, ref TerminalNode node, IVanillaUpgradesHost host)
        {
            if (node == null || terminal == null || host == null)
                return;
            if (!OwnNodes.TryGetValue(node, out NodeTag tag) || !States.TryGetValue(terminal, out State state))
                return;

            try
            {
                switch (tag.Kind)
                {
                    case NodeKind.Page:
                        if (ReferenceEquals(node, state.Page))
                            node.displayText = BuildPage(state, host);
                        break;
                    case NodeKind.Request:
                        if (state.Requests.TryGetValue(tag.Id, out TerminalNode request) && ReferenceEquals(request, node))
                            RenderRequest(state, tag.Id, node, host);
                        break;
                    case NodeKind.Confirm:
                        if (ReferenceEquals(node, state.Confirm))
                            node = ConfirmArmed(terminal, state, host);
                        break;
                    case NodeKind.Deny:
                        if (ReferenceEquals(node, state.Deny))
                            state.Armed = false;
                        break;
                    case NodeKind.Direct:
                        if (state.Directs.TryGetValue((tag.Id, tag.Level), out TerminalNode direct) && ReferenceEquals(direct, node))
                            node = BuyDirect(terminal, state, tag.Id, tag.Level, host);
                        break;
                }
            }
            catch (Exception e)
            {
                ReportFailure("load", e);
            }
        }

        private static TerminalNode ConfirmArmed(Terminal terminal, State state, IVanillaUpgradesHost host)
        {
            state.ResultTyped = true;
            if (!state.Armed)
            {
                TerminalNode result = LiveResult(state);
                result.displayText = "No upgrade selected.\n\n";
                return result;
            }

            // Disarmed first: a second CONFIRM never sends a second request.
            state.Armed = false;
            return ShowPurchase(terminal, state, state.ArmedId, state.ArmedLevel, host);
        }

        // #1904 S7: a store click answers no typed request. One still on screen is disarmed first, so a
        // later typed CONFIRM buys nothing, and the result shown is not a typed answer.
        private static TerminalNode BuyDirect(Terminal terminal, State state, ShipUpgradeId id, int level, IVanillaUpgradesHost host)
        {
            state.Armed = false;
            state.HasPending = false;
            state.ResultTyped = false;
            return ShowPurchase(terminal, state, id, level, host);
        }

        // One purchase through the host seam, its verdict on the live result node; a client's verdict
        // arrives later on the HUD, so its text says so.
        private static TerminalNode ShowPurchase(Terminal terminal, State state, ShipUpgradeId id, int level, IVanillaUpgradesHost host)
        {
            TerminalNode result = LiveResult(state);
            string text = host.Purchase(terminal, id, level);
            if (string.IsNullOrWhiteSpace(text))
                text = "Purchase failed.";
            result.displayText = text + (host.IsServer ? string.Empty : HudResultText) + "\n\n";
            return result;
        }

        // Every row first, one logical line each, then what the rows need explained (#1904): the
        // default page fits the vanilla screen (ScreenLines at ScreenColumns), and in every state
        // every row starts on it.
        private static string BuildPage(State state, IVanillaUpgradesHost host)
        {
            if (!host.HasHostState)
                return PageHeading + "\n" + AwaitingHostText + "\n\n";

            ReadPresentRows(state, host);
            var text = new StringBuilder(PageHeading);
            text.Append("Type BUY and an upgrade name, then CONFIRM.\n");
            text.Append("____________________________\n");
            if (state.Rows.Count == 0)
            {
                text.Append("\nThe host offers no ship upgrades right now.\n\n");
                return text.ToString();
            }

            for (int i = 0; i < state.Rows.Count; i++)
                AppendRow(text, state.Rows[i]);
            int rowsEnd = text.Length;
            for (int i = 0; i < state.Rows.Count; i++)
                AppendDetail(text, state.Rows[i]);
            // A blank line between the last row and the details, when there are any.
            if (text.Length > rowsEnd)
                text.Insert(rowsEnd, '\n');
            text.Append('\n');
            return text.ToString();
        }

        private static void ReadPresentRows(State state, IVanillaUpgradesHost host) => ReadOfferedRows(host, state.Rows);

        /// <summary>
        /// The rows the upgrades page lists: the host's offer, without an upgrade whose mod is missing
        /// (no row, noun or parse match, #429). #1904 S7: ClickableTerminal's store lists the same.
        /// </summary>
        internal static void ReadOfferedRows(IVanillaUpgradesHost host, List<ShipUpgradeRow> into)
        {
            host.ReadRows(into);
            into.RemoveAll(row => row == null || !host.IsUpgradePresent(row.Id));
        }

        // One logical line: `* TITLE  //  <status>`.
        private static void AppendRow(StringBuilder text, ShipUpgradeRow row)
        {
            ShipUpgradeCatalog.TryGet(row.Id, out ShipUpgradeDefinition definition);
            int max = definition != null ? definition.MaxLevel : 1;
            bool selectable = definition != null && definition.SelectableLevels;
            string owned = OwnedText(row, definition);
            text.Append("* ").Append(row.Title).Append("  //  ");

            if (IsLocked(row, definition))
                text.Append("LOCKED");
            else if (owned != null)
                text.Append(owned).Append(selectable ? "  //  Switch: free" : string.Empty);
            else if (selectable || max == 1)
                text.Append("Price: $").Append(Number(row.Cost));
            else
                text.Append("Level ").Append(Number(row.Level)).Append('/').Append(Number(max))
                    .Append("  //  Next: $").Append(Number(row.Cost));
            text.Append('\n');
        }

        // LOCKED on the page: a selectable upgrade whenever the host refuses it, any other only
        // while it is not fully owned.
        private static bool IsLocked(ShipUpgradeRow row, ShipUpgradeDefinition definition)
        {
            return !row.Available && ((definition != null && definition.SelectableLevels) || OwnedText(row, definition) == null);
        }

        // What a row needs explained, under the last row: a LOCKED row's reason, naming the upgrade,
        // and a selectable upgrade's levels with how to pick one.
        private static void AppendDetail(StringBuilder text, ShipUpgradeRow row)
        {
            ShipUpgradeCatalog.TryGet(row.Id, out ShipUpgradeDefinition definition);
            if (IsLocked(row, definition))
            {
                string reason = RowReason(row, definition);
                if (!string.IsNullOrEmpty(row.Title) && reason.IndexOf(row.Title, StringComparison.Ordinal) < 0)
                    text.Append(row.Title).Append(": ");
                text.Append(reason).Append('\n');
                return;
            }
            if (definition == null || !definition.SelectableLevels)
                return;

            AppendLevelList(text, definition);
            text.Append("Type BUY ").Append(definition.Title).Append(" and a scheme number, e.g. 3.\n");
        }

        // `TITLE: 1 Name, 2 Name, ... N Name.`, broken between levels at ScreenColumns so a number
        // never wraps away from its name.
        private static void AppendLevelList(StringBuilder text, ShipUpgradeDefinition definition)
        {
            int lineStart = text.Length;
            text.Append(definition.Title).Append(':');
            for (int level = 1; level <= definition.MaxLevel; level++)
            {
                string number = Number(level);
                string name = definition.LevelName(level);
                // "N Name," or, for the last level, "N Name."
                int length = number.Length + 1 + name.Length + 1;
                if (text.Length - lineStart + 1 + length > ScreenColumns)
                {
                    text.Append('\n');
                    lineStart = text.Length;
                }
                else
                {
                    text.Append(' ');
                }
                text.Append(number).Append(' ').Append(name).Append(level < definition.MaxLevel ? ',' : '.');
            }
            text.Append('\n');
        }

        // What an owned upgrade reads as; the upgrades page and the STORE rows both print it. Null
        // while the upgrade is not fully owned (a selectable one: while no level is owned).
        private static string OwnedText(ShipUpgradeRow row, ShipUpgradeDefinition definition)
        {
            if (definition != null && definition.SelectableLevels)
                return row.Level >= 1 ? "Owned: " + definition.LevelName(row.Level) : null;
            int max = definition != null ? definition.MaxLevel : 1;
            if (row.Level < max)
                return null;
            return max == 1 ? "INSTALLED" : "Level " + Number(max) + "/" + Number(max) + " (max)";
        }

        // NotAvailable is the controller's catch-all for disabled, quota-locked and unrequestable
        // levels; its stock text ("already installed or at maximum level") is wrong below max. A LOCKED
        // row's reason here and in ClickableTerminal's store (#1904 S7).
        internal static string RowReason(ShipUpgradeRow row, ShipUpgradeDefinition definition)
        {
            bool belowMax = definition == null || definition.SelectableLevels || row.Level < definition.MaxLevel;
            if (row.Availability == ShipUpgradePurchaseResult.NotAvailable && belowMax)
                return NotAvailableYetText;
            return string.IsNullOrWhiteSpace(row.LockedReason) ? NotAvailableYetText : row.LockedReason;
        }

        private static void AppendSchemes(StringBuilder text, ShipUpgradeDefinition definition)
        {
            for (int level = 1; level <= definition.MaxLevel; level++)
            {
                if (level > 1)
                    text.Append(", ");
                text.Append(Number(level)).Append(' ').Append(definition.LevelName(level));
            }
        }

        private static string TypeLevelHint(ShipUpgradeDefinition definition)
        {
            return "Type BUY " + definition.Title + " and a scheme number, for example BUY " + definition.Title + " 3.";
        }

        private static void RenderRequest(State state, ShipUpgradeId id, TerminalNode node, IVanillaUpgradesHost host)
        {
            int typedLevel = state.HasPending && state.PendingId == id ? state.PendingLevel : 0;
            state.HasPending = false;
            state.Armed = false;
            node.overrideOptions = false;
            node.terminalOptions = state.Options;

            ShipUpgradeCatalog.TryGet(id, out ShipUpgradeDefinition definition);
            string title = definition != null ? definition.Title : id.ToString();
            if (!host.HasHostState)
            {
                node.displayText = AwaitingHostText + "\n\n";
                return;
            }

            ReadPresentRows(state, host);
            ShipUpgradeRow row = null;
            for (int i = 0; i < state.Rows.Count && row == null; i++)
            {
                if (state.Rows[i].Id == id)
                    row = state.Rows[i];
            }
            if (row == null || definition == null)
            {
                node.displayText = title + " is not offered by the host.\n\n";
                return;
            }

            int level = typedLevel > 0 ? typedLevel : definition.SelectableLevels ? 0 : row.Level + 1;
            if (definition.SelectableLevels && level == 0)
            {
                var list = new StringBuilder(title).Append('\n');
                AppendSchemes(list, definition);
                list.Append("\n\n").Append(TypeLevelHint(definition)).Append("\n\n");
                node.displayText = list.ToString();
                return;
            }

            if (!RefitPurchaseRules.IsRequestableLevel(definition, row.Level, level))
            {
                node.displayText = UnrequestableReason(definition, row, level) + "\n\n";
                return;
            }
            if (!row.Available)
            {
                node.displayText = RowReason(row, definition) + "\n\n";
                return;
            }
            if (!host.TryGetLevelPrice(id, level, out int price))
            {
                node.displayText = title + " is not offered by the host.\n\n";
                return;
            }

            string suffix = definition.SelectableLevels
                ? " (" + definition.LevelName(level) + ")"
                : definition.MaxLevel > 1 ? " (level " + Number(level) + "/" + Number(definition.MaxLevel) + ")" : string.Empty;
            node.displayText = "You have requested to install " + title + suffix + ".\n"
                + "Total cost: " + (price <= 0 ? "free" : "$" + Number(price)) + ".\n\n"
                + "Please CONFIRM or DENY.\n\n";
            node.overrideOptions = true;
            state.Armed = true;
            state.ArmedId = id;
            state.ArmedLevel = level;
        }

        private static string UnrequestableReason(ShipUpgradeDefinition definition, ShipUpgradeRow row, int level)
        {
            if (definition.SelectableLevels && level == row.Level)
                return definition.Title + " is already set to " + definition.LevelName(level) + ".";
            if (!definition.SelectableLevels && row.Level >= definition.MaxLevel)
                return definition.MaxLevel == 1
                    ? definition.Title + " is already installed."
                    : definition.Title + " is already at its maximum level.";
            return NotAvailableYetText;
        }

        private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

        // ---- Terminal.TextPostProcess, and the screen after Terminal.LoadNewNode ----

        /// <summary>
        /// TextPostProcess postfix, vanilla terminal only: HELP names <c>UPGRADES</c> while the word
        /// prints our page, and STORE lists one row per upgrade in vanilla's SHIP UPGRADES block (a
        /// pointer line to <c>UPGRADES</c>, or to <c>BUY</c> when another owner has the word, while
        /// the host state or the rows are missing). All are idempotent because vanilla post-processes
        /// on every load.
        /// </summary>
        internal static void OnTextPostProcess(Terminal terminal, TerminalNode node, ref string text, IVanillaUpgradesHost host)
        {
            try
            {
                if (!TryReadPage(terminal, node, text, host, out State state, out bool help, out bool store, out bool ours))
                    return;
                if (help && ours && text.IndexOf(HelpHeading, StringComparison.Ordinal) < 0)
                    text += HelpText;
                if (store)
                    text = WithStoreRows(text, state, host, ours);
            }
            catch (Exception e)
            {
                ReportFailure("text", e);
            }
        }

        /// <summary>
        /// LoadNewNode postfix, vanilla terminal only: the STORE rows again on the text vanilla just
        /// put on screen, because DawnLib's TextPostProcess hook runs around our postfix and rebuilds
        /// the SHIP UPGRADES block without them (<c>AddShipUpgradesToTerminal</c>). The screen is
        /// written only when the text changed, the way vanilla writes it (Terminal.cs:222, 244-246),
        /// so vanilla TextChanged takes the write as its own and counts no typing.
        /// </summary>
        internal static void OnNodeLoaded(Terminal terminal, TerminalNode node, IVanillaUpgradesHost host)
        {
            if (terminal == null || terminal.screenText == null)
                return;

            try
            {
                string text = terminal.screenText.text;
                string updated = ApplyStoreText(terminal, node, text, host);
                if (string.Equals(updated, text, StringComparison.Ordinal))
                    return;

                terminal.modifyingText = true;
                terminal.screenText.text = updated;
                terminal.currentText = terminal.screenText.text;
                terminal.textAdded = 0;
            }
            catch (Exception e)
            {
                ReportFailure("screen", e);
            }
        }

        /// <summary>
        /// The STORE part of <see cref="OnTextPostProcess"/> (never the HELP line) on any text: the
        /// same rows or pointer, and the text itself on any other page or when nothing is missing.
        /// </summary>
        internal static string ApplyStoreText(Terminal terminal, TerminalNode node, string text, IVanillaUpgradesHost host)
        {
            return TryReadPage(terminal, node, text, host, out State state, out _, out bool store, out bool ours) && store
                ? WithStoreRows(text, state, host, ours)
                : text;
        }

        // The vanilla-terminal page under one node: false with the custom terminal on, on a terminal
        // that never registered, or on a node that is neither HELP nor a store page. Another mod's
        // store node (darmuh's 0_StoreHub) is not the store word's result, so its text decides, but
        // only on a node that clears the screen (vanilla's 0_StoreHub does): a node that keeps it
        // shows the last 250 characters of the old screen and its own text (Terminal.cs LoadNewNode),
        // so a page loaded after the store can carry the store's SHIP UPGRADES: block.
        private static bool TryReadPage(Terminal terminal, TerminalNode node, string text, IVanillaUpgradesHost host,
            out State state, out bool help, out bool store, out bool ours)
        {
            state = null;
            help = false;
            store = false;
            ours = false;
            if (terminal == null || node == null || host == null || text == null || terminal.terminalNodes == null)
                return false;
            if (!States.TryGetValue(terminal, out state) || host.CustomTerminalEnabled)
                return false;
            TerminalKeyword[] keywords = terminal.terminalNodes.allKeywords;
            if (keywords == null)
                return false;

            TerminalKeyword upgrades = null;
            for (int i = 0; i < keywords.Length; i++)
            {
                TerminalKeyword keyword = keywords[i];
                if (keyword == null)
                    continue;
                if (ReferenceEquals(keyword.specialKeywordResult, node))
                {
                    if (string.Equals(keyword.word, "help", StringComparison.OrdinalIgnoreCase))
                        help = true;
                    else if (string.Equals(keyword.word, "store", StringComparison.OrdinalIgnoreCase))
                        store = true;
                }
                if (upgrades == null && string.Equals(keyword.word, Word, StringComparison.OrdinalIgnoreCase))
                    upgrades = keyword;
            }
            if (!store && node.clearPreviousText)
                store = FindStoreHeading(text) >= 0;
            if (!help && !store)
                return false;

            ours = state.OwnsWord && upgrades != null && ReferenceEquals(upgrades.specialKeywordResult, state.Page);
            return true;
        }

        // With host state and present upgrades the STORE block lists one row per upgrade (the same
        // rows the upgrades page shows); otherwise, or when another mod removed the heading, a
        // single pointer line (or appended sentence) names the upgrades or buy word.
        private static string WithStoreRows(string text, State state, IVanillaUpgradesHost host, bool ours)
        {
            // The appended pointer sentence starts with the heading words; it is never a block to fill.
            bool appended = text.IndexOf(StoreAppendWord, StringComparison.Ordinal) >= 0 || text.IndexOf(StoreAppendBuy, StringComparison.Ordinal) >= 0;
            if (!appended && host.HasHostState && FindStoreHeading(text) >= 0)
            {
                ReadPresentRows(state, host);
                if (state.Rows.Count > 0)
                    return WithStoreUpgradeRows(text, state.Rows);
            }
            return WithStoreLine(text, ours);
        }

        // The start of vanilla's heading line, `SHIP UPGRADES:` alone on its line; -1 when absent. Our
        // page heading has no colon and the appended pointer sentence continues after the colon.
        private static int FindStoreHeading(string text)
        {
            for (int at = text.IndexOf(StoreHeading, StringComparison.Ordinal); at >= 0; at = text.IndexOf(StoreHeading, at + 1, StringComparison.Ordinal))
            {
                if (at == 0 || text[at - 1] == '\n')
                    return at;
            }
            return -1;
        }

        // The end of the block under the heading: the run of `* ` lines after it, ending at the first
        // line that is not one (blank or text) or at the end of the text.
        private static int StoreBlockEnd(string text, int heading)
        {
            int at = heading + StoreHeading.Length;
            while (at < text.Length && text[at] == '*' && at + 1 < text.Length && text[at + 1] == ' ')
            {
                int newline = text.IndexOf('\n', at);
                if (newline < 0)
                    return text.Length;
                at = newline + 1;
            }
            return at;
        }

        private static string WithStoreUpgradeRows(string text, List<ShipUpgradeRow> rows)
        {
            // Rows other mods added to the block stay above ours.
            int heading = FindStoreHeading(text);
            int end = StoreBlockEnd(text, heading);

            var added = new StringBuilder();
            for (int i = 0; i < rows.Count; i++)
            {
                ShipUpgradeRow row = rows[i];
                string prefix = "* " + StoreTitle(row.Title) + StoreSeparator;
                if (text.IndexOf(prefix, heading, end - heading, StringComparison.Ordinal) >= 0)
                    continue;
                ShipUpgradeCatalog.TryGet(row.Id, out ShipUpgradeDefinition definition);
                added.Append(prefix).Append(StoreStatus(row, definition)).Append('\n');
            }
            if (added.Length == 0)
                return text;
            if (end == text.Length && !text.EndsWith("\n", StringComparison.Ordinal))
                added.Insert(0, '\n');
            return text.Insert(end, added.ToString());
        }

        private static string StoreTitle(string title)
            => CultureInfo.InvariantCulture.TextInfo.ToTitleCase((title ?? string.Empty).ToLowerInvariant());

        // Owned wording first (as the upgrades page does), then LOCKED, then the price of the next level.
        private static string StoreStatus(ShipUpgradeRow row, ShipUpgradeDefinition definition)
        {
            bool selectable = definition != null && definition.SelectableLevels;
            string owned = OwnedText(row, definition);
            if (!selectable && owned != null)
                return owned;
            if (!row.Available)
                return "LOCKED";
            return owned ?? "Price: $" + Number(row.Cost);
        }

        private static string WithStoreLine(string text, bool ours)
        {
            string line = ours ? StoreLineWord : StoreLineBuy;
            string append = ours ? StoreAppendWord : StoreAppendBuy;
            if (text.IndexOf(line, StringComparison.Ordinal) >= 0 || text.IndexOf(append, StringComparison.Ordinal) >= 0)
                return text;

            int heading = FindStoreHeading(text);
            if (heading < 0)
                return text + append;

            int end = StoreBlockEnd(text, heading);
            if (end == text.Length && !text.EndsWith("\n", StringComparison.Ordinal))
                line = "\n" + line;
            return text.Insert(end, line);
        }

        // ---- logging ----

        private static void ReportOnce(string key, string message)
        {
            if (Reported.Add(key))
                TerminalBootstrap.Log?.LogWarning(message);
        }

        private static void ReportFailure(string kind, Exception e)
        {
            ReportOnce("failure:" + kind, $"[ShipUpgrades] Vanilla terminal {kind} failed; vanilla keeps running: {e.Message}");
        }
    }
}
