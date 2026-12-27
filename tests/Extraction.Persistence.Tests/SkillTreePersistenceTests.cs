using System;
using System.IO;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class SkillTreePersistenceTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx_skills_" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "content")));

        private JsonCampaignStore _open;

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            _open = new JsonCampaignStore(_dir);
            _open.LoadOrCreate(_catalog);
            return _open;
        }

        public void Dispose()
        {
            _open?.Dispose();
            try
            {
                if (Directory.Exists(_dir))
                    Directory.Delete(_dir, true);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }

        [Fact]
        public void UnlockedSkillsRoundTripAndAllowAuxiliaryTankFuelCapacity320()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Hideout.PerkRanks["engineer"] = 3;
                p.Hideout.UnlockedSkills.AddRange(new[] { "eng_fuel_efficiency", "eng_reserve_tank", "eng_hardened_grid", "eng_auxiliary_tank", "combat_scream" });
                p.Hideout.GeneratorFuelUnits = 320;
                p.Hideout.GeneratorOn = true;
                return p;
            }, store.Current.CampaignRevision);

            var reopened = Open();
            Assert.False(reopened.RecoveredFromBackup);
            Assert.Equal(320, reopened.Current.Hideout.GeneratorFuelUnits);
            Assert.Contains("combat_scream", reopened.Current.Hideout.UnlockedSkills);
            Assert.Contains("eng_auxiliary_tank", reopened.Current.Hideout.UnlockedSkills);
        }

        [Fact]
        public void Fuel321WithAuxiliaryTankIsRejected()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Hideout.PerkRanks["engineer"] = 3;
                p.Hideout.UnlockedSkills.Add("eng_auxiliary_tank");
                p.Hideout.GeneratorFuelUnits = 320;
                return p;
            }, store.Current.CampaignRevision);
            store.ApplyProfileMutation(p =>
            {
                p.Credits += 10;
                return p;
            }, store.Current.CampaignRevision);

            var path = Path.Combine(_dir, "campaign.json");
            var json = JObject.Parse(File.ReadAllText(path));
            json["Hideout"]["GeneratorFuelUnits"] = 321;
            File.WriteAllText(path, json.ToString());

            var reopened = Open();
            Assert.True(reopened.RecoveredFromBackup);
        }

        [Theory]
        [InlineData("[\"unknown_skill\"]")]
        [InlineData("[\"combat_scream\",\"COMBAT_SCREAM\"]")]
        [InlineData("[\"\"]")]
        [InlineData("\"combat_scream\"")]
        public void CorruptUnlockedSkillsAreRejected(string rawValue)
        {
            var store = Open();
            store.ApplyProfileMutation(p => { p.Credits += 1; return p; }, store.Current.CampaignRevision);
            store.ApplyProfileMutation(p => { p.Credits += 1; return p; }, store.Current.CampaignRevision);

            var path = Path.Combine(_dir, "campaign.json");
            var json = JObject.Parse(File.ReadAllText(path));
            json["Hideout"]["UnlockedSkills"] = JToken.Parse(rawValue);
            File.WriteAllText(path, json.ToString());

            var reopened = Open();
            Assert.True(reopened.RecoveredFromBackup);
        }

        [Fact]
        public void LegacySaveWithoutUnlockedSkillsLoadsCleanly()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Hideout.PerkRanks["survivor"] = 2;
                p.Hideout.PerkRanks["engineer"] = 2;
                p.Hideout.GeneratorFuelUnits = 230;
                return p;
            }, store.Current.CampaignRevision);

            var path = Path.Combine(_dir, "campaign.json");
            var json = JObject.Parse(File.ReadAllText(path));
            ((JObject)json["Hideout"]).Remove("UnlockedSkills");
            File.WriteAllText(path, json.ToString());

            var reopened = Open();
            Assert.False(reopened.RecoveredFromBackup);
            Assert.Equal(230, reopened.Current.Hideout.GeneratorFuelUnits);
            var mods = new OvenPerkService().ResolveModifiers(reopened.Current);
            Assert.Equal(10f, mods.BonusMaxStamina);
            Assert.Equal(1.15f, mods.StaminaRegenMultiplier, 3);
            Assert.Equal(30, mods.BonusGeneratorCapacity);
        }
    }
}
