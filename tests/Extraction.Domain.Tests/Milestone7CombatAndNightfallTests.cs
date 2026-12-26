using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class Milestone7CombatAndNightfallTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void RangedArchetype_DefaultsToPistol()
        {
            Assert.Equal("pistol", new DaytimePatrolGroupConfig().RangedArchetype);
            Assert.Equal("pistol", new PoiDefenderGroupConfig().RangedArchetype);
            Assert.Equal("pistol", new HvtBossConfig().RangedArchetype);
            Assert.Equal("pistol", new FieldCacheConfig().GuardsRangedArchetype);
        }

        [Fact]
        public void PoacherCaptain_CarriesAShotgun()
        {
            var boss = Raid("silent_forest").HvtBoss;
            Assert.Equal("THE POACHER CAPTAIN", boss.BossName);
            Assert.True(boss.RangedArmed);
            Assert.Equal("Redneck02", boss.BossPrefab);
            Assert.Equal("shotgun", boss.RangedArchetype);
        }

        [Fact]
        public void HideoutRaiders_CarryShotguns()
        {
            var raiders = Assert.Single(Raid("old_woods").PoiDefenders, g => g.GroupId == "woods_hideout_raiders");
            Assert.True(raiders.RangedArmed);
            Assert.Equal("Redneck02", raiders.Prefabs[0]);
            Assert.Equal("shotgun", raiders.RangedArchetype);
        }

        [Fact]
        public void EveryOtherGroup_StaysOnPistol()
        {
            var shotguns = _catalog.Raids.Raids.SelectMany(Archetypes)
                .Where(g => g.Archetype != "pistol")
                .Select(g => g.Id + "=" + g.Archetype)
                .OrderBy(id => id, StringComparer.Ordinal);
            Assert.Equal(new[]
            {
                "old_woods/woods_hideout_raiders=shotgun",
                "silent_forest/hvt=shotgun",
                "swamp/caches=shotgun",
                "swamp/swamp_armed_scavs=shotgun",
                "swamp/swamp_junkyard_scavs=shotgun"
            }, shotguns);
        }

        [Fact]
        public void Economy_HasNoArbitrage()
        {
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        private RaidDefinition Raid(string sectorId)
        {
            return Assert.Single(_catalog.Raids.Raids, r => r.SectorId == sectorId);
        }

        private static IEnumerable<(string Id, string Archetype)> Archetypes(RaidDefinition raid)
        {
            foreach (var patrol in raid.DaytimePatrols)
                yield return (raid.SectorId + "/" + patrol.GroupId, patrol.RangedArchetype);
            foreach (var defenders in raid.PoiDefenders)
                yield return (raid.SectorId + "/" + defenders.GroupId, defenders.RangedArchetype);
            yield return (raid.SectorId + "/hvt", raid.HvtBoss.RangedArchetype);
            yield return (raid.SectorId + "/caches", raid.FieldCaches.GuardsRangedArchetype);
        }
    }
}
