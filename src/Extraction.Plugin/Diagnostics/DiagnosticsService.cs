using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Diagnostics
{
    public sealed class DiagnosticCheck
    {
        public string Stage { get; set; }
        public string Name { get; set; }
        public bool Passed { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>BepInEx logging plus the recent history shown by the F9 overlay.</summary>
    public sealed class DiagnosticsService : IDiagnosticsService
    {
        private const int MaxLines = 200;
        private const int MaxChecks = 200;

        private readonly ManualLogSource _log;
        private readonly Queue<string> _lines = new Queue<string>();
        private readonly Queue<DiagnosticCheck> _checks = new Queue<DiagnosticCheck>();
        private readonly Dictionary<string, float> _timings = new Dictionary<string, float>();

        public DiagnosticsService(ManualLogSource log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public void LogInfo(string message)
        {
            _log.LogInfo(message);
            Remember("INFO", message);
        }

        public void LogWarning(string message)
        {
            _log.LogWarning(message);
            Remember("WARN", message);
        }

        public void LogError(string message)
        {
            _log.LogError(message);
            Remember("ERROR", message);
        }

        public void RecordTiming(string stage, float seconds)
        {
            _timings[stage] = seconds;
            LogInfo("[Timing] " + stage + ": " + seconds.ToString("0.00") + "s");
        }

        public void RecordCheck(string stage, string checkName, bool passed, string detail)
        {
            _checks.Enqueue(new DiagnosticCheck { Stage = stage, Name = checkName, Passed = passed, Detail = detail });
            while (_checks.Count > MaxChecks)
                _checks.Dequeue();

            var line = "[Check] " + (passed ? "PASS " : "FAIL ") + stage + "/" + checkName
                       + (string.IsNullOrEmpty(detail) ? string.Empty : " (" + detail + ")");
            if (passed)
                LogInfo(line);
            else
                LogError(line);
        }

        public IReadOnlyList<string> GetRecentLines(int maxLines)
        {
            return _lines.Skip(Math.Max(0, _lines.Count - Math.Max(0, maxLines))).ToList();
        }

        public IReadOnlyDictionary<string, float> GetTimings()
        {
            return _timings;
        }

        public IReadOnlyList<DiagnosticCheck> GetRecentChecks(int maxChecks)
        {
            return _checks.Skip(Math.Max(0, _checks.Count - Math.Max(0, maxChecks))).ToList();
        }

        /// <summary>
        /// Checks catalog ids against the game's own data. ItemsDatabase only exists once a gameplay scene
        /// has started, so this returns false without recording anything when it is called too early.
        /// </summary>
        public bool RunDatabaseSelfCheck(ContentCatalog catalog)
        {
            var database = Singleton<ItemsDatabase>.Instance;
            if (catalog == null || database == null)
                return false;

            CheckItems(database, "items.json", (catalog.Items?.Items).OrEmpty().Select(i => i.TypeId));
            CheckItems(database, "traders.json", (catalog.Trader?.Offers).OrEmpty().Select(o => o.TypeId));
            CheckItems(database, "merchants.json offers", (catalog.Merchants?.Merchants).OrEmpty()
                .SelectMany(m => m.Offers.OrEmpty()).Select(o => o.TypeId));
            Report("merchants.json prefabs", (catalog.Merchants?.Merchants).OrEmpty()
                .Select(m => m.PrefabPath), PrefabPathExists);
            CheckItems(database, "upgrades.json materials", (catalog.Upgrades?.Upgrades).OrEmpty()
                .SelectMany(u => u.Levels.OrEmpty())
                .SelectMany(l => l.Materials.OrEmpty())
                .Select(m => m.TypeId));
            CheckItems(database, "contracts.json items", (catalog.Contracts?.Contracts).OrEmpty()
                .SelectMany(c => new[] { c.TargetItemTypeId, c.BonusItemTypeId })
                .Where(id => !string.IsNullOrEmpty(id)));
            CheckItems(database, "raids.json shortcut consumables", (catalog.Raids?.Raids).OrEmpty()
                .Where(r => r.ShortcutExtract != null)
                .SelectMany(r => r.ShortcutExtract.AcceptedConsumables.OrEmpty()));
            CheckItems(database, "raids.json vault keys", (catalog.Raids?.Raids).OrEmpty()
                .Where(r => r.Vault != null && r.Vault.Enabled)
                .Select(r => r.Vault.KeyTypeId));
            CheckItems(database, "raids.json vault guaranteed items", (catalog.Raids?.Raids).OrEmpty()
                .Where(r => r.Vault != null && r.Vault.Enabled)
                .SelectMany(r => r.Vault.GuaranteedItems.OrEmpty())
                .Select(g => g.TypeId));
            CheckItems(database, "raids.json key drops", (catalog.Raids?.Raids).OrEmpty()
                .Where(r => r.KeyDrops != null)
                .SelectMany(r => new[] { r.KeyDrops.OwnSectorKeyTypeId, r.KeyDrops.NextSectorKeyTypeId })
                .Where(id => !string.IsNullOrEmpty(id)));
            CheckItems(database, "loot.json", (catalog.Loot?.Tiers).OrEmpty()
                .SelectMany(t => t.Entries.OrEmpty()).Select(e => e.TypeId));
            CheckItems(database, "recipes_whitelist.json", (catalog.Recipes?.Recipes).OrEmpty().SelectMany(RecipeIds));
            CheckItems(database, "balance.json", BalanceIds(catalog.Balance));

            var enemies = (catalog.Raids?.Raids).OrEmpty().SelectMany(r =>
                r.LastTransmissionGuards.OrEmpty()
                    .Concat(r.NightfallWaves.OrEmpty().SelectMany(w => w.EnemyPrefabs.OrEmpty()))
                    .Concat(r.DaytimePatrols.OrEmpty().SelectMany(p => p.Prefabs.OrEmpty()))
                    .Concat(HvtRosterPolicy.All(r).SelectMany(b => new[] { b.BossPrefab }.Concat(b.GuardPrefabs.OrEmpty())
                        .Concat(b.Fights.OrEmpty().SelectMany(f => f.GuardPrefabs.OrEmpty().Concat(f.SummonPrefabs.OrEmpty())))))
                    .Concat(r.PoiDefenders.OrEmpty().SelectMany(p => p.Prefabs.OrEmpty()))
                    .Concat((r.LandmarkEncounters?.Groups).OrEmpty().SelectMany(p => p.Prefabs.OrEmpty()))
                    .Concat(r.FieldCaches != null && r.FieldCaches.Enabled ? r.FieldCaches.GuardPrefabs.OrEmpty() : Enumerable.Empty<string>()));
            Report("raids.json enemies", enemies, EnemyPrefabExists);

            var tierIds = new HashSet<string>((catalog.Loot?.Tiers).OrEmpty().Select(t => t.TierId), StringComparer.Ordinal);
            Report("raids.json field cache loot tiers", (catalog.Raids?.Raids).OrEmpty()
                .Where(r => r.FieldCaches != null && r.FieldCaches.Enabled)
                .SelectMany(r => new[] { r.FieldCaches.LootTierId, r.FieldCaches.GuardDropTierId }), tierIds.Contains);

            Report("runtime prefabs", new[]
            {
                "Prefabs/FX/BulletPistol",
                "Prefabs/Additional_Items/Cottage/backpack_01",
                "Prefabs/Objects/safeFloor_01"
            }, PrefabPathExists);
            return true;
        }

        private static bool PrefabPathExists(string path)
        {
            return !string.IsNullOrEmpty(path) && Resources.Load(path) != null;
        }

        private static bool EnemyPrefabExists(string enemyName)
        {
            var prefab = Resources.Load("Prefabs/Characters/" + enemyName);
            if (prefab == null)
                prefab = Resources.Load("Characters/" + enemyName);
            return prefab != null;
        }

        private static IEnumerable<string> RecipeIds(RecipeWhitelistEntry recipe)
        {
            return new[] { recipe.OutputTypeId }
                .Concat(recipe.Ingredients.OrEmpty().Select(i => i.TypeId))
                .Concat(recipe.SecondaryOutputs.OrEmpty().Select(o => o.TypeId));
        }

        private static IEnumerable<string> BalanceIds(BalanceConfig balance)
        {
            if (balance == null)
                return Enumerable.Empty<string>();
            return balance.StarterLoadout.OrEmpty()
                .Concat(balance.StarterStash.OrEmpty())
                .Concat(balance.RecoveryKit.OrEmpty())
                .Select(s => s.TypeId);
        }

        private void CheckItems(ItemsDatabase database, string source, IEnumerable<string> ids)
        {
            Report(source, ids, id => !string.IsNullOrEmpty(id) && database.hasItem(id));
        }

        private void Report(string source, IEnumerable<string> ids, Func<string, bool> exists)
        {
            var distinct = ids.Distinct().ToList();
            var missing = distinct.Where(id => !exists(id)).ToList();
            foreach (var id in missing)
                RecordCheck("database", source + ":" + (string.IsNullOrEmpty(id) ? "<empty>" : id), false, "not found in game data");
            RecordCheck("database", source, missing.Count == 0,
                (distinct.Count - missing.Count) + "/" + distinct.Count + " ids found");
        }

        private void Remember(string level, string message)
        {
            _lines.Enqueue(DateTime.Now.ToString("HH:mm:ss") + " " + level + " " + message);
            while (_lines.Count > MaxLines)
                _lines.Dequeue();
        }
    }

    internal static class EnumerableExtensions
    {
        /// <summary>Treats a null list as empty and drops null elements left by malformed JSON.</summary>
        internal static IEnumerable<T> OrEmpty<T>(this IEnumerable<T> source) where T : class
        {
            return source == null ? Enumerable.Empty<T>() : source.Where(x => x != null);
        }
    }
}
