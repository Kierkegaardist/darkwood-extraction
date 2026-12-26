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
                    return facts.LastTransmissionIntercepted ? 1 : 0;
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
                if (definition == null || entry.Completed || entry.Claimed)
                    continue;
                if (definition.Kind != ContractObjectiveKind.SurviveSiege
                    && !(definition.Kind == ContractObjectiveKind.SurviveSiegePowered && poweredDefense))
                    continue;

                var target = Math.Max(1, entry.Target > 0 ? entry.Target : definition.TargetCount);
                entry.Target = target;
                entry.Progress = (int)Math.Min(target, (long)Math.Max(0, entry.Progress) + 1);
                entry.Completed = entry.Progress >= target;
                updates.Add($"{definition.Title}: {entry.Progress}/{target}" + (entry.Completed ? " - COMPLETE" : string.Empty));
            }
            return updates;
        }
    }
}
