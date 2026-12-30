using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    /// <summary>Who is at the places of a raid, now that the game's own fixed enemies are gone.</summary>
    public class LandmarkEncounterTests
    {
        private const string SowSite = "big_pigsheds_01";
        private const int Seeds = 1500;

        private readonly ContentCatalog _catalog = Content.Load();

        private NativeEncountersConfig Native => _catalog.Raids.NativeEncounters;

        public static IEnumerable<object[]> Sectors => new[] { "dry_meadow", "silent_forest", "old_woods", "swamp" }.Select(s => new object[] { s });

        /// <summary>Every place the sector can have, as the plugin would report them.</summary>
        private List<EncounterSite> Sites(RaidDefinition raid, int seed)
        {
            var layout = raid.MapLayout;
            var ids = layout.MajorLocationPool.Concat(layout.GridObjects.SelectMany(g => Enumerable.Repeat(g.PresetName, g.Amount)))
                .Concat(layout.BorderVariants.SelectMany(v => v.South.Concat(v.West).Concat(v.North).Concat(v.East)).Distinct()).ToList();
            var met = new Dictionary<string, int>();
            return ids.Select((id, i) =>
            {
                met.TryGetValue(id, out var ordinal);
                met[id] = ordinal + 1;
                var kind = NativeEncounterPolicy.Classify(Native, new[] { id });
                var kept = kind == EncounterSiteClass.Boss
                    || (kind == EncounterSiteClass.Sometimes && NativeEncounterPolicy.KeepsNative(Native, seed, id, ordinal));
                var site = new EncounterSite { Class = kind, KeptNative = kept, NativeCount = kept ? 26 : 0, IsScenery = kind == EncounterSiteClass.Ordinary && id.StartsWith("gridObj") && !id.Contains("cottageRuin") };
                site.Ids.Add(id);
                return site;
            }).ToList();
        }

        private List<SiteEncounter> Plan(RaidDefinition raid, int seed) => LandmarkEncounterPolicy.Plan(raid, Native, seed, Sites(raid, seed));

        private static string Describe(IEnumerable<SiteEncounter> plan)
        {
            return string.Join("|", plan.Select(e => $"{e.Site.Id}:{e.Kind}:{e.Group?.GroupId}{e.Defenders?.GroupId}:{e.Count}:{e.Posture}:{e.Seed}"));
        }

        /// <summary>Whoever goes to a front mostly finds the men who fight over it, but never for sure.</summary>
        [Theory, MemberData(nameof(Sectors))]
        public void AFrontIsHeldByTheMenWhoFightOverIt(string sector)
        {
            var raid = _catalog.FindRaid(sector).Clone();
            var war = WarPolicy.StateOf(null, _catalog);
            var front = war.Areas.First(a => a.SectorId == sector && raid.Territory.Any(t => t.LandmarkId == a.LandmarkId && !t.IsBase)
                && NativeEncounterPolicy.Classify(Native, new[] { a.LandmarkId }) == EncounterSiteClass.Ordinary);
            (front.Holder, front.Rival, front.Hold) = (raid.HomeFactionId, FactionStandingPolicy.RivalOf(raid.HomeFactionId), 20);
            WarPolicy.ApplyToRaid(raid, war, 5);
            Assert.Contains(raid.DaytimePatrols, p => p.AreaId == front.LandmarkId && p.FactionId == front.Rival);
            var sides = new List<string>();
            for (var seed = 0; seed < Seeds; seed++)
                sides.AddRange(Plan(raid, seed * 7919 + 13).Where(e => e.Site.Is(front.LandmarkId) && e.Kind == SiteEncounterKind.Defenders).Take(1).Select(e => e.Defenders.FactionId));
            Assert.InRange(sides.Count, Seeds * 0.65, Seeds * 0.92);
            Assert.Contains(front.Holder, sides);
            Assert.Contains(front.Rival, sides);
        }

        [Theory, MemberData(nameof(Sectors))]
        public void NoPlaceButTheBossAreaIsEverACertainEncounter(string sector)
        {
            var raid = _catalog.FindRaid(sector);
            var empty = new Dictionary<int, int>();
            var ids = Sites(raid, 0).Select(s => s.Id).ToList();
            for (var seed = 0; seed < Seeds; seed++)
            {
                var plan = Plan(raid, seed * 7919 + 13);
                for (var i = 0; i < plan.Count; i++)
                {
                    empty.TryGetValue(i, out var before);
                    empty[i] = before + (plan[i].Kind == SiteEncounterKind.Empty ? 1 : 0);
                    if (ids[i] == SowSite)
                        Assert.True(plan[i].Site.KeptNative);
                }
            }

            for (var i = 0; i < ids.Count; i++)
            {
                var share = empty[i] / (double)Seeds;
                Assert.True(share >= 0.35 - 0.03, $"{sector} {ids[i]} is empty in only {share:P0} of raids.");
            }

            // Places worth visiting are not dead either.
            Assert.All(Enumerable.Range(0, ids.Count).Where(i => raid.HotZoneLandmarks.Contains(ids[i])),
                i => Assert.True(empty[i] / (double)Seeds <= 0.75, $"{sector} {ids[i]} is empty too often."));
        }

        [Theory, MemberData(nameof(Sectors))]
        public void PlansRepeatPerSeedAndDifferAcrossSeeds(string sector)
        {
            var raid = _catalog.FindRaid(sector);
            Assert.Equal(Describe(Plan(raid, 4711)), Describe(Plan(raid, 4711)));
            Assert.Equal(40, Enumerable.Range(0, 40).Select(seed => Describe(Plan(raid, seed))).Distinct().Count());
        }

        [Theory, MemberData(nameof(Sectors))]
        public void PlansKeepToTheBudgetAndTheCaps(string sector)
        {
            var raid = _catalog.FindRaid(sector);
            var config = raid.LandmarkEncounters;
            var totals = new List<int>();
            for (var seed = 0; seed < 400; seed++)
            {
                var plan = Plan(raid, seed);
                var placed = plan.Sum(e => e.Count);
                totals.Add(placed);
                Assert.True(placed <= config.MaxEnemies);
                Assert.All(plan.Where(e => e.Kind == SiteEncounterKind.Landmark).GroupBy(e => e.Group),
                    g => Assert.True(g.Key.MaxGroups == 0 || g.Count() <= g.Key.MaxGroups));
                Assert.All(plan.Where(e => e.Kind == SiteEncounterKind.Landmark), e =>
                {
                    Assert.InRange(e.Count, 1, e.Group.MaxCount);
                    if (LandmarkEncounterPolicy.IsHumanRole(e.Group.Role))
                        Assert.NotEqual(LandmarkPosture.Sleeping, e.Posture);
                    if (e.Site.Class == EncounterSiteClass.Boss)
                        Assert.True(e.Group.NearBoss);
                });
            }

            Assert.True(totals.Average() >= config.MinEnemies, $"{sector} averages {totals.Average():F1}.");
        }

        /// <summary>Seen in the game: a kept den of 26 dogs used up the budget and left the rest of the sector empty.</summary>
        [Theory, MemberData(nameof(Sectors))]
        public void ALargeKeptPlaceDoesNotEmptyTheRest(string sector)
        {
            var raid = _catalog.FindRaid(sector);
            for (var seed = 0; seed < 400; seed++)
                Assert.True(Plan(raid, seed).Sum(e => e.Count) >= raid.LandmarkEncounters.MinEnemies / 2, $"{sector} seed {seed} is almost empty.");
        }

        [Fact]
        public void HvtPlacesAndKeptPlacesGetNobodyElse()
        {
            var raid = _catalog.FindRaid("swamp");
            for (var seed = 0; seed < 300; seed++)
            {
                var sites = Sites(raid, seed);
                sites[0].HasHvt = true;
                var plan = LandmarkEncounterPolicy.Plan(raid, Native, seed, sites);
                Assert.Equal(SiteEncounterKind.Hvt, plan[0].Kind);
                Assert.All(plan.Where(e => e.Site.HasHvt || (e.Site.KeptNative && e.Site.Class == EncounterSiteClass.Sometimes)), e => Assert.Equal(0, e.Count));
            }
        }

        [Fact]
        public void PlacesAreClassifiedByEveryParent()
        {
            Assert.Equal(EncounterSiteClass.Boss, NativeEncounterPolicy.Classify(Native, new[] { "sub_pigshed_large_02", "SubLocations", "BIG_PIGSHEDS_01" }));
            Assert.Equal(EncounterSiteClass.Boss, NativeEncounterPolicy.Classify(Native, new[] { "med_junkyard_01", SowSite }));
            Assert.Equal(EncounterSiteClass.Sometimes, NativeEncounterPolicy.Classify(Native, new[] { "sub_burned_01", "Locations", "border_burnedCottage_01" }));
            Assert.Equal(EncounterSiteClass.Ordinary, NativeEncounterPolicy.Classify(Native, new[] { "sub_hunter_cottage_01", "big_hunter_01" }));
            Assert.Equal(EncounterSiteClass.Ordinary, NativeEncounterPolicy.Classify(Native, new[] { "med_maskFamily_01" }));
            Assert.Equal(new[] { SowSite }, Native.BossSites);
        }

        [Fact]
        public void SometimesPlacesKeepTheirCreaturesInAboutFourOfTenRaids()
        {
            foreach (var id in Native.SometimesSites)
            {
                foreach (var ordinal in new[] { 0, 1 })
                    Assert.InRange(Enumerable.Range(0, 4000).Count(seed => NativeEncounterPolicy.KeepsNative(Native, seed, id, ordinal)) / 4000.0, 0.36, 0.44);
            }
        }

        [Fact]
        public void TheRuinWithTheBansheeIsAnOrdinaryPlace()
        {
            Assert.Equal(EncounterSiteClass.Ordinary, NativeEncounterPolicy.Classify(Native, new[] { "gridObj_cottageRuin_2_02" }));
            Assert.Equal(11, Native.SometimesSites.Count);
        }

        [Fact]
        public void OccupancyReportComparesThePlanWithWhatIsThere()
        {
            SiteEncounter Entry(string id, SiteEncounterKind kind)
            {
                var site = new EncounterSite();
                site.Ids.Add(id);
                return new SiteEncounter { Site = site, Kind = kind };
            }

            var plan = new List<SiteEncounter>
            {
                Entry("a", SiteEncounterKind.Landmark), Entry("b", SiteEncounterKind.Empty), Entry("c", SiteEncounterKind.Defenders), Entry("d", SiteEncounterKind.Empty)
            };
            var found = new Dictionary<EncounterSite, List<string>>
            {
                [plan[0].Site] = new List<string> { "LandmarkEncounter", "DaytimePatrol", "LandmarkEncounter" },
                [plan[1].Site] = new List<string> { "ambient" }
            };
            Assert.Equal("occupied 2/4, planned 2; a[Landmark]=DaytimePatrol 1+LandmarkEncounter 2, b[Empty]=ambient 1, c[Defenders]=none",
                LandmarkEncounterPolicy.DescribeOccupancy(plan, found));
        }

        [Fact]
        public void SiegeAttackersAlwaysBelongToAFaction()
        {
            var profile = Make.Profile(0);
            FactionStandingPolicy.EnsureInitialized(profile);
            foreach (var faction in FactionStandingPolicy.All)
                Assert.Equal(faction.FactionId, FactionStandingPolicy.PickSiegeCrew(profile, faction.FactionId, 7));

            // Nobody is hostile: any of those who like the player equally little, the same one for the same siege.
            var picks = Enumerable.Range(-20, 40).Select(seed => FactionStandingPolicy.PickSiegeCrew(profile, string.Empty, seed)).ToList();
            Assert.All(picks, id => Assert.True(FactionStandingPolicy.IsKnownFaction(id)));
            Assert.Equal(FactionStandingPolicy.All.Count, picks.Distinct().Count());
            Assert.Equal(picks, Enumerable.Range(-20, 40).Select(seed => FactionStandingPolicy.PickSiegeCrew(profile, "nobody", seed)));

            foreach (var faction in FactionStandingPolicy.All.Skip(1))
                FactionStandingPolicy.Adjust(profile, faction.FactionId, 3);
            Assert.All(Enumerable.Range(0, 20), seed => Assert.Equal(FactionStandingPolicy.All[0].FactionId, FactionStandingPolicy.PickSiegeCrew(profile, null, seed)));
            Assert.True(FactionStandingPolicy.IsKnownFaction(FactionStandingPolicy.PickSiegeCrew(null, null, 3)));
        }

        [Theory]
        [InlineData("Redneck02", "Character", 0, 100, true)]
        [InlineData("RedneckBury", "Character", 0, 200, true)]
        [InlineData("Villager3_plank", "Character", 0, 200, true)]
        [InlineData("crazy_villager_cottageRuin", "Character", 0, 0, true)]
        [InlineData("Priest_miniNpc_01", "Character", 0, 0, true)]
        [InlineData("AntagonistAct2Lv4", "Character", 0, 100, true)]
        [InlineData("Muzyk_huge", "Character", 0, 200, true)]
        [InlineData("NPC/Wolfman_att", "Chomper", 1400, 400, true)]
        [InlineData("someone", "Character", 0, 303, true)]
        [InlineData("someone", "Human", 0, 400, true)]
        [InlineData("HumanSpider", "Chomper", 1200, 400, false)]
        [InlineData("Dog_01_WolfmanHideout_01", "Character", 0, 200, false)]
        [InlineData("BansheeBaby", "Character", 201, 400, false)]
        [InlineData("Banshee", "Character", 0, 400, false)]
        [InlineData("pig_big_mutant", "Character", 0, 500, false)]
        [InlineData("Pig", "Pig", 200, 500, false)]
        [InlineData("Swamper1", "Chomper", 1100, 400, false)]
        [InlineData("Kamikaze", "Chomper", 0, 400, false)]
        [InlineData("something", "Character", 0, 400, false)]
        public void PeopleAreToldFromCreatures(string name, string className, int type, int faction, bool human)
        {
            Assert.Equal(human, NativeEncounterPolicy.IsHuman(name, className, type, faction));
        }

        [Fact]
        public void PeopleSpawnPointsAreRecognised()
        {
            Assert.All(new[] { 300, 500, 550, 600, 605, 610, 650, 1300, 1400 }, t => Assert.True(NativeEncounterPolicy.IsHumanType(t)));
            Assert.All(new[] { 0, 50, 100, 200, 201, 250, 700, 900, 910, 1100, 1200 }, t => Assert.False(NativeEncounterPolicy.IsHumanType(t)));
        }

        [Fact]
        public void ShippedConfigIsValidAndHasNobodyWithoutAFaction()
        {
            Assert.Empty(Issues());
            Assert.All(_catalog.Raids.Raids, raid => Assert.True(raid.LandmarkEncounters.Enabled));
            Assert.All(_catalog.Raids.Raids.SelectMany(r => r.MapLayout.AmbientCharacters).Where(a => NativeEncounterPolicy.IsHumanPrefab(a.PrefabName)),
                a => Assert.Equal(0, a.TotalAcrossSector));
        }

        [Fact]
        public void BadConfigIsRejected()
        {
            var raid = _catalog.FindRaid("silent_forest");
            Rejects(() => raid.LandmarkEncounters.Groups[0].Prefabs.Add("Redneck"));
            Rejects(() => raid.PoiDefenders[0].Prefabs.Add("Villager"));
            Rejects(() => raid.PoiDefenders[0].PresenceChance = 1.5f);
            Rejects(() => raid.LandmarkEncounters.Groups[0].NearBoss = true);
            Rejects(() => raid.LandmarkEncounters.PresenceChance = -1f);
            Rejects(() => raid.LandmarkEncounters.MinEnemies = 500);
            Rejects(() => raid.HvtBoss.AllyFactionId = string.Empty);
            Rejects(() => raid.HomeFactionId = "nobody");
            Rejects(() => Native.BossSites.Clear());
            Rejects(() => Native.SometimesSites.Add(SowSite));
            Rejects(() => Native.KeepNativeChance = 0.9f);

            void Rejects(Action change)
            {
                var fresh = Content.Load();
                change();
                Assert.NotEmpty(Issues());
                _catalog.Raids = fresh.Raids;
                _catalog.RebuildIndexes();
                raid = _catalog.FindRaid("silent_forest");
            }
        }

        [Fact]
        public void CopiesAreIndependent()
        {
            var raid = _catalog.FindRaid("swamp");
            var copy = raid.Clone();
            copy.LandmarkEncounters.Groups[0].Prefabs.Clear();
            copy.LandmarkEncounters.Groups.RemoveAt(1);
            Assert.NotEmpty(raid.LandmarkEncounters.Groups[0].Prefabs);
            Assert.NotEqual(copy.LandmarkEncounters.Groups.Count, raid.LandmarkEncounters.Groups.Count);
            var native = Native.Clone();
            native.BossSites.Clear();
            Assert.NotEmpty(Native.BossSites);
        }

        private List<string> Issues()
        {
            return EconomyCalculator.ValidateNoArbitrage(_catalog).Where(i => i.Rule == "Encounters").Select(i => i.Detail).ToList();
        }
    }
}
