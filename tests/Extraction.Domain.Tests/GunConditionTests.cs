using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    /// <summary>Dirt, jams, cleaning, and the parts of the bosses.</summary>
    public class GunConditionTests
    {
        private const string Semi = "weapon_pistol_02_semi";
        private static readonly ContentCatalog Catalog = Content.Load();
        private static readonly WeaponPartsConfig Config = Catalog.WeaponParts;
        private static readonly List<WeaponPart> None = new List<WeaponPart>();
        private readonly MemoryStore _store;
        private readonly HideoutActionService _bench;

        public GunConditionTests()
        {
            var profile = new CampaignProfile();
            profile.Upgrades.WeaponBenchLevel = 3;
            profile.HomeInventory.Stash.Capacity = 60;
            profile.HomeInventory.PlayerInventory.Capacity = 6;
            _store = new MemoryStore(profile);
            _bench = new HideoutActionService(_store, Catalog, new GeneratorFuelService(), new OvenPerkService());
        }

        private static List<WeaponPart> Parts(params string[] ids) => ids.Select(id => WeaponPartPolicy.Find(Config, id)).ToList();
        private static List<WeaponPart> Bosses => Config.Parts.Where(p => !string.IsNullOrEmpty(p.BossId)).ToList();
        private HomeInventorySnapshot Home => _store.Current.HomeInventory;

        private SerializedItem Put(string typeId, params string[] upgrades)
        {
            var item = new SerializedItem { InstanceId = typeId + Home.Stash.Slots.Count, TypeId = typeId, Amount = 1, Durability = -1f, UpgradeIds = upgrades.ToList() };
            InventoryOperations.SetSlot(Home.Stash, InventoryOperations.FindFreeSlot(Home.Stash), item);
            return item;
        }

        private static NativeItemReference At(SerializedItem item) => new NativeItemReference { InstanceId = item.InstanceId, TypeId = item.TypeId, SlotIndex = -1 };
        private SerializedItem Gun => InventoryOperations.EnumerateItems(Home).First(i => i.TypeId == Semi);
        private int Count(string typeId) => InventoryOperations.CountItems(InventoryOperations.EnumerateItems(Home), typeId);

        [Theory]
        [InlineData("dirt:0", 0, 100)]
        [InlineData("dirt:30", 30, 90)]
        [InlineData("dirt:300", 300, 0)]
        [InlineData("dirt:900", 300, 0)]
        [InlineData("dirt:-4", 0, 100)]
        [InlineData("dirt:x", 0, 100)]
        [InlineData("part:scope", 0, 100)]
        public void DirtIsReadFromTheGun(string id, int dirt, int percent)
        {
            Assert.Equal(dirt, GunCondition.DirtOf(new[] { "part:scope", id }));
            Assert.Equal(percent, GunCondition.PercentOf(dirt));
        }

        [Fact]
        public void ThreeShotsCostOnePercentAndWaterDoublesIt()
        {
            int After(int shots, List<WeaponPart> parts, bool wet)
            {
                var rng = new Random(5);
                var dirt = 0;
                for (var i = 0; i < shots; i++)
                    dirt = GunCondition.AfterShot(dirt, parts, wet, rng.NextDouble());
                return dirt;
            }

            Assert.Equal(90, After(90, None, false));
            Assert.Equal(180, After(90, None, true));
            Assert.InRange(After(200, Parts("reinforced_action"), false), 80, 120);
            Assert.Equal(200, After(200, Parts("reinforced_action"), true));
            Assert.Equal(GunCondition.Most, After(1000, None, true));
        }

        [Fact]
        public void OnlyANeglectedGunJams()
        {
            for (var dirt = 0; dirt <= 150; dirt++)
                Assert.Equal(0f, GunCondition.JamChance(dirt, None));
            var last = 0f;
            for (var dirt = 151; dirt <= 300; dirt++)
            {
                var now = GunCondition.JamChance(dirt, None);
                Assert.True(now > last);
                last = now;
            }

            Assert.Equal(1f / 12f, last, 4);
            Assert.True(GunCondition.JamChance(GunCondition.DirtAt(0.4), None) < 0.01f);
            Assert.True(GunCondition.JamChance(GunCondition.DirtAt(0.6), Parts("polished_bolt")) > 0f);
            Assert.Equal(0f, GunCondition.JamChance(GunCondition.DirtAt(0.71), Parts("polished_bolt")));
        }

        [Fact]
        public void CleaningTakesARagAndAlcoholAndKeepsTheParts()
        {
            var gun = Put(Semi, "part:silencer_pipe:7", "dirt:200");
            _store.Current.Upgrades.WeaponBenchLevel = 1;
            Assert.Equal("NEEDS LEVEL 2", _bench.CleanWeapon(Home, At(gun)).Feedback);
            _store.Current.Upgrades.WeaponBenchLevel = 2;
            Assert.Equal("SHORT OF RAG", _bench.CleanWeapon(Home, At(gun)).Feedback);
            Put("rag");
            Assert.Equal("SHORT OF ALCOHOL", _bench.CleanWeapon(Home, At(gun)).Feedback);
            Assert.Equal(1, Count("rag"));
            Put("alcohol");
            Assert.True(_bench.CleanWeapon(Home, At(gun)).Success);
            Assert.Equal(new[] { "part:silencer_pipe:7" }, Gun.UpgradeIds);
            Assert.Equal(0, Count("rag") + Count("alcohol"));
            Assert.Equal("CLEAN", _bench.QuoteCleanWeapon(_store.Current, Home, At(Gun)).RefusalReason);
            Assert.Equal("NOT A GUN", _bench.QuoteCleanWeapon(_store.Current, Home, At(Put("axe"))).RefusalReason);
        }

        [Fact]
        public void FittingAndStrippingRespectTheDirt()
        {
            Put("part_scope");
            Put("part_solid_stock");
            var gun = Put(Semi, "dirt:100");
            Assert.True(_bench.FitWeaponPart(Home, At(gun), "solid_stock").Success);
            Assert.Contains("dirt:100", Gun.UpgradeIds);
            _bench.QuoteStripWeapon(_store.Current, Home, At(Gun), out var clean);
            GunCondition.Set(Gun, 300);
            _bench.QuoteStripWeapon(_store.Current, Home, At(Gun), out var filthy);
            Assert.True(filthy < clean);
        }

        [Fact]
        public void DirtLowersThePriceAndCleaningIsNoBusiness()
        {
            foreach (var type in Catalog.Items.Items.Where(i => GunCondition.IsGun(Catalog, i.TypeId)))
            {
                SerializedItem Of(int dirt) => new SerializedItem { TypeId = type.TypeId, Amount = 1, Durability = -1f, UpgradeIds = new List<string> { GunCondition.IdOf(dirt) } };
                int full = EconomyCalculator.GetUnitSellValue(Of(0), Catalog), least = EconomyCalculator.GetUnitSellValue(Of(300), Catalog);
                Assert.InRange(least / (double)full, 0.73, 0.77);
                Assert.True(PersonDealPolicy.UnitValue(Of(300), Catalog) < PersonDealPolicy.UnitValue(Of(0), Catalog));
            }
        }

        [Fact]
        public void TheTeamsGunsGetDirtyAndAManOnRepairsCleansThem()
        {
            var profile = Make.NewCampaign(0);
            PeopleRoster.EnsureInitialized(profile);
            var men = profile.Population.People.Take(5).ToList();
            foreach (var man in men)
            {
                man.FactionId = TeamPolicy.TeamId;
                man.WoundedFor = 0;
                man.Weapon = new SerializedItem { TypeId = Semi, Amount = 1, Durability = -1f, UpgradeIds = new List<string> { "part:scope" } };
            }

            men[0].InSquad = men[1].InSquad = true;
            GunCondition.DirtySquad(TeamPolicy.Squad(profile), true);
            Assert.Equal(new[] { 60, 60, 0, 0, 0 }, men.Select(m => GunCondition.DirtOf(m.Weapon.UpgradeIds)));
            Assert.All(men, m => Assert.Contains("part:scope", m.Weapon.UpgradeIds));
            men[2].Weapon.UpgradeIds.Add("dirt:250");
            var lines = GunCondition.CleanWhileAway(Catalog, profile, new[] { men[4] });
            Assert.EndsWith("GUNS CLEANED", Assert.Single(lines));
            Assert.Equal(0, GunCondition.DirtOf(men[2].Weapon.UpgradeIds));
            Assert.Equal(1, men.Count(m => GunCondition.DirtOf(m.Weapon.UpgradeIds) > 0));
            var plain = Catalog.Team.Find(new SerializedItem { TypeId = Semi, UpgradeIds = new List<string> { "dirt:250" } });
            Assert.Same(Catalog.Team.Find(Semi), plain);
        }

        [Fact]
        public void EveryBossHasOnePartThatOnlyHeLeaves()
        {
            var ids = Catalog.Raids.Raids.SelectMany(r => HvtRosterPolicy.All(r).Select(b => HvtRosterPolicy.IdOf(r, b))).Append("sow").Distinct().ToList();
            Assert.Equal(7, Bosses.Count);
            Assert.All(Bosses, p => Assert.Contains(p.BossId, ids));
            Assert.All(ids, id => Assert.NotNull(BossPartPolicy.Of(Config, id)));
            foreach (var part in Bosses)
            {
                Assert.Empty(part.Materials);
                Assert.Equal("NO RECIPE", _bench.MakeWeaponPart(Home, part.PartId).Feedback);
                Assert.DoesNotContain(Catalog.Merchants.Merchants, m => m.Offers.Any(o => o.TypeId == part.ItemTypeId));
                Assert.DoesNotContain(Catalog.Arms.Parts.Lines.Values, l => l.Contains(part.PartId));
                Assert.DoesNotContain("\"" + part.ItemTypeId + "\"", System.IO.File.ReadAllText(System.IO.Path.Combine(Content.Directory, "loot.json")));
            }

            var rng = new Random(3);
            foreach (var typeId in new[] { Semi, "axe", "stick" })
                for (var i = 0; i < 3000; i++)
                    Assert.DoesNotContain(ArmsPolicy.PickParts(Catalog.Arms, Config, typeId, 3, "piotrek", rng), id => Bosses.Any(b => b.PartId == WeaponPartPolicy.PartIdOf(id)));
        }

        [Fact]
        public void AWeaponTakesOneBossPartAndTheBenchNeedsLevelThree()
        {
            Put("part_captains_sight");
            Put("part_drowned_pipe");
            var gun = Put(Semi);
            _store.Current.Upgrades.WeaponBenchLevel = 2;
            Assert.Equal("NEEDS LEVEL 3", _bench.FitWeaponPart(Home, At(gun), "captains_sight").Feedback);
            _store.Current.Upgrades.WeaponBenchLevel = 3;
            Assert.True(_bench.FitWeaponPart(Home, At(gun), "captains_sight").Success);
            Assert.Equal("BOSS LIMIT", _bench.FitWeaponPart(Home, At(gun), "drowned_pipe").Feedback);
            Assert.True(_bench.RemoveWeaponPart(Home, At(gun), "top").Success);
            Assert.True(_bench.FitWeaponPart(Home, At(gun), "drowned_pipe").Success);
        }

        [Fact]
        public void ABossLeavesHisPartForSureUntilItHasBeenBroughtHome()
        {
            var profile = new CampaignProfile();
            Assert.Equal("hound_collar", BossPartPolicy.Roll(Config, profile, "dry_meadow", 0.99).PartId);
            Assert.Null(BossPartPolicy.Roll(Config, profile, "nobody", 0));
            HideoutTrophyPolicy.RecordExtraction(profile, "dry_meadow", new CapturedRaidFacts { BossesDefeated = { "dry_meadow" }, BossPartsLeft = { "hound_collar" } }.Clone());
            profile = profile.Clone();
            Assert.Null(BossPartPolicy.Roll(Config, profile, "dry_meadow", 0.26));
            Assert.NotNull(BossPartPolicy.Roll(Config, profile, "dry_meadow", 0.24));
            Assert.NotNull(BossPartPolicy.Roll(Config, profile, "swamp", 0.99));
        }

        [Fact]
        public void ALightCountsItsSecondsDown()
        {
            var light = WeaponPartPolicy.Find(Config, "mounted_flashlight");
            Assert.Equal(300, WeaponPartPolicy.ShotsLeft(light, "part:mounted_flashlight"));
            var id = WeaponPartPolicy.UpgradeIdOf(light, 41);
            Assert.Equal(41, WeaponPartPolicy.ShotsLeft(light, id));
            Assert.Equal(id, WeaponPartPolicy.AfterShot(Config, id));
        }

        [Theory]
        [InlineData("silencer", true)]
        [InlineData("sawnoff", false)]
        [InlineData("compensator", false)]
        [InlineData("long_barrel", null)]
        public void SomePartsChangeTheSoundOfTheShot(string partId, bool? quiet)
        {
            WeaponPartPolicy.ShotSound(Parts(partId), out var volume, out var pitch);
            Assert.Equal(quiet == true, volume < 1f);
            Assert.Equal(quiet != null, pitch != 1f);
        }
    }
}
