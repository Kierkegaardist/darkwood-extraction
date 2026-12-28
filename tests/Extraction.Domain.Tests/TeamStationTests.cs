using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class TeamStationTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static MemoryStore Home(params string[] pieces)
        {
            var profile = Make.NewCampaign(1000);
            PeopleRoster.EnsureInitialized(profile);
            profile.Hideout.BuiltFurniture = pieces.Select((type, i) => new HideoutBuiltFurnitureRecord
            {
                FurnitureId = type + i, TypeId = type, Number = i, WorldX = 700, WorldZ = 900 + i * 300, RotationY = 180
            }).ToList();
            for (var i = 1; i <= 3; i++)
                profile.Population.People.Add(new Person { Id = "m" + i, Name = "M" + i, FactionId = TeamPolicy.TeamId, JoinedNumber = i });
            return new MemoryStore(profile);
        }

        [Fact]
        public void MenArePostedInTheHouseOrBehindSandbags()
        {
            var store = Home("barricade_sandbags");
            var team = new TeamService(store, Catalog);
            var config = Catalog.Furniture;
            Person Man(string id) => TeamPolicy.Find(store.Current, id);
            Assert.Null(TeamPolicy.StationOf(config, store.Current, Man("m1")));
            Assert.True(team.SetStation("m1", 60, 450, 90).Success);
            Assert.Equal((60f, 450f, 90f), (Man("m1").Station.X, Man("m1").Station.Z, Man("m1").Station.Yaw));
            Assert.Equal("TAKEN: M1", team.SetStation("m2", 80, 460, 0).Message.Replace("Blocked: ", ""));
            Assert.True(team.SetStation("m1", 80, 460, 0).Success);
            Assert.False(team.SetStation("m2", 5000, 5000, 0).Success);
            Assert.False(team.SetStation("m2", float.NaN, 0, 0).Success);

            // In the yard only where a man would stand to fire over them.
            var bags = store.Current.Hideout.BuiltFurniture[0];
            var stand = HideoutBuildPolicy.StandAt(config.Find(bags.TypeId), bags.WorldX, bags.WorldZ, bags.RotationY);
            Assert.False(team.SetStation("m2", bags.WorldX, bags.WorldZ + 300, 0).Success);
            Assert.True(team.SetStation("m2", stand[0], stand[1], 0).Success);
            Assert.Same(bags.FurnitureId, TeamPolicy.PostAt(config, store.Current, stand[0], stand[1]).FurnitureId);
            Assert.NotNull(TeamPolicy.StationOf(config, store.Current, Man("m2")));
            store.Current.Hideout.BuiltFurniture.Clear();
            Assert.Null(TeamPolicy.StationOf(config, store.Current, Man("m2")));
            Assert.NotNull(Man("m2").Station);

            Assert.True(team.ClearStation("m1").Success);
            Assert.Null(Man("m1").Station);
            Assert.False(team.ClearStation("m1").Success);
            var copy = Man("m2").Clone();
            copy.Station.X += 1;
            Assert.NotEqual(copy.Station.X, Man("m2").Station.X);
        }

        [Fact]
        public void ThePlayerGivesAwayBeds()
        {
            var store = Home("bed_mattress", "bed_cot", "bed_mattress");
            var team = new TeamService(store, Catalog);
            Dictionary<string, string> Beds() => TeamPolicy.AssignBeds(Catalog.Furniture, store.Current).ToDictionary(p => p.Key, p => p.Value.FurnitureId);
            Assert.Equal("bed_cot1", Beds()["m1"]);
            Assert.True(team.ToggleBed("m3", "bed_cot1").Success);
            Assert.Equal("bed_cot1", Beds()["m3"]);
            Assert.Equal(3, Beds().Values.Distinct().Count());

            // Not even a wounded man takes it from him.
            TeamPolicy.Find(store.Current, "m2").WoundedFor = 3;
            Assert.Equal("bed_cot1", Beds()["m3"]);
            Assert.True(team.ToggleBed("m1", "bed_cot1").Success);
            Assert.Equal(("bed_cot1", string.Empty), (Beds()["m1"], TeamPolicy.Find(store.Current, "m3").BedId));
            Assert.True(team.ToggleBed("m1", "bed_cot1").Success);
            Assert.Equal("bed_cot1", Beds()["m2"]);
            Assert.False(team.ToggleBed("m1", "nothing").Success);

            // A bed that is gone.
            Assert.True(team.ToggleBed("m1", "bed_mattress2").Success);
            store.Current.Hideout.BuiltFurniture.RemoveAt(2);
            Assert.Equal(2, Beds().Count);
        }

        [Fact]
        public void ThePlayerCanClaimAnyBedAndSwapItWithTheTeam()
        {
            var store = Home("bed_own", "bed_cot", "bed_mattress");
            var team = new TeamService(store, Catalog);
            var build = new HideoutBuildService(store, Catalog);
            var config = Catalog.Furniture;

            // Default player bed is the starter personal bed, excluded from team beds.
            var cotId = store.Current.Hideout.BuiltFurniture.Single(b => b.TypeId == "bed_cot").FurnitureId;
            var ownId = store.Current.Hideout.BuiltFurniture.Single(b => b.TypeId == "bed_own").FurnitureId;
            Assert.Equal(ownId, HideoutBuildPolicy.PlayerBed(config, store.Current).FurnitureId);
            Assert.Equal(2, HideoutBuildPolicy.TeamBeds(config, store.Current).Count);
            Assert.Equal(0, TeamPolicy.FreeBeds(config, store.Current));
            Assert.False(team.ToggleBed("m1", ownId).Success);

            // Assign a teammate to bed_cot, then claim bed_cot for the player.
            Assert.True(team.ToggleBed("m1", cotId).Success);
            Assert.True(team.SetPlayerBed(cotId).Success);
            Assert.Equal(cotId, HideoutBuildPolicy.PlayerBed(config, store.Current).FurnitureId);
            Assert.Equal(string.Empty, TeamPolicy.Find(store.Current, "m1").BedId);
            Assert.Equal(2, HideoutBuildPolicy.TeamBeds(config, store.Current).Count);
            Assert.Contains(HideoutBuildPolicy.TeamBeds(config, store.Current), b => b.FurnitureId == ownId);
            Assert.DoesNotContain(HideoutBuildPolicy.TeamBeds(config, store.Current), b => b.FurnitureId == cotId);
            Assert.Equal("BED", HideoutBuildPolicy.LabelOf(config, store.Current, store.Current.Hideout.BuiltFurniture.Single(b => b.FurnitureId == ownId)));
            Assert.False(team.ToggleBed("m1", cotId).Success);
            Assert.True(team.ToggleBed("m1", ownId).Success);
            Assert.Equal("ALREADY YOUR BED", team.SetPlayerBed(cotId).Message);

            // Scrapping the claimed bed while no free team bed remains is refused.
            Assert.Equal("Bed in use.", build.Scrap(cotId).Message);

            // With enough extra beds free for all 3 members, scrapping the claimed bed clears PlayerBedId and falls back to bed_own.
            store.Current.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed_mattress/9", TypeId = "bed_mattress", Number = 9, WorldX = 0f, WorldZ = 0f });
            store.Current.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed_mattress/10", TypeId = "bed_mattress", Number = 10, WorldX = 200f, WorldZ = 0f });
            Assert.True(build.Scrap(cotId).Success);
            Assert.Equal(string.Empty, store.Current.Hideout.PlayerBedId);
            Assert.Equal(ownId, HideoutBuildPolicy.PlayerBed(config, store.Current).FurnitureId);
        }

        [Fact]
        public void TraderSpotCanBeMovedAnywhereInYardAndReset()
        {
            var store = Home();
            var team = new TeamService(store, Catalog);
            Assert.Null(store.Current.Hideout.MerchantSpot);
            Assert.Equal("ALREADY DEFAULT", team.ClearMerchantSpot().Message);

            // Indoors and in the yard both work.
            Assert.True(team.SetMerchantSpot(400f, 100f, 90f).Success);
            Assert.Equal((400f, 100f, 90f), (store.Current.Hideout.MerchantSpot.X, store.Current.Hideout.MerchantSpot.Z, store.Current.Hideout.MerchantSpot.Yaw));
            Assert.True(team.SetMerchantSpot(360f, 820f, 180f).Success);
            Assert.Equal((360f, 820f, 180f), (store.Current.Hideout.MerchantSpot.X, store.Current.Hideout.MerchantSpot.Z, store.Current.Hideout.MerchantSpot.Yaw));

            // Out of yard and inside a wall are rejected.
            Assert.Equal("OUTSIDE YARD", team.SetMerchantSpot(5000f, 5000f, 0f).Message);
            Assert.Equal("WALL", team.SetMerchantSpot(224f, 256f, 0f).Message);
            Assert.Equal("INVALID SPOT", team.SetMerchantSpot(float.NaN, 0f, 0f).Message);

            Assert.True(team.ClearMerchantSpot().Success);
            Assert.Null(store.Current.Hideout.MerchantSpot);
        }
    }
}
