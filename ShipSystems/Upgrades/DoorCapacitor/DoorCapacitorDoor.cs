namespace Y4NGZCompany.ShipSystems.Upgrades.DoorCapacitor
{
    /// <summary>
    /// #1760 W13-S4: the one ship door the capacitor scales, and its unscaled
    /// <c>doorPowerDuration</c>. The base is read once, when an instance is first tracked, so a
    /// repeated pass never scales an already scaled value. A pass with no door keeps its level
    /// for the door's own <c>Start</c> (<see cref="Adopt"/>), and a later pass finds a door
    /// that replaced a destroyed one.
    /// </summary>
    internal static class DoorCapacitorDoor
    {
        private static int _level;
        private static HangarShipDoor _door;
        private static float _baseDuration;

        /// <summary>Sets the effective level and writes it to the live door, if there is one.</summary>
        internal static void Apply(int effectiveLevel)
        {
            _level = DoorCapacitorRules.ClampLevel(effectiveLevel);

            HangarShipDoor door = _door != null ? _door : UnityEngine.Object.FindObjectOfType<HangarShipDoor>();
            if (door == null)
                return;

            if (!ReferenceEquals(door, _door))
                Track(door);

            door.doorPowerDuration = DoorCapacitorRules.DurationFor(_baseDuration, _level);
        }

        /// <summary>
        /// A door has just started: it becomes the tracked door at the current level. A different
        /// door that is still alive goes back to its base first.
        /// </summary>
        internal static void Adopt(HangarShipDoor door)
        {
            if (door == null)
                return;

            if (!ReferenceEquals(door, _door))
            {
                if (_door != null)
                    _door.doorPowerDuration = _baseDuration;
                Track(door);
            }

            door.doorPowerDuration = DoorCapacitorRules.DurationFor(_baseDuration, _level);
        }

        /// <summary>
        /// Teardown: a tracked door that is still alive goes back to its base, then the tracker
        /// forgets it and the level, so nothing of the scene outlives the module.
        /// </summary>
        internal static void Release()
        {
            if (_door != null)
                _door.doorPowerDuration = _baseDuration;
            _door = null;
            _level = 0;
            _baseDuration = 0f;
        }

        private static void Track(HangarShipDoor door)
        {
            _door = door;
            _baseDuration = door.doorPowerDuration;
        }
    }
}
