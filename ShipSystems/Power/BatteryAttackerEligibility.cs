using System;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// Which built-in battery saboteur an enemy is (#1560). <see cref="None"/> is every enemy the
    /// director never rolls a battery target for, the Thumper (<c>CrawlerAI</c>) included.
    /// </summary>
    internal enum BatterySaboteurKind
    {
        None,
        Masked,
        Bundy,
        Mimic,
        Dog,
        Hawk
    }

    /// <summary>
    /// Which enemies could ever do anything to the exterior battery, decided from names alone
    /// so the rule is testable off-engine (#1433).
    ///
    /// <para>Two ways in: the built-in saboteurs (Masked and its mimic spellings, Bundy, and
    /// since #1560 the Eyeless Dog and the Baboon Hawk), which are the only enemies
    /// <see cref="BatterySabotageDirector"/> ever rolls a battery target for, and the player's
    /// "Additional Nearby Attackers" list. Everything else (Blacksite soldiers, the Thumper, the
    /// Nutcracker unless listed, every other vanilla monster) can neither sabotage, be nudged
    /// towards the socket, nor land a hit.</para>
    /// </summary>
    internal static class BatteryAttackerEligibility
    {
        /// <summary>
        /// The saboteur-type name rule. <c>MaskedPlayerEnemy</c> subclasses also count; that is a
        /// type test and stays with the callers that hold the enemy object.
        /// </summary>
        internal static bool IsSaboteurName(string enemyName) =>
            ClassifyEnemyName(enemyName) != BatterySaboteurKind.None;

        /// <summary>
        /// The saboteur a display name names: case-insensitive substrings <c>bundy</c>,
        /// <c>masked</c> and <c>mimic</c>, checked in that order; anything else is
        /// <see cref="BatterySaboteurKind.None"/>.
        /// </summary>
        internal static BatterySaboteurKind ClassifyEnemyName(string enemyName)
        {
            if (enemyName == null) return BatterySaboteurKind.None;
            if (enemyName.IndexOf("bundy", StringComparison.OrdinalIgnoreCase) >= 0) return BatterySaboteurKind.Bundy;
            if (enemyName.IndexOf("masked", StringComparison.OrdinalIgnoreCase) >= 0) return BatterySaboteurKind.Masked;
            if (enemyName.IndexOf("mimic", StringComparison.OrdinalIgnoreCase) >= 0) return BatterySaboteurKind.Mimic;
            return BatterySaboteurKind.None;
        }

        /// <summary>
        /// The saboteur a vanilla AI class name is, by exact (case-sensitive) class name:
        /// <c>MaskedPlayerEnemy</c>, <c>MouthDogAI</c> (Eyeless Dog) and <c>BaboonBirdAI</c>
        /// (Baboon Hawk). Every other class, <c>CrawlerAI</c> included, is
        /// <see cref="BatterySaboteurKind.None"/>; a caller holding the enemy walks its base
        /// classes so subclasses of these count too.
        /// </summary>
        internal static BatterySaboteurKind ClassifyTypeName(string typeName)
        {
            switch (typeName)
            {
                case "MaskedPlayerEnemy": return BatterySaboteurKind.Masked;
                case "MouthDogAI": return BatterySaboteurKind.Dog;
                case "BaboonBirdAI": return BatterySaboteurKind.Hawk;
                default: return BatterySaboteurKind.None;
            }
        }

        /// <summary>
        /// True when an enemy with this name and AI class can ever reach the battery: a built-in
        /// saboteur by class or name, or listed in <paramref name="configuredAdditionalAttackers"/>
        /// by enemy name or class name.
        /// </summary>
        internal static bool CanEverAttack(string enemyName, string typeName, string configuredAdditionalAttackers) =>
            ClassifyTypeName(typeName) != BatterySaboteurKind.None ||
            IsSaboteurName(enemyName) ||
            BatteryAttackerNames.Matches(configuredAdditionalAttackers, enemyName, typeName);
    }
}
