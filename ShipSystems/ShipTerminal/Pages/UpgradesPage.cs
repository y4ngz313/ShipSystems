using System;
using System.Collections.Generic;
using UnityEngine;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Store;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Interop;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// SHIP UPGRADES shares the store ledger and detail panel. Vanilla buys stay on vanilla's
    /// purchase path, refits stay on the controller's host-authoritative path, and LGU opens its
    /// own store application.
    /// </summary>
    internal sealed partial class TerminalSession
    {
        private static AudioClip _shipUpgradePurchaseClip;
        private static bool _lguBindFailureWarned;

        private List<ShipUpgradeRow> _refits = new List<ShipUpgradeRow>();
        private List<RefitSubRow> _refitSubRows = new List<RefitSubRow>();
        private List<LguUpgradeRow> _lguUpgrades = new List<LguUpgradeRow>();
        // LGU's catalogue reader: bound at most once per session, and only when LGU is loaded.
        private LguUpgradeSource _lguSource;
        private bool _lguBindAttempted;
        // Expanded selectable levels, local confirmation, and the latest authoritative answer.
        private ShipUpgradeId? _expandedRefit;
        private ShipUpgradeId? _confirmRefitId;
        private int _confirmRefitLevel;
        private int _confirmRefitPrice;
        private ShipUpgradeId? _refitResultId;
        private int _refitResultLevel;
        private string _refitResultText;

        private void OpenShipUpgrades()
        {
            DiscoverStore();
            ReadRefits();
            ReadLateGameUpgrades();
            RebuildUpgradeLedger(_storeEntries, _refits, _lguUpgrades);
        }

        /// <summary>Listens for the host's refit verdicts while this session is open.</summary>
        private void SubscribeRefitResults()
        {
            ShipCommandController.RefitPurchaseResultReceived += OnRefitPurchaseResult;
        }

        private void UnsubscribeRefitResults()
        {
            ShipCommandController.RefitPurchaseResultReceived -= OnRefitPurchaseResult;
        }

        /// <summary>Refreshes the authoritative refit snapshot only when a terminal is present.</summary>
        private void ReadRefits()
        {
            if (_refits == null)
                _refits = new List<ShipUpgradeRow>();
            if (_terminal != null)
                ShipUpgradeAdapter.ReadRefits(_refits);
        }

        /// <summary>A level's host price, or null when the host offers none.</summary>
        private static Func<int, int?> RefitLevelPrice(ShipUpgradeId id)
        {
            return level => ShipUpgradeAdapter.TryGetLevelPrice(id, level, out int price) ? price : (int?)null;
        }

        private void ReadLateGameUpgrades()
        {
            if (_lguUpgrades == null)
                _lguUpgrades = new List<LguUpgradeRow>();
            if (_terminal == null)
                return;
            _lguUpgrades.Clear();
            LguUpgradeSource source = BindLateGameUpgrades();
            if (source == null)
                return;

            source.Read(_lguUpgrades, out string failure);
            if (failure != null && LogGate.Once("ShipSystems.Lgu.read", LogScope.Session))
            {
                TerminalBootstrap.Log?.LogWarning("[ShipUpgrades] Lategame Upgrades " + LguVersionText()
                    + " is loaded but reading its upgrades failed (" + failure + "); LATEGAME UPGRADES is missing from the "
                    + "Upgrades page until a read succeeds; update " + ShipSystemsPlugin.Name + " " + ShipSystemsPlugin.Version
                    + " and Lategame Upgrades together.");
            }
        }

        private LguUpgradeSource BindLateGameUpgrades()
        {
            if (_lguBindAttempted)
                return _lguSource;

            _lguBindAttempted = true;
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(LguUpgradeSource.PluginGuid))
                return null;

            _lguSource = LguUpgradeSource.TryBind(HarmonyLib.AccessTools.TypeByName, out string reason);
            if (_lguSource == null && !_lguBindFailureWarned)
            {
                _lguBindFailureWarned = true;
                TerminalBootstrap.Log?.LogWarning("[ShipUpgrades] Lategame Upgrades " + LguVersionText()
                    + " is loaded but its upgrade API could not be read (" + reason + "); LATEGAME UPGRADES is not listed; update "
                    + ShipSystemsPlugin.Name + " " + ShipSystemsPlugin.Version + " and Lategame Upgrades together.");
            }

            return _lguSource;
        }

        private static string LguVersionText()
        {
            return PluginPresence.TryGetVersion(LguUpgradeSource.PluginGuid, out _, out Version version)
                ? version.ToString()
                : "(version unknown)";
        }

        /// <summary>Expands selectable refit levels and focuses the first requestable level.</summary>
        private void ToggleRefitLevels(ShipUpgradeId id)
        {
            if (_expandedRefit == id)
            {
                CollapseRefitDetail();
                return;
            }

            ClearLedgerResult();
            _expandedRefit = id;
            RebuildLedgerRows();
            int first = -1;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!(_rows[i].Payload is LedgerRow row) || row.Refit?.Id != id || !row.Level.HasValue)
                    continue;
                if (first < 0)
                    first = i;
                if (row.Level.Value.Requestable)
                {
                    first = i;
                    break;
                }
            }
            if (first >= 0)
                _selected = first;
            EnsureSelectionVisible();
        }

        /// <summary>Collapses selectable levels and returns selection to their parent offer.</summary>
        private bool CollapseRefitDetail()
        {
            if (!_expandedRefit.HasValue)
                return false;
            ShipUpgradeId id = _expandedRefit.Value;
            _expandedRefit = null;
            ClearLedgerResult();
            RebuildLedgerRows();
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Payload is LedgerRow row && row.Refit?.Id == id && !row.Level.HasValue)
                {
                    _selected = i;
                    break;
                }
            }
            EnsureSelectionVisible();
            return true;
        }

        /// <summary>
        /// Confirms a refit through the existing host/client purchase path. A client's answer is
        /// "request sent" until <see cref="OnRefitPurchaseResult"/> brings the host's verdict.
        /// </summary>
        private void PurchaseRefit(ShipUpgradeId id, int level)
        {
            if (_terminal == null)
                return;

            string text = ShipUpgradeAdapter.Purchase(_terminal, id, level);
            if (IsPositiveShipUpgradePurchaseResult(text))
                PlayShipUpgradePurchaseSound();

            _expandedLedgerSections[(int)LedgerSection.Ship] = true;
            _refitResultId = id;
            _refitResultLevel = level;
            _refitResultText = text;
            ReadRefits();
            RebuildLedgerRows();
        }

        /// <summary>
        /// The host's verdict on this client's refit request replaces that refit's "request sent"
        /// line and refreshes the refit rows; the frame is redrawn only while the page is showing.
        /// </summary>
        private void OnRefitPurchaseResult(ShipUpgradeId id, int level, string text)
        {
            if (!IsActive)
                return;

            bool showsAnswer = _refitResultId == id && _refitResultLevel == level;
            if (showsAnswer)
                _refitResultText = text;

            if (_view != View.ShipUpgrades)
                return;

            try
            {
                ReadRefits();
                RebuildLedgerRows();
                Render();
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[ShipUpgrades] Showing the host's refit verdict failed: {e.Message}");
            }
        }

        private void PlayShipUpgradePurchaseSound()
        {
            try
            {
                AudioClip clip = BuildShipUpgradePurchaseClip();
                AudioSource source = _terminal != null ? _terminal.terminalAudio : null;
                if (source == null && HUDManager.Instance != null)
                    source = HUDManager.Instance.UIAudio;

                source?.PlayOneShot(clip, 0.85f);
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[ShipUpgrades] Purchase sound failed: {e.Message}");
            }
        }

        private static AudioClip BuildShipUpgradePurchaseClip()
        {
            if (_shipUpgradePurchaseClip != null)
                return _shipUpgradePurchaseClip;

            const int sampleRate = 44100;
            const float duration = 0.34f;
            int sampleCount = Mathf.CeilToInt(sampleRate * duration);
            float[] data = new float[sampleCount];

            for (int i = 0; i < sampleCount; i++)
            {
                float t = i / (float)sampleRate;
                float phaseT = t < 0.16f ? t : t - 0.16f;
                float frequency = t < 0.16f ? 660f : 880f;
                float attack = Mathf.Clamp01(t / 0.018f);
                float release = Mathf.Clamp01((duration - t) / 0.08f);
                float envelope = attack * release;
                float tone = Mathf.Sin(2f * Mathf.PI * frequency * phaseT)
                             + 0.28f * Mathf.Sin(2f * Mathf.PI * frequency * 2f * phaseT);
                data[i] = tone * envelope * 0.32f;
            }

            _shipUpgradePurchaseClip = AudioClip.Create("LGUShipUpgradePurchase", sampleCount, 1, sampleRate, false);
            _shipUpgradePurchaseClip.SetData(data, 0);
            return _shipUpgradePurchaseClip;
        }

        private static bool IsPositiveShipUpgradePurchaseResult(string result)
        {
            if (string.IsNullOrWhiteSpace(result))
                return false;

            string lower = result.ToLowerInvariant();
            return lower.Contains("installed")
                   || lower.Contains("purchased")
                   || lower.Contains("request sent");
        }
    }
}
