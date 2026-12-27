using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace Extraction.Domain.Tests
{
    public class PatrolRouteTests
    {
        /// <summary>A square of 1000 a side with stops at two opposite corners.</summary>
        private static PatrolRoute Square()
        {
            var corners = new[] { (0f, 0f), (1000f, 0f), (1000f, 1000f), (0f, 1000f) };
            return new PatrolRoute(corners.Select(c => new KeyValuePair<float, float>(c.Item1, c.Item2)).ToList(), new[] { 0, 2 });
        }

        [Theory]
        [InlineData(0f, 0f, 0f)]
        [InlineData(1500f, 1000f, 500f)]
        [InlineData(3500f, 0f, 500f)]
        [InlineData(4250f, 250f, 0f)]
        [InlineData(-250f, 0f, 250f)]
        public void PointsLieOnTheRoute(float distance, float x, float z)
        {
            Square().PointAt(distance, out var px, out var pz);
            Assert.Equal(x, px, 1);
            Assert.Equal(z, pz, 1);
        }

        [Theory]
        [InlineData(0f, 2000f)]
        [InlineData(1999f, 2000f)]
        [InlineData(2000f, 4000f)]
        [InlineData(4100f, 6000f)]
        public void NextStopIsAlwaysAhead(float distance, float stop)
        {
            Assert.Equal(stop, Square().NextStop(distance), 1);
        }

        [Fact]
        public void NearestFindsTheWayBackOntoTheRoute()
        {
            Assert.InRange(Square().Nearest(400f, 90f, 0f, 900f, out var off), 380f, 420f);
            Assert.InRange(off, 89f, 93f);
        }

        [Fact]
        public void ReversedMirrorsDistancesAndStops()
        {
            var route = Square();
            var back = route.Reversed();
            foreach (float d in new[] { 0f, 300f, 1700f, 2900f })
            {
                route.PointAt(d, out var x, out var z);
                back.PointAt(route.Length - d, out var bx, out var bz);
                Assert.Equal(x, bx, 1);
                Assert.Equal(z, bz, 1);
            }

            Assert.Equal(2000f, back.NextStop(100f), 1);
        }

        [Fact]
        public void MarchRestsAtEveryStopAndGoesOn()
        {
            var march = new PatrolMarch(Square(), new Random(1), 10f, 20f);
            Assert.False(march.AdvanceTo(1500f));
            Assert.False(march.AdvanceTo(1200f));
            Assert.Equal(1500f, march.Progress);

            Assert.True(march.AdvanceTo(2600f));
            Assert.Equal(2000f, march.Progress, 1);
            Assert.InRange(march.RestLeft, 10f, 20f);
            Assert.False(march.AdvanceTo(2700f));

            march.Rest(30f);
            Assert.False(march.AdvanceTo(2700f));
            Assert.Equal(2700f, march.Progress);
            Assert.Equal(4000f, march.NextStop, 1);
        }

        [Fact]
        public void AGroupAlreadyWithinTheRadiusStillArrives()
        {
            var march = new PatrolMarch(Square(), new Random(1), 10f, 20f);
            march.AdvanceTo(1980f);
            Assert.True(march.AdvanceTo(1980f, 90f));
            Assert.Equal(2000f, march.Progress, 1);
            Assert.True(march.IsResting);
        }

        [Fact]
        public void MarchKeepsItsPlaceWhenItTurnsBack()
        {
            var march = new PatrolMarch(Square(), new Random(1), 10f, 20f);
            march.AdvanceTo(1500f);
            march.Route.PointAt(march.Progress, out var x, out var z);
            march.TurnBack();
            march.Route.PointAt(march.Progress, out var bx, out var bz);
            Assert.Equal(x, bx, 1);
            Assert.Equal(z, bz, 1);
            march.AdvanceTo(march.Progress + 500f);
            march.Route.PointAt(march.Progress, out bx, out bz);
            Assert.Equal((1000f, 0f), (bx, bz));
        }

        [Fact]
        public void OnlyARestingGroupCanStayLonger()
        {
            var march = new PatrolMarch(Square(), new Random(1), 10f, 10f);
            march.StayAtLeast(5f);
            Assert.False(march.IsResting);

            march.AdvanceTo(2000f);
            march.StayAtLeast(5f);
            Assert.Equal(10f, march.RestLeft);
            march.Rest(8f);
            march.StayAtLeast(5f);
            Assert.Equal(5f, march.RestLeft);
            march.Rest(5f);
            Assert.False(march.IsResting);
        }

        [Fact]
        public void AHaltBetweenStopsKeepsThePlaceAndTheNextStop()
        {
            var march = new PatrolMarch(Square(), new Random(1), 10f, 10f);
            march.AdvanceTo(700f);
            march.Halt(3f);
            Assert.True(march.IsResting);
            Assert.False(march.AdvanceTo(2000f));
            march.Rest(3f);
            Assert.False(march.IsResting);
            Assert.Equal(700f, march.Progress);
            Assert.True(march.AdvanceTo(2000f));
        }

        [Fact]
        public void ManyRoundsStayOnTheRoute()
        {
            var march = new PatrolMarch(Square(), new Random(3), 1f, 1f);
            int rests = 0;
            for (int i = 0; i < 2000; i++)
            {
                march.Rest(1f);
                if (march.AdvanceTo(march.Progress + 125f))
                    rests++;
            }

            Assert.InRange(rests, 100, 125);
        }
    }
}
