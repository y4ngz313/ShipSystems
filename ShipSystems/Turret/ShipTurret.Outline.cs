using System.Collections.Generic;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Rendering.Outlines;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Turret
{
    // Red outlines on every live enemy within the turret's reach, on the turret feed.
    // Local presentation for the local operator only: no message, no host state. Core's outline effect sits
    // on the rendering gun's camera itself (no second camera; one effect per gun) in manual-composite
    // mode and draws only the renderers set here, composited into the view right after TickLocalOperator renders
    // it. The mask is depth-tested against the scene depth HDRP leaves in the view, so only the parts the camera
    // sees get a line, never through a wall; that is also why an indoor or in-ship enemy needs no rule of its own.
    internal static partial class ShipTurret
    {
        // Scratch shared by both guns' scans; each gun's effect and scan clock live on its TurretGun.
        private static OutlineRendererSelector _outlineSelector;
        private static readonly List<Renderer> OutlineRenderers = new List<Renderer>();
        // The outline shaders did not load: warned once, and the feed stays plain for the process.
        private static bool _outlineUnavailable;
        // What the last scan line said, and the realtime before which a changed line waits.
        private static int _loggedOutlineEligible;
        private static int _loggedOutlineRenderers;
        private static OutlineCompositeStatus _loggedOutlineComposite;
        private static float _nextOutlineLogAt;
        private const float OutlineLogIntervalSeconds = 2f;

        /// <summary>
        /// Re-collects <paramref name="gun"/>'s hostile outline targets every <see cref="ShipTurretOutlineRules.ScanIntervalSeconds"/>.
        /// Called only from <see cref="TickLocalOperator"/>, before the feed renders; nothing in orbit.
        /// </summary>
        private static void ScanOutlineTargets(TurretGun gun, float now)
        {
            Camera camera = gun.Camera;
            if (camera == null)
                return;

            if (InShipPhase())
            {
                if (gun.Outline != null)
                    gun.Outline.ClearTargets();
                return;
            }

            if (now < gun.NextOutlineScanAt)
                return;
            gun.NextOutlineScanAt = now + ShipTurretOutlineRules.ScanIntervalSeconds;
            if (!EnsureOutline(gun))
                return;

            OutlineEffect outline = gun.Outline;
            bool firstScanOfView = !gun.OutlineViewScanned;
            if (firstScanOfView)
            {
                gun.OutlineViewScanned = true;
                // A new view re-takes the overlay lease if it ended under the effect; allocation-free while intact.
                outline.RefreshRenderOwnership();
            }

            outline.ClearTargets();
            RoundManager round = RoundManager.Instance;
            List<EnemyAI> enemies = round != null ? round.SpawnedEnemies : null;
            int listed = enemies != null ? enemies.Count : 0;
            int eligible = 0;
            Vector3 eye = camera.transform.position;
            int feedMask = camera.cullingMask;
            for (int i = 0; i < listed; i++)
            {
                EnemyAI enemy = enemies[i];
                if (enemy == null)
                    continue;

                GameObject root = enemy.gameObject;
                float distanceSq = (enemy.transform.position - eye).sqrMagnitude;
                if (!ShipTurretOutlineRules.IsHostileTarget(enemy.isEnemyDead, root.activeInHierarchy, distanceSq, ViewDistanceMetres))
                    continue;

                eligible++;
                _outlineSelector.Bind(root);
                _outlineSelector.Collect(camera, false, OutlineRenderers);
                for (int r = 0; r < OutlineRenderers.Count; r++)
                {
                    // Only what the feed draws; a renderer on a culled layer has no scene depth of its own.
                    Renderer renderer = OutlineRenderers[r];
                    if (ShipTurretOutlineRules.IsFeedVisibleLayer(renderer.gameObject.layer, feedMask))
                        outline.SetTarget(renderer, ShipTurretOutlineRules.HostileChannel);
                }
            }

            // Hold no enemy between scans.
            _outlineSelector.Bind(null);
            OutlineRenderers.Clear();
            LogOutlineScan(gun, now, firstScanOfView, listed, eligible, outline.TargetCount);
        }

        /// <summary>
        /// One line on each view's first scan, then whenever the eligible enemies, the renderers set
        /// or the last composite's status changed, at most every <see cref="OutlineLogIntervalSeconds"/>
        /// (realtime). lastComposite is the composite before this scan. Builds a string only when it writes.
        /// </summary>
        private static void LogOutlineScan(TurretGun gun, float now, bool firstScanOfView, int enemies, int eligible, int renderers)
        {
            OutlineCompositeStatus composite = gun.Outline.LastCompositeStatus;
            if (!firstScanOfView)
            {
                if (now < _nextOutlineLogAt)
                    return;
                if (eligible == _loggedOutlineEligible && renderers == _loggedOutlineRenderers && composite == _loggedOutlineComposite)
                    return;
            }

            _loggedOutlineEligible = eligible;
            _loggedOutlineRenderers = renderers;
            _loggedOutlineComposite = composite;
            _nextOutlineLogAt = now + OutlineLogIntervalSeconds;
            ModuleLog.ShipSystems.LogInfo(
                $"{LogPrefix}Outline scan [{TurretSides.Tag(gun.Side)}]: enemies={enemies} eligible={eligible} renderers={renderers} lastComposite={composite}");
        }

        /// <summary>Attaches the effect to <paramref name="gun"/>'s camera on first use; false while the shaders are missing.</summary>
        private static bool EnsureOutline(TurretGun gun)
        {
            if (gun.Outline != null)
                return true;
            if (_outlineUnavailable)
                return false;

            if (!OutlineRuntimeAssets.HasShaders())
            {
                _outlineUnavailable = true;
                ModuleLog.ShipSystems.LogWarning(
                    $"{LogPrefix}Outline shaders unavailable (Y4NGZCore's outline bundle missing?); the turret feed shows no enemy outlines.");
                return false;
            }

            OutlineEffect outline = OutlineEffect.AttachManualComposite(gun.Camera, ShipTurretOutlineRules.LeaseName);
            if (outline == null)
                return false;

            outline.ApplyFeedStyle();
            // Depth-tested against the scene depth HDRP leaves in the view, so never through a wall,
            // with a fixed line in view texels on the small feed.
            outline.DepthTestAgainstDisplay = true;
            outline.LineTexels = ShipTurretOutlineRules.LineTexels;
            outline.UpdateMaterialsPublicProperties();
            gun.Outline = outline;
            if (_outlineSelector == null)
                _outlineSelector = new OutlineRendererSelector();
            return true;
        }

        /// <summary>
        /// Right after <paramref name="gun"/>'s feed rendered into its view: draws the hostile outlines over it.
        /// </summary>
        private static void CompositeOutline(TurretGun gun)
        {
            if (gun.Outline != null && gun.View != null)
                gun.Outline.Composite(gun.View);
        }

        /// <summary>The gun's view is going away: no targets, and its next view scans (and logs) at once.</summary>
        private static void ReleaseOutline(TurretGun gun)
        {
            if (gun.Outline != null)
                gun.Outline.ClearTargets();
            gun.NextOutlineScanAt = 0f;
            gun.OutlineViewScanned = false;
        }

        /// <summary>The gun's camera is going away (despawn, session reset): destroys its effect.</summary>
        private static void DestroyOutline(TurretGun gun)
        {
            if (gun.Outline != null)
            {
                gun.Outline.ClearTargets();
                UnityEngine.Object.Destroy(gun.Outline);
            }

            gun.Outline = null;
            gun.NextOutlineScanAt = 0f;
            gun.OutlineViewScanned = false;
            OutlineRenderers.Clear();
        }
    }
}
