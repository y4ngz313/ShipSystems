using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
namespace Y4NGZCompany.ShipSystems.Fuel
{
    [HarmonyPatch(typeof(PlayerControllerB), "GrabObjectServerRpc")]
    internal static class FuelChuteGrabPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(PlayerControllerB __instance, NetworkObjectReference grabbedObject)
        {
            if (!__instance.IsServer || !grabbedObject.TryGet(out var net)) return true;
            var transfer=net.GetComponent<FuelChuteTransfer>();
            if(transfer==null || !transfer.InProgress)return true;
            // Vanilla's RPC checks only heldByPlayerOnServer, not grabbable. Reject
            // an in-flight grab request normally rather than racing item disposal.
            __instance.GrabObjectClientRpc(false, grabbedObject);
            return false;
        }
    }
}
