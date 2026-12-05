using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using Y4NGZCore.Lifecycle;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The layout/refit patches: clean-load layout applies, the wider-ship lamp copies, the
    /// start-lever refit departure, and (from Core's round events) the refit reset when the
    /// crew is fired. The fuel/power <c>Patches</c> class (route authorization, terminal boot
    /// power, fuel text, battery interaction lockout) patches some of the same vanilla methods
    /// under the same Harmony owner; each class drives its own controller, so nothing runs
    /// twice. Applied whether or not fuel and battery are enabled.
    ///
    /// <para>One lever pull = refit + departure. When a layout refit is due, the
    /// host vetoes the departure, runs the refit blackout and, on success, re-runs the vanilla
    /// lever start once; on failure the lever returns un-pulled and interactable. The host
    /// veto sits on <c>StartMatchLever.StartGame</c> (a host pull and the terminal
    /// <c>lever</c> command) and on <c>StartOfRound.StartGameServerRpc</c> (a client pull):
    /// there vanilla has already chosen to start the round rather than leave a moon, its
    /// start gates can be read, and no other mod patches either method. Never on
    /// <c>StartOfRound.StartGame</c>: a veto there skips only the original, while every other
    /// mod's prefixes and postfixes on it still run (Y4NGZUI's landing cover among them),
    /// which would leave the ship loading forever.</para>
    /// </summary>
    internal static class CommandPatches
    {
        // Core's round events this class reacts to, subscribed once from ShipLayoutBootstrap.Initialize.
        // Order 500: after the fuel/power reactions (Patches, 400) and before the Flashlight Shelf's,
        // which read the level these apply.
        internal static void SubscribeRoundEvents()
        {
            RoundEvents.Subscribe(RoundEvent.ShipReadyToLand, ModuleHarmonyIds.ShipSystems, 500,
                "ShipCommandController.OnShipReadyToLand", () => ShipCommandController.Instance?.OnShipReadyToLand());
            RoundEvents.Subscribe(RoundEvent.SavedValuesReset, ModuleHarmonyIds.ShipSystems, 500,
                "ShipCommandController.OnSavedGameValuesReset", OnSavedGameValuesReset);
        }

        [HarmonyPatch(typeof(StartOfRound), "Awake")]
        [HarmonyPostfix]
        private static void OnStartOfRoundAwake(StartOfRound __instance)
        {
            ShipCommandController.Instance?.ApplyOwnedLayoutAtAwake(__instance);
        }

        [HarmonyPatch(typeof(StartOfRound), "Start")]
        [HarmonyPostfix]
        private static void OnStartOfRoundStart(StartOfRound __instance)
        {
            ShipCommandController.Instance?.ApplyOwnedLayoutAtStart(__instance);
        }

        // Host pull and the terminal `lever` command: LeverAnimation pulled the lever, then
        // PullLever chose StartGame rather than EndGame (StartMatchLever.cs:198-208). First, so
        // the veto stands before any later prefix.
        [HarmonyPatch(typeof(StartMatchLever), nameof(StartMatchLever.StartGame))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool OnLeverStartGame(StartMatchLever __instance)
        {
            // A client lever only sends StartGameServerRpc; the host decides there.
            if (!NetworkRole.IsServerOrNotListening())
                return true;

            StartOfRound sor = __instance != null ? __instance.playersManager : null;
            if (sor == null)
                return true;

            // The gates StartMatchLever.StartGame checks before it calls StartOfRound.StartGame
            // (StartMatchLever.cs:213-238). Vanilla dereferences RoundManager and the loaded
            // list without a check, so a missing one is a start vanilla would not make.
            RoundManager roundManager = RoundManager.Instance;
            bool vanillaWouldStart = RefitDepartureRules.HostLeverWouldStart(
                travellingToNewLevel: sor.travellingToNewLevel,
                inShipPhase: sor.inShipPhase,
                beganLoadingNewLevel: sor.beganLoadingNewLevel,
                extraScenesLoaded: SceneManager.sceneCount > 1,
                dungeonGenerating: roundManager == null || roundManager.dungeonIsGenerating,
                enoughPlayers: !(sor.connectedPlayersAmount + 1 <= 1 && !__instance.singlePlayerEnabled),
                allPlayersLoaded: sor.fullyLoadedPlayers != null
                    && sor.fullyLoadedPlayers.Count >= sor.connectedPlayersAmount + 1);
            return AllowShipStart(sor, vanillaWouldStart);
        }

        [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.StartGameServerRpc))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool OnStartGameServerRpc(StartOfRound __instance)
        {
            // On a client this prefix runs on the RPC *send* path. Vetoing there would
            // swallow the lever pull locally and let the host proceed without it, so a
            // client only reports a refit already running and always forwards the request;
            // the host arbitrates in its own StartGameServerRpc/StartMatchLever.StartGame prefix.
            if (!NetworkRole.IsServerOrNotListening())
            {
                ReportReplicatedShipStartHold();
                return true;
            }

            if (__instance == null)
                return true;

            // The gate StartGameServerRpc checks before it calls StartGame (StartOfRound.cs:2761).
            bool vanillaWouldStart = RefitDepartureRules.ServerRpcWouldStart(
                allPlayersLoaded: __instance.fullyLoadedPlayers != null
                    && __instance.fullyLoadedPlayers.Count >= __instance.connectedPlayersAmount + 1,
                travellingToNewLevel: __instance.travellingToNewLevel);
            return AllowShipStart(__instance, vanillaWouldStart);
        }

        // Every machine: vanilla's cancel returns the lever un-pulled but never enables it again
        // (StartMatchLever.cs:279-284). After a refit hold the controller restores it.
        [HarmonyPatch(typeof(StartMatchLever), "CancelStartGame")]
        [HarmonyPostfix]
        private static void OnLeverCancelStartGame(StartMatchLever __instance)
        {
            ShipCommandController.Instance?.OnLeverStartCancelled(__instance);
        }

        [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.Disconnect))]
        [HarmonyPostfix]
        private static void OnDisconnect()
        {
            // Layout session state only; Core releases every monitor lease on
            // RoundEvent.Disconnected, after this postfix.
            ShipCommandController.Instance?.OnDisconnected();
        }

        // Hosting peer only: vanilla calls ResetSavedGameValues only from StartOfRound.playersFiredGameOver,
        // on the server, before ResetShip. Owned refits reset with the rest of the save, to the host's
        // Starting Upgrades.
        private static void OnSavedGameValuesReset()
        {
            if (!NetworkRole.IsServerOrNotListening())
                return;

            GetController()?.OnSavedGameValuesReset();
        }

        [HarmonyPatch(typeof(ShipLights), nameof(ShipLights.SetShipLightsClientRpc))]
        [HarmonyPatch(typeof(ShipLights), nameof(ShipLights.ToggleShipLightsOnLocalClientOnly))]
        [HarmonyPostfix]
        private static void OnShipLightsToggled(ref bool ___areLightsOn)
        {
            // Toggle copied wider-ship lamps alongside vanilla lamps.
            // Adapted from WiderShipMod LightPatches.cs.
            Transform lightsRoot = GameObject.Find("Environment/HangarShip/ShipElectricLights")?.transform;
            if (lightsRoot == null) return;

            Material[] mats = ShipLayoutManager.CachedLampMaterials;
            Material onMat = ShipLayoutManager.CachedBulbOnMat;
            Material offMat = ShipLayoutManager.CachedBulbOffMat;

            if (mats != null && mats.Length > 0 && onMat != null && offMat != null)
            {
                mats[0] = ___areLightsOn ? onMat : offMat;
                if (mats.Length > 3) mats[3] = ___areLightsOn ? onMat : offMat;
            }

            foreach (Transform child in lightsRoot)
            {
                // Skip lights that were intentionally disabled by the layout fixer
                // — wider-ship side copies, 2Story cloned lights, and hidden-by-position lights.
                string goName = child.name;
                if (goName.EndsWith("_left") || goName.EndsWith("_right") ||
                    child.position.y > 500f)
                {
                    continue;
                }

                Light light = child.GetComponent<Light>();
                if (light != null)
                {
                    light.enabled = ___areLightsOn;
                    continue;
                }

                MeshRenderer mr = child.GetComponent<MeshRenderer>();
                if (mr != null && mats != null)
                {
                    mr.materials = mats;
                }
            }
        }

        // Host: true lets vanilla start the round. A due refit begins and holds the departure
        // (its own tip shows); a pull while one runs is refused with the in-progress warning.
        private static bool AllowShipStart(StartOfRound sor, bool vanillaWouldStart)
        {
            ShipCommandController controller = GetController();
            if (controller == null)
                return true;

            LeverStartDecision decision = controller.DecideShipStart(sor, vanillaWouldStart);
            if (decision == LeverStartDecision.HoldActive)
                HUDManager.Instance?.DisplayTip("SHIP REFIT", controller.GetShipLockReason(), isWarning: true);
            return decision == LeverStartDecision.Proceed;
        }

        private static void ReportReplicatedShipStartHold()
        {
            ShipCommandController controller = GetController();
            if (controller == null || !controller.HasReplicatedShipStartHold())
                return;

            HUDManager.Instance?.DisplayTip("SHIP REFIT", controller.GetShipLockReason(), isWarning: true);
        }

        private static ShipCommandController GetController()
        {
            ShipCommandController.EnsureInstance();
            return ShipCommandController.Instance;
        }
    }
}
