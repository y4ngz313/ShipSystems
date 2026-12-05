using System;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Assets;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.FuelEfficiency
{
    internal sealed class FuelEfficiencyEffect : IRefitEffect, IFuelCostModifier
    {
        internal const string BundleFileName = "y4ngz-ship-fuel-efficiency.bundle";
        internal const string PrefabAddress = "assets/y4ngz/shipsystems/fuel-efficiency/auxtank.prefab";

        // Measured against the vanilla HangarShip/ShipHull +Z panel. The prefab root is
        // rear-bottom, +Y up and +Z out; brackets stand 15 mm clear of the hull.
        internal static readonly Vector3 MountPosition = new Vector3(2.99510f, 1.0f, -3.29513f);
        internal static readonly Vector3 MountEuler = new Vector3(0f, -19.06749f, 0f);

        private static FuelEfficiencyEffect _instance;
        private ShipSystemsController _controller;
        private GameObject _visual;
        private Transform _visualParent;
        private Transform _gauge;
        private int _visualLevel;
        private int _effectiveLevel;
        private int _cut;
        private bool _visualUnavailable;
        private bool _disposed;

        public ShipUpgradeId Id => ShipUpgradeId.FuelEfficiency;

        internal FuelEfficiencyEffect()
        {
            _instance = this;
            ShipLayoutBootstrap.Registrations.Add("fuel efficiency effect", Dispose);
        }

        public void Apply(int level, RefitEffectContext context)
        {
            if (_disposed)
                return;

            _effectiveLevel = context.HostEnabled
                ? Math.Max(0, Math.Min(FuelEfficiencyRules.MaxLevel, level))
                : 0;
            ReconcileModifier(ShipSystemsController.Instance, _effectiveLevel);
            ReconcileVisual(context.ShipRoot, _effectiveLevel);
        }

        public void ModifyFuelCosts(ref float entryCost, ref float moonCost)
        {
            entryCost = FuelEfficiencyRules.ApplyCut(entryCost, _cut);
            moonCost = FuelEfficiencyRules.ApplyCut(moonCost, _cut);
        }

        internal static void PrepareForQuote(ShipSystemsController controller)
        {
            FuelEfficiencyEffect effect = _instance;
            if (effect == null || effect._disposed)
                return;

            // Preserve the framework's effective level, including the zero pass before a
            // layout rebuild. Reading the owned ledger here would resurrect a removed effect.
            effect.ReconcileModifier(controller, effect._effectiveLevel);
        }

        private void ReconcileModifier(ShipSystemsController controller, int level)
        {
            if (_controller != null && (_controller != controller || level <= 0))
                RemoveModifier();

            if (controller == null || level <= 0)
            {
                _cut = 0;
                return;
            }

            _controller = controller;
            _cut = FuelEfficiencyRules.CutForLevel(level);
            controller.FuelCostModifier = this;
        }

        private void RemoveModifier()
        {
            if (_controller != null && ReferenceEquals(_controller.FuelCostModifier, this))
                _controller.FuelCostModifier = null;
            _controller = null;
            _cut = 0;
        }

        private void ReconcileVisual(Transform parent, int level)
        {
            if (level <= 0 || parent == null || (_visual != null && _visualParent != parent))
                RemoveVisual();
            if (level <= 0 || parent == null || _visualUnavailable)
                return;

            if (_visual == null)
            {
                if (!SidecarBundle.TryLoad(BundleFileName, out AssetBundle bundle)
                    || !SidecarBundle.TryInstantiate(bundle, PrefabAddress, parent, out _visual))
                {
                    _visualUnavailable = true;
                    ShipSystemsBootstrap.Log?.LogWarning("[ShipSystems.FuelEfficiency] Auxiliary tank prefab unavailable; fuel reduction remains active.");
                    return;
                }

                _visualParent = parent;
                Transform root = _visual.transform;
                root.localPosition = MountPosition;
                root.localRotation = Quaternion.Euler(MountEuler);
                root.localScale = Vector3.one;
                _gauge = root.Find("GaugeFill");
                _visualLevel = 0;
                if (_gauge == null)
                    ShipSystemsBootstrap.Log?.LogWarning("[ShipSystems.FuelEfficiency] Auxiliary tank prefab has no GaugeFill child.");
            }

            if (_gauge != null && _visualLevel != level)
            {
                Vector3 scale = _gauge.localScale;
                scale.y = level / (float)FuelEfficiencyRules.MaxLevel;
                _gauge.localScale = scale;
            }
            _visualLevel = level;
        }

        private void RemoveVisual()
        {
            if (_visual != null)
            {
                _visual.SetActive(false);
                UnityEngine.Object.Destroy(_visual);
            }
            _visual = null;
            _visualParent = null;
            _gauge = null;
            _visualLevel = 0;
        }

        private void Dispose()
        {
            _disposed = true;
            _effectiveLevel = 0;
            RemoveModifier();
            RemoveVisual();
            if (ReferenceEquals(_instance, this))
                _instance = null;
        }
    }
}
