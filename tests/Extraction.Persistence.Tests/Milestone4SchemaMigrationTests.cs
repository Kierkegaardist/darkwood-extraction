using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class Milestone4SchemaMigrationTests : IDisposable
    {
        private const float Gasoline = 137.625f;
        private static readonly string Siege = JsonConvert.SerializeObject(new ActiveSiegeLedger { SiegeId = "siege-1", Kind = SiegeKind.ScavengerRaid, Status = SiegeLedgerStatus.Active });
        private const string Pending = "{\"Kind\":1,\"ThreatTier\":1,\"Seed\":5}";

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-schema4-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());
        private JsonCampaignStore _open;

        private string Main => Path.Combine(_dir, "campaign.json");
        private string Previous => Path.Combine(_dir, "campaign.previous.json");
        private string[] Unsupported => Directory.GetFiles(_dir, "campaign.unsupported.*.bak");
        private string[] Migrated(int version) => Directory.GetFiles(_dir, $"campaign.v{version}.migrated.*.bak");

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        // ---- migration ----

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void EveryOlderVersionReachesVersion4WithItsItemsUnchanged(int version)
        {
            var old = Legacy(version, RunLedgerStatus.Active);
            var bytes = WriteLegacy(old, version);

            var store = Open();
            var profile = store.Current;
            Assert.False(store.RecoveredFromBackup);
            AssertFreshVersion4(profile);
            Assert.Equal(8, profile.CampaignRevision);
            Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Migrated(version))));
            Assert.Single(Directory.GetFiles(_dir, "*.bak"));
            Assert.Equal(Json(InventoryOperations.EnumerateItems(old.HomeInventory)), Json(InventoryOperations.EnumerateItems(profile.HomeInventory)));
            Assert.Equal(Json(InventoryOperations.EnumerateItems(old.ActiveRun.DeployedLoadout)), Json(InventoryOperations.EnumerateItems(profile.ActiveRun.DeployedLoadout)));
            Assert.Equal(Gasoline, InventoryOperations.FindByInstanceId(profile.HomeInventory, "gas-home").Durability);
            Assert.Equal(Gasoline, InventoryOperations.EnumerateItems(profile.ActiveRun.DeployedLoadout).Single(i => i.InstanceId == "gas-run").Durability);
            Assert.False(profile.ActiveRun.EmergencyTreatmentDeployed);
            if (version == 3)
            {
                Assert.Equal(Json(old.SecurePouch), Json(profile.SecurePouch));
                Assert.Equal(Json(old.ActiveRun.SecurePouchFloor), Json(profile.ActiveRun.SecurePouchFloor));
                Assert.Equal(old.UnlockedFlags, profile.UnlockedFlags);
            }

            var migrated = File.ReadAllBytes(Main);
            Assert.Equal(8, Open().Current.CampaignRevision); // only once
            Assert.Equal(migrated, File.ReadAllBytes(Main));
        }

        [Fact]
        public void ACampaignWithoutARunMigratesToo()
        {
            WriteLegacy(Legacy(3, null), 3);
            AssertFreshVersion4(Open().Current);
            Assert.Null(_open.Current.ActiveRun);
        }

        [Fact]
        public void Version4FieldsInAVersion3FileAreReset()
        {
            // The version 3 builds that already contained the new models wrote them with meaningless values.
            WriteLegacy(Legacy(3, RunLedgerStatus.Prepared), 3);
            Edit(json =>
            {
                json["Hideout"] = JObject.Parse("{\"GeneratorFuelUnits\":999,\"RawEssence\":7}");
                json["ActiveSiege"] = JObject.Parse(Siege);
                json["ActiveRun"]["EmergencyTreatmentDeployed"] = true;
            });
            AssertFreshVersion4(Open().Current);
            Assert.False(_open.Current.ActiveRun.EmergencyTreatmentDeployed);
        }

        [Fact]
        public void ADamagedCampaignFallsBackToAVersion3Backup()
        {
            var bytes = WriteLegacy(Legacy(3, RunLedgerStatus.Active), 3);
            File.Move(Main, Previous);
            File.WriteAllText(Main, "damaged");
            Assert.True(Open().RecoveredFromBackup);
            AssertFreshVersion4(_open.Current);
            Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Migrated(3))));
        }

        // ---- downgrade protection ----

        public static IEnumerable<object[]> NewerVersions()
        {
            yield return new object[] { 5, 420 };
            yield return new object[] { 4, 430 };
            yield return new object[] { 3, 430 };
        }

        [Theory]
        [MemberData(nameof(NewerVersions))]
        public void ANewerCampaignIsRefusedAndLeftUntouched(int schema, int milestone)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            var backup = File.ReadAllBytes(Previous);
            Edit(json => { json["SchemaVersion"] = schema; json["MinimumReaderMilestone"] = milestone; });
            var newer = File.ReadAllBytes(Main);

            var error = Assert.Throws<InvalidDataException>(() => Open());
            Assert.Contains("newer version of the mod", error.Message);
            Assert.Contains(schema > 4 ? "schema version 5" : "milestone 430", error.Message);
            Assert.Equal(error.Message, _open.LastError);
            Assert.Throws<InvalidDataException>(() => Open());
            Assert.Equal(newer, File.ReadAllBytes(Main));
            Assert.Equal(backup, File.ReadAllBytes(Previous));
            Assert.Equal(newer, File.ReadAllBytes(Assert.Single(Unsupported)));
        }

        [Theory]
        [MemberData(nameof(NewerVersions))]
        public void ANewerBackupIsNeverRestored(int schema, int milestone)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            Edit(json => { json["SchemaVersion"] = schema; json["MinimumReaderMilestone"] = milestone; });
            var newer = File.ReadAllBytes(Main);
            File.WriteAllBytes(Previous, newer);
            File.WriteAllText(Main, "damaged");

            Assert.Throws<InvalidDataException>(() => Open());
            Assert.Equal("damaged", File.ReadAllText(Main));
            Assert.Equal(newer, File.ReadAllBytes(Previous));
            Assert.Equal(newer, File.ReadAllBytes(Assert.Single(Unsupported)));
        }

        [Fact]
        public void ANewerBackupIsKeptBesideAReadableCampaign()
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            var json = JObject.Parse(File.ReadAllText(Previous));
            json["MinimumReaderMilestone"] = 430;
            File.WriteAllText(Previous, json.ToString());
            var newer = File.ReadAllBytes(Previous);

            Open().ApplyProfileMutation(AddCredit, 2);
            Assert.False(_open.RecoveredFromBackup);
            Assert.Equal(newer, File.ReadAllBytes(Assert.Single(Unsupported)));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AMilestone400CampaignLoadsAndIsStampedByTheNextWrite(bool fromBackup)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            Edit(json => json["MinimumReaderMilestone"] = 400);
            var bytes = File.ReadAllBytes(Main);
            if (fromBackup)
            {
                File.WriteAllBytes(Previous, bytes);
                File.WriteAllText(Main, "damaged");
            }
            Assert.Equal((fromBackup, 2L), (Open().RecoveredFromBackup, _open.Current.CampaignRevision));
            Assert.Empty(Directory.GetFiles(_dir, "*.bak"));
            if (!fromBackup)
                Assert.Equal(bytes, File.ReadAllBytes(Main)); // loading alone changes nothing

            _open.ApplyProfileMutation(AddCredit, 2);
            Assert.Equal(420, (int)JObject.Parse(File.ReadAllText(Main))["MinimumReaderMilestone"]);
            Assert.Equal((4, 420), (Open().Current.SchemaVersion, _open.Current.MinimumReaderMilestone));
        }

        [Theory]
        [InlineData("missing", false)]
        [InlineData("missing", true)]
        [InlineData("null", false)]
        [InlineData("empty", false)]
        public void AMilestone410CampaignGetsTheNewFieldsAndIsStampedByTheNextWrite(string presets, bool fromBackup)
        {
            PrepareRun(Open());
            Edit(json =>
            {
                json["MinimumReaderMilestone"] = 410;
                foreach (var name in new[] { "LoadoutPresets", "Questlines", "InsuranceDeliveries", "ConditionEpoch" })
                    json.Remove(name);
                foreach (var name in new[] { "EntryKeyEscrow", "Insurance", "ConditionId", "ConditionEssenceBonus", "ConditionHeatBonus", "ConditionCreditBonus" })
                    ((JObject)json["ActiveRun"]).Remove(name);
                if (presets != "missing")
                    json["LoadoutPresets"] = presets == "null" ? JValue.CreateNull() : (JToken)new JArray();
            });
            var bytes = File.ReadAllBytes(Main);
            if (fromBackup)
            {
                File.WriteAllBytes(Previous, bytes);
                File.WriteAllText(Main, "damaged");
            }

            Assert.Equal(fromBackup, Open().RecoveredFromBackup);
            AssertFreshMilestone5(_open.Current);
            var run = _open.Current.ActiveRun;
            Assert.Null(run.EntryKeyEscrow);
            Assert.Null(run.Insurance);
            Assert.Equal(string.Empty, run.ConditionId);
            if (!fromBackup)
            {
                Assert.Equal(bytes, File.ReadAllBytes(Main)); // loading alone changes nothing
                _open.CommitRaidActive(run.RunId, _open.Current.CampaignRevision);
            }

            var written = JObject.Parse(File.ReadAllText(Main));
            Assert.Equal(420, (int)written["MinimumReaderMilestone"]);
            Assert.Equal(3, ((JArray)written["LoadoutPresets"]).Count);
            Assert.False(Open().RecoveredFromBackup);
            AssertFreshMilestone5(_open.Current);
        }

        // ---- milestone 420 content ----

        [Fact]
        public void TheNewFieldsSurviveSavingAndLoading()
        {
            Open().ApplyProfileMutation(p =>
            {
                p.LoadoutPresets = new List<LoadoutPreset> { null, new LoadoutPreset { Name = "night", Entries = { new LoadoutPresetEntry { TypeId = "rag", Amount = 2, PreferredSlot = 4, PutInHotbar = true } } } };
                p.Questlines.Add(new MerchantQuestProgress { MerchantId = "wolfman", CompletedStepIds = { "a" }, ActiveStepId = "b", Progress = 3 });
                p.InsuranceDeliveries.Add(new InsuranceDelivery { DeliveryId = "d", RemainingOperations = 1, Items = { Gas("gas-insured") } });
                p.ConditionEpoch = 5000000000;
                return p;
            }, 1);
            var saved = _open.Current;
            Assert.Equal(3, saved.LoadoutPresets.Count);
            Assert.Null(saved.LoadoutPresets[0]);
            Assert.Null(saved.LoadoutPresets[2]);

            var loaded = Open().Current;
            Assert.False(_open.RecoveredFromBackup);
            Assert.Equal("night", loaded.LoadoutPresets[1].Name);
            Assert.Equal(5000000000, loaded.ConditionEpoch);
            Assert.Equal(Json(saved), Json(loaded));
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("[null]")]
        [InlineData("[null,null,null,null]")]
        public void TheWrongNumberOfPresetSlotsIsRepaired(string presets)
        {
            Open();
            Edit(json => json["LoadoutPresets"] = JArray.Parse(presets));
            Assert.Equal(new LoadoutPreset[] { null, null, null }, Open().Current.LoadoutPresets);
            Assert.False(_open.RecoveredFromBackup);
        }

        [Theory]
        [InlineData("[null]")]
        [InlineData("[{\"Items\":null}]")]
        [InlineData("[{\"DeliveryId\":\"d\"}]")]
        [InlineData("[{\"Items\":[null]}]")]
        [InlineData("[{\"Items\":[{\"TypeId\":\"rag\",\"Amount\":1}]}]")]
        [InlineData("[{\"Items\":[{\"TypeId\":\"rag\",\"InstanceId\":\"r\",\"Amount\":0}]}]")]
        public void AnInvalidInsuranceDeliveryIsRejected(string deliveries)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            AssertRejected(json => json["InsuranceDeliveries"] = JArray.Parse(deliveries), false);
            Assert.Contains("insurance delivery", _open.BackupRecoveryDetail);
        }

        [Fact]
        public void AnInvalidInsuranceDeliveryIsNotWritten()
        {
            var store = Open();
            foreach (var bad in new[] { null, new InsuranceDelivery { Items = null }, new InsuranceDelivery { Items = { null } }, new InsuranceDelivery { Items = { new SerializedItem() } } })
                Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.InsuranceDeliveries.Add(bad); return p; }, 1));
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.InsuranceDeliveries = null; return p; }, 1));
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        [Theory]
        [InlineData("{\"FeePaid\":0,\"InsuredInstanceIds\":[]}", true)]
        [InlineData("{\"FeePaid\":40,\"InsuredInstanceIds\":[\"gas-run\"]}", true)]
        [InlineData("{\"FeePaid\":-1,\"InsuredInstanceIds\":[\"gas-run\"]}", false)]
        [InlineData("{\"FeePaid\":40}", false)]
        [InlineData("{\"FeePaid\":40,\"InsuredInstanceIds\":[\"\"]}", false)]
        [InlineData("{\"FeePaid\":40,\"InsuredInstanceIds\":[null]}", false)]
        [InlineData("{\"FeePaid\":40,\"InsuredInstanceIds\":[\"gas-run\",\"gas-run\"]}", false)]
        [InlineData("{\"FeePaid\":40,\"InsuredInstanceIds\":[\"elsewhere\"]}", false)]
        public void RunInsuranceMustCoverDeployedItemsOnce(string insurance, bool valid)
        {
            var home = Open().Current.HomeInventory.Clone();
            home.PlayerInventory = SerializedInventory.Empty(12);
            Put(home.PlayerInventory, 0, Gas("gas-run"));
            _open.PrepareDeployment(home, "silent_forest", 1, new DeploymentOptions(), 1);
            if (!valid)
            {
                AssertRejected(json => json["ActiveRun"]["Insurance"] = JObject.Parse(insurance), false);
                Assert.Contains("run insurance", _open.BackupRecoveryDetail);
                return;
            }
            Edit(json => json["ActiveRun"]["Insurance"] = JObject.Parse(insurance));
            Assert.False(Open().RecoveredFromBackup);
            _open.CommitRaidActive(_open.Current.ActiveRun.RunId, 2); // and it can be written again
            Assert.Equal((int)JObject.Parse(insurance)["FeePaid"], Open().Current.ActiveRun.Insurance.FeePaid);
        }

        [Fact]
        public void ItemsAtHomeMayNotTakeTheIdOfAnItemInDelivery()
        {
            var store = Open();
            var home = store.Current.HomeInventory.Clone();
            home.Stash = SerializedInventory.Empty(24);
            Put(home.Stash, 0, Gas("shared"));
            store.SaveHomeInventory(home, 1);
            // The collision itself is accepted, and the home item gives way when it is next saved.
            store.ApplyProfileMutation(p => { p.InsuranceDeliveries.Add(new InsuranceDelivery { DeliveryId = "d", Items = { Gas("shared") } }); return p; }, 2);
            Assert.False(Open().RecoveredFromBackup);
            _open.SaveHomeInventory(home, 3);
            Assert.NotEqual("shared", Assert.Single(InventoryOperations.EnumerateItems(_open.Current.HomeInventory.Stash)).InstanceId);
            Assert.Equal("shared", Assert.Single(InventoryOperations.EnumerateReserved(_open.Current)).InstanceId);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DeploymentOptionsUnderwriteInsuranceOnlyWhenRequested(bool insure)
        {
            var store = Open();
            var credits = store.Current.Credits;
            var options = insure ? new DeploymentOptions { Insure = true, QuotedInsuranceFee = 40 } : null;
            var profile = store.PrepareDeployment(store.Current.HomeInventory, "silent_forest", 1, options, 1);
            if (insure)
            {
                Assert.Equal(credits - 40, profile.Credits);
                Assert.NotNull(profile.ActiveRun.Insurance);
                Assert.Equal(40, profile.ActiveRun.Insurance.FeePaid);
            }
            else
            {
                Assert.Equal(credits, profile.Credits);
                Assert.Null(profile.ActiveRun.Insurance);
            }
            Assert.Null(profile.ActiveRun.EntryKeyEscrow);
        }

        // ---- validation of version 4 files ----

        public static IEnumerable<object[]> RequiredProperties()
        {
            return from path in new[]
                   {
                       "MinimumReaderMilestone", "Hideout", "CompletedSieges", "Hideout.PerkRanks", "Hideout.Fortifications", "Hideout.PlacedTraps",
                       "Hideout.GeneratorFuelUnits", "Hideout.GeneratorOn", "Hideout.PreparedEmergencyTreatment",
                       "Hideout.RawEssence", "Hideout.CookedEssence", "Hideout.Heat",
                       "LoadoutPresets", "Questlines", "InsuranceDeliveries", "ConditionEpoch",
                       "ActiveRun.EmergencyTreatmentDeployed"
                   }
                   from damage in new[] { "missing", "null", "wrong type", "camelCase" }
                   from inBackup in new[] { false, true }
                   select new object[] { path, damage, inBackup };
        }

        [Theory]
        [MemberData(nameof(RequiredProperties))]
        public void EveryVersion4PropertyMustBeInTheFile(string path, string damage, bool inBackup)
        {
            PrepareRun(Open());
            AssertRejected(json =>
            {
                var property = (JProperty)json.SelectToken(path).Parent;
                if (damage == "missing")
                    property.Remove();
                else if (damage == "camelCase")
                    property.Replace(new JProperty(char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1), property.Value));
                else
                    property.Value = damage == "null" ? JValue.CreateNull() : new JValue("text");
            }, inBackup);
        }

        [Theory]
        [InlineData("PerkRanks", "{\"hunter\":1}")]
        [InlineData("PerkRanks", "{\"\":1}")]
        [InlineData("PerkRanks", "{\"survivor\":-1}")]
        [InlineData("PerkRanks", "{\"scavenger\":4}")]
        [InlineData("PerkRanks", "{\"engineer\":\"2\"}")]
        [InlineData("PerkRanks", "{\"engineer\":1.0}")]
        [InlineData("PerkRanks", "{\"engineer\":1,\"Engineer\":3}")]
        [InlineData("GeneratorFuelUnits", "-1")]
        [InlineData("GeneratorFuelUnits", "201")]
        [InlineData("RawEssence", "-1")]
        [InlineData("CookedEssence", "-1")]
        [InlineData("Heat", "-1")]
        [InlineData("Heat", "101", "PendingSiege", Pending)]
        [InlineData("Heat", "100")]
        [InlineData("GeneratorOn", "true", "GeneratorFuelUnits", "0")]
        [InlineData("GeneratorFuelUnits", "201", "PerkRanks", "{\"engineer\":1,\"survivor\":3}")]
        [InlineData("GeneratorFuelUnits", "231", "PerkRanks", "{\"engineer\":2}")]
        [InlineData("GeneratorFuelUnits", "261", "PerkRanks", "{\"engineer\":3}")]
        public void AnInvalidHideoutIsRejected(string name, string value, string otherName = null, string otherValue = null)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            AssertRejected(json => SetHideout(json, name, value, otherName, otherValue), false);
        }

        [Theory]
        [InlineData("GeneratorFuelUnits", "0")]
        [InlineData("GeneratorFuelUnits", "200", "GeneratorOn", "true")]
        [InlineData("GeneratorFuelUnits", "230", "PerkRanks", "{\"engineer\":2}")]
        [InlineData("GeneratorFuelUnits", "260", "PerkRanks", "{\"Engineer\":3,\"SURVIVOR\":0,\"scavenger\":3}")]
        [InlineData("Heat", "100", "PendingSiege", Pending)]
        [InlineData("Heat", "99")]
        public void AValidHideoutIsAccepted(string name, string value, string otherName = null, string otherValue = null)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            Edit(json => SetHideout(json, name, value, otherName, otherValue));
            Assert.False(Open().RecoveredFromBackup);
            var hideout = JObject.FromObject(_open.Current.Hideout);
            Assert.Equal(int.TryParse(value, out var number) ? number : 0, (int)hideout[name]);

            // And it survives being written again.
            _open.ApplyProfileMutation(AddCredit, 2);
            Assert.False(Open().RecoveredFromBackup);
            Assert.Equal(3, _open.Current.CampaignRevision);
        }

        [Fact]
        public void ARunAndASiegeCannotBothBeActive()
        {
            PrepareRun(Open());
            AssertRejected(json => json["ActiveSiege"] = JObject.Parse(Siege), false);
            Assert.Contains("at the same time", _open.BackupRecoveryDetail);
        }

        // ---- ledger guards ----

        [Fact]
        public void AnActiveSiegeBlocksEverythingAndIsNotRecovered()
        {
            var store = OpenWithSiege();
            var before = File.ReadAllBytes(Main);
            var home = store.Current.HomeInventory;
            Blocked(() => store.RecoverInterruptedRun(_catalog, out _));
            Blocked(() => store.ApplyProfileMutation(AddCredit, 1));
            Blocked(() => store.ApplyProfileMutation(p => { p.ActiveSiege = null; return p; }, 1));
            Blocked(() => store.SaveHomeInventory(home, 1));
            Blocked(() => store.TransferHomeAndSecurePouch(home, (h, p) => true, 1));
            Blocked(() => store.PrepareDeployment(home, "silent_forest", 1, 1));
            Assert.Equal(before, File.ReadAllBytes(Main));
            Assert.Equal("siege-1", Open().Current.ActiveSiege.SiegeId);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ARunBlocksChangesAtHomeButNotItsOwnSteps(bool active)
        {
            var store = Open();
            var home = store.Current.HomeInventory;
            var runId = PrepareRun(store);
            if (active)
                store.CommitRaidActive(runId, store.Current.CampaignRevision);
            var revision = store.Current.CampaignRevision;
            var before = File.ReadAllBytes(Main);
            Blocked(() => store.ApplyProfileMutation(AddCredit, revision));
            Blocked(() => store.ApplyProfileMutation(p => { p.ActiveRun = null; return p; }, revision));
            Blocked(() => store.SaveHomeInventory(home, revision));
            Blocked(() => store.TransferHomeAndSecurePouch(home, (h, p) => true, revision));
            Blocked(() => store.PrepareDeployment(home, "silent_forest", 1, revision));
            Assert.Equal(before, File.ReadAllBytes(Main));

            if (!active)
                store.CommitRaidActive(runId, revision);
            Assert.True(store.BurnSecurePouchFloor(runId, "not there", store.Current.CampaignRevision).Success);
            Settle(store, runId, RunOutcomeKind.KilledInAction, new CapturedRaidFacts(), out _);
            Assert.Null(store.Current.ActiveRun);
        }

        [Fact]
        public void AMutationMayNotStartARunOrASiegeButMayChangeTheHideout()
        {
            var store = Open();
            Blocked(() => store.ApplyProfileMutation(p => { p.ActiveRun = new ActiveRunLedger(); return p; }, 1));
            Blocked(() => store.ApplyProfileMutation(p => { p.ActiveSiege = new ActiveSiegeLedger(); return p; }, 1));
            Assert.Equal(1, store.Current.CampaignRevision);

            store.ApplyProfileMutation(p => { p.Hideout.GeneratorOn = true; p.Hideout.GeneratorFuelUnits = 40; return p; }, 1);
            Assert.Equal((true, 40), (Open().Current.Hideout.GeneratorOn, _open.Current.Hideout.GeneratorFuelUnits));
        }

        [Fact]
        public void AMutationThatTheNextLoadWouldRejectIsNotWritten()
        {
            var store = Open();
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.Hideout.GeneratorFuelUnits = 201; return p; }, 1));
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.Hideout.Heat = 100; return p; }, 1));
            store.ApplyProfileMutation(p => { p.MinimumReaderMilestone = 999; return p; }, 1);
            Assert.Equal(420, Open().Current.MinimumReaderMilestone);
            Assert.Equal(2, _open.Current.CampaignRevision);
        }

        // ---- emergency treatment ----

        [Theory]
        [InlineData(RunOutcomeKind.Refunded, true)]
        [InlineData(RunOutcomeKind.Refunded, false)]
        [InlineData(RunOutcomeKind.Extracted, true)]
        [InlineData(RunOutcomeKind.KilledInAction, true)]
        [InlineData(RunOutcomeKind.Abandoned, true)]
        public void TheTreatmentTravelsWithTheRunAndOnlyARefundReturnsIt(RunOutcomeKind outcome, bool prepared)
        {
            var store = Open();
            store.ApplyProfileMutation(p => { p.Hideout.PreparedEmergencyTreatment = prepared; return p; }, 1);
            var writes = 0;
            store.FaultInjector = b => { if (b == WriteBoundary.BeforeTempWrite) writes++; return false; };
            var runId = PrepareRun(store);
            Assert.Equal(1, writes);
            Assert.Equal((false, prepared), (store.Current.Hideout.PreparedEmergencyTreatment, store.Current.ActiveRun.EmergencyTreatmentDeployed));

            if (outcome != RunOutcomeKind.Refunded)
                store.CommitRaidActive(runId, store.Current.CampaignRevision);
            Settle(store, runId, outcome, new CapturedRaidFacts(), out _);
            Assert.Equal(prepared && outcome == RunOutcomeKind.Refunded, Open().Current.Hideout.PreparedEmergencyTreatment);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RecoveryReturnsTheTreatmentOnlyIfTheRaidNeverStarted(bool active)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Hideout.PreparedEmergencyTreatment = true;
                while (RaidConditionService.RollForSector(p, "silent_forest").ConditionId != RaidConditionService.ClearId)
                    p.ConditionEpoch++;
                return p;
            }, 1);
            var runId = PrepareRun(store);
            if (active)
                store.CommitRaidActive(runId, store.Current.CampaignRevision);
            Assert.Equal(!active, Open().RecoverInterruptedRun(_catalog, out _).Hideout.PreparedEmergencyTreatment);
        }

        // ---- raw essence ----

        [Theory]
        [InlineData(0, false, false, 0, false)]
        [InlineData(1, true, false, 0, false)]
        [InlineData(0, false, true, 0, false)]
        [InlineData(1, false, false, 3, false)]
        [InlineData(1, false, false, 0, true)]
        [InlineData(2, true, true, 1, false)]
        [InlineData(2, true, true, 2, true)]
        public void AnExtractionEarnsRawEssenceOnce(int expected, bool hvt, bool transmission, int vaults, bool nightfall)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Hideout.RawEssence = 10;
                while (RaidConditionService.RollForSector(p, "silent_forest").ConditionId != RaidConditionService.ClearId)
                    p.ConditionEpoch++;
                return p;
            }, 1);
            var runId = StartRun(store);
            var facts = new CapturedRaidFacts { HvtDefeated = hvt, LastTransmissionIntercepted = transmission, VaultsUnlocked = vaults, NightfallReached = nightfall };
            Settle(store, runId, RunOutcomeKind.Extracted, facts, out var report);
            store.CommitSettlement(runId, _catalog, 0, out var again);

            var profile = Open().Current;
            Assert.Equal((expected, expected), (report.RawEssenceEarned, again.RawEssenceEarned));
            Assert.Equal((10 + expected, expected), (profile.Hideout.RawEssence, Assert.Single(profile.CompletedRuns).RawEssenceEarned));
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        [InlineData(RunOutcomeKind.Refunded)]
        public void OtherOutcomesEarnNoEssence(RunOutcomeKind outcome)
        {
            var store = Open();
            var runId = outcome == RunOutcomeKind.Refunded ? PrepareRun(store) : StartRun(store);
            Settle(store, runId, outcome, AllFacts(), out var report);
            Assert.Equal((0, 0), (report.RawEssenceEarned, store.Current.Hideout.RawEssence));
        }

        [Fact]
        public void ARunIsNotSettledDuringASiege()
        {
            var profile = Open().Current.Clone();
            profile.ActiveRun = new ActiveRunLedger { RunId = "run", Status = RunLedgerStatus.OutcomeCaptured, CapturedOutcome = RunOutcomeKind.KilledInAction };
            profile.ActiveSiege = new ActiveSiegeLedger { SiegeId = "siege" };
            Assert.Throws<InvalidRunTransitionException>(() => RaidSettlementCalculator.Settle(profile, "run", _catalog, out _));
        }

        // ---- crashes ----

        public static IEnumerable<object[]> MigrationCrashes()
        {
            return from version in new[] { 1, 2, 3 }
                   from status in new[] { RunLedgerStatus.Prepared, RunLedgerStatus.Active, RunLedgerStatus.OutcomeCaptured, RunLedgerStatus.Committed }
                   from boundary in WriteBoundary.All
                   select new object[] { version, status, boundary };
        }

        [Theory]
        [MemberData(nameof(MigrationCrashes))]
        public void ACrashDuringMigrationLosesNothing(int version, RunLedgerStatus status, string boundary)
        {
            var old = Legacy(version, status);
            var bytes = WriteLegacy(old, version);
            File.Copy(Main, Previous);
            using (var crashing = new JsonCampaignStore(_dir) { FaultInjector = b => b == boundary })
                Assert.Throws<SimulatedCrashException>(() => crashing.LoadOrCreate(_catalog));

            var profile = Open().Current;
            AssertFreshVersion4(profile);
            Assert.Equal(8, profile.CampaignRevision);
            Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Migrated(version))));
            Assert.Equal(Json(InventoryOperations.EnumerateItems(old.HomeInventory)), Json(InventoryOperations.EnumerateItems(profile.HomeInventory)));
            Assert.Equal(Json(InventoryOperations.EnumerateItems(old.ActiveRun.DeployedLoadout)), Json(InventoryOperations.EnumerateItems(profile.ActiveRun.DeployedLoadout)));

            profile = _open.RecoverInterruptedRun(_catalog, out var report);
            Assert.NotNull(report);
            Assert.Null(profile.ActiveRun);
            Assert.Equal(0, profile.Hideout.RawEssence); // plain extraction without feats grants no passive essence
            Assert.False(profile.Hideout.PreparedEmergencyTreatment); // none was ever deployed
        }

        public static IEnumerable<object[]> SettlementCrashes()
        {
            return from outcome in new[] { RunOutcomeKind.Extracted, RunOutcomeKind.KilledInAction, RunOutcomeKind.Abandoned, RunOutcomeKind.Refunded }
                   from boundary in WriteBoundary.All
                   select new object[] { outcome, boundary };
        }

        [Theory]
        [MemberData(nameof(SettlementCrashes))]
        public void ACrashAtEveryStepMovesTheTreatmentAndTheEssenceExactlyOnce(RunOutcomeKind outcome, string boundary)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Hideout.PreparedEmergencyTreatment = true;
                while (RaidConditionService.RollForSector(p, "silent_forest").ConditionId != RaidConditionService.ClearId)
                    p.ConditionEpoch++;
                return p;
            }, 1);

            Crash(() => PrepareRun(store));
            store = Open();
            // It is in exactly one place, whichever revision survived.
            Assert.NotEqual(store.Current.Hideout.PreparedEmergencyTreatment, store.Current.ActiveRun?.EmergencyTreatmentDeployed == true);
            var runId = store.Current.ActiveRun?.RunId ?? PrepareRun(store);

            if (outcome != RunOutcomeKind.Refunded)
            {
                Crash(() => store.CommitRaidActive(runId, store.Current.CampaignRevision));
                store = Open();
                Assert.True(store.Current.ActiveRun.EmergencyTreatmentDeployed);
                store.CommitRaidActive(runId, store.Current.CampaignRevision);
            }

            Crash(() => Capture(store, runId, outcome, AllFacts()));
            store = Open();
            Assert.True(store.Current.ActiveRun.EmergencyTreatmentDeployed);
            Capture(store, runId, outcome, AllFacts());

            Crash(() => store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out _));
            store = Open();
            RaidSummaryReport report = null;
            for (var i = 0; i < 2; i++)
                store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out report);

            var profile = Open().Current;
            var essence = outcome == RunOutcomeKind.Extracted ? 2 : 0;
            Assert.Null(profile.ActiveRun);
            Assert.Equal(outcome == RunOutcomeKind.Refunded, profile.Hideout.PreparedEmergencyTreatment);
            Assert.Equal((essence, essence, essence), (profile.Hideout.RawEssence, Assert.Single(profile.CompletedRuns).RawEssenceEarned, report.RawEssenceEarned));

            void Crash(Action step)
            {
                store.FaultInjector = b => b == boundary;
                Assert.Throws<SimulatedCrashException>(step);
            }
        }

        // ---- helpers ----

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            var store = _open = new JsonCampaignStore(_dir);
            store.LoadOrCreate(_catalog);
            return store;
        }

        private JsonCampaignStore OpenWithSiege()
        {
            Open();
            Edit(json => json["ActiveSiege"] = JObject.Parse(Siege));
            return Open();
        }

        private void Edit(Action<JObject> change)
        {
            var json = JObject.Parse(File.ReadAllText(Main));
            change(json);
            File.WriteAllText(Main, json.ToString());
        }

        private static void SetHideout(JObject json, string name, string value, string otherName, string otherValue)
        {
            json["Hideout"][name] = JToken.Parse(value);
            if (otherName != null)
                json["Hideout"][otherName] = JToken.Parse(otherValue);
        }

        /// <summary>
        /// Damages campaign.json, which must then be set aside in favour of the backup. With inBackup the backup gets
        /// the same content, and loading must fail without touching either.
        /// </summary>
        private void AssertRejected(Action<JObject> damage, bool inBackup)
        {
            Edit(damage);
            var damaged = File.ReadAllBytes(Main);
            if (inBackup)
            {
                File.WriteAllBytes(Previous, damaged);
                Assert.Throws<InvalidDataException>(() => Open());
                Assert.Equal(damaged, File.ReadAllBytes(Main));
                Assert.Equal(damaged, File.ReadAllBytes(Previous));
                return;
            }
            Assert.True(Open().RecoveredFromBackup);
            Assert.Equal(1, _open.Current.CampaignRevision);
            Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_dir, "campaign.corrupt-*.json"))));
        }

        private static void Blocked(Func<CampaignProfile> action) => Assert.Throws<InvalidRunTransitionException>(() => { action(); });

        private static void AssertFreshVersion4(CampaignProfile profile)
        {
            Assert.Equal((4, 420), (profile.SchemaVersion, profile.MinimumReaderMilestone));
            var hideout = profile.Hideout;
            Assert.Equal(("med_hideout_04", 1, 50, false, false), (hideout.LayoutId, hideout.LayoutVersion, hideout.GeneratorFuelUnits, hideout.GeneratorOn, hideout.PreparedEmergencyTreatment));
            Assert.Equal((0, 0, 0), (hideout.RawEssence, hideout.CookedEssence, hideout.Heat));
            Assert.Null(hideout.PendingSiege);
            Assert.Empty(hideout.PerkRanks);
            Assert.Empty(hideout.Fortifications);
            Assert.Empty(hideout.PlacedTraps);
            Assert.Null(profile.ActiveSiege);
            Assert.Empty(profile.CompletedSieges);
            AssertFreshMilestone5(profile);
        }

        private static void AssertFreshMilestone5(CampaignProfile profile)
        {
            Assert.Equal(new LoadoutPreset[] { null, null, null }, profile.LoadoutPresets);
            Assert.Empty(profile.Questlines);
            Assert.Empty(profile.InsuranceDeliveries);
            Assert.Equal(0, profile.ConditionEpoch);
        }

        /// <summary>A campaign at revision 7 with gasoline at home and in the run, and from version 3 on in the pouch too.</summary>
        private static CampaignProfile Legacy(int version, RunLedgerStatus? status)
        {
            var profile = new CampaignProfile { SchemaVersion = version, CampaignRevision = 7, Credits = 10 };
            Put(profile.HomeInventory.Stash, 0, Gas("gas-home"));
            Put(profile.HomeInventory.Stash, 1, new SerializedItem { TypeId = "rag", Amount = 2 });
            if (version >= 3)
            {
                profile.UnlockedFlags.Add("swamp");
                Put(profile.SecurePouch, 0, new SerializedItem { TypeId = "pills" });
            }
            if (status == null)
                return profile;

            var loadout = new LoadoutSnapshot();
            Put(loadout.PlayerInventory, 0, Gas("gas-run"));
            var captured = status >= RunLedgerStatus.OutcomeCaptured;
            var run = profile.ActiveRun = new ActiveRunLedger
            {
                RunId = "run-old", Status = status.Value, DeployedLoadout = loadout,
                CapturedOutcome = captured ? RunOutcomeKind.Extracted : RunOutcomeKind.None,
                CapturedInventory = captured ? loadout.Clone() : null
            };
            if (version >= 3)
            {
                Put(run.DeployedSecurePouch, 0, new SerializedItem { TypeId = "key_treeVillage_granny_01" });
                run.SecurePouchFloor = run.DeployedSecurePouch.Clone();
            }
            if (status == RunLedgerStatus.Committed)
                profile.CompletedRuns.Add(new CompletedRunRecord { RunId = "run-old", Outcome = RunOutcomeKind.Extracted });
            return profile;
        }

        /// <summary>Writes campaign.json without the fields that later versions added.</summary>
        private byte[] WriteLegacy(CampaignProfile profile, int version)
        {
            var json = JObject.FromObject(profile);
            var run = json["ActiveRun"] as JObject;
            Remove(json, "MinimumReaderMilestone", "Hideout", "ActiveSiege", "CompletedSieges", "LoadoutPresets", "Questlines", "InsuranceDeliveries", "ConditionEpoch");
            Remove(run, "EmergencyTreatmentDeployed");
            foreach (var record in json["CompletedRuns"].Cast<JObject>())
                Remove(record, "RawEssenceEarned");
            if (version < 3)
            {
                Remove(json, "SecurePouch", "UnlockedFlags");
                Remove(run, "DeployedSecurePouch", "SecurePouchFloor", "CapturedSecurePouch", "CheckpointMirrorPending");
            }
            if (version < 2)
            {
                Remove(json, "MerchantState", "Upgrades", "Contracts", "LegacyEntitlements", "OverflowItems");
                Remove(run, "CapturedFacts");
            }
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Main, json.ToString());
            return File.ReadAllBytes(Main);

            void Remove(JObject from, params string[] names)
            {
                foreach (var name in names)
                    from?.Remove(name);
            }
        }

        private static SerializedItem Gas(string id) => new SerializedItem { InstanceId = id, TypeId = "gasoline", Durability = Gasoline };

        private static void Put(SerializedInventory inventory, int index, SerializedItem item) => InventoryOperations.SetSlot(inventory, index, item);

        private static string PrepareRun(JsonCampaignStore store)
        {
            return store.PrepareDeployment(store.Current.HomeInventory, "silent_forest", 1, store.Current.CampaignRevision).ActiveRun.RunId;
        }

        private static string StartRun(JsonCampaignStore store)
        {
            var runId = PrepareRun(store);
            store.CommitRaidActive(runId, store.Current.CampaignRevision);
            return runId;
        }

        private static void Capture(JsonCampaignStore store, string runId, RunOutcomeKind outcome, CapturedRaidFacts facts)
        {
            store.CaptureOutcome(new RunOutcomeCapture
            {
                RunId = runId, Outcome = outcome, Facts = facts,
                SurvivingInventory = outcome == RunOutcomeKind.Extracted ? store.Current.ActiveRun.DeployedLoadout : null
            }, store.Current.CampaignRevision);
        }

        private void Settle(JsonCampaignStore store, string runId, RunOutcomeKind outcome, CapturedRaidFacts facts, out RaidSummaryReport report)
        {
            Capture(store, runId, outcome, facts);
            store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out report);
        }

        private static CapturedRaidFacts AllFacts()
        {
            return new CapturedRaidFacts { HvtDefeated = true, LastTransmissionIntercepted = true, VaultsUnlocked = 1, NightfallReached = true };
        }

        private static CampaignProfile AddCredit(CampaignProfile profile)
        {
            profile.Credits++;
            return profile;
        }

        private static string Json(object value) => JsonConvert.SerializeObject(value);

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
