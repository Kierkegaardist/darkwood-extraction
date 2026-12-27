using System.Collections.Generic;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace Extraction.Domain.Tests
{
    public class GroupReactionsTests
    {
        [Fact]
        public void TheNearestGroupsWithinEarshotRespond()
        {
            var distances = new[] { 2500f, 400f, 900f, float.PositiveInfinity, 1500f, 3100f };
            Assert.Equal(new[] { 2, 4 }, GroupReactions.PickResponders(distances, 0));
            Assert.Equal(new[] { 2 }, GroupReactions.PickResponders(distances, 1));
            Assert.Empty(GroupReactions.PickResponders(distances, 5));
            Assert.Empty(GroupReactions.PickResponders(new float[0], 0));
        }

        [Theory]
        [InlineData(49f, 49f, false)]
        [InlineData(23f, 49f, false)]
        [InlineData(22f, 49f, true)]
        [InlineData(0f, 49f, false)]
        [InlineData(5f, 0f, false)]
        public void OnlyTheBadlyWoundedFallBack(float health, float max, bool expected)
        {
            Assert.Equal(expected, GroupReactions.FallsBack(health, max));
        }

        [Fact]
        public void TheSmallerSideLosesMoreOften()
        {
            // One man against three: he is hit three times out of four.
            Assert.Equal(0, GroupReactions.PickLoser(new[] { 1, 3 }, 0.74));
            Assert.Equal(1, GroupReactions.PickLoser(new[] { 1, 3 }, 0.76));
            Assert.Equal(1, GroupReactions.PickLoser(new[] { 1, 3 }, 0.999999));
        }

        [Fact]
        public void AFightNeedsTwoSides()
        {
            Assert.Equal(-1, GroupReactions.PickLoser(new[] { 3 }, 0.5));
            Assert.Equal(-1, GroupReactions.PickLoser(new[] { 0, 3, 0 }, 0.5));
            Assert.Equal(-1, GroupReactions.PickLoser(new int[0], 0.5));
            Assert.Equal(2, GroupReactions.PickLoser(new[] { 0, 1, 1 }, 0.9));
        }

        [Fact]
        public void AnErrandLeadsToItsGoalAndBackTheSameWay()
        {
            var way = new List<KeyValuePair<float, float>>
            {
                new KeyValuePair<float, float>(0f, 0f), new KeyValuePair<float, float>(300f, 0f), new KeyValuePair<float, float>(300f, 400f)
            };
            PatrolRoute route = PatrolRoute.ThereAndBack(way);
            Assert.Equal(1400f, route.Length, 2);
            Assert.Equal(700f, route.NextStop(0f), 2);
            Assert.Equal(1400f, route.NextStop(700f), 2);
            float x, z;
            route.PointAt(700f, out x, out z);
            Assert.Equal(300f, x, 2);
            Assert.Equal(400f, z, 2);
            route.PointAt(1100f, out x, out z);
            Assert.Equal(300f, x, 2);
            Assert.Equal(0f, z, 2);
        }
    }
}
