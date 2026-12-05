using System;
using System.Collections.Generic;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// The terminal's view of the catalogue refits. Offers, ownership and
    /// purchases all belong to <see cref="ShipCommandController"/>; vanilla store upgrades are
    /// discovered and bought through the vanilla <c>buy</c> path instead.
    /// </summary>
    internal static class ShipUpgradeAdapter
    {
        /// <summary>Replaces <paramref name="into"/> with the refits the controller offers right now.</summary>
        internal static void ReadRefits(List<ShipUpgradeRow> into)
        {
            into.Clear();
            ShipCommandController controller = GetController();
            if (controller == null)
                return;

            try
            {
                controller.RefreshUpgradeStateForTerminal();
                AppendRefits(into, ShipUpgradeCatalog.All, controller,
                    static (owner, id) => GetUpgradeLevel(owner, id),
                    static (owner, id, level) => TryGetRefitPrice(owner, id, level, out int price) ? price : (int?)null,
                    static (owner, id) => GetUpgradeAvailability(owner, id));
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[ShipUpgrades] Failed to read upgrades: {e.Message}");
            }
        }

        /// <summary>Builds the listing from managed state readers without accessing Unity objects.</summary>
        internal static void AppendRefits<TSource>(
            List<ShipUpgradeRow> into,
            IReadOnlyList<ShipUpgradeDefinition> all,
            TSource source,
            Func<TSource, ShipUpgradeId, int> readLevel,
            Func<TSource, ShipUpgradeId, int, int?> readPrice,
            Func<TSource, ShipUpgradeId, ShipUpgradePurchaseResult> readAvailability)
        {
            for (int i = 0; i < all.Count; i++)
            {
                ShipUpgradeDefinition definition = all[i];
                ShipUpgradeId id = definition.Id;

                // #429: an upgrade whose required mod is absent simply does not appear in
                // the terminal listing, rather than showing LOCKED like the other gated
                // reasons (not-in-orbit, quota-gated, max-level). This is a listing-only
                // filter - the host's purchase rules stay the purchase authority.
                if (IsHiddenForMissingShipMod(id))
                    continue;

                // Listed only when offered: on a client by the host's last refit state (no
                // rows before it arrives), at the host's price; on the host by its own keys.
                // The price shown is the next level's.
                int level = readLevel(source, id);
                int? price = readPrice(source, id, level + 1);
                if (!price.HasValue)
                    continue;

                int cost = price.Value;
                ShipUpgradePurchaseResult availability = readAvailability(source, id);
                into.Add(new ShipUpgradeRow
                {
                    Id = id,
                    Title = definition.Title ?? "UNKNOWN",
                    ShortDescription = definition.ShortDescription ?? string.Empty,
                    Level = level,
                    Available = availability == ShipUpgradePurchaseResult.Success,
                    Availability = availability,
                    LockedReason = availability == ShipUpgradePurchaseResult.Success
                        ? string.Empty
                        : ShipCommandController.FormatPurchaseResult(availability, id, cost, 0),
                    Cost = cost,
                });
            }
        }

        /// <summary>
        /// The host's price of <paramref name="level"/> of a refit, for the page's rows: false when
        /// the host offers none. Nothing is priced here; the controller scales the host's level-one
        /// price the same way on the host and on a client.
        /// </summary>
        internal static bool TryGetLevelPrice(ShipUpgradeId id, int level, out int price)
        {
            price = 0;
            ShipCommandController controller = GetController();
            return controller != null && TryGetRefitPrice(controller, id, level, out price);
        }

        /// <summary>
        /// Requests <paramref name="level"/> of a refit through the controller: the host's final
        /// verdict on the host, a sent request on a client (the verdict arrives as
        /// <see cref="ShipCommandController.RefitPurchaseResultReceived"/>). Whether the level may
        /// be bought is the host's call.
        /// </summary>
        internal static string Purchase(Terminal terminal, ShipUpgradeId id, int level)
        {
            ShipCommandController controller = GetController();
            if (controller == null)
                return "Company purchasing relay is unavailable.";

            try
            {
                ShipUpgradePurchaseResult result = controller.TryPurchaseUpgradeFromTerminal(id, level, terminal, out int cost);
                string formatted = ShipCommandController.FormatPurchaseResult(
                    result, id, cost, terminal != null ? terminal.groupCredits : 0);
                return !string.IsNullOrWhiteSpace(formatted) ? formatted : result.ToString();
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[ShipUpgrades] Purchase failed: {e.Message}");
                return "Purchase failed.";
            }
        }

        private static ShipCommandController GetController()
        {
            try
            {
                ShipCommandController.EnsureInstance();
                return ShipCommandController.Instance;
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[ShipUpgrades] Controller unavailable: {e.Message}");
                return null;
            }
        }

        private static int GetUpgradeLevel(ShipCommandController controller, ShipUpgradeId id)
        {
            try
            {
                return controller.GetUpgradeLevel(id);
            }
            catch
            {
                return 0;
            }
        }

        private static bool TryGetRefitPrice(ShipCommandController controller, ShipUpgradeId id, int level, out int price)
        {
            try
            {
                return controller.TryGetRefitPrice(id, level, out price);
            }
            catch
            {
                price = 0;
                return false;
            }
        }

        /// <summary>Reads the controller's listing verdict without duplicating its purchase gates.</summary>
        private static ShipUpgradePurchaseResult GetUpgradeAvailability(ShipCommandController controller, ShipUpgradeId id)
        {
            try
            {
                return controller.GetUpgradeAvailability(id);
            }
            catch
            {
                return ShipUpgradePurchaseResult.NotAvailable;
            }
        }

        // #429: listing-only filter. An upgrade whose catalogue RequiredModGuid names a mod that
        // is not loaded must not appear at all, unlike every other lock reason which still
        // renders as LOCKED. Same predicate as the host's offers and purchase gate; it never throws.
        private static bool IsHiddenForMissingShipMod(ShipUpgradeId id)
        {
            return !RefitModPresence.IsRequiredModPresent(id);
        }
    }
}
