using System.Collections.Generic;
using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Upgrades.PaintJobs
{
    internal sealed class PaintMaterialCache
    {
        private sealed class Source
        {
            internal readonly PaintMaterialFamily Family;
            internal readonly Material[] Schemes = new Material[ShipPaintScheme.PaintedSchemeCount];
            internal bool Referenced;

            internal Source(PaintMaterialFamily family) { Family = family; }
        }

        private readonly PaintJobMaterials _donors = new PaintJobMaterials();
        private readonly Dictionary<Material, Source> _sources = new Dictionary<Material, Source>();
        private readonly Dictionary<Material, Material> _originals = new Dictionary<Material, Material>();
        private readonly List<Material> _unused = new List<Material>();

        internal Material OriginalOf(Material material)
        {
            return !ReferenceEquals(material, null) && _originals.TryGetValue(material, out Material original) ? original : material;
        }

        internal void BeginReconcile()
        {
            foreach (Source source in _sources.Values)
                source.Referenced = false;
        }

        internal Material Paint(Material original, int level)
        {
            if (original == null)
                return original;
            if (!_sources.TryGetValue(original, out Source source))
            {
                PaintMaterialFamily family = PaintJobMaterials.FamilyOf(original);
                if (family == PaintMaterialFamily.None)
                    return original;
                source = new Source(family);
                _sources.Add(original, source);
            }

            source.Referenced = true;
            int scheme = level - ShipPaintScheme.FirstPaintedLevel;
            Material clone = source.Schemes[scheme];
            if (clone != null)
                return clone;

            Material donor = _donors.Get(level, source.Family);
            if (donor == null)
                return original;
            // A destroyed Unity wrapper can still be a dictionary key.
            if (!ReferenceEquals(clone, null)) _originals.Remove(clone);
            clone = PaintJobMaterials.Clone(original, donor, level);
            source.Schemes[scheme] = clone;
            _originals.Add(clone, original);
            return clone;
        }

        internal void EndReconcile()
        {
            // Rewritten arrays and destroyed/replaced renderers release their old sources, including
            // clones of schemes not currently selected. Surviving sources keep at most three clones.
            _unused.Clear();
            foreach (KeyValuePair<Material, Source> pair in _sources)
            {
                if (pair.Key == null || !pair.Value.Referenced)
                    _unused.Add(pair.Key);
            }
            for (int i = 0; i < _unused.Count; i++)
            {
                Material original = _unused[i];
                DestroyClones(_sources[original]);
                _sources.Remove(original);
            }
            _unused.Clear();
        }

        internal void Clear()
        {
            foreach (Source source in _sources.Values)
                DestroyClones(source);
            _sources.Clear();
            _originals.Clear();
            _unused.Clear();
        }

        private void DestroyClones(Source source)
        {
            for (int i = 0; i < source.Schemes.Length; i++)
            {
                Material clone = source.Schemes[i];
                if (ReferenceEquals(clone, null)) continue;
                _originals.Remove(clone);
                if (clone != null) UnityEngine.Object.Destroy(clone);
            }
        }
    }
}
