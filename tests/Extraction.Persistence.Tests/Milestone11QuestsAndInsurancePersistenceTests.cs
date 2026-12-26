using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class Milestone11QuestsAndInsurancePersistenceTests : IDisposable
    {
        private const int Credits = 1000;
        private const int Fee = 336; // 15% of four axes
        private const int Axes = 4;

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-quest-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());
        private JsonCampaignStore _open;

        private string Main => Path.Combine(_dir, "campaign.json");

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        public static IEnumerable<object[]> Boundaries() => WriteBoundary.All.Select(b => new object[] { b });

        public static IEnumerable<object[]> OutcomesAndBoundaries() =>
            from o in new[] { RunOutcomeKind.Extracted, RunOutcomeKind.KilledInAction, RunOutcomeKind.Abandoned, RunOutcomeKind.Refunded }
            from b in WriteBoundary.All
            select new object[] { o, b };

        // ---- raids ----

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void ACrashWhileDeployingChargesTheFeeOnlyWithTheRun(string boundary)
        {
            var store = OpenWithAxes();
            Crash(store, boundary, () => Prepare(store));
            var loaded = Open().Current;
            var deployed = loaded.ActiveRun != null;
            Assert.Equal(boundary == WriteBoundary.AfterCommit, deployed);
            Assert.Equal(deployed ? Credits - Fee : Credits, loaded.Credits);
            Assert.Equal(deployed, loaded.ActiveRun?.Insurance != null);

            _open.RecoverInterruptedRun(_catalog, out _); // never started, so it is refunded
            Assert.Equal((Credits, Axes), (Open().Current.Credits, OwnedAxes(_open.Current)));
        }

        [Theory]
        [MemberData(nameof(OutcomesAndBoundaries))]
        public void ACrashWhileSettlingNeitherLosesNorDoublesAnything(RunOutcomeKind outcome, string boundary)
        {
            var expected = Expected(outcome, out var id);
            Crash(_open, boundary, () => _open.CommitSettlement(id, _catalog, _open.Current.CampaignRevision, out _));
            Open().CommitSettlement(id, _catalog, _open.Current.CampaignRevision, out var report);
            AssertSettled(outcome, expected, report);
        }

        [Theory]
        [InlineData(RunOutcomeKind.Extracted)]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        [InlineData(RunOutcomeKind.Refunded)]
        public void LosingTheSettledFileSettlesTheSameAgain(RunOutcomeKind outcome)
        {
            var expected = Expected(outcome, out var id);
            var revision = _open.Current.CampaignRevision;
            _open.CommitSettlement(id, _catalog, revision, out var report);
            AssertSettled(outcome, expected, report);

            // A retry with a stale revision writes nothing.
            var bytes = File.ReadAllBytes(Main);
            _open.CommitSettlement(id, _catalog, revision, out _);
            Assert.Equal(bytes, File.ReadAllBytes(Main));

            Damage();
            Assert.Equal(id, _open.Current.ActiveRun.RunId); // back to the captured outcome
            _open.CommitSettlement(id, _catalog, _open.Current.CampaignRevision, out report);
            AssertSettled(outcome, expected, report);
        }

        [Fact]
        public void QuittingAnActiveRaidForfeitsTheInsurance()
        {
            var store = OpenWithAxes();
            var id = Prepare(store);
            store.CommitRaidActive(id, store.Current.CampaignRevision);
            Open().RecoverInterruptedRun(_catalog, out var report);
            Assert.Equal(("Forfeited", Fee, Axes), (report.InsuranceStatus, report.InsuranceFeePaid, report.InsuranceEligibleCount));
            Assert.Equal((Credits - Fee, 0), (_open.Current.Credits, OwnedAxes(_open.Current)));
            Assert.Empty(_open.Current.InsuranceDeliveries);
        }

        [Fact]
        public void TheInsuredIdsAreThoseOfTheRepairedLoadout()
        {
            var store = OpenWithAxes();
            var live = store.Current.HomeInventory.Clone();
            foreach (var slot in live.PlayerInventory.Slots)
                slot.Item.InstanceId = "same";
            store.PrepareDeployment(live, "dry_meadow", 1, new DeploymentOptions { Insure = true, QuotedInsuranceFee = Fee }, store.Current.CampaignRevision);
            var run = Open().Current.ActiveRun;
            Assert.Equal(Axes, run.Insurance.InsuredInstanceIds.Distinct().Count());
            Assert.Equal(run.Insurance.InsuredInstanceIds, InventoryOperations.EnumerateItems(run.DeployedLoadout).Select(i => i.InstanceId).OrderBy(i => i, StringComparer.Ordinal));
        }

        [Theory]
        [InlineData(Fee - 1, Fee)]
        [InlineData(Credits, Fee - 1)]
        public void ARefusedInsuranceWritesNothing(int credits, int quoted)
        {
            var store = OpenWithAxes(p => p.Credits = credits);
            var bytes = File.ReadAllBytes(Main);
            Assert.Throws<InvalidOperationException>(() => store.PrepareDeployment(store.Current.HomeInventory, "dry_meadow", 1,
                new DeploymentOptions { Insure = true, QuotedInsuranceFee = quoted }, store.Current.CampaignRevision));
            Assert.Equal(bytes, File.ReadAllBytes(Main));
            Assert.Null(store.Current.ActiveRun);
        }

        // ---- claims ----

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void ACrashWhileClaimingInsuranceHandsItOutOnce(string boundary)
        {
            var store = OpenWithDelivery();
            Crash(store, boundary, () => new RaidInsuranceService(store, _catalog).ClaimMatured(store.Current.HomeInventory));
            Open();
            Assert.Equal(boundary != WriteBoundary.AfterCommit, new RaidInsuranceService(_open, _catalog).ClaimMatured(_open.Current.HomeInventory).Success);
            AssertDelivered();

            Damage(); // the file from before the claim still has the delivery, and not the items
            Assert.True(new RaidInsuranceService(_open, _catalog).ClaimMatured(_open.Current.HomeInventory).Success);
            AssertDelivered();
        }

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void ACrashWhileClaimingAQuestPaysOnce(string boundary)
        {
            // A delivery with goods, a flag and nothing else, then one with every other kind of reward.
            var store = OpenWithAxes(p =>
            {
                p.Questlines.Add(new MerchantQuestProgress { MerchantId = "piotrek", CompletedStepIds = { "quest_piotrek_1" } });
                p.Questlines.Add(new MerchantQuestProgress
                {
                    MerchantId = "trader", CompletedStepIds = { "quest_trader_1", "quest_trader_2", "quest_trader_3" }, ActiveStepId = "quest_trader_4", Progress = 1
                });
                for (var i = 0; i < 2; i++)
                    InventoryOperations.SetSlot(p.HomeInventory.Stash, i, new SerializedItem { InstanceId = "blade-" + i, TypeId = "shovel_edge" });
            });
            foreach (var (merchant, step) in new[] { ("piotrek", "quest_piotrek_2"), ("trader", "quest_trader_4") })
            {
                store = _open;
                Crash(store, boundary, () => new QuestlineService(store, _catalog).ClaimStep(merchant, step, store.Current.HomeInventory));
                Open();
                Assert.Equal(boundary != WriteBoundary.AfterCommit, new QuestlineService(_open, _catalog).ClaimStep(merchant, step, _open.Current.HomeInventory).Success);
            }
            AssertPaid();

            Damage(); // rolls back the last claim only
            Assert.True(new QuestlineService(_open, _catalog).ClaimStep("trader", "quest_trader_4", _open.Current.HomeInventory).Success);
            AssertPaid();

            void AssertPaid()
            {
                var after = Open().Current;
                Assert.Equal((Credits + 700, 2), (after.Credits, after.Standing));
                Assert.Equal(new[] { "chapter2_swamp_key", "quest_piotrek_s2" }, after.UnlockedFlags);
                var stash = InventoryOperations.EnumerateItems(after.HomeInventory.Stash).Select(i => i.TypeId).ToList();
                Assert.Equal((1, 1), (stash.Count(t => t == "shovel_edge"), stash.Count(t => t == "key_radioTower_01")));
                Assert.Equal(new[] { ("piotrek", 2, "quest_piotrek_3", false), ("trader", 4, "", true) },
                    after.Questlines.Select(q => (q.MerchantId, q.CompletedStepIds.Count, q.ActiveStepId, q.Completed)));
            }
        }

        // ---- sieges ----

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void ACrashWhileSettlingASiegeAdvancesQuestsAndDeliveriesOnce(string boundary)
        {
            var store = OpenWithAxes(p =>
            {
                p.Hideout.PendingSiege = new PendingSiegeRecord { Kind = SiegeKind.ScavengerRaid };
                p.Questlines.Add(new MerchantQuestProgress { MerchantId = "the_three", CompletedStepIds = { "quest_the_three_1", "quest_the_three_2" } });
                p.InsuranceDeliveries.Add(new InsuranceDelivery { DeliveryId = "d", RemainingOperations = 2, Items = { Axe("away") } });
            });
            var id = store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision).ActiveSiege.SiegeId;
            store.CommitSiegeActive(id, store.Current.CampaignRevision);
            store.CaptureSiegeOutcome(new SiegeOutcomeCapture
            {
                SiegeId = id, Outcome = SiegeOutcomeKind.Victory, SurvivingLoadout = store.Current.ActiveSiege.DeployedLoadout
            }, store.Current.CampaignRevision);
            Crash(store, boundary, () => store.CommitSiegeSettlement(id, _catalog, store.Current.CampaignRevision, out _));
            Open().CommitSiegeSettlement(id, _catalog, _open.Current.CampaignRevision, out _);
            var after = Open().Current;
            Assert.Equal(("quest_the_three_3", 1), (after.Questlines.Single().ActiveStepId, after.Questlines.Single().Progress));
            Assert.Equal((1, "away"), (after.InsuranceDeliveries.Single().RemainingOperations, after.InsuranceDeliveries.Single().Items.Single().InstanceId));
            Assert.Equal(Axes, OwnedAxes(after));
        }

        // ---- helpers ----

        /// <summary>Leaves an insured raid with a captured outcome open, and returns the deliveries its settlement must give.</summary>
        private string Expected(RunOutcomeKind outcome, out string id)
        {
            var store = OpenWithAxes(p => p.InsuranceDeliveries.Add(new InsuranceDelivery { DeliveryId = "older", RemainingOperations = 3, Items = { Axe("away") } }));
            id = Prepare(store);
            if (outcome != RunOutcomeKind.Refunded)
                store.CommitRaidActive(id, store.Current.CampaignRevision);
            store.CaptureOutcome(new RunOutcomeCapture
            {
                RunId = id,
                Outcome = outcome,
                SurvivingInventory = outcome == RunOutcomeKind.Extracted ? store.Current.ActiveRun.DeployedLoadout : null,
                Facts = new CapturedRaidFacts { SectorId = "dry_meadow", PlayerAttributedKills = 3 }
            }, store.Current.CampaignRevision);
            return JsonConvert.SerializeObject(RaidSettlementCalculator.Settle(store.Current, id, _catalog, out _).InsuranceDeliveries);
        }

        private void AssertSettled(RunOutcomeKind outcome, string deliveries, RaidSummaryReport report)
        {
            var after = Open().Current;
            var died = outcome == RunOutcomeKind.KilledInAction;
            var refunded = outcome == RunOutcomeKind.Refunded;
            Assert.Null(after.ActiveRun);
            Assert.Single(after.CompletedRuns);
            Assert.Equal(refunded ? Credits : Credits - Fee, after.Credits);
            Assert.Equal(outcome == RunOutcomeKind.Extracted || refunded ? Axes : 0, OwnedAxes(after));
            Assert.Equal(deliveries, JsonConvert.SerializeObject(after.InsuranceDeliveries));
            Assert.Equal(died || outcome == RunOutcomeKind.Extracted ? 2 : 3, after.InsuranceDeliveries.Single(d => d.DeliveryId == "older").RemainingOperations);
            var own = after.InsuranceDeliveries.Where(d => d.DeliveryId != "older").ToList();
            if (died)
            {
                Assert.InRange(Assert.Single(own).Items.Count, 2, 3); // 65% of four
                Assert.Equal(1, own[0].RemainingOperations);
                Assert.DoesNotContain(own[0].Items, i => i.InstanceId.StartsWith("axe-"));
            }
            else
            {
                Assert.Empty(own);
            }
            Assert.Equal((Fee, Axes, died ? own[0].Items.Count : 0), (report.InsuranceFeePaid, report.InsuranceEligibleCount, report.InsuranceRecoveredCount));
            Assert.Equal(refunded ? new int[0] : new[] { 3 }, after.Questlines.Where(q => q.MerchantId == "wolfman").Select(q => q.Progress));
        }

        private void AssertDelivered()
        {
            var after = Open().Current;
            Assert.Empty(after.InsuranceDeliveries);
            Assert.Equal(new[] { "returned-0", "returned-1" }, InventoryOperations.EnumerateItems(after.HomeInventory.Stash).Select(i => i.InstanceId));
            Assert.Equal(Axes + 2, OwnedAxes(after));
        }

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            _open = new JsonCampaignStore(_dir);
            _open.LoadOrCreate(_catalog);
            return _open;
        }

        /// <summary>Makes campaign.json unreadable and falls back to the backup.</summary>
        private void Damage()
        {
            _open.Dispose();
            File.WriteAllText(Main, "damaged");
            Assert.True(Open().RecoveredFromBackup);
        }

        /// <summary>A campaign with an empty stash and four axes in the backpack.</summary>
        private JsonCampaignStore OpenWithAxes(Action<CampaignProfile> change = null)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Credits = Credits;
                p.HomeInventory.Stash.Slots.Clear();
                p.HomeInventory.PlayerInventory.Slots.Clear();
                p.HomeInventory.Hotbar.Slots.Clear();
                for (var i = 0; i < Axes; i++)
                    InventoryOperations.SetSlot(p.HomeInventory.PlayerInventory, i, Axe("axe-" + i));
                change?.Invoke(p);
                return p;
            }, store.Current.CampaignRevision);
            return store;
        }

        private JsonCampaignStore OpenWithDelivery()
        {
            return OpenWithAxes(p => p.InsuranceDeliveries.Add(new InsuranceDelivery { DeliveryId = "d", Items = { Axe("returned-0"), Axe("returned-1") } }));
        }

        private static SerializedItem Axe(string id) => new SerializedItem { InstanceId = id, TypeId = "axe" };

        private static string Prepare(JsonCampaignStore store)
        {
            return store.PrepareDeployment(store.Current.HomeInventory, "dry_meadow", 1, new DeploymentOptions { Insure = true, QuotedInsuranceFee = Fee },
                store.Current.CampaignRevision).ActiveRun.RunId;
        }

        private static void Crash(JsonCampaignStore store, string boundary, Action action)
        {
            store.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(action);
        }

        private static int OwnedAxes(CampaignProfile profile) => InventoryOperations.CountItems(InventoryOperations.EnumerateOwned(profile), "axe");

        private static string FindContent()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DarkwoodExtraction.sln")))
                    return Path.Combine(dir.FullName, "content");
            }
            throw new DirectoryNotFoundException("Repository root not found.");
        }
    }
}
