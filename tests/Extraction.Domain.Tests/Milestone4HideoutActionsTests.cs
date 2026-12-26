using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class GeneratorFuelServiceTests
    {
        private readonly GeneratorFuelService _fuel = new GeneratorFuelService();

        [Theory]
        [InlineData(200f, 100)]
        [InlineData(100f, 50)]
        [InlineData(20f, 10)]
        [InlineData(0f, 0)]
        [InlineData(-1f, 100)] // full
        [InlineData(1.99f, 0)]
        [InlineData(21.9f, 10)] // never rounded up
        [InlineData(500f, 100)]
        [InlineData(float.NaN, 0)]
        public void GasolineDurabilityBecomesHalfAsMuchFuel(float durability, int fuel)
        {
            Assert.Equal(fuel, _fuel.CalculateFuelFromGasolineDurability(durability));
        }

        [Theory]
        [InlineData(8, 6)]
        [InlineData(3, 3)]
        [InlineData(6, 5)]
        [InlineData(4, 3)]
        [InlineData(5, 4)]
        [InlineData(10, 8)]
        [InlineData(1, 1)]
        [InlineData(0, 0)]
        [InlineData(-4, 0)]
        public void EngineersPayAQuarterLessRoundedUp(int baseCost, int discounted)
        {
            Assert.Equal(Math.Max(0, baseCost), _fuel.ResolveFuelCost(Engineer(0), baseCost));
            Assert.Equal(Math.Max(0, baseCost), _fuel.ResolveFuelCost(null, baseCost));
            for (var rank = 1; rank <= 3; rank++)
                Assert.Equal(discounted, _fuel.ResolveFuelCost(Engineer(rank), baseCost));
        }

        [Theory]
        [InlineData(0, 200)]
        [InlineData(1, 200)]
        [InlineData(2, 230)]
        [InlineData(3, 260)]
        [InlineData(9, 260)]
        public void EngineersHaveALargerTank(int rank, int capacity)
        {
            Assert.Equal(capacity, _fuel.GetMaxFuelCapacity(Engineer(rank)));
        }

        [Fact]
        public void PowerNeedsBothTheSwitchAndTheFuel()
        {
            var profile = new CampaignProfile();
            Assert.False(_fuel.IsPowerAvailable(profile, 0));
            profile.Hideout.GeneratorOn = true;
            Assert.True(_fuel.IsPowerAvailable(profile, 50));
            Assert.False(_fuel.IsPowerAvailable(profile, 51));
            Assert.True(_fuel.IsPowerAvailable(profile, -5));
            profile.Hideout.GeneratorFuelUnits = 0;
            Assert.False(_fuel.IsGeneratorOn(profile));
            profile.Hideout.GeneratorFuelUnits = -3;
            Assert.Equal(0, _fuel.GetCurrentFuelUnits(profile));
            profile.Hideout = null;
            Assert.Equal((0, false), (_fuel.GetCurrentFuelUnits(profile), _fuel.IsGeneratorOn(profile)));
            Assert.Equal((0, 200), (_fuel.GetCurrentFuelUnits(null), _fuel.GetMaxFuelCapacity(null)));
        }

        [Theory]
        [InlineData(50, 200f, 100, "")]
        [InlineData(150, -1f, 50, "")]
        [InlineData(200, 200f, 0, "full")]
        [InlineData(300, 200f, 0, "full")]
        [InlineData(50, 1.9f, 0, "empty")]
        public void ARefuelQuoteIsLimitedByTheCanAndTheTank(int fuel, float durability, int transfer, string reason)
        {
            var profile = new CampaignProfile { CampaignRevision = 7, Hideout = { GeneratorFuelUnits = fuel } };
            var quote = _fuel.QuoteRefuel(profile, durability);
            Assert.Equal((transfer > 0, transfer, 7L), (quote.Allowed, quote.FuelDelta, quote.CampaignRevision));
            Assert.Contains(reason, quote.RefusalReason);
            Assert.Equal(transfer > 0, quote.RefusalReason.Length == 0);
        }

        private static CampaignProfile Engineer(int rank) => new CampaignProfile { Hideout = { PerkRanks = { ["engineer"] = rank } } };
    }

    public class OvenPerkServiceTests
    {
        private readonly OvenPerkService _perks = new OvenPerkService();

        [Fact]
        public void TheTreeHasThreeBranchesOfThreeRanksCostingTwoFourAndSeven()
        {
            var perks = _perks.GetAllPerks();
            Assert.Equal(9, perks.Count);
            foreach (var branch in new[] { "survivor", "scavenger", "engineer" })
            {
                var ranks = perks.Where(p => p.BranchId == branch).ToList();
                Assert.Equal(new[] { (1, 2), (2, 4), (3, 7) }, ranks.Select(p => (p.Rank, p.CookedEssenceCost)));
                Assert.All(ranks, p => Assert.Equal(branch, p.Branch.ToString().ToLowerInvariant()));
            }
            Assert.All(perks, p => Assert.True(p.ActiveInM4A));
            Assert.All(perks, p => Assert.Equal(string.Empty, p.FutureNote)); // every perk works now
            Assert.Equal(new[]
            {
                "+10 max stamina.", "+15% stamina recovery.", "Emergency treatment triggers at 40% HP, heals 65%, refills stamina and cures bleeding/poison.",
                "Vault unlock time: 3s -> 2s.", "Extraction hold time -1.5s.", "Radio cache arrives 45s earlier. +5% high-value container odds.",
                "-25% generator fuel costs.", "+30 tank capacity. +30% barricade durability.", "+30 tank capacity. -20% siege fuel burn. Standing barricades mend 15% after siege victory."
            }, perks.Select(p => p.Description));

            perks[0].CookedEssenceCost = 0; // a caller cannot change the price
            Assert.Equal(2, _perks.GetAllPerks()[0].CookedEssenceCost);
        }

        [Fact]
        public void WithoutPerksEveryModifierHasItsDefault()
        {
            var defaults = JsonConvert.SerializeObject(HideoutPerkModifiers.Default);
            Assert.Equal(defaults, JsonConvert.SerializeObject(_perks.ResolveModifiers(null)));
            Assert.Equal(defaults, JsonConvert.SerializeObject(_perks.ResolveModifiers(new CampaignProfile())));
        }

        [Theory]
        [InlineData(1, 10f, 1f, 0.35f, 0.50f)]
        [InlineData(2, 10f, 1.15f, 0.35f, 0.50f)]
        [InlineData(3, 10f, 1.15f, 0.40f, 0.65f)]
        public void SurvivorModifiers(int rank, float stamina, float regen, float trigger, float heal)
        {
            var m = _perks.ResolveModifiers(With("survivor", rank));
            Assert.Equal((stamina, regen, trigger, heal), (m.BonusMaxStamina, m.StaminaRegenMultiplier, m.EmergencyTriggerHealthFraction, m.EmergencyHealFraction));
            Assert.Equal(rank == 3, m.EmergencyCuresAndRestoresStamina);
            Assert.Equal((0f, 1f, 0), (m.VaultUnlockDurationDeltaSeconds, m.FuelCostMultiplier, m.BonusGeneratorCapacity));
        }

        [Theory]
        [InlineData(1, -1f, 0f, 0f)]
        [InlineData(2, -1f, -1.5f, 0f)]
        [InlineData(3, -1f, -1.5f, 45f)]
        public void ScavengerModifiers(int rank, float vault, float extraction, float lead)
        {
            var m = _perks.ResolveModifiers(With("scavenger", rank));
            Assert.Equal((vault, extraction, lead), (m.VaultUnlockDurationDeltaSeconds, m.ExtractionDurationDeltaSeconds, m.LastTransmissionLeadBonusSeconds));
            Assert.Equal(rank == 3 ? 5 : 0, m.BonusHighValueContainerWeight);
        }

        [Theory]
        [InlineData(1, 0.75f, 0, 1f, 1f)]
        [InlineData(2, 0.75f, 30, 1.3f, 1f)]
        [InlineData(3, 0.75f, 60, 1.3f, 0.8f)]
        public void EngineerModifiers(int rank, float cost, int capacity, float barricades, float drain)
        {
            var m = _perks.ResolveModifiers(With("engineer", rank));
            Assert.Equal((cost, capacity, barricades, drain), (m.FuelCostMultiplier, m.BonusGeneratorCapacity, m.BarricadeHpMultiplier, m.SiegeFuelDrainMultiplier));
            Assert.Equal(rank == 3 ? 0.15f : 0f, m.PostSiegeBarricadeRepairFraction);
        }

        [Fact]
        public void RanksAreClampedAndIgnoreCase()
        {
            var profile = new CampaignProfile { Hideout = { PerkRanks = new Dictionary<string, int> { ["Engineer"] = 9, ["survivor"] = -2 } } };
            Assert.Equal(3, _perks.GetPerkRank(profile, "ENGINEER"));
            Assert.Equal(0, _perks.GetPerkRank(profile, "survivor"));
            Assert.Equal(0, _perks.GetPerkRank(profile, "nothing"));
            Assert.Equal(0, _perks.GetPerkRank(profile, null));
            Assert.Equal(0, _perks.GetPerkRank(null, "engineer"));
        }

        [Theory]
        [InlineData(0, 1, 2, true)]
        [InlineData(0, 1, 1, false)] // too poor
        [InlineData(0, 2, 99, false)] // skips a rank
        [InlineData(1, 1, 99, false)] // bought before
        [InlineData(1, 2, 4, true)]
        [InlineData(1, 2, 3, false)]
        [InlineData(2, 3, 7, true)]
        [InlineData(2, 3, 6, false)]
        [InlineData(3, 4, 99, false)]
        [InlineData(0, 0, 99, false)]
        public void RanksAreBoughtInOrder(int current, int rank, int cooked, bool allowed)
        {
            var profile = With("scavenger", current);
            profile.Hideout.CookedEssence = cooked;
            Assert.Equal(allowed, _perks.CanUnlockPerk(profile, "Scavenger", rank, out var reason));
            Assert.Equal(allowed, reason.Length == 0);
        }

        [Fact]
        public void NothingUnlocksDuringARaidOrSiegeOrInAnUnknownBranch()
        {
            var profile = new CampaignProfile { Hideout = { CookedEssence = 99 } };
            Assert.False(_perks.CanUnlockPerk(null, "survivor", 1, out _));
            Assert.False(_perks.CanUnlockPerk(profile, "hunter", 1, out _));
            profile.ActiveSiege = new ActiveSiegeLedger();
            Assert.False(_perks.CanUnlockPerk(profile, "survivor", 1, out _));
            profile.ActiveSiege = null;
            profile.ActiveRun = new ActiveRunLedger();
            Assert.False(_perks.CanUnlockPerk(profile, "survivor", 1, out _));
        }

        private static CampaignProfile With(string branch, int rank) => new CampaignProfile { Hideout = { PerkRanks = { [branch] = rank } } };
    }

    /// <summary>A store in which somebody else always saves just before the caller does.</summary>
    public class RacingStore : DispatchProxy
    {
        private ICampaignStore _inner;

        public static ICampaignStore Around(ICampaignStore inner)
        {
            var proxy = Create<ICampaignStore, RacingStore>();
            ((RacingStore)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == nameof(ICampaignStore.ApplyProfileMutation))
            {
                _inner.ApplyProfileMutation(p => p, _inner.Current.CampaignRevision);
                return _inner.ApplyProfileMutation((Func<CampaignProfile, CampaignProfile>)args[0], (long)args[1]);
            }
            return method.Invoke(_inner, args);
        }
    }

    public class HideoutActionServiceTests
    {
        private readonly ContentCatalog _catalog = Content.Load();
        private readonly CampaignProfile _profile = Make.NewCampaign(500);
        private MemoryStore _store;

        public HideoutActionServiceTests()
        {
            _profile.Hideout.GeneratorOn = true;
            _store = new MemoryStore(_profile);
        }

        private HideoutState Hideout => _store.Current.Hideout;
        private HomeInventorySnapshot Home => _store.Current.HomeInventory;
        private HideoutActionService Service => new HideoutActionService(_store, _catalog, new GeneratorFuelService(), new OvenPerkService());

        [Fact]
        public void RealContentHasNoArbitrage()
        {
            Assert.Equal(200f, _catalog.FindItem("gasoline").NominalDurability);
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        [Fact]
        public void EveryDependencyIsRequired()
        {
            var fuel = new GeneratorFuelService();
            var perks = new OvenPerkService();
            Assert.Throws<ArgumentNullException>(() => new HideoutActionService(null, _catalog, fuel, perks));
            Assert.Throws<ArgumentNullException>(() => new HideoutActionService(_store, null, fuel, perks));
            Assert.Throws<ArgumentNullException>(() => new HideoutActionService(_store, _catalog, null, perks));
            Assert.Throws<ArgumentNullException>(() => new HideoutActionService(_store, _catalog, fuel, null));
        }

        // ---- generator ----

        [Fact]
        public void TheGeneratorOnlyStartsWithFuel()
        {
            Assert.True(Service.SetGeneratorPower(false).Success);
            Assert.Equal((false, 2L), (Hideout.GeneratorOn, _store.Current.CampaignRevision));
            var on = Service.SetGeneratorPower(true);
            Assert.True(on.Success && on.GeneratorOn && Hideout.GeneratorOn);
            Assert.Equal((3L, 0, 50), (on.CommittedRevision, on.FuelDelta, on.NewFuelUnits));

            Assert.True(Service.SetGeneratorPower(true).Success); // already on: nothing to save
            Assert.Equal(3, _store.Current.CampaignRevision);

            Hideout.GeneratorOn = false;
            Hideout.GeneratorFuelUnits = 0;
            Refused(Service.SetGeneratorPower(true), 3);
            Assert.False(Hideout.GeneratorOn);
        }

        [Theory]
        [InlineData("backpack")]
        [InlineData("hotbar")]
        [InlineData("stash")]
        public void AFullCanGivesAHundredFuelAndIsUsedUp(string kind)
        {
            var home = _profile.HomeInventory.Clone();
            var can = Put(home, kind, 1, Make.Item("gasoline"));
            var before = Json(home);
            var result = Service.RefuelGenerator(home, Ref(kind, 1, can));
            Assert.True(result.Success, result.Feedback);
            Assert.Equal((100, 150), (result.FuelDelta, result.NewFuelUnits));
            Assert.True(result.RequiresInventoryRefresh);
            Assert.Equal((150, 2L), (Hideout.GeneratorFuelUnits, _store.Current.CampaignRevision));
            Assert.Empty(InventoryOperations.EnumerateItems(Home));
            Assert.Equal(before, Json(home)); // the caller's snapshot is untouched
        }

        [Theory]
        [InlineData(170, -1f, 30, 140f)]
        [InlineData(170, 100f, 30, 40f)]
        [InlineData(50, 21f, 10, 1f)]
        public void APartlyUsedCanStaysInItsSlot(int fuel, float durability, int transferred, float remaining)
        {
            Hideout.GeneratorFuelUnits = fuel;
            var home = _profile.HomeInventory.Clone();
            var can = Put(home, "stash", 5, Make.Item("gasoline", durability: durability));
            var quote = Service.QuoteRefuelGenerator(_store.Current, home, Ref("stash", 5, can));
            Assert.Equal((true, transferred, -2f * transferred), (quote.Allowed, quote.FuelDelta, quote.MaterialDeltas.Single().NativeDurabilityDelta));

            Assert.True(Service.RefuelGenerator(home, Ref("stash", 5, can)).Success);
            Assert.Equal(fuel + transferred, Hideout.GeneratorFuelUnits);
            var slot = Assert.Single(Home.Stash.Slots);
            Assert.Equal((5, can.InstanceId, remaining), (slot.Index, slot.Item.InstanceId, slot.Item.Durability));
        }

        [Fact]
        public void TheLargerEngineerTankCanBeFilled()
        {
            Hideout.GeneratorFuelUnits = 200;
            Hideout.PerkRanks["engineer"] = 3;
            var home = _profile.HomeInventory.Clone();
            var can = Put(home, "stash", 0, Make.Item("gasoline"));
            Assert.Equal(60, Service.RefuelGenerator(home, Ref("stash", 0, can)).FuelDelta);
            Assert.Equal((260, 80f), (Hideout.GeneratorFuelUnits, Home.Stash.Slots.Single().Item.Durability));
        }

        [Fact]
        public void UnusableFuelIsRefused()
        {
            var home = _profile.HomeInventory.Clone();
            var full = Put(home, "stash", 0, Make.Item("gasoline"));
            var empty = Put(home, "stash", 1, Make.Item("gasoline", durability: 1.9f));
            var issued = Put(home, "stash", 2, Make.Item("gasoline", origin: ItemOrigin.IssuedRecovery));
            var rag = Put(home, "stash", 3, Make.Item("rag"));
            var many = Put(home, "stash", 4, Make.Item("gasoline", 2));
            var pouched = Make.Item("gasoline");
            InventoryOperations.SetSlot(_store.Current.SecurePouch, 0, pouched);

            Refused(Service.RefuelGenerator(home, Ref("stash", 1, empty)));
            Refused(Service.RefuelGenerator(home, Ref("stash", 2, issued)));
            Refused(Service.RefuelGenerator(home, Ref("stash", 3, rag)));
            Refused(Service.RefuelGenerator(home, Ref("stash", 4, many)));
            Refused(Service.RefuelGenerator(home, Ref("secure_pouch", 0, pouched)));
            Refused(Service.RefuelGenerator(home, Ref("pouch", 0, pouched)));
            Refused(Service.RefuelGenerator(home, new NativeItemReference { InstanceId = pouched.InstanceId }));
            Refused(Service.RefuelGenerator(home, Ref("secure_pouch", 0, full))); // the container has to be right as well
            Refused(Service.RefuelGenerator(home, Ref("somewhere", 0, full)));
            Refused(Service.RefuelGenerator(home, Ref("hotbar", 0, full)));
            Refused(Service.RefuelGenerator(home, Ref("stash", 1, full)));
            Refused(Service.RefuelGenerator(home, new NativeItemReference()));
            Refused(Service.RefuelGenerator(home, null));
            Refused(Service.RefuelGenerator(null, Ref("stash", 0, full)));
            Hideout.GeneratorFuelUnits = 200;
            Refused(Service.RefuelGenerator(home, Ref("stash", 0, full)));
            Hideout.GeneratorFuelUnits = 50;
            Assert.True(Service.RefuelGenerator(home, new NativeItemReference { InstanceId = full.InstanceId }).Success);
        }

        // ---- shared rules ----

        [Fact]
        public void EveryActionIsRefusedDuringARaidOrASiege()
        {
            ReadyForEverything();
            var home = Home.Clone();
            var can = Put(home, "hotbar", 0, Make.Item("gasoline"));
            var quote = QuoteWorn(home, out _, ("tape", 2, 0f));
            Assert.True(quote.UsesGeneratorPower && quote.CanExecute, quote.RefusalReason);
            foreach (var siege in new[] { true, false })
            {
                _store.Current.ActiveSiege = siege ? new ActiveSiegeLedger() : null;
                _store.Current.ActiveRun = siege ? null : new ActiveRunLedger();
                Refused(Service.SetGeneratorPower(false));
                Refused(Service.RefuelGenerator(home, Ref("hotbar", 0, can)));
                Refused(Service.CallMerchant("piotrek"));
                Refused(Service.ExecutePoweredCraft(home, AlcoholBandage()));
                Refused(Service.ExecutePoweredRepair(home, quote));
                Refused(Service.PrepareEmergencyTreatment());
                Refused(Service.CookEssenceBatch());
                Refused(Service.UnlockPerk("survivor", 1));
            }
        }

        [Fact]
        public void WithoutACampaignEverythingIsRefused()
        {
            _store = new MemoryStore(null);
            var home = new HomeInventorySnapshot();
            Assert.False(Service.SetGeneratorPower(true).Success);
            Assert.False(Service.RefuelGenerator(home, null).Success);
            Assert.False(Service.CallMerchant("piotrek").Success);
            Assert.False(Service.ExecutePoweredCraft(home, AlcoholBandage()).Success);
            Assert.False(Service.ExecutePoweredRepair(home, new RepairQuote()).Success);
            Assert.False(Service.QuoteRepair(null, home, null, null, 100f, true).CanExecute);
            Assert.False(Service.PrepareEmergencyTreatment().Success);
            Assert.False(Service.CookEssenceBatch().Success);
            Assert.False(Service.UnlockPerk("survivor", 1).Success);
        }

        [Fact]
        public void EveryPoweredActionThatBurnsTheLastFuelStopsTheGenerator()
        {
            ReadyForEverything();
            var home = Home.Clone();
            Put(home, "stash", 20, Make.Item("bandages"));
            Put(home, "stash", 21, Make.Item("alcohol"));
            var start = _store.Current.Clone();
            var actions = new Dictionary<int, Func<HideoutActionResult>>
            {
                [8] = () => Service.CallMerchant("piotrek"),
                [3] = () => Service.ExecutePoweredCraft(home, AlcoholBandage()),
                [4] = () =>
                {
                    var copy = home.Clone();
                    return Service.ExecutePoweredRepair(copy, QuoteWorn(copy, out _, ("tape", 2, 0f)));
                },
                [5] = () => Service.PrepareEmergencyTreatment(),
                [10] = () => Service.CookEssenceBatch()
            };
            foreach (var action in actions)
            {
                foreach (var spare in new[] { -1, 0, 1 })
                {
                    _store = new MemoryStore(start.Clone());
                    Hideout.GeneratorFuelUnits = action.Key + spare;
                    var result = action.Value();
                    Assert.True(result.Success == (spare >= 0), $"{result.Action} {spare}: {result.Feedback}");
                    if (spare < 0)
                        continue;
                    Assert.Equal((spare, spare > 0, -action.Key), (Hideout.GeneratorFuelUnits, Hideout.GeneratorOn, result.FuelDelta));
                    Assert.Equal((spare, spare > 0), (result.NewFuelUnits, result.GeneratorOn));
                }
            }
        }

        [Fact]
        public void AConflictingWriteIsReportedAndLosesNothing()
        {
            Hideout.RawEssence = 3;
            var service = new HideoutActionService(RacingStore.Around(_store), _catalog, new GeneratorFuelService(), new OvenPerkService());
            var result = service.CookEssenceBatch();
            Assert.False(result.Success);
            Assert.Contains("changed", result.Feedback);
            Assert.Equal((2L, 50), (result.CommittedRevision, result.NewFuelUnits));
            Assert.Equal((3, 0, 50), (Hideout.RawEssence, Hideout.CookedEssence, Hideout.GeneratorFuelUnits));
        }

        // ---- radio ----

        [Theory]
        [InlineData(0, 42)]
        [InlineData(1, 44)]
        public void ACallInChargesCreditsAndFuelInOneWrite(int engineer, int left)
        {
            _store.Current.Upgrades.FieldRadioLevel = 2;
            Hideout.PerkRanks["engineer"] = engineer;
            var result = Service.CallMerchant("piotrek");
            Assert.True(result.Success, result.Feedback);
            Assert.True(result.RequiresMerchantRefresh);
            Assert.Equal((-150, 350, left - 50), (result.CreditsDelta, result.NewCredits, result.FuelDelta));
            Assert.Equal((2L, 350, left), (_store.Current.CampaignRevision, _store.Current.Credits, Hideout.GeneratorFuelUnits));
            var state = _store.Current.MerchantState;
            Assert.Equal(("piotrek", "piotrek", 2L), (state.CalledMerchantId, state.ActiveMerchantId, state.VisitSequence));
        }

        [Fact]
        public void CallInsNeedTheRadioTheCreditsAndThePower()
        {
            Refused(Service.CallMerchant("piotrek"));
            _store.Current.Upgrades.FieldRadioLevel = 2;
            Refused(Service.CallMerchant("wolfman"));
            Refused(Service.CallMerchant("nobody"));
            _store.Current.Credits = 149;
            Refused(Service.CallMerchant("piotrek"));
            _store.Current.Credits = 150;
            Hideout.GeneratorOn = false;
            Refused(Service.CallMerchant("piotrek"));
            Hideout.GeneratorOn = true;
            Hideout.GeneratorFuelUnits = 7;
            Refused(Service.CallMerchant("piotrek"));
            Hideout.GeneratorFuelUnits = 8;
            Assert.True(Service.CallMerchant("piotrek").Success);
        }

        // ---- crafting ----

        [Theory]
        [InlineData(0, 47)]
        [InlineData(1, 47)]
        public void ATierTwoCraftSwapsIngredientsForAllOutputs(int engineer, int left)
        {
            _store.Current.Upgrades.WorkbenchLevel = 2;
            Hideout.PerkRanks["engineer"] = engineer;
            var home = Home.Clone();
            Put(home, "backpack", 0, Make.Item("bandages", 2));
            Put(home, "stash", 0, Make.Item("alcohol"));
            var before = Json(home);
            var result = Service.ExecutePoweredCraft(home, AlcoholBandage());
            Assert.True(result.Success, result.Feedback);
            Assert.True(result.RequiresInventoryRefresh);
            Assert.Equal((left, 2L), (Hideout.GeneratorFuelUnits, _store.Current.CampaignRevision));
            Assert.Equal(new[] { ("bandages", 1), ("bandages_alcohol", 1), ("bottle", 1) }, Contents(Home.PlayerInventory));
            Assert.Empty(Home.Stash.Slots);
            Assert.Equal(before, Json(home));
        }

        [Theory]
        [InlineData(0, 44)]
        [InlineData(1, 45)]
        public void ATierThreeCraftDrainsPartOfACan(int engineer, int left)
        {
            _store.Current.Upgrades.WorkbenchLevel = 3;
            Hideout.PerkRanks["engineer"] = engineer;
            var home = MolotovMaterials();
            var can = Put(home, "backpack", 3, Make.Item("gasoline"));
            var quote = Service.QuotePoweredCraft(_store.Current, home, GasolineMolotov());
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal((6, 50 - left), (quote.BaseFuelCost, quote.ResolvedFuelCost));
            Assert.Equal(-100f, quote.MaterialDeltas.Single(m => m.TypeId == "gasoline").NativeDurabilityDelta);

            Assert.True(Service.ExecutePoweredCraft(home, GasolineMolotov()).Success);
            Assert.Equal(left, Hideout.GeneratorFuelUnits);
            Assert.Equal(new[] { ("molotov", 1), ("gasoline", 1) }, Contents(Home.PlayerInventory));
            var kept = Home.PlayerInventory.Slots.Single(s => s.Index == 3).Item;
            Assert.Equal((can.InstanceId, 100f), (kept.InstanceId, kept.Durability));
        }

        [Theory]
        [InlineData(60f, 60f, true, 20f)] // drained one after the other
        [InlineData(100f, 0f, true, 0f)]
        [InlineData(60f, 39f, false, 0f)]
        public void FractionsMayComeFromSeveralCans(float first, float second, bool enough, float left)
        {
            _store.Current.Upgrades.WorkbenchLevel = 3;
            var home = MolotovMaterials();
            Put(home, "backpack", 3, Make.Item("gasoline", durability: first));
            Put(home, "backpack", 4, Make.Item("gasoline", durability: second));
            var result = Service.ExecutePoweredCraft(home, GasolineMolotov());
            Assert.Equal(enough, result.Success);
            if (enough)
                Assert.Equal(left, InventoryOperations.EnumerateItems(Home).Where(i => i.TypeId == "gasoline").Sum(i => i.Durability), 2);
            else
                Refused(result);
        }

        [Fact]
        public void IssuedIngredientsAreNeverUsed()
        {
            _store.Current.Upgrades.WorkbenchLevel = 3;
            var home = Home.Clone();
            Put(home, "backpack", 0, Make.Item("bandages", 3, ItemOrigin.IssuedRecovery));
            Put(home, "backpack", 1, Make.Item("alcohol", 2));
            Refused(Service.ExecutePoweredCraft(home, AlcoholBandage()));

            var molotov = MolotovMaterials();
            Put(molotov, "backpack", 3, Make.Item("gasoline", origin: ItemOrigin.IssuedRecovery));
            Refused(Service.ExecutePoweredCraft(molotov, GasolineMolotov()));

            Put(home, "backpack", 2, Make.Item("bandages"));
            Put(home, "backpack", 3, Make.Item("bandages_alcohol", 1, ItemOrigin.IssuedRecovery));
            Assert.True(Service.ExecutePoweredCraft(home, AlcoholBandage()).Success);
            var issued = InventoryOperations.EnumerateItems(Home).Where(InventoryOperations.IsIssued).ToList();
            Assert.Equal(new[] { ("bandages", 3), ("bandages_alcohol", 1) }, issued.Select(i => (i.TypeId, i.Amount)));
            Assert.Equal(2, InventoryOperations.CountItems(InventoryOperations.EnumerateItems(Home), "bandages_alcohol")); // a stack of its own
        }

        [Fact]
        public void ACraftWithoutRoomForEveryOutputCostsNothing()
        {
            _store.Current.Upgrades.WorkbenchLevel = 2;
            var home = Home.Clone();
            for (var i = 0; i < 12; i++)
                Put(home, "backpack", i, Make.Item("axe"));
            Put(home, "hotbar", 0, Make.Item("axe"));
            Put(home, "hotbar", 1, Make.Item("axe"));
            Put(home, "stash", 0, Make.Item("bandages"));
            Put(home, "stash", 1, Make.Item("alcohol"));
            var before = Json(home);
            Refused(Service.ExecutePoweredCraft(home, AlcoholBandage())); // one slot for the bandage, none for the bottle
            Assert.Equal(before, Json(home));

            Put(home, "hotbar", 1, Make.Item("bottle"));
            Assert.True(Service.ExecutePoweredCraft(home, AlcoholBandage()).Success);
            Assert.Equal(new[] { ("axe", 1), ("bottle", 2), ("bandages_alcohol", 1) }, Contents(Home.Hotbar));
        }

        [Fact]
        public void CraftsNeedTheTierThePowerAndAnApprovedRecipe()
        {
            _store.Current.Upgrades.WorkbenchLevel = 2;
            var home = MolotovMaterials();
            Put(home, "backpack", 3, Make.Item("gasoline"));
            Put(home, "backpack", 4, Make.Item("bandages", 3));
            Put(home, "backpack", 5, Make.Item("alcohol", 5));
            Refused(Service.ExecutePoweredCraft(home, GasolineMolotov()));
            var disguised = GasolineMolotov();
            disguised.WorkbenchLevel = 2; // the whitelist knows better
            Refused(Service.ExecutePoweredCraft(home, disguised));
            Refused(Service.ExecutePoweredCraft(home, null));
            Refused(Service.ExecutePoweredCraft(null, AlcoholBandage()));

            var profitable = AlcoholBandage();
            profitable.OutputAmount = 50;
            Refused(Service.ExecutePoweredCraft(home, profitable));
            var free = AlcoholBandage();
            free.Ingredients.Clear();
            Refused(Service.ExecutePoweredCraft(home, free));
            var unpowered = Spec(_catalog.Recipes.Recipes.First(r => r.OutputTypeId == "bandages"));
            Refused(Service.ExecutePoweredCraft(home, unpowered));

            Hideout.GeneratorOn = false;
            Refused(Service.ExecutePoweredCraft(home, AlcoholBandage()));
            Hideout.GeneratorOn = true;
            Hideout.GeneratorFuelUnits = 2;
            Refused(Service.ExecutePoweredCraft(home, AlcoholBandage()));
            Hideout.GeneratorFuelUnits = 50;

            var native = AlcoholBandage(); // not on the whitelist, but it loses even more money
            native.Ingredients[1].Amount = 2;
            Assert.True(Service.ExecutePoweredCraft(home, native).Success);
            Assert.Equal(3, InventoryOperations.CountItems(InventoryOperations.EnumerateItems(Home), "alcohol"));
        }

        // ---- repairs ----

        [Theory]
        [InlineData(2, 1, 1)]
        [InlineData(2, 2, 1)] // nothing else would be saved
        [InlineData(2, 3, 2)]
        [InlineData(2, 10, 8)]
        [InlineData(3, 1, 1)]
        [InlineData(3, 2, 1)]
        [InlineData(3, 10, 7)]
        public void WholeMaterialsAreDiscountedLikeNativeRepairs(int workbench, int amount, int discounted)
        {
            _store.Current.Upgrades.WorkbenchLevel = workbench;
            var home = Home.Clone();
            Put(home, "stash", 0, Make.Item("nail", 20));
            var quote = QuoteWorn(home, out _, ("nail", amount, 0f));
            Assert.True(quote.CanExecute, quote.RefusalReason);
            Assert.Equal(discounted, quote.EffectiveRequirements.Single().Amount);
            Assert.Equal(amount, quote.OriginalRequirements.Single().Amount);
            Assert.Equal(discounted < amount, quote.DiscountReducesCost);
            Assert.Equal(discounted < amount, quote.UsesGeneratorPower);
            Assert.Equal(discounted < amount ? 4 : 0, quote.ResolvedFuelCost);
        }

        [Fact]
        public void ADiscountThatSavesNothingNeedsNoFuel()
        {
            _store.Current.Upgrades.WorkbenchLevel = 3;
            var home = Home.Clone();
            Put(home, "stash", 0, Make.Item("tape"));
            var quote = QuoteWorn(home, out _, ("tape", 1, 0f));
            Assert.Equal((true, false, false, 0), (quote.CanExecute, quote.UsesGeneratorPower, quote.DiscountReducesCost, quote.ResolvedFuelCost));
            Refused(Service.ExecutePoweredRepair(home, quote));
        }

        [Fact]
        public void APoweredRepairRestoresTheItemInPlace()
        {
            _store.Current.Upgrades.WorkbenchLevel = 3;
            Hideout.PerkRanks["engineer"] = 1;
            var home = Home.Clone();
            Put(home, "backpack", 0, Make.Item("tape", 3));
            Put(home, "stash", 1, Make.Item("gasoline"));
            var quote = QuoteWorn(home, out var gun, ("tape", 2, 0f), ("gasoline", 0, 0.5f));
            Assert.True(quote.UsesGeneratorPower && quote.CanExecute, quote.RefusalReason);
            Assert.Equal((4, 3), (quote.BaseFuelCost, quote.ResolvedFuelCost));
            Assert.Equal(0.35f, quote.EffectiveRequirements[1].DurabilityFraction, 4);
            var before = Json(home);
            var quoted = JsonConvert.SerializeObject(quote);

            var result = Service.ExecutePoweredRepair(home, quote);
            Assert.True(result.Success, result.Feedback);
            Assert.True(result.RequiresInventoryRefresh);
            Assert.Equal((47, 2L), (Hideout.GeneratorFuelUnits, _store.Current.CampaignRevision));
            var slot = Assert.Single(Home.Hotbar.Slots);
            Assert.Equal(2, slot.Index);
            gun.Durability = 100f;
            Assert.Equal(JsonConvert.SerializeObject(gun), JsonConvert.SerializeObject(slot.Item)); // nothing else changed
            Assert.Equal(2, Home.PlayerInventory.Slots.Single().Item.Amount);
            Assert.Equal(130f, Home.Stash.Slots.Single().Item.Durability, 2);
            gun.Durability = 20f;
            Assert.Equal((before, quoted), (Json(home), JsonConvert.SerializeObject(quote)));

            Refused(Service.ExecutePoweredRepair(home, quote), 2); // the quote is stale now
        }

        [Fact]
        public void WithoutPowerTheFullPriceApplies()
        {
            _store.Current.Upgrades.WorkbenchLevel = 3;
            var home = Home.Clone();
            Put(home, "stash", 0, Make.Item("tape", 2));
            var powered = QuoteWorn(home, out _, ("tape", 3, 0f));
            Assert.True(powered.UsesGeneratorPower && powered.CanExecute); // 2 of 3

            foreach (var fuel in new[] { 50, 3 })
            {
                Hideout.GeneratorFuelUnits = fuel;
                Hideout.GeneratorOn = fuel == 3;
                var quote = QuoteWorn(home, out _, ("tape", 3, 0f));
                Assert.Equal((false, 0, false), (quote.UsesGeneratorPower, quote.ResolvedFuelCost, quote.CanExecute));
                Assert.Equal(3, quote.EffectiveRequirements.Single().Amount);
                Refused(Service.ExecutePoweredRepair(home, powered)); // the power went out after quoting
            }
            home.Stash.Slots[0].Item.Amount = 3;
            Assert.True(QuoteWorn(home, out _, ("tape", 3, 0f)).CanExecute);
        }

        [Fact]
        public void OutsideTheHideoutThereIsNoDiscount()
        {
            _store.Current.Upgrades.WorkbenchLevel = 3;
            var home = Home.Clone();
            Put(home, "backpack", 0, Make.Item("tape", 2));
            var gun = Put(home, "hotbar", 2, WornGun());
            var quote = Service.QuoteRepair(_store.Current, home, Ref("hotbar", 2, gun), Requirements(("tape", 2, 0f)), 100f, false);
            Assert.Equal((0f, false, false, 0, 0), (quote.DiscountFraction, quote.DiscountReducesCost, quote.UsesGeneratorPower, quote.BaseFuelCost, quote.ResolvedFuelCost));
            Assert.Equal((2, true), (quote.EffectiveRequirements.Single().Amount, quote.CanExecute));
            Refused(Service.ExecutePoweredRepair(home, quote));
        }

        [Fact]
        public void RepairsNeverUseIssuedMaterialsTheTargetItselfOrIssuedTargets()
        {
            _store.Current.Upgrades.WorkbenchLevel = 3;
            var home = Home.Clone();
            Put(home, "stash", 0, Make.Item("tape", 3, ItemOrigin.IssuedRecovery));
            Assert.False(QuoteWorn(home, out _, ("tape", 2, 0f)).CanExecute);
            Assert.False(QuoteWorn(home, out _, ("weapon_pistol_02_semi", 2, 0f)).CanExecute);

            Put(home, "stash", 1, Make.Item("tape", 3));
            var quote = QuoteWorn(home, out var gun, ("tape", 2, 0f));
            Assert.True(quote.CanExecute);
            home.Hotbar.Slots.Single().Item.Origin = ItemOrigin.IssuedRecovery;
            Refused(Service.ExecutePoweredRepair(home, quote));
            Assert.False(Service.QuoteRepair(_store.Current, home, Ref("hotbar", 2, gun), Requirements(("tape", 2, 0f)), 100f, true).UsesGeneratorPower);
            home.Hotbar.Slots.Clear();
            Refused(Service.ExecutePoweredRepair(home, quote));
            Assert.False(Service.QuoteRepair(_store.Current, home, Ref("secure_pouch", 0, gun), Requirements(("tape", 2, 0f)), 100f, true).CanExecute);
        }

        [Fact]
        public void ARepairDrainsOneSingleItemAsInTheGame()
        {
            _store.Current.Upgrades.WorkbenchLevel = 3;
            var home = Home.Clone();
            Put(home, "stash", 0, Make.Item("gasoline", durability: 60f));
            Put(home, "stash", 1, Make.Item("gasoline", durability: 60f));
            Assert.False(QuoteWorn(home, out _, ("gasoline", 0, 0.5f)).CanExecute); // 70 needed
            var third = Put(home, "stash", 2, Make.Item("gasoline", durability: 70f));
            var quote = QuoteWorn(home, out _, ("gasoline", 0, 0.5f));
            Assert.True(Service.ExecutePoweredRepair(home, quote).Success);
            Assert.Equal(new[] { 60f, 60f }, Home.Stash.Slots.Select(s => s.Item.Durability));
            Assert.DoesNotContain(Home.Stash.Slots, s => s.Item.InstanceId == third.InstanceId);
        }

        // ---- med station and oven ----

        [Theory]
        [InlineData(0, 45)]
        [InlineData(1, 46)]
        public void AnEmergencyTreatmentIsPreparedOnce(int engineer, int left)
        {
            Hideout.PerkRanks["engineer"] = engineer;
            Refused(Service.PrepareEmergencyTreatment()); // no med station
            _store.Current.Upgrades.MedStationLevel = 1;
            Hideout.GeneratorOn = false;
            Refused(Service.PrepareEmergencyTreatment());
            Hideout.GeneratorOn = true;
            Hideout.GeneratorFuelUnits = 3;
            Refused(Service.PrepareEmergencyTreatment());
            Hideout.GeneratorFuelUnits = 50;

            Assert.True(Service.PrepareEmergencyTreatment().Success);
            Assert.Equal((true, left, 2L), (Hideout.PreparedEmergencyTreatment, Hideout.GeneratorFuelUnits, _store.Current.CampaignRevision));
            Refused(Service.PrepareEmergencyTreatment(), 2);
        }

        [Theory]
        [InlineData(1, 0, 1)]
        [InlineData(2, 0, 2)]
        [InlineData(3, 0, 3)]
        [InlineData(5, 0, 3)]
        [InlineData(5, 1, 3)]
        public void TheOvenCooksUpToThreeEssenceAtOnce(int raw, int engineer, int batch)
        {
            Hideout.RawEssence = raw;
            Hideout.CookedEssence = 1;
            Hideout.PerkRanks["engineer"] = engineer;
            var quote = Service.QuoteCookEssenceBatch(_store.Current);
            Assert.Equal((batch, batch), (quote.EssenceCost, quote.EssenceOutput));
            var result = Service.CookEssenceBatch();
            Assert.True(result.Success, result.Feedback);
            Assert.Equal((raw - batch, 1 + batch), (Hideout.RawEssence, Hideout.CookedEssence));
            Assert.Equal(engineer == 1 ? 42 : 40, Hideout.GeneratorFuelUnits);
        }

        [Fact]
        public void TheOvenNeedsEssenceAndPower()
        {
            Refused(Service.CookEssenceBatch());
            Hideout.RawEssence = 3;
            Hideout.GeneratorFuelUnits = 9;
            Refused(Service.CookEssenceBatch());
            Hideout.GeneratorFuelUnits = 50;
            Hideout.GeneratorOn = false;
            Refused(Service.CookEssenceBatch());
            Assert.Equal((3, 0), (Hideout.RawEssence, Hideout.CookedEssence));
        }

        [Fact]
        public void PerksAreBoughtInOrderWithoutPower()
        {
            Hideout.GeneratorOn = false;
            Hideout.GeneratorFuelUnits = 0;
            Hideout.CookedEssence = 14;
            Refused(Service.UnlockPerk("engineer", 2));
            Refused(Service.UnlockPerk("hunter", 1));
            var left = 14;
            foreach (var (rank, cost) in new[] { (1, 2), (2, 4), (3, 7) })
            {
                Assert.Equal(cost, Service.QuoteUnlockPerk(_store.Current, "Engineer", rank).EssenceCost);
                var result = Service.UnlockPerk("Engineer", rank);
                Assert.True(result.Success, result.Feedback);
                left -= cost;
                Assert.Equal((left, rank), (Hideout.CookedEssence, Hideout.PerkRanks["engineer"]));
                Assert.Equal("engineer", Assert.Single(Hideout.PerkRanks).Key);
                Refused(Service.UnlockPerk("engineer", rank), rank + 1L);
            }
            Refused(Service.UnlockPerk("survivor", 1), 4); // 1 essence left
        }

        // ---- helpers ----

        /// <summary>A refusal says why and saves nothing.</summary>
        private void Refused(HideoutActionResult result, long revision = 1)
        {
            Assert.False(result.Success);
            Assert.NotEmpty(result.Feedback);
            Assert.Equal((revision, 0, 0), (_store.Current.CampaignRevision, result.FuelDelta, result.CreditsDelta));
        }

        private void ReadyForEverything()
        {
            _store.Current.Upgrades.FieldRadioLevel = 2;
            _store.Current.Upgrades.MedStationLevel = 1;
            _store.Current.Upgrades.WorkbenchLevel = 3;
            Hideout.RawEssence = 3;
            Hideout.CookedEssence = 9;
            Put(Home, "stash", 10, Make.Item("tape", 3));
        }

        private RepairQuote QuoteWorn(HomeInventorySnapshot home, out SerializedItem gun, params (string, int, float)[] requirements)
        {
            gun = Put(home, "hotbar", 2, WornGun());
            return Service.QuoteRepair(_store.Current, home, Ref("hotbar", 2, gun), Requirements(requirements), 100f, true);
        }

        private static SerializedItem WornGun()
        {
            var gun = Make.Item("weapon_pistol_02_semi", durability: 20f, ammo: 5, origin: ItemOrigin.FoundInRaid);
            gun.Modifiers.Add(new SerializedModifier { Type = 2, Strength = 1.5f });
            gun.UpgradeIds.Add("silencer");
            return gun;
        }

        private static List<RepairRequirementEntry> Requirements(params (string Type, int Amount, float Fraction)[] entries)
        {
            return entries.Select(e => new RepairRequirementEntry { TypeId = e.Type, Amount = e.Amount, DurabilityFraction = e.Fraction }).ToList();
        }

        private HomeInventorySnapshot MolotovMaterials()
        {
            var home = Home.Clone();
            Put(home, "backpack", 0, Make.Item("bottle"));
            Put(home, "backpack", 1, Make.Item("rag"));
            Put(home, "backpack", 2, Make.Item("matchstick"));
            return home;
        }

        private PoweredRecipeSpec AlcoholBandage() => Spec(_catalog.Recipes.Recipes.Single(r => r.OutputTypeId == "bandages_alcohol"));

        private PoweredRecipeSpec GasolineMolotov()
            => Spec(_catalog.Recipes.Recipes.Single(r => r.OutputTypeId == "molotov" && r.Ingredients.Any(i => i.TypeId == "gasoline")));

        private static PoweredRecipeSpec Spec(RecipeWhitelistEntry recipe)
        {
            return new PoweredRecipeSpec
            {
                OutputTypeId = recipe.OutputTypeId,
                OutputAmount = recipe.OutputAmount,
                InitialAmmo = recipe.InitialAmmo,
                WorkbenchLevel = recipe.WorkbenchLevel,
                Ingredients = recipe.Ingredients.Select(i => new RecipeIngredientSpec { TypeId = i.TypeId, Amount = i.Amount, DurabilityFraction = i.DurabilityFraction }).ToList(),
                SecondaryOutputs = recipe.SecondaryOutputs.Select(o => new RecipeOutputSpec { TypeId = o.TypeId, Amount = o.Amount, InitialAmmo = o.InitialAmmo }).ToList()
            };
        }

        private static SerializedItem Put(HomeInventorySnapshot home, string kind, int slot, SerializedItem item)
        {
            InventoryOperations.SetSlot(kind == "stash" ? home.Stash : kind == "hotbar" ? home.Hotbar : home.PlayerInventory, slot, item);
            return item;
        }

        private static NativeItemReference Ref(string kind, int slot, SerializedItem item)
        {
            return new NativeItemReference { ContainerKind = kind, SlotIndex = slot, InstanceId = item.InstanceId, TypeId = item.TypeId };
        }

        private static IEnumerable<(string, int)> Contents(SerializedInventory inventory)
        {
            return InventoryOperations.EnumerateItems(inventory).GroupBy(i => i.TypeId).Select(g => (g.Key, g.Sum(i => i.Amount)));
        }

        private static string Json(object value) => JsonConvert.SerializeObject(value);
    }
}
