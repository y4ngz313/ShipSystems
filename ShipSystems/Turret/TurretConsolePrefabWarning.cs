namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// When the console's network-prefab check logs its warning: never for a registered prefab (a hash and a
    /// place in Netcode's prefab list), once for the first failure in a session, and again only after
    /// <see cref="Reset"/> at the session's end.
    /// </summary>
    internal sealed class TurretConsolePrefabWarning
    {
        private bool _warned;

        /// <summary>True when this check must log the warning; a true answer spends it for the session.</summary>
        internal bool ShouldWarn(bool hashAssigned, bool listed)
        {
            if (_warned || (hashAssigned && listed))
                return false;

            _warned = true;
            return true;
        }

        internal void Reset()
        {
            _warned = false;
        }
    }
}
