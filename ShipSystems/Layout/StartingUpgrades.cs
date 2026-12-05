using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The host's gates for one starting upgrade (#1904): its own Enabled key, whether the
    /// upgrade's required mod is loaded, and its quota lock.
    /// </summary>
    internal readonly struct StartingUpgradeGate
    {
        public readonly bool Enabled;
        public readonly bool ModInstalled;
        public readonly bool QuotaUnlocked;

        public StartingUpgradeGate(bool enabled, bool modInstalled, bool quotaUnlocked)
        {
            Enabled = enabled;
            ModInstalled = modInstalled;
            QuotaUnlocked = quotaUnlocked;
        }
    }

    /// <summary>
    /// The host's <c>Ship Upgrades/Starting Upgrades</c> list (#1904 D4-D6): upgrades every save
    /// starts with, free. <see cref="Parse"/> reads the list; <see cref="Raise"/> raises a ledger
    /// to it at a save load and never lowers anything. A grant at load, not a purchase: it skips
    /// the orbit rule, credits and the one-level-at-a-time grant of <c>EvaluateGrant</c>.
    /// Unity-free: linked into ShipLayoutRegression.
    /// </summary>
    internal static class StartingUpgrades
    {
        // #1904 reading (a): a fired crew starts again with the list at once, not only at the
        // next save load.
        private static readonly bool ReapplyAfterFiredReset = true;

        // #1904 reading (b): a selectable upgrade (Paint Jobs) gets the listed scheme only while
        // the ship has none, so a scheme the crew picked is never repainted.
        private static readonly bool SchemeOnlyWhenUnowned = true;

        // #1904 reading (c): a quota lock does not hold back a starting upgrade.
        private static readonly bool QuotaLockBlocksStartingUpgrades = false;

        // Problems already reported this process, so a list re-read at every save load warns once.
        private static readonly HashSet<string> Reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The entries of <paramref name="configured"/>, in list order. Comma-separated; blank
        /// entries are skipped. A name matches an upgrade's enum name, config name or terminal
        /// title in any case, ignoring spaces and punctuation. A bare name is the highest level
        /// (a selectable upgrade's first scheme); <c>Name:N</c> is level N, capped at the
        /// highest. An unknown name or a level that is not a whole number of 1 or more goes to
        /// <paramref name="warn"/> once per distinct entry per process and is ignored.
        /// </summary>
        internal static IReadOnlyList<RefitLevel> Parse(string configured, Action<string> warn)
        {
            if (string.IsNullOrWhiteSpace(configured))
                return Array.Empty<RefitLevel>();

            var entries = new List<RefitLevel>();
            string[] tokens = configured.Split(',');
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i].Trim();
                if (token.Length == 0)
                    continue;

                int separator = token.IndexOf(':');
                string name = separator < 0 ? token : token.Substring(0, separator);
                if (!TryResolve(name, out ShipUpgradeDefinition definition))
                {
                    ReportOnce(warn, "unknown:" + token, "Starting Upgrades: '" + token + "' is not a ship upgrade; it is ignored.");
                    continue;
                }

                int level;
                if (separator < 0)
                {
                    level = definition.SelectableLevels ? 1 : definition.MaxLevel;
                }
                else if (int.TryParse(token.Substring(separator + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int requested)
                    && requested >= 1)
                {
                    level = Math.Min(requested, definition.MaxLevel);
                }
                else
                {
                    ReportOnce(warn, "malformed:" + token, "Starting Upgrades: '" + token + "' needs a whole level of 1 or more after the colon; it is ignored.");
                    continue;
                }

                entries.Add(new RefitLevel(definition.Id, level));
            }

            return entries;
        }

        /// <summary>
        /// Raises <paramref name="ledger"/> to every entry whose gate passes: a sequential
        /// upgrade only when the entry is above its current level, a selectable one only while
        /// it is unowned. Never lowers a level. A disabled upgrade or one whose required mod is
        /// missing is skipped, reported once to <paramref name="info"/>; the quota lock is
        /// ignored. True when the ledger changed.
        /// </summary>
        internal static bool Raise(
            RefitLedger ledger,
            IReadOnlyList<RefitLevel> entries,
            Func<ShipUpgradeId, StartingUpgradeGate> gateOf,
            Action<string> info)
        {
            bool changed = false;
            for (int i = 0; i < entries.Count; i++)
            {
                RefitLevel entry = entries[i];
                if (!ShipUpgradeCatalog.TryGet(entry.Id, out ShipUpgradeDefinition definition))
                    continue;

                StartingUpgradeGate gate = gateOf(entry.Id);
                if (!gate.Enabled)
                {
                    ReportOnce(info, "disabled:" + (int)entry.Id, "Starting Upgrades: " + definition.ConfigName + " is turned off on this host; it is skipped.");
                    continue;
                }

                if (!gate.ModInstalled)
                {
                    ReportOnce(info, "mod:" + (int)entry.Id, "Starting Upgrades: " + definition.ConfigName + " needs " + (definition.RequiredModName ?? "a mod") + ", which is not installed; it is skipped.");
                    continue;
                }

                if (QuotaLockBlocksStartingUpgrades && !gate.QuotaUnlocked)
                {
                    ReportOnce(info, "locked:" + (int)entry.Id, "Starting Upgrades: " + definition.ConfigName + " is still quota-locked; it is skipped.");
                    continue;
                }

                int current = ledger.LevelOf(entry.Id);
                bool raise = definition.SelectableLevels
                    ? current == 0 || (!SchemeOnlyWhenUnowned && entry.Level != current)
                    : entry.Level > current;
                if (raise && ledger.SetLevel(entry.Id, entry.Level))
                    changed = true;
            }

            return changed;
        }

        /// <summary>
        /// The fired reset: <paramref name="ledger"/> loses every level, then takes the starting
        /// list again, so the crew starts over with it at once.
        /// </summary>
        internal static void ResetLedgerForFiredCrew(
            RefitLedger ledger,
            IReadOnlyList<RefitLevel> entries,
            Func<ShipUpgradeId, StartingUpgradeGate> gateOf,
            Action<string> info)
        {
            ledger.Clear();
            if (ReapplyAfterFiredReset)
                Raise(ledger, entries, gateOf, info);
        }

        /// <summary>Test seam: forgets every problem already reported, so the next one reports again.</summary>
        internal static void ResetReportedForTests()
        {
            Reported.Clear();
        }

        private static bool TryResolve(string name, out ShipUpgradeDefinition definition)
        {
            string key = NameKey(name);
            if (key.Length > 0)
            {
                IReadOnlyList<ShipUpgradeDefinition> all = ShipUpgradeCatalog.All;
                for (int i = 0; i < all.Count; i++)
                {
                    ShipUpgradeDefinition candidate = all[i];
                    // GetName is null for an id with no enum member, so a number never matches.
                    if (key == NameKey(Enum.GetName(typeof(ShipUpgradeId), candidate.Id))
                        || key == NameKey(candidate.ConfigName)
                        || key == NameKey(candidate.Title))
                    {
                        definition = candidate;
                        return true;
                    }
                }
            }

            definition = null;
            return false;
        }

        // Letters and digits only, lower case: "2-STORY SHIP" and "Two-Story Ship" become
        // "2storyship" and "twostoryship".
        private static string NameKey(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            var key = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c))
                    key.Append(char.ToLowerInvariant(c));
            }

            return key.ToString();
        }

        private static void ReportOnce(Action<string> log, string key, string message)
        {
            if (!Reported.Add(key))
                return;

            log?.Invoke(message);
        }
    }
}
