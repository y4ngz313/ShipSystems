using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The host's <see cref="SaveKey"/> string. v2 (#1525 S7p): <c>"v2"</c> when nothing is
    /// owned, else <c>"v2;&lt;id&gt;:&lt;level&gt;;..."</c> ascending by ID. Anything else is the S6
    /// v1 form (<c>"1;2"</c>), whose IDs decode as level 1.
    /// </summary>
    internal static class RefitSaveCodec
    {
        public const string SaveKey = "Y4NGZShipSystems.OwnedRefits";

        private const string V2Header = "v2";

        public static string Encode(RefitLedger ledger)
        {
            IReadOnlyList<RefitLevel> levels = ledger.Levels;
            var encoded = new StringBuilder(V2Header);
            for (int i = 0; i < levels.Count; i++)
            {
                encoded.Append(';')
                    .Append(((int)levels[i].Id).ToString(CultureInfo.InvariantCulture))
                    .Append(':')
                    .Append(levels[i].Level.ToString(CultureInfo.InvariantCulture));
            }

            return encoded.ToString();
        }

        /// <summary>
        /// The owned levels in <paramref name="value"/>, ascending by ID. Malformed, inactive,
        /// out-of-range and repeated entries are dropped (the first of an ID wins).
        /// </summary>
        public static IReadOnlyList<RefitLevel> Decode(string value)
        {
            if (string.IsNullOrEmpty(value))
                return Array.Empty<RefitLevel>();

            string[] tokens = value.Split(';');
            bool v2 = string.Equals(tokens[0].Trim(), V2Header, StringComparison.Ordinal);
            var ledger = new RefitLedger();
            for (int i = v2 ? 1 : 0; i < tokens.Length; i++)
            {
                int id;
                // v1: a bare ID is level 1.
                int level = 1;
                bool parsed = v2
                    ? TryParsePair(tokens[i], out id, out level)
                    : TryParse(tokens[i], out id);
                if (parsed && ledger.LevelOf((ShipUpgradeId)id) == 0)
                    ledger.SetLevel((ShipUpgradeId)id, level);
            }

            return ledger.Levels;
        }

        private static bool TryParsePair(string token, out int id, out int level)
        {
            level = 0;
            int separator = token.IndexOf(':');
            if (separator < 0)
            {
                id = 0;
                return false;
            }

            return TryParse(token.Substring(0, separator), out id)
                && TryParse(token.Substring(separator + 1), out level);
        }

        private static bool TryParse(string text, out int value)
        {
            return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }
}
