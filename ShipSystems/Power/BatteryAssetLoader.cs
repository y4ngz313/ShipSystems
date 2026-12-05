using System;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Assets;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal static class BatteryAssetLoader
    {
        private const string BundleFileName = "y4ngz-ship-battery.bundle";
        private const string PrefabAddress = "assets/y4ngz/shipsystems/battery/shipbattery.prefab";
        private const string WorkingChild = "BatteryWorking";
        private const string BrokenChild = "BatteryBroken";
        // #883 D10/D11 and the S8 follow-up: the prefab's parts, each holding the two variants. Bay (with both cradles) stays
        // on the hull; CellA stays in its cradle; CellB is the one replaceable cell: it falls when the battery breaks,
        // makes way for a docked apparatus and is the Spare Battery pickup's whole visual.
        private const string BayPart = "Bay";
        private const string ReplaceableCellPart = "CellB";
        private static readonly string[] Parts = { BayPart, "CellA", ReplaceableCellPart };
        // CellB's cradle centre under the Bay: +Y runs along the cradle and its uniform scale is the docked apparatus length.
        private const string ApparatusDockPath = BayPart + "/ApparatusDock";
        // Vanilla's ScanNode layer: an item prefab's scan-node cube renders only to the scan camera.
        private const int ScanNodeLayer = 22;
        // The replaceable cell's authored length, for the fallback cube's size when the bundle fails to load.
        private const float FallbackCellLength = .58f;

        /// <summary>
        /// #1479: the r3 bay's authored largest dimension (its 2.53 m width). ShipBatteryBuild refuses a mesh that
        /// drifts from it by more than 1 cm, so a station visual created at this size keeps the authored scale 1:1.
        /// </summary>
        internal const float AuthoredMaxDimension = 2.53f;

        private static GameObject _prefab;
        private static bool _loadAttempted;
        private static Material _fallbackMaterial;

        internal static GameObject CreateBatteryVisual(Transform parent, string name, float targetMaxDimension)
        {
            EnsureLoaded();
            if (_prefab == null)
                return CreateFallback(parent, name, targetMaxDimension);

            GameObject visual = UnityEngine.Object.Instantiate(_prefab, parent, false);
            visual.name = name;
            visual.hideFlags = HideFlags.None;
            // The bay spans the battery's full width, so its working mesh carries the authored maximum dimension.
            ScaleToMaxDimension(visual, visual.transform.Find(BayPart + "/" + WorkingChild), targetMaxDimension);
            foreach (string part in Parts)
                StartHeartbeat(visual.transform.Find(part));
            return visual;
        }

        /// <summary>
        /// #883 D11 (S8 follow-up): the replaceable cell alone, pivoted on its own centre, for the Spare Battery pickup.
        /// It keeps its authored size times <paramref name="scale"/>, so the hull mount scale matches the cell that fell.
        /// </summary>
        internal static GameObject CreateCellVisual(Transform parent, string name, float scale)
        {
            EnsureLoaded();
            if (_prefab == null)
                return CreateFallback(parent, name, FallbackCellLength * scale);

            GameObject visual = UnityEngine.Object.Instantiate(_prefab.transform.Find(ReplaceableCellPart).gameObject, parent, false);
            visual.name = name;
            visual.hideFlags = HideFlags.None;
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale = Vector3.one * scale;
            StartHeartbeat(visual.transform);
            return visual;
        }

        /// <summary>The cell that falls, makes way for a docked apparatus and repairs; the fallback cube is its own cell.</summary>
        internal static GameObject ReplaceableCellOf(GameObject visual)
        {
            if (visual == null)
                return null;
            Transform cell = visual.transform.Find(ReplaceableCellPart);
            return cell != null ? cell.gameObject : visual;
        }

        /// <summary>The replaceable cell's cradle centre, where a docked apparatus sits; null on the fallback cube.</summary>
        internal static Transform ApparatusDockOf(GameObject visual) => visual != null ? visual.transform.Find(ApparatusDockPath) : null;

        /// <summary>
        /// Copies only the renderer hierarchy off a prefab asset (never instantiated, so no GrabbableObject or
        /// NetworkObject Awake runs on a cosmetic clone). The scan-node cube is skipped: on the default layer it
        /// would render and inflate the bounds the dock seats by.
        /// </summary>
        internal static void CopyRendererVisuals(GameObject sourceRoot, GameObject destinationRoot)
        {
            Transform source = sourceRoot.transform;
            foreach (MeshFilter filter in sourceRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
                if (renderer == null || filter.sharedMesh == null || filter.gameObject.layer == ScanNodeLayer)
                    continue;
                var part = new GameObject(filter.name + "_Visual");
                part.transform.SetParent(destinationRoot.transform, false);
                Matrix4x4 relative = source.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                part.transform.localPosition = relative.MultiplyPoint3x4(Vector3.zero);
                part.transform.localRotation = relative.rotation;
                part.transform.localScale = relative.lossyScale;
                part.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                MeshRenderer partRenderer = part.AddComponent<MeshRenderer>();
                partRenderer.sharedMaterials = renderer.sharedMaterials;
                partRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        /// <summary>
        /// Lays a visual in the dock: its longest mesh axis along the dock's +Y (the cradle axis), its length the dock's
        /// uniform scale, its mesh bounds centred on the dock. The authoring script poses its clearance check the same way.
        /// </summary>
        internal static void SeatInDock(GameObject visual, Transform dock)
        {
            Transform t = visual.transform;
            t.SetParent(dock, false);
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;
            bool any = false;
            Bounds local = default;
            foreach (MeshFilter filter in visual.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null)
                    continue;
                Matrix4x4 toLocal = t.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                Bounds mesh = filter.sharedMesh.bounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 point = toLocal.MultiplyPoint3x4(mesh.center + Vector3.Scale(mesh.extents,
                        new Vector3((corner & 4) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 1) == 0 ? -1f : 1f)));
                    if (any) local.Encapsulate(point); else { local = new Bounds(point, Vector3.zero); any = true; }
                }
            }
            Vector3 size = local.size;
            Vector3 axis = size.x >= size.y && size.x >= size.z ? Vector3.right : size.y >= size.z ? Vector3.up : Vector3.forward;
            float length = Vector3.Dot(size, axis);
            if (!any || length < 1e-4f)
                return;
            t.localRotation = Quaternion.FromToRotation(axis, Vector3.up);
            t.localScale = Vector3.one / length;
            t.localPosition = -(t.localRotation * local.center) / length;
        }

        private static GameObject CreateFallback(Transform parent, string name, float targetMaxDimension)
        {
            GameObject fallback = GameObject.CreatePrimitive(PrimitiveType.Cube);
            fallback.name = name;
            fallback.transform.SetParent(parent, false);
            fallback.transform.localScale = Vector3.one * Mathf.Max(0.2f, targetMaxDimension);
            fallback.GetComponent<Renderer>().sharedMaterial = CreateFallbackMaterial();
            return fallback;
        }

        private static void ScaleToMaxDimension(GameObject visual, Transform body, float targetMaxDimension)
        {
            Bounds bounds = body.GetComponent<MeshFilter>().sharedMesh.bounds;
            float max = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            visual.transform.localScale = Vector3.one * (targetMaxDimension / max);
        }

        private static void StartHeartbeat(Transform part)
        {
            Transform body = part != null ? part.Find(WorkingChild) : null;
            if (body != null)
                body.gameObject.AddComponent<BatteryHeartbeat>().SetWorking(true);
        }

        internal static bool TryGetLocalRendererBounds(Transform root, GameObject source, out Bounds bounds)
        {
            bounds = default;
            if (root == null || source == null)
                return false;

            Renderer[] renderers = source.GetComponentsInChildren<Renderer>(true);
            bool initialized = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                Bounds world = renderer.bounds;
                Vector3 min = world.min;
                Vector3 max = world.max;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 worldCorner = new Vector3(
                        (corner & 4) == 0 ? min.x : max.x,
                        (corner & 2) == 0 ? min.y : max.y,
                        (corner & 1) == 0 ? min.z : max.z);
                    Vector3 local = root.InverseTransformPoint(worldCorner);
                    if (!initialized)
                    {
                        bounds = new Bounds(local, Vector3.zero);
                        initialized = true;
                    }
                    else
                    {
                        bounds.Encapsulate(local);
                    }
                }
            }

            return initialized;
        }

        private static void EnsureLoaded()
        {
            if (_loadAttempted)
                return;
            _loadAttempted = true;
            try
            {
                if (!SidecarBundle.TryLoad(BundleFileName, out AssetBundle bundle))
                    throw new InvalidOperationException($"Could not load '{BundleFileName}'.");
                var prefab = bundle.LoadAsset<GameObject>(PrefabAddress);
                if (prefab == null)
                    throw new InvalidOperationException("ShipBattery prefab is missing.");
                int[] workingSlots = new int[Parts.Length];
                for (int p = 0; p < Parts.Length; p++)
                    foreach (string childName in new[] { WorkingChild, BrokenChild })
                    {
                        Transform child = prefab.transform.Find(Parts[p] + "/" + childName);
                        var filter = child != null ? child.GetComponent<MeshFilter>() : null;
                        var renderer = child != null ? child.GetComponent<MeshRenderer>() : null;
                        Material[] materials = renderer != null ? renderer.sharedMaterials : null;
                        if (filter == null || filter.sharedMesh == null || materials == null || materials.Length != filter.sharedMesh.subMeshCount)
                            throw new InvalidOperationException($"Battery variant '{Parts[p]}/{childName}' is incomplete.");
                        filter.sharedMesh.hideFlags = HideFlags.HideAndDontSave;
                        foreach (Material material in materials)
                        {
                            if (material == null)
                                throw new InvalidOperationException($"Battery variant '{Parts[p]}/{childName}' has an empty material slot.");
                            material.hideFlags = HideFlags.HideAndDontSave;
                        }
                        if (childName == WorkingChild)
                            workingSlots[p] = materials.Length;
                    }
                Transform dock = prefab.transform.Find(ApparatusDockPath);
                if (dock == null)
                    throw new InvalidOperationException($"Battery prefab lacks '{ApparatusDockPath}'.");
                // Keep the prefab and its baked dependencies alive across scene unloads (#716).
                prefab.hideFlags = HideFlags.HideAndDontSave;
                _prefab = prefab;
                ShipSystemsBootstrap.Log?.LogInfo($"[LGUShipSystems.BatteryAsset] Loaded bundled recessed hull bay battery: {Parts[0]} ({workingSlots[0]} working slots), {Parts[1]} and {Parts[2]} ({workingSlots[1]} and {workingSlots[2]} working slots) with working/broken variants, authored {AuthoredMaxDimension:0.00} m; {ReplaceableCellPart} is replaceable and its cradle docks a {dock.localScale.y:0.00} m apparatus.");
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log?.LogWarning($"[LGUShipSystems.BatteryAsset] Failed loading battery asset; using fallback cube: {ex.Message}");
                SidecarBundle.Unload(BundleFileName);
            }
        }

        /// <summary>Switches every part of a station visual, or a lone part (the cell drop), to its working or broken variant.</summary>
        internal static void SetWorking(GameObject visual, bool working)
        {
            if (visual == null)
                return;
            if (visual.transform.Find(WorkingChild) != null)
                SetPartWorking(visual.transform, working);
            else
                foreach (string part in Parts)
                    SetPartWorking(visual.transform.Find(part), working);
            if (!working)
                foreach (var particle in visual.GetComponentsInChildren<ParticleSystem>(true))
                    particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        private static void SetPartWorking(Transform part, bool working)
        {
            if (part == null)
                return;
            Transform body = part.Find(WorkingChild);
            Transform broken = part.Find(BrokenChild);
            if (body != null)
            {
                var pulse = body.GetComponent<BatteryHeartbeat>();
                if (pulse != null)
                    pulse.SetWorking(working);
                body.gameObject.SetActive(working);
            }
            if (broken != null)
                broken.gameObject.SetActive(!working);
        }

        private static Material CreateFallbackMaterial()
        {
            if (_fallbackMaterial != null)
                return _fallbackMaterial;
            Shader shader = Shader.Find("HDRP/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
            _fallbackMaterial = new Material(shader) { color = new Color(0.08f, 0.12f, 0.10f, 1f), hideFlags = HideFlags.HideAndDontSave };
            if (_fallbackMaterial.HasProperty("_UnlitColor"))
                _fallbackMaterial.SetColor("_UnlitColor", _fallbackMaterial.color);
            if (_fallbackMaterial.HasProperty("_BaseColor"))
                _fallbackMaterial.SetColor("_BaseColor", _fallbackMaterial.color);
            return _fallbackMaterial;
        }
    }
}
