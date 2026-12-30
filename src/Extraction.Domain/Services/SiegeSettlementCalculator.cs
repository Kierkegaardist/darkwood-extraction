using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>What a siege costs, what it pays, and how its ledger is turned back into a campaign.</summary>
    public static class SiegeSettlementCalculator
    {
        public const float ScavengerRaidDurationSeconds = 100f;
        public const float NightfallSwarmDurationSeconds = 110f;
        public const float BaseFuelSecondsPerUnit = 5f;
        public const int MaxFactionLosses = 3;
        public const int DefeatedPerFactionLoss = 3;
        public const int VictoryCreditsPerTier = 240;
        public const int VictoryRawEssence = 2;
        public const int VictoryStanding = 1;
        public const int PoweredDefenseCredits = 60;
        public const int PerimeterHeldCredits = 80;
        public const int PerimeterHeldRawEssence = 1;
        public const int PerimeterHeldBarricades = 3;
        public const int KillSalvageMinKills = 5;
        public const int KillSalvageCreditsPerKill = 15;
        public const int KillSalvageItemKills = 8;
        public const double DefeatCreditTaxFraction = 0.15;
        public const int DefeatResetHeat = 25;

        private const int MaxThreatTier = 3;

        /// <summary>The first attack is a small one, wherever the player has been. Each one held allows the next tier.</summary>
        public static int TierFor(CampaignProfile profile, int sectorTier)
        {
            var held = profile?.CompletedSieges?.Count(s => s != null && s.Outcome == SiegeOutcomeKind.Victory) ?? 0;
            return ClampTier(Math.Min(sectorTier, 1 + held));
        }

        /// <summary>
        /// The most fuel the generator can burn during the whole siege: 0 if it is off, and never more than is in
        /// the tank. Nothing is taken from the tank before settlement.
        /// </summary>
        public static int ComputeFuelReserved(CampaignProfile profile, PendingSiegeRecord pending, FurnitureCatalogConfig furniture = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (pending == null) throw new ArgumentNullException(nameof(pending));
            var hideout = profile.Hideout;
            if (hideout == null || !hideout.GeneratorOn || hideout.GeneratorFuelUnits <= 0)
                return 0;

            var duration = pending.Kind == SiegeKind.NightfallSwarm ? NightfallSwarmDurationSeconds : ScavengerRaidDurationSeconds;
            var multiplier = new OvenPerkService().ResolveModifiers(profile).SiegeFuelDrainMultiplier
                * (100 + HideoutBuildPolicy.DeviceFuelPercent(furniture, profile)) / 100.0;
            // Rounded first: 0.8f is slightly more than 0.8, which must not cost a whole extra unit (20 x 0.8 = 16).
            var needed = (int)Math.Ceiling(Math.Round((double)duration / BaseFuelSecondsPerUnit * multiplier, 3));
            return Math.Min(hideout.GeneratorFuelUnits, needed);
        }

        /// <summary>
        /// What a victory will pay in items. Called once, when the siege is prepared, and kept in the ledger: neither
        /// a retry nor a restart may roll it again. The seed decides the contents; only the instance ids are new.
        /// </summary>
        public static List<SerializedItem> BuildRewardManifest(PendingSiegeRecord pending, ContentCatalog catalog)
        {
            if (pending == null) throw new ArgumentNullException(nameof(pending));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            var manifest = new List<SerializedItem>();
            var tier = ClampTier(pending.ThreatTier);

            Add("wood", 3);
            Add("nail", 8);
            Add("bandages", 1);
            if (tier >= 2)
            {
                Add("junk", 2);
                // Not the lowest bit: that one already decided the kind of siege.
                if (((pending.Seed >> 1) & 1) == 0)
                {
                    if (!Add("ammo_single_shotgun", 2))
                        Add("beartrap", 1);
                }
                else if (!Add("beartrap", 1))
                {
                    Add("ammo_single_shotgun", 2);
                }
            }
            if (tier >= 3)
            {
                Add("gasoline", 1); // full, as every new item
                Add("bandages_alcohol", 1);
            }
            return manifest;

            bool Add(string typeId, int amount)
            {
                if (catalog.FindItem(typeId) == null)
                    return false;
                manifest.Add(new SerializedItem
                {
                    InstanceId = NewId(),
                    TypeId = typeId,
                    Amount = amount,
                    Durability = -1f,
                    Origin = ItemOrigin.Standard
                });
                return true;
            }
        }

        /// <summary>
        /// Settles the active siege and returns the updated copy of the profile. A siege already in the history is
        /// returned unchanged together with its recorded summary, so calling this twice is harmless.
        /// </summary>
        public static CampaignProfile Settle(CampaignProfile profile, string siegeId, ContentCatalog catalog, out SiegeSummaryReport report)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            var record = FindRecord(profile, siegeId);
            if (record != null)
            {
                report = ReportFromRecord(record);
                return profile.Clone();
            }

            var siege = profile.ActiveSiege;
            if (siege == null || !string.Equals(siege.SiegeId, siegeId, StringComparison.Ordinal))
                throw new InvalidRunTransitionException($"Siege '{siegeId}' is not the active siege.");
            if (siege.CapturedOutcome == SiegeOutcomeKind.None)
                throw new InvalidRunTransitionException($"Siege '{siegeId}' has no captured outcome.");
            if (profile.ActiveRun != null)
                throw new InvalidRunTransitionException($"Siege '{siegeId}' cannot be settled while run '{profile.ActiveRun.RunId}' is {profile.ActiveRun.Status}.");

            var updated = profile.Clone();
            siege = updated.ActiveSiege; // the copy, so that nothing below can reach the caller's profile
            updated.ActiveSiege = null;
            var hideout = updated.Hideout;
            var tier = ClampTier(siege.ThreatTier);
            report = new SiegeSummaryReport
            {
                SiegeId = siege.SiegeId,
                Kind = siege.Kind,
                Outcome = siege.CapturedOutcome,
                ThreatTier = tier,
                SurvivalSeconds = siege.SurvivalSeconds,
                EnemiesDefeated = siege.EnemiesDefeated,
                AttackerFactionId = siege.AttackerFactionId ?? string.Empty,
                Notes = siege.FailureReason
            };

            if (siege.CapturedOutcome == SiegeOutcomeKind.Victory || siege.CapturedOutcome == SiegeOutcomeKind.Defeat)
            {
                RaidInsurancePolicy.Tick(updated);
                report.PeopleUpdates = PeopleRoster.AfterSiege(updated, siege.CapturedPeople, catalog, report.Squad);
                var crew = BasePolicy.AfterSiege(updated, siege.CapturedPeople);
                report.PeopleUpdates.AddRange(crew ?? new List<string>());
                // Of attackers without a name a few stand for one man of the faction.
                var fallen = crew != null || string.IsNullOrEmpty(siege.AttackerFactionId) || updated.Population == null ? 0
                    : BasePolicy.LoseMen(updated, siege.AttackerFactionId, Math.Min(MaxFactionLosses, siege.EnemiesDefeated / DefeatedPerFactionLoss), new Random(PeopleRoster.Hash(siege.SiegeId ?? string.Empty)));
                if (fallen > 0)
                    report.PeopleUpdates.Add(WarPolicy.NameOf(siege.AttackerFactionId) + " " + PeopleRoster.CountMen(updated, siege.AttackerFactionId) + "/" + PeopleRoster.FactionSize + "  -" + fallen);
                if (siege.CapturedOutcome == SiegeOutcomeKind.Victory && updated.War != null && FactionStandingPolicy.IsKnownFaction(siege.AttackerFactionId))
                    report.PeopleUpdates.Add(BasePolicy.Beat(updated.War, siege.AttackerFactionId, BasePolicy.BeatenSiegeRaids));
                HideoutMessPolicy.AddFromSiege(catalog.Mess, updated, siege.CapturedMess);
                updated.ConditionEpoch++;
            }

            HealthPolicy.AfterSiege(hideout, siege.CapturedOutcome, siege.CapturedHealth);

            // The tank is only drained after the switch, so this is what the siege will leave in it.
            var fuelConsumed = Math.Min(Math.Max(0, hideout.GeneratorFuelUnits), Math.Max(0, siege.FuelConsumed));

            switch (siege.CapturedOutcome)
            {
                case SiegeOutcomeKind.Victory:
                    // Guessing would either take the player's gear or bring back what was used up.
                    if (siege.CapturedSurvivors == null)
                        throw new InvalidRunTransitionException($"Siege '{siegeId}' was won, but the surviving loadout was not captured.");
                    var survivors = RecoveryKitPolicy.ReclaimIssuedItems(siege.CapturedSurvivors, out var reclaimed);
                    report.ReclaimedIssuedCount = reclaimed;
                    report.RecoveredItems = RaidSettlementCalculator.Lines(InventoryOperations.EnumerateItems(survivors), catalog);
                    foreach (var item in InventoryOperations.EnumerateItems(survivors))
                    {
                        if (item.Origin == ItemOrigin.FoundInRaid)
                            item.Origin = ItemOrigin.Standard;
                    }
                    RaidSettlementCalculator.BringHome(updated, survivors, catalog);
                    ApplyDamage(hideout, siege);
                    foreach (var item in siege.RewardManifest)
                        StoreReward(updated, item, catalog);
                    var rewards = new List<SerializedItem>(siege.RewardManifest);
                    var credits = VictoryCreditsPerTier * tier;
                    var rawEssence = VictoryRawEssence;
                    var bonusNotes = new List<string>();
                    var modifiers = new OvenPerkService().ResolveModifiers(updated);

                    var poweredDefense = siege.GeneratorOnAtStart && hideout.GeneratorFuelUnits - fuelConsumed > 0;
                    if (poweredDefense)
                    {
                        credits += PoweredDefenseCredits;
                        bonusNotes.Add($"POWERED DEFENSE +{PoweredDefenseCredits} CR");
                    }
                    if (siege.CapturedFortifications != null && IsPerimeterHeld(hideout, modifiers.BarricadeHpMultiplier, catalog.Furniture?.Structure))
                    {
                        credits += PerimeterHeldCredits;
                        rawEssence += PerimeterHeldRawEssence;
                        bonusNotes.Add($"PERIMETER HELD +{PerimeterHeldCredits} CR +{PerimeterHeldRawEssence} ESSENCE");
                    }
                    if (siege.EnemiesDefeated >= KillSalvageMinKills)
                    {
                        var salvage = (int)Math.Min(KillSalvageCap(tier), (siege.EnemiesDefeated - KillSalvageMinKills + 1L) * KillSalvageCreditsPerKill);
                        credits += salvage;
                        bonusNotes.Add($"KILL SALVAGE +{salvage} CR");
                    }
                    var supply = siege.EnemiesDefeated >= KillSalvageItemKills ? CreateSalvageSupply(siege.Kind, catalog) : null;
                    if (supply != null)
                    {
                        StoreReward(updated, supply, catalog);
                        rewards.Add(supply); // not into the manifest: that one is what was promised before the siege
                    }
                    if (siege.CapturedFortifications != null)
                        MendBarricades(hideout, modifiers.PostSiegeBarricadeRepairFraction);
                    if (siege.CapturedBarricades != null)
                        MendBuilt(updated, catalog.Furniture, modifiers.PostSiegeBarricadeRepairFraction);
                    report.RewardItems = RaidSettlementCalculator.Lines(rewards, catalog);
                    report.BonusNotes = string.Join(" \u2022 ", bonusNotes);
                    report.ContractUpdates = ContractProgressEvaluator.EvaluateSiege(updated, siege.CapturedOutcome, poweredDefense, catalog);
                    report.QuestUpdates = ContractProgressEvaluator.AdvanceQuestsAfterSiege(updated, siege.CapturedOutcome, poweredDefense, catalog);

                    updated.Credits = (int)Math.Min(int.MaxValue, (long)updated.Credits + credits);
                    hideout.RawEssence += rawEssence;
                    report.RawEssenceEarned = rawEssence;
                    updated.Standing += VictoryStanding;
                    var activeMerchantId = MerchantRotationService.ResolveActive(updated, catalog)?.MerchantId;
                    // Even when the attackers were this merchant's faction: business is separate from the field.
                    if (MerchantTrustPolicy.IsKnownMerchant(activeMerchantId))
                        MerchantTrustPolicy.Adjust(updated, activeMerchantId, VictoryStanding);
                    hideout.PendingSiege = null;
                    hideout.Heat = 0;
                    RecoveryKitPolicy.ClearConsumedKit(updated);
                    break;

                case SiegeOutcomeKind.Defeat:
                    // Only what was carried is lost. The stash and the secure pouch never entered the ledger.
                    var lost = RecoveryKitPolicy.ReclaimIssuedItems(siege.DeployedLoadout, out var reclaimedLost);
                    report.ReclaimedIssuedCount = reclaimedLost;
                    report.LostItems = RaidSettlementCalculator.Lines(InventoryOperations.EnumerateItems(lost), catalog);
                    report.LostKitValue = report.LostItems.Sum(l => l.EstimatedValue);
                    ApplyDamage(hideout, siege);
                    updated.Credits -= (int)Math.Floor(Math.Max(0, updated.Credits) * DefeatCreditTaxFraction);
                    hideout.PendingSiege = null;
                    hideout.Heat = DefeatResetHeat;
                    RecoveryKitPolicy.ClearConsumedKit(updated);
                    break;

                case SiegeOutcomeKind.Refunded:
                    // It never happened: the siege is still coming, and the kit is still issued.
                    RaidSettlementCalculator.BringHome(updated, siege.DeployedLoadout, catalog);
                    break;

                default:
                    throw new InvalidRunTransitionException($"Unknown siege outcome {siege.CapturedOutcome}.");
            }

            if (siege.CapturedOutcome != SiegeOutcomeKind.Refunded)
            {
                report.FuelConsumed = fuelConsumed;
                hideout.GeneratorFuelUnits -= fuelConsumed;
            }
            // A generator that is on with an empty tank would make the save invalid.
            if (hideout.GeneratorFuelUnits <= 0)
            {
                hideout.GeneratorFuelUnits = 0;
                hideout.GeneratorOn = false;
            }

            report.CreditsDelta = updated.Credits - profile.Credits;
            report.StandingDelta = updated.Standing - profile.Standing;
            report.HeatAfter = hideout.Heat;

            updated.CompletedSieges.Add(new CompletedSiegeRecord
            {
                SiegeId = report.SiegeId,
                Kind = report.Kind,
                Outcome = report.Outcome,
                ThreatTier = report.ThreatTier,
                SurvivalSeconds = report.SurvivalSeconds,
                FuelConsumed = report.FuelConsumed,
                CreditsDelta = report.CreditsDelta,
                StandingDelta = report.StandingDelta,
                RawEssenceEarned = report.RawEssenceEarned,
                HeatAfter = report.HeatAfter,
                LostKitValue = report.LostKitValue,
                EnemiesDefeated = report.EnemiesDefeated,
                AttackerFactionId = report.AttackerFactionId ?? string.Empty,
                FailureReason = report.Notes,
                BonusNotes = report.BonusNotes,
                CompletedUtc = DateTime.UtcNow
            });
            // At least the latest siege must stay: it is what makes a repeated settlement recognisable.
            var excess = updated.CompletedSieges.Count - Math.Max(1, catalog.Balance.MaxCompletedRunHistory);
            if (excess > 0)
                updated.CompletedSieges.RemoveRange(0, excess);
            return updated;
        }

        public static CompletedSiegeRecord FindRecord(CampaignProfile profile, string siegeId)
        {
            return string.IsNullOrEmpty(siegeId)
                ? null
                : profile?.CompletedSieges?.LastOrDefault(r => string.Equals(r?.SiegeId, siegeId, StringComparison.Ordinal));
        }

        /// <summary>Rebuilds a summary from history. Item lines are not kept there, only totals.</summary>
        public static SiegeSummaryReport ReportFromRecord(CompletedSiegeRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            return new SiegeSummaryReport
            {
                SiegeId = record.SiegeId,
                Kind = record.Kind,
                Outcome = record.Outcome,
                ThreatTier = record.ThreatTier,
                SurvivalSeconds = record.SurvivalSeconds,
                FuelConsumed = record.FuelConsumed,
                CreditsDelta = record.CreditsDelta,
                StandingDelta = record.StandingDelta,
                RawEssenceEarned = record.RawEssenceEarned,
                HeatAfter = record.HeatAfter,
                EnemiesDefeated = record.EnemiesDefeated,
                LostKitValue = record.LostKitValue,
                AttackerFactionId = record.AttackerFactionId ?? string.Empty,
                BonusNotes = record.BonusNotes ?? string.Empty,
                Notes = record.FailureReason ?? string.Empty
            };
        }

        /// <summary>Null means that nothing was captured, so the hideout stays as it was; an empty list means that nothing is left.</summary>
        private static void ApplyDamage(HideoutState hideout, ActiveSiegeLedger siege)
        {
            if (siege.CapturedFortifications != null)
                hideout.Fortifications = siege.CapturedFortifications;
            if (siege.CapturedTraps != null)
                hideout.PlacedTraps = siege.CapturedTraps;
            if (siege.CapturedBarricades == null || hideout.BuiltFurniture == null)
                return;
            // Nothing is built during a siege, and nothing gets better.
            foreach (var record in hideout.BuiltFurniture.Where(b => b?.FurnitureId != null))
            {
                if (siege.CapturedBarricades.TryGetValue(record.FurnitureId, out var health))
                    record.Health = Math.Max(0, Math.Min(record.Health, health));
            }
        }

        private static void MendBuilt(CampaignProfile profile, FurnitureCatalogConfig config, float fraction)
        {
            if (fraction <= 0f)
                return;
            foreach (var record in HideoutBuildPolicy.Barricades(config, profile).Where(b => b.Health > 0))
            {
                var max = HideoutBuildPolicy.MaxHealth(config.Find(record.TypeId), profile);
                var mended = (int)Math.Ceiling(Math.Round((double)max * fraction, 3));
                record.Health = Math.Max(record.Health, Math.Min(max, record.Health + mended));
            }
        }

        /// <summary>Enough boards still stand around the house, and no outer door was broken. Fixtures without a record count as built.</summary>
        private static bool IsPerimeterHeld(HideoutState hideout, float barricadeHpMultiplier, StructureConfig structureRules = null)
        {
            var standing = 0;
            // No barricade closes a missing wall.
            if (hideout.Plan != null && new HideoutPlanGrid(hideout.Plan).IsHouseOpen)
                return false;
            if (!HideoutOpeningPolicy.Analyze(structureRules ?? new StructureConfig(), new HideoutPlanGrid(hideout.Plan ?? HideoutPlan.Default)).IsCompliant)
                return false;
            foreach (var spec in HideoutFortificationCatalog.GetSpecs(hideout))
            {
                if (!spec.IsPerimeterDefense)
                    continue;
                var fixture = HideoutFortificationCatalog.ResolveEffective(hideout, spec.FixtureId, barricadeHpMultiplier);
                if (fixture.DoorDestroyed)
                    return false;
                if (fixture.Barricaded && fixture.BarricadeHealth > 0)
                    standing++;
            }
            return standing >= PerimeterHeldBarricades;
        }

        /// <summary>Only what still stands is mended; nothing is rebuilt.</summary>
        private static void MendBarricades(HideoutState hideout, float fraction)
        {
            if (fraction <= 0f || hideout.Fortifications == null)
                return;
            foreach (var r in hideout.Fortifications)
            {
                if (r == null || !r.Barricaded || r.BarricadeHealth <= 0 || r.MaxBarricadeHealth <= 0)
                    continue;
                // Rounded first: 0.15f is slightly more than 0.15, which must not mend an extra point (200 x 0.15 = 30).
                var mended = (int)Math.Ceiling(Math.Round((double)r.MaxBarricadeHealth * fraction, 3));
                r.BarricadeHealth = Math.Min(r.MaxBarricadeHealth, r.BarricadeHealth + mended);
            }
        }

        private static int KillSalvageCap(int tier) => tier >= 3 ? 210 : tier == 2 ? 150 : 90;

        /// <summary>What a long fight leaves behind, or null if the catalog does not know it.</summary>
        private static SerializedItem CreateSalvageSupply(SiegeKind kind, ContentCatalog catalog)
        {
            var swarm = kind == SiegeKind.NightfallSwarm;
            var typeId = swarm ? "bandages_alcohol" : "ammo_single_shotgun";
            return catalog.FindItem(typeId) == null ? null : new SerializedItem
            {
                InstanceId = NewId(),
                TypeId = typeId,
                Amount = swarm ? 1 : 2,
                Durability = -1f,
                Origin = ItemOrigin.Standard
            };
        }

        /// <summary>Tops up stacks in the stash, then uses free slots; the rest waits in the overflow.</summary>
        private static void StoreReward(CampaignProfile profile, SerializedItem reward, ContentCatalog catalog)
        {
            if (InventoryOperations.IsEmpty(reward))
                return;
            var rest = reward.Clone();
            rest.Amount = InventoryOperations.AddItem(profile.HomeInventory.Stash, reward, catalog);
            if (rest.Amount <= 0)
                return;
            if (rest.Amount < reward.Amount)
                rest.InstanceId = NewId(); // the part in the stash may have kept the id
            profile.OverflowItems.Add(rest);
        }

        private static int ClampTier(int tier) => Math.Max(1, Math.Min(MaxThreatTier, tier));

        private static string NewId() => Guid.NewGuid().ToString("N");
    }
}
