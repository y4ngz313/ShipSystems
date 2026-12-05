using System;
using System.IO;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal static partial class ShipLayoutManager
    {
        internal static void Initialize()
        {
            if (_bundlesLoaded) return;

            // Borrow the bundle the real mod already loaded when it is installed; leave the
            // slot null otherwise so HasRequiredBundlesForLayout fails soft and the
            // corresponding upgrade stays gated.
            //
            // The latch only closes once every installed mod's bundle has actually been
            // borrowed. A null borrow is transient - the other mod may not have loaded its
            // bundle yet - and latching on it would cache the null forever, which on a
            // machine that HAS the mod would turn a one-frame race into a permanent failure.
            bool allBorrowsResolved = true;

            if (ShipLayoutModIntegration.WiderShipInstalled)
            {
                if (_widerBundle == null)
                    _widerBundle = ShipLayoutModIntegration.GetWiderBundle();
                if (_widerBundle == null)
                    allBorrowsResolved = false;
            }
            else if (!_loggedWiderNotInstalled)
            {
                _loggedWiderNotInstalled = true;
                ShipLayoutBootstrap.Log?.LogInfo("[ShipLayout] Wider Ship Mod not installed; wider layout integration is inactive.");
            }

            if (ShipLayoutModIntegration.TwoStoryShipInstalled)
            {
                if (_twoStoryBundle == null)
                    _twoStoryBundle = ShipLayoutModIntegration.GetTwoStoryBundle();
                if (_twoStoryBundle == null)
                    allBorrowsResolved = false;
            }
            else if (!_loggedTwoStoryNotInstalled)
            {
                _loggedTwoStoryNotInstalled = true;
                ShipLayoutBootstrap.Log?.LogInfo("[ShipLayout] 2 Story Ship not installed; two-story layout integration is inactive.");
            }

            _bundlesLoaded = allBorrowsResolved;
        }

        /// <summary>
        /// Permanent, non-retryable reason a layout cannot be built on this machine: the mod
        /// whose asset bundle it is made of is not installed here. Distinct from a null bundle
        /// on a machine that does have the mod, which is transient and worth retrying.
        /// </summary>
        internal static bool TryGetMissingLayoutMod(ShipLayoutType layout, out string missingModName)
        {
            missingModName = null;

            // Mirrors HasRequiredBundlesForLayout: the combined layout is built entirely from
            // the two-story bundle, so it does not require the wider mod's bundle.
            bool needsWiderBundle = layout == ShipLayoutType.Wider;
            bool needsTwoStoryBundle = layout == ShipLayoutType.TwoStory || layout == ShipLayoutType.WiderAndTwoStory;

            if (needsWiderBundle && !ShipLayoutModIntegration.WiderShipInstalled)
            {
                missingModName = "Wider Ship Mod";
                return true;
            }

            if (needsTwoStoryBundle && !ShipLayoutModIntegration.TwoStoryShipInstalled)
            {
                missingModName = "2 Story Ship";
                return true;
            }

            return false;
        }

        /// <summary>
        /// Builds (<paramref name="target"/>, <paramref name="side"/>) with the crew and loose items held
        /// safe. <paramref name="side"/> is the Wider Ship side to extend; every layout but Wider builds Both.
        /// On success <see cref="CurrentLayout"/> and <see cref="CurrentWiderSide"/> name what was built.
        /// </summary>
        internal static bool TryApplyLayoutWithSafeguards(ShipLayoutType target, WiderShipSide side, StartOfRound sor)
        {
            if (target == ShipLayoutType.Vanilla)
            {
                if (RoofPostBaseline.HasBaseline && sor != null && sor.elevatorTransform != null)
                    ApplyRoofPostPose(sor.elevatorTransform, ShipLayoutType.Vanilla);
                return true;
            }
            if (sor == null || sor.elevatorTransform == null)
            {
                ShipLayoutBootstrap.Log?.LogWarning("[ShipLayout] Layout apply skipped: no StartOfRound or elevatorTransform.");
                return false;
            }

            if (!HasRequiredBundlesForLayout(target))
                return false;

            WiderShipSide requestedSide = WiderShipSideRules.Effective(target, side);
            ShipLayoutBootstrap.Log?.LogInfo($"[ShipLayout] Applying layout {target} (side {requestedSide}) with safeguards.");

            // ── Step 1: teleport all alive players high above the ship (outside any geometry) ──
            PlayerControllerB[] players = sor.allPlayerScripts;
            Vector3 aboveShip = sor.elevatorTransform.position + Vector3.up * 30f;

            if (players != null)
            {
                for (int i = 0; i < players.Length; i++)
                {
                    PlayerControllerB p = players[i];
                    if (p == null || p.isPlayerDead) continue;
                    try
                    {
                        CharacterController cc = p.GetComponent<CharacterController>();
                        if (cc != null) cc.enabled = false;
                        LayoutDisabledControllers.Add(p);

                        // Spread players slightly so they don't collide with each other
                        p.transform.position = aboveShip + Vector3.right * (i * 2f);
                    }
                    catch (Exception ex)
                    {
                        ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] Player pre-teleport failed: {ex.Message}");
                    }
                }
            }

            // ── Step 2: anchor loose items inside the ship so they don't fall through deleted floors ──
            var shipBounds = sor.shipBounds;
            var itemsAnchored = new System.Collections.Generic.List<(GrabbableObject item, Transform originalParent)>();
            try
            {
                GrabbableObject[] items = UnityEngine.Object.FindObjectsOfType<GrabbableObject>();
                for (int i = 0; i < items.Length; i++)
                {
                    GrabbableObject item = items[i];
                    if (item == null || item.isHeld || item.isInElevator) continue;
                    if (shipBounds != null && !shipBounds.bounds.Contains(item.transform.position)) continue;

                    itemsAnchored.Add((item, item.transform.parent));
                    item.transform.SetParent(sor.elevatorTransform, worldPositionStays: true);
                }
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] Item anchor failed: {ex.Message}");
            }

            // ── Step 3: Apply layout ──
            bool success = false;
            try
            {
                success = ApplyLayout(target, requestedSide, sor, out WiderShipSide builtSide);
                if (success)
                {
                    CurrentLayout = target;
                    CurrentWiderSide = builtSide;
                }
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log?.LogError($"[ShipLayout] Layout apply failed: {ex.Message}.");
                ShipLayoutBootstrap.Log?.LogError(ex.StackTrace);
            }

            // ── Step 4: Restore items ──
            for (int i = 0; i < itemsAnchored.Count; i++)
            {
                var (item, originalParent) = itemsAnchored[i];
                if (item == null) continue;
                try
                {
                    item.transform.SetParent(originalParent, worldPositionStays: true);
                }
                catch (Exception ex)
                {
                    if (LogGate.Once("ShipSystems.Layout.restoreAnchoredItem"))
                        ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] Item re-parent failed for {item.name}; it stays under the ship; check the item's original parent.");
                    ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayout] Item re-parent failed for {item.name}: {ex}");
                }
            }

            // ── Step 5: Raycast to find new floor and place players back safely ──
            if (success && players != null)
            {
                for (int i = 0; i < players.Length; i++)
                {
                    PlayerControllerB p = players[i];
                    if (p == null || p.isPlayerDead) continue;
                    try
                    {
                        CharacterController cc = p.GetComponent<CharacterController>();

                        // Start raycast from inside the main room, pointing down
                        // Approximate main room center: slightly above expected floor
                        Vector3 roomCenter = sor.elevatorTransform.TransformPoint(new Vector3(0f, 2f, -5f));
                        Vector3 rayStart = roomCenter + Vector3.right * (i * 0.5f);
                        RaycastHit hit;
                        Vector3 targetPos;

                        if (Physics.Raycast(rayStart, Vector3.down, out hit, 8f))
                        {
                            // Account for CharacterController height so FEET are above floor, not center
                            float halfHeight = cc != null ? cc.height * 0.5f : 0.9f;
                            targetPos = hit.point + Vector3.up * (halfHeight + 0.1f);
                            ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayout] Floor found for {p.playerUsername} at {hit.point} distance={hit.distance:F2} halfHeight={halfHeight:F2}");
                        }
                        else
                        {
                            // Fallback: place at main room center, well above floor
                            float halfHeight = cc != null ? cc.height * 0.5f : 0.9f;
                            targetPos = sor.elevatorTransform.TransformPoint(new Vector3(0f, -1.5f + halfHeight + 0.1f, -5f));
                            ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] Floor raycast missed for {p.playerUsername}; using fallback.");
                        }

                        if (cc != null) cc.enabled = false;
                        LayoutDisabledControllers.Add(p);
                        p.transform.position = targetPos;
                        RestorePlayerController(p);
                    }
                    catch (Exception ex)
                    {
                        ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] Player post-teleport failed: {ex.Message}");
                        RestorePlayerController(p);
                    }
                }

                RestorePlayerControllers(players);
                ShipLayoutRefresh.RefreshAllLguReferences();
                ShipLayoutBootstrap.Log?.LogInfo("[ShipLayout] Layout apply succeeded.");
            }
            else if (!success)
            {
                RestorePlayerControllers(players);
                ShipLayoutBootstrap.Log?.LogWarning("[ShipLayout] Layout apply failed.");
            }

            // Both branches above ran a full restore pass, so the ledger has done its job;
            // it must not leak into the next refit.
            LayoutDisabledControllers.Clear();

            return success;
        }

        private static void RestorePlayerControllers(PlayerControllerB[] players)
        {
            if (players == null) return;

            for (int i = 0; i < players.Length; i++)
                RestorePlayerController(players[i]);
        }

        private static void RestorePlayerController(PlayerControllerB player)
        {
            if (player == null) return;

            // A player who died between the pre-teleport disable and here still has the
            // CharacterController this pass switched off, and nothing on the respawn path
            // turns it back on - they respawn unable to move. Restore anyone this pass
            // disabled regardless of death state, and never force-enable a controller we
            // did not disable ourselves.
            if (player.isPlayerDead && !LayoutDisabledControllers.Contains(player)) return;

            try
            {
                CharacterController cc = player.GetComponent<CharacterController>();
                if (cc != null)
                {
                    cc.detectCollisions = true;
                    cc.enabled = true;
                }

                if (player.thisController != null)
                {
                    player.thisController.detectCollisions = true;
                    player.thisController.enabled = true;
                }
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] Player controller restore failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Builds <paramref name="layout"/> extending <paramref name="side"/> (Both for every layout but
        /// Wider). <paramref name="builtSide"/> is the side of the Wider hull standing afterwards, Both when none.
        /// </summary>
        internal static bool ApplyLayout(ShipLayoutType layout, WiderShipSide side, StartOfRound sor, out WiderShipSide builtSide)
        {
            builtSide = WiderShipSide.Both;
            Initialize();
            if (!HasRequiredBundlesForLayout(layout))
                return false;

            Transform ship = sor.elevatorTransform;

            bool applyWider = layout == ShipLayoutType.Wider || layout == ShipLayoutType.WiderAndTwoStory;
            bool applyTwoStory = layout == ShipLayoutType.TwoStory || layout == ShipLayoutType.WiderAndTwoStory;

            if (layout == ShipLayoutType.WiderAndTwoStory)
            {
                // 2 Story Ship has no one-side wider hull: the combined layout is always Both.
                bool convertingFromRuntimeWider = WiderShipApplicator.HasRuntimeWiderArtifacts(ship);
                WiderShipSide priorWiderSide = WiderShipApplicator.RuntimeWiderSide();
                WiderShipApplicator.CleanupForTwoStoryCombo(ship);
                bool success = TwoStoryApplicator.Apply(ship, widerActive: true, convertingFromRuntimeWider: convertingFromRuntimeWider, priorWiderSide: priorWiderSide);
                if (success)
                {
                    ApplyRoofPostPose(ship, layout);
                    if (TwoStoryRoofPost.LocalRaiseFor(layout) > 0f)
                        Physics.SyncTransforms();
                    RefreshLayoutObjectPlacements(layout, WiderShipSide.Both, sor);
                }
                return success;
            }

            if (applyWider)
            {
                if (!WiderShipApplicator.Apply(ship, WiderShipSideRules.Effective(layout, side), twoStoryActive: applyTwoStory, out builtSide))
                    return false;
            }

            if (applyTwoStory)
            {
                if (!TwoStoryApplicator.Apply(ship, widerActive: applyWider, convertingFromRuntimeWider: false, priorWiderSide: WiderShipSide.Both))
                    return false;
            }

            ApplyRoofPostPose(ship, layout);
            if (TwoStoryRoofPost.LocalRaiseFor(layout) > 0f)
                Physics.SyncTransforms();
            RefreshLayoutObjectPlacements(layout, builtSide, sor);
            return true;
        }

        private static void ApplyRoofPostPose(Transform ship, ShipLayoutType layout)
        {
            Transform post = ship.Find(TwoStoryRoofPost.PostPath);
            if (post == null)
            {
                ShipLayoutBootstrap.Log?.LogWarning(
                    $"[ShipLayout] Roof post {TwoStoryRoofPost.PostPath} not found for layout={layout}; not moved.");
                return;
            }

            Vector3 before = post.localPosition;
            RoofPostBaseline.Observe(post, before.x, before.y, before.z);
            RoofPostBaseline.TargetFor(layout, out float x, out float y, out float z);
            Vector3 after = new Vector3(x, y, z);
            post.localPosition = after;

            RoofPostBaseline.TargetFor(ShipLayoutType.Vanilla, out float baselineX, out float baselineY, out float baselineZ);
            Vector3 baseline = new Vector3(baselineX, baselineY, baselineZ);
            GameObject postObject = post.gameObject;
            ShipLayoutBootstrap.Log?.LogInfo(
                $"[ShipLayout] Roof post {TwoStoryRoofPost.PostPath}: layout={layout} " +
                $"before={before.ToString("F3")} after={after.ToString("F3")} baseline={baseline.ToString("F3")} " +
                $"activeSelf={postObject.activeSelf} activeInHierarchy={postObject.activeInHierarchy}");
        }

        private static bool HasRequiredBundlesForLayout(ShipLayoutType layout)
        {
            Initialize();

            bool needsWiderBundle = layout == ShipLayoutType.Wider;
            bool needsTwoStoryBundle = layout == ShipLayoutType.TwoStory || layout == ShipLayoutType.WiderAndTwoStory;
            bool ok = true;

            // "Mod not installed" is a permanent, expected configuration - a single warning,
            // not a repeated error. Only a null bundle on a machine that does have the mod is
            // an actual fault worth an error on every attempt.
            if (needsWiderBundle && _widerBundle == null)
            {
                if (ShipLayoutModIntegration.WiderShipInstalled)
                {
                    ShipLayoutBootstrap.Log?.LogError("[ShipLayout] Wider bundle unavailable (its asset bundle could not be obtained); layout application aborted before moving ship objects.");
                }
                else if (!_warnedWiderLayoutUnavailable)
                {
                    _warnedWiderLayoutUnavailable = true;
                    ShipLayoutBootstrap.Log?.LogWarning("[ShipLayout] Wider Ship Mod is not installed; the wider ship layout cannot be built on this machine and the vanilla layout is kept.");
                }
                ok = false;
            }

            if (needsTwoStoryBundle && _twoStoryBundle == null)
            {
                if (ShipLayoutModIntegration.TwoStoryShipInstalled)
                {
                    ShipLayoutBootstrap.Log?.LogError("[ShipLayout] Two-story bundle unavailable (its asset bundle could not be obtained); layout application aborted before moving ship objects.");
                }
                else if (!_warnedTwoStoryLayoutUnavailable)
                {
                    _warnedTwoStoryLayoutUnavailable = true;
                    ShipLayoutBootstrap.Log?.LogWarning("[ShipLayout] 2 Story Ship is not installed; the two-story ship layout cannot be built on this machine and the vanilla layout is kept.");
                }
                ok = false;
            }

            return ok;
        }

        /// <summary>
        /// The post-layout placement pass for (<paramref name="layout"/>, <paramref name="side"/>). Every object
        /// the fixer moves for the wider hull sits on the Left (-z) face, so a Right-only hull leaves them in
        /// their vanilla place.
        /// </summary>
        internal static void RefreshLayoutObjectPlacements(ShipLayoutType layout, WiderShipSide side, StartOfRound sor)
        {
            if (layout == ShipLayoutType.Vanilla || sor == null || sor.elevatorTransform == null) return;

            Transform ship = sor.elevatorTransform;
            bool widerActive = layout == ShipLayoutType.Wider || layout == ShipLayoutType.WiderAndTwoStory;
            bool twoStoryActive = layout == ShipLayoutType.TwoStory || layout == ShipLayoutType.WiderAndTwoStory;
            bool leftFaceExtended = WiderShipSideRules.Extends(layout, WiderShipSideRules.Effective(layout, side), HullFace.Left);

            BeginRefitPass();
            try
            {
                LayoutFixer.FixWallMountedObjects(ship, widerActive, twoStoryActive, leftFaceExtended);
            }
            finally
            {
                EndRefitPass();
            }
        }
    }
}
