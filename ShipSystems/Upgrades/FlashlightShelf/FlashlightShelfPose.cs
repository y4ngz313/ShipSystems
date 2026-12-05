using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.FlashlightShelf
{
    internal static class FlashlightShelfPose
    {
        /// <summary>
        /// The hull face the rack hangs on (#1904): the -Z (Left) face beside the Terminal. A Wider hull that does not
        /// extend it (Right-only) keeps the Vanilla pose.
        /// </summary>
        internal const HullFace Face = HullFace.Left;

        // Elevator-local poses measured against the actual vanilla/Wider/TwoStory hull meshes.
        // The authored rack root is +X right, +Y up, +Z out from the panel; its rear face has
        // approximately 3 mm wall clearance. All four sockets lie inside each layout's ship bounds.
        // layout is the rack's fixture layout (Face's, #1904): Wider is a hull extending the -Z face.
        internal static void Apply(Transform rack, ShipLayoutType layout)
        {
            switch (layout)
            {
                case ShipLayoutType.Wider:
                    rack.localPosition = new Vector3(4.297355f, 2.35f, -10.485147f);
                    rack.localRotation = Quaternion.Euler(0f, -61.8617f, 0f);
                    break;
                case ShipLayoutType.WiderAndTwoStory:
                    rack.localPosition = new Vector3(3.401073f, 2.35f, -14.530896f);
                    rack.localRotation = Quaternion.Euler(0f, 20.9567f, 0f);
                    break;
                default: // Vanilla and TwoStory share this panel.
                    rack.localPosition = new Vector3(3.401073f, 2.35f, -9.530928f);
                    rack.localRotation = Quaternion.Euler(0f, 20.957f, 0f);
                    break;
            }
            rack.localScale = Vector3.one;
        }
    }
}
