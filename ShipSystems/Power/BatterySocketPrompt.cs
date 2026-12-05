namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>The restore item the local player holds that the socket accepts, by what the item is.</summary>
    internal enum BatterySocketHeldItem
    {
        None,
        Apparatus,
        Spare
    }

    /// <summary>What completing a hold at the battery socket asks the host for.</summary>
    internal enum BatterySocketAction
    {
        None,
        Dock,
        TechnicianRepair
    }

    /// <summary>
    /// #1560 B1: the battery socket's one interaction, decided without Unity. During the landing's
    /// first-break outage any living player repairs the battery bare-handed, whatever is in hand
    /// (#1760), so no item is spent. Otherwise a held apparatus or spare battery docks in either
    /// restore mode (#1560 D44: the mode only picks what the outage asks for); otherwise a Field
    /// Mechanic III with the battery broken repairs it bare-handed; otherwise the socket says what it
    /// needs. Every string is a constant, so the per-frame prompt never allocates; the hover tips are the
    /// text before the bound interact key, which the caller appends.
    /// </summary>
    internal readonly struct BatterySocketPrompt
    {
        internal const string DockApparatusHoverTip = "Dock apparatus : Hold ";
        internal const string DockApparatusHoldTip = "Docking apparatus";
        internal const string DockSpareHoverTip = "Dock spare battery : Hold ";
        internal const string DockSpareHoldTip = "Docking spare battery";
        internal const string RepairHoverTip = "Repair battery : Hold ";
        internal const string RepairHoldTip = "Repairing battery";
        internal const string DisabledTip = "[ Requires apparatus or spare battery in hand ]";

        internal readonly BatterySocketAction Action;
        /// <summary>The hover text up to the bound interact key, which the caller appends.</summary>
        internal readonly string HoverTip;
        internal readonly string HoldTip;
        internal readonly string DisabledHoverTip;

        private BatterySocketPrompt(BatterySocketAction action, string hoverTip, string holdTip, string disabledHoverTip)
        {
            Action = action;
            HoverTip = hoverTip;
            HoldTip = holdTip;
            DisabledHoverTip = disabledHoverTip;
        }

        internal bool Interactable => Action != BatterySocketAction.None;

        /// <summary>
        /// The hold this action times: the Technician repair hold (TechnicianRepairHoldSeconds) for a
        /// repair, the dock hold (BatteryRestoreHoldSeconds) otherwise.
        /// </summary>
        internal bool UsesTechnicianRepairHold => Action == BatterySocketAction.TechnicianRepair;

        /// <summary>
        /// Whether <see cref="Decide"/> reads <c>technicianEntitled</c> for these inputs, so the caller
        /// asks Upgrades only when its answer can change the prompt: a living player with empty hands
        /// at a broken battery whose outage is not free to repair.
        /// </summary>
        internal static bool NeedsTechnicianEntitlement(
            bool socketActive,
            bool batteryBroken,
            bool freeRepairAvailable,
            bool living,
            BatterySocketHeldItem held)
        {
            return socketActive && batteryBroken && !freeRepairAvailable && living && held == BatterySocketHeldItem.None;
        }

        /// <param name="socketActive">An outage is on: the battery is broken or ship power is offline.</param>
        /// <param name="batteryBroken">The battery itself is broken, which a bare-handed repair needs.</param>
        /// <param name="freeRepairAvailable">#1760: the outage is the landing's first break, free for anyone to repair.</param>
        /// <param name="living">The local player exists and is alive.</param>
        /// <param name="held">The restore item in hand, classified by what it is.</param>
        /// <param name="technicianEntitled">The local player holds Field Mechanic III.</param>
        internal static BatterySocketPrompt Decide(
            bool socketActive,
            bool batteryBroken,
            bool freeRepairAvailable,
            bool living,
            BatterySocketHeldItem held,
            bool technicianEntitled)
        {
            if (!socketActive || !living)
                return new BatterySocketPrompt(BatterySocketAction.None, DockSpareHoverTip, DockSpareHoldTip, DisabledTip);

            // #1760: the free repair comes first so a held apparatus or spare is never spent on it.
            if (batteryBroken && freeRepairAvailable)
                return new BatterySocketPrompt(BatterySocketAction.TechnicianRepair, RepairHoverTip, RepairHoldTip, DisabledTip);
            if (held == BatterySocketHeldItem.Spare)
                return new BatterySocketPrompt(BatterySocketAction.Dock, DockSpareHoverTip, DockSpareHoldTip, DisabledTip);
            if (held == BatterySocketHeldItem.Apparatus)
                return new BatterySocketPrompt(BatterySocketAction.Dock, DockApparatusHoverTip, DockApparatusHoldTip, DisabledTip);
            if (batteryBroken && technicianEntitled)
                return new BatterySocketPrompt(BatterySocketAction.TechnicianRepair, RepairHoverTip, RepairHoldTip, DisabledTip);

            return new BatterySocketPrompt(BatterySocketAction.None, DockSpareHoverTip, DockSpareHoldTip, DisabledTip);
        }
    }
}
