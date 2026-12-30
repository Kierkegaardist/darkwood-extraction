using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class SiegePlannerTests
    {
        private static readonly string[] Factions = { "wolfman", "trader", "piotrek", "the_three" };

        public static IEnumerable<object[]> AllPlans()
        {
            foreach (var faction in Factions)
            {
                foreach (var id in SiegePlanner.PlansOf(SiegeKind.ScavengerRaid, faction))
                    yield return new object[] { SiegeKind.ScavengerRaid, id };
            }
            foreach (var id in SiegePlanner.PlansOf(SiegeKind.NightfallSwarm, null))
                yield return new object[] { SiegeKind.NightfallSwarm, id };
        }

        [Theory]
        [MemberData(nameof(AllPlans))]
        public void EveryPlanCanBePlayed(SiegeKind kind, string id)
        {
            var latest = kind == SiegeKind.NightfallSwarm ? SiegePlanner.LastStartSwarm : SiegePlanner.LastStartMen;
            for (var tier = 1; tier <= 3; tier++)
            {
                for (var seed = 0; seed < 200; seed++)
                {
                    var plan = SiegePlanner.Build(id, kind, tier, seed == 0, new Random(seed));
                    Assert.Equal(id, plan.Id);
                    Assert.InRange(plan.Waves.Count, 2, 7);
                    Assert.All(plan.Waves, w => Assert.True(w.Units.Count > 0 && w.StartsAt >= 3f && w.StartsAt <= latest + 0.01f, id + " " + w.StartsAt));
                    Assert.Equal(plan.Waves.Select(w => w.StartsAt).OrderBy(t => t), plan.Waves.Select(w => w.StartsAt));
                    Assert.Equal(kind == SiegeKind.ScavengerRaid ? 1 : 0, plan.Waves.Count(w => w.HasLeader));
                    if (kind == SiegeKind.ScavengerRaid)
                        Assert.True(plan.Waves.Last().HasLeader && SiegePlanner.IsMan(plan.Waves.Last().Units[0]));
                    else
                        Assert.DoesNotContain(plan.Waves.SelectMany(w => w.Units), SiegePlanner.IsMan);
                    Assert.All(plan.PowerCuts, c => Assert.InRange(c, 3f, 85f));
                    // The same seed is the same attack.
                    var again = SiegePlanner.Build(id, kind, tier, seed == 0, new Random(seed));
                    Assert.Equal(plan.Waves.SelectMany(w => w.Units), again.Waves.SelectMany(w => w.Units));
                }
            }
        }

        [Theory]
        [MemberData(nameof(AllPlans))]
        public void NoPlanIsMuchHarderThanItsTier(SiegeKind kind, string id)
        {
            double Average(int tier, bool first) => Enumerable.Range(1, 200).Average(s => SiegePlanner.CostOf(SiegePlanner.Build(id, kind, tier, first, new Random(s))));
            Assert.InRange(Average(1, true), 5, 12.5);
            Assert.InRange(Average(1, false), 5.5, 13.5);
            Assert.InRange(Average(2, false), 9, 18.5);
            Assert.InRange(Average(3, false), 13, 24);
            Assert.True(Average(1, false) < Average(2, false) && Average(2, false) < Average(3, false));
        }

        [Fact]
        public void PlansDifferInMoreThanNumbers()
        {
            SiegePlan Plan(string id, SiegeKind kind = SiegeKind.ScavengerRaid) => SiegePlanner.Build(id, kind, 2, false, new Random(4));
            Assert.DoesNotContain(SiegePlanner.PackDog, Plan("rush").Waves.SelectMany(w => w.Units));
            Assert.All(Plan("dogs_first").Waves[0].Units, u => Assert.Equal(SiegePlanner.PackDog, u));
            Assert.All(Plan("all_armed").Waves.Where(w => !w.Intruders).SelectMany(w => w.Units), u => Assert.Equal(SiegePlanner.Gunman, u));
            Assert.All(Plan("silent").Waves.Where(w => !w.Intruders), w => Assert.True(w.Silent));
            Assert.Equal(2, Plan("power_cuts").PowerCuts.Count);
            Assert.True(Plan("wreckers").Wreckers);
            Assert.Contains(SiegePlanner.Hulk, Plan("hulk", SiegeKind.NightfallSwarm).Waves.SelectMany(w => w.Units));
            Assert.True(Plan("vermin", SiegeKind.NightfallSwarm).Waves.Sum(w => w.Units.Count) > Plan("chompers", SiegeKind.NightfallSwarm).Waves.Sum(w => w.Units.Count));
            for (var seed = 0; seed < 100; seed++)
                Assert.DoesNotContain(SiegePlanner.Build("rush", SiegeKind.ScavengerRaid, 1, false, new Random(seed)).Waves, w => w.Intruders);
            Assert.InRange(Enumerable.Range(0, 1000).Count(s => SiegePlanner.Build("rush", SiegeKind.ScavengerRaid, 2, false, new Random(s)).Waves.Any(w => w.Intruders)), 130, 270);
        }

        [Fact]
        public void NoPlanComesBackBeforeTheOthers()
        {
            foreach (var kind in new[] { SiegeKind.ScavengerRaid, SiegeKind.NightfallSwarm })
            {
                foreach (var faction in Factions)
                {
                    var profile = Make.NewCampaign(0);
                    var id = kind == SiegeKind.ScavengerRaid ? faction : string.Empty;
                    var plans = SiegePlanner.PlansOf(kind, id);
                    var seen = new List<string>();
                    for (var i = 0; i < plans.Count * 3; i++)
                    {
                        seen.Add(SiegePlanner.Choose(profile, kind, faction, id, i));
                        profile.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "s" + i, Kind = kind, AttackerFactionId = id });
                    }
                    Assert.Equal(plans[0], seen[0]);
                    for (var round = 0; round < 3; round++)
                        Assert.Equal(plans.Count, seen.Skip(round * plans.Count).Take(plans.Count).Distinct().Count());
                    Assert.DoesNotContain(Enumerable.Range(1, seen.Count - 1), i => seen[i] == seen[i - 1]);
                    // Someone else's attacks do not count.
                    if (kind == SiegeKind.ScavengerRaid)
                        Assert.Equal(SiegePlanner.PlansOf(kind, Factions.First(f => f != faction))[0], SiegePlanner.Choose(profile, kind, Factions.First(f => f != faction), Factions.First(f => f != faction), 1));
                }
            }
        }

        [Fact]
        public void MutantsNeverStayAwayForGood()
        {
            var random = new Random(3);
            var profile = Make.NewCampaign(0);
            var kinds = new List<SiegeKind>();
            for (var i = 0; i < 400; i++)
            {
                var kind = SiegePlanner.IsSwarm(profile, random.Next(), true) ? SiegeKind.NightfallSwarm : SiegeKind.ScavengerRaid;
                kinds.Add(kind);
                profile.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "s" + i, Kind = kind });
            }
            Assert.InRange(kinds.Count(k => k == SiegeKind.NightfallSwarm), 100, 170);
            Assert.DoesNotContain(Enumerable.Range(3, 397), i => kinds.Skip(i - 3).Take(4).All(k => k == SiegeKind.ScavengerRaid));
            Assert.DoesNotContain(Enumerable.Range(1, 399), i => kinds[i] == SiegeKind.NightfallSwarm && kinds[i - 1] == SiegeKind.NightfallSwarm);
        }

        [Fact]
        public void SeveralEnemiesTakeTurns()
        {
            var profile = Make.NewCampaign(0);
            profile.FactionStanding["wolfman"] = -4;
            foreach (var other in new[] { "trader", "piotrek", "the_three" })
                profile.FactionStanding[other] = 2;
            var alone = Enumerable.Range(0, 200).Select(i => FactionStandingPolicy.PickAmongHunters(profile, "wolfman", HideoutFortificationCatalog.ComputeFnv1a("r" + i))).Distinct();
            Assert.Equal("wolfman", Assert.Single(alone));
            profile.FactionStanding["trader"] = -3;
            var picks = Enumerable.Range(0, 300).Select(i => FactionStandingPolicy.PickAmongHunters(profile, "wolfman", HideoutFortificationCatalog.ComputeFnv1a("r" + i))).ToList();
            Assert.InRange(picks.Count(p => p == "trader"), 60, 140);
            Assert.Equal(300, picks.Count(p => p == "trader" || p == "wolfman"));
            Assert.Equal(string.Empty, FactionStandingPolicy.PickAmongHunters(profile, string.Empty, 5));
        }
    }
}
