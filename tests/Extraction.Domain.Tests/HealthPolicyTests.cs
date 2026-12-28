using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class HealthPolicyTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Theory]
        [InlineData(RunOutcomeKind.Extracted, 0.35f, 0.35f)]
        [InlineData(RunOutcomeKind.Extracted, 0.01f, HealthPolicy.Least)]
        [InlineData(RunOutcomeKind.Extracted, null, 0.8f)]
        [InlineData(RunOutcomeKind.KilledInAction, null, HealthPolicy.AfterLoss)]
        [InlineData(RunOutcomeKind.Abandoned, 1f, HealthPolicy.AfterLoss)]
        [InlineData(RunOutcomeKind.Refunded, 0.35f, 0.8f)]
        public void ARaidBringsHomeTheHealthItEndedWith(RunOutcomeKind outcome, float? captured, float expected)
        {
            var home = Make.NewCampaign(0);
            home.Hideout.HealthShare = 0.8f;
            var profile = Make.WithRun(home, outcome, new LoadoutSnapshot());
            profile.ActiveRun.CapturedFacts = new CapturedRaidFacts { Health = captured };
            var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out _);
            Assert.Equal(expected, after.Hideout.HealthShare);
            Assert.Equal(0.8f, home.Hideout.HealthShare);
        }

        [Theory]
        [InlineData(SiegeOutcomeKind.Victory, 0.35f, 0.35f)]
        [InlineData(SiegeOutcomeKind.Victory, null, 0.8f)]
        [InlineData(SiegeOutcomeKind.Defeat, null, HealthPolicy.AfterLoss)]
        [InlineData(SiegeOutcomeKind.Refunded, 0.35f, 0.8f)]
        public void ASiegeLeavesTheHealthItEndedWith(SiegeOutcomeKind outcome, float? captured, float expected)
        {
            var profile = Make.NewCampaign(0);
            profile.Hideout.HealthShare = 0.8f;
            profile.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = "siege", Kind = SiegeKind.ScavengerRaid, Status = SiegeLedgerStatus.OutcomeCaptured, CapturedOutcome = outcome,
                CapturedSurvivors = new LoadoutSnapshot(), CapturedHealth = captured
            };
            Assert.Equal(expected, SiegeSettlementCalculator.Settle(profile, "siege", _catalog, out _).Hideout.HealthShare);
        }

        [Fact]
        public void CampaignsFromBeforeStartInFullHealthAndBrokenValuesAreBounded()
        {
            Assert.Equal(1f, JsonConvert.DeserializeObject<HideoutState>("{}").HealthShare);
            var profile = Make.NewCampaign(0);
            foreach (var (share, expected) in new[] { (0.4f, 0.4f), (0f, HealthPolicy.Least), (7f, 1f), (float.NaN, 1f) })
            {
                profile.Hideout.HealthShare = share;
                Assert.Equal(expected, HealthPolicy.Of(profile));
            }
            Assert.Equal(1f, HealthPolicy.Of(null));
        }
    }
}
