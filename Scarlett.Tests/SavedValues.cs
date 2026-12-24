using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Scarlett.Tests
{
    /// <summary>
    /// Fills a saved class by reflection and compares two of them, naming each value that differs by its path
    /// ("GameGyro[game-1].Sensitivity"), so a property added later is covered without a test of its own.
    /// </summary>
    internal static class SavedValues
    {
        /// <summary>The properties that are to be in the file: every one that can be set and isn't left out with JsonIgnore.</summary>
        private static IEnumerable<PropertyInfo> Saved(Type type) =>
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.SetMethod?.IsPublic == true && !IsLeftOut(p));

        private static bool IsLeftOut(PropertyInfo p) => p.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always };

        /// <summary>
        /// The properties of a saved class, and of the classes in it, that hold something and aren't written or read back:
        /// left out with JsonIgnore, or without a public setter. Ones that are only worked out from others don't count.
        /// </summary>
        public static SortedSet<string> LeftOut(Type root)
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<Type>();
            Look(root);
            return found;

            void Look(Type type)
            {
                type = Nullable.GetUnderlyingType(type) ?? type;
                foreach (var part in type.GetGenericArguments()) Look(part);
                if (!IsClassOfOurs(type) || !seen.Add(type)) return;
                foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (p.SetMethod != null && (!p.SetMethod.IsPublic || IsLeftOut(p))) found.Add($"{type.Name}.{p.Name}");
                    else if (p.SetMethod != null) Look(p.PropertyType);
                }
            }
        }

        private static bool IsClassOfOurs(Type type) => type.IsClass && type.Namespace?.StartsWith("Scarlett", StringComparison.Ordinal) == true;

        /// <summary>A new object with every saved value different from what a new one has, at every depth.</summary>
        public static T Changed<T>() where T : new() => (T)Changed(typeof(T), new T(), "root", 0)!;

        private static object Changed(Type type, object? now, string name, int n)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(string)) return $"{name} {n + 1}";
            if (type == typeof(bool)) return now is not true;
            if (type.IsEnum)
            {
                var others = Enum.GetValues(type).Cast<object>().Where(v => !v.Equals(now ?? Enum.ToObject(type, 0))).ToList();
                return others[n % others.Count];
            }
            if (type == typeof(DateTime)) return new DateTime(2026, 12, 3, 4, 5, 6, DateTimeKind.Utc).AddDays(n);
            if (type == typeof(DateTimeOffset)) return new DateTimeOffset(2026, 12, 3, 4, 5, 6, TimeSpan.FromHours(2)).AddDays(n);
            if (type == typeof(DateOnly)) return new DateOnly(2026, 12, 3).AddDays(n);
            if (type == typeof(Guid)) return new Guid(n + 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
            if (type.IsPrimitive || type == typeof(decimal)) return Convert.ChangeType(Convert.ToDouble(now ?? 0) + 7 + n, type);
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                var list = (IList)Activator.CreateInstance(type)!;
                for (int i = 0; i < 2; i++) list.Add(Changed(type.GetGenericArguments()[0], null, name, i));
                return list;
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                var map = (IDictionary)Activator.CreateInstance(type)!;
                for (int i = 0; i < 2; i++)
                    map.Add(Changed(type.GetGenericArguments()[0], null, "game", i), Changed(type.GetGenericArguments()[1], null, name, i));
                return map;
            }
            if (IsClassOfOurs(type)) return Fill(type, (p, was) => Changed(p.PropertyType, was, p.Name, n));
            throw new NotSupportedException($"{name} is a {type}: teach SavedValues.Changed to make one, so that saving it is tested.");
        }

        /// <summary>A new object with every saved value off: false, 0, no text, nothing in the lists, null wherever null may be saved.</summary>
        public static T Off<T>() where T : new() => (T)Off(typeof(T));

        private static object Off(Type type)
        {
            var nullability = new NullabilityInfoContext();
            return Fill(type, (p, _) =>
            {
                if (nullability.Create(p).WriteState == NullabilityState.Nullable) return null;
                if (p.PropertyType == typeof(string)) return "";
                return IsClassOfOurs(p.PropertyType) ? Off(p.PropertyType) : Activator.CreateInstance(p.PropertyType);
            });
        }

        private static object Fill(Type type, Func<PropertyInfo, object?, object?> value)
        {
            var o = Activator.CreateInstance(type)!;
            foreach (var p in Saved(type)) p.SetValue(o, value(p, p.GetValue(o)));
            return o;
        }

        /// <summary>One line for each saved value that isn't the same in both.</summary>
        public static List<string> Differences(object? saved, object? read)
        {
            var found = new List<string>();
            Compare(saved, read, "");
            return found;

            void Compare(object? a, object? b, string path)
            {
                if (a == null || b == null)
                {
                    if (a != b) Add(path, a, b);
                }
                else if (a is IDictionary mapA && b is IDictionary mapB)
                {
                    if (mapA.Count != mapB.Count) Add(path, $"{mapA.Count} entries", $"{mapB.Count}");
                    foreach (var key in mapA.Keys) Compare(mapA[key], mapB.Contains(key) ? mapB[key] : null, $"{path}[{key}]");
                }
                else if (a is IList listA && b is IList listB)
                {
                    if (listA.Count != listB.Count) Add(path, $"{listA.Count} entries", $"{listB.Count}");
                    for (int i = 0; i < Math.Min(listA.Count, listB.Count); i++) Compare(listA[i], listB[i], $"{path}[{i}]");
                }
                else if (IsClassOfOurs(a.GetType()))
                {
                    foreach (var p in Saved(a.GetType())) Compare(p.GetValue(a), p.GetValue(b), path.Length == 0 ? p.Name : $"{path}.{p.Name}");
                }
                else if (!a.Equals(b) || (a is DateTime timeA && b is DateTime timeB && timeA.Kind != timeB.Kind)) Add(path, a, b);
            }

            void Add(string path, object? a, object? b) => found.Add($"{path}: saved {a ?? "null"}, read back {b ?? "null"}");
        }
    }
}
