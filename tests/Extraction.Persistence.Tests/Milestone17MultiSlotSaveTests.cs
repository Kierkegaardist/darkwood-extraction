using System;
using System.IO;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class Milestone17MultiSlotSaveTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "dwx-slots-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());
        private SlotCampaignStore _open;

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        [Fact]
        public void SlotDirectoriesAreIsolatedAndSlot1UsesLegacyCampaignFolder()
        {
            var store = Open();
            Assert.Equal(Path.Combine(_root, "Campaign"), store.GetSlotDirectory(1));
            for (var id = 2; id <= SlotCampaignStore.SlotCount; id++)
                Assert.Equal(Path.Combine(_root, "Campaign_Slot" + id), store.GetSlotDirectory(id));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.GetSlotDirectory(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.GetSlotDirectory(6));
        }

        [Fact]
        public void CampaignsAndServicesSwitchIndependentlyAcrossSlots()
        {
            var store = Open();
            var trade = new TradeServiceCore(store, _catalog);

            store.SelectSlot(1);
            store.LoadOrCreate(_catalog);
            store.ApplyProfileMutation(p => { p.Credits = 999; p.TotalExtractions = 3; return p; }, store.Current.CampaignRevision);
            Assert.Equal(999, store.Current.Credits);

            store.SelectSlot(2);
            store.LoadOrCreate(_catalog);
            Assert.Equal(_catalog.Balance.StarterCredits, store.Current.Credits);
            Assert.Equal(0, store.Current.TotalExtractions);
            // Services holding ICampaignStore see slot 2 immediately.
            store.ApplyProfileMutation(p => { p.Credits = 250; return p; }, store.Current.CampaignRevision);
            var res = trade.BuyOffer("bandages", 1);
            Assert.True(res.Success, res.Message);
            var left = res.NewCredits;
            Assert.InRange(left, 250 - 54, 202);

            // Push slot 2 timestamp forward on disk (JsonCampaignStore stamps UpdatedUtc on write).
            var slot2Main = Path.Combine(store.GetSlotDirectory(2), "campaign.json");
            var slot2Json = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(slot2Main));
            slot2Json["UpdatedUtc"] = DateTime.UtcNow.AddMinutes(5).ToString("o");
            File.WriteAllText(slot2Main, slot2Json.ToString());

            var slots = store.ListSlots(_catalog);
            Assert.Equal(5, slots.Length);
            Assert.True(slots[0].Exists);
            Assert.Equal((999, 3), (slots[0].Credits, slots[0].TotalExtractions));
            Assert.True(slots[1].Exists);
            Assert.Equal(left, slots[1].Credits);
            Assert.False(slots[2].Exists);
            Assert.False(slots[3].Exists);
            Assert.False(slots[4].Exists);
            Assert.Equal(2, store.FindMostRecentActiveSlot());

            store.SelectSlot(1);
            store.LoadOrCreate(_catalog);
            Assert.Equal(999, store.Current.Credits);
        }

        [Fact]
        public void DeleteSlotReleasesActiveLockAndRecreatesCleanStarterSave()
        {
            var store = Open();
            store.SelectSlot(1);
            store.LoadOrCreate(_catalog);
            store.ApplyProfileMutation(p => { p.Credits = 1234; p.TotalExtractions = 4; return p; }, store.Current.CampaignRevision);

            // Deleting active slot succeeds without lock violation.
            Assert.True(store.DeleteSlot(1, out var error), error);
            Assert.False(store.GetSlotSummary(1).Exists);
            Assert.Equal(0, store.FindMostRecentActiveSlot());

            // Recreating slot 1 yields a clean starter campaign.
            var fresh = store.LoadOrCreate(_catalog);
            Assert.Equal(_catalog.Balance.StarterCredits, fresh.Credits);
            Assert.Equal(0, fresh.TotalExtractions);
            Assert.Equal(1L, fresh.CampaignRevision);
        }

        [Fact]
        public void UnloadActiveSlotReleasesFileLock()
        {
            var store = Open();
            store.SelectSlot(3);
            store.LoadOrCreate(_catalog);
            store.UnloadActiveSlot();

            using (var second = new SlotCampaignStore(_root))
            {
                second.SelectSlot(3);
                var loaded = second.LoadOrCreate(_catalog);
                Assert.Equal(_catalog.Balance.StarterCredits, loaded.Credits);
            }
        }

        [Fact]
        public void CorruptSlotIsReportedWithoutCrashingList()
        {
            var store = Open();
            var dir = store.GetSlotDirectory(4);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "campaign.json"), "{broken");

            var summary = store.GetSlotSummary(4);
            Assert.True(summary.Exists);
            Assert.True(summary.IsCorrupt);
            Assert.Equal(0, store.FindMostRecentActiveSlot());
        }

        private SlotCampaignStore Open()
        {
            _open?.Dispose();
            _open = new SlotCampaignStore(_root);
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
