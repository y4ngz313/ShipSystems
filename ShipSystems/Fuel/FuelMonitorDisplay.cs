using System;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.Core.Compat;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Rendering;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Monitor;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    /// <summary>
    /// The ship fuel readout, rendered so that it looks like it belongs to whatever monitor
    /// wall the player actually has.
    ///
    /// <para><b>Three hosts, auto-detected, no config for the look.</b></para>
    /// <list type="number">
    /// <item><description><b>GeneralImprovements Better Monitors, slot free.</b> The readout is
    /// handed to GI as text and GI renders it — its font, its size, its green, its navy plate,
    /// its camera, its material. The fuel screen is not styled <em>like</em> a GI monitor; it
    /// <em>is</em> one, in the same "LABEL:\nVALUE" shape GI uses for DOOR POWER and
    /// SHIP SCRAP.</description></item>
    /// <item><description><b>GI Better Monitors, but no usable text canvas</b> — an older or
    /// newer GI without the API, or a slot the player pointed at one of GI's own monitors. The
    /// offscreen rig paints a RenderTexture through the property-block lease instead, dressed in
    /// GI's own palette and the game's monitor font so the mismatch is as small as the mechanism
    /// allows.</description></item>
    /// <item><description><b>No monitor-wall mod at all.</b>
    /// <see cref="VanillaFuelMonitorPanel"/> clones the stock profit-quota screen onto a spare
    /// vanilla monitor face. See that class for why it writes no material.</description></item>
    /// </list>
    ///
    /// <para><b>No material writes.</b> Writing monitor materials directly —
    /// <c>new Material(source)</c>, <c>sharedMaterial =</c>, or an unconditional forced-white
    /// <c>_EmissiveColor</c> plus <c>EnableKeyword</c> — floods the screens white, and none of the
    /// three paths above does any of that. Under GI the only thing this assembly ever hands the
    /// hardware is a <see cref="RenderTexture"/> passed to
    /// <see cref="GeneralImprovementsMonitorPropertyBlock.Apply"/>, which gates the emissive push
    /// behind the material's own <c>_EMISSIVE_COLOR_MAP</c> keyword — and on the text path, not
    /// even that. The vanilla path is UI graphics on the ship's own canvas and is reachable only
    /// when <see cref="FuelMonitorHost.ForeignMonitorWallPresent"/> is false, so it can never run
    /// against a GI-managed renderer.</para>
    /// </summary>
    internal sealed partial class FuelMonitorDisplay
    {
        private const int RenderWidth = 320;
        private const int RenderHeight = 256;
        private const float RebindSeconds = 0.10f;
        private readonly FuelReadoutAnimation _readout = new FuelReadoutAnimation();

        /// <summary>
        /// Ceremonies at or above this priority paint the WHOLE wall, the configured slot
        /// included, so the fuel monitor hands its slot back for the duration rather than
        /// fighting them at the property-block layer. The full-screen takeover, the round-end
        /// performance report and any safety message all sit at or above it.
        ///
        /// <para><b>The quota announcement is deliberately not in this set.</b> It binds only
        /// the three large lower monitors and the map screen —
        /// <c>GeneralImprovementsMonitors.EnumerateAnnouncementSurfaces</c> — so a fuel readout
        /// on one of the small upper slots is not a surface it wants. Standing down for it
        /// would clear GI's text canvas and leave an empty navy screen beside a presentation
        /// that has no use for it. The slot-level overlap that <em>can</em> happen is answered
        /// by <see cref="YieldsToAnnouncementOverlay"/> instead of by a wall-wide priority
        /// threshold.</para>
        /// </summary>
        private const MonitorPriority StandDownAtOrAbove = MonitorPriority.QuotaTakeover;

        private static FuelMonitorDisplay _instance;
        private static bool _surfaceRegistered;

        private readonly int _ownerToken = GeneralImprovementsMonitorPropertyBlock.NextOwnerToken();
        private readonly VanillaFuelMonitorPanel _vanillaPanel = new VanillaFuelMonitorPanel();

        private readonly OffscreenTextRig _rig =
            new OffscreenTextRig("FuelMonitor", OffscreenRigSlot.PowerFuel, RenderWidth, RenderHeight);

        private GeneralImprovementsMonitorPropertyBlock _slotBinding;
        private MeshRenderer _boundRenderer;
        private int _boundMaterialIndex;
        private bool _slotHostsText;

        private readonly FuelMonitorLease _lease;
        private float _nextRebindAt;
        private int _lastPercent = -1;
        private string _body;
        // BuildBody's inputs at the last build: an unchanged reading reuses the string.
        private string _builtBody;
        private float _builtFuel;
        private float _builtCapacity;
        private int _builtPercent;
        private bool _builtColors;
        private bool _builtIcons;
        private bool _standingDown;
        private string _standDownReason = string.Empty;
        private bool _loggedMissingSlot;
        private bool _loggedOccupiedSlot;
        private string _resolvedSlotName = string.Empty;
        private bool _audioPrewarmed;
        private bool _firstBuildComplete;
        private int _buildStageFrame = -1;
        private int _buildFrames;
        private double _buildMilliseconds;
        private double _largestBuildStageMilliseconds;
        internal bool FirstBuildComplete => _firstBuildComplete;

        private FuelMonitorDisplay()
        {
            _lease = new FuelMonitorLease(OnDisplaced);
        }

        internal static FuelMonitorDisplay Instance => _instance;

        internal static void EnsureInstance()
        {
            if (_instance != null) return;
            _instance = new FuelMonitorDisplay();
        }

        internal static void Shutdown()
        {
            _instance?.Teardown();
            _instance = null;
        }

        private static bool FeatureEnabled =>
            ShipSystemsBootstrap.FuelMonitorEnabled == null ||
            ShipSystemsBootstrap.FuelMonitorEnabled.Value;

        private static string ConfiguredSlot =>
            ShipSystemsBootstrap.FuelMonitorGeneralImprovementsSlot != null
                ? ShipSystemsBootstrap.FuelMonitorGeneralImprovementsSlot.Value
                : "Screen9";

        /// <summary>
        /// True when a fuel readout can be hosted somewhere on this profile — GI's wall is up, or
        /// no wall mod is installed and the stock faces are ours to clone. Reports availability,
        /// not whether the readout is painting this instant.
        /// </summary>
        internal static bool HostAvailable =>
            GeneralImprovementsMonitors.BetterMonitorsActive ||
            !FuelMonitorHost.ForeignMonitorWallPresent;

        /// <summary>
        /// Drive from the ship-systems tick. Everything is re-evaluated every call: GI
        /// rebuilds its MonitorGroup on <c>StartOfRound.Start</c> and on client join, so no
        /// renderer, material index or lease is assumed to survive between ticks.
        /// </summary>
        internal void Tick()
        {
            try
            {
                if (!FeatureEnabled || !ShipSystemsController.IsFuelSystemEnabled())
                {
                    ReleaseEverything();
                    return;
                }
                if (_buildStageFrame == Time.frameCount) return;
                if (!HostAvailable)
                {
                    // A foreign wall with no active GI host does not expose stock faces we own.
                    ReleaseEverything();
                    return;
                }

                if (!_audioPrewarmed)
                {
                    long start = System.Diagnostics.Stopwatch.GetTimestamp();
                    ShipSystemsController.Instance?.PrewarmFuelMonitorAudio();
                    _audioPrewarmed = true;
                    RecordBuildStage("AudioPrewarm", start);
                    return;
                }
                if (!FuelMonitorTankSprite.BuildComplete)
                {
                    long spriteStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (FuelMonitorTankSprite.AdvanceBuild(out string spriteStage))
                    {
                        RecordBuildStage(spriteStage, spriteStart);
                        return;
                    }
                }
                if (_countdownSource != null) _countdownSource.transform.position = SoundPosition;

                if (GeneralImprovementsMonitors.BetterMonitorsActive)
                {
                    // GI owns the wall. Nothing vanilla may exist alongside it.
                    _vanillaPanel.Teardown();
                    TickGeneralImprovements();
                    return;
                }

                TickVanilla();
            }
            catch (Exception ex)
            {
                ShipSystemsBootstrap.Log?.LogWarning(
                    $"[LGUShipSystems.FuelMonitor] Tick failed; standing down. {ex.GetType().Name}: {ex.Message}");
                ReleaseEverything();
                _rig.Destroy();
            }
        }

        private void RecordBuildStage(string stage, long start)
        {
            double milliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000d /
                System.Diagnostics.Stopwatch.Frequency;
            _buildStageFrame = Time.frameCount;
            if (!_firstBuildComplete)
            {
                _buildFrames++;
                _buildMilliseconds += milliseconds;
                _largestBuildStageMilliseconds = Math.Max(_largestBuildStageMilliseconds, milliseconds);
            }
            ShipSystemsBootstrap.Log?.LogInfo(
                $"[LGUShipSystems.Perf] FuelMonitor.Stage.{stage} frame={Time.frameCount} took {milliseconds:0.00}ms.");
        }

        private void ReportFirstRender(long start)
        {
            if (_firstBuildComplete) return;
            RecordBuildStage("FirstRender", start);
            _firstBuildComplete = true;
            ShipSystemsBootstrap.Log?.LogInfo(
                $"[LGUShipSystems.Perf] FuelMonitor first build: {_buildMilliseconds:0.00}ms over {_buildFrames} frame(s) (largestFrame={_largestBuildStageMilliseconds:0.00}ms).");
        }

        private bool PrepareMonitorAudio()
        {
            if (_countdownSource != null) return false;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            PrepareCountdownSource();
            RecordBuildStage("AudioSource", start);
            return true;
        }

        // ---- host: GeneralImprovements ---------------------------------------------------

        private void TickGeneralImprovements()
        {
            EnsureSurfaceRegistered();
            _lease.Ensure();

            if (ShouldStandDown())
            {
                if (!_standingDown)
                {
                    _standingDown = true;
                    GeneralImprovementsMonitors.LogStandDown(
                        ShipSystemsBootstrap.Log,
                        "FuelMonitor",
                        _standDownReason.Length > 0
                            ? _standDownReason
                            : "a wall-wide ceremony owns the monitors");
                }
                ReleaseGeneralImprovementsSlot();
                return;
            }

            _standingDown = false;
            MaintainSlotBinding();
            if (_buildStageFrame == Time.frameCount || _boundRenderer == null) return;
            if (PrepareMonitorAudio()) return;
            RefreshContent();
        }

        // ---- host: vanilla ---------------------------------------------------------------

        private void TickVanilla()
        {
            // Nothing GI-shaped may be held while the stock wall is the host.
            ReleaseGeneralImprovementsSlot();
            _rig.Destroy();

            EnsureSurfaceRegistered();
            _lease.Ensure();

            if (ShouldStandDown())
            {
                _standingDown = true;
                _vanillaPanel.Hide();
                return;
            }

            _standingDown = false;
            if (!_vanillaPanel.IsBuilt)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                if (_vanillaPanel.AdvanceBuild(out string stage))
                    RecordBuildStage(stage, start);
                return;
            }
            if (PrepareMonitorAudio()) return;
            long renderStart = _firstBuildComplete ? 0L : System.Diagnostics.Stopwatch.GetTimestamp();
            if (!TryReadFuel(out float fill01)) return;

            int percent = Mathf.RoundToInt(fill01 * 100f);
            string nextBody = CurrentBody(percent);
            if (nextBody != _body || _lastPercent < 0)
            {
                _lastPercent = percent;
                _body = nextBody;
            }

            // Unconditional, and cheap by construction: Show is two reference checks, two bool
            // compares and one string compare. It has to run every tick because it is also what
            // brings the panel back after a stand-down, which can end on an unchanged reading.
            if (_body != null)
            {
                _vanillaPanel.Show(_body);
                ReportFirstRender(renderStart);
            }
        }

        /// <summary>
        /// True while something that genuinely covers this slot owns a monitor surface. The
        /// arbiter's surfaces are independent, so a takeover holding <c>monitor.wall</c> does
        /// NOT displace a <c>monitor.power</c> lease on its own — these are the explicit checks
        /// that make the fuel monitor yield to it anyway.
        ///
        /// <para>Each clause names a reason the readout would be invisible or would fight
        /// somebody for pixels. A presentation that leaves this slot alone — the quota
        /// announcement on the large monitors — matches none of them and the readout stays
        /// up.</para>
        /// </summary>
        private bool ShouldStandDown()
        {
            // A takeover-strength ceremony: it owns the ship's whole presentation, this slot
            // included, whichever surface it took the lease on.
            if (MonitorArbiter.IsAnyHeldAtOrAbove(StandDownAtOrAbove))
            {
                _standDownReason = "a wall-wide ceremony owns the monitors";
                return true;
            }

            // monitor.wall IS "every screen as one surface", so any owner of it paints here,
            // at whatever priority it happened to ask for.
            if (MonitorArbiter.IsSurfaceRegistered(MonitorSurfaces.MonitorWall) &&
                MonitorArbiter.TryGetOwner(MonitorSurfaces.MonitorWall, out _))
            {
                _standDownReason = "the whole monitor wall is leased";
                return true;
            }

            // Somebody stronger took monitor.power itself. Held-but-not-winner: the arbiter keeps
            // the lease suspended and hands the surface back when that claimant leaves.
            if (_lease.OutrankedByStrongerClaimant)
            {
                _standDownReason = "a stronger claimant holds the power-monitor surface";
                return true;
            }

            if (YieldsToAnnouncementOverlay())
            {
                _standDownReason = "the configured slot is one of the announcement screens";
                return true;
            }

            return false;
        }

        /// <summary>
        /// True when a live announcement is painting the very renderer this readout is bound to.
        ///
        /// <para>The announcement claims <c>monitor.announcement</c>, a different surface from
        /// <c>monitor.power</c>, so the arbiter never displaces the fuel lease for it — and it
        /// should not, because the two normally describe different screens. The one case where
        /// they do not is a player who pointed <c>FuelMonitorGeneralImprovementsSlot</c> at one
        /// of the large announcement screens. Then the announcement's property-block lease and
        /// this one's are on the same renderer, both re-applying on a 0.10s cadence, and the
        /// weaker claimant has to step aside. Ask the arbiter who owns the surface, then ask
        /// the GI bridge whether this renderer is in that surface's set. Neither question names
        /// the feature on the other side of the DLL split.</para>
        ///
        /// <para>Restricted to the property-block path on purpose. On GI's own text canvas
        /// there is nothing to fight over: GI keeps the text, the announcement overlays the
        /// face through a renderer-local block, and the readout is simply underneath it and
        /// intact when the block is released. Clearing the canvas there would blank the screen
        /// for the announcement's duration <em>and</em> for however long it takes the reading to
        /// change afterwards.</para>
        /// </summary>
        private bool YieldsToAnnouncementOverlay()
        {
            if (_boundRenderer == null || _slotHostsText) return false;
            if (!MonitorArbiter.IsSurfaceRegistered(MonitorSurfaces.AnnouncementScreens)) return false;
            if (!MonitorArbiter.TryGetOwner(MonitorSurfaces.AnnouncementScreens, out _)) return false;

            // mirror: true is the superset — the mirrored set is the primary set plus the
            // remaining large screens — so this yields for either shape of the presentation
            // without having to know which one is running.
            var screens = GeneralImprovementsMonitors.EnumerateAnnouncementSurfaces(mirror: true);
            for (int i = 0; i < screens.Count; i++)
            {
                if (screens[i].renderer == _boundRenderer) return true;
            }
            return false;
        }

        private static void EnsureSurfaceRegistered()
        {
            if (_surfaceRegistered) return;
            _surfaceRegistered = MonitorArbiter.RegisterSurface(
                MonitorSurfaces.PowerMonitor, new SurfaceBinding());
        }

        /// <summary>
        /// Raised by the arbiter from inside the call that displaced this lease, before the new
        /// winner snapshots anything. This class paints the hardware itself, so it MUST hand
        /// the slot back here rather than on its next tick — otherwise the incoming winner
        /// records the fuel readout as the slot's original content. It must not throw and must
        /// not release its own lease: the lease is what gets the slot back afterwards.
        /// </summary>
        private void OnDisplaced()
        {
            try
            {
                _standingDown = true;
                ReleaseGeneralImprovementsSlot();
                _vanillaPanel.Hide();
            }
            catch (Exception ex)
            {
                // A displaced callback must never throw.
                if (LogGate.Once("ShipSystems.FuelMonitor.displaced"))
                    ShipSystemsBootstrap.Log?.LogWarning(
                        $"[LGUShipSystems.FuelMonitor] Handing the fuel readout's slot '{_resolvedSlotName}' back to a stronger monitor claimant failed; " +
                        "the readout may stay on that screen this round; check the log at debug level for the detail.");
                ShipSystemsBootstrap.Log?.LogDebug($"[LGUShipSystems.FuelMonitor] Displaced hand-back failed: {ex}");
            }
        }

        // ---- GI single-slot binding ------------------------------------------------------

        /// <summary>
        /// Re-resolves the configured slot on a 0.10s cadence and rebinds when GI has swapped
        /// renderer identities, choosing between the two GI hosts as it goes: GI's own text
        /// canvas when the slot is free, the property-block lease otherwise.
        /// </summary>
        private void MaintainSlotBinding()
        {
            float now = Time.unscaledTime;
            bool due = now >= _nextRebindAt;
            bool bindingLive = _slotHostsText
                ? _boundRenderer != null
                : _slotBinding != null && _slotBinding.IsAlive;
            if (!due && bindingLive) return;
            long buildStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (due) _nextRebindAt = now + RebindSeconds;

            string slotName = ConfiguredSlot;
            if (!FuelMonitorHost.TryResolveSlot(slotName, out FuelMonitorHost.Slot slot) ||
                slot.Renderer == null)
            {
                if (!_loggedMissingSlot)
                {
                    _loggedMissingSlot = true;
                    // An unresolved GI API already has its own Warning; a slot name is not the cause.
                    if (FuelMonitorHost.MonitorApiResolved)
                        ShipSystemsBootstrap.Log?.LogWarning(
                            $"[LGUShipSystems.FuelMonitor] GeneralImprovements has no monitor named '{slotName}'. " +
                            $"Available slots: {string.Join(", ", GeneralImprovementsMonitors.EnumerateScreenNames().ToArray())}. " +
                            "The fuel monitor is standing down until the slot is corrected.");
                }
                ReleaseGeneralImprovementsSlot();
                return;
            }

            _loggedMissingSlot = false;
            _resolvedSlotName = slotName;

            bool wantsText = slot.CanHostText;
            if (!wantsText && slot.Text != null && !slot.Unassigned && !_loggedOccupiedSlot)
            {
                _loggedOccupiedSlot = true;
                ShipSystemsBootstrap.Log?.LogWarning(
                    $"[LGUShipSystems.FuelMonitor] GeneralImprovements has its own monitor assigned to " +
                    $"'{slotName}', so the fuel readout cannot use GI's text canvas there and falls back to " +
                    "painting the screen itself. Point FuelMonitorGeneralImprovementsSlot at a screen set to " +
                    "None in GeneralImprovements' ShipMonitor config for a seamless match.");
            }

            bool sameSurface = _boundRenderer == slot.Renderer &&
                               _boundMaterialIndex == slot.MaterialIndex &&
                               _slotHostsText == wantsText;
            if (sameSurface && (wantsText || (_slotBinding != null && _slotBinding.IsAlive)))
            {
                // A staged rig must not reach the screen before RefreshContent paints it.
                if (!wantsText && _lastPercent >= 0) _slotBinding.Apply(_rig.Texture, Vector2.one, Vector2.zero);
                return;
            }

            if (!wantsText && !EnsureRig(slot.Renderer)) return;

            ReleaseGeneralImprovementsSlot();
            _boundRenderer = slot.Renderer;
            _boundMaterialIndex = slot.MaterialIndex;
            _slotHostsText = wantsText;
            _lastPercent = -1;

            if (!wantsText)
            {
                _slotBinding = new GeneralImprovementsMonitorPropertyBlock(
                    slot.Renderer, slot.MaterialIndex, _ownerToken);
                // RefreshContent publishes the texture after this binding's first render.
            }

            ShipSystemsBootstrap.Log?.LogInfo(
                $"[LGUShipSystems.FuelMonitor] Bound the fuel readout to GeneralImprovements slot " +
                $"'{_resolvedSlotName}' via " +
                (wantsText
                    ? "GeneralImprovements' own text canvas."
                    : "the property-block lease."));
            RecordBuildStage("Bind", buildStart);
        }

        private void ReleaseGeneralImprovementsSlot()
        {
            // Called unconditionally from the vanilla tick, so it has to be free when there is
            // nothing bound — otherwise it would reset _lastPercent every frame and defeat the
            // content throttle on the path that never binds a GI slot at all.
            if (_boundRenderer == null && _slotBinding == null) return;

            if (_slotHostsText && _boundRenderer != null)
            {
                if (FuelMonitorHost.TryResolveSlot(_resolvedSlotName, out FuelMonitorHost.Slot slot) &&
                    slot.Renderer == _boundRenderer)
                {
                    FuelMonitorHost.TrySetText(slot, string.Empty);
                }
            }

            _slotBinding?.Release();
            _slotBinding = null;
            _boundRenderer = null;
            _boundMaterialIndex = 0;
            _slotHostsText = false;
            _lastPercent = -1;
        }

        private void ReleaseEverything()
        {
            _readout.Reset();
            if (_countdownSource != null) { UnityEngine.Object.Destroy(_countdownSource.gameObject); _countdownSource = null; }
            ReleaseGeneralImprovementsSlot();
            _vanillaPanel.Teardown();
            _lastPercent = -1;
            _body = null;
            _lease.ReleaseAll();
            _standingDown = false;
        }

        internal void Teardown()
        {
            ReleaseEverything();
            _rig.Destroy();
        }

        // ---- content ---------------------------------------------------------------------

        private bool TryReadFuel(out float fill01)
        {
            fill01 = 0f;
            ShipSystemsController controller = ShipSystemsController.Instance;
            if (controller == null) return false;
            float capacity = Mathf.Max(1f, controller.FuelCapacity);
            float before = _readout.Value;
            float shown = _readout.Sample(_holdLandingReadout && _readout.IsInitialized ? before : controller.Fuel, capacity, Time.unscaledTime);
            if (!_holdLandingReadout && Time.unscaledTime <= _landingSoundUntil && shown < before)
            {
                _landingSoundUntil = -1f;
                PlayCountdownSound(controller.FuelMonitorCountdownClip);
            }
            fill01 = Mathf.Clamp01(shown / capacity);
            return true;
        }

        /// <summary>
        /// <see cref="BuildBody"/>, rebuilt only when one of its inputs moved. The tick
        /// samples the readout every frame and the text is the same on nearly all of them, so an
        /// unchanged reading costs a few compares instead of the concatenation and number
        /// formatting. The inputs are everything the text is made of, so the output is the one
        /// a fresh build would produce.
        /// </summary>
        private string CurrentBody(int percent)
        {
            var controller = ShipSystemsController.Instance;
            if (controller == null) return "SHIP FUEL:\n--";

            float fuel = _readout.Value;
            float capacity = controller.FuelCapacity;
            bool colors = FuelMonitorHost.UseMoreMonitorTextColors;
            bool icons = FuelMonitorTankSprite.IconsAvailable;
            if (_builtBody != null &&
                fuel.Equals(_builtFuel) &&
                capacity.Equals(_builtCapacity) &&
                percent == _builtPercent &&
                colors == _builtColors &&
                icons == _builtIcons)
            {
                return _builtBody;
            }

            _builtBody = BuildBody(fuel, capacity, colors);
            _builtFuel = fuel;
            _builtCapacity = capacity;
            _builtPercent = percent;
            _builtColors = colors;
            _builtIcons = icons;
            return _builtBody;
        }

        /// <summary>
        /// GI's own monitor grammar: an all-caps label, a colon, a newline, then the value. It is
        /// what DOOR POWER, SHIP SCRAP, CREDITS and TOTAL DEATHS all read like, so a screen
        /// written this way is indistinguishable from one of GI's.
        /// </summary>
        private static string BuildBody(float fuel, float capacity, bool colors)
        {
            return "<align=center><size=85%>SHIP FUEL:</size>\n" + Colorize(FuelMonitorTankSprite.Readout(fuel, capacity), fuel, capacity, colors) + "</align>";
        }

        /// <summary>
        /// The droplet and quantity use the shared fuel gold above 10% and the existing red at
        /// or below 10%. GI's extra-colour switch still leaves them plain when disabled.
        /// </summary>
        private static string Colorize(string value, float fuel, float capacity, bool colors)
        {
            if (!colors) return value;
            string hex = fuel > Mathf.Max(1f, capacity) * 0.1f ? FuelPalette.GoldHex : "ff0000";
            return "<color=#" + hex + ">" + value + "</color>";
        }

        private void RefreshContent()
        {
            if (_boundRenderer == null) return;
            if (!TryReadFuel(out float fill01)) return;

            long renderStart = _firstBuildComplete ? 0L : System.Diagnostics.Stopwatch.GetTimestamp();
            int percent = Mathf.RoundToInt(fill01 * 100f);
            string body = CurrentBody(percent);
            if (body == _body && _lastPercent >= 0) return;

            if (_slotHostsText)
            {
                if (!FuelMonitorHost.TryResolveSlot(_resolvedSlotName, out FuelMonitorHost.Slot slot) ||
                    slot.Renderer != _boundRenderer ||
                    !FuelMonitorHost.TrySetText(slot, body))
                {
                    // GI swapped the wall out from under the resolve; the next MaintainSlotBinding
                    // rebinds. Do not record the value as shown.
                    return;
                }
                _body = body;
                _lastPercent = percent;
                ReportFirstRender(renderStart);
                return;
            }

            if (_slotBinding == null) return;
            if (!EnsureRig(_boundRenderer)) return;
            if (_rig.Texture == null || _rig.Text == null) return;
            FuelMonitorTankSprite.Install(_rig.Text);
            _rig.Text.text = body;
            _rig.Render();
            if (_lastPercent < 0)
                _slotBinding.Apply(_rig.Texture, Vector2.one, Vector2.zero);
            _lastPercent = percent;
            _body = body;
            ReportFirstRender(renderStart);
        }

        // ---- offscreen rig (GI fallback only) --------------------------------------------

        private FuelMonitorHost.Style _rigStyle;

        private bool EnsureRig(MeshRenderer renderer)
        {
            if (_rig.StagesBuilt == OffscreenTextRig.StageCount && _rig.IsBuilt && _rig.Text != null)
                return true;
            if (_buildStageFrame == Time.frameCount) return false;
            if (_rig.StagesBuilt == OffscreenTextRig.StageCount || (_rig.StagesBuilt > 0 && !_rig.HasRoot))
                _rig.Destroy();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            string stage;
            switch (_rig.StagesBuilt)
            {
                case 0:
                    stage = "RigRoot";
                    _rigStyle = FuelMonitorHost.ResolveStyle(renderer);
                    _rig.BuildRoot();
                    break;
                case 1:
                    stage = "RigTexture";
                    if (!_rig.BuildTexture())
                        throw new InvalidOperationException("Fuel monitor RenderTexture.Create() failed.");
                    break;
                case 2:
                    stage = "RigCamera";
                    _rig.BuildCamera(_rigStyle.BackgroundColor);
                    break;
                case 3:
                    stage = "RigCanvas";
                    _rig.BuildCanvas(_rigStyle.BackgroundColor);
                    break;
                default:
                    stage = "RigText";
                    _rig.BuildText(
                        _rigStyle.Font,
                        _rigStyle.Sprites,
                        _rigStyle.TextColor,
                        _rigStyle.Centered ? TextAlignmentOptions.Center : TextAlignmentOptions.TopLeft);
                    _lastPercent = -1;
                    break;
            }
            RecordBuildStage(stage, start);
            return false;
        }

        /// <summary>
        /// The arbiter-facing registration for <c>monitor.power</c>. Capture, restore and apply
        /// are deliberately inert. Under GI the save/restore contract belongs to the
        /// property-block lease, which snapshots and restores per renderer and refuses to
        /// clobber a newer owner; on the text and vanilla paths there is no hardware state to
        /// snapshot at all, only Y4NGZ-owned objects that hide themselves. Doing it here as well
        /// would be the duelling-snapshot bug the arbiter exists to prevent.
        /// </summary>
        private sealed class SurfaceBinding : IMonitorSurfaceBinding
        {
            public bool IsAvailable => HostAvailable;

            public MonitorSurfaceInfo Info => GeneralImprovementsMonitors.BetterMonitorsActive
                ? new MonitorSurfaceInfo(
                    MonitorSurfaces.PowerMonitor,
                    MonitorSurfaceBacking.GeneralImprovements,
                    detail: "ship fuel readout on a GeneralImprovements monitor")
                : new MonitorSurfaceInfo(
                    MonitorSurfaces.PowerMonitor,
                    MonitorSurfaceBacking.Vanilla,
                    detail: "ship fuel readout on a stock ship monitor");

            public object CaptureSnapshot() => null;

            public void RestoreSnapshot(object snapshot) { }

            public void Apply(MonitorLease lease) { }
        }
    }
}
