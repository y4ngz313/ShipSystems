using System;
using System.Collections.Generic;
using Y4NGZCore.Moons;
using AliasCandidate = Y4NGZCore.Moons.MoonRowText.Candidate<string>;

namespace Y4NGZCompany.ShipSystems.Fuel.Economy
{
    /// <summary>One moon's catalogue aliases and the fuel figure to print beside them.</summary>
    internal sealed class MoonFuelCatalogueTag
    {
        internal MoonFuelCatalogueTag(IEnumerable<string> aliases, string body)
        {
            Body = body?.Trim() ?? string.Empty;

            var unique = new List<string>();
            if (aliases != null)
            {
                foreach (string alias in aliases)
                {
                    if (string.IsNullOrWhiteSpace(alias))
                        continue;

                    string trimmed = alias.Trim();
                    if (trimmed.Length < 2)
                        continue;

                    bool seen = false;
                    for (int i = 0; i < unique.Count; i++)
                    {
                        if (string.Equals(unique[i], trimmed, StringComparison.OrdinalIgnoreCase))
                        {
                            seen = true;
                            break;
                        }
                    }

                    if (!seen)
                        unique.Add(trimmed);
                }
            }

            Aliases = unique;
        }

        internal string Body { get; }
        internal IReadOnlyList<string> Aliases { get; }
    }

    /// <summary>
    /// Appends a fuel figure to the moon rows of the vanilla terminal catalogue.
    ///
    /// <para>Rows are matched by moon NAME, never by index, like the contract catalogue
    /// formatter: LethalLevelLoader, General Improvements, TerminalUtils and TerminalFormatter
    /// all reorder or filter this list, and an index match would put a price on the wrong moon.
    /// The fuel tag sits in the stock terminal's red family, apart from the cyan contract tag, so
    /// price and contract never read as the same kind of annotation.</para>
    ///
    /// <para>The tag is appended at the END of the row rather than inserted after the moon name.
    /// The contract tag inserts immediately after the name, so end-of-row keeps the two from
    /// fighting for the same offset regardless of which module's postfix runs first, and leaves
    /// the moon name byte-for-byte intact for other terminal mods that re-parse it.</para>
    /// </summary>
    internal static class MoonFuelCatalogueTagFormatter
    {
        /// <summary>
        /// The vanilla report accent, in the stock terminal's red family.
        /// </summary>
        internal const string FuelTagColor = "#FF5220";

        /// <summary>Printed instead of a number when fuel is not a factor for the moon.</summary>
        internal const string ExemptBody = "FUEL FREE";

        internal static string FormatFuelTag(string body)
        {
            return "<color=" + FuelTagColor + ">" + body + "</color>";
        }

        internal static string FormatFuelBody(float cost, bool isExempt)
        {
            if (isExempt)
                return ExemptBody;

            return "FUEL " + Y4NGZCompany.ShipSystems.Fuel.FuelPresentation.Amount(cost);
        }

        internal static string AddFuelTags(string text, IEnumerable<MoonFuelCatalogueTag> tags, bool detailRows = false)
        {
            if (string.IsNullOrEmpty(text) || tags == null)
                return text;

            text = TerminalCompatibility.MoonCatalogueColumns.RestoreFuel(
                TerminalCompatibility.MoonCatalogueColumns.RemoveLayout(text));
            List<AliasCandidate> candidates = BuildCandidates(tags);
            int NameEnd(string line)
            {
                int start = MoonRowText.FindMoonNameStart(line);
                foreach (AliasCandidate candidate in candidates)
                    if (MoonRowText.MatchesAtMoonName(line, start, candidate.Alias)) return start + candidate.Alias.Length;
                return -1;
            }
            if (detailRows || TerminalCompatibility.MoonCatalogueDetailRow.HasDetails(text)
                || TerminalCompatibility.MoonCatalogueColumns.RequiresDetails(text, NameEnd))
            {
                text = TerminalCompatibility.MoonCatalogueColumns.PromoteToDetails(text);
                return TerminalCompatibility.MoonCatalogueDetailRow.Annotate(text, line =>
                {
                    int start = MoonRowText.FindMoonNameStart(line);
                    foreach (AliasCandidate candidate in candidates)
                        if (MoonRowText.MatchesAtMoonName(line, start, candidate.Alias))
                            return candidate.Payload.StartsWith("FUEL ", StringComparison.Ordinal)
                                ? candidate.Payload.Substring(5) : candidate.Payload;
                    return null;
                }, contract: false);
            }

            if (candidates.Count == 0)
                return text;

            string[] lines = text.Split('\n');
            bool changed = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int moonNameStart = MoonRowText.FindMoonNameStart(line);
                if (moonNameStart < 0)
                    continue;

                for (int c = 0; c < candidates.Count; c++)
                {
                    AliasCandidate candidate = candidates[c];
                    if (!MoonRowText.MatchesAtMoonName(line, moonNameStart, candidate.Alias))
                        continue;

                    string ending = line.EndsWith("\r", StringComparison.Ordinal) ? "\r" : "";
                    lines[i] = TerminalCompatibility.MoonCatalogueColumns.RemoveFuel(line).TrimEnd()
                        + " " + FormatFuelTag(candidate.Payload) + ending;
                    changed |= lines[i] != line;
                    break;
                }
            }

            return changed ? string.Join("\n", lines) : text;
        }

        private static List<AliasCandidate> BuildCandidates(IEnumerable<MoonFuelCatalogueTag> tags)
        {
            var candidates = new List<AliasCandidate>();
            foreach (MoonFuelCatalogueTag tag in tags)
            {
                if (tag == null || string.IsNullOrWhiteSpace(tag.Body))
                    continue;

                foreach (string alias in tag.Aliases)
                    candidates.Add(new AliasCandidate(alias, tag.Body, tag.Body));
            }

            // A very large moon pack can ship two levels with the same display name.
            // If their prices differ, showing nothing beats pricing the wrong moon.
            return MoonRowText.DedupeLongestFirst(candidates, StringComparer.Ordinal);
        }
    }
}
