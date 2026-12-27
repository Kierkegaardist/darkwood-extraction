using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class HideoutFarmTests
    {
        private const string Odd = "exp_mushroom";
        private const string Forest = "exp_bio2_mushroom_01";
        private static readonly ContentCatalog Catalog = Content.Load();

        private static CampaignProfile Campaign(int beds, bool farmer = false)
        {
            var profile = Make.NewCampaign(1000);
            PeopleRoster.EnsureInitialized(profile);
            for (var i = 0; i < beds; i++)
                profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/farm_mushrooms/" + (i + 1), TypeId = "farm_mushrooms", Number = i + 1 });
            if (farmer)
            {
                profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed_mattress/1", TypeId = "bed_mattress" });
                Assert.True(TeamPolicy.Join(Catalog, profile, profile.Population.People.First(p => p.FactionId == string.Empty), 0));
                TeamPolicy.Members(profile)[0].Duty = TeamPolicy.DutyFarm;
            }
            return profile;
        }

        private static void Give(CampaignProfile profile, string typeId, int amount)
        {
            Assert.Equal(0, InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item(typeId, amount), Catalog));
        }

        private static int Home(CampaignProfile profile, string typeId)
        {
            return InventoryOperations.CountItems(InventoryOperations.EnumerateItems(profile.HomeInventory), typeId);
        }

        private static CampaignProfile Raid(MemoryStore store, string run)
        {
            return store.ApplyProfileMutation(p =>
            {
                PeopleRoster.AfterRaid(p, new CapturedRaidFacts(), run, true, Catalog);
                return p;
            }, store.Current.CampaignRevision);
        }

        [Fact]
        public void ABedIsPlantedOnceAndBearsAgainAndAgain()
        {
            var profile = Campaign(1);
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var id = FarmPolicy.Beds(Catalog.Furniture, profile)[0].FurnitureId;
            Assert.StartsWith("NEEDS 1 MUSHROOM", service.UseFarm(id).Message);
            store.ApplyProfileMutation(p => { Give(p, Odd, 1); return p; }, store.Current.CampaignRevision);
            Assert.True(service.UseFarm(id).Success);
            Assert.Equal(0, Home(store.Current, Odd));
            var crop = Catalog.Furniture.Crops.Find(c => c.TypeId == Odd);
            for (var round = 1; round <= 2; round++)
            {
                for (var i = 0; i < crop.Raids; i++)
                {
                    Assert.False(service.UseFarm(id).Success);
                    Raid(store, "r" + round + i);
                }
                Assert.Equal(FarmPolicy.Ripe, FarmPolicy.StageOf(Catalog.Furniture, FarmPolicy.Beds(Catalog.Furniture, store.Current)[0]));
                Assert.True(service.UseFarm(id).Success);
                Assert.Equal(round * crop.Yield, Home(store.Current, Odd));
            }
        }

        [Fact]
        public void ABetterKindTakesTheBedAndTheOldOneComesBack()
        {
            var profile = Campaign(1);
            Give(profile, Odd, 1);
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var id = FarmPolicy.Beds(Catalog.Furniture, profile)[0].FurnitureId;
            Assert.True(service.UseFarm(id).Success);
            store.ApplyProfileMutation(p => { Give(p, Forest, 1); return p; }, store.Current.CampaignRevision);
            Assert.True(service.UseFarm(id).Success);
            Assert.Equal((1, 0, Forest), (Home(store.Current, Odd), Home(store.Current, Forest), FarmPolicy.Beds(Catalog.Furniture, store.Current)[0].CropTypeId));
            Assert.False(service.UseFarm(id).Success);
        }

        [Fact]
        public void AFarmerPicksAndPlantsWhileThePlayerIsAway()
        {
            var profile = Campaign(3, true);
            Give(profile, Odd, 3);
            var store = new MemoryStore(profile);
            Raid(store, "a");
            var beds = FarmPolicy.Beds(Catalog.Furniture, store.Current);
            Assert.Equal(Catalog.Furniture.BedsPerFarmer, beds.Count(b => b.CropTypeId == Odd));
            Raid(store, "b");
            Raid(store, "c");
            var crop = Catalog.Furniture.Crops.Find(c => c.TypeId == Odd);
            Assert.True(Home(store.Current, Odd) >= crop.Yield + Catalog.Furniture.FarmerYield);
        }

        [Fact]
        public void OrdinaryMushroomsAreFoodAndTheOthersAreForLeveling()
        {
            Assert.All(Catalog.Furniture.Crops, c =>
            {
                var item = Catalog.FindItem(c.TypeId);
                Assert.Equal(("food", 0, false), (item.Category, item.EssenceValue, item.Sellable));
                Assert.Contains(Catalog.Team.Foods, f => f.TypeId == c.TypeId);
            });
            foreach (var night in new[] { "exp_nightMushroom", "exp_bio2_nightMushroom_01", "exp_bio3_nightMushroom_01" })
            {
                Assert.True(Catalog.FindItem(night).EssenceValue > 0);
                Assert.DoesNotContain(Catalog.Furniture.Crops, c => c.TypeId == night);
            }
            Assert.All(Catalog.Team.Foods, f => Assert.NotNull(Catalog.FindItem(f.TypeId)));
        }

        [Fact]
        public void AMealTakesThePlainFoodFirstAndNothingThatIsNotNeeded()
        {
            var profile = Campaign(0);
            Give(profile, Odd, 1);
            Give(profile, "bread", 1);
            Give(profile, "soup_01", 1);
            Assert.Equal(7, TeamPolicy.CountPortions(Catalog, profile));
            Assert.Equal(new[] { Odd, "bread" }, TeamPolicy.PlanMeal(Catalog, profile, 3).Select(m => m.Key));
            // The jar is enough for four, so the mushroom stays.
            Assert.Equal(new[] { "soup_01" }, TeamPolicy.PlanMeal(Catalog, profile, 4).Select(m => m.Key));
            Assert.Null(TeamPolicy.PlanMeal(Catalog, profile, 8));
        }
    }
}
