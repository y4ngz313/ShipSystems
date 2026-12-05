using System;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    /// <summary>
    /// #1904 D7 Fuel Only Travel: while the host has it on and the fuel system is on, every moon
    /// route costs no credits and still costs fuel. Rules only, no game state, so the regression
    /// fixtures run them as shipped. A route's own price is never rewritten for good:
    /// <see cref="ZeroForCall"/> clears it for one purchase call and <see cref="RestoreAfterCall"/>
    /// puts it back, so another mod's price survives and turning the setting off shows it again.
    /// </summary>
    internal static class FuelOnlyTravelPolicy
    {
        /// <summary>
        /// Free routes need the fuel system as well as the host's setting: with the fuel system
        /// off a route would cost nothing at all, so the setting does nothing.
        /// </summary>
        internal static bool IsActive(bool fuelSystemEnabled, bool hostValue) => fuelSystemEnabled && hostValue;

        /// <summary>
        /// A node that buys a route: <c>buyRerouteToMoon</c> names a moon. Vanilla's -1 is no
        /// route and -2 a route's info node (Terminal.cs:607-617); the fuel gate tests the same.
        /// </summary>
        internal static bool IsRouteConfirm(int buyRerouteToMoon) => buyRerouteToMoon >= 0;

        /// <summary>
        /// A node whose text can quote a route's credits: a confirm node, or a route's info node
        /// (-2), whose price vanilla prints as [totalCost] (Terminal.cs:607-609 and 491).
        /// </summary>
        internal static bool IsRouteNode(int buyRerouteToMoon) => buyRerouteToMoon >= 0 || buyRerouteToMoon == -2;

        /// <summary>The credits a route costs: none while active, otherwise its price, never below zero.</summary>
        internal static int EffectiveRouteCredits(int itemCost, bool active) => active ? 0 : Math.Max(0, itemCost);

        /// <summary>
        /// The credit total the host accepts with a route request. Vanilla's host takes the total
        /// the requesting peer computed (StartOfRound.cs:4378-4382); while active the host keeps its
        /// own, so a peer that charged anyway (an older build, or one still waiting for the host's
        /// fuel snapshot) is charged nothing.
        /// </summary>
        internal static int ServerAcceptedCredits(int requestedTotal, int hostCredits, bool active) =>
            active ? hostCredits : requestedTotal;

        /// <summary>
        /// Clears a route's price for one call and returns the price to put back, or 0 when
        /// nothing was cleared (inactive, or the route is already free).
        /// </summary>
        internal static int ZeroForCall(ref int itemCost, bool active)
        {
            if (!active || itemCost == 0)
                return 0;

            int saved = itemCost;
            itemCost = 0;
            return saved;
        }

        /// <summary>
        /// Puts back a price <see cref="ZeroForCall"/> cleared, but only while it still reads 0: a
        /// price another mod wrote during the call is that mod's and stays. A saved 0 changes nothing.
        /// </summary>
        internal static void RestoreAfterCall(ref int itemCost, int saved)
        {
            if (itemCost == 0)
                itemCost = saved;
        }
    }
}
