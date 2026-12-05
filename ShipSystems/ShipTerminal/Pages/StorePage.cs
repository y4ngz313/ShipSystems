using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Y4NGZCompany.ShipSystems.Store;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed partial class TerminalSession
    {
        // Discovered on page open and after a vanilla purchase answer.
        private List<StoreEntry> _storeEntries = new List<StoreEntry>();
        // Created, with the local overrides parsed, at this session's first discovery.
        private ShopDataProvider _shopData;
        private StoreClassificationOverrides _storeOverrides;

        /// <summary>Opens the shared ledger at its first item offer.</summary>
        private void OpenStore()
        {
            DiscoverStore();
            RebuildStoreLedger(_storeEntries);
        }

        private void DiscoverStore()
        {
            if (_storeEntries == null)
                _storeEntries = new List<StoreEntry>();
            if (_terminal == null)
                return;

            if (_shopData == null)
            {
                _shopData = new ShopDataProvider(_terminal);
                _storeOverrides = ShopDataProvider.ParseOverrides();
            }

            _shopData.Discover(_storeOverrides, _storeEntries);
        }

        private static string ToTitleCase(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "Unknown";

            string normalized = SplitDisplayName(value);
            string[] words = normalized.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
                return "Unknown";

            return string.Join(" ", words.Select(FormatDisplayWord).ToArray());
        }

        private static string SplitDisplayName(string value)
        {
            string clean = TerminalText.SquashWhitespace(value).Trim();
            var builder = new StringBuilder(clean.Length + 8);

            for (int i = 0; i < clean.Length; i++)
            {
                char ch = clean[i] == '_' ? ' ' : clean[i];
                char previous = i > 0 ? clean[i - 1] : '\0';
                char next = i + 1 < clean.Length ? clean[i + 1] : '\0';

                if (ch == ' ')
                {
                    if (builder.Length > 0 && builder[builder.Length - 1] != ' ')
                        builder.Append(' ');
                    continue;
                }

                if (builder.Length > 0
                    && builder[builder.Length - 1] != ' '
                    && ShouldInsertDisplaySpace(previous, ch, next))
                {
                    builder.Append(' ');
                }

                builder.Append(ch);
            }

            return builder.ToString().Trim();
        }

        private static bool ShouldInsertDisplaySpace(char previous, char current, char next)
        {
            if (previous == '\0' || char.IsWhiteSpace(previous) || char.IsWhiteSpace(current))
                return false;

            if (previous == '_' || current == '_')
                return false;

            if (char.IsDigit(current) && char.IsLetter(previous))
                return true;

            if (char.IsLetter(current) && char.IsDigit(previous))
                return true;

            return char.IsUpper(current)
                && char.IsLetter(previous)
                && (char.IsLower(previous) || (char.IsUpper(previous) && next != '\0' && char.IsLower(next)));
        }

        private static string FormatDisplayWord(string word)
        {
            var builder = new StringBuilder(word.Length);
            var token = new StringBuilder(word.Length);

            foreach (char ch in word)
            {
                if (ch == '-' || ch == '/')
                {
                    builder.Append(FormatDisplayPart(token.ToString()));
                    token.Length = 0;
                    builder.Append(ch);
                    continue;
                }

                token.Append(ch);
            }

            builder.Append(FormatDisplayPart(token.ToString()));
            return builder.ToString();
        }

        private static string FormatDisplayPart(string part)
        {
            if (string.IsNullOrEmpty(part))
                return string.Empty;

            int letters = part.Count(char.IsLetter);
            bool preserveAcronym = letters > 0
                && letters <= 4
                && part.Where(char.IsLetter).All(char.IsUpper);

            if (preserveAcronym)
                return part;

            var builder = new StringBuilder(part.Length);
            bool capitalized = false;
            foreach (char ch in part)
            {
                if (!char.IsLetter(ch))
                {
                    builder.Append(ch);
                    continue;
                }

                builder.Append(!capitalized ? char.ToUpperInvariant(ch) : char.ToLowerInvariant(ch));
                capitalized = true;
            }

            return builder.ToString();
        }
    }
}
