using System;
using System.Collections.Generic;
using Y4NGZCompany.ShipSystems.Upgrades.PaintJobs;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7e/S7f: tracks the renderers of the turret that carry paint-named materials and swaps those slots from
    /// the authored shared material to ONE cached clone per authored material (steel until a PAINT JOBS colour is
    /// bought, the hull colour after), so a level change allocates no arrays and creates no clone after the first
    /// Apply, and the authored asset is never mutated. Generic over the material type so the regression suites drive
    /// it with a fake; <c>Material</c> in game. No UnityEngine usage.
    /// </summary>
    internal sealed class ShipTurretPaintSlots<TMaterial> where TMaterial : class
    {
        private sealed class Entry
        {
            internal TMaterial[] Authored;
            internal TMaterial[] Current;
            internal bool[] IsPaint;
            internal Action<TMaterial[]> Write;
        }

        private readonly Func<TMaterial, string> _nameOf;
        private readonly Func<TMaterial, TMaterial> _clone;
        private readonly Action<TMaterial, ShipTurretPaintLook> _setLook;
        private readonly Action<TMaterial> _destroy;
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Dictionary<TMaterial, TMaterial> _clones = new Dictionary<TMaterial, TMaterial>();

        internal ShipTurretPaintSlots(Func<TMaterial, string> nameOf, Func<TMaterial, TMaterial> clone,
            Action<TMaterial, ShipTurretPaintLook> setLook, Action<TMaterial> destroy)
        {
            _nameOf = nameOf;
            _clone = clone;
            _setLook = setLook;
            _destroy = destroy;
        }

        internal int CloneCount => _clones.Count;

        internal int RendererCount => _entries.Count;

        /// <summary>
        /// One renderer: its authored shared-material array (copied) and a writer that assigns a whole array.
        /// <paramref name="write"/> receives the entry's owned array, which this class keeps mutating: the writer must copy
        /// it (Unity's <c>renderer.sharedMaterials = array</c> copies) and must not retain the reference.
        /// Returns false and registers nothing when no slot's material name passes
        /// <see cref="ShipTurretRigContract.IsPaintMaterialName"/>.
        /// </summary>
        internal bool Register(TMaterial[] authored, Action<TMaterial[]> write)
        {
            if (authored == null || write == null)
                return false;

            var isPaint = new bool[authored.Length];
            bool any = false;
            for (int i = 0; i < authored.Length; i++)
            {
                TMaterial material = authored[i];
                if (material == null || !ShipTurretRigContract.IsPaintMaterialName(_nameOf(material)))
                    continue;

                isPaint[i] = true;
                any = true;
            }

            if (!any)
                return false;

            _entries.Add(new Entry
            {
                Authored = (TMaterial[])authored.Clone(),
                Current = (TMaterial[])authored.Clone(),
                IsPaint = isPaint,
                Write = write,
            });
            return true;
        }

        /// <summary>
        /// Every paint slot uses ONE cached clone per authored material for every level (created on the first Apply,
        /// re-looked on every level change): <see cref="ShipTurretPaintLook.ForLevel"/> gives steel for levels without a
        /// palette tint and the hull colour otherwise. Other slots stay authored; the authored paint material is shown
        /// again only by <see cref="Release"/>. A renderer is written only when its slot array changes, and after
        /// <see cref="Register"/> the call allocates nothing once the clones exist (each entry owns one
        /// <c>Current</c> array that is updated in place).
        /// </summary>
        internal void Apply(int level)
        {
            ShipTurretPaintLook look = ShipTurretPaintLook.ForLevel(level);

            // Re-look first so a clone created earlier follows the new level.
            foreach (TMaterial clone in _clones.Values)
                _setLook(clone, look);

            for (int e = 0; e < _entries.Count; e++)
            {
                Entry entry = _entries[e];
                TMaterial[] current = entry.Current;
                bool changed = false;
                for (int i = 0; i < current.Length; i++)
                {
                    TMaterial slot = entry.Authored[i];
                    if (entry.IsPaint[i])
                        slot = CloneFor(slot, look);

                    if (!ReferenceEquals(slot, current[i]))
                    {
                        current[i] = slot;
                        changed = true;
                    }
                }

                if (changed)
                    entry.Write(current);
            }
        }

        /// <summary>Writes every authored array back, destroys every clone, forgets every renderer.</summary>
        internal void Release()
        {
            for (int e = 0; e < _entries.Count; e++)
                _entries[e].Write((TMaterial[])_entries[e].Authored.Clone());

            foreach (TMaterial clone in _clones.Values)
                _destroy(clone);

            _clones.Clear();
            _entries.Clear();
        }

        private TMaterial CloneFor(TMaterial authored, ShipTurretPaintLook look)
        {
            if (_clones.TryGetValue(authored, out TMaterial existing))
                return existing;

            TMaterial created = _clone(authored);
            _setLook(created, look);
            _clones[authored] = created;
            return created;
        }
    }
}
