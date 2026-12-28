using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class TerritoryDangerTests
    {
        private static RaidAreaConfig Area(string holder, int hold = 60, string rival = "", bool isBase = false)
        {
            return new RaidAreaConfig { Holder = holder, Hold = hold, Rival = rival, IsBase = isBase };
        }

        [Theory]
        [InlineData("", 0, FactionStance.Neutral, 1)]
        [InlineData("trader", 60, FactionStance.Friendly, 1)]
        [InlineData("trader", 60, FactionStance.Neutral, 1)]
        [InlineData("trader", 60, FactionStance.Hostile, 2)]
        [InlineData("trader", 80, FactionStance.Hostile, 3)]
        [InlineData("mutants", 60, FactionStance.Neutral, 2)]
        public void The_holder_decides_in_the_easiest_sector(string holder, int hold, FactionStance stance, int expected)
        {
            Assert.Equal(expected, TerritoryDanger.Of(Area(holder, hold), 1, stance, false));
        }

        [Fact]
        public void A_fight_the_night_and_a_worse_sector_each_add_to_it()
        {
            var calm = TerritoryDanger.Of(Area("trader", 40), 1, FactionStance.Neutral, false);
            Assert.Equal(calm + 1, TerritoryDanger.Of(Area("trader", 40, "wolfman"), 1, FactionStance.Neutral, false));
            Assert.Equal(calm + 1, TerritoryDanger.Of(Area("trader", 40), 1, FactionStance.Neutral, true));
            Assert.Equal(calm + 1, TerritoryDanger.Of(Area("trader", 40), 4, FactionStance.Neutral, false));
        }

        [Fact]
        public void It_stays_between_the_ends()
        {
            Assert.Equal(TerritoryDanger.Highest, TerritoryDanger.Of(Area("wolfman", 40, "trader", true), 4, FactionStance.Hostile, true));
            Assert.Equal(TerritoryDanger.Lowest, TerritoryDanger.Of(Area("wolfman", 90), 1, FactionStance.Friendly, false));
            Assert.Equal(TerritoryDanger.Lowest, TerritoryDanger.Of(null, 4, FactionStance.Hostile, true));
            Assert.Equal("LOW", TerritoryDanger.NameOf(1));
            Assert.Equal("EXTREME", TerritoryDanger.NameOf(5));
        }
    }
}
