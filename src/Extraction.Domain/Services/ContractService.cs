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
    /// <summary>
    /// The contract board. Raid objectives are advanced when a raid is settled; this service hands contracts out,
    /// pays for them and swaps them. Contracts drawn from the same seed are identical down to their instance id, so
    /// a board that was filled for display but not saved is filled the same way again.
    /// </summary>
    public sealed class ContractService : IContractService
    {
        private const int MaxHistory = 200;
        private const string RaidMessage = "The contract board is closed while a raid is unresolved.";

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public ContractService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        public IReadOnlyList<ContractProgressEntry> GetActiveContracts(CampaignProfile profile)
        {
            return (profile?.Contracts?.ActiveContracts ?? new List<ContractProgressEntry>()).Where(c => c != null).ToList();
        }

        /// <summary>Changes the given profile, but does not save it.</summary>
        public void EnsureContractsPopulated(CampaignProfile profile)
        {
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));
            var board = profile.Contracts ?? (profile.Contracts = new ContractBoardState());
            if (board.ActiveContracts == null)
                board.ActiveContracts = new List<ContractProgressEntry>();

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            board.ActiveContracts.RemoveAll(c => c == null || c.Claimed || _catalog.FindContract(c.ContractId) == null
                || (IsFinished(profile, _catalog.FindContract(c.ContractId)) && !IsOwedReward(profile, c)) || !seen.Add(c.ContractId));
            while (board.ActiveContracts.Count < _catalog.Contracts.MaxActiveContracts)
            {
                var next = Draw(profile, null);
                if (next == null)
                    break; // fewer contracts are unlocked than there are slots
                board.ActiveContracts.Add(next);
            }
        }

        public bool CanTurnIn(CampaignProfile profile, ContractProgressEntry entry, out string reason)
        {
            var definition = _catalog.FindContract(entry?.ContractId);
            if (profile == null || definition == null || entry.Claimed)
            {
                reason = "That contract is no longer available.";
                return false;
            }

            if (definition.Kind == ContractObjectiveKind.DeliverItems)
            {
                var needed = Math.Max(1, definition.TargetCount);
                var owned = ProfileTransaction.CountOwnedIn(profile.HomeInventory?.Stash, definition.TargetItemTypeId, _catalog);
                reason = owned >= needed ? string.Empty
                    : $"{owned} of {needed} {DisplayName(definition.TargetItemTypeId)} in the stash. Issued recovery gear and nearly empty cans do not count.";
                return owned >= needed;
            }

            var target = Math.Max(1, entry.Target);
            var done = entry.Completed || entry.Progress >= target;
            reason = done ? string.Empty : $"Objective not met yet: {entry.Progress} of {target}.";
            return done;
        }

        public TradeResult TurnInContract(string contractInstanceId)
        {
            if (!TryOpen(contractInstanceId, out var profile, out var updated, out var index, out var failure))
                return failure;
            var entry = updated.Contracts.ActiveContracts[index];
            if (!CanTurnIn(updated, entry, out var reason))
                return ProfileTransaction.Fail(profile, reason);

            var definition = _catalog.FindContract(entry.ContractId);
            if (definition.Kind == ContractObjectiveKind.DeliverItems
                && !ProfileTransaction.TakeOwnedFrom(updated.HomeInventory.Stash, definition.TargetItemTypeId, Math.Max(1, definition.TargetCount), _catalog))
                return ProfileTransaction.Fail(profile, "The items are no longer there.");

            updated.Credits = (int)Math.Min(int.MaxValue, (long)updated.Credits + Math.Max(0, definition.RewardCredits));
            updated.Standing += Math.Max(0, definition.RewardStanding);
            if (definition.RewardStanding > 0 && FactionStandingPolicy.IsKnownFaction(definition.IssuerMerchantId))
                FactionStandingPolicy.Adjust(updated, definition.IssuerMerchantId, definition.RewardStanding);
            if (definition.BonusItemAmount > 0 && !string.IsNullOrEmpty(definition.BonusItemTypeId))
            {
                var bonus = new SerializedItem { TypeId = definition.BonusItemTypeId, Amount = definition.BonusItemAmount };
                if (ProfileTransaction.Place(bonus, _catalog, updated.HomeInventory.Stash) > 0)
                    updated.OverflowItems.Add(bonus);
            }

            ContractProgressEvaluator.GrantFlag(updated, definition.GrantsFlag); // before the next draw, which it may unlock a contract for

            var board = updated.Contracts;
            board.CompletedHistory.Add(definition.ContractId);
            if (board.CompletedHistory.Count > MaxHistory)
                board.CompletedHistory.RemoveRange(0, board.CompletedHistory.Count - MaxHistory);
            Replace(updated, index, Draw(updated, definition.ContractId));
            EnsureContractsPopulated(updated); // a pool too small for a different contract offers the same one again

            return ProfileTransaction.Commit(_store, profile, updated,
                $"{definition.Title} complete: +{definition.RewardCredits} credits, +{definition.RewardStanding} standing.");
        }

        public TradeResult RerollContract(string contractInstanceId)
        {
            if (!TryOpen(contractInstanceId, out var profile, out var updated, out var index, out var failure))
                return failure;
            if (updated.Contracts.ActiveContracts[index].Completed)
                return ProfileTransaction.Fail(profile, "Completed contracts cannot be rerolled.");
            if (_catalog.FindContract(updated.Contracts.ActiveContracts[index].ContractId).OneTime)
                return ProfileTransaction.Fail(profile, "Priority contracts cannot be rerolled.");
            var cost = Math.Max(0, _catalog.Contracts.RerollCost);
            if (profile.Credits < cost)
                return ProfileTransaction.Fail(profile, $"Not enough credits: {cost} needed, {profile.Credits} available.");

            var next = Draw(updated, updated.Contracts.ActiveContracts[index].ContractId);
            if (next == null)
                return ProfileTransaction.Fail(profile, "There is no other contract to offer right now.");
            Replace(updated, index, next);
            updated.Credits -= cost;
            return ProfileTransaction.Commit(_store, profile, updated, $"New contract: {_catalog.FindContract(next.ContractId).Title}.");
        }

        /// <summary>Prepares a copy of the current profile with a full board and finds the contract in it.</summary>
        private bool TryOpen(string instanceId, out CampaignProfile profile, out CampaignProfile updated, out int index, out TradeResult failure)
        {
            updated = null;
            index = -1;
            profile = _store.Current;
            if (!ProfileTransaction.CanBegin(profile, RaidMessage, out failure))
                return false;

            updated = profile.Clone();
            EnsureContractsPopulated(updated);
            index = string.IsNullOrEmpty(instanceId) ? -1
                : updated.Contracts.ActiveContracts.FindIndex(c => string.Equals(c.InstanceId, instanceId, StringComparison.Ordinal));
            if (index >= 0)
                return true;
            failure = ProfileTransaction.Fail(profile, "That contract is no longer on the board.");
            return false;
        }

        private static void Replace(CampaignProfile profile, int index, ContractProgressEntry next)
        {
            var active = profile.Contracts.ActiveContracts;
            if (next == null)
                active.RemoveAt(index);
            else
                active[index] = next;
        }

        /// <summary>
        /// Picks an unlocked contract that is not on the board, or null. An unfinished one-time contract always comes
        /// first, so progression never waits for luck. Otherwise only the least often completed ones are in the draw: some deliveries pay more than a merchant charges for the goods, so if they could come straight
        /// back they would be an endless source of credits that never needs a raid.
        /// </summary>
        private ContractProgressEntry Draw(CampaignProfile profile, string excludedId)
        {
            var board = profile.Contracts;
            var taken = new HashSet<string>(board.ActiveContracts.Select(c => c.ContractId), StringComparer.OrdinalIgnoreCase);
            if (excludedId != null)
                taken.Add(excludedId);
            var available = (_catalog.Contracts?.Contracts ?? new List<ContractDefinition>())
                .Where(d => !string.IsNullOrEmpty(d?.ContractId) && IsUnlocked(profile, d) && !taken.Contains(d.ContractId))
                .ToList();
            var priority = available.FirstOrDefault(d => d.OneTime);
            var candidates = priority != null ? new List<ContractDefinition> { priority } : available
                .GroupBy(d => board.CompletedHistory.Count(id => string.Equals(id, d.ContractId, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(g => g.Key)
                .FirstOrDefault()?.ToList();
            if (candidates == null)
                return null;

            var seed = unchecked((uint)board.RerollSeed);
            board.RerollSeed = unchecked(board.RerollSeed + 1);
            var definition = candidates[(int)(Scramble(seed) % (uint)candidates.Count)];
            return new ContractProgressEntry
            {
                ContractId = definition.ContractId,
                InstanceId = $"{definition.ContractId}-{seed:x8}",
                Target = Math.Max(1, definition.TargetCount)
            };
        }

        /// <summary>Spreads consecutive seeds evenly. System.Random is not guaranteed to agree between runtimes.</summary>
        private static uint Scramble(uint value)
        {
            unchecked
            {
                value ^= value >> 16;
                value *= 0x85ebca6b;
                value ^= value >> 13;
                value *= 0xc2b2ae35;
                return value ^ (value >> 16);
            }
        }

        /// <summary>The campaign flag decides, because the completion history is trimmed.</summary>
        private static bool IsFinished(CampaignProfile profile, ContractDefinition d)
        {
            return d.OneTime && ContractProgressEvaluator.IsFlagUnlocked(profile, d.GrantsFlag);
        }

        /// <summary>
        /// A quest may grant the same flag as a one-time contract, and one raid can finish both. Claiming the quest
        /// first must not take the finished contract, and its reward, off the board.
        /// </summary>
        private bool IsOwedReward(CampaignProfile profile, ContractProgressEntry entry)
        {
            if (!entry.Completed || profile.Contracts.CompletedHistory?.Contains(entry.ContractId, StringComparer.OrdinalIgnoreCase) == true)
                return false;
            var flag = _catalog.FindContract(entry.ContractId).GrantsFlag;
            var claimed = new HashSet<string>((profile.Questlines ?? new List<MerchantQuestProgress>())
                .Where(q => q?.CompletedStepIds != null).SelectMany(q => q.CompletedStepIds), StringComparer.OrdinalIgnoreCase);
            return ContractProgressEvaluator.Questlines(_catalog).SelectMany(ContractProgressEvaluator.Steps)
                .Any(s => string.Equals(s.Contract.GrantsFlag, flag, StringComparison.Ordinal) && claimed.Contains(s.Contract.ContractId));
        }

        private bool IsUnlocked(CampaignProfile profile, ContractDefinition d)
        {
            if (d == null || d.MinStanding > profile.Standing || IsFinished(profile, d)
                || !ContractProgressEvaluator.AreRequiredFlagsMet(profile, d.RequiredFlags))
                return false;
            return string.IsNullOrEmpty(d.SectorId) || SectorUnlockPolicy.IsUnlocked(profile, _catalog.FindRaid(d.SectorId));
        }

        private string DisplayName(string typeId)
        {
            return _catalog.FindItem(typeId)?.DisplayName ?? typeId;
        }
    }
}
