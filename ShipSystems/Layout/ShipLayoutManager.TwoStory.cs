using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal static partial class ShipLayoutManager
    {
        // ─────────────────────────────────────────────────────────────────
        // Two-Story Ship Application
        // Adapted from 2StoryShip audit (HarmonyPatches.cs, Setup.cs)
        // ─────────────────────────────────────────────────────────────────
        private static class TwoStoryApplicator
        {
            internal static bool Apply(Transform ship, bool widerActive, bool convertingFromRuntimeWider, WiderShipSide priorWiderSide)
            {
                if (_twoStoryBundle == null)
                {
                    ShipLayoutBootstrap.Log?.LogError("[ShipLayout] TwoStory bundle missing; cannot apply two-story layout.");
                    return false;
                }

                DestroyOldIfExists("MelanieShip_LGU");
                DestroyOldIfExists("MelanieShip");
                DestroyOldIfExists("MelanieShipFloor2");
                DestroyOldIfExists("Windows");
                DestroyOldIfExists("ShipInsideBoth");
                DestroyOldIfExists("Catwalk1");

                GameObject vanillaInside = Find(ship, "ShipInside");
                if (vanillaInside == null)
                {
                    ShipLayoutBootstrap.Log?.LogWarning("[ShipLayout] TwoStory: ShipInside not found; layout may already be applied.");
                    return ship != null && ship.Find("MelanieShip_LGU") != null;
                }

                // Choose prefab based on whether wider is already active
                string prefabName = widerActive
                    ? "Assets/Melanie2StoryShip/Prefab/ShipInsideWider.prefab"
                    : "Assets/Melanie2StoryShip/Prefab/ShipInside.prefab";
                GameObject prefab = LoadPrefab(_twoStoryBundle, prefabName);
                if (prefab == null)
                {
                    ShipLayoutBootstrap.Log?.LogError($"[ShipLayout] TwoStory: prefab '{prefabName}' not found in bundle.");
                    return false;
                }

                GameObject melShip = UnityEngine.Object.Instantiate(prefab, vanillaInside.transform.position, vanillaInside.transform.rotation, ship);
                melShip.name = "MelanieShip_LGU";

                if (widerActive)
                {
                    GameObject placeholder = new GameObject("ShipInsideBoth");
                    placeholder.transform.SetParent(ship, worldPositionStays: false);
                }

                // Build material reference array (audit: matRef)
                Material[] matRef = BuildMaterialRef(ship, vanillaInside);

                // Apply materials to named sub-meshes if present
                ApplyMaterial(melShip.transform, "FloorWindow0", matRef, 0, 2);
                ApplyMaterial(melShip.transform, "RoofWindow0", matRef, 0, 2);
                ApplyMaterial(melShip.transform, "MelWindow0", matRef, 0, 2);
                ApplyMaterial(melShip.transform, "MelWindow1", matRef, 0, 2);
                ApplyMaterial(melShip.transform, "MelWindow2", matRef, 0, 2);

                // Disable vanilla interior and poster
                vanillaInside.SetActive(false);
                GameObject plane = Find(ship, "Plane.001");
                if (plane != null) plane.transform.localScale = Vector3.zero;

                // Adjust ship bounds (audit: HarmonyPatches PreStart)
                AdjustBounds(ship, widerActive);

                // Move ship objects (audit: Setup.ShipSetup)
                MoveTwoStoryObjects(ship, widerActive, convertingFromRuntimeWider, priorWiderSide);

                GameObject catwalk = CreateTwoStoryCatwalk(melShip, matRef, widerActive);
                ConfigureTwoStoryMeshesAndMaterials(melShip, matRef, widerActive);
                ConfigureTwoStoryLighting(ship, widerActive);
                if (catwalk != null)
                    ApplyMaterialSet(catwalk.transform, "Detail", new[] { matRef[3] }, 3);

                // Navmesh / OffMeshLinks (audit: HarmonyPatches RemoveNav0)
                AdjustTwoStoryNavmesh(ship, widerActive);

                ShipLayoutBootstrap.Log?.LogInfo("[ShipLayout] Two-story ship layout applied.");
                return true;
            }

            private static Material[] BuildMaterialRef(Transform ship, GameObject vanillaInside)
            {
                Material[] baseMats = new Material[0];
                var insideRend = vanillaInside.GetComponent<MeshRenderer>();
                if (insideRend != null) baseMats = insideRend.sharedMaterials;

                Material railMat = _twoStoryBundle.LoadAsset<Material>("Assets/Melanie2StoryShip/Material/Rail.mat");
                Material wood0Mat = _twoStoryBundle.LoadAsset<Material>("Assets/Melanie2StoryShip/Material/Wood0.mat");
                Material wood1Mat = _twoStoryBundle.LoadAsset<Material>("Assets/Melanie2StoryShip/Material/Wood1.mat");
                Material blackRubberMat = _twoStoryBundle.LoadAsset<Material>("Assets/Melanie2StoryShip/Material/BlackRubber.mat");
                Material glassMat = _twoStoryBundle.LoadAsset<Material>("Assets/Melanie2StoryShip/Material/Glass.mat");
                Material invisMat = _twoStoryBundle.LoadAsset<Material>("Assets/Melanie2StoryShip/Material/Invis.mat");

                Material catwalkMat = null;
                var catwalk = Find(ship, "CatwalkShip");
                if (catwalk != null)
                {
                    var rend = catwalk.GetComponent<MeshRenderer>();
                    if (rend != null && rend.sharedMaterials.Length > 0)
                        catwalkMat = rend.sharedMaterials[0];
                }

                if (catwalkMat == null)
                    catwalkMat = CachedCatwalkMaterial;

                return new Material[10]
                {
                    baseMats.Length > 0 ? baseMats[0] : null,
                    baseMats.Length > 1 ? baseMats[1] : null,
                    baseMats.Length > 2 ? baseMats[2] : null,
                    railMat,
                    wood0Mat,
                    wood1Mat,
                    blackRubberMat,
                    catwalkMat,
                    glassMat,
                    invisMat
                };
            }

            private static void ConfigureTwoStoryMeshesAndMaterials(GameObject melShip, Material[] matRef, bool widerActive)
            {
                if (melShip == null || matRef == null) return;

                int wider = widerActive ? 1 : 0;
                const int layout = 0;
                const int detailStyle = 0;
                const int railStyle = 0;

                ApplyMaterial(melShip.transform, "Catwalk0", matRef, 7);
                ApplyMaterialSet(melShip.transform, "Detail", new[] { matRef[3], matRef[6], matRef[2], matRef[1] }, 2);
                ApplyMaterial(melShip.transform, "Detail0", matRef, 2);
                ApplyMaterial(melShip.transform, "Floor0", matRef, 2);
                ApplyMaterialSet(melShip.transform, "Floor1", new[] { matRef[2], matRef[1] }, 2);
                ApplyMaterial(melShip.transform, "Rail0", matRef, 3);
                ApplyMaterialSet(melShip.transform, "Roof0", new[] { matRef[0], matRef[2] }, 0);
                ApplyMaterial(melShip.transform, "WallOut", matRef, 0);
                ApplyMaterial(melShip.transform, "WallIn", matRef, 1);

                AssignMesh(melShip.transform, "Floor1",
                    $"Assets/Melanie2StoryShip/Mesh/Floor1.{wider}.{layout}.0.mesh",
                    assignFilter: true,
                    assignCollider: true);
                AssignMesh(melShip.transform, "Detail",
                    $"Assets/Melanie2StoryShip/Mesh/NoClip0.{wider}.{layout}.{detailStyle}.mesh",
                    assignFilter: true,
                    assignCollider: false);
                AssignMesh(melShip.transform, "Detail",
                    $"Assets/Melanie2StoryShip/Mesh/Clip0.{wider}.{layout}.0.mesh",
                    assignFilter: false,
                    assignCollider: true);
                AssignMesh(melShip.transform, "Rail0",
                    $"Assets/Melanie2StoryShip/Mesh/NoClip1.{wider}.{layout}.{railStyle}.mesh",
                    assignFilter: true,
                    assignCollider: false);

                if (widerActive)
                {
                    AssignMesh(melShip.transform, "Rail1",
                        $"Assets/Melanie2StoryShip/Mesh/NoClip2.1.{layout}.{railStyle}.mesh",
                        assignFilter: true,
                        assignCollider: false);
                    AssignMesh(melShip.transform, "Rail1",
                        $"Assets/Melanie2StoryShip/Mesh/Clip1.1.{layout}.0.mesh",
                        assignFilter: false,
                        assignCollider: true);
                    ApplyMaterial(melShip.transform, "Rail1", matRef, 3);
                }
            }

            private static GameObject CreateTwoStoryCatwalk(GameObject melShip, Material[] matRef, bool widerActive)
            {
                if (melShip == null) return null;

                string prefabPath = widerActive
                    ? "Assets/Melanie2StoryShip/Prefab/ShipWiderCatwalk0.prefab"
                    : "Assets/Melanie2StoryShip/Prefab/ShipCatwalk0.prefab";
                GameObject prefab = LoadPrefab(_twoStoryBundle, prefabPath);
                if (prefab == null)
                {
                    ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] TwoStory catwalk prefab missing: {prefabPath}");
                    return null;
                }

                GameObject catwalk = UnityEngine.Object.Instantiate(prefab, melShip.transform.position, melShip.transform.rotation, melShip.transform);
                catwalk.name = "Catwalk1";
                if (matRef != null)
                    ApplyMaterialSet(catwalk.transform, "Detail", new[] { matRef[3] }, 3);
                return catwalk;
            }

            private static void ConfigureTwoStoryLighting(Transform ship, bool widerActive)
            {
                if (ship == null) return;

                DestroyNamedChild(ship, "ShipElectricLights/2StoryLight0");
                DestroyNamedChild(ship, "ShipElectricLights/2StoryLight1");
                DestroyNamedChild(ship, "ShipElectricLights/2StoryLight2");
                DestroyNamedChild(ship, "ShipElectricLights/2StoryLight3");
                DestroyNamedChild(ship, "ShipElectricLights/2StorySpotlight0");
                DestroyNamedChild(ship, "ShipElectricLights/2StorySpotlight1");
                DestroyNamedChild(ship, "ShipElectricLights/2StorySpotlight2");
                DestroyNamedChild(ship, "ShipElectricLights/2StorySpotlight3");
                DestroyNamedChild(ship, "ShipElectricLights/2StoryLamp0");
                DestroyNamedChild(ship, "ShipElectricLights/2StoryLamp1");
                DestroyNamedChild(ship, "ShipElectricLights/2StoryLamp2");
                DestroyNamedChild(ship, "ShipElectricLights/2StoryLamp3");

                if (widerActive)
                {
                    CloneLocal(ship, "ShipElectricLights/Area Light (4)", "2StoryLight0", new Vector3(850f, 0f, 433f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (4)", "2StoryLight1", new Vector3(-600f, 0f, 433f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (4)", "2StoryLight2", new Vector3(850f, -720f, -77f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (4)", "2StoryLight3", new Vector3(-600f, -720f, -77f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (7)", "2StorySpotlight0", new Vector3(850f, 0f, 433f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (7)", "2StorySpotlight1", new Vector3(-600f, 0f, 433f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (7)", "2StorySpotlight2", new Vector3(850f, -720f, -77f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (7)", "2StorySpotlight3", new Vector3(-600f, -720f, -77f));
                    CloneLocal(ship, "ShipElectricLights/HangingLamp (3)", "2StoryLamp0", new Vector3(850f, 0f, 500f));
                    CloneLocal(ship, "ShipElectricLights/HangingLamp (3)", "2StoryLamp1", new Vector3(-600f, 0f, 500f));
                    CloneLocal(ship, "ShipElectricLights/HangingLamp (3)", "2StoryLamp2", new Vector3(850f, -720f, 0f));
                    CloneLocal(ship, "ShipElectricLights/HangingLamp (3)", "2StoryLamp3", new Vector3(-600f, -720f, 0f));

                    ScaleLightRange(ship, "ShipElectricLights/2StoryLight0", 4f);
                    ScaleLightRange(ship, "ShipElectricLights/2StoryLight1", 4f);
                    ScaleLightRange(ship, "ShipElectricLights/2StorySpotlight0", 4f);
                    ScaleLightRange(ship, "ShipElectricLights/2StorySpotlight1", 4f);
                }
                else
                {
                    CloneLocal(ship, "ShipElectricLights/Area Light (3)", "2StoryLight0", new Vector3(800f, 0f, 500f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (3)", "2StoryLight1", new Vector3(-600f, 0f, 500f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (7)", "2StorySpotlight0", new Vector3(800f, 0f, 315f));
                    CloneLocal(ship, "ShipElectricLights/Area Light (7)", "2StorySpotlight1", new Vector3(-600f, 0f, 315f));
                    CloneLocal(ship, "ShipElectricLights/HangingLamp (2)", "2StoryLamp0", new Vector3(800f, 0f, 500f));
                    CloneLocal(ship, "ShipElectricLights/HangingLamp (2)", "2StoryLamp1", new Vector3(-600f, 0f, 500f));
                    ScaleLightRange(ship, "ShipElectricLights/2StoryLight0", 2f);
                }
            }

            private static void CloneLocal(Transform ship, string sourcePath, string newName, Vector3 localPosition)
            {
                GameObject source = Find(ship, sourcePath);
                if (source == null || source.transform.parent == null) return;
                Transform existing = source.transform.parent.Find(newName);
                if (existing != null) UnityEngine.Object.Destroy(existing.gameObject);
                GameObject clone = UnityEngine.Object.Instantiate(source, source.transform.parent);
                clone.name = newName;
                clone.transform.localPosition = localPosition;
                clone.SetActive(true);
                Light light = clone.GetComponent<Light>();
                if (light != null) light.enabled = true;
                MeshRenderer renderer = clone.GetComponent<MeshRenderer>();
                if (renderer != null) renderer.enabled = true;
            }

            private static void SetSprite(Transform ship, string path, string spriteAssetPath)
            {
                GameObject go = Find(ship, path);
                SpriteRenderer renderer = go != null ? go.GetComponent<SpriteRenderer>() : null;
                Sprite sprite = _twoStoryBundle.LoadAsset<Sprite>(spriteAssetPath);
                if (renderer != null && sprite != null) renderer.sprite = sprite;
            }

            private static void ScaleLightRange(Transform ship, string path, float multiplier)
            {
                GameObject go = Find(ship, path);
                Light light = go != null ? go.GetComponent<Light>() : null;
                if (light != null) light.range *= multiplier;
            }

            private static void DestroyNamedChild(Transform ship, string path)
            {
                GameObject go = Find(ship, path);
                if (go != null) UnityEngine.Object.Destroy(go);
            }

            private static void ApplyMaterial(Transform parent, string childName, Material[] matRef, int index)
            {
                if (matRef == null || index < 0 || index >= matRef.Length) return;
                ApplyMaterialSet(parent, childName, new[] { matRef[index] }, index);
            }

            private static void ApplyMaterialSet(Transform parent, string childName, Material[] mats, int tagIndex)
            {
                if (parent == null || mats == null) return;
                Transform t = parent.Find(childName);
                if (t == null) return;

                MeshRenderer rend = t.GetComponent<MeshRenderer>();
                if (rend == null) return;

                rend.sharedMaterials = mats;
                t.gameObject.tag = MaterialTagForIndex(tagIndex);
            }

            private static string MaterialTagForIndex(int index)
            {
                switch (index)
                {
                    case 4:
                    case 5:
                    case 8:
                        return "Wood";
                    case 6:
                    case 9:
                        return "Untagged";
                    case 7:
                        return "Catwalk";
                    default:
                        return "Aluminum";
                }
            }

            private static void AssignMesh(Transform parent, string childName, string meshAssetPath, bool assignFilter, bool assignCollider)
            {
                if (parent == null || string.IsNullOrWhiteSpace(meshAssetPath)) return;
                Transform t = parent.Find(childName);
                if (t == null) return;

                Mesh mesh = _twoStoryBundle.LoadAsset<Mesh>(meshAssetPath);
                if (mesh == null)
                {
                    ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] TwoStory mesh missing: {meshAssetPath}");
                    return;
                }

                if (assignFilter)
                {
                    MeshFilter filter = t.GetComponent<MeshFilter>();
                    if (filter != null) filter.sharedMesh = mesh;
                }

                if (assignCollider)
                {
                    MeshCollider collider = t.GetComponent<MeshCollider>();
                    if (collider != null)
                    {
                        collider.sharedMesh = mesh;
                        collider.enabled = true;
                        collider.isTrigger = false;
                    }
                }
            }

            private static void ApplyMaterial(Transform parent, string childName, Material[] mats, int hullIndex, int floorIndex)
            {
                if (parent == null || mats == null) return;
                Transform t = parent.Find(childName);
                if (t == null) return;
                var rend = t.GetComponent<MeshRenderer>();
                if (rend == null) return;
                rend.sharedMaterials = new Material[]
                {
                    mats.Length > hullIndex ? mats[hullIndex] : null,
                    mats.Length > floorIndex ? mats[floorIndex] : null
                };
            }

            private static void AdjustBounds(Transform ship, bool widerActive)
            {
                BoxCollider bounds = FindCollider(ship, "ShipBoundsTrigger");
                BoxCollider inner = FindCollider(ship, "ShipInnerRoomBoundsTrigger");
                BoxCollider strict = FindCollider(ship, "ShipStrictInnerRoomBoundsTrigger");

                if (widerActive)
                {
                    ApplyLocal(bounds, new Vector3(1.5f, 9.2f, -6.2f), new Vector3(23.8f, 20.2f, 22.5f));
                    ApplyLocal(inner, new Vector3(1.4f, 6.8f, -6.7f), new Vector3(17.6f, 15.4f, 17f));
                    ApplyLocal(strict, new Vector3(1.3f, 6.6f, -6.7f), new Vector3(15.7f, 14f, 14f));
                }
                else
                {
                    ApplyLocal(bounds, new Vector3(1.5f, 9.2f, -5.2f), new Vector3(23.8f, 20.2f, 14.5f));
                    ApplyLocal(inner, new Vector3(1.4f, 6.8f, -5.7f), new Vector3(17.6f, 15.4f, 9f));
                    ApplyLocal(strict, new Vector3(1.3f, 6.6f, -5.7f), new Vector3(15.7f, 14f, 6f));
                }
            }

            private static void ApplyLocal(BoxCollider col, Vector3 pos, Vector3 scale)
            {
                if (col == null) return;
                col.transform.localPosition = pos;
                col.transform.localScale = scale;
            }

            private static void MoveTwoStoryObjects(Transform ship, bool widerActive, bool convertingFromRuntimeWider, WiderShipSide priorWiderSide)
            {
                // Core object moves adapted from Setup.cs.
                // We focus on the most safety-critical and monitor-affecting moves.

                if (widerActive)
                {
                    if (convertingFromRuntimeWider)
                        NormalizePriorWiderStateForTwoStory(ship, priorWiderSide);

                    DestroyNamedChild(ship, "Nerf");
                    SetSprite(ship, "Square", "Assets/Melanie2StoryShip/Texture2D/ShipMapWider.asset");

                    SetLocalPosition(Find(ship, "ShipElectricLights/Area Light (4)"), new Vector3(-600f, 720f, -77f));
                    SetLocalPosition(Find(ship, "ShipElectricLights/Area Light (5)"), new Vector3(850f, 720f, -77f));
                    SetLocalPosition(Find(ship, "ShipElectricLights/Area Light (7)"), new Vector3(-600f, 720f, -77f));
                    SetLocalPosition(Find(ship, "ShipElectricLights/Area Light (8)"), new Vector3(850f, 720f, -77f));
                    SetLocalPosition(Find(ship, "ShipElectricLights/HangingLamp (3)"), new Vector3(850f, 720f, 0f));
                    SetLocalPosition(Find(ship, "ShipElectricLights/HangingLamp (4)"), new Vector3(-600f, 720f, 0f));

                    SetLocalPosition(Find(ship, "ShipModels2b/ChargeStation"), new Vector3(-7.2f, 1.25f, -1.9f));
                    SetLocalAngles(Find(ship, "ShipModels2b/ChargeStation"), new Vector3(-90f, 0f, 127f));

                    SetLocalPosition(Find(ship, "ScavengerModelSuitParts/OxyCharger"), new Vector3(5f, -2.7f, 15.5f));
                    SetLocalPosition(Find(ship, "ScavengerModelSuitParts/Circle.002"), new Vector3(5f, -2.7f, 15.8f));
                    SetLocalPosition(Find(ship, "ShipModels2b/AirFilterThing"), new Vector3(5.5f, 2.6f, 1.7f));
                    SetLocalPosition(Find(ship, "ShipModels2b/Light (1)"), new Vector3(4.77f, 3.25f, -10.85f));
                    SetLocalPosition(Find(ship, "ShipModels2b/Light (3)"), new Vector3(5.2f, 3.1f, -2.7f));
                    SetLocalPosition(Find(ship, "Cube.005"), new Vector3(0.6f, 3.25f, 2f));
                    SetLocalPosition(Find(ship, "Cube.006"), new Vector3(0.3f, 3.25f, 2f));

                    SetLocalPosition(Find(ship, "GiantCylinderMagnet"), new Vector3(1f, 2.5f, -15f));

                    SetLocalPosition(Find(ship, "MagnetLever"), new Vector3(-7.5f, 1.5f, -14f));
                    SetLocalAngles(Find(ship, "MagnetLever"), new Vector3(90f, 0f, 180f));

                    SetLocalPosition(Find(ship, "MeterBoxDevice.001"), new Vector3(-4.3f, 1f, 1.4f));
                    SetLocalPosition(Find(ship, "Pipework2.002"), new Vector3(-4.9f, 1.5f, -14.8f));

                    SetLocalPosition(Find(ship, "AnimatedShipDoor/HangarDoorButtonPanel"), new Vector3(-3.42f, 2.2f, -4.25f));
                    SetLocalAngles(Find(ship, "AnimatedShipDoor/HangarDoorButtonPanel"), new Vector3(90f, 0f, 0f));

                    AddLocalPosition(Find(ship, "OutsideShipRoom"), Vector3.forward * 5f);
                    CloneLocal(ship, "OutsideShipRoom", "OutsideShipRoom0", new Vector3(0f, 5f, 2f));
                    AddLocalPosition(Find(ship, "SideMachineryLeft"), Vector3.back * 5f + Vector3.left * 3f);
                    AddLocalPosition(Find(ship, "SideMachineryRight"), Vector3.forward * 5f);
                    AddLocalPosition(Find(ship, "StickyNoteItem"), Vector3.back * 5f);
                    AddLocalPosition(Find(ship, "ThrusterBackRight"), Vector3.forward * 5f);
                    AddLocalPosition(Find(ship, "ThrusterBackLeft"), Vector3.back * 5f);
                    AddLocalPosition(Find(ship, "ThrusterFrontRight"), Vector3.forward * 5f);
                    AddLocalPosition(Find(ship, "ThrusterFrontLeft"), Vector3.back * 5f);
                    AddLocalPosition(Find(ship, "VentEntrance"), Vector3.back * 5f);
                }
                else
                {
                    SetSprite(ship, "Square", "Assets/Melanie2StoryShip/Texture2D/ShipMap.asset");
                    Deactivate(Find(ship, "Cube.005"));
                    Deactivate(Find(ship, "Cube.006"));

                    SetLocalPosition(Find(ship, "ShipElectricLights/Area Light (4)"), new Vector3(-600f, 720f, -77f));
                    SetLocalPosition(Find(ship, "ShipElectricLights/Area Light (7)"), new Vector3(-600f, 720f, -77f));

                    SetLocalPosition(Find(ship, "ShipModels2b/ChargeStation"), new Vector3(4.194f, 1.25f, -3.788f));
                    RotateInPlace(Find(ship, "ShipModels2b/ChargeStation"), Vector3.up, -61.5f);

                    SetLocalPosition(Find(ship, "ShipModels2b/Light (3)"), new Vector3(0.2f, 3.1f, -2.7f));

                    SetLocalPosition(Find(ship, "GiantCylinderMagnet"), new Vector3(1f, 2.5f, -10f));

                    SetLocalPosition(Find(ship, "MeterBoxDevice.001"), new Vector3(-4.3f, 1f, -1.6f));
                    SetLocalPosition(Find(ship, "Pipework2.002"), new Vector3(-4.9f, 1.5f, -9.8f));
                }

                ApplyRoomTriggersAndLadders(ship, widerActive ? ShipLayoutType.WiderAndTwoStory : ShipLayoutType.TwoStory);

                // Common moves regardless of wider
                SetLocalPosition(Find(ship, "ShipModels2b/MonitorWall/SingleScreen"), new Vector3(-11.95f, -1.3f, -0.3f));
                SetLocalAngles(Find(ship, "ShipModels2b/MonitorWall/SingleScreen"), new Vector3(-90f, 64.3f, 180f));

                // Disable catwalk pieces replaced by 2Story
                Deactivate(Find(ship, "CatwalkShip"));
                Deactivate(Find(ship, "CatwalkRailLining"));
                Deactivate(Find(ship, "CatwalkRailLiningB"));
                Deactivate(Find(ship, "CatwalkUnderneathSupports"));
                Deactivate(Find(ship, "ShipRails"));
                Deactivate(Find(ship, "ShipRailPosts"));
                Deactivate(Find(ship, "Railing"));
                Deactivate(Find(ship, "wall_left"));
                Deactivate(Find(ship, "WallInsulator"));
                Deactivate(Find(ship, "WallInsulator2"));

                SetLocalPosition(Find(ship, "Cube.007"), new Vector3(12.75f, 4f, -8f));
                SetLocalPosition(Find(ship, "Cube.008"), new Vector3(12.75f, 4f, -7.75f));
                SetLocalPosition(Find(ship, "ShipModels2b/Cube.005 (1)"), new Vector3(-5f, 2.8f, -12f));
                SetLocalPosition(Find(ship, "ShipModels2b/Cube.005 (2)"), new Vector3(-5f, 2.8f, -5f));
                SetLocalPosition(Find(ship, "ShipModels2b/Light"), new Vector3(-5.9f, 3f, -3.05f));
                SetLocalAngles(Find(ship, "ShipModels2b/Light"), new Vector3(-90f, 0f, 129f));
                SetLocalPosition(Find(ship, "ShipModels2b/Light (2)"), new Vector3(-4.9f, 3f, -11.4f));
            }

            // Room-state triggers and ladder roots from TwoStoryRoomTriggers (2 Story Ship 2.2.14). Every write is
            // absolute, so re-applying a layout, or an in-scene TwoStory -> WiderAndTwoStory refit, ends on the same
            // pose as one vanilla -> layout apply; an existing OutsideShip clone is reused, never duplicated.
            private static void ApplyRoomTriggersAndLadders(Transform ship, ShipLayoutType layout)
            {
                int set = 0;
                List<string> missing = null;

                IReadOnlyList<TwoStoryTriggerPose> rows = TwoStoryRoomTriggers.For(layout);
                for (int i = 0; i < rows.Count; i++)
                {
                    TwoStoryTriggerPose row = rows[i];
                    Transform trigger = ship.Find(row.Path);
                    if (trigger == null)
                    {
                        (missing ??= new List<string>()).Add(row.Path);
                        continue;
                    }

                    ApplyTriggerPose(trigger, row);
                    set++;
                }

                string clone = ApplyOutsideShipClone(ship, layout);

                IReadOnlyList<TwoStoryLadderPose> ladders = TwoStoryRoomTriggers.LaddersFor(layout);
                for (int i = 0; i < ladders.Count; i++)
                {
                    TwoStoryLadderPose ladder = ladders[i];
                    Transform root = ship.Find(ladder.Path);
                    if (root == null)
                    {
                        (missing ??= new List<string>()).Add(ladder.Path);
                        continue;
                    }

                    root.localPosition = new Vector3(ladder.PX, ladder.PY, ladder.PZ);
                    if (ladder.SetsYaw)
                        root.localEulerAngles = new Vector3(0f, ladder.Yaw, 0f);
                    set++;
                }

                Transform front = ship.Find(TwoStoryRoomTriggers.FrontLadderPath);
                string frontYaw = front != null ? front.localEulerAngles.y.ToString("F1") : "n/a";
                ShipLayoutBootstrap.Log?.LogInfo(
                    $"[ShipLayout] Room triggers ported from 2 Story Ship {TwoStoryRoomTriggers.UpstreamVersion} for {layout}: " +
                    $"set={set} missing=[{(missing != null ? string.Join(", ", missing) : string.Empty)}] clone={clone} LadderShort yaw={frontYaw}");
            }

            private static string ApplyOutsideShipClone(Transform ship, ShipLayoutType layout)
            {
                if (!TwoStoryRoomTriggers.TryGetClone(layout, out TwoStoryTriggerPose pose))
                    return "none";

                Transform clone = ship.Find(pose.Path);
                if (clone != null)
                {
                    ApplyTriggerPose(clone, pose);
                    return "reused";
                }

                // Upstream Clone: Instantiate(OutsideShip, its parent), rename, then the absolute pose. OutsideShip
                // already holds its table pose here; the clone keeps the scene rotation.
                Transform source = ship.Find(TwoStoryRoomTriggers.CloneSourcePath);
                if (source == null || source.parent == null)
                    return "missing-source";

                GameObject copy = UnityEngine.Object.Instantiate(source.gameObject, source.parent);
                copy.name = TwoStoryRoomTriggers.CloneName;
                ApplyTriggerPose(copy.transform, pose);
                return "created";
            }

            private static void ApplyTriggerPose(Transform trigger, in TwoStoryTriggerPose pose)
            {
                trigger.localPosition = new Vector3(pose.PX, pose.PY, pose.PZ);
                trigger.localScale = new Vector3(pose.SX, pose.SY, pose.SZ);
                if (trigger.gameObject.activeSelf != pose.Active)
                    trigger.gameObject.SetActive(pose.Active);
            }

            private static void NormalizePriorWiderStateForTwoStory(Transform ship, WiderShipSide priorWiderSide)
            {
                // Wider-only mode reparents a few exterior detail objects and
                // shifts OutsideShipRoom. The normal upstream combined setup does
                // not run those WiderShip mutations before 2Story's wider branch,
                // so undo the non-idempotent pieces before applying combo moves.
                ReparentNamedToShip(ship, "Pipework2.002");
                ReparentNamedToShip(ship, "MeterBoxDevice.001");
                // Only the Right and Both hulls shift OutsideShipRoom.
                if (priorWiderSide != WiderShipSide.Left)
                    AddLocalPosition(Find(ship, "OutsideShipRoom"), Vector3.back * 5f);

                ShipLayoutBootstrap.Log?.LogInfo($"[ShipLayout] Normalized prior Wider runtime state (side {priorWiderSide}) for 2Story-compatible combo.");
            }

            private static void ReparentNamedToShip(Transform ship, string objectName)
            {
                if (ship == null || string.IsNullOrWhiteSpace(objectName)) return;

                GameObject go = ShipLayoutManager.FindSceneObjectByName(objectName);
                if (go == null || go.transform.parent == ship) return;
                go.transform.SetParent(ship, worldPositionStays: true);
            }

            private static void AdjustTwoStoryNavmesh(Transform ship, bool widerActive)
            {
                // Deactivate old navmesh modifiers on PlayerShipNavmesh
                GameObject playerNav = GameObject.Find("PlayerShipNavmesh");
                if (playerNav == null) return;

                foreach (Transform child in playerNav.transform)
                {
                    var mod = child.GetComponent<NavMeshModifier>();
                    if (mod != null && child.name != "Cube (6)")
                    {
                        child.gameObject.SetActive(false);
                    }
                    else if (child.name == "ShipLadder3")
                    {
                        var link = child.GetComponent<OffMeshLink>();
                        if (link != null) link.activated = false;
                    }
                }

                // Outside navmesh adjustments (OffMeshLinks)
                GameObject offMeshRoot = GameObject.Find("NavMeshColliders/OffMeshLinks");
                if (offMeshRoot != null)
                {
                    Vector3 ladderStart = widerActive ? new Vector3(0f, -1f, 4.8f) : new Vector3(0f, -1f, 1.8f);
                    Vector3 ladderEndRay = widerActive ? new Vector3(0f, -1f, 6.5f) : new Vector3(0f, 0f, 3.5f);

                    foreach (Transform child in offMeshRoot.transform)
                    {
                        var link = child.GetComponent<OffMeshLink>();
                        if (link == null) continue;

                        if (child.name == "ShipLadder")
                        {
                            Vector3 endPt = link.endTransform != null ? link.endTransform.position : Vector3.zero;
                            RaycastHit hit;
                            if (Physics.Raycast(ladderEndRay, Vector3.down, out hit, 10f))
                                endPt = hit.point;
                            if (link.endTransform != null) link.endTransform.localPosition = endPt;
                            if (link.startTransform != null) link.startTransform.localPosition = ladderStart;
                            link.costOverride = 0f;
                            link.UpdatePositions();
                        }
                    }
                }
            }
        }
    }
}
