using System;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal sealed partial class ExternalBatteryStation
    {
        private readonly BatterySabotagePosition _standSearch = new BatterySabotagePosition();
        private int _standSearchLastFrame = -1;
        private int _standSearchState = -1;
        private Bounds _standSearchRoom;
        private Vector3 _standSearchOutward;
        private bool _standSearchHadRoom;
        private bool _standSearchCached;
        private bool _standSearchSynchronous;

        private void UpdateWorldPositions()
        {
            if (_root == null) return;

            _socketWorldPosition = _root.transform.TransformPoint(BatteryHullMount.SocketLocalPosition);

            StartOfRound ship = StartOfRound.Instance;
            RoundManager round = RoundManager.Instance;
            bool landed = ship != null && ship.shipHasLanded && !ship.inShipPhase && !ship.shipIsLeaving;
            int state = UnityEngine.SceneManagement.SceneManager.sceneCount * 16 +
                (landed ? 1 : 0) + (ship != null && ship.inShipPhase ? 2 : 0) +
                (round != null && round.dungeonCompletedGenerating ? 4 : 0) +
                (round != null && round.dungeonFinishedGeneratingForAllPlayers ? 8 : 0);
            bool hasRoom = TryGetShipInnerRoomBounds(out Bounds room);
            Vector3 outward = MountFallbackOutward();
            bool changed = state != _standSearchState || hasRoom != _standSearchHadRoom ||
                !room.Equals(_standSearchRoom) || !outward.Equals(_standSearchOutward) ||
                Vector3.SqrMagnitude(_socketWorldPosition - _lastSabotageRawPosition) > SabotageNavMeshMoveEpsilonSqr;
            // A stationary orbit ship cannot acquire an exterior floor until the scene/landing
            // state changes. Keep that negative result instead of repeating 17 empty casts every
            // two seconds (including scene unload). Landed searches still refresh: doors, props
            // and runtime NavMeshes can change without moving the ship.
            bool retry = Time.unscaledTime >= _nextSabotageNavMeshSampleAt &&
                (landed || _hasSabotageNavMeshSample);
            if (changed || (!_standSearch.Pending && (!_standSearchCached || retry)))
            {
                _standSearchState = state;
                _standSearchHadRoom = hasRoom;
                _standSearchRoom = room;
                _standSearchOutward = outward;
                _lastSabotageRawPosition = _socketWorldPosition;
                // Only a stationary refresh can keep its last validated stand. A changed
                // socket or world invalidates it while the replacement search is pending.
                if (changed) _hasSabotageNavMeshSample = false;
                _standSearchCached = false;
                _standSearch.Begin(_root.transform, _socketWorldPosition, outward,
                    BatteryHullMount.SocketToBayFront, hasRoom, room);
            }
            if (!_standSearchCached)
                AdvanceStandSearch();

            if (_standMarker != null)
                _standMarker.transform.position = _sabotageWorldPosition + Vector3.up * 0.04f;
        }

        private void AdvanceStandSearch()
        {
            if (!_standSearchSynchronous && _standSearchLastFrame == Time.frameCount)
                return;
            _standSearchLastFrame = Time.frameCount;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            int before = _standSearch.Stats.ProbesCast;
            _standSearch.Advance(_standSearchSynchronous ? int.MaxValue : BatterySabotagePosition.ProbesPerFrame);
            _standSearchStats = _standSearch.Stats;
            if (!_standSearch.Pending)
            {
                _standSearchCached = true;
                _hasSabotageNavMeshSample = _standSearch.Found;
                _sabotageWorldPosition = _standSearch.Stand;
                _nextSabotageNavMeshSampleAt = Time.unscaledTime + SabotageNavMeshSampleIntervalSeconds;
                if (!_hasSabotageNavMeshSample && !_loggedMissingSabotageStand && StartOfRound.Instance?.shipHasLanded == true)
                {
                    _loggedMissingSabotageStand = true;
                    ShipSystemsBootstrap.Log?.LogInfo(
                        $"[LGUShipSystems.BatterySabotage] Waiting for a walkable exterior floor within reach of the battery socket and available ship room bounds; no roof or interior fallback will be used. probesCast={_standSearchStats.ProbesCast}, floorHitsAcceptedByNormal={_standSearchStats.FloorHitsAcceptedByNormal}, navMeshSampleMisses={_standSearchStats.NavMeshSampleMisses}, storeyRejects={_standSearchStats.StoreyRejects}, reachRejects={_standSearchStats.ReachRejects}, candidatesKept={_standSearchStats.CandidatesKept}, rejectedInsideShip={_standSearchStats.RejectedInsideShip}, outward={_standSearchStats.Outward}, socket={_socketWorldPosition}, hasRoomBounds={_standSearchHadRoom}, roomCenter={_standSearchRoom.center}, roomExtents={_standSearchRoom.extents}.");
                }
                if (_hasSabotageNavMeshSample) _loggedMissingSabotageStand = false;
            }
            double milliseconds = ElapsedMilliseconds(start);
            if (IsBuilding && _buildPlan.PendingStep != BatteryStationBuildPlan.Step.StandSearch)
                _buildStepMilliseconds[(int)BatteryStationBuildPlan.Step.StandSearch] += milliseconds;
            if (IsBuilding || milliseconds >= 8d)
                ShipSystemsBootstrap.Log.LogWarning(
                    $"[LGUShipSystems.Perf] Battery.Stage.StandSearch frame={Time.frameCount} took {milliseconds:0.00}ms " +
                    $"(stand={(_standSearch.Pending ? "pending" : _hasSabotageNavMeshSample ? "found" : "none")}, probes={_standSearchStats.ProbesCast}, frameProbes={_standSearchStats.ProbesCast - before}, candidates={_standSearchStats.CandidatesKept}).");
        }

        private void ResetStandSearch()
        {
            _standSearch.Reset();
            _standSearchState = -1;
            _standSearchCached = false;
            _hasSabotageNavMeshSample = false;
            _loggedMissingSabotageStand = false;
        }

        private void LogPlacementOnce()
        {
            if (_loggedPlacement || _root == null)
                return;

            _loggedPlacement = true;
            StartOfRound sor = StartOfRound.Instance;
            Transform ship = sor != null ? sor.elevatorTransform : null;
            string wider = ship != null && TryFindActiveWiderRoot(ship, out WiderShipSide widerSide) ? widerSide.ToString() : "none";
            bool shipInsideBoth = ship != null && HasActiveChild(ship, WiderInsideBothName);
            bool melanie = ship != null && HasActiveChild(ship, "MelanieShip_LGU");
            ShipLayoutType computed = SeamLayout();
            ShipSystemsBootstrap.Log.LogInfo(
                $"[LGUShipSystems] Exterior ship battery placed for {_currentPlacementLayout}: local={_root.transform.localPosition}, world={_root.transform.position}, scale={_root.transform.localScale}, socket={_socketWorldPosition}, sabotageStand={_sabotageWorldPosition}, renderers={_root.GetComponentsInChildren<Renderer>(includeInactive: true).Length}, {_currentPlacementAnchor}, computed={computed}, markers=Wider:{wider}/ShipInsideBoth:{shipInsideBoth}/Melanie:{melanie}.");
        }

        /// <summary>
        /// The build's StandSearch row: the forced placement (layout, authored mount, the stand search
        /// from that socket, the placement log) on the still-inactive root, which then returns to its
        /// build pose so the completion row sizes the damage collider there.
        /// </summary>
        private void PlaceForStandSearch()
        {
            Transform root = _root.transform;
            Vector3 buildPosition = root.localPosition;
            Quaternion buildRotation = root.localRotation;
            Vector3 buildScale = root.localScale;
            ApplyCurrentLayoutPlacement(force: true);
            root.localPosition = buildPosition;
            root.localRotation = buildRotation;
            root.localScale = buildScale;
        }

        /// <summary>
        /// PlaceRoot after StandSearch: the cached pose, then the socket for it. The stand
        /// sample is fresh for that socket, so UpdateWorldPositions keeps it unless the ship moved.
        /// </summary>
        private void ApplySearchedPlacement()
        {
            if (_root == null)
                return;

            ApplyCachedLayoutPlacement();
            UpdateWorldPositions();
        }

        private void ApplyCurrentLayoutPlacement(bool force = false)
        {
            if (_root == null)
                return;

            if (!ShouldRefreshLayoutPlacement(force))
            {
                ApplyCachedLayoutPlacement();
                return;
            }

            // The battery is part of the ship. Its pose is recomputed only when forced, when the
            // layout or the standing Wider hull's side changes, when a Fallback's own
            // 2 s retry deadline has passed, or once the visual's rear extent can be measured. Every other refresh,
            // including a Core layout hint that disagrees with the detected layout on every frame, only restores the
            // cached pose.
            long refreshStart = System.Diagnostics.Stopwatch.GetTimestamp();
            ShipLayoutType activeLayout = ResolveActiveLayout(out WiderShipSide hullSide);
            _placementLayoutMilliseconds += ElapsedMilliseconds(refreshStart);
            string layoutName = NormalizeLayoutName(activeLayout.ToString());
            bool fallbackRetryDue = _currentPlacementSource == BatteryMountSource.Fallback &&
                                    Time.unscaledTime >= _nextMountRetryAt;
            bool recompute = force ||
                             !_hasCachedPlacement ||
                             _currentPlacementLayout != activeLayout ||
                             _cachedPlacement.HullSide != hullSide ||
                             fallbackRetryDue ||
                             RearExtentPending;
            if (!recompute)
            {
                ApplyCachedLayoutPlacement();
                MarkPlacementRefreshComplete();
                return;
            }

            Vector3 localPosition;
            Quaternion localRotation;
            Vector3 localScale;
            BatteryMountSource source;
            string anchor;
            string fallbackReason = null;
            long computeStart = System.Diagnostics.Stopwatch.GetTimestamp();
            source = ComputeAuthoredMount(layoutName, hullSide, out localPosition, out localRotation, out anchor, out fallbackReason);
            _placementLayoutMilliseconds += ElapsedMilliseconds(computeStart);
            localScale = Vector3.one * BatteryHullMount.MountScale;

            // The computed mount is the furniture's default pose, cached as computed rather than
            // read back from the root. The root takes the effective pose (a valid placed pose, else this
            // default); a Fallback retry usually lands on the same pose, so only what differs is written.
            bool hadCachedPlacement = _hasCachedPlacement;
            CacheCurrentPlacement(activeLayout, hullSide, source, anchor, localPosition, localRotation, localScale);
            bool poseChanged = ApplyEffectivePlacement();

            bool placementChanged = force ||
                                    !hadCachedPlacement ||
                                    poseChanged ||
                                    _currentPlacementLayout != activeLayout ||
                                    _currentPlacementSource != source ||
                                    !string.Equals(_currentPlacementAnchor, anchor, StringComparison.Ordinal);
            _currentPlacementLayout = activeLayout;
            _currentPlacementSource = source;
            _currentPlacementAnchor = anchor;
            MarkPlacementRefreshComplete();
            if (source == BatteryMountSource.Fallback)
            {
                _nextMountRetryAt = Time.unscaledTime + PlacementRefreshIntervalSeconds;
                WarnMountFallbackOnce(layoutName, fallbackReason);
            }
            else
            {
                _loggedMountFallback = null;
            }

            if (!placementChanged)
                return;

            _loggedPlacement = false;
            UpdateWorldPositions();
            LogPlacementOnce();
        }

        private bool ShouldRefreshLayoutPlacement(bool force)
        {
            if (force || !_hasCachedPlacement)
                return true;

            // The pose was computed before the visual existed: recompute once it does.
            if (RearExtentPending)
                return true;

            ShipLayoutType layoutHint = ResolveLayoutRefreshHint();
            if (layoutHint != _cachedPlacement.Layout)
                return true;

            return Time.unscaledTime >= _nextPlacementRefreshAt;
        }

        // True while the pose uses the default rear extent and the visual exists to measure.
        private bool RearExtentPending => _placementRearExtentDirty && _batteryBody != null;

        private ShipLayoutType ResolveLayoutRefreshHint()
        {
            // Read through the Core ShipUpgradeState seam, which answers with the applied layout
            // when one is known, the computed one otherwise. The battery's mount layout, so a
            // Right-only hull's Wider seam matches the cached Vanilla mount.
            return BatteryHullMount.MountLayout(SeamLayout(), ShipLayoutManager.CurrentWiderSide);
        }

        private static ShipLayoutType SeamLayout()
        {
            return ParseLayoutName(
                Y4NGZCore.Modules.ShipSystems.ShipUpgradeState.CurrentLayoutName);
        }

        private void CacheCurrentPlacement(ShipLayoutType layout, WiderShipSide hullSide, BatteryMountSource source, string anchor,
            Vector3 localPosition, Quaternion localRotation, Vector3 localScale)
        {
            _cachedPlacement = new CachedPlacement
            {
                Layout = layout,
                HullSide = hullSide,
                Source = source,
                Anchor = anchor,
                LocalPosition = localPosition,
                LocalRotation = localRotation,
                LocalScale = localScale,
            };
            _hasCachedPlacement = true;
            // A recomputed default may be another layout or a hull that exists now: build mode's wall snap
            // resolves its hull collider again.
            _snapHullResolved = false;
        }

        private void ApplyCachedLayoutPlacement()
        {
            if (_root == null || !_hasCachedPlacement)
                return;

            // Per-frame path: the cached default and the furniture's placed pose give the
            // effective pose, which is written only where it differs: a transform write dirties the
            // battery's colliders and renderers even when the value is unchanged.
            ApplyEffectivePlacement();
            _currentPlacementLayout = _cachedPlacement.Layout;
            _currentPlacementSource = _cachedPlacement.Source;
            _currentPlacementAnchor = _cachedPlacement.Anchor;
        }

        private void MarkPlacementRefreshComplete()
        {
            _nextPlacementRefreshAt = Time.unscaledTime + PlacementRefreshIntervalSeconds;
        }

        /// <summary>
        /// The layout's authored mount. The exterior ladder anchor gives the spot (centred on the
        /// ladder where the -Z wall allows, else slid toward it to the wall corner) at the Masked
        /// swing's height, a probe of the layout's hull collider (that collider only; on the standing Wider
        /// hull of <paramref name="hullSide"/>) gives the face and its outward normal, the render skin
        /// pushes the face out where the layout has one, and the visual's rear plane lands on the face. Missing
        /// geometry, or a ladder the layout manager has not moved yet, falls back to the layout's measured hull
        /// line and names the missing piece.
        /// </summary>
        private BatteryMountSource ComputeAuthoredMount(string layoutName, WiderShipSide hullSide, out Vector3 localPosition,
            out Quaternion localRotation, out string anchor, out string fallbackReason)
        {
            BatteryMountSpec spec = BatteryHullMount.GetSpec(layoutName, hullSide);
            Transform ship = _buildParent;
            float ladderX = spec.LadderX;
            Vector3 spot = BatteryHullMount.SpotFromLadder(spec, ladderX);
            Vector3 face = Vector3.zero;
            Vector3 outward = Vector3.zero;
            bool skin = false;
            Transform ladder = ship != null ? ship.Find(BatteryHullMount.LadderAnchorPath) : null;
            if (ship == null)
            {
                fallbackReason = "no ship root";
            }
            else if (ladder == null)
            {
                fallbackReason = "no ladder anchor " + BatteryHullMount.LadderAnchorPath;
            }
            else
            {
                float liveX = ship.InverseTransformPoint(ladder.position).x;
                if (!BatteryHullMount.LadderAgrees(spec, liveX))
                {
                    // The layout manager may not have moved the ladder yet; the Fallback retry re-probes.
                    fallbackReason = "ladder x=" + liveX.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) +
                                     " not at surveyed x=" + spec.LadderX.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
                }
                else
                {
                    ladderX = liveX;
                    spot = BatteryHullMount.SpotFromLadder(spec, liveX);
                    fallbackReason = ProbeHull(ship, spec, spot, out face, out outward, out skin);
                }
            }

            if (fallbackReason != null)
            {
                face = new Vector3(spot.x, spot.y, spec.FallbackFaceZ);
                outward = BatteryHullMount.FallbackOutwardNormal;
            }

            float rearExtent = MeasureMountRearExtent();
            _mountRearExtent = rearExtent;
            BatteryHullMount.ComputePose(face, outward, Vector3.up, rearExtent, BatteryHullMount.MountScale, out localPosition, out localRotation);
            string centre = " centre=" + spot.x.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) +
                            (spot.x > ladderX + 1e-4f ? " corner-limited" : " centred");
            if (fallbackReason != null)
            {
                anchor = "source=fallback anchor=fallback(" + fallbackReason + ")" + centre;
                return BatteryMountSource.Fallback;
            }

            anchor = "source=authored anchor=hull:" + spec.HullColliderPath +
                     (skin ? "+skin:" + spec.SkinRendererName : string.Empty) +
                     " ladder:" + BatteryHullMount.LadderAnchorPath +
                     " x=" + ladderX.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) +
                     centre +
                     " face=" + face.z.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) +
                     " rear=" + (rearExtent * BatteryHullMount.MountScale).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
            return BatteryMountSource.Authored;
        }

        // The hull face and its outward normal at the spot, ship-local; null, or the missing piece.
        private static string ProbeHull(Transform ship, BatteryMountSpec spec, Vector3 spot,
            out Vector3 face, out Vector3 outward, out bool skin)
        {
            face = Vector3.zero;
            outward = Vector3.zero;
            skin = false;
            MeshCollider hull = FindHullCollider(ship, spec.HullColliderPath);
            if (hull == null)
                return "hull " + spec.HullColliderPath + " not found";

            if (!hull.enabled || !hull.gameObject.activeInHierarchy)
                return "hull " + spec.HullColliderPath + " disabled";

            // Collider.Raycast on the hull alone: no layer mask, and nothing else on the ship can catch the probe.
            Ray probe = new Ray(
                ship.TransformPoint(BatteryHullMount.ProbeOrigin(spot)),
                ship.TransformDirection(BatteryHullMount.ProbeDirection));
            if (!hull.Raycast(probe, out RaycastHit hit, BatteryHullMount.HullProbeDistance))
                return "hull " + spec.HullColliderPath + " probe missed";

            outward = ship.InverseTransformDirection(hit.normal).normalized;
            if (Mathf.Abs(Vector3.Dot(outward, Vector3.up)) > 0.2f)
                return "hull " + spec.HullColliderPath + " probe hit a non-wall face";

            face = ship.InverseTransformPoint(hit.point);
            if (!string.IsNullOrEmpty(spec.SkinRendererName))
            {
                Transform skinTransform = ship.Find(spec.SkinRendererName);
                Renderer skinRenderer = skinTransform != null ? skinTransform.GetComponent<Renderer>() : null;
                if (skinRenderer != null && skinRenderer.enabled && skinTransform.gameObject.activeInHierarchy)
                {
                    face = BatteryHullMount.VisibleFace(face, outward, spec.SkinOutset);
                    skin = true;
                }
            }

            return null;
        }

        // The spec's first path segment is found by name anywhere under the ship, the rest by path from it.
        private static MeshCollider FindHullCollider(Transform ship, string path)
        {
            int slash = path.IndexOf('/');
            Transform hull = FindChildByName(ship, slash < 0 ? path : path.Substring(0, slash));
            if (hull != null && slash >= 0)
                hull = hull.Find(path.Substring(slash + 1));
            return hull != null ? hull.GetComponent<MeshCollider>() : null;
        }

        /// <summary>
        /// The visual's rear plane on root-local +X, from its meshes' bounds (valid while inactive). With
        /// no visual yet the shipped model's figure stands in and the pose is recomputed once it exists.
        /// </summary>
        private float MeasureMountRearExtent()
        {
            if (_batteryBody == null)
            {
                _placementRearExtentDirty = true;
                return BatteryHullMount.DefaultRearExtent;
            }

            _placementRearExtentDirty = false;
            return TryMeasureLocalMeshExtremes(_root.transform, _batteryBody, true, out _, out Vector3 max)
                ? max.x
                : BatteryHullMount.DefaultRearExtent;
        }

        /// <summary>
        /// The extremes of <paramref name="source"/>'s mesh bounds corners in <paramref name="root"/>'s local space; with
        /// <paramref name="includeInactive"/> inactive meshes count too, so the measure is valid while hidden.
        /// </summary>
        private static bool TryMeasureLocalMeshExtremes(Transform root, GameObject source, bool includeInactive,
            out Vector3 min, out Vector3 max)
        {
            min = Vector3.zero;
            max = Vector3.zero;
            Matrix4x4 worldToRoot = root.worldToLocalMatrix;
            source.GetComponentsInChildren(includeInactive, MountMeshFilters);
            bool measured = false;
            for (int i = 0; i < MountMeshFilters.Count; i++)
            {
                MeshFilter filter = MountMeshFilters[i];
                Mesh mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null)
                    continue;

                Matrix4x4 meshToRoot = worldToRoot * filter.transform.localToWorldMatrix;
                Bounds bounds = mesh.bounds;
                Vector3 meshMin = bounds.min;
                Vector3 meshMax = bounds.max;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 point = meshToRoot.MultiplyPoint3x4(new Vector3(
                        (corner & 4) == 0 ? meshMin.x : meshMax.x,
                        (corner & 2) == 0 ? meshMin.y : meshMax.y,
                        (corner & 1) == 0 ? meshMin.z : meshMax.z));
                    min = measured ? Vector3.Min(min, point) : point;
                    max = measured ? Vector3.Max(max, point) : point;
                    measured = true;
                }
            }

            MountMeshFilters.Clear();
            return measured;
        }

        // Once per change of layout or missing piece; a Fallback retry with the same cause stays quiet.
        private void WarnMountFallbackOnce(string layoutName, string reason)
        {
            string key = layoutName + ": " + reason;
            if (string.Equals(_loggedMountFallback, key, StringComparison.Ordinal))
                return;

            _loggedMountFallback = key;
            ShipSystemsBootstrap.Log.LogWarning(
                $"[LGUShipSystems] Exterior ship battery mount is missing ship geometry for {key}. Using the fallback mount and retrying every {PlacementRefreshIntervalSeconds:0} s.");
        }

        private static bool TryGetRendererBounds(Transform root, out Bounds bounds)
        {
            bounds = default(Bounds);
            if (root == null)
                return false;

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(includeInactive: true);
            bool initialized = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.gameObject.activeInHierarchy)
                    continue;

                if (!initialized)
                {
                    bounds = renderer.bounds;
                    initialized = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }

            return initialized && bounds.size.sqrMagnitude > 0.0001f;
        }

        /// <summary>
        /// The layout the battery mounts for: the hull standing under the ship, found by its active roots (a
        /// rebuild leaves the old hull inactive until Unity destroys it), else the Core seam, as the -Z face's
        /// <see cref="BatteryHullMount.MountLayout"/>. <paramref name="hullSide"/> is the side of the standing Wider
        /// hull (<see cref="ShipLayoutManager.CurrentWiderSide"/> when no root is found), Both when it is not a
        /// one-side Wider hull.
        /// </summary>
        private ShipLayoutType ResolveActiveLayout(out WiderShipSide hullSide)
        {
            ShipLayoutType computed = SeamLayout();
            ShipLayoutType hull = computed;
            hullSide = ShipLayoutManager.CurrentWiderSide;
            StartOfRound sor = StartOfRound.Instance;
            Transform ship = sor != null ? sor.elevatorTransform : null;
            if (ship != null)
            {
                bool wider = TryFindActiveWiderRoot(ship, out WiderShipSide rootSide);
                if (wider)
                    hullSide = rootSide;
                else
                    wider = HasActiveChild(ship, WiderInsideBothName);
                bool twoStory = HasActiveChild(ship, "MelanieShip_LGU");
                if ((twoStory && computed == ShipLayoutType.WiderAndTwoStory) || (wider && twoStory))
                    hull = ShipLayoutType.WiderAndTwoStory;
                else if (wider)
                    hull = ShipLayoutType.Wider;
                else if (twoStory)
                    hull = ShipLayoutType.TwoStory;
            }

            hullSide = WiderShipSideRules.Effective(hull, hullSide);
            return BatteryHullMount.MountLayout(hull, hullSide);
        }

        // 2 Story Ship's combined hull keeps an empty ShipInsideBoth under the ship in place of the Wider root.
        private const string WiderInsideBothName = "ShipInsideBoth";

        /// <summary>
        /// The active Wider hull root among the ship's children (<see cref="WiderShipSideRules.RootName"/>, any side)
        /// and its side. Direct children only: the layout manager instantiates the root under HangarShip.
        /// </summary>
        private static bool TryFindActiveWiderRoot(Transform ship, out WiderShipSide side)
        {
            for (int i = 0; i < ship.childCount; i++)
            {
                Transform child = ship.GetChild(i);
                if (!child.gameObject.activeInHierarchy)
                    continue;

                string name = child.name;
                if (!WiderShipSideRules.IsWiderRootName(name))
                    continue;

                side = name == WiderShipSideRules.RootName(WiderShipSide.Left) ? WiderShipSide.Left
                    : name == WiderShipSideRules.RootName(WiderShipSide.Right) ? WiderShipSide.Right
                    : WiderShipSide.Both;
                return true;
            }

            side = WiderShipSide.Both;
            return false;
        }

        private static ShipLayoutType ParseLayoutName(string layout)
        {
            string normalized = NormalizeLayoutName(layout);
            switch (normalized)
            {
                case "Wider":
                    return ShipLayoutType.Wider;
                case "TwoStory":
                    return ShipLayoutType.TwoStory;
                case "WiderAndTwoStory":
                    return ShipLayoutType.WiderAndTwoStory;
                default:
                    return ShipLayoutType.Vanilla;
            }
        }

        private static string NormalizeLayoutName(string layout)
        {
            if (string.IsNullOrWhiteSpace(layout))
                return "Vanilla";

            string compact = layout.Trim()
                .Replace(" ", string.Empty)
                .Replace("-", string.Empty)
                .Replace("_", string.Empty)
                .Replace("+", string.Empty);

            bool wider = compact.IndexOf("Wider", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         compact.IndexOf("Wide", StringComparison.OrdinalIgnoreCase) >= 0;
            bool twoStory = compact.IndexOf("TwoStory", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            compact.IndexOf("2Story", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            compact.IndexOf("2Floor", StringComparison.OrdinalIgnoreCase) >= 0;
            if (wider && twoStory) return "WiderAndTwoStory";
            if (wider) return "Wider";
            if (twoStory) return "TwoStory";
            return "Vanilla";
        }
    }
}
