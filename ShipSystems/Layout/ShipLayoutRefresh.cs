using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCore.Modules.Layout;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The ship-layout owner's publisher.
    ///
    /// <para>#610: this used to be a hard-coded fan-out — three private methods called in a row,
    /// one of them reaching the monitor takeover by <c>Type.GetType</c> on the
    /// assembly-qualified string <c>"…TakeoverManager, Y4NGZCompany"</c> and invoking a private
    /// method by reflection. That call was already fragile (it fails silently, by design, if the
    /// type or method is renamed) and after the DLL split it would fail permanently and
    /// invisibly: the takeover would keep monitor state saved from a wall that no longer exists,
    /// and nothing anywhere would say so.</para>
    ///
    /// <para>It is now a publication on <see cref="ShipLayoutNotifications"/>. The publisher does
    /// not know who listens; each consumer subscribes from its own bootstrap, in its own
    /// assembly, at an explicit order. <b>The order is the part that must not change</b> — see
    /// <see cref="ShipLayoutOrders"/>.</para>
    /// </summary>
    internal static class ShipLayoutRefresh
    {
        /// <summary>
        /// Plugin-lifetime, deliberately not reset per session. Subscriptions belong to the
        /// process: re-subscribing on a new lobby would fan out to two copies of every handler,
        /// and unsubscribing on disconnect would leave the next lobby's refits silent. There is
        /// no per-session state here to forget — the handlers re-resolve
        /// <c>ShipCommandController.Instance</c> and <c>StartOfRound.Instance</c> on every call.
        /// The layout module's teardown scope unsubscribes and clears it.
        /// </summary>
        private static bool _subscribed;

        private static readonly System.Action<ShipLayoutChange> BoundsRefreshHandler =
            _ => RefreshStartOfRoundBounds();

        /// <summary>
        /// Subscribes the consumer this assembly's ship-layout owner is responsible for: the
        /// StartOfRound bounds refresh, released through <paramref name="scope"/>.
        /// Idempotent; called from <c>ShipLayoutBootstrap.Initialize</c>.
        ///
        /// <para>Consumers that live behind a feature boundary — the monitor takeover, the
        /// monitor arbiter — subscribe from their own bootstraps instead. That is the whole
        /// point: after the split they are not nameable from here.</para>
        /// </summary>
        internal static void EnsureSubscriptions(RefitRegistrations scope)
        {
            if (_subscribed)
                return;
            _subscribed = true;

            // The orders are Core's, not this file's: the monitor takeover and the surface
            // arbiter slot into the same sequence from their own bootstraps, and after the
            // split none of them can name the others. See ShipLayoutOrders.
            ShipLayoutNotifications.Subscribe(BoundsRefreshHandler, ShipLayoutOrders.ShipBounds);
            scope.Add("ship layout bounds refresh", () =>
            {
                ShipLayoutNotifications.Unsubscribe(BoundsRefreshHandler);
                _subscribed = false;
            });
        }

        /// <summary>
        /// Announces that the ship's layout changed and everything derived from its geometry is
        /// stale. Raised after the layout has been applied and the new objects exist.
        /// </summary>
        internal static void RefreshAllLguReferences()
        {
            ShipLayoutBootstrap.Log?.LogInfo("[ShipLayout] Refreshing LGU references after layout change.");
            ShipLayoutNotifications.PublishFullRefresh("LGU reference refresh");
        }

        private static void RefreshStartOfRoundBounds()
        {
            StartOfRound sor = StartOfRound.Instance;
            if (sor == null) return;

            try
            {
                // The layout applicators moved the BoxColliders directly,
                // but StartOfRound caches Collider references. Re-resolve them.
                BoxCollider bounds = null;
                BoxCollider inner = null;
                BoxCollider strict = null;

                Transform ship = sor.elevatorTransform;
                if (ship != null)
                {
                    bounds = ShipLayoutManager.FindCollider(ship, "ShipBoundsTrigger");
                    inner = ShipLayoutManager.FindCollider(ship, "ShipInnerRoomBoundsTrigger");
                    strict = ShipLayoutManager.FindCollider(ship, "ShipStrictInnerRoomBoundsTrigger");
                }

                if (bounds != null) sor.shipBounds = bounds;
                if (inner != null) sor.shipInnerRoomBounds = inner;
                if (strict != null) sor.shipStrictInnerRoomBounds = strict;

                ShipLayoutBootstrap.Log?.LogInfo("[ShipLayout] StartOfRound bounds refreshed.");
            }
            catch (System.Exception ex)
            {
                ShipLayoutBootstrap.Log?.LogWarning($"[ShipLayout] StartOfRound bounds refresh failed: {ex.Message}");
            }
        }
    }
}
