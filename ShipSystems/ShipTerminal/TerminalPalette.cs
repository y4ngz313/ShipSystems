using UnityEngine;
using Y4NGZCompany.Experience.UITheme;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal static class TerminalPalette
    {
        // Vanilla level3 ship scene: Terminal.screenText text component m_fontColor, read offline with UnityPy.
        private static readonly Color VanillaScreenGreen = new Color(3f / 255f, 231f / 255f, 21f / 255f, 1f);
        private static readonly UiPalette VanillaScreenPalette = PaletteForScreenColour(VanillaScreenGreen);
        private static Color _screenColour = VanillaScreenGreen;
        private static UiPalette _screenPalette = VanillaScreenPalette;

        private static Color AccentColour => _screenColour;
        private static UiPalette Palette => _screenPalette;

        internal static string Accent => Hex(AccentColour);
        internal static string Grey => Hex(Palette.Muted);
        internal static string Warning => Hex(Palette.Warning);
        internal static string White => Hex(Palette.White);
        internal static string Dim => Hex(Palette.Dim);
        internal static string Danger => Hex(Palette.Danger);
        // The palette's Faint is a near-transparent *fill* colour (alpha 0.24), too faint for
        // chrome against the CRT backdrop. Terminal chrome is therefore fully opaque and derived
        // from the palette's Dim, pulled part-way toward a neutral shadow so it recedes
        // behind body text by luminance instead of by transparency.
        private static readonly Color ChromeShadow = new Color(0.16f, 0.16f, 0.18f, 1f);
        private const float ChromeShadowMix = 0.42f;
        internal static string Chrome => Hex(OpaqueChrome());

        // Background tint for the highlighted route row. Accent-derived and kept at a low
        // alpha so the row reads as lit rather than as a solid block; <mark> is the only
        // place in the terminal where a translucent colour is correct.
        internal static string SelectionMark => Hex(UiPalette.WithAlpha(AccentColour, 0.19f));

        internal static void CaptureScreenColour(Color? colour)
        {
            _screenColour = UiPalette.WithAlpha(colour ?? VanillaScreenGreen, 1f);
            _screenPalette = colour.HasValue ? PaletteForScreenColour(_screenColour) : VanillaScreenPalette;
        }

        private static UiPalette PaletteForScreenColour(Color colour)
        {
            Color.RGBToHSV(colour, out float hue, out _, out _);
            return UiPalette.ForHue(hue);
        }

        /// <summary>
        /// Risk tier colour, always a rotation of the captured screen-colour hue so the ladder
        /// stays tied to the terminal's own text colour. S and A stay on the warm side of the wheel.
        /// </summary>
        internal static string RiskTier(string risk)
        {
            switch (NormalizeRiskTier(risk))
            {
                case 'S':
                    return Hex(FromHue(Mathf.Repeat(Palette.Hue * 0.30f - 0.045f, 1f)));
                case 'A':
                    return Hex(Palette.Warning);
                case 'B':
                    return Accent;
                case 'C':
                    return Hex(Palette.Dim);
                default:
                    return Hex(Palette.Muted);
            }
        }

        internal static string AccentText(string text) => Colorize(text, Accent);
        internal static string DimText(string text) => Colorize(text, Dim);
        internal static string WhiteText(string text) => Colorize(text, White);
        internal static string GreyText(string text) => Colorize(text, Grey);
        internal static string ChromeText(string text) => Colorize(text, Chrome);

        internal static string Colorize(string text, string color)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;
            if (string.IsNullOrWhiteSpace(color))
                return text;

            return $"<color={color}>{text}</color>";
        }

        private static char NormalizeRiskTier(string risk)
        {
            // Only a bare tier token is a tier: "Safe" and "Unknown" must not be read
            // as S-tier just because of their first letter.
            string trimmed = (risk ?? string.Empty).Trim();
            return trimmed.Length > 0 && trimmed.Length <= 2 ? char.ToUpperInvariant(trimmed[0]) : '?';
        }

        private static Color OpaqueChrome()
        {
            Color chrome = Color.Lerp(Palette.Dim, ChromeShadow, ChromeShadowMix);
            chrome.a = 1f;
            return chrome;
        }

        private static Color FromHue(float hue)
        {
            Color color = Color.HSVToRGB(hue, 0.94f, 1f);
            color.a = 1f;
            return color;
        }

        private static string Hex(Color color) => "#" + ColorUtility.ToHtmlStringRGBA(color);
    }
}
