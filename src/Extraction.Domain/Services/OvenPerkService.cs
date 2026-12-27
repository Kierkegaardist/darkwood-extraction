using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>The Essence Lab's 5-branch, 46-skill DAG and legacy 3x3 spine mapping.</summary>
    public sealed class OvenPerkService : IOvenPerkService
    {
        public const string SurvivorBranchId = "survivor";
        public const string ScavengerBranchId = "scavenger";
        public const string EngineerBranchId = "engineer";
        public const string CombatBranchId = "combat";
        public const string CommandBranchId = "command";
        public const int MaxRank = 3;
        public const int MaxCookBatch = 4;
        public const int PurgeSkillsCreditCost = 200;

        private const int GeneratorCapacityPerRank = 30;
        private static readonly int[] RankCosts = { 2, 4, 7 };
        private static readonly string[] LegacyBranchIds = { SurvivorBranchId, ScavengerBranchId, EngineerBranchId };

        private sealed class SkillEntry
        {
            public readonly HideoutPerkDefinition Definition;
            public readonly Action<HideoutPerkModifiers> Apply;

            public SkillEntry(HideoutPerkDefinition definition, Action<HideoutPerkModifiers> apply)
            {
                Definition = definition;
                Apply = apply;
            }
        }

        private static readonly List<SkillEntry> Catalog = BuildCatalog();
        private static readonly Dictionary<string, SkillEntry> ById = BuildById(Catalog);

        /// <summary>Returns a fresh copy of the 9 legacy spine perks (kept for backward compatibility).</summary>
        public IReadOnlyList<HideoutPerkDefinition> GetAllPerks()
        {
            var list = new List<HideoutPerkDefinition>(9);
            foreach (var branchId in LegacyBranchIds)
            {
                for (var rank = 1; rank <= MaxRank; rank++)
                {
                    var entry = FindLegacyEntry(branchId, rank);
                    if (entry != null)
                        list.Add(CloneLegacyPerk(entry.Definition));
                }
            }
            return list;
        }

        /// <summary>Returns a fresh copy of all 46 skills across the 5 branches.</summary>
        public IReadOnlyList<HideoutPerkDefinition> GetAllSkills()
        {
            return Catalog.Select(e => CloneSkill(e.Definition)).ToList();
        }

        public HideoutPerkDefinition FindSkill(string skillId)
        {
            var entry = Lookup(skillId);
            return entry != null ? CloneSkill(entry.Definition) : null;
        }

        public static bool IsKnownSkillId(string skillId)
        {
            return Lookup(skillId) != null;
        }

        public int GetPerkRank(CampaignProfile profile, string branchId)
        {
            return RankOf(profile, branchId);
        }

        public bool IsSkillUnlocked(CampaignProfile profile, string skillId)
        {
            var entry = Lookup(skillId);
            if (entry == null || profile?.Hideout == null)
                return false;
            return UnlockedIdsOf(profile.Hideout).Contains(entry.Definition.SkillId);
        }

        public HashSet<string> GetUnlockedSkillIds(CampaignProfile profile)
        {
            return UnlockedIdsOf(profile?.Hideout);
        }

        public int GetUnlockedSkillCount(CampaignProfile profile)
        {
            return UnlockedIdsOf(profile?.Hideout).Count;
        }

        public static int CountUnlockedSkills(CampaignProfile profile)
        {
            return UnlockedIdsOf(profile?.Hideout).Count;
        }

        public int GetTotalSpentEssence(CampaignProfile profile)
        {
            var unlocked = UnlockedIdsOf(profile?.Hideout);
            var total = 0;
            foreach (var id in unlocked)
            {
                if (ById.TryGetValue(id, out var entry))
                    total += entry.Definition.CookedEssenceCost;
            }
            return total;
        }

        public HideoutPerkModifiers ResolveModifiers(CampaignProfile profile)
        {
            var modifiers = new HideoutPerkModifiers();
            var unlocked = UnlockedIdsOf(profile?.Hideout);
            if (unlocked.Count == 0)
                return modifiers;

            foreach (var entry in Catalog)
            {
                if (unlocked.Contains(entry.Definition.SkillId))
                    entry.Apply(modifiers);
            }
            return modifiers;
        }

        public int GetMaxCookBatch(CampaignProfile profile)
        {
            return MaxCookBatch + ResolveModifiers(profile).BonusCookBatchSize;
        }

        public int GetCookBatchCount(CampaignProfile profile)
        {
            return Math.Min(GetMaxCookBatch(profile), Math.Max(0, profile?.Hideout?.RawEssence ?? 0));
        }

        public bool CanUnlockPerk(CampaignProfile profile, string branchId, int rank, out string reason)
        {
            reason = UnlockRefusal(profile, branchId, rank);
            return reason.Length == 0;
        }

        public bool CanUnlockSkill(CampaignProfile profile, string skillId, out string reason)
        {
            reason = UnlockSkillRefusal(profile, skillId);
            return reason.Length == 0;
        }

        public IReadOnlyList<string> SummarizeActiveModifiers(HideoutPerkModifiers m)
        {
            var lines = new List<string>();
            if (m == null)
                return lines;

            // Body
            if (m.BonusMaxHealth > 0f) lines.Add("MAX HP +" + Round(m.BonusMaxHealth));
            if (m.BonusMaxStamina > 0f) lines.Add("MAX STAMINA +" + Round(m.BonusMaxStamina));
            if (m.StaminaRegenMultiplier > 1.001f) lines.Add("STAMINA REGEN +" + Pct(m.StaminaRegenMultiplier - 1f) + "%");
            if (m.IncomingDamageMultiplier < 0.999f) lines.Add("DMG TAKEN -" + Pct(1f - m.IncomingDamageMultiplier) + "%");
            if (m.RunSpeedMultiplier > 1.001f) lines.Add("RUN SPEED +" + Pct(m.RunSpeedMultiplier - 1f) + "%");
            if (m.WalkSpeedMultiplier > 1.001f) lines.Add("WALK SPEED +" + Pct(m.WalkSpeedMultiplier - 1f) + "%");
            if (m.SprintDrainMultiplier < 0.999f) lines.Add("SPRINT DRAIN -" + Pct(1f - m.SprintDrainMultiplier) + "%");
            if (m.DodgeStaminaMultiplier < 0.999f) lines.Add("DODGE STAMINA -" + Pct(1f - m.DodgeStaminaMultiplier) + "%");
            if (m.BleedDamageMultiplier < 0.999f) lines.Add("BLEED DMG -" + Pct(1f - m.BleedDamageMultiplier) + "%");
            if (m.BonusPoisonResistance > 0.001f) lines.Add("POISON RESIST +" + Pct(m.BonusPoisonResistance) + "%");
            if (m.HealthRegenMultiplier > 1.001f) lines.Add("HEAL RATE +" + Pct(m.HealthRegenMultiplier - 1f) + "%");
            if (m.AcidBloodReflectDamage > 0f) lines.Add("ACID REFLECT " + Round(m.AcidBloodReflectDamage));
            if (m.EmergencyCuresAndRestoresStamina)
                lines.Add("MED TRIG " + Pct(m.EmergencyTriggerHealthFraction) + "% / HEAL " + Pct(m.EmergencyHealFraction) + "% + CURE");
            if (m.ActiveAdrenalineUnlocked) lines.Add("[Z] ADRENALINE SURGE (2/OP)");

            // Combat
            if (m.MeleeDamageMultiplier > 1.001f) lines.Add("MELEE DMG +" + Pct(m.MeleeDamageMultiplier - 1f) + "%");
            if (m.MeleeStaminaMultiplier < 0.999f) lines.Add("MELEE STAMINA -" + Pct(1f - m.MeleeStaminaMultiplier) + "%");
            if (m.FirearmDamageMultiplier > 1.001f) lines.Add("FIREARM DMG +" + Pct(m.FirearmDamageMultiplier - 1f) + "%");
            if (m.HandlingMultiplier > 1.001f) lines.Add("GUN HANDLING +" + Pct(m.HandlingMultiplier - 1f) + "%");
            if (m.RecoilMultiplier < 0.999f) lines.Add("RECOIL -" + Pct(1f - m.RecoilMultiplier) + "%");
            if (m.DurabilityDrainMultiplier < 0.999f) lines.Add("GEAR WEAR -" + Pct(1f - m.DurabilityDrainMultiplier) + "%");
            if (m.MutantDamageMultiplier > 1.001f) lines.Add("DMG VS MUTANTS +" + Pct(m.MutantDamageMultiplier - 1f) + "%");
            if (m.HumanDamageMultiplier > 1.001f) lines.Add("DMG VS HUMANS +" + Pct(m.HumanDamageMultiplier - 1f) + "%");
            if (m.MeleeKillStaminaRestore > 0f) lines.Add("MELEE KILL +" + Round(m.MeleeKillStaminaRestore) + " STAM");
            if (m.ActiveScreamUnlocked) lines.Add("[C] DREAD SCREAM (2/OP)");

            // Scavenger
            if (m.VaultUnlockDurationDeltaSeconds < -0.001f) lines.Add("VAULT UNLOCK " + m.VaultUnlockDurationDeltaSeconds.ToString("0.#") + "s");
            if (m.ExtractionDurationDeltaSeconds < -0.001f) lines.Add("EXTRACT HOLD " + m.ExtractionDurationDeltaSeconds.ToString("0.#") + "s");
            if (m.LastTransmissionLeadBonusSeconds > 0f) lines.Add("RADIO CACHE -" + Round(m.LastTransmissionLeadBonusSeconds) + "s");
            if (m.BonusHighValueContainerWeight > 0) lines.Add("HIGH-VALUE LOOT +" + m.BonusHighValueContainerWeight + "%");
            if (m.FovBonusFraction > 0.001f) lines.Add("FOV CONE +" + Pct(m.FovBonusFraction) + "%");
            if (m.VigilantInventoryVision) lines.Add("LOOT VISION: ACTIVE");
            if (m.FarsightUnlocked) lines.Add("FARSIGHT: ACTIVE");
            if (m.PouchChannelMultiplier < 0.999f) lines.Add("POUCH CHANNEL -" + Pct(1f - m.PouchChannelMultiplier) + "%");
            if (m.ElectricityDrainMultiplier < 0.999f) lines.Add("BATTERY DRAIN -" + Pct(1f - m.ElectricityDrainMultiplier) + "%");
            if (m.BonusNightRawEssence > 0) lines.Add("NIGHT EXTRACT +" + m.BonusNightRawEssence + " RAW");
            if (m.BonusCookBatchSize > 0) lines.Add("OVEN BATCH +" + m.BonusCookBatchSize);
            if (m.BonusCookEssenceOutput > 0) lines.Add("OVEN OUTPUT +" + m.BonusCookEssenceOutput);
            if (m.ActiveThirdEyeUnlocked) lines.Add("[X] THIRD EYE (2/OP)");

            // Engineer
            if (m.FuelCostMultiplier < 0.999f) lines.Add("GEN FUEL COST -" + Pct(1f - m.FuelCostMultiplier) + "%");
            if (m.BonusGeneratorCapacity > 0) lines.Add("GEN TANK +" + m.BonusGeneratorCapacity);
            if (m.BarricadeHpMultiplier > 1.001f) lines.Add("BARRICADE HP +" + Pct(m.BarricadeHpMultiplier - 1f) + "%");
            if (m.SiegeFuelDrainMultiplier < 0.999f) lines.Add("SIEGE FUEL -" + Pct(1f - m.SiegeFuelDrainMultiplier) + "%");
            if (m.PostSiegeBarricadeRepairFraction > 0.001f) lines.Add("POST-SIEGE MEND +" + Pct(m.PostSiegeBarricadeRepairFraction) + "%");
            if (m.BonusRepairDiscountFraction > 0.001f) lines.Add("REPAIR COST -" + Pct(m.BonusRepairDiscountFraction) + "%");
            if (m.InsuranceFeeMultiplier < 0.999f) lines.Add("INSURANCE FEE -" + Pct(1f - m.InsuranceFeeMultiplier) + "%");
            if (m.BonusInsuranceRecoveryPercent > 0) lines.Add("INSURANCE RECOV +" + m.BonusInsuranceRecoveryPercent + "%");
            if (m.HeatGainMultiplier < 0.999f) lines.Add("RAID HEAT -" + Pct(1f - m.HeatGainMultiplier) + "%");
            if (m.SecurityDeviceFuelMultiplier < 0.999f) lines.Add("DEVICE FUEL -" + Pct(1f - m.SecurityDeviceFuelMultiplier) + "%");
            if (m.SecurityDeviceRangeMultiplier > 1.001f) lines.Add("DEVICE RANGE +" + Pct(m.SecurityDeviceRangeMultiplier - 1f) + "%");
            if (m.TrapWinderTimeMultiplier < 0.999f) lines.Add("TRAP WINDER -" + Pct(1f - m.TrapWinderTimeMultiplier) + "%");
            if (m.BonusShockWireDamage > 0) lines.Add("SHOCK WIRE +" + m.BonusShockWireDamage + " DMG");
            if (m.MothLightHealingPerSecond > 0f) lines.Add("SIEGE LIGHT HEAL +" + m.MothLightHealingPerSecond.ToString("0.#") + " HP/s");

            // Command
            if (m.SquadHealthMultiplier > 1.001f) lines.Add("SQUAD HP +" + Pct(m.SquadHealthMultiplier - 1f) + "%");
            if (m.SquadDamageMultiplier > 1.001f) lines.Add("SQUAD DMG +" + Pct(m.SquadDamageMultiplier - 1f) + "%");
            if (m.SquadSpreadMultiplier < 0.999f) lines.Add("SQUAD SPREAD -" + Pct(1f - m.SquadSpreadMultiplier) + "%");
            if (m.SquadFireIntervalMultiplier < 0.999f) lines.Add("SQUAD RATE +" + Pct(1f - m.SquadFireIntervalMultiplier) + "%");
            if (m.BonusSquadBagStacks > 0) lines.Add("SQUAD BAG +" + m.BonusSquadBagStacks);
            if (m.SquadSearchSpeedMultiplier < 0.999f) lines.Add("SQUAD SEARCH -" + Pct(1f - m.SquadSearchSpeedMultiplier) + "%");
            if (m.BonusSquadDownSeconds > 0f) lines.Add("SQUAD DOWN +" + Round(m.BonusSquadDownSeconds) + "s");
            if (m.SquadHealingMultiplier > 1.001f) lines.Add("SQUAD HEAL +" + Pct(m.SquadHealingMultiplier - 1f) + "%");
            if (m.BonusTrainingExperience > 0) lines.Add("TRAINING XP +" + m.BonusTrainingExperience);
            if (m.BonusRaidExperiencePerMan > 0) lines.Add("SQUAD RAID XP +" + m.BonusRaidExperiencePerMan);
            if (m.BonusTripFinds > 0) lines.Add("TRIP FINDS +" + m.BonusTripFinds);
            if (m.TripRiskMultiplier < 0.999f) lines.Add("TRIP RISK -" + Pct(1f - m.TripRiskMultiplier) + "%");
            if (m.BonusFarmYield > 0) lines.Add("FARM YIELD +" + m.BonusFarmYield);
            if (m.BonusMealHealthPercent > 0) lines.Add("MEAL HP +" + m.BonusMealHealthPercent + "%");
            if (m.BonusWoundRecoveryRaids > 0) lines.Add("WOUND HEAL -" + m.BonusWoundRecoveryRaids + " RAID");
            if (m.BonusHomeScavengeFinds > 0) lines.Add("SCAV DUTY +" + m.BonusHomeScavengeFinds);
            if (m.BonusGuardHeatRelief > 0) lines.Add("GUARD HEAT -" + m.BonusGuardHeatRelief);
            if (m.BonusAwayRepairs > 0) lines.Add("REPAIR DUTY +" + m.BonusAwayRepairs);

            return lines;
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

        private static string UnlockSkillRefusal(CampaignProfile profile, string skillId)
        {
            if (profile == null)
                return "No campaign is loaded.";
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return "The oven is cold while a raid or siege is unresolved.";
            var entry = Lookup(skillId);
            if (entry == null)
                return "Unknown skill.";
            var skill = entry.Definition;
            var unlocked = UnlockedIdsOf(profile.Hideout);
            if (unlocked.Contains(skill.SkillId))
                return "Already imprinted.";
            foreach (var prereqId in skill.PrerequisiteIds)
            {
                if (!unlocked.Contains(prereqId))
                {
                    var prereq = Lookup(prereqId);
                    var title = prereq != null ? prereq.Definition.Title : prereqId.ToUpperInvariant();
                    return "Requires " + title + ".";
                }
            }
            var cooked = Math.Max(0, profile.Hideout?.CookedEssence ?? 0);
            return cooked < skill.CookedEssenceCost
                ? $"Need {skill.CookedEssenceCost} Cooked Essence ({cooked} available)."
                : string.Empty;
        }

        /// <summary>The Cooked Essence price of a legacy rank, or 0 for ranks that do not exist.</summary>
        internal static int CostOf(int rank)
        {
            return rank >= 1 && rank <= MaxRank ? RankCosts[rank - 1] : 0;
        }

        /// <summary>The lower-case id under which a legacy branch is saved, or null if there is no such branch.</summary>
        internal static string CanonicalBranchId(string branchId)
        {
            return LegacyBranchIds.FirstOrDefault(id => string.Equals(id, branchId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Maps a legacy branch/rank pair to its spine skill definition, or null.</summary>
        internal static HideoutPerkDefinition FindLegacySkill(string branchId, int rank)
        {
            var entry = FindLegacyEntry(branchId, rank);
            return entry != null ? CloneSkill(entry.Definition) : null;
        }

        private static SkillEntry FindLegacyEntry(string branchId, int rank)
        {
            var canonical = CanonicalBranchId(branchId);
            if (canonical == null || rank < 1 || rank > MaxRank)
                return null;
            return Catalog.FirstOrDefault(e =>
                string.Equals(e.Definition.LegacyBranchId, canonical, StringComparison.OrdinalIgnoreCase)
                && e.Definition.LegacyRank == rank);
        }

        /// <summary>Returns all known unlocked skill IDs combining UnlockedSkills and legacy PerkRanks.</summary>
        public static HashSet<string> UnlockedIdsOf(HideoutState hideout)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (hideout == null)
                return result;

            if (hideout.UnlockedSkills != null)
            {
                foreach (var id in hideout.UnlockedSkills)
                {
                    var entry = Lookup(id);
                    if (entry != null)
                        result.Add(entry.Definition.SkillId);
                }
            }

            if (hideout.PerkRanks != null)
            {
                foreach (var branchId in LegacyBranchIds)
                {
                    var rank = RawLegacyRank(hideout, branchId);
                    for (var r = 1; r <= rank; r++)
                    {
                        var entry = FindLegacyEntry(branchId, r);
                        if (entry != null)
                            result.Add(entry.Definition.SkillId);
                    }
                }
            }

            return result;
        }

        /// <summary>The rank of a legacy branch, 0 to 3. Reflects both PerkRanks and UnlockedSkills.</summary>
        internal static int RankOf(CampaignProfile profile, string branchId)
        {
            var id = CanonicalBranchId(branchId);
            if (profile?.Hideout == null || id == null)
                return 0;

            var rank = RawLegacyRank(profile.Hideout, id);
            if (profile.Hideout.UnlockedSkills != null && profile.Hideout.UnlockedSkills.Count > 0)
            {
                var unlocked = UnlockedIdsOf(profile.Hideout);
                foreach (var entry in Catalog)
                {
                    if (string.Equals(entry.Definition.LegacyBranchId, id, StringComparison.OrdinalIgnoreCase)
                        && unlocked.Contains(entry.Definition.SkillId))
                    {
                        rank = Math.Max(rank, entry.Definition.LegacyRank);
                    }
                }
            }
            return Math.Min(MaxRank, rank);
        }

        private static int RawLegacyRank(HideoutState hideout, string canonicalBranchId)
        {
            var ranks = hideout?.PerkRanks;
            if (ranks == null)
                return 0;
            var rank = 0;
            foreach (var entry in ranks)
            {
                if (string.Equals(entry.Key, canonicalBranchId, StringComparison.OrdinalIgnoreCase))
                    rank = Math.Max(rank, entry.Value);
            }
            return Math.Min(MaxRank, Math.Max(0, rank));
        }

        public static int GetBonusGeneratorCapacity(HideoutState hideout)
        {
            var unlocked = UnlockedIdsOf(hideout);
            var bonus = 0;
            if (unlocked.Contains("eng_reserve_tank")) bonus += 30;
            if (unlocked.Contains("eng_hardened_grid")) bonus += 30;
            if (unlocked.Contains("eng_auxiliary_tank")) bonus += 60;
            return bonus;
        }

        internal static int GetBonusGeneratorCapacity(int engineerRank)
        {
            return Math.Max(0, Math.Min(MaxRank, engineerRank) - 1) * GeneratorCapacityPerRank;
        }

        private static SkillEntry Lookup(string skillId)
        {
            if (string.IsNullOrWhiteSpace(skillId))
                return null;
            return ById.TryGetValue(skillId.Trim(), out var entry) ? entry : null;
        }

        private static Dictionary<string, SkillEntry> BuildById(List<SkillEntry> catalog)
        {
            var map = new Dictionary<string, SkillEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in catalog)
                map[entry.Definition.SkillId] = entry;
            return map;
        }

        private static int Round(float value) => (int)Math.Round(value);
        private static int Pct(float fraction) => (int)Math.Round(fraction * 100f);

        private static HideoutPerkDefinition CloneLegacyPerk(HideoutPerkDefinition src)
        {
            // Keep exact legacy title casing, description, and branch display name for M4/M8 compatibility.
            string legacyTitle;
            string legacyDesc;
            switch (src.SkillId)
            {
                case "surv_conditioning":
                    legacyTitle = "Conditioning";
                    legacyDesc = "+10 max stamina.";
                    break;
                case "surv_second_wind":
                    legacyTitle = "Second Wind";
                    legacyDesc = "+15% stamina recovery.";
                    break;
                case "surv_field_surgeon":
                    legacyTitle = "Field Surgeon";
                    legacyDesc = "Emergency treatment triggers at 40% HP, heals 65%, refills stamina and cures bleeding/poison.";
                    break;
                case "scav_safecracker":
                    legacyTitle = "Safecracker";
                    legacyDesc = "Vault unlock time: 3s -> 2s.";
                    break;
                case "scav_quick_exit":
                    legacyTitle = "Quick Exit";
                    legacyDesc = "Extraction hold time -1.5s.";
                    break;
                case "scav_early_intercept":
                    legacyTitle = "Early Intercept";
                    legacyDesc = "Radio cache arrives 45s earlier. +5% high-value container odds.";
                    break;
                case "eng_fuel_efficiency":
                    legacyTitle = "Fuel Efficiency";
                    legacyDesc = "-25% generator fuel costs.";
                    break;
                case "eng_reserve_tank":
                    legacyTitle = "Reserve Tank";
                    legacyDesc = "+30 tank capacity. +30% barricade durability.";
                    break;
                case "eng_hardened_grid":
                    legacyTitle = "Hardened Grid";
                    legacyDesc = "+30 tank capacity. -20% siege fuel burn. Standing barricades mend 15% after siege victory.";
                    break;
                default:
                    legacyTitle = src.Title;
                    legacyDesc = src.Description;
                    break;
            }

            return new HideoutPerkDefinition
            {
                SkillId = src.SkillId,
                BranchId = src.BranchId,
                Branch = src.Branch,
                BranchDisplayName = src.Branch.ToString().ToUpperInvariant(),
                Rank = src.LegacyRank,
                Tier = src.Tier,
                Column = src.Column,
                Row = src.Row,
                PrerequisiteIds = new List<string>(src.PrerequisiteIds),
                IconSpriteName = src.IconSpriteName,
                ShortTag = src.ShortTag,
                ActiveHotkey = src.ActiveHotkey,
                IsCapstone = src.IsCapstone,
                LegacyBranchId = src.LegacyBranchId,
                LegacyRank = src.LegacyRank,
                Title = legacyTitle,
                Description = legacyDesc,
                CookedEssenceCost = src.CookedEssenceCost,
                ActiveInM4A = true,
                FutureNote = string.Empty
            };
        }

        private static HideoutPerkDefinition CloneSkill(HideoutPerkDefinition src)
        {
            return new HideoutPerkDefinition
            {
                SkillId = src.SkillId,
                BranchId = src.BranchId,
                Branch = src.Branch,
                BranchDisplayName = src.BranchDisplayName,
                Rank = src.Rank,
                Tier = src.Tier,
                Column = src.Column,
                Row = src.Row,
                PrerequisiteIds = new List<string>(src.PrerequisiteIds),
                IconSpriteName = src.IconSpriteName,
                ShortTag = src.ShortTag,
                ActiveHotkey = src.ActiveHotkey,
                IsCapstone = src.IsCapstone,
                LegacyBranchId = src.LegacyBranchId,
                LegacyRank = src.LegacyRank,
                Title = src.Title,
                Description = src.Description,
                CookedEssenceCost = src.CookedEssenceCost,
                ActiveInM4A = src.ActiveInM4A,
                FutureNote = src.FutureNote
            };
        }

        private static SkillEntry Skill(
            string skillId,
            HideoutPerkBranch branch,
            string branchDisplayName,
            int row,
            int col,
            int tier,
            int cost,
            string prereq,
            string icon,
            string title,
            string shortTag,
            string description,
            Action<HideoutPerkModifiers> apply,
            bool isCapstone = false,
            string activeHotkey = "",
            string legacyBranchId = "",
            int legacyRank = 0)
        {
            var prereqs = string.IsNullOrEmpty(prereq) ? new List<string>() : new List<string> { prereq };
            return new SkillEntry(new HideoutPerkDefinition
            {
                SkillId = skillId,
                BranchId = branch.ToString().ToLowerInvariant(),
                Branch = branch,
                BranchDisplayName = branchDisplayName,
                Rank = legacyRank > 0 ? legacyRank : tier,
                Tier = tier,
                Row = row,
                Column = col,
                PrerequisiteIds = prereqs,
                IconSpriteName = icon,
                ShortTag = shortTag,
                ActiveHotkey = activeHotkey ?? string.Empty,
                IsCapstone = isCapstone,
                LegacyBranchId = legacyBranchId ?? string.Empty,
                LegacyRank = legacyRank,
                Title = title,
                Description = description,
                CookedEssenceCost = cost,
                ActiveInM4A = true,
                FutureNote = string.Empty
            }, apply);
        }

        private static List<SkillEntry> BuildCatalog()
        {
            return new List<SkillEntry>
            {
                // ---- BRANCH 1: BODY (Survivor, 10 nodes) ----
                Skill("surv_conditioning", HideoutPerkBranch.Survivor, "BODY", 0, 1, 1, 2, null, "skill_moreStamina",
                    "CONDITIONING", "+10 STAMINA", "+10 MAX STAMINA",
                    m => m.BonusMaxStamina += 10f,
                    legacyBranchId: SurvivorBranchId, legacyRank: 1),
                Skill("body_long_stride", HideoutPerkBranch.Survivor, "BODY", 1, 0, 2, 3, "surv_conditioning", "skill_runner",
                    "LONG STRIDE", "-20% SPRINT, +8% RUN", "-20% SPRINT DRAIN, +8% RUN SPEED",
                    m => { m.SprintDrainMultiplier *= 0.80f; m.RunSpeedMultiplier += 0.08f; }),
                Skill("surv_second_wind", HideoutPerkBranch.Survivor, "BODY", 1, 1, 2, 4, "surv_conditioning", "skill_moreHealth",
                    "SECOND WIND", "+15% STAM REGEN", "+15% STAMINA RECOVERY",
                    m => m.StaminaRegenMultiplier += 0.15f,
                    legacyBranchId: SurvivorBranchId, legacyRank: 2),
                Skill("body_thick_skin", HideoutPerkBranch.Survivor, "BODY", 1, 2, 2, 3, "surv_conditioning", "skill_armor",
                    "THICK SKIN", "+20 HP, -8% DMG", "+20 MAX HP, -8% DMG TAKEN",
                    m => { m.BonusMaxHealth += 20f; m.IncomingDamageMultiplier *= 0.92f; }),
                Skill("body_footwork", HideoutPerkBranch.Survivor, "BODY", 2, 0, 3, 5, "body_long_stride", "skill_dodge",
                    "FOOTWORK", "-30% DODGE, +8% WALK", "-30% DODGE STAMINA, +8% WALK SPEED",
                    m => { m.DodgeStaminaMultiplier *= 0.70f; m.WalkSpeedMultiplier += 0.08f; }),
                Skill("surv_field_surgeon", HideoutPerkBranch.Survivor, "BODY", 2, 1, 3, 7, "surv_second_wind", "skill_mushroomHealing",
                    "FIELD SURGEON", "40% TRIG, 65% HEAL", "EMERGENCY: 40% HP TRIGGER, 65% HEAL, STAMINA + CURE",
                    m =>
                    {
                        m.EmergencyTriggerHealthFraction = 0.40f;
                        m.EmergencyHealFraction = 0.65f;
                        m.EmergencyCuresAndRestoresStamina = true;
                    },
                    legacyBranchId: SurvivorBranchId, legacyRank: 3),
                Skill("body_clotting", HideoutPerkBranch.Survivor, "BODY", 2, 2, 3, 5, "body_thick_skin", "skill_bleeding",
                    "CLOTTING", "-50% BLEED, +35% PSN", "-50% BLEED DMG, +35% POISON RESIST",
                    m => { m.BleedDamageMultiplier *= 0.50f; m.BonusPoisonResistance += 0.35f; }),
                Skill("body_marathon", HideoutPerkBranch.Survivor, "BODY", 3, 0, 4, 7, "body_footwork", "skill_flatfoot",
                    "MARATHON", "+20 STAM, +20% REGEN", "+20 MAX STAMINA, +20% STAMINA RECOVERY",
                    m => { m.BonusMaxStamina += 20f; m.StaminaRegenMultiplier += 0.20f; }),
                Skill("body_acid_blood", HideoutPerkBranch.Survivor, "BODY", 3, 2, 4, 7, "body_clotting", "skill_acidBlood",
                    "ACID BLOOD", "18 ACID, +25% HEAL", "MELEE ATTACKERS TAKE 18 ACID DMG, +25% HEAL RATE",
                    m => { m.AcidBloodReflectDamage += 18f; m.HealthRegenMultiplier += 0.25f; }),
                Skill("body_adrenaline", HideoutPerkBranch.Survivor, "BODY", 4, 1, 5, 11, "surv_field_surgeon", "skill_electrifiedBody",
                    "ADRENALINE SURGE", "[Z] SURGE +30 HP", "+30 MAX HP, -8% DMG TAKEN, [Z] +25% SPEED, 0 SPRINT DRAIN, +20% MELEE 12s (2/OP)",
                    m => { m.BonusMaxHealth += 30f; m.IncomingDamageMultiplier *= 0.92f; m.ActiveAdrenalineUnlocked = true; },
                    isCapstone: true, activeHotkey: "Z"),

                // ---- BRANCH 2: COMBAT (9 nodes) ----
                Skill("combat_steady_grip", HideoutPerkBranch.Combat, "COMBAT", 0, 1, 1, 2, null, "skill_strong",
                    "STEADY GRIP", "+12% MELEE, +15% AIM", "+12% MELEE DMG, +15% GUN HANDLING",
                    m => { m.MeleeDamageMultiplier += 0.12f; m.HandlingMultiplier += 0.15f; }),
                Skill("combat_heavy_swing", HideoutPerkBranch.Combat, "COMBAT", 1, 0, 2, 4, "combat_steady_grip", "skill_specialAttack",
                    "HEAVY SWING", "+15% MELEE, -20% STAM", "+15% MELEE DMG, -20% MELEE STAMINA",
                    m => { m.MeleeDamageMultiplier += 0.15f; m.MeleeStaminaMultiplier *= 0.80f; }),
                Skill("combat_hunter", HideoutPerkBranch.Combat, "COMBAT", 1, 1, 2, 5, "combat_steady_grip", "skill_enemyOfTheForest",
                    "FOREST HUNTER", "+15% VS MUTANTS", "+15% DMG VS MUTANTS",
                    m => m.MutantDamageMultiplier += 0.15f),
                Skill("combat_deadeye", HideoutPerkBranch.Combat, "COMBAT", 1, 2, 2, 4, "combat_steady_grip", "skill_accuracy",
                    "DEADEYE", "+25% AIM, -25% RECOIL", "+25% GUN HANDLING, -25% RECOIL",
                    m => { m.HandlingMultiplier += 0.25f; m.RecoilMultiplier *= 0.75f; }),
                Skill("combat_blade_care", HideoutPerkBranch.Combat, "COMBAT", 2, 0, 3, 5, "combat_heavy_swing", "skill_clumsy",
                    "EDGE CARE", "-25% GEAR WEAR", "-25% WEAPON & TOOL WEAR",
                    m => m.DurabilityDrainMultiplier *= 0.75f),
                Skill("combat_hollow_point", HideoutPerkBranch.Combat, "COMBAT", 2, 2, 3, 6, "combat_deadeye", "skill_headShot",
                    "MARKSMAN", "+15% FIREARM DMG", "+15% FIREARM DMG",
                    m => m.FirearmDamageMultiplier += 0.15f),
                Skill("combat_executioner", HideoutPerkBranch.Combat, "COMBAT", 3, 0, 4, 8, "combat_blade_care", "skill_weak",
                    "BRUTAL FORCE", "+20% MELEE, +25 STAM", "+20% MELEE DMG, MELEE KILLS RESTORE 25 STAMINA",
                    m => { m.MeleeDamageMultiplier += 0.20f; m.MeleeKillStaminaRestore += 25f; }),
                Skill("combat_cold_blood", HideoutPerkBranch.Combat, "COMBAT", 3, 2, 4, 8, "combat_hollow_point", "skill_shakyHands",
                    "COLD BLOOD", "+15% HUMANS, +20% AIM", "+15% DMG VS HUMANS, +20% GUN HANDLING",
                    m => { m.HumanDamageMultiplier += 0.15f; m.HandlingMultiplier += 0.20f; }),
                Skill("combat_scream", HideoutPerkBranch.Combat, "COMBAT", 4, 1, 5, 11, "combat_hunter", "skill_scaryFace",
                    "DREAD SCREAM", "[C] FEAR +10% DMG", "+10% MELEE & FIREARM DMG, [C] FEAR HOSTILES WITHIN 25m (2/OP)",
                    m => { m.MeleeDamageMultiplier += 0.10f; m.FirearmDamageMultiplier += 0.10f; m.ActiveScreamUnlocked = true; },
                    isCapstone: true, activeHotkey: "C"),

                // ---- BRANCH 3: SCAVENGER (9 nodes) ----
                Skill("scav_safecracker", HideoutPerkBranch.Scavenger, "SCAVENGER", 0, 1, 1, 2, null, "skill_inventoryPlus",
                    "SAFECRACKER", "VAULT -1.0s", "VAULT UNLOCK -1.0s (3s -> 2s)",
                    m => m.VaultUnlockDurationDeltaSeconds += -1.0f,
                    legacyBranchId: ScavengerBranchId, legacyRank: 1),
                Skill("scav_wide_sight", HideoutPerkBranch.Scavenger, "SCAVENGER", 1, 0, 2, 3, "scav_safecracker", "skill_widerFOV",
                    "VIGILANT EYE", "+25% FOV, LOOT SIGHT", "+25% FOV CONE, KEEP VISION WHILE LOOTING",
                    m => { m.FovBonusFraction += 0.25f; m.VigilantInventoryVision = true; }),
                Skill("scav_quick_exit", HideoutPerkBranch.Scavenger, "SCAVENGER", 1, 1, 2, 4, "scav_safecracker", "skill_navigator",
                    "QUICK EXIT", "EXTRACT -1.5s", "EXTRACTION HOLD -1.5s",
                    m => m.ExtractionDurationDeltaSeconds += -1.5f,
                    legacyBranchId: ScavengerBranchId, legacyRank: 2),
                Skill("scav_deep_pockets", HideoutPerkBranch.Scavenger, "SCAVENGER", 1, 2, 2, 4, "scav_safecracker", "skill_hotbarPlus",
                    "SLEIGHT OF HAND", "-40% POUCH, +6% LOOT", "-40% SECURE POUCH CHANNEL, +6% HIGH-VALUE LOOT",
                    m => { m.PouchChannelMultiplier *= 0.60f; m.BonusHighValueContainerWeight += 6; }),
                Skill("scav_farsight", HideoutPerkBranch.Scavenger, "SCAVENGER", 2, 0, 3, 5, "scav_wide_sight", "skill_farSight",
                    "FARSIGHT", "FAR-LOOK + CURSOR", "LONGER FAR-LOOK CAMERA, WIDER CURSOR SIGHT",
                    m => m.FarsightUnlocked = true),
                Skill("scav_early_intercept", HideoutPerkBranch.Scavenger, "SCAVENGER", 2, 1, 3, 7, "scav_quick_exit", "skill_perception1",
                    "EARLY INTERCEPT", "RADIO -45s, +5% LOOT", "RADIO CACHE 45s EARLIER, +5% HIGH-VALUE LOOT",
                    m => { m.LastTransmissionLeadBonusSeconds += 45f; m.BonusHighValueContainerWeight += 5; },
                    legacyBranchId: ScavengerBranchId, legacyRank: 3),
                Skill("scav_night_stalker", HideoutPerkBranch.Scavenger, "SCAVENGER", 2, 2, 3, 5, "scav_deep_pockets", "skill_nightVision",
                    "NIGHT RUNNER", "-35% BATTERY, +1 NIGHT", "-35% LIGHT BATTERY DRAIN, +1 RAW ESSENCE ON NIGHT EXTRACT",
                    m => { m.ElectricityDrainMultiplier *= 0.65f; m.BonusNightRawEssence += 1; }),
                Skill("scav_forager", HideoutPerkBranch.Scavenger, "SCAVENGER", 3, 2, 4, 7, "scav_night_stalker", "skill_cook",
                    "DISTILLATION", "BATCH +2, +1 OUTPUT", "OVEN BATCH +2 (MAX 6), +1 BONUS COOKED ESSENCE PER BATCH",
                    m => { m.BonusCookBatchSize += 2; m.BonusCookEssenceOutput += 1; }),
                Skill("scav_third_eye", HideoutPerkBranch.Scavenger, "SCAVENGER", 4, 1, 5, 11, "scav_early_intercept", "skill_thirdEye",
                    "THIRD EYE", "[X] 360° + SCAN, +8%", "+8% HIGH-VALUE LOOT, [X] 360° VISION + HOSTILE SCAN 14s (2/OP)",
                    m => { m.BonusHighValueContainerWeight += 8; m.ActiveThirdEyeUnlocked = true; },
                    isCapstone: true, activeHotkey: "X"),

                // ---- BRANCH 4: ENGINEER (9 nodes) ----
                Skill("eng_fuel_efficiency", HideoutPerkBranch.Engineer, "ENGINEER", 0, 1, 1, 2, null, "skill_electrician",
                    "FUEL EFFICIENCY", "-25% GEN FUEL", "-25% GENERATOR FUEL COSTS",
                    m => m.FuelCostMultiplier *= 0.75f,
                    legacyBranchId: EngineerBranchId, legacyRank: 1),
                Skill("eng_workshop", HideoutPerkBranch.Engineer, "ENGINEER", 1, 0, 2, 3, "eng_fuel_efficiency", "skill_carefulStep",
                    "FIELD MECHANIC", "-15% REPAIR, -20% INS", "-15% HIDEOUT REPAIR COSTS, -20% INSURANCE FEE",
                    m => { m.BonusRepairDiscountFraction += 0.15f; m.InsuranceFeeMultiplier *= 0.80f; }),
                Skill("eng_reserve_tank", HideoutPerkBranch.Engineer, "ENGINEER", 1, 1, 2, 4, "eng_fuel_efficiency", "skill_narrowerFOV",
                    "RESERVE TANK", "+30 TANK, +30% BARR", "+30 TANK CAPACITY, +30% BARRICADE HP",
                    m => { m.BonusGeneratorCapacity += 30; m.BarricadeHpMultiplier += 0.30f; },
                    legacyBranchId: EngineerBranchId, legacyRank: 2),
                Skill("eng_security_grid", HideoutPerkBranch.Engineer, "ENGINEER", 1, 2, 2, 4, "eng_fuel_efficiency", "skill_nightShadows",
                    "SECURITY GRID", "-30% DEV FUEL, +30% RNG", "-30% DEVICE SIEGE FUEL, +30% CAMERA & SHOCK RANGE",
                    m => { m.SecurityDeviceFuelMultiplier *= 0.70f; m.SecurityDeviceRangeMultiplier += 0.30f; }),
                Skill("eng_quiet_ops", HideoutPerkBranch.Engineer, "ENGINEER", 2, 0, 3, 5, "eng_workshop", "skill_ninja",
                    "COLD TRAIL", "-20% HEAT, +15% INS", "-20% RAID HEAT GAIN, +15% INSURANCE RECOVERY",
                    m => { m.HeatGainMultiplier *= 0.80f; m.BonusInsuranceRecoveryPercent += 15; }),
                Skill("eng_hardened_grid", HideoutPerkBranch.Engineer, "ENGINEER", 2, 1, 3, 7, "eng_reserve_tank", "skill_vigilant",
                    "HARDENED GRID", "+30 TANK, -20% SIEGE", "+30 TANK CAPACITY, -20% SIEGE FUEL BURN, +15% POST-SIEGE MEND",
                    m =>
                    {
                        m.BonusGeneratorCapacity += 30;
                        m.SiegeFuelDrainMultiplier *= 0.80f;
                        m.PostSiegeBarricadeRepairFraction += 0.15f;
                    },
                    legacyBranchId: EngineerBranchId, legacyRank: 3),
                Skill("eng_trap_smith", HideoutPerkBranch.Engineer, "ENGINEER", 2, 2, 3, 6, "eng_security_grid", "skill_poisonVulnerability",
                    "TRAPSMITH", "-35% WINDER, +15 SHOCK", "-35% TRAP WINDER TIME, +15 SHOCK WIRE DMG",
                    m => { m.TrapWinderTimeMultiplier *= 0.65f; m.BonusShockWireDamage += 15; }),
                Skill("eng_auxiliary_tank", HideoutPerkBranch.Engineer, "ENGINEER", 3, 2, 4, 7, "eng_trap_smith", "skill_lessStamina",
                    "AUXILIARY TANK", "+60 TANK, -15% SIEGE", "+60 TANK CAPACITY, -15% SIEGE FUEL BURN",
                    m => { m.BonusGeneratorCapacity += 60; m.SiegeFuelDrainMultiplier *= 0.85f; }),
                Skill("eng_fortress_core", HideoutPerkBranch.Engineer, "ENGINEER", 4, 1, 5, 11, "eng_hardened_grid", "skill_moth",
                    "MOTH SANCTUARY", "+25% BARR, +3 HP/s LIGHT", "+25% BARRICADE HP, +15% POST-SIEGE MEND, +3 HP/s NEAR LIGHTS IN SIEGE",
                    m =>
                    {
                        m.BarricadeHpMultiplier += 0.25f;
                        m.PostSiegeBarricadeRepairFraction += 0.15f;
                        m.MothLightHealingPerSecond += 3f;
                    },
                    isCapstone: true),

                // ---- BRANCH 5: COMMAND (9 nodes) ----
                Skill("cmd_drill", HideoutPerkBranch.Command, "COMMAND", 0, 1, 1, 2, null, "skill_friendOfTheForest",
                    "SQUAD DRILL", "+15% SQUAD HP, +1 XP", "+15% SQUAD MAX HP, +1 TRAINING XP",
                    m => { m.SquadHealthMultiplier += 0.15f; m.BonusTrainingExperience += 1; }),
                Skill("cmd_fire_discipline", HideoutPerkBranch.Command, "COMMAND", 1, 0, 2, 4, "cmd_drill", "skill_accuracy",
                    "FIRE DISCIPLINE", "-20% SPREAD, -15% RATE", "-20% SQUAD SPREAD, -15% SQUAD SHOT INTERVAL",
                    m => { m.SquadSpreadMultiplier *= 0.80f; m.SquadFireIntervalMultiplier *= 0.85f; }),
                Skill("cmd_pack_mules", HideoutPerkBranch.Command, "COMMAND", 1, 1, 2, 4, "cmd_drill", "skill_inventoryPlus",
                    "PACK MULES", "+2 BAGS, -30% SEARCH", "+2 SQUAD LOOT BAG SLOTS, -30% SQUAD SEARCH TIME",
                    m => { m.BonusSquadBagStacks += 2; m.SquadSearchSpeedMultiplier *= 0.70f; }),
                Skill("cmd_field_triage", HideoutPerkBranch.Command, "COMMAND", 1, 2, 2, 4, "cmd_drill", "skill_weakHealthRegeneration",
                    "FIELD TRIAGE", "+20s DOWN, +40% HEAL", "+20s SQUAD DOWN TIME, +40% SQUAD SELF-HEAL",
                    m => { m.BonusSquadDownSeconds += 20f; m.SquadHealingMultiplier += 0.40f; }),
                Skill("cmd_expeditions", HideoutPerkBranch.Command, "COMMAND", 2, 0, 3, 6, "cmd_fire_discipline", "skill_navigator",
                    "LONG PATROL", "+1 TRIP, -25% RISK", "+1 TRIP FINDS, -25% TRIP WOUND & MISSING ODDS",
                    m => { m.BonusTripFinds += 1; m.TripRiskMultiplier *= 0.75f; }),
                Skill("cmd_mycology", HideoutPerkBranch.Command, "COMMAND", 2, 1, 3, 6, "cmd_pack_mules", "skill_mushroomHealing",
                    "MYCOLOGY", "+1 FARM, +10% MEALS", "+1 MUSHROOM BED YIELD, +10% MEAL HP BONUS",
                    m => { m.BonusFarmYield += 1; m.BonusMealHealthPercent += 10; }),
                Skill("cmd_quartermaster", HideoutPerkBranch.Command, "COMMAND", 2, 2, 3, 6, "cmd_field_triage", "skill_moreHealth",
                    "FAST RECOVERY", "-1 WOUND, +1 SCAV", "-1 RAID WOUND RECOVERY, +1 HOME SCAVENGE FIND",
                    m => { m.BonusWoundRecoveryRaids += 1; m.BonusHomeScavengeFinds += 1; }),
                Skill("cmd_warden", HideoutPerkBranch.Command, "COMMAND", 3, 0, 4, 8, "cmd_expeditions", "skill_vigilant",
                    "HOME GUARD", "+4 GUARD HEAT, +1 REP", "+4 GUARD HEAT RELIEF EACH, +1 HOME BARRICADE REPAIR PER MAN",
                    m => { m.BonusGuardHeatRelief += 4; m.BonusAwayRepairs += 1; }),
                Skill("cmd_vanguard", HideoutPerkBranch.Command, "COMMAND", 4, 1, 5, 11, "cmd_mycology", "skill_strong",
                    "VANGUARD", "+20% HP, +15% DMG, +1 XP", "+20% SQUAD MAX HP, +15% SQUAD DMG, +1 EXTRA RAID XP PER MAN",
                    m => { m.SquadHealthMultiplier += 0.20f; m.SquadDamageMultiplier += 0.15f; m.BonusRaidExperiencePerMan += 1; },
                    isCapstone: true)
            };
        }
    }
}
