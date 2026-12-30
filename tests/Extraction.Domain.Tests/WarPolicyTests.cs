using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;
using Xunit.Abstractions;

namespace DarkwoodExtraction.Domain.Tests
{
    public class WarPolicyTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();
        private readonly ITestOutputHelper _output;

        public WarPolicyTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private static CampaignProfile Campaign(int seed = 1)
        {
            var profile = Make.NewCampaign(0);
            profile.CreatedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(seed);
            PeopleRoster.EnsureInitialized(profile);
            WarPolicy.EnsureInitialized(profile, Catalog);
            return profile;
        }

        private static WarArea Area(CampaignProfile profile, string sector, string landmark)
        {
            return profile.War.Areas.Single(a => a.SectorId == sector && a.LandmarkId == landmark);
        }

        private static CapturedRaidFacts Dead(string sector, string landmark, string side, int count)
        {
            return new CapturedRaidFacts { SectorId = sector, AreaLosses = { [WarPolicy.LossKey(landmark, side)] = count } };
        }

        private static List<string> Pass(CampaignProfile profile, string run, CapturedRaidFacts facts = null)
        {
            facts = facts ?? new CapturedRaidFacts { SectorId = "dry_meadow" };
            PeopleRoster.AfterRaid(profile, facts, run, true);
            return WarPolicy.AfterRaid(profile, facts, run, true, Catalog);
        }

        [Fact]
        public void EveryFactionStartsWithItsBase()
        {
            var war = Campaign().War;
            Assert.Equal(24, war.Areas.Count);
            Assert.DoesNotContain(EconomyCalculator.ValidateNoArbitrage(Catalog), i => i.Detail.Contains("territory"));
            foreach (var faction in FactionStandingPolicy.All)
                Assert.Contains(war.Areas, a => a.Holder == faction.FactionId && a.SectorId == faction.HomeSectorId);
        }

        [Theory]
        [InlineData("trader", WarPolicy.OutpostFrom, "", false, true, false)]
        [InlineData("trader", WarPolicy.OutpostFrom - 1, "", false, false, false)]
        [InlineData("trader", 90, "", true, false, false)]
        [InlineData(WarPolicy.Mutants, 90, "", false, false, false)]
        [InlineData("", 0, "", false, false, false)]
        [InlineData("trader", 90, "wolfman", false, false, true)]
        [InlineData(WarPolicy.Mutants, 40, "wolfman", false, false, true)]
        [InlineData("trader", 40, WarPolicy.Mutants, false, false, false)]
        public void WhoHoldsAnAreaFirmlyHasAnOutpostAndWhoHasLostItLeavesARuin(string holder, int hold, string takenFrom, bool isBase, bool outpost, bool ruin)
        {
            var area = new RaidAreaConfig { Holder = holder, Hold = hold, TakenFrom = takenFrom, IsBase = isBase };
            Assert.Equal(outpost, WarPolicy.HasOutpost(area));
            Assert.Equal(ruin, WarPolicy.LeavesRuin(area));
        }

        [Fact]
        public void ABurnedOutpostCostsItsHolderGroundAndLiesInRuinsForOneRaid()
        {
            var profile = Campaign();
            var area = Area(profile, "dry_meadow", "mini_tank_wreck_02");
            area.Hold = 90;
            Assert.True(WarPolicy.HasOutpost(Catalog, area));
            var facts = new CapturedRaidFacts { SectorId = "dry_meadow", BurnedOutposts = { WarPolicy.LossKey(area.LandmarkId, "trader") } };
            var lines = WarPolicy.AfterRaid(profile, facts, "a", false, Catalog);
            Assert.Contains(lines, l => l.EndsWith("COURIERS OUTPOST BURNED"));
            area = Area(profile, "dry_meadow", "mini_tank_wreck_02");
            Assert.Equal(90 - WarPolicy.HoldLostWithOutpost, area.Hold);
            Assert.Equal("trader", area.Burned);
            Assert.False(WarPolicy.HasOutpost(Catalog, area));
            var raid = Catalog.FindRaid("dry_meadow").Clone();
            WarPolicy.ApplyToRaid(raid, profile.War, 1);
            Assert.Equal("trader", WarPolicy.RuinOf(raid.Territory.Find(a => a.LandmarkId == area.LandmarkId)));
            WarPolicy.AfterRaid(profile, new CapturedRaidFacts { SectorId = "swamp" }, "b", false, Catalog);
            Assert.Equal(string.Empty, Area(profile, "dry_meadow", "mini_tank_wreck_02").Burned);
        }

        [Fact]
        public void PaidMenStrengthenWeakGroundFirstAndHalveTheNextAttack()
        {
            var key = WarPolicy.LossKey("mini_tank_wreck_02", "trader");
            int After(bool reinforced, bool attacked)
            {
                var profile = Campaign();
                foreach (var one in profile.War.Areas.Where(a => a.SectorId == "dry_meadow"))
                    one.Hold = 90;
                var weak = WeakArea(profile);
                weak.Hold = 50;
                var facts = new CapturedRaidFacts { SectorId = "dry_meadow" };
                if (reinforced)
                    facts.ReinforcedOutposts.Add(key);
                if (attacked)
                    facts.AreaLosses[WarPolicy.LossKey(weak.LandmarkId, "trader")] = 1;
                var id = weak.LandmarkId;
                WarPolicy.AfterRaid(profile, facts, "a", false, Catalog);
                return Area(profile, "dry_meadow", id).Hold;
            }

            Assert.Equal(50, After(false, false));
            Assert.Equal(50 + WarPolicy.HoldGainedReinforced, After(true, false));
            var loss = 50 - After(false, true);
            Assert.True(loss > 0);
            Assert.Equal(50 + WarPolicy.HoldGainedReinforced - loss / 2, After(true, true));
        }

        private static WarArea WeakArea(CampaignProfile profile)
        {
            var area = profile.War.Areas.First(a => a.SectorId == "dry_meadow" && a.LandmarkId != "mini_tank_wreck_02" && !Catalog.FindRaid("dry_meadow").Territory.Find(t => t.LandmarkId == a.LandmarkId).IsBase);
            area.Holder = "trader";
            return area;
        }

        [Fact]
        public void PaidMenAttackWhenAllOwnGroundIsFirm()
        {
            var profile = Campaign();
            foreach (var one in profile.War.Areas.Where(a => a.SectorId == "dry_meadow"))
            {
                one.Holder = "trader";
                one.Hold = 90;
            }
            var enemy = WeakArea(profile);
            enemy.Holder = "wolfman";
            enemy.Hold = 60;
            var facts = new CapturedRaidFacts { SectorId = "dry_meadow", ReinforcedOutposts = { WarPolicy.LossKey("mini_tank_wreck_02", "trader") } };
            Assert.Same(enemy, WarPolicy.PushTarget(profile, Catalog, "dry_meadow", "mini_tank_wreck_02", "trader", 0));
            // Nothing is left for a second payment.
            Assert.Equal("mini_tank_wreck_02", WarPolicy.PushTarget(profile, Catalog, "dry_meadow", "mini_tank_wreck_02", "trader", 1).LandmarkId);
            var lines = WarPolicy.AfterRaid(profile, facts, "a", true, Catalog);
            var after = Area(profile, "dry_meadow", enemy.LandmarkId);
            Assert.True(after.Hold < 60);
            Assert.Contains(lines, l => l.EndsWith("COURIERS ATTACKED"));
        }

        [Fact]
        public void ABurnedOutpostIsNotReinforced()
        {
            var key = WarPolicy.LossKey("mini_tank_wreck_02", "trader");
            Assert.True(WarPolicy.IsReinforced(new CapturedRaidFacts { ReinforcedOutposts = { key } }, "mini_tank_wreck_02", "trader"));
            Assert.False(WarPolicy.IsReinforced(new CapturedRaidFacts { ReinforcedOutposts = { key }, BurnedOutposts = { key } }, "mini_tank_wreck_02", "trader"));
        }

        [Fact]
        public void TheSameRaidAlwaysEndsTheSame()
        {
            CampaignProfile a = Campaign(), b = Campaign();
            Assert.Equal(Pass(a, "x"), Pass(b, "x"));
            Assert.Equal(JsonConvert.SerializeObject(a.War), JsonConvert.SerializeObject(b.War));
        }

        [Fact]
        public void TheDeadWeakenTheirAreaEvenWhenTheRaidIsAbandoned()
        {
            var profile = Campaign();
            var before = profile.War.Clone();
            WarPolicy.AfterRaid(profile, Dead("dry_meadow", "mini_tank_wreck_02", "trader", 2), "x", false, Catalog);
            Assert.True(Area(profile, "dry_meadow", "mini_tank_wreck_02").Hold < 60);
            Assert.Equal(1, profile.War.Areas.Zip(before.Areas, (a, b) => a.Hold != b.Hold).Count(changed => changed));
        }

        [Fact]
        public void ClearedMutantsMakeRoomForTheHomeFaction()
        {
            var profile = Campaign();
            var facts = Dead("silent_forest", "big_farm_02", WarPolicy.Mutants, 5);
            var lines = WarPolicy.AfterRaid(profile, facts, "a", false, Catalog);
            Assert.Equal("FARM, SILENT FOREST: MUTANTS VS SALVAGERS", Assert.Single(lines));
            Assert.Equal("FARM, SILENT FOREST: MUTANTS \u2192 SALVAGERS", Assert.Single(WarPolicy.AfterRaid(profile, facts, "b", false, Catalog)));
            var farm = Area(profile, "silent_forest", "big_farm_02");
            Assert.Equal(("piotrek", WarPolicy.TakenHold, WarPolicy.Mutants, true), (farm.Holder, farm.Hold, farm.Rival, farm.Taken));
        }

        [Fact]
        public void EveryFactionWagesWarInItsOwnWay()
        {
            Assert.Equal(4, FactionStandingPolicy.All.Select(f => WarPolicy.StyleOf(f.FactionId)).Where(s => s.Length > 0).Distinct().Count());
            Assert.Equal(20, WarPolicy.Damage("trader", "the_three", 20));
            Assert.Equal(30, WarPolicy.Damage("wolfman", "trader", 20));
            Assert.Equal(16, WarPolicy.Damage("the_three", "piotrek", 20));
            Assert.Equal(10, WarPolicy.Damage(WarPolicy.Mutants, "the_three", 20));
        }

        [Fact]
        public void EveryFactionAttacksInItsOwnWay()
        {
            var styles = FactionStandingPolicy.All.Select(f => AssaultStyle.Of(f.FactionId)).ToList();
            Assert.Equal(4, styles.Select(s => s.Text).Where(s => s.Length > 0).Distinct().Count());
            Assert.All(styles, s => Assert.True(s.GunEvery > 1 && s.Groups > 0 && s.Toughness < 1.5f));
            Assert.Equal(4, styles.Select(s => s.InSiege).Where(s => s.Length > 0).Distinct().Count());
            Assert.Equal(string.Empty, AssaultStyle.Of(null).InSiege);
        }

        [Fact]
        public void ABaseNeverFalls()
        {
            var profile = Campaign();
            for (var i = 0; i < 10; i++)
                WarPolicy.AfterRaid(profile, Dead("dry_meadow", "med_cottage_tree_01", "trader", 9), "r" + i, false, Catalog);
            var area = Area(profile, "dry_meadow", "med_cottage_tree_01");
            Assert.Equal(("trader", WarPolicy.BaseHold), (area.Holder, area.Hold));
        }

        [Fact]
        public void TheWarMovesButNobodyWinsIt()
        {
            var shares = new Dictionary<string, List<int>>();
            var taken = 0;
            var contested = 0;
            var least = 99;
            var men = 0;
            const int campaigns = 40, raids = 100;
            for (var c = 0; c < campaigns; c++)
            {
                var profile = Campaign(c);
                for (var r = 0; r < raids; r++)
                {
                    var before = profile.War.Clone();
                    Pass(profile, c + "/" + r);
                    var now = profile.War.Areas.Zip(before.Areas, (a, b) => a.Holder != b.Holder).Count(changed => changed);
                    Assert.InRange(now, 0, WarPolicy.MaxTakenPerRaid);
                    taken += now;
                    contested += profile.War.Areas.Count(a => WarPolicy.IsContested(a.Holder, a.Hold, a.Rival));
                    foreach (var side in FactionStandingPolicy.All.Select(f => f.FactionId).Concat(new[] { WarPolicy.Mutants, string.Empty }))
                    {
                        if (!shares.TryGetValue(side, out var list))
                            shares[side] = list = new List<int>();
                        list.Add(profile.War.Areas.Count(a => a.Holder == side));
                    }
                    foreach (var f in FactionStandingPolicy.All)
                    {
                        least = Math.Min(least, PeopleRoster.CountMen(profile, f.FactionId));
                        men += PeopleRoster.CountMen(profile, f.FactionId);
                    }
                }
            }
            foreach (var pair in shares)
                _output.WriteLine($"{pair.Key}: average {pair.Value.Average():0.0}, {pair.Value.Min()}-{pair.Value.Max()}");
            var perRaid = taken / (double)(campaigns * raids);
            _output.WriteLine($"taken {perRaid:0.00} per raid, contested {contested / (double)(campaigns * raids):0.0} of 24, least men {least}, average {men / (double)(campaigns * raids * 4):0.0}");
            Assert.InRange(perRaid, 0.2, 1.0);
            Assert.All(FactionStandingPolicy.All, f => Assert.InRange(shares[f.FactionId].Average(), 3.0, 7.0));
            Assert.All(FactionStandingPolicy.All, f => Assert.InRange(shares[f.FactionId].Max(), 1, 13));
            Assert.InRange(shares[WarPolicy.Mutants].Average(), 4.0, 9.0);
        }

        [Fact]
        public void TheFallenLieWhereTheyDiedUntilTheNextRaid()
        {
            var routed = 0;
            for (var c = 0; c < 10; c++)
            {
                var profile = Campaign(c);
                for (var r = 0; r < 25; r++)
                {
                    var before = profile.Clone();
                    Pass(profile, c + "/" + r);
                    foreach (var area in profile.War.Areas)
                    {
                        var old = before.War.Areas.Single(a => a.SectorId == area.SectorId && a.LandmarkId == area.LandmarkId);
                        Assert.Equal(area.Taken ? old.Holder : string.Empty, area.TakenFrom);
                        Assert.True(area.Fought || area.Fallen.Count == 0);
                        // Each of them was a man of the campaign, and is none any more.
                        Assert.All(area.Fallen, f => Assert.Contains(before.Population.People, p => p.Name == f.Name));
                        if (area.Taken && area.Fallen.Any(f => f.FactionId == old.Holder))
                            routed++;
                    }
                    var raid = Catalog.FindRaid("dry_meadow").Clone();
                    WarPolicy.ApplyToRaid(raid, profile.War, 7);
                    Assert.Equal(profile.War.Areas.Where(a => a.SectorId == "dry_meadow").Sum(a => a.Fallen.Count), raid.Territory.Sum(a => a.Fallen.Count));
                }
            }
            Assert.True(routed > 10, routed + " routed");
        }

        [Fact]
        public void ARaidFollowsTheWar()
        {
            foreach (var source in Catalog.Raids.Raids)
            {
                var untouched = JsonConvert.SerializeObject(source);
                var profile = Campaign();
                var home = source.HomeFactionId;
                foreach (var area in profile.War.Areas.Where(a => a.SectorId == source.SectorId))
                {
                    if (source.Territory.Single(t => t.LandmarkId == area.LandmarkId).IsBase)
                        continue;
                    area.Holder = FactionStandingPolicy.RivalOf(home);
                    area.Hold = 40;
                    area.Rival = WarPolicy.Mutants;
                }
                var raid = source.Clone();
                WarPolicy.ApplyToRaid(raid, profile.War, 7);
                Assert.Equal(untouched, JsonConvert.SerializeObject(source));
                Assert.Equal(raid.MaxDaytimePatrolGroups, raid.DaytimePatrols.Count);
                var men = raid.DaytimePatrols.Where(p => p.Role == "scav").ToList();
                Assert.Equal(home, men[0].FactionId);
                Assert.Contains(men, p => p.FactionId == FactionStandingPolicy.RivalOf(home));
                Assert.All(raid.DaytimePatrols.Where(p => p.Role != "scav"), p => Assert.Equal(string.Empty, p.FactionId));
                foreach (var area in raid.Territory)
                {
                    var there = raid.PoiDefenders.Where(d => d.LandmarkId == area.LandmarkId).ToList();
                    Assert.Equal(area.IsBase ? 1 : 2, there.Count);
                    Assert.Contains(there, d => d.FactionId == area.Holder && d.Role == "scav");
                    Assert.All(there, d => Assert.InRange(d.PresenceChance, area.IsBase ? 0.3f : 0.75f, area.IsBase ? 0.7f : 0.85f));
                    Assert.All(there, d => Assert.Equal(!area.IsBase, d.IsFront));
                }
            }
        }

        [Fact]
        public void AnOldCampaignGetsTheWarAndBrokenAreasAreRepaired()
        {
            var profile = Campaign();
            profile.War = null;
            Assert.Equal(24, WarPolicy.StateOf(profile, Catalog).Areas.Count);
            profile.War = new WarState { Areas = { new WarArea { SectorId = "dry_meadow", LandmarkId = "gone", Holder = "trader" },
                new WarArea { SectorId = "dry_meadow", LandmarkId = "med_bunker_enter_01", Holder = "nobody we know", Hold = 900 },
                new WarArea { SectorId = "dry_meadow", LandmarkId = "med_cottage_tree_01", Holder = "wolfman", Hold = -5 } } };
            WarPolicy.EnsureInitialized(profile, Catalog);
            Assert.Equal(24, profile.War.Areas.Count);
            Assert.Equal((string.Empty, 0), (Area(profile, "dry_meadow", "med_bunker_enter_01").Holder, Area(profile, "dry_meadow", "med_bunker_enter_01").Hold));
            Assert.Equal(("trader", WarPolicy.BaseHold), (Area(profile, "dry_meadow", "med_cottage_tree_01").Holder, Area(profile, "dry_meadow", "med_cottage_tree_01").Hold));
        }
    }
}
