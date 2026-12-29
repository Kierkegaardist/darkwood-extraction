using System;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class ArmsTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        [Fact]
        public void EveryGunOfEveryLevelIsKnownAndOfItsKind()
        {
            var arms = Catalog.Arms;
            Assert.Equal(3, arms.Levels.Count);
            foreach (var level in arms.Levels.Concat(new[] { arms.Boss }))
            {
                Assert.NotEmpty(level.Pistol);
                Assert.NotEmpty(level.Shotgun);
                Assert.All(level.Pistol, c => Assert.False(ArmsPolicy.Find(arms, c.TypeId).Shotgun));
                Assert.All(level.Shotgun, c => Assert.True(ArmsPolicy.Find(arms, c.TypeId).Shotgun));
            }
            foreach (var level in arms.Levels)
                Assert.All(level.Melee, c => Assert.True(c.TypeId == string.Empty || ArmsPolicy.FindMelee(arms, c.TypeId) != null, c.TypeId));
            foreach (var melee in arms.Melee)
            {
                Assert.Equal("melee", Catalog.FindItem(melee.TypeId).Category);
                // The same man in the player's team, on the body that shows this weapon.
                Assert.Equal(PeopleRoster.GunmanModel, Catalog.Team.Find(melee.TypeId).Model);
            }
            foreach (var gun in arms.Guns)
            {
                Assert.Equal("firearm", Catalog.FindItem(gun.TypeId).Category);
                Assert.NotNull(Catalog.Team.Find(gun.TypeId));
                Assert.True(gun.Damage * gun.Burst <= 32 && gun.MinRange < gun.Range && gun.Interval > gun.Recover, gun.TypeId);
            }
            Assert.InRange(arms.MaxAmmo, 0, 1);
            Assert.InRange(arms.MaxDurability, 0.05f, 0.35f);
        }

        [Fact]
        public void BetterGunsAreForOfficersAndHardSectors()
        {
            double Value(int level)
            {
                var rng = new Random(5);
                return Enumerable.Range(0, 2000).Average(_ => Catalog.FindItem(ArmsPolicy.Pick(Catalog.Arms, false, level, rng).TypeId).BaseBuyPrice);
            }
            Assert.True(Value(0) < Value(1) && Value(1) * 1.5 < Value(2));
            Assert.Equal(new[] { 0, 0, 1, 1 }, new[] { 1, 2, 3, 4 }.Select(ArmsPolicy.LevelOf));
            var plain = new Random(1);
            Assert.InRange(Enumerable.Range(0, 2000).Count(_ => ArmsPolicy.Pick(Catalog.Arms, false, 0, plain).Burst > 1), 0, 10);
        }

        [Fact]
        public void TheSameSeedGivesTheSameGun()
        {
            Assert.Equal(ArmsPolicy.Pick(Catalog.Arms, false, 1, new Random(9)).TypeId, ArmsPolicy.Pick(Catalog.Arms, false, 1, new Random(9)).TypeId);
            Assert.Null(ArmsPolicy.Pick(null, false, 1, new Random(9)));
        }

        [Theory]
        [InlineData("weapon_rifle_01_pellet", true)]
        [InlineData("pitchfork", false)]
        [InlineData("", false)]
        public void ARecruitKeepsHisWeapon(string typeId, bool gun)
        {
            var profile = Make.NewCampaign(0);
            profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed", TypeId = "bed_mattress" });
            PeopleRoster.EnsureInitialized(profile);
            var man = profile.Population.People.First(p => p.FactionId == string.Empty);
            Assert.True(TeamPolicy.Join(null, profile, man, 0, typeId));
            Assert.True(TeamPolicy.IsUnarmed(man));
            man.FactionId = string.Empty;
            Assert.True(TeamPolicy.Join(Catalog, profile, man, 0, typeId));
            Assert.Equal(gun ? typeId : null, man.Weapon?.TypeId);
            Assert.Equal(typeId.Length > 0 && !gun ? typeId : null, man.Melee?.TypeId);
            Assert.Equal(0, man.Rounds);
        }

        [Theory]
        [InlineData("VillagerPitchfork(Clone)", "pitchfork")]
        [InlineData("VillagerTorch", "torch")]
        [InlineData("Villager3_plank", "plank_nails")]
        [InlineData("Villager(Clone)", null)]
        public void TheModelShowsTheMeleeWeapon(string model, string weapon)
        {
            Assert.Equal(weapon, ArmsPolicy.MeleeOf(model));
        }
    }
}
