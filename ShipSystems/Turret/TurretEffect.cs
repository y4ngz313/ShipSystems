using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 the TURRET refit; #1760 W14-D level 1 mounts two guns, T01 on the port wall and T02 on the starboard wall, at
    /// the applied layout's <see cref="TurretWallMount"/> poses (<see cref="RefitEffectContext.LayoutType"/>). Runs on every
    /// peer at the host-effective level; the host alone decides claims, selections and shots (<see cref="ShipTurret"/>).
    /// Found by <see cref="RefitEffects.RegisterFromAssembly"/>. <c>Apply(0)</c>, which
    /// <see cref="RefitEffectLifecycle"/> sends before every layout rebuild, tears both mounts down and, on the host,
    /// releases the operator; the next pass builds both afresh.
    /// </summary>
    internal sealed class TurretEffect : IRefitEffect
    {
        private readonly TurretMountLifecycle _lifecycle = new TurretMountLifecycle();
        private bool _disposed;

        public ShipUpgradeId Id => ShipUpgradeId.Turret;

        internal TurretEffect()
        {
            ShipLayoutBootstrap.Registrations.Add("turret", Dispose);
        }

        public void Apply(int level, RefitEffectContext context)
        {
            if (_disposed) return;
            // Nothing off a live session: the menu tick reloads the save as offline host.
            int effective = InActiveSession() ? level : 0;
            Transform root = context.ShipRoot;
            // A destroyed root is no root: the pure lifecycle compares plain references.
            object rootKey = root != null ? root : null;
            // The wall mounts differ per layout, so a layout change on the same root rebuilds both.
            // The applied layout, not the scene: a queued layout purchase keeps the current mounts until the rebuild.
            ShipLayoutType layout = root != null ? context.LayoutType : ShipLayoutType.Vanilla;

            ITurretMountRig portBefore = _lifecycle.Rig(TurretSide.Port);
            ITurretMountRig starboardBefore = _lifecycle.Rig(TurretSide.Starboard);
            _lifecycle.Apply(effective, rootKey, (int)layout, side => TurretSceneRig.TryResolve(root, layout, side), ShipTurret.OnDespawn);
            ShipTurret.SetLevel(_lifecycle.Level);
            // Both guns stand on this layout's mounts now, so its pitch floors apply; with none standing the last one stays.
            if (_lifecycle.Level >= 1)
                ShipTurret.SetMountedLayout(layout);

            SpawnIfNew(TurretSide.Port, portBefore, root);
            SpawnIfNew(TurretSide.Starboard, starboardBefore, root);
        }

        private void SpawnIfNew(TurretSide side, ITurretMountRig before, Transform root)
        {
            if (_lifecycle.Rig(side) is TurretSceneRig rig && !ReferenceEquals(rig, before))
                ShipTurret.Spawn(side, rig.Mount, root);
        }

        private void Dispose()
        {
            if (_disposed) return;
            _lifecycle.Apply(0, null, 0, null, ShipTurret.OnDespawn);
            ShipTurret.SetLevel(0);
            ShipTurret.Teardown();
            _disposed = true;
        }

        private static bool InActiveSession()
        {
            NetworkManager network = NetworkManager.Singleton;
            return StartOfRound.Instance != null && network != null && network.IsListening;
        }
    }
}
