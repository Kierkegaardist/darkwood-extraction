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
    public class PersonDealPolicyTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        [Fact]
        public void NoSingleGiftBuysAFriend()
        {
            foreach (var id in new[] { "p1", "p2", "p3", "p4", "p5" })
            {
                var person = new Person { Id = id, Name = id, Model = "Villager" };
                foreach (var type in Catalog.Items.Items.Select(i => i.TypeId))
                {
                    var item = new SerializedItem { TypeId = type, Amount = 99, Durability = -1f };
                    Assert.InRange(PersonBondPolicy.GiftBond(person, item, PersonBondPolicy.GiftAmount(item, Catalog), 1, Catalog, 0), 0, PersonBondPolicy.FriendBond - 1);
                }
            }
        }

        [Fact]
        public void MapMarksAndStashTipsAreNeverAvailableInBases()
        {
            Assert.False(PersonDealPolicy.CanBuyMapMarks(isBase: true));
            Assert.True(PersonDealPolicy.CanBuyMapMarks(isBase: false));

            Assert.False(PersonDealPolicy.CanBuyStashTip(isBase: true, hasUnraidedStash: true));
            Assert.False(PersonDealPolicy.CanBuyStashTip(isBase: false, hasUnraidedStash: false));
            Assert.True(PersonDealPolicy.CanBuyStashTip(isBase: false, hasUnraidedStash: true));
        }

        private static readonly string[] AllTraits = { PeopleRoster.Medic, PeopleRoster.Scout, PeopleRoster.Carrier, PeopleRoster.Brawler, PeopleRoster.Tough, PeopleRoster.GoodShot };
        private static readonly string[] Models = { PeopleRoster.GunmanModel, PeopleRoster.PitchforkModel, PeopleRoster.PlankModel };

        private static IEnumerable<Person> Crowd(int count = 200)
        {
            for (var i = 0; i < count; i++)
                yield return new Person { Id = "p" + (i + 1), Name = "TEST" + i, Model = Models[i % 3], Traits = new List<string> { AllTraits[i % 6] }, Raids = i % 12 };
        }

        private static DealStance Stance(int kind)
        {
            return new DealStance { IsOutsider = kind == 0, IsFriendly = kind == 1 || kind == 2, IsMember = kind == 2, IsFriend = kind == 3, Bond = kind == 4 ? 60 : kind == 3 ? 100 : 0, Haggle = kind % 2 == 0 ? PersonDealPolicy.HaggleWin : 1.0 };
        }

        [Fact]
        public void PricesDifferFromManToManButNotByMuchAndStayTheSameInARaid()
        {
            var stranger = new DealStance();
            var prices = Crowd().Select(p => PersonDealPolicy.PatchPlayerPrice(new Person { Id = p.Id }, stranger, 7)).ToList();
            Assert.True(prices.Distinct().Count() > 5);
            Assert.InRange(prices.Max() / (double)prices.Min(), 1.15, 1.6);
            Assert.All(Crowd(), p =>
            {
                Assert.InRange(PersonDealPolicy.Greed(p), 0.85, 1.15);
                Assert.Equal(PersonDealPolicy.MapMarksPrice(p, stranger, 7, 5), PersonDealPolicy.MapMarksPrice(p, stranger, 7, 5));
                Assert.True(PersonDealPolicy.MapMarksPrice(p, stranger, 7, 6) > PersonDealPolicy.MapMarksPrice(p, stranger, 7, 3));
                Assert.True(PersonDealPolicy.StashTipPrice(p, stranger, 7, 2) > PersonDealPolicy.StashTipPrice(p, stranger, 7, 1));
                Assert.True(PersonDealPolicy.MapMarksPrice(p, new DealStance { IsFriendly = true }, 7, 5) < PersonDealPolicy.MapMarksPrice(p, stranger, 7, 5));
                Assert.Equal(0, PersonDealPolicy.MapMarksPrice(p, new DealStance { IsFriend = true }, 7, 5));
                Assert.Equal(0, PersonDealPolicy.StashTipPrice(p, new DealStance { IsMember = true }, 7, 1));
                Assert.InRange(PersonDealPolicy.MapMarksCount(p, true, 7), 2, 6);
                Assert.InRange(PersonDealPolicy.MapMarksCount(p, false, 7), 4, 8);
            });
        }

        [Fact]
        public void ABetterManCostsMore()
        {
            var plain = new Person { Id = "x", Model = PeopleRoster.PlankModel };
            var good = new Person { Id = "x", Model = PeopleRoster.GunmanModel, Raids = 8, Traits = new List<string> { PeopleRoster.GoodShot, PeopleRoster.Tough } };
            Assert.True(PersonDealPolicy.Worth(good) > PersonDealPolicy.Worth(plain) * 1.5);
            Assert.True(TeamPolicy.PriceOf(Catalog.Team, good, false) > TeamPolicy.PriceOf(Catalog.Team, plain, false) * 1.5);
            Assert.Equal(0, TeamPolicy.PriceOf(Catalog.Team, good, true));
            Assert.All(Crowd(), p => Assert.InRange(TeamPolicy.PriceOf(Catalog.Team, p, false), 90, 280));

            var friendly = new DealStance { IsFriendly = true };
            foreach (var seed in Enumerable.Range(0, 200))
            {
                var cheap = PersonDealPolicy.TermsFor(plain, friendly, seed, Catalog, 1.0);
                var dear = PersonDealPolicy.TermsFor(good, friendly, seed, Catalog, 1.0);
                Assert.Equal(cheap.Available, dear.Available);
                if (cheap.Price > 0)
                    Assert.True(dear.Price > cheap.Price);
                Assert.True(dear.Price >= PersonDealPolicy.TermsFor(good, friendly, seed, Catalog, 0.3).Price);
            }
        }

        [Fact]
        public void EscortsComeOnTermsOfTheirOwn()
        {
            Assert.All(Crowd(), p => Assert.True(PersonDealPolicy.TermsFor(p, new DealStance { IsFriend = true }, 3, Catalog, 1.0) is { Available: true, Price: 0, GoodsAmount: 0, Minutes: 0 }));
            Assert.All(Crowd(), p => Assert.False(PersonDealPolicy.TermsFor(p, new DealStance { Bond = 49 }, 3, Catalog, 1.0).Available));
            Assert.Contains(Crowd(), p => PersonDealPolicy.TermsFor(p, new DealStance { Bond = 50 }, 3, Catalog, 1.0).Available);
            Assert.All(Crowd(), p => Assert.True(PersonDealPolicy.TermsFor(p, new DealStance { IsMember = true }, 3, Catalog, 1.0).Available));

            var all = Crowd().Select(p => PersonDealPolicy.TermsFor(p, new DealStance { IsFriendly = true }, 3, Catalog, 1.0)).ToList();
            Assert.Contains(all, t => !t.Available && t.Refusal == "NOT FOR HIRE");
            Assert.Contains(all, t => t.GoodsAmount > 0 && Catalog.FindItem(t.GoodsTypeId) != null && t.Price == 0);
            Assert.Contains(all, t => t.Minutes > 0 && t.Price > 0);
            Assert.Contains(all, t => t.Minutes == 0 && t.Price > 0);
            Assert.All(all.Where(t => t.Available), t => Assert.True(t.GoodsAmount is >= 1 and <= 4 || t.Price is >= 20 and <= 260));
            var paid = all.Where(t => t.Price > 0).ToList();
            Assert.True(paid.Where(t => t.Minutes > 0).Average(t => t.Price) < paid.Where(t => t.Minutes == 0).Average(t => t.Price));
        }

        [Fact]
        public void NothingBoughtFromAnyoneCanBeSoldAtAProfit()
        {
            var sectors = new[] { "dry_meadow", "silent_forest", "old_woods", "swamp", "base_trader", "base_wolfman" };
            var i = 0;
            foreach (var person in Crowd())
            {
                var stance = Stance(i % 5);
                var first = PersonDealPolicy.PocketOffers(person, sectors[i % 6], 12345, Catalog, stance, i % 5 == 0);
                var repeat = PersonDealPolicy.PocketOffers(person, sectors[i % 6], 12345, Catalog, stance, i % 5 == 0);
                Assert.InRange(first.Count, 1, 2);
                Assert.Equal(first.Select(o => o.TypeId + o.Price), repeat.Select(o => o.TypeId + o.Price));
                Assert.Equal(first.Count, first.Select(o => o.TypeId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                foreach (var offer in first)
                    Assert.True(offer.Price > EconomyCalculator.GetBestSellPrice(new SerializedItem { TypeId = offer.TypeId, Durability = -1f }, Catalog) * offer.Amount);

                foreach (var entry in Catalog.Items.Items)
                {
                    foreach (var share in new[] { -1f, 0f, 0.3f, 1f })
                    {
                        var item = new SerializedItem { TypeId = entry.TypeId, Amount = Math.Min(3, entry.MaxStack), Durability = share < 0f ? -1f : entry.NominalDurability * share, Ammo = entry.HasAmmo ? entry.MaxAmmo : 0 };
                        var price = PersonDealPolicy.CarriedPrice(person, item, Catalog, stance, i);
                        var best = EconomyCalculator.GetBestSellPrice(item, Catalog);
                        Assert.True(price == 0 || price > best * item.Amount, entry.TypeId);
                        Assert.InRange(PersonDealPolicy.SellPrice(person, item, Catalog, i), 0, best);
                    }
                }
                i++;
            }
        }

        [Fact]
        public void WornThingsCostLess()
        {
            var person = new Person { Id = "p3" };
            var stance = new DealStance();
            int Price(float durability) => PersonDealPolicy.CarriedPrice(person, new SerializedItem { TypeId = "axe", Amount = 1, Durability = durability }, Catalog, stance, 1);
            Assert.True(Price(1000f) > Price(600f) && Price(600f) > Price(200f));
            Assert.Equal(Price(-1f), Price(1000f));
            var axe = new SerializedItem { TypeId = "axe", Amount = 1, Durability = 1000f };
            var worn = new SerializedItem { TypeId = "axe", Amount = 1, Durability = 10f };
            Assert.True(PersonBondPolicy.GiftBond(person, axe, 1, 1, Catalog, 0) > PersonBondPolicy.GiftBond(person, worn, 1, 1, Catalog, 0));
        }

        [Fact]
        public void KeysEssenceAndIssuedGearAreNotTraded()
        {
            var person = new Person { Id = "p1" };
            foreach (var item in new[] { Make.Item("key_radioTower_01"), Make.Item("exp_nightMushroom"), Make.Item("bandages", origin: ItemOrigin.IssuedRecovery), null })
            {
                Assert.Equal(0, PersonDealPolicy.CarriedPrice(person, item, Catalog, new DealStance { IsFriend = true }, 1));
                Assert.Equal(0, PersonDealPolicy.SellPrice(person, item, Catalog, 1));
                Assert.Equal(0, PersonBondPolicy.GiftBond(person, item, 1, 1, Catalog, 0));
            }
        }

        [Fact]
        public void ItMattersWhatIsGiven()
        {
            foreach (var person in Crowd())
            {
                var wanted = PersonBondPolicy.Wanted(person, 99, Catalog);
                Assert.Equal(wanted.TypeId, PersonBondPolicy.Wanted(person, 99, Catalog).TypeId);
                Assert.NotEqual(PersonBondPolicy.Likes(person), PersonBondPolicy.Dislikes(person));
                Assert.NotEqual(PersonBondPolicy.Dislikes(person), PersonBondPolicy.KindOf(wanted));

                int Bond(string type, int before = 0) { var i = new SerializedItem { TypeId = type, Amount = 5, Durability = -1f }; return PersonBondPolicy.GiftBond(person, i, PersonBondPolicy.GiftAmount(i, Catalog), 99, Catalog, before); }
                // Nobody becomes a friend for one common thing, and the same again counts for less.
                Assert.InRange(Bond("rag"), 1, 60);
                Assert.True(Bond("bread", 1) < Bond("bread") && Bond("bread", 3) < Bond("bread", 1));
                Assert.InRange(Bond("scalpel"), 55, PersonBondPolicy.FriendBond - 1);
                Assert.True(Bond("meat") > Bond("potato_01") || wanted.TypeId == "potato_01");
            }

            Assert.True(Crowd().Select(PersonBondPolicy.Likes).Distinct().Count() == 6);
            Assert.True(PersonBondPolicy.CareBond(0.1) > PersonBondPolicy.CareBond(0.7));
        }

        [Fact]
        public void BondIsKeptBetweenRaidsAndMakesFriends()
        {
            var profile = Make.NewCampaign(0);
            PeopleRoster.EnsureInitialized(profile);
            var men = profile.Population.People.Where(p => p.FactionId == "trader").Take(5).ToList();
            men[1].Bond = 80;
            men[2].Bond = 90;
            men[3].Bond = 85;
            men[4].WoundedFor = 2;
            CapturedRaidFacts Facts(params PersonFate[] fates) => new CapturedRaidFacts { SectorId = "dry_meadow", People = fates.ToList() };
            PeopleRoster.AfterRaid(profile, Facts(
                new PersonFate { PersonId = men[0].Id, Bond = 40 },
                new PersonFate { PersonId = men[1].Id, Bond = 30 },
                new PersonFate { PersonId = men[2].Id, Bond = 30, HitByPlayer = true },
                new PersonFate { PersonId = men[3].Id, Escort = true },
                new PersonFate { PersonId = men[4].Id, Treated = true, Bond = 45 }), "a", false, Catalog, true);
            Assert.Equal((40, false), (men[0].Bond, men[0].Grateful));
            Assert.Equal((100, true), (men[1].Bond, men[1].Grateful));
            Assert.Equal((0, false, PeopleRoster.GrudgeRaids), (men[2].Bond, men[2].Grateful, men[2].GrudgeFor));
            Assert.Equal((100, true), (men[3].Bond, men[3].Grateful));
            Assert.Equal((45, false, 0), (men[4].Bond, men[4].Grateful, men[4].WoundedFor));
            Assert.Equal(40, men[0].Clone().Bond);
        }

        [Fact]
        public void ARescuedPrisonerForgetsHisGrudgeAndABeatenAttackerIsNoFriend()
        {
            var man = new Person { GrudgeFor = 3 };
            PeopleRoster.Befriend(man);
            Assert.Equal((true, 0), (man.Grateful, man.GrudgeFor));

            var profile = Make.NewCampaign(0);
            PeopleRoster.EnsureInitialized(profile);
            var attacker = profile.Population.People.First(p => p.FactionId == "trader");
            attacker.Grateful = true;
            attacker.Bond = 100;
            BasePolicy.AfterSiege(profile, new List<PersonFate> { new PersonFate { PersonId = attacker.Id, Wounded = true } });
            Assert.Equal((false, 0, PeopleRoster.GrudgeRaids), (attacker.Grateful, attacker.Bond, attacker.GrudgeFor));
        }

        [Fact]
        public void ChancesAndJobsStayWithinBounds()
        {
            foreach (var person in Crowd())
            {
                Assert.InRange(PersonDealPolicy.HaggleChance(person, new DealStance()), 5, 90);
                Assert.True(PersonDealPolicy.HaggleChance(person, new DealStance { Bond = 90 }) > PersonDealPolicy.HaggleChance(person, new DealStance()));
                Assert.InRange(PersonDealPolicy.DemandChance(person, false, 0, 1), 5, 90);
                Assert.True(PersonDealPolicy.DemandChance(person, true, 3, 0.5) > PersonDealPolicy.DemandChance(person, false, 0, 1));
                Assert.InRange(PersonDealPolicy.Purse(person, 4, false, false), 50, 140);
                var job = PersonDealPolicy.JobOf(person, 4);
                Assert.True(job == null || job.Kills is >= 2 and <= 5 && job.Credits is >= 25 and <= 100 && job.Bond > 0);
            }
            Assert.InRange(Crowd().Count(p => PersonDealPolicy.JobOf(p, 4) != null), 60, 140);
        }

        [Fact]
        public void MerchantsAskALittleMoreOnSomeVisitsAndNeverLess()
        {
            foreach (var merchant in Catalog.Merchants.Merchants)
            {
                foreach (var offer in merchant.Offers)
                {
                    var plain = EconomyCalculator.GetBuyPrice(offer, Catalog);
                    var prices = Enumerable.Range(1, 30).Select(visit => EconomyCalculator.GetMarketPrice(offer, merchant.MerchantId, visit, 0, Catalog)).ToList();
                    Assert.All(prices, price => Assert.InRange(price, plain, (int)Math.Ceiling(plain * 1.12)));
                    if (plain >= 40)
                        Assert.True(prices.Distinct().Count() > 3, offer.TypeId);
                }
            }
        }

        [Fact]
        public void ChiefInPersonSuppliesSettleOnBaseVisitAndCannotBeRepeatedBeforeARealRaid()
        {
            var profile = Make.NewCampaign(0);
            profile.Credits = 400;
            profile.Upgrades.FieldRadioLevel = 1;
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
            MerchantTrustPolicy.EnsureInitialized(profile, 0);
            PeopleRoster.EnsureInitialized(profile);
            WarPolicy.EnsureInitialized(profile, Catalog);
            var grudgeMan = profile.Population.People.First(p => p.FactionId == "trader");
            grudgeMan.GrudgeFor = 4;

            Assert.Null(DiplomacyPolicy.InPersonSupplyRefusal(profile, "trader", 400, false));
            Assert.Equal("1 PER RAID", DiplomacyPolicy.InPersonSupplyRefusal(profile, "trader", 400, true));
            Assert.Equal("NEEDS 120 CR", DiplomacyPolicy.InPersonSupplyRefusal(profile, "trader", 50, false));

            var facts = new CapturedRaidFacts
            {
                SectorId = "base_trader",
                TradeCredits = -DiplomacyPolicy.SupplyCredits,
                SuppliedFactions = new List<string> { "trader" }
            };
            profile.ActiveRun = new ActiveRunLedger
            {
                RunId = "visit-1",
                SectorId = "base_trader",
                CapturedOutcome = RunOutcomeKind.Extracted,
                CapturedFacts = facts
            };

            var after = RaidSettlementCalculator.Settle(profile, "visit-1", Catalog, out var report);
            Assert.True(report.IsVisit);
            Assert.Equal(280, after.Credits);
            Assert.Equal(1, FactionStandingPolicy.GetStanding(after, "trader"));
            Assert.Equal(2, after.Population.People.First(p => p.Id == grudgeMan.Id).GrudgeFor);
            // Guarded against farming on a second base visit or via the radio before time passes.
            Assert.Equal("1 PER RAID", DiplomacyPolicy.InPersonSupplyRefusal(after, "trader", 280, false));
            Assert.Equal("1 PER RAID", DiplomacyPolicy.SupplyRefusal(after, "trader"));
        }
    }
}
