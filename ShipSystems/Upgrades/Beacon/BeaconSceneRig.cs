using System;
using System.Collections.Generic;
using UnityEngine;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Upgrades.Beacon
{
    /// <summary>
    /// #1560 only the vanilla roof floodlights (<c>ShipModels2b/ShipLightsPost</c>) as an
    /// <see cref="IBeaconRig"/>; other ship lights are never searched. The sweep rotates the cross-bar and both lamp heads about the
    /// vertical axis through the cross-bar; the post itself never moves (its origin is not at the pole).
    /// </summary>
    internal sealed class BeaconSceneRig : IBeaconRig
    {
        internal const string PostPath = "ShipModels2b/ShipLightsPost";

        private static bool _missingWarned;

        // The post: its active state is the vanilla "hidden in flight" switch.
        private readonly Transform _shown;
        // The shared parent of the moving transforms; null when there is nothing to move.
        private readonly Transform _parent;
        private readonly Light[] _lights;
        private readonly Transform[] _moving;
        private readonly Vector3[] _basePosition;
        private readonly Quaternion[] _baseRotation;
        private readonly Vector3 _pivot;
        private readonly Vector3 _axis;

        private BeaconSceneRig(Transform shown, Transform parent, Light[] lights, Transform[] moving, Vector3 pivot, Vector3 axis)
        {
            _shown = shown;
            _parent = parent;
            _lights = lights;
            _moving = moving;
            _pivot = pivot;
            _axis = axis;
            _basePosition = new Vector3[moving.Length];
            _baseRotation = new Quaternion[moving.Length];
            for (int i = 0; i < moving.Length; i++)
            {
                _basePosition[i] = moving[i].localPosition;
                _baseRotation[i] = moving[i].localRotation;
            }
        }

        public bool IsValid
        {
            get
            {
                if (_shown == null)
                    return false;
                if (_moving.Length > 0 && _parent == null)
                    return false;
                for (int i = 0; i < _lights.Length; i++)
                {
                    if (_lights[i] == null)
                        return false;
                }
                for (int i = 0; i < _moving.Length; i++)
                {
                    if (_moving[i] == null)
                        return false;
                }
                return true;
            }
        }

        public bool IsShown => _shown != null && _shown.gameObject.activeInHierarchy;

        public int LampCount => _lights.Length;

        public float GetRange(int lamp) => _lights[lamp].range;

        public float GetIntensity(int lamp) => _lights[lamp].intensity;

        public void SetLamp(int lamp, float range, float intensity)
        {
            Light light = _lights[lamp];
            if (light == null)
                return;
            light.range = range;
            light.intensity = intensity;
        }

        public void SetYaw(float degrees)
        {
            if (degrees == 0f)
            {
                for (int i = 0; i < _moving.Length; i++)
                {
                    if (_moving[i] == null)
                        continue;
                    _moving[i].localPosition = _basePosition[i];
                    _moving[i].localRotation = _baseRotation[i];
                }
                return;
            }

            Quaternion turn = Quaternion.AngleAxis(degrees, _axis);
            for (int i = 0; i < _moving.Length; i++)
            {
                if (_moving[i] == null)
                    continue;
                _moving[i].localPosition = _pivot + turn * (_basePosition[i] - _pivot);
                _moving[i].localRotation = turn * _baseRotation[i];
            }
        }

        /// <summary>The vanilla post's floodlights under <paramref name="shipRoot"/>; null (after one warning) if the post or lamps are missing.</summary>
        internal static BeaconSceneRig TryResolve(Transform shipRoot)
        {
            if (shipRoot == null)
                return null;

            BeaconSceneRig rig = ResolveFromPost(shipRoot);
            if (rig == null && !_missingWarned)
            {
                _missingWarned = true;
                ModuleLog.ShipSystems.LogWarning($"[ShipSystems.Beacon] No roof floodlights under {shipRoot.name}; Brighter Floodlights has no visible effect.");
            }
            return rig;
        }

        private static BeaconSceneRig ResolveFromPost(Transform shipRoot)
        {
            Transform post = shipRoot.Find(PostPath);
            if (post == null)
                return null;

            var lights = new List<Light>();
            var moving = new List<Transform>();
            for (int i = 0; i < post.childCount; i++)
            {
                Transform child = post.GetChild(i);
                if (!child.name.StartsWith(BeaconRules.LampPrefix, StringComparison.Ordinal))
                    continue;
                Light light = child.GetComponentInChildren<Light>(true);
                if (light == null)
                    continue;
                lights.Add(light);
                moving.Add(child);
            }
            if (lights.Count == 0)
                return null;

            Transform crossBar = post.Find(BeaconRules.CrossBarName);
            if (crossBar != null)
                moving.Add(crossBar);

            Vector3 pivot = crossBar != null ? crossBar.localPosition : AveragePosition(moving);
            return Build(shipRoot, post, post, lights, moving, pivot);
        }

        private static BeaconSceneRig Build(Transform shipRoot, Transform shown, Transform parent, List<Light> lights, List<Transform> moving, Vector3 pivot)
        {
            Vector3 axis = parent != null ? parent.InverseTransformDirection(shipRoot.up).normalized : Vector3.up;
            return new BeaconSceneRig(shown, parent, lights.ToArray(), moving.ToArray(), pivot, axis);
        }

        private static Vector3 AveragePosition(List<Transform> transforms)
        {
            if (transforms.Count == 0)
                return Vector3.zero;
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < transforms.Count; i++)
                sum += transforms[i].localPosition;
            return sum / transforms.Count;
        }
    }
}
