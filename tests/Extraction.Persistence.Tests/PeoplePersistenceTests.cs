using System;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class PeoplePersistenceTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-people-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());
        private JsonCampaignStore _open;

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        [Fact]
        public void PeopleAppearWithTheFirstDeploymentAndTheDeadStayDeadAfterLoading()
        {
            Assert.Null(Open().Current.Population);
            var run = _open.PrepareDeployment(_open.Current.HomeInventory, "dry_meadow", 1, _open.Current.CampaignRevision).ActiveRun.RunId;
            var before = _open.Current.Population;
            Assert.Equal(4 * PeopleRoster.FactionSize + PeopleRoster.OutsiderCount, before.People.Count);
            var victim = before.People[0];
            var enemy = before.People[1];

            _open.CommitRaidActive(run, _open.Current.CampaignRevision);
            var facts = new CapturedRaidFacts();
            facts.People.Add(new PersonFate { PersonId = victim.Id, Dead = true });
            facts.People.Add(new PersonFate { PersonId = enemy.Id, HitByPlayer = true });
            _open.CaptureOutcome(new RunOutcomeCapture { RunId = run, Outcome = RunOutcomeKind.KilledInAction, Facts = facts }, _open.Current.CampaignRevision);
            // As after a crash between the two writes.
            Open().CommitSettlement(run, _catalog, _open.Current.CampaignRevision, out var report);
            Assert.NotEmpty(report.PeopleUpdates);

            var saved = JsonConvert.SerializeObject(_open.Current.Population);
            Assert.Equal(saved, JsonConvert.SerializeObject(Open().Current.Population));
            Assert.DoesNotContain(_open.Current.Population.People, p => p.Id == victim.Id);
            Assert.Equal(PeopleRoster.GrudgeRaids, _open.Current.Population.People.Single(p => p.Id == enemy.Id).GrudgeFor);
            Assert.False(_open.RecoveredFromBackup);
        }

        [Fact]
        public void HealthComesHomeFromARaidAndSurvivesLoading()
        {
            Assert.Equal(1f, Open().Current.Hideout.HealthShare);
            var run = _open.PrepareDeployment(_open.Current.HomeInventory, "dry_meadow", 1, _open.Current.CampaignRevision).ActiveRun.RunId;
            _open.CommitRaidActive(run, _open.Current.CampaignRevision);
            _open.CaptureOutcome(new RunOutcomeCapture { RunId = run, Outcome = RunOutcomeKind.Extracted, SurvivingInventory = _open.Current.ActiveRun.DeployedLoadout.Clone(), Facts = new CapturedRaidFacts { Health = 0.35f } }, _open.Current.CampaignRevision);
            Open().CommitSettlement(run, _catalog, _open.Current.CampaignRevision, out _);
            Assert.Equal(0.35f, Open().Current.Hideout.HealthShare);
        }

        [Fact]
        public void TheWarStartsWithTheFirstDeploymentAndMovesOncePerRaid()
        {
            Assert.Null(Open().Current.War);
            var run = _open.PrepareDeployment(_open.Current.HomeInventory, "dry_meadow", 1, _open.Current.CampaignRevision).ActiveRun.RunId;
            Assert.Equal(24, _open.Current.War.Areas.Count);
            var before = JsonConvert.SerializeObject(_open.Current.War.Areas);

            _open.CommitRaidActive(run, _open.Current.CampaignRevision);
            var facts = new CapturedRaidFacts();
            facts.AreaLosses[WarPolicy.LossKey("med_wolfman_camp_01", "wolfman")] = 2;
            _open.CaptureOutcome(new RunOutcomeCapture { RunId = run, Outcome = RunOutcomeKind.KilledInAction, Facts = facts }, _open.Current.CampaignRevision);
            // As after a crash between the two writes.
            Open().CommitSettlement(run, _catalog, _open.Current.CampaignRevision, out _);

            Assert.NotEqual(before, JsonConvert.SerializeObject(_open.Current.War.Areas));
            var saved = JsonConvert.SerializeObject(_open.Current.War);
            Assert.Equal(saved, JsonConvert.SerializeObject(Open().Current.War));
        }

        [Fact]
        public void TheTeamAndItsGearAreSaved()
        {
            Open().ApplyProfileMutation(profile =>
            {
                PeopleRoster.EnsureInitialized(profile);
                var man = profile.Population.People.First(p => p.FactionId == string.Empty);
                man.FactionId = TeamPolicy.TeamId;
                man.JoinedNumber = 1;
                man.InSquad = true;
                man.Rounds = 7;
                man.Melee = new SerializedItem { TypeId = "axe", Amount = 1, Durability = 50f };
                man.Fire = FireRule.Hold;
                man.GunTargets = GunTargets.Gunmen;
                man.LastResort = false;
                man.Station = new HomeStation { X = 12.5f, Z = -40f, Yaw = 270f };
                man.BedId = "built/bed_cot/3";
                man.Weapon = new SerializedItem { TypeId = "weapon_shotgun_02_pumpAction", Amount = 1, Durability = 50f };
                return profile;
            }, _open.Current.CampaignRevision);
            var saved = JsonConvert.SerializeObject(_open.Current.Population);
            Assert.Equal(saved, JsonConvert.SerializeObject(Open().Current.Population));
            var loaded = Assert.Single(TeamPolicy.Squad(_open.Current));
            Assert.Equal(("weapon_shotgun_02_pumpAction", 7), (loaded.Weapon.TypeId, loaded.Rounds));
            Assert.Equal(("axe", FireRule.Hold, GunTargets.Gunmen, false), (loaded.Melee.TypeId, loaded.Fire, loaded.GunTargets, loaded.LastResort));
            Assert.Equal((12.5f, -40f, 270f, "built/bed_cot/3"), (loaded.Station.X, loaded.Station.Z, loaded.Station.Yaw, loaded.BedId));
            Assert.False(_open.RecoveredFromBackup);
        }

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            _open = new JsonCampaignStore(_dir);
            _open.LoadOrCreate(_catalog);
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
