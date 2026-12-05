using System;

using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Store;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// The purchase flow the STORE and SHIP UPGRADES pages share (#420). Every buy goes through
    /// vanilla: its own <c>buy &lt;noun&gt;</c> submit, or its node loaded as that submit would load it,
    /// for an offer with no buy noun (its shop node, #1878) or a ship unlockable whose noun vanilla's
    /// parse cannot reach (its buy node, #1904), so vanilla's <c>LoadNewNodeIfAffordable</c> and the
    /// host's RPCs own credits, stock and delivery; the selected row's detail panel shows the answers.
    /// Enter submits vanilla's confirm word and Escape its deny word while a prompt owns input.
    /// </summary>
    internal sealed partial class TerminalSession
    {
        private const string ConfirmWord = "confirm";
        private const string DenyWord = "deny";
        private const string NoAnswerText = "No answer from the terminal.";
        private const string PendingPromptText = "The terminal is still waiting for an answer to an earlier order.";

        // Purchase text belongs to the selected offer, not a separate page.
        private StoreEntry _purchaseEntry;
        private string _purchaseSubmitText;
        private string _purchaseText;
        private bool _purchaseConfirmPending;
        private string _purchaseConfirmWord;
        private string _purchaseDenyWord;
        // The last confirmation vanilla showed, re-shown while it still owns input.
        private TerminalNode _purchaseConfirmNode;
        private string _purchaseConfirmText;

        /// <summary>Both purchase paths hold navigation while an answer is required.</summary>
        private bool IsLedgerConfirmationPending => _purchaseConfirmPending || _confirmRefitId.HasValue;

        /// <summary>Enter on a discovered store or upgrade row.</summary>
        private void BuyStoreEntry(StoreEntry entry)
        {
            if (entry == null)
                return;

            _purchaseEntry = entry;

            // A prompt that owns input answers any submitted word whose prefix matches one of its
            // options ("buy cozy lights" confirms through its "c"), so no new buy is queued over it.
            TerminalNode pending = _terminal != null ? _terminal.currentNode : null;
            if (TerminalInputDriver.OwnsInput(pending))
            {
                string text = pending == _purchaseConfirmNode && _purchaseConfirmText != null
                    ? _purchaseConfirmText
                    : PendingPromptText;
                _purchaseConfirmNode = pending;
                _purchaseConfirmText = text;
                ApplyPurchaseReply(text, true, OptionWord(pending, ConfirmWord), OptionWord(pending, DenyWord));
                return;
            }

            if (entry.SubmitText == null)
                LoadPurchaseNode(entry.Node);
            else
                SubmitPurchaseText(entry.SubmitText);
        }

        /// <summary>
        /// An offer with no buy noun (#1878), or a ship unlockable whose noun vanilla cannot parse (#1904):
        /// its node is loaded and answered like a submitted buy's result node, and a confirmation is
        /// answered through the usual submit of its option word.
        /// </summary>
        private void LoadPurchaseNode(TerminalNode node)
        {
            _purchaseSubmitText = null;
            TerminalNode loaded = _terminal != null && node != null ? LoadVanillaBuyNode(node) : null;
            ApplyPurchaseNode(loaded, loaded != null ? NodeAnswer(loaded) : NoAnswerText);
        }

        /// <summary>
        /// What vanilla OnSubmit does once ParsePlayerSentence has returned a ship unlockable's buy node
        /// (Terminal.cs:611-617): price it, then load it through <c>LoadNewNodeIfAffordable</c>, the seam every
        /// affordability and store mod patches. The node vanilla loaded, or null when nothing answered.
        /// </summary>
        private TerminalNode LoadVanillaBuyNode(TerminalNode node)
        {
            TerminalNode before = _terminal.currentNode;
            // LoadNewNode raises this first; the redraw that keeps our page on screen skips the
            // vanilla TextChanged that would clear it, so it shows whether vanilla loaded a node.
            _terminal.modifyingText = false;
            try
            {
                if (node.itemCost != 0)
                    _terminal.totalCostOfItems = node.itemCost * _terminal.playerDefinedAmount;
                _terminal.LoadNewNodeIfAffordable(node);
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Store] Loading the shop node {node.name} failed: {e.Message}");
            }

            TerminalNode after = _terminal.currentNode;
            bool answered = _terminal.modifyingText || after != before;
            _terminal.modifyingText = false;
            return answered ? after : null;
        }

        /// <summary>
        /// The answer of a node loaded outside a submit: its text through vanilla's TextPostProcess and every
        /// mod's postfix on it, trimmed like a submitted buy's answer. The screen already shows our page again.
        /// </summary>
        private string NodeAnswer(TerminalNode node)
        {
            if (string.IsNullOrWhiteSpace(node.displayText))
                return NoAnswerText;

            string text;
            try
            {
                text = _terminal.TextPostProcess(node.displayText, node);
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Store] Shop node text post-processing failed for {node.name}: {e.Message}");
                text = node.displayText;
            }

            return TrimVanillaAnswer(text);
        }

        /// <summary>
        /// Answers the prompt vanilla holds right now
        /// with its own option word. A prompt already answered elsewhere (the typed bar) gets no
        /// stray word, which would otherwise run as a new command.
        /// </summary>
        private void AnswerPendingPurchase(bool confirm)
        {
            if (_terminal == null)
            {
                SubmitPurchaseText(confirm ? _purchaseConfirmWord ?? ConfirmWord : _purchaseDenyWord ?? DenyWord);
                return;
            }

            TerminalNode pending = _terminal.currentNode;
            if (!TerminalInputDriver.OwnsInput(pending))
            {
                _purchaseConfirmPending = false;
                ClearLedgerResult();
                RefreshLedgerStore();
                Render();
                return;
            }

            SubmitPurchaseText(OptionWord(pending, confirm ? ConfirmWord : DenyWord));
        }

        /// <summary>Queues the exact vanilla command string and claims only its resulting node.</summary>
        private void SubmitPurchaseText(string text)
        {
            _purchaseSubmitText = text;
            QueueVanillaSubmit(text, OnPurchaseNode);
        }

        /// <summary>The node vanilla landed on after a purchase submit; null when it answered nothing.</summary>
        private void OnPurchaseNode(TerminalNode node)
        {
            // Read now: vanilla has just written this answer, and our redraw replaces it.
            ApplyPurchaseNode(node, node != null ? ReadVanillaAnswer() : NoAnswerText);
        }

        /// <summary>Shows a purchase's answer; a node that asks for confirmation keeps its prompt pending.</summary>
        private void ApplyPurchaseNode(TerminalNode node, string text)
        {
            bool confirmation = node != null && (node.isConfirmationNode
                || (node.overrideOptions && node.terminalOptions != null && node.terminalOptions.Length > 0));
            if (confirmation)
            {
                _purchaseConfirmNode = node;
                _purchaseConfirmText = text;
            }
            ApplyPurchaseReply(text, confirmation, OptionWord(node, ConfirmWord), OptionWord(node, DenyWord));
        }

        /// <summary>Applies a plain purchase reply in-place; nonconfirming replies refresh the offers.</summary>
        internal void ApplyPurchaseReply(string text, bool isConfirmation, string confirmWord, string denyWord)
        {
            _purchaseText = string.IsNullOrEmpty(text) ? NoAnswerText : text;
            _purchaseConfirmPending = isConfirmation;
            _purchaseConfirmWord = string.IsNullOrEmpty(confirmWord) ? ConfirmWord : confirmWord;
            _purchaseDenyWord = string.IsNullOrEmpty(denyWord) ? DenyWord : denyWord;
            if (!isConfirmation)
                RefreshLedgerStore();
            Render();
        }

        /// <summary>Refreshes stock without changing sections, the scroll window or selected offer.</summary>
        private void RefreshLedgerStore()
        {
            if (!IsLedgerView)
                return;
            DiscoverStore();
            RebuildLedgerRows();
        }

        /// <summary>
        /// Vanilla's answer as it just wrote it (LoadNewNode, TextPostProcess): trimmed, without the
        /// line we submitted (a node that keeps the previous text starts with it) and without a bare
        /// prompt line at the end.
        /// </summary>
        private string ReadVanillaAnswer()
        {
            string text = _terminal != null && _terminal.screenText != null ? _terminal.screenText.text : null;
            if (string.IsNullOrEmpty(text))
                return NoAnswerText;

            if (!string.IsNullOrEmpty(_purchaseSubmitText))
            {
                string echo = BarPrefix + _purchaseSubmitText;
                int at = text.IndexOf(echo, StringComparison.Ordinal);
                if (at >= 0)
                    text = text.Substring(at + echo.Length);
            }

            return TrimVanillaAnswer(text);
        }

        /// <summary>Vanilla's answer trimmed, without a bare prompt line at the end.</summary>
        private static string TrimVanillaAnswer(string text)
        {
            text = (text ?? string.Empty).Trim();
            int lastLine = text.LastIndexOf('\n');
            if (lastLine >= 0 && text.Substring(lastLine + 1).Trim() == ">")
                text = text.Substring(0, lastLine).TrimEnd();

            return text.Length > 0 ? text : NoAnswerText;
        }

        /// <summary>The node's own option word when it offers this one, else the literal word.</summary>
        private static string OptionWord(TerminalNode node, string word)
        {
            CompatibleNoun[] options = node != null ? node.terminalOptions : null;
            if (options != null)
            {
                for (int i = 0; i < options.Length; i++)
                {
                    TerminalKeyword noun = options[i] != null ? options[i].noun : null;
                    if (noun != null && string.Equals(noun.word, word, StringComparison.OrdinalIgnoreCase))
                        return noun.word;
                }
            }

            return word;
        }
    }
}
