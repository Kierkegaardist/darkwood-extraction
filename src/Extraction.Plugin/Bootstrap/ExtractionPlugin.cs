using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Persistence;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Darkwood.SaveIsolation;
using DarkwoodExtraction.Plugin.Darkwood.World;
using DarkwoodExtraction.Plugin.Diagnostics;
using DarkwoodExtraction.Plugin.Extraction;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Nightfall;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using DarkwoodExtraction.Plugin.Trading;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Bootstrap
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class ExtractionPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.darkwood.extraction";
        public const string PluginName = "Darkwood Extraction";
        public const string PluginVersion = "0.8.11";

        private DiagnosticsService _diagnostics;
        private bool _databaseChecked;

        private void Awake()
        {
            PluginServices.PluginDirectory = Path.GetDirectoryName(Info.Location) ?? string.Empty;
            _diagnostics = new DiagnosticsService(Logger);
            PluginServices.Diagnostics = _diagnostics;
            Presentation.ModKeys.Load(Config);

            try
            {
                EmergencyBanner.Create();
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("The emergency banner could not be created: " + ex);
            }

            // Must come before anything else: SaveManager.Awake touches disk as soon as the first scene loads.
            if (!InstallSaveIsolation())
            {
                PluginServices.StartupFailure = "save isolation failed: " + SaveIsolationState.FailureReason;
                _diagnostics.LogError("Save isolation failed, so Darkwood Extraction is disabled: "
                                      + SaveIsolationState.FailureReason);
                return;
            }

            try
            {
                var catalog = ContentCatalogLoader.LoadFromDirectory(
                    Path.Combine(PluginServices.PluginDirectory, "content"));
                if (catalog == null)
                    throw new InvalidDataException("The content catalog is empty.");
                Compose(catalog);
                InstallGameplayPatches();
            }
            catch (Exception ex)
            {
                PluginServices.StartupFailure = "startup failed: " + ex.Message;
                _diagnostics.LogError("Darkwood Extraction could not start: " + ex);
                return;
            }

            LogReadiness();
        }

        private static bool InstallSaveIsolation()
        {
            try
            {
                // First, so that no later failure can leave native writes unguarded.
                if (!EmergencyWriteGuard.Install())
                {
                    SaveIsolationState.TripKillSwitch("The emergency write guard could not be installed completely.");
                    return false;
                }
                if (!SaveIsolationState.InitializeEarly()
                    || !SaveIsolationPatches.Install(new Harmony(SaveIsolationPatches.HarmonyId)))
                    return false;
                SaveIsolationState.MarkPatchesInstalled();
                // The game may already have a SaveManager if the plugin was loaded late.
                return SaveIsolationPatches.RevalidateLive();
            }
            catch (Exception ex)
            {
                SaveIsolationState.TripKillSwitch("Save isolation setup threw: " + ex.Message);
                return false;
            }
        }

        private void Compose(ContentCatalog catalog)
        {
            var host = new GameObject("DarkwoodExtractionRunner") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            var runner = host.AddComponent<ExtractionRunner>();
            host.AddComponent<DiagnosticsOverlay>();

            PluginServices.Catalog = catalog;
            var slotStore = new SlotCampaignStore(SaveIsolationState.ExtractionRoot);
            PluginServices.SlotStore = slotStore;
            PluginServices.CampaignStore = slotStore;
            var generatorFuel = new GeneratorFuelService();
            var ovenPerks = new OvenPerkService();
            PluginServices.GeneratorFuel = generatorFuel;
            PluginServices.OvenPerks = ovenPerks;
            PluginServices.ActiveSkills = new ActiveSkillController();
            PluginServices.HideoutActions = new HideoutActionService(
                PluginServices.CampaignStore, catalog, generatorFuel, ovenPerks);
            PluginServices.MerchantRotation = new MerchantRotationService(
                PluginServices.CampaignStore, catalog, generatorFuel);
            PluginServices.Upgrades = new HideoutUpgradeService(PluginServices.CampaignStore, catalog);
            PluginServices.Building = new HideoutBuildService(PluginServices.CampaignStore, catalog);
            PluginServices.Structure = new HideoutStructureService(PluginServices.CampaignStore, catalog);
            PluginServices.Undo = new HideoutUndoService(PluginServices.CampaignStore, catalog, PluginServices.Structure, PluginServices.Building);
            PluginServices.Defense = new HideoutDefenseService(PluginServices.CampaignStore, catalog);
            PluginServices.Diplomacy = new DiplomacyService(PluginServices.CampaignStore, catalog);
            PluginServices.Rooms = new RoomBlueprintService(PluginServices.CampaignStore, catalog, PluginServices.Structure, PluginServices.Building);
            PluginServices.SavedRooms = new SavedRoomStore(System.IO.Path.Combine(SaveIsolationState.ExtractionRoot, "rooms.json"));
            PluginServices.Mess = new HideoutMessService(PluginServices.CampaignStore, catalog);
            PluginServices.TeamGear = new TeamService(PluginServices.CampaignStore, catalog);
            PluginServices.Contracts = new ContractService(PluginServices.CampaignStore, catalog);
            PluginServices.Questlines = new QuestlineService(PluginServices.CampaignStore, catalog);
            PluginServices.Insurance = new RaidInsuranceService(PluginServices.CampaignStore, catalog);
            PluginServices.InventoryBridge = new DarkwoodInventoryBridge(_diagnostics, catalog);
            PluginServices.SecurePouch = new RaidSecurePouch(
                PluginServices.CampaignStore, PluginServices.InventoryBridge, catalog, _diagnostics);
            PluginServices.TradeService = new TradeService(
                PluginServices.CampaignStore, PluginServices.InventoryBridge, catalog, _diagnostics);
            var sector = new BiomeRaidSector(_diagnostics);
            PluginServices.SectorContainment = sector;
            PluginServices.Reservations = new LandmarkReservationRegistry(sector.ResolveLandmarkId);
            PluginServices.LootService = new LootService(catalog, _diagnostics);
            PluginServices.Drops = new EncounterDropService(PluginServices.LootService, _diagnostics);
            PluginServices.Encounters = new EncounterDirector(PluginServices.Drops, _diagnostics);
            PluginServices.Team = new TeamDirector(_diagnostics);
            PluginServices.Vaults = new VaultService(_diagnostics);
            PluginServices.LastTransmission = new LastTransmissionDirector(_diagnostics);
            PluginServices.Extracts = new ExtractionService(_diagnostics);
            PluginServices.WorldLayout = new RaidWorldLayoutService(_diagnostics);
            PluginServices.SceneSanitizer = new RaidSceneSanitizer(_diagnostics);
            PluginServices.FieldCaches = new FieldCacheService(_diagnostics);
            PluginServices.RaidClock = new RaidClock(_diagnostics);
            PluginServices.Threats = new NightfallDirector(_diagnostics);
            PluginServices.InputGate = new InputGate(_diagnostics);
            PluginServices.WorldSession = new DarkwoodWorldSession(_diagnostics, runner);

            var coordinator = new RaidCoordinator(_diagnostics);
            PluginServices.Coordinator = coordinator;
            PluginServices.HideoutProjection = new HideoutProjectionService(_diagnostics);
            PluginServices.Fortifications = new HideoutFortificationService(_diagnostics);
            PluginServices.Traps = new HideoutTrapService(_diagnostics);
            PluginServices.Furniture = new HideoutFurnitureService(_diagnostics);
            PluginServices.StructureView = new HideoutStructureView(_diagnostics);
            PluginServices.MessView = new HideoutMessView(_diagnostics);
            PluginServices.SiegeDirector = new HideoutSiegeDirector(_diagnostics);
            PluginServices.Hideout = new HideoutController(
                coordinator, PluginServices.InventoryBridge, PluginServices.InputGate, _diagnostics);
            PluginServices.Presentation = new RaidPresentationController(
                coordinator, PluginServices.TradeService, PluginServices.InventoryBridge,
                PluginServices.InputGate, catalog, _diagnostics);

            coordinator.OnPhaseChanged += RunDatabaseCheckOnce;
            runner.Coordinator = coordinator;
        }

        /// <summary>
        /// Patches every class except the already-installed save isolation set. One failure disables
        /// extraction, since a raid with a missing containment or inventory patch could lose items.
        /// </summary>
        private void InstallGameplayPatches()
        {
            var harmony = new Harmony(PluginGuid);
            var failed = new List<string>();
            var patched = 0;
            foreach (var type in AccessTools.GetTypesFromAssembly(typeof(ExtractionPlugin).Assembly))
            {
                if (SaveIsolationPatches.IsIsolationPatchType(type)
                    || !type.IsDefined(typeof(HarmonyAttribute), true))
                    continue;

                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                    patched++;
                }
                catch (Exception ex)
                {
                    failed.Add(type.Name);
                    _diagnostics.LogError("Patch class " + type.FullName + " failed: " + ex);
                }
            }

            _diagnostics.RecordCheck("startup", "gameplay patches", failed.Count == 0,
                patched + " classes patched" + (failed.Count > 0 ? "; failed: " + string.Join(", ", failed) : string.Empty));
            if (failed.Count > 0)
                PluginServices.StartupFailure = "patches failed: " + string.Join(", ", failed);
        }

        private void RunDatabaseCheckOnce(SessionPhase phase)
        {
            if (_databaseChecked || (phase != SessionPhase.Hideout && phase != SessionPhase.InRaid))
                return;
            _databaseChecked = _diagnostics.RunDatabaseSelfCheck(PluginServices.Catalog);
        }

        private void OnDestroy()
        {
            try
            {
                (PluginServices.CampaignStore as IDisposable)?.Dispose();
            }
            catch
            {
                // Shutdown path.
            }
        }

        private void LogReadiness()
        {
            var ready = SaveIsolationState.Verified && string.IsNullOrEmpty(PluginServices.StartupFailure);
            _diagnostics.LogInfo("==== " + PluginName + " " + PluginVersion + " ====");
            _diagnostics.LogInfo("Isolated saves: " + SaveIsolationState.ExtractionRoot);
            if (ready)
                _diagnostics.LogInfo("Ready.");
            else
                _diagnostics.LogError("NOT READY: " + PluginServices.StartupFailure + " " + SaveIsolationState.FailureReason);
        }
    }
}
