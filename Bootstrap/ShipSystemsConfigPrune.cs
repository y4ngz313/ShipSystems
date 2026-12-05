using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using Y4NGZCompany.ShipSystems;
using Y4NGZCore.Configuration;

namespace Y4NGZCompany.Bootstrap
{
    /// <summary>
    /// Removes the settings Ship Systems no longer binds from its own config file before the
    /// first <c>Bind</c>. It names only those keys: every other entry, the generated
    /// <c>Fuel Moon Prices</c> and <c>Fuel Constellations</c> entries included, is written back
    /// with its value text unchanged. A file that holds none of them is not rewritten, so the
    /// pass needs no schema stamp: it runs at every launch and acts only while a removed key is
    /// in the file.
    /// </summary>
    internal static class ShipSystemsConfigPrune
    {
        private static readonly ConfigDefinition[] RemovedSettings =
        {
            new ConfigDefinition("Compatibility", "Undetected Constellation Entry Fees"),
            new ConfigDefinition("Debug", "Battery Placement Dev Tool"),
        };

        // The file carries no schema stamp, which ConfigValuesFile reads as version 0. WriteAtomic
        // uses the number only to name the backup (<file>.pre-schema-v0-<UTC time>.bak).
        private const int UnstampedSchemaVersion = 0;

        private const string ConfigHeader =
            "## Ship Systems configuration. Removed settings were pruned automatically.";

        /// <summary>
        /// Prunes this plugin's config file, then reloads <paramref name="config"/> after a
        /// rewrite, so the entries BepInEx read when it created the file object cannot write the
        /// removed keys back at its first save. A failure logs one warning and startup continues
        /// on the current config.
        /// </summary>
        internal static void PruneSafely(ConfigFile config)
        {
            try
            {
                if (Prune(Path.Combine(Paths.ConfigPath, ShipSystemsPlugin.Guid + ".cfg")))
                    config.Reload();
            }
            catch (Exception ex)
            {
                // An IO exception's message commonly carries the user's absolute profile path;
                // the type is enough to diagnose.
                ShipSystemsBootstrap.Log?.LogWarning(
                    $"[ShipSystems.Config] Removing retired settings from {ShipSystemsPlugin.Guid}.cfg did not finish ({ex.GetType().Name}); "
                    + "startup continues on the current config; check that the file is writable.");
            }
        }

        /// <summary>
        /// Removes the retired settings from the file at <paramref name="configPath"/> and writes
        /// it back, keeping the old file as a backup. Returns false, leaving the file untouched,
        /// when it is missing or holds none of them. Throws on an IO failure.
        /// </summary>
        internal static bool Prune(string configPath)
        {
            Dictionary<ConfigDefinition, string> values = ConfigValuesFile.Read(configPath);
            var removed = new List<string>(RemovedSettings.Length);
            foreach (ConfigDefinition setting in RemovedSettings)
            {
                if (values.Remove(setting))
                    removed.Add(setting.Section + " / " + setting.Key);
            }

            if (removed.Count == 0)
                return false;

            string backupPath = ConfigValuesFile.WriteAtomic(configPath, values, ConfigHeader, UnstampedSchemaVersion);
            ShipSystemsBootstrap.Log?.LogInfo(
                $"[ShipSystems.Config] Removed retired settings {string.Join(", ", removed)} from {Path.GetFileName(configPath)}; "
                + $"backup: {Path.GetFileName(backupPath)}.");
            return true;
        }
    }
}
