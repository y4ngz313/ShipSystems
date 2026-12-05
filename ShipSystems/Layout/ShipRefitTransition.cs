using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed class ShipRefitTransition : MonoBehaviour
    {
        private static ShipRefitTransition _instance;

        private CanvasGroup _group;
        private TextMeshProUGUI _title;
        private TextMeshProUGUI _subtitle;
        private bool _running;

        internal static bool IsRunning => _instance != null && _instance._running;

        internal static void Begin(ShipLayoutType layout, Func<IEnumerator> refitOperation)
        {
            EnsureInstance();
            if (_instance._running) return;
            _instance.StartCoroutine(_instance.Run(layout, refitOperation));
        }

        /// <summary>
        /// Disconnect: stops a running transition and the refit operation it drives, and hides
        /// the overlay at once. The operation never reports an outcome.
        /// </summary>
        internal static void Cancel()
        {
            if (_instance == null || !_instance._running) return;

            _instance.StopAllCoroutines();
            if (_instance._group != null)
            {
                _instance._group.alpha = 0f;
                _instance._group.blocksRaycasts = false;
                _instance._group.interactable = false;
            }
            _instance._running = false;
        }

        private static void EnsureInstance()
        {
            if (_instance != null) return;

            GameObject root = new GameObject("LGUShipRefitTransition");
            DontDestroyOnLoad(root);
            _instance = root.AddComponent<ShipRefitTransition>();
            _instance.BuildUi();
        }

        private void BuildUi()
        {
            Canvas canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;

            CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);

            gameObject.AddComponent<GraphicRaycaster>();

            _group = gameObject.AddComponent<CanvasGroup>();
            _group.alpha = 0f;
            _group.blocksRaycasts = false;
            _group.interactable = false;

            Image scrim = gameObject.AddComponent<Image>();
            scrim.color = Color.black;

            RectTransform scrimRect = scrim.rectTransform;
            scrimRect.anchorMin = Vector2.zero;
            scrimRect.anchorMax = Vector2.one;
            scrimRect.offsetMin = Vector2.zero;
            scrimRect.offsetMax = Vector2.zero;

            _title = CreateText(transform, "Title", 42f, FontStyles.UpperCase, new Vector2(0.5f, 0.5f), new Vector2(0f, 36f));
            _subtitle = CreateText(transform, "Subtitle", 23f, FontStyles.Normal, new Vector2(0.5f, 0.5f), new Vector2(0f, -12f));
        }

        private static TextMeshProUGUI CreateText(Transform parent, string name, float size, FontStyles style, Vector2 anchor, Vector2 anchoredPosition)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);

            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = anchor;
            rect.anchorMax = anchor;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = anchoredPosition;
            rect.sizeDelta = new Vector2(900f, 80f);

            TextMeshProUGUI text = go.AddComponent<TextMeshProUGUI>();
            text.alignment = TextAlignmentOptions.Center;
            text.color = new Color(0.96f, 0.98f, 1f, 1f);
            text.fontSize = size;
            text.fontStyle = style;
            text.raycastTarget = false;

            if (HUDManager.Instance != null && HUDManager.Instance.clockNumber != null && HUDManager.Instance.clockNumber.font != null)
                text.font = HUDManager.Instance.clockNumber.font;

            return text;
        }

        private IEnumerator Run(ShipLayoutType layout, Func<IEnumerator> refitOperation)
        {
            _running = true;
            _group.blocksRaycasts = true;
            _group.interactable = true;

            _title.text = "SHIP REFIT";
            _subtitle.text = GetSubtitle(layout);

            yield return FadeTo(1f, 0.55f);
            yield return new WaitForSecondsRealtime(0.25f);

            yield return RunRefitOperation(refitOperation);

            yield return new WaitForSecondsRealtime(0.35f);
            yield return FadeTo(0f, 0.8f);

            _group.blocksRaycasts = false;
            _group.interactable = false;
            _running = false;
        }

        private static IEnumerator RunRefitOperation(Func<IEnumerator> refitOperation)
        {
            if (refitOperation == null)
            {
                yield return new WaitForSecondsRealtime(1.25f);
                yield break;
            }

            IEnumerator operation = null;
            try
            {
                operation = refitOperation();
            }
            catch (Exception ex)
            {
                ShipLayoutBootstrap.Log?.LogError($"[ShipRefit] Failed to start refit operation: {ex.Message}");
                ShipLayoutBootstrap.Log?.LogError(ex.StackTrace);
            }

            if (operation == null)
                yield break;

            while (true)
            {
                bool moveNext = false;
                object current = null;

                try
                {
                    moveNext = operation.MoveNext();
                    if (moveNext)
                        current = operation.Current;
                }
                catch (Exception ex)
                {
                    ShipLayoutBootstrap.Log?.LogError($"[ShipRefit] Refit operation failed: {ex.Message}");
                    ShipLayoutBootstrap.Log?.LogError(ex.StackTrace);
                    break;
                }

                if (!moveNext)
                    break;

                yield return current;
            }
        }

        private IEnumerator FadeTo(float target, float seconds)
        {
            float start = _group.alpha;
            float elapsed = 0f;
            seconds = Mathf.Max(0.01f, seconds);

            while (elapsed < seconds)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / seconds);
                _group.alpha = Mathf.Lerp(start, target, t);
                yield return null;
            }

            _group.alpha = target;
        }

        private static string GetSubtitle(ShipLayoutType layout)
        {
            switch (layout)
            {
                case ShipLayoutType.Wider:
                    return "Installing wider hull module";
                case ShipLayoutType.TwoStory:
                    return "Installing second deck module";
                case ShipLayoutType.WiderAndTwoStory:
                    return "Installing wider hull and second deck modules";
                default:
                    return "Preparing structural module";
            }
        }
    }
}
