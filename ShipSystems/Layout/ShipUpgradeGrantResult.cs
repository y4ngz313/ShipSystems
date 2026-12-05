namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// The host's verdict on a free ship-upgrade grant,
    /// <see cref="ShipSystemsApi.ServerGrantUpgrade"/> (#1702). Only <see cref="Granted"/> means
    /// a level was added; every other value left the host ledger, its save and every client as
    /// they were. The numbers are never saved or sent; a new value goes at the end.
    /// </summary>
    public enum ShipUpgradeGrantResult
    {
        /// <summary>
        /// The next level is in the host ledger: saved, broadcast to every client and applied to
        /// the upgrade's effect, exactly as a purchase lands. A layout upgrade (Wider Ship,
        /// 2-Story Ship) is only queued; it is built at the next start-lever pull.
        /// </summary>
        Granted,

        /// <summary>This machine is not the host. Nothing was read or written.</summary>
        NotHost,

        /// <summary>
        /// Nothing can grant right now: the ship-upgrade controller has not spawned, or the host
        /// ledger did not take the level. Nothing was granted; a later retry may succeed.
        /// </summary>
        Unavailable,

        /// <summary>The ship is not in orbit. Upgrades change only between rounds, as purchases do.</summary>
        WrongPhase,

        /// <summary>
        /// The ID is not the enum name of an upgrade in the host's catalogue. Numbers and
        /// comma-separated lists are refused.
        /// </summary>
        UnknownUpgrade,

        /// <summary>The host's <c>Ship Upgrades</c> Enabled key is off for the upgrade.</summary>
        Disabled,

        /// <summary>The upgrade is behind a quota unlock the crew has not reached yet.</summary>
        Locked,

        /// <summary>The upstream mod the upgrade needs is not loaded on the host.</summary>
        RequiredModMissing,

        /// <summary>
        /// The upgrade has no next level to grant: it is owned at its highest level (for a
        /// one-level upgrade, owned at all), or it is a selectable upgrade already owned at any
        /// level, whose selection a grant never changes.
        /// </summary>
        AlreadyOwned,
    }
}
