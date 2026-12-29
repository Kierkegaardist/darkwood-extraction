using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public sealed class Milestone9ContractFreezeTests
    {
        public static IEnumerable<object[]> Cloned() => new[]
        {
            typeof(RaidDefinition), typeof(CampaignProfile), typeof(ActiveRunLedger), typeof(CompletedRunRecord), typeof(CapturedRaidFacts),
            typeof(LoadoutPreset), typeof(MerchantQuestProgress), typeof(RaidInsuranceLedger), typeof(InsuranceDelivery)
        }.Select(t => new object[] { t });

        /// <summary>Fills every property with something other than its default, so a forgotten one shows up.</summary>
        [Theory]
        [MemberData(nameof(Cloned))]
        public void CloneCopiesEveryPropertyAndSharesNothing(Type type)
        {
            var original = Fill(type);
            // Large and never changed, so all copies of a base share it.
            if (original is RaidDefinition raid)
                raid.Compound = null;
            var copy = type.GetMethod("Clone").Invoke(original, null);
            Assert.Equal(JsonConvert.SerializeObject(original), JsonConvert.SerializeObject(copy));
            Assert.Empty(References(original).Intersect(References(copy), ReferenceEqualityComparer.Instance));
        }

        [Fact]
        public void EveryRaidInTheCatalogIsClonedExactly()
        {
            foreach (var raid in Content.Load().Raids.Raids)
                Assert.Equal(JsonConvert.SerializeObject(raid), JsonConvert.SerializeObject(raid.Clone()));
        }

        [Fact]
        public void PresetSlotsKeepTheirPositions()
        {
            var profile = new CampaignProfile { LoadoutPresets = new List<LoadoutPreset> { null, null, new LoadoutPreset { Name = "third" } } };
            Assert.Equal(new[] { null, null, "third" }, profile.Clone().LoadoutPresets.Select(p => p?.Name));
            profile.LoadoutPresets = null;
            Assert.Equal(new LoadoutPreset[] { null, null, null }, profile.Clone().LoadoutPresets);
        }

        [Fact]
        public void ReservedItemsAreNotOwned()
        {
            var profile = Make.Profile(0);
            profile.InsuranceDeliveries.Add(null);
            profile.InsuranceDeliveries.Add(new InsuranceDelivery { Items = { null, Make.Item("rag") } });
            Assert.Equal("rag", Assert.Single(InventoryOperations.EnumerateReserved(profile)).TypeId);
            Assert.Empty(InventoryOperations.EnumerateOwned(profile));
            Assert.Empty(InventoryOperations.EnumerateReserved(null));
        }

        [Fact]
        public void APouchItemGivesWayToAnItemInDelivery()
        {
            var profile = Make.WithRun(Make.NewCampaign(0), RunOutcomeKind.KilledInAction);
            var pills = Make.Item("pills");
            profile.ActiveRun.CapturedSecurePouch = Make.Pouch(pills);
            profile.InsuranceDeliveries.Add(new InsuranceDelivery { DeliveryId = "d", Items = { pills.Clone() } });
            var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, Content.Load(), out _);
            Assert.NotEqual(pills.InstanceId, Assert.Single(InventoryOperations.EnumerateOwned(after)).InstanceId);
        }

        [Fact]
        public void TheNewHideoutActionsGuardNoOpAndEmptyCases()
        {
            var catalog = Content.Load();
            var store = new MemoryStore(Make.NewCampaign(100));
            var service = new HideoutActionService(store, catalog, new GeneratorFuelService(), new OvenPerkService());
            var home = store.Current.HomeInventory;
            var sort = service.SortStash(home);
            Assert.True(sort.Success);
            Assert.False(sort.RequiresInventoryRefresh);
            Assert.False(service.SaveLoadoutPreset(home, 0, "a").Success);
            Assert.False(service.EquipLoadoutPreset(home, 0, true).Success);
            var quote = service.QuoteEquipPreset(store.Current, home, 0);
            Assert.False(quote.Allowed);
            Assert.NotEmpty(quote.RefusalReason);
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        private static object Fill(Type type)
        {
            if (type == typeof(string)) return "x";
            if (type == typeof(bool)) return true;
            if (type == typeof(int)) return 7;
            if (type == typeof(long)) return 7L;
            if (type == typeof(float)) return 7.5f;
            if (type == typeof(DateTime)) return new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            if (type == typeof(float[])) return new[] { 7.5f, 1f, 2f };
            if (type.IsEnum) return Enum.GetValues(type).GetValue(1);
            var value = Activator.CreateInstance(type);
            if (value is IDictionary map)
                map.Add("x", Fill(type.GetGenericArguments()[1]));
            else if (value is IList list)
            {
                // Three, as many as there are preset slots.
                for (var i = 0; i < 3; i++)
                    list.Add(Fill(type.GetGenericArguments()[0]));
            }
            else
            {
                foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
                    property.SetValue(value, Fill(property.PropertyType));
            }
            return value;
        }

        private static IEnumerable<object> References(object value)
        {
            if (value == null || value is string || value.GetType().IsValueType)
                yield break;
            yield return value;
            var children = value is IDictionary map ? map.Values.Cast<object>()
                : value is IList list ? list.Cast<object>()
                : value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite).Select(p => p.GetValue(value));
            foreach (var reference in children.SelectMany(References))
                yield return reference;
        }
    }
}
