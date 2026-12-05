using System;
using System.Globalization;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.TextCore;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Experience.Fonts;
using Y4NGZCore.Diagnostics;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// Presentation: the console screen. The local operator sees the selected gun's camera
    /// (<see cref="ShipTurretApi.View"/>) under a minimal green gunner sight (yaw tape ending at that gun's yaw stops,
    /// pitch ladder, open reticle, the gun's tag <c>T01 PORT</c> or <c>T02 STBD</c> and one state slot); everyone else
    /// sees the same layer as a dim test card on a near-black ground (the idle caption naming both guns, IN USE or
    /// OFFLINE with the selected gun's tag). The sight is one world-space layer
    /// (<see cref="SightLayerName"/>) of unlit line meshes and TextMeshPro labels, built once; geometry and
    /// text come from <see cref="TurretConsoleSightLayout"/> and <see cref="TurretConsoleScreenText"/>.
    /// Nothing here allocates per frame: meshes rebuild preallocated vertices and texts are written through
    /// char buffers only when their key changes.
    /// </summary>
    internal sealed partial class TurretConsole
    {
        /// <summary>The sight layer's root under the screen renderer.</summary>
        internal const string SightLayerName = "TurretConsole_SightLayer";

        /// <summary>The sight floats this far in front of the face centre, clear of the bowed glass.</summary>
        private const float OverlayLiftMetres = 0.004f;

        /// <summary>The scanline overlay's root under the screen renderer, beside <see cref="SightLayerName"/>.</summary>
        private const string ScanlinesName = "TurretConsole_Scanlines";

        /// <summary>HDRP transparent sort priority of the scanlines: negative, so they draw before the sight's TextMeshPro labels.</summary>
        private const int ScanlineSortPriority = -10;

        // Text rows in reference pixels. Each text anchors one edge (or its centre) and may overflow. At the 11 px cap
        // the 3270 face advances about 9.9 px a character: the tag holds "T02 STBD", the caption the idle line with its
        // cursor across the row between the text edges.
        private const float TagWidth = 120f;
        private const float SlotWidth = 120f;
        private const float CaptionWidth = TurretConsoleSightLayout.TextEdgeX * 2f;
        private const float LabelWidth = 40f;
        private const float TextRowHeight = 20f;

        private static readonly int EmissiveColorId = Shader.PropertyToID("_EmissiveColor");

        // One near-black card ground for the whole process; created lazily, never per console.
        private static Texture2D _scrCardBackground;
        private static bool _scrFontWarned;
        private static bool _scrFallbackFontWarned;
        private static bool _scrUnlitWarned;
        private static bool _scrScanlinesWarned;

        private enum ScreenShow : byte
        {
            None = 0,
            Card = 1,
            View = 2,
        }

        private bool _presInitialised;
        private float _presNextPollAt;

        private Material _scrMaterial;
        private Material _scrOriginalMaterial;
        private TurretConsoleScreenShader _scrShader;
        private ScreenShow _scrShow;
        private RenderTexture _scrBoundView;
        private TurretConsoleBlock _scrBlock;

        // Feed scanline overlay: a sibling of the sight layer under the screen renderer; see CreateScanlines.
        private GameObject _scrScan;
        private MeshRenderer _scrScanRenderer;
        private Material _scrScanMaterial;
        private Texture2D _scrScanTexture;
        private float _scrFillScaleY = 1f;
        // Debug: the Debug Tools bus hid the overlay; BindScanlines keeps it hidden across view rebinds.
        private bool _scrScanDebugOff;

        private GameObject _scrSight;
        private Material _scrLineMaterial;
        private Mesh _scrCardMesh;
        private Mesh _scrTickMesh;
        private Mesh _scrPointerMesh;
        private GameObject _scrOperatorMarks;
        private TMP_Text _scrTag;
        private TMP_Text _scrSlot;
        private TMP_Text _scrCaption;
        private readonly TMP_Text[] _scrTapeLabels = new TMP_Text[TurretConsoleSightLayout.MaxTapeLabels];
        private readonly int[] _scrTapeLabelDegrees = new int[TurretConsoleSightLayout.MaxTapeLabels];
        private readonly bool[] _scrTapeLabelShown = new bool[TurretConsoleSightLayout.MaxTapeLabels];
        private readonly float[] _scrTickX = new float[TurretConsoleSightLayout.MaxTapeTicks];
        private readonly bool[] _scrTickMajor = new bool[TurretConsoleSightLayout.MaxTapeTicks];
        private readonly int[] _scrTickDegrees = new int[TurretConsoleSightLayout.MaxTapeTicks];
        private readonly Vector3[] _scrTickVertices = new Vector3[TurretConsoleSightLayout.MaxTapeTicks * 4];
        private readonly TurretConsoleSightRect[] _scrPointerRects = new TurretConsoleSightRect[TurretConsoleSightLayout.PointerStrokeCount];
        private readonly Vector3[] _scrPointerVertices = new Vector3[TurretConsoleSightLayout.PointerStrokeCount * 4];
        private readonly char[] _scrSlotBuffer = new char[TurretConsoleScreenText.SlotBufferLength];
        private readonly char[] _scrLabelBuffer = new char[TurretConsoleScreenText.LabelBufferLength];
        private readonly char[] _scrCaptionBuffer = new char[TurretConsoleScreenText.CaptionBufferLength];
        private bool _scrModeSet;
        private TurretConsoleSightMode _scrMode;
        private int _scrSlotKey = int.MinValue;
        private int _scrYawKey = int.MinValue;
        private float _scrTapeLimit;
        private int _scrTagSide = -1;
        private int _scrPitchKey = int.MinValue;
        private int _scrCursorKey = -1;

        partial void InitializePresentation()
        {
            if (_presInitialised)
                return;
            _presInitialised = true;

            InitializeScreen();
            InitializeIndicators();
        }

        partial void TickPresentation()
        {
            if (!_presInitialised)
                return;

            float now = Time.realtimeSinceStartup;
            bool poll = now >= _presNextPollAt;
            if (poll)
                _presNextPollAt = now + TurretConsoleRules.IndicatorIntervalSeconds;

            TickScreen(poll);
            TickIndicators(poll);
            TickShotAnimation();
        }

        partial void ShutdownPresentation()
        {
            if (!_presInitialised)
                return;
            _presInitialised = false;

            ShutdownIndicators();
            ShutdownScreen();
        }

        private void InitializeScreen()
        {
            Renderer screen = ScreenRenderer;
            if (screen == null)
                return;
            Material shared = screen.sharedMaterial;
            if (shared == null)
                return;

            _scrOriginalMaterial = shared;
            // Keywords cannot go through a MaterialPropertyBlock, hence the one per-console instance.
            // The authored Lit material cannot show the picture as emission (its _EMISSIVE_COLOR_MAP variant is
            // stripped from the bundle), so the game's own HDRP/Unlit carries it like the vanilla monitors do.
            Shader unlit = Shader.Find(TurretConsoleScreenBinding.UnlitShaderName);
            _scrShader = TurretConsoleScreenBinding.ChooseShader(unlit != null);
            if (_scrShader == TurretConsoleScreenShader.Unlit)
            {
                _scrMaterial = new Material(unlit) { name = shared.name + " (Console Unlit)" };
            }
            else
            {
                _scrMaterial = new Material(shared) { name = shared.name + " (Console)" };
                if (!_scrUnlitWarned)
                {
                    _scrUnlitWarned = true;
                    ShipSystemsBootstrap.Log?.LogWarning(
                        $"[LGUShipSystems.TurretConsole] {TurretConsoleScreenBinding.UnlitShaderName} not found; the screen uses the authored Lit material with emission off.");
                }
            }

            // Recipe, HDRP validation and the draw-path override as one sequence, for Unlit and the Lit clone.
            TurretConsoleScreenBinding.ApplySurface(new ScreenMaterialOps(_scrMaterial, null, Vector2.one, Vector2.zero), _scrShader);
            screen.sharedMaterial = _scrMaterial;
            TurretConsoleScreenBinding.ApplyRendererRecipe(new ScreenRendererOps(screen));

            try
            {
                CreateSightLayer(screen);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning("[TurretConsole] Screen sight layer unavailable: " + ex.Message);
                DestroySightLayer();
            }

            try
            {
                CreateScanlines(screen);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning("[TurretConsole] Feed scanlines unavailable: " + ex.Message);
                DestroyScanlines();
            }

            // Never leave the screen on an empty (white Unlit) material between here and the first tick.
            RefreshCard(ResolveScreenMode(false));
        }

        private static void ValidateMaterial(Material material, string what)
        {
            try
            {
                HDMaterial.ValidateMaterial(material);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning("[TurretConsole] " + what + " material validation skipped: " + ex.Message);
            }
        }

        /// <summary>
        /// Builds the sight layer once: world-aligned to the console at the face centre plus the lift, one
        /// unit per reference feed pixel (<see cref="TurretConsoleSightLayout.PixelMetres"/>) whatever the
        /// screen renderer's own scale. Lines are three opaque meshes on one per-console line material; texts
        /// are world-space TextMeshPro in the game's 3270 face.
        /// </summary>
        private void CreateSightLayer(Renderer screen)
        {
            Transform frame = VisualRoot != null ? VisualRoot : transform;
            Transform parent = screen.transform;

            _scrSight = new GameObject(SightLayerName);
            _scrSight.layer = screen.gameObject.layer;
            Transform root = _scrSight.transform;
            root.SetParent(parent, false);

            // The operator looks from root +Z toward the screen, so the layer's forward (the way TMP
            // reads it from behind) points along root -Z: yaw 180 about the root's up.
            root.SetPositionAndRotation(
                frame.TransformPoint(new Vector3(0f, 0f, TurretConsoleScreenText.ScreenFaceCentreZ + OverlayLiftMetres)),
                frame.rotation * Quaternion.Euler(0f, 180f, 0f));
            Vector3 frameScale = frame.lossyScale;
            Vector3 parentScale = parent.lossyScale;
            root.localScale = new Vector3(
                TurretConsoleSightLayout.PixelMetres * ScaleRatio(frameScale.x, parentScale.x),
                TurretConsoleSightLayout.PixelMetres * ScaleRatio(frameScale.y, parentScale.y),
                TurretConsoleSightLayout.PixelMetres * ScaleRatio(frameScale.z, parentScale.z));

            // Same shader and surface as the screen (opaque, double sided, emission off); the ink is the colour.
            _scrLineMaterial = new Material(_scrMaterial.shader) { name = "TurretConsole_SightLines" };
            TurretConsoleScreenBinding.ApplySurface(new ScreenMaterialOps(_scrLineMaterial, null, Vector2.one, Vector2.zero), _scrShader);

            var cardStrokes = new TurretConsoleSightRect[TurretConsoleSightLayout.CardStrokeCount];
            int cardCount = TurretConsoleSightLayout.WriteCardStrokes(cardStrokes);
            var cardVertices = new Vector3[cardCount * 4];
            for (int i = 0; i < cardCount; i++)
                WriteQuad(cardVertices, i, cardStrokes[i]);
            _scrCardMesh = CreateStrokeMesh("TurretConsole_SightCard", cardVertices, false);
            CreateStrokeRenderer(root, "Card", _scrCardMesh);

            _scrTickMesh = CreateStrokeMesh("TurretConsole_SightTape", _scrTickVertices, true);
            CreateStrokeRenderer(root, "Tape", _scrTickMesh);

            // The caret, the pitch pointer and every scale label belong to the live sight only.
            _scrOperatorMarks = new GameObject("Operator");
            _scrOperatorMarks.layer = _scrSight.layer;
            _scrOperatorMarks.transform.SetParent(root, false);
            _scrPointerMesh = CreateStrokeMesh("TurretConsole_SightPointers", _scrPointerVertices, true);
            CreateStrokeRenderer(_scrOperatorMarks.transform, "Pointers", _scrPointerMesh);

            TMP_FontAsset font = ResolveSightFont();
            FaceInfo face = font != null ? font.faceInfo : default;
            float topSize = TurretConsoleSightLayout.FontSizeForCap(TurretConsoleSightLayout.TopCapPixels, face.capLine, face.pointSize, face.scale);
            float labelSize = TurretConsoleSightLayout.FontSizeForCap(TurretConsoleSightLayout.LabelCapPixels, face.capLine, face.pointSize, face.scale);
            Color green = InkColor(TurretConsoleSightInk.Green);
            float edge = TurretConsoleSightLayout.TextEdgeX;

            _scrTag = CreateOverlayText(
                root, "Tag", font, topSize, TextAlignmentOptions.CaplineLeft,
                new Vector2(-edge + TagWidth * 0.5f, TurretConsoleSightLayout.TopRowY), new Vector2(TagWidth, TextRowHeight), green);
            _scrSlot = CreateOverlayText(
                root, "Slot", font, topSize, TextAlignmentOptions.CaplineRight,
                new Vector2(edge - SlotWidth * 0.5f, TurretConsoleSightLayout.TopRowY), new Vector2(SlotWidth, TextRowHeight), green);
            _scrCaption = CreateOverlayText(
                root, "Caption", font, topSize, TextAlignmentOptions.CaplineLeft,
                new Vector2(-edge + CaptionWidth * 0.5f, TurretConsoleSightLayout.CaptionRowY), new Vector2(CaptionWidth, TextRowHeight), green);

            Transform marks = _scrOperatorMarks.transform;
            for (int i = 0; i < _scrTapeLabels.Length; i++)
            {
                TMP_Text label = CreateOverlayText(
                    marks, "TapeLabel" + i, font, labelSize, TextAlignmentOptions.Capline,
                    new Vector2(0f, TurretConsoleSightLayout.TapeLabelY), new Vector2(LabelWidth, TextRowHeight), green);
                label.gameObject.SetActive(false);
                _scrTapeLabels[i] = label;
                _scrTapeLabelDegrees[i] = int.MinValue;
                _scrTapeLabelShown[i] = false;
            }

            for (int i = 0; i < TurretConsoleSightLayout.LadderMarkCount; i++)
            {
                int degrees = TurretConsoleSightLayout.LadderMarkDegrees(i);
                TMP_Text label = CreateOverlayText(
                    marks, "LadderLabel" + i, font, labelSize, TextAlignmentOptions.CaplineRight,
                    new Vector2(TurretConsoleSightLayout.LadderLabelRightX - LabelWidth * 0.5f, degrees * TurretConsoleSightLayout.LadderPixelsPerDegree),
                    new Vector2(LabelWidth, TextRowHeight), green);
                int length = TurretConsoleScreenText.WriteScaleLabel(_scrLabelBuffer, degrees);
                label.SetCharArray(_scrLabelBuffer, 0, length);
            }

            _scrModeSet = false;
            _scrSlotKey = int.MinValue;
            _scrYawKey = int.MinValue;
            _scrPitchKey = int.MinValue;
            _scrCursorKey = -1;
            _scrTagSide = -1;
            UpdateTape(0, ShipTurretApi.YawLimitDeg(ShipTurretApi.SelectedSide));
            UpdatePointer(0);
        }

        private static float ScaleRatio(float numerator, float denominator)
        {
            return denominator > 1e-6f ? numerator / denominator : numerator;
        }

        /// <summary>A mesh of quads, one per four vertices, with its triangles fixed; dynamic meshes then only re-upload vertices.</summary>
        private static Mesh CreateStrokeMesh(string name, Vector3[] vertices, bool dynamic)
        {
            var mesh = new Mesh { name = name };
            if (dynamic)
                mesh.MarkDynamic();
            mesh.SetVertices(vertices);
            int quads = vertices.Length / 4;
            var triangles = new int[quads * 6];
            for (int q = 0; q < quads; q++)
            {
                int v = q * 4;
                int t = q * 6;
                triangles[t] = v;
                triangles[t + 1] = v + 1;
                triangles[t + 2] = v + 2;
                triangles[t + 3] = v;
                triangles[t + 4] = v + 2;
                triangles[t + 5] = v + 3;
            }

            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        private void CreateStrokeRenderer(Transform parent, string name, Mesh mesh)
        {
            GameObject go = new GameObject(name);
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer meshRenderer = go.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = _scrLineMaterial;
            TurretConsoleScreenBinding.ApplyRendererRecipe(new ScreenRendererOps(meshRenderer));
        }

        /// <summary>Quad <paramref name="quad"/> of <paramref name="vertices"/>, wound clockwise as the operator sees it (layer -Z).</summary>
        private static void WriteQuad(Vector3[] vertices, int quad, in TurretConsoleSightRect rect)
        {
            int v = quad * 4;
            vertices[v] = new Vector3(rect.MinX, rect.MinY, 0f);
            vertices[v + 1] = new Vector3(rect.MinX, rect.MaxY, 0f);
            vertices[v + 2] = new Vector3(rect.MaxX, rect.MaxY, 0f);
            vertices[v + 3] = new Vector3(rect.MaxX, rect.MinY, 0f);
        }

        /// <summary>Collapses quad <paramref name="quad"/> to a point so it draws nothing.</summary>
        private static void ClearQuad(Vector3[] vertices, int quad)
        {
            int v = quad * 4;
            vertices[v] = Vector3.zero;
            vertices[v + 1] = Vector3.zero;
            vertices[v + 2] = Vector3.zero;
            vertices[v + 3] = Vector3.zero;
        }

        private static TMP_Text CreateOverlayText(
            Transform parent, string name, TMP_FontAsset font, float fontSize, TextAlignmentOptions alignment,
            Vector2 position, Vector2 size, Color color)
        {
            GameObject go = new GameObject(name);
            go.layer = parent.gameObject.layer;
            Transform t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = new Vector3(position.x, position.y, 0f);
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;

            TextMeshPro text = go.AddComponent<TextMeshPro>();
            if (font != null)
                text.font = font;
            text.fontSize = fontSize;
            text.alignment = alignment;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Overflow;
            text.richText = false;
            text.color = color;
            text.rectTransform.sizeDelta = size;

            MeshRenderer meshRenderer = go.GetComponent<MeshRenderer>();
            if (meshRenderer != null)
            {
                meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
            }

            return text;
        }

        /// <summary>The game's distance-field 3270 (the HUD face); the default-font chain only when none is loaded.</summary>
        private static TMP_FontAsset ResolveSightFont()
        {
            // A font without a material cannot be drawn by TMP at all, so it counts as a miss.
            if (VanillaFonts.TryGetHud3270Sdf(out TMP_FontAsset sdf) && sdf.material != null)
                return sdf;

            if (!_scrFallbackFontWarned)
            {
                _scrFallbackFontWarned = true;
                ModuleLog.ShipSystems.LogWarning("[TurretConsole] No 3270 SDF font loaded; the screen sight uses the fallback font.");
            }

            return ResolveOverlayFont();
        }

        /// <summary>TMP_Settings.defaultFontAsset, then the HUD tip font: the chain of LethalCCTV's QuadMonitor font resolver.</summary>
        private static TMP_FontAsset ResolveOverlayFont()
        {
            try
            {
                if (TMP_Settings.defaultFontAsset != null)
                    return TMP_Settings.defaultFontAsset;
            }
            catch (Exception ex)
            {
                // TMP_Settings can throw before TextMeshPro's resources load; the HUD font below is the fallback.
                if (!_scrFontWarned)
                {
                    _scrFontWarned = true;
                    ModuleLog.ShipSystems.LogWarning("[TurretConsole] TMP_Settings.defaultFontAsset unavailable: " + ex.Message);
                }
            }

            HUDManager hud = HUDManager.Instance;
            if (hud != null && hud.controlTipLines != null && hud.controlTipLines.Length > 0 && hud.controlTipLines[0] != null)
                return hud.controlTipLines[0].font;
            return null;
        }

        private void TickScreen(bool poll)
        {
            if (_scrMaterial == null)
                return;

            // The local operator (or the debug preview) is whoever ShipTurret.ScreenView names; there is
            // one console. A view that is not created (released, or not yet) falls back to the card: never an
            // empty or white material.
            RenderTexture view = ShipTurret.ScreenView;
            bool hasView = view != null;
            bool viewCreated = hasView && view.IsCreated();
            if (TurretConsoleScreenBinding.ResolveScreenSource(hasView, viewCreated) == TurretConsoleScreenSource.View)
            {
                ShowOperatorScreen(view, poll, ResolveScreenMode(viewCreated));
                return;
            }

            if (_scrShow == ScreenShow.View)
                poll = true;
            if (poll)
                RefreshCard(ResolveScreenMode(viewCreated));
        }

        /// <summary>The one sight-mode decision; the availability and operator reads are skipped while a live view decides.</summary>
        private static TurretConsoleSightMode ResolveScreenMode(bool viewCreated)
        {
            bool available = !viewCreated && ShipTurretApi.IsAvailable;
            bool otherOperates = !viewCreated
                && ShipTurretApi.OperatorClientId != ShipTurretAuthority.NoOperator
                && !ShipTurretApi.LocalIsOperator;
            return TurretConsoleRules.ResolveSightMode(viewCreated, available, otherOperates);
        }

        private void ShowOperatorScreen(RenderTexture view, bool poll, TurretConsoleSightMode mode)
        {
            // The view is destroyed and recreated every operate cycle: rebind only when the reference changes.
            bool rebound = _scrShow != ScreenShow.View || !ReferenceEquals(view, _scrBoundView);
            if (rebound)
            {
                _scrShow = ScreenShow.View;
                _scrBoundView = view;
                int setMask = BindScreenTexture(view, view.width, view.height);
                LogScreenBound(view, setMask);
                BindScanlines(view.height);
            }

            // The block comes from the focus partial, so the slot and the hover/refusal tip agree.
            if (poll || rebound)
                _scrBlock = CurrentFocusBlock();
            SetSightMode(mode);

            // Everything on the sight reads the gun whose view is bound, which is the operator's
            // selected gun (ShipTurretApi.SelectedSide) or the debug preview's gun.
            TurretSide side = ShipTurret.ScreenSide;
            UpdateTag(side);
            UpdateSlot(TurretConsoleRules.StatusKey(_scrBlock, ShipTurretApi.GetCooldownRemaining(side)));
            Vector2 aim = ShipTurretApi.GetAim(side);
            UpdateTape(TurretConsoleSightLayout.AimTenths(aim.x), ShipTurretApi.YawLimitDeg(side));
            UpdatePointer(TurretConsoleSightLayout.AimTenths(aim.y));
        }

        /// <summary>At the presentation poll while nobody local operates: the card ground, its mode and the idle cursor.</summary>
        private void RefreshCard(TurretConsoleSightMode mode)
        {
            if (_scrShow != ScreenShow.Card)
            {
                Texture2D background = GetCardBackground();
                int setMask = BindScreenTexture(background, background.width, background.height);
                _scrShow = ScreenShow.Card;
                _scrBoundView = null;
                HideScanlines();
                LogScreenBound(background, setMask);
            }

            SetSightMode(mode);
            UpdateTag(ShipTurretApi.SelectedSide);
            UpdateSlot(0);
            if (mode == TurretConsoleSightMode.Idle)
                UpdateCaption(TurretConsoleScreenText.CursorVisible(Time.realtimeSinceStartup));
        }

        /// <summary>Shows what <paramref name="mode"/> shows; only on a mode change.</summary>
        private void SetSightMode(TurretConsoleSightMode mode)
        {
            if (_scrModeSet && mode == _scrMode)
                return;
            _scrModeSet = true;
            _scrMode = mode;
            _scrSlotKey = int.MinValue;
            _scrCursorKey = -1;
            if (_scrSight == null)
                return;

            bool operating = mode == TurretConsoleSightMode.Operating;
            SetLineInk(InkColor(TurretConsoleSightLayout.LineInk(mode)));
            _scrOperatorMarks.SetActive(operating);
            _scrTag.gameObject.SetActive(mode != TurretConsoleSightMode.Idle);
            _scrCaption.gameObject.SetActive(mode == TurretConsoleSightMode.Idle);
            // The card's tape stands still at yaw 0.
            if (!operating)
                UpdateTape(0, ShipTurretApi.YawLimitDeg(ShipTurretApi.SelectedSide));
        }

        private void SetLineInk(Color color)
        {
            string[] properties = TurretConsoleScreenBinding.UnlitTintProperties;
            for (int i = 0; i < properties.Length; i++)
            {
                if (_scrLineMaterial.HasProperty(properties[i]))
                    _scrLineMaterial.SetColor(properties[i], color);
            }
        }

        private void UpdateSlot(int statusKey)
        {
            if (_scrSlot == null)
                return;

            bool operating = _scrMode == TurretConsoleSightMode.Operating;
            int key = ((int)_scrMode + 1) * 10000 + (operating ? statusKey : 0);
            if (key == _scrSlotKey)
                return;
            _scrSlotKey = key;
            int length = TurretConsoleScreenText.WriteSlot(_scrSlotBuffer, _scrMode, statusKey);
            SetText(_scrSlot, _scrSlotBuffer, length);
            _scrSlot.color = InkColor(TurretConsoleSightLayout.SlotInk(_scrMode, statusKey));
        }

        /// <summary>The top row's tag names <paramref name="side"/>'s gun; written only when the gun changes.</summary>
        private void UpdateTag(TurretSide side)
        {
            if (_scrTag == null || (int)side == _scrTagSide)
                return;
            _scrTagSide = (int)side;
            _scrTag.text = TurretSides.Tag(side);
        }

        private void UpdateCaption(bool cursorVisible)
        {
            if (_scrCaption == null)
                return;

            int key = cursorVisible ? 1 : 0;
            if (key == _scrCursorKey)
                return;
            _scrCursorKey = key;
            int length = TurretConsoleScreenText.WriteIdleCaption(_scrCaptionBuffer, cursorVisible);
            SetText(_scrCaption, _scrCaptionBuffer, length);
        }

        /// <summary>Rebuilds the tape's ticks and moves its labels; only when the yaw's tenths or the gun's yaw stop change.</summary>
        private void UpdateTape(int yawTenths, float yawLimitDeg)
        {
            if (_scrTickMesh == null || (yawTenths == _scrYawKey && yawLimitDeg == _scrTapeLimit))
                return;
            _scrYawKey = yawTenths;
            _scrTapeLimit = yawLimitDeg;

            int count = TurretConsoleSightLayout.WriteTapeTicks(yawTenths / 10f, yawLimitDeg, _scrTickX, _scrTickMajor, _scrTickDegrees);
            int label = 0;
            for (int i = 0; i < TurretConsoleSightLayout.MaxTapeTicks; i++)
            {
                if (i >= count)
                {
                    ClearQuad(_scrTickVertices, i);
                    continue;
                }

                WriteQuad(_scrTickVertices, i, TurretConsoleSightLayout.TapeTickStroke(_scrTickX[i], _scrTickMajor[i]));
                if (_scrTickMajor[i] && label < _scrTapeLabels.Length)
                    ShowTapeLabel(label++, _scrTickX[i], _scrTickDegrees[i]);
            }

            for (; label < _scrTapeLabels.Length; label++)
                HideTapeLabel(label);
            _scrTickMesh.SetVertices(_scrTickVertices);
        }

        private void ShowTapeLabel(int index, float x, int degrees)
        {
            TMP_Text label = _scrTapeLabels[index];
            if (label == null)
                return;

            label.transform.localPosition = new Vector3(x, TurretConsoleSightLayout.TapeLabelY, 0f);
            if (_scrTapeLabelDegrees[index] != degrees)
            {
                _scrTapeLabelDegrees[index] = degrees;
                int length = TurretConsoleScreenText.WriteScaleLabel(_scrLabelBuffer, degrees);
                label.SetCharArray(_scrLabelBuffer, 0, length);
            }

            if (!_scrTapeLabelShown[index])
            {
                _scrTapeLabelShown[index] = true;
                label.gameObject.SetActive(true);
            }
        }

        private void HideTapeLabel(int index)
        {
            TMP_Text label = _scrTapeLabels[index];
            if (label == null || !_scrTapeLabelShown[index])
                return;
            _scrTapeLabelShown[index] = false;
            label.gameObject.SetActive(false);
        }

        /// <summary>Rebuilds the caret and pitch pointer; only when the pitch's tenths change.</summary>
        private void UpdatePointer(int pitchTenths)
        {
            if (_scrPointerMesh == null || pitchTenths == _scrPitchKey)
                return;
            _scrPitchKey = pitchTenths;

            int count = TurretConsoleSightLayout.WritePointerStrokes(_scrPointerRects, pitchTenths / 10f);
            for (int i = 0; i < TurretConsoleSightLayout.PointerStrokeCount; i++)
            {
                if (i < count)
                    WriteQuad(_scrPointerVertices, i, _scrPointerRects[i]);
                else
                    ClearQuad(_scrPointerVertices, i);
            }

            _scrPointerMesh.SetVertices(_scrPointerVertices);
        }

        /// <summary>An empty text goes through the text property, so clearing never relies on SetCharArray with a zero-length range.</summary>
        private static void SetText(TMP_Text text, char[] buffer, int length)
        {
            if (length > 0)
                text.SetCharArray(buffer, 0, length);
            else
                text.text = string.Empty;
        }

        private static Color InkColor(TurretConsoleSightInk ink)
        {
            return RgbColor(TurretConsoleSightLayout.InkRgb(ink));
        }

        private static Color32 RgbColor(int rgb)
        {
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        /// <summary>Binds <paramref name="texture"/> to every candidate property the screen material has; returns the set mask.</summary>
        private int BindScreenTexture(Texture texture, int width, int height)
        {
            // Every rebind (a gun's view, another gun's view after a side switch, the card) re-asserts the
            // draw path, so a validation since the last bind cannot leave the glass on HDRP's depth-equal colour pass.
            TurretConsoleScreenBinding.ApplyDrawPath(new ScreenMaterialOps(_scrMaterial, null, Vector2.one, Vector2.zero));
            if (_scrLineMaterial != null)
                TurretConsoleScreenBinding.ApplyDrawPath(new ScreenMaterialOps(_scrLineMaterial, null, Vector2.one, Vector2.zero));
            TurretConsoleScreenText.FillScale(
                height > 0 ? (float)width / height : 0f,
                TurretConsoleScreenText.ScreenWidthMetres / TurretConsoleScreenText.ScreenHeightMetres,
                out float scaleX, out float scaleY, out float offsetX, out float offsetY);
            _scrFillScaleY = scaleY;
            return TurretConsoleScreenBinding.BindTextureMaps(
                new ScreenMaterialOps(_scrMaterial, texture, new Vector2(scaleX, scaleY), new Vector2(offsetX, offsetY)));
        }

        /// <summary>
        /// The truth log: what the screen is bound to and what the shader exposes, so a white or empty screen
        /// can be diagnosed from the log alone. Built only when the bound source changes, never per frame.
        /// </summary>
        private void LogScreenBound(Texture texture, int setMask)
        {
            Material material = _scrMaterial;
            StringBuilder text = new StringBuilder(512);
            text.Append("[LGUShipSystems.TurretConsole] Screen bound (source=")
                .Append(_scrShow)
                .Append(", shader=")
                .Append(material.shader != null ? material.shader.name : "none")
                .Append(" [")
                .Append(_scrShader)
                .Append("], maps:");
            AppendMapState(text, material, TurretConsoleScreenBinding.BaseColorMapProperty, setMask);
            AppendMapState(text, material, TurretConsoleScreenBinding.EmissiveColorMapProperty, setMask);
            AppendMapState(text, material, TurretConsoleScreenBinding.UnlitColorMapProperty, setMask);
            AppendMapState(text, material, TurretConsoleScreenBinding.BaseMapProperty, setMask);
            AppendMapState(text, material, TurretConsoleScreenBinding.MainTexProperty, setMask);
            text.Append("; _EmissiveColor=");
            if (material.HasProperty(EmissiveColorId))
            {
                Color emissive = material.GetColor(EmissiveColorId);
                text.Append('(').Append(emissive.r.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append(", ").Append(emissive.g.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append(", ").Append(emissive.b.ToString("0.###", CultureInfo.InvariantCulture)).Append(')');
            }
            else
            {
                text.Append("none");
            }

            AppendFloatState(text, material, "_EmissiveIntensity");
            AppendFloatState(text, material, "_UseEmissiveIntensity");
            AppendFloatState(text, material, "_EmissiveExposureWeight");
            text.Append("; ").Append(TurretConsoleScreenBinding.EmissiveColorMapKeyword).Append('=')
                .Append(material.IsKeywordEnabled(TurretConsoleScreenBinding.EmissiveColorMapKeyword));

            RenderTexture rt = texture as RenderTexture;
            if (rt != null)
            {
                text.Append("; texture=").Append(rt.width).Append('x').Append(rt.height)
                    .Append(" format=").Append(rt.format)
                    .Append(" graphicsFormat=").Append(rt.graphicsFormat)
                    .Append(" sRGB=").Append(rt.sRGB)
                    .Append(" IsCreated=").Append(rt.IsCreated());
            }
            else if (texture != null)
            {
                text.Append("; card ground ").Append(texture.width).Append('x').Append(texture.height);
            }
            else
            {
                text.Append("; texture=none");
            }

            text.Append("; sight=").Append(_scrSight != null ? "built" : "none");
            text.Append("; scanlines=").Append(_scrScanRenderer != null ? "built" : "none");
            // What the material reads back, so the Card and View lines both prove what the screen samples.
            text.Append("; sampled=").Append(TextureName(SampledTexture(material)));
            text.Append(')');
            ShipSystemsBootstrap.Log?.LogInfo(text.ToString());
        }

        private static void AppendMapState(StringBuilder text, Material material, string property, int setMask)
        {
            int index = Array.IndexOf(TurretConsoleScreenBinding.TextureProperties, property);
            bool set = index >= 0 && (setMask & (1 << index)) != 0;
            text.Append(' ').Append(property).Append(" has=").Append(material.HasProperty(property));
            if (index >= 0)
                text.Append(" set=").Append(set);
            text.Append(';');
        }

        private static void AppendFloatState(StringBuilder text, Material material, string property)
        {
            if (material.HasProperty(property))
                text.Append(", ").Append(property).Append('=').Append(material.GetFloat(property).ToString("0.###", CultureInfo.InvariantCulture));
        }

        /// <summary>The texture the screen material samples: HDRP/Unlit's _UnlitColorMap, else the Lit clone's _BaseColorMap, else _MainTex.</summary>
        private static Texture SampledTexture(Material material)
        {
            if (material.HasProperty(TurretConsoleScreenBinding.UnlitColorMapProperty))
                return material.GetTexture(TurretConsoleScreenBinding.UnlitColorMapProperty);
            if (material.HasProperty(TurretConsoleScreenBinding.BaseColorMapProperty))
                return material.GetTexture(TurretConsoleScreenBinding.BaseColorMapProperty);
            if (material.HasProperty(TurretConsoleScreenBinding.MainTexProperty))
                return material.GetTexture(TurretConsoleScreenBinding.MainTexProperty);
            return null;
        }

        private static string TextureName(Texture texture)
        {
            if (texture == null)
                return "none";
            return string.IsNullOrEmpty(texture.name) ? "unnamed" : texture.name;
        }

        /// <summary>The material operations <see cref="TurretConsoleScreenBinding"/> drives, over a runtime material of the console.</summary>
        private readonly struct ScreenMaterialOps : ITurretConsoleScreenMaterial
        {
            private readonly Material _material;
            private readonly Texture _texture;
            private readonly Vector2 _scale;
            private readonly Vector2 _offset;

            internal ScreenMaterialOps(Material material, Texture texture, Vector2 scale, Vector2 offset)
            {
                _material = material;
                _texture = texture;
                _scale = scale;
                _offset = offset;
            }

            public bool HasProperty(string property) => _material.HasProperty(property);

            public void SetColor(string property, float r, float g, float b) => _material.SetColor(property, new Color(r, g, b, 1f));

            public void SetFloat(string property, float value) => _material.SetFloat(property, value);

            public void SetKeyword(string keyword, bool enabled)
            {
                if (enabled)
                    _material.EnableKeyword(keyword);
                else
                    _material.DisableKeyword(keyword);
            }

            public void SetTextureMap(string property)
            {
                _material.SetTexture(property, _texture);
                _material.SetTextureScale(property, _scale);
                _material.SetTextureOffset(property, _offset);
            }

            public void SetShaderPassEnabled(string lightMode, bool enabled) => _material.SetShaderPassEnabled(lightMode, enabled);

            public void Validate() => ValidateMaterial(_material, _material.name);
        }

        /// <summary>The renderer operations <see cref="TurretConsoleScreenBinding.ApplyRendererRecipe"/> drives, over a renderer of the screen.</summary>
        private readonly struct ScreenRendererOps : ITurretConsoleScreenRenderer
        {
            private readonly Renderer _renderer;

            internal ScreenRendererOps(Renderer renderer)
            {
                _renderer = renderer;
            }

            public void SetShadows(bool cast, bool receive)
            {
                _renderer.shadowCastingMode = cast ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
                _renderer.receiveShadows = receive;
            }

            public void SetPerObjectMotion(bool perObject)
            {
                _renderer.motionVectorGenerationMode = perObject ? MotionVectorGenerationMode.Object : MotionVectorGenerationMode.Camera;
            }

            public void SetProbes(bool light, bool reflection)
            {
                _renderer.lightProbeUsage = light ? UnityEngine.Rendering.LightProbeUsage.BlendProbes : UnityEngine.Rendering.LightProbeUsage.Off;
                _renderer.reflectionProbeUsage = reflection ? UnityEngine.Rendering.ReflectionProbeUsage.BlendProbes : UnityEngine.Rendering.ReflectionProbeUsage.Off;
            }
        }

        /// <summary>The card's near-black ground: one pixel, point filtered, shared by every console.</summary>
        private static Texture2D GetCardBackground()
        {
            if (_scrCardBackground == null)
            {
                _scrCardBackground = new Texture2D(1, 1, TextureFormat.RGBA32, false)
                {
                    name = "Y4NGZ_TurretConsoleCard",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                };
                _scrCardBackground.SetPixel(0, 0, RgbColor(TurretConsoleSightLayout.BackgroundRgb));
                _scrCardBackground.Apply(false, true);
            }

            return _scrCardBackground;
        }

        /// <summary>
        /// Builds the feed scanline overlay once: a child of the screen renderer holding the screen's own mesh,
        /// lifted <see cref="TurretConsoleScanlines.LiftMetres"/> toward the viewer along the console's face normal
        /// (see there for the glass and sight-plane arithmetic) so it covers the bowed glass and stays behind the
        /// sight layer. A transparent black HDRP/Unlit surface with a generated 1x4 alpha texture, bilinear and
        /// repeating with its mip chain. Fog on transparent stays ON: the game ships HDRP/Unlit's transparent
        /// variants only with <c>_ENABLE_FOG_ON_TRANSPARENT</c>, so without it Unity falls back to the opaque
        /// variant and the black quad blanks the whole glass (the muzzle VFX in <c>ShipTurret.Vfx</c> uses the same recipe).
        /// The fog term is negligible: the operator
        /// stands about 0.5 m away, the overlay's alpha is at most 10 %, and the glass behind it gets the same fog.
        /// It stays disabled until the live view binds. Needs the screen's mesh and HDRP/Unlit; skipped otherwise.
        /// </summary>
        private void CreateScanlines(Renderer screen)
        {
            MeshFilter filter = screen.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null)
            {
                WarnScanlinesOnce("the screen has no mesh to share");
                return;
            }

            Shader unlit = Shader.Find(TurretConsoleScreenBinding.UnlitShaderName);
            if (unlit == null)
            {
                WarnScanlinesOnce(TurretConsoleScreenBinding.UnlitShaderName + " not found");
                return;
            }

            _scrScanTexture = new Texture2D(1, TurretConsoleScanlines.PeriodRows, TextureFormat.RGBA32, true)
            {
                name = "TurretConsole_ScanlinePattern",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Repeat,
            };
            var pixels = new Color32[TurretConsoleScanlines.PeriodRows];
            for (int row = 0; row < pixels.Length; row++)
                pixels[row] = new Color32(255, 255, 255, TurretConsoleScanlines.RowAlphaByte(row));
            _scrScanTexture.SetPixels32(pixels);
            _scrScanTexture.Apply(true, true);

            _scrScanMaterial = new Material(unlit) { name = "TurretConsole_Scanlines" };
            Material material = _scrScanMaterial;
            SetColorIfPresent(material, "_UnlitColor", Color.black);
            SetColorIfPresent(material, "_BaseColor", Color.black);
            SetColorIfPresent(material, "_Color", Color.black);
            SetColorIfPresent(material, TurretConsoleScreenBinding.EmissiveColorProperty, Color.black);
            if (material.HasProperty(TurretConsoleScreenBinding.UnlitColorMapProperty))
                material.SetTexture(TurretConsoleScreenBinding.UnlitColorMapProperty, _scrScanTexture);
            SetFloatIfPresent(material, "_SurfaceType", 1f);
            SetFloatIfPresent(material, "_BlendMode", 0f);
            SetFloatIfPresent(material, "_AlphaCutoffEnable", 0f);
            SetFloatIfPresent(material, "_ZWrite", 0f);
            SetFloatIfPresent(material, "_TransparentZWrite", 0f);
            SetFloatIfPresent(material, "_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            SetFloatIfPresent(material, "_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            SetFloatIfPresent(material, "_AlphaSrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            SetFloatIfPresent(material, "_AlphaDstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            SetFloatIfPresent(material, "_CullMode", (float)UnityEngine.Rendering.CullMode.Off);
            SetFloatIfPresent(material, "_TransparentCullMode", (float)UnityEngine.Rendering.CullMode.Off);
            SetFloatIfPresent(material, "_DoubleSidedEnable", 1f);
            SetFloatIfPresent(material, "_EnableFogOnTransparent", 1f);
            SetFloatIfPresent(material, "_TransparentSortPriority", ScanlineSortPriority);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.EnableKeyword("_BLENDMODE_ALPHA");
            material.EnableKeyword("_DOUBLESIDED_ON");
            material.DisableKeyword("_BLENDMODE_ADD");
            material.DisableKeyword("_ALPHATEST_ON");
            material.EnableKeyword("_ENABLE_FOG_ON_TRANSPARENT");
            material.DisableKeyword(TurretConsoleScreenBinding.EmissionKeyword);
            material.DisableKeyword(TurretConsoleScreenBinding.EmissiveColorMapKeyword);
            ValidateMaterial(material, "Scanline");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent + ScanlineSortPriority;

            _scrScan = new GameObject(ScanlinesName);
            _scrScan.layer = screen.gameObject.layer;
            Transform t = _scrScan.transform;
            t.SetParent(screen.transform, false);
            Transform frame = VisualRoot != null ? VisualRoot : transform;
            t.position = screen.transform.position + frame.TransformVector(0f, 0f, TurretConsoleScanlines.LiftMetres);
            _scrScan.AddComponent<MeshFilter>().sharedMesh = mesh;
            _scrScanRenderer = _scrScan.AddComponent<MeshRenderer>();
            _scrScanRenderer.sharedMaterial = material;
            TurretConsoleScreenBinding.ApplyRendererRecipe(new ScreenRendererOps(_scrScanRenderer));
            _scrScanRenderer.enabled = false;
        }

        /// <summary>Shows the scanlines over the live view at the feed's row pitch; <paramref name="viewHeight"/> is the bound view's height in rows.</summary>
        private void BindScanlines(int viewHeight)
        {
            if (_scrScanRenderer == null)
                return;

            // Offset 0: the dim row sits at the same place on the glass every time the view binds.
            float tiling = TurretConsoleScanlines.TilingY(viewHeight, _scrFillScaleY);
            string map = TurretConsoleScreenBinding.UnlitColorMapProperty;
            if (_scrScanMaterial.HasProperty(map))
            {
                _scrScanMaterial.SetTextureScale(map, new Vector2(1f, tiling));
                _scrScanMaterial.SetTextureOffset(map, Vector2.zero);
            }

            _scrScanRenderer.enabled = tiling > 0f && !_scrScanDebugOff;
        }

        private void HideScanlines()
        {
            if (_scrScanRenderer != null)
                _scrScanRenderer.enabled = false;
        }

        /// <summary>
        /// Debug: hides (or restores) the scanline overlay. While off it stays hidden across view rebinds.
        /// Returns false when the overlay was never built.
        /// </summary>
        internal bool DebugSetScanlines(bool on)
        {
            _scrScanDebugOff = !on;
            if (_scrScanRenderer == null)
                return false;

            if (!on)
                _scrScanRenderer.enabled = false;
            else if (_scrShow == ScreenShow.View && _scrBoundView != null)
                BindScanlines(_scrBoundView.height);
            return true;
        }

        /// <summary>Debug: enables or disables a shader keyword on the live scanline material. False when there is none.</summary>
        internal bool DebugSetScanlineKeyword(string keyword, bool on)
        {
            if (_scrScanMaterial == null || string.IsNullOrEmpty(keyword))
                return false;
            if (on)
                _scrScanMaterial.EnableKeyword(keyword);
            else
                _scrScanMaterial.DisableKeyword(keyword);
            return true;
        }

        /// <summary>Debug: sets a float property on the live scanline material. False when the material or property is absent.</summary>
        internal bool DebugSetScanlineFloat(string property, float value)
        {
            if (_scrScanMaterial == null || string.IsNullOrEmpty(property) || !_scrScanMaterial.HasProperty(property))
                return false;
            _scrScanMaterial.SetFloat(property, value);
            return true;
        }

        private static readonly string[] DebugFloatProperties =
        {
            "_SurfaceType", "_BlendMode", "_SrcBlend", "_DstBlend", "_AlphaSrcBlend", "_AlphaDstBlend", "_ZWrite",
            "_TransparentZWrite", "_CullMode", "_TransparentCullMode", "_DoubleSidedEnable", "_AlphaCutoffEnable",
            "_EnableFogOnTransparent", "_TransparentSortPriority", "_ZTestTransparent", "_ZTestDepthEqualForOpaque",
            "_EmissiveExposureWeight",
        };

        private static readonly string[] DebugColorProperties = { "_UnlitColor", "_Color", "_EmissiveColor" };

        /// <summary>
        /// Debug: multi-line dump of the live screen, scanline and sight-line materials and renderers.
        /// Allocates only when called; returns the exception text if the dump fails.
        /// </summary>
        internal string DebugDescribeScreen()
        {
            try
            {
                CultureInfo ci = CultureInfo.InvariantCulture;
                var text = new StringBuilder(2048);
                RenderTexture view = ShipTurret.ScreenView;
                text.Append("view=");
                if (view != null)
                    text.Append(string.IsNullOrEmpty(view.name) ? "unnamed" : view.name).Append(' ')
                        .Append(view.width).Append('x').Append(view.height)
                        .Append(" created=").Append(view.IsCreated());
                else
                    text.Append("none created=n/a");
                text.Append(" show=").Append(_scrShow)
                    .Append(" boundView=").Append(_scrBoundView != null
                        ? (string.IsNullOrEmpty(_scrBoundView.name) ? "unnamed" : _scrBoundView.name)
                        : "none")
                    .Append(" scanDebugOff=").Append(_scrScanDebugOff)
                    .Append(" fillScaleY=").Append(_scrFillScaleY.ToString("0.###", ci));

                AppendDebugSection(text, "Screen", _scrMaterial, ScreenRenderer, ci);
                AppendDebugSection(text, "Scanlines", _scrScanMaterial, _scrScanRenderer, ci);
                AppendDebugSection(text, "SightLines", _scrLineMaterial, null, ci);
                return text.ToString();
            }
            catch (Exception ex)
            {
                return ex.ToString();
            }
        }

        private static void AppendDebugSection(StringBuilder text, string label, Material material, Renderer renderer, CultureInfo ci)
        {
            text.Append('\n').Append(label).Append(": material=");
            if (material == null)
            {
                text.Append("none");
            }
            else
            {
                Shader shader = material.shader;
                text.Append("shader=").Append(shader != null ? shader.name : "none")
                    .Append(" supported=").Append(shader != null && shader.isSupported)
                    .Append(" queue=").Append(material.renderQueue)
                    .Append(" passes=").Append(material.passCount).Append(" [");
                for (int i = 0; i < material.passCount; i++)
                {
                    string pass = material.GetPassName(i);
                    if (i > 0)
                        text.Append(' ');
                    text.Append(pass).Append(':').Append(material.GetShaderPassEnabled(pass));
                }

                text.Append("] keywords=[").Append(string.Join(" ", material.shaderKeywords)).Append(']')
                    .Append(" renderType=").Append(material.GetTag("RenderType", false));

                text.Append("\n  floats:");
                for (int i = 0; i < DebugFloatProperties.Length; i++)
                    AppendFloatState(text, material, DebugFloatProperties[i]);

                text.Append("\n  colors:");
                for (int i = 0; i < DebugColorProperties.Length; i++)
                {
                    string property = DebugColorProperties[i];
                    if (!material.HasProperty(property))
                        continue;
                    Color c = material.GetColor(property);
                    text.Append(' ').Append(property).Append("=(")
                        .Append(c.r.ToString("0.000", ci)).Append(", ").Append(c.g.ToString("0.000", ci)).Append(", ")
                        .Append(c.b.ToString("0.000", ci)).Append(", ").Append(c.a.ToString("0.000", ci)).Append(')');
                }

                string map = TurretConsoleScreenBinding.UnlitColorMapProperty;
                if (material.HasProperty(map))
                {
                    Texture texture = material.GetTexture(map);
                    Vector2 scale = material.GetTextureScale(map);
                    Vector2 offset = material.GetTextureOffset(map);
                    text.Append("\n  ").Append(map).Append('=').Append(TextureName(texture));
                    if (texture != null)
                        text.Append(' ').Append(texture.width).Append('x').Append(texture.height);
                    text.Append(" scale=(").Append(scale.x.ToString("0.000", ci)).Append(", ").Append(scale.y.ToString("0.000", ci))
                        .Append(") offset=(").Append(offset.x.ToString("0.000", ci)).Append(", ").Append(offset.y.ToString("0.000", ci)).Append(')');
                    if (texture is Texture2D tex2D)
                        text.Append(" format=").Append(tex2D.format).Append(" mips=").Append(tex2D.mipmapCount);
                }
            }

            if (renderer == null)
                return;

            Bounds bounds = renderer.bounds;
            Vector3 position = renderer.transform.position;
            Material shared = renderer.sharedMaterial;
            text.Append("\n  renderer: enabled=").Append(renderer.enabled)
                .Append(" activeInHierarchy=").Append(renderer.gameObject.activeInHierarchy)
                .Append(" layer=").Append(renderer.gameObject.layer)
                .Append(" sharedMaterial=").Append(shared != null ? shared.name : "none")
                .Append(" boundsCenter=").Append(DebugVector(bounds.center, ci))
                .Append(" boundsSize=").Append(DebugVector(bounds.size, ci))
                .Append(" position=").Append(DebugVector(position, ci));
        }

        private static string DebugVector(Vector3 v, CultureInfo ci)
        {
            return "(" + v.x.ToString("0.000", ci) + ", " + v.y.ToString("0.000", ci) + ", " + v.z.ToString("0.000", ci) + ")";
        }

        private void DestroyScanlines()
        {
            if (_scrScan != null)
                Destroy(_scrScan);
            if (_scrScanMaterial != null)
                Destroy(_scrScanMaterial);
            if (_scrScanTexture != null)
                Destroy(_scrScanTexture);
            _scrScan = null;
            _scrScanRenderer = null;
            _scrScanMaterial = null;
            _scrScanTexture = null;
        }

        private static void WarnScanlinesOnce(string reason)
        {
            if (_scrScanlinesWarned)
                return;
            _scrScanlinesWarned = true;
            ModuleLog.ShipSystems.LogWarning("[TurretConsole] Feed scanlines skipped: " + reason + ".");
        }

        private static void SetFloatIfPresent(Material material, string property, float value)
        {
            if (material.HasProperty(property))
                material.SetFloat(property, value);
        }

        private static void SetColorIfPresent(Material material, string property, Color value)
        {
            if (material.HasProperty(property))
                material.SetColor(property, value);
        }

        private void ShutdownScreen()
        {
            DestroySightLayer();
            DestroyScanlines();

            if (ScreenRenderer != null && _scrOriginalMaterial != null && ScreenRenderer.sharedMaterial == _scrMaterial)
                ScreenRenderer.sharedMaterial = _scrOriginalMaterial;
            if (_scrMaterial != null)
                Destroy(_scrMaterial);
            _scrMaterial = null;
            _scrOriginalMaterial = null;
            _scrShow = ScreenShow.None;
            _scrBoundView = null;
        }

        private void DestroySightLayer()
        {
            if (_scrSight != null)
                Destroy(_scrSight);
            if (_scrCardMesh != null)
                Destroy(_scrCardMesh);
            if (_scrTickMesh != null)
                Destroy(_scrTickMesh);
            if (_scrPointerMesh != null)
                Destroy(_scrPointerMesh);
            if (_scrLineMaterial != null)
                Destroy(_scrLineMaterial);

            _scrSight = null;
            _scrCardMesh = null;
            _scrTickMesh = null;
            _scrPointerMesh = null;
            _scrLineMaterial = null;
            _scrOperatorMarks = null;
            _scrTag = null;
            _scrSlot = null;
            _scrCaption = null;
            Array.Clear(_scrTapeLabels, 0, _scrTapeLabels.Length);
            Array.Clear(_scrTapeLabelShown, 0, _scrTapeLabelShown.Length);
            _scrModeSet = false;
        }
    }
}
