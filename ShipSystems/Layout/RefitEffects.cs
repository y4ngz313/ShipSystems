using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// One upgrade's in-scene behaviour (#1525 S7p). Found and registered by
    /// <see cref="RefitEffects.RegisterFromAssembly"/>: a non-abstract class with a parameterless
    /// constructor needs no registration line anywhere.
    ///
    /// <para><see cref="Apply"/> runs on host and clients alike, often with an unchanged level, so
    /// it must be idempotent against the live scene (build once, then only reconcile).
    /// <c>Apply(0, ...)</c> removes the effect. <see cref="RefitEffectLifecycle"/> decides when it
    /// runs (#1525 S7q):</para>
    /// <list type="bullet">
    /// <item>Every layout rebuild (host clean load, its Start retry, a client's replicated build,
    /// the lever refit on host and clients) is bracketed: <c>Apply(0)</c> right before the
    /// rebuild, then <c>Apply(level)</c> once after it returns, success or failure, so an effect
    /// lets go of geometry about to be replaced and re-attaches to whatever geometry exists.</item>
    /// <item>A ledger change or ship-ready with no rebuild runs <c>Apply(level)</c> exactly once:
    /// a grant or purchase, a host save load, a client snapshot that builds nothing now, an
    /// Enabled toggle, ship-ready, firing (the host's Starting Upgrades, else level 0) and
    /// disconnect (level 0).</item>
    /// </list>
    /// <para><c>level</c> is the host-effective level: the owned level while the host offers the
    /// upgrade (<see cref="RefitEffectContext.HostEnabled"/>), else 0; the ledger keeps the owned
    /// level either way. The context is rebuilt for every call, so a pass after a rebuild sees
    /// the new layout. Its references may be null: all of them outside a ship scene, and
    /// <see cref="RefitEffectContext.ShipInside"/> before the layout exists.</para>
    /// </summary>
    internal interface IRefitEffect
    {
        ShipUpgradeId Id { get; }

        void Apply(int level, RefitEffectContext context);
    }

    internal readonly struct RefitEffectContext
    {
        /// <summary>True on the machine that owns refit state (host or offline).</summary>
        public readonly bool IsHost;

        /// <summary>The live <c>StartOfRound.elevatorTransform</c>, the ship root; null outside a ship scene.</summary>
        public readonly Transform ShipRoot;

        /// <summary>The <c>ShipInside</c> object under the ship root at the time of the call; null when absent.</summary>
        public readonly GameObject ShipInside;

        /// <summary>The ship layout in place at the time of the call; after a successful rebuild, the one it built.</summary>
        public readonly ShipLayoutType LayoutType;

        /// <summary>
        /// True while the host offers this effect's upgrade (its Enabled key and required mod;
        /// on a client, the host's last offers). False runs the effect at level 0.
        /// </summary>
        public readonly bool HostEnabled;

        public RefitEffectContext(bool isHost, Transform shipRoot, GameObject shipInside, ShipLayoutType layoutType)
            : this(isHost, shipRoot, shipInside, layoutType, hostEnabled: false)
        {
        }

        private RefitEffectContext(bool isHost, Transform shipRoot, GameObject shipInside, ShipLayoutType layoutType, bool hostEnabled)
        {
            IsHost = isHost;
            ShipRoot = shipRoot;
            ShipInside = shipInside;
            LayoutType = layoutType;
            HostEnabled = hostEnabled;
        }

        /// <summary>This context for one effect: <see cref="HostEnabled"/> set for its upgrade.</summary>
        public RefitEffectContext WithHostEnabled(bool hostEnabled)
        {
            return new RefitEffectContext(IsHost, ShipRoot, ShipInside, LayoutType, hostEnabled);
        }
    }

    /// <summary>
    /// The registered <see cref="IRefitEffect"/>s, at most one per upgrade ID. Free of BepInEx
    /// and of every Unity type except <c>Transform</c>/<c>GameObject</c>, so the regression
    /// suites link it with two stub classes.
    /// </summary>
    internal static class RefitEffects
    {
        private static readonly List<IRefitEffect> Registered = new List<IRefitEffect>();
        private static readonly IReadOnlyList<IRefitEffect> RegisteredView = Registered.AsReadOnly();

        /// <summary>Where refusals and effect failures are reported; the plugin points it at its logger.</summary>
        internal static Action<string> WarningSink { get; set; }

        internal static IReadOnlyList<IRefitEffect> All => RegisteredView;

        /// <summary>
        /// Adds <paramref name="effect"/>. Registering the same instance again does nothing; a
        /// second effect for an ID already registered is refused with a warning. True when added.
        /// </summary>
        internal static bool Register(IRefitEffect effect)
        {
            if (effect == null)
                return false;

            for (int i = 0; i < Registered.Count; i++)
            {
                if (ReferenceEquals(Registered[i], effect))
                    return false;
            }

            ShipUpgradeId id = effect.Id;
            for (int i = 0; i < Registered.Count; i++)
            {
                if (Registered[i].Id == id)
                {
                    Warn($"[ShipSystems.Refit] Refused refit effect {effect.GetType().FullName}: "
                        + $"{Registered[i].GetType().FullName} is already registered for {id}.");
                    return false;
                }
            }

            Registered.Add(effect);
            return true;
        }

        /// <summary>
        /// The current pass: every effect at its host-effective level, the ledger level while
        /// <paramref name="hostEnabled"/> holds for its upgrade (null: for none), else 0. Each
        /// effect gets <paramref name="context"/> with its own <see cref="RefitEffectContext.HostEnabled"/>.
        /// No change detection: effects are idempotent. One throwing effect is reported and does
        /// not stop the others.
        /// </summary>
        internal static void ApplyAll(RefitLedger ledger, Func<ShipUpgradeId, bool> hostEnabled, in RefitEffectContext context)
        {
            if (ledger == null)
                return;

            ApplyEach(ledger, hostEnabled, in context);
        }

        /// <summary>
        /// The zero pass before a layout rebuild: every effect at level 0, whatever the ledger
        /// holds, with its real <see cref="RefitEffectContext.HostEnabled"/>. Isolated like
        /// <see cref="ApplyAll"/>.
        /// </summary>
        internal static void ApplyZero(Func<ShipUpgradeId, bool> hostEnabled, in RefitEffectContext context)
        {
            ApplyEach(null, hostEnabled, in context);
        }

        // A null ledger is the zero pass.
        private static void ApplyEach(RefitLedger ledger, Func<ShipUpgradeId, bool> hostEnabled, in RefitEffectContext context)
        {
            for (int i = 0; i < Registered.Count; i++)
            {
                IRefitEffect effect = Registered[i];
                try
                {
                    bool enabled = hostEnabled != null && hostEnabled(effect.Id);
                    int level = ledger != null && enabled ? ledger.LevelOf(effect.Id) : 0;
                    effect.Apply(level, context.WithHostEnabled(enabled));
                }
                catch (Exception ex)
                {
                    Warn($"[ShipSystems.Refit] Refit effect {effect.GetType().FullName} failed: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Instantiates and registers every non-abstract <see cref="IRefitEffect"/> class with a
        /// parameterless constructor in <paramref name="assembly"/>, ordered by ID (then type
        /// name, so a duplicate ID always refuses the same class). Types that fail to load are
        /// skipped. Returns how many were registered.
        /// </summary>
        internal static int RegisterFromAssembly(Assembly assembly)
        {
            if (assembly == null)
                return 0;

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // A type referencing a missing optional dependency must not hide the others.
                types = ex.Types ?? Type.EmptyTypes;
            }

            var found = new List<(ShipUpgradeId Id, string Name, IRefitEffect Effect)>();
            for (int i = 0; i < types.Length; i++)
            {
                Type type = types[i];
                if (type == null || !type.IsClass || type.IsAbstract || type.ContainsGenericParameters
                    || !typeof(IRefitEffect).IsAssignableFrom(type))
                {
                    continue;
                }

                ConstructorInfo constructor = type.GetConstructor(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (constructor == null)
                    continue;

                try
                {
                    var effect = (IRefitEffect)constructor.Invoke(null);
                    found.Add((effect.Id, type.FullName, effect));
                }
                catch (Exception ex)
                {
                    Exception cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                    Warn($"[ShipSystems.Refit] Skipped refit effect {type.FullName}: {cause.GetType().Name}: {cause.Message}");
                }
            }

            found.Sort((left, right) =>
            {
                int byId = ((int)left.Id).CompareTo((int)right.Id);
                return byId != 0 ? byId : string.CompareOrdinal(left.Name, right.Name);
            });

            int registered = 0;
            for (int i = 0; i < found.Count; i++)
            {
                if (Register(found[i].Effect))
                    registered++;
            }

            return registered;
        }

        /// <summary>Teardown: forgets every effect, so the next start discovers them again.</summary>
        internal static void Clear()
        {
            Registered.Clear();
        }

        private static void Warn(string message)
        {
            try
            {
                WarningSink?.Invoke(message);
            }
            catch
            {
                // A failing log sink must not break the ledger path that reported.
            }
        }
    }
}
