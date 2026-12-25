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
                Recipes = Load<RecipesWhitelistConfig>(contentDir, "recipes_whitelist.json"),
                Loot = Load<LootTableConfig>(contentDir, "loot.json"),
                Raids = Load<RaidsCatalogConfig>(contentDir, "raids.json"),
                Balance = Load<BalanceConfig>(contentDir, "balance.json")
            };

            RequireEntries(catalog.Items.Items, contentDir, "items.json", "items");
            RequireEntries(catalog.Trader.Offers, contentDir, "traders.json", "offers");
            RequireEntries(catalog.Recipes.Recipes, contentDir, "recipes_whitelist.json", "recipes");
            RequireEntries(catalog.Loot.Tiers, contentDir, "loot.json", "tiers");
            RequireEntries(catalog.Raids.Raids, contentDir, "raids.json", "raids");
            RequireEntries(catalog.Balance.RecoveryKit, contentDir, "balance.json", "recoveryKit");

            catalog.RebuildIndexes();
            return catalog;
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
