// QuotaStoreItemGate.cs — #611 task 1.3.
//
// The store's one-line adapter onto Y4NGZCore's neutral quota unlock gate.

using System;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.ShipSystems.Store
{
    /// <summary>
    /// Whether a store item is available for purchase at the current quota.
    ///
    /// <para>Four call sites — the shop list, item discovery, the purchase flow and the
    /// server-side purchase validation — used to name
    /// <c>Y4NGZCompany.Core.QuotaProgressionRegistry.IsStoreItemUnlocked</c> directly. That is
    /// the quota-milestone owner, which after the DLL split lives with Monitor Takeover; the
    /// store must not have to be shipped alongside it. This is the same question asked of the
    /// neutral gate.</para>
    ///
    /// <para><b>Absent gate: unlocked.</b> A profile with no quota progression has no way to
    /// earn anything, so hiding store items would remove content permanently rather than
    /// gating it. That default is the contract's, not this file's.</para>
    ///
    /// <para>It exists as a helper rather than being inlined because the neutral gate takes the
    /// completed-quota count and these four call sites do not track one. The count is read
    /// here, once. A client holding a replicated authoritative count may substitute it inside
    /// the gate — which is exactly what the pre-split call already did.</para>
    /// </summary>
    internal static class QuotaStoreItemGate
    {
        internal static bool IsUnlocked(string itemName)
        {
            return QuotaUnlockGates.IsFeatureUnlocked(
                QuotaUnlockCategories.StoreItem,
                itemName,
                TimeOfDay.Instance != null ? Math.Max(0, TimeOfDay.Instance.timesFulfilledQuota) : 0);
        }
    }
}
