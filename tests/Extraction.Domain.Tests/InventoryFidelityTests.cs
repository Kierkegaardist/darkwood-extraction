using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class InventoryFidelityTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        public static IEnumerable<object[]> Items()
        {
            yield return new object[] { "loaded shotgun", new SerializedItem { TypeId = "weapon_shotgun_01_breakAction_Double", Ammo = 2, Durability = 81.25f } };
            yield return new object[] { "damaged shovel", new SerializedItem { TypeId = "shovel", Durability = 12.375f, Origin = ItemOrigin.FoundInRaid } };
            yield return new object[] { "upgraded, modified axe", new SerializedItem
            {
                TypeId = "axe", Durability = 60f, ModifierQuality = 3,
                UpgradeIds = { "upgrade_a", "upgrade_b" },
                Modifiers = { new SerializedModifier { Type = 300, Strength = 0.35f, IsAttachment = true, StrengthType = 500 } }
            } };
            yield return new object[] { "active flashlight", new SerializedItem { TypeId = "flashlight", Durability = 44f, ShouldBeActive = true, TimeSeen = 1930, TimeDeactivatedElapsed = 12.5f } };
            yield return new object[] { "recipe", new SerializedItem { TypeId = "recipe", IsRecipe = true, RecipeFor = "molotov", UsedRecipe = 1 } };
            yield return new object[] { "issued torch", new SerializedItem { TypeId = "torch", Durability = 50f, Origin = ItemOrigin.IssuedRecovery, IssuedKitId = "kit" } };
        }

        [Theory]
        [MemberData(nameof(Items))]
        public void CloneSanitizeAndJsonKeepEveryField(string name, SerializedItem item)
        {
            Assert.False(string.IsNullOrEmpty(name));
            var expected = JsonConvert.SerializeObject(item);
            var inventory = SerializedInventory.Empty(6);
            InventoryOperations.SetSlot(inventory, 4, item);

            var clone = Assert.Single(inventory.Clone().Slots);
            Assert.Equal(4, clone.Index);
            Assert.NotSame(item, clone.Item);
            Assert.Equal(expected, JsonConvert.SerializeObject(clone.Item));

            var sanitized = Assert.Single(InventoryOperations.Sanitize(inventory, 6).Slots);
            Assert.Equal(4, sanitized.Index);
            Assert.Equal(expected, JsonConvert.SerializeObject(sanitized.Item));

            var parsed = JsonConvert.DeserializeObject<SerializedInventory>(JsonConvert.SerializeObject(inventory));
            Assert.Equal(expected, JsonConvert.SerializeObject(Assert.Single(parsed.Slots).Item));
            Assert.Equal(EconomyCalculator.GetUnitSellValue(item, _catalog), EconomyCalculator.GetUnitSellValue(parsed.Slots[0].Item, _catalog));
        }

        [Fact]
        public void CloneSharesNoMutableState()
        {
            var item = new SerializedItem { TypeId = "axe", UpgradeIds = { "a" }, Modifiers = { new SerializedModifier { Strength = 1 } } };
            var clone = item.Clone();
            clone.UpgradeIds.Add("b");
            clone.Modifiers[0].Strength = 2;
            Assert.Single(item.UpgradeIds);
            Assert.Equal(1f, item.Modifiers[0].Strength);
        }

        [Fact]
        public void SanitizeRepairsSlotsAndIdsWithoutLosingItems()
        {
            var broken = new SerializedInventory
            {
                Capacity = 2,
                Slots =
                {
                    new SerializedSlot { Index = 0, Item = new SerializedItem { InstanceId = "same", TypeId = "rag" } },
                    new SerializedSlot { Index = 0, Item = new SerializedItem { InstanceId = "same", TypeId = "wood" } },
                    new SerializedSlot { Index = 99, Item = new SerializedItem { TypeId = "nail" } },
                    new SerializedSlot { Index = 1, Item = null },
                    new SerializedSlot { Index = 1, Item = new SerializedItem { TypeId = "wire", Amount = 0 } },
                    null
                }
            };
            var clean = InventoryOperations.Sanitize(broken, 2);
            Assert.Equal(new[] { "rag", "wood", "nail" }, clean.Slots.Select(s => s.Item.TypeId));
            Assert.Equal(new[] { 0, 1, 2 }, clean.Slots.Select(s => s.Index));
            Assert.Equal(3, clean.Capacity);
            Assert.Equal(3, clean.Slots.Select(s => s.Item.InstanceId).Distinct().Count());
        }

        [Fact]
        public void StacksMergeOnlyWithinTheSameOriginAndKit()
        {
            var inventory = SerializedInventory.Empty(6);
            InventoryOperations.AddItem(inventory, Make.Item("bandages", 2), _catalog);
            InventoryOperations.AddItem(inventory, Make.Item("bandages", 2, ItemOrigin.IssuedRecovery), _catalog);
            InventoryOperations.AddItem(inventory, Make.Item("bandages", 2), _catalog);
            Assert.Equal(new[] { 4, 2 }, inventory.Slots.Select(s => s.Item.Amount));
        }

        [Fact]
        public void AddItemSplitsAtTheStackLimitAndReportsWhatDidNotFit()
        {
            var inventory = SerializedInventory.Empty(2);
            Assert.Equal(3, InventoryOperations.AddItem(inventory, Make.Item("bandages", 13), _catalog));
            Assert.Equal(new[] { 5, 5 }, inventory.Slots.Select(s => s.Item.Amount));
            Assert.NotEqual(inventory.Slots[0].Item.InstanceId, inventory.Slots[1].Item.InstanceId);
        }

        [Fact]
        public void ItemsWithIndividualStateNeverMerge()
        {
            var plain = Make.Item("bandages");
            Assert.True(InventoryOperations.CanMerge(plain, Make.Item("bandages")));
            Assert.False(InventoryOperations.CanMerge(plain, Make.Item("bandages", durability: 10f)));
            Assert.False(InventoryOperations.CanMerge(plain, new SerializedItem { TypeId = "bandages", UpgradeIds = { "x" } }));
            Assert.False(InventoryOperations.CanMerge(plain, new SerializedItem { TypeId = "bandages", IsRecipe = true }));
        }
    }
}
