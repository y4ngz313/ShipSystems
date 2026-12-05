using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Upgrades.Beacon
{
    /// <summary>#1560 LateUpdate driver: runs after the ship Animator, so the sweep is the last write of the frame.</summary>
    internal sealed class BeaconPresentationTick : MonoBehaviour
    {
        internal BeaconEffect Effect;

        private void LateUpdate()
        {
            Effect?.Refresh(Time.deltaTime);
        }
    }
}
