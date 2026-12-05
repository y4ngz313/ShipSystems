using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 one TURRET gun's mount; #1760 W14-D on its wall: a bare transform at the <see cref="TurretWallMount"/> pose of
    /// its side for the layout, turned by the pose's yaw. It is parented to the ship root, so it rides the hull of every
    /// layout and stays active in flight; each peer mounts on its own applied layout (<c>RefitEffectContext.LayoutType</c>).
    /// </summary>
    internal sealed class TurretSceneRig : ITurretMountRig
    {
        internal const string PortMountName = "Y4NGZ_ShipTurretMount_Port";
        internal const string StarboardMountName = "Y4NGZ_ShipTurretMount_Starboard";

        private readonly GameObject _mount;

        private TurretSceneRig(GameObject mount)
        {
            _mount = mount;
        }

        /// <summary>The gun's parent: on its wall, the ship's rotation turned by the mount yaw, unit world scale.</summary>
        internal Transform Mount => _mount != null ? _mount.transform : null;

        public bool IsAlive => _mount != null;

        public void Destroy()
        {
            if (_mount != null)
                UnityEngine.Object.Destroy(_mount);
        }

        internal static string MountName(TurretSide side)
        {
            return side == TurretSide.Starboard ? StarboardMountName : PortMountName;
        }

        /// <summary>A new mount for <paramref name="side"/> on the wall of <paramref name="shipRoot"/> for <paramref name="layout"/>; null without a ship.</summary>
        internal static TurretSceneRig TryResolve(Transform shipRoot, ShipLayoutType layout, TurretSide side)
        {
            if (shipRoot == null)
                return null;

            TurretWallPose pose = TurretWallMount.Get(side, layout);
            var mount = new GameObject(MountName(side));
            Transform mountTransform = mount.transform;
            mountTransform.SetParent(shipRoot, worldPositionStays: false);
            mountTransform.localPosition = new Vector3(pose.X, pose.Y, pose.Z);
            // Mount yaw 0 looks along the ship's +Z (port); the starboard mount is turned 180 to look out of its wall.
            mountTransform.localRotation = Quaternion.Euler(0f, pose.YawDeg, 0f);
            mountTransform.localScale = InverseScale(shipRoot.lossyScale);

            ModuleLog.ShipSystems.LogInfo(
                $"[ShipSystems.Turret] Mount resolved: gun={TurretSides.Tag(side)} layout={layout} "
                + $"shipLocal=({pose.X:0.###}, {pose.Y:0.###}, {pose.Z:0.###}) yaw={pose.YawDeg:0.#}.");
            return new TurretSceneRig(mount);
        }

        private static Vector3 InverseScale(Vector3 scale)
        {
            return new Vector3(Inverse(scale.x), Inverse(scale.y), Inverse(scale.z));
        }

        private static float Inverse(float value)
        {
            return Mathf.Abs(value) > 1e-4f ? 1f / value : 1f;
        }
    }
}
