using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>The oven's 3x3 perk tree: what each rank costs, when it may be bought, and what it changes.</summary>
    public sealed class OvenPerkService : IOvenPerkService
    {
        public const string SurvivorBranchId = "survivor";
        public const string ScavengerBranchId = "scavenger";
        public const string EngineerBranchId = "engineer";
        public const int MaxRank = 3;
        public const int MaxCookBatch = 3;

        private const int GeneratorCapacityPerRank = 30;

        private static readonly int[] RankCosts = { 2, 4, 7 };

        /// <summary>A fresh list on every call, so that no caller can alter the prices.</summary>
        public IReadOnlyList<HideoutPerkDefinition> GetAllPerks()
        {
            return new List<HideoutPerkDefinition>
            {
                Perk(HideoutPerkBranch.Survivor, 1, "Conditioning", "+10 max stamina."),
                Perk(HideoutPerkBranch.Survivor, 2, "Second Wind", "+15% stamina recovery."),
                Perk(HideoutPerkBranch.Survivor, 3, "Field Surgeon", "Emergency treatment triggers at 40% HP, heals 65%, refills stamina and cures bleeding/poison."),
                Perk(HideoutPerkBranch.Scavenger, 1, "Safecracker", "Vault unlock time: 3s -> 2s."),
                Perk(HideoutPerkBranch.Scavenger, 2, "Quick Exit", "Extraction hold time -1.5s."),
                Perk(HideoutPerkBranch.Scavenger, 3, "Early Intercept", "Radio cache arrives 45s earlier. +5% high-value container odds."),
                Perk(HideoutPerkBranch.Engineer, 1, "Fuel Efficiency", "-25% generator fuel costs."),
                Perk(HideoutPerkBranch.Engineer, 2, "Reserve Tank", "+30 tank capacity. +30% barricade durability.", futureNote: ""),
                Perk(HideoutPerkBranch.Engineer, 3, "Hardened Grid", "+30 tank capacity. -20% siege fuel burn. Standing barricades mend 15% after siege victory.", futureNote: "")
            };
        }

        public int GetPerkRank(CampaignProfile profile, string branchId)
        {
            return RankOf(profile, branchId);
        }

        public HideoutPerkModifiers ResolveModifiers(CampaignProfile profile)
        {
            var modifiers = new HideoutPerkModifiers();

            var survivor = RankOf(profile, SurvivorBranchId);
            if (survivor >= 1)
                modifiers.BonusMaxStamina = 10f;
            if (survivor >= 2)
                modifiers.StaminaRegenMultiplier = 1.15f;
            if (survivor >= 3)
            {
                modifiers.EmergencyTriggerHealthFraction = 0.40f;
                modifiers.EmergencyHealFraction = 0.65f;
                modifiers.EmergencyCuresAndRestoresStamina = true;
            }

            var scavenger = RankOf(profile, ScavengerBranchId);
            if (scavenger >= 1)
                modifiers.VaultUnlockDurationDeltaSeconds = -1.0f;
            if (scavenger >= 2)
                modifiers.ExtractionDurationDeltaSeconds = -1.5f;
            if (scavenger >= 3)
            {
                modifiers.LastTransmissionLeadBonusSeconds = 45f;
                modifiers.BonusHighValueContainerWeight = 5;
            }

            var engineer = RankOf(profile, EngineerBranchId);
            modifiers.BonusGeneratorCapacity = GetBonusGeneratorCapacity(engineer);
            if (engineer >= 1)
                modifiers.FuelCostMultiplier = 0.75f;
            if (engineer >= 2)
                modifiers.BarricadeHpMultiplier = 1.30f;
            if (engineer >= 3)
            {
                modifiers.SiegeFuelDrainMultiplier = 0.80f;
                modifiers.PostSiegeBarricadeRepairFraction = 0.15f;
            }

            return modifiers;
        }

        public int GetCookBatchCount(CampaignProfile profile)
        {
            return Math.Min(MaxCookBatch, Math.Max(0, profile?.Hideout?.RawEssence ?? 0));
        }

        public bool CanUnlockPerk(CampaignProfile profile, string branchId, int rank, out string reason)
        {
            reason = UnlockRefusal(profile, branchId, rank);
            return reason.Length == 0;
        }

        private static string UnlockRefusal(CampaignProfile profile, string branchId, int rank)
        {
            if (profile == null)
                return "No campaign is loaded.";
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return "The oven is cold while a raid or siege is unresolved.";
            if (CanonicalBranchId(branchId) == null)
                return "Unknown perk branch.";
            if (rank < 1 || rank > MaxRank)
                return "Unknown perk rank.";
            var current = RankOf(profile, branchId);
            if (rank <= current)
                return "This perk is already unlocked.";
            if (rank != current + 1)
                return $"Unlock rank {current + 1} first.";
            var cooked = Math.Max(0, profile.Hideout?.CookedEssence ?? 0);
            return cooked < CostOf(rank)
                ? $"Not enough Cooked Essence: {CostOf(rank)} needed, {cooked} available."
                : string.Empty;
        }

        /// <summary>The Cooked Essence price of a rank, or 0 for ranks that do not exist.</summary>
        internal static int CostOf(int rank)
        {
            return rank >= 1 && rank <= MaxRank ? RankCosts[rank - 1] : 0;
        }

        /// <summary>The lower-case id under which a branch is saved, or null if there is no such branch.</summary>
        internal static string CanonicalBranchId(string branchId)
        {
            return new[] { SurvivorBranchId, ScavengerBranchId, EngineerBranchId }
                .FirstOrDefault(id => string.Equals(id, branchId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The rank of a known branch, 0 to 3. Compares keys itself, as a loaded dictionary may be case-sensitive.</summary>
        internal static int RankOf(CampaignProfile profile, string branchId)
        {
            var ranks = profile?.Hideout?.PerkRanks;
            var id = CanonicalBranchId(branchId);
            if (ranks == null || id == null)
                return 0;
            var rank = 0;
            foreach (var entry in ranks)
            {
                if (string.Equals(entry.Key, id, StringComparison.OrdinalIgnoreCase))
                    rank = Math.Max(rank, entry.Value);
            }
            return Math.Min(MaxRank, rank);
        }

        internal static int GetBonusGeneratorCapacity(int engineerRank)
        {
            return Math.Max(0, Math.Min(MaxRank, engineerRank) - 1) * GeneratorCapacityPerRank;
        }

        private static HideoutPerkDefinition Perk(HideoutPerkBranch branch, int rank, string title, string description, string futureNote = "")
        {
            return new HideoutPerkDefinition
            {
                BranchId = branch.ToString().ToLowerInvariant(),
                Branch = branch,
                BranchDisplayName = branch.ToString().ToUpperInvariant(),
                Rank = rank,
                Title = title,
                Description = description,
                CookedEssenceCost = CostOf(rank),
                ActiveInM4A = true,
                FutureNote = futureNote
            };
        }
    }
}
