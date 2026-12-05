namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// The local player's renderer state the focused view touches: the first-person arms and the
    /// shadow casting mode of the body and its two LODs (<c>UnityEngine.Rendering.ShadowCastingMode</c>
    /// as an int: Off 0, On 1, TwoSided 2, ShadowsOnly 3).
    /// </summary>
    internal struct TurretConsoleBodyState
    {
        internal bool ArmsEnabled;
        internal int BodyShadow;
        internal int Lod1Shadow;
        internal int Lod2Shadow;
    }

    /// <summary>
    /// #1560 F6: keeps the local player's body out of the focused console view. While hidden the arms
    /// are off and the body and both LODs are shadows-only. The state before the first
    /// <see cref="Hide"/> is saved; <see cref="Restore"/> puts back only what is still at its masked
    /// value, so a field another writer changed meanwhile keeps that writer's value.
    /// </summary>
    internal sealed class TurretConsoleBodyMask
    {
        internal const int ShadowsOnly = 3;

        private TurretConsoleBodyState _saved;

        /// <summary>The mask is applied and a <see cref="Restore"/> is pending.</summary>
        internal bool Hidden { get; private set; }

        /// <summary>
        /// Returns the masked state for <paramref name="current"/>. The first call while not hidden
        /// saves <paramref name="current"/>; later calls keep that saved state and re-mask.
        /// </summary>
        internal TurretConsoleBodyState Hide(TurretConsoleBodyState current)
        {
            if (!Hidden)
            {
                _saved = current;
                Hidden = true;
            }

            return new TurretConsoleBodyState
            {
                ArmsEnabled = false,
                BodyShadow = ShadowsOnly,
                Lod1Shadow = ShadowsOnly,
                Lod2Shadow = ShadowsOnly,
            };
        }

        /// <summary>
        /// Returns <paramref name="current"/> with every field still at its masked value set back to
        /// the saved value; the arms only when <paramref name="armsAllowed"/>. Does nothing when not
        /// hidden.
        /// </summary>
        internal TurretConsoleBodyState Restore(TurretConsoleBodyState current, bool armsAllowed)
        {
            if (!Hidden)
                return current;

            Hidden = false;
            if (armsAllowed && !current.ArmsEnabled)
                current.ArmsEnabled = _saved.ArmsEnabled;
            if (current.BodyShadow == ShadowsOnly)
                current.BodyShadow = _saved.BodyShadow;
            if (current.Lod1Shadow == ShadowsOnly)
                current.Lod1Shadow = _saved.Lod1Shadow;
            if (current.Lod2Shadow == ShadowsOnly)
                current.Lod2Shadow = _saved.Lod2Shadow;
            return current;
        }
    }
}
