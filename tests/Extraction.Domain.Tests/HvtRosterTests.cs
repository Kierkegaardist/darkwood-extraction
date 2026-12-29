using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public sealed class HvtRosterTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static RaidDefinition Rolled(string sector, int seed)
        {
            var raid = Catalog.Raids.Raids.Single(r => r.SectorId == sector).Clone();
            HvtRosterPolicy.Roll(raid, seed);
            return raid;
        }

        [Theory]
        [InlineData("dry_meadow", "dry_meadow")]
        [InlineData("silent_forest", "silent_forest,wolfman")]
        [InlineData("old_woods", "old_woods,wolfman")]
        [InlineData("swamp", "human_spider,swamp")]
        public void EverySectorMeetsAllItsBossesAndEveryFight(string sector, string bosses)
        {
            var rolls = Enumerable.Range(0, 600).Select(seed => Rolled(sector, seed * 7919).HvtBoss).ToList();
            Assert.Equal(bosses, string.Join(",", rolls.Select(b => b.BossId).Distinct().OrderBy(id => id, StringComparer.Ordinal)));
            foreach (var boss in HvtRosterPolicy.Candidates(Catalog.Raids.Raids.Single(r => r.SectorId == sector)))
            {
                Assert.True(boss.Fights.Count >= 3, boss.BossName);
                Assert.Equal(boss.Fights.Select(f => f.Label).OrderBy(l => l, StringComparer.Ordinal),
                    rolls.Where(b => b.BossName == boss.BossName).Select(b => b.Fight.Label).Distinct().OrderBy(l => l, StringComparer.Ordinal));
            }
        }

        [Fact]
        public void EveryBossHasATraitOfItsOwn()
        {
            var bosses = Catalog.Raids.Raids.SelectMany(HvtRosterPolicy.All).ToList();
            Assert.All(bosses, b => Assert.NotEmpty(b.Traits));
            Assert.All(bosses.SelectMany(b => b.Traits), t => Assert.Contains(t, HvtBossConfig.AllTraits));
            // The Wolfman is in two sectors, everybody else in one.
            var owners = bosses.SelectMany(b => b.Traits.Select(t => (Trait: t, b.BossName))).Distinct().ToList();
            Assert.Equal(HvtBossConfig.AllTraits.OrderBy(t => t, StringComparer.Ordinal), owners.Select(o => o.Trait).OrderBy(t => t, StringComparer.Ordinal));
        }

        [Fact]
        public void ARollKeepsTheTraitsAndSharesNoList()
        {
            var original = Catalog.Raids.Raids.Single(r => r.SectorId == "dry_meadow").HvtBoss;
            var rolled = Rolled("dry_meadow", 3).HvtBoss;
            Assert.Equal(original.Traits, rolled.Traits);
            rolled.Traits.Clear();
            Assert.NotEmpty(original.Traits);
        }

        [Fact]
        public void AnUnknownTraitIsReported()
        {
            var catalog = Content.Load();
            catalog.Raids.Raids.Single(r => r.SectorId == "swamp").HvtBoss.Traits.Add("flies");
            Assert.Contains(EconomyCalculator.ValidateNoArbitrage(catalog), i => i.Detail.Contains("'flies'"));
        }

        [Fact]
        public void ARollIsRepeatableAndLeavesTheCatalogAlone()
        {
            var original = Catalog.Raids.Raids.Single(r => r.SectorId == "old_woods");
            Assert.Equal((Rolled("old_woods", 5).HvtBoss.BossName, Rolled("old_woods", 5).HvtBoss.Fight.Label),
                (Rolled("old_woods", 5).HvtBoss.BossName, Rolled("old_woods", 5).HvtBoss.Fight.Label));
            for (var seed = 0; seed < 50; seed++)
                Rolled("old_woods", seed);
            Assert.Equal(("THE ALPHA STALKER", 2.7f, 2, string.Empty),
                (original.HvtBoss.BossName, original.HvtBoss.HealthMultiplier, original.HvtBoss.GuardCount, original.HvtBoss.Fight.Label));
        }

        [Fact]
        public void AFightChangesTheBoss()
        {
            var raid = new RaidDefinition
            {
                SectorId = "x",
                HvtBoss = new HvtBossConfig
                {
                    HealthMultiplier = 2f, DamageMultiplier = 1.5f, GuardCount = 3, GuardPrefabs = new List<string> { "Dog" }, RangedArchetype = "shotgun",
                    Fights = new List<HvtFightConfig> { new HvtFightConfig { HealthMultiplier = 0.5f, DamageMultiplier = 2f, GuardCount = 0, RangedArchetype = "pistol" } }
                }
            };
            HvtRosterPolicy.Roll(raid, 1);
            Assert.Equal((1f, 3f, 0, "pistol", "x"),
                (raid.HvtBoss.HealthMultiplier, raid.HvtBoss.DamageMultiplier, raid.HvtBoss.GuardCount, raid.HvtBoss.RangedArchetype, raid.HvtBoss.BossId));
            Assert.Equal("Dog", Assert.Single(raid.HvtBoss.GuardPrefabs));
        }

        [Fact]
        public void EveryFightIsSound()
        {
            foreach (var boss in Catalog.Raids.Raids.SelectMany(HvtRosterPolicy.All))
            {
                Assert.Equal(boss.Fights.Count, boss.Fights.Select(f => f.Label).Distinct().Count());
                foreach (var fight in boss.Fights)
                {
                    Assert.True(fight.Label.Length > 0 && fight.Weight > 0 && fight.HealthMultiplier > 0f && fight.DamageMultiplier > 0f && fight.SpeedMultiplier > 0f, boss.BossName);
                    Assert.All(fight.Behaviors, b => Assert.Contains(b, HvtFightConfig.AllBehaviors));
                    Assert.Equal(fight.SummonAtHealth.Count > 0, fight.SummonCount > 0 && fight.SummonPrefabs.Count > 0);
                    Assert.All(fight.SummonAtHealth, h => Assert.InRange(h, 0.05f, 0.95f));
                    Assert.True((fight.GuardCount ?? boss.GuardCount) == 0 || (fight.GuardPrefabs ?? boss.GuardPrefabs).Count > 0);
                    // Only his sheet has the pictures for it.
                    Assert.True(!fight.Has(HvtFightConfig.Rifle) || boss.BossId == "wolfman");
                }
            }
        }

        [Fact]
        public void EachKilledBossUnlocksItsOwnTrophyOnly()
        {
            var profile = Make.NewCampaign(0);
            var facts = new CapturedRaidFacts { HvtDefeated = true, BossesDefeated = { "wolfman", "sow" } };
            HideoutTrophyPolicy.RecordExtraction(profile, "silent_forest", facts.Clone());
            Assert.Equal(1, HideoutTrophyPolicy.KillsFor(profile, Catalog.Furniture.Find("trophy_wolfman")));
            Assert.Equal(1, HideoutTrophyPolicy.KillsFor(profile, Catalog.Furniture.Find("trophy_sow")));
            Assert.Equal(0, HideoutTrophyPolicy.KillsFor(profile, Catalog.Furniture.Find("trophy_deer")));
            Assert.Equal("THE SOW", HideoutTrophyPolicy.BossName(Catalog, Catalog.Furniture.Find("trophy_sow")));
        }

        [Fact]
        public void CutPicturesAreSplitIntoClockwiseTriangles()
        {
            var cuts = Catalog.Furniture.Pieces.SelectMany(p => p.Parts).Select(p => p.Cut).Where(c => c.Count > 0).ToList();
            Assert.NotEmpty(cuts);
            cuts.Add(new List<float[]> { new[] { 0f, 0f }, new[] { 1f, 0f }, new[] { 1f, 1f }, new[] { 0.5f, 0.2f }, new[] { 0f, 1f } });
            foreach (var cut in cuts)
            {
                var triangles = PolygonCut.Triangles(cut);
                Assert.Equal((cut.Count - 2) * 3, triangles.Length);
                var covered = 0f;
                for (var i = 0; i < triangles.Length; i += 3)
                {
                    var area = Area(cut[triangles[i]], cut[triangles[i + 1]], cut[triangles[i + 2]]);
                    Assert.True(area < 0f);
                    covered -= area;
                }
                Assert.Equal(Math.Abs(Area(cut.ToArray())), covered, 4);
            }
        }

        private static float Area(params float[][] points)
        {
            return points.Select((p, i) => p[0] * points[(i + 1) % points.Length][1] - points[(i + 1) % points.Length][0] * p[1]).Sum() / 2f;
        }
    }
}
