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
    public class TripTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static CampaignProfile Campaign(int men)
        {
            var profile = Make.NewCampaign(1000);
            profile.CreatedUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            PeopleRoster.EnsureInitialized(profile);
            for (var i = 0; i < men; i++)
                profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed_mattress/" + i, TypeId = "bed_mattress" });
            foreach (var person in profile.Population.People.FindAll(p => p.FactionId == string.Empty).Take(men).ToList())
            {
                Assert.True(TeamPolicy.Join(Catalog, profile, person, 0));
                person.Traits.Clear();
            }
            return profile;
        }

        private static void Arm(Person man)
        {
            man.Weapon = Make.Item("weapon_shotgun_02_pumpAction");
            man.Rounds = 24;
        }

        private static List<string> Raid(CampaignProfile profile, string run, bool extracted = true, params PersonFate[] fates)
        {
            return PeopleRoster.AfterRaid(profile, new CapturedRaidFacts { People = fates.ToList() }, run, true, Catalog, extracted);
        }

        [Fact]
        public void EveryTripLeadsToAKnownSectorAndFindsKnownItems()
        {
            Assert.Equal(Catalog.Raids.Raids.Select(r => r.SectorId).OrderBy(s => s), Catalog.Team.Trips.Select(t => t.SectorId).OrderBy(s => s));
            Assert.True(Catalog.Team.TripMen > 0 && Catalog.Team.MissingRaids > 0);
            foreach (var trip in Catalog.Team.Trips)
            {
                Assert.True(trip.Raids > 0 && trip.Strength > 0, trip.SectorId);
                Assert.InRange(trip.WoundChance, 0.01f, 0.4f);
                foreach (var task in Catalog.Team.TripTasks)
                {
                    var finds = trip.FindsFor(task);
                    Assert.True(task.FindsPerMan == 0 ? finds.Count == 0 : finds.Count > 0, trip.SectorId + " " + task.Id);
                    Assert.True(finds.All(f => Catalog.FindItem(f.TypeId) != null && f.Amount > 0 && f.Weight > 0), trip.SectorId + " " + task.Id);
                }
                Assert.All(trip.Finds, f => Assert.Contains(Catalog.Team.TripTasks, t => t.Id == f.TaskId));
            }
        }

        [Fact]
        public void EveryTaskCanBeEquipped()
        {
            Assert.Equal(6, Catalog.Team.TripTasks.Select(t => t.Id).Distinct().Count());
            foreach (var task in Catalog.Team.TripTasks)
            {
                Assert.True(task.Label.Length > 0 && task.Strength > 0f, task.Id);
                Assert.True(task.Tools.All(id => id == TripTask.AnyGun || Catalog.Team.Find(id)?.IsGun == false), task.Id);
                Assert.True(!task.NeedsTool || task.Tools.Count > 0, task.Id);
            }
            foreach (var supply in Catalog.Team.TripSupplies)
            {
                Assert.NotNull(Catalog.FindItem(supply.TypeId));
                Assert.True(supply.Tasks.All(id => Catalog.Team.TripTasks.Exists(t => t.Id == id)), supply.TypeId);
                Assert.True(supply.Finds > 0 || supply.Wound < 1f || supply.Missing < 1f, supply.TypeId);
            }
        }

        private static TripTask Task(string id)
        {
            var task = TripPolicy.TaskOf(Catalog.Team, id);
            Assert.Equal(id, task.Id);
            return task;
        }

        [Fact]
        public void ToolsSuppliesAndSkillHelpWithTheirTaskOnly()
        {
            var men = TeamPolicy.Members(Campaign(2));
            men.ForEach(Arm);
            var trip = TripPolicy.Find(Catalog.Team, "dry_meadow");
            int Finds(string task, params string[] supplies) => TripPolicy.OddsOf(Catalog.Team, trip, men, Task(task), supplies).Finds;
            Assert.Equal((2, 6, 8), (Finds("logging"), Finds("hunting"), Finds("scavenge")));
            men[0].Melee = Make.Item("axe");
            Assert.Equal((5, 6, 8), (Finds("logging"), Finds("hunting"), Finds("scavenge")));
            Assert.Equal((5, 10), (Finds("logging", "beartrap"), Finds("hunting", "beartrap", "beartrap")));
            men[0].TripsDone["logging"] = 2;
            men[1].TripsDone["logging"] = 50;
            Assert.Equal((5 + 1 + 2, 6), (Finds("logging"), Finds("hunting")));
            men[1].Rounds = TripPolicy.RoundsPerRaid - 1;
            Assert.Equal(4, Finds("hunting"));

            var bare = TripPolicy.OddsOf(Catalog.Team, trip, men, Task("scouting"));
            var ready = TripPolicy.OddsOf(Catalog.Team, trip, men, Task("scouting"), new[] { "flare", "armor_light" });
            Assert.Equal(0, bare.Finds);
            Assert.True(ready.Wound < bare.Wound && ready.Missing < bare.Missing);
            Assert.InRange(bare.Effect, 0.5f, 0.8f);
            men[0].Traits.Add(PeopleRoster.Scout);
            Assert.True(TripPolicy.OddsOf(Catalog.Team, trip, men, Task("scouting")).Effect > bare.Effect);
            Assert.Equal(0f, TripPolicy.OddsOf(Catalog.Team, trip, men, Task("logging")).Effect);
        }

        [Fact]
        public void SuppliesLeaveTheStashAndComeBackUnlessUsedUp()
        {
            var profile = Campaign(3);
            void Put(string id, int amount) => InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item(id, amount), Catalog);
            int Home(CampaignProfile p, string id) => InventoryOperations.CountItems(InventoryOperations.EnumerateItems(p.HomeInventory), id);
            Put("beartrap", 1);
            Put("flare", 3);
            int traps = Home(profile, "beartrap"), flares = Home(profile, "flare");
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var ids = TeamPolicy.Members(profile).Select(p => p.Id).ToList();
            Assert.Contains("Needs", service.FindTripRefusal(profile, "dry_meadow", ids, "hunting"));
            Assert.Contains("Needs", service.FindTripRefusal(profile, "dry_meadow", ids, "logging"));
            Assert.Contains("No use", service.FindTripRefusal(profile, "dry_meadow", ids, "parts", new[] { "beartrap" }));
            Assert.Contains("Too many", service.FindTripRefusal(profile, "dry_meadow", ids.Take(1).ToList(), "hunting", new[] { "beartrap", "flare" }));
            Assert.Contains("Not enough", service.FindTripRefusal(profile, "dry_meadow", ids, "hunting", Enumerable.Repeat("beartrap", traps + 1).ToList()));

            Assert.True(service.SendOnTrip("dry_meadow", ids, "hunting", new[] { "beartrap", "flare" }).Success);
            Assert.Equal((traps - 1, flares - 1), (Home(store.Current, "beartrap"), Home(store.Current, "flare")));
            Assert.All(TeamPolicy.Members(store.Current), p => Assert.Equal("hunting", p.TripTask));
            Assert.True(service.CallBack("dry_meadow").Success);
            Assert.Equal((traps, flares), (Home(store.Current, "beartrap"), Home(store.Current, "flare")));

            // Until a run on which nobody goes missing.
            for (var run = 0; ; run++)
            {
                Assert.True(run < 50);
                var sent = new MemoryStore(store.Current.Clone());
                Assert.True(new TeamService(sent, Catalog).SendOnTrip("dry_meadow", ids, "hunting", new[] { "beartrap", "flare" }).Success);
                var after = sent.Current.Clone();
                var lines = Raid(after, "s" + run);
                var trapper = TeamPolicy.Find(after, ids[0]);
                Assert.Equal(trapper.MissingFor > 0 ? traps - 1 : traps, Home(after, "beartrap"));
                if (TeamPolicy.Members(after).Exists(p => p.MissingFor > 0))
                    continue;
                Assert.Equal(flares - 1, Home(after, "flare"));
                Assert.All(TeamPolicy.Members(after), p => Assert.Equal((0, 1, string.Empty), (p.TripGear.Count, p.TripsDone["hunting"], p.TripTask)));
                Assert.Equal(lines.Contains("HUNTED: DRY MEADOW"), TripPolicy.IsHunted(after, "dry_meadow"));
                break;
            }
        }

        [Fact]
        public void WhatScoutsSawIsGoodForOneRaidThere()
        {
            var scouted = 0;
            for (var run = 0; run < 40; run++)
            {
                var profile = Campaign(2);
                foreach (var man in TeamPolicy.Members(profile))
                {
                    Arm(man);
                    man.TripSector = "dry_meadow";
                    man.TripTask = "scouting";
                    man.TripRaids = 1;
                }
                var lines = Raid(profile, "i" + run);
                Assert.DoesNotContain(lines, l => l.Contains(": +"));
                if (!TripPolicy.IsScouted(profile, "dry_meadow"))
                    continue;
                scouted++;
                Assert.Contains("SCOUTED: DRY MEADOW", lines);
                Assert.True(TripPolicy.IsScouted(profile.Clone(), "dry_meadow"));
                PeopleRoster.AfterRaid(profile, new CapturedRaidFacts { SectorId = "swamp" }, "x", true, Catalog, true);
                Assert.True(TripPolicy.IsScouted(profile, "dry_meadow"));
                PeopleRoster.AfterRaid(profile, new CapturedRaidFacts { SectorId = "dry_meadow" }, "y", true, Catalog, true);
                Assert.False(TripPolicy.IsScouted(profile, "dry_meadow"));
            }
            Assert.InRange(scouted, 15, 38);
        }

        [Fact]
        public void StrongerPartiesFindMoreAndLoseFewer()
        {
            var men = TeamPolicy.Members(Campaign(3));
            var trip = TripPolicy.Find(Catalog.Team, "old_woods");
            var weak = TripPolicy.OddsOf(Catalog.Team, trip, men.Take(1).ToList());
            var bare = TripPolicy.OddsOf(Catalog.Team, trip, men);
            men.ForEach(Arm);
            var armed = TripPolicy.OddsOf(Catalog.Team, trip, men);
            Assert.True(weak.Strength < bare.Strength && bare.Strength < armed.Strength);
            Assert.True(weak.Missing > bare.Missing && bare.Missing > armed.Missing);
            Assert.True(bare.Wound > armed.Wound && bare.Finds < armed.Finds && bare.Rescue < armed.Rescue);
            men[0].Rounds = 0;
            Assert.True(TripPolicy.OddsOf(Catalog.Team, trip, men).Strength < armed.Strength);
            Assert.Equal(0, TripPolicy.OddsOf(Catalog.Team, trip, new List<Person>()).Finds);
        }

        [Fact]
        public void AwayMenAreNeitherAtHomeNorInTheSquad()
        {
            var store = new MemoryStore(Campaign(4));
            var service = new TeamService(store, Catalog);
            var ids = TeamPolicy.Members(store.Current).Select(p => p.Id).ToList();
            Assert.True(service.SetSquad(ids[0], true).Success);
            Assert.True(service.SetDuty(ids[1], TeamPolicy.DutyGuard).Success);
            Assert.False(service.SendOnTrip("dry_meadow", new List<string>()).Success);
            Assert.False(service.SendOnTrip("dry_meadow", ids).Success);
            Assert.False(service.SendOnTrip("swamp", ids.Take(1).ToList()).Success);
            Assert.True(service.SendOnTrip("dry_meadow", ids.Take(2).ToList()).Success);
            Assert.Empty(TeamPolicy.Squad(store.Current));
            Assert.Empty(TeamPolicy.OnDuty(store.Current, TeamPolicy.DutyGuard));
            Assert.Equal(0, TeamPolicy.FreeBeds(Catalog.Furniture, store.Current));
            Assert.False(service.SetSquad(ids[0], true).Success);
            Assert.False(service.Dismiss(ids[0]).Success);
            Assert.Contains("already", service.FindTripRefusal(store.Current, "dry_meadow", ids.Skip(2).Take(1).ToList()));
            Assert.Contains("away", service.FindTripRefusal(store.Current, "silent_forest", ids.Take(1).ToList()));

            Assert.True(service.CallBack("dry_meadow").Success);
            Assert.Single(TeamPolicy.OnDuty(store.Current, TeamPolicy.DutyGuard));
            Assert.False(service.CallBack("dry_meadow").Success);
        }

        [Fact]
        public void PartiesComeBackInTimeWithWhatTheyFound()
        {
            int missing = 0, wounded = 0;
            for (var run = 0; run < 150; run++)
            {
                var profile = Campaign(2);
                var men = TeamPolicy.Members(profile);
                foreach (var man in men)
                {
                    Arm(man);
                    man.TripSector = "old_woods";
                    man.TripRaids = 2;
                }
                Assert.DoesNotContain(Raid(profile, "a" + run), l => l.Contains(": +"));
                Assert.All(men, m => Assert.Equal(1, m.TripRaids));
                var store = new MemoryStore(profile);
                Assert.False(new TeamService(store, Catalog).CanCallBack(store.Current, "old_woods"));
                var before = InventoryOperations.EnumerateItems(profile.HomeInventory).Sum(i => i.Amount) + profile.OverflowItems.Sum(i => i.Amount);
                var lines = Raid(profile, "b" + run);
                Assert.All(men, m => Assert.True(m.Rounds < 24 && m.Rounds >= 12));
                var gone = men.FindAll(m => m.MissingFor > 0);
                Assert.All(gone, m => Assert.Equal((Catalog.Team.MissingRaids, "old_woods", 0), (m.MissingFor, m.TripSector, m.Raids)));
                Assert.All(men.Except(gone), m => Assert.Equal((string.Empty, 0, 1), (m.TripSector, m.TripRaids, m.Raids)));
                if (gone.Count < 2)
                {
                    Assert.Contains(lines, l => l.StartsWith("OLD WOODS, ") && l.Contains(": +"));
                    Assert.True(InventoryOperations.EnumerateItems(profile.HomeInventory).Sum(i => i.Amount) + profile.OverflowItems.Sum(i => i.Amount) > before);
                }
                missing += gone.Count;
                wounded += men.Count(m => m.WoundedFor > 0);
            }
            Assert.InRange(missing, 5, 100);
            Assert.InRange(wounded, 20, 150);
        }

        [Fact]
        public void MissingMenAreLostUnlessSomeoneFindsThem()
        {
            var profile = Campaign(2);
            var men = TeamPolicy.Members(profile);
            void Lose(Person man)
            {
                man.TripSector = "dry_meadow";
                man.MissingFor = 3;
            }
            men.ForEach(Lose);
            Assert.Equal(2, TripPolicy.MissingIn(profile, "dry_meadow").Count);

            // Found, but the player did not get out: another raid does not count against the man.
            Raid(profile, "1", false, new PersonFate { PersonId = men[0].Id, Rescued = true });
            Assert.Equal((3, 2), (men[0].MissingFor, men[1].MissingFor));
            var lines = Raid(profile, "2", true, new PersonFate { PersonId = men[0].Id, Rescued = true, Shots = 0 });
            Assert.Contains("FOUND: " + men[0].Name, lines);
            Assert.False(TripPolicy.IsAway(men[0]));
            Assert.Equal(1, men[0].WoundedFor);
            Assert.Contains("LOST: " + men[1].Name, Raid(profile, "3"));
            Assert.Single(TeamPolicy.Members(profile));

            Lose(men[0]);
            men[0].WoundedFor = 0;
            Assert.Contains("KILLED: " + men[0].Name, Raid(profile, "4", false, new PersonFate { PersonId = men[0].Id, Rescued = true, Dead = true }));
            Assert.Empty(TeamPolicy.Members(profile));
        }

        [Fact]
        public void TheNextPartyMayBringAMissingManHome()
        {
            var found = 0;
            for (var run = 0; run < 60; run++)
            {
                var profile = Campaign(3);
                var men = TeamPolicy.Members(profile);
                men[0].TripSector = "dry_meadow";
                men[0].MissingFor = 3;
                foreach (var man in men.Skip(1))
                {
                    Arm(man);
                    man.TripSector = "dry_meadow";
                    man.TripRaids = 1;
                }
                var lines = Raid(profile, "r" + run);
                var isBack = !TripPolicy.IsAway(men[0]);
                Assert.Equal(isBack, lines.Contains("FOUND: " + men[0].Name));
                Assert.Equal(isBack ? 0 : 2, men[0].MissingFor);
                found += isBack ? 1 : 0;
            }
            Assert.InRange(found, 20, 50);
        }
    }
}
