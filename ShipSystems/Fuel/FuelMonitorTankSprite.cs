using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore;
namespace Y4NGZCompany.ShipSystems.Fuel
{
    /// <summary>Monochrome tank silhouettes; the monitor tints both outline and fill with the readout.</summary>
    internal static class FuelMonitorTankSprite
    {
        private static TMP_SpriteAsset _asset;
        private const int Scale = 4;
        private const int Cell = FuelIconPixels.Size * Scale;
        private const int Columns = 11;
        private const int Width = Cell * Columns;
        private const int Height = Cell * 10;
        private const int LevelsPerFrame = 8;
        private static Shader _shader;
        private static Color32[] _pixels;
        private static List<TMP_SpriteGlyph> _glyphs;
        private static List<TMP_SpriteCharacter> _characters;
        private static Texture2D _texture;
        private static int _level;
        private static int _stage;
        private static bool _unavailable;
        internal static string Icon(float fill)
        {
            // Construction belongs to the monitor's staged warm-up, never a text getter.
            int level = Mathf.Clamp(Mathf.RoundToInt(fill*100f),0,100);
            return _asset == null ? string.Empty : "<sprite name=\"ship_tank_" + level + "\" tint=1>";
        }
        /// <summary>False until the sprite sheet exists; <see cref="Icon"/> renders nothing until then.</summary>
        internal static bool IconsAvailable => _asset != null;
        internal static bool BuildComplete => _asset != null || _unavailable;
        internal static string Readout(float fuel, float capacity) => "<size=230%>" + Icon(fuel / Mathf.Max(1f, capacity)) + "</size>\n<size=85%>" + Y4NGZCompany.ShipSystems.Fuel.FuelPresentation.Tank(fuel, capacity) + "</size>";
        internal static void Install(TMP_Text text)
        {
            if (text == null || _asset == null) return;
            if (text.spriteAsset == null) text.spriteAsset = _asset;
            else if (text.spriteAsset != _asset)
            {
                if (text.spriteAsset.fallbackSpriteAssets == null) text.spriteAsset.fallbackSpriteAssets = new List<TMP_SpriteAsset>();
                if (!text.spriteAsset.fallbackSpriteAssets.Contains(_asset)) text.spriteAsset.fallbackSpriteAssets.Add(_asset);
            }
            text.richText = true;
        }
        /// <summary>One bounded construction stage; true means this frame did work.</summary>
        internal static bool AdvanceBuild(out string stage)
        {
            stage = null;
            if (_asset != null || _unavailable) return false;
            switch (_stage)
            {
                case 0:
                    stage = "SpriteAllocate";
                    _shader = Shader.Find("TextMeshPro/Sprite");
                    if (_shader == null) { _unavailable = true; return true; }
                    _pixels = new Color32[Width * Height];
                    _glyphs = new List<TMP_SpriteGlyph>(101);
                    _characters = new List<TMP_SpriteCharacter>(101);
                    _stage++;
                    break;
                case 1:
                    stage = "SpritePixels";
                    int end = System.Math.Min(101, _level + LevelsPerFrame);
                    for (; _level < end; _level++)
                    {
                        int ox = (_level % Columns) * Cell, oy = (_level / Columns) * Cell;
                        for (int y = 0; y < Cell; y++) for (int x = 0; x < Cell; x++)
                        {
                            int px = x / Scale, py = FuelIconPixels.Size - 1 - y / Scale;
                            bool ink = FuelIconPixels.IsInk(px, py);
                            bool filled = FuelIconPixels.IsInterior(px, py) &&
                                (y - (FuelIconPixels.Size - 1 - FuelIconPixels.InteriorBottom) * Scale) <
                                (FuelIconPixels.InteriorBottom - FuelIconPixels.InteriorTop + 1) * Scale * _level / 100f;
                            if (ink || filled) _pixels[(oy + y) * Width + ox + x] = new Color32(255, 255, 255, 255);
                        }
                        var glyph = new TMP_SpriteGlyph((uint)_level, new GlyphMetrics(Cell, Cell, 0, Cell * .875f, Cell),
                            new GlyphRect(ox, oy, Cell, Cell), 1f, 0);
                        _glyphs.Add(glyph);
                        _characters.Add(new TMP_SpriteCharacter((uint)(0xE100 + _level), glyph) { name = "ship_tank_" + _level, scale = 1f });
                    }
                    if (_level == 101) _stage++;
                    break;
                case 2:
                    stage = "SpriteTexture";
                    _texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false)
                        { name = "ShipFuelTankLevels", filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
                    _stage++;
                    break;
                case 3:
                    stage = "SpriteUpload";
                    _texture.SetPixels32(_pixels);
                    _pixels = null;
                    _stage++;
                    break;
                case 4:
                    stage = "SpriteApply";
                    _texture.Apply(false, true);
                    _stage++;
                    break;
                case 5:
                    stage = "SpriteAsset";
                    var asset = ScriptableObject.CreateInstance<TMP_SpriteAsset>();
                    asset.name = "ShipFuelTankLevels";
                    asset.hideFlags = HideFlags.HideAndDontSave;
#if UNITY_EDITOR
                    typeof(TMP_SpriteAsset).GetField("m_Version", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(asset, "1.1.0");
#else
                    asset.version = "1.1.0";
#endif
                    asset.spriteInfoList = new List<TMP_Sprite>();
                    asset.spriteSheet = _texture;
                    asset.material = new Material(_shader) { mainTexture = _texture, hideFlags = HideFlags.HideAndDontSave };
                    asset.spriteGlyphTable.Clear();
                    asset.spriteGlyphTable.AddRange(_glyphs);
                    asset.spriteCharacterTable.Clear();
                    asset.spriteCharacterTable.AddRange(_characters);
                    asset.UpdateLookupTables();
                    _asset = asset;
                    _glyphs = null;
                    _characters = null;
                    _texture = null;
                    break;
            }
            return true;
        }
    }
}
