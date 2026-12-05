namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>What the console asks of <see cref="ShipTurretApi"/> after a lifecycle event.</summary>
    internal enum TurretConsoleRegistrationCall
    {
        None,
        Register,
        Unregister,
    }

    /// <summary>
    /// #1560 S7a2: when a console registers its operator stand with the turret. Registered on adoption
    /// and again after every move; unregistered exactly once when it is disabled or destroyed; a move
    /// while disabled registers nothing.
    /// </summary>
    internal sealed class TurretConsoleRegistration
    {
        private bool _enabled;
        private bool _registered;

        internal bool IsRegistered => _registered;

        internal TurretConsoleRegistrationCall Adopt()
        {
            _enabled = true;
            _registered = true;
            return TurretConsoleRegistrationCall.Register;
        }

        internal TurretConsoleRegistrationCall Moved()
        {
            if (!_enabled)
                return TurretConsoleRegistrationCall.None;

            _registered = true;
            return TurretConsoleRegistrationCall.Register;
        }

        internal TurretConsoleRegistrationCall Disable()
        {
            _enabled = false;
            if (!_registered)
                return TurretConsoleRegistrationCall.None;

            _registered = false;
            return TurretConsoleRegistrationCall.Unregister;
        }

        internal TurretConsoleRegistrationCall Destroy() => Disable();
    }
}
