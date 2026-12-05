using System.Text;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed partial class TerminalSession
    {
        private const int KeyHintGap = 3;
        // #1904 S5: the MOONS page's two-list footer carries four hints, two columns apart.
        private const int MoonListKeyHintGap = 2;

        /// <summary>
        /// Keys read as keys and verbs recede, so the hints scan as a legend instead of
        /// as a sentence.
        /// </summary>
        internal static string BuildKeyHintFooter(params (string key, string verb)[] hints)
            => BuildKeyHintFooter(KeyHintGap, hints);

        /// <summary>The same footer with <paramref name="gap"/> columns between hints.</summary>
        internal static string BuildKeyHintFooter(int gap, params (string key, string verb)[] hints)
        {
            var footer = new StringBuilder("  ");
            AppendKeyHints(footer, hints, gap);
            return footer.ToString();
        }

        private static void AppendKeyHints(StringBuilder text, (string key, string verb)[] hints, int gap = KeyHintGap)
        {
            string between = new string(' ', gap);
            for (int i = 0; i < hints.Length; i++)
            {
                text.Append(TerminalPalette.WhiteText(hints[i].key));
                text.Append(TerminalPalette.ChromeText(" " + hints[i].verb + (i < hints.Length - 1 ? between : string.Empty)));
            }
        }

        internal static int KeyHintsWidth((string key, string verb)[] hints)
        {
            int width = 0;
            for (int i = 0; i < hints.Length; i++)
                width += hints[i].key.Length + 1 + hints[i].verb.Length + (i < hints.Length - 1 ? KeyHintGap : 0);
            return width;
        }

        /// <summary>
        /// The MOONS page's keys: S4's three when the page has only its moon list
        /// (<paramref name="standalone"/>); with LethalConstellations (#1904 S5) LEFT/RIGHT also
        /// switches between the moon list and the constellation list.
        /// </summary>
        internal static (string key, string verb)[] MoonKeyHints(bool standalone)
        {
            var move = (TerminalGlyphs.ArrowUp + TerminalGlyphs.ArrowDown, "move");
            var route = ("ENTER", "route");
            var back = ("ESC", "back");
            return standalone
                ? new[] { move, route, back }
                : new[] { move, (TerminalGlyphs.FocusLeft + TerminalGlyphs.FocusRight, "list"), route, back };
        }

        /// <summary>The MOONS page's footer line for <see cref="MoonKeyHints"/>.</summary>
        internal static string MoonKeyHintFooter(bool standalone)
            => standalone
                ? BuildKeyHintFooter(MoonKeyHints(true))
                : BuildKeyHintFooter(MoonListKeyHintGap, MoonKeyHints(false));

        /// <summary>Navigation and installation hints for the ship-upgrade ledger.</summary>
        internal static (string key, string verb)[] UpgradeKeyHints()
        {
            return new[]
            {
                (TerminalGlyphs.ArrowUp + TerminalGlyphs.ArrowDown, "move"),
                ("ENTER", "install"),
                ("ESC", "back"),
            };
        }

        /// <summary>Navigation and purchasing hints for the store ledger.</summary>
        internal static (string key, string verb)[] StoreKeyHints()
        {
            return new[]
            {
                (TerminalGlyphs.ArrowUp + TerminalGlyphs.ArrowDown, "move"),
                ("ENTER", "buy"),
                ("ESC", "back"),
            };
        }

        internal static (string key, string verb)[] HomeKeyHints()
        {
            return new[]
            {
                (TerminalGlyphs.ArrowUp + TerminalGlyphs.ArrowDown, "move"),
                ("ENTER", "open"),
                ("TAB", "type"),
            };
        }

        internal static (string key, string verb)[] TypingKeyHints()
        {
            return new[]
            {
                ("ENTER", "run"),
                ("ESC", "cancel"),
            };
        }
    }
}
