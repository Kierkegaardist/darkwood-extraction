using System;
using System.Collections.Generic;
using System.Linq;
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
    public sealed class Milestone9ContentTests
    {
        private const string Smg = "weapon_submachine_01_full";
        private const string Rifle = "weapon_assault_01_burst";

        private readonly ContentCatalog _catalog = Content.Load();

        [Theory]
        [InlineData("scalpel", "Broken Scalpel", "valuable", 1300, 680, 1)]
        [InlineData("ring_wedding", "Gold Wedding Ring", "valuable", 720, 380, 1)]
        [InlineData("stone_weird_01", "Weird Stone", "valuable", 560, 295, 1)]
        [InlineData("toy_rocket", "Tin Rocket", "valuable", 480, 250, 1)]
        [InlineData("old_medical_bag", "Field Doctor's Case", "valuable", 380, 195, 1)]
        [InlineData("ring_wedding_babahunter", "Silver Band", "valuable", 260, 135, 1)]
        [InlineData("pigHead", "Trophy Pig Head", "valuable", 190, 95, 1)]
        [InlineData("chitin", "Chitin Shell", "valuable", 110, 56, 3)]
        [InlineData("pitchfork", "Pitchfork", "melee", 440, 210, 1)]
        [InlineData("sickle", "Sickle", "melee", 380, 185, 1)]
        [InlineData(Smg, "Submachine Gun", "firearm", 2600, 1220, 1)]
        [InlineData(Rifle, "Assault Rifle", "firearm", 3200, 1500, 1)]
        [InlineData("gasBomb", "Gas Bottle", "utility", 220, 100, 3)]
        [InlineData("antidote_poison", "Antidote", "medical", 95, 44, 10)]
        [InlineData("soup_01", "Jar of Meat", "medical", 260, 125, 1)]
        [InlineData("bread", "Stale Bread", "medical", 65, 30, 5)]
        [InlineData("armor_light", "Padded Vest", "utility", 540, 250, 1)]
        public void NewItemsAreInTheCatalogAndInTheLoot(string typeId, string name, string category, int buy, int sell, int maxStack)
        {
            var item = _catalog.FindItem(typeId);
            Assert.NotNull(item);
            Assert.Equal((name, category, buy, sell, maxStack, true),
                (item.DisplayName, item.Category, item.BaseBuyPrice, item.BaseSellPrice, item.MaxStack, item.Sellable));
            Assert.Equal(category == "melee", item.IsMeleeWeapon);
            Assert.Equal(category != "melee" && category != "firearm" && typeId != "armor_light", item.IgnoreDurabilityInValue);
            Assert.True(EconomyCalculator.GetBestSellPrice(Make.Item(typeId, ammo: item.MaxAmmo), _catalog) < buy);
            Assert.Contains(_catalog.Loot.Tiers, t => t.Entries.Any(e => e.TypeId == typeId && e.Weight > 0));
            Assert.DoesNotContain(_catalog.Recipes.Recipes, r => r.OutputTypeId == typeId);
        }

        [Fact]
        public void DurabilityIsMeasuredInNativeUnits()
        {
            Assert.Equal((1000f, 800f, 100f), (_catalog.FindItem("pitchfork").NominalDurability, _catalog.FindItem("sickle").NominalDurability,
                _catalog.FindItem("armor_light").NominalDurability));
        }

        [Fact]
        public void UnwantedNativeItemsStayOut()
        {
            Assert.DoesNotContain(_catalog.Items.Items, i => i.TypeId == "watch"
                || (i.Category != "essence" && i.Category != "food" && i.TypeId.Contains("mushroom", StringComparison.OrdinalIgnoreCase))
                || i.TypeId.Contains("journal", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void EveryTierListsAnItemOnce()
        {
            foreach (var tier in _catalog.Loot.Tiers)
                Assert.Equal(tier.Entries.Count, tier.Entries.Select(e => e.TypeId).Distinct().Count());
        }

        [Theory]
        [InlineData(Smg, "ammo_clip_smallCal")]
        [InlineData(Rifle, "ammo_clip_mediumCal")]
        public void AMagazineIsWorthLessLoadedThanItCosts(string weapon, string clip)
        {
            var gun = _catalog.FindItem(weapon);
            Assert.Equal((true, 20), (gun.HasAmmo, gun.MaxAmmo));
            var gain = EconomyCalculator.GetBestSellPrice(Make.Item(weapon, ammo: 20), _catalog) - EconomyCalculator.GetBestSellPrice(Make.Item(weapon), _catalog);
            Assert.True(gain > 0);
            Assert.True(gain < _catalog.FindItem(clip).BaseBuyPrice);
        }

        [Fact]
        public void AutomaticWeaponsAreRareLootOfTheOldWoodsAndHvts()
        {
            var rarePreSwamp = new[] { "woods_high_value", "hvt_jackpot", "vault_woods" };
            var expected = new[] { "woods_high_value", "hvt_jackpot", "vault_woods", "swamp_high_value", "field_stash_swamp", "vault_swamp", "swamp_hvt_jackpot" };
            foreach (var weapon in new[] { Smg, Rifle })
            {
                var tiers = _catalog.Loot.Tiers.Where(t => t.Entries.Any(e => e.TypeId == weapon)).ToList();
                Assert.Equal(expected, tiers.Select(t => t.TierId));
                Assert.All(tiers.Where(t => rarePreSwamp.Contains(t.TierId)),
                    t => Assert.True(t.Entries.Single(e => e.TypeId == weapon).Weight < 0.02 * t.Entries.Sum(e => e.Weight)));
                Assert.DoesNotContain(_catalog.Merchants.Merchants.SelectMany(m => m.Offers).Concat(_catalog.Trader.Offers), o => o.TypeId == weapon);
            }
        }

        [Theory]
        [InlineData("wolfman", "pitchfork", 2)]
        [InlineData("wolfman", "sickle", 2)]
        [InlineData("wolfman", "armor_light", 2)]
        [InlineData("the_three", "antidote_poison", 0)]
        [InlineData("the_three", "bread", 0)]
        [InlineData("the_three", "soup_01", 3)]
        [InlineData("trader", "gasBomb", 2)]
        [InlineData("trader", "armor_light", 3)]
        public void MerchantsSellTheNewGoods(string merchant, string typeId, int standing)
        {
            var offer = Assert.Single(_catalog.FindMerchant(merchant).Offers, o => o.TypeId == typeId);
            Assert.Equal((standing, 1, _catalog.FindItem(typeId).BaseBuyPrice),
                (offer.MinStanding, offer.BundleAmount, EconomyCalculator.GetBuyPrice(offer, _catalog)));
        }

        [Fact]
        public void TheMarketHasNoArbitrage()
        {
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog).Select(i => i.Rule + ": " + i.Detail));
        }
    }

    public sealed class StashOrganizerTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void MatchingStacksMergeIntoTheLargestOne()
        {
            var stash = Stash((3, Make.Item("nail", 5)), (5, Make.Item("nail", 30)), (9, Make.Item("nail", 25)));
            var ids = stash.Slots.Select(s => s.Item.InstanceId).ToArray();
            var before = JsonConvert.SerializeObject(stash);

            var result = Sort(stash);
            Assert.Equal((true, 3, 2, 24), (result.Changed, result.StacksBefore, result.StacksAfter, result.Stash.Capacity));
            Assert.Equal(new[] { (0, ids[1], 50), (1, ids[2], 10) }, result.Stash.Slots.Select(s => (s.Index, s.Item.InstanceId, s.Item.Amount)));
            Assert.Equal(before, JsonConvert.SerializeObject(stash)); // the argument is left alone
        }

        [Fact]
        public void StacksThatDifferStaySeparate()
        {
            var kitA = Make.Item("bandages", origin: ItemOrigin.IssuedRecovery);
            kitA.IssuedKitId = "a";
            var kitB = kitA.Clone();
            kitB.InstanceId = "b";
            kitB.IssuedKitId = "b";
            var stash = Stash(
                (0, Make.Item("bandages")), (1, Make.Item("bandages", origin: ItemOrigin.FoundInRaid)), (2, kitA), (3, kitB),
                (4, Make.Item("bandages", durability: 40f)), (5, Make.Item("bandages", durability: 80f)),
                (6, Make.Item("weapon_pistol_02_semi", ammo: 4)), (7, Make.Item("weapon_pistol_02_semi", ammo: 8)),
                (8, Make.Item("mod_item", 2)), (9, Make.Item("mod_item", 2)));
            var result = Sort(stash);
            Assert.Equal((10, 10), (result.StacksBefore, result.StacksAfter));
            Assert.Equal(Describe(stash).OrderBy(x => x), Describe(result.Stash).OrderBy(x => x));
        }

        [Fact]
        public void AStackOverItsLimitIsNeitherFilledNorSplit()
        {
            var big = Make.Item("bandages", 7);
            var result = Sort(Stash((0, Make.Item("bandages")), (1, big), (2, Make.Item("bandages"))));
            Assert.Equal(new[] { 7, 2 }, result.Stash.Slots.Select(s => s.Item.Amount));
            Assert.Equal(big.InstanceId, result.Stash.Slots[0].Item.InstanceId);
        }

        [Fact]
        public void TheOrderDoesNotDependOnTheOldSlots()
        {
            var items = new[]
            {
                Make.Item("mod_item"), Make.Item("wood", 10), Make.Item("wood", 3), Make.Item("knife", durability: 20f), Make.Item("knife", durability: 90f),
                Make.Item("knife"), Make.Item("axe"), Make.Item("weapon_pistol_02_semi", ammo: 2), Make.Item("weapon_pistol_02_semi", ammo: 6),
                Make.Item("bandages"), Make.Item("alcohol"), Make.Item("torch"), Make.Item("torch")
            };
            string Order(IEnumerable<SerializedItem> source) =>
                string.Join(",", Sort(Stash(source.Select((item, i) => (i, item.Clone())).ToArray())).Stash.Slots.Select(s => s.Item.InstanceId));

            var expected = Order(items);
            Assert.Equal(expected, Order(items.Reverse()));
            Assert.Equal(expected, Order(items.OrderBy(i => i.InstanceId, StringComparer.Ordinal)));

            var sorted = Sort(Stash(items.Select((item, i) => (i, item)).ToArray())).Stash.Slots.Select(s => s.Item).ToList();
            Assert.Equal(new[] { "firearm", "light", "material", "medical", "melee" },
                sorted.Take(12).Select(i => _catalog.FindItem(i.TypeId).Category).Distinct());
            Assert.Equal("mod_item", sorted.Last().TypeId);
            Assert.Equal(new[] { 6, 2 }, sorted.Take(2).Select(i => i.Ammo));
            Assert.Equal(new[] { "alcohol", "bandages" }, sorted.Where(i => _catalog.FindItem(i.TypeId)?.Category == "medical").Select(i => i.TypeId));
            Assert.Equal(new[] { -1f, 90f, 20f }, sorted.Where(i => i.TypeId == "knife").Select(i => i.Durability)); // -1 is full
        }

        [Fact]
        public void SortingTwiceChangesNothingMore()
        {
            var random = new Random(9);
            var types = new[] { "nail", "wood", "bandages", "knife", "mod_item", "chitin", "matchstick" };
            for (var round = 0; round < 50; round++)
            {
                var stash = Stash(Enumerable.Range(0, 24).Where(_ => random.Next(3) > 0).Select(i => (i, Make.Item(types[random.Next(types.Length)],
                    random.Next(1, 12), (ItemOrigin)random.Next(2), random.Next(4) == 0 ? 50f : -1f))).ToArray());
                var first = Sort(stash);
                Assert.Equal(Totals(stash), Totals(first.Stash));
                Assert.Equal(Enumerable.Range(0, first.StacksAfter), first.Stash.Slots.Select(s => s.Index));
                var second = Sort(first.Stash);
                Assert.False(second.Changed);
                Assert.Equal(JsonConvert.SerializeObject(first.Stash), JsonConvert.SerializeObject(second.Stash));
            }
        }

        [Fact]
        public void AnEmptyStashIsSorted()
        {
            Assert.False(Sort(SerializedInventory.Empty(24)).Changed);
        }

        private StashSortResult Sort(SerializedInventory stash) => StashOrganizer.SortAndMerge(stash, _catalog);

        private static SerializedInventory Stash(params (int Slot, SerializedItem Item)[] items)
        {
            var stash = SerializedInventory.Empty(24);
            foreach (var (slot, item) in items)
                InventoryOperations.SetSlot(stash, slot, item);
            return stash;
        }

        private static IEnumerable<string> Describe(SerializedInventory inventory) =>
            InventoryOperations.EnumerateItems(inventory).Select(i => JsonConvert.SerializeObject(i));

        private static IEnumerable<string> Totals(SerializedInventory inventory) => InventoryOperations.EnumerateItems(inventory)
            .GroupBy(i => i.TypeId + "|" + i.Origin + "|" + i.IssuedKitId).Select(g => g.Key + "|" + g.Sum(i => i.Amount)).OrderBy(x => x, StringComparer.Ordinal);
    }

    public sealed class StashAndPresetActionTests
    {
        private readonly ContentCatalog _catalog = Content.Load();
        private readonly MemoryStore _store = new MemoryStore(Make.NewCampaign(500));

        private CampaignProfile Profile => _store.Current;
        private HomeInventorySnapshot Home => _store.Current.HomeInventory;
        private HideoutActionService Service => ServiceFor(_store);

        [Fact]
        public void SortingIsSavedOnceAndThenLeftAlone()
        {
            Put(Home.Stash, 4, Make.Item("nail", 10));
            Put(Home.Stash, 7, Make.Item("nail", 10));
            Put(Home.PlayerInventory, 2, Make.Item("nail", 3)); // carried items stay out of it

            var result = Service.SortStash(Home.Clone());
            Assert.Equal((true, "Stash sorted (2 -> 1 stacks).", 2L, true), (result.Success, result.Feedback, result.CommittedRevision, result.RequiresInventoryRefresh));
            Assert.Equal((0, 20), (Home.Stash.Slots.Single().Index, Home.Stash.Slots.Single().Item.Amount));
            Assert.Equal(3, Home.PlayerInventory.Slots.Single().Item.Amount);

            result = Service.SortStash(Home.Clone());
            Assert.Equal((true, "Stash is already sorted.", 2L, false), (result.Success, result.Feedback, result.CommittedRevision, result.RequiresInventoryRefresh));
            Assert.Equal(2, Profile.CampaignRevision);
        }

        [Fact]
        public void SortingWithoutMergingNamesNoStacks()
        {
            Put(Home.Stash, 4, Make.Item("knife"));
            Assert.Equal("Stash sorted.", Service.SortStash(Home).Feedback);
        }

        [Fact]
        public void APresetHoldsOwnGearOnly()
        {
            Put(Home.Hotbar, 1, Make.Item("knife"));
            Put(Home.Hotbar, 2, Make.Item("torch", origin: ItemOrigin.IssuedRecovery));
            Put(Home.PlayerInventory, 5, Make.Item("bandages", 2));
            Put(Home.PlayerInventory, 6, new SerializedItem { TypeId = "recipe", IsRecipe = true, RecipeFor = "axe" });

            var result = Service.SaveLoadoutPreset(Home, 1, "  ");
            Assert.True(result.Success, result.Feedback);
            Assert.Equal(2, Profile.CampaignRevision);
            Assert.Equal(new[] { null, "PRESET 2", null }, Profile.LoadoutPresets.Select(p => p?.Name));
            Assert.Equal(new[] { ("knife", 1, 1, true), ("bandages", 2, 5, false) },
                Profile.LoadoutPresets[1].Entries.Select(e => (e.TypeId, e.Amount, e.PreferredSlot, e.PutInHotbar)));

            Assert.True(Service.SaveLoadoutPreset(Home, 1, " night ").Success);
            Assert.Equal("night", Profile.LoadoutPresets[1].Name);
        }

        [Fact]
        public void APresetOfNothingIsRefused()
        {
            Put(Home.Hotbar, 0, Make.Item("torch", origin: ItemOrigin.IssuedRecovery));
            Assert.False(Service.SaveLoadoutPreset(Home, 0, "a").Success);
            Assert.Equal(1, Profile.CampaignRevision);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(3)]
        public void OnlyThreeSlotsExist(int slot)
        {
            Put(Home.Hotbar, 0, Make.Item("knife"));
            Profile.LoadoutPresets = null;
            Assert.False(Service.SaveLoadoutPreset(Home, slot, "a").Success);
            Assert.False(Service.EquipLoadoutPreset(Home, slot, true).Success);
            Assert.NotEmpty(Service.QuoteEquipPreset(Profile, Home, slot).RefusalReason);
            Assert.Equal("That preset is empty.", Service.QuoteEquipPreset(Profile, Home, 2).RefusalReason);
            Assert.Equal(1, Profile.CampaignRevision);
        }

        [Fact]
        public void EquippingRestoresTheSlotsFromTheStash()
        {
            var knife = Make.Item("knife", durability: 80f);
            var worn = Make.Item("knife", durability: 30f);
            var bandages = Make.Item("bandages", 2);
            var axe = Make.Item("axe");
            axe.ShouldBeActive = true;
            Put(Home.Stash, 0, worn);
            Put(Home.Stash, 1, knife);
            Put(Home.Stash, 2, bandages);
            Put(Home.Hotbar, 0, axe);
            Preset(("knife", 1, 2, true), ("bandages", 2, 7, false));
            var live = Home.Clone();
            var before = JsonConvert.SerializeObject(live);

            Assert.True(Service.QuoteEquipPreset(Profile, live, 0).Allowed);
            Assert.Equal(1, Profile.CampaignRevision);
            var result = Service.EquipLoadoutPreset(live, 0, false);
            Assert.Equal((true, "Equipped test.", 2L, true), (result.Success, result.Feedback, result.CommittedRevision, result.RequiresInventoryRefresh));
            Assert.Equal((2, knife.InstanceId, 80f), One(Home.Hotbar));
            Assert.Equal((7, bandages.InstanceId, -1f), One(Home.PlayerInventory));
            Assert.Equal(new[] { axe.InstanceId, worn.InstanceId }.OrderBy(x => x), Home.Stash.Slots.Select(s => s.Item.InstanceId).OrderBy(x => x));
            Assert.All(Home.Stash.Slots, s => Assert.False(s.Item.ShouldBeActive));
            Assert.Equal(before, JsonConvert.SerializeObject(live));
        }

        [Fact]
        public void CarriedItemsAreUsedBeforeTheStash()
        {
            var carried = Make.Item("knife", durability: 10f);
            Put(Home.PlayerInventory, 0, carried);
            Put(Home.Stash, 0, Make.Item("knife", durability: 90f));
            Preset(("knife", 1, 0, true));
            Assert.True(Service.EquipLoadoutPreset(Home, 0, false).Success);
            Assert.Equal(carried.InstanceId, One(Home.Hotbar).Id);
        }

        [Fact]
        public void TheFullestGunIsTaken()
        {
            var loaded = Make.Item("weapon_pistol_02_semi", ammo: 8);
            Put(Home.Stash, 0, Make.Item("weapon_pistol_02_semi", ammo: 1));
            Put(Home.Stash, 1, loaded);
            Preset(("weapon_pistol_02_semi", 1, 0, true));
            Assert.True(Service.EquipLoadoutPreset(Home, 0, false).Success);
            Assert.Equal(loaded.InstanceId, One(Home.Hotbar).Id);
        }

        [Fact]
        public void ASplitStackGetsItsOwnIdentity()
        {
            var nails = Make.Item("nail", 40);
            Put(Home.Stash, 3, nails);
            Preset(("nail", 15, 0, false), ("nail", 5, 1, false));
            Assert.True(Service.EquipLoadoutPreset(Home, 0, false).Success);
            Assert.Equal(new[] { 15, 5 }, Home.PlayerInventory.Slots.Select(s => s.Item.Amount));
            Assert.Equal((nails.InstanceId, 20), (Home.Stash.Slots.Single().Item.InstanceId, Home.Stash.Slots.Single().Item.Amount));
            Assert.Equal(3, InventoryOperations.EnumerateItems(Home).Select(i => i.InstanceId).Distinct().Count());
        }

        [Fact]
        public void AnEntryIsFilledFromSeveralStacksOfDifferentOrigin()
        {
            Put(Home.PlayerInventory, 4, Make.Item("bandages"));
            Put(Home.Stash, 0, Make.Item("bandages"));
            Put(Home.Stash, 1, Make.Item("bandages", origin: ItemOrigin.FoundInRaid));
            Put(Home.Stash, 2, Make.Item("knife"));
            Preset(("bandages", 3, 0, false), ("knife", 1, 1, false));
            Assert.True(Service.EquipLoadoutPreset(Home, 0, false).Success);
            Assert.Equal(new[] { (0, "bandages", 2, ItemOrigin.Standard), (1, "knife", 1, ItemOrigin.Standard), (2, "bandages", 1, ItemOrigin.FoundInRaid) },
                Home.PlayerInventory.Slots.Select(s => (s.Index, s.Item.TypeId, s.Item.Amount, s.Item.Origin)));
            Assert.Empty(Home.Stash.Slots);
        }

        [Fact]
        public void MissingItemsAreRefusedUnlessAPartialLoadoutIsFine()
        {
            Put(Home.Stash, 0, Make.Item("bandages"));
            Preset(("bandages", 3, 0, false), ("knife", 1, 0, true));

            var quote = Service.QuoteEquipPreset(Profile, Home, 0);
            Assert.Equal((false, "Missing: Bandage (1/3), Knife (0/1)."), (quote.Allowed, quote.RefusalReason));
            Assert.Equal(new[] { ("bandages", 3, 1), ("knife", 1, 0) }, quote.Missing.Select(m => (m.TypeId, m.Wanted, m.Found)));
            var refused = Service.EquipLoadoutPreset(Home, 0, false);
            Assert.Equal((false, quote.RefusalReason, 1L), (refused.Success, refused.Feedback, Profile.CampaignRevision));

            var partial = Service.EquipLoadoutPreset(Home, 0, true);
            Assert.Equal((true, "Equipped test. " + quote.RefusalReason, 2L), (partial.Success, partial.Feedback, Profile.CampaignRevision));
            Assert.Equal("bandages", Home.PlayerInventory.Slots.Single().Item.TypeId);
        }

        [Fact]
        public void IssuedAndPouchedItemsAndRecipesDoNotCount()
        {
            Put(Home.Stash, 0, Make.Item("knife", origin: ItemOrigin.IssuedRecovery));
            Put(Home.Stash, 1, new SerializedItem { TypeId = "knife", IsRecipe = true, RecipeFor = "knife" });
            Profile.SecurePouch = Make.Pouch(Make.Item("knife"));
            Profile.OverflowItems.Add(Make.Item("knife"));
            Preset(("knife", 1, 0, true));
            Assert.Equal(0, Assert.Single(Service.QuoteEquipPreset(Profile, Home, 0).Missing).Found);
        }

        [Fact]
        public void IssuedGearKeepsItsSlot()
        {
            var issued = Make.Item("torch", origin: ItemOrigin.IssuedRecovery);
            issued.IssuedKitId = "kit";
            Profile.ActiveRecoveryKitId = "kit";
            Put(Home.Hotbar, 0, issued);
            Put(Home.Stash, 0, Make.Item("knife"));
            Preset(("knife", 1, 0, true));
            Assert.True(Service.EquipLoadoutPreset(Home, 0, false).Success);
            Assert.Equal(new[] { (0, "torch"), (1, "knife") }, Home.Hotbar.Slots.Select(s => (s.Index, s.Item.TypeId)));
            Assert.Equal("kit", Profile.ActiveRecoveryKitId);
        }

        [Fact]
        public void AFullStashRefuses()
        {
            Put(Home.PlayerInventory, 0, Make.Item("axe"));
            Put(Home.PlayerInventory, 1, Make.Item("knife"));
            for (var i = 0; i < Home.Stash.Capacity; i++)
                Put(Home.Stash, i, Make.Item("shovel"));
            Preset(("knife", 1, 0, true));
            AssertRefused("Not enough stash room.", true);

            Preset(("knife", 1, 0, true), ("shovel", 1, 1, true)); // the shovel makes room for the axe
            Assert.True(Service.EquipLoadoutPreset(Home, 0, false).Success);
            Assert.Equal(44, Home.Stash.Capacity);
        }

        [Fact]
        public void TooFewCarriedSlotsRefuse()
        {
            for (var i = 0; i < 13; i++)
                Put(Home.Stash, i, Make.Item("knife"));
            Preset(Enumerable.Range(0, 13).Select(i => ("knife", 1, i, false)).ToArray());
            AssertRefused("Not enough carried slots.", true);
        }

        [Fact]
        public void ASlotThatNoLongerExistsIsReplaced()
        {
            Put(Home.Stash, 0, Make.Item("knife"));
            Preset(("knife", 1, 5, true));
            Assert.True(Service.EquipLoadoutPreset(Home, 0, false).Success);
            Assert.Equal(0, One(Home.Hotbar).Slot);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NothingHappensDuringARaidOrSiege(bool siege)
        {
            Put(Home.Hotbar, 0, Make.Item("knife"));
            Put(Home.Stash, 5, Make.Item("knife"));
            Preset(("knife", 1, 0, true));
            if (siege)
                Profile.ActiveSiege = new ActiveSiegeLedger();
            else
                Profile.ActiveRun = new ActiveRunLedger();
            var results = new[] { Service.SortStash(Home), Service.SaveLoadoutPreset(Home, 0, "a"), Service.EquipLoadoutPreset(Home, 0, true) };
            Assert.All(results, r => Assert.False(r.Success));
            Assert.False(Service.QuoteEquipPreset(Profile, Home, 0).Allowed);
            Assert.Equal(1, Profile.CampaignRevision);
        }

        [Fact]
        public void AMissingInventoryOrCampaignIsRefused()
        {
            Preset(("knife", 1, 0, true));
            Assert.False(Service.SortStash(null).Success);
            Assert.False(Service.SaveLoadoutPreset(null, 0, "a").Success);
            Assert.False(Service.EquipLoadoutPreset(null, 0, true).Success);
            Assert.False(Service.QuoteEquipPreset(null, Home, 0).Allowed);
        }

        [Fact]
        public void AnActionLosesToAChangeMadeMeanwhile()
        {
            Put(Home.Hotbar, 0, Make.Item("knife"));
            Put(Home.Stash, 5, Make.Item("axe"));
            Preset(("axe", 1, 0, true));
            var stash = JsonConvert.SerializeObject(Home);
            foreach (var act in new Func<HideoutActionService, HideoutActionResult>[]
            {
                s => s.SortStash(Home), s => s.SaveLoadoutPreset(Home, 0, "late"), s => s.EquipLoadoutPreset(Home, 0, false)
            })
            {
                var result = act(ServiceFor(RacingStore.Around(_store)));
                Assert.False(result.Success);
                Assert.Contains("changed in the meantime", result.Feedback);
                Assert.Equal((stash, "test"), (JsonConvert.SerializeObject(Home), Profile.LoadoutPresets[0].Name));
            }
        }

        private void AssertRefused(string reason, bool allowPartial)
        {
            var before = JsonConvert.SerializeObject(Profile);
            var quote = Service.QuoteEquipPreset(Profile, Home, 0);
            var result = Service.EquipLoadoutPreset(Home, 0, allowPartial);
            Assert.Equal((false, reason), (quote.Allowed, quote.RefusalReason));
            Assert.Equal((false, reason), (result.Success, result.Feedback));
            Assert.Equal(before, JsonConvert.SerializeObject(Profile));
        }

        private void Preset(params (string TypeId, int Amount, int Slot, bool Hotbar)[] entries)
        {
            Profile.LoadoutPresets[0] = new LoadoutPreset
            {
                Name = "test",
                Entries = entries.Select(e => new LoadoutPresetEntry { TypeId = e.TypeId, Amount = e.Amount, PreferredSlot = e.Slot, PutInHotbar = e.Hotbar }).ToList()
            };
        }

        private HideoutActionService ServiceFor(ICampaignStore store) =>
            new HideoutActionService(store, _catalog, new GeneratorFuelService(), new OvenPerkService());

        private static (int Slot, string Id, float Durability) One(SerializedInventory inventory)
        {
            var slot = Assert.Single(inventory.Slots);
            return (slot.Index, slot.Item.InstanceId, slot.Item.Durability);
        }

        private static void Put(SerializedInventory inventory, int slot, SerializedItem item) => InventoryOperations.SetSlot(inventory, slot, item);
    }
}
