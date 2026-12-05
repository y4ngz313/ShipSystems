using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx;

using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal static class ConstellationUnlockRules
    {
        private sealed class Rule
        {
            internal string DisplayName;
            internal bool Enabled;
            internal int RequiredQuotaCount;
        }

        private static readonly Regex SectionPattern = new Regex(
            @"^\[Constellation:\s*(.+?)\]\s*$",
            RegexOptions.Compiled);

        private static Dictionary<string, Rule> _cachedRules;
        private static DateTime _cachedWriteTimeUtc;

        internal static bool IsUnlocked(string constellationName)
        {
            if (string.IsNullOrWhiteSpace(constellationName))
                return false;

            if (Y4NGZCore.Modules.Quota.QuotaUnlockGates.TryGetUnlockQuota(
                    Y4NGZCore.Modules.Quota.QuotaUnlockCategories.Constellation,
                    constellationName,
                    out int companyQuota))
            {
                int completed = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
                return completed >= companyQuota;
            }

            var rules = Load();
            if (!rules.TryGetValue(MoonCatalogueGrouping.NormalizeKey(constellationName), out Rule rule))
                return true;

            if (!rule.Enabled || rule.RequiredQuotaCount <= 0)
                return true;

            int quota = TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0;
            return quota >= rule.RequiredQuotaCount;
        }

        internal static HashSet<string> ComputeUnlockedAtQuota(int quota)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in Load())
            {
                Rule rule = pair.Value;
                if (rule.Enabled && rule.RequiredQuotaCount > 0 && quota >= rule.RequiredQuotaCount)
                    result.Add(string.IsNullOrWhiteSpace(rule.DisplayName) ? pair.Key : rule.DisplayName);
            }
            return result;
        }

        private static Dictionary<string, Rule> Load()
        {
            string path = Path.Combine(Paths.ConfigPath, "LethalMoonUnlocks - Constellations.cfg");
            DateTime writeTime = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (_cachedRules != null && writeTime == _cachedWriteTimeUtc)
                return _cachedRules;

            var result = new Dictionary<string, Rule>();
            try
            {
                if (!File.Exists(path))
                {
                    _cachedRules = result;
                    _cachedWriteTimeUtc = writeTime;
                    return result;
                }

                string currentName = null;
                bool currentEnabled = false;
                int currentQuota = 0;

                foreach (string rawLine in File.ReadAllLines(path))
                {
                    string line = rawLine.Trim();
                    Match section = SectionPattern.Match(line);
                    if (section.Success)
                    {
                        Flush(result, currentName, currentEnabled, currentQuota);
                        currentName = section.Groups[1].Value.Trim();
                        currentEnabled = false;
                        currentQuota = 0;
                        continue;
                    }

                    if (currentName == null || line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                        continue;

                    int equals = line.IndexOf('=');
                    if (equals < 0)
                        continue;

                    string key = line.Substring(0, equals).Trim();
                    string value = line.Substring(equals + 1).Trim();

                    if (key.Equals("Enabled", StringComparison.OrdinalIgnoreCase))
                        bool.TryParse(value, out currentEnabled);
                    else if (key.Equals("RequiredQuotaCount", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(value, out currentQuota);
                }

                Flush(result, currentName, currentEnabled, currentQuota);
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"Failed to read constellation unlock rules: {e.Message}");
            }

            _cachedRules = result;
            _cachedWriteTimeUtc = writeTime;
            return result;
        }

        private static void Flush(Dictionary<string, Rule> result, string name, bool enabled, int quota)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;

            result[MoonCatalogueGrouping.NormalizeKey(name)] = new Rule
            {
                DisplayName = name.Trim(),
                Enabled = enabled,
                RequiredQuotaCount = Math.Max(0, quota),
            };
        }
    }
}
