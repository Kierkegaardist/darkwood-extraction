using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public sealed class SkillTreeExpansionTests
    {
        private readonly ContentCatalog _catalog = Content.Load();
        private readonly OvenPerkService _skills = new OvenPerkService();

        private MemoryStore MakeStore(int credits = 500, int cooked = 100, int raw = 0, int fuel = 100)
        {
            var profile = Make.NewCampaign(credits);
            profile.Hideout.GeneratorOn = true;
            profile.Hideout.GeneratorFuelUnits = fuel;
            profile.Hideout.CookedEssence = cooked;
            profile.Hideout.RawEssence = raw;
            return new MemoryStore(profile);
        }

        private HideoutActionService Service(MemoryStore store) =>
            new HideoutActionService(store, _catalog, new GeneratorFuelService(), _skills);

        [Fact]
        public void TreeHas46ValidUniqueSkillsInAcyclicFiveBranchGraph()
        {
            var all = _skills.GetAllSkills();
            Assert.Equal(46, all.Count);
            Assert.Equal(46, all.Select(s => s.SkillId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(10, all.Count(s => s.Branch == HideoutPerkBranch.Survivor));
            Assert.Equal(9, all.Count(s => s.Branch == HideoutPerkBranch.Combat));
            Assert.Equal(9, all.Count(s => s.Branch == HideoutPerkBranch.Scavenger));
            Assert.Equal(9, all.Count(s => s.Branch == HideoutPerkBranch.Engineer));
            Assert.Equal(9, all.Count(s => s.Branch == HideoutPerkBranch.Command));

            var byId = all.ToDictionary(s => s.SkillId, StringComparer.OrdinalIgnoreCase);
            foreach (var branch in Enum.GetValues(typeof(HideoutPerkBranch)).Cast<HideoutPerkBranch>())
            {
                var nodes = all.Where(s => s.Branch == branch).ToList();
                var positions = nodes.Select(s => (s.Row, s.Column)).ToList();
                Assert.Equal(positions.Count, positions.Distinct().Count());
                Assert.All(nodes, s =>
                {
                    Assert.False(string.IsNullOrWhiteSpace(s.Title));
                    Assert.False(string.IsNullOrWhiteSpace(s.ShortTag));
                    Assert.False(string.IsNullOrWhiteSpace(s.Description));
                    Assert.False(string.IsNullOrWhiteSpace(s.IconSpriteName));
                    Assert.True(s.CookedEssenceCost > 0);
                    Assert.InRange(s.Row, 0, 4);
                    Assert.InRange(s.Column, 0, 2);
                    foreach (var p in s.PrerequisiteIds)
                        Assert.True(byId.ContainsKey(p), $"Missing prereq '{p}' for '{s.SkillId}'.");
                });
            }

            // Cycle check via DFS.
            var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            void Visit(string id)
            {
                state.TryGetValue(id, out var st);
                Assert.NotEqual(1, st);
                if (st == 2) return;
                state[id] = 1;
                foreach (var p in byId[id].PrerequisiteIds)
                    Visit(p);
                state[id] = 2;
            }
            foreach (var s in all)
                Visit(s.SkillId);
        }

        [Fact]
        public void UnlockDagEnforcesPrerequisitesAndSyncsLegacyPerkRanks()
        {
            var store = MakeStore(cooked: 50);
            var svc = Service(store);

            // Cannot skip prerequisite.
            Assert.False(svc.UnlockSkill("body_long_stride").Success);
            Assert.False(svc.UnlockSkill("combat_scream").Success);

            // Unlock legacy root syncs PerkRanks["survivor"] = 1.
            Assert.True(svc.UnlockSkill("surv_conditioning").Success);
            Assert.Equal(1, _skills.GetPerkRank(store.Current, "survivor"));
            Assert.True(_skills.IsSkillUnlocked(store.Current, "surv_conditioning"));
            Assert.False(svc.UnlockSkill("surv_conditioning").Success);

            // Side branch works once root unlocked.
            Assert.True(svc.UnlockSkill("body_long_stride").Success);
            Assert.True(svc.UnlockSkill("body_footwork").Success);
            Assert.Equal(2, _skills.GetPerkRank(store.Current, "survivor") + 1); // legacy rank unchanged at 1

            // Unlocking via legacy PerkRanks exposes spine skills automatically.
            store.Current.Hideout.PerkRanks["engineer"] = 2;
            Assert.True(_skills.IsSkillUnlocked(store.Current, "eng_fuel_efficiency"));
            Assert.True(_skills.IsSkillUnlocked(store.Current, "eng_reserve_tank"));
            Assert.False(_skills.IsSkillUnlocked(store.Current, "eng_hardened_grid"));
        }

        [Fact]
        public void ResolveModifiersCoversAllFiveBranchesAndCapstones()
        {
            var profile = Make.NewCampaign(0);
            profile.Hideout.UnlockedSkills = _skills.GetAllSkills().Select(s => s.SkillId).ToList();
            var m = _skills.ResolveModifiers(profile);

            Assert.Equal(50f, m.BonusMaxHealth);
            Assert.Equal(30f, m.BonusMaxStamina);
            Assert.True(m.ActiveAdrenalineUnlocked);
            Assert.True(m.ActiveThirdEyeUnlocked);
            Assert.True(m.ActiveScreamUnlocked);
            Assert.Equal(18f, m.AcidBloodReflectDamage);
            Assert.Equal(0.35f, m.BonusPoisonResistance, 3);
            Assert.Equal(25f, m.MeleeKillStaminaRestore);
            Assert.Equal(120, m.BonusGeneratorCapacity);
            Assert.Equal(3f, m.MothLightHealingPerSecond);
            Assert.Equal(15, m.BonusShockWireDamage);
            Assert.Equal(2, m.BonusCookBatchSize);
            Assert.Equal(1, m.BonusCookEssenceOutput);
            Assert.Equal(1, m.BonusNightRawEssence);
            Assert.Equal(23, m.BonusHighValueContainerWeight);
            Assert.Equal(2, m.BonusSquadBagStacks);
            Assert.Equal(20f, m.BonusSquadDownSeconds);
            Assert.Equal(1, m.BonusTripFinds);
            Assert.Equal(1, m.BonusFarmYield);
            Assert.Equal(10, m.BonusMealHealthPercent);
            Assert.Equal(1, m.BonusWoundRecoveryRaids);
            Assert.Equal(1, m.BonusHomeScavengeFinds);
            Assert.Equal(4, m.BonusGuardHeatRelief);
            Assert.Equal(1, m.BonusAwayRepairs);
            Assert.Equal(1, m.BonusTrainingExperience);
            Assert.Equal(1, m.BonusRaidExperiencePerMan);
            Assert.True(m.VigilantInventoryVision);
            Assert.True(m.FarsightUnlocked);

            var summary = _skills.SummarizeActiveModifiers(m);
            Assert.NotEmpty(summary);
            Assert.Contains(summary, l => l.Contains("[Z] ADRENALINE SURGE"));
            Assert.Contains(summary, l => l.Contains("[X] THIRD EYE"));
            Assert.Contains(summary, l => l.Contains("[C] DREAD SCREAM"));
        }

        [Fact]
        public void DistillationBoostsBatchSizeAndCookAllProcessesMultipleBatchesAtomically()
        {
            var store = MakeStore(cooked: 0, raw: 12, fuel: 25);
            store.Current.Hideout.UnlockedSkills.Add("scav_forager"); // max batch 6, +1 bonus cooked
            var home = store.Current.HomeInventory;
            InventoryOperations.SetSlot(home.Stash, 0, Make.Item("exp_nightMushroom", 1, durability: 100f)); // 2 essence, near rot
            InventoryOperations.SetSlot(home.Stash, 1, Make.Item("exp_meat_mutated", 1, durability: 800f)); // 2 essence

            var svc = Service(store);
            Assert.Equal(6, _skills.GetMaxCookBatch(store.Current));

            var quote = svc.QuoteCookAllEssence(store.Current, home);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal(2, quote.BatchCount); // fuel 25 allows 2 batches of 10 fuel
            Assert.Equal(20, quote.ResolvedFuelCost);
            Assert.Equal(14, quote.EssenceOutput); // 2 * (6 + 1)

            var result = svc.CookAllEssence(home);
            Assert.True(result.Success, result.Feedback);
            Assert.Equal(14, store.Current.Hideout.CookedEssence);
            Assert.Equal(4, store.Current.Hideout.RawEssence); // 12 - (2 from batch 1 + 6 from batch 2)
            Assert.Equal(5, store.Current.Hideout.GeneratorFuelUnits);
            Assert.Empty(InventoryOperations.EnumerateItems(store.Current.HomeInventory));
        }

        [Fact]
        public void PurgeSkillsRefundsAllEssenceClearsStateAndClampsFuelToBaseCapacity()
        {
            var store = MakeStore(credits: 300, cooked: 5, fuel: 280);
            store.Current.Hideout.PerkRanks["engineer"] = 3; // 2 + 4 + 7 = 13
            store.Current.Hideout.UnlockedSkills.AddRange(new[] { "eng_fuel_efficiency", "eng_reserve_tank", "eng_hardened_grid", "eng_security_grid", "eng_trap_smith", "eng_auxiliary_tank", "combat_steady_grip" });
            // Unique spent: 2 + 4 + 7 + 4 + 6 + 7 + 2 = 32
            var svc = Service(store);
            var quote = svc.QuotePurgeSkills(store.Current);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal(200, quote.CreditsCost);
            Assert.Equal(32, quote.EssenceOutput);

            var result = svc.PurgeSkills();
            Assert.True(result.Success, result.Feedback);
            Assert.Equal(100, store.Current.Credits);
            Assert.Equal(37, store.Current.Hideout.CookedEssence);
            Assert.Empty(store.Current.Hideout.UnlockedSkills);
            Assert.Empty(store.Current.Hideout.PerkRanks);
            Assert.Equal(HideoutState.BaseGeneratorCapacity, store.Current.Hideout.GeneratorFuelUnits);

            // Second purge refused (no imprints).
            Assert.False(svc.PurgeSkills().Success);
        }

        [Fact]
        public void PurgeSkillsTakesTheExtraBarricadeHealthAway()
        {
            var store = MakeStore(credits: 300);
            var hideout = store.Current.Hideout;
            hideout.UnlockedSkills.AddRange(new[] { "eng_fuel_efficiency", "eng_reserve_tank" });
            var kind = HideoutFortificationCatalog.KindWindow;
            var strong = HideoutFortificationCatalog.ComputeMaxBarricadeHealth(kind, 1.3f);
            var normal = HideoutFortificationCatalog.ComputeMaxBarricadeHealth(kind, 1f);
            Assert.True(strong > normal);
            hideout.Fortifications.Add(new HideoutFortificationRecord { FixtureId = "a", Kind = kind, Barricaded = true, MaxBarricadeHealth = strong, BarricadeHealth = strong });
            hideout.Fortifications.Add(new HideoutFortificationRecord { FixtureId = "b", Kind = kind, Barricaded = true, MaxBarricadeHealth = strong, BarricadeHealth = 10 });

            Assert.True(Service(store).PurgeSkills().Success);
            Assert.Equal(new[] { (normal, normal), (10, normal) },
                store.Current.Hideout.Fortifications.Select(r => (r.BarricadeHealth, r.MaxBarricadeHealth)));
        }

        [Fact]
        public void DomainIntegrationsApplySkillModifiers()
        {
            // Night Runner + Cold Trail on raid settlement.
            var runProfile = Make.WithRun(Make.NewCampaign(0), RunOutcomeKind.Extracted);
            runProfile.ActiveRun.SectorId = "dry_meadow";
            runProfile.ActiveRun.ConditionId = RaidConditionService.ClearId;
            runProfile.ActiveRun.CapturedFacts = new CapturedRaidFacts { SectorId = "dry_meadow", NightfallReached = true };
            runProfile.Hideout.UnlockedSkills.AddRange(new[] { "scav_night_stalker", "eng_quiet_ops" });
            var settled = RaidSettlementCalculator.Settle(runProfile, runProfile.ActiveRun.RunId, _catalog, out var report);
            Assert.Equal(2, report.RawEssenceEarned); // 1 nightfall feat + 1 Night Runner
            Assert.Equal(2, settled.Hideout.RawEssence);

            var baseProfile = Make.WithRun(Make.NewCampaign(0), RunOutcomeKind.Extracted);
            baseProfile.ActiveRun.SectorId = "dry_meadow";
            baseProfile.ActiveRun.ConditionId = RaidConditionService.ClearId;
            baseProfile.ActiveRun.CapturedFacts = new CapturedRaidFacts { SectorId = "dry_meadow", NightfallReached = true };
            RaidSettlementCalculator.Settle(baseProfile, baseProfile.ActiveRun.RunId, _catalog, out var baseReport);
            Assert.True(report.HeatDelta < baseReport.HeatDelta);

            // Insurance fee & recovery.
            var home = new HomeInventorySnapshot();
            InventoryOperations.SetSlot(home.Hotbar, 0, Make.Item("weapon_pistol_02_semi"));
            var insBase = RaidInsurancePolicy.Quote(home, _catalog);
            runProfile.Hideout.UnlockedSkills.Add("eng_workshop");
            var insPerked = RaidInsurancePolicy.Quote(home, _catalog, runProfile);
            Assert.True(insPerked.Fee < insBase.Fee);
            Assert.Equal(insBase.RecoveryPercent + 15, insPerked.RecoveryPercent);

            // Repair discount.
            var repairStore = MakeStore();
            repairStore.Current.Hideout.UnlockedSkills.Add("eng_workshop");
            InventoryOperations.SetSlot(repairStore.Current.HomeInventory.PlayerInventory, 0, Make.Item("plank_nails", 1, durability: 10f));
            var repairTarget = new NativeItemReference
            {
                ContainerKind = "backpack",
                SlotIndex = 0,
                InstanceId = repairStore.Current.HomeInventory.PlayerInventory.Slots[0].Item.InstanceId,
                TypeId = "plank_nails"
            };
            var reqs = new[] { new RepairRequirementEntry { TypeId = "nail", Amount = 4 } };
            var repairQuote = Service(repairStore).QuoteRepair(repairStore.Current, repairStore.Current.HomeInventory, repairTarget, reqs, 100f, true);
            Assert.Equal(0.15f, repairQuote.DiscountFraction, 3);

            // Command branch hooks.
            var cmdProfile = Make.NewCampaign(0);
            cmdProfile.Hideout.UnlockedSkills.AddRange(new[] { "cmd_drill", "cmd_expeditions", "cmd_mycology", "cmd_quartermaster", "cmd_warden" });
            Assert.Equal(Math.Max(0, _catalog.Team.ExperiencePerTraining) + HideoutRoomPolicy.BonusOf(_catalog.Furniture, cmdProfile).Training + 1,
                TeamPolicy.TrainingGain(_catalog, cmdProfile));

            var person = new Person { Id = "p1", Name = "ADAM", FactionId = TeamPolicy.TeamId, FedHealth = 10 };
            var baseFactor = TeamPolicy.HealthFactor(_catalog.Furniture, Make.NewCampaign(0), person);
            var perkFactor = TeamPolicy.HealthFactor(_catalog.Furniture, cmdProfile, person);
            Assert.True(perkFactor > baseFactor);

            // EssenceLook 4-stage progression across 46-skill tree.
            var lookProfile = Make.NewCampaign(0);
            Assert.Equal(1, HideoutVisualPolicy.EssenceLook(lookProfile));
            lookProfile.Hideout.UnlockedSkills = _skills.GetAllSkills().Take(4).Select(s => s.SkillId).ToList();
            Assert.Equal(2, HideoutVisualPolicy.EssenceLook(lookProfile));
            lookProfile.Hideout.UnlockedSkills = _skills.GetAllSkills().Take(10).Select(s => s.SkillId).ToList();
            Assert.Equal(3, HideoutVisualPolicy.EssenceLook(lookProfile));
            lookProfile.Hideout.UnlockedSkills = _skills.GetAllSkills().Take(20).Select(s => s.SkillId).ToList();
            Assert.Equal(4, HideoutVisualPolicy.EssenceLook(lookProfile));
        }

        [Fact]
        public void TripOddsReflectCommandLongPatrol()
        {
            var trip = _catalog.Team.Trips.First();
            var task = _catalog.Team.TripTasks.First();
            var party = new[] { new Person { Id = "p1", Name = "ADAM", FactionId = TeamPolicy.TeamId } };
            var baseOdds = TripPolicy.OddsOf(_catalog.Team, trip, party, task);
            var perkProfile = Make.NewCampaign(0);
            perkProfile.Hideout.UnlockedSkills.Add("cmd_expeditions");
            var perkOdds = TripPolicy.OddsOf(_catalog.Team, trip, party, task, null, perkProfile);
            Assert.Equal(baseOdds.Finds + 1, perkOdds.Finds);
            Assert.True(perkOdds.Wound < baseOdds.Wound);
            Assert.True(perkOdds.Missing < baseOdds.Missing);
        }

        [Fact]
        public void DeviceFuelPercentReflectsSecurityGrid()
        {
            var cameraDef = _catalog.Furniture.Pieces.FirstOrDefault(d => HideoutBuildPolicy.IsDevice(d, FurnitureDefinition.DeviceCamera));
            Assert.NotNull(cameraDef);
            var baseProfile = Make.NewCampaign(0);
            baseProfile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "cam1", TypeId = cameraDef.TypeId });
            var perkProfile = baseProfile.Clone();
            perkProfile.Hideout.UnlockedSkills.Add("eng_security_grid");
            Assert.True(HideoutBuildPolicy.DeviceFuelPercent(_catalog.Furniture, perkProfile)
                < HideoutBuildPolicy.DeviceFuelPercent(_catalog.Furniture, baseProfile));
        }
    }
}
