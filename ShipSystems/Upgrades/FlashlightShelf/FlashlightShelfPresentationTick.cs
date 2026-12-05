using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Upgrades.FlashlightShelf
{
    internal sealed class FlashlightShelfPresentationTick : MonoBehaviour
    {
        internal FlashlightShelfEffect Effect;

        private void LateUpdate()
        {
            Effect?.RefreshPresentation();
        }
    }
}
