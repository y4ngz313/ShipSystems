using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>One owned upgrade and its level (always 1..MaxLevel).</summary>
    internal readonly struct RefitLevel
    {
        public readonly ShipUpgradeId Id;
        public readonly int Level;

        public RefitLevel(ShipUpgradeId id, int level)
        {
            Id = id;
            Level = level;
        }
    }

    /// <summary>
    /// The owned upgrades and their levels (#1525 S7p). Level 0 means not owned and has no
    /// entry; every stored level is 1..<see cref="ShipUpgradeCatalog.MaxLevelOf"/> of an active ID.
    /// </summary>
    internal sealed class RefitLedger
    {
        private Dictionary<ShipUpgradeId, int> _levels = new Dictionary<ShipUpgradeId, int>();
        // Rebuilt lazily and never mutated in place, so a handed-out snapshot (RefitStateMessage
        // keeps one) stays valid after the ledger changes.
        private IReadOnlyList<RefitLevel> _orderedLevels = Array.Empty<RefitLevel>();

        /// <summary>The owned levels, ascending by ID.</summary>
        public IReadOnlyList<RefitLevel> Levels
        {
            get
            {
                if (_orderedLevels == null)
                {
                    var levels = new RefitLevel[_levels.Count];
                    int i = 0;
                    foreach (KeyValuePair<ShipUpgradeId, int> entry in _levels)
                        levels[i++] = new RefitLevel(entry.Key, entry.Value);
                    Array.Sort(levels, (left, right) => ((int)left.Id).CompareTo((int)right.Id));
                    _orderedLevels = Array.AsReadOnly(levels);
                }

                return _orderedLevels;
            }
        }

        public int Count => _levels.Count;

        public int LevelOf(ShipUpgradeId id)
        {
            return ShipUpgradeCatalog.IsActive(id) && _levels.TryGetValue(id, out int level) ? level : 0;
        }

        public bool Owns(ShipUpgradeId id)
        {
            return LevelOf(id) >= 1;
        }

        /// <summary>
        /// Sets <paramref name="id"/> to <paramref name="level"/>; 0 removes it. Refuses a
        /// negative level, an inactive ID and a level above its MaxLevel. True when it changed.
        /// </summary>
        public bool SetLevel(ShipUpgradeId id, int level)
        {
            if (level < 0)
                return false;

            if (level == 0)
            {
                if (!_levels.Remove(id))
                    return false;
                _orderedLevels = _levels.Count == 0 ? Array.Empty<RefitLevel>() : null;
                return true;
            }

            if (level > ShipUpgradeCatalog.MaxLevelOf(id))
                return false;
            if (_levels.TryGetValue(id, out int current) && current == level)
                return false;

            _levels[id] = level;
            _orderedLevels = null;
            return true;
        }

        public bool Clear()
        {
            if (_levels.Count == 0)
                return false;

            _levels.Clear();
            _orderedLevels = Array.Empty<RefitLevel>();
            return true;
        }

        /// <summary>
        /// Replaces every level. Entries <see cref="SetLevel"/> would refuse are dropped, and so
        /// is a repeat of an ID already taken (the first wins). True when the ledger changed.
        /// </summary>
        public bool ReplaceWith(IEnumerable<RefitLevel> levels)
        {
            if (levels == null)
                return Clear();

            var replacement = new Dictionary<ShipUpgradeId, int>();
            foreach (RefitLevel entry in levels)
            {
                if (entry.Level < 1 || entry.Level > ShipUpgradeCatalog.MaxLevelOf(entry.Id))
                    continue;
                if (!replacement.ContainsKey(entry.Id))
                    replacement.Add(entry.Id, entry.Level);
            }

            if (SameLevels(replacement))
                return false;

            _levels = replacement;
            _orderedLevels = _levels.Count == 0 ? Array.Empty<RefitLevel>() : null;
            return true;
        }

        public ShipLayoutType ComputeLayout(bool widerInstalled, bool twoStoryInstalled)
        {
            bool wider = widerInstalled && Owns(ShipUpgradeId.WiderShip);
            bool twoStory = twoStoryInstalled && Owns(ShipUpgradeId.TwoStoryShip);
            if (wider && twoStory)
                return ShipLayoutType.WiderAndTwoStory;
            if (wider)
                return ShipLayoutType.Wider;
            if (twoStory)
                return ShipLayoutType.TwoStory;
            return ShipLayoutType.Vanilla;
        }

        private bool SameLevels(Dictionary<ShipUpgradeId, int> other)
        {
            if (other.Count != _levels.Count)
                return false;

            foreach (KeyValuePair<ShipUpgradeId, int> entry in other)
            {
                if (!_levels.TryGetValue(entry.Key, out int level) || level != entry.Value)
                    return false;
            }

            return true;
        }
    }
}
