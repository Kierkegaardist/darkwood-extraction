using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    /// <summary>A change to a copy that is thrown away must never reach the campaign, and nothing may get lost on the way.</summary>
    public class CloneTests
    {
        public static IEnumerable<object[]> Cloned()
        {
            return typeof(CampaignProfile).Assembly.GetTypes()
                .Where(t => !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null && t.GetMethod("Clone", Type.EmptyTypes) != null)
                .Select(t => new object[] { t });
        }

        [Theory]
        [MemberData(nameof(Cloned))]
        public void A_clone_has_everything_and_shares_nothing(Type type)
        {
            var seed = 1;
            var original = Fill(type, ref seed);
            var clone = type.GetMethod("Clone", Type.EmptyTypes).Invoke(original, null);
            Assert.Equal(JsonConvert.SerializeObject(original, Formatting.Indented), JsonConvert.SerializeObject(clone, Formatting.Indented));
            var parts = new Dictionary<object, string>(new Same());
            Walk(original, type.Name, (part, path) => parts[part] = path);
            var shared = new List<string>();
            Walk(clone, type.Name, (part, path) =>
            {
                if (parts.ContainsKey(part))
                    shared.Add(path);
            });
            Assert.Empty(shared);
        }

        private sealed class Same : IEqualityComparer<object>
        {
            bool IEqualityComparer<object>.Equals(object a, object b) => ReferenceEquals(a, b);
            int IEqualityComparer<object>.GetHashCode(object one) => RuntimeHelpers.GetHashCode(one);
        }

        private static void Walk(object one, string path, Action<object, string> visit)
        {
            // The plan of a base is content, which nothing changes.
            if (one == null || one is string || one is CompoundConfig || one.GetType().IsValueType)
                return;
            // An empty array has nothing that could change.
            if (!(one is Array none && none.Length == 0))
                visit(one, path);
            if (one is IDictionary map)
            {
                foreach (DictionaryEntry entry in map)
                    Walk(entry.Value, path + "[" + entry.Key + "]", visit);
            }
            else if (one is IEnumerable list)
            {
                foreach (var part in list)
                    Walk(part, path + "[]", visit);
            }
            else
            {
                foreach (var property in Of(one.GetType()))
                    Walk(property.GetValue(one), path + "." + property.Name, visit);
            }
        }

        private static IEnumerable<PropertyInfo> Of(Type type)
        {
            return type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite && p.GetSetMethod() != null && p.GetIndexParameters().Length == 0);
        }

        private static object Fill(Type type, ref int seed)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            seed++;
            if (type == typeof(string)) return "text" + seed;
            if (type == typeof(bool)) return true;
            if (type == typeof(DateTime)) return new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(seed);
            if (type.IsEnum) return Enum.GetValues(type).Cast<object>().Last();
            if (type.IsPrimitive) return Convert.ChangeType(1 + seed % 100, type);
            if (type.IsArray)
            {
                var array = Array.CreateInstance(type.GetElementType(), 2);
                for (var i = 0; i < 2; i++)
                    array.SetValue(Fill(type.GetElementType(), ref seed), i);
                return array;
            }

            var result = Activator.CreateInstance(type);
            if (result is IDictionary map)
            {
                map.Clear();
                map.Add("key" + seed, Fill(type.GetGenericArguments()[1], ref seed));
            }
            else if (result is IList list)
            {
                list.Clear();
                list.Add(Fill(type.GetGenericArguments()[0], ref seed));
            }
            else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(HashSet<>))
            {
                type.GetMethod("Add").Invoke(result, new[] { Fill(type.GetGenericArguments()[0], ref seed) });
            }
            else
            {
                foreach (var property in Of(type))
                    property.SetValue(result, Fill(property.PropertyType, ref seed));
            }

            return result;
        }
    }
}
