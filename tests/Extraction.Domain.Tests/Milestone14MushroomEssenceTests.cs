using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public sealed class Milestone14MushroomEssenceTests
    {
        private readonly ContentCatalog _catalog = Content.Load();
        private readonly MemoryStore _store;

        public Milestone14MushroomEssenceTests()
        {
            var profile = Make.NewCampaign(500);
            profile.Hideout.GeneratorOn = true;
            profile.Hideout.GeneratorFuelUnits = 50;
            profile.Hideout.RawEssence = 0;
            profile.Hideout.CookedEssence = 0;
            _store = new MemoryStore(profile);
        }

        private HideoutActionService Service => new HideoutActionService(_store, _catalog, new GeneratorFuelService(), new OvenPerkService());
        private HideoutState Hideout => _store.Current.Hideout;

        [Fact]
        public void AllSpecimensAreNonSellableExcludedFromPouchAndInsuranceAndNoArbitrage()
        {
            var specimens = _catalog.Items.Items.Where(i => i.Category == "essence").ToList();
            Assert.Equal(13, specimens.Count);
            Assert.All(specimens, s =>
            {
                Assert.False(s.Sellable);
                Assert.Equal(0, s.BaseBuyPrice);
                Assert.Equal(0, s.BaseSellPrice);
                var item = Make.Item(s.TypeId);
                Assert.False(SecurePouchEligibilityPolicy.CanStore(item, _catalog, out _));
                Assert.False(RaidInsurancePolicy.IsEligible(item, _catalog));
            });
            Assert.Equal(0, _catalog.FindItem("mushroom_rotten").EssenceValue);
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        [Fact]
        public void CooksSpecimensClosestToSpoilingFirst()
        {
            var home = _store.Current.HomeInventory;
            var fresh = Make.Item("exp_mushroom", 1, durability: 850f);
            var nearRot = Make.Item("exp_mushroom", 1, durability: 120f);
            var nightFresh = Make.Item("exp_nightMushroom", 1, durability: 800f);
            InventoryOperations.SetSlot(home.Stash, 0, fresh);
            InventoryOperations.SetSlot(home.Stash, 1, nightFresh);
            InventoryOperations.SetSlot(home.PlayerInventory, 0, nearRot);

            Assert.Equal(4, HideoutActionService.CountSpecimenEssence(home, _catalog));

            var quote = Service.QuoteCookEssenceBatch(_store.Current, home);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal(3, quote.EssenceOutput);
            Assert.Equal(0, quote.EssenceCost);
            Assert.Equal(10, quote.ResolvedFuelCost);

            var result = Service.CookEssenceBatch(home);
            Assert.True(result.Success, result.Feedback);
            Assert.True(result.RequiresInventoryRefresh);
            Assert.Equal(3, Hideout.CookedEssence);
            Assert.Equal(40, Hideout.GeneratorFuelUnits);

            // Near-rot mushroom (120) + night mushroom (800) = 3 essence consumed; fresh mushroom (850) stays.
            var remaining = InventoryOperations.EnumerateItems(_store.Current.HomeInventory).ToList();
            var kept = Assert.Single(remaining, i => i.TypeId == "exp_mushroom");
            Assert.Equal(850f, kept.Durability);
            Assert.DoesNotContain(remaining, i => i.TypeId == "exp_nightMushroom");
        }

        [Fact]
        public void SingleFourEssenceSwampMushroomCooksAsOneBatch()
        {
            var home = _store.Current.HomeInventory;
            InventoryOperations.SetSlot(home.PlayerInventory, 0, Make.Item("exp_bio3_nightMushroom_01", 1, durability: 600f));

            var quote = Service.QuoteCookEssenceBatch(_store.Current, home);
            Assert.True(quote.Allowed);
            Assert.Equal(4, quote.EssenceOutput);
            Assert.Equal(0, quote.EssenceCost);

            var result = Service.CookEssenceBatch(home);
            Assert.True(result.Success, result.Feedback);
            Assert.Equal(4, Hideout.CookedEssence);
            Assert.DoesNotContain(InventoryOperations.EnumerateItems(_store.Current.HomeInventory), i => i.TypeId == "exp_bio3_nightMushroom_01");
        }

        [Fact]
        public void TopsUpSpecimenBatchFromBankedRawEssence()
        {
            Hideout.RawEssence = 2;
            var home = _store.Current.HomeInventory;
            InventoryOperations.SetSlot(home.Stash, 0, Make.Item("exp_meat_mutated", 1, durability: 500f));

            var quote = Service.QuoteCookEssenceBatch(_store.Current, home);
            Assert.True(quote.Allowed);
            Assert.Equal(2, quote.EssenceCost);
            Assert.Equal(3, quote.EssenceOutput);

            var result = Service.CookEssenceBatch(home);
            Assert.True(result.Success, result.Feedback);
            Assert.Equal(0, Hideout.RawEssence);
            Assert.Equal(3, Hideout.CookedEssence);
            Assert.DoesNotContain(InventoryOperations.EnumerateItems(_store.Current.HomeInventory), i => i.TypeId == "exp_meat_mutated");
        }

        [Fact]
        public void RottenMushroomAndEmptyHomeAreRefused()
        {
            var home = _store.Current.HomeInventory;
            InventoryOperations.SetSlot(home.PlayerInventory, 0, Make.Item("mushroom_rotten", 2));

            Assert.Equal(0, HideoutActionService.CountSpecimenEssence(home, _catalog));
            var quote = Service.QuoteCookEssenceBatch(_store.Current, home);
            Assert.False(quote.Allowed);
            Assert.Contains("Forage mushrooms", quote.RefusalReason);

            var result = Service.CookEssenceBatch(home);
            Assert.False(result.Success);
            Assert.Equal(50, Hideout.GeneratorFuelUnits);
        }

        [Theory]
        [InlineData(0, false, false, false, false)]
        [InlineData(0, false, true, false, false)]
        [InlineData(1, true, false, false, false)]
        [InlineData(1, false, false, true, false)]
        [InlineData(1, false, false, false, true)]
        [InlineData(2, true, true, true, true)]
        public void ExtractionEssenceIsFeatOnlyAndCappedAtTwo(int expected, bool hvt, bool transmission, bool vault, bool nightfall)
        {
            var profile = Make.WithRun(Make.NewCampaign(0), RunOutcomeKind.Extracted);
            profile.ActiveRun.ConditionId = RaidConditionService.ClearId;
            profile.ActiveRun.CapturedFacts = new CapturedRaidFacts
            {
                HvtDefeated = hvt,
                LastTransmissionIntercepted = transmission,
                VaultsUnlocked = vault ? 1 : 0,
                NightfallReached = nightfall
            };
            var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var report);
            Assert.Equal((expected, expected), (report.RawEssenceEarned, after.Hideout.RawEssence));
        }
    }
}
