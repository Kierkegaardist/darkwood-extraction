using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public sealed class QuestClaimResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int CreditsEarned { get; set; }
        public int StandingEarned { get; set; }
        public int MerchantTrustEarned { get; set; }
        public int RawEssenceEarned { get; set; }
        public string UnlockedFlag { get; set; } = string.Empty;
        public string BonusItemName { get; set; } = string.Empty;
    }

    /// <summary>
    /// The questline of each merchant. Raids and sieges advance the active step when they are settled; this service
    /// pays for finished steps. The active step is always the first unclaimed one, so nothing needs to be saved
    /// before the first progress, and a step starts from zero once the one before it is claimed.
    /// </summary>
    public sealed class QuestlineService
    {
        private const string Busy = "Quest rewards wait until the raid or siege is resolved.";

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public QuestlineService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        /// <summary>Null when the questline is finished or unknown. The progress is a copy and never null.</summary>
        public QuestlineStepDefinition GetActiveStep(CampaignProfile profile, string merchantId, out MerchantQuestProgress progress)
        {
            var line = ContractProgressEvaluator.FindQuestline(_catalog, merchantId);
            var step = ContractProgressEvaluator.GetActiveQuestStep(profile, line, out progress);
            if (line == null)
                progress.MerchantId = merchantId ?? string.Empty;
            return step;
        }

        /// <param name="home">The live inventory; the saved one is used when it is null.</param>
        public bool CanClaim(CampaignProfile profile, HomeInventorySnapshot home, string merchantId, out string reason)
        {
            reason = Refusal(profile, home, GetActiveStep(profile, merchantId, out var progress), progress);
            return reason.Length == 0;
        }

        /// <summary>Hands over the goods, pays the reward and opens the next step in one write, or changes nothing.</summary>
        public QuestClaimResult ClaimStep(string merchantId, string stepId, HomeInventorySnapshot home)
        {
            var profile = _store.Current;
            var step = GetActiveStep(profile, merchantId, out var progress);
            var refusal = Refusal(profile, home, step, progress);
            if (step != null && !string.Equals(step.Contract.ContractId, stepId, StringComparison.OrdinalIgnoreCase))
                refusal = "That quest step is no longer active."; // a second click must not claim the step after it
            if (refusal.Length > 0)
                return Fail(refusal);

            var contract = step.Contract;
            var updated = profile.Clone();
            if (home != null)
                updated.HomeInventory = CopyHome(profile, home, _catalog);
            if (contract.Kind == ContractObjectiveKind.DeliverItems
                && !ProfileTransaction.TakeOwnedFromStorage(updated.HomeInventory, contract.TargetItemTypeId, Math.Max(1, contract.TargetCount), _catalog))
                return Fail("The items are no longer there.");

            var result = new QuestClaimResult
            {
                Success = true,
                CreditsEarned = Math.Max(0, contract.RewardCredits),
                StandingEarned = Math.Max(0, contract.RewardStanding),
                RawEssenceEarned = Math.Max(0, step.RewardRawEssence),
                UnlockedFlag = contract.GrantsFlag ?? string.Empty
            };
            updated.Credits = (int)Math.Min(int.MaxValue, (long)updated.Credits + result.CreditsEarned);
            updated.Standing = (int)Math.Min(int.MaxValue, (long)updated.Standing + result.StandingEarned);
            // Every finished step earns some trust, even one that pays no standing.
            result.MerchantTrustEarned = MerchantTrustPolicy.IsKnownMerchant(merchantId) ? Math.Max(1, result.StandingEarned) : 0;
            MerchantTrustPolicy.Adjust(updated, merchantId, result.MerchantTrustEarned);
            updated.Hideout.RawEssence = (int)Math.Min(int.MaxValue, (long)updated.Hideout.RawEssence + result.RawEssenceEarned);
            if (contract.BonusItemAmount > 0 && !string.IsNullOrEmpty(contract.BonusItemTypeId))
            {
                var bonus = new SerializedItem { TypeId = contract.BonusItemTypeId, Amount = contract.BonusItemAmount };
                if (ProfileTransaction.Place(bonus, _catalog, updated.HomeInventory.Stash) > 0)
                    updated.OverflowItems.Add(bonus);
                result.BonusItemName = DisplayName(contract.BonusItemTypeId);
            }
            ContractProgressEvaluator.GrantFlag(updated, contract.GrantsFlag);
            ContractProgressEvaluator.CompleteQuestStep(updated, ContractProgressEvaluator.FindQuestline(_catalog, merchantId), contract.ContractId);
            RecoveryKitPolicy.ClearConsumedKit(updated);

            result.Message = Describe(contract.Title, result);
            var saved = ProfileTransaction.Commit(_store, profile, updated, result.Message);
            return saved.Success ? result : Fail(saved.Message);
        }

        /// <summary>
        /// Titles of the steps that the raid in progress has just finished, for a toast. Nothing is changed: the
        /// saved progress only moves when the raid is settled. Steps that need an extraction count once there is one.
        /// </summary>
        public IReadOnlyList<string> CheckNewlyCompletedSteps(CampaignProfile profile, CapturedRaidFacts facts)
        {
            var titles = new List<string>();
            if (profile == null || facts == null)
                return titles;
            var known = facts.Clone();
            if (string.IsNullOrEmpty(known.SectorId))
                known.SectorId = profile.ActiveRun?.SectorId ?? string.Empty;
            foreach (var line in ContractProgressEvaluator.Questlines(_catalog))
            {
                var contract = ContractProgressEvaluator.GetActiveQuestStep(profile, line, out var progress)?.Contract;
                if (contract == null || !ContractProgressEvaluator.IsQuestStepOpen(profile, contract)
                    || (string.IsNullOrEmpty(known.ExtractionKind) && NeedsExtraction(contract.Kind)))
                    continue;
                var target = Math.Max(1, contract.TargetCount);
                var gain = ContractProgressEvaluator.ComputeRaidProgressDelta(contract, known, RunOutcomeKind.Extracted);
                if (progress.Progress < target && (long)progress.Progress + gain >= target)
                    titles.Add(contract.Title);
            }
            return titles;
        }

        private static bool NeedsExtraction(ContractObjectiveKind kind)
        {
            return kind == ContractObjectiveKind.ExtractSector || kind == ContractObjectiveKind.ExtractNightfall || kind == ContractObjectiveKind.ExtractShortcut;
        }

        /// <summary>Empty when the step can be claimed.</summary>
        private string Refusal(CampaignProfile profile, HomeInventorySnapshot home, QuestlineStepDefinition step, MerchantQuestProgress progress)
        {
            if (profile == null)
                return "No campaign is loaded.";
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return Busy;
            if (step == null)
                return progress.Completed ? "This questline is complete." : "This merchant has no quest for you.";
            var contract = step.Contract;
            if (!ContractProgressEvaluator.IsQuestStepOpen(profile, contract))
                return "You have not earned enough trust for this quest yet.";

            var target = Math.Max(1, contract.TargetCount);
            if (contract.Kind != ContractObjectiveKind.DeliverItems)
                return progress.Progress >= target ? string.Empty : $"Objective not met yet: {Math.Max(0, progress.Progress)} of {target}.";
            var owned = ProfileTransaction.CountOwnedInStorage(home ?? profile.HomeInventory, contract.TargetItemTypeId, _catalog);
            return owned >= target ? string.Empty
                : $"{owned} of {target} {DisplayName(contract.TargetItemTypeId)} in the stash. Issued recovery gear does not count.";
        }

        private static string Describe(string title, QuestClaimResult result)
        {
            var rewards = new List<string>();
            if (result.CreditsEarned > 0) rewards.Add($"+{result.CreditsEarned} credits");
            if (result.StandingEarned > 0) rewards.Add($"+{result.StandingEarned} standing");
            if (result.RawEssenceEarned > 0) rewards.Add($"+{result.RawEssenceEarned} raw essence");
            if (result.BonusItemName.Length > 0) rewards.Add(result.BonusItemName);
            if (result.UnlockedFlag.Length > 0) rewards.Add("new goods for sale");
            return $"{title} complete" + (rewards.Count > 0 ? ": " + string.Join(", ", rewards) : string.Empty) + ".";
        }

        private string DisplayName(string typeId)
        {
            return _catalog.FindItem(typeId)?.DisplayName ?? typeId;
        }

        private static QuestClaimResult Fail(string message)
        {
            return new QuestClaimResult { Message = message };
        }

        /// <summary>A repaired copy of the live inventory whose instance ids are not used anywhere else in the campaign.</summary>
        internal static HomeInventorySnapshot CopyHome(CampaignProfile profile, HomeInventorySnapshot home, ContentCatalog catalog)
        {
            var ids = InventoryOperations.EnumerateItems(profile.SecurePouch)
                .Concat(profile.OverflowItems ?? new List<SerializedItem>())
                .Concat(InventoryOperations.EnumerateReserved(profile))
                .Select(i => i?.InstanceId)
                .Where(id => !string.IsNullOrEmpty(id));
            return InventoryOperations.Sanitize(home, catalog.Balance, new HashSet<string>(ids, StringComparer.Ordinal));
        }
    }
}
