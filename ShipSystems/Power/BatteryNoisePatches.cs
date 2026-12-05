using System;
using HarmonyLib;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Power
{
    [HarmonyPatch]
    internal static class BatteryNoisePatches
    {
        private static bool _warnedVoiceNoise;

        /// <summary>
        /// #1560: the local player's voice noise (<c>StartOfRound.cs:2658</c>, id 75). A prefix that never
        /// skips the original, so it sees vanilla's arguments: <c>PlayAudibleNoise</c> halves its own
        /// <c>noiseRange</c> for a closed-ship noise before dispatch (<c>RoundManager.cs:3943-3946</c>), and a
        /// postfix would read that halved range. The hearing rules apply the one closed-ship halving.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(RoundManager), nameof(RoundManager.PlayAudibleNoise))]
        private static void ObserveVoiceNoise(Vector3 noisePosition, float noiseRange, float noiseLoudness,
            bool noiseIsInsideClosedShip, int noiseID)
        {
            if (noiseID != 75) return;

            try
            {
                ShipSystemsController controller = ShipSystemsController.Instance;
                if (controller != null)
                    controller.OnLocalVoiceNoise(noisePosition, noiseRange, noiseLoudness, noiseIsInsideClosedShip);
            }
            catch (Exception ex)
            {
                if (_warnedVoiceNoise) return;
                _warnedVoiceNoise = true;
                ModuleLog.ShipSystems.LogWarning($"[LGUShipSystems] Battery voice noise observation failed: {ex.Message}");
            }
        }
    }
}
