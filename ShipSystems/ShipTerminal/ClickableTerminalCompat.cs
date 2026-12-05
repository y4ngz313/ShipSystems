using BepInEx.Bootstrap;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// #1904 S7: whether Davesco's ClickableTerminal is loaded in this profile. It draws the whole
    /// terminal itself, so while it is installed the custom terminal stays off
    /// (<see cref="ClickableTerminalRules.EffectiveCustomTerminal"/>) and the ship upgrades are
    /// listed in its own store (<see cref="ClickableTerminalStoreBridge"/>).
    ///
    /// <para>Detection is by plugin GUID through the BepInEx chainloader, as
    /// <c>ConstellationsModCompat</c> does. The answer is cached on first use, which is
    /// <c>TerminalBootstrap.Initialize</c> at Awake: ShipSystems declares a soft dependency on this
    /// GUID, so ClickableTerminal is already in the plugin table by then.</para>
    /// </summary>
    internal static class ClickableTerminalCompat
    {
        internal const string PluginGuid = "dev.davesco.ClickableTerminal";

        private static bool _probed;
        private static bool _present;

        /// <summary>True only when ClickableTerminal is loaded in this profile. Computed once.</summary>
        internal static bool Installed
        {
            get
            {
                if (_probed)
                    return _present;

                _probed = true;
                try
                {
                    _present = Chainloader.PluginInfos != null
                        && Chainloader.PluginInfos.ContainsKey(PluginGuid);
                }
                catch
                {
                    // A chainloader we cannot read is not evidence that the mod is there: the
                    // custom terminal stays as configured and nothing is patched into it.
                    _present = false;
                }

                return _present;
            }
        }

        /// <summary>The installed version for log lines; "unknown" when it cannot be read.</summary>
        internal static string Version
        {
            get
            {
                try
                {
                    if (Chainloader.PluginInfos != null
                        && Chainloader.PluginInfos.TryGetValue(PluginGuid, out BepInEx.PluginInfo info)
                        && info?.Metadata?.Version != null)
                        return info.Metadata.Version.ToString();
                }
                catch
                {
                    // Only a log line reads this.
                }

                return "unknown";
            }
        }
    }
}
