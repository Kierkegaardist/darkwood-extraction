using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class Milestone18HideoutStorageAndFurniturePersistenceTests : IDisposable
    {
        private const string Pass = "key_radioTower_01";

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-furniture-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());
        private JsonCampaignStore _open;

        private string Main => Path.Combine(_dir, "campaign.json");

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        // ---- milestone 440 -> 450 ----

        [Fact]
        public void AMilestone440CampaignGetsEmptyListsAndKeepsItsData()
        {
            Open().ApplyProfileMutation(p => { p.Credits = 777; return p; }, 1);
            var home = Text(_open.Current.HomeInventory);
            Downgrade();
            var bytes = File.ReadAllBytes(Main);

            var profile = Open().Current;
            Assert.False(_open.RecoveredFromBackup);
            Assert.Equal(bytes, File.ReadAllBytes(Main));
            Assert.Empty(profile.HomeInventory.FurnitureContainers);
            Assert.Empty(profile.Hideout.MovedFurniture);
            Assert.Equal((777, home), (profile.Credits, Text(profile.HomeInventory)));

            _open.ApplyProfileMutation(p => p, 2);
            var written = JObject.Parse(File.ReadAllText(Main));
            Assert.Equal(450, (int)written["MinimumReaderMilestone"]);
            Assert.Empty((JArray)written["HomeInventory"]["FurnitureContainers"]);
            Assert.Empty((JArray)written["Hideout"]["MovedFurniture"]);
            Assert.Equal(home, Text(Open().Current.HomeInventory));
            Assert.False(_open.RecoveredFromBackup);
        }

        [Fact]
        public void AMilestone440CampaignWithExplicitNullsLoads()
        {
            Open().ApplyProfileMutation(p => p, 1);
            Downgrade();
            Edit(json =>
            {
                json["HomeInventory"]["FurnitureContainers"] = JValue.CreateNull();
                json["Hideout"]["MovedFurniture"] = JValue.CreateNull();
            });
            Assert.Empty(Open().Current.HomeInventory.FurnitureContainers);
            Assert.Empty(_open.Current.Hideout.MovedFurniture);
            Assert.False(_open.RecoveredFromBackup);
        }

        [Fact]
        public void SharedItemIdsInAMilestone440CampaignAreRepaired()
        {
            Open().ApplyProfileMutation(p => p, 1);
            var amounts = Amounts(_open.Current);
            Downgrade();
            Edit(json => json["HomeInventory"]["Hotbar"]["Slots"][0]["Item"]["InstanceId"] = json["HomeInventory"]["Stash"]["Slots"][0]["Item"]["InstanceId"]);
            Open().ApplyProfileMutation(p => p, 2);
            Assert.Equal(amounts, Amounts(Open().Current));
            Assert.False(_open.RecoveredFromBackup);
        }

        [Fact]
        public void AVersion3CampaignGetsEmptyLists()
        {
            var v4 = JsonCampaignStore.MigrateV3ToV4(new CampaignProfile { SchemaVersion = 3, MinimumReaderMilestone = 300 });
            Assert.Equal((4, 450), (v4.SchemaVersion, v4.MinimumReaderMilestone));
            Assert.Empty(v4.HomeInventory.FurnitureContainers);
            Assert.Empty(v4.Hideout.MovedFurniture);
        }

        // ---- round trip ----

        [Fact]
        public void FurnitureSurvivesSavingAndLoading()
        {
            Furnish(Open());
            var (furniture, moved) = Snapshot(_open.Current);
            Assert.Equal((furniture, moved), Snapshot(Open().Current));

            var live = _open.Current.HomeInventory.Clone();
            live.FurnitureContainers[1].Inventory.Slots.Clear();
            _open.SaveHomeInventory(live, _open.Current.CampaignRevision);
            Assert.Empty(Open().Current.HomeInventory.FurnitureContainers[1].Inventory.Slots);
            Assert.Equal(moved, Snapshot(_open.Current).Moved);
            Assert.False(_open.RecoveredFromBackup);
        }

        [Fact]
        public void FurnitureIsKeptPerSlot()
        {
            string furniture, moved;
            using (var store = new SlotCampaignStore(_dir))
            {
                store.SelectSlot(2);
                store.LoadOrCreate(_catalog);
                Furnish(store);
                (furniture, moved) = Snapshot(store.Current);
                store.SelectSlot(3);
                Assert.Empty(store.LoadOrCreate(_catalog).HomeInventory.FurnitureContainers);
            }
            using (var store = new SlotCampaignStore(_dir))
            {
                store.SelectSlot(2);
                Assert.Equal((furniture, moved), Snapshot(store.LoadOrCreate(_catalog)));
                Assert.False(store.RecoveredFromBackup);
            }
        }

        [Fact]
        public void SavingRepairsIdsSharedWithPouchOverflowAndStash()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                Put(p.SecurePouch, 0, Item("pills")).InstanceId = "pouch";
                var overflow = Item("axe");
                overflow.InstanceId = "overflow";
                p.OverflowItems.Add(overflow);
                return p;
            }, 1);
            var live = store.Current.HomeInventory.Clone();
            live.FurnitureContainers.Add(Container("box", 3));
            var box = live.FurnitureContainers[0].Inventory;
            Put(box, 0, Item("rag")).InstanceId = "pouch";
            Put(box, 1, Item("rag")).InstanceId = "overflow";
            Put(box, 2, Item("rag")).InstanceId = live.Stash.Slots[0].Item.InstanceId;
            store.SaveHomeInventory(live, 2);
            var ids = InventoryOperations.EnumerateOwned(Open().Current).Select(i => i.InstanceId).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.Equal(3, _open.Current.HomeInventory.FurnitureContainers[0].Inventory.Slots.Count);
        }

        [Fact]
        public void PouchTransfersReachFurniture()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.HomeInventory.FurnitureContainers.Add(Container("box", 2, Item("pills")));
                return p;
            }, 1);
            var amounts = Amounts(store.Current);
            store.TransferHomeAndSecurePouch(store.Current.HomeInventory, (home, pouch) =>
            {
                var slots = home.FurnitureContainers[0].Inventory.Slots;
                Put(pouch, 0, slots[0].Item);
                slots.Clear();
                return true;
            }, 2);
            Assert.Equal("pills", Assert.Single(Open().Current.SecurePouch.Slots).Item.TypeId);
            Assert.Equal(amounts, Amounts(_open.Current));
            Assert.Throws<InvalidOperationException>(() => _open.TransferHomeAndSecurePouch(_open.Current.HomeInventory, (home, pouch) =>
            {
                pouch.Slots.Clear();
                return true;
            }, 3));
        }

        // ---- validation ----

        public static IEnumerable<object[]> Damages() => new[]
        {
            "containers null", "container null", "container id empty", "container id blank", "container id twice", "inventory null",
            "capacity negative", "slot outside", "slot twice", "item null", "item amount", "item id in container twice", "item id in stash",
            "item id in both containers", "item id in backpack", "moved null", "moved entry null", "furniture id empty", "furniture id twice",
            "x nan", "z infinity", "rotation nan"
        }.Select(d => new object[] { d });

        [Theory]
        [MemberData(nameof(Damages))]
        public void InvalidFurnitureIsNeverWritten(string damage)
        {
            Furnish(Open());
            var before = File.ReadAllBytes(Main);
            Assert.Throws<InvalidOperationException>(() => _open.ApplyProfileMutation(p => { Damage(p, damage); return p; }, 2));
            Assert.Equal(before, File.ReadAllBytes(Main));
            Assert.Equal(2, _open.Current.CampaignRevision);
        }

        [Theory]
        [MemberData(nameof(Damages))]
        public void InvalidFurnitureIsRejectedOnRead(string damage)
        {
            Furnish(Open());
            var damaged = _open.Current.Clone();
            Damage(damaged, damage);
            _open.Dispose();
            File.WriteAllText(Main, JsonConvert.SerializeObject(damaged));
            Assert.Equal(1, Open().Current.CampaignRevision);
            Assert.True(_open.RecoveredFromBackup);
        }

        [Theory]
        [InlineData("HomeInventory", "FurnitureContainers")]
        [InlineData("Hideout", "MovedFurniture")]
        public void MissingListsAreRejectedOnRead(string parent, string name)
        {
            Furnish(Open());
            Edit(json => ((JObject)json[parent]).Remove(name));
            Assert.Equal(1, Open().Current.CampaignRevision);
            Assert.True(_open.RecoveredFromBackup);
        }

        [Fact]
        public void ALaterMilestoneIsRefused()
        {
            Open().ApplyProfileMutation(p => p, 1);
            Edit(json => json["MinimumReaderMilestone"] = 451);
            var bytes = File.ReadAllBytes(Main);
            Assert.Contains("milestone 451", Assert.Throws<InvalidDataException>(() => Open()).Message);
            Assert.Equal(bytes, File.ReadAllBytes(Main));
        }

        // ---- raids and sieges ----

        [Theory]
        [InlineData(RunOutcomeKind.Extracted)]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        [InlineData(RunOutcomeKind.Refunded)]
        public void ARaidKeepsFurniture(RunOutcomeKind outcome)
        {
            Furnish(Open());
            var expected = Snapshot(_open.Current);
            var store = _open;
            store.PrepareDeployment(store.Current.HomeInventory, "dry_meadow", 1, 2);
            Assert.Equal(expected, Snapshot(Open().Current));
            store = _open;
            var run = store.Current.ActiveRun;
            if (outcome != RunOutcomeKind.Refunded)
                store.CommitRaidActive(run.RunId, store.Current.CampaignRevision);
            store.CaptureOutcome(new RunOutcomeCapture { RunId = run.RunId, Outcome = outcome, SurvivingInventory = run.DeployedLoadout }, store.Current.CampaignRevision);
            Assert.Equal(expected, Snapshot(Open().Current));
            _open.CommitSettlement(run.RunId, _catalog, _open.Current.CampaignRevision, out _);
            Assert.Equal(expected, Snapshot(Open().Current));
            Assert.False(_open.RecoveredFromBackup);
        }

        public static IEnumerable<object[]> Boundaries() => WriteBoundary.All.Select(b => new object[] { b });

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void ACrashWhileDeployingConservesEverything(string boundary)
        {
            Furnish(Open());
            var expected = Snapshot(_open.Current);
            var amounts = Amounts(_open.Current);
            _open.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(() => _open.PrepareDeployment(_open.Current.HomeInventory, "dry_meadow", 1, 2));
            Open().RecoverInterruptedRun(_catalog, out _);
            Assert.Equal(expected, Snapshot(Open().Current));
            Assert.Equal(amounts, Amounts(_open.Current));
        }

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void ACrashWhileSettlingConservesEverything(string boundary)
        {
            Furnish(Open());
            var expected = Snapshot(_open.Current);
            var amounts = Amounts(_open.Current);
            _open.PrepareDeployment(_open.Current.HomeInventory, "dry_meadow", 1, 2);
            var run = _open.Current.ActiveRun;
            _open.CommitRaidActive(run.RunId, _open.Current.CampaignRevision);
            _open.CaptureOutcome(new RunOutcomeCapture { RunId = run.RunId, Outcome = RunOutcomeKind.Extracted, SurvivingInventory = run.DeployedLoadout }, _open.Current.CampaignRevision);
            _open.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(() => _open.CommitSettlement(run.RunId, _catalog, _open.Current.CampaignRevision, out _));
            Open().RecoverInterruptedRun(_catalog, out _);
            Assert.Equal(expected, Snapshot(Open().Current));
            Assert.Equal(amounts, Amounts(_open.Current));
        }

        [Fact]
        public void AnEntryKeyLeavesFurnitureOnceAndARefundReturnsIt()
        {
            Open().ApplyProfileMutation(p =>
            {
                p.HomeInventory.FurnitureContainers.Add(Container("box", 1, Item(Pass)));
                return p;
            }, 1);
            var amounts = Amounts(_open.Current);
            _open.PrepareDeployment(_open.Current.HomeInventory, "swamp", 1, 2);
            Assert.Equal(Pass, Open().Current.ActiveRun.EntryKeyEscrow.TypeId);
            Assert.Empty(_open.Current.HomeInventory.FurnitureContainers.Single().Inventory.Slots);
            _open.RecoverInterruptedRun(_catalog, out _);
            Assert.Equal(amounts, Amounts(Open().Current));
        }

        [Theory]
        [InlineData(SiegeOutcomeKind.Victory)]
        [InlineData(SiegeOutcomeKind.Defeat)]
        [InlineData(SiegeOutcomeKind.Refunded)]
        public void ASiegeKeepsFurniture(SiegeOutcomeKind outcome)
        {
            Furnish(Open());
            _open.ApplyProfileMutation(p =>
            {
                p.Hideout.Heat = 100;
                p.Hideout.PendingSiege = new PendingSiegeRecord { Kind = SiegeKind.NightfallSwarm, ThreatTier = 1, Seed = 6 };
                return p;
            }, 2);
            var expected = Snapshot(_open.Current);
            _open.PrepareSiege(_open.Current.HomeInventory, 3);
            Assert.Equal(expected, Snapshot(Open().Current));
            var siege = _open.Current.ActiveSiege;
            if (outcome != SiegeOutcomeKind.Refunded)
                _open.CommitSiegeActive(siege.SiegeId, _open.Current.CampaignRevision);
            _open.CaptureSiegeOutcome(new SiegeOutcomeCapture { SiegeId = siege.SiegeId, Outcome = outcome, SurvivingLoadout = siege.DeployedLoadout }, _open.Current.CampaignRevision);
            _open.CommitSiegeSettlement(siege.SiegeId, _catalog, _open.Current.CampaignRevision, out _);
            Assert.Equal(expected, Snapshot(Open().Current));
            Assert.False(_open.RecoveredFromBackup);
        }

        // ---- helpers ----

        private static void Furnish(ICampaignStore store)
        {
            store.ApplyProfileMutation(p =>
            {
                p.HomeInventory.FurnitureContainers.Add(Container("cupboard_1", 4, Item("axe"), Item("rag", 3)));
                p.HomeInventory.FurnitureContainers.Add(Container("shelf_1", 2, Item("tape", 2)));
                p.HomeInventory.FurnitureContainers.Add(Container("empty_1", 0));
                p.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = "bed", WorldX = 1.5f, WorldZ = -20f, RotationY = 90f });
                p.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = "table" });
                return p;
            }, store.Current.CampaignRevision);
        }

        private static void Damage(CampaignProfile p, string damage)
        {
            var home = p.HomeInventory;
            var first = home.FurnitureContainers[0];
            var second = home.FurnitureContainers[1];
            var moved = p.Hideout.MovedFurniture;
            switch (damage)
            {
                case "containers null": home.FurnitureContainers = null; break;
                case "container null": home.FurnitureContainers.Add(null); break;
                case "container id empty": first.ContainerId = ""; break;
                case "container id blank": first.ContainerId = " "; break;
                case "container id twice": second.ContainerId = "CUPBOARD_1"; break;
                case "inventory null": first.Inventory = null; break;
                case "capacity negative": home.FurnitureContainers[2].Inventory.Capacity = -1; break;
                case "slot outside": first.Inventory.Slots[0].Index = 4; break;
                case "slot twice": first.Inventory.Slots[0].Index = first.Inventory.Slots[1].Index; break;
                case "item null": first.Inventory.Slots[0].Item = null; break;
                case "item amount": first.Inventory.Slots[0].Item.Amount = 0; break;
                case "item id in container twice": first.Inventory.Slots[0].Item.InstanceId = first.Inventory.Slots[1].Item.InstanceId; break;
                case "item id in stash": first.Inventory.Slots[0].Item.InstanceId = home.Stash.Slots[0].Item.InstanceId; break;
                case "item id in both containers": first.Inventory.Slots[0].Item.InstanceId = second.Inventory.Slots[0].Item.InstanceId; break;
                case "item id in backpack": first.Inventory.Slots[0].Item.InstanceId = home.PlayerInventory.Slots[0].Item.InstanceId; break;
                case "moved null": p.Hideout.MovedFurniture = null; break;
                case "moved entry null": moved.Add(null); break;
                case "furniture id empty": moved[0].FurnitureId = ""; break;
                case "furniture id twice": moved[1].FurnitureId = "BED"; break;
                case "x nan": moved[0].WorldX = float.NaN; break;
                case "z infinity": moved[0].WorldZ = float.PositiveInfinity; break;
                case "rotation nan": moved[0].RotationY = float.NaN; break;
                default: throw new ArgumentOutOfRangeException(nameof(damage), damage, null);
            }
        }

        private static (string Furniture, string Moved) Snapshot(CampaignProfile profile)
        {
            return (Text(profile.HomeInventory.FurnitureContainers), Text(profile.Hideout.MovedFurniture));
        }

        private static string Text(object value) => JsonConvert.SerializeObject(value);

        private static string Amounts(CampaignProfile profile)
        {
            return string.Join(", ", InventoryOperations.EnumerateOwned(profile).GroupBy(i => i.TypeId)
                .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Sum(i => i.Amount)}"));
        }

        private static HideoutContainerSnapshot Container(string id, int capacity, params SerializedItem[] items)
        {
            var container = new HideoutContainerSnapshot { ContainerId = id, DisplayName = id.ToUpperInvariant(), Inventory = SerializedInventory.Empty(capacity) };
            for (var i = 0; i < items.Length; i++)
                Put(container.Inventory, i, items[i]);
            return container;
        }

        private static SerializedItem Item(string typeId, int amount = 1) => new SerializedItem { TypeId = typeId, Amount = amount };

        private static SerializedItem Put(SerializedInventory inventory, int slot, SerializedItem item)
        {
            InventoryOperations.SetSlot(inventory, slot, item);
            return item;
        }

        private void Downgrade()
        {
            Edit(json =>
            {
                json["MinimumReaderMilestone"] = 440;
                ((JObject)json["HomeInventory"]).Remove("FurnitureContainers");
                ((JObject)json["Hideout"]).Remove("MovedFurniture");
            });
        }

        private void Edit(Action<JObject> change)
        {
            _open?.Dispose();
            _open = null;
            var json = JObject.Parse(File.ReadAllText(Main));
            change(json);
            File.WriteAllText(Main, json.ToString());
        }

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            _open = new JsonCampaignStore(_dir);
            _open.LoadOrCreate(_catalog);
            return _open;
        }

        private static string FindContent()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DarkwoodExtraction.sln")))
                    return Path.Combine(dir.FullName, "content");
            }
            throw new DirectoryNotFoundException("Repository root not found above " + AppContext.BaseDirectory);
        }
    }
}
