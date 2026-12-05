using UnityEngine;
using Y4NGZCompany.ShipSystems.Assets;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.PaintJobs
{
    internal enum PaintMaterialFamily
    {
        None = -1,
        Vinyl = 0,
        Metal = 1,
        Grate = 2,
    }

    internal sealed class PaintJobMaterials
    {
        private const string BundleName = "y4ngz-ship-paint.bundle";
        // Level order from ShipPaintScheme.FirstPaintedLevel; one entry per ShipPaintScheme.PaintedSchemeCount.
        private static readonly string[] Schemes =
        {
            "hazard-orange", "deep-navy", "matte-black", "forest-green", "arctic-white", "crimson-red", "safety-yellow",
        };
        private static readonly string[] Suffixes = { "", "-metal", "-grate" };
        private readonly Material[,] _donors = new Material[Schemes.Length, Suffixes.Length];
        private readonly bool[] _attempted = new bool[Schemes.Length];

        internal static readonly int BaseMap = Shader.PropertyToID("_BaseColorMap");
        internal static readonly int MaskMap = Shader.PropertyToID("_MaskMap");
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int Metallic = Shader.PropertyToID("_Metallic");
        private static readonly int Smoothness = Shader.PropertyToID("_Smoothness");
        private static readonly int[] RemapMin =
        {
            Shader.PropertyToID("_MetallicRemapMin"), Shader.PropertyToID("_AORemapMin"),
            Shader.PropertyToID("_SmoothnessRemapMin"),
        };
        private static readonly int[] RemapMax =
        {
            Shader.PropertyToID("_MetallicRemapMax"), Shader.PropertyToID("_AORemapMax"),
            Shader.PropertyToID("_SmoothnessRemapMax"),
        };

        internal Material Get(int level, PaintMaterialFamily family)
        {
            int scheme = level - ShipPaintScheme.FirstPaintedLevel;
            if (!_attempted[scheme])
            {
                _attempted[scheme] = true;
                if (!SidecarBundle.TryLoad(BundleName, out AssetBundle bundle))
                    return null;

                // A missing family refuses the whole scheme rather than leaving a half-painted ship.
                for (int i = 0; i < Suffixes.Length; i++)
                {
                    string address = $"assets/y4ngz/shipsystems/paint/{Schemes[scheme]}{Suffixes[i]}.mat";
                    Material donor = bundle.LoadAsset<Material>(address);
                    if (!SupportsMaps(donor) || donor.GetTexture(BaseMap) == null || donor.GetTexture(MaskMap) == null)
                    {
                        for (int j = 0; j < Suffixes.Length; j++)
                            _donors[scheme, j] = null;
                        RefitEffects.WarningSink?.Invoke($"[ShipSystems.PaintJobs] Missing HDRP paint maps: {address}");
                        return null;
                    }
                    _donors[scheme, i] = donor;
                }
            }
            return _donors[scheme, (int)family];
        }

        internal static bool SupportsMaps(Material material)
        {
            return material != null && material.shader != null && material.shader.name == "HDRP/Lit"
                && material.HasProperty(BaseMap) && material.HasProperty(MaskMap);
        }

        internal static Material Clone(Material original, Material donor, int level)
        {
            var painted = new Material(original) { name = $"Y4NGZ.PaintJobs.{level}.{original.name}" };
            // Keep the original shader, normals, texture transforms, cutout/culling and render state.
            // The authored map channels are already final values; vanilla tint/remaps must not tint them twice.
            painted.SetTexture(BaseMap, donor.GetTexture(BaseMap));
            painted.SetTexture(MaskMap, donor.GetTexture(MaskMap));
            if (painted.HasProperty(BaseColor)) painted.SetColor(BaseColor, Color.white);
            if (painted.HasProperty(Metallic)) painted.SetFloat(Metallic, 1f);
            if (painted.HasProperty(Smoothness)) painted.SetFloat(Smoothness, 1f);
            for (int i = 0; i < RemapMin.Length; i++)
            {
                if (painted.HasProperty(RemapMin[i])) painted.SetFloat(RemapMin[i], 0f);
                if (painted.HasProperty(RemapMax[i])) painted.SetFloat(RemapMax[i], 1f);
            }
            painted.EnableKeyword("_MASKMAP");
            return painted;
        }

        internal static PaintMaterialFamily FamilyOf(Material material)
        {
            if (!SupportsMaps(material))
                return PaintMaterialFamily.None;

            string name = material.name;
            int length = name.Length;
            // Unity may repeatedly instance a layout material. Accept only its exact suffixes,
            // never a prefix match that also accepts screens, props or our own painted copies.
            while (EndsWith(name, length, " (Instance)") || EndsWith(name, length, " (Clone)"))
                length -= EndsWith(name, length, " (Instance)") ? 11 : 8;

            // Exact active Wider Ship material, not a wildcard for every numbered hull asset.
            if (EqualsName(name, length, "HangarShipHull") || EqualsName(name, length, "HangarShipHull.002"))
                return PaintMaterialFamily.Vinyl;
            if (EqualsName(name, length, "HangarShipRoomMetal") || EqualsName(name, length, "HangarShipFloor"))
                return PaintMaterialFamily.Metal;
            if (EqualsName(name, length, "CatwalkGrate")) return PaintMaterialFamily.Grate;
            if ((EqualsName(name, length, "CatwalkRail") || EqualsName(name, length, "CatwalkRailB")
                || EqualsName(name, length, "CatwalkRailBase") || EqualsName(name, length, "Rail"))
                && material.GetTexture(BaseMap) == null)
                return PaintMaterialFamily.Vinyl;
            return PaintMaterialFamily.None;
        }

        private static bool EqualsName(string name, int length, string expected)
        {
            return length == expected.Length && string.CompareOrdinal(name, 0, expected, 0, length) == 0;
        }

        private static bool EndsWith(string name, int length, string suffix)
        {
            return length >= suffix.Length
                && string.CompareOrdinal(name, length - suffix.Length, suffix, 0, suffix.Length) == 0;
        }
    }
}
