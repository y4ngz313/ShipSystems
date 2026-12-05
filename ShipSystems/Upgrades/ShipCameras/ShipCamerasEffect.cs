using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Assets;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Upgrades.ShipCameras.Compatibility;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.ShipCameras
{
    internal sealed class ShipCamerasEffect : IRefitEffect, IShipCameraScene
    {
        internal const string BundleFileName = "y4ngz-ship-cameras.bundle";
        internal const string PrefabAddress = "assets/y4ngz/shipsystems/cameras/shipcamera.prefab";

        private readonly ShipCameraRig _rig;
        private bool _disposed;

        public ShipUpgradeId Id => ShipUpgradeId.ShipCameras;

        internal ShipCamerasEffect()
        {
            _rig = new ShipCameraRig(this);
            ShipLayoutBootstrap.Registrations.Add("ship cameras effect", Dispose);
        }

        public void Apply(int level, RefitEffectContext context)
        {
            if (_disposed)
                return;

            // HostEnabled comes from the authoritative snapshot on every peer.
            // Normalize Unity's destroyed-object null before using an opaque handle.
            Transform parent = context.ShipRoot;
            Reconcile(ShipCameraRig.EffectiveLevel(level, context.HostEnabled), parent != null ? parent : null);
        }

        private void Reconcile(int effectiveLevel, Transform parent)
        {
            (int built, int removed) = _rig.Apply(effectiveLevel, parent);
            if (removed > 0)
                ModuleLog.ShipSystems.LogInfo($"[ShipSystems.ShipCameras] Removed {removed} camera props and their held feeds.");
            if (built > 0)
                ModuleLog.ShipSystems.LogInfo($"[ShipSystems.ShipCameras] Built {built} hull camera props.");
        }

        object IShipCameraScene.CreateProp(object parent, int mountIndex)
        {
            if (!SidecarBundle.TryLoad(BundleFileName, out AssetBundle bundle)
                || !SidecarBundle.TryInstantiate(bundle, PrefabAddress, (Transform)parent, out GameObject visual))
            {
                ModuleLog.ShipSystems.LogWarning("[ShipSystems.ShipCameras] Camera prefab unavailable; no camera props or feeds will be built this session.");
                return null;
            }

            ShipCameraMounts.Mount mount = ShipCameraMounts.All[mountIndex];
            Transform root = visual.transform;
            root.localPosition = Vector(mount.LocalPosition);
            root.localRotation = Quaternion.Euler(Vector(mount.LocalEulerAngles));
            root.localScale = Vector3.one;

            Transform swivel = root.Find("Swivel");
            Transform lens = root.Find("Swivel/Lens");
            if (swivel == null || lens == null)
            {
                ModuleLog.ShipSystems.LogWarning("[ShipSystems.ShipCameras] Camera prefab has no Swivel/Lens joint; camera props and feeds are disabled this session.");
                DestroyVisual(visual);
                return null;
            }

            swivel.localRotation = Quaternion.Euler(Vector(mount.SwivelLocalEulerAngles));
            return new CameraProp(visual, lens);
        }

        bool IShipCameraScene.Register(object prop, string label)
        {
            return LethalCCTVBridge.Register(((CameraProp)prop).Lens, label);
        }

        void IShipCameraScene.Unregister(object prop)
        {
            LethalCCTVBridge.Unregister(((CameraProp)prop).Lens);
        }

        void IShipCameraScene.Destroy(object prop)
        {
            DestroyVisual(((CameraProp)prop).Visual);
        }

        private static Vector3 Vector((float X, float Y, float Z) value)
        {
            return new Vector3(value.X, value.Y, value.Z);
        }

        private static void DestroyVisual(GameObject visual)
        {
            if (visual == null)
                return;
            visual.SetActive(false);
            UnityEngine.Object.Destroy(visual);
        }

        private void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Reconcile(0, null);
        }

        private sealed class CameraProp
        {
            internal readonly GameObject Visual;
            internal readonly Transform Lens;

            internal CameraProp(GameObject visual, Transform lens)
            {
                Visual = visual;
                Lens = lens;
            }
        }
    }
}
