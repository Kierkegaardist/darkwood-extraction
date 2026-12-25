using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public static class RaidStateMachine
    {
        private static readonly Dictionary<SessionPhase, SessionPhase[]> Transitions = new Dictionary<SessionPhase, SessionPhase[]>
        {
            // RaidSummary: showing the report of a raid that was interrupted by a crash.
            [SessionPhase.MainMenu] = new[] { SessionPhase.LoadingHideout, SessionPhase.RaidSummary },
            [SessionPhase.LoadingHideout] = new[] { SessionPhase.Hideout, SessionPhase.MainMenu },
            [SessionPhase.Hideout] = new[] { SessionPhase.PreparingDeployment, SessionPhase.LoadingHideout, SessionPhase.MainMenu },
            // The backward edges are refunds after a failed deployment.
            [SessionPhase.PreparingDeployment] = new[] { SessionPhase.GeneratingRaid, SessionPhase.SettlingRaid, SessionPhase.Hideout, SessionPhase.LoadingHideout },
            // SettlingRaid: generation failed and the deployment is being refunded.
            [SessionPhase.GeneratingRaid] = new[] { SessionPhase.InRaid, SessionPhase.SettlingRaid, SessionPhase.LoadingHideout, SessionPhase.MainMenu },
            // A raid can only end through settlement.
            [SessionPhase.InRaid] = new[] { SessionPhase.SettlingRaid },
            [SessionPhase.SettlingRaid] = new[] { SessionPhase.RaidSummary },
            [SessionPhase.RaidSummary] = new[] { SessionPhase.LoadingHideout, SessionPhase.MainMenu }
        };

        public static bool CanTransition(SessionPhase from, SessionPhase to)
        {
            return Transitions.TryGetValue(from, out var targets) && System.Array.IndexOf(targets, to) >= 0;
        }

        public static SessionPhase Transition(SessionPhase from, SessionPhase to)
        {
            if (!CanTransition(from, to))
                throw new InvalidRunTransitionException($"Session cannot go from {from} to {to}.");
            return to;
        }

        /// <summary>
        /// Resolves the outcome when events race. An outcome that is already captured is final; otherwise a dying
        /// player cannot extract, even if the extraction timer completes on the same frame.
        /// </summary>
        public static RunOutcomeKind ResolveOutcome(RunOutcomeKind alreadyCaptured, PlayerPhase player, ExtractionPhase extraction, bool abandonRequested = false)
        {
            if (alreadyCaptured != RunOutcomeKind.None)
                return alreadyCaptured;
            if (player != PlayerPhase.Alive)
                return RunOutcomeKind.KilledInAction;
            if (extraction == ExtractionPhase.Completed)
                return RunOutcomeKind.Extracted;
            return abandonRequested ? RunOutcomeKind.Abandoned : RunOutcomeKind.None;
        }

        public static bool CanCaptureOutcome(RunLedgerStatus status, RunOutcomeKind outcome)
        {
            switch (status)
            {
                case RunLedgerStatus.Prepared:
                    return outcome == RunOutcomeKind.Refunded;
                case RunLedgerStatus.Active:
                    // Refunded: deployment can still fail after activation, while the loadout is being applied.
                    return outcome == RunOutcomeKind.Refunded
                        || outcome == RunOutcomeKind.Extracted
                        || outcome == RunOutcomeKind.KilledInAction
                        || outcome == RunOutcomeKind.Abandoned;
                default:
                    return false;
            }
        }
    }
}
