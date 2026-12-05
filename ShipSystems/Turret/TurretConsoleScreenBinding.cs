namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>What the console screen shows: the operator's turret view, or the test card's ground.</summary>
    internal enum TurretConsoleScreenSource : byte
    {
        Card = 0,
        View = 1,
    }

    /// <summary>Which material the console screen is built from.</summary>
    internal enum TurretConsoleScreenShader : byte
    {
        /// <summary>The game's own HDRP/Unlit: the display colour is the picture, like the vanilla monitors.</summary>
        Unlit = 0,

        /// <summary>The authored HDRP/Lit material, cloned with every emission path off.</summary>
        LitClone = 1,
    }

    /// <summary>The material operations <see cref="TurretConsoleScreenBinding"/> needs; the console implements it over a UnityEngine.Material.</summary>
    internal interface ITurretConsoleScreenMaterial
    {
        bool HasProperty(string property);

        void SetColor(string property, float r, float g, float b);

        void SetFloat(string property, float value);

        void SetKeyword(string keyword, bool enabled);

        /// <summary>Assigns the screen picture to <paramref name="property"/>, with the console's aspect-fit tiling and offset.</summary>
        void SetTextureMap(string property);

        /// <summary>Turns the shader pass tagged <paramref name="lightMode"/> on or off for this material.</summary>
        void SetShaderPassEnabled(string lightMode, bool enabled);

        /// <summary>Runs HDRP's material validation (HDMaterial.ValidateMaterial), which resets the colour pass's depth test and the depth passes.</summary>
        void Validate();
    }

    /// <summary>The renderer operations <see cref="TurretConsoleScreenBinding.ApplyRendererRecipe"/> needs; the console implements it over a UnityEngine.Renderer.</summary>
    internal interface ITurretConsoleScreenRenderer
    {
        void SetShadows(bool cast, bool receive);

        /// <summary>True: per-object motion vectors (the bundle's setting); false: camera motion only.</summary>
        void SetPerObjectMotion(bool perObject);

        void SetProbes(bool light, bool reflection);
    }

    /// <summary>
    /// The rule for how the console screen material shows its picture, kept free of
    /// Unity types so the regression project links this file.
    /// The bundled <c>TurretConsole_Screen</c> is a bundle-local HDRP/Lit whose compiled variants never include
    /// <c>_EMISSIVE_COLOR_MAP</c>: enabling that keyword with a white <c>_EmissiveColor</c> would drown the picture in a
    /// uniform white emission. The picture lives in the Unlit colour (or the Lit base colour map) and emission stays black.
    /// </summary>
    internal static class TurretConsoleScreenBinding
    {
        /// <summary>The shader the vanilla-profile precedent (LethalCCTV QuadMonitor) builds its screens from.</summary>
        internal const string UnlitShaderName = "HDRP/Unlit";

        internal const string EmissionKeyword = "_EMISSION";
        internal const string EmissiveColorMapKeyword = "_EMISSIVE_COLOR_MAP";
        internal const string BaseColorMapProperty = "_BaseColorMap";
        internal const string EmissiveColorMapProperty = "_EmissiveColorMap";
        internal const string EmissiveColorProperty = "_EmissiveColor";
        internal const string UnlitColorMapProperty = "_UnlitColorMap";
        internal const string BaseMapProperty = "_BaseMap";
        internal const string MainTexProperty = "_MainTex";

        /// <summary>
        /// Every property that can carry the picture, in bind order. The picture goes to each one the
        /// material has: HDRP/Unlit samples <c>_UnlitColorMap</c>, HDRP/Lit <c>_BaseColorMap</c>, the
        /// others cover URP-style and legacy shaders.
        /// </summary>
        internal static readonly string[] TextureProperties =
        {
            UnlitColorMapProperty,
            BaseColorMapProperty,
            BaseMapProperty,
            MainTexProperty,
        };

        /// <summary>Raw emission: none. The Unlit colour (or the Lit base colour map) is the display.</summary>
        internal const float EmissiveLevel = 0f;

        /// <summary>The colour that multiplies the picture; white leaves it untouched.</summary>
        internal const float DisplayTint = 1f;

        /// <summary>Colour properties set to <see cref="DisplayTint"/> on the Unlit material.</summary>
        internal static readonly string[] UnlitTintProperties = { "_UnlitColor", "_BaseColor", "_Color" };

        /// <summary>The Lit material's colour that multiplies <c>_BaseColorMap</c>; the authored dark green would tint the picture.</summary>
        internal const string LitTintProperty = "_BaseColor";

        /// <summary>Colour properties set to <see cref="EmissiveLevel"/> on every material.</summary>
        internal static readonly string[] EmissiveColorProperties = { EmissiveColorProperty, "_EmissiveColorLDR" };

        /// <summary>Opaque, double-sided, depth-writing surface for the Unlit material (the QuadMonitor recipe).</summary>
        internal static readonly (string Name, float Value)[] UnlitSurfaceFloats =
        {
            ("_SurfaceType", 0f),
            ("_BlendMode", 0f),
            ("_ZWrite", 1f),
            ("_TransparentZWrite", 0f),
            ("_AlphaCutoffEnable", 0f),
            ("_DoubleSidedEnable", 1f),
            ("_CullMode", 0f),
        };

        /// <summary>Keywords turned off on the Unlit material: transparency and every emission path.</summary>
        internal static readonly string[] UnlitDisabledKeywords =
        {
            "_SURFACE_TYPE_TRANSPARENT",
            "_BLENDMODE_ALPHA",
            EmissionKeyword,
            EmissiveColorMapKeyword,
        };

        /// <summary>Keywords turned on for the Unlit material.</summary>
        internal static readonly string[] UnlitEnabledKeywords = { "_DOUBLESIDED_ON" };

        /// <summary>Keywords turned off on the cloned Lit material: its emission variants are stripped from the bundle.</summary>
        internal static readonly string[] LitDisabledKeywords = { EmissionKeyword, EmissiveColorMapKeyword };

        /// <summary>HDRP's depth prepass for forward-only materials (the LightMode tag of HDRP/Unlit's prepass).</summary>
        internal const string DepthPrepassLightMode = "DepthForwardOnly";

        /// <summary>HDRP's per-object motion vector pass, which also writes depth for objects that moved.</summary>
        internal const string MotionVectorsLightMode = "MotionVectors";

        /// <summary>The depth test of HDRP/Unlit's colour pass; HDRP's validation sets it to Equal for opaque.</summary>
        internal const string OpaqueZTestProperty = "_ZTestDepthEqualForOpaque";

        /// <summary>UnityEngine.Rendering.CompareFunction.LessEqual: the colour pass draws unless something nearer is already there.</summary>
        internal const float ZTestLessEqual = 4f;

        /// <summary>HDRP/Unlit when the game provides it; the cloned authored Lit material otherwise.</summary>
        internal static TurretConsoleScreenShader ChooseShader(bool unlitFound)
        {
            return unlitFound ? TurretConsoleScreenShader.Unlit : TurretConsoleScreenShader.LitClone;
        }

        /// <summary>The turret view while it exists and is created; the test card otherwise, never an empty material.</summary>
        internal static TurretConsoleScreenSource ResolveScreenSource(bool hasView, bool viewCreated)
        {
            return hasView && viewCreated ? TurretConsoleScreenSource.View : TurretConsoleScreenSource.Card;
        }

        /// <summary>
        /// Puts the material into the display state for <paramref name="shader"/>: emission black and off, the
        /// picture tint white, and for Unlit the opaque double-sided surface. Properties the material lacks are skipped.
        /// </summary>
        internal static void ApplyRecipe<T>(T material, TurretConsoleScreenShader shader)
            where T : ITurretConsoleScreenMaterial
        {
            for (int i = 0; i < EmissiveColorProperties.Length; i++)
            {
                if (material.HasProperty(EmissiveColorProperties[i]))
                    material.SetColor(EmissiveColorProperties[i], EmissiveLevel, EmissiveLevel, EmissiveLevel);
            }

            if (shader == TurretConsoleScreenShader.Unlit)
            {
                for (int i = 0; i < UnlitTintProperties.Length; i++)
                {
                    if (material.HasProperty(UnlitTintProperties[i]))
                        material.SetColor(UnlitTintProperties[i], DisplayTint, DisplayTint, DisplayTint);
                }

                for (int i = 0; i < UnlitSurfaceFloats.Length; i++)
                {
                    if (material.HasProperty(UnlitSurfaceFloats[i].Name))
                        material.SetFloat(UnlitSurfaceFloats[i].Name, UnlitSurfaceFloats[i].Value);
                }

                for (int i = 0; i < UnlitDisabledKeywords.Length; i++)
                    material.SetKeyword(UnlitDisabledKeywords[i], false);
                for (int i = 0; i < UnlitEnabledKeywords.Length; i++)
                    material.SetKeyword(UnlitEnabledKeywords[i], true);
                return;
            }

            // The authored Lit material keeps its own surface settings; only the picture tint and emission change.
            if (material.HasProperty(LitTintProperty))
                material.SetColor(LitTintProperty, DisplayTint, DisplayTint, DisplayTint);
            for (int i = 0; i < LitDisabledKeywords.Length; i++)
                material.SetKeyword(LitDisabledKeywords[i], false);
        }

        /// <summary>
        /// The one way a console screen or sight material is built: the display recipe, then HDRP's
        /// validation, then <see cref="ApplyDrawPath"/>. Validation resets the draw state the override sets, so the
        /// override is part of this sequence for every shader (Unlit and the Lit clone alike) and no caller can
        /// validate without it.
        /// </summary>
        internal static void ApplySurface<T>(T material, TurretConsoleScreenShader shader)
            where T : ITurretConsoleScreenMaterial
        {
            ApplyRecipe(material, shader);
            material.Validate();
            ApplyDrawPath(material);
        }

        /// <summary>
        /// How the screen and sight materials reach the colour buffer. HDMaterial.ValidateMaterial sets
        /// the colour pass's depth test to Equal and re-enables the depth prepass. As validated, the colour pass
        /// draws a pixel only where the depth buffer holds exactly the depth its own prepass (or, for an object
        /// that moved, the motion vector pass) wrote; a pixel where they differ keeps the cleared black plus the
        /// ship's fog. That is the colour of the dark region on the glass, and its steps fall on the glass mesh's
        /// rows. Here the material skips both depth writers and draws with LessEqual, writing its own depth: the
        /// housing recess about 2 cm behind the glass is the nearest prepass depth there, and the sight 4 mm in
        /// front still covers the glass. The Lit clone differs: HDRP/Lit's depth prepass LightMode is DepthOnly, not
        /// DepthForwardOnly, and in deferred its colour goes through GBuffer with _ZTestGBuffer, so disabling
        /// DepthForwardOnly is a no-op there. The LessEqual colour test is set through the same depth-test property
        /// where the clone has it. The console also re-applies it on every rebind of the picture, so a rebind after a
        /// validation elsewhere cannot leave it undone.
        /// </summary>
        internal static void ApplyDrawPath<T>(T material)
            where T : ITurretConsoleScreenMaterial
        {
            material.SetShaderPassEnabled(DepthPrepassLightMode, false);
            material.SetShaderPassEnabled(MotionVectorsLightMode, false);
            if (material.HasProperty(OpaqueZTestProperty))
                material.SetFloat(OpaqueZTestProperty, ZTestLessEqual);
        }

        /// <summary>
        /// Every renderer the screen draws with (glass, scanlines, sight strokes) is a display, not a
        /// surface in the room: it casts and receives no shadow, has no per-object motion vectors (so no pass but
        /// its own colour pass writes its depth) and samples no light or reflection probe. The bundle authors the
        /// glass with all four on.
        /// </summary>
        internal static void ApplyRendererRecipe<T>(T renderer)
            where T : ITurretConsoleScreenRenderer
        {
            renderer.SetShadows(false, false);
            renderer.SetPerObjectMotion(false);
            renderer.SetProbes(false, false);
        }

        /// <summary>
        /// Binds the picture to every <see cref="TextureProperties"/> entry the material has. Returns a bit mask
        /// (bit i = candidate i was set), so a material with none of them reads as 0.
        /// </summary>
        internal static int BindTextureMaps<T>(T material)
            where T : ITurretConsoleScreenMaterial
        {
            int set = 0;
            for (int i = 0; i < TextureProperties.Length; i++)
            {
                if (!material.HasProperty(TextureProperties[i]))
                    continue;
                material.SetTextureMap(TextureProperties[i]);
                set |= 1 << i;
            }

            return set;
        }
    }
}
