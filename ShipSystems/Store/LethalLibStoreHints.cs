using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Y4NGZCompany.ShipSystems.Store
{
    /// <summary>
    /// LethalLib's <c>StoreType</c> for each unlockable it registered, read by reflection so this assembly
    /// never references LethalLib. Lookup is by object identity.
    /// </summary>
    internal sealed class LethalLibStoreHints
    {
        internal const string UnlockablesTypeName = "LethalLib.Modules.Unlockables, LethalLib";

        internal static readonly LethalLibStoreHints Empty = new LethalLibStoreHints(true, null);

        private readonly Dictionary<object, StoreModHint> _hints;

        private LethalLibStoreHints(bool readable, Dictionary<object, StoreModHint> hints)
        {
            Readable = readable;
            _hints = hints;
        }

        /// <summary>False when LethalLib is installed but its registration list could not be read.</summary>
        internal bool Readable { get; }

        internal static LethalLibStoreHints Load()
        {
            Type type;
            try
            {
                type = Type.GetType(UnlockablesTypeName, false);
            }
            catch (Exception)
            {
                return new LethalLibStoreHints(false, null);
            }

            return Load(type);
        }

        internal static LethalLibStoreHints Load(Type unlockablesType)
        {
            if (unlockablesType == null)
                return Empty;

            try
            {
                FieldInfo list = unlockablesType.GetField("registeredUnlockables",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (list == null || !(list.GetValue(null) is IEnumerable registered))
                    return new LethalLibStoreHints(false, null);

                Type declaredElementType = DeclaredElementType(list.FieldType);
                if (declaredElementType == null)
                    return new LethalLibStoreHints(false, null);

                FieldInfo declaredUnlockableField = declaredElementType.GetField("unlockable", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                FieldInfo declaredStoreTypeField = declaredElementType.GetField("StoreType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (declaredUnlockableField == null || declaredStoreTypeField == null)
                    return new LethalLibStoreHints(false, null);

                var hints = new Dictionary<object, StoreModHint>(ReferenceComparer.Instance);
                foreach (object element in registered)
                {
                    if (element == null)
                        continue;

                    object unlockable = declaredUnlockableField.GetValue(element);
                    object storeType = declaredStoreTypeField.GetValue(element);
                    if (unlockable == null || storeType == null)
                        continue;

                    string storeTypeName = storeType.ToString();
                    if (string.Equals(storeTypeName, "ShipUpgrade", StringComparison.Ordinal))
                        hints[unlockable] = StoreModHint.ShipUpgrade;
                    else if (string.Equals(storeTypeName, "Decor", StringComparison.Ordinal))
                        hints[unlockable] = StoreModHint.Decor;
                }

                return new LethalLibStoreHints(true, hints);
            }
            catch (Exception)
            {
                return new LethalLibStoreHints(false, null);
            }
        }

        internal StoreModHint Lookup(object unlockable)
        {
            if (unlockable == null || _hints == null)
                return StoreModHint.None;
            return _hints.TryGetValue(unlockable, out StoreModHint hint) ? hint : StoreModHint.None;
        }

        /// <summary>The <c>T</c> of a generic field type implementing <c>IEnumerable&lt;T&gt;</c> (e.g. <c>List&lt;T&gt;</c>); null otherwise.</summary>
        private static Type DeclaredElementType(Type fieldType)
        {
            if (!fieldType.IsGenericType)
                return null;

            foreach (Type implemented in fieldType.GetInterfaces())
            {
                if (implemented.IsGenericType && implemented.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    return implemented.GetGenericArguments()[0];
            }

            return null;
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            internal static readonly ReferenceComparer Instance = new ReferenceComparer();

            bool IEqualityComparer<object>.Equals(object x, object y) => ReferenceEquals(x, y);

            int IEqualityComparer<object>.GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
