using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Which enemies the raids may contain, and where.</summary>
    internal static class EncounterConfigCheck
    {
        private const string Rule = "Encounters";
        private const string SowSite = "big_pigsheds_01";
        private const string SowCharacter = "pig_big_mutant";

        public static void Run(ContentCatalog catalog, Action<string, string> report)
        {
            var raids = (catalog?.Raids?.Raids ?? new List<RaidDefinition>()).Where(r => r != null).ToList();
            CheckNative(catalog?.Raids?.NativeEncounters, raids, report);
            foreach (var raid in raids)
            {
                var where = $"raids.json '{raid.SectorId}'";
                foreach (var group in (raid.PoiDefenders ?? new List<PoiDefenderGroupConfig>()).Where(g => g != null))
                {
                    CheckPeople(raid, $"{where} poiDefenders '{group.GroupId}'", group.Role, group.Prefabs, false, report);
                    CheckShare($"{where} poiDefenders '{group.GroupId}' presenceChance", group.PresenceChance, report);
                }

                CheckLandmarks(raid, where, report);
                CheckTerritory(raid, where, report);
                foreach (var wave in (raid.NightfallWaves ?? new List<NightfallWaveConfig>()).Where(w => w != null))
                {
                    foreach (var prefab in (wave.EnemyPrefabs ?? new List<string>()).Where(NativeEncounterPolicy.IsHumanPrefab))
                        report(Rule, $"{where} nightfallWaves has the human '{prefab}', who would belong to no faction.");
                }

                foreach (var boss in HvtRosterPolicy.All(raid))
                {
                    foreach (var trait in (boss.Traits ?? new List<string>()).Where(t => !HvtBossConfig.AllTraits.Contains(t)))
                        report(Rule, $"{where} boss '{boss.BossName}' has the unknown trait '{trait}'.");
                    if (!FactionStandingPolicy.IsKnownFaction(boss.AllyFactionId) && NativeEncounterPolicy.IsHumanPrefab(boss.BossPrefab))
                        report(Rule, $"{where} boss '{boss.BossName}' is human but has no known allyFactionId.");
                }
            }
        }

        private static void CheckTerritory(RaidDefinition raid, string where, Action<string, string> report)
        {
            var areas = (raid.Territory ?? new List<RaidAreaConfig>()).Where(a => a != null).ToList();
            if (areas.Count == 0)
                return;
            where += " territory";
            var bases = areas.Where(a => a.IsBase).ToList();
            if (bases.Count != 1 || !string.Equals(bases[0].Holder, raid.HomeFactionId, StringComparison.OrdinalIgnoreCase))
                report(Rule, $"{where} needs one base, held by '{raid.HomeFactionId}'.");
            foreach (var id in areas.GroupBy(a => a.LandmarkId, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key))
                report(Rule, $"{where} lists '{id}' twice.");
            foreach (var area in areas)
            {
                // Only these are in every raid. A base has its compound instead of a landmark.
                if (!raid.IsBase && raid.MapLayout?.MajorLocationPool?.Contains(area.LandmarkId, StringComparer.OrdinalIgnoreCase) != true)
                    report(Rule, $"{where} '{area.LandmarkId}' is not in majorLocationPool.");
                if (!string.IsNullOrEmpty(area.Holder) && !WarPolicy.IsSide(area.Holder))
                    report(Rule, $"{where} '{area.LandmarkId}' has the unknown holder '{area.Holder}'.");
                if (string.IsNullOrEmpty(area.DisplayName) || area.Hold < 0 || area.Hold > WarPolicy.MaxHold)
                    report(Rule, $"{where} '{area.LandmarkId}' has no name or an impossible hold.");
            }
        }

        private static void CheckNative(NativeEncountersConfig config, List<RaidDefinition> raids, Action<string, string> report)
        {
            const string where = "raids.json nativeEncounters";
            config = config ?? new NativeEncountersConfig();
            var bosses = config.BossSites ?? new List<string>();
            var sometimes = config.SometimesSites ?? new List<string>();
            CheckShare(where + " keepNativeChance", config.KeepNativeChance, report);
            CheckShare(where + " maxOccupancy", config.MaxOccupancy, report);
            if (config.KeepNativeChance > config.MaxOccupancy)
                report(Rule, $"{where} keepNativeChance is above maxOccupancy.");
            foreach (var id in bosses.Intersect(sometimes, StringComparer.OrdinalIgnoreCase))
                report(Rule, $"{where} lists '{id}' in both bossSites and sometimesSites.");
            if (bosses.Concat(sometimes).Any(string.IsNullOrWhiteSpace))
                report(Rule, $"{where} has a site without an id.");
            if (raids.Any(r => r.ResidentBoss?.Enabled == true && r.ResidentBoss.NativeCharacter == SowCharacter)
                && !bosses.Contains(SowSite, StringComparer.OrdinalIgnoreCase))
                report(Rule, $"{where} bossSites lacks '{SowSite}'.");
        }

        private static void CheckLandmarks(RaidDefinition raid, string where, Action<string, string> report)
        {
            var config = raid.LandmarkEncounters;
            if (config == null || !config.Enabled)
                return;
            where += " landmarkEncounters";
            CheckShare(where + " presenceChance", config.PresenceChance, report);
            CheckShare(where + " sceneryPresenceChance", config.SceneryPresenceChance, report);
            CheckShare(where + " sleepingShare", config.SleepingShare, report);
            CheckShare(where + " standingShare", config.StandingShare, report);
            CheckShare(where + " sleepingShare plus standingShare", config.SleepingShare + config.StandingShare, report);
            if (config.MinEnemies < 0 || config.MinEnemies > config.MaxEnemies)
                report(Rule, $"{where} minEnemies {config.MinEnemies} and maxEnemies {config.MaxEnemies} do not fit together.");
            var groups = config.Groups ?? new List<LandmarkGroupConfig>();
            if (!groups.Any(g => g?.Weight > 0))
                report(Rule, $"{where} has no groups.");
            foreach (var group in groups.Where(g => g != null))
            {
                var name = $"{where} '{group.GroupId}'";
                CheckPeople(raid, name, group.Role, group.Prefabs, true, report);
                if (group.MinCount < 1 || group.MinCount > group.MaxCount || group.Weight < 0)
                    report(Rule, $"{name} has an impossible count or weight.");
                if (group.NearBoss && !LandmarkEncounterPolicy.IsHumanRole(group.Role))
                    report(Rule, $"{name} is nearBoss, but the creatures there would fight it.");
            }
        }

        /// <summary>People come from a faction or are outsiders; nobody else may be human.</summary>
        private static void CheckPeople(RaidDefinition raid, string where, string role, List<string> prefabs, bool outsidersAllowed, Action<string, string> report)
        {
            var names = prefabs ?? new List<string>();
            if (LandmarkEncounterPolicy.IsOutsiderRole(role))
            {
                // Their looks come from the roster.
                if (!outsidersAllowed || names.Count > 0)
                    report(Rule, $"{where} cannot be outsiders with prefabs of their own.");
                return;
            }

            if (names.Count == 0)
                report(Rule, $"{where} has no prefabs.");
            var isScav = LandmarkEncounterPolicy.IsHumanRole(role);
            foreach (var prefab in names.Where(p => NativeEncounterPolicy.IsHumanPrefab(p) != isScav))
                report(Rule, isScav ? $"{where} has role '{role}', but '{prefab}' is no human." : $"{where} has the human '{prefab}' without a faction.");
            if (isScav && !FactionStandingPolicy.IsKnownFaction(raid.HomeFactionId))
                report(Rule, $"{where} is human, but the sector has no known homeFactionId.");
        }

        private static void CheckShare(string what, float value, Action<string, string> report)
        {
            if (!(value >= 0f && value <= 1f))
                report(Rule, $"{what} is {value}, not between 0 and 1.");
        }
    }
}
