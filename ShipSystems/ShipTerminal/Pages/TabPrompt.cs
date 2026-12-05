using System;
using System.Globalization;
using System.Text;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed partial class TerminalSession
    {
        // The bar's prefix when typing over our frame; the menu shows the [TAB] hint instead.
        internal const string BarPrefix = "> ";

        private const string TabKey = "[TAB]";
        private const string TabVerb = " type a command";

        /// <summary>The one-line [TAB] prompt every page but Home ends on.</summary>
        internal static string BuildTabHint()
        {
            return "  " + TerminalPalette.WhiteText(TabKey) + TerminalPalette.ChromeText(TabVerb);
        }

        /// <summary>
        /// One natural TMP row in em of the font size: the face's line height in em plus the line
        /// and paragraph spacing in em. TMP UGUI advances a line feed on a primary-font line by
        /// <c>(faceLineHeight * faceScale / facePointSize + (lineSpacing + paragraphSpacing) * 0.01)
        /// * fontSize</c> (TextMeshProUGUI.cs:2375-2410, TMP_Text.cs:3997-4002). A non-positive point
        /// size or scale gives a one em line height.
        /// </summary>
        internal static float RowPitchEm(float faceLineHeight, float facePointSize, float faceScale,
            float lineSpacing, float paragraphSpacing)
        {
            float lineHeightEm = facePointSize > 0f && faceScale > 0f ? faceLineHeight * faceScale / facePointSize : 1f;
            return lineHeightEm + (lineSpacing + paragraphSpacing) / 100f;
        }

        /// <summary>
        /// The face's ascent-to-descent extent in em of the font size: the height the first row adds
        /// to a page's preferred height, where every later row adds one <see cref="RowPitchEm"/>. A
        /// non-positive point size or scale gives one em.
        /// </summary>
        internal static float FaceExtentEm(float ascentLine, float descentLine, float facePointSize, float faceScale)
        {
            return facePointSize > 0f && faceScale > 0f ? (ascentLine - descentLine) * faceScale / facePointSize : 1f;
        }

        /// <summary>
        /// The tag that lowers Home's typed bottom rule two natural rows below the top rule's line it
        /// is written on, past the interior row onto the box's last row. <c>&lt;voffset=Xem&gt;</c>
        /// sets the baseline offset to X times the current font size (TMP_Text.cs:5806-5809), so X is
        /// -2 <paramref name="rowPitchEm"/> (<see cref="RowPitchEm"/> for the live font and spacing).
        /// Invariant culture, so a comma-decimal locale still emits a '.'.
        /// </summary>
        internal static string BoxBottomDropTag(float rowPitchEm)
        {
            return "<voffset=-" + (2f * rowPitchEm).ToString("0.###", CultureInfo.InvariantCulture) + "em>";
        }

        /// <summary>
        /// Home's footer line, <paramref name="gapRows"/> blank lines, then its one-line box, which
        /// keeps the same three visual rows (top rule, interior, bottom rule) in both modes, so TAB
        /// never moves it. Menu writes the menu key hints, the gap, the top rule, the
        /// <c>[TAB] type a command</c> interior and the bottom rule. Typed writes the typing key hints
        /// (ENTER run, ESC cancel), the gap, then two lines. The top line draws the top rule, then
        /// <c>&lt;pos=0&gt;</c> + <see cref="BoxBottomDropTag"/> + the bottom rule +
        /// <c>&lt;/voffset&gt;</c>, and ends on <c>&lt;line-height=100%&gt;</c>. The caret line opens
        /// with <c>&lt;/line-height&gt;</c>, draws the interior's side borders, then
        /// <c>&lt;pos=0&gt;</c> + four spaces + <see cref="BarPrefix"/> + the bar.
        /// <para>
        /// TMP rules this relies on: <c>&lt;voffset=Xem&gt;</c> sets the baseline offset to X times the
        /// current font size (TMP_Text.cs:5806-5809) and <c>&lt;/voffset&gt;</c> resets it to 0
        /// (TMP_Text.cs:5818); <c>&lt;pos=0&gt;</c> sets the x advance to 0 (TMP_Text.cs:5781), the
        /// line start, as no indent tag is used. The lowered rule alone does not keep itself on
        /// screen: TMP's preferred height ends at the LAST line's descender, reassigned at every line
        /// end (TMP_Text.cs:3963-3983), plus the margins (TMP_Text.cs:4086-4089); the input field is
        /// sized to that height (TMP_InputField.cs:1173-1190) and its text area's mask clips anything
        /// lower. The caret line is the last line and the bottom rule sits one row below it, so while
        /// the box is typed the session adds one natural row of bottom margin
        /// (<c>TypedBoxMargin</c>), which brings the preferred height, the field and the clip down to
        /// the bottom rule's row and matches the menu's height.
        /// <c>&lt;line-height=100%&gt;</c> sets the line height to the face line height at the current
        /// size (TMP_Text.cs:6632-6636; Probe admits only primary-font glyphs, so that is the primary
        /// face), and a line feed with a driven line height advances by that height plus the spacing
        /// (TextMeshProUGUI.cs:2402-2405): exactly one natural row, whatever the top line's lowered
        /// descender, so the caret line lands on the interior row. The caret line carries no lowered
        /// glyph, so its whitespace, and the end caret sized from the character before it, keep
        /// one-row metrics (TextMeshProUGUI.cs:1823-1828, TMP_InputField.cs:3219-3221) and the caret
        /// never covers the bottom border.
        /// </para>
        /// <para>
        /// Bytes: vanilla OnSubmit and ParsePlayerSentence, plus TerminalStuff shortcuts and
        /// SaveLastInput via OpenLib, read the command as the last textAdded characters of the
        /// screen text, so the bar is the block's final text and nothing, not even a newline or a
        /// tag, follows it. Menu bytes are the box's three lines unchanged, after the gap lines.
        /// Four spaces put '>' in column 4, the column of the menu's [TAB]. A command longer than
        /// the interior runs past the right border; that is accepted.
        /// <paramref name="rowPitchEm"/> is ignored in Menu.
        /// </para>
        /// </summary>
        internal static string BuildHomePromptBlock(string barText, float rowPitchEm, int gapRows)
        {
            int promptWidth = TabKey.Length + TabVerb.Length;
            int inner = Math.Max(promptWidth, KeyHintsWidth(TypingKeyHints()));
            bool typed = barText != null;

            var block = new StringBuilder("  ");
            AppendKeyHints(block, typed ? TypingKeyHints() : HomeKeyHints());
            block.Append(Environment.NewLine);
            for (int i = 0; i < gapRows; i++)
                block.Append(Environment.NewLine);
            block.Append("  ").Append(TerminalPalette.ChromeText(TerminalGlyphs.BoxTop(inner + 2)));
            if (typed)
            {
                block.Append("<pos=0>").Append("  ").Append(BoxBottomDropTag(rowPitchEm));
                block.Append(TerminalPalette.ChromeText(TerminalGlyphs.BoxBottom(inner + 2))).Append("</voffset>");
                block.Append("<line-height=100%>").Append(Environment.NewLine);
                block.Append("</line-height>").Append("  ").Append(TerminalPalette.ChromeText(TerminalGlyphs.BoxVertical));
                block.Append(' ').Append(' ', inner).Append(' ');
                block.Append(TerminalPalette.ChromeText(TerminalGlyphs.BoxVertical));
                block.Append("<pos=0>").Append("    ").Append(BarPrefix).Append(barText);
                return block.ToString();
            }

            block.Append(Environment.NewLine);
            block.Append("  ").Append(TerminalPalette.ChromeText(TerminalGlyphs.BoxVertical)).Append(' ');
            block.Append(TerminalPalette.WhiteText(TabKey)).Append(TerminalPalette.ChromeText(TabVerb)).Append(' ', inner - promptWidth);
            block.Append(' ');
            block.Append(TerminalPalette.ChromeText(TerminalGlyphs.BoxVertical));
            block.Append(Environment.NewLine);
            block.Append("  ").Append(TerminalPalette.ChromeText(TerminalGlyphs.BoxBottom(inner + 2)));
            return block.ToString();
        }
    }
}
