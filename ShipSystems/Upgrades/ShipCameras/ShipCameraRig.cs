using System;

namespace Y4NGZCompany.ShipSystems.Upgrades.ShipCameras
{
    internal interface IShipCameraScene
    {
        object CreateProp(object parent, int mountIndex);
        bool Register(object prop, string label);
        void Unregister(object prop);
        void Destroy(object prop);
    }

    // Unity-free lifecycle: create every prop before registering any feed, and
    // unregister every held feed before destroying any prop or changing parents.
    internal sealed class ShipCameraRig
    {
        private readonly IShipCameraScene _scene;
        private readonly object[] _props = new object[ShipCameraMounts.All.Length];
        private readonly bool[] _registered = new bool[ShipCameraMounts.All.Length];
        private object _parent;
        private int _propCount;
        private bool _unavailable;

        internal ShipCameraRig(IShipCameraScene scene)
        {
            _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        }

        internal static int EffectiveLevel(int level, bool hostEnabled)
        {
            return hostEnabled ? Math.Max(0, Math.Min(1, level)) : 0;
        }

        internal (int Built, int Removed) Apply(int effectiveLevel, object parent)
        {
            bool wanted = effectiveLevel >= 1 && parent != null;
            int removed = 0;
            if (!wanted || !ReferenceEquals(_parent, parent))
                removed = Remove();
            if (!wanted || _unavailable || _propCount > 0)
                return (0, removed);

            _parent = parent;
            for (int i = 0; i < _props.Length; i++)
            {
                object prop = _scene.CreateProp(parent, i);
                if (prop == null)
                {
                    // A missing bundle or malformed prefab must not be retried on
                    // every snapshot. Remove any earlier props from this build.
                    _unavailable = true;
                    return (0, removed + Remove());
                }
                _props[i] = prop;
                _propCount++;
            }

            for (int i = 0; i < _propCount; i++)
                _registered[i] = _scene.Register(_props[i], ShipCameraMounts.All[i].Label);
            return (_propCount, removed);
        }

        private int Remove()
        {
            int removed = _propCount;
            for (int i = 0; i < _propCount; i++)
            {
                if (_registered[i])
                    _scene.Unregister(_props[i]);
                _registered[i] = false;
            }
            for (int i = 0; i < _propCount; i++)
            {
                _scene.Destroy(_props[i]);
                _props[i] = null;
            }
            _propCount = 0;
            _parent = null;
            return removed;
        }
    }
}
