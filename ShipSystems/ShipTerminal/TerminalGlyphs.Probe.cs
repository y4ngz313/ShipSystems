using System;
using TMPro;

using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal static partial class TerminalGlyphs
    {
        // Set once the probe has an answer; only the probe reads it, so the test build that links
        // TerminalGlyphs.cs alone never sees it.
        private static bool _probed;

        /// <summary>
        /// One-time probe. Called before every custom view's first frame (WriteScreen)
        /// and by the moons view's text-style pass, which already runs once per render
        /// and owns the terminal's TMP component.
        /// </summary>
        internal static void Probe(TMP_Text textComponent)
        {
            if (_probed)
                return;

            try
            {
                TMP_FontAsset font = textComponent?.font;
                // No font yet means no answer yet, not "ASCII forever": an early render
                // without a font must leave the probe open for the next one.
                if (font == null)
                    return;

                _probed = true;
                foreach (char glyph in UnicodeProbeSet)
                {
                    // tryAddCharacter without searchFallbacks: this is a "will the
                    // PRIMARY face draw it" test. A dynamic font asset reports false for
                    // a glyph it could rasterize, and priming the atlas here is what TMP
                    // would do at draw time anyway - but a fallback face's advance width
                    // is not the monospace cell the layout is measured in, so a glyph
                    // only a fallback carries counts as missing.
                    if (!font.HasCharacter(glyph, false, true))
                    {
                        Commit(false);
                        return;
                    }
                }

                Commit(true);
            }
            catch (Exception e)
            {
                _probed = true;
                Commit(false);
                TerminalBootstrap.Log?.LogWarning(
                    "[TerminalGlyphs] Glyph probe failed; using the ASCII moon-screen set. " + e.Message);
            }
        }
    }
}
