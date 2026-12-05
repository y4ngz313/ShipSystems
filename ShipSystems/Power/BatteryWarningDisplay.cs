using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using Y4NGZCompany.Core.Compat;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.Rendering;
using Y4NGZCore.Modules.Monitor;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal sealed class BatteryWarningDisplay
    {
        private const int RenderWidth = 512, RenderHeight = 256;
        private const string Owner = "Y4NGZShipSystems:BatteryWarning";
        private readonly List<MonitorLease> _leases = new List<MonitorLease>();
        private readonly List<GeneralImprovementsMonitorPropertyBlock> _screens = new List<GeneralImprovementsMonitorPropertyBlock>();
        private readonly int _ownerToken = GeneralImprovementsMonitorPropertyBlock.NextOwnerToken();
        private readonly OffscreenTextRig _rig = new OffscreenTextRig("BatteryWarning", OffscreenRigSlot.BatteryWarning, RenderWidth, RenderHeight);
        private float _until, _nextBind;
        private string _message;

        internal void Pulse(bool critical)
        {
            _until = Time.unscaledTime + 1.5f;
            _message = critical ? "WARNING\n<size=55%>BATTERY CRITICAL</size>" : "WARNING\n<size=55%>BATTERY UNDER ATTACK</size>";
            EnsureRig();
            if (_rig.Text.text != _message) { _rig.Text.text = _message; _rig.Render(); }
            if (_leases.Count == 0)
            {
                // Claim every overlapping logical surface so the old owner releases before
                // we snapshot. Surface registrations belong to the arbiter, not this pulse.
                foreach (string surface in MonitorSurfaces.All)
                {
                    if (!MonitorArbiter.IsSurfaceRegistered(surface)) MonitorArbiter.RegisterSurface(surface, new SurfaceBinding(surface));
                    var lease = MonitorArbiter.Acquire(new MonitorLeaseRequest(Owner, surface, MonitorPriority.Safety,
                        reason: "battery attack warning", displaced: ReleaseScreens), out var outcome);
                    if (lease != null) _leases.Add(lease);
                }
            }
            Tick(false);
        }

        internal void Tick(bool powerFailed)
        {
            if (_leases.Count == 0) return;
            if (powerFailed || Time.unscaledTime >= _until) { Stop(); return; }
            foreach (var lease in _leases) if (!lease.IsActive) { ReleaseScreens(); return; }
            if (Time.unscaledTime >= _nextBind)
            {
                _nextBind = Time.unscaledTime + .25f;
                var found = new List<(MeshRenderer renderer, int index)>();
                if (GeneralImprovementsMonitors.BetterMonitorsActive)
                {
                    found.AddRange(GeneralImprovementsMonitors.EnumerateAllSurfaces());
                }
                else if (StartOfRound.Instance?.elevatorTransform != null)
                {
                    foreach (var renderer in StartOfRound.Instance.elevatorTransform.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                        bool wall = false;
                        for (Transform t = renderer.transform; t != null; t = t.parent)
                            if (t.name.IndexOf("Monitor", StringComparison.OrdinalIgnoreCase) >= 0) { wall = true; break; }
                        if (!wall) continue;
                        var materials = renderer.sharedMaterials;
                        for (int i = 0; i < materials.Length; i++)
                            if (materials[i] != null && (materials[i].mainTexture is RenderTexture
                                || materials[i].name.IndexOf("Screen", StringComparison.OrdinalIgnoreCase) >= 0)) found.Add((renderer,i));
                    }
                }
                bool changed = found.Count != _screens.Count;
                for (int i = 0; !changed && i < found.Count; i++) changed |= _screens[i].Renderer != found[i].renderer || _screens[i].MaterialIndex != found[i].index;
                if (changed)
                {
                    ReleaseScreens();
                    foreach (var screen in found) _screens.Add(new GeneralImprovementsMonitorPropertyBlock(screen.renderer,screen.index,_ownerToken));
                }
            }
            foreach (var screen in _screens) screen.Apply(_rig.Texture, Vector2.one, Vector2.zero);
        }

        private void ReleaseScreens() { foreach (var screen in _screens) screen.Release(); _screens.Clear(); }
        internal void Stop()
        {
            ReleaseScreens();
            foreach (var lease in _leases) MonitorArbiter.Release(lease);
            _leases.Clear(); _until = 0; _nextBind = 0;
        }
        internal void Destroy() { Stop(); _rig.Destroy(); }

        // Its own parking slot keeps this rig's manual renders apart from the fuel rig's.
        private void EnsureRig()
        {
            if (_rig.IsBuilt)
                return;

            _rig.Destroy();

            FuelMonitorHost.Style style = FuelMonitorHost.ResolveStyle(null);
            if (!_rig.Build(style.Font, style.Sprites, new Color(.025f,.015f,.008f,1f), new Color(1f,.55f,.12f,1f), TextAlignmentOptions.Center))
                throw new InvalidOperationException("Battery warning RenderTexture.Create() failed.");
        }

        private sealed class SurfaceBinding : IMonitorSurfaceBinding
        {
            private readonly string _surface;
            internal SurfaceBinding(string surface) { _surface = surface; }
            public bool IsAvailable => StartOfRound.Instance?.elevatorTransform != null;
            public MonitorSurfaceInfo Info => new MonitorSurfaceInfo(_surface, MonitorSurfaceBacking.Vanilla, detail: "ship monitor warning");
            public object CaptureSnapshot() => null;
            public void RestoreSnapshot(object snapshot) { }
            public void Apply(MonitorLease lease) { }
        }
    }
}
