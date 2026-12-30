using System;
using System.Collections;
using System.IO;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using Newtonsoft.Json;

namespace DarkwoodExtraction.Domain.Services
{
    public static class ContentCatalogLoader
    {
        // Replace is required: with the default (Auto), JSON arrays are appended to lists that a model
        // pre-populates, e.g. RaidDefinition.LastTransmissionGuards would end up with every guard twice.
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        public static ContentCatalog LoadFromDirectory(string contentDir)
        {
            if (string.IsNullOrWhiteSpace(contentDir))
                throw new ArgumentException("Content directory must be specified.", nameof(contentDir));
            if (!Directory.Exists(contentDir))
                throw new DirectoryNotFoundException($"Extraction content directory not found: '{contentDir}'.");

            var catalog = new ContentCatalog
            {
                Items = Load<ItemCatalogConfig>(contentDir, "items.json"),
                Trader = Load<TraderCatalogConfig>(contentDir, "traders.json"),
                Merchants = LoadIfPresent<MerchantsCatalogConfig>(contentDir, "merchants.json"),
                Upgrades = LoadIfPresent<UpgradesCatalogConfig>(contentDir, "upgrades.json"),
                Contracts = LoadIfPresent<ContractsCatalogConfig>(contentDir, "contracts.json"),
                Questlines = LoadIfPresent<QuestlinesCatalogConfig>(contentDir, "questlines.json"),
                Recipes = Load<RecipesWhitelistConfig>(contentDir, "recipes_whitelist.json"),
                Loot = Load<LootTableConfig>(contentDir, "loot.json"),
                Raids = Load<RaidsCatalogConfig>(contentDir, "raids.json"),
                Bases = LoadIfPresent<RaidsCatalogConfig>(contentDir, "bases.json"),
                Balance = Load<BalanceConfig>(contentDir, "balance.json"),
                HideoutVisuals = LoadIfPresent<HideoutVisualsConfig>(contentDir, "hideout_visuals.json"),
                Furniture = LoadIfPresent<FurnitureCatalogConfig>(contentDir, "furniture.json"),
                Team = LoadIfPresent<TeamConfig>(contentDir, "team.json"),
                Arms = LoadIfPresent<ArmsConfig>(contentDir, "arms.json"),
                Mess = LoadIfPresent<MessConfig>(contentDir, "mess.json"),
                WeaponParts = LoadIfPresent<WeaponPartsConfig>(contentDir, "weapon_parts.json")
            };

            RequireEntries(catalog.Items.Items, contentDir, "items.json", "items");
            RequireEntries(catalog.Trader.Offers, contentDir, "traders.json", "offers");
            RequireEntries(catalog.Recipes.Recipes, contentDir, "recipes_whitelist.json", "recipes");
            RequireEntries(catalog.Loot.Tiers, contentDir, "loot.json", "tiers");
            RequireEntries(catalog.Raids.Raids, contentDir, "raids.json", "raids");
            RequireEntries(catalog.Balance.RecoveryKit, contentDir, "balance.json", "recoveryKit");

            if (Exists(contentDir, "merchants.json"))
                RequireEntries(catalog.Merchants.Merchants, contentDir, "merchants.json", "merchants");
            if (Exists(contentDir, "upgrades.json"))
                RequireEntries(catalog.Upgrades.Upgrades, contentDir, "upgrades.json", "upgrades");
            if (Exists(contentDir, "contracts.json"))
                RequireEntries(catalog.Contracts.Contracts, contentDir, "contracts.json", "contracts");
            if (Exists(contentDir, "questlines.json"))
                RequireEntries(catalog.Questlines.Questlines, contentDir, "questlines.json", "questlines");

            catalog.RebuildIndexes();
            return catalog;
        }

        private static bool Exists(string contentDir, string fileName)
        {
            return File.Exists(Path.Combine(contentDir, fileName));
        }

        /// <summary>
        /// For the files added in Milestone 2 and later. Content that predates them still loads, with an empty section; without
        /// merchants the offers in traders.json are used. A file that is present must be valid.
        /// </summary>
        private static T LoadIfPresent<T>(string contentDir, string fileName) where T : class, new()
        {
            return Exists(contentDir, fileName) ? Load<T>(contentDir, fileName) : new T();
        }

        private static T Load<T>(string contentDir, string fileName) where T : class
        {
            var path = Path.Combine(contentDir, fileName);
            if (!File.Exists(path))
                throw new FileNotFoundException($"Required extraction content file '{fileName}' is missing from '{contentDir}'.", path);

            T result;
            try
            {
                result = JsonConvert.DeserializeObject<T>(File.ReadAllText(path), Settings);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Extraction content file '{path}' is malformed: {ex.Message}", ex);
            }

            if (result == null)
                throw new InvalidDataException($"Extraction content file '{path}' is empty.");
            return result;
        }

        private static void RequireEntries(ICollection entries, string contentDir, string fileName, string property)
        {
            if (entries == null || entries.Count == 0)
                throw new InvalidDataException($"Extraction content file '{Path.Combine(contentDir, fileName)}' has no '{property}' entries.");
            foreach (var entry in entries)
            {
                if (entry == null)
                    throw new InvalidDataException($"Extraction content file '{Path.Combine(contentDir, fileName)}' has a null entry in '{property}'.");
            }
        }
    }
}
