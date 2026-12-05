using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>Copies only the keyword facts needed to offer commands without owning vanilla's parser.</summary>
    internal readonly struct TerminalKeywordInfo
    {
        /// <summary>Captures a keyword's parser roles without retaining a vanilla or Unity object.</summary>
        public TerminalKeywordInfo(string word, bool isVerb, bool hasDefaultVerb, bool isCompatibleNoun,
            bool hasResult, bool accessesTerminalObject)
        {
            Word = word;
            IsVerb = isVerb;
            HasDefaultVerb = hasDefaultVerb;
            IsCompatibleNoun = isCompatibleNoun;
            HasResult = hasResult;
            AccessesTerminalObject = accessesTerminalObject;
        }

        /// <summary>Gets the original keyword spelling used by vanilla.</summary>
        public string Word { get; }

        /// <summary>Gets whether vanilla treats this word as a verb rather than a standalone command.</summary>
        public bool IsVerb { get; }

        /// <summary>Gets whether this word relies on a default verb owned by vanilla.</summary>
        public bool HasDefaultVerb { get; }

        /// <summary>Gets whether a vanilla verb references this word as a compatible noun.</summary>
        public bool IsCompatibleNoun { get; }

        /// <summary>Gets whether this word has its own result, even when it is also a noun.</summary>
        public bool HasResult { get; }

        /// <summary>Gets whether this word controls a terminal object instead of opening a menu command.</summary>
        public bool AccessesTerminalObject { get; }
    }

    /// <summary>Names custom menu rows whose commands remain owned by vanilla or their registered provider.</summary>
    internal enum TerminalMenuPage
    {
        /// <summary>Offers vanilla's moon catalogue when its keyword exists.</summary>
        Moons,
        /// <summary>Opens our own ship-upgrades page without a vanilla submission.</summary>
        ShipUpgrades,
        /// <summary>Offers vanilla's store when its keyword exists.</summary>
        Store,
        /// <summary>Offers Contracted's command only while its provider is published.</summary>
        Contracts,
        /// <summary>Offers vanilla's bestiary when its keyword exists.</summary>
        Bestiary,
        /// <summary>Offers vanilla's storage when its keyword exists.</summary>
        Storage,
        /// <summary>Offers vanilla's scan when its keyword exists.</summary>
        Scan,
        /// <summary>Offers the combined vanilla monitor command only when its verb and noun exist.</summary>
        ViewMonitor,
        /// <summary>Offers vanilla's Sigurd logs when their keyword exists.</summary>
        Logs,
        /// <summary>Lists remaining standalone and external-application commands.</summary>
        Other,
    }

    /// <summary>Holds the available menu rows and standalone commands without retaining live terminal state.</summary>
    internal sealed class TerminalKeywordCatalog
    {
        /// <summary>Records which rows have an available command or an owned page.</summary>
        private readonly int _pages;

        /// <summary>Stores a completed classification; the classifier no longer mutates its command list.</summary>
        internal TerminalKeywordCatalog(int pages, IReadOnlyList<string> other)
        {
            _pages = pages;
            Other = other;
        }

        /// <summary>Gets trimmed commands, sorted and de-duplicated ignoring case with the first spelling retained.</summary>
        public IReadOnlyList<string> Other { get; }

        /// <summary>Reports whether the menu can offer this row without inventing a missing command.</summary>
        public bool Has(TerminalMenuPage page)
        {
            return page >= TerminalMenuPage.Moons && page <= TerminalMenuPage.Other &&
                (_pages & (1 << (int)page)) != 0;
        }

        /// <summary>Gets the exact vanilla command, or null for absent rows and custom-owned pages.</summary>
        public string SubmitWord(TerminalMenuPage page)
        {
            if (!Has(page)) return null;

            switch (page)
            {
                case TerminalMenuPage.Moons: return "moons";
                case TerminalMenuPage.Store: return "store";
                case TerminalMenuPage.Contracts: return TerminalKeywordClassifier.ContractsWord;
                case TerminalMenuPage.Bestiary: return "bestiary";
                case TerminalMenuPage.Storage: return "storage";
                case TerminalMenuPage.Scan: return "scan";
                case TerminalMenuPage.ViewMonitor: return "view monitor";
                case TerminalMenuPage.Logs: return "sigurd";
                default: return null;
            }
        }
    }

    /// <summary>Separates menu pages from standalone commands without reimplementing vanilla's verb/noun parser.</summary>
    internal static class TerminalKeywordClassifier
    {
        /// <summary>Names Contracted's renderer-independent command without depending on that optional assembly.</summary>
        internal const string ContractsWord = "contractlist";

        /// <summary>Vanilla's moons command: what a moons-page alias is submitted as.</summary>
        internal const string MoonsWord = "moons";

        /// <summary>Lists vanilla's own top-level words, which must not become foreign commands in OTHER.</summary>
        internal static readonly string[] VanillaWords =
        {
            "help", "other", "upgrades", "decor", "eject", "switch", "ping", "transmit", "flash",
            "confirm", "deny", "reset credits", "buy", "route", "info",
        };

        private static readonly HashSet<string> NoAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // #1904 S5: another mod's words for its own moons screen (LethalConstellations' command and
        // shortcuts), set by Ship Systems' constellations bridge. Never a reserved page or vanilla word.
        private static HashSet<string> _moonsPageAliases = NoAliases;

        /// <summary>
        /// Replaces the words that open our MOONS page in place of another mod's moons screen; null
        /// or empty clears them. Words are trimmed; a reserved page word or vanilla word is skipped,
        /// so an alias never takes over another command.
        /// </summary>
        internal static void SetMoonsPageAliases(IEnumerable<string> words)
        {
            HashSet<string> aliases = null;
            if (words != null)
            {
                foreach (string word in words)
                {
                    if (string.IsNullOrWhiteSpace(word)) continue;
                    string trimmed = word.Trim();
                    if (ReservedPage(trimmed) != TerminalMenuPage.Other || IsVanillaWord(trimmed)) continue;
                    aliases ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    aliases.Add(trimmed);
                }
            }

            _moonsPageAliases = aliases ?? NoAliases;
        }

        /// <summary>
        /// True when our terminal must submit <see cref="MoonsWord"/> for this command instead, so
        /// vanilla answers with its moons node and our MOONS page opens, not the other mod's screen.
        /// </summary>
        internal static bool IsMoonsPageAlias(string word)
        {
            return _moonsPageAliases.Count > 0 && !string.IsNullOrWhiteSpace(word) &&
                _moonsPageAliases.Contains(word.Trim());
        }

        /// <summary>Builds available rows and foreign commands while preserving each command's registered spelling.</summary>
        internal static TerminalKeywordCatalog Classify(
            IReadOnlyList<TerminalKeywordInfo> keywords,
            IReadOnlyList<string> externalAppCommands,
            bool contractsPublished)
        {
            int pages = 1 << (int)TerminalMenuPage.ShipUpgrades;
            bool hasViewVerb = false;
            bool hasMonitor = false;
            var other = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < keywords.Count; i++)
            {
                TerminalKeywordInfo keyword = keywords[i];
                TerminalMenuPage page = PageForWord(keyword.Word);
                if (page != TerminalMenuPage.Other)
                {
                    if (page == TerminalMenuPage.ViewMonitor)
                    {
                        hasViewVerb |= keyword.IsVerb && string.Equals(keyword.Word, "view", StringComparison.OrdinalIgnoreCase);
                        hasMonitor |= string.Equals(keyword.Word, "monitor", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (page != TerminalMenuPage.Contracts || contractsPublished)
                    {
                        pages |= 1 << (int)page;
                    }
                    continue;
                }

                if (keyword.IsVerb || keyword.HasDefaultVerb ||
                    !keyword.HasResult || keyword.AccessesTerminalObject)
                    continue;

                AddOther(keyword.Word, other, seen);
            }

            for (int i = 0; i < externalAppCommands.Count; i++)
                AddOther(externalAppCommands[i], other, seen);

            if (hasViewVerb && hasMonitor) pages |= 1 << (int)TerminalMenuPage.ViewMonitor;
            if (other.Count > 0) pages |= 1 << (int)TerminalMenuPage.Other;
            other.Sort(StringComparer.OrdinalIgnoreCase);
            return new TerminalKeywordCatalog(pages, other);
        }

        /// <summary>Adds a foreign command once, excluding words already owned by a menu page or vanilla.</summary>
        private static void AddOther(string word, List<string> other, HashSet<string> seen)
        {
            if (string.IsNullOrWhiteSpace(word)) return;
            word = word.Trim();
            if (PageForWord(word) != TerminalMenuPage.Other) return;
            if (IsVanillaWord(word)) return;

            if (seen.Add(word)) other.Add(word);
        }

        /// <summary>True for one of vanilla's own top-level words (<see cref="VanillaWords"/>), ignoring case.</summary>
        private static bool IsVanillaWord(string word)
        {
            for (int i = 0; i < VanillaWords.Length; i++)
            {
                if (string.Equals(word, VanillaWords[i], StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>Recognizes page words, moons-page aliases included; Other means the word is not itself a page command.</summary>
        internal static TerminalMenuPage PageForWord(string word)
        {
            TerminalMenuPage page = ReservedPage(word);
            return page == TerminalMenuPage.Other && IsMoonsPageAlias(word) ? TerminalMenuPage.Moons : page;
        }

        /// <summary>Recognizes our reserved page words; Other means the word is not one of them.</summary>
        private static TerminalMenuPage ReservedPage(string word)
        {
            if (string.Equals(word, "moons", StringComparison.OrdinalIgnoreCase)) return TerminalMenuPage.Moons;
            if (string.Equals(word, "store", StringComparison.OrdinalIgnoreCase)) return TerminalMenuPage.Store;
            if (string.Equals(word, ContractsWord, StringComparison.OrdinalIgnoreCase)) return TerminalMenuPage.Contracts;
            if (string.Equals(word, "bestiary", StringComparison.OrdinalIgnoreCase)) return TerminalMenuPage.Bestiary;
            if (string.Equals(word, "storage", StringComparison.OrdinalIgnoreCase)) return TerminalMenuPage.Storage;
            if (string.Equals(word, "scan", StringComparison.OrdinalIgnoreCase)) return TerminalMenuPage.Scan;
            if (string.Equals(word, "view", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(word, "monitor", StringComparison.OrdinalIgnoreCase)) return TerminalMenuPage.ViewMonitor;
            if (string.Equals(word, "sigurd", StringComparison.OrdinalIgnoreCase)) return TerminalMenuPage.Logs;
            return TerminalMenuPage.Other;
        }
    }
}
