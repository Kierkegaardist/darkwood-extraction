using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public sealed class BlowShapeTests
    {
        private static readonly List<int[]> Ahead = new List<int[]> { new[] { 0, 12, 40 } };
        private static readonly List<int[]> Right = new List<int[]> { new[] { 90, 12, 40 } };

        [Theory]
        [InlineData(0f, 30f, true)]
        [InlineData(0f, 49f, true)]
        [InlineData(0f, 52f, false)]
        [InlineData(20f, 30f, false)]
        [InlineData(0f, -30f, false)]
        public void HitsOnlyWhatThePictureTouches(float x, float y, bool hit)
        {
            Assert.Equal(hit, BlowShape.Touches(Ahead, x, y, x, y, 10f));
        }

        [Fact]
        public void BearingsRunClockwise()
        {
            Assert.True(BlowShape.Touches(Right, 30f, 0f, 30f, 0f, 5f));
            Assert.False(BlowShape.Touches(Right, -30f, 0f, -30f, 0f, 5f));
        }

        [Fact]
        public void LongBodiesAreHitAlongTheirWholeLength()
        {
            Assert.True(BlowShape.Touches(Ahead, -30f, 30f, 30f, 30f, 4f));
            Assert.False(BlowShape.Touches(Ahead, 12f, 30f, 40f, 30f, 4f));
        }

        [Fact]
        public void ReachIgnoresTheSides()
        {
            Assert.Equal(40, BlowShape.ReachAhead(new IList<int[]>[] { Ahead, new List<int[]> { new[] { 90, 10, 90 } } }, 20));
        }

        [Fact]
        public void EveryShippedBlowIsComplete()
        {
            string path = Path.Combine(Content.Directory, "hits.json");
            var all = JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, List<List<int[]>>>>>(File.ReadAllText(path));
            Assert.All(new[] { "PlayerStickAnims", "PlayerKnifeAnims", "PlayerSickleAnims", "PlayerAxeAnims", "PlayerShovelAnims", "Villager1Anims" }, name => Assert.Contains(name, all.Keys));
            Assert.All(all.SelectMany(library => library.Value), blow =>
            {
                Assert.NotEmpty(blow.Value);
                Assert.All(blow.Value.SelectMany(step => step), slice => Assert.True(slice.Length == 3 && slice[1] < slice[2] && slice[0] < 360));
            });
        }
    }
}
