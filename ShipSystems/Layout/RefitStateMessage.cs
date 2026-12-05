using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The host's refit snapshot. Wire (protocol revision 7, #1525 S7p):
    /// <c>[ownedCount, (id, level)..., offeredCount, (id, levelOnePrice)..., applied, target, flags]</c>,
    /// at most <see cref="MaxWireLength"/> ints; flags bit 0 = refit active, bit 1 = refit due.
    /// </summary>
    internal sealed class RefitStateMessage
    {
        public const int MaxWireLength = 128;

        public IReadOnlyList<RefitLevel> Owned { get; }
        public IReadOnlyList<RefitOffer> Offered { get; }
        public ShipLayoutType Applied { get; }
        public ShipLayoutType Target { get; }
        public bool RefitActive { get; }
        public bool RefitDue { get; }

        private RefitStateMessage(
            IReadOnlyList<RefitLevel> owned,
            IReadOnlyList<RefitOffer> offered,
            ShipLayoutType applied,
            ShipLayoutType target,
            bool refitActive,
            bool refitDue)
        {
            Owned = owned;
            Offered = offered;
            Applied = applied;
            Target = target;
            RefitActive = refitActive;
            RefitDue = refitDue;
        }

        public static RefitStateMessage FromHost(
            RefitLedger owned,
            IReadOnlyList<RefitOffer> offered,
            ShipLayoutType applied,
            ShipLayoutType target,
            bool refitActive,
            bool refitDue)
        {
            IReadOnlyList<RefitOffer> snapshot = Array.Empty<RefitOffer>();
            if (offered.Count > 0)
            {
                var copy = new RefitOffer[offered.Count];
                for (int i = 0; i < copy.Length; i++)
                    copy[i] = offered[i];
                snapshot = Array.AsReadOnly(copy);
            }

            return new RefitStateMessage(owned.Levels, snapshot, applied, target, refitActive, refitDue);
        }

        /// <summary>The host's level-one price of <paramref name="id"/>; false when it is not offered.</summary>
        public bool TryGetOffer(ShipUpgradeId id, out int price)
        {
            for (int i = 0; i < Offered.Count; i++)
            {
                if (Offered[i].Id != id)
                    continue;

                price = Offered[i].Price;
                return true;
            }

            price = 0;
            return false;
        }

        public int[] ToWire()
        {
            int ownedCount = Owned.Count;
            var payload = new int[ownedCount * 2 + Offered.Count * 2 + 5];
            payload[0] = ownedCount;
            int offset = 1;
            for (int i = 0; i < ownedCount; i++)
            {
                payload[offset++] = (int)Owned[i].Id;
                payload[offset++] = Owned[i].Level;
            }

            payload[offset++] = Offered.Count;
            for (int i = 0; i < Offered.Count; i++)
            {
                payload[offset++] = (int)Offered[i].Id;
                payload[offset++] = Offered[i].Price;
            }
            payload[offset++] = (int)Applied;
            payload[offset++] = (int)Target;
            payload[offset] = (RefitActive ? 1 : 0) | (RefitDue ? 2 : 0);
            return payload;
        }

        public static bool TryFromWire(IReadOnlyList<int> payload, out RefitStateMessage message)
        {
            message = null;
            if (payload == null)
                return false;

            int length = payload.Count;
            if (length < 5 || length > MaxWireLength)
                return false;

            int ownedCount = payload[0];
            if (ownedCount < 0 || ownedCount > (length - 5) / 2)
                return false;

            int ownedElements = ownedCount * 2;
            int offeredCount = payload[ownedElements + 1];
            int offeredElements = length - ownedElements - 5;
            if (offeredCount < 0 || offeredElements % 2 != 0 || offeredCount != offeredElements / 2)
                return false;

            int applied = payload[length - 3];
            int target = payload[length - 2];
            int flags = payload[length - 1];
            if (!IsDefinedLayout(applied) || !IsDefinedLayout(target) || flags < 0 || flags > 3)
                return false;

            List<RefitOffer> offered = null;
            int offset = ownedElements + 2;
            for (int i = 0; i < offeredCount; i++)
            {
                ShipUpgradeId id = (ShipUpgradeId)payload[offset++];
                int price = payload[offset++];
                if (price < 0)
                    return false;
                if (!ShipUpgradeCatalog.IsActive(id))
                    continue;

                if (offered == null)
                    offered = new List<RefitOffer>(Math.Min(offeredCount, ShipUpgradeCatalog.All.Count));

                bool duplicate = false;
                for (int j = 0; j < offered.Count; j++)
                {
                    if (offered[j].Id == id)
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (!duplicate)
                    offered.Add(new RefitOffer(id, price));
            }

            // Owned entries: a level below 1 is malformed and refuses the whole state; an
            // inactive ID, a level above its MaxLevel or a repeated ID is dropped (the first of
            // an ID wins), as inactive offers are.
            var owned = new RefitLedger();
            for (int i = 0; i < ownedCount; i++)
            {
                ShipUpgradeId id = (ShipUpgradeId)payload[1 + i * 2];
                int level = payload[2 + i * 2];
                if (level < 1)
                    return false;
                if (owned.LevelOf(id) == 0)
                    owned.SetLevel(id, level);
            }

            IReadOnlyList<RefitOffer> offers = offered == null
                ? Array.Empty<RefitOffer>()
                : offered.AsReadOnly();
            message = new RefitStateMessage(
                owned.Levels, offers, (ShipLayoutType)applied, (ShipLayoutType)target,
                (flags & 1) != 0, (flags & 2) != 0);
            return true;
        }

        private static bool IsDefinedLayout(int value)
        {
            switch ((ShipLayoutType)value)
            {
                case ShipLayoutType.Vanilla:
                case ShipLayoutType.Wider:
                case ShipLayoutType.TwoStory:
                case ShipLayoutType.WiderAndTwoStory:
                    return true;
                default:
                    return false;
            }
        }
    }
}
