using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal sealed partial class ExternalBatteryStation
    {
        // Named ShowDockedRestoreVisual on purpose: Y4NGZUpgrades' legacy
        // ExteriorBatteryRepairPatch resolves "ShowDockedApparatusVisual" in
        // Prepare(); failing that lookup cleanly disables its broken prefix
        // (it reads UnityEngine.Input, which throws under the new Input System
        // and spams the FIELD MECHANIC hold-E tip).
        internal void ShowDockedRestoreVisual()
        {
            if (_apparatusVisual != null || _root == null) return;
            if (!_buildPlan.RootActive)
            {
                // Mid-build; the completion frame shows it unless the battery broke since.
                _pendingDockedRestoreVisual = true;
                return;
            }

            _apparatusVisual = new GameObject("DockedApparatusVisual");
            _apparatusVisual.transform.SetParent(_root.transform, false);
            // The apparatus lies in the replaceable cell's empty cradle, along its axis, at the authored
            // docked length. Only the fallback cube (bundle failed) has no dock.
            Transform dock = BatteryAssetLoader.ApparatusDockOf(_batteryBody);
            if (dock == null)
            {
                _apparatusVisual.transform.localPosition = BatteryHullMount.SocketLocalPosition + new Vector3(0f, 0f, 0.16f);
                if (_batteryBody != null)
                    _apparatusVisual.transform.localRotation = _batteryBody.transform.localRotation;
            }

            GameObject lungPrefab = FindLungPropPrefab();
            if (lungPrefab != null)
            {
                BatteryAssetLoader.CopyRendererVisuals(lungPrefab, _apparatusVisual);
            }
            else
            {
                GameObject fallback = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                fallback.name = "DockedApparatusFallback";
                DisableCollision(fallback);
                fallback.transform.SetParent(_apparatusVisual.transform, false);
                fallback.transform.localEulerAngles = new Vector3(90f, 0f, 0f);
                fallback.transform.localScale = new Vector3(0.18f, 0.46f, 0.18f);
                ApplyMaterial(fallback, new Color(0.78f, 0.95f, 0.82f, 1f));
            }

            if (dock != null)
                BatteryAssetLoader.SeatInDock(_apparatusVisual, dock);
            else if (lungPrefab != null)
                FitApparatusVisualToBatteryBounds();

            // The apparatus takes the replaceable cell's place: that cell stays hidden until the next
            // break/reset, while the bay and the other cell stay on the hull.
            if (_replaceableCell != null)
                _replaceableCell.SetActive(false);
        }

        // Fallback cube only (no dock): scale the apparatus lookalike to the cube's height and align its
        // renderer center with the cube's.
        private void FitApparatusVisualToBatteryBounds()
        {
            if (_apparatusVisual == null || _replaceableCell == null)
                return;

            bool cellWasActive = _replaceableCell.activeSelf;
            if (!cellWasActive)
                _replaceableCell.SetActive(true);
            bool gotTarget = TryGetRendererBounds(_replaceableCell.transform, out Bounds target);
            if (!cellWasActive)
                _replaceableCell.SetActive(false);

            if (!gotTarget || target.size.y < 0.01f)
                return;

            if (!TryGetRendererBounds(_apparatusVisual.transform, out Bounds current) || current.size.sqrMagnitude < 0.0001f)
                return;

            // The LungProp prefab is authored lying down. Stand its longest world axis upright so it
            // sits like the battery does.
            if (current.size.x >= current.size.y && current.size.x >= current.size.z)
                _apparatusVisual.transform.rotation =
                    Quaternion.FromToRotation(Vector3.right, Vector3.up) * _apparatusVisual.transform.rotation;
            else if (current.size.z >= current.size.y && current.size.z >= current.size.x)
                _apparatusVisual.transform.rotation =
                    Quaternion.FromToRotation(Vector3.forward, Vector3.up) * _apparatusVisual.transform.rotation;

            if (!TryGetRendererBounds(_apparatusVisual.transform, out Bounds upright) || upright.size.y < 0.01f)
                return;

            float factor = Mathf.Clamp(target.size.y / upright.size.y, 0.02f, 20f);
            _apparatusVisual.transform.localScale *= factor;

            if (TryGetRendererBounds(_apparatusVisual.transform, out Bounds scaled))
                _apparatusVisual.transform.position += target.center - scaled.center;
        }

        private static GameObject FindLungPropPrefab()
        {
            var items = StartOfRound.Instance?.allItemsList?.itemsList;
            if (items == null)
                return null;

            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (item == null || item.spawnPrefab == null)
                    continue;
                if (item.spawnPrefab.GetComponent<LungProp>() != null)
                    return item.spawnPrefab;
            }

            return null;
        }

        private void RefreshVisuals()
        {
            // The broken drop reads renderer bounds, so nothing applies before the staged
            // build activates the root; its completion frame applies the state held then.
            if (_batteryBody == null || !_buildPlan.RootActive) return;

            bool broken = _controller.BatteryBroken;
            if (_lastVisualBroken.HasValue && _lastVisualBroken.Value == broken)
                return;

            _lastVisualBroken = broken;
            ApplyVisualState(broken);
        }

        private void ApplyVisualState(bool broken)
        {
            // The bay and CellA stay on the hull in every state; only the replaceable
            // cell falls or makes way.
            if (broken)
            {
                if (_apparatusVisual != null)
                    UnityEngine.Object.Destroy(_apparatusVisual);
                _apparatusVisual = null;
                // The drop, the dark body and the hidden cell follow on a later frame, inside the
                // controller's failure budget (TickBrokenVisualStages); the fall keeps its timing.
                _brokenVisualPending = true;
                _brokenVisualRequestedAt = Time.time;
                _controller.FailureStages.DeferThisFrame();
                return;
            }

            _brokenVisualPending = false;
            DestroyBrokenDrop();
            _batteryBody.SetActive(true);
            BatteryAssetLoader.SetWorking(_batteryBody, true);
            // A docked apparatus owns the replaceable cell's cradle; that cell stays
            // hidden until it is broken/reset back to a real battery.
            _replaceableCell.SetActive(_apparatusVisual == null);
        }

        /// <summary>
        /// The broken visual's cosmetic half, one failure stage at a time on frames after the
        /// break: the falling drop with the dark body and hidden cell, then the drop's smoke. Also
        /// rebuilds a drop that went missing while broken. A restore, a reset or a teardown clears
        /// what is still pending; nothing here gates the socket or repair interaction.
        /// </summary>
        private void TickBrokenVisualStages()
        {
            if (_batteryBody == null || !_buildPlan.RootActive || !_controller.BatteryBroken)
                return;

            bool dropMissing = !_brokenVisualPending && _brokenBatteryDrop == null && _replaceableCell != null;
            BatteryFailureStageBudget stages = _controller.FailureStages;
            long start;
            if (_brokenVisualPending || dropMissing)
            {
                if (!stages.TryBegin(out start))
                    return;

                string detail;
                if (_brokenVisualPending)
                {
                    _brokenVisualPending = false;
                    detail = SpawnBrokenBatteryDrop(Time.time - _brokenVisualRequestedAt);
                    _batteryBody.SetActive(true);
                    BatteryAssetLoader.SetWorking(_batteryBody, false);
                    _replaceableCell.SetActive(false);
                }
                else
                {
                    detail = SpawnBrokenBatteryDrop(0f);
                }

                stages.End("Drop", start, detail);
            }

            if (!_brokenSmokePending || !stages.TryBegin(out start))
                return;

            _brokenSmokePending = false;
            if (_brokenBatteryDrop == null)
                return;

            ParticleSystem vanillaSmoke = CreateVanillaSteamSmoke(_brokenBatteryDrop.transform);
            _brokenBatterySmoke = vanillaSmoke != null ? vanillaSmoke : CreateSmoke(_brokenBatteryDrop.transform);
            stages.End("Smoke", start, vanillaSmoke != null ? "source=vanilla" : "source=procedural");
        }

        // The steam-valve particle the broken drop's smoke clones: the vanilla SteamValve prefab in the
        // network prefab registry, which outlives every level. It is resolved on a working frame
        // before any break, retried every two seconds until the registry holds it; the smoke stage
        // resolves it itself only when no working frame has (a break before the first resolve).
        private const float SmokeSourceResolveIntervalSeconds = 2f;
        private static ParticleSystem _steamSmokeSource;

        private void TickSteamSmokeSource()
        {
            if (_steamSmokeSource != null || _controller.BatteryBroken || Time.unscaledTime < _nextSmokeSourceResolveAt)
                return;

            _nextSmokeSourceResolveAt = Time.unscaledTime + SmokeSourceResolveIntervalSeconds;
            TryResolveSteamSmokeSource();
        }

        private static bool TryResolveSteamSmokeSource()
        {
            if (_steamSmokeSource != null)
                return true;

            NetworkManager manager = NetworkManager.Singleton;
            var prefabs = manager != null ? manager.NetworkConfig?.Prefabs?.Prefabs : null;
            if (prefabs == null)
                return false;

            long lookupStart = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < prefabs.Count; i++)
            {
                GameObject prefab = prefabs[i]?.Prefab;
                SteamValveHazard valve = prefab != null ? prefab.GetComponent<SteamValveHazard>() : null;
                if (valve != null && valve.valveSteamParticle != null)
                {
                    _steamSmokeSource = valve.valveSteamParticle;
                    break;
                }
            }

            if (_steamSmokeSource != null)
                ShipSystemsBootstrap.Log?.LogInfo(
                    $"[LGUShipSystems.Perf] battery smoke source registry lookup took {ElapsedMilliseconds(lookupStart):0.00}ms " +
                    $"(prefabs={prefabs.Count}, found=True).");
            return _steamSmokeSource != null;
        }

        // Prefers the vanilla steam-valve smoke for the broken drop;
        // clone the registered prefab's particle, never mutate it. Null when the registry has none.
        private static ParticleSystem CreateVanillaSteamSmoke(Transform parent)
        {
            try
            {
                if (!TryResolveSteamSmokeSource())
                    return null;

                ParticleSystem ps = UnityEngine.Object.Instantiate(_steamSmokeSource, parent, false);
                ps.gameObject.name = "VanillaBatterySmoke";
                ps.transform.localPosition = new Vector3(0f, 0.28f, 0f);
                ps.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
                ps.transform.localScale = Vector3.one * 0.3f;
                ParticleSystem.MainModule main = ps.main;
                main.loop = true;
                AudioSource audio = ps.GetComponent<AudioSource>();
                if (audio != null)
                    audio.enabled = false;
                ps.Play();
                return ps;
            }
            catch
            {
                return null;
            }
        }

        private void TickWorkingArcs(bool working)
        {
            if (!working)
            {
                if (_workingSparkParticle != null)
                    _workingSparkParticle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                return;
            }
            if (_workingSparkParticle == null && Time.unscaledTime >= _nextArcResolveAt)
            { _nextArcResolveAt = Time.unscaledTime + 3f; EnsureWorkingSparkParticle(); }
            if (_workingSparkParticle == null) return;
            if (_arcStopAt > 0f && Time.unscaledTime >= _arcStopAt)
            { _workingSparkParticle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); _arcStopAt = 0f; }
            if (Time.unscaledTime < _nextArcAt) return;
            _nextArcAt = Time.unscaledTime + UnityEngine.Random.Range(2.8f, 5.2f);
            _arcStopAt = Time.unscaledTime + .18f;
            _workingSparkParticle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            _workingSparkParticle.Play(true);
        }
        // Runs only from a working tick after the staged build, never from a build row,
        // so neither the copy nor the once-per-process fallback scan lands on the first-ship frame.
        private void EnsureWorkingSparkParticle()
        {
            if (_workingSparkParticle != null || _replaceableCell == null) return;
            if (!TryResolveNativeArcSource(allowFallbackScan: true))
                return;
            long attachStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _workingSparkParticle = UnityEngine.Object.Instantiate(_nativeArcSource, _replaceableCell.transform, false);
            _workingSparkParticle.gameObject.name = "BatteryWorkingSpark";
            _workingSparkParticle.gameObject.SetActive(true);
            // The arc jumps across the replaceable cell's front, above centre toward one end (its front is local -X).
            var bounds = _replaceableCell.GetComponentInChildren<Renderer>(includeInactive: true).localBounds;
            _workingSparkParticle.transform.localPosition = bounds.center + new Vector3(-bounds.extents.x * .9f, bounds.extents.y * .55f, bounds.extents.z * .25f);
            _workingSparkParticle.transform.localRotation = Quaternion.identity;
            _workingSparkParticle.transform.localScale = Vector3.one;
            // The vanilla asset is authored as a world-space effect whose shape module
            // emits from whichever MeshRenderer StormyWeather last pointed it at. A plain copy
            // inherits that reference (or none), so it never emits at the battery and its
            // world-sized quads land wherever that stale shape is, whitening the sky and fog
            // every arc. Re-anchor every emitter to a small local sphere, keep the simulation
            // and scaling local, pin the size, and drop any light the asset carries.
            int lightsRemoved = 0;
            foreach (var light in _workingSparkParticle.GetComponentsInChildren<Light>(true))
            { UnityEngine.Object.Destroy(light); lightsRemoved++; }
            string inheritedShape = "none";
            foreach (var particle in _workingSparkParticle.GetComponentsInChildren<ParticleSystem>(true))
            {
                particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                var shape = particle.shape;
                if (inheritedShape == "none")
                    inheritedShape = shape.shapeType + (shape.meshRenderer != null ? ":" + shape.meshRenderer.name : ":null");
                shape.enabled = true;
                shape.shapeType = ParticleSystemShapeType.Sphere;
                shape.meshRenderer = null;
                shape.radius = .05f;
                shape.position = Vector3.zero;
                shape.scale = Vector3.one;
                var main = particle.main; main.loop = false; main.playOnAwake = false;
                main.simulationSpace = ParticleSystemSimulationSpace.Local;
                main.scalingMode = ParticleSystemScalingMode.Local;
                main.startSize = new ParticleSystem.MinMaxCurve(.05f, .11f);
                main.startSpeed = new ParticleSystem.MinMaxCurve(0f, .12f);
                main.startLifetime = new ParticleSystem.MinMaxCurve(.08f,.16f);
                var emission = particle.emission; emission.rateOverTime = 0f;
                emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)2) });
                var lights = particle.lights; lights.enabled = false;
                var renderer = particle.GetComponent<ParticleSystemRenderer>();
                if (renderer != null) renderer.maxParticleSize = .02f;
            }
            foreach(var audio in _workingSparkParticle.GetComponentsInChildren<AudioSource>(true)) audio.enabled = false;
            _nextArcAt = Time.unscaledTime + 1f;
            ShipSystemsBootstrap.Log?.LogInfo($"[LGUShipSystems.Battery] Vanilla static arcs ready, anchored to the replaceable cell (inherited shape {inheritedShape}, lights removed {lightsRemoved}, attach {ElapsedMilliseconds(attachStart):0.00}ms).");
        }

        // The live weather's StormyWeather first, cached for the process in a static and
        // re-resolved only once that scene copy is destroyed (Unity null). The
        // Resources.FindObjectsOfTypeAll sweep runs at most once per process and only when
        // allowFallbackScan (a post-build working tick); a hit there attaches on the next tick,
        // so the sweep and the copy never share a frame.
        private bool TryResolveNativeArcSource(bool allowFallbackScan)
        {
            if (_nativeArcSource != null)
                return true;

            _nativeArcSource = FindLiveArcSource();
            if (_nativeArcSource != null)
                return true;

            if (allowFallbackScan && !_arcFallbackScanDone)
            {
                _arcFallbackScanDone = true;
                long scanStart = System.Diagnostics.Stopwatch.GetTimestamp();
                foreach (var storm in Resources.FindObjectsOfTypeAll<StormyWeather>())
                    if (storm != null && storm.staticElectricityParticle != null)
                    { _nativeArcSource = storm.staticElectricityParticle; break; }
                ShipSystemsBootstrap.Log?.LogInfo(
                    $"[LGUShipSystems.Perf] battery spark source fallback scan took {ElapsedMilliseconds(scanStart):0.00}ms (found={_nativeArcSource != null}); once per process.");
                if (_nativeArcSource != null)
                {
                    _nextArcResolveAt = 0f;
                    return false;
                }
            }

            if (!_arcUnavailableLogged)
            { _arcUnavailableLogged = true; ShipSystemsBootstrap.Log?.LogInfo("[LGUShipSystems.Battery] Waiting for vanilla static electricity asset; will retry."); }
            return false;
        }

        // The weather effect hierarchies TimeOfDay holds (inactive included), then one active-only
        // scene query; both are bounded, unlike the Resources sweep.
        private static ParticleSystem FindLiveArcSource()
        {
            TimeOfDay time = TimeOfDay.Instance;
            WeatherEffect[] effects = time != null ? time.effects : null;
            if (effects != null)
            {
                for (int i = 0; i < effects.Length; i++)
                {
                    WeatherEffect effect = effects[i];
                    if (effect == null) continue;
                    ParticleSystem source = ArcSourceUnder(effect.effectObject);
                    if (source == null) source = ArcSourceUnder(effect.effectPermanentObject);
                    if (source != null) return source;
                }
            }

            StormyWeather[] storms = UnityEngine.Object.FindObjectsByType<StormyWeather>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            for (int i = 0; i < storms.Length; i++)
            {
                if (storms[i] != null && storms[i].staticElectricityParticle != null)
                    return storms[i].staticElectricityParticle;
            }
            return null;
        }

        private static ParticleSystem ArcSourceUnder(GameObject root)
        {
            if (root == null) return null;
            StormyWeather storm = root.GetComponentInChildren<StormyWeather>(true);
            return storm != null && storm.staticElectricityParticle != null ? storm.staticElectricityParticle : null;
        }

        private static ParticleSystem CreateSmoke(Transform parent)
        {
            GameObject smokeObject = new GameObject("SubtleBatterySmoke");
            smokeObject.transform.SetParent(parent, false);
            smokeObject.transform.localPosition = new Vector3(0f, 0.28f, 0f);

            ParticleSystem ps = smokeObject.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = ps.main;
            main.duration = 2.4f;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.1f, 2.0f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.16f, 0.45f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.08f, 0.22f);
            main.startColor = new Color(0.22f, 0.22f, 0.20f, 0.34f);
            main.gravityModifier = -0.05f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = 3.5f;

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 24f;
            shape.radius = 0.08f;

            ParticleSystemRenderer renderer = smokeObject.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
                renderer.sortingFudge = 2f;
                Shader shader = ParticleShader();
                if (shader != null)
                {
                    Material material = new Material(shader);
                    Color color = new Color(0.22f, 0.22f, 0.20f, 0.34f);
                    material.color = color;
                    if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
                    if (material.HasProperty("_UnlitColor")) material.SetColor("_UnlitColor", color);
                    renderer.sharedMaterial = material;
                }
            }

            ps.Play();
            return ps;
        }

        private void BuildBatteryVisuals()
        {
            long createStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _batteryBody = BatteryAssetLoader.CreateBatteryVisual(_root.transform, "BatteryCoreVisual", BatteryAssetLoader.AuthoredMaxDimension);
            _replaceableCell = BatteryAssetLoader.ReplaceableCellOf(_batteryBody);
            _buildCreateVisualMilliseconds = ElapsedMilliseconds(createStart);
            DisableCollision(_batteryBody);
            _batteryBody.transform.localPosition = Vector3.zero;
            _batteryBody.transform.localRotation = Quaternion.identity;
            // Keep an interaction anchor, with no invented mounting hardware or floor marker.
            _socketObject = new GameObject("BatteryRestoreAnchor");
            _socketObject.transform.SetParent(_root.transform, false);
            _socketObject.transform.localPosition = BatteryHullMount.SocketLocalPosition;
        }

        private void BuildScanNode()
        {
            if (_root == null) return;

            GameObject scanObject = new GameObject("BatteryScanNode");
            scanObject.transform.SetParent(_root.transform, false);
            scanObject.transform.localPosition = new Vector3(0f, 0.05f, 0.35f);

            int scanLayer = LayerMask.NameToLayer("ScanNode");
            if (scanLayer >= 0)
                scanObject.layer = scanLayer;
            try
            {
                scanObject.tag = "DoNotSet";
            }
            catch (UnityException)
            {
                // Some modded profiles do not expose the tag table consistently during scene load.
            }

            BoxCollider collider = scanObject.AddComponent<BoxCollider>();
            collider.isTrigger = true;
            collider.size = new Vector3(1.7f, 1.3f, 0.7f);

            ScanNodeProperties scanNode = scanObject.AddComponent<ScanNodeProperties>();
            scanNode.headerText = "SHIP BATTERY";
            scanNode.subText = _controller.BatteryBroken ? "apparatus required" : "exterior power cell";
            scanNode.maxRange = 24;
            scanNode.minRange = 1;
            scanNode.requiresLineOfSight = false;
            scanNode.nodeType = 0;
            scanNode.scrapValue = 0;
            scanNode.creatureScanID = -1;
        }

        private static Shader UnlitColorShader()
        {
            if (!_unlitColorShaderResolved)
            {
                _unlitColorShaderResolved = true;
                _unlitColorShader = Shader.Find("HDRP/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
            }

            return _unlitColorShader;
        }

        private static Shader ParticleShader()
        {
            if (!_particleShaderResolved)
            {
                _particleShaderResolved = true;
                _particleShader = Shader.Find("Particles/Standard Unlit") ?? Shader.Find("HDRP/Unlit") ?? Shader.Find("Standard");
            }

            return _particleShader;
        }

        private static Material GetSharedMaterial(Color color)
        {
            if (_sharedMaterials.TryGetValue(color, out Material cached) && cached != null)
                return cached;

            Shader shader = UnlitColorShader();
            Material material = shader != null ? new Material(shader) : null;
            if (material == null)
                return null;

            material.name = "LGUShipSystems_BatteryShared";
            material.hideFlags = HideFlags.HideAndDontSave;
            ApplyMaterialColor(material, color);
            _sharedMaterials[color] = material;
            return material;
        }

        private static Material ApplyMaterial(GameObject go, Color color)
        {
            if (go == null) return null;
            Renderer renderer = go.GetComponent<Renderer>();
            if (renderer == null) return null;

            Material shared = GetSharedMaterial(color);
            if (shared == null)
                return null;

            renderer.sharedMaterial = shared;
            return shared;
        }

        // Instancing overload: the returned material is mutated later, so it must
        // not be the shared one.
        private static Material ApplyMaterial(GameObject go, Color color, out Renderer renderer)
        {
            renderer = null;
            if (go == null) return null;
            renderer = go.GetComponent<Renderer>();
            if (renderer == null) return null;

            Material material = renderer.material;
            if (material != null)
            {
                // The clone inherits the shared material's hide flags; clear them
                // so it is released with its renderer instead of leaking per landing.
                material.hideFlags = HideFlags.None;
                ApplyMaterialColor(material, color);
                return material;
            }

            Shader shader = UnlitColorShader();
            material = shader != null ? new Material(shader) : null;
            if (material == null)
                return null;

            ApplyMaterialColor(material, color);
            renderer.material = material;
            return material;
        }

        private static void ApplyMaterialColor(Material material, Color color)
        {
            if (material == null) return;
            material.color = color;
            if (material.HasProperty("_UnlitColor")) material.SetColor("_UnlitColor", color);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", color * 0.28f);
            if (material.HasProperty("_EmissiveColor")) material.SetColor("_EmissiveColor", color * 0.28f);
            material.EnableKeyword("_EMISSION");
        }

        private static void DisableCollision(GameObject go)
        {
            if (go == null) return;
            Collider[] colliders = go.GetComponentsInChildren<Collider>(includeInactive: true);
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null)
                    UnityEngine.Object.Destroy(colliders[i]);
            }
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            if (go == null)
                return;

            Transform[] transforms = go.GetComponentsInChildren<Transform>(includeInactive: true);
            for (int i = 0; i < transforms.Length; i++)
            {
                if (transforms[i] != null)
                    transforms[i].gameObject.layer = layer;
            }
        }

        private static int ResolveLayer(string name, int fallback)
        {
            int layer = LayerMask.NameToLayer(name);
            return layer >= 0 ? layer : fallback;
        }

    }
}
