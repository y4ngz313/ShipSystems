using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dawn;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>The route owners that hide a moon's route; one moon can be hidden by several.</summary>
    [Flags]
    internal enum RouteHiders
    {
        None = 0,
        /// <summary>LethalLevelLoader <c>ExtendedLevel.IsRouteHidden</c>.</summary>
        LevelLoaderHidden = 1,
        /// <summary>LethalLevelLoader <c>ExtendedLevel.IsRouteRemoved</c> on content that is not DawnLib-native (<c>External</c>).</summary>
        LevelLoaderRemoved = 2,
        /// <summary>DawnLib purchase predicate answering <c>HiddenPurchaseResult</c>.</summary>
        DawnHidden = 4,
    }

    /// <summary>
    /// #1760 D2: whether the moon catalogue leaves out a route another terminal owner hides.
    /// LethalLevelLoader hides a route with <c>ExtendedLevel.IsRouteHidden</c>, or removes it with
    /// <c>IsRouteRemoved</c> (only for its own content: LLL sets that flag on every DawnLib-native
    /// <c>External</c> moon to hand routing to DawnLib, not to hide it); DawnLib hides one when its
    /// purchase predicate answers <c>HiddenPurchaseResult</c>. Locked routes (LLL
    /// <c>IsRouteLocked</c>, DawnLib <c>FailedPurchaseResult</c>) stay listed: the route attempt
    /// shows the owner's denial.
    ///
    /// <para>#1760 W14-A: LLL's <c>IsRouteHidden</c> alone is not proof the moon is hidden in vanilla.
    /// LethalLevelLoader flags every vanilla level whose planet name is absent from the vanilla
    /// <c>moons</c> text, and vanilla names the Company <c>The Company building</c>, so it flags
    /// Gordion although vanilla routes there. <see cref="IsDropped"/> therefore keeps a route
    /// whose only hider is <c>IsRouteHidden</c> and whose level Core's <c>SpecialMoonRule</c> calls
    /// special. DawnLib's purchase predicate and LLL's removal of non-External content are live
    /// owner decisions, so they still drop a special moon (a non-spawning story moon such as
    /// <c>End</c> that DawnLib hides). A hidden non-special moon is always dropped.</para>
    ///
    /// <para>Unlike Contracted's contract list, which must never name a concealed moon, this fails
    /// open: without LLL, for a level LLL does not know, with a member that no longer binds, or
    /// when either owner throws, the route stays listed, and the reason is logged once.</para>
    /// </summary>
    internal static class MoonRouteVisibility
    {
        /// <summary>Test seam: when set, answers in place of LethalLevelLoader and DawnLib.</summary>
        internal static Func<SelectableLevel, RouteHiders> IsHiddenOverrideForTests { get; set; }

        private enum LevelLoaderBinding { Unresolved, Absent, Ready, Broken }

        private static LevelLoaderBinding _lll;
        // LevelManager.GetExtendedLevel and, over its ExtendedLevel, the RouteHiders bits of
        // IsRouteHidden and IsRouteRemoved && ContentType != External: both built once when
        // binding, so a read neither boxes the flags nor allocates an argument array.
        private static Func<SelectableLevel, object> _getExtendedLevel;
        private static Func<object, int> _routeFlags;
        private static bool _dawnUnavailable;
        private static readonly HashSet<string> LoggedReasons = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Every owner that hides <paramref name="level"/>'s route, both consulted (no short-circuit)
        /// so a log can name them all; <see cref="RouteHiders.None"/> for null.
        /// </summary>
        internal static RouteHiders GetHiders(SelectableLevel level)
        {
            if (level == null)
                return RouteHiders.None;

            Func<SelectableLevel, RouteHiders> overrideForTests = IsHiddenOverrideForTests;
            if (overrideForTests != null)
                return overrideForTests(level);

            return HiddenByLethalLevelLoader(level) | HiddenByDawnLib(level);
        }

        /// <summary>
        /// True when the catalogue leaves <paramref name="level"/>'s route out: an owner hides it,
        /// unless LLL <c>IsRouteHidden</c> is the only hider and Core's <c>SpecialMoonRule</c> calls
        /// the moon special (<paramref name="routeNoun"/> is the resolved vanilla route noun word).
        /// <paramref name="hiders"/> is the owners' answer either way, so a caller can report a
        /// special route that stays listed. The special rule is only evaluated for that sole case.
        /// </summary>
        internal static bool IsDropped(SelectableLevel level, string routeNoun, out RouteHiders hiders)
        {
            hiders = GetHiders(level);
            if (hiders == RouteHiders.None)
                return false;

            // LLL marks every vanilla level missing from vanilla's moons text hidden, and vanilla lists
            // Gordion as "The Company building", so that flag alone is not a decision to hide a special
            // moon. DawnLib's predicate and LLL removal are live decisions and still hide one.
            if (hiders != RouteHiders.LevelLoaderHidden)
                return true;

            return !Y4NGZCompany.Core.SpecialMoonRule.IsSpecial(level, routeNoun);
        }

        /// <summary>The owners as <c>LethalLevelLoader IsRouteHidden and DawnLib HiddenPurchaseResult</c>; empty for None.</summary>
        internal static string DescribeHiders(RouteHiders hiders)
        {
            var owners = new List<string>(3);
            if ((hiders & RouteHiders.LevelLoaderHidden) != 0)
                owners.Add("LethalLevelLoader IsRouteHidden");
            if ((hiders & RouteHiders.LevelLoaderRemoved) != 0)
                owners.Add("LethalLevelLoader IsRouteRemoved");
            if ((hiders & RouteHiders.DawnHidden) != 0)
                owners.Add("DawnLib HiddenPurchaseResult");
            return string.Join(" and ", owners);
        }

        // LLL 1.7.12: LevelManager.GetExtendedLevel(SelectableLevel), ExtendedLevel.IsRouteHidden /
        // IsRouteRemoved and ExtendedContent.ContentType. By reflection: Ship Systems has no LLL reference.
        private static RouteHiders HiddenByLethalLevelLoader(SelectableLevel level)
        {
            if (BindLethalLevelLoader() != LevelLoaderBinding.Ready)
                return RouteHiders.None;

            try
            {
                object extended = _getExtendedLevel(level);
                if (extended == null)
                {
                    if (IsFirstReport("lll-unregistered"))
                        Report($"[Moons] LethalLevelLoader has no ExtendedLevel for {level.PlanetName}; its route flags are not consulted for such moons, which stay listed.");
                    return RouteHiders.None;
                }

                return (RouteHiders)_routeFlags(extended);
            }
            catch (Exception e)
            {
                if (IsFirstReport("lll-read"))
                    Report($"[Moons] LethalLevelLoader route visibility unreadable for {level.PlanetName}; the route stays listed: {e.GetBaseException().Message}");
                return RouteHiders.None;
            }
        }

        private static LevelLoaderBinding BindLethalLevelLoader()
        {
            if (_lll != LevelLoaderBinding.Unresolved)
                return _lll;

            try
            {
                Type manager = null;
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    manager = assembly.GetType("LethalLevelLoader.LevelManager", throwOnError: false);
                    if (manager != null)
                        break;
                }

                if (manager == null)
                {
                    if (IsFirstReport("lll-absent"))
                        Report("[Moons] LethalLevelLoader is not loaded; no route is hidden by LLL route flags.");
                    return _lll = LevelLoaderBinding.Absent;
                }

                MethodInfo getExtendedLevel = manager.GetMethod("GetExtendedLevel", BindingFlags.Public | BindingFlags.Static,
                    binder: null, types: new[] { typeof(SelectableLevel) }, modifiers: null);
                Type extended = getExtendedLevel?.ReturnType;
                PropertyInfo routeHidden = BoolProperty(extended, "IsRouteHidden");
                PropertyInfo routeRemoved = BoolProperty(extended, "IsRouteRemoved");
                PropertyInfo contentType = extended?.GetProperty("ContentType", BindingFlags.Public | BindingFlags.Instance);
                Type contentEnum = contentType?.PropertyType;
                if (routeHidden != null && routeRemoved != null && contentType != null && contentType.CanRead
                    && contentEnum.IsEnum && Enum.IsDefined(contentEnum, "External"))
                {
                    // A value-type ExtendedLevel cannot bind to an object return: CreateDelegate throws
                    // and the binding is Broken below, like any other member that no longer matches.
                    _getExtendedLevel = (Func<SelectableLevel, object>)Delegate.CreateDelegate(
                        typeof(Func<SelectableLevel, object>), getExtendedLevel);
                    _routeFlags = CompileRouteFlags(extended, routeHidden, routeRemoved, contentType,
                        Enum.Parse(contentEnum, "External"));
                    return _lll = LevelLoaderBinding.Ready;
                }
            }
            catch (Exception e)
            {
                if (IsFirstReport("lll-bind"))
                    Report($"[Moons] LethalLevelLoader route visibility binding failed; no route is hidden by LLL route flags: {e.GetBaseException().Message}");
                return _lll = LevelLoaderBinding.Broken;
            }

            if (IsFirstReport("lll-broken"))
                Report("[Moons] LethalLevelLoader route visibility (LevelManager.GetExtendedLevel, ExtendedLevel.IsRouteHidden/IsRouteRemoved, ContentType.External) not found; no route is hidden by LLL route flags.");
            return _lll = LevelLoaderBinding.Broken;
        }

        // instance => ((ExtendedLevel)instance).IsRouteHidden ? LevelLoaderHidden : 0
        //     | (((ExtendedLevel)instance).IsRouteRemoved && (underlying)((ExtendedLevel)instance).ContentType != (underlying)External
        //         ? LevelLoaderRemoved : 0)
        // The enum is compared as its underlying integer, so no ContentType value is boxed, and the
        // answer is the RouteHiders bits as an int, so no result is boxed either. Both flags are
        // read (no short-circuit) so the log names every LLL owner that fired.
        private static Func<object, int> CompileRouteFlags(
            Type extendedType, PropertyInfo routeHidden, PropertyInfo routeRemoved, PropertyInfo contentType, object external)
        {
            ParameterExpression instance = Expression.Parameter(typeof(object), "extendedLevel");
            Expression level = Expression.Convert(instance, extendedType);
            Type underlying = Enum.GetUnderlyingType(contentType.PropertyType);
            Expression notExternal = Expression.NotEqual(
                Expression.Convert(Expression.Property(level, contentType), underlying),
                Expression.Constant(Convert.ChangeType(external, underlying), underlying));
            Expression hidden = Expression.Condition(
                Expression.Property(level, routeHidden),
                Expression.Constant((int)RouteHiders.LevelLoaderHidden),
                Expression.Constant(0));
            Expression removed = Expression.Condition(
                Expression.AndAlso(Expression.Property(level, routeRemoved), notExternal),
                Expression.Constant((int)RouteHiders.LevelLoaderRemoved),
                Expression.Constant(0));
            return Expression.Lambda<Func<object, int>>(Expression.Or(hidden, removed), instance).Compile();
        }

        private static PropertyInfo BoolProperty(Type type, string name)
        {
            PropertyInfo property = type?.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            return property != null && property.PropertyType == typeof(bool) && property.CanRead ? property : null;
        }

        private static RouteHiders HiddenByDawnLib(SelectableLevel level)
        {
            if (_dawnUnavailable)
                return RouteHiders.None;

            try
            {
                return IsHiddenPurchase(level) ? RouteHiders.DawnHidden : RouteHiders.None;
            }
            catch (Exception e) when (e is TypeLoadException || e is System.IO.FileNotFoundException)
            {
                _dawnUnavailable = true;
                if (IsFirstReport("dawn-absent"))
                    Report($"[Moons] DawnLib unavailable; no route is hidden by a DawnLib purchase predicate: {e.Message}");
                return RouteHiders.None;
            }
            catch (Exception e)
            {
                if (IsFirstReport("dawn-read"))
                    Report($"[Moons] DawnLib purchase predicate unreadable for {level.PlanetName}; the route stays listed: {e.GetBaseException().Message}");
                return RouteHiders.None;
            }
        }

        // DawnLib 0.9.25: GetDawnInfo(), DawnPurchaseInfo.PurchasePredicate.CanPurchase(). NoInlining
        // keeps the typed Dawn.* references out of IsHiddenByDawnLib's JIT scope, so a missing
        // DawnLib assembly lands in its catch (FuelRuntimeUtility.RegisterDawnItemCore's pattern).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsHiddenPurchase(SelectableLevel level)
        {
            ITerminalPurchasePredicate predicate = level.GetDawnInfo()?.DawnPurchaseInfo?.PurchasePredicate;
            return predicate != null && predicate.CanPurchase() is TerminalPurchaseResult.HiddenPurchaseResult;
        }

        // Checked before a message is composed, so a suppressed repeat builds no string.
        private static bool IsFirstReport(string reason) => LoggedReasons.Add(reason);

        private static void Report(string message) => TerminalBootstrap.Log?.LogInfo(message);
    }
}
