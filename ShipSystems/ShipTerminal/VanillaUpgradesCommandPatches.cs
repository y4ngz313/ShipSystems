using System.Collections.Generic;
using HarmonyLib;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// Registers the vanilla-terminal upgrade words on every terminal start. Last, so
    /// keywords other mods add in their own Start postfixes are seen first and keep their word.
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "Start")]
    internal static class VanillaUpgradesStartPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Terminal __instance)
            => VanillaUpgradesCommand.Register(__instance, VanillaUpgradesGameHost.Instance);
    }

    /// <summary><c>buy &lt;upgrade&gt;</c> by its full name, and custom-terminal routing.</summary>
    [HarmonyPatch(typeof(Terminal), "ParsePlayerSentence")]
    internal static class VanillaUpgradesParsePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Terminal __instance, ref TerminalNode __result)
            => VanillaUpgradesCommand.OnParsed(__instance, ref __result, VanillaUpgradesGameHost.Instance);
    }

    /// <summary>
    /// Fills the upgrade page and requests, and buys on CONFIRM by swapping in the
    /// result node. First, so every other LoadNewNode prefix sees the node that is printed.
    /// Puts the STORE rows back on the screen the load wrote, since DawnLib rebuilds the block
    /// around our TextPostProcess postfix. Last, so every other postfix has written the screen first.
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "LoadNewNode")]
    internal static class VanillaUpgradesLoadPatch
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Terminal __instance, ref TerminalNode node)
            => VanillaUpgradesCommand.OnLoad(__instance, ref node, VanillaUpgradesGameHost.Instance);

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Terminal __instance, TerminalNode node)
            => VanillaUpgradesCommand.OnNodeLoaded(__instance, node, VanillaUpgradesGameHost.Instance);
    }

    /// <summary>The UPGRADES lines on vanilla's HELP and STORE pages.</summary>
    [HarmonyPatch(typeof(Terminal), "TextPostProcess")]
    internal static class VanillaUpgradesTextPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Terminal __instance, TerminalNode node, ref string __result)
            => VanillaUpgradesCommand.OnTextPostProcess(__instance, node, ref __result, VanillaUpgradesGameHost.Instance);
    }

    /// <summary>
    /// The live game behind <see cref="VanillaUpgradesCommand"/>: the controller's listing and
    /// host-authoritative purchase (through <see cref="ShipUpgradeAdapter"/>, as SHIP UPGRADES
    /// buys), the mod-presence gate and the custom terminal switch.
    /// </summary>
    internal sealed class VanillaUpgradesGameHost : IVanillaUpgradesHost
    {
        internal static readonly VanillaUpgradesGameHost Instance = new VanillaUpgradesGameHost();

        private VanillaUpgradesGameHost()
        {
        }

        public bool CustomTerminalEnabled => TerminalBootstrap.CustomPresentationEnabled;

        public bool IsServer => NetworkRole.IsServerOrNotListening();

        public bool HasHostState
        {
            get
            {
                ShipCommandController.EnsureInstance();
                ShipCommandController controller = ShipCommandController.Instance;
                return controller != null && controller.HasHostRefitState;
            }
        }

        public bool IsUpgradePresent(ShipUpgradeId id) => RefitModPresence.IsRequiredModPresent(id);

        public bool IsApplicationCommand(string command) => ExternalTerminalApps.ContainsApplication(command);

        public void ReadRows(List<ShipUpgradeRow> into) => ShipUpgradeAdapter.ReadRefits(into);

        public bool TryGetLevelPrice(ShipUpgradeId id, int level, out int price)
            => ShipUpgradeAdapter.TryGetLevelPrice(id, level, out price);

        public string Purchase(Terminal terminal, ShipUpgradeId id, int level)
            => ShipUpgradeAdapter.Purchase(terminal, id, level);
    }
}
