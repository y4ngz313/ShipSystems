using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Y4NGZCompany.ShipSystems.Fuel.Economy;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    /// <summary>How much of the fuel label a Moons Plus row had room for (#883).</summary>
    internal enum MoonsPlusFuelLabelFit
    {
        Full,
        Compact,
        Omitted,
    }

    /// <summary>
    /// #883: the fuel cost appended to a TerminalStuff Moons Plus row. Pure string work; the
    /// patch supplies the terminal's own TMP measurement, so the suite can drive it offline.
    /// </summary>
    internal static class MoonsPlusFuelLabelFormatter
    {
        private const string Marker = "y4ngz.moonsplus-fuel";
        // The vanilla catalogue's pad (MoonCatalogueColumns.RenderFuel): the anchored cost ends
        // this far inside the pane, so its last glyph never reaches the margin and wraps.
        private const float EdgePad = 2f;
        private static readonly Regex OwnedLabel = new Regex(
            "<link=\"" + Marker + "\">.*?</link>", RegexOptions.Singleline | RegexOptions.CultureInvariant);

        internal static string RemoveLabel(string suffix) => OwnedLabel.Replace(suffix ?? string.Empty, string.Empty);

        /// <summary>
        /// The figure the vanilla catalogue prints after the icon: the amount, or <c>FREE</c>
        /// for an exempt (Company or blacklisted) moon.
        /// </summary>
        internal static string CostText(MoonFuelPrice price)
        {
            string body = MoonFuelCatalogueTagFormatter.FormatFuelBody(price.Cost, price.IsFuelExempt);
            return body.StartsWith("FUEL ", StringComparison.Ordinal) ? body.Substring(5) : body;
        }

        /// <summary>
        /// Appends the fuel label as the row's last span. When the row, a <paramref name="slack"/>
        /// gap and the cost fit <paramref name="width"/>, the cost is right-anchored at the pane's
        /// edge as the vanilla catalogue anchors it: <c>&lt;pos=P%&gt;&lt;space=-W&gt;</c>, where P
        /// is <paramref name="width"/> as a share of <paramref name="areaWidth"/> (the text area
        /// TMP resolves the percentage against; 100 unless a video reel narrows the pane) and W is
        /// the cost's measured width plus vanilla's edge pad. Otherwise the compact
        /// <c>"icon+cost"</c> follows the row's text inline when the row still fits
        /// <paramref name="width"/> less <paramref name="slack"/>, else the label is omitted.
        /// The row is measured as it stands, so a contract tag Contracted already appended counts.
        /// Only the owned link is ever replaced. A zero, negative or non-finite width omits the
        /// label. Never wraps a line.
        /// </summary>
        internal static string AddLabel(string prefix, string name, string suffix, string icon, string cost,
            float width, float areaWidth, float slack, Func<string, float> measure,
            out MoonsPlusFuelLabelFit fit, out float rowWidth, out float budget)
        {
            fit = MoonsPlusFuelLabelFit.Omitted;
            rowWidth = 0f;
            budget = 0f;
            suffix = RemoveLabel(suffix);
            if (string.IsNullOrEmpty(cost) || measure == null) return suffix;
            budget = Finite(width) ? width - slack : width;
            if (!Finite(width) || width <= 0f) return suffix;
            // OpenLib adds this marker only to the selected row. Budget it for every row so
            // moving the cursor cannot push a previously fitting label past the edge.
            string row = ">>> " + prefix + name + suffix;
            string body = "<color=#" + FuelPalette.GoldHex + ">" + icon + cost + "</color>";

            float labelWidth = measure(body) + EdgePad;
            float anchor = Math.Min(100f, 100f * width / areaWidth);
            rowWidth = measure(row) + labelWidth;
            if (anchor > 0f && Fits(rowWidth, budget))
            {
                fit = MoonsPlusFuelLabelFit.Full;
                return suffix + Own("<pos=" + Number(anchor) + "%><space=-" + Number(labelWidth) + ">" + body);
            }

            string compact = Own(body);
            rowWidth = measure(row + compact);
            if (Fits(rowWidth, budget))
            {
                fit = MoonsPlusFuelLabelFit.Compact;
                return suffix + compact;
            }

            return suffix;
        }

        private static string Own(string label) => "<link=\"" + Marker + "\">" + label + "</link>";
        private static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        private static bool Fits(float rowWidth, float budget) => Finite(rowWidth) && rowWidth >= 0f && rowWidth <= budget;
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
