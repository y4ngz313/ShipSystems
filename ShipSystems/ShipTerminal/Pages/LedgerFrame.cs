using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCompany.ShipSystems.Store;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed partial class TerminalSession
    {
        private const int LedgerWidth = 60;
        private const int LedgerNameWidth = 36;
        private const int LedgerPriceWidth = 8;
        private const int LedgerStatusWidth = 12;

        /// <summary>Panel content lines between the facts line and the action line.</summary>
        private const int LedgerBodyLines = 4;

        /// <summary>The shared ledger sections, in page order.</summary>
        private enum LedgerSection
        {
            Systems,
            Ship,
            Furniture,
            LateGame,
            Items,
            Vehicles,
        }

        /// <summary>A selectable section, offer or refit level and its cached display columns.</summary>
        private sealed class LedgerRow
        {
            internal LedgerSection Section;
            internal bool IsSection;
            internal int Count;
            internal string Name;
            internal string Price;
            internal string Status;
            internal StoreEntry Entry;
            internal ShipUpgradeRow Refit;
            internal RefitSubRow? Level;
            internal LguUpgradeRow? Lgu;
        }

        private bool[] _expandedLedgerSections;

        /// <summary>Whether the current page uses the fixed table and purchase detail panel.</summary>
        private bool IsLedgerView => _view == View.Store || _view == View.ShipUpgrades;

        /// <summary>
        /// Lines a ledger page always draws besides its table rows: blank, header, blank (3), the
        /// column header (1), a blank (1), the two scroll lines (2), a blank (1), the detail panel's
        /// rule, seven lines and rule (9), and the key-hint footer (1).
        /// </summary>
        private const int LedgerFixedRows = 18;

        /// <summary>
        /// The ledger table's height: at most 12 rows and the config's Visible Rows, and no more than
        /// <see cref="PageRowBudget"/> leaves after <see cref="LedgerFixedRows"/>, so the key-hint
        /// footer stays above the gap and the [TAB] hint (11 on the fixture).
        /// </summary>
        private int LedgerVisibleRows => Math.Max(1, Math.Min(12, Math.Min(ShipSystemsBootstrap.TerminalVisibleRows?.Value ?? 14, PageRowBudget - LedgerFixedRows)));

        /// <summary>The selected source row, or null for the empty-page placeholder.</summary>
        private LedgerRow SelectedLedgerRow => _rows != null && _selected >= 0 && _selected < _rows.Count
            ? _rows[_selected].Payload as LedgerRow
            : null;

        /// <summary>Builds the upgrade ledger from plain snapshots, also usable without a live terminal.</summary>
        internal void RebuildUpgradeLedger(IReadOnlyList<StoreEntry> entries, IReadOnlyList<ShipUpgradeRow> refits, IReadOnlyList<LguUpgradeRow> lgu)
        {
            CopyLedgerSource(ref _storeEntries, entries);
            CopyLedgerSource(ref _refits, refits);
            CopyLedgerSource(ref _lguUpgrades, lgu);
            OpenLedger(View.ShipUpgrades);
        }

        /// <summary>Builds the store ledger from a plain snapshot, also usable without a live terminal.</summary>
        internal void RebuildStoreLedger(IReadOnlyList<StoreEntry> entries)
        {
            CopyLedgerSource(ref _storeEntries, entries);
            OpenLedger(View.Store);
        }

        /// <summary>Keeps a page snapshot without copying a live reader's existing destination list.</summary>
        private static void CopyLedgerSource<T>(ref List<T> destination, IReadOnlyList<T> source)
        {
            if (ReferenceEquals(destination, source) && destination != null)
                return;

            if (destination == null)
                destination = new List<T>();
            else
                destination.Clear();
            if (source != null)
            {
                for (int i = 0; i < source.Count; i++)
                    destination.Add(source[i]);
            }
        }

        /// <summary>Starts a ledger with expanded sections and the first offer selected.</summary>
        private void OpenLedger(View view)
        {
            _view = view;
            _selected = 0;
            _top = 0;
            _expandedRefit = null;
            _confirmRefitId = null;
            ClearLedgerResult();
            _purchaseConfirmPending = false;
            if (_expandedLedgerSections == null)
                _expandedLedgerSections = new bool[6];
            for (int i = 0; i < _expandedLedgerSections.Length; i++)
                _expandedLedgerSections[i] = true;
            if (_rows == null)
                _rows = new List<MenuRow>();
            _rows.Clear();
            RebuildLedgerRows();
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Payload is LedgerRow row && !row.IsSection)
                {
                    _selected = i;
                    break;
                }
            }
            EnsureSelectionVisible();
            Render();
        }

        /// <summary>Rebuilds visible rows while preserving the selected offer or section by identity.</summary>
        private void RebuildLedgerRows()
        {
            LedgerRow selected = SelectedLedgerRow;
            _rows.Clear();
            if (_view == View.ShipUpgrades)
            {
                AddStoreLedgerSection(LedgerSection.Systems);
                int refitCount = _refits != null ? _refits.Count : 0;
                if (AddLedgerSection(LedgerSection.Ship, refitCount + CountStoreEntries(LedgerSection.Ship)))
                {
                    for (int i = 0; i < refitCount; i++)
                    {
                        ShipUpgradeRow refit = _refits[i];
                        AddLedgerOffer(new LedgerRow { Section = LedgerSection.Ship, Name = refit.Title, Refit = refit });
                        if (_expandedRefit == refit.Id)
                            AddRefitLevelRows(refit);
                    }
                    AddStoreLedgerOffers(LedgerSection.Ship);
                }
                AddStoreLedgerSection(LedgerSection.Furniture);
                if (_lguUpgrades != null && AddLedgerSection(LedgerSection.LateGame, _lguUpgrades.Count))
                {
                    for (int i = 0; i < _lguUpgrades.Count; i++)
                    {
                        LguUpgradeRow upgrade = _lguUpgrades[i];
                        AddLedgerOffer(new LedgerRow { Section = LedgerSection.LateGame, Name = upgrade.Name, Lgu = upgrade });
                    }
                }
            }
            else
            {
                AddStoreLedgerSection(LedgerSection.Items);
                AddStoreLedgerSection(LedgerSection.Vehicles);
            }

            if (_rows.Count == 0)
                _rows.Add(new MenuRow(_view == View.Store ? "NO ITEMS AVAILABLE" : "NO UPGRADES AVAILABLE", enabled: false));
            if (selected != null)
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    if (_rows[i].Payload is LedgerRow row && SameLedgerRow(selected, row))
                    {
                        _selected = i;
                        break;
                    }
                }
            }
            CoerceSelection();
        }

        /// <summary>Matches refreshed catalogue entries without depending on their object identity.</summary>
        private static bool SameLedgerRow(LedgerRow left, LedgerRow right)
        {
            if (left.Section != right.Section || left.IsSection != right.IsSection)
                return false;
            if (left.IsSection)
                return true;
            if (left.Entry != null && right.Entry != null)
                return SameStoreEntry(left.Entry, right.Entry);
            if (left.Refit != null && right.Refit != null)
                return left.Refit.Id == right.Refit.Id && left.Level?.Level == right.Level?.Level;
            return left.Lgu.HasValue && right.Lgu.HasValue && left.Lgu.Value.Name == right.Lgu.Value.Name;
        }

        /// <summary>
        /// The same catalogue offer across refreshes: its kind and buy text, or for an offer with no buy
        /// noun, its unlockable.
        /// </summary>
        private static bool SameStoreEntry(StoreEntry left, StoreEntry right)
        {
            if (left.Kind != right.Kind || left.SubmitText != right.SubmitText)
                return false;
            return left.SubmitText != null || left.ShipUnlockableId == right.ShipUnlockableId;
        }

        /// <summary>Adds a nonempty section header and reports whether its entries are visible.</summary>
        private bool AddLedgerSection(LedgerSection section, int count)
        {
            if (count == 0)
                return false;
            bool expanded = _expandedLedgerSections[(int)section];
            string name = LedgerSectionName(section);
            var row = new LedgerRow { Section = section, IsSection = true, Count = count, Name = name };
            _rows.Add(new MenuRow(" " + TerminalText.Trim((expanded ? "[-] " : "[+] ") + name + " (" + count + ")", LedgerWidth - 2).PadRight(LedgerWidth - 2) + " ", payload: row));
            return expanded;
        }

        /// <summary>Adds a section of store entries in their original discovery order.</summary>
        private void AddStoreLedgerSection(LedgerSection section)
        {
            if (AddLedgerSection(section, CountStoreEntries(section)))
                AddStoreLedgerOffers(section);
        }

        private int CountStoreEntries(LedgerSection section)
        {
            int count = 0;
            for (int i = 0; i < _storeEntries.Count; i++)
            {
                if (InLedgerSection(_storeEntries[i], section))
                    count++;
            }
            return count;
        }

        private void AddStoreLedgerOffers(LedgerSection section)
        {
            for (int i = 0; i < _storeEntries.Count; i++)
            {
                StoreEntry entry = _storeEntries[i];
                if (InLedgerSection(entry, section))
                    AddLedgerOffer(new LedgerRow { Section = section, Name = ToTitleCase(entry.Name), Entry = entry });
            }
        }

        /// <summary>
        /// The section that lists a store entry. Other mods' ship upgrades sit under SHIP after the refits
        /// (#1878); SYSTEMS keeps the game's own and those a local override placed there.
        /// </summary>
        private static bool InLedgerSection(StoreEntry entry, LedgerSection section)
        {
            switch (section)
            {
                case LedgerSection.Systems: return entry.Kind == StoreEntryKind.Upgrade && !entry.ListUnderShip;
                case LedgerSection.Ship: return entry.Kind == StoreEntryKind.Upgrade && entry.ListUnderShip;
                case LedgerSection.Furniture: return entry.Kind == StoreEntryKind.Furniture;
                case LedgerSection.Items: return entry.Kind == StoreEntryKind.Item;
                case LedgerSection.Vehicles: return entry.Kind == StoreEntryKind.Vehicle;
                default: return false;
            }
        }

        /// <summary>Adds the selectable levels directly beneath their parent refit.</summary>
        private void AddRefitLevelRows(ShipUpgradeRow refit)
        {
            if (!ShipUpgradeCatalog.TryGet(refit.Id, out ShipUpgradeDefinition definition))
                return;
            if (_refitSubRows == null)
                _refitSubRows = new List<RefitSubRow>();
            Func<int, int?> priceOf = _terminal == null
                ? level => refit.Cost
                : RefitLevelPrice(refit.Id);
            RefitLevelRows.SubRows(definition, refit.Level, refit.Available, priceOf, _refitSubRows);
            for (int i = 0; i < _refitSubRows.Count; i++)
            {
                RefitSubRow level = _refitSubRows[i];
                AddLedgerOffer(new LedgerRow { Section = LedgerSection.Ship, Name = level.Label, Refit = refit, Level = level });
            }
        }

        /// <summary>Caches plain columns so selection colouring never affects the grid's width.</summary>
        private void AddLedgerOffer(LedgerRow row)
        {
            row.Status = LedgerStatus(row.Entry, row.Refit, row.Lgu, row.Level);
            row.Price = LedgerPrice(row);
            string indent = row.Level.HasValue ? "    " : "  ";
            string name = indent + TerminalText.Trim(row.Name ?? string.Empty, LedgerNameWidth - indent.Length);
            _rows.Add(new MenuRow(LedgerColumns(name, row.Price, row.Status), payload: row));
        }

        /// <summary>The one plain-data status vocabulary used by all ledger offer rows.</summary>
        internal static string LedgerStatus(StoreEntry entry, ShipUpgradeRow refit, LguUpgradeRow? lgu, RefitSubRow? level)
        {
            if (level.HasValue)
                return level.Value.IsCurrent ? "OWNED" : !level.Value.Requestable ? "LOCKED" : string.Empty;
            if (entry != null)
            {
                bool unlockable = entry.Kind == StoreEntryKind.Upgrade || entry.Kind == StoreEntryKind.Furniture;
                return unlockable && (entry.Owned || entry.InStorage) ? "OWNED" : !entry.InStock ? "SOLD OUT" : string.Empty;
            }
            if (refit != null)
            {
                if (!ShipUpgradeCatalog.TryGet(refit.Id, out ShipUpgradeDefinition definition))
                    return "LOCKED";
                if (definition.MaxLevel == 1 || definition.SelectableLevels)
                    return refit.Level >= 1 ? "OWNED" : refit.Available ? string.Empty : "LOCKED";
                if (refit.Level >= definition.MaxLevel)
                    return "LVL " + definition.MaxLevel + "/" + definition.MaxLevel;
                if (!refit.Available)
                    return "LOCKED";
                return refit.Level >= 1 ? "LVL " + refit.Level + "/" + definition.MaxLevel : string.Empty;
            }
            if (lgu.HasValue)
            {
                LguUpgradeRow upgrade = lgu.Value;
                if (upgrade.MaxLevel == 1)
                    return upgrade.Level > 0 ? "OWNED" : string.Empty;
                if (upgrade.Maxed)
                    return "LVL " + upgrade.MaxLevel + "/" + upgrade.MaxLevel;
                return upgrade.Level >= 1 ? "LVL " + upgrade.Level + "/" + upgrade.MaxLevel : string.Empty;
            }
            return string.Empty;
        }

        /// <summary>Hides completed offers' prices while retaining every child level's quoted price.</summary>
        private static string LedgerPrice(LedgerRow row)
        {
            if (row.Level.HasValue)
                return row.Level.Value.PriceText;
            if (row.Status == "OWNED")
                return string.Empty;
            if (row.Entry != null)
                return FormatLedgerPrice(row.Entry.Price);
            if (row.Refit != null)
            {
                if (ShipUpgradeCatalog.TryGet(row.Refit.Id, out ShipUpgradeDefinition definition)
                    && !definition.SelectableLevels && row.Refit.Level >= definition.MaxLevel)
                    return string.Empty;
                return FormatLedgerPrice(row.Refit.Cost);
            }
            return row.Lgu.HasValue && !row.Lgu.Value.Maxed ? FormatLedgerPrice(row.Lgu.Value.NextPrice) : string.Empty;
        }

        /// <summary>Formats a price without changing the underlying authoritative quote.</summary>
        private static string FormatLedgerPrice(int price) => price == 0 ? "FREE" : "$" + price;

        /// <summary>Builds the fixed 60-column plain-text row, including both marker cells.</summary>
        private static string LedgerColumns(string name, string price, string status)
        {
            return " " + TerminalText.Trim(name, LedgerNameWidth).PadRight(LedgerNameWidth)
                + " " + TerminalText.Trim(price, LedgerPriceWidth).PadLeft(LedgerPriceWidth)
                + " " + TerminalText.Trim(status, LedgerStatusWidth).PadRight(LedgerStatusWidth) + " ";
        }

        /// <summary>Draws the shared table, fixed-height detail panel and page-specific key hints.</summary>
        private void AppendLedger(StringBuilder sb)
        {
            sb.AppendLine(TerminalPalette.ChromeText(LedgerColumns("NAME", "PRICE", "STATUS")));
            sb.AppendLine();
            int visible = LedgerVisibleRows;
            _top = MoonListWindow.Follow(_top, _selected, _rows.Count, visible);
            AppendLedgerScroll(sb, TerminalGlyphs.ArrowUp, _top);
            int end = Math.Min(_rows.Count, _top + visible);
            for (int i = _top; i < _top + visible; i++)
            {
                if (i >= end)
                {
                    sb.AppendLine(new string(' ', LedgerWidth));
                    continue;
                }
                MenuRow menuRow = _rows[i];
                LedgerRow row = menuRow.Payload as LedgerRow;
                string plain = PadPanelText(menuRow.Text, LedgerWidth);
                if (i == _selected && menuRow.Enabled)
                    sb.AppendLine(BuildSelectedMoonRow(plain).Text);
                else if (row == null || row.IsSection)
                    sb.AppendLine(TerminalPalette.ChromeText(plain));
                else if (row.Status == "SOLD OUT" || row.Status == "LOCKED")
                    sb.AppendLine(TerminalPalette.GreyText(plain));
                else if (row.Status == "OWNED" || (row.Status.StartsWith("LVL ", StringComparison.Ordinal) && row.Price.Length == 0))
                    sb.AppendLine(TerminalPalette.DimText(plain));
                else
                    sb.AppendLine(TerminalPalette.WhiteText(plain));
            }
            AppendLedgerScroll(sb, TerminalGlyphs.ArrowDown, _rows.Count - end);
            sb.AppendLine();
            AppendLedgerDetail(sb, SelectedLedgerRow);
            sb.AppendLine(BuildKeyHintFooter(_view == View.Store ? StoreKeyHints() : UpgradeKeyHints()));
        }

        /// <summary>Reserves a scroll-indicator line even when no rows are hidden.</summary>
        private static void AppendLedgerScroll(StringBuilder sb, string arrow, int hidden)
        {
            sb.AppendLine(TerminalPalette.ChromeText(PadPanelText(hidden > 0 ? " " + arrow + " " + hidden + " more" : string.Empty, LedgerWidth)));
        }

        /// <summary>Draws seven content lines between the same rules used by MOONS.</summary>
        private void AppendLedgerDetail(StringBuilder sb, LedgerRow row)
        {
            sb.AppendLine(BuildBoxRule().Text);
            if (row == null)
            {
                for (int i = 0; i < 7; i++)
                    sb.AppendLine(BuildBoxLine().Text);
            }
            else
            {
                string section = row.IsSection ? string.Empty : LedgerSectionName(row.Section);
                string title = TrimTitleForBox(row.Name, section);
                sb.AppendLine(BuildBoxLine((title, TerminalPalette.White), (BuildBoxGap(title.Length, section) + section, TerminalPalette.Chrome)).Text);
                AppendLedgerFacts(sb, row);
                string result = row.Entry != null && _purchaseEntry != null && SameStoreEntry(row.Entry, _purchaseEntry)
                    ? _purchaseText : null;
                if (row.Refit != null && _refitResultId == row.Refit.Id
                    && (!row.Level.HasValue || row.Level.Value.Level == _refitResultLevel))
                    result = _refitResultText;
                List<string> reasonLines = IsLedgerConfirmationPending || row.Status != "LOCKED"
                    ? new List<string>()
                    : WrapLines(row.Refit?.LockedReason, 2);
                var body = new List<KeyValuePair<string, string>>();
                int bodyCapacity = LedgerBodyLines - (reasonLines.Count > 1 ? 1 : 0);
                if (!string.IsNullOrEmpty(result))
                {
                    foreach (string line in WrapLines(result, bodyCapacity))
                        body.Add(new KeyValuePair<string, string>(line, TerminalPalette.White));
                }
                else
                {
                    string description = row.IsSection ? LedgerSectionDescription(row.Section) : row.Refit?.ShortDescription;
                    foreach (string line in WrapLines(description, bodyCapacity))
                        body.Add(new KeyValuePair<string, string>(line, TerminalPalette.White));
                }
                for (int i = 0; i < bodyCapacity; i++)
                    sb.AppendLine((i < body.Count ? BuildBoxLine((body[i].Key, body[i].Value)) : BuildBoxLine()).Text);
                if (reasonLines.Count > 1)
                    sb.AppendLine(BuildBoxLine((reasonLines[0], TerminalPalette.Dim)).Text);
                if (IsLedgerConfirmationPending)
                {
                    int price = _purchaseConfirmPending ? _purchaseEntry?.Price ?? 0 : _confirmRefitPrice;
                    sb.AppendLine(BuildBoxLine(("[ENTER]", TerminalPalette.White), (" confirm $" + price + "   ", TerminalPalette.Chrome),
                        ("[ESC]", TerminalPalette.White), (" cancel", TerminalPalette.Chrome)).Text);
                }
                else
                    sb.AppendLine((reasonLines.Count > 0 ? BuildBoxLine((reasonLines[reasonLines.Count - 1], TerminalPalette.Dim)) : BuildBoxLine()).Text);
            }
            sb.AppendLine(BuildBoxRule().Text);
        }

        /// <summary>Shows only applicable price, level and status facts with three-space segment gaps.</summary>
        private static void AppendLedgerFacts(StringBuilder sb, LedgerRow row)
        {
            if (row.IsSection)
            {
                sb.AppendLine(BuildBoxLine((row.Count + " entries", TerminalPalette.Chrome)).Text);
                return;
            }
            int level = 0;
            int max = 0;
            if (row.Refit != null && ShipUpgradeCatalog.TryGet(row.Refit.Id, out ShipUpgradeDefinition definition))
            {
                level = row.Refit.Level;
                max = definition.MaxLevel;
            }
            else if (row.Lgu.HasValue)
            {
                level = row.Lgu.Value.Level;
                max = row.Lgu.Value.MaxLevel;
            }
            bool hasPrice = !string.IsNullOrEmpty(row.Price);
            bool hasLevel = max > 1;
            bool hasStatus = !string.IsNullOrEmpty(row.Status) && !row.Status.StartsWith("LVL ", StringComparison.Ordinal);
            sb.AppendLine(BuildBoxLine(
                (hasPrice ? "PRICE " : null, TerminalPalette.Chrome),
                (row.Price, TerminalPalette.White),
                (hasLevel ? (hasPrice ? "   " : string.Empty) + "LEVEL " : null, TerminalPalette.Chrome),
                (hasLevel ? level + "/" + max : null, TerminalPalette.White),
                (hasStatus ? (hasPrice || hasLevel ? "   " : string.Empty) + "STATUS " : null, TerminalPalette.Chrome),
                (hasStatus ? row.Status : null, TerminalPalette.White)).Text);
        }

        /// <summary>
        /// Wraps nonempty panel text to at most <paramref name="maxLines"/> lines, ending the last in an
        /// ellipsis when the text did not fit; empty text or no room yields no lines.
        /// </summary>
        private static List<string> WrapLines(string text, int maxLines)
        {
            var lines = new List<string>();
            if (string.IsNullOrWhiteSpace(text) || maxLines <= 0)
                return lines;

            List<string> all = TerminalText.Wrap(text, MoonDetailBoxContentWidth).ToList();
            lines.AddRange(all.Take(maxLines));
            if (all.Count > maxLines)
                lines[lines.Count - 1] = AppendEllipsis(lines[lines.Count - 1]);
            return lines;
        }

        /// <summary>Maps a section to its fixed on-screen label.</summary>
        private static string LedgerSectionName(LedgerSection section)
        {
            switch (section)
            {
                case LedgerSection.Systems: return "SYSTEMS";
                case LedgerSection.Ship: return "SHIP";
                case LedgerSection.Furniture: return "FURNITURE";
                case LedgerSection.LateGame: return "LATEGAME UPGRADES";
                case LedgerSection.Items: return "ITEMS";
                default: return "VEHICLES";
            }
        }

        /// <summary>Explains the selected section without adding prose above the grid.</summary>
        private static string LedgerSectionDescription(LedgerSection section)
        {
            switch (section)
            {
                case LedgerSection.Systems: return "Ship systems from the game.";
                case LedgerSection.Ship: return "Upgrades built for this ship and ship upgrades from other mods.";
                case LedgerSection.Furniture: return "Furniture and decor for the ship.";
                case LedgerSection.LateGame: return "Bought through the Lategame Upgrades store.";
                case LedgerSection.Items: return "Equipment delivered by the dropship.";
                default: return "Vehicles delivered by the dropship.";
            }
        }

        /// <summary>Clears transient answers when the user leaves the row that produced them.</summary>
        private void ClearLedgerResult()
        {
            _purchaseEntry = null;
            _purchaseText = null;
            _refitResultId = null;
            _refitResultText = null;
        }

        /// <summary>Dispatches a selected ledger row without replacing the page with a purchase view.</summary>
        private string OpenLedgerSelection()
        {
            if (_purchaseConfirmPending)
            {
                AnswerPendingPurchase(confirm: true);
                return null;
            }
            if (_confirmRefitId.HasValue)
            {
                ShipUpgradeId id = _confirmRefitId.Value;
                _confirmRefitId = null;
                PurchaseRefit(id, _confirmRefitLevel);
                return null;
            }
            LedgerRow row = SelectedLedgerRow;
            if (row == null)
                return null;
            if (row.IsSection)
            {
                _expandedLedgerSections[(int)row.Section] = !_expandedLedgerSections[(int)row.Section];
                if (row.Section == LedgerSection.Ship && !_expandedLedgerSections[(int)row.Section])
                    _expandedRefit = null;
                RebuildLedgerRows();
                return null;
            }
            if (row.Lgu.HasValue)
                return LguUpgradeSource.StoreCommand;
            if (row.Refit != null && !row.Level.HasValue && row.Status != "LOCKED"
                && ShipUpgradeCatalog.TryGet(row.Refit.Id, out ShipUpgradeDefinition definition) && definition.SelectableLevels)
            {
                ToggleRefitLevels(row.Refit.Id);
                return null;
            }
            if (row.Status == "OWNED" || row.Status == "LOCKED" || (row.Refit != null && row.Price.Length == 0))
                return null;
            ClearLedgerResult();
            if (row.Entry != null)
                BuyStoreEntry(row.Entry);
            else if (row.Refit != null)
            {
                _confirmRefitId = row.Refit.Id;
                _confirmRefitLevel = row.Level?.Level ?? row.Refit.Level + 1;
                _confirmRefitPrice = row.Refit.Cost;
                if (row.Level.HasValue && _terminal != null
                    && ShipUpgradeAdapter.TryGetLevelPrice(row.Refit.Id, _confirmRefitLevel, out int price))
                    _confirmRefitPrice = price;
            }
            return null;
        }
    }
}
