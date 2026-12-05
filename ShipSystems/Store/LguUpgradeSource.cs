using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace Y4NGZCompany.ShipSystems.Store
{
    internal readonly struct LguUpgradeRow
    {
        internal readonly string Name;
        internal readonly int Level;
        internal readonly int MaxLevel;
        internal readonly int NextPrice;
        internal readonly bool Maxed;

        internal LguUpgradeRow(string name, int level, int maxLevel, int nextPrice, bool maxed)
        {
            Name = name;
            Level = level;
            MaxLevel = maxLevel;
            NextPrice = nextPrice;
            Maxed = maxed;
        }
    }

    /// <summary>Optional LGU catalogue reader. All reflected access is bound once, without an LGU dependency.</summary>
    internal sealed class LguUpgradeSource
    {
        internal const string PluginGuid = "com.malco.lethalcompany.moreshipupgrades";
        internal const string ApiTypeName = "MoreShipUpgrades.API.UpgradeApi";
        internal const string StoreCommand = "lgu";

        private readonly Func<IEnumerable> _getNodes;
        private readonly Func<object, string> _name;
        private readonly Func<object, int[]> _prices;
        private readonly Func<object, int> _unlockPrice;
        private readonly Func<object, bool> _unlocked;
        private readonly Func<object, int> _maxUpgrade;
        private readonly Func<object, int> _currentUpgrade;
        private readonly Func<object, bool> _visible;
        private readonly Func<object, int> _currentPrice;

        private LguUpgradeSource(MethodInfo getNodes, Type nodeType, MethodInfo currentPrice)
        {
            _getNodes = Expression.Lambda<Func<IEnumerable>>(
                Expression.Convert(Expression.Call(getNodes), typeof(IEnumerable))).Compile();
            _name = BindGetter<string>(nodeType, "Name");
            _prices = BindGetter<int[]>(nodeType, "Prices");
            _unlockPrice = BindGetter<int>(nodeType, "UnlockPrice");
            _unlocked = BindGetter<bool>(nodeType, "Unlocked");
            _maxUpgrade = BindGetter<int>(nodeType, "MaxUpgrade");
            _currentUpgrade = BindGetter<int>(nodeType, "CurrentUpgrade");
            _visible = BindGetter<bool>(nodeType, "Visible");
            var node = Expression.Parameter(typeof(object), "node");
            _currentPrice = Expression.Lambda<Func<object, int>>(
                Expression.Call(Expression.Convert(node, nodeType), currentPrice), node).Compile();
        }

        /// <summary>
        /// Binds LGU's catalogue API, or returns null with <paramref name="reason"/> naming the
        /// type, method or exception that stopped it. <paramref name="reason"/> is null on success.
        /// </summary>
        internal static LguUpgradeSource TryBind(Func<string, Type> resolveType, out string reason)
        {
            reason = null;
            try
            {
                Type apiType = resolveType?.Invoke(ApiTypeName);
                if (apiType == null)
                {
                    reason = ApiTypeName + " (type)";
                    return null;
                }

                MethodInfo getNodes = apiType.GetMethod("GetUpgradeNodes", BindingFlags.Public | BindingFlags.Static,
                    null, Type.EmptyTypes, null);
                if (getNodes == null)
                {
                    reason = ApiTypeName + ".GetUpgradeNodes() (public static method without parameters)";
                    return null;
                }
                if (getNodes.ContainsGenericParameters
                    || !typeof(IEnumerable).IsAssignableFrom(getNodes.ReturnType) || !getNodes.ReturnType.IsGenericType)
                {
                    reason = ApiTypeName + ".GetUpgradeNodes() return type " + getNodes.ReturnType.FullName
                        + " (expected a generic IEnumerable)";
                    return null;
                }

                Type[] arguments = getNodes.ReturnType.GetGenericArguments();
                if (arguments.Length != 1)
                {
                    reason = ApiTypeName + ".GetUpgradeNodes() return type " + getNodes.ReturnType.FullName
                        + " (expected one type argument)";
                    return null;
                }

                Type nodeType = arguments[0];
                MethodInfo currentPrice = nodeType.GetMethod("GetCurrentPrice", BindingFlags.Public | BindingFlags.Instance,
                    null, Type.EmptyTypes, null);
                if (currentPrice == null)
                {
                    reason = nodeType.FullName + ".GetCurrentPrice() (public instance method without parameters)";
                    return null;
                }
                if (currentPrice.ReturnType != typeof(int) || currentPrice.ContainsGenericParameters)
                {
                    reason = nodeType.FullName + ".GetCurrentPrice() return type " + currentPrice.ReturnType.FullName
                        + " (expected int)";
                    return null;
                }

                return new LguUpgradeSource(getNodes, nodeType, currentPrice);
            }
            catch (Exception ex)
            {
                // Optional API shape changes must not prevent the vanilla catalogue from opening.
                reason = ex.GetType().Name + ": " + ex.Message;
                return null;
            }
        }

        /// <summary>
        /// Reads the live catalogue into <paramref name="into"/>. A failed read leaves the list empty
        /// and names the exception in <paramref name="failure"/>, which is null otherwise.
        /// </summary>
        internal void Read(List<LguUpgradeRow> into, out string failure)
        {
            failure = null;
            into.Clear();
            try
            {
                IEnumerable nodes = _getNodes();
                if (nodes is IList list)
                {
                    for (int i = 0; i < list.Count; i++)
                        ReadNode(list[i], into);
                }
                else if (nodes != null)
                {
                    foreach (object node in nodes)
                        ReadNode(node, into);
                }
            }
            catch (Exception ex)
            {
                // Do not leave a partial catalogue if LGU is unavailable or changes during this read.
                into.Clear();
                failure = ex.GetType().Name + ": " + ex.Message;
            }
        }

        private void ReadNode(object node, List<LguUpgradeRow> into)
        {
            if (node == null || !_visible(node))
                return;
            int[] prices = _prices(node);
            if (_unlockPrice(node) <= 0 && (prices == null || prices.Length == 0))
                return;

            bool unlocked = _unlocked(node);
            int currentUpgrade = _currentUpgrade(node);
            int maxUpgrade = _maxUpgrade(node);
            int level = unlocked ? Math.Min(Math.Max(currentUpgrade, 0), maxUpgrade) + 1 : 0;
            bool maxed = unlocked && currentUpgrade >= maxUpgrade;
            into.Add(new LguUpgradeRow(_name(node), level, maxUpgrade + 1, maxed ? 0 : _currentPrice(node), maxed));
        }

        private static Func<object, T> BindGetter<T>(Type nodeType, string name)
        {
            PropertyInfo property = nodeType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property == null || property.PropertyType != typeof(T) || property.GetGetMethod() == null
                || property.GetIndexParameters().Length != 0)
                throw new MissingMemberException(
                    nodeType.FullName + "." + name + " (public instance " + typeof(T).Name + " property with a getter)");

            var node = Expression.Parameter(typeof(object), "node");
            return Expression.Lambda<Func<object, T>>(
                Expression.Property(Expression.Convert(node, nodeType), property), node).Compile();
        }
    }
}
