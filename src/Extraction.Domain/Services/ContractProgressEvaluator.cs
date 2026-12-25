using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;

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
                default:
                    return 0;
            }
        }
    }
}
