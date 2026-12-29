using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class WeakMapTests
    {
        private sealed class Same
        {
            public override bool Equals(object obj) => obj is Same;
            public override int GetHashCode() => 1;
        }

        [Fact]
        public void KeepsEqualLookingObjectsApart()
        {
            var map = new WeakMap<Same, string>();
            Same a = new Same(), b = new Same();
            map.Set(a, "a");
            Assert.False(map.TryGetValue(b, out _));
            Assert.Equal("b", map.GetValue(b, _ => "b"));
            Assert.Equal("a", map.GetValue(a, _ => "other"));
            map.Set(a, "c");
            Assert.True(map.TryGetValue(a, out var value));
            Assert.Equal("c", value);
            Assert.Equal(2, map.Count);
        }

        [Fact]
        public void KeepsWhatLivesAndForgetsWhatIsGone()
        {
            var map = new WeakMap<object, string>();
            var kept = new List<object>();
            for (int i = 0; i < 40000; i++)
            {
                var key = new object();
                map.Set(key, i.ToString());
                if (i % 100 == 0)
                    kept.Add(key);
                if (i % 5000 == 0)
                    GC.Collect();
            }

            for (int i = 0; i < kept.Count; i++)
            {
                Assert.True(map.TryGetValue(kept[i], out var value));
                Assert.Equal((i * 100).ToString(), value);
            }

            Assert.True(map.Count < 30000, map.Count + " entries");
            GC.KeepAlive(kept);
        }
    }
}
