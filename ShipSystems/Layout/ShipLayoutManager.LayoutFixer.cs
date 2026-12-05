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
        // Layout Fixer — runs AFTER all layout pieces are instantiated
        // to correct wall-mounted objects.
        // ─────────────────────────────────────────────────────────────────
        private static class LayoutFixer
        {
            private const string HangarShipPath = "Environment/HangarShip/";

            /// <summary>
            /// Places the wall-mounted objects for the built hull. The objects moved for the wider hull all sit on
            /// the Left (-z) face, so they move only when <paramref name="leftFaceExtended"/>; otherwise they keep
            /// their vanilla place.
            /// </summary>
            internal static void FixWallMountedObjects(Transform ship, bool widerActive, bool twoStoryActive, bool leftFaceExtended)
            {
                if (!widerActive && !twoStoryActive) return;

                ShipLayoutBootstrap.Log?.LogDebug("[ShipLayoutFix] Running wall-mounted object placement fix.");

                // Objects that may be floating because the new wall geometry differs
                // from the vanilla ShipInside that was disabled.
                if (widerActive)
                {
                    if (leftFaceExtended)
                    {
                        PlaceLocal(ship, "ClipboardManual", new Vector3(5.15f, 1.75f, -9.39f));
                        PlaceLocal(ship, "LightSwitchContainer", new Vector3(1.5f, 2f, -4.25f));
                    }
                    NeutralizeMirroredScale(ship, "LightSwitchContainer");
                    if (leftFaceExtended)
                    {
                        PlaceLocal(ship, "StickyNoteItem", twoStoryActive ? null : new Vector3(0.65f, 1.75f, -9.34f));
                        PlaceShipSpeaker(ship, new Vector3(0f, 3.18f, -9.18f));
                    }
                }
                else if (twoStoryActive)
                {
                    OffsetLocal(ship, "StickyNoteItem", Vector3.back * 5f);
                }

                if (widerActive && leftFaceExtended)
                    ApplyCustomPosterLayout(ship, twoStoryActive);

                // Custom posters/paintings — ensure they're flush with back wall
                Transform customPosters = ship.Find("CustomPosters");
                if (customPosters != null)
                {
                    foreach (Transform poster in customPosters)
                    {
                        if (poster == null) continue;
                        ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayoutFix] CustomPoster '{poster.name}' left at local={poster.localPosition}, rot={poster.localEulerAngles}");
                    }
                }
            }

            private sealed class LayoutPlacementMarker : MonoBehaviour { }

            private static void PlaceLocal(Transform ship, string objName, Vector3? localPosition)
            {
                if (!localPosition.HasValue) return;
                GameObject go = FindShipObject(ship, objName);
                if (go == null || !go.activeInHierarchy) return;

                go.transform.localPosition = localPosition.Value;
                CountMovedObject();
                ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayoutFix] Placed '{objName}' at local={go.transform.localPosition:F3}");
            }

            /// <summary>
            /// Unity logs "BoxCollider does not support negative scale or negative scale inherited
            /// from its parent" every time such a collider is touched, and the wider-ship light
            /// switch housing arrives mirrored, producing dozens of those lines per session.
            ///
            /// A sign flip on an EVEN number of axes is a pure rotation — flipping two axes equals
            /// a 180° turn about the third — so it can be rewritten as positive scale plus rotation
            /// with the rendered result bit-for-bit unchanged. A flip on an ODD number of axes is a
            /// true reflection (it reverses handedness) and has no rotational equivalent; that case
            /// is load-bearing for how the housing faces, so it is reported once and left alone
            /// rather than silently mirrored back.
            /// </summary>
            private static void NeutralizeMirroredScale(Transform ship, string objName)
            {
                GameObject go = FindShipObject(ship, objName);
                if (go == null) return;

                Transform t = go.transform;
                Vector3 scale = t.localScale;
                int negativeAxes = (scale.x < 0f ? 1 : 0) + (scale.y < 0f ? 1 : 0) + (scale.z < 0f ? 1 : 0);
                if (negativeAxes == 0)
                    return;

                if (negativeAxes % 2 != 0)
                {
                    ShipLayoutBootstrap.Log?.LogWarning(
                        $"[ShipLayoutFix] '{objName}' has an odd mirrored scale {scale:F3}; that is a reflection, " +
                        "not a rotation, so it is left as authored (Unity collider warnings will persist).");
                    return;
                }

                // Two negative axes: rotate 180° about the remaining (positive) axis.
                Vector3 axis = scale.x > 0f ? Vector3.right : (scale.y > 0f ? Vector3.up : Vector3.forward);
                t.localRotation = t.localRotation * Quaternion.AngleAxis(180f, axis);
                t.localScale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
                ShipLayoutBootstrap.Log?.LogInfo(
                    $"[ShipLayoutFix] '{objName}': rewrote mirrored scale {scale:F3} as positive scale " +
                    $"{t.localScale:F3} plus a 180° turn about {axis:F0}.");
            }

            private static void OffsetLocal(Transform ship, string objName, Vector3 delta)
            {
                GameObject go = FindShipObject(ship, objName);
                if (go == null || !go.activeInHierarchy) return;

                if (go.GetComponent<LayoutPlacementMarker>() != null) return;
                go.transform.localPosition += delta;
                go.AddComponent<LayoutPlacementMarker>();
                CountMovedObject();
                ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayoutFix] Offset '{objName}' by {delta:F3}; local={go.transform.localPosition:F3}");
            }

            private static void MoveAllNamedLike(Transform ship, string nameFragment, Vector3 localPosition, bool keepOriginalX)
            {
                if (ship == null) return;
                Transform[] all = ship.GetComponentsInChildren<Transform>(includeInactive: true);
                for (int i = 0; i < all.Length; i++)
                {
                    Transform t = all[i];
                    if (t == null || t == ship) continue;
                    if (t.name.IndexOf(nameFragment, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!t.gameObject.activeInHierarchy) continue;

                    Vector3 pos = localPosition;
                    if (keepOriginalX) pos.x = t.localPosition.x;
                    t.localPosition = pos;
                    CountMovedObject();
                    ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayoutFix] Placed speaker-like object '{t.name}' at local={t.localPosition:F3}");
                }
            }

            private static void PlaceShipSpeaker(Transform ship, Vector3 shipLocalPosition)
            {
                if (ship == null) return;

                MoveAllNamedLike(ship, "Speaker", shipLocalPosition, keepOriginalX: true);

                AudioSource source = StartOfRound.Instance != null ? StartOfRound.Instance.speakerAudioSource : null;
                if (source != null)
                    PlaceTransformInShipLocal(ship, source.transform, shipLocalPosition, preserveLocalX: true, "StartOfRound.speakerAudioSource");

                // The ship's own children cover every speaker that can be placed ship-locally.
                Transform[] all = ship.GetComponentsInChildren<Transform>(includeInactive: true);
                for (int i = 0; i < all.Length; i++)
                {
                    Transform t = all[i];
                    if (t == null || t == ship) continue;
                    if (t.name.IndexOf("speaker", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (!t.gameObject.scene.IsValid() || !t.gameObject.activeInHierarchy) continue;
                    if (!IsDescendantOf(t, ship)) continue;
                    if (t.GetComponent<AudioSource>() == null && t.GetComponentInChildren<MeshRenderer>(true) == null) continue;

                    PlaceTransformInShipLocal(ship, t, shipLocalPosition, preserveLocalX: true, $"speaker-like '{t.name}'");
                }
            }

            private static void PlaceTransformInShipLocal(Transform ship, Transform target, Vector3 shipLocalPosition, bool preserveLocalX, string label)
            {
                if (ship == null || target == null) return;

                Vector3 local = ship.InverseTransformPoint(target.position);
                Vector3 next = shipLocalPosition;
                if (preserveLocalX)
                    next.x = local.x;

                target.position = ship.TransformPoint(next);
                ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayoutFix] Placed {label} at shipLocal={next:F3}, world={target.position:F3}");
            }

            private static bool IsDescendantOf(Transform child, Transform parent)
            {
                Transform t = child;
                while (t != null)
                {
                    if (t == parent) return true;
                    t = t.parent;
                }

                return false;
            }

            private struct PosterPlacement
            {
                internal string Name;
                internal Vector3 LocalPosition;
                internal Vector3 LocalEulerAngles;
                internal Vector3 Scale;

                internal PosterPlacement(string name, Vector3 localPosition, Vector3 localEulerAngles, Vector3 scale)
                {
                    Name = name;
                    LocalPosition = localPosition;
                    LocalEulerAngles = localEulerAngles;
                    Scale = scale;
                }
            }

            private static void ApplyCustomPosterLayout(Transform ship, bool twoStoryActive)
            {
                Transform customPosters = ship.Find("CustomPosters");
                if (customPosters == null) return;

                int moved = 0;
                ApplyPoster(ship, customPosters, new PosterPlacement(
                    "Poster1",
                    twoStoryActive ? new Vector3(5.4012f, 2.9407f, -18.9355f) : new Vector3(4.6877f, 2.9407f, -19.62f),
                    twoStoryActive ? new Vector3(0f, 231.1166f, 0f) : new Vector3(0f, 118.2274f, 0f),
                    new Vector3(0.6391f, 0.4882f, 2f)), ref moved);
                ApplyPoster(ship, customPosters, new PosterPlacement(
                    "Poster2",
                    twoStoryActive ? new Vector3(5.9419f, 2.4776f, -6.5299f) : new Vector3(6.4202f, 2.4776f, -10.8218f),
                    twoStoryActive ? new Vector3(0f, 270f, 0f) : Vector3.zero,
                    new Vector3(0.7296f, 0.4896f, 1f)), ref moved);
                ApplyPoster(ship, customPosters, new PosterPlacement(
                    "Poster3",
                    twoStoryActive ? new Vector3(10.1364f, 2.8591f, -22.4808f) : new Vector3(9.9186f, 2.8591f, -17.4716f),
                    new Vector3(0f, 180f, 356.3345f),
                    new Vector3(0.7487f, 1.0539f, 1f)), ref moved);
                ApplyPoster(ship, customPosters, new PosterPlacement(
                    "Poster4",
                    twoStoryActive ? new Vector3(5.9419f, 2.5963f, -8.2335f) : new Vector3(5.5699f, 2.5963f, -10.3268f),
                    twoStoryActive ? new Vector3(0f, 270f, 2.68f) : new Vector3(0f, 62.0324f, 2.6799f),
                    new Vector3(0.7289f, 0.9989f, 1f)), ref moved);

                Transform poster5 = FindDirectChild(customPosters, "Poster5");
                bool poster5Vanilla = poster5 != null && poster5.localScale.x < 0.51f;
                ApplyPoster(ship, customPosters, GetPoster5Placement(twoStoryActive, poster5Vanilla), ref moved);

                Transform tips = FindDirectChild(customPosters, "CustomTips");
                bool tipsVanilla = tips != null && tips.localScale.x > 5f;
                ApplyPoster(ship, customPosters, GetTipsPlacement(twoStoryActive, tipsVanilla), ref moved);

                ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayoutFix] CustomPosters wide layout applied to {moved} poster(s).");
            }

            private static PosterPlacement GetPoster5Placement(bool twoStoryActive, bool vanillaModel)
            {
                if (twoStoryActive)
                {
                    return vanillaModel
                        ? new PosterPlacement("Poster5", new Vector3(5.8554f, 2.5882f, -19.9712f), new Vector3(359.4623f, 68.8888f, 180f), new Vector3(0.465f, 0.71f, 1f))
                        : new PosterPlacement("Poster5", new Vector3(5.8425f, 2.5882f, -19.9712f), new Vector3(0f, 270f, 359.8f), new Vector3(0.5516f, 0.769f, 1f));
                }

                return vanillaModel
                    ? new PosterPlacement("Poster5", new Vector3(5.3602f, 2.5882f, -18.3492f), new Vector3(357.7245f, 277.6282f, 180f), new Vector3(0.465f, 0.71f, 1f))
                    : new PosterPlacement("Poster5", new Vector3(5.3602f, 2.5882f, -18.3793f), new Vector3(0f, 118.0114f, 359.8f), new Vector3(0.5516f, 0.769f, 1f));
            }

            private static PosterPlacement GetTipsPlacement(bool twoStoryActive, bool vanillaModel)
            {
                if (twoStoryActive)
                {
                    return vanillaModel
                        ? new PosterPlacement("CustomTips", new Vector3(8.147f, 2.399426f, -21.929f), new Vector3(-270.38f, -321.026f, 219.239f), new Vector3(46.75954f, 100f, 70.89838f))
                        : new PosterPlacement("CustomTips", new Vector3(2.9911f, 2.8174f, -11.7254f), new Vector3(0f, 0f, 358.6752f), new Vector3(0.8596f, 1.2194f, 1f));
                }

                return vanillaModel
                    ? new PosterPlacement("CustomTips", new Vector3(7.7417f, 2.4171f, -16.9514f), new Vector3(90f, 180f, 0f), new Vector3(46.75954f, 100f, 70.89838f))
                    : new PosterPlacement("CustomTips", new Vector3(3.0947f, 2.8174f, -6.7252f), new Vector3(0f, 0f, 358.6752f), new Vector3(0.8596f, 1.2194f, 1f));
            }

            private static void ApplyPoster(Transform ship, Transform parent, PosterPlacement placement, ref int moved)
            {
                if (ship == null) return;

                Transform poster = FindDirectChild(parent, placement.Name);
                if (poster == null || !poster.gameObject.activeInHierarchy) return;

                Vector3 worldPosition = ship.TransformPoint(placement.LocalPosition);
                Quaternion worldRotation = ship.rotation * Quaternion.Euler(placement.LocalEulerAngles);
                poster.position = worldPosition;
                poster.rotation = worldRotation;
                poster.localScale = placement.Scale;
                moved++;
                ShipLayoutBootstrap.Log?.LogDebug($"[ShipLayoutFix] CustomPoster '{placement.Name}' placed at shipLocal={placement.LocalPosition:F3}, world={worldPosition:F3}, localRot={placement.LocalEulerAngles:F1}, worldRot={poster.eulerAngles:F1}, scale={placement.Scale:F3}");
            }

            private static Transform FindDirectChild(Transform parent, string childName)
            {
                if (parent == null) return null;

                Transform exact = parent.Find(childName);
                if (exact != null) return exact;

                for (int i = 0; i < parent.childCount; i++)
                {
                    Transform child = parent.GetChild(i);
                    if (child != null && child.name.StartsWith(childName, StringComparison.OrdinalIgnoreCase))
                        return child;
                }

                return null;
            }

            private static GameObject FindShipObject(Transform ship, string objName)
            {
                if (ship != null)
                {
                    Transform direct = ship.Find(objName);
                    if (direct != null) return direct.gameObject;
                }

                GameObject go = GameObject.Find(HangarShipPath + objName);
                if (go != null) return go;
                return GameObject.Find(objName);
            }
        }
    }
}
