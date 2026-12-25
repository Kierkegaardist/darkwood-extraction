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
    }
}
