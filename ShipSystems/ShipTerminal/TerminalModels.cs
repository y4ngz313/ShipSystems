using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal sealed class MenuRow
    {
        internal string Text;
        internal bool Enabled = true;
        internal Action Action;
        internal bool Accent;
        internal bool Greyed;
        internal bool WhiteSelectable;
        internal object Payload;

        internal MenuRow(string text, Action action = null, bool enabled = true, bool accent = false, bool greyed = false, bool whiteSelectable = false, object payload = null)
        {
            Text = text ?? string.Empty;
            Action = action;
            Enabled = enabled;
            Accent = accent;
            Greyed = greyed;
            WhiteSelectable = whiteSelectable;
            Payload = payload;
        }
    }

    /// <summary>One S6 refit offer on the ship-upgrade page (Wider Ship, Two-Story Ship).</summary>
    internal sealed class ShipUpgradeRow
    {
        internal ShipUpgradeId Id;
        internal string Title;
        internal string ShortDescription;
        internal int Level;
        internal bool Available;
        internal int Cost;
        /// <summary>The controller's purchase-gate explanation when the refit is unavailable.</summary>
        internal string LockedReason;
        /// <summary>The controller's listing verdict; <see cref="Available"/> is true only for <c>Success</c>.</summary>
        internal ShipUpgradePurchaseResult Availability;
    }
}
