using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Fuel;
using Y4NGZCompany.ShipSystems.ShipTerminal;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// #1904 S5: LethalConstellations 0.3.3 (<see cref="ConstellationsModCompat.PluginGuid"/>) read
    /// live and routed through its own code, for the custom terminal's MOONS page. No assembly
    /// reference: its types are found through the chainloader and every member is read by name.
    /// Fails closed: a member that is missing, of another type or throwing logs one warning and
    /// the bridge reports <see cref="IsAvailable"/> false from then on, so the page behaves as if
    /// the mod were absent.
    ///
    /// <para>Authority: nothing here is networked. A route is the mod's own client flow
    /// (<c>MenuStuff.TravelToNewConstellation</c>: vanilla's <c>ChangeLevelServerRpc</c>, which
    /// the host's fuel gate and Fuel Only Travel prefixes in <c>Layout/Patches.cs</c> still see);
    /// every peer moves constellation from the level change itself.</para>
    /// </summary>
    internal static class ConstellationsModBridge
    {
        private const string CollectionsTypeName = "LethalConstellations.PluginCore.Collections";
        private const string ClassMapperTypeName = "LethalConstellations.PluginCore.ClassMapper";
        private const string LevelStuffTypeName = "LethalConstellations.PluginCore.LevelStuff";
        private const string MenuStuffTypeName = "LethalConstellations.PluginCore.MenuStuff";
        private const string ConfigurationTypeName = "LethalConstellations.ConfigManager.Configuration";

        // ClassMapper's members as LethalConstellations 0.3.3 names them; the mapping reads these
        // off any object, so a fixture with the same names maps exactly like the mod's own type.
        private const string NameMember = "consName";
        private const string MoonsMember = "constelMoons";
        private const string StayHiddenMoonsMember = "stayHiddenMoons";
        private const string BuyOnceMember = "buyOnce";
        private const string DefaultMoonMember = "defaultMoon";
        private const string DefaultMoonLevelMember = "defaultMoonLevel";
        private const string SelectableLevelMember = "SelectableLevel";
        private const string LevelIdMember = "levelID";
        private const string HiddenMember = "isHidden";
        private const string LockedMember = "isLocked";
        private const string OneTimePurchaseMember = "oneTimePurchase";
        private const string CanRouteCompanyMember = "canRouteCompany";
        private const string InfoTextMember = "infoText";
        private const string ShortcutsMember = "shortcutList";

        private static readonly string[] MapperMembers =
        {
            NameMember, MoonsMember, StayHiddenMoonsMember, BuyOnceMember, DefaultMoonMember,
            DefaultMoonLevelMember, HiddenMember, LockedMember, OneTimePurchaseMember,
            CanRouteCompanyMember, InfoTextMember, ShortcutsMember,
        };

        private const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags DeclaredInstanceMembers =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static readonly IReadOnlyList<string> NoWords = Array.AsReadOnly(Array.Empty<string>());

        // Resolved once per runtime type and member name.
        private static readonly Dictionary<Type, Dictionary<string, MemberInfo>> MemberCache =
            new Dictionary<Type, Dictionary<string, MemberInfo>>();

        private static bool _bindAttempted;
        private static bool _bound;
        private static bool _pagePatched;
        private static bool _disabled;
        private static bool _warned;

        private static FieldInfo _constellationStuff;
        private static FieldInfo _displayConstellations;
        private static FieldInfo _currentConstellation;
        private static FieldInfo _constellationsWord;
        private static FieldInfo _constellationWord;
        private static FieldInfo _constellationsMenu;
        private static MemberInfo _acceptAnything;
        private static MethodInfo _getConstPrice;
        private static MethodInfo _travelToNewConstellation;
        private static MethodInfo _loadSpecial;
        private static PropertyInfo _hideUnaffordable;
        private static PropertyInfo _constellationsShortcuts;

        // GetConstPrice's argument buffer: a snapshot prices every constellation in one pass.
        private static readonly object[] PriceArguments = new object[1];
        private static readonly Func<object, int> LivePriceOf = LivePrice;
        private static readonly Func<string, bool> LockedByQuota = IsLockedByQuota;

        /// <summary>
        /// True while the mod is installed, bound and its page patch is in place, and nothing has
        /// failed since. False means: behave exactly as without LethalConstellations.
        /// </summary>
        internal static bool IsAvailable => _pagePatched && !_disabled;

        /// <summary>
        /// True only inside our own <see cref="RouteThrough"/> call: the mod's
        /// <c>MenuStuff.LoadSpecial</c> is skipped, so its own terminal page never loads over ours.
        /// </summary>
        internal static bool SuppressingModPage { get; private set; }

        /// <summary>
        /// Patches the mod's <c>MenuStuff.LoadSpecial(string)</c> with <see cref="LoadSpecialPrefix"/>.
        /// Called once from <c>ShipSystemsBootstrap.Initialize</c>; the soft dependency in
        /// <c>ShipSystemsPlugin</c> chainloads the mod first. A no-op without the mod; a failure
        /// warns once and leaves the bridge unavailable. Never throws.
        /// </summary>
        internal static void InstallPagePatch(Harmony harmony)
        {
            if (_pagePatched || _disabled || harmony == null || !ConstellationsModCompat.Installed)
                return;

            if (!Bind())
                return;

            try
            {
                MethodInfo prefix = typeof(ConstellationsModBridge).GetMethod(nameof(LoadSpecialPrefix), StaticMembers);
                harmony.Patch(_loadSpecial, prefix: new HarmonyMethod(prefix));
                _pagePatched = true;
                ShipSystemsBootstrap.Log?.LogInfo(
                    "[ShipSystems.Constellations] LethalConstellations bound; the custom terminal reads and routes its constellations.");
            }
            catch (Exception e)
            {
                Disable("its terminal page could not be patched", e);
            }
        }

        /// <summary>Harmony prefix on <c>MenuStuff.LoadSpecial</c>: skips it only during our own route.</summary>
        internal static bool LoadSpecialPrefix()
        {
            return !SuppressingModPage;
        }

        /// <summary>
        /// The mod's constellations as they stand now, in its order, with the price it would charge
        /// and our quota lock folded in. False when the bridge is unavailable or the read failed.
        /// </summary>
        internal static bool TryReadSnapshot(out LiveSnapshot snapshot)
        {
            snapshot = null;
            if (!IsAvailable)
                return false;

            try
            {
                string current = (string)_currentConstellation.GetValue(null) ?? string.Empty;
                var hide = (ConfigEntry<bool>)_hideUnaffordable.GetValue(null);
                List<LiveConstellation> constellations = Map(
                    (IEnumerable)_constellationStuff.GetValue(null),
                    current,
                    LivePriceOf,
                    LockedByQuota);
                snapshot = new LiveSnapshot(
                    constellations.AsReadOnly(),
                    current,
                    hide != null && hide.Value,
                    (string)_constellationWord.GetValue(null) ?? string.Empty);
                return true;
            }
            catch (Exception e)
            {
                Disable("its constellations could not be read", e);
                snapshot = null;
                return false;
            }
        }

        /// <summary>
        /// Maps the mod's <c>ClassMapper</c> objects, read by member name, keeping their order.
        /// <paramref name="priceOf"/> is the price the mod charges (<c>LevelStuff.GetConstPrice</c>);
        /// <paramref name="lockedByUs"/> answers our own quota lock by constellation name. At most
        /// one entry is current: the first whose name matches <paramref name="current"/>, ignoring
        /// case. A missing member or one of another type throws.
        /// </summary>
        internal static List<LiveConstellation> Map(
            IEnumerable mappers, string current, Func<object, int> priceOf, Func<string, bool> lockedByUs)
        {
            if (priceOf == null)
                throw new ArgumentNullException(nameof(priceOf));
            if (lockedByUs == null)
                throw new ArgumentNullException(nameof(lockedByUs));

            var result = new List<LiveConstellation>();
            if (mappers == null)
                return result;

            string currentName = (current ?? string.Empty).Trim();
            bool currentTaken = false;
            foreach (object mapper in mappers)
            {
                if (mapper == null)
                    continue;

                string name = ReadString(mapper, NameMember).Trim();
                bool isCurrent = !currentTaken && currentName.Length > 0
                    && string.Equals(name, currentName, StringComparison.OrdinalIgnoreCase);
                currentTaken |= isCurrent;

                result.Add(new LiveConstellation(
                    name,
                    ReadWords(mapper, MoonsMember, lowerCase: false),
                    ReadWords(mapper, StayHiddenMoonsMember, lowerCase: false),
                    priceOf(mapper),
                    ReadBool(mapper, HiddenMember),
                    ReadBool(mapper, LockedMember) || lockedByUs(name),
                    ReadString(mapper, DefaultMoonMember).Trim(),
                    ReadDefaultLevelId(mapper),
                    isCurrent,
                    ReadBool(mapper, CanRouteCompanyMember),
                    ReadBool(mapper, BuyOnceMember),
                    ReadBool(mapper, OneTimePurchaseMember),
                    ReadString(mapper, InfoTextMember),
                    ReadWords(mapper, ShortcutsMember, lowerCase: true)));
            }

            return result;
        }

        /// <summary>
        /// The constellations the mod's own menu would offer, in its order: not hidden and with a
        /// default moon to route to (one without moons cannot be routed; the mod would throw).
        /// With the mod's HideUnaffordableConstellations on, also those the crew can afford at
        /// the price they would pay (none while Fuel Only Travel is on), and always the current one.
        /// </summary>
        internal static List<LiveConstellation> Listed(
            IReadOnlyList<LiveConstellation> constellations, bool hideUnaffordable, int credits, bool fuelOnlyTravelActive)
        {
            var listed = new List<LiveConstellation>();
            if (constellations == null)
                return listed;

            for (int i = 0; i < constellations.Count; i++)
            {
                LiveConstellation constellation = constellations[i];
                if (constellation == null || constellation.IsHidden || constellation.DefaultLevelId < 0)
                    continue;

                if (hideUnaffordable && !constellation.IsCurrent
                    && EffectivePrice(constellation.Price, fuelOnlyTravelActive) > credits)
                    continue;

                listed.Add(constellation);
            }

            return listed;
        }

        /// <summary>The credits a constellation route costs the crew: none while Fuel Only Travel is on.</summary>
        internal static int EffectivePrice(int price, bool fuelOnlyTravelActive)
        {
            return FuelOnlyTravelPolicy.EffectiveRouteCredits(price, fuelOnlyTravelActive);
        }

        /// <summary><see cref="EffectivePrice(int, bool)"/> under this game's Fuel Only Travel.</summary>
        internal static int EffectivePrice(LiveConstellation constellation)
        {
            return constellation == null
                ? 0
                : EffectivePrice(constellation.Price, ShipSystemsController.IsFuelOnlyTravelActive());
        }

        /// <summary>
        /// Routes to the named constellation through the mod's own <c>TravelToNewConstellation</c>,
        /// with its terminal page suppressed. Refusals (credits, travel, phase, locks, fuel) are the
        /// caller's; this only refuses a name the mod does not have or a constellation without a
        /// moon. Any failure inside the mod warns once and leaves the bridge unavailable.
        /// </summary>
        internal static bool TryRouteConstellation(string name, out string failureText)
        {
            if (!IsAvailable)
            {
                failureText = "Constellation routing is unavailable.";
                return false;
            }

            try
            {
                return RouteThrough(
                    (IList)_constellationStuff.GetValue(null),
                    name,
                    LivePriceOf,
                    SetDisplayConstellations,
                    TravelToNewConstellation,
                    ReadAcceptAnything,
                    WriteAcceptAnything,
                    out failureText);
            }
            catch (Exception e)
            {
                Disable("routing to " + name + " failed", e);
                failureText = "Constellation routing failed.";
                return false;
            }
        }

        /// <summary>
        /// The route seam. Finds <paramref name="name"/> in <paramref name="constellations"/> (the
        /// mod's <c>ConstellationStuff</c>), hands that list to the mod as its
        /// <c>DisplayConstellations</c> (the list <c>TravelToNewConstellation</c> indexes, as the
        /// mod's own route shortcut does) and calls <paramref name="travel"/> with the price
        /// <paramref name="priceOf"/> gives and the target's index, while
        /// <see cref="SuppressingModPage"/> is set. The mod's menu <c>acceptAnything</c> goes back
        /// to what it was. The flag clears, and the menu state is restored, even when travel throws;
        /// the exception propagates.
        /// </summary>
        internal static bool RouteThrough(
            IList constellations,
            string name,
            Func<object, int> priceOf,
            Action<IList> setDisplayList,
            Action<int, int> travel,
            Func<bool> readAcceptAnything,
            Action<bool> writeAcceptAnything,
            out string failureText)
        {
            string wanted = (name ?? string.Empty).Trim();
            int index = -1;
            if (constellations != null && wanted.Length > 0)
            {
                for (int i = 0; i < constellations.Count; i++)
                {
                    object candidate = constellations[i];
                    if (candidate != null
                        && string.Equals(ReadString(candidate, NameMember).Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        break;
                    }
                }
            }

            if (index < 0)
            {
                failureText = "Unable to find constellation " + wanted + ".";
                return false;
            }

            object target = constellations[index];
            if (ReadDefaultLevelId(target) < 0)
            {
                failureText = "Unable to travel to " + wanted + ": it has no moon to route to.";
                return false;
            }

            int price = priceOf(target);
            bool acceptAnything = readAcceptAnything();
            SuppressingModPage = true;
            try
            {
                setDisplayList(constellations);
                travel(price, index);
            }
            finally
            {
                SuppressingModPage = false;
                writeAcceptAnything(acceptAnything);
            }

            failureText = null;
            return true;
        }

        /// <summary>
        /// Gives <see cref="TerminalKeywordClassifier"/> the mod's command words (its constellations
        /// command, the configured shortcuts and every constellation's route shortcuts), so a typed
        /// one opens our MOONS page while our terminal is on. Called on every catalogue build, as
        /// the mod rebuilds its keywords per lobby. Without the bridge the hook is emptied.
        /// </summary>
        internal static void PublishCommandWords()
        {
            if (!IsAvailable)
            {
                TerminalKeywordClassifier.SetMoonsPageAliases(null);
                return;
            }

            try
            {
                var shortcuts = (ConfigEntry<string>)_constellationsShortcuts.GetValue(null);
                TerminalKeywordClassifier.SetMoonsPageAliases(CommandWords(
                    (string)_constellationsWord.GetValue(null),
                    shortcuts != null ? shortcuts.Value : null,
                    (IEnumerable)_constellationStuff.GetValue(null)));
            }
            catch (Exception e)
            {
                Disable("its command words could not be read", e);
                TerminalKeywordClassifier.SetMoonsPageAliases(null);
            }
        }

        /// <summary>
        /// The mod's command words, lowercase, trimmed, non-empty and distinct: its constellations
        /// command, each comma-separated entry of its shortcut setting and each constellation's
        /// <c>shortcutList</c> entry.
        /// </summary>
        internal static List<string> CommandWords(string constellationsWord, string shortcutsSetting, IEnumerable mappers)
        {
            var words = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            AddWord(constellationsWord, words, seen);
            if (!string.IsNullOrEmpty(shortcutsSetting))
            {
                string[] entries = shortcutsSetting.Split(',');
                for (int i = 0; i < entries.Length; i++)
                    AddWord(entries[i], words, seen);
            }

            if (mappers != null)
            {
                foreach (object mapper in mappers)
                {
                    if (mapper == null)
                        continue;

                    IReadOnlyList<string> shortcuts = ReadWords(mapper, ShortcutsMember, lowerCase: true);
                    for (int i = 0; i < shortcuts.Count; i++)
                        AddWord(shortcuts[i], words, seen);
                }
            }

            return words;
        }

        private static void AddWord(string word, List<string> words, HashSet<string> seen)
        {
            if (string.IsNullOrWhiteSpace(word))
                return;

            string clean = word.Trim().ToLowerInvariant();
            if (seen.Add(clean))
                words.Add(clean);
        }

        private static bool Bind()
        {
            if (_bindAttempted)
                return _bound;

            _bindAttempted = true;
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(ConstellationsModCompat.PluginGuid, out PluginInfo plugin)
                    || plugin == null || plugin.Instance == null)
                    throw new InvalidOperationException("the plugin is listed but not loaded");

                Assembly assembly = plugin.Instance.GetType().Assembly;
                Type collections = assembly.GetType(CollectionsTypeName, throwOnError: true);
                Type classMapper = assembly.GetType(ClassMapperTypeName, throwOnError: true);
                Type levelStuff = assembly.GetType(LevelStuffTypeName, throwOnError: true);
                Type menuStuff = assembly.GetType(MenuStuffTypeName, throwOnError: true);
                Type configuration = assembly.GetType(ConfigurationTypeName, throwOnError: true);

                _constellationStuff = StaticField(collections, "ConstellationStuff");
                _displayConstellations = StaticField(collections, "DisplayConstellations");
                if (!typeof(IList).IsAssignableFrom(_constellationStuff.FieldType)
                    || !_displayConstellations.FieldType.IsAssignableFrom(_constellationStuff.FieldType))
                    throw new InvalidCastException("ConstellationStuff/DisplayConstellations are not the same list type");

                _currentConstellation = StaticField(collections, "CurrentConstellation", typeof(string));
                _constellationsWord = StaticField(collections, "ConstellationsWord", typeof(string));
                _constellationWord = StaticField(collections, "ConstellationWord", typeof(string));
                _getConstPrice = StaticMethod(levelStuff, "GetConstPrice", new[] { classMapper }, typeof(int));
                _travelToNewConstellation = StaticMethod(menuStuff, "TravelToNewConstellation",
                    new[] { typeof(int), typeof(int) }, typeof(void));
                _loadSpecial = StaticMethod(menuStuff, "LoadSpecial", new[] { typeof(string) }, typeof(void));
                _constellationsMenu = StaticField(menuStuff, "ConstellationsMenu");
                _acceptAnything = ResolveMember(_constellationsMenu.FieldType, "acceptAnything");
                if (MemberType(_acceptAnything) != typeof(bool)
                    || (_acceptAnything is PropertyInfo property && !property.CanWrite))
                    throw new MissingMemberException(_constellationsMenu.FieldType.FullName, "acceptAnything (bool)");

                _hideUnaffordable = StaticProperty(configuration, "HideUnaffordableConstellations", typeof(ConfigEntry<bool>));
                _constellationsShortcuts = StaticProperty(configuration, "ConstellationsShortcuts", typeof(ConfigEntry<string>));

                // Every member the mapping reads, down to the default moon's level id.
                for (int i = 0; i < MapperMembers.Length; i++)
                    ResolveMember(classMapper, MapperMembers[i]);
                Type extendedLevel = MemberType(ResolveMember(classMapper, DefaultMoonLevelMember));
                Type selectableLevel = MemberType(ResolveMember(extendedLevel, SelectableLevelMember));
                if (MemberType(ResolveMember(selectableLevel, LevelIdMember)) != typeof(int))
                    throw new MissingMemberException(selectableLevel.FullName, LevelIdMember + " (int)");

                _bound = true;
            }
            catch (Exception e)
            {
                Disable("its members could not be bound", e);
            }

            return _bound;
        }

        private static void Disable(string what, Exception e)
        {
            _disabled = true;
            if (_warned)
                return;

            _warned = true;
            ShipSystemsBootstrap.Log?.LogWarning(
                $"[ShipSystems.Constellations] LethalConstellations is installed but {what} ({e.GetBaseException().Message}); the terminal treats it as absent.");
        }

        private static FieldInfo StaticField(Type type, string name, Type fieldType = null)
        {
            FieldInfo field = type.GetField(name, StaticMembers);
            if (field == null || (fieldType != null && field.FieldType != fieldType))
                throw new MissingFieldException(type.FullName, name);
            return field;
        }

        private static PropertyInfo StaticProperty(Type type, string name, Type propertyType)
        {
            PropertyInfo property = type.GetProperty(name, StaticMembers);
            if (property == null || property.PropertyType != propertyType || !property.CanRead)
                throw new MissingMemberException(type.FullName, name);
            return property;
        }

        private static MethodInfo StaticMethod(Type type, string name, Type[] parameters, Type returnType)
        {
            MethodInfo method = type.GetMethod(name, StaticMembers, null, parameters, null);
            if (method == null || method.ReturnType != returnType)
                throw new MissingMethodException(type.FullName, name);
            return method;
        }

        private static int LivePrice(object mapper)
        {
            PriceArguments[0] = mapper;
            try
            {
                return (int)_getConstPrice.Invoke(null, PriceArguments);
            }
            finally
            {
                PriceArguments[0] = null;
            }
        }

        private static bool IsLockedByQuota(string name)
        {
            return !ConstellationUnlockRules.IsUnlocked(name);
        }

        private static void SetDisplayConstellations(IList constellations)
        {
            _displayConstellations.SetValue(null, constellations);
        }

        private static void TravelToNewConstellation(int price, int index)
        {
            _travelToNewConstellation.Invoke(null, new object[] { price, index });
        }

        private static bool ReadAcceptAnything()
        {
            return (bool)ReadMember(ConstellationsMenu(), _acceptAnything);
        }

        private static void WriteAcceptAnything(bool value)
        {
            object menu = ConstellationsMenu();
            if (_acceptAnything is FieldInfo field)
                field.SetValue(menu, value);
            else
                ((PropertyInfo)_acceptAnything).SetValue(menu, value, null);
        }

        private static object ConstellationsMenu()
        {
            object menu = _constellationsMenu.GetValue(null);
            if (menu == null)
                throw new InvalidOperationException("MenuStuff.ConstellationsMenu is null");
            return menu;
        }

        /// <summary>The default moon's <c>SelectableLevel.levelID</c>, or -1 when it has no level.</summary>
        private static int ReadDefaultLevelId(object mapper)
        {
            object extendedLevel = Read(mapper, DefaultMoonLevelMember);
            if (IsNull(extendedLevel))
                return -1;

            object selectableLevel = Read(extendedLevel, SelectableLevelMember);
            return IsNull(selectableLevel) ? -1 : (int)Read(selectableLevel, LevelIdMember);
        }

        // A destroyed Unity object reads as null, as the mod's own null checks do.
        private static bool IsNull(object value)
        {
            return value == null || (value is UnityEngine.Object unityObject && unityObject == null);
        }

        private static string ReadString(object target, string name)
        {
            object value = Read(target, name);
            return value == null ? string.Empty : (string)value;
        }

        private static bool ReadBool(object target, string name)
        {
            return (bool)Read(target, name);
        }

        private static IReadOnlyList<string> ReadWords(object target, string name, bool lowerCase)
        {
            object value = Read(target, name);
            if (value == null)
                return NoWords;

            var words = new List<string>();
            foreach (object item in (IEnumerable)value)
            {
                string word = ((string)item)?.Trim();
                if (string.IsNullOrEmpty(word))
                    continue;

                words.Add(lowerCase ? word.ToLowerInvariant() : word);
            }

            return words.Count == 0 ? NoWords : words.AsReadOnly();
        }

        private static object Read(object target, string name)
        {
            return ReadMember(target, ResolveMember(target.GetType(), name));
        }

        private static object ReadMember(object target, MemberInfo member)
        {
            return member is FieldInfo field
                ? field.GetValue(target)
                : ((PropertyInfo)member).GetValue(target, null);
        }

        private static Type MemberType(MemberInfo member)
        {
            return member is FieldInfo field ? field.FieldType : ((PropertyInfo)member).PropertyType;
        }

        /// <summary>An instance field, or else a readable non-indexed property, on the type or a base.</summary>
        private static MemberInfo ResolveMember(Type type, string name)
        {
            if (!MemberCache.TryGetValue(type, out Dictionary<string, MemberInfo> byName))
            {
                byName = new Dictionary<string, MemberInfo>(StringComparer.Ordinal);
                MemberCache[type] = byName;
            }

            if (byName.TryGetValue(name, out MemberInfo member))
                return member;

            for (Type declaring = type; declaring != null && member == null; declaring = declaring.BaseType)
            {
                member = declaring.GetField(name, DeclaredInstanceMembers);
                if (member != null)
                    break;

                PropertyInfo property = declaring.GetProperty(name, DeclaredInstanceMembers);
                if (property != null && property.CanRead && property.GetIndexParameters().Length == 0)
                    member = property;
            }

            if (member == null)
                throw new MissingMemberException(type.FullName, name);

            byName[name] = member;
            return member;
        }

        /// <summary>One constellation as the mod has it now. Immutable.</summary>
        internal sealed class LiveConstellation
        {
            internal LiveConstellation(
                string name,
                IReadOnlyList<string> moons,
                IReadOnlyList<string> stayHiddenMoons,
                int price,
                bool isHidden,
                bool isLocked,
                string defaultMoon,
                int defaultLevelId,
                bool isCurrent,
                bool canRouteCompany,
                bool buyOnce,
                bool oneTimePurchase,
                string infoText,
                IReadOnlyList<string> shortcuts)
            {
                Name = name ?? string.Empty;
                Moons = moons ?? NoWords;
                StayHiddenMoons = stayHiddenMoons ?? NoWords;
                ShownMoons = WithoutHidden(Moons, StayHiddenMoons);
                Price = price;
                IsHidden = isHidden;
                IsLocked = isLocked;
                DefaultMoon = defaultMoon ?? string.Empty;
                DefaultLevelId = defaultLevelId;
                IsCurrent = isCurrent;
                CanRouteCompany = canRouteCompany;
                BuyOnce = buyOnce;
                OneTimePurchase = oneTimePurchase;
                InfoText = infoText ?? string.Empty;
                Shortcuts = shortcuts ?? NoWords;
            }

            /// <summary>The mod's constellation name (<c>consName</c>).</summary>
            internal string Name { get; }

            /// <summary>Its moons, numberless planet names, in the mod's order (<c>constelMoons</c>).</summary>
            internal IReadOnlyList<string> Moons { get; }

            /// <summary>Moons the mod keeps hidden even inside this constellation (<c>stayHiddenMoons</c>).</summary>
            internal IReadOnlyList<string> StayHiddenMoons { get; }

            /// <summary>The moons the mod's own menu lists: <see cref="Moons"/> without <see cref="StayHiddenMoons"/>, which is what the tab names and counts.</summary>
            internal IReadOnlyList<string> ShownMoons { get; }

            /// <summary>The credits the mod charges to route here now (<c>LevelStuff.GetConstPrice</c>).</summary>
            internal int Price { get; }

            /// <summary>The mod hides it from its menu (<c>isHidden</c>).</summary>
            internal bool IsHidden { get; }

            /// <summary>Locked by the mod (<c>isLocked</c>) or by our own quota unlock rule.</summary>
            internal bool IsLocked { get; }

            /// <summary>The moon a route here lands on (<c>defaultMoon</c>); empty without moons.</summary>
            internal string DefaultMoon { get; }

            /// <summary>The default moon's <c>SelectableLevel.levelID</c>; -1 when it has no level.</summary>
            internal int DefaultLevelId { get; }

            /// <summary>The ship is in this constellation (the mod's <c>CurrentConstellation</c>).</summary>
            internal bool IsCurrent { get; }

            /// <summary>The Company moon is routable from here (<c>canRouteCompany</c>).</summary>
            internal bool CanRouteCompany { get; }

            /// <summary>Paid once, free afterwards (<c>buyOnce</c>).</summary>
            internal bool BuyOnce { get; }

            /// <summary>Already paid for under <see cref="BuyOnce"/> (<c>oneTimePurchase</c>).</summary>
            internal bool OneTimePurchase { get; }

            /// <summary>The mod's raw info text for it (<c>infoText</c>).</summary>
            internal string InfoText { get; }

            /// <summary>Its route shortcut words, lowercase (<c>shortcutList</c>).</summary>
            internal IReadOnlyList<string> Shortcuts { get; }

            private static IReadOnlyList<string> WithoutHidden(IReadOnlyList<string> moons, IReadOnlyList<string> hidden)
            {
                List<string> shown = null;
                for (int i = 0; i < moons.Count; i++)
                {
                    if (!hidden.Contains(moons[i], StringComparer.Ordinal))
                        shown?.Add(moons[i]);
                    else if (shown == null)
                        shown = moons.Take(i).ToList();
                }

                return shown == null ? moons : shown.AsReadOnly();
            }
        }

        /// <summary>The mod's constellations and menu settings at one moment. Immutable.</summary>
        internal sealed class LiveSnapshot
        {
            internal LiveSnapshot(
                IReadOnlyList<LiveConstellation> constellations, string currentName, bool hideUnaffordable, string constellationWord)
            {
                Constellations = constellations ?? Array.AsReadOnly(Array.Empty<LiveConstellation>());
                CurrentName = currentName ?? string.Empty;
                HideUnaffordable = hideUnaffordable;
                ConstellationWord = constellationWord ?? string.Empty;
                for (int i = 0; i < Constellations.Count; i++)
                {
                    if (Constellations[i] != null && Constellations[i].IsCurrent)
                    {
                        Current = Constellations[i];
                        break;
                    }
                }
            }

            /// <summary>Every constellation, hidden ones included, in the mod's order.</summary>
            internal IReadOnlyList<LiveConstellation> Constellations { get; }

            /// <summary>The mod's <c>CurrentConstellation</c> as it stores it.</summary>
            internal string CurrentName { get; }

            /// <summary>The current constellation, or null when the mod names none it has.</summary>
            internal LiveConstellation Current { get; }

            /// <summary>The mod's HideUnaffordableConstellations setting.</summary>
            internal bool HideUnaffordable { get; }

            /// <summary>The mod's word for one constellation (<c>Collections.ConstellationWord</c>).</summary>
            internal string ConstellationWord { get; }

            /// <summary><see cref="ConstellationsModBridge.Listed"/> over this snapshot.</summary>
            internal List<LiveConstellation> Listed(int credits, bool fuelOnlyTravelActive)
            {
                return ConstellationsModBridge.Listed(Constellations, HideUnaffordable, credits, fuelOnlyTravelActive);
            }
        }
    }
}
