using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class PeopleRosterTests
    {
        private static CampaignProfile Campaign()
        {
            var profile = Make.NewCampaign(0);
            profile.CreatedUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            PeopleRoster.EnsureInitialized(profile);
            return profile;
        }

        private static List<Person> Men(CampaignProfile profile, string faction)
        {
            return profile.Population.People.FindAll(p => p.FactionId == faction);
        }

        private static CapturedRaidFacts Facts(params PersonFate[] fates)
        {
            return new CapturedRaidFacts { People = fates.ToList() };
        }

        [Fact]
        public void ANewPopulationIsCompleteAndEveryoneIsDistinct()
        {
            var people = Campaign().Population.People;
            Assert.Equal(4 * PeopleRoster.FactionSize + PeopleRoster.OutsiderCount, people.Count);
            Assert.Equal(people.Count, people.Select(p => p.Id).Distinct().Count());
            Assert.Equal(people.Count, people.Select(p => p.Name).Distinct().Count());
            Assert.All(people, p => Assert.InRange(p.Traits.Count, 1, 2));
            Assert.All(people, p => Assert.False(p.Has(PeopleRoster.GoodShot) && !PeopleRoster.IsGunman(p.Model)));
            Assert.All(FactionStandingPolicy.All, f => Assert.Contains(Men(Campaign(), f.FactionId), p => PeopleRoster.IsGunman(p.Model)));
            Assert.Contains(people, p => p.Has(PeopleRoster.Scout));
        }

        [Fact]
        public void InitializingAgainChangesNobody()
        {
            var profile = Campaign();
            var before = profile.Population;
            PeopleRoster.EnsureInitialized(profile);
            Assert.Same(before, profile.Population);
        }

        [Fact]
        public void TheDeadAreGoneAndReported()
        {
            var profile = Campaign();
            var victims = Men(profile, "wolfman").Take(6).ToList();
            var lines = PeopleRoster.AfterRaid(profile, Facts(victims.Select(v => new PersonFate { PersonId = v.Id, Dead = true }).ToArray()), "run", false);
            Assert.DoesNotContain(profile.Population.People, p => victims.Any(v => v.Id == p.Id));
            Assert.Equal("THE PACK 14/20  -6", Assert.Single(lines));
        }

        [Fact]
        public void TheReportShowsTheMenLeftAfterTheWarTookItsShare()
        {
            var profile = Campaign();
            var dead = Men(profile, "wolfman").Take(6).Select(v => new PersonFate { PersonId = v.Id, Dead = true }).ToArray();
            var lines = PeopleRoster.AfterRaid(profile, Facts(dead), "run", false);
            BasePolicy.LoseMen(profile, "wolfman", 2, new Random(1));
            PeopleRoster.Recount(lines, profile);
            Assert.Equal("THE PACK 12/20  -6", Assert.Single(lines));
        }

        [Fact]
        public void FactionsRecruitOnlyOutsidersThatWereAlreadyThere()
        {
            var profile = Campaign();
            var outsiders = Men(profile, string.Empty).Select(p => p.Name).ToList();
            var dead = Men(profile, "wolfman").Take(6).Select(v => new PersonFate { PersonId = v.Id, Dead = true }).ToArray();
            var lines = PeopleRoster.AfterRaid(profile, Facts(dead), "run", true);
            Assert.Equal(16, Men(profile, "wolfman").Count);
            Assert.Equal(2, Men(profile, "wolfman").Count(p => outsiders.Contains(p.Name)));
            Assert.StartsWith("THE PACK 16/20  -6  +2: ", Assert.Single(lines));
        }

        [Fact]
        public void WoundsGrudgesAndGratitudeAreRememberedAndWoundsAndGrudgesPass()
        {
            var profile = Campaign();
            var men = Men(profile, "trader");
            PeopleRoster.AfterRaid(profile, Facts(
                new PersonFate { PersonId = men[0].Id, Wounded = true, HitByPlayer = true, Helped = true },
                new PersonFate { PersonId = men[1].Id, Wounded = true, Helped = true }), "a", true);
            Assert.Equal(PeopleRoster.GrudgeRaids, men[0].GrudgeFor);
            Assert.False(men[0].Grateful);
            Assert.True(men[1].Grateful);
            Assert.Equal(0, men[1].WoundedFor);
            for (var i = 0; i < PeopleRoster.GrudgeRaids; i++)
                PeopleRoster.AfterRaid(profile, Facts(), "b" + i, true);
            Assert.Equal(0, men[0].GrudgeFor);
            Assert.Equal(0, men[0].WoundedFor);
            Assert.True(men[1].Grateful);
        }

        [Fact]
        public void WhoFoughtBesideThePlayerTwiceMayBecomeAFriend()
        {
            var profile = Campaign();
            var men = Men(profile, "trader").Take(5).ToList();
            PersonFate[] Fates() => men.Select((p, i) => new PersonFate { PersonId = p.Id, FoughtBeside = true, Kills = i, HitByPlayer = i == 4 }).ToArray();
            var lines = PeopleRoster.AfterRaid(profile, Facts(Fates()), "a", true);
            Assert.Contains("FOUGHT BESIDE YOU: 4", lines);
            Assert.All(men, p => Assert.False(p.Grateful));
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, men.Select(p => p.Kills));
            Assert.All(men, p => Assert.Equal(1, p.Raids));

            lines = PeopleRoster.AfterRaid(profile, Facts(Fates()), "b", true);
            Assert.Contains("FOUGHT BESIDE YOU: 4, NEW FRIENDS: " + men[3].Name + ", " + men[2].Name, lines);
            Assert.Equal(new[] { false, false, true, true, false }, men.Select(p => p.Grateful));
        }

        [Fact]
        public void HeavyLossesEveryRaidLeaveMenToMeetAndRecoverAfterwards()
        {
            var profile = Campaign();
            var rng = new Random(5);
            for (var raid = 0; raid < 40; raid++)
            {
                var dead = Men(profile, "piotrek").OrderBy(_ => rng.Next()).Take(6)
                    .Concat(Men(profile, "wolfman").Take(1)).Concat(Men(profile, string.Empty).Take(1));
                PeopleRoster.AfterRaid(profile, Facts(dead.Select(p => new PersonFate { PersonId = p.Id, Dead = true }).ToArray()), "r" + raid, true);
                Assert.InRange(Men(profile, "wolfman").Count, 12, PeopleRoster.FactionSize);
                Assert.True(Men(profile, string.Empty).Count >= PeopleRoster.MinOutsiders);
                Assert.True(Men(profile, "piotrek").Count >= 3, "raid " + raid + ": " + Men(profile, "piotrek").Count);
            }
            for (var raid = 0; raid < 15; raid++)
                PeopleRoster.AfterRaid(profile, Facts(), "q" + raid, true);
            Assert.All(FactionStandingPolicy.All, f => Assert.Equal(PeopleRoster.FactionSize, Men(profile, f.FactionId).Count));
            Assert.Equal(PeopleRoster.OutsiderCount, Men(profile, string.Empty).Count);
        }

        [Fact]
        public void KnownMenAreMetMoreOften()
        {
            var men = Enumerable.Range(0, 20).Select(i => new Person { Id = "p" + i, GrudgeFor = i == 0 ? 3 : 0 }).ToList();
            var rng = new Random(3);
            Assert.InRange(Enumerable.Range(0, 1000).Count(_ => PeopleRoster.Choose(men, rng).Id == "p0"), 300, 460);
            Assert.Null(PeopleRoster.Choose(new List<Person>(), rng));
        }

        [Fact]
        public void PickPrefersTheModelThenTheWeaponAndSkipsTheWounded()
        {
            var men = new List<Person>
            {
                new Person { Id = "gun", FactionId = "trader", Model = PeopleRoster.GunmanModel },
                new Person { Id = "fork", FactionId = "trader", Model = PeopleRoster.PitchforkModel },
                new Person { Id = "torch", FactionId = "trader", Model = PeopleRoster.TorchModel, WoundedFor = 1 }
            };
            var rng = new Random(1);
            Assert.Equal("fork", PeopleRoster.Pick(men, "trader", PeopleRoster.TorchModel, false, rng).Id);
            Assert.Null(PeopleRoster.Pick(men, "trader", PeopleRoster.TorchModel, true, rng));
            Assert.Null(PeopleRoster.Pick(men, "wolfman", PeopleRoster.TorchModel, false, rng));
            men.RemoveAt(1);
            Assert.Equal("gun", PeopleRoster.Pick(men, "trader", PeopleRoster.PitchforkModel, false, rng).Id);
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction, 18, 1)]
        [InlineData(RunOutcomeKind.Abandoned, 17, 0)]
        [InlineData(RunOutcomeKind.Refunded, 20, 0)]
        public void SettlementAppliesTheRaidButARefundNeverHappened(RunOutcomeKind outcome, int men, int newMen)
        {
            var profile = Campaign();
            var before = profile.Population.People.Select(p => p.Id).ToList();
            var run = Make.WithRun(profile, outcome);
            // The factions also lose men to each other between raids, and the id decides where.
            run.ActiveRun.RunId = "run-1";
            run.ActiveRun.CapturedFacts = Facts(Men(profile, "trader").Take(3).Select(p => new PersonFate { PersonId = p.Id, Dead = true }).ToArray());
            var settled = RaidSettlementCalculator.Settle(run, run.ActiveRun.RunId, Content.Load(), out var report);
            Assert.Equal(men, Men(settled, "trader").Count);
            Assert.Equal(newMen, settled.Population.People.Count(p => !before.Contains(p.Id)));
            Assert.Equal(outcome == RunOutcomeKind.Refunded, report.PeopleUpdates.Count == 0);
            Assert.Equal(20, Men(run, "trader").Count);
        }
    }
}
