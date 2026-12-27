using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class AmmoPolicyTests
    {
        private const string Pistol = "weapon_pistol_02_semi";
        private const string Magazine = "ammo_clip_smallCal";
        private const string Round = "ammo_single_smallCal";

        private static readonly ContentCatalog Catalog = Content.Load();

        [Theory]
        // wanted, loose, magazines -> loose taken, magazines opened, rounds left over, rounds loaded
        [InlineData(8, 0, 1, 0, 1, 12, 8)]
        [InlineData(3, 5, 1, 3, 0, 0, 3)]
        [InlineData(8, 5, 1, 5, 1, 17, 8)]
        [InlineData(8, 5, 0, 5, 0, 0, 5)]
        [InlineData(20, 0, 2, 0, 1, 0, 20)]
        [InlineData(45, 2, 9, 2, 3, 17, 45)]
        [InlineData(0, 5, 5, 0, 0, 0, 0)]
        [InlineData(8, 0, 0, 0, 0, 0, 0)]
        public void NoRoundIsEverLost(int wanted, int loose, int magazines, int takenLoose, int opened, int left, int rounds)
        {
            var draw = AmmoPolicy.Take(wanted, loose, magazines, 20);
            Assert.Equal((takenLoose, opened, left, rounds), (draw.Loose, draw.Magazines, draw.Left, draw.Rounds));
            Assert.Equal(loose + magazines * 20, rounds + left + (loose - draw.Loose) + (magazines - draw.Magazines) * 20);
        }

        [Fact]
        public void AMagazineHoldsTheSameInEveryGun()
        {
            foreach (var weapon in Catalog.Team.Weapons.Where(w => w.IsGun))
            {
                var magazine = AmmoPolicy.FindMagazine(Catalog, weapon.AmmoTypeId);
                Assert.Equal(magazine != null, weapon.UsesMagazines);
                if (magazine == null)
                    continue;
                Assert.Equal((magazine.MagazineRounds, magazine.LooseTypeId), (weapon.RoundsPerItem, weapon.LooseTypeId));
                Assert.NotNull(Catalog.FindItem(weapon.LooseTypeId));
            }
        }

        [Fact]
        public void OpeningAMagazineOrLoadingAGunMakesNoMoney()
        {
            foreach (var magazine in Catalog.Items.Items.Where(i => i.MagazineRounds > 0))
            {
                var round = Catalog.FindItem(magazine.LooseTypeId);
                Assert.True(round.BaseSellPrice * magazine.MagazineRounds <= magazine.BaseSellPrice, magazine.TypeId);
                Assert.True(round.BaseSellPrice * magazine.MagazineRounds < magazine.BaseBuyPrice, magazine.TypeId);
            }
            foreach (var weapon in Catalog.Team.Weapons.Where(w => w.UsesMagazines))
                Assert.True(Catalog.FindItem(weapon.TypeId).AmmoValueEach <= Catalog.FindItem(weapon.LooseTypeId).BaseSellPrice, weapon.TypeId);
        }

        [Fact]
        public void WhatAManGivesBackIsWhatHeHad()
        {
            var weapon = Catalog.Team.Find(Pistol);
            var gun = Make.Item(Pistol);
            var items = AmmoPolicy.Unload(Catalog, weapon, 35, gun);
            Assert.Equal(8, gun.Ammo);
            Assert.Equal((1, 7), (InventoryOperations.CountItems(items, Magazine), InventoryOperations.CountItems(items, Round)));
            Assert.Empty(AmmoPolicy.Unload(Catalog, weapon, 5, gun));
            Assert.Equal(5, gun.Ammo);
        }
    }
}
