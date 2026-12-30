using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public static class RaidSettlementCalculator
    {
        private const int StandingBonusHvt = 1;
        private const int MaxRawEssencePerExtraction = 2;
        private const int MaxHeat = 100;
        private const int DefaultSectorHeat = 25;
        private const int HeatBonus = 10;

        /// <summary>
        /// Settles the active run and returns the updated copy of the profile: inventory, contracts, standing,
        /// merchant rotation and history all change together or not at all. A run already in the history is
        /// returned unchanged together with its recorded summary, so calling this twice is harmless.
        /// </summary>
        public static CampaignProfile Settle(CampaignProfile profile, string runId, ContentCatalog catalog, out RaidSummaryReport report)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            if (profile.ActiveSiege != null)
                throw new InvalidRunTransitionException($"Run '{runId}' cannot be settled while siege '{profile.ActiveSiege.SiegeId}' is {profile.ActiveSiege.Status}.");

            var record = FindRecord(profile, runId);
            if (record != null)
            {
                report = ReportFromRecord(record, catalog);
                // Only the latest run still says who is visiting now.
                if (record.Outcome != RunOutcomeKind.Refunded && ReferenceEquals(record, profile.CompletedRuns[profile.CompletedRuns.Count - 1]))
                    report.NextMerchantName = MerchantName(profile.MerchantState?.ActiveMerchantId, catalog);
                return profile.Clone();
            }

            var run = profile.ActiveRun;
            if (run == null || !string.Equals(run.RunId, runId, StringComparison.Ordinal))
                throw new InvalidRunTransitionException($"Run '{runId}' is not the active run.");
            if (run.CapturedOutcome == RunOutcomeKind.None)
                throw new InvalidRunTransitionException($"Run '{runId}' has no captured outcome.");

            var updated = profile.Clone();
            updated.ActiveRun = null;
            FactionStandingPolicy.EnsureInitializedWithDefaults(updated);
            MerchantTrustPolicy.EnsureInitialized(updated, 0);
            // Bounties depend on who was Friendly during the raid, so this comes before its kills count.
            var preFriendly = new HashSet<string>(
                FactionStandingPolicy.All.Select(f => f.FactionId).Where(id => FactionStandingPolicy.IsFriendly(updated, id)),
                StringComparer.OrdinalIgnoreCase);
            var facts = ResolveFacts(run);
            var factionDeltas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (run.CapturedOutcome != RunOutcomeKind.Refunded)
                ApplyFactionKillPenalties(updated, facts, factionDeltas);
            var condition = RaidConditionService.Find(run.ConditionId);
            // Nothing at home waits for a visit, and nothing is gained by it but what was traded.
            var isVisit = run.CapturedOutcome == RunOutcomeKind.Extracted && BasePolicy.IsVisit(catalog.FindRaid(run.SectorId), facts);
            report = new RaidSummaryReport
            {
                IsVisit = isVisit,
                RunId = run.RunId,
                SectorDisplayName = SectorName(run.SectorId, catalog),
                Outcome = run.CapturedOutcome,
                SurvivalSeconds = run.SurvivalSeconds,
                ReachedNightfall = facts.NightfallReached,
                LootedLastTransmission = facts.LastTransmissionIntercepted,
                ExtractionPointName = run.ExtractionPointName ?? string.Empty,
                ExtractionKind = facts.ExtractionKind,
                PlayerKills = facts.PlayerAttributedKills,
                ScavKills = facts.ScavKills,
                MutantKills = facts.MutantKills,
                HvtDefeated = facts.HvtDefeated,
                HvtName = facts.HvtName,
                VaultsUnlocked = facts.VaultsUnlocked,
                VaultIdsUnlocked = facts.VaultIdsUnlocked,
                ConditionId = condition.ConditionId,
                ConditionDisplayName = condition.DisplayName,
                Notes = run.FailureReason ?? string.Empty
            };

            // Before this run can add a delivery of its own, which must not come any closer by the death that caused it.
            if (!isVisit && (run.CapturedOutcome == RunOutcomeKind.Extracted || run.CapturedOutcome == RunOutcomeKind.KilledInAction))
            {
                RaidInsurancePolicy.Tick(updated);
                // Abandoning must not double as a free way to change the conditions.
                updated.ConditionEpoch++;
            }

            HealthPolicy.AfterRaid(updated.Hideout, run.CapturedOutcome, facts.Health);
            var standing = 0;
            switch (run.CapturedOutcome)
            {
                case RunOutcomeKind.Extracted:
                    var survivors = RecoveryKitPolicy.ReclaimIssuedItems(run.CapturedInventory, out var reclaimed);
                    report.ReclaimedIssuedCount = reclaimed;
                    report.RecoveredItems = Lines(InventoryOperations.EnumerateItems(survivors), catalog);
                    report.EstimatedHaulValue = report.RecoveredItems.Sum(l => l.EstimatedValue);
                    foreach (var item in InventoryOperations.EnumerateItems(survivors))
                    {
                        // Once home, raid loot is ordinary property and may stack with bought items.
                        if (item.Origin == ItemOrigin.FoundInRaid)
                            item.Origin = ItemOrigin.Standard;
                    }
                    BringHome(updated, survivors, catalog);
                    // The floor stands in for a pouch that was not captured. An item that is also among the
                    // survivors was taken out of the pouch, so it must not come back twice.
                    var brought = run.CapturedSecurePouch ?? Without(run.SecurePouchFloor, run.CapturedInventory);
                    ReturnPouch(updated, brought, true, catalog, report);
                    BringBags(updated, facts, catalog, report);
                    if (isVisit)
                        break;
                    updated.TotalExtractions++;
                    HideoutTrophyPolicy.RecordExtraction(updated, run.SectorId, facts);
                    standing = catalog.Trader.StandingPerExtraction
                        + (facts.LastTransmissionIntercepted ? catalog.Trader.StandingBonusLastTransmission : 0)
                        + (facts.NightfallReached ? catalog.Trader.StandingBonusNightExtraction : 0)
                        + (facts.HvtDefeated ? StandingBonusHvt : 0);
                    // What the ledger promised at deployment counts, on top of the essence limit.
                    if (!condition.CreditBonusRequiresNight || facts.NightfallReached)
                        report.CreditsDelta = Math.Max(0, run.ConditionCreditBonus);
                    report.FactionBountyCredits = ApplyRivalKillRewards(updated, run.SectorId, facts, preFriendly, catalog, factionDeltas);
                    report.CreditsDelta = (int)Math.Min(int.MaxValue, (long)report.CreditsDelta + report.FactionBountyCredits);
                    updated.Credits = (int)Math.Min(int.MaxValue, (long)updated.Credits + report.CreditsDelta);
                    report.RawEssenceEarned = RawEssenceFor(facts);
                    if (!condition.EssenceBonusRequiresNight || facts.NightfallReached)
                        report.RawEssenceEarned += Math.Max(0, run.ConditionEssenceBonus);
                    var nightBonus = facts.NightfallReached ? new OvenPerkService().ResolveModifiers(updated).BonusNightRawEssence : 0;
                    report.RawEssenceEarned += nightBonus;
                    updated.Hideout.RawEssence += report.RawEssenceEarned;
                    RaiseHeat(updated, run, facts, catalog, report);
                    break;

                case RunOutcomeKind.KilledInAction:
                case RunOutcomeKind.Abandoned:
                    var lost = RecoveryKitPolicy.ReclaimIssuedItems(run.DeployedLoadout, out var reclaimedLost);
                    report.ReclaimedIssuedCount = reclaimedLost;
                    // Abandoning keeps only what never left the pouch since deployment. Neither outcome may ever
                    // fall back to the pouch as deployed: that would bring back keys already used.
                    var kept = run.CapturedOutcome == RunOutcomeKind.KilledInAction
                        ? run.CapturedSecurePouch ?? run.SecurePouchFloor
                        : run.SecurePouchFloor;
                    var returned = ReturnPouch(updated, kept, false, catalog, report);
                    // What was deployed in the pouch and taken out is lost like the rest. Issued items are not the
                    // player's to lose, and ReturnPouch counts those it reclaims.
                    var sold = new HashSet<string>(facts.SoldInstanceIds ?? new List<string>(), StringComparer.Ordinal);
                    var gone = InventoryOperations.EnumerateItems(lost).Where(i => !sold.Contains(i.InstanceId ?? string.Empty)).ToList();
                    var deployed = gone
                        .Concat(InventoryOperations.EnumerateItems(run.DeployedSecurePouch).Where(i => !InventoryOperations.IsIssued(i) && !sold.Contains(i.InstanceId ?? string.Empty)));
                    report.LostItems = Lines(WithoutReturned(deployed, returned), catalog);
                    report.LostKitValue = report.LostItems.Sum(l => l.EstimatedValue);
                    if (run.CapturedOutcome == RunOutcomeKind.KilledInAction && run.Insurance != null)
                        report.InsuranceRecoveredCount = AddDelivery(updated, run, gone, returned);
                    if (run.CapturedOutcome == RunOutcomeKind.KilledInAction)
                    {
                        updated.TotalDeaths++;
                    }
                    else
                    {
                        updated.TotalAbandons++;
                        standing = -(int)Math.Round(Math.Abs(catalog.Balance.AbandonStandingPenalty));
                    }
                    break;

                case RunOutcomeKind.Refunded:
                    BringHome(updated, run.DeployedLoadout, catalog);
                    RestoreDeployedPouch(updated, run.DeployedSecurePouch, catalog);
                    // Every other outcome uses up the treatment that was deployed.
                    updated.Hideout.PreparedEmergencyTreatment |= run.EmergencyTreatmentDeployed;
                    if (run.EntryKeyEscrow != null)
                    {
                        // Last, so that the id is compared with everything else that came home.
                        var key = run.EntryKeyEscrow.Clone();
                        RequireOwnId(updated, key);
                        StoreAtHome(updated, key);
                        report.EntryKeyRefunded = true;
                    }
                    break;

                default:
                    throw new InvalidRunTransitionException($"Unknown outcome {run.CapturedOutcome}.");
            }

            if (run.CapturedOutcome != RunOutcomeKind.Refunded && facts.TradeCredits != 0)
            {
                var before = updated.Credits;
                updated.Credits = (int)Math.Max(0, Math.Min(int.MaxValue, (long)before + facts.TradeCredits));
                report.TradeCredits = updated.Credits - before;
                report.CreditsDelta = (int)Math.Min(int.MaxValue, (long)report.CreditsDelta + report.TradeCredits);
            }

            if (run.Insurance != null)
                ReportInsurance(updated, run, report);

            // Every outcome but a refund uses up the entry key.
            if (run.EntryKeyEscrow != null)
                report.EntryKeyConsumedName = ItemName(run.EntryKeyEscrow.TypeId, catalog);

            // A refunded run never happened: no contract progress, and the same merchant stays.
            if (run.CapturedOutcome != RunOutcomeKind.Refunded)
            {
                var timePassed = run.CapturedOutcome != RunOutcomeKind.Abandoned && !isVisit;
                report.PeopleUpdates = PeopleRoster.AfterRaid(updated, facts, run.RunId, timePassed,
                    catalog, run.CapturedOutcome == RunOutcomeKind.Extracted, report.Squad);
                report.WarUpdates = DiplomacyPolicy.AfterRaid(updated, facts, run.CapturedOutcome == RunOutcomeKind.Extracted, timePassed, catalog, factionDeltas);
                report.WarUpdates.AddRange(BasePolicy.AfterRaid(updated, facts, timePassed, catalog, factionDeltas));
                report.WarUpdates.AddRange(WarPolicy.AfterRaid(updated, facts, run.RunId, timePassed, catalog));
                report.WarUpdates.AddRange(BasePolicy.Appoint(updated, factionDeltas));
                var share = timePassed && run.CapturedOutcome == RunOutcomeKind.Extracted ? DiplomacyPolicy.PayShare(updated) : null;
                if (share != null)
                    report.WarUpdates.Add(share);
                PeopleRoster.Recount(report.PeopleUpdates, updated);
                if (timePassed)
                    report.WarUpdates.AddRange(DiplomacyPolicy.Broadcast(updated, run.RunId, catalog));
                // Issued items left at home are not touched, and keep their kit active so it cannot be claimed twice.
                updated.ActiveRecoveryKitId = InventoryOperations.EnumerateOwned(updated)
                    .FirstOrDefault(InventoryOperations.IsIssued)?.IssuedKitId ?? string.Empty;
                if (!isVisit)
                {
                    AdvanceContracts(updated, facts, run.CapturedOutcome, catalog, report.ContractUpdates);
                    report.QuestUpdates = ContractProgressEvaluator.AdvanceQuestsAfterRaid(updated, facts, run.CapturedOutcome, catalog);
                }
                // Abandoning must not double as a free way to swap the merchant.
                if (timePassed)
                    AdvanceMerchant(updated.MerchantState, catalog);
                report.NextMerchantName = MerchantName(updated.MerchantState.ActiveMerchantId, catalog);
            }

            updated.Standing = Math.Max(0, profile.Standing + standing);
            report.StandingDelta = updated.Standing - profile.Standing;
            report.FactionStandingDeltas = new Dictionary<string, int>(factionDeltas, StringComparer.OrdinalIgnoreCase);
            report.HeatAfter = updated.Hideout.Heat;

            updated.CompletedRuns.Add(new CompletedRunRecord
            {
                RunId = run.RunId,
                SectorId = run.SectorId,
                Outcome = run.CapturedOutcome,
                SurvivalSeconds = run.SurvivalSeconds,
                EstimatedHaulValue = report.EstimatedHaulValue,
                LostKitValue = report.LostKitValue,
                StandingDelta = report.StandingDelta,
                RecoveredItemCount = report.RecoveredItems.Sum(l => l.Amount),
                LostItemCount = report.LostItems.Sum(l => l.Amount),
                ReachedNightfall = report.ReachedNightfall,
                LootedLastTransmission = report.LootedLastTransmission,
                ExtractionPointName = report.ExtractionPointName,
                ExtractionKind = report.ExtractionKind,
                PlayerKills = report.PlayerKills,
                ScavKills = report.ScavKills,
                MutantKills = report.MutantKills,
                HvtDefeated = report.HvtDefeated,
                HvtName = report.HvtName,
                VaultsUnlocked = report.VaultsUnlocked,
                VaultIdsUnlocked = new List<string>(report.VaultIdsUnlocked),
                SecuredItemCount = report.SecuredItemCount,
                RawEssenceEarned = report.RawEssenceEarned,
                HeatDelta = report.HeatDelta,
                HeatAfter = report.HeatAfter,
                SiegeTriggered = report.SiegeTriggered,
                // Also kept for a refund, where the outcome says that the key came back.
                EntryKeyConsumedTypeId = run.EntryKeyEscrow?.TypeId ?? string.Empty,
                InsuranceFeePaid = report.InsuranceFeePaid,
                InsuranceRecoveredCount = report.InsuranceRecoveredCount,
                InsuranceEligibleCount = report.InsuranceEligibleCount,
                InsuranceStatus = report.InsuranceStatus,
                ConditionId = report.ConditionId,
                CreditsDelta = report.CreditsDelta,
                FactionBountyCredits = report.FactionBountyCredits,
                FactionStandingDeltas = new Dictionary<string, int>(factionDeltas, StringComparer.OrdinalIgnoreCase),
                CompletedUtc = DateTime.UtcNow
            });
            // At least the latest run must stay: it is what makes a repeated settlement recognisable.
            var excess = updated.CompletedRuns.Count - Math.Max(1, catalog.Balance.MaxCompletedRunHistory);
            if (excess > 0)
                updated.CompletedRuns.RemoveRange(0, excess);
            return updated;
        }

        public static CompletedRunRecord FindRecord(CampaignProfile profile, string runId)
        {
            return string.IsNullOrEmpty(runId)
                ? null
                : profile?.CompletedRuns?.LastOrDefault(r => string.Equals(r?.RunId, runId, StringComparison.Ordinal));
        }

        /// <summary>Rebuilds a summary from history. Item lines are not kept there, only totals.</summary>
        public static RaidSummaryReport ReportFromRecord(CompletedRunRecord record, ContentCatalog catalog)
        {
            var condition = RaidConditionService.Find(record.ConditionId);
            return new RaidSummaryReport
            {
                RunId = record.RunId,
                SectorDisplayName = SectorName(record.SectorId, catalog),
                Outcome = record.Outcome,
                SurvivalSeconds = record.SurvivalSeconds,
                ReachedNightfall = record.ReachedNightfall,
                LootedLastTransmission = record.LootedLastTransmission,
                ExtractionPointName = record.ExtractionPointName,
                ExtractionKind = record.ExtractionKind ?? string.Empty,
                PlayerKills = record.PlayerKills,
                ScavKills = record.ScavKills,
                MutantKills = record.MutantKills,
                HvtDefeated = record.HvtDefeated,
                HvtName = record.HvtName ?? string.Empty,
                VaultsUnlocked = record.VaultsUnlocked,
                VaultIdsUnlocked = new List<string>(record.VaultIdsUnlocked ?? new List<string>()),
                SecuredItemCount = record.SecuredItemCount,
                RawEssenceEarned = record.RawEssenceEarned,
                HeatDelta = record.HeatDelta,
                HeatAfter = record.HeatAfter,
                SiegeTriggered = record.SiegeTriggered,
                EntryKeyConsumedName = string.IsNullOrEmpty(record.EntryKeyConsumedTypeId) ? string.Empty : ItemName(record.EntryKeyConsumedTypeId, catalog),
                EntryKeyRefunded = record.Outcome == RunOutcomeKind.Refunded && !string.IsNullOrEmpty(record.EntryKeyConsumedTypeId),
                InsuranceFeePaid = record.InsuranceFeePaid,
                InsuranceRecoveredCount = record.InsuranceRecoveredCount,
                InsuranceEligibleCount = record.InsuranceEligibleCount,
                InsuranceStatus = record.InsuranceStatus ?? string.Empty,
                ConditionId = condition.ConditionId,
                ConditionDisplayName = condition.DisplayName,
                CreditsDelta = record.CreditsDelta,
                FactionBountyCredits = record.FactionBountyCredits,
                FactionStandingDeltas = new Dictionary<string, int>(record.FactionStandingDeltas ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase),
                EstimatedHaulValue = record.EstimatedHaulValue,
                LostKitValue = record.LostKitValue,
                StandingDelta = record.StandingDelta
            };
        }

        /// <summary>
        /// Takes the key that the sector uses up on entry out of the given home and returns it for the ledger; null
        /// if the sector needs none. The backpack comes first, then the hotbar, stash, furniture. A key in the secure
        /// pouch is never taken. Throws, changing nothing, when there is no key to take.
        /// </summary>
        public static SerializedItem TakeEntryKey(HomeInventorySnapshot home, SerializedInventory securePouch, string sectorId, ContentCatalog catalog)
        {
            var typeId = catalog?.FindRaid(sectorId)?.EntryKeyTypeId;
            if (string.IsNullOrEmpty(typeId))
                return null;

            var searched = new[] { home?.PlayerInventory, home?.Hotbar, home?.Stash }.Concat(InventoryOperations.EnumerateFurnitureInventories(home));
            foreach (var inventory in searched)
            {
                var slot = inventory?.Slots?.Where(s => IsEntryKey(s?.Item)).OrderBy(s => s.Index).FirstOrDefault();
                if (slot == null)
                    continue;
                var key = slot.Item.Clone();
                if (slot.Item.Amount == 1)
                {
                    inventory.Slots.Remove(slot);
                }
                else
                {
                    slot.Item.Amount--;
                    key.Amount = 1;
                    key.InstanceId = Guid.NewGuid().ToString("N"); // the rest of the stack keeps the old id
                }
                return key;
            }

            throw new InvalidOperationException(InventoryOperations.EnumerateItems(securePouch).Any(IsEntryKey)
                ? "Entry key is in your Secure Case. Move it to backpack or stash first."
                : $"Missing required entry key: {ItemName(typeId, catalog)}.");

            bool IsEntryKey(SerializedItem item) => !InventoryOperations.IsEmpty(item)
                && !InventoryOperations.IsIssued(item)
                && !item.IsRecipe
                && string.Equals(item.TypeId, typeId, StringComparison.Ordinal);
        }

        /// <summary>Passive essence comes only from notable feats (HVT, vault, nightfall), up to 2. Forage mushrooms for the rest.</summary>
        private static int RawEssenceFor(CapturedRaidFacts facts)
        {
            return Math.Min(MaxRawEssencePerExtraction,
                (facts.HvtDefeated ? 1 : 0)
                + (facts.VaultsUnlocked > 0 ? 1 : 0)
                + (facts.NightfallReached ? 1 : 0));
        }

        /// <summary>
        /// Coming home with loot draws attention. At the limit a siege is announced in the same change, because a
        /// campaign may never be at the limit without one. Which siege it is follows from the run id alone, so
        /// settling the same run again after a crash cannot change it.
        /// </summary>
        private static void RaiseHeat(CampaignProfile updated, ActiveRunLedger run, CapturedRaidFacts facts, ContentCatalog catalog, RaidSummaryReport report)
        {
            var hideout = updated.Hideout;
            // The gain itself; HeatAfter shows what was left of it at the limit.
            var rawHeat = HeatFor(run.SectorId, facts) + Math.Max(0, run.ConditionHeatBonus);
            var heatMult = new OvenPerkService().ResolveModifiers(updated).HeatGainMultiplier;
            if (heatMult < 0.999f)
                rawHeat = (int)Math.Round(rawHeat * (double)heatMult);
            report.HeatDelta = rawHeat;
            report.HeatDelta -= Math.Min(Math.Max(0, report.HeatDelta), TeamPolicy.GuardRelief(catalog.Team, updated));
            hideout.Heat = Math.Min(MaxHeat, hideout.Heat + report.HeatDelta);
            if (hideout.Heat < MaxHeat || hideout.PendingSiege != null)
                return;

            var hash = HideoutFortificationCatalog.ComputeFnv1a(run.RunId);
            var worst = FactionStandingPolicy.PickMostHostileFaction(updated, hash, out var lowestStanding);
            // Whoever belongs to a faction has its rival at the door, as long as there is no truce.
            var foe = string.IsNullOrEmpty(updated.War?.JoinedFactionId) ? string.Empty : FactionStandingPolicy.RivalOf(updated.War.JoinedFactionId);
            if (foe.Length > 0 && FactionStandingPolicy.GetFieldStanding(updated, foe) < 0 && (hash >> 3 & 3) != 0)
            {
                worst = foe;
                lowestStanding = Math.Min(FactionStandingPolicy.GetFieldStanding(updated, foe), FactionStandingPolicy.ForcedSiegeHostilityThreshold);
            }
            else
            {
                worst = FactionStandingPolicy.PickAmongHunters(updated, worst, hash);
            }
            var isHunted = !string.IsNullOrEmpty(worst) && lowestStanding <= FactionStandingPolicy.ForcedSiegeHostilityThreshold;
            var kind = SiegePlanner.IsSwarm(updated, hash, isHunted) ? SiegeKind.NightfallSwarm : SiegeKind.ScavengerRaid;
            var attackerFactionId = kind == SiegeKind.ScavengerRaid ? worst : string.Empty;
            if (kind == SiegeKind.ScavengerRaid && !BasePolicy.CanSiege(updated, FactionStandingPolicy.PickSiegeCrew(updated, attackerFactionId, hash)))
            {
                kind = SiegeKind.NightfallSwarm;
                attackerFactionId = string.Empty;
            }
            hideout.PendingSiege = new PendingSiegeRecord
            {
                Kind = kind,
                ThreatTier = SiegeSettlementCalculator.TierFor(updated, catalog.FindRaid(run.SectorId)?.ThreatTier ?? 1),
                Seed = hash,
                AttackerFactionId = attackerFactionId,
                TriggeredUtc = DateTime.UtcNow
            };
            report.SiegeTriggered = true;
        }

        private static void ApplyFactionKillPenalties(CampaignProfile updated, CapturedRaidFacts facts, Dictionary<string, int> deltas)
        {
            if (facts?.FactionKills == null)
                return;
            foreach (var kv in facts.FactionKills)
            {
                if (kv.Value <= 0 || !FactionStandingPolicy.IsKnownFaction(kv.Key))
                    continue;
                var id = FactionStandingPolicy.Find(kv.Key).FactionId;
                var applied = FactionStandingPolicy.Adjust(updated, id, kv.Value * FactionStandingPolicy.KillPenaltyPerMember);
                if (applied != 0)
                    AddFactionDelta(deltas, id, applied);
            }
        }

        private const int FullBountyKills = 6;

        /// <summary>
        /// The rival of each faction that lost members thanks the player with standing and a bounty, and the total
        /// bounty is returned. Killing members of both sides of a pair in one raid earns nothing from either.
        /// </summary>
        private static int ApplyRivalKillRewards(
            CampaignProfile updated, string sectorId, CapturedRaidFacts facts, HashSet<string> preFriendly, ContentCatalog catalog, Dictionary<string, int> deltas)
        {
            if (facts?.FactionKills == null)
                return 0;
            var killsByFaction = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in facts.FactionKills)
            {
                var id = FactionStandingPolicy.Find(kv.Key)?.FactionId;
                if (id == null || kv.Value <= 0)
                    continue;
                killsByFaction.TryGetValue(id, out var counted);
                killsByFaction[id] = counted + kv.Value;
            }

            var baseBounty = FactionStandingPolicy.BaseBountyForTier(catalog.FindRaid(sectorId)?.ThreatTier ?? 1);
            var totalBounty = 0L;
            foreach (var victim in FactionStandingPolicy.All)
            {
                if (!killsByFaction.TryGetValue(victim.FactionId, out var kills))
                    continue;
                var rivalId = FactionStandingPolicy.RivalOf(victim.FactionId);
                if (killsByFaction.TryGetValue(rivalId, out var rivalKills) && rivalKills > 0)
                    continue;

                var gain = (int)Math.Min(FactionStandingPolicy.MaxRivalGainPerFactionPerRaid, kills * FactionStandingPolicy.RivalKillGainPerMember);
                var applied = FactionStandingPolicy.Adjust(updated, rivalId, gain);
                if (applied != 0)
                    AddFactionDelta(deltas, rivalId, applied);
                // A base full of men is no gold mine: after the first few each one is worth a quarter.
                var paid = Math.Min(kills, FullBountyKills) + Math.Max(0L, kills - FullBountyKills) / 4.0;
                totalBounty += (long)(paid * (baseBounty + (preFriendly.Contains(rivalId) ? FactionStandingPolicy.FriendlyBountyBonusPerKill : 0)));
            }
            return (int)Math.Min(int.MaxValue, totalBounty);
        }

        private static void AddFactionDelta(Dictionary<string, int> deltas, string factionId, int amount)
        {
            deltas.TryGetValue(factionId, out var current);
            var next = current + amount;
            if (next == 0)
                deltas.Remove(factionId);
            else
                deltas[factionId] = next;
        }

        private static int HeatFor(string sectorId, CapturedRaidFacts facts)
        {
            int heat;
            switch ((sectorId ?? string.Empty).ToLowerInvariant())
            {
                case "dry_meadow": heat = 20; break;
                case "silent_forest": heat = 30; break;
                case "old_woods": heat = 40; break;
                case "swamp": heat = 50; break;
                default: heat = DefaultSectorHeat; break;
            }
            return heat
                + (facts.HvtDefeated ? HeatBonus : 0)
                + (facts.VaultsUnlocked > 0 ? HeatBonus : 0)
                + (string.Equals(facts.ExtractionKind, "shortcut", StringComparison.OrdinalIgnoreCase) ? HeatBonus : 0);
        }

        /// <summary>
        /// Sends what the insurer found of the lost gear on its way, and returns how many pieces that is. What came
        /// back in the pouch was not lost. The delivery follows from the run alone, so settling again repeats it exactly.
        /// </summary>
        private static int AddDelivery(CampaignProfile profile, ActiveRunLedger run, IEnumerable<SerializedItem> lost, List<SerializedItem> returned)
        {
            var recovered = RaidInsurancePolicy.Recover(run.RunId, run.Insurance, lost, returned);
            if (recovered.Count > 0)
            {
                profile.InsuranceDeliveries.Add(new InsuranceDelivery
                {
                    DeliveryId = run.RunId,
                    RemainingOperations = Math.Max(0, run.Insurance.MaturesAfterOperations),
                    Items = recovered
                });
            }
            return InventoryOperations.CountItems(recovered);
        }

        /// <summary>Reports how the insurance ended, and pays the fee back if the raid never happened.</summary>
        private static void ReportInsurance(CampaignProfile profile, ActiveRunLedger run, RaidSummaryReport report)
        {
            report.InsuranceFeePaid = Math.Max(0, run.Insurance.FeePaid);
            report.InsuranceEligibleCount = run.Insurance.InsuredInstanceIds?.Count ?? 0;
            switch (run.CapturedOutcome)
            {
                case RunOutcomeKind.Refunded:
                    profile.Credits = (int)Math.Min(int.MaxValue, (long)profile.Credits + report.InsuranceFeePaid);
                    report.InsuranceStatus = RaidInsurancePolicy.StatusRefunded;
                    break;
                case RunOutcomeKind.Extracted:
                    report.InsuranceStatus = RaidInsurancePolicy.StatusExpired;
                    break;
                case RunOutcomeKind.Abandoned:
                    report.InsuranceStatus = RaidInsurancePolicy.StatusForfeited;
                    break;
                default:
                    report.InsuranceStatus = report.InsuranceRecoveredCount > 0
                        ? RaidInsurancePolicy.StatusRecovered : RaidInsurancePolicy.StatusNothingRecovered;
                    break;
            }
        }

        /// <summary>The captured facts, completed from the ledger for runs that were captured without them.</summary>
        private static CapturedRaidFacts ResolveFacts(ActiveRunLedger run)
        {
            var facts = run.CapturedFacts?.Clone() ?? new CapturedRaidFacts();
            if (string.IsNullOrEmpty(facts.SectorId))
                facts.SectorId = run.SectorId ?? string.Empty;
            facts.NightfallReached |= run.ReachedNightfall;
            facts.LastTransmissionIntercepted |= run.LootedLastTransmission;
            return facts;
        }

        /// <summary>
        /// Puts a loadout back on the player within the capacities the campaign is entitled to. What does not fit
        /// goes to a free backpack slot, then to the stash, then to the overflow list. Growing the stash instead
        /// would hand out the extra slot for good.
        /// </summary>
        internal static void BringHome(CampaignProfile profile, LoadoutSnapshot loadout, ContentCatalog catalog)
        {
            var plan = CapacityPlanResolver.Resolve(profile, catalog);
            var home = InventoryOperations.RestoreLoadout(profile.HomeInventory, loadout);
            home.PlayerInventory.Capacity = Math.Max(home.PlayerInventory.Capacity, plan.BackpackSlots);
            home.Hotbar.Capacity = Math.Max(home.Hotbar.Capacity, plan.HotbarSlots);
            home.Stash.Capacity = Math.Max(home.Stash.Capacity, plan.StashSlots);
            InventoryOperations.MoveOverflowToStash(home, plan.BackpackSlots, plan.HotbarSlots);

            profile.OverflowItems.AddRange(home.Stash.Slots.Where(s => s.Index >= plan.StashSlots).Select(s => s.Item));
            home.Stash.Slots.RemoveAll(s => s.Index >= plan.StashSlots);
            home.Stash.Capacity = plan.StashSlots;
            profile.HomeInventory = home;
        }

        /// <summary>
        /// Puts the pouch of a finished run back at home as ordinary property and reports it. Issued items are
        /// reclaimed. Items the pouch may not hold go to the stash (<paramref name="keepIneligible"/>) or are lost;
        /// what is beyond the pouch's capacity always goes to the stash. Returns what was kept, with the original
        /// instance ids. Never throws because of the items: that would block the settlement for good.
        /// </summary>
        private static List<SerializedItem> ReturnPouch(CampaignProfile profile, SerializedInventory source, bool keepIneligible, ContentCatalog catalog, RaidSummaryReport report)
        {
            var kept = new List<SerializedItem>();
            var secured = new List<SerializedItem>();
            var diverted = new List<SerializedItem>();
            var pouch = StartPouch(profile, catalog);
            var slots = (source?.Slots ?? new List<SerializedSlot>()).Where(s => !InventoryOperations.IsEmpty(s?.Item)).OrderBy(s => s.Index);
            foreach (var slot in slots)
            {
                if (InventoryOperations.IsIssued(slot.Item))
                {
                    report.ReclaimedIssuedCount += slot.Item.Amount;
                    continue;
                }
                var eligible = SecurePouchEligibilityPolicy.CanStore(slot.Item, catalog, out _);
                if (!eligible && !keepIneligible)
                    continue;
                kept.Add(slot.Item.Clone());

                var item = slot.Item.Clone();
                if (item.Origin == ItemOrigin.FoundInRaid)
                    item.Origin = ItemOrigin.Standard;
                RequireOwnId(profile, item);
                var index = eligible ? InventoryOperations.FindFreeSlot(pouch, slot.Index) : -1;
                if (index >= 0)
                {
                    InventoryOperations.SetSlot(pouch, index, item);
                    secured.Add(slot.Item);
                }
                else
                {
                    StoreAtHome(profile, item);
                    diverted.Add(slot.Item);
                }
            }

            report.SecuredItems = Lines(secured, catalog);
            report.SecuredItemCount = InventoryOperations.CountItems(secured);
            if (diverted.Count > 0)
            {
                var lines = Lines(diverted, catalog);
                report.RecoveredItems.AddRange(lines);
                report.EstimatedHaulValue += lines.Sum(l => l.EstimatedValue);
            }
            return kept;
        }

        /// <summary>A refunded run never happened, so its pouch comes back exactly as it was deployed.</summary>
        private static void RestoreDeployedPouch(CampaignProfile profile, SerializedInventory deployed, ContentCatalog catalog)
        {
            var capacity = StartPouch(profile, catalog).Capacity;
            profile.SecurePouch = deployed?.Clone() ?? SerializedInventory.Empty(capacity);
            profile.SecurePouch.Capacity = Math.Max(profile.SecurePouch.Capacity, capacity);
        }

        /// <summary>
        /// Gives the profile an empty pouch of the size it is entitled to. The home pouch is empty during a run;
        /// if something is in it all the same, it moves to the stash.
        /// </summary>
        private static SerializedInventory StartPouch(CampaignProfile profile, ContentCatalog catalog)
        {
            var plan = CapacityPlanResolver.Resolve(profile, catalog);
            profile.HomeInventory.Stash.Capacity = Math.Max(profile.HomeInventory.Stash.Capacity, plan.StashSlots);
            var unexpected = InventoryOperations.EnumerateItems(profile.SecurePouch).ToList();
            profile.SecurePouch = SerializedInventory.Empty(plan.SecurePouchSlots);
            foreach (var item in unexpected)
                StoreAtHome(profile, item);
            return profile.SecurePouch;
        }

        /// <summary>A free stash slot, or else the overflow. Stacks stay whole.</summary>
        /// <summary>What the men have found for the player.</summary>
        private static void BringBags(CampaignProfile profile, CapturedRaidFacts facts, ContentCatalog catalog, RaidSummaryReport report)
        {
            foreach (var fate in (facts?.People ?? new List<PersonFate>()).Where(f => f != null && !f.Dead))
            {
                var bag = (fate.Carried ?? new List<SerializedItem>()).Where(i => !InventoryOperations.IsEmpty(i) && !InventoryOperations.IsIssued(i)).Select(i => i.Clone()).ToList();
                var lines = Lines(bag, catalog);
                report.RecoveredItems.AddRange(lines);
                report.EstimatedHaulValue += lines.Sum(l => l.EstimatedValue);
                foreach (var item in bag)
                {
                    if (item.Origin == ItemOrigin.FoundInRaid)
                        item.Origin = ItemOrigin.Standard;
                    RequireOwnId(profile, item);
                    TeamService.Store(profile, item, catalog);
                }
            }
        }

        private static void StoreAtHome(CampaignProfile profile, SerializedItem item)
        {
            var index = InventoryOperations.FindFreeSlot(profile.HomeInventory.Stash);
            if (index >= 0)
                InventoryOperations.SetSlot(profile.HomeInventory.Stash, index, item);
            else
                profile.OverflowItems.Add(item);
        }

        private static void RequireOwnId(CampaignProfile profile, SerializedItem item)
        {
            if (string.IsNullOrEmpty(item.InstanceId)
                || InventoryOperations.EnumerateOwned(profile).Concat(InventoryOperations.EnumerateReserved(profile)).Any(i => string.Equals(i.InstanceId, item.InstanceId, StringComparison.Ordinal)))
                item.InstanceId = Guid.NewGuid().ToString("N");
        }

        private static SerializedInventory Without(SerializedInventory pouch, LoadoutSnapshot carried)
        {
            var ids = new HashSet<string>(InventoryOperations.EnumerateItems(carried).Select(i => i.InstanceId), StringComparer.Ordinal);
            var result = pouch?.Clone() ?? SerializedInventory.Empty(0);
            result.Slots.RemoveAll(s => s.Item == null || ids.Contains(s.Item.InstanceId));
            return result;
        }

        /// <summary>For the debrief only: whatever came back in the pouch was not lost.</summary>
        private static IEnumerable<SerializedItem> WithoutReturned(IEnumerable<SerializedItem> lost, List<SerializedItem> returned)
        {
            foreach (var item in lost)
            {
                var saved = returned.Where(r => string.Equals(r.InstanceId, item.InstanceId, StringComparison.Ordinal)).Sum(r => r.Amount);
                if (saved >= item.Amount)
                    continue;
                var rest = item.Clone();
                rest.Amount -= saved;
                yield return rest;
            }
        }

        private static void AdvanceContracts(CampaignProfile profile, CapturedRaidFacts facts, RunOutcomeKind outcome, ContentCatalog catalog, List<string> updates)
        {
            foreach (var entry in profile.Contracts.ActiveContracts)
            {
                var definition = catalog.FindContract(entry.ContractId);
                if (definition == null || entry.Completed || entry.Claimed)
                    continue;
                var gain = ContractProgressEvaluator.ComputeRaidProgressDelta(definition, facts, outcome);
                if (gain <= 0)
                    continue;

                var target = Math.Max(1, entry.Target > 0 ? entry.Target : definition.TargetCount);
                entry.Target = target;
                entry.Progress = (int)Math.Min(target, (long)Math.Max(0, entry.Progress) + gain);
                entry.Completed = entry.Progress >= target;
                updates.Add($"{definition.Title}: {entry.Progress}/{target}" + (entry.Completed ? " - COMPLETE" : string.Empty));
            }
        }

        private static void AdvanceMerchant(MerchantState state, ContentCatalog catalog)
        {
            state.CalledMerchantId = string.Empty;
            state.VisitSequence++;
            var order = catalog.Merchants?.RotationOrder;
            if (order == null || order.Count == 0)
                return;
            // The stored index may be out of range if the rotation got shorter since.
            state.RotationIndex = (Math.Max(0, state.RotationIndex) % order.Count + 1) % order.Count;
            state.ActiveMerchantId = order[state.RotationIndex];
        }

        private static string MerchantName(string merchantId, ContentCatalog catalog)
        {
            var name = catalog?.FindMerchant(merchantId)?.DisplayName;
            return string.IsNullOrEmpty(name) ? merchantId ?? string.Empty : name;
        }

        internal static List<SummaryItemLine> Lines(IEnumerable<SerializedItem> items, ContentCatalog catalog)
        {
            return items.Select(item => new SummaryItemLine
            {
                TypeId = item.TypeId,
                DisplayName = catalog.FindItem(item.TypeId)?.DisplayName ?? item.TypeId,
                Amount = item.Amount,
                Ammo = item.Ammo,
                Durability = item.Durability,
                EstimatedValue = EconomyCalculator.GetStackSellValue(item, catalog),
                Origin = item.Origin
            }).ToList();
        }

        private static string ItemName(string typeId, ContentCatalog catalog)
        {
            var name = catalog?.FindItem(typeId)?.DisplayName;
            return string.IsNullOrEmpty(name) ? typeId ?? string.Empty : name;
        }

        private static string SectorName(string sectorId, ContentCatalog catalog)
        {
            return catalog?.FindRaid(sectorId)?.DisplayName ?? sectorId ?? string.Empty;
        }
    }
}
