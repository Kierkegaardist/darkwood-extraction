using System;
using System.IO;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class HideoutBuildPersistenceTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-build-" + Guid.NewGuid().ToString("N"));
        private JsonCampaignStore _open;

        private string Main => Path.Combine(_dir, "campaign.json");

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        [Fact]
        public void BuiltFurnitureSurvivesSavingAndLoading()
        {
            Open().ApplyProfileMutation(p => { p.Hideout.BuiltFurniture.Add(Crate()); return p; }, 1);
            var text = JsonConvert.SerializeObject(_open.Current.Hideout.BuiltFurniture);
            Assert.Equal(text, JsonConvert.SerializeObject(Open().Current.Hideout.BuiltFurniture));
            Assert.Single(_open.Current.Hideout.BuiltFurniture);
            Assert.False(_open.RecoveredFromBackup);
        }

        [Fact]
        public void PlayerBedIdSurvivesSavingAndLoading()
        {
            Open().ApplyProfileMutation(p =>
            {
                p.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed_mattress/1", TypeId = "bed_mattress", Number = 1, WorldX = 100f, WorldZ = 100f });
                p.Hideout.PlayerBedId = "built/bed_mattress/1";
                return p;
            }, 1);
            Assert.Equal("built/bed_mattress/1", Open().Current.Hideout.PlayerBedId);
            Assert.False(_open.RecoveredFromBackup);
        }

        [Fact]
        public void MerchantSpotSurvivesSavingAndLoadingAndRejectsInvalidValues()
        {
            Open().ApplyProfileMutation(p =>
            {
                p.Hideout.MerchantSpot = new HomeStation { X = 350f, Z = 720f, Yaw = 135f };
                return p;
            }, 1);
            var loaded = Open().Current.Hideout.MerchantSpot;
            Assert.NotNull(loaded);
            Assert.Equal((350f, 720f, 135f), (loaded.X, loaded.Z, loaded.Yaw));
            Assert.False(_open.RecoveredFromBackup);

            Assert.Throws<InvalidOperationException>(() => _open.ApplyProfileMutation(p =>
            {
                p.Hideout.MerchantSpot = new HomeStation { X = float.NaN, Z = 0f, Yaw = 0f };
                return p;
            }, _open.Current.CampaignRevision));
        }

        [Fact]
        public void BossKillsSurviveSavingAndStayUnknownInOldCampaigns()
        {
            Assert.Null(Open().Current.Hideout.BossKills);
            _open.ApplyProfileMutation(p => { HideoutTrophyPolicy.RecordExtraction(p, "swamp", new CapturedRaidFacts { HvtDefeated = true }); return p; }, _open.Current.CampaignRevision);
            Assert.Equal(1, HideoutTrophyPolicy.Kills(Open().Current)["SWAMP"]);
            Assert.False(_open.RecoveredFromBackup);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ACampaignFromBeforeBuildModeLoadsAndCanBuild(bool asNull)
        {
            Open().ApplyProfileMutation(p => { p.Credits = 777; return p; }, 1);
            _open.Dispose();
            _open = null;
            var json = JObject.Parse(File.ReadAllText(Main));
            if (asNull)
                json["Hideout"]["BuiltFurniture"] = JValue.CreateNull();
            else
                ((JObject)json["Hideout"]).Remove("BuiltFurniture");
            File.WriteAllText(Main, json.ToString());

            Assert.Equal(777, Open().Current.Credits);
            Assert.False(_open.RecoveredFromBackup);
            _open.ApplyProfileMutation(p => { p.Hideout.BuiltFurniture.Add(Crate()); return p; }, _open.Current.CampaignRevision);
            Assert.Single(Open().Current.Hideout.BuiltFurniture);
        }

        [Theory]
        [InlineData("id")]
        [InlineData("foreign id")]
        [InlineData("type")]
        [InlineData("twice")]
        [InlineData("position")]
        [InlineData("health")]
        public void DamagedEntriesAreNeverWritten(string damage)
        {
            Open();
            var bytes = File.Exists(Main) ? File.ReadAllBytes(Main) : null;
            Assert.Throws<InvalidOperationException>(() => _open.ApplyProfileMutation(p =>
            {
                var crate = Crate();
                p.Hideout.BuiltFurniture.Add(crate);
                switch (damage)
                {
                    case "id": crate.FurnitureId = ""; break;
                    case "foreign id": crate.FurnitureId = "shelf_1"; break;
                    case "type": crate.TypeId = " "; break;
                    case "twice": p.Hideout.BuiltFurniture.Add(Crate()); break;
                    case "position": crate.WorldX = float.NaN; break;
                    case "health": crate.Health = -1; break;
                }
                return p;
            }, _open.Current.CampaignRevision));
            Assert.Equal(bytes, File.Exists(Main) ? File.ReadAllBytes(Main) : null);
        }

        [Fact]
        public void ARecordWithoutHealthLoads()
        {
            Open().ApplyProfileMutation(p => { p.Hideout.BuiltFurniture.Add(Crate()); return p; }, 1);
            _open.Dispose();
            _open = null;
            var json = JObject.Parse(File.ReadAllText(Main));
            ((JObject)json["Hideout"]["BuiltFurniture"][0]).Remove("Health");
            File.WriteAllText(Main, json.ToString());
            Assert.Equal(0, Assert.Single(Open().Current.Hideout.BuiltFurniture).Health);
            Assert.False(_open.RecoveredFromBackup);
        }

        private static HideoutBuiltFurnitureRecord Crate()
        {
            return new HideoutBuiltFurnitureRecord { FurnitureId = "built/crate_wood/1", TypeId = "crate_wood", Number = 1, WorldX = 400f, WorldZ = 100f, RotationY = 90f };
        }

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            _open = new JsonCampaignStore(_dir);
            _open.LoadOrCreate(ContentCatalogLoader.LoadFromDirectory(FindContent()));
            return _open;
        }

        private static string FindContent()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DarkwoodExtraction.sln")))
                    return Path.Combine(dir.FullName, "content");
            }
            throw new DirectoryNotFoundException("Repository root not found above " + AppContext.BaseDirectory);
        }
    }
}
