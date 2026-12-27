using System.Linq;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class TeamSharingTests
    {
        private const string Shotgun = "weapon_shotgun_02_pumpAction";
        private const string Pistol = "weapon_pistol_02_semi";
        private const string Smg = "weapon_submachine_01_full";
        private const string Axe = "axe";

        private static TeamWeapon Gun(string typeId)
        {
            return Content.Load().Team.Weapons.Single(w => w.TypeId == typeId);
        }

        [Theory]
        [InlineData(Shotgun, 12, Shotgun, 0, 6)]
        [InlineData(Shotgun, 12, Shotgun, 4, 4)]
        [InlineData(Shotgun, 12, Shotgun, 5, 0)]
        [InlineData(Shotgun, 6, Shotgun, 4, 0)]
        [InlineData(Shotgun, 5, Shotgun, 0, 0)]
        [InlineData(Shotgun, 12, Pistol, 0, 0)]
        // Magazines are opened, so these are rounds as well.
        [InlineData(Smg, 40, Pistol, 0, 20)]
        [InlineData(Pistol, 32, Smg, 0, 16)]
        [InlineData(Smg, 100, Pistol, 4, 36)]
        [InlineData(Smg, 5, Smg, 0, 0)]
        [InlineData(Smg, 20, Smg, 0, 10)]
        [InlineData(Axe, 0, Axe, 0, 0)]
        public void AManGivesNoMoreThanLeavesHimAsMuch(string from, int has, string to, int left, int items)
        {
            Assert.Equal(items, TeamSharing.ItemsToShare(Gun(from), has, Gun(to), left));
        }

        [Theory]
        [InlineData(Shotgun, 0, 20, 6)]
        [InlineData(Shotgun, 11, 20, 6)]
        [InlineData(Shotgun, 12, 20, 0)]
        [InlineData(Shotgun, 0, 2, 2)]
        [InlineData(Shotgun, 0, 0, 0)]
        [InlineData(Smg, 11, 20, 6)]
        [InlineData(Smg, 12, 20, 0)]
        [InlineData(Smg, 0, 3, 3)]
        [InlineData(Axe, 0, 9, 0)]
        public void ThePlayerHandsOverAHandful(string to, int left, int owned, int items)
        {
            Assert.Equal(items, TeamSharing.Handful(Gun(to), left, owned));
        }

        [Fact]
        public void NobodySharesWithoutAGun()
        {
            Assert.Equal(0, TeamSharing.ItemsToShare(null, 9, Gun(Shotgun), 0));
            Assert.Equal(0, TeamSharing.ItemsToShare(Gun(Shotgun), 9, null, 0));
            Assert.Equal(0, TeamSharing.Handful(null, 0, 5));
        }
    }
}
