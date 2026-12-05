using System;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>The scene objects one gun's mount built; <c>TurretSceneRig</c> in game.</summary>
    internal interface ITurretMountRig
    {
        bool IsAlive { get; }

        void Destroy();
    }

    /// <summary>
    /// #1560 the TURRET mounts' idempotent lifecycle against refit effect passes; #1760 W14-D one refit level drives both
    /// wall guns' rigs (<see cref="TurretSide"/>): built together once per ship root and layout, torn down together on
    /// level 0. Free of Unity calls, so the regression suites link it.
    /// </summary>
    internal sealed class TurretMountLifecycle
    {
        private readonly ITurretMountRig[] _rigs = new ITurretMountRig[TurretSides.Count];
        private object _rootKey;
        private int _layoutKey;

        /// <summary>The applied level: 0 unless both rigs stand.</summary>
        public int Level { get; private set; }

        /// <summary>The standing rig of <paramref name="side"/>; null while torn down and for an undefined side.</summary>
        public ITurretMountRig Rig(TurretSide side)
        {
            return TurretSides.IsValid(side) ? _rigs[(int)side] : null;
        }

        /// <summary>
        /// <paramref name="level"/> &lt;= 0 or no <paramref name="rootKey"/>: tears both rigs down.
        /// Otherwise keeps both live rigs on the same root and layout (the wall mounts differ per layout); else tears down and
        /// builds both through <paramref name="resolve"/>. A null rig for either side leaves no rig and <see cref="Level"/> at 0.
        /// <paramref name="onTeardown"/> runs once per teardown of a standing pair, after both rigs are destroyed.
        /// </summary>
        public void Apply(int level, object rootKey, int layoutKey, Func<TurretSide, ITurretMountRig> resolve, Action onTeardown)
        {
            if (level <= 0 || rootKey == null)
            {
                Teardown(onTeardown);
                Level = 0;
                return;
            }

            if (BothAlive() && ReferenceEquals(rootKey, _rootKey) && layoutKey == _layoutKey)
            {
                Level = level;
                return;
            }

            Teardown(onTeardown);
            for (int i = 0; i < TurretSides.Count; i++)
            {
                ITurretMountRig rig = resolve != null ? resolve((TurretSide)i) : null;
                if (rig == null)
                {
                    // Nothing spawned on a half-built pair yet: destroy it without the teardown callback.
                    DestroyRigs();
                    Level = 0;
                    return;
                }

                _rigs[i] = rig;
            }

            _rootKey = rootKey;
            _layoutKey = layoutKey;
            Level = level;
        }

        private bool BothAlive()
        {
            for (int i = 0; i < _rigs.Length; i++)
            {
                if (_rigs[i] == null || !_rigs[i].IsAlive)
                    return false;
            }

            return true;
        }

        private void Teardown(Action onTeardown)
        {
            if (!DestroyRigs())
                return;

            onTeardown?.Invoke();
        }

        /// <summary>Destroys and forgets every rig; true when there was one.</summary>
        private bool DestroyRigs()
        {
            bool any = false;
            for (int i = 0; i < _rigs.Length; i++)
            {
                ITurretMountRig rig = _rigs[i];
                if (rig == null)
                    continue;

                _rigs[i] = null;
                rig.Destroy();
                any = true;
            }

            _rootKey = null;
            _layoutKey = 0;
            return any;
        }
    }
}
