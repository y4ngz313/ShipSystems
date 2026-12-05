using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Upgrades.SurgeGuard
{
    /// <summary>#1760 S3 LateUpdate driver outside damage handling: keeps the arc warm and serves a cold Play.</summary>
    internal sealed class SurgeGuardPresentationTick : MonoBehaviour
    {
        private void LateUpdate()
        {
            SurgeGuardArc.Tick(Time.unscaledTime);
        }
    }
}
