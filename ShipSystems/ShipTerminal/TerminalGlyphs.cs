namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// Box-drawing and arrow glyphs shared by the Home prompt box and the MOONS screen,
    /// with an ASCII fallback.
    /// The vanilla terminal font is not guaranteed to carry U+2500-block characters,
    /// and a missing glyph renders as a tofu box rather than as nothing, so the whole
    /// set is probed once against the live font asset and the screen commits to either
    /// the Unicode set or the ASCII one. The probe requires the PRIMARY font to carry
    /// every glyph: a fallback font would draw the character but at its own advance
    /// width, which silently breaks the one-cell-per-character layout assumption while
    /// still "passing". Every glyph is exactly one visible column wide in both sets, so
    /// layout arithmetic - which runs on plain text - is identical either way.
    /// </summary>
    internal static partial class TerminalGlyphs
    {
        // The glyphs the primary font must carry for the Unicode set to be used. All or
        // nothing: a partial set would mix box-drawing with plus signs and read as a
        // rendering bug.
        private const string UnicodeProbeSet =
            "┌┐└┘─│├┤▌▐◄►↑↓—";

        private static bool _unicode;

        internal static bool UnicodeEnabled => _unicode;

        internal static string BoxTopLeft => _unicode ? "┌" : "+";
        internal static string BoxTopRight => _unicode ? "┐" : "+";
        internal static string BoxBottomLeft => _unicode ? "└" : "+";
        internal static string BoxBottomRight => _unicode ? "┘" : "+";
        internal static char BoxHorizontal => _unicode ? '─' : '-';
        internal static string BoxVertical => _unicode ? "│" : "|";
        internal static string SelectionLeft => _unicode ? "▌" : ">";
        internal static string SelectionRight => _unicode ? "▐" : "<";
        internal static string FocusLeft => _unicode ? "◄" : "<";
        internal static string FocusRight => _unicode ? "►" : ">";
        internal static string ArrowUp => _unicode ? "↑" : "^";
        internal static string ArrowDown => _unicode ? "↓" : "v";

        internal static string Rule(int width)
        {
            return width <= 0 ? string.Empty : new string(BoxHorizontal, width);
        }

        /// <summary>Top edge of a box <paramref name="innerWidth"/> columns wide inside: corner, rule, corner.</summary>
        internal static string BoxTop(int innerWidth) => BoxTopLeft + Rule(innerWidth) + BoxTopRight;

        /// <summary>Bottom edge matching <see cref="BoxTop"/>.</summary>
        internal static string BoxBottom(int innerWidth) => BoxBottomLeft + Rule(innerWidth) + BoxBottomRight;

        /// <summary>Commits the screen to one glyph set; <see cref="Probe"/> calls it with its answer.</summary>
        internal static void Commit(bool unicode)
        {
            _unicode = unicode;
        }
    }
}
