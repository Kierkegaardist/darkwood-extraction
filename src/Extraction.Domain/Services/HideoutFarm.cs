using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>A mushroom that grows in a bed. The bed stays planted and bears again.</summary>
    public sealed class CropDefinition
    {
        public string TypeId { get; set; } = string.Empty;
        /// <summary>Until it is ripe.</summary>
        public int Raids { get; set; } = 1;
        public int Yield { get; set; } = 1;
    }

    /// <summary>Pure rules for the mushroom beds.</summary>
    public static class FarmPolicy
    {
        public const int Empty = 0;
        public const int Growing = 1;
        public const int Ripe = 2;

        public static bool IsFarm(FurnitureDefinition definition)
        {
            return HideoutBuildPolicy.IsKind(definition, FurnitureDefinition.KindFarm);
        }

        public static CropDefinition CropOf(FurnitureCatalogConfig config, HideoutBuiltFurnitureRecord bed)
        {
            return string.IsNullOrEmpty(bed?.CropTypeId) ? null : config?.Crops.Find(c => string.Equals(c.TypeId, bed.CropTypeId, StringComparison.OrdinalIgnoreCase));
        }

        public static int StageOf(FurnitureCatalogConfig config, HideoutBuiltFurnitureRecord bed)
        {
            var crop = CropOf(config, bed);
            return crop == null ? Empty : bed.CropAge >= crop.Raids ? Ripe : Growing;
        }

        /// <summary>What is in the bed when it is taken down.</summary>
        public static IEnumerable<KeyValuePair<string, int>> Uprooted(FurnitureCatalogConfig config, HideoutBuiltFurnitureRecord bed)
        {
            var crop = CropOf(config, bed);
            if (crop != null)
                yield return new KeyValuePair<string, int>(crop.TypeId, StageOf(config, bed) == Ripe ? crop.Yield : 1);
        }

        public static List<HideoutBuiltFurnitureRecord> Beds(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>()).Where(b => b != null && IsFarm(config?.Find(b.TypeId))).ToList();
        }

        /// <summary>The best one the player has at home, or null. The best are last in the list.</summary>
        public static CropDefinition BestOwned(ContentCatalog catalog, CampaignProfile profile)
        {
            return catalog.Furniture.Crops.FindLast(c => ProfileTransaction.CountOwned(profile.HomeInventory, c.TypeId, catalog) > 0);
        }

        /// <summary>A raid has passed. The men with that duty then pick what is ripe and plant what is empty.</summary>
        internal static List<string> Pass(ContentCatalog catalog, CampaignProfile profile)
        {
            var lines = new List<string>();
            var config = catalog.Furniture;
            var beds = Beds(config, profile);
            foreach (var bed in beds.Where(b => CropOf(config, b) != null))
                bed.CropAge = Math.Min(bed.CropAge + 1, CropOf(config, bed).Raids);
            var tended = new Queue<HideoutBuiltFurnitureRecord>(beds.OrderByDescending(b => StageOf(config, b) == Ripe));
            foreach (var man in TeamPolicy.OnDuty(profile, TeamPolicy.DutyFarm))
            {
                var picked = 0;
                for (var i = 0; i < Math.Max(1, config.BedsPerFarmer) && tended.Count > 0; i++)
                {
                    var bed = tended.Dequeue();
                    if (StageOf(config, bed) == Ripe)
                    {
                        var crop = CropOf(config, bed);
                        var farmBonus = new OvenPerkService().ResolveModifiers(profile).BonusFarmYield;
                        var item = new SerializedItem { InstanceId = Guid.NewGuid().ToString("N"), TypeId = crop.TypeId, Amount = crop.Yield + Math.Max(0, config.FarmerYield) + farmBonus, Durability = -1f };
                        picked += item.Amount;
                        bed.CropAge = 0;
                        TeamService.Store(profile, item, catalog);
                    }
                    else if (StageOf(config, bed) == Empty)
                    {
                        Plant(catalog, profile, bed, BestOwned(catalog, profile));
                    }
                }
                if (picked > 0)
                    lines.Add(man.Name + ": " + picked + " MUSHROOMS");
            }
            return lines;
        }

        internal static bool Plant(ContentCatalog catalog, CampaignProfile profile, HideoutBuiltFurnitureRecord bed, CropDefinition crop)
        {
            if (crop == null || !ProfileTransaction.TakeOwned(profile.HomeInventory, crop.TypeId, 1, catalog))
                return false;
            bed.CropTypeId = crop.TypeId;
            bed.CropAge = 0;
            return true;
        }
    }

    public sealed partial class TeamService
    {
        /// <summary>
        /// Picks what is ripe, or plants the best mushroom at home. In a bed that has just been picked, a better kind takes the place of the old one.
        /// </summary>
        public TradeResult UseFarm(string furnitureId)
        {
            var profile = _store.Current;
            if (profile == null)
                return ProfileTransaction.Fail(null, "No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, BusyMessage);
            var config = _catalog.Furniture;
            var updated = profile.Clone();
            var bed = FarmPolicy.Beds(config, updated).Find(b => string.Equals(b.FurnitureId, furnitureId, StringComparison.OrdinalIgnoreCase));
            if (bed == null)
                return ProfileTransaction.Fail(profile, "NO MUSHROOM BED");
            var crop = FarmPolicy.CropOf(config, bed);
            if (FarmPolicy.StageOf(config, bed) == FarmPolicy.Ripe)
            {
                var yieldAmount = crop.Yield + new OvenPerkService().ResolveModifiers(updated).BonusFarmYield;
                var item = new SerializedItem { InstanceId = Guid.NewGuid().ToString("N"), TypeId = crop.TypeId, Amount = yieldAmount, Durability = -1f };
                if (ProfileTransaction.Place(item, _catalog, updated.HomeInventory.Stash, updated.HomeInventory.PlayerInventory) > 0)
                    return ProfileTransaction.Fail(profile, "NO SPACE");
                bed.CropAge = 0;
                return ProfileTransaction.Commit(_store, profile, updated, "+" + yieldAmount + " " + ItemName(crop.TypeId).ToUpperInvariant());
            }

            var best = FarmPolicy.BestOwned(_catalog, updated);
            if (crop != null && (bed.CropAge > 0 || best == null || config.Crops.IndexOf(best) <= config.Crops.IndexOf(crop)))
                return ProfileTransaction.Fail(profile, ItemName(crop.TypeId).ToUpperInvariant() + ": " + bed.CropAge + "/" + crop.Raids + " RAIDS");
            if (best == null)
                return ProfileTransaction.Fail(profile, "NEEDS 1 MUSHROOM: " + string.Join(", ", config.Crops.Select(c => ItemName(c.TypeId).ToUpperInvariant()).ToArray()));
            FarmPolicy.Plant(_catalog, updated, bed, best);
            if (crop != null)
                Store(updated, new SerializedItem { InstanceId = Guid.NewGuid().ToString("N"), TypeId = crop.TypeId, Amount = 1, Durability = -1f }, _catalog);
            return ProfileTransaction.Commit(_store, profile, updated, "PLANTED: " + ItemName(best.TypeId).ToUpperInvariant() + "  " + best.Raids + " RAIDS");
        }
    }
}
