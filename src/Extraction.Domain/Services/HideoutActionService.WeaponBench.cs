using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>The weapon bench: fits, removes and makes parts, and takes guns apart. Refusals are written for its page.</summary>
    public sealed partial class HideoutActionService
    {
        public const string WeaponBenchId = "weapon_bench";
        private const string ScrapTypeId = "junk";
        private const string WeaponPartsTypeId = "firecraft_weaponParts";
        /// <summary>From this price on a gun has weapon parts in it that can be used again.</summary>
        private const int RichGunPrice = 450;

        public HideoutActionQuote QuoteFitWeaponPart(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, string partId)
        {
            return SimulateFit(WithHideout(profile), currentHome, weapon, partId, out _);
        }

        public HideoutActionResult FitWeaponPart(HomeInventorySnapshot currentHome, NativeItemReference weapon, string partId)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateFit(profile, currentHome, weapon, partId, out var home);
            return quote.Allowed
                ? Commit(quote.Action, profile, profile.Clone(), PartName(partId) + " FITTED", home)
                : Fail(quote, profile);
        }

        public HideoutActionQuote QuoteRemoveWeaponPart(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, string slot)
        {
            return SimulateRemove(WithHideout(profile), currentHome, weapon, slot, out _);
        }

        public HideoutActionResult RemoveWeaponPart(HomeInventorySnapshot currentHome, NativeItemReference weapon, string slot)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateRemove(profile, currentHome, weapon, slot, out var home);
            return quote.Allowed ? Commit(quote.Action, profile, profile.Clone(), "PART REMOVED", home) : Fail(quote, profile);
        }

        public HideoutActionQuote QuoteMakeWeaponPart(CampaignProfile profile, HomeInventorySnapshot currentHome, string partId)
        {
            return SimulateMake(WithHideout(profile), currentHome, partId, out _);
        }

        public HideoutActionResult MakeWeaponPart(HomeInventorySnapshot currentHome, string partId)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateMake(profile, currentHome, partId, out var home);
            if (!quote.Allowed)
                return Fail(quote, profile);
            var updated = profile.Clone();
            GeneratorFuelService.Spend(updated, quote.ResolvedFuelCost);
            return Commit(quote.Action, profile, updated, PartName(partId) + " MADE", home);
        }

        /// <summary>The bench level with the cleaning kit, and what one cleaning takes.</summary>
        public const int CleaningLevel = 2;
        public static readonly IReadOnlyList<RecipeIngredientSpec> CleaningCost = new[]
        {
            new RecipeIngredientSpec { TypeId = "rag", Amount = 1 }, new RecipeIngredientSpec { TypeId = "alcohol", Amount = 1 }
        };

        public HideoutActionQuote QuoteCleanWeapon(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon)
        {
            return SimulateClean(WithHideout(profile), currentHome, weapon, out _);
        }

        public HideoutActionResult CleanWeapon(HomeInventorySnapshot currentHome, NativeItemReference weapon)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateClean(profile, currentHome, weapon, out var home);
            return quote.Allowed ? Commit(quote.Action, profile, profile.Clone(), "GUN CLEANED", home) : Fail(quote, profile);
        }

        private HideoutActionQuote SimulateClean(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, out HomeInventorySnapshot home)
        {
            home = CopyHome(profile, currentHome);
            var quote = NewQuote(profile, HideoutActionKind.CleanWeapon);
            AddMaterialDeltas(quote, CleaningCost);
            SerializedSlot slot = null;
            var refusal = BenchRefusal(profile, home, CleaningLevel) ?? Locate(home, weapon, out slot, out _);
            refusal = refusal
                ?? (slot.Item.IsRecipe || !IsGun(slot.Item.TypeId) ? "NOT A GUN" : null)
                ?? (GunCondition.DirtOf(slot.Item.UpgradeIds) == 0 ? "CLEAN" : null);
            if (refusal != null)
                return Decide(quote, refusal);
            if (!TryConsume(home, IngredientNeeds(CleaningCost), out var missing))
                return Decide(quote, "SHORT OF " + (missing == "rag" ? "RAG" : DisplayName(missing).ToUpperInvariant()));
            GunCondition.Set(slot.Item, 0);
            return Decide(quote, null);
        }

        public HideoutActionQuote QuoteStripWeapon(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, out float partChance)
        {
            return SimulateStrip(WithHideout(profile), currentHome, weapon, null, out _, out partChance);
        }

        /// <param name="roll">0 to 1. Decides whether a part comes out whole, and which.</param>
        public HideoutActionResult StripWeapon(HomeInventorySnapshot currentHome, NativeItemReference weapon, double roll)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateStrip(profile, currentHome, weapon, roll, out var home, out _);
            return quote.Allowed
                ? Commit(quote.Action, profile, profile.Clone(), "+ " + string.Join(", ", quote.Outputs.Select(o => DisplayName(o.TypeId).ToUpperInvariant() + (o.Amount > 1 ? " X" + o.Amount : string.Empty))), home)
                : Fail(quote, profile);
        }

        private string PartName(string partId)
        {
            return (WeaponPartPolicy.Find(_catalog.WeaponParts, partId)?.DisplayName ?? "PART").ToUpperInvariant();
        }

        private string BenchRefusal(CampaignProfile profile, HomeInventorySnapshot home, int level)
        {
            return BusyReason(profile)
                ?? (home == null ? NoInventory : null)
                ?? ((profile.Upgrades?.WeaponBenchLevel ?? 0) < Math.Max(1, level) ? "NEEDS LEVEL " + Math.Max(1, level) : null);
        }

        private HideoutActionQuote SimulateFit(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, string partId, out HomeInventorySnapshot home)
        {
            home = CopyHome(profile, currentHome);
            var quote = NewQuote(profile, HideoutActionKind.FitWeaponPart);
            var part = WeaponPartPolicy.Find(_catalog.WeaponParts, partId);
            SerializedSlot slot = null;
            var refusal = BenchRefusal(profile, home, part != null && (part.Permanent || part.IsBoss) ? part.Level : 1) ?? Locate(home, weapon, out slot, out _);
            refusal = refusal ?? WeaponPartPolicy.Refusal(_catalog.WeaponParts, slot.Item, part);
            if (refusal != null)
                return Decide(quote, refusal);

            var shots = 0;
            if (!part.Permanent)
            {
                // The least worn one.
                var source = Containers(home).SelectMany(i => i.Slots.Where(s => s != null && IsOwned(s.Item, part.ItemTypeId)).Select(s => new { Inventory = i, Slot = s }))
                    .OrderByDescending(s => WeaponPartPolicy.ShotsLeft(part, LooseIdOf(s.Slot.Item))).FirstOrDefault();
                if (source == null)
                    return Decide(quote, "NO " + PartName(partId));
                shots = WeaponPartPolicy.ShotsLeft(part, LooseIdOf(source.Slot.Item));
                if (--source.Slot.Item.Amount <= 0)
                    source.Inventory.Slots.Remove(source.Slot);
                quote.MaterialDeltas.Add(new HideoutMaterialDelta { TypeId = part.ItemTypeId, Amount = -1 });
            }

            WeaponPartPolicy.Fit(_catalog.WeaponParts, slot.Item, part, shots, out var removed);
            return Decide(quote, PutBack(quote, home, removed) ?? UnloadExcess(home, slot.Item));
        }

        private HideoutActionQuote SimulateRemove(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, string slotId, out HomeInventorySnapshot home)
        {
            home = CopyHome(profile, currentHome);
            var quote = NewQuote(profile, HideoutActionKind.RemoveWeaponPart);
            SerializedSlot slot = null;
            var refusal = BenchRefusal(profile, home, 1) ?? Locate(home, weapon, out slot, out _);
            refusal = refusal ?? (InventoryOperations.IsIssued(slot.Item) ? "ISSUED" : null);
            if (refusal != null)
                return Decide(quote, refusal);
            var there = WeaponPartPolicy.PartsOf(_catalog.WeaponParts, slot.Item.UpgradeIds).FirstOrDefault(p => p.Slot == slotId);
            if (there == null || there.Permanent)
                return Decide(quote, there == null ? "EMPTY" : "PERMANENT PART");
            var removed = WeaponPartPolicy.Remove(_catalog.WeaponParts, slot.Item, slotId);
            return Decide(quote, PutBack(quote, home, removed) ?? UnloadExcess(home, slot.Item));
        }

        private HideoutActionQuote SimulateMake(CampaignProfile profile, HomeInventorySnapshot currentHome, string partId, out HomeInventorySnapshot home)
        {
            home = CopyHome(profile, currentHome);
            var part = WeaponPartPolicy.Find(_catalog.WeaponParts, partId);
            var quote = NewQuote(profile, HideoutActionKind.MakeWeaponPart, part?.Fuel ?? 0);
            if (part != null)
                AddMaterialDeltas(quote, part.Materials);
            var refusal = (part == null || part.Permanent || part.Materials == null || part.Materials.Count == 0 ? "NO RECIPE" : null)
                ?? BenchRefusal(profile, home, part.Level)
                ?? (quote.ResolvedFuelCost > 0 ? GeneratorFuelService.PowerRefusal(_fuelService, profile, quote.ResolvedFuelCost) : null);
            if (refusal != null)
                return Decide(quote, refusal);
            if (!TryConsume(home, IngredientNeeds(part.Materials), out var missing))
                return Decide(quote, "SHORT OF " + DisplayName(missing).ToUpperInvariant());
            AddOutput(quote, part.ItemTypeId, 1);
            return Decide(quote, PlaceOutputs(quote, home) == null ? null : "NO ROOM");
        }

        private HideoutActionQuote SimulateStrip(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, double? roll, out HomeInventorySnapshot home, out float partChance)
        {
            home = CopyHome(profile, currentHome);
            partChance = 0f;
            var quote = NewQuote(profile, HideoutActionKind.StripWeapon);
            SerializedSlot slot = null;
            SerializedInventory container = null;
            var refusal = BenchRefusal(profile, home, 1) ?? Locate(home, weapon, out slot, out container);
            refusal = refusal
                ?? (InventoryOperations.IsIssued(slot.Item) ? "ISSUED" : null)
                ?? (slot.Item.IsRecipe || !IsGun(slot.Item.TypeId) ? "NOT A GUN" : null);
            if (refusal != null)
                return Decide(quote, refusal);

            var gun = slot.Item;
            var parts = PartsInside(profile, gun.TypeId);
            partChance = StripChance(gun, parts);
            container.Slots.Remove(slot);
            foreach (var id in gun.UpgradeIds ?? new List<string>())
            {
                var fitted = WeaponPartPolicy.Find(_catalog.WeaponParts, WeaponPartPolicy.PartIdOf(id));
                if (fitted != null && !fitted.Permanent && PutBack(quote, home, id) != null)
                    return Decide(quote, "NO ROOM");
            }

            if (Rounds(home, gun, gun.Ammo) != null)
                return Decide(quote, "NO ROOM");
            var salvage = new List<RecipeOutputSpec> { new RecipeOutputSpec { TypeId = ScrapTypeId, Amount = SellPrice(gun.TypeId) >= RichGunPrice ? 2 : 1 } };
            if (roll.HasValue && roll.Value < partChance)
            {
                var which = Math.Min(parts.Count - 1, Math.Max(0, (int)(roll.Value / partChance * parts.Count)));
                salvage.Insert(0, new RecipeOutputSpec { TypeId = parts[which].ItemTypeId, Amount = 1 });
            }
            else if (roll.HasValue && SellPrice(gun.TypeId) >= RichGunPrice)
                salvage.Insert(0, new RecipeOutputSpec { TypeId = WeaponPartsTypeId, Amount = 1 });
            foreach (var output in salvage)
            {
                var item = new SerializedItem { TypeId = output.TypeId, Amount = output.Amount, Durability = -1f };
                if (ProfileTransaction.Place(item, _catalog, home.PlayerInventory, home.Hotbar, home.Stash) > 0)
                    return Decide(quote, "NO ROOM");
            }

            quote.Outputs.AddRange(salvage);
            return Decide(quote, null);
        }

        private bool IsGun(string typeId)
        {
            return GunCondition.IsGun(_catalog, typeId);
        }

        private List<WeaponPart> PartsInside(CampaignProfile profile, string typeId)
        {
            var level = profile.Upgrades?.WeaponBenchLevel ?? 0;
            return (_catalog.WeaponParts?.Parts ?? new List<WeaponPart>())
                .Where(p => p != null && !p.Permanent && !p.IsBoss && p.Level <= level && WeaponPartPolicy.Fits(p, typeId)).ToList();
        }

        private int SellPrice(string typeId)
        {
            return _catalog.FindItem(typeId)?.BaseSellPrice ?? 0;
        }

        /// <summary>Better guns in better shape give more. On average never more than the gun would have sold for.</summary>
        private float StripChance(SerializedItem gun, List<WeaponPart> parts)
        {
            if (parts.Count == 0)
                return 0f;
            var full = NominalDurability(gun.TypeId);
            var condition = (gun.Durability < 0f || full <= 0f ? 1f : Math.Min(1f, gun.Durability / full)) * GunCondition.ShareOf(GunCondition.DirtOf(gun.UpgradeIds));
            var worth = (float)parts.Average(p => Math.Max(1, SellPrice(p.ItemTypeId)));
            return Math.Min(0.25f + 0.6f * condition, 0.8f * SellPrice(gun.TypeId) * condition / worth);
        }

        /// <summary>What a loose part remembers of its wear.</summary>
        private static string LooseIdOf(SerializedItem item)
        {
            return item?.UpgradeIds?.FirstOrDefault(WeaponPartPolicy.IsPart);
        }

        /// <summary>A part that came off, back into the inventory with its wear.</summary>
        private string PutBack(HideoutActionQuote quote, HomeInventorySnapshot home, string upgradeId)
        {
            var part = WeaponPartPolicy.Find(_catalog.WeaponParts, WeaponPartPolicy.PartIdOf(upgradeId));
            if (part == null || string.IsNullOrEmpty(part.ItemTypeId))
                return null;
            var item = new SerializedItem { TypeId = part.ItemTypeId, Amount = 1, Durability = -1f };
            if (upgradeId != WeaponPartPolicy.UpgradeIdOf(part))
                item.UpgradeIds = new List<string> { upgradeId };
            AddOutput(quote, part.ItemTypeId, 1);
            return ProfileTransaction.Place(item, _catalog, home.PlayerInventory, home.Hotbar, home.Stash) > 0 ? "NO ROOM" : null;
        }

        /// <summary>Rounds that a smaller magazine does not hold.</summary>
        private string UnloadExcess(HomeInventorySnapshot home, SerializedItem gun)
        {
            var native = _catalog.FindItem(gun.TypeId)?.MaxAmmo ?? 0;
            var clip = WeaponPartPolicy.ClipOf(gun.TypeId, WeaponPartPolicy.PartsOf(_catalog.WeaponParts, gun.UpgradeIds), native);
            if (native <= 0 || gun.Ammo <= clip)
                return null;
            var excess = gun.Ammo - clip;
            gun.Ammo = clip;
            return Rounds(home, gun, excess);
        }

        private string Rounds(HomeInventorySnapshot home, SerializedItem gun, int rounds)
        {
            var weapon = _catalog.Team?.Find(gun.TypeId);
            return rounds <= 0 || AmmoPolicy.Unload(_catalog, weapon, rounds, null)
                .All(i => ProfileTransaction.Place(i, _catalog, home.PlayerInventory, home.Hotbar, home.Stash) == 0) ? null : "NO ROOM";
        }
    }
}
