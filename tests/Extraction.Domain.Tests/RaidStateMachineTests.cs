using System;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class RaidStateMachineTests
    {
        [Fact]
        public void FullRaidLoopIsAllowed()
        {
            var phase = SessionPhase.MainMenu;
            foreach (var next in new[]
            {
                SessionPhase.LoadingHideout, SessionPhase.Hideout, SessionPhase.PreparingDeployment, SessionPhase.GeneratingRaid,
                SessionPhase.InRaid, SessionPhase.SettlingRaid, SessionPhase.RaidSummary, SessionPhase.LoadingHideout
            })
                phase = RaidStateMachine.Transition(phase, next);
            Assert.Equal(SessionPhase.LoadingHideout, phase);
        }

        [Fact]
        public void ARaidCanOnlyEndThroughSettlement()
        {
            var exits = Enum.GetValues(typeof(SessionPhase)).Cast<SessionPhase>().Where(p => RaidStateMachine.CanTransition(SessionPhase.InRaid, p));
            Assert.Equal(new[] { SessionPhase.SettlingRaid }, exits);
        }

        [Fact]
        public void AFailedDeploymentIsRefundedThroughSettlement()
        {
            var phase = RaidStateMachine.Transition(SessionPhase.GeneratingRaid, SessionPhase.SettlingRaid);
            Assert.Equal(SessionPhase.RaidSummary, RaidStateMachine.Transition(phase, SessionPhase.RaidSummary));
        }

        [Theory]
        [InlineData(SessionPhase.Hideout, SessionPhase.InRaid)]
        [InlineData(SessionPhase.Hideout, SessionPhase.Hideout)]
        [InlineData(SessionPhase.SettlingRaid, SessionPhase.InRaid)]
        [InlineData(SessionPhase.RaidSummary, SessionPhase.SettlingRaid)]
        public void InvalidTransitionsThrow(SessionPhase from, SessionPhase to)
        {
            Assert.Throws<InvalidRunTransitionException>(() => RaidStateMachine.Transition(from, to));
        }

        [Theory]
        [InlineData(PlayerPhase.Dying)]
        [InlineData(PlayerPhase.Dead)]
        public void DeathBeatsAnExtractionFinishingAtTheSameTime(PlayerPhase player)
        {
            Assert.Equal(RunOutcomeKind.KilledInAction,
                RaidStateMachine.ResolveOutcome(RunOutcomeKind.None, player, ExtractionPhase.Completed, abandonRequested: true));
        }

        [Fact]
        public void ACapturedExtractionIsNotUndoneByALaterDeath()
        {
            Assert.Equal(RunOutcomeKind.Extracted,
                RaidStateMachine.ResolveOutcome(RunOutcomeKind.Extracted, PlayerPhase.Dead, ExtractionPhase.Completed));
        }

        [Fact]
        public void LivingPlayersExtractAbandonOrContinue()
        {
            Assert.Equal(RunOutcomeKind.Extracted, RaidStateMachine.ResolveOutcome(RunOutcomeKind.None, PlayerPhase.Alive, ExtractionPhase.Completed, true));
            Assert.Equal(RunOutcomeKind.Abandoned, RaidStateMachine.ResolveOutcome(RunOutcomeKind.None, PlayerPhase.Alive, ExtractionPhase.Signalling, true));
            Assert.Equal(RunOutcomeKind.None, RaidStateMachine.ResolveOutcome(RunOutcomeKind.None, PlayerPhase.Alive, ExtractionPhase.Signalling));
        }

        [Fact]
        public void OutcomesDependOnTheLedgerStatus()
        {
            Assert.True(RaidStateMachine.CanCaptureOutcome(RunLedgerStatus.Prepared, RunOutcomeKind.Refunded));
            Assert.False(RaidStateMachine.CanCaptureOutcome(RunLedgerStatus.Prepared, RunOutcomeKind.Extracted));
            Assert.False(RaidStateMachine.CanCaptureOutcome(RunLedgerStatus.Active, RunOutcomeKind.Refunded));
            Assert.True(RaidStateMachine.CanCaptureOutcome(RunLedgerStatus.Active, RunOutcomeKind.KilledInAction));
            Assert.True(RaidStateMachine.CanCaptureOutcome(RunLedgerStatus.Active, RunOutcomeKind.Abandoned));
            Assert.False(RaidStateMachine.CanCaptureOutcome(RunLedgerStatus.OutcomeCaptured, RunOutcomeKind.Refunded));
            Assert.True(RaidStateMachine.CanCaptureOutcome(RunLedgerStatus.Active, RunOutcomeKind.Extracted));
            Assert.False(RaidStateMachine.CanCaptureOutcome(RunLedgerStatus.OutcomeCaptured, RunOutcomeKind.KilledInAction));
            Assert.False(RaidStateMachine.CanCaptureOutcome(RunLedgerStatus.Active, RunOutcomeKind.None));
        }

        // ---- sieges ----

        [Fact]
        public void TheSiegePhasesHaveExactlyTheseExits()
        {
            Assert.Equal(new[] { SessionPhase.Hideout, SessionPhase.InSiege, SessionPhase.SettlingSiege }, Exits(SessionPhase.PreparingSiege));
            Assert.Equal(new[] { SessionPhase.SettlingSiege }, Exits(SessionPhase.InSiege));
            Assert.Equal(new[] { SessionPhase.SiegeSummary }, Exits(SessionPhase.SettlingSiege));
            Assert.Equal(new[] { SessionPhase.MainMenu, SessionPhase.LoadingHideout }.OrderBy(p => p), Exits(SessionPhase.SiegeSummary));
            var all = Enum.GetValues(typeof(SessionPhase)).Cast<SessionPhase>().ToList();
            Assert.Equal(new[] { SessionPhase.Hideout }, all.Where(p => RaidStateMachine.CanTransition(p, SessionPhase.PreparingSiege)));
            // From the main menu: a siege that was interrupted by a crash.
            Assert.Equal(new[] { SessionPhase.MainMenu, SessionPhase.SettlingSiege }.OrderBy(p => p),
                all.Where(p => RaidStateMachine.CanTransition(p, SessionPhase.SiegeSummary)).OrderBy(p => p));

            SessionPhase[] Exits(SessionPhase from) => Enum.GetValues(typeof(SessionPhase)).Cast<SessionPhase>()
                .Where(p => RaidStateMachine.CanTransition(from, p)).OrderBy(p => p).ToArray();
        }

        [Theory]
        [InlineData(SiegeOutcomeKind.None, PlayerPhase.Alive, false, false, SiegeOutcomeKind.None)]
        [InlineData(SiegeOutcomeKind.None, PlayerPhase.Alive, true, false, SiegeOutcomeKind.Victory)]
        [InlineData(SiegeOutcomeKind.None, PlayerPhase.Alive, true, true, SiegeOutcomeKind.Victory)]
        [InlineData(SiegeOutcomeKind.None, PlayerPhase.Alive, false, true, SiegeOutcomeKind.Defeat)]
        [InlineData(SiegeOutcomeKind.None, PlayerPhase.Dying, true, false, SiegeOutcomeKind.Defeat)]
        [InlineData(SiegeOutcomeKind.None, PlayerPhase.Dead, true, false, SiegeOutcomeKind.Defeat)]
        [InlineData(SiegeOutcomeKind.Victory, PlayerPhase.Dead, false, true, SiegeOutcomeKind.Victory)]
        [InlineData(SiegeOutcomeKind.Defeat, PlayerPhase.Alive, true, false, SiegeOutcomeKind.Defeat)]
        [InlineData(SiegeOutcomeKind.Refunded, PlayerPhase.Dead, true, true, SiegeOutcomeKind.Refunded)]
        public void SiegeOutcomeRacesHaveOneWinner(SiegeOutcomeKind captured, PlayerPhase player, bool victory, bool abandon, SiegeOutcomeKind expected)
        {
            Assert.Equal(expected, RaidStateMachine.ResolveSiegeOutcome(captured, player, victory, abandon));
        }

        [Fact]
        public void SiegeOutcomesDependOnTheLedgerStatus()
        {
            var allowed = from status in Enum.GetValues(typeof(SiegeLedgerStatus)).Cast<SiegeLedgerStatus>()
                          from outcome in Enum.GetValues(typeof(SiegeOutcomeKind)).Cast<SiegeOutcomeKind>()
                          where RaidStateMachine.CanCaptureSiegeOutcome(status, outcome)
                          select (status, outcome);
            Assert.Equal(new[]
            {
                (SiegeLedgerStatus.Prepared, SiegeOutcomeKind.Refunded),
                (SiegeLedgerStatus.Active, SiegeOutcomeKind.Victory),
                (SiegeLedgerStatus.Active, SiegeOutcomeKind.Defeat)
            }, allowed);
        }

        [Fact]
        public void ASiegeRunsFromAnnouncementToSettlement()
        {
            var catalog = Content.Load();
            var profile = Make.NewCampaign(100);
            profile.Hideout.Heat = 100;
            profile.Hideout.PendingSiege = new PendingSiegeRecord { Kind = SiegeKind.NightfallSwarm, ThreatTier = 1 };
            InventoryOperations.SetSlot(profile.HomeInventory.PlayerInventory, 0, Make.Item("axe"));
            var store = new MemoryStore(profile);
            Assert.Throws<InvalidRunTransitionException>(() => store.PrepareDeployment(profile.HomeInventory, "silent_forest", 1, 1));

            var id = store.PrepareSiege(profile.HomeInventory, 1).ActiveSiege.SiegeId;
            store.CommitSiegeActive(id, 2);
            store.CheckpointSiege(id, null, null, 0, 10f, 1, 3);
            store.CaptureSiegeOutcome(new SiegeOutcomeCapture
            {
                SiegeId = id, Outcome = SiegeOutcomeKind.Victory, SurvivingLoadout = store.Current.ActiveSiege.DeployedLoadout.Clone(), EnemiesDefeated = 4
            }, 4);
            store.CommitSiegeSettlement(id, catalog, 5, out var report);
            store.CommitSiegeSettlement(id, catalog, 0, out var again);
            Assert.Equal((220, 1, 0, 6L), (store.Current.Credits, store.Current.Standing, store.Current.Hideout.Heat, store.Current.CampaignRevision));
            Assert.Equal((4, 120, 120), (report.EnemiesDefeated, report.CreditsDelta, again.CreditsDelta));
            Assert.Equal("axe", InventoryOperations.EnumerateItems(store.Current.HomeInventory.PlayerInventory).Single().TypeId);
        }
    }
}
