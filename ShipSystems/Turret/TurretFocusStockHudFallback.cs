using Y4NGZCompany.Experience.UITheme;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Lifecycle;
using Y4NGZCore.Modules.Hud;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 (U2), #1523 (S2): hides vanilla's stock HUD through <see cref="StationHudHold"/> while the local player
    /// pilots the turret console, when Y4NGZUI is not installed. The hide holds while
    /// <see cref="TurretFocusSignal.IsFocused"/> and the shared Hide HUD at stations setting
    /// (<see cref="StationHudHideSignal.HideAtStations"/>) are both true. Y4NGZUI owns that setting and is the one
    /// publisher, so on the profiles this runs on it reads its default, true; it is consulted all the same, so a
    /// published off is honoured. Y4NGZUI is an optional plugin and Ship Systems never references it; the console only
    /// publishes the focus bit. With Y4NGZUI installed its own turret hold hides the HUD (and its themed surfaces)
    /// instead, so this stays off and the two never stack. Whether Y4NGZUI is loaded is asked once, on the first tick
    /// (after every plugin's Awake, as the chainloader answers only then), and the answer stands for the session.
    ///
    /// <para>Ticked every frame by <c>ShipSystemsBootstrap.Tick</c>, which is cheap when idle: a bool read or two while
    /// the player is not at the console and nothing is held. While focused the hold is re-asserted every tick, which
    /// also picks up a HUD that came back with a new scene. The <see cref="TurretFocusSignal.Changed"/> and
    /// <see cref="StationHudHideSignal.Changed"/> edges start a hide or a release in the call that publishes them, so
    /// the HUD does not wait a frame. A release fades back over <see cref="StationHudHold.FadeSeconds"/>; a HUD gone
    /// with its scene and teardown hand back at once. Known limit: without Y4NGZUI nothing records vanilla's
    /// targetAlpha writes during the hold, so the hand-back is the pre-hold target.</para>
    /// </summary>
    internal static class TurretFocusStockHudFallback
    {
        internal const string Holder = "Y4NGZShipSystems.TurretFocus";

        private static bool _decided;
        private static bool _active;

        // True from the first hide until the release. The fallback's own record, so the idle tick reads a bool rather
        // than asking the registry.
        private static bool _held;

        /// <summary>One frame: hides, re-asserts or releases the stock HUD for the current focus and setting.</summary>
        internal static void Tick()
        {
            if (!_decided)
                Decide();

            if (!_active)
                return;

            bool hide = TurretFocusSignal.IsFocused && StationHudHideSignal.HideAtStations;
            if (!hide && !_held)
                return;

            Observe(hide);
        }

        /// <summary>Teardown: stops observing and hands the HUD back at once.</summary>
        internal static void Shutdown()
        {
            if (_active)
            {
                TurretFocusSignal.Changed -= OnFocusChanged;
                StationHudHideSignal.Changed -= OnHideAtStationsChanged;
            }

            ReleaseNow();
            _active = false;
            _decided = true;
        }

        private static void Decide()
        {
            _decided = true;
            _active = !RefitModPresence.IsPluginLoaded(ModuleHarmonyIds.Ui);
            if (_active)
            {
                TurretFocusSignal.Changed += OnFocusChanged;
                StationHudHideSignal.Changed += OnHideAtStationsChanged;
            }
        }

        private static void OnFocusChanged(bool focused) => Observe(focused && StationHudHideSignal.HideAtStations);

        private static void OnHideAtStationsChanged(bool hideAtStations) =>
            Observe(TurretFocusSignal.IsFocused && hideAtStations);

        private static void Observe(bool hide)
        {
            HUDManager hud = HUDManager.Instance;
            if (hud == null)
            {
                // The HUD is gone with its scene: its groups went with it, only the registry's claims remain.
                ReleaseNow();
                return;
            }

            if (hide)
            {
                StationHudHold.Hold(hud, Holder, StationHudHold.FadeSeconds);
                _held = true;
            }
            else if (_held)
            {
                StationHudHold.Release(Holder);
                _held = false;
            }
        }

        private static void ReleaseNow()
        {
            if (!_held)
                return;

            StationHudHold.ReleaseNow(Holder);
            _held = false;
        }
    }
}
