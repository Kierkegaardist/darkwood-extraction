using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Shared evaluation for campaign flags, sector gating, and raid objective progress.</summary>
    public static class ContractProgressEvaluator
    {
        public static bool IsFlagUnlocked(CampaignProfile profile, string flag)
        {
            if (profile?.UnlockedFlags == null || string.IsNullOrEmpty(flag))
                return false;
            return profile.UnlockedFlags.Any(f => string.Equals(f, flag, StringComparison.Ordinal));
        }

        public static bool AreRequiredFlagsMet(CampaignProfile profile, IReadOnlyList<string> requiredFlags)
        {
            if (requiredFlags == null || requiredFlags.Count == 0)
                return true;
            foreach (var flag in requiredFlags)
            {
                if (!string.IsNullOrEmpty(flag) && !IsFlagUnlocked(profile, flag))
                    return false;
            }
            return true;
        }

        /// <summary>Changes the given profile. A flag it already has is not added again.</summary>
        public static void GrantFlag(CampaignProfile profile, string flag)
        {
            if (string.IsNullOrEmpty(flag))
                return;
            profile.UnlockedFlags = (profile.UnlockedFlags ?? new List<string>()).Concat(new[] { flag })
                .Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(f => f, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Computes how much progress a raid adds to a contract objective. Enforces <see cref="ContractDefinition.SectorId"/>
        /// on every raid objective (including kills, HVT, transmission, and vaults).
        /// </summary>
        public static int ComputeRaidProgressDelta(ContractDefinition definition, CapturedRaidFacts facts, RunOutcomeKind outcome)
        {
            if (definition == null || facts == null || outcome == RunOutcomeKind.Refunded)
                return 0;
            if (outcome != RunOutcomeKind.Extracted && !definition.PersistProgressOnDeath)
                return 0;
            if (!string.IsNullOrEmpty(definition.SectorId)
                && !string.Equals(definition.SectorId, facts.SectorId, StringComparison.OrdinalIgnoreCase))
                return 0;

            switch (definition.Kind)
            {
                case ContractObjectiveKind.ExtractSector:
                    return outcome == RunOutcomeKind.Extracted ? 1 : 0;
                case ContractObjectiveKind.ExtractNightfall:
                    return outcome == RunOutcomeKind.Extracted && facts.NightfallReached ? 1 : 0;
                case ContractObjectiveKind.EliminateAny:
                    return Math.Max(0, facts.PlayerAttributedKills);
                case ContractObjectiveKind.EliminateScavs:
                    return Math.Max(0, facts.ScavKills);
                case ContractObjectiveKind.EliminateMutants:
                    return Math.Max(0, facts.MutantKills);
                case ContractObjectiveKind.EliminateHvt:
                    return facts.HvtDefeated ? 1 : 0;
                case ContractObjectiveKind.LootLastTransmission:
                    // The count is missing from older facts, and only a raid with two transmissions can exceed the flag.
                    return Math.Max(facts.LastTransmissionIntercepted ? 1 : 0, facts.TransmissionsLooted);
                case ContractObjectiveKind.OpenVault:
                    return Math.Max(0, facts.VaultsUnlocked);
                case ContractObjectiveKind.ExtractShortcut:
                    return outcome == RunOutcomeKind.Extracted
                        && (facts.ExtractionKind ?? string.Empty).IndexOf("shortcut", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0;
                case ContractObjectiveKind.LootFieldCache:
                    return Math.Max(0, facts.FieldCachesLooted);
                default:
                    return 0; // sieges are not raids: see EvaluateSiege
            }
        }

        private static bool CountsSiege(ContractObjectiveKind kind, bool poweredDefense)
        {
            return kind == ContractObjectiveKind.SurviveSiege || (kind == ContractObjectiveKind.SurviveSiegePowered && poweredDefense);
        }

        /// <summary>
        /// Advances the siege contracts on the board of the given profile, and returns one line for each that moved,
        /// worded as after a raid. Only a victory counts.
        /// </summary>
        public static List<string> EvaluateSiege(CampaignProfile profile, SiegeOutcomeKind outcome, bool poweredDefense, ContentCatalog catalog)
        {
            var updates = new List<string>();
            if (outcome != SiegeOutcomeKind.Victory || catalog == null || profile?.Contracts?.ActiveContracts == null)
                return updates;
            foreach (var entry in profile.Contracts.ActiveContracts)
            {
                var definition = catalog.FindContract(entry?.ContractId);
                if (definition == null || entry.Completed || entry.Claimed || !CountsSiege(definition.Kind, poweredDefense))
                    continue;

                var target = Math.Max(1, entry.Target > 0 ? entry.Target : definition.TargetCount);
                entry.Target = target;
                entry.Progress = (int)Math.Min(target, (long)Math.Max(0, entry.Progress) + 1);
                entry.Completed = entry.Progress >= target;
                updates.Add($"{definition.Title}: {entry.Progress}/{target}" + (entry.Completed ? " - COMPLETE" : string.Empty));
            }
            return updates;
        }

        // ---- questlines ----

        internal static IEnumerable<QuestlineDefinition> Questlines(ContentCatalog catalog)
        {
            return (catalog?.Questlines?.Questlines ?? new List<QuestlineDefinition>()).Where(q => !string.IsNullOrEmpty(q?.MerchantId));
        }

        internal static QuestlineDefinition FindQuestline(ContentCatalog catalog, string merchantId)
        {
            return Questlines(catalog).FirstOrDefault(q => string.Equals(q.MerchantId, merchantId, StringComparison.OrdinalIgnoreCase));
        }

        internal static IEnumerable<QuestlineStepDefinition> Steps(QuestlineDefinition line)
        {
            return (line?.Steps ?? new List<QuestlineStepDefinition>()).Where(s => !string.IsNullOrEmpty(s?.Contract?.ContractId));
        }

        internal static bool IsQuestStepOpen(CampaignProfile profile, ContractDefinition step)
        {
            return step.MinStanding <= (profile?.Standing ?? 0) && AreRequiredFlagsMet(profile, step.RequiredFlags);
        }

        /// <summary>
        /// The first step that has not been claimed, or null. The progress is a detached copy that always describes
        /// that step: progress saved for another one, which only changed content can cause, does not count.
        /// </summary>
        internal static QuestlineStepDefinition GetActiveQuestStep(CampaignProfile profile, QuestlineDefinition line, out MerchantQuestProgress progress)
        {
            progress = FindQuestProgress(profile, line?.MerchantId)?.Clone() ?? new MerchantQuestProgress { MerchantId = line?.MerchantId ?? string.Empty };
            var claimed = progress.CompletedStepIds;
            var step = Steps(line).FirstOrDefault(s => !claimed.Contains(s.Contract.ContractId, StringComparer.OrdinalIgnoreCase));
            var stepId = step?.Contract.ContractId ?? string.Empty;
            if (step == null || (progress.ActiveStepId.Length > 0 && !string.Equals(progress.ActiveStepId, stepId, StringComparison.OrdinalIgnoreCase)))
                progress.Progress = 0;
            progress.ActiveStepId = stepId;
            progress.Completed = step == null && line != null;
            return step;
        }

        /// <summary>Marks the step as claimed and starts the next one from zero. Changes the given profile.</summary>
        internal static void CompleteQuestStep(CampaignProfile profile, QuestlineDefinition line, string stepId)
        {
            var progress = EnsureQuestProgress(profile, line.MerchantId);
            progress.CompletedStepIds.Add(stepId);
            progress.Progress = 0;
            progress.ActiveStepId = GetActiveQuestStep(profile, line, out var next)?.Contract.ContractId ?? string.Empty;
            progress.Completed = next.Completed;
        }

        /// <summary>Advances the active step of every questline and returns one line for each that moved, worded like the contracts.</summary>
        internal static List<string> AdvanceQuestsAfterRaid(CampaignProfile profile, CapturedRaidFacts facts, RunOutcomeKind outcome, ContentCatalog catalog)
        {
            return AdvanceQuests(profile, catalog, contract => ComputeRaidProgressDelta(contract, facts, outcome));
        }

        /// <summary>As above, after a siege. Only a victory counts.</summary>
        internal static List<string> AdvanceQuestsAfterSiege(CampaignProfile profile, SiegeOutcomeKind outcome, bool poweredDefense, ContentCatalog catalog)
        {
            return AdvanceQuests(profile, catalog, contract => outcome == SiegeOutcomeKind.Victory && CountsSiege(contract.Kind, poweredDefense) ? 1 : 0);
        }

        /// <summary>What goes beyond the target is lost: the next step only starts once this one is claimed.</summary>
        private static List<string> AdvanceQuests(CampaignProfile profile, ContentCatalog catalog, Func<ContractDefinition, int> gainFor)
        {
            var updates = new List<string>();
            foreach (var line in Questlines(catalog))
            {
                var contract = GetActiveQuestStep(profile, line, out var current)?.Contract;
                if (contract == null || !IsQuestStepOpen(profile, contract))
                    continue;
                var target = Math.Max(1, contract.TargetCount);
                var gain = gainFor(contract);
                if (gain <= 0 || current.Progress >= target)
                    continue;

                var saved = EnsureQuestProgress(profile, line.MerchantId);
                saved.ActiveStepId = contract.ContractId;
                saved.Progress = (int)Math.Min(target, (long)Math.Max(0, current.Progress) + gain);
                saved.Completed = false;
                updates.Add($"{contract.Title}: {saved.Progress}/{target}" + (saved.Progress >= target ? " - COMPLETE" : string.Empty));
            }
            return updates;
        }

        private static MerchantQuestProgress FindQuestProgress(CampaignProfile profile, string merchantId)
        {
            return profile?.Questlines?.FirstOrDefault(q => q != null && string.Equals(q.MerchantId, merchantId, StringComparison.OrdinalIgnoreCase));
        }

        private static MerchantQuestProgress EnsureQuestProgress(CampaignProfile profile, string merchantId)
        {
            var progress = FindQuestProgress(profile, merchantId);
            if (progress == null)
            {
                progress = new MerchantQuestProgress { MerchantId = merchantId };
                (profile.Questlines ?? (profile.Questlines = new List<MerchantQuestProgress>())).Add(progress);
            }
            if (progress.CompletedStepIds == null)
                progress.CompletedStepIds = new List<string>();
            return progress;
        }
    }
}
