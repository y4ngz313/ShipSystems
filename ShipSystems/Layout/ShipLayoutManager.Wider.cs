using System;
using System.IO;
using GameNetcodeStuff;
using Unity.AI.Navigation;
using UnityEngine;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal static partial class ShipLayoutManager
    {
        // ─────────────────────────────────────────────────────────────────
        // Wider Ship Application
        // Faithful clone of WiderShipMod ShipSides.CreateLeftSide() /
        // CreateBothSides() / CreateRightSide() (by side) +
        // Walls.CreateWalls() + ShipSides.DestroyStuff()
        // ─────────────────────────────────────────────────────────────────
        private static class WiderShipApplicator
        {
            private static readonly WiderShipSide[] Sides = { WiderShipSide.Left, WiderShipSide.Right, WiderShipSide.Both };
            // Wider Ship's own hull roots, in Sides order, should its auto-apply have run.
            private static readonly string[] UpstreamRootNames = { "ShipLeft", "ShipRight", "ShipBoth" };

            internal static bool HasRuntimeWiderArtifacts(Transform ship)
            {
                if (FindRuntimeWiderRoot(out _) != null)
                    return true;

                Transform vanillaInside = ship != null ? ship.Find("ShipInside") : null;
                MeshRenderer renderer = vanillaInside != null ? vanillaInside.GetComponent<MeshRenderer>() : null;
                MeshCollider collider = vanillaInside != null ? vanillaInside.GetComponent<MeshCollider>() : null;
                return (renderer != null && !renderer.enabled) || (collider != null && !collider.enabled);
            }

            /// <summary>The side of the Wider hull root standing in the scene; Both when there is none.</summary>
            internal static WiderShipSide RuntimeWiderSide()
            {
                FindRuntimeWiderRoot(out WiderShipSide side);
                return side;
            }

            private static GameObject FindRuntimeWiderRoot(out WiderShipSide side)
            {
                for (int i = 0; i < Sides.Length; i++)
                {
                    GameObject root = ShipLayoutManager.FindSceneObjectByName(WiderShipSideRules.RootName(Sides[i]))
                        ?? ShipLayoutManager.FindSceneObjectByName(UpstreamRootNames[i]);
                    if (root != null)
                    {
                        side = Sides[i];
                        return root;
                    }
                }

                side = WiderShipSide.Both;
                return null;
            }

            private static void DestroyWiderRoots()
            {
                for (int i = 0; i < Sides.Length; i++)
                {
                    ShipLayoutManager.DestroyOldIfExists(WiderShipSideRules.RootName(Sides[i]));
                    ShipLayoutManager.DestroyOldIfExists(UpstreamRootNames[i]);
                }
            }

            internal static void CleanupForTwoStoryCombo(Transform ship)
            {
                ShipLayoutManager.CacheCatwalkMaterial(GameObject.Find("Environment/HangarShip/CatwalkShip") ?? ShipLayoutManager.FindSceneObjectByName("CatwalkShip"));
                DestroyExtendedLightCopies();

                DestroyWiderRoots();
                ShipLayoutManager.DestroyOldIfExists("wall_left");
                ShipLayoutManager.DestroyOldIfExists("wall_right");
                ShipLayoutManager.DestroyOldIfExists("left_window");
                ShipLayoutManager.DestroyOldIfExists("right_window");
                ShipLayoutManager.DestroyOldIfExists("floor_window");

                Transform vanillaInside = ship != null ? ship.Find("ShipInside") : null;
                if (vanillaInside != null)
                {
                    vanillaInside.gameObject.SetActive(true);
                    MeshRenderer renderer = vanillaInside.GetComponent<MeshRenderer>();
                    if (renderer != null) renderer.enabled = true;
                    MeshCollider collider = vanillaInside.GetComponent<MeshCollider>();
                    if (collider != null) collider.enabled = true;
                }

                ShipLayoutBootstrap.Log?.LogInfo("[ShipLayout] Cleaned full WiderShip runtime artifacts before applying 2Story wider-compatible combo.");
            }

            /// <summary>
            /// Builds the Wider hull extending <paramref name="side"/>. <paramref name="builtSide"/> is the side of
            /// the hull standing afterwards: <paramref name="side"/> after a build, the standing hull's side when
            /// one was already built (it is kept, never rebuilt in place).
            /// </summary>
            internal static bool Apply(Transform ship, WiderShipSide side, bool twoStoryActive, out WiderShipSide builtSide)
            {
                builtSide = side;
                if (_widerBundle == null)
                {
                    ShipLayoutBootstrap.Log?.LogError("[ShipLayout] Wider bundle missing; cannot apply wider layout.");
                    return false;
                }

                // Find vanilla references (using exact paths like upstream)
                GameObject vanilaSI = GameObject.Find("Environment/HangarShip/ShipInside");
                if (vanilaSI == null)
                {
                    builtSide = RuntimeWiderSide();
                    ShipLayoutBootstrap.Log?.LogWarning("[ShipLayout] Wider: ShipInside not found; layout may already be applied.");
                    return HasRuntimeWiderArtifacts(ship);
                }

                // Guard against double-application, before the cleanup below so a standing hull is kept.
                var vanilaRenderer = vanilaSI.GetComponent<MeshRenderer>();
                if (vanilaRenderer != null && !vanilaRenderer.enabled)
                {
                    builtSide = RuntimeWiderSide();
                    ShipLayoutBootstrap.Log?.LogInfo($"[ShipLayout] Wider: ShipInside already disabled; layout likely already applied (standing side {builtSide}, requested {side}).");
                    return HasRuntimeWiderArtifacts(ship);
                }

                // Clean up any previously-applied wider objects from failed attempts
                DestroyWiderRoots();
                DestroyOldIfExists("wall_left");
                DestroyOldIfExists("wall_right");
                DestroyOldIfExists("left_window");
                DestroyOldIfExists("right_window");
                DestroyOldIfExists("floor_window");
                if (twoStoryActive)
                    DestroyExtendedLightCopies();

                GameObject vanilaPosters = GameObject.Find("Environment/HangarShip/Plane.001");
                GameObject vanilaSR = GameObject.Find("Environment/HangarShip/ShipRails");
                GameObject vanilaSRP = GameObject.Find("Environment/HangarShip/ShipRailPosts");
                GameObject vanilaCatwalk = GameObject.Find("Environment/HangarShip/CatwalkShip");
                GameObject vanilaCatwalkRLB = GameObject.Find("Environment/HangarShip/CatwalkRailLiningB");
                GameObject vanilaCatwalkRL = GameObject.Find("Environment/HangarShip/CatwalkRailLining");
                ShipLayoutManager.CacheCatwalkMaterial(vanilaCatwalk);

                // ── 1. Create wider ship prefab ──
                // Upstream: ObjMethods.CreateShipObj(vanilaSI, "Ship<Side>.prefab", layer, tag)
                string prefabName = WiderShipSideRules.PrefabName(side);
                GameObject widerShipPrefab = LoadPrefab(_widerBundle, prefabName);
                if (widerShipPrefab == null)
                {
                    ShipLayoutBootstrap.Log?.LogError($"[ShipLayout] Wider: prefab '{prefabName}' not found in bundle.");
                    return false;
                }

                GameObject hull = UnityEngine.Object.Instantiate(widerShipPrefab, vanilaSI.transform.parent);
                hull.transform.position = vanilaSI.transform.position;
                hull.name = WiderShipSideRules.RootName(side);
                hull.tag = vanilaSI.tag;
                hull.layer = vanilaSI.layer;
                // CRITICAL: upstream mod sets localPosition = zero after setting world position.
                // The prefab is authored relative to HangarShip's origin, not ShipInside's offset.
                hull.transform.localPosition = Vector3.zero;

                // ── 2. Create poster ──
                // Clone upstream CreateShipObj exactly: parent = vanilaPosters.parent,
                // world pos = vanilaPosters pos, then set name/tag/layer/localPos.
                GameObject posterPrefab = LoadPrefab(_widerBundle, WiderShipSideRules.PosterMeshName(side));
                if (posterPrefab != null && vanilaPosters != null)
                {
                    GameObject newPoster = UnityEngine.Object.Instantiate(posterPrefab, vanilaPosters.transform.parent);
                    newPoster.transform.position = vanilaPosters.transform.position;
                    newPoster.name = vanilaPosters.name;
                    newPoster.tag = vanilaPosters.tag;
                    newPoster.layer = vanilaPosters.layer;
                    newPoster.transform.localPosition = side == WiderShipSide.Left
                        ? new Vector3(-8.34465E-07f, 2.157811f, -5.229f)
                        : new Vector3(6.913f, 2.157811f, -9.453f);
                }

                // ── 3. Create inner walls (from Walls.CreateWalls) ──
                // Left wall
                GameObject wallLeftPrefab = WiderShipSideRules.BuildsLeftWall(side, twoStoryActive) ? LoadPrefab(_widerBundle, "wall_left.prefab") : null;
                if (wallLeftPrefab != null)
                {
                    GameObject wallLeft = UnityEngine.Object.Instantiate(wallLeftPrefab, ship);
                    wallLeft.name = "wall_left";
                    wallLeft.transform.localEulerAngles = new Vector3(0f, 180f, 0f);
                    wallLeft.transform.localPosition = new Vector3(-6f, 0.952f, -5.224f);
                    Transform beams = wallLeft.transform.Find("Beams");
                    Transform wallMesh = wallLeft.transform.Find("Wall");
                    if (beams != null) beams.gameObject.SetActive(false);
                    if (wallMesh == null && beams != null) beams.gameObject.SetActive(true);
                }

                // Right wall
                GameObject wallRightPrefab = WiderShipSideRules.BuildsRightWall(side, twoStoryActive) ? LoadPrefab(_widerBundle, "wall_right.prefab") : null;
                if (wallRightPrefab != null)
                {
                    GameObject wallRight = UnityEngine.Object.Instantiate(wallRightPrefab, ship);
                    wallRight.name = "wall_right";
                    wallRight.transform.localEulerAngles = new Vector3(0f, 180f, 0f);
                    wallRight.transform.localPosition = new Vector3(-6f, 0.952f, -8.16f);
                    Transform beams = wallRight.transform.Find("Beams");
                    Transform wallMesh = wallRight.transform.Find("Wall");
                    if (beams != null) beams.gameObject.SetActive(false);
                    if (wallMesh == null && beams != null) beams.gameObject.SetActive(true);
                }

                // ── 4. Disable window objects from wall prefabs ──
                var leftWin = GameObject.Find("left_window");
                if (leftWin != null) leftWin.SetActive(false);
                var rightWin = GameObject.Find("right_window");
                if (rightWin != null) rightWin.SetActive(false);
                var floorWin = GameObject.Find("floor_window");
                if (floorWin != null) floorWin.SetActive(false);

                // ── 5. DestroyStuff ──
                // Disable vanilla interior mesh/collider (don't Destroy — items might be parented)
                if (vanilaSI != null)
                {
                    var mr = vanilaSI.GetComponent<MeshRenderer>();
                    if (mr != null) mr.enabled = false;
                    var mc = vanilaSI.GetComponent<MeshCollider>();
                    if (mc != null) mc.enabled = false;
                }
                if (vanilaSR != null) UnityEngine.Object.Destroy(vanilaSR);
                if (vanilaSRP != null) UnityEngine.Object.Destroy(vanilaSRP);
                if (vanilaCatwalk != null) UnityEngine.Object.Destroy(vanilaCatwalk);
                if (vanilaCatwalkRLB != null) UnityEngine.Object.Destroy(vanilaCatwalkRLB);
                if (vanilaCatwalkRL != null) UnityEngine.Object.Destroy(vanilaCatwalkRL);
                if (vanilaPosters != null) UnityEngine.Object.Destroy(vanilaPosters);

                // Railing collider
                GameObject railing = GameObject.Find("HangarShip/Railing");
                if (railing != null) UnityEngine.Object.Destroy(railing);

                // ── 6. Move objects (exact clones of upstream CreateLeftSide / CreateBothSides / CreateRightSide) ──
                switch (side)
                {
                    case WiderShipSide.Left:
                        MoveLeftSide();
                        break;
                    case WiderShipSide.Right:
                        MoveRightSide();
                        break;
                    default:
                        MoveBothSides();
                        break;
                }

                // ── 7. Copy lamps for extended sides (from LightPatches.cs) ──
                string lightsPath = "Environment/HangarShip/ShipElectricLights/";
                if (!twoStoryActive)
                {
                    string[] lampNames = new string[6] { "HangingLamp (3)", "HangingLamp (4)", "Area Light (4)", "Area Light (5)", "Area Light (8)", "Area Light (7)" };
                    if (side != WiderShipSide.Right)
                    {
                        foreach (string lamp in lampNames)
                        {
                            GameObject lampObj = GameObject.Find(lightsPath + lamp);
                            if (lampObj != null)
                            {
                                GameObject copy = UnityEngine.Object.Instantiate(lampObj, lampObj.transform.parent);
                                copy.transform.position += new Vector3(0f, 0f, -4.5f);
                                copy.name = lamp + "_left";
                            }
                        }
                    }
                    if (side != WiderShipSide.Left)
                    {
                        foreach (string lamp in lampNames)
                        {
                            GameObject lampObj = GameObject.Find(lightsPath + lamp);
                            if (lampObj != null)
                            {
                                GameObject copy = UnityEngine.Object.Instantiate(lampObj, lampObj.transform.parent);
                                copy.transform.position += new Vector3(0f, 0f, 4.5f);
                                copy.name = lamp + "_right";
                            }
                        }
                    }
                }

                // Cache lamp materials for the ShipLights patch
                GameObject hangingLamp3 = GameObject.Find(lightsPath + "HangingLamp (3)");
                if (hangingLamp3 != null)
                {
                    var rend = hangingLamp3.GetComponent<MeshRenderer>();
                    if (rend != null)
                    {
                        CachedLampMaterials = rend.materials;
                        if (CachedLampMaterials.Length > 3) CachedBulbOnMat = CachedLampMaterials[3];
                        if (CachedLampMaterials.Length > 0) CachedBulbOffMat = CachedLampMaterials[0];
                    }
                }

                // ── 8. Decorative objects ──
                // Wall-mounted objects are placed by LayoutFixer after all layout pieces are
                // instantiated; they are not moved here.
                ShipLayoutBootstrap.Log?.LogInfo("[ShipLayout] Wider layout applied; wall-mounted object placement will be corrected by post-layout fixer.");

                ShipLayoutBootstrap.Log?.LogInfo($"[ShipLayout] Wider ship layout applied: side {side}, root {hull.name}.");
                return true;
            }

            // Upstream CreateBothSides.
            private static void MoveBothSides()
            {
                SetLocalPosition(LiveFind("ShipDoorClosed", "Environment/HangarShip/ReverbTriggers/"), new Vector3(7.3f, 0f, -0.25f));
                SetLocalScale(LiveFind("ShipDoorClosed", "Environment/HangarShip/ReverbTriggers/"), new Vector3(16f, 1.76f, 15.5f));
                SetLocalPosition(LiveFind("ShipDoorOpened", "Environment/HangarShip/ReverbTriggers/"), new Vector3(7.3f, 0f, -0.25f));
                SetLocalScale(LiveFind("ShipDoorOpened", "Environment/HangarShip/ReverbTriggers/"), new Vector3(16f, 1.76f, 15.5f));

                SetLocalPosition(LiveFind("OutsideShip (1)", "Environment/HangarShip/ReverbTriggers/"), new Vector3(-2.519711f, 0f, -3.763971f));
                SetLocalScale(LiveFind("OutsideShip (1)", "Environment/HangarShip/ReverbTriggers/"), new Vector3(2.4f, 1.7614f, 1.064288f));
                SetLocalPosition(LiveFind("OutsideShip (2)", "Environment/HangarShip/ReverbTriggers/"), new Vector3(2.304527f, 3.1895f, 8.89f));
                SetLocalPosition(LiveFind("OutsideShip (3)", "Environment/HangarShip/ReverbTriggers/"), new Vector3(14.13f, 3.1895f, 6.08f));

                SetLocalPosition(LiveFind("VentEntrance", "Environment/HangarShip/"), new Vector3(-1.37f, 0.567f, 0.721f));

                RotateInPlace(LiveFind("ChargeStation", "Environment/HangarShip/ShipModels2b/"), Vector3.up, -60f);
                SetLocalPosition(LiveFind("ChargeStation", "Environment/HangarShip/ShipModels2b/"), new Vector3(4.201f, 1.25f, -3.774f));

                SetLocalPosition(LiveFind("Light (3)", "Environment/HangarShip/ShipModels2b/"), new Vector3(3f, 3.13f, -3.1f));
                SetLocalPosition(LiveFind("Light (1)", "Environment/HangarShip/ShipModels2b/"), new Vector3(4.742f, 3.249997f, -10.823f));
                RotateInPlace(LiveFind("Light (3)", "Environment/HangarShip/ShipModels2b/"), Vector3.up, -85f);

                SetLocalPosition(LiveFind("LadderShort", "Environment/HangarShip/"), new Vector3(6.568f, -2.58f, 2f));
                SetLocalAngles(LiveFind("LadderShort", "Environment/HangarShip/"), new Vector3(0f, 120f, 0f));

                SetLocalPosition(LiveFind("LadderShort (1)", "Environment/HangarShip/"), new Vector3(-6.93f, -2.58f, -16.156f));

                SetLocalPosition(LiveFind("HangarDoorButtonPanel", "Environment/HangarShip/AnimatedShipDoor/"), new Vector3(6.412f, 2.546f, -3.328f));
                SetLocalAngles(LiveFind("HangarDoorButtonPanel", "Environment/HangarShip/AnimatedShipDoor/"), new Vector3(90f, 0f, 0f));

                SetLocalPosition(LiveFind("SingleScreen", "Environment/HangarShip/ShipModels2b/MonitorWall/"), new Vector3(-3.7253f, -1.017f, 1.9057f));
                SetLocalAngles(LiveFind("SingleScreen", "Environment/HangarShip/ShipModels2b/MonitorWall/"), new Vector3(-90f, -90f, -28f));

                SetLocalPosition(LiveFind("Cube.005", "Environment/HangarShip/"), new Vector3(5.027f, 3.469644f, -2.696f));
                SetLocalPosition(LiveFind("Cube.006", "Environment/HangarShip/"), new Vector3(4.724743f, 3.469644f, -2.696f));

                SetLocalPosition(LiveFind("LeavingShip (3)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(-2.817f, 3.2812f, -5.797956f));
                SetLocalScale(LiveFind("LeavingShip (3)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(2.983845f, 12.2338f, 0.8325825f));
                GameObject leaving6 = GameObject.Find("Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/LeavingShip (6)");
                if (leaving6 != null) leaving6.SetActive(false);

                SetChildToParent(LiveFind("Pipework2.002", "Environment/HangarShip/"), LiveFind("SideMachineryLeft", "Environment/HangarShip/"));
                SetLocalPosition(LiveFind("SideMachineryLeft", "Environment/HangarShip/"), new Vector3(8.304f, 1.6f, -2.597f));
                SetLocalAngles(LiveFind("SideMachineryLeft", "Environment/HangarShip/"), new Vector3(180f, 90f, -90f));
                SetLocalScale(LiveFind("SideMachineryLeft", "Environment/HangarShip/"), new Vector3(0.5793436f, 0.4392224f, 0.1953938f));

                SetChildToParent(LiveFind("MeterBoxDevice.001", "Environment/HangarShip/"), LiveFind("SideMachineryRight", "Environment/HangarShip/"));
                SetLocalPosition(LiveFind("SideMachineryRight", "Environment/HangarShip/"), new Vector3(-4f, 1.947363f, 1.08f));

                AddLocalPosition(LiveFind("OutsideShipRoom", "Environment/HangarShip/"), new Vector3(0f, 0f, 5f));
                SetLocalPosition(LiveFind("CatwalkUnderneathSupports", "Environment/HangarShip/"), new Vector3(-7.093815f, -0.1557276f, -2.39f));

                SetLocalPosition(LiveFind("ShipInnerRoomBoundsTrigger", "Environment/HangarShip/"), new Vector3(1.4367f, 1.781f, -6.64f));
                SetLocalScale(LiveFind("ShipInnerRoomBoundsTrigger", "Environment/HangarShip/"), new Vector3(17.52326f, 5.341722f, 16f));

                SetLocalPosition(LiveFind("ShipBoundsTrigger", "Environment/HangarShip/"), new Vector3(1.4908f, 4.1675f, -6.73f));
                SetLocalScale(LiveFind("ShipBoundsTrigger", "Environment/HangarShip/"), new Vector3(23.75926f, 10.11447f, 22f));

                SetLocalPosition(LiveFind("GiantCylinderMagnet", "Environment/HangarShip/"), new Vector3(-0.08f, 2.46f, -14.72f));

                GameObject wallIns = GameObject.Find("Environment/HangarShip/WallInsulator");
                if (wallIns != null) wallIns.SetActive(false);
                GameObject wallIns2 = GameObject.Find("Environment/HangarShip/WallInsulator2");
                if (wallIns2 != null) wallIns2.SetActive(false);
            }

            // Upstream CreateLeftSide (Wider Ship 1.4.3), in its order. Railing goes in Apply.
            private static void MoveLeftSide()
            {
                SetLocalPosition(LiveFind("LadderShort (1)", "Environment/HangarShip/"), new Vector3(-6.93f, -2.58f, -16.156f));
                SetLocalPosition(LiveFind("ShipInnerRoomBoundsTrigger", "Environment/HangarShip/"), new Vector3(1.4367f, 1.781f, -9.1742f));
                SetLocalScale(LiveFind("ShipInnerRoomBoundsTrigger", "Environment/HangarShip/"), new Vector3(17.52326f, 5.341722f, 11f));
                SetChildToParent(LiveFind("Pipework2.002", "Environment/HangarShip/"), LiveFind("SideMachineryLeft", "Environment/HangarShip/"));
                SetLocalPosition(LiveFind("SideMachineryLeft", "Environment/HangarShip/"), new Vector3(8.304f, 1.6f, -2.597f));
                SetLocalAngles(LiveFind("SideMachineryLeft", "Environment/HangarShip/"), new Vector3(180f, 90f, -90f));
                SetLocalPosition(LiveFind("GiantCylinderMagnet", "Environment/HangarShip/"), new Vector3(-0.08f, 2.46f, -14.72f));

                SetLocalPosition(LiveFind("ShipDoorClosed", "Environment/HangarShip/ReverbTriggers/"), new Vector3(7.3f, 0f, -2.3f));
                SetLocalScale(LiveFind("ShipDoorClosed", "Environment/HangarShip/ReverbTriggers/"), new Vector3(16f, 1.76f, 10.5f));
                SetLocalPosition(LiveFind("ShipDoorOpened", "Environment/HangarShip/ReverbTriggers/"), new Vector3(7.3f, 0f, -2.3f));
                SetLocalScale(LiveFind("ShipDoorOpened", "Environment/HangarShip/ReverbTriggers/"), new Vector3(16f, 1.76f, 10.5f));

                SetLocalPosition(LiveFind("OutsideShip (1)", "Environment/HangarShip/ReverbTriggers/"), new Vector3(-2.519711f, 0f, -3.763971f));
                SetLocalScale(LiveFind("OutsideShip (1)", "Environment/HangarShip/ReverbTriggers/"), new Vector3(2.4f, 1.7614f, 1.064288f));

                SetLocalPosition(LiveFind("LeavingShip (2)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(-5.030502f, 3.2812f, -1.4f));
                SetLocalScale(LiveFind("LeavingShip (2)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(0.8544563f, 12.2338f, 15.21f));
                SetLocalPosition(LiveFind("LeavingShip (3)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(-1.187546f, 3.2812f, -8.83f));
                SetLocalScale(LiveFind("LeavingShip (3)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(5.967689f, 12.2338f, 0.8325825f));

                SetLocalPosition(LiveFind("VentEntrance", "Environment/HangarShip/"), new Vector3(1.5f, 1f, -4.25f));

                RotateInPlace(LiveFind("ChargeStation", "Environment/HangarShip/ShipModels2b/"), Vector3.up, -61.5f);
                SetLocalPosition(LiveFind("ChargeStation", "Environment/HangarShip/ShipModels2b/"), new Vector3(4.194f, 1.25f, -3.788f));

                SetLocalPosition(LiveFind("Light (3)", "Environment/HangarShip/ShipModels2b/"), new Vector3(3f, 3.13f, -3.1f));
                SetLocalPosition(LiveFind("Light (1)", "Environment/HangarShip/ShipModels2b/"), new Vector3(4.742f, 3.249997f, -10.823f));
                RotateInPlace(LiveFind("Light (3)", "Environment/HangarShip/ShipModels2b/"), Vector3.up, -85f);

                GameObject leaving6 = GameObject.Find("Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/LeavingShip (6)");
                if (leaving6 != null) leaving6.SetActive(false);

                SetLocalPosition(LiveFind("LightSwitchContainer", "Environment/HangarShip/"), new Vector3(1.5f, 2f, -4.25f));

                GameObject wallIns2 = GameObject.Find("Environment/HangarShip/WallInsulator2");
                if (wallIns2 != null) wallIns2.SetActive(false);

                SetLocalPosition(LiveFind("ShipBoundsTrigger", "Environment/HangarShip/"), new Vector3(1.4908f, 4.1675f, -8f));
                SetLocalScale(LiveFind("ShipBoundsTrigger", "Environment/HangarShip/"), new Vector3(23.75926f, 10.11447f, 14f));

                SetLocalPosition(LiveFind("HangarDoorButtonPanel", "Environment/HangarShip/AnimatedShipDoor/"), new Vector3(-5.59f, 2.188215f, -4.323f));
                SetLocalAngles(LiveFind("HangarDoorButtonPanel", "Environment/HangarShip/AnimatedShipDoor/"), new Vector3(90f, 0f, 0f));

                SetLocalAngles(LiveFind("SingleScreen", "Environment/HangarShip/ShipModels2b/MonitorWall/"), new Vector3(-90f, -90f, -28f));
                SetLocalPosition(LiveFind("SingleScreen", "Environment/HangarShip/ShipModels2b/MonitorWall/"), new Vector3(-13.803f, -1.4f, -0.756f));
            }

            // Upstream CreateRightSide (Wider Ship 1.4.3), in its order. Railing goes in Apply.
            private static void MoveRightSide()
            {
                SetLocalPosition(LiveFind("Cube.005", "Environment/HangarShip/"), new Vector3(5.027f, 3.469644f, -2.696f));
                SetLocalPosition(LiveFind("Cube.006", "Environment/HangarShip/"), new Vector3(4.724743f, 3.469644f, -2.696f));

                SetLocalPosition(LiveFind("ShipDoorClosed", "Environment/HangarShip/ReverbTriggers/"), new Vector3(7.3f, 0f, 2.4f));
                SetLocalScale(LiveFind("ShipDoorClosed", "Environment/HangarShip/ReverbTriggers/"), new Vector3(16f, 1.76f, 10.5f));
                SetLocalPosition(LiveFind("ShipDoorOpened", "Environment/HangarShip/ReverbTriggers/"), new Vector3(7.3f, 0f, 2.4f));
                SetLocalScale(LiveFind("ShipDoorOpened", "Environment/HangarShip/ReverbTriggers/"), new Vector3(16f, 1.76f, 10.5f));

                AddLocalPosition(LiveFind("OutsideShipRoom", "Environment/HangarShip/"), new Vector3(0f, 0f, 5f));

                SetLocalPosition(LiveFind("Light", "Environment/HangarShip/ShipModels2b/"), new Vector3(-8.672f, 3.13f, -3.295f));
                SetLocalAngles(LiveFind("Light", "Environment/HangarShip/ShipModels2b/"), new Vector3(-90f, 0f, -120f));
                SetLocalPosition(LiveFind("Light (2)", "Environment/HangarShip/ShipModels2b/"), new Vector3(-9.911f, 3.25f, -11.063f));

                SetLocalPosition(LiveFind("LeavingShip (1)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(0.8309021f, 3.2812f, 11.34f));
                SetLocalPosition(LiveFind("LeavingShip (4)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(13.72397f, 3.2812f, 12.72f));
                SetLocalPosition(LiveFind("LeavingShip (2)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(-5.030502f, 3.2812f, 2.8f));
                SetLocalScale(LiveFind("LeavingShip (2)", "Environment/HangarShip/ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/"), new Vector3(0.8544563f, 12.2338f, 15.21f));

                SetLocalPosition(LiveFind("OutsideShip (2)", "Environment/HangarShip/ReverbTriggers/"), new Vector3(2.304527f, 3.1895f, 8.89f));
                SetLocalPosition(LiveFind("OutsideShip (3)", "Environment/HangarShip/ReverbTriggers/"), new Vector3(14.13f, 3.1895f, 6.08f));

                SetLocalPosition(LiveFind("LadderShort", "Environment/HangarShip/"), new Vector3(6.568f, -2.58f, 2f));
                SetLocalAngles(LiveFind("LadderShort", "Environment/HangarShip/"), new Vector3(0f, 120f, 0f));

                SetLocalPosition(LiveFind("Cube.005 (2)", "Environment/HangarShip/ShipModels2b/"), new Vector3(-5.92f, 1.907f, -1.103f));
                SetLocalPosition(LiveFind("Cube.005 (1)", "Environment/HangarShip/ShipModels2b/"), new Vector3(0.674f, 3.2079f, 0.8735f));
                RotateInPlace(LiveFind("Cube.005 (1)", "Environment/HangarShip/ShipModels2b/"), Vector3.up, 180f);

                SetLocalPosition(LiveFind("ShipBoundsTrigger", "Environment/HangarShip/"), new Vector3(1.4908f, 4.1675f, -4.157f));
                SetLocalScale(LiveFind("ShipBoundsTrigger", "Environment/HangarShip/"), new Vector3(23.75926f, 10.11447f, 14f));
                SetLocalPosition(LiveFind("ShipInnerRoomBoundsTrigger", "Environment/HangarShip/"), new Vector3(1.4367f, 1.781f, -4.1242f));
                SetLocalScale(LiveFind("ShipInnerRoomBoundsTrigger", "Environment/HangarShip/"), new Vector3(17.52326f, 5.341722f, 11f));

                GameObject wallIns = GameObject.Find("Environment/HangarShip/WallInsulator");
                if (wallIns != null) wallIns.SetActive(false);

                SetChildToParent(LiveFind("MeterBoxDevice.001", "Environment/HangarShip/"), LiveFind("SideMachineryRight", "Environment/HangarShip/"));
                SetLocalPosition(LiveFind("SideMachineryRight", "Environment/HangarShip/"), new Vector3(-4f, 1.947363f, 1.08f));
            }

            // Live scene lookup: every Wider pose call resolves its object by this path.
            private static GameObject LiveFind(string objName, string pathToObj) => GameObject.Find(pathToObj + objName);

            private static void SetChildToParent(GameObject child, GameObject parent)
            {
                if (child != null && parent != null)
                    child.transform.SetParent(parent.transform, worldPositionStays: true);
            }

            private static void DestroyExtendedLightCopies()
            {
                Transform lightsRoot = GameObject.Find("Environment/HangarShip/ShipElectricLights")?.transform;
                if (lightsRoot == null) return;

                for (int i = lightsRoot.childCount - 1; i >= 0; i--)
                {
                    Transform child = lightsRoot.GetChild(i);
                    if (child == null) continue;
                    if (child.name.EndsWith("_left", StringComparison.OrdinalIgnoreCase) ||
                        child.name.EndsWith("_right", StringComparison.OrdinalIgnoreCase))
                    {
                        ShipLayoutBootstrap.Log?.LogInfo($"[ShipLayout] Destroying wider light copy for 2Story compatibility: {child.name}");
                        UnityEngine.Object.Destroy(child.gameObject);
                    }
                }
            }
        }
    }
}
