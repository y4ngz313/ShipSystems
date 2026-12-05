using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using Y4NGZCore.Modules;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// #429, #1525 S7p: whether an upgrade's upstream mod
    /// (<see cref="ShipUpgradeDefinition.RequiredModGuid"/>) is loaded. The single answer behind
    /// the host's offers and purchase gate (<see cref="ShipCommandController"/>) and the terminal
    /// listing filter, so an upgrade declares its mod in the catalogue and nowhere else.
    /// Unity-free: linked into ShipLayoutRegression.
    /// </summary>
    internal static class RefitModPresence
    {
        // First answer per GUID stands for the session, so ask only once that plugin has
        // chainloaded: the layout mods are soft dependencies, and the upgrade gates ask in game.
        private static readonly Dictionary<string, bool> LoadedByGuid = new Dictionary<string, bool>(StringComparer.Ordinal);
        private static Func<string, bool> _probeForTests;

        /// <summary>
        /// True when <paramref name="upgrade"/> names no required mod, or its mod is loaded. An
        /// id the catalogue does not hold needs none.
        /// </summary>
        internal static bool IsRequiredModPresent(ShipUpgradeId upgrade)
        {
            return !ShipUpgradeCatalog.TryGet(upgrade, out ShipUpgradeDefinition definition)
                || string.IsNullOrEmpty(definition.RequiredModGuid)
                || IsPluginLoaded(definition.RequiredModGuid);
        }

        /// <summary>Whether the BepInEx plugin <paramref name="guid"/> is loaded. Cached per GUID; never throws.</summary>
        internal static bool IsPluginLoaded(string guid)
        {
            if (string.IsNullOrEmpty(guid))
                return false;
            if (LoadedByGuid.TryGetValue(guid, out bool loaded))
                return loaded;

            Func<string, bool> probe = _probeForTests;
            try
            {
                loaded = probe != null ? probe(guid) : ChainloaderHasPlugin(guid);
            }
            catch (Exception ex)
            {
                // Unknown reads as absent: refusing an upgrade beats selling one whose mod is missing.
                loaded = false;
                ModuleDiagnostics.WarnOnce(
                    "shipsystems.upgrades.requiredMod." + guid,
                    $"[ShipSystems] Could not read whether plugin '{guid}' is loaded; upgrades needing it stay unavailable: {ex.GetType().Name}: {ex.Message}");
            }

            LoadedByGuid[guid] = loaded;
            return loaded;
        }

        // Apart from IsPluginLoaded so a BepInEx load failure is thrown at this call, inside its catch.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ChainloaderHasPlugin(string guid)
        {
            return Chainloader.PluginInfos.ContainsKey(guid);
        }

        /// <summary>
        /// Test seam: <paramref name="isPluginLoaded"/> answers in place of the chainloader, from an
        /// empty cache, until the returned handle is disposed, which restores the previous answer.
        /// </summary>
        internal static IDisposable OverrideForTests(Func<string, bool> isPluginLoaded)
        {
            var restore = new ProbeRestore(_probeForTests);
            _probeForTests = isPluginLoaded;
            LoadedByGuid.Clear();
            return restore;
        }

        private sealed class ProbeRestore : IDisposable
        {
            private readonly Func<string, bool> _probe;
            private bool _disposed;

            internal ProbeRestore(Func<string, bool> probe)
            {
                _probe = probe;
            }

            public void Dispose()
            {
                // A second Dispose must not undo an override taken after the first.
                if (_disposed)
                    return;

                _disposed = true;
                _probeForTests = _probe;
                LoadedByGuid.Clear();
            }
        }
    }
}
