using System.Collections.Generic;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Upgrades.PaintJobs
{
    /// <summary>Local presentation only; the framework supplies the authoritative effective level.</summary>
    internal sealed class PaintJobsEffect : IRefitEffect
    {
        private sealed class Snapshot
        {
            internal Material[] Applied;
            internal bool Seen;

            internal Snapshot(int count)
            {
                Applied = new Material[count];
            }
        }

        // Exact direct children from the vanilla HangarShip renderer inventory. Do not walk
        // ShipInside's descendants: held items and furniture can be parented there.
        private static readonly string[] VanillaTargets =
        {
            "ShipInside", "ShipHull", "ShipRails", "ShipRailPosts", "CatwalkShip",
            "CatwalkRailLining", "CatwalkRailLiningB",
        };
        // The built Wider hull's root, one per side (WiderShipSideRules.RootName, #1904), and the 2 Story
        // hull. Wider Ship 1.4.3's sibling wall prefabs carry HDRP/Lit HangarShipRoomMetal on Wall and
        // Beams; they are not children of the Wider root, and only the built side's walls exist.
        private static readonly string[] LayoutRoots = { "MelanieShip_LGU", "wall_left", "wall_right" };
        private readonly PaintMaterialCache _materials = new PaintMaterialCache();
        private readonly Dictionary<Renderer, Snapshot> _snapshots = new Dictionary<Renderer, Snapshot>();
        private readonly List<Renderer> _removed = new List<Renderer>();
        private readonly List<MeshRenderer> _layoutRenderers = new List<MeshRenderer>();
        private readonly List<Material> _live = new List<Material>();

        public ShipUpgradeId Id => ShipUpgradeId.PaintJobs;

        public void Apply(int level, RefitEffectContext context)
        {
            Transform root = context.ShipRoot;
            // #1560: the roof turret's paint slots follow the level this pass applies (0 with no ship).
            ShipPaintScheme.NotifyApplied(root == null ? 0 : level);
            if (level < ShipPaintScheme.FirstPaintedLevel || level > ShipPaintScheme.MaxLevel || root == null)
            {
                Remove();
                return;
            }

            _materials.BeginReconcile();
            foreach (Snapshot snapshot in _snapshots.Values)
                snapshot.Seen = false;

            for (int i = 0; i < VanillaTargets.Length; i++)
            {
                Transform target = root.Find(VanillaTargets[i]);
                if (target != null)
                    Reconcile(target.GetComponent<MeshRenderer>(), level);
            }
            for (int i = 0; i < root.childCount; i++)
            {
                Transform layout = root.GetChild(i);
                string name = layout.name;
                bool knownRoot = WiderShipSideRules.IsWiderRootName(name);
                for (int j = 0; j < LayoutRoots.Length; j++)
                {
                    if (name != LayoutRoots[j]) continue;
                    knownRoot = true;
                    break;
                }
                if (!knownRoot) continue;
                // A retiring layout and its replacement share a name until deferred Destroy.
                // Visit every exact-name sibling, including inactive geometry, not Find's first.
                // The second gate is the exact canonical material family, not arbitrary HDRP/Lit.
                _layoutRenderers.Clear();
                layout.GetComponentsInChildren(true, _layoutRenderers);
                for (int j = 0; j < _layoutRenderers.Count; j++)
                    Reconcile(_layoutRenderers[j], level);
            }
            _layoutRenderers.Clear();

            _removed.Clear();
            foreach (KeyValuePair<Renderer, Snapshot> pair in _snapshots)
            {
                if (pair.Key == null || !pair.Value.Seen)
                {
                    RestoreOwnedMaterials(pair.Key, pair.Value);
                    _removed.Add(pair.Key);
                }
            }
            for (int i = 0; i < _removed.Count; i++)
                _snapshots.Remove(_removed[i]);
            _removed.Clear();
            _materials.EndReconcile();
        }

        private void Reconcile(Renderer renderer, int level)
        {
            if (renderer == null) return;
            _live.Clear();
            renderer.GetSharedMaterials(_live);
            bool hasTarget = false;
            for (int i = 0; i < _live.Count; i++)
            {
                if (PaintJobMaterials.FamilyOf(_materials.OriginalOf(_live[i])) != PaintMaterialFamily.None)
                {
                    hasTarget = true;
                    break;
                }
            }
            if (!hasTarget)
            {
                // An external rewrite can remove every paintable slot. Release only any remaining
                // owned clones; the current array and its external materials belong to that writer.
                if (_snapshots.TryGetValue(renderer, out Snapshot retired))
                    RestoreOwnedMaterials(renderer, retired);
                _snapshots.Remove(renderer);
                _live.Clear();
                return;
            }

            if (!_snapshots.TryGetValue(renderer, out Snapshot snapshot))
            {
                snapshot = new Snapshot(_live.Count);
                _snapshots.Add(renderer, snapshot);
            }
            else if (snapshot.Applied.Length != _live.Count)
            {
                snapshot.Applied = new Material[_live.Count];
            }
            snapshot.Seen = true;
            bool changed = false;
            for (int i = 0; i < _live.Count; i++)
            {
                // A layout can rewrite/reorder the array or share one of our clones with another
                // target. Always resolve those back to the source, never clone a painted material.
                Material original = _materials.OriginalOf(_live[i]);
                Material painted = _materials.Paint(original, level);
                snapshot.Applied[i] = painted;
                if (!ReferenceEquals(_live[i], painted)) changed = true;
            }
            if (changed) renderer.sharedMaterials = snapshot.Applied;
            _live.Clear();
        }

        private void RestoreOwnedMaterials(Renderer renderer, Snapshot snapshot)
        {
            if (renderer == null) return;
            _live.Clear();
            renderer.GetSharedMaterials(_live);
            bool changed = false;
            for (int i = 0; i < _live.Count; i++)
            {
                Material original = _materials.OriginalOf(_live[i]);
                if (ReferenceEquals(original, _live[i])) continue;
                _live[i] = original;
                changed = true;
            }
            if (changed)
            {
                // Never replay a stale snapshot over another writer's new slots or material refs.
                if (snapshot.Applied.Length != _live.Count)
                    snapshot.Applied = new Material[_live.Count];
                _live.CopyTo(snapshot.Applied);
                renderer.sharedMaterials = snapshot.Applied;
            }
            _live.Clear();
        }

        private void Remove()
        {
            // Framework calls Apply(0) BEFORE layout teardown: material-source caches in the
            // layout manager must capture these originals, not clones about to be destroyed.
            foreach (KeyValuePair<Renderer, Snapshot> pair in _snapshots)
            {
                RestoreOwnedMaterials(pair.Key, pair.Value);
            }
            _snapshots.Clear();
            _materials.Clear();
            _removed.Clear();
            _layoutRenderers.Clear();
            _live.Clear();
        }
    }
}
