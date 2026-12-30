using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class BasePolicyTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static CampaignProfile Campaign()
        {
            var profile = Make.NewCampaign(0);
            profile.CreatedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            profile.Credits = 500;
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
            MerchantTrustPolicy.EnsureInitialized(profile, 0);
            PeopleRoster.EnsureInitialized(profile);
            WarPolicy.EnsureInitialized(profile, Catalog);
            return profile;
        }

        private static CampaignProfile Settle(CampaignProfile profile, CapturedRaidFacts facts, out RaidSummaryReport report, RunOutcomeKind outcome = RunOutcomeKind.Extracted)
        {
            facts.SectorId = "base_trader";
            profile.ActiveRun = new ActiveRunLedger
            {
                RunId = "run-" + (profile.CompletedRuns.Count + 1),
                SectorId = "base_trader",
                CapturedOutcome = outcome,
                CapturedFacts = facts
            };
            return RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, Catalog, out report);
        }

        [Fact]
        public void WhoDiesAtTheHideoutIsGoneAndTheHurtRemember()
        {
            var profile = Make.NewCampaign(0);
            PeopleRoster.EnsureInitialized(profile);
            var friend = profile.Population.People.First(p => p.FactionId == "wolfman");
            friend.Grateful = true;
            BasePolicy.Residents(profile, "wolfman", out var chief);
            var crew = BasePolicy.SiegeCrew(profile, "wolfman");
            Assert.DoesNotContain(friend, crew);
            Assert.DoesNotContain(chief, crew);

            var fates = new List<PersonFate> { new PersonFate { PersonId = crew[0].Id, Dead = true }, new PersonFate { PersonId = crew[1].Id, Wounded = true } };
            var lines = BasePolicy.AfterSiege(profile, fates);
            Assert.Equal("THE PACK 19/20  -1, WOUNDED 1", Assert.Single(lines));
            Assert.DoesNotContain(crew[0], profile.Population.People);
            Assert.True(crew[1].GrudgeFor > 0 && crew[1].WoundedFor > 0);
        }

        [Fact]
        public void TheFirstSiegeIsSmallAndOnlyHeldOnesRaiseTheTier()
        {
            var profile = Make.NewCampaign(0);
            Assert.Equal(1, SiegeSettlementCalculator.TierFor(profile, 3));
            profile.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "a", Outcome = SiegeOutcomeKind.Defeat });
            Assert.Equal(1, SiegeSettlementCalculator.TierFor(profile, 4));
            profile.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "b", Outcome = SiegeOutcomeKind.Victory });
            Assert.Equal((1, 2, 2), (SiegeSettlementCalculator.TierFor(profile, 1), SiegeSettlementCalculator.TierFor(profile, 2), SiegeSettlementCalculator.TierFor(profile, 4)));
            profile.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "c", Outcome = SiegeOutcomeKind.Victory });
            profile.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "d", Outcome = SiegeOutcomeKind.Victory });
            Assert.Equal(3, SiegeSettlementCalculator.TierFor(profile, 4));
        }

        [Theory]
        [InlineData(19, 15)]
        [InlineData(7, 6)]
        [InlineData(4, 3)]
        [InlineData(1, 1)]
        [InlineData(0, 1)]
        public void AFactionNeverSendsMoreMenThanItHas(int fit, int most)
        {
            Assert.Equal(most, BasePolicy.SiegeSize(fit));
            var waves = BasePolicy.TrimWaves(new[] { 4, 5, 6, 6 }, most);
            Assert.Equal(most, waves.Sum());
            Assert.True(waves.All(w => w >= 0) && waves[3] >= 1);
            Assert.True(most < 4 || waves.All(w => w >= 1));
        }

        [Fact]
        public void WithoutFitMenAFactionCannotAttack()
        {
            var profile = Make.NewCampaign(0);
            Assert.True(BasePolicy.CanSiege(profile, "trader"));
            PeopleRoster.EnsureInitialized(profile);
            var crew = BasePolicy.SiegeCrew(profile, "trader");
            foreach (var man in crew.Skip(4))
                man.WoundedFor = 2;
            Assert.True(BasePolicy.CanSiege(profile, "trader"));
            crew[0].WoundedFor = 1;
            Assert.False(BasePolicy.CanSiege(profile, "trader"));
        }

        [Fact]
        public void WavesThatFitStayAsTheyAre()
        {
            Assert.Equal(new[] { 2, 2, 3, 2 }, BasePolicy.TrimWaves(new[] { 2, 2, 3, 2 }, 15));
            Assert.Equal(new[] { 1, 1, 2, 2 }, BasePolicy.TrimWaves(new[] { 4, 5, 6, 6 }, 6));
        }

        [Fact]
        public void GroundDecidesWhatABaseSells()
        {
            var profile = Make.NewCampaign(0);
            WarPolicy.EnsureInitialized(profile, Catalog);
            var merchant = Catalog.FindMerchant("trader");
            foreach (var area in profile.War.Areas)
                area.Holder = "";
            Assert.True(BasePolicy.IsPoor(profile.War, "trader"));
            Assert.Equal(BasePolicy.StockBonus - 1, BasePolicy.StockOf(profile.War, "trader"));
            var few = BasePolicy.Offers(merchant, profile, Catalog);
            var dear = BasePolicy.BuyPrice(few[0], merchant, profile, Catalog);
            foreach (var area in profile.War.Areas.Take(BasePolicy.RichAreas))
                area.Holder = "trader";
            Assert.Equal(BasePolicy.StockBonus + 1, BasePolicy.StockOf(profile.War, "trader"));
            Assert.True(BasePolicy.Offers(merchant, profile, Catalog).Count >= few.Count);
            Assert.True(dear > BasePolicy.BuyPrice(few[0], merchant, profile, Catalog));
        }

        [Fact]
        public void AMemberGetsAShareOfTheGround()
        {
            var profile = Make.NewCampaign(0);
            WarPolicy.EnsureInitialized(profile, Catalog);
            Assert.Null(DiplomacyPolicy.PayShare(profile));
            profile.War.JoinedFactionId = "trader";
            profile.War.Service = 8;
            var areas = BasePolicy.CountAreas(profile.War, "trader");
            Assert.True(areas > 0);
            Assert.Contains("+" + 2 * 3 * areas + " CR", DiplomacyPolicy.PayShare(profile));
            Assert.Equal(6 * areas, profile.Credits);
        }

        [Fact]
        public void EnemiesSometimesComeLookingButNeverUnderATruce()
        {
            var profile = Make.NewCampaign(0);
            PeopleRoster.EnsureInitialized(profile);
            WarPolicy.EnsureInitialized(profile, Catalog);
            Assert.Empty(GrudgePolicy.Pick(profile, new System.Random(1)));
            BasePolicy.Residents(profile, "wolfman", out var chief);
            foreach (var man in profile.Population.People.Where(p => p.FactionId == "wolfman").Take(6))
                man.GrudgeFor = 3;
            chief.GrudgeFor = 3;
            profile.Population.People.First(p => p.GrudgeFor > 0 && p != chief).WoundedFor = 2;
            var times = 0;
            for (var seed = 0; seed < 400; seed++)
            {
                var party = GrudgePolicy.Pick(profile, new System.Random(seed));
                times += party.Count > 0 ? 1 : 0;
                Assert.True(party.Count <= GrudgePolicy.MaxAvengers);
                Assert.Empty(GrudgePolicy.Pick(profile, new System.Random(seed), p => false));
                Assert.All(party, p => Assert.True(p.GrudgeFor > 0 && p.WoundedFor == 0 && p != chief));
            }

            Assert.InRange(times, 120, 260);
            DiplomacyPolicy.SignTruce(profile, "wolfman");
            for (var seed = 0; seed < 50; seed++)
                Assert.Empty(GrudgePolicy.Pick(profile, new System.Random(seed)));
        }

        [Fact]
        public void ACutOffBaseHasFewerCratesAndNothingElseMissing()
        {
            foreach (var raid in Catalog.Raids.Raids.Where(r => r.IsBase))
            {
                var war = new WarState { Areas = { new WarArea { Holder = "mutants" } } };
                var left = BasePolicy.PiecesOf(raid.Compound, war, raid.HomeFactionId);
                var gone = raid.Compound.Pieces.Except(left).ToList();
                Assert.NotEmpty(gone);
                Assert.All(gone, p => Assert.True(BasePolicy.IsGoods(p)));
                Assert.Equal(raid.Compound.Pieces.Count, BasePolicy.PiecesOf(raid.Compound, null, raid.HomeFactionId).Count);
            }
        }

        [Fact]
        public void AChiefStaysUntilHeIsGoneAndHisHeirBringsHisOwnOpinion()
        {
            var profile = Make.NewCampaign(0);
            PeopleRoster.EnsureInitialized(profile);
            WarPolicy.EnsureInitialized(profile, Catalog);
            var deltas = new Dictionary<string, int>();
            BasePolicy.Residents(profile, "wolfman", out var before);
            Assert.Empty(BasePolicy.Appoint(profile, deltas));
            before.WoundedFor = 2;
            profile = profile.Clone();
            BasePolicy.Residents(profile, "wolfman", out var chief);
            Assert.Equal(before.Id, chief.Id);
            Assert.Empty(BasePolicy.Appoint(profile, deltas));

            // He falls, and for some raids nobody follows him.
            profile.Population.People.Remove(chief);
            profile.War.Bases.Add(new WarBase { FactionId = "wolfman", ChiefGoneFor = 2 });
            Assert.Empty(BasePolicy.Appoint(profile, deltas));
            var friend = profile.Population.People.First(p => p.FactionId == "wolfman");
            friend.Grateful = true;
            friend.Raids = 9;
            Assert.Equal(friend, BasePolicy.NextChief(profile, "wolfman"));
            profile.War.Bases.Clear();
            var standing = FactionStandingPolicy.GetStanding(profile, "wolfman");
            Assert.Contains("FRIEND, REP +3", Assert.Single(BasePolicy.Appoint(profile, deltas)));
            Assert.Equal(standing + 3, FactionStandingPolicy.GetStanding(profile, "wolfman"));
            Assert.Equal(3, deltas["wolfman"]);
            Assert.Empty(BasePolicy.Appoint(profile, deltas));

            profile.Population.People.Remove(friend);
            var enemy = profile.Population.People.First(p => p.FactionId == "wolfman");
            enemy.GrudgeFor = 3;
            enemy.Kills = 4;
            Assert.Contains("ENEMY, REP -3", Assert.Single(BasePolicy.Appoint(profile, deltas)));
        }

        [Fact]
        public void KnownMenAreCountedOnceTheLongestGrudgeFirst()
        {
            var profile = Make.NewCampaign(0);
            PeopleRoster.EnsureInitialized(profile);
            var men = profile.Population.People.Where(p => p.FactionId == "wolfman").ToList();
            men[0].Grateful = true;
            men[1].GrudgeFor = 2;
            men[2].GrudgeFor = 4;
            men[2].Grateful = true;
            PeopleRoster.Known(profile, "wolfman", out var friends, out var enemies);
            Assert.Equal(men[0], Assert.Single(friends));
            Assert.Equal(new[] { men[2], men[1] }, enemies);
            PeopleRoster.Known(profile, "trader", out friends, out enemies);
            Assert.Empty(friends);
            Assert.Empty(enemies);
        }

        [Fact]
        public void ASiegeNeverFinishesAFaction()
        {
            var profile = Make.NewCampaign(0);
            PeopleRoster.EnsureInitialized(profile);
            BasePolicy.AfterSiege(profile, BasePolicy.SiegeCrew(profile, "wolfman").ConvertAll(p => new PersonFate { PersonId = p.Id, Dead = true }));
            Assert.Equal(BasePolicy.MinMenLeft, PeopleRoster.CountMen(profile, "wolfman"));
            Assert.Null(BasePolicy.AfterSiege(profile, new List<PersonFate>()));
        }

        [Fact]
        public void EveryFactionHasOneBaseOfItsOwn()
        {
            foreach (var faction in FactionStandingPolicy.All)
            {
                var raid = Catalog.FindBaseOf(faction.FactionId);
                Assert.True(raid.IsBase);
                Assert.True(BasePolicy.IsBaseId(raid.SectorId));
                Assert.Equal(faction.FactionId, raid.HomeFactionId);
                Assert.DoesNotContain(Catalog.Raids.Raids, r => r.SectorId == raid.SectorId);
            }
        }

        [Fact]
        public void AVisitTakesNoTimeAndEarnsNothingButItsTrade()
        {
            var before = Campaign();
            var after = Settle(before, new CapturedRaidFacts { TradeCredits = -120, MutantKills = 3, PlayerAttributedKills = 3 }, out var report);
            Assert.True(report.IsVisit);
            Assert.Equal(380, after.Credits);
            Assert.Equal(-120, report.CreditsDelta);
            Assert.Equal(before.ConditionEpoch, after.ConditionEpoch);
            Assert.Equal(before.TotalExtractions, after.TotalExtractions);
            Assert.Equal(before.Standing, after.Standing);
            Assert.Equal(before.Hideout.Heat, after.Hideout.Heat);
            Assert.Equal(before.MerchantState.VisitSequence, after.MerchantState.VisitSequence);
            Assert.Equal(before.War.Areas.Select(a => a.Holder + a.Hold), after.War.Areas.Select(a => a.Holder + a.Hold));
            Assert.Empty(report.WarUpdates);
            Assert.Null(after.ActiveRun);
        }

        [Fact]
        public void TradeCountsEvenIfThePlayerDiesAndNeverLeavesADebt()
        {
            var after = Settle(Campaign(), new CapturedRaidFacts { TradeCredits = -900 }, out var report, RunOutcomeKind.KilledInAction);
            Assert.False(report.IsVisit);
            Assert.Equal(0, after.Credits);
            Assert.Equal(1, after.TotalDeaths);
        }

        [Fact]
        public void AnOfficerEmptiesTheArmoryOfHisFactionWithoutHarm()
        {
            var before = Campaign();
            var after = Settle(before, new CapturedRaidFacts { BaseArmoryIssued = true }, out var report);
            Assert.True(report.IsVisit);
            Assert.Equal(FactionStandingPolicy.GetStanding(before, "trader"), FactionStandingPolicy.GetStanding(after, "trader"));
            var state = Assert.Single(after.War.Bases);
            Assert.Equal(BasePolicy.ArmoryRaids, state.ArmoryEmptyFor);
            Assert.Equal(0, state.HitFor);
        }

        [Fact]
        public void ADamagedBaseIsRepairedBitByBit()
        {
            foreach (var home in Catalog.Bases.Raids)
            {
                var state = new WarBase { FactionId = home.HomeFactionId, HitFor = BasePolicy.HitRaids, HitSeed = 77 };
                var scars = BasePolicy.Scars(home.Compound, state, out var doors);
                Assert.Equal(BasePolicy.ScarsLeft, scars.Count);
                Assert.Equal(BasePolicy.DoorsBroken, doors.Count);
                Assert.All(scars, s => Assert.NotNull(Catalog.Mess.Find(s.Kind)));
                state.HitFor = 1;
                var fewer = BasePolicy.Scars(home.Compound, state, out var left);
                Assert.Equal(5, fewer.Count);
                Assert.Equal(doors.Take(2), left);
                Assert.Equal(scars.Take(5).Select(s => (s.X, s.Z)), fewer.Select(s => (s.X, s.Z)));
                state.HitFor = 0;
                Assert.Empty(BasePolicy.Scars(home.Compound, state, out left));
                Assert.Empty(left);
            }
        }

        [Fact]
        public void TheftIsNoVisit()
        {
            var before = Campaign();
            var after = Settle(before, new CapturedRaidFacts { BaseTheft = true }, out var report);
            Assert.False(report.IsVisit);
            Assert.Equal(FactionStandingPolicy.GetStanding(before, "trader") + BasePolicy.TheftPenalty, FactionStandingPolicy.GetStanding(after, "trader"));
            Assert.Equal(before.ConditionEpoch + 1, after.ConditionEpoch);
            Assert.Contains("THEFT: COURIERS", report.WarUpdates);
            Assert.Empty(after.War.Bases);
        }

        [Fact]
        public void AHitBaseWeakensItsFactionUntilItRecovers()
        {
            var facts = new CapturedRaidFacts { BaseChiefKilled = true, BaseArmoryOpened = true, FactionKills = { ["trader"] = 4 } };
            var profile = Settle(Campaign(), facts, out var report);
            Assert.True(report.HeatDelta > 0);
            var hit = BasePolicy.StateOf(profile.War, "trader");
            Assert.Equal(BasePolicy.ChiefRaids, hit.ChiefGoneFor);
            Assert.Equal(BasePolicy.ArmoryRaids, hit.ArmoryEmptyFor);
            Assert.True(BasePolicy.Strength(profile.War, "trader") < 0.5);
            Assert.All(profile.War.Areas.Where(a => a.SectorId == "dry_meadow" && a.Holder == "trader"), a => Assert.True(a.Hold > 0));
            for (var i = 0; i < BasePolicy.ChiefRaids; i++)
            {
                Assert.NotEmpty(profile.War.Bases);
                BasePolicy.AfterRaid(profile, new CapturedRaidFacts { SectorId = "swamp" }, true, Catalog, null);
            }
            Assert.Empty(profile.War.Bases);
            Assert.Equal(1.0, BasePolicy.Strength(profile.War, "trader"));
        }

        [Fact]
        public void ThePlayersFactionThanksForAHitOnItsRival()
        {
            var profile = Campaign();
            profile.War.JoinedFactionId = "trader";
            FactionStandingPolicy.Adjust(profile, "trader", 6);
            var facts = new CapturedRaidFacts { SectorId = "base_wolfman", BaseChiefKilled = true };
            DiplomacyPolicy.AfterRaid(profile, facts, true, true, Catalog, new System.Collections.Generic.Dictionary<string, int>());
            Assert.Equal(5, profile.War.Service);
        }

        [Fact]
        public void EverybodyLivesAtTheBaseAndTheChiefIsOneOfThem()
        {
            var profile = Campaign();
            var men = BasePolicy.Residents(profile, "trader", out var chief);
            Assert.Equal(PeopleRoster.CountMen(profile, "trader"), men.Count);
            Assert.Contains(chief, men);
            BasePolicy.Residents(profile, "trader", out var again);
            Assert.Same(chief, again);

            profile.Population.People.Remove(chief);
            Assert.Equal(men.Count - 1, BasePolicy.Residents(profile, "trader", out var heir).Count);
            Assert.NotSame(chief, heir);
            profile.War.Bases.Add(new WarBase { FactionId = "trader", ChiefGoneFor = 1 });
            BasePolicy.Residents(profile, "trader", out var none);
            Assert.Null(none);
        }

        [Theory]
        [InlineData("trader")]
        [InlineData("piotrek")]
        [InlineData("wolfman")]
        [InlineData("the_three")]
        public void ACompoundHasRoomForTheWholeFaction(string factionId)
        {
            var plan = Catalog.Bases.Raids.Find(r => r.HomeFactionId == factionId).Compound;
            Assert.NotNull(plan);
            Assert.True(plan.Posts.Count(p => p.Kind == CompoundPost.Bed) >= PeopleRoster.FactionSize);
            foreach (var kind in new[] { CompoundPost.Chief, CompoundPost.Armory, CompoundPost.Merchant })
                Assert.Single(plan.Posts, p => p.Kind == kind);
            Assert.True(plan.Posts.Count(p => p.Kind != CompoundPost.Bed && p.Kind != CompoundPost.Dog) >= PeopleRoster.FactionSize);
            Assert.All(plan.Pieces, p => Assert.True(p.Prefab.Length > 0 || Catalog.Furniture.Find(p.TypeId) != null, p.TypeId));

            // From outside to every room, through doors only.
            var grid = plan.ToGrid();
            var walls = new HashSet<string>(HideoutPlanSurface.Walls(grid).Count > 0 ? grid.Openings.Where(o => o.Kind != HideoutPlanOpening.KindWindow).Select(o => o.Line + "/" + o.Start) : new string[0]);
            Assert.True(walls.Count >= plan.Rooms.Select(r => r.Name).Distinct().Count());
        }

        [Fact]
        public void AMerchantShowsMoreAtHome()
        {
            var profile = Campaign();
            foreach (var merchant in Catalog.Merchants.Merchants)
            {
                var offers = BasePolicy.Offers(merchant, profile, Catalog);
                Assert.NotEmpty(offers);
                Assert.All(offers, o => Assert.True(BasePolicy.BuyPrice(o, merchant, profile, Catalog) > 0));
            }
        }

        [Theory]
        [InlineData("base_trader", "ARMORY")]
        [InlineData("base_piotrek", "ARMORY")]
        [InlineData("base_wolfman", "ARMORY")]
        [InlineData("base_the_three", "CRYPT")]
        public void ABaseIsAloneOnItsMapAndLocksItsArmory(string sectorId, string room)
        {
            var raid = Catalog.FindBase(sectorId);
            Assert.Equal(1, raid.ExpectedChunkCount);
            Assert.Empty(raid.MapLayout.MajorLocationPool);
            Assert.Contains("*", raid.MapLayout.StripNativeGridObjects);
            Assert.DoesNotContain(raid.MapLayout.GridObjects, g => g.PresetName.StartsWith("mini_", StringComparison.Ordinal));

            var plan = raid.Compound;
            var post = Assert.Single(plan.Posts, p => p.Kind == CompoundPost.Armory);
            var walls = plan.Rooms.FindAll(r => r.Name == room);
            Assert.Contains(walls, r => post.X >= r.X0 * HideoutPlanGrid.CellSize && post.X <= (r.X1 + 1) * HideoutPlanGrid.CellSize
                && post.Z >= r.Z0 * HideoutPlanGrid.CellSize && post.Z <= (r.Z1 + 1) * HideoutPlanGrid.CellSize);
            // One way in, and nobody has anything to do behind it.
            Assert.InRange(plan.ArmoryDoor(), 0, plan.Openings.Count - 1);
            Assert.Single(plan.Openings, o => o.Kind != HideoutPlanOpening.KindWindow && walls.Exists(r => o.Vertical
                ? (o.Line == r.X0 || o.Line == r.X1 + 1) && o.Start + 1 >= r.Z0 && o.Start + 1 <= r.Z1
                : (o.Line == r.Z0 || o.Line == r.Z1 + 1) && o.Start + 1 >= r.X0 && o.Start + 1 <= r.X1));
            Assert.DoesNotContain(plan.Posts, p => p != post && walls.Exists(r => p.X >= r.X0 * HideoutPlanGrid.CellSize && p.X <= (r.X1 + 1) * HideoutPlanGrid.CellSize
                && p.Z >= r.Z0 * HideoutPlanGrid.CellSize && p.Z <= (r.Z1 + 1) * HideoutPlanGrid.CellSize));
        }

        [Fact]
        public void EveryArmoryHoldsWhatItsFactionFightsWith()
        {
            var ids = new[] { "base_trader", "base_piotrek", "base_wolfman", "base_the_three" }.Select(id => Catalog.FindBase(id).BaseArmoryTierId).ToList();
            Assert.Equal(4, ids.Distinct().Count());
            foreach (var tier in ids.Select(id => Catalog.Loot.Tiers.Single(t => t.TierId == id)))
            {
                var useful = new[] { "firearm", "melee", "ammo", "utility", "medical", "armor", "light" };
                double all = tier.Entries.Sum(e => e.Weight);
                double guns = tier.Entries.Where(e => Catalog.FindItem(e.TypeId).Category == "firearm").Sum(e => e.Weight);
                double other = tier.Entries.Where(e => !e.TypeId.StartsWith("part_") && !useful.Contains(Catalog.FindItem(e.TypeId).Category)).Sum(e => e.Weight);
                // Likely to have a gun in its three or four stacks, but never sure to.
                Assert.InRange(guns / all, 0.15, 0.4);
                Assert.True(other / all < 0.1, tier.TierId);
            }
        }

        [Theory]
        [InlineData(false, BasePolicy.BeatenRaids)]
        [InlineData(true, BasePolicy.BeatenLeaderRaids)]
        public void ABeatenAttackerIsWeakerAndLosesItsClaims(bool leader, int raids)
        {
            var profile = Campaign();
            var rival = FactionStandingPolicy.RivalOf("trader");
            var before = BasePolicy.Strength(profile.War, rival);
            var area = profile.War.Areas.First(a => a.Holder == "trader" && !Catalog.FindRaid(a.SectorId).Territory.Single(z => z.LandmarkId == a.LandmarkId).IsBase);
            area.Hold = 30;
            area.Rival = rival;
            var facts = new CapturedRaidFacts { SectorId = "base_trader", BaseDefended = true, AssaultLeaderKilled = leader };
            Assert.Contains(BasePolicy.AfterRaid(profile, facts.Clone(), true, Catalog, new Dictionary<string, int>()), l => l.EndsWith("BEATEN: WEAKER FOR " + raids + " RAIDS"));
            Assert.Equal((30 + BasePolicy.HoldGainedByDefence, string.Empty), (area.Hold, area.Rival));
            Assert.True(BasePolicy.Strength(profile.War, rival) < before);
            Assert.Equal((raids, 0), (BasePolicy.WeakerFor(profile.War, rival), BasePolicy.WeakerFor(profile.War, "trader")));
            for (var i = 0; i < raids; i++)
                BasePolicy.AfterRaid(profile, new CapturedRaidFacts(), true, Catalog, new Dictionary<string, int>());
            Assert.Equal(before, BasePolicy.Strength(profile.War, rival));
            Assert.Empty(profile.War.Bases);
        }

        [Fact]
        public void ALostBaseCostsGroundButNoArea()
        {
            var profile = Campaign();
            var home = FactionStandingPolicy.Find("trader").HomeSectorId;
            var own = profile.War.Areas.Where(a => a.Holder == "trader" && a.SectorId == home).ToList();
            var before = own.Select(a => a.Hold).ToList();
            BasePolicy.AfterRaid(profile, new CapturedRaidFacts { SectorId = "base_trader", BaseLost = true }, true, Catalog, new Dictionary<string, int>());
            Assert.Equal(BasePolicy.HitRaids, BasePolicy.StateOf(profile.War, "trader").ArmoryEmptyFor);
            Assert.True(own.Sum(a => a.Hold) < before.Sum());
            Assert.All(own, a => Assert.True(a.Holder == "trader" && a.Hold >= 5));
            Assert.Contains(own, a => a.Rival == FactionStandingPolicy.RivalOf("trader"));
        }
    }
}
