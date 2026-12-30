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
    public class DiplomacyPolicyTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static CampaignProfile Campaign(int radio = 2, int credits = 5000)
        {
            var profile = Make.NewCampaign(0);
            profile.CreatedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
            PeopleRoster.EnsureInitialized(profile);
            WarPolicy.EnsureInitialized(profile, Catalog);
            profile.Upgrades.FieldRadioLevel = radio;
            profile.Credits = credits;
            return profile;
        }

        private static List<string> Pass(CampaignProfile profile, CapturedRaidFacts facts = null, bool extracted = true)
        {
            return DiplomacyPolicy.AfterRaid(profile, facts ?? new CapturedRaidFacts { SectorId = "dry_meadow" }, extracted, true, Catalog, null);
        }

        [Fact]
        public void ATruceStopsHostilityUntilItRunsOut()
        {
            var profile = Campaign();
            Assert.Null(DiplomacyPolicy.TruceRefusal(profile, "wolfman"));
            Assert.Equal("NOT HOSTILE", DiplomacyPolicy.TruceRefusal(profile, "trader"));
            DiplomacyPolicy.SignTruce(profile, "wolfman");
            Assert.Equal(5000 - 90, profile.Credits);
            Assert.Equal(-1, FactionStandingPolicy.GetStanding(profile, "wolfman"));
            Assert.Equal(0, FactionStandingPolicy.GetFieldStanding(profile, "wolfman"));
            Assert.Equal("the_three", FactionStandingPolicy.PickMostHostileFaction(profile, 0, out _));
            for (var i = 0; i < DiplomacyPolicy.TruceRaids; i++)
            {
                Assert.True(DiplomacyPolicy.HasTruce(profile.War, "wolfman"));
                Pass(profile);
            }
            Assert.False(DiplomacyPolicy.HasTruce(profile.War, "wolfman"));
        }

        [Fact]
        public void KillingUnderATruceBreaksIt()
        {
            var profile = Campaign();
            DiplomacyPolicy.SignTruce(profile, "wolfman");
            var lines = Pass(profile, new CapturedRaidFacts { SectorId = "dry_meadow", FactionKills = { ["wolfman"] = 1 } });
            Assert.Contains("TRUCE BROKEN: THE PACK", lines);
            Assert.False(DiplomacyPolicy.HasTruce(profile.War, "wolfman"));
            Assert.Equal(-2, FactionStandingPolicy.GetStanding(profile, "wolfman"));
        }

        [Fact]
        public void SuppliesShortenGrudgesEvenWithoutMoreStanding()
        {
            var profile = Campaign();
            PeopleRoster.EnsureInitialized(profile);
            FactionStandingPolicy.Adjust(profile, "trader", 5);
            var standing = FactionStandingPolicy.GetStanding(profile, "trader");
            Assert.NotNull(DiplomacyPolicy.SupplyRefusal(profile, "trader"));
            var men = profile.Population.People.FindAll(p => p.FactionId == "trader");
            men[0].GrudgeFor = 5;
            men[1].GrudgeFor = 1;
            Assert.Null(DiplomacyPolicy.SupplyRefusal(profile, "trader"));
            DiplomacyPolicy.SendSupplies(profile, "trader");
            Assert.Equal(standing, FactionStandingPolicy.GetStanding(profile, "trader"));
            Assert.Equal(3, men[0].GrudgeFor);
            Assert.Equal(0, men[1].GrudgeFor);
        }

        [Fact]
        public void SuppliesWorkOncePerRaidAndOnlyUpToALimit()
        {
            var profile = Campaign();
            DiplomacyPolicy.SendSupplies(profile, "trader");
            Assert.Equal("1 PER RAID", DiplomacyPolicy.SupplyRefusal(profile, "trader"));
            Pass(profile);
            Assert.Null(DiplomacyPolicy.SupplyRefusal(profile, "trader"));
            DiplomacyPolicy.SendSupplies(profile, "trader");
            Pass(profile);
            Assert.NotNull(DiplomacyPolicy.SupplyRefusal(profile, "trader"));
        }

        [Fact]
        public void ACeasefireKeepsBothSidesOffEachOthersGround()
        {
            var profile = Campaign();
            Assert.NotNull(DiplomacyPolicy.CeasefireRefusal(profile, "trader"));
            DiplomacyPolicy.SignTruce(profile, "wolfman");
            Assert.Null(DiplomacyPolicy.CeasefireRefusal(profile, "trader"));
            DiplomacyPolicy.BrokerCeasefire(profile, "trader");
            Assert.All(profile.War.Areas.Where(a => a.Holder == "trader"), a => Assert.False(DiplomacyPolicy.CanAttack(profile, Catalog, a, "wolfman")));
            for (var i = 0; i < 60; i++)
            {
                profile.War.Treaties.ForEach(t => t.RaidsLeft = 9);
                WarPolicy.AfterRaid(profile, new CapturedRaidFacts(), "run" + i, true, Catalog);
                Assert.DoesNotContain(profile.War.Areas, a => (a.Holder == "trader" && a.Rival == "wolfman") || (a.Holder == "wolfman" && a.Rival == "trader"));
            }
        }

        [Fact]
        public void AnOrderedAttackHitsThatAreaAfterTheNextRaid()
        {
            var profile = Campaign();
            Assert.Equal("NEEDS REP 3", DiplomacyPolicy.AttackRefusal(profile, Catalog, "trader", "dry_meadow", "med_bunker_enter_01"));
            FactionStandingPolicy.Adjust(profile, "trader", 4);
            Assert.Equal("HOME CANNOT FALL", DiplomacyPolicy.AttackRefusal(profile, Catalog, "trader", "old_woods", "big_hideout_03"));
            Assert.Null(DiplomacyPolicy.AttackRefusal(profile, Catalog, "trader", "dry_meadow", "med_bunker_enter_01"));
            DiplomacyPolicy.OrderAttack(profile, Catalog, "trader", "dry_meadow", "med_bunker_enter_01");
            Assert.NotNull(DiplomacyPolicy.AttackRefusal(profile, Catalog, "trader", "dry_meadow", "med_bunker_enter_01"));
            var area = profile.War.Areas.Single(a => a.SectorId == "dry_meadow" && a.LandmarkId == "med_bunker_enter_01");
            var before = area.Hold;
            WarPolicy.AfterRaid(profile, new CapturedRaidFacts(), "x", true, Catalog);
            area = profile.War.Areas.Single(a => a.SectorId == "dry_meadow" && a.LandmarkId == "med_bunker_enter_01");
            // Someone else may strike there in the same turn, but it is never left alone.
            Assert.True(area.Holder != "mutants" || area.Hold < before, area.Holder + " " + area.Hold + " vs " + area.Rival);
            Assert.Empty(profile.War.Orders);
        }

        [Fact]
        public void AJobIsPaidOnReturnAndItsCountSurvivesDeath()
        {
            var profile = Campaign();
            profile.War.Calls.Add(new RadioCall { Id = "c", Kind = RadioCallKind.Kill, FactionId = "trader", SectorId = "dry_meadow", LandmarkId = "med_bunker_enter_01",
                Enemy = "mutants", Amount = 3, Credits = 100, Standing = 1, RaidsLeft = 3 });
            Assert.Null(DiplomacyPolicy.AcceptRefusal(profile, "c"));
            DiplomacyPolicy.Accept(profile, "c");
            var facts = new CapturedRaidFacts { SectorId = "dry_meadow", AreaKills = { [WarPolicy.LossKey("med_bunker_enter_01", "mutants")] = 3 } };
            Pass(profile, facts, false);
            Assert.Equal(5000, profile.Credits);
            Pass(profile, new CapturedRaidFacts { SectorId = "dry_meadow" });
            Assert.Equal(5100, profile.Credits);
            Assert.Equal(1, FactionStandingPolicy.GetStanding(profile, "trader"));
            Assert.Empty(profile.War.Calls);
        }

        [Fact]
        public void JoiningMakesTheRivalAnEnemyAndServiceRaisesTheRank()
        {
            var profile = Campaign();
            Assert.Equal("NEEDS REP 5", DiplomacyPolicy.JoinRefusal(profile, "trader"));
            FactionStandingPolicy.Adjust(profile, "trader", 5);
            FactionStandingPolicy.Adjust(profile, "wolfman", 4);
            DiplomacyPolicy.Join(profile, "trader");
            Assert.Equal(DiplomacyPolicy.JoinRivalStanding, FactionStandingPolicy.GetStanding(profile, "wolfman"));
            Assert.Equal("RIVAL OF YOUR FACTION", DiplomacyPolicy.TruceRefusal(profile, "wolfman"));
            Assert.Equal(1, DiplomacyPolicy.Rank(profile.War));
            Pass(profile, new CapturedRaidFacts { SectorId = "dry_meadow", FactionKills = { ["wolfman"] = 9 } });
            Assert.Equal(3, profile.War.Service);
            for (var i = 0; i < 2; i++)
                Pass(profile, new CapturedRaidFacts { SectorId = "dry_meadow", FactionKills = { ["wolfman"] = 9 } });
            Assert.Equal(2, DiplomacyPolicy.Rank(profile.War));
            Assert.Equal(1, DiplomacyPolicy.EscortSize(profile.War));
            FactionStandingPolicy.Adjust(profile, "trader", -20);
            Assert.Contains("EXPELLED: COURIERS", Pass(profile));
            Assert.Equal(0, DiplomacyPolicy.Rank(profile.War));
        }

        private static CampaignProfile Member(int service = 0)
        {
            var profile = Campaign();
            FactionStandingPolicy.Adjust(profile, "trader", 6);
            DiplomacyPolicy.Join(profile, "trader");
            profile.War.Service = service;
            return profile;
        }

        private static RadioCall Call(CampaignProfile profile, RadioCallKind kind, string sectorId)
        {
            var call = new RadioCall { Id = "c", Kind = kind, FactionId = "trader", SectorId = sectorId, Enemy = "wolfman", Amount = 1, Credits = 300, Standing = 3, RaidsLeft = 2 };
            profile.War.Calls.Add(call);
            DiplomacyPolicy.Accept(profile, "c");
            return call;
        }

        [Fact]
        public void TheBestHealthyMenComeAlongButNotTheChief()
        {
            Assert.Empty(DiplomacyPolicy.Escort(Member(), Catalog.FindRaid("dry_meadow")));
            var profile = Member(100);
            BasePolicy.Residents(profile, "trader", out var chief);
            chief.Kills = 90;
            var men = profile.Population.People.FindAll(p => p.FactionId == "trader" && p != chief);
            men[4].Kills = 9;
            men[5].Kills = 20;
            men[5].WoundedFor = 1;
            var escort = DiplomacyPolicy.Escort(profile, Catalog.FindRaid("dry_meadow"));
            Assert.Equal(2, escort.Count);
            Assert.Same(men[4], escort[0]);
            Assert.DoesNotContain(chief, escort);
            Assert.DoesNotContain(men[5], escort);
            Assert.Empty(DiplomacyPolicy.Escort(profile, Catalog.FindBaseOf("trader")));
            Assert.Equal(2, DiplomacyPolicy.Escort(profile, Catalog.FindBaseOf("wolfman")).Count);
            Call(profile, RadioCallKind.Chief, "base_wolfman");
            Assert.Equal(2 + DiplomacyPolicy.AssaultMen, DiplomacyPolicy.Escort(profile, Catalog.FindBaseOf("wolfman")).Count);
        }

        [Fact]
        public void EveryRankSendsOneMoreManToASiegeByPeople()
        {
            Assert.Empty(DiplomacyPolicy.SiegeHelp(Campaign(), SiegeKind.ScavengerRaid));
            Assert.Single(DiplomacyPolicy.SiegeHelp(Member(), SiegeKind.ScavengerRaid));
            Assert.Equal(3, DiplomacyPolicy.SiegeHelp(Member(100), SiegeKind.ScavengerRaid).Count);
            Assert.Empty(DiplomacyPolicy.SiegeHelp(Member(100), SiegeKind.NightfallSwarm));
        }

        [Fact]
        public void HelpersCanDieOrBeWoundedInASiege()
        {
            var profile = Member(100);
            var help = DiplomacyPolicy.SiegeHelp(profile, SiegeKind.ScavengerRaid);
            var lines = PeopleRoster.AfterSiege(profile, new List<PersonFate>
            {
                new PersonFate { PersonId = help[0].Id, Escort = true, Dead = true },
                new PersonFate { PersonId = help[1].Id, Escort = true, Wounded = true, Kills = 2 },
                new PersonFate { PersonId = help[2].Id }
            }, Catalog);
            Assert.DoesNotContain(profile.Population.People, p => p.Id == help[0].Id);
            Assert.True(help[1].WoundedFor > 0);
            Assert.Equal(2, help[1].Kills);
            Assert.Equal(new[] { "KILLED: " + help[0].Name, "WOUNDED: " + help[1].Name }, lines);
        }

        [Fact]
        public void LossesNeverFinishAFaction()
        {
            var profile = Member();
            for (var i = 0; i < 20; i++)
                BasePolicy.LoseMen(profile, "wolfman", 3, new Random(i));
            Assert.True(PeopleRoster.CountMen(profile, "wolfman") >= BasePolicy.MinMenLeft);
        }

        private static RadioCall Captive(CampaignProfile profile)
        {
            var call = Call(profile, RadioCallKind.Rescue, "base_wolfman");
            var man = BasePolicy.Residents(profile, "trader", out var chief).Find(p => p != chief);
            call.PersonId = man.Id;
            call.PersonName = man.Name;
            return call;
        }

        [Fact]
        public void APrisonerIsNotAtHomeUntilHeIsBroughtOut()
        {
            var profile = Member(100);
            var id = Captive(profile).PersonId;
            Assert.DoesNotContain(BasePolicy.Residents(profile, "trader", out _), p => p.Id == id);
            var freed = new CapturedRaidFacts { SectorId = "base_wolfman", People = { new PersonFate { PersonId = id, Escort = true, Freed = true } } };
            Assert.False(BasePolicy.IsVisit(Catalog.FindBase("base_wolfman"), freed));

            // Without the player he does not get far.
            Pass(profile, freed, false);
            Assert.True(DiplomacyPolicy.IsHeld(profile.War, id));

            var credits = profile.Credits;
            Pass(profile, freed);
            Assert.Empty(profile.War.Calls);
            Assert.Equal(credits + 300, profile.Credits);
            Assert.Contains(BasePolicy.Residents(profile, "trader", out _), p => p.Id == id && p.Grateful);
        }

        [Fact]
        public void APrisonerNobodyFetchesDies()
        {
            var profile = Member();
            var call = Captive(profile);
            call.RaidsLeft = 1;
            var lines = Pass(profile);
            Assert.Contains("PRISONER KILLED: " + call.PersonName + ", COURIERS", lines);
            Assert.DoesNotContain(profile.Population.People, p => p.Id == call.PersonId);
        }

        [Fact]
        public void AChiefJobIsPaidOnTheNextReturnEvenAfterDying()
        {
            var profile = Member();
            Call(profile, RadioCallKind.Chief, "base_wolfman");
            Pass(profile, new CapturedRaidFacts { SectorId = "base_wolfman", BaseChiefKilled = true }, false);
            Assert.Single(profile.War.Calls);
            var credits = profile.Credits;
            Pass(profile);
            Assert.Empty(profile.War.Calls);
            Assert.Equal(credits + 300, profile.Credits);
        }

        [Fact]
        public void ADefendedBaseIsWholeAndAnotherIsRaided()
        {
            var profile = Member();
            Call(profile, RadioCallKind.Defend, "base_trader");
            Assert.Equal(2, profile.War.Calls[0].RaidsLeft);
            Assert.Contains("JOB DONE, COURIERS: +300 CR", Pass(profile, new CapturedRaidFacts { SectorId = "base_trader", BaseDefended = true }));
            Assert.Empty(profile.War.Bases);
            Assert.False(BasePolicy.IsVisit(Catalog.FindBase("base_trader"), new CapturedRaidFacts { BaseDefended = true }));

            Call(profile, RadioCallKind.Defend, "base_trader");
            var men = PeopleRoster.CountMen(profile, "trader");
            Pass(profile);
            // Without the player it goes one way or the other.
            var ends = Enumerable.Range(1, 40).Select(n => { var p = profile.Clone(); p.War.NextCallNumber += n; return new { Profile = p, Lines = Pass(p) }; }).ToList();
            Assert.InRange(ends.Count(e => e.Lines.Any(l => l.StartsWith("COURIER DEPOT HELD: THE PACK -"))), 8, 32);
            profile = ends.First(e => e.Lines.Any(l => l.StartsWith("COURIER DEPOT RAIDED: COURIERS -"))).Profile;
            Assert.InRange(men - PeopleRoster.CountMen(profile, "trader"), 3, 7);
            Assert.Equal(BasePolicy.HitRaids, BasePolicy.StateOf(profile.War, "trader").HitFor);
            Assert.InRange(BasePolicy.Residents(profile, "trader", out _).Count(p => p.WoundedFor > 0), 2, 4);
            Assert.Empty(profile.War.Calls);
        }

        [Fact]
        public void DecliningNeitherStopsTheAttackNorFreesThePrisoner()
        {
            var profile = Member();
            Call(profile, RadioCallKind.Defend, "base_trader");
            DiplomacyPolicy.Decline(profile, profile.War.Calls[0].Id);
            Assert.Empty(DiplomacyPolicy.OpenCalls(profile.War));
            Assert.Equal("NO SIGNAL", DiplomacyPolicy.AcceptRefusal(profile, profile.War.Clone().Calls[0].Id));
            var standing = FactionStandingPolicy.GetStanding(profile, "trader");
            Pass(profile);
            var lines = Pass(profile);
            Assert.Contains(lines, l => l.StartsWith("COURIER DEPOT RAIDED: COURIERS -") || l.StartsWith("COURIER DEPOT HELD: THE PACK -"));
            Assert.DoesNotContain("JOB FAILED, COURIERS", lines);
            Assert.Equal(standing, FactionStandingPolicy.GetStanding(profile, "trader"));

            profile = Member();
            var call = Captive(profile);
            DiplomacyPolicy.Decline(profile, call.Id);
            Assert.True(DiplomacyPolicy.IsHeld(profile.War, call.PersonId));
        }

        [Fact]
        public void AKillJobEndsWithPartOfThePayWhenTheEnemyIsGone()
        {
            var profile = Campaign();
            var area = profile.War.Areas.First(a => a.SectorId == "dry_meadow" && a.LandmarkId == "med_bunker_enter_01");
            area.Holder = "trader";
            area.Hold = 90;
            area.Rival = string.Empty;
            profile.War.Calls.Add(new RadioCall { Id = "c", Kind = RadioCallKind.Kill, FactionId = "trader", SectorId = area.SectorId, LandmarkId = area.LandmarkId,
                Enemy = "mutants", Amount = 4, Done = 2, Credits = 100, Standing = 1, RaidsLeft = 3, Accepted = true });
            var credits = profile.Credits;
            Assert.Contains("JOB ENDED, COURIERS: MUTANTS GONE, +50 CR", DiplomacyPolicy.Broadcast(profile, "r", Catalog));
            Assert.Equal(credits + 50, profile.Credits);
            Assert.DoesNotContain(profile.War.Calls, c => c.Id == "c");
        }

        [Fact]
        public void ABaseLostUnderThePlayersEyesFailsTheJobAtOnce()
        {
            var profile = Member();
            Call(profile, RadioCallKind.Defend, "base_trader");
            var standing = FactionStandingPolicy.GetStanding(profile, "trader");
            var lines = Pass(profile, new CapturedRaidFacts { SectorId = "base_trader", BaseLost = true });
            Assert.Contains("JOB FAILED, COURIERS", lines);
            Assert.Empty(profile.War.Calls);
            Assert.Equal(standing - 1, FactionStandingPolicy.GetStanding(profile, "trader"));
            Assert.False(BasePolicy.IsVisit(Catalog.FindBase("base_trader"), new CapturedRaidFacts { BaseLost = true }));
            Assert.Contains(BasePolicy.AfterRaid(profile, new CapturedRaidFacts { SectorId = "base_trader", BaseLost = true }, true, Catalog, new Dictionary<string, int>()),
                l => l.StartsWith("COURIER DEPOT LOST"));
            Assert.Equal((BasePolicy.HitRaids, 0), (BasePolicy.StateOf(profile.War, "trader").HitFor, BasePolicy.StateOf(profile.War, "trader").ChiefGoneFor));
            Assert.True(new CapturedRaidFacts { BaseLost = true }.Clone().BaseLost);
        }

        [Fact]
        public void AFactionNeverDiesOfAttacksOnItsBase()
        {
            var profile = Member();
            for (var i = 0; i < 60; i++)
                BasePolicy.Overrun(profile, "trader", "wolfman", Catalog, new Random(i));
            Assert.True(PeopleRoster.CountMen(profile, "trader") >= BasePolicy.MinMenLeft);
            Assert.True(PeopleRoster.CountMen(profile, "wolfman") >= BasePolicy.MinMenLeft);
        }

        [Fact]
        public void BurningAnOutpostDoesTheJobAndCostsStandingWithItsFaction()
        {
            var profile = Campaign();
            var area = profile.War.Areas.Find(a => a.SectorId == "dry_meadow" && a.LandmarkId == "med_wolfman_camp_01");
            area.Holder = "wolfman";
            area.Hold = 90;
            RadioCall Job() => new RadioCall { Id = "b", Kind = RadioCallKind.Burn, FactionId = "trader", SectorId = "dry_meadow", LandmarkId = area.LandmarkId, Enemy = "wolfman",
                Amount = 1, Credits = 100, Standing = 2, RaidsLeft = 3, Accepted = true };
            profile.War.Calls.Add(Job());
            int credits = profile.Credits, before = FactionStandingPolicy.GetStanding(profile, "wolfman");
            DiplomacyPolicy.AfterRaid(profile, new CapturedRaidFacts { SectorId = "dry_meadow", BurnedOutposts = { WarPolicy.LossKey(area.LandmarkId, "wolfman") } }, true, true, Catalog,
                new Dictionary<string, int>());
            Assert.Empty(profile.War.Calls);
            Assert.Equal(credits + 100, profile.Credits);
            Assert.Equal(before - DiplomacyPolicy.StandingLostPerOutpost, FactionStandingPolicy.GetStanding(profile, "wolfman"));

            // Without the outpost there is nothing left to do.
            profile.War.Calls.Add(Job());
            area.Hold = 60;
            Assert.Contains("JOB CANCELED, COURIERS: NO OUTPOST", DiplomacyPolicy.Broadcast(profile, "x", Catalog));
            Assert.DoesNotContain(profile.War.Calls, c => c.Id == "b");
        }

        [Fact]
        public void FriendsCallAboutBasesNowAndThen()
        {
            int raids = 0;
            var kinds = new Dictionary<RadioCallKind, int>();
            for (var seed = 0; seed < 60; seed++)
            {
                var profile = Member();
                profile.Standing = 99;
                profile.TotalExtractions = 99;
                for (var i = 0; i < 15; i++, raids++)
                {
                    profile.War.Calls.Clear();
                    DiplomacyPolicy.Broadcast(profile, seed + "b" + i, Catalog);
                    foreach (var call in profile.War.Calls)
                    {
                        kinds.TryGetValue(call.Kind, out var n);
                        kinds[call.Kind] = n + 1;
                    }
                }
            }
            Assert.InRange(kinds.TryGetValue(RadioCallKind.Chief, out var chiefs) ? chiefs : 0, raids / 50, raids / 6);
            Assert.InRange(kinds.TryGetValue(RadioCallKind.Defend, out var defences) ? defences : 0, raids / 50, raids / 6);
            Assert.InRange(kinds.TryGetValue(RadioCallKind.Burn, out var fires) ? fires : 0, 0, raids / 4);
            Assert.InRange(kinds.TryGetValue(RadioCallKind.Storm, out var storms) ? storms : 0, raids / 50, raids / 6);
        }

        [Fact]
        public void AnOfficerStormsTheBaseOfTheRivalWithHisMen()
        {
            var profile = Member();
            profile.Standing = profile.TotalExtractions = 99;
            profile.Upgrades.FieldRadioLevel = 3;
            profile.Credits = 1000;
            string Refusal(string sector = "old_woods", string landmark = "big_hideout_03") => DiplomacyPolicy.AttackRefusal(profile, Catalog, "trader", sector, landmark);
            Assert.Equal("BASE: RANK OFFICER", Refusal());
            profile.War.Service = 99;
            Assert.Null(Refusal());
            var elsewhere = profile.War.Areas.Single(a => a.Holder == "piotrek" && Catalog.FindRaid(a.SectorId).Territory.Single(t => t.LandmarkId == a.LandmarkId).IsBase);
            Assert.Equal("NO RIVAL", Refusal(elsewhere.SectorId, elsewhere.LandmarkId));
            DiplomacyPolicy.OrderAttack(profile, Catalog, "trader", "old_woods", "big_hideout_03");
            Assert.Empty(profile.War.Orders);
            Assert.Equal(1000, profile.Credits);
            var call = Assert.Single(profile.War.Calls);
            Assert.Equal((RadioCallKind.Storm, "base_wolfman", "wolfman", true), (call.Kind, call.SectorId, call.Enemy, call.Accepted));
            Assert.Equal("BASE JOB OPEN", Refusal());

            // Beaten off: no job any more, and the attackers need time.
            var lost = profile.Clone();
            var facts = new CapturedRaidFacts { SectorId = "base_wolfman", BaseDefended = true };
            Assert.Contains("JOB FAILED, COURIERS", Pass(lost, facts));
            Assert.Contains("COURIERS BEATEN: WEAKER FOR 3 RAIDS", BasePolicy.AfterRaid(lost, facts, true, Catalog, new Dictionary<string, int>()));
            Assert.Empty(lost.War.Calls);
            Assert.StartsWith("BEATEN: ", DiplomacyPolicy.AttackRefusal(lost, Catalog, "trader", "old_woods", "big_hideout_03"));

            facts = new CapturedRaidFacts { SectorId = "base_wolfman", BaseLost = true };
            Assert.Contains("JOB DONE, COURIERS", Pass(profile, facts));
            BasePolicy.AfterRaid(profile, facts, true, Catalog, new Dictionary<string, int>());
            Assert.Empty(profile.War.Calls);
            Assert.StartsWith("BASE DAMAGED: ", Refusal());
        }

        [Fact]
        public void CallsComeOftenButNotAlwaysAndMakeSense()
        {
            int heard = 0, raids = 0;
            var kinds = new HashSet<RadioCallKind>();
            for (var seed = 0; seed < 30; seed++)
            {
                var profile = Campaign();
                for (var i = 0; i < 20; i++, raids++)
                {
                    Pass(profile);
                    WarPolicy.AfterRaid(profile, new CapturedRaidFacts(), seed + "r" + i, true, Catalog);
                    heard += DiplomacyPolicy.Broadcast(profile, seed + "r" + i, Catalog).Count;
                    Assert.True(profile.War.Calls.Count <= DiplomacyPolicy.MaxCalls);
                    foreach (var call in profile.War.Calls)
                    {
                        kinds.Add(call.Kind);
                        Assert.NotEmpty(DiplomacyPolicy.Describe(call, Catalog));
                        if (call.Kind == RadioCallKind.Truce)
                            continue;
                        Assert.InRange(call.Credits, 5, 600);
                        Assert.InRange(call.Amount, 1, 9);
                        if (call.Kind == RadioCallKind.Supply)
                            Assert.True(call.Credits < call.Amount * Catalog.FindItem(call.TypeId).BaseBuyPrice * 0.9);
                    }
                }
            }
            Assert.Equal(4, kinds.Count);
            Assert.InRange(heard / (double)raids, 0.35, 0.75);
        }

        [Fact]
        public void WithoutADeskNobodyIsHeard()
        {
            var profile = Campaign(0);
            for (var i = 0; i < 20; i++)
                Assert.Empty(DiplomacyPolicy.Broadcast(profile, "r" + i, Catalog));
            Assert.Equal("FIELD RADIO DESK LV 1", DiplomacyPolicy.TruceRefusal(profile, "wolfman"));
        }
    }
}
