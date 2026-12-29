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
    public class TeamTests
    {
        private const string Shotgun = "weapon_shotgun_02_pumpAction";
        private const string Shell = "ammo_single_shotgun";
        private const string Smg = "weapon_submachine_01_full";
        private const string Magazine = "ammo_clip_smallCal";
        private static readonly ContentCatalog Catalog = Content.Load();

        private static CampaignProfile Campaign(int beds, int men, int credits = 1000)
        {
            var profile = Make.NewCampaign(credits);
            profile.CreatedUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            PeopleRoster.EnsureInitialized(profile);
            for (var i = 0; i < beds; i++)
                AddBed(profile, "bed_mattress");
            foreach (var person in Outsiders(profile).Take(men).ToList())
                Assert.True(TeamPolicy.Join(Catalog, profile, person, 0));
            return profile;
        }

        private static void AddBed(CampaignProfile profile, string typeId)
        {
            profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/" + typeId + "/" + profile.Hideout.BuiltFurniture.Count, TypeId = typeId });
        }

        private static List<Person> Outsiders(CampaignProfile profile)
        {
            return profile.Population.People.FindAll(p => p.FactionId == string.Empty);
        }

        private static string Stash(CampaignProfile profile, string typeId, int amount = 1, int ammo = 0)
        {
            var item = Make.Item(typeId, amount, ammo: ammo);
            var slot = Enumerable.Range(0, 44).First(i => profile.HomeInventory.Stash.Slots.All(s => s.Index != i || s.Item == null));
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, slot, item);
            return item.InstanceId;
        }

        private static int Home(MemoryStore store, string typeId)
        {
            return InventoryOperations.CountItems(InventoryOperations.EnumerateItems(store.Current.HomeInventory), typeId);
        }

        private static CapturedRaidFacts Facts(params PersonFate[] fates)
        {
            return new CapturedRaidFacts { People = fates.ToList() };
        }

        [Fact]
        public void SuppliesAreSharedOutInTurns()
        {
            var profile = Campaign(3, 3);
            var team = Catalog.Team;
            var gun = team.Find(Shotgun);
            var men = TeamPolicy.Members(profile);
            men[0].Weapon = Make.Item(Shotgun, 1);
            men[1].Weapon = Make.Item(Shotgun, 1);
            men[1].InSquad = true;
            Stash(profile, Shell, 3);
            Stash(profile, team.BandageTypeId, 4);
            InventoryOperations.SetSlot(profile.HomeInventory.PlayerInventory, 0, Make.Item(Shell, 5));
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var done = service.SupplyAll();
            Assert.True(done.Success, done.Message);
            men = TeamPolicy.Members(store.Current);
            // Squad first, and what the player carries is not touched.
            Assert.Equal((gun.RoundsPerItem, 2 * gun.RoundsPerItem, 0), (men[0].Rounds, men[1].Rounds, men[2].Rounds));
            Assert.Equal((1, 2, 1), (men[0].Bandages, men[1].Bandages, men[2].Bandages));
            Assert.Equal((5, 0), (Home(store, Shell), Home(store, team.BandageTypeId)));
            Assert.False(service.SupplyAll().Success);
        }

        [Fact]
        public void AutoSupplyFillsUpAfterARaidAndKeepsSome()
        {
            var profile = Campaign(1, 1);
            var team = Catalog.Team;
            TeamPolicy.Members(profile)[0].Weapon = Make.Item(Shotgun, 1);
            Stash(profile, Shell, team.AutoKeepAmmo + 1);
            Stash(profile, team.BandageTypeId, team.AutoKeepBandages + 1);
            Assert.DoesNotContain(PeopleRoster.AfterRaid(profile, Facts(), "a", false, Catalog), l => l.StartsWith("SUPPLIED"));
            var store = new MemoryStore(profile);
            Assert.True(new TeamService(store, Catalog).SetAutoSupply(true).Success);
            var after = store.Current.Clone();
            Assert.True(after.Population.AutoSupply);
            Assert.Contains(PeopleRoster.AfterRaid(after, Facts(), "b", false, Catalog), l => l.StartsWith("SUPPLIED"));
            Assert.Equal((team.Find(Shotgun).RoundsPerItem, 1), (TeamPolicy.Members(after)[0].Rounds, TeamPolicy.Members(after)[0].Bandages));
            Assert.Empty(PeopleRoster.AfterSiege(after, null, Catalog));
        }

        [Fact]
        public void AutoSupplyCanBeSetBeforeTheFirstRaid()
        {
            var profile = Make.NewCampaign(100);
            profile.Population = null;
            var store = new MemoryStore(profile);
            Assert.True(new TeamService(store, Catalog).SetAutoSupply(true).Success);
            Assert.True(store.Current.Population.AutoSupply);
        }

        [Fact]
        public void ARehiredManBringsANewWeapon()
        {
            var profile = Campaign(1, 1);
            var id = TeamPolicy.Members(profile)[0].Id;
            var store = new MemoryStore(profile);
            string Rehire()
            {
                Assert.True(new TeamService(store, Catalog).Dismiss(id).Success);
                var again = store.Current.Clone();
                Assert.True(TeamPolicy.Join(Catalog, again, again.Population.People.First(p => p.Id == id), 0, Shotgun));
                store.ApplyProfileMutation(_ => again, store.Current.CampaignRevision);
                return TeamPolicy.Members(again).First(m => m.Id == id).Weapon.InstanceId;
            }
            Assert.NotEqual(Rehire(), Rehire());
        }

        [Fact]
        public void EveryTeamWeaponIsAKnownItemAndGunsHaveKnownAmmo()
        {
            var team = Catalog.Team;
            Assert.True(team.SquadSize > 0 && team.RecruitCredits > 0 && team.Health > 0);
            Assert.Equal(team.Weapons.Count, team.Weapons.Select(w => w.TypeId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var weapon in team.Weapons)
            {
                Assert.NotNull(Catalog.FindItem(weapon.TypeId));
                Assert.True(weapon.Damage > 0, weapon.TypeId);
                // The plain villager is the gunman, and also shows every melee weapon that no other model holds.
                Assert.Equal(weapon.IsGun || ArmsPolicy.FindMelee(Catalog.Arms, weapon.TypeId) != null, PeopleRoster.IsGunman(weapon.Model));
                if (!weapon.IsGun)
                    continue;
                Assert.NotNull(Catalog.FindItem(weapon.AmmoTypeId));
                Assert.True(weapon.MaxRounds >= weapon.RoundsPerItem && weapon.RoundsPerItem > 0 && weapon.Burst > 0, weapon.TypeId);
                Assert.True(weapon.Range > weapon.MinRange && weapon.Interval > 0 && weapon.Recover > 0, weapon.TypeId);
            }
        }

        [Fact]
        public void EveryManNeedsABedOfHisOwn()
        {
            var profile = Campaign(0, 0);
            // The player's own bed is not for the team.
            AddBed(profile, "bed_own");
            Assert.Equal("NEEDS FREE BED", TeamPolicy.FindRecruitRefusal(Catalog, profile, 0, 0, 0));
            Assert.False(TeamPolicy.Join(Catalog, profile, Outsiders(profile)[0], 0));
            AddBed(profile, "bed_cot");
            Assert.Equal(string.Empty, TeamPolicy.FindRecruitRefusal(Catalog, profile, 0, 0, 150));
            Assert.Equal("NEEDS FREE BED", TeamPolicy.FindRecruitRefusal(Catalog, profile, 1, 0, 0));
            Assert.Equal("NEEDS 150 CR", TeamPolicy.FindRecruitRefusal(Catalog, profile, 0, 900, 150));
            Assert.True(TeamPolicy.Join(Catalog, profile, Outsiders(profile)[0], 150));
            Assert.Equal(850, profile.Credits);
            Assert.Equal(0, TeamPolicy.FreeBeds(Catalog.Furniture, profile));
        }

        [Fact]
        public void ARecruitJoinsOnlyWhenBothGetOut()
        {
            foreach (var extracted in new[] { true, false })
            {
                var profile = Campaign(1, 0);
                var man = Outsiders(profile)[0];
                var lines = PeopleRoster.AfterRaid(profile, Facts(new PersonFate { PersonId = man.Id, Recruited = true, RecruitPrice = 150 }), "run", true, Catalog, extracted);
                Assert.Equal(extracted, TeamPolicy.IsMember(man));
                Assert.Equal(extracted ? 850 : 1000, profile.Credits);
                Assert.Equal(extracted, lines.Contains("JOINED: " + man.Name + "  -150 CR"));
            }
            var betrayed = Campaign(1, 0);
            var victim = Outsiders(betrayed)[0];
            PeopleRoster.AfterRaid(betrayed, Facts(new PersonFate { PersonId = victim.Id, Recruited = true, HitByPlayer = true }), "run", true, Catalog, true);
            Assert.False(TeamPolicy.IsMember(victim));
        }

        [Fact]
        public void NoFactionTakesAwayTheTeam()
        {
            var profile = Campaign(3, 3);
            var team = TeamPolicy.Members(profile).Select(p => p.Id).ToList();
            var dead = profile.Population.People.Where(p => p.FactionId == "wolfman").Select(p => new PersonFate { PersonId = p.Id, Dead = true }).ToArray();
            PeopleRoster.AfterRaid(profile, Facts(dead), "x", true, Catalog);
            for (var i = 0; i < 10; i++)
                PeopleRoster.AfterRaid(profile, Facts(), "r" + i, true, Catalog);
            Assert.Equal(team, TeamPolicy.Members(profile).Select(p => p.Id));
        }

        [Fact]
        public void AWeaponMovesFromHomeToTheManAndBackWithItsAmmo()
        {
            var profile = Campaign(1, 1);
            var gun = Stash(profile, Shotgun, ammo: 3);
            Stash(profile, Shell, 10);
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var id = TeamPolicy.Members(profile)[0].Id;

            Assert.Equal(gun, Assert.Single(service.Weapons(profile)).InstanceId);
            Assert.True(service.Arm(id, gun).Success);
            Assert.Equal(0, Home(store, Shotgun));
            Assert.Equal(3, TeamPolicy.Find(store.Current, id).Rounds);
            Assert.False(service.Arm(id, gun).Success);

            Assert.True(service.GiveAmmo(id, 6).Success);
            Assert.Equal(9, TeamPolicy.Find(store.Current, id).Rounds);
            Assert.Equal(4, Home(store, Shell));

            Assert.True(service.Unarm(id).Success);
            Assert.Null(TeamPolicy.Find(store.Current, id).Weapon);
            Assert.Equal(1, Home(store, Shotgun));
            var loaded = InventoryOperations.EnumerateItems(store.Current.HomeInventory).Single(i => i.TypeId == Shotgun).Ammo;
            Assert.Equal(13, loaded + Home(store, Shell));
        }

        [Fact]
        public void AmmoIsLimitedByWhatHeCanCarryAndWhatThereIs()
        {
            var profile = Campaign(1, 1);
            var gun = Stash(profile, Smg);
            var stack = Catalog.FindItem(Magazine).MaxStack;
            for (var left = 9; left > 0; left -= stack)
                Stash(profile, Magazine, Math.Min(stack, left));
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var id = TeamPolicy.Members(profile)[0].Id;
            Assert.False(service.GiveAmmo(id, 1).Success);
            Assert.True(service.Arm(id, gun).Success);
            var weapon = Catalog.Team.Find(Smg);
            Assert.True(service.GiveAmmo(id, 7).Success);
            Assert.Equal((7, 8, 13), (TeamPolicy.Find(store.Current, id).Rounds, Home(store, Magazine), Home(store, "ammo_single_smallCal")));
            Assert.True(service.GiveAmmo(id, 999).Success);
            Assert.Equal(weapon.MaxRounds, TeamPolicy.Find(store.Current, id).Rounds);
            Assert.Equal(9 - weapon.MaxRounds / weapon.RoundsPerItem, Home(store, Magazine));
            Assert.Equal(0, Home(store, "ammo_single_smallCal"));
            Assert.False(service.GiveAmmo(id, 1).Success);
        }

        [Fact]
        public void AGunThatHoldsLessLeavesTheRestAtHome()
        {
            var profile = Campaign(1, 1);
            var smg = Stash(profile, Smg, ammo: 3);
            var pistol = Stash(profile, "weapon_pistol_02_semi", ammo: 2);
            for (var i = 0; i < 5; i++)
                Stash(profile, Magazine);
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var id = TeamPolicy.Members(profile)[0].Id;
            service.Arm(id, smg);
            service.GiveAmmo(id, 999);
            Assert.True(service.Arm(id, pistol).Success);
            var max = Catalog.Team.Find("weapon_pistol_02_semi").MaxRounds;
            Assert.Equal(max, TeamPolicy.Find(store.Current, id).Rounds);
            Assert.Equal(105 - max, Home(store, Magazine) * 20 + Home(store, "ammo_single_smallCal"));
        }

        [Fact]
        public void SupplyUsesLooseRoundsAndOpensMagazines()
        {
            var profile = Campaign(1, 1);
            var man = TeamPolicy.Members(profile)[0];
            man.Weapon = Make.Item("weapon_pistol_02_semi");
            man.Rounds = 3;
            Stash(profile, "ammo_single_smallCal", 9);
            Stash(profile, Magazine, 2);
            var store = new MemoryStore(profile);
            Assert.True(new TeamService(store, Catalog).SupplyAll().Success);
            var max = Catalog.Team.Find("weapon_pistol_02_semi").MaxRounds;
            Assert.Equal(max, TeamPolicy.Members(store.Current)[0].Rounds);
            Assert.Equal(52 - max, Home(store, Magazine) * 20 + Home(store, "ammo_single_smallCal"));
        }

        [Fact]
        public void AnotherGunWithTheSameAmmoKeepsTheRounds()
        {
            var profile = Campaign(1, 1);
            var first = Stash(profile, Shotgun);
            var second = Stash(profile, "weapon_shotgun_01_breakAction_Double");
            Stash(profile, Shell, 5);
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var id = TeamPolicy.Members(profile)[0].Id;
            service.Arm(id, first);
            service.GiveAmmo(id, 5);
            Assert.True(service.Arm(id, second).Success);
            Assert.Equal(5, TeamPolicy.Find(store.Current, id).Rounds);
            Assert.Equal(1, Home(store, Shotgun));
            Assert.Equal(0, Home(store, Shell));
        }

        [Fact]
        public void TheSquadIsLimitedAndTheWoundedStayHome()
        {
            var size = Catalog.Team.SquadSize;
            var profile = Campaign(size + 1, size + 1);
            var men = TeamPolicy.Members(profile);
            men[0].WoundedFor = 1;
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            Assert.StartsWith("Wounded", service.SetSquad(men[0].Id, true).Message);
            foreach (var man in men.Skip(1))
                Assert.True(service.SetSquad(man.Id, true).Success);
            var updated = store.Current.Clone();
            TeamPolicy.Find(updated, men[0].Id).WoundedFor = 0;
            Assert.StartsWith("Squad full", service.FindSquadRefusal(updated, TeamPolicy.Find(updated, men[0].Id)));
            Assert.Equal(size, TeamPolicy.Squad(store.Current).Count);
        }

        [Fact]
        public void ADismissedManLeavesHisGear()
        {
            var profile = Campaign(1, 1);
            var axe = Stash(profile, "axe");
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var id = TeamPolicy.Members(profile)[0].Id;
            service.Arm(id, axe);
            Assert.True(service.Dismiss(id).Success);
            Assert.Equal(1, Home(store, "axe"));
            Assert.Empty(TeamPolicy.Members(store.Current));
            Assert.Equal(1, TeamPolicy.FreeBeds(Catalog.Furniture, store.Current));
            Assert.Contains(store.Current.Population.People, p => p.Id == id && p.FactionId == string.Empty && p.Grateful);
        }

        [Fact]
        public void ARaidUsesRoundsAndCountsKillsAndTheDeadTakeTheirGear()
        {
            var profile = Campaign(2, 2);
            var men = TeamPolicy.Members(profile);
            foreach (var man in men)
            {
                man.InSquad = true;
                man.Weapon = Make.Item(Shotgun);
                man.Rounds = 10;
            }
            var lines = PeopleRoster.AfterRaid(profile, Facts(
                new PersonFate { PersonId = men[0].Id, Shots = 4, Kills = 2, Wounded = true },
                new PersonFate { PersonId = men[1].Id, Shots = 1, Dead = true }), "run", true, Catalog, true);
            var left = Assert.Single(TeamPolicy.Members(profile));
            Assert.Equal((6, 2, 1, PeopleRoster.WoundedRaids), (left.Rounds, left.Kills, left.Raids, left.WoundedFor));
            Assert.Contains("WOUNDED: " + men[0].Name, lines);
            Assert.Contains("KILLED: " + men[1].Name, lines);
            Assert.Equal(0, InventoryOperations.CountItems(InventoryOperations.EnumerateItems(profile.HomeInventory), Shotgun));
        }

        [Fact]
        public void WhoeverHasTheDutyCleansWhileTheOthersAreAway()
        {
            var profile = Campaign(4, 4);
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var ids = TeamPolicy.Members(profile).Select(p => p.Id).ToList();
            Assert.False(service.SetDuty(ids[0], "sing").Success);
            foreach (var id in ids.Take(3))
                Assert.True(service.SetDuty(id, TeamPolicy.DutyClean).Success);
            profile = store.Current;
            var men = TeamPolicy.Members(profile);
            men[1].InSquad = true;
            men[2].WoundedFor = 1;
            profile.Hideout.Mess = Enumerable.Range(1, 5).Select(i => new HideoutMessRecord { Id = i == 5 ? "siege/1" : "hall/" + i, Kind = "mud" }).ToList();
            Assert.Empty(PeopleRoster.AfterRaid(profile.Clone(), Facts(), "run", false, Catalog).Where(l => l.Contains("CLEANED")));
            Assert.Contains(men[0].Name + ": 3 CLEANED", PeopleRoster.AfterRaid(profile, Facts(), "run", true, Catalog));
            Assert.Equal(new[] { "hall/3", "hall/4" }, profile.Hideout.Mess.Select(m => m.Id));
            Assert.Contains(men[0].Name + ": 2 CLEANED", PeopleRoster.AfterRaid(profile, Facts(), "run", true, Catalog));
            Assert.Empty(profile.Hideout.Mess);
        }

        [Fact]
        public void ScavengersBringThingsHomeAndMayGetHurt()
        {
            Assert.True(Catalog.Team.Finds.Count > 0 && Catalog.Team.Finds.All(f => Catalog.FindItem(f.TypeId) != null && f.Amount > 0 && f.Weight > 0));
            int wounded = 0, armedWounded = 0;
            for (var run = 0; run < 200; run++)
            {
                var profile = Campaign(4, 4);
                var men = TeamPolicy.Members(profile);
                foreach (var man in men)
                    man.Duty = TeamPolicy.DutyScavenge;
                men[1].InSquad = true;
                men[2].WoundedFor = 2;
                men[3].Weapon = Make.Item("axe");
                var before = InventoryOperations.EnumerateItems(profile.HomeInventory).Sum(i => i.Amount) + profile.OverflowItems.Sum(i => i.Amount);
                var lines = PeopleRoster.AfterRaid(profile, Facts(), "run" + run, true, Catalog);
                Assert.Equal(new[] { men[0].Name, men[3].Name }, lines.Where(l => l.Contains(": +")).Select(l => l.Split(':')[0]));
                Assert.True(InventoryOperations.EnumerateItems(profile.HomeInventory).Sum(i => i.Amount) + profile.OverflowItems.Sum(i => i.Amount) >= before + 4);
                Assert.Equal(1, men[2].WoundedFor);
                wounded += men[0].WoundedFor > 0 ? 1 : 0;
                armedWounded += men[3].WoundedFor > 0 ? 1 : 0;
            }
            Assert.InRange(wounded, armedWounded + 1, 80);
            Assert.True(armedWounded > 0);
        }

        [Fact]
        public void ExperienceRaisesHisRankAndSteadiesHisHand()
        {
            var ranks = Catalog.Team.Ranks;
            Assert.Equal(0, ranks[0].Experience);
            for (var i = 1; i < ranks.Count; i++)
                Assert.True(ranks[i].Experience > ranks[i - 1].Experience && ranks[i].Health > ranks[i - 1].Health && ranks[i].Spread < ranks[i - 1].Spread && ranks[i].Interval < ranks[i - 1].Interval);
            var profile = Campaign(1, 1);
            var man = TeamPolicy.Members(profile)[0];
            man.InSquad = true;
            man.Kills = ranks[1].Experience - Catalog.Team.ExperiencePerRaid - 1;
            Assert.Equal(0, TeamPolicy.RankOf(Catalog.Team, man));
            var lines = PeopleRoster.AfterRaid(profile, Facts(new PersonFate { PersonId = man.Id, Kills = 1 }), "run", true, Catalog, true);
            Assert.Contains(man.Name + ": " + ranks[1].Label, lines);
            var plain = Catalog.Team.Find(Shotgun);
            var steady = plain.InHandsOf(TeamPolicy.Rank(Catalog.Team, man));
            Assert.True(steady.Spread < plain.Spread && steady.Interval < plain.Interval);
            Assert.Equal((plain.Damage, plain.MaxRounds, plain.AmmoTypeId), (steady.Damage, steady.MaxRounds, steady.AmmoTypeId));
        }

        [Fact]
        public void TheSummaryHasALineForEveryManWhoWasThere()
        {
            var profile = Campaign(4, 3);
            var men = TeamPolicy.Members(profile);
            men.ForEach(m => m.InSquad = true);
            men[0].Kills = Catalog.Team.Ranks[1].Experience - Catalog.Team.ExperiencePerRaid - 1;
            var stranger = Outsiders(profile).First();
            var names = men.ConvertAll(m => m.Name);
            var report = new List<SquadReportLine>();
            PeopleRoster.AfterRaid(profile, Facts(
                new PersonFate { PersonId = men[0].Id, Kills = 1, Shots = 20, RoundsGiven = 6, Aid = 2 },
                new PersonFate { PersonId = men[1].Id, Wounded = true, WentDown = true },
                new PersonFate { PersonId = men[2].Id, Dead = true, Kills = 3 },
                new PersonFate { PersonId = stranger.Id, Recruited = true }), "run", true, Catalog, true, report);
            Assert.Equal(names.Concat(new[] { stranger.Name }), report.Select(l => l.Name));
            Assert.Equal((1, 14, 2, true, Catalog.Team.Ranks[1].Label), (report[0].Kills, report[0].Shots, report[0].Aid, report[0].Promoted, report[0].Rank));
            Assert.Equal(new[] { SquadReportLine.Unharmed, SquadReportLine.Hurt, SquadReportLine.Killed, SquadReportLine.Joined }, report.Select(l => l.Status));
            Assert.True(report[1].WentDown && !report[1].Promoted);
            Assert.Equal(3, report[2].Kills);
        }

        [Fact]
        public void WhatTheMenCarryComesHomeWithThePlayerButNotFromTheDeadOrWithoutHim()
        {
            foreach (var outcome in new[] { RunOutcomeKind.Extracted, RunOutcomeKind.KilledInAction, RunOutcomeKind.Abandoned })
            {
                var profile = Campaign(2, 2);
                var men = TeamPolicy.Members(profile);
                men.ForEach(m => m.InSquad = true);
                var before = InventoryOperations.CountItems(InventoryOperations.EnumerateItems(profile.HomeInventory), "nail");
                profile = Make.WithRun(profile, outcome, new LoadoutSnapshot());
                profile.ActiveRun.CapturedFacts = Facts(
                    new PersonFate { PersonId = men[0].Id, Carried = { Make.Item("nail", 4, ItemOrigin.FoundInRaid), Make.Item("nail", 3, ItemOrigin.FoundInRaid) } },
                    new PersonFate { PersonId = men[1].Id, Dead = true, Carried = { Make.Item("nail", 9, ItemOrigin.FoundInRaid) } });
                var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, Catalog, out var report);
                var gained = outcome == RunOutcomeKind.Extracted ? 7 : 0;
                Assert.Equal(before + gained, InventoryOperations.CountItems(InventoryOperations.EnumerateItems(after.HomeInventory), "nail"));
                Assert.Equal(gained, report.RecoveredItems.Where(l => l.TypeId == "nail").Sum(l => l.Amount));
                Assert.DoesNotContain(InventoryOperations.EnumerateItems(after.HomeInventory), i => i.Origin == ItemOrigin.FoundInRaid);
                var ids = InventoryOperations.EnumerateOwned(after).Select(i => i.InstanceId).ToList();
                Assert.Equal(ids.Count, ids.Distinct().Count());
            }
        }

        [Fact]
        public void AFateIsCopiedWithItsBag()
        {
            var fate = new PersonFate { Carried = { Make.Item("nail", 4) } };
            var copy = fate.Clone();
            copy.Carried[0].Amount = 1;
            Assert.Equal(4, fate.Carried[0].Amount);
        }

        [Fact]
        public void BandagesAreGivenUsedAndReturned()
        {
            var profile = Campaign(1, 1);
            var id = TeamPolicy.Members(profile)[0].Id;
            Stash(profile, "bandages", 4);
            var store = new MemoryStore(profile);
            var service = new TeamService(store, Catalog);
            var owned = Home(store, "bandages");
            Assert.False(service.GiveBandage(id, true).Success);
            for (var i = 0; i < Catalog.Team.MaxBandages; i++)
                Assert.True(service.GiveBandage(id, false).Success);
            Assert.False(service.GiveBandage(id, false).Success);
            Assert.Equal(owned - Catalog.Team.MaxBandages, Home(store, "bandages"));
            Assert.True(service.GiveBandage(id, true).Success);
            var after = store.Current.Clone();
            PeopleRoster.AfterRaid(after, Facts(new PersonFate { PersonId = id, BandagesUsed = 1 }), "run", true, Catalog, true);
            Assert.Equal(Catalog.Team.MaxBandages - 2, TeamPolicy.Find(after, id).Bandages);
            Assert.True(service.Dismiss(id).Success);
            Assert.Equal(owned, Home(store, "bandages"));
        }

        [Fact]
        public void FoundRoundsAreKept()
        {
            var profile = Campaign(1, 1);
            var man = TeamPolicy.Members(profile)[0];
            man.Rounds = 5;
            PeopleRoster.AfterRaid(profile, Facts(new PersonFate { PersonId = man.Id, Shots = 7, FoundRounds = 4 }), "run", true, Catalog, true);
            Assert.Equal(2, man.Rounds);
        }

        [Fact]
        public void WhoeverHasTheDutyRepairsTheWorstBarricadeWithMaterialsFromHome()
        {
            var type = Catalog.Furniture.Pieces.First(HideoutBuildPolicy.IsBarricade);
            var full = HideoutBuildPolicy.MaxHealth(type, null);
            foreach (var supplied in new[] { true, false })
            {
                var profile = Campaign(1, 1);
                var man = TeamPolicy.Members(profile)[0];
                man.Duty = TeamPolicy.DutyRepair;
                foreach (var health in new[] { full / 2, 0 })
                    profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/b" + health, TypeId = type.TypeId, Health = health });
                foreach (var material in HideoutBuildPolicy.Materials(type))
                {
                    ProfileTransactionDrain(profile, material.Key);
                    if (supplied)
                        Stash(profile, material.Key, material.Value);
                }
                var lines = PeopleRoster.AfterRaid(profile, Facts(), "run", true, Catalog, true);
                Assert.Equal(supplied, lines.Contains(man.Name + ": 1 REPAIRED"));
                Assert.Equal(supplied ? full : 0, profile.Hideout.BuiltFurniture.Find(b => b.FurnitureId == "built/b0").Health);
                Assert.Equal(full / 2, profile.Hideout.BuiltFurniture.Find(b => b.FurnitureId == "built/b" + full / 2).Health);
            }
        }

        private static void ProfileTransactionDrain(CampaignProfile profile, string typeId)
        {
            foreach (var inventory in InventoryOperations.EnumerateAllInventories(profile.HomeInventory))
                inventory?.Slots.RemoveAll(s => s.Item?.TypeId == typeId);
        }

        [Fact]
        public void GuardsAtHomeLowerTheHeatOfARaid()
        {
            var expected = new List<int>();
            for (var guards = 0; guards <= 3; guards++)
            {
                var profile = Campaign(4, 4);
                var men = TeamPolicy.Members(profile);
                men.Take(guards).ToList().ForEach(m => m.Duty = TeamPolicy.DutyGuard);
                men[3].Duty = TeamPolicy.DutyGuard;
                men[3].InSquad = true;
                var run = Make.WithRun(profile, RunOutcomeKind.Extracted, new LoadoutSnapshot());
                var after = RaidSettlementCalculator.Settle(run, run.ActiveRun.RunId, Catalog, out var report);
                Assert.Equal(after.Hideout.Heat - profile.Hideout.Heat, report.HeatDelta);
                Assert.True(report.HeatDelta >= 0);
                expected.Add(report.HeatDelta);
            }
            Assert.Equal(expected[0] - Catalog.Team.GuardHeat, expected[1]);
            Assert.Equal(expected[1] - Catalog.Team.GuardHeat, expected[2]);
            Assert.Equal(expected[2], expected[3]);
        }

        [Fact]
        public void TrainingNeedsAPlaceAtADummyAndEndsAtItsRank()
        {
            var profile = Campaign(4, 4);
            var men = TeamPolicy.Members(profile);
            men.ForEach(m => m.Duty = TeamPolicy.DutyTrain);
            PeopleRoster.AfterRaid(profile, Facts(), "run0", true, Catalog, true);
            Assert.All(men, m => Assert.Equal(0, m.Training));
            AddBed(profile, Catalog.Furniture.Pieces.Single(HideoutBuildPolicy.IsTraining).TypeId);
            Assert.Equal(4, TeamPolicy.FreeBeds(Catalog.Furniture, profile) + men.Count);
            men[0].WoundedFor = 9;
            var lines = new List<string>();
            for (var run = 1; run < 30; run++)
                lines.AddRange(PeopleRoster.AfterRaid(profile, Facts(), "run" + run, true, Catalog, true));
            var limit = Catalog.Team.Ranks[Catalog.Team.MaxTrainedRank];
            Assert.All(men, m => Assert.InRange(TeamPolicy.ExperienceOf(Catalog.Team, m), 1, limit.Experience));
            Assert.Equal(limit.Experience, men[1].Training);
            Assert.Contains(men[1].Name + ": " + limit.Label, lines);
        }

        [Fact]
        public void TheDutiesFollowEachOther()
        {
            var duty = string.Empty;
            var seen = new List<string>();
            do
                seen.Add(duty = TeamPolicy.NextDuty(duty));
            while (duty.Length > 0);
            Assert.Equal(TeamPolicy.Duties.Count, seen.Distinct().Count());
        }

        [Fact]
        public void ABetterBedHealsFaster()
        {
            var plain = Campaign(1, 1);
            var good = Campaign(0, 0);
            AddBed(good, "bed_cot");
            TeamPolicy.Join(Catalog, good, Outsiders(good)[0], 0);
            foreach (var profile in new[] { plain, good })
            {
                TeamPolicy.Members(profile)[0].WoundedFor = 2;
                PeopleRoster.AfterRaid(profile, Facts(), "run", true, Catalog);
            }
            Assert.Equal(1, TeamPolicy.Members(plain)[0].WoundedFor);
            Assert.Equal(0, TeamPolicy.Members(good)[0].WoundedFor);
        }

        [Fact]
        public void TheGearOfAManKilledAtHomeStaysThere()
        {
            var profile = Campaign(2, 2);
            var men = TeamPolicy.Members(profile);
            men[0].Weapon = Make.Item(Shotgun);
            men[0].Rounds = 9;
            men[1].Weapon = Make.Item("axe");
            var lines = PeopleRoster.AfterSiege(profile, new List<PersonFate>
            {
                new PersonFate { PersonId = men[0].Id, Dead = true, Shots = 2 },
                new PersonFate { PersonId = men[1].Id, Wounded = true, Kills = 3 }
            }, Catalog);
            Assert.Equal(new[] { "KILLED: " + men[0].Name, "WOUNDED: " + men[1].Name }, lines);
            var items = InventoryOperations.EnumerateItems(profile.HomeInventory).ToList();
            var gun = items.Single(i => i.TypeId == Shotgun);
            Assert.Equal(7, gun.Ammo + InventoryOperations.CountItems(items, Shell));
            Assert.Equal(3, Assert.Single(TeamPolicy.Members(profile)).Kills);
            Assert.Empty(PeopleRoster.AfterSiege(profile, null, Catalog));
        }
    }
}
