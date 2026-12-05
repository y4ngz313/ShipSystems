using GameNetcodeStuff;
using HarmonyLib;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7a2: vanilla keeps the quick menu shut for the terminal (<c>inTerminalMenu</c>, and
    /// <c>timeSinceTerminalInUse &lt; 0.25f</c> after the quit, in PlayerControllerB.OpenMenu_performed).
    /// The turret console does not set <c>inTerminalMenu</c>, and OpenMenu_performed has no
    /// special-animation check, so the local player's OpenMenu (ESC, Tab, Start) is skipped while a
    /// console is focused and for the same 0.25 s after it is quit; the console itself quits on that
    /// press.
    /// </summary>
    [HarmonyPatch]
    internal static class TurretConsoleInputPatches
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlayerControllerB), "OpenMenu_performed")]
        private static bool OpenMenuPerformedPrefix(PlayerControllerB __instance)
        {
            GameNetworkManager network = GameNetworkManager.Instance;
            if (network == null || __instance != network.localPlayerController)
                return true;

            return !TurretConsole.SuppressesQuickMenu();
        }
    }
}
