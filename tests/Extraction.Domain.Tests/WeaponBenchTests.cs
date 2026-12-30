using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class WeaponBenchTests
    {
        private const string Pistol = "weapon_pistol_02_semi";
        private const string Shotgun = "weapon_shotgun_01_breakAction_Double";
        private static readonly ContentCatalog Catalog = Content.Load();
        private readonly MemoryStore _store;
        private readonly HideoutActionService _bench;

        public WeaponBenchTests()
        {
            var profile = new CampaignProfile();
            profile.Upgrades.WeaponBenchLevel = 3;
            profile.Hideout.GeneratorOn = true;
            profile.Hideout.GeneratorFuelUnits = 50;
            profile.HomeInventory.Stash.Capacity = 60;
            profile.HomeInventory.PlayerInventory.Capacity = 6;
            _store = new MemoryStore(profile);
            var fuel = new GeneratorFuelService();
            _bench = new HideoutActionService(_store, Catalog, fuel, new OvenPerkService());
        }

        private HomeInventorySnapshot Home => _store.Current.HomeInventory;
        private SerializedItem Put(string typeId, int amount = 1, int ammo = 0, params string[] upgrades)
        {
            var item = new SerializedItem { InstanceId = typeId + Home.Stash.Slots.Count, TypeId = typeId, Amount = amount, Ammo = ammo, Durability = 100f, UpgradeIds = upgrades.ToList() };
            InventoryOperations.SetSlot(Home.Stash, InventoryOperations.FindFreeSlot(Home.Stash), item);
            return item;
        }

        private void Clear()
        {
            Home.Stash.Slots.Clear();
            Home.PlayerInventory.Slots.Clear();
            Home.Hotbar.Slots.Clear();
        }

        private static NativeItemReference At(SerializedItem item) => new NativeItemReference { InstanceId = item.InstanceId, TypeId = item.TypeId, SlotIndex = -1 };
        private SerializedItem Find(string typeId) => InventoryOperations.EnumerateItems(Home).FirstOrDefault(i => i.TypeId == typeId);
        private int Count(string typeId) => InventoryOperations.CountItems(InventoryOperations.EnumerateItems(Home), typeId);

        [Fact]
        public void APartGoesOnAndComesBackWithItsWear()
        {
            var gun = Put(Pistol, 1, 8);
            Put("part_silencer_pipe", 1, 0, "part:silencer_pipe:12");
            Assert.True(_bench.FitWeaponPart(Home, At(gun), "silencer_pipe").Success);
            Assert.Equal(new[] { "part:silencer_pipe:12" }, Find(Pistol).UpgradeIds);
            Assert.Equal(0, Count("part_silencer_pipe"));
            Assert.True(_bench.RemoveWeaponPart(Home, At(gun), "muzzle").Success);
            Assert.Empty(Find(Pistol).UpgradeIds);
            Assert.Equal(new[] { "part:silencer_pipe:12" }, Find("part_silencer_pipe").UpgradeIds);
            Assert.False(_bench.RemoveWeaponPart(Home, At(gun), "muzzle").Success);
        }

        [Fact]
        public void AnotherPartInTheSameSlotSwapsThem()
        {
            var gun = Put(Pistol);
            Put("part_silencer");
            Put("part_compensator");
            Assert.True(_bench.FitWeaponPart(Home, At(gun), "silencer").Success);
            Assert.True(_bench.FitWeaponPart(Home, At(gun), "compensator").Success);
            Assert.Equal(new[] { "part:compensator" }, Find(Pistol).UpgradeIds);
            Assert.Equal(1, Count("part_silencer"));
            Assert.Equal("NO CHOKE", _bench.QuoteFitWeaponPart(_store.Current, Home, At(Put(Shotgun)), "choke").RefusalReason);
        }

        [Fact]
        public void ASawnBarrelNeedsNoItemAndStays()
        {
            var gun = Put(Shotgun);
            Put("part_long_barrel");
            Assert.True(_bench.FitWeaponPart(Home, At(gun), "sawnoff").Success);
            Assert.Equal("PERMANENT PART", _bench.QuoteRemoveWeaponPart(_store.Current, Home, At(gun), "barrel").RefusalReason);
            Assert.Equal("PERMANENT PART", _bench.QuoteFitWeaponPart(_store.Current, Home, At(gun), "long_barrel").RefusalReason);
        }

        [Fact]
        public void RoundsOfALargerMagazineAreNotLost()
        {
            var gun = Put(Pistol, 1, 12, "part:large_magazine");
            Assert.True(_bench.RemoveWeaponPart(Home, At(gun), "feed").Success);
            var weapon = Catalog.Team.Find(Pistol);
            Assert.Equal(8, Find(Pistol).Ammo);
            Assert.Equal(4, Count(weapon.RoundTypeId));
        }

        [Fact]
        public void EveryPartCanBeMadeAtItsLevelAndNotBelow()
        {
            foreach (var part in Catalog.WeaponParts.Parts.Where(p => !p.Permanent && string.IsNullOrEmpty(p.BossId)))
            {
                Clear();
                if (part.Materials.Count == 0)
                {
                    // Only its faction has it.
                    _store.Current.Upgrades.WeaponBenchLevel = 3;
                    Assert.Equal("NO RECIPE", _bench.MakeWeaponPart(Home, part.PartId).Feedback);
                    Assert.Contains(Catalog.Merchants.Merchants, m => m.Offers.Any(o => o.TypeId == part.ItemTypeId));
                    continue;
                }

                _store.Current.Hideout.GeneratorFuelUnits = 50;
                _store.Current.Upgrades.WeaponBenchLevel = part.Level - 1;
                foreach (var need in part.Materials)
                    for (var i = 0; i < need.Amount; i++)
                        Put(need.TypeId);
                Assert.Equal("NEEDS LEVEL " + part.Level, _bench.MakeWeaponPart(Home, part.PartId).Feedback);
                _store.Current.Upgrades.WeaponBenchLevel = part.Level;
                var made = _bench.MakeWeaponPart(Home, part.PartId);
                Assert.True(made.Success, part.PartId + ": " + made.Feedback);
                Assert.Equal(1, Count(part.ItemTypeId));
                Assert.Equal(50 - part.Fuel, _store.Current.Hideout.GeneratorFuelUnits);
                // Only a part of the can is used up.
                Assert.Equal(part.Materials.Any(m => m.DurabilityFraction < 1f) ? 2 : 1, InventoryOperations.EnumerateItems(Home).Count());
                Assert.StartsWith("SHORT OF", _bench.MakeWeaponPart(Home, part.PartId).Feedback);
            }
        }

        [Fact]
        public void MakingPartsToSellThemDoesNotPay()
        {
            foreach (var part in Catalog.WeaponParts.Parts.Where(p => p.Materials.Count > 0))
                Assert.True(Catalog.FindItem(part.ItemTypeId).BaseSellPrice <= part.Materials.Sum(m => m.Amount * m.DurabilityFraction * Catalog.FindItem(m.TypeId).BaseSellPrice), part.PartId);
        }

        [Fact]
        public void StrippingGivesPartsBackAndNeverPaysBetterThanSelling()
        {
            foreach (var gunType in Catalog.WeaponParts.Parts.SelectMany(p => p.TypeIds).Distinct().Where(t => Catalog.FindItem(t).Category == "firearm"))
            {
                var total = 0d;
                const int rolls = 100;
                for (var i = 0; i < rolls; i++)
                {
                    Clear();
                    var gun = Put(gunType, 1, 0, "part:glow_sight");
                    Assert.True(_bench.StripWeapon(Home, At(gun), (i + .5) / rolls).Success);
                    Assert.Equal(0, Count(gunType));
                    Assert.True(Count("part_glow_sight") >= 1);
                    total += InventoryOperations.EnumerateItems(Home).Sum(o => o.Amount * Catalog.FindItem(o.TypeId).BaseSellPrice);
                }
                var price = Catalog.FindItem(gunType).BaseSellPrice + Catalog.FindItem("part_glow_sight").BaseSellPrice;
                Assert.InRange(total / rolls, Catalog.FindItem("part_glow_sight").BaseSellPrice + 1, price);
            }

            Assert.Equal("NOT A GUN", _bench.QuoteStripWeapon(_store.Current, Home, At(Put("axe")), out _).RefusalReason);
        }

        [Theory]
        [InlineData("stick", "nails")]
        [InlineData("knife", "rag_wrap")]
        public void WhatCannotBeRepairedTakesNoPartsButGivesOldOnesBack(string typeId, string partId)
        {
            var part = WeaponPartPolicy.Find(Catalog.WeaponParts, partId);
            Put(part.ItemTypeId);
            var plain = Put(typeId);
            Assert.Empty(WeaponPartPolicy.SlotsOn(Catalog.WeaponParts, plain));
            Assert.Equal("DOES NOT FIT", _bench.FitWeaponPart(Home, At(plain), partId).Feedback);

            var old = Put(typeId);
            old.UpgradeIds = new List<string> { WeaponPartPolicy.UpgradeIdOf(part, part.Shots) };
            Assert.Equal(new[] { part.Slot }, WeaponPartPolicy.SlotsOn(Catalog.WeaponParts, old));
            Assert.True(_bench.RemoveWeaponPart(Home, At(old), part.Slot).Success);
        }

        [Fact]
        public void EveryWeaponHasTheSlotsOfThePlan()
        {
            var count = new Dictionary<string, int>
            {
                ["weapon_pistol_01_pellet"] = 3, ["weapon_pistol_03_oneShot"] = 3, [Pistol] = 6, ["weapon_shotgun_03_singleShot"] = 5, [Shotgun] = 5,
                ["stick"] = 0, ["plank_nails"] = 2, ["knife"] = 0, ["sickle"] = 2, ["shovel"] = 3, ["axe"] = 3, ["pitchfork"] = 3, ["torch"] = 0,
                ["weapon_shotgun_02_pumpAction"] = 6, ["weapon_rifle_01_pellet"] = 4, ["weapon_rifle_02_boltAction"] = 5, ["weapon_submachine_01_full"] = 6, ["weapon_assault_01_burst"] = 6
            };
            foreach (var gun in count)
                Assert.Equal(gun.Value, WeaponPartPolicy.SlotsOf(Catalog.WeaponParts, gun.Key).Count);
        }
    }
}
