using System;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// When the registered <see cref="IRefitEffect"/>s run against one machine's ledger (#1525
    /// S7q). The command controller routes every effect pass through here and holds no ordering
    /// of its own; free of Unity and BepInEx calls, so the regression suites link it.
    ///
    /// <para>A layout rebuild is bracketed by <see cref="RunLayoutOperation"/>: the zero pass
    /// right before the guarded call, the current pass right after it. Anything else that may
    /// have moved the ledger or the ship goes through <see cref="AfterLedgerChange"/>, which runs
    /// the current pass once unless its layout step already ran a bracket.</para>
    /// </summary>
    internal sealed class RefitEffectLifecycle
    {
        private readonly RefitLedger _ledger;
        private readonly Func<ShipUpgradeId, bool> _hostEnabled;
        private readonly Func<RefitEffectContext> _context;
        // Brackets run so far. AfterLedgerChange compares it around its layout step, so the step
        // needs no way to report whether it rebuilt.
        private int _operations;

        /// <param name="ledger">This machine's owned levels: the host's own, or a client's copy of the host's.</param>
        /// <param name="hostEnabled">Whether the host offers an upgrade; see <see cref="RefitEffects.ApplyAll"/>.</param>
        /// <param name="context">Reads the live ship; called again for every pass.</param>
        internal RefitEffectLifecycle(RefitLedger ledger, Func<ShipUpgradeId, bool> hostEnabled, Func<RefitEffectContext> context)
        {
            _ledger = ledger;
            _hostEnabled = hostEnabled;
            _context = context;
        }

        /// <summary>
        /// Clears session ownership and immediately removes every effect, even when the ledger
        /// was already empty. Callers clear their host mirror first. Returns whether levels changed.
        /// </summary>
        internal bool ClearLedger()
        {
            bool changed = _ledger.Clear();
            AfterLedgerChange(null);
            return changed;
        }

        /// <summary>
        /// Brackets one layout rebuild: every effect at 0, then <paramref name="guardedCall"/>,
        /// then the current pass once with a context read after the call, whether it succeeded,
        /// failed or threw (the exception still propagates). Returns the call's result.
        /// </summary>
        internal bool RunLayoutOperation(Func<bool> guardedCall)
        {
            unchecked { _operations++; }
            RefitEffectContext beforeCall = _context();
            RefitEffects.ApplyZero(_hostEnabled, in beforeCall);

            bool result = false;
            try
            {
                result = guardedCall();
            }
            finally
            {
                // The call may have replaced the layout and ShipInside: never reuse beforeCall.
                RefitEffectContext afterCall = _context();
                RefitEffects.ApplyAll(_ledger, _hostEnabled, in afterCall);
            }

            return result;
        }

        /// <summary>
        /// The ledger or the ship may have changed: runs <paramref name="layoutStep"/> (null for
        /// none), then the current pass once, unless the step ran a
        /// <see cref="RunLayoutOperation"/>, whose own current pass already followed the rebuild.
        /// The pass also runs when the step throws.
        /// </summary>
        internal void AfterLedgerChange(Action layoutStep)
        {
            int operationsBefore = _operations;
            try
            {
                layoutStep?.Invoke();
            }
            finally
            {
                if (_operations == operationsBefore)
                {
                    RefitEffectContext context = _context();
                    RefitEffects.ApplyAll(_ledger, _hostEnabled, in context);
                }
            }
        }
    }
}
