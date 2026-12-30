using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Inventory;

namespace DarkwoodExtraction.Domain.Campaign
{
    public enum RunLedgerStatus
    {
        Prepared = 0,
        Active = 1,
        OutcomeCaptured = 2,
        Committed = 3
    }

    public enum RunOutcomeKind
    {
        None = 0,
        Extracted = 1,
        KilledInAction = 2,
        Abandoned = 3,
        Refunded = 4
    }

    public enum SiegeKind
    {
        None = 0,
        ScavengerRaid = 1,
        NightfallSwarm = 2
    }

    public enum SiegeLedgerStatus
    {
        Prepared = 0,
        Active = 1,
        OutcomeCaptured = 2,
        Committed = 3
    }

    public enum SiegeOutcomeKind
    {
        None = 0,
        Victory = 1,
        Defeat = 2,
        Refunded = 3
    }

    public sealed class PendingSiegeRecord
    {
        public SiegeKind Kind { get; set; }
        public int ThreatTier { get; set; } = 1;
        public int Seed { get; set; }
        public string AttackerFactionId { get; set; } = string.Empty;
        public DateTime TriggeredUtc { get; set; } = DateTime.UtcNow;

        public PendingSiegeRecord Clone()
        {
            return new PendingSiegeRecord
            {
                Kind = Kind,
                ThreatTier = ThreatTier,
                Seed = Seed,
                AttackerFactionId = AttackerFactionId ?? string.Empty,
                TriggeredUtc = TriggeredUtc
            };
        }
    }

    public sealed class HideoutFortificationRecord
    {
        public string FixtureId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public int DoorHealth { get; set; }
        public int MaxDoorHealth { get; set; }
        public bool Barricaded { get; set; }
        public int BarricadeHealth { get; set; }
        public int MaxBarricadeHealth { get; set; }
        public bool DoorDestroyed { get; set; }
        public bool BarricadePlayerBuilt { get; set; }

        public HideoutFortificationRecord Clone()
        {
            return new HideoutFortificationRecord
            {
                FixtureId = FixtureId ?? string.Empty,
                Kind = Kind ?? string.Empty,
                DoorHealth = DoorHealth,
                MaxDoorHealth = MaxDoorHealth,
                Barricaded = Barricaded,
                BarricadeHealth = BarricadeHealth,
                MaxBarricadeHealth = MaxBarricadeHealth,
                DoorDestroyed = DoorDestroyed,
                BarricadePlayerBuilt = BarricadePlayerBuilt
            };
        }
    }

    public sealed class HideoutTrapRecord
    {
        public string TrapId { get; set; } = Guid.NewGuid().ToString("N");
        public string TypeId { get; set; } = string.Empty;
        public float WorldX { get; set; }
        public float WorldY { get; set; }
        public float WorldZ { get; set; }
        public float RotationY { get; set; }
        public bool Armed { get; set; } = true;
        public bool Triggered { get; set; }
        public bool PlayerBuilt { get; set; } = true;

        public HideoutTrapRecord Clone()
        {
            return new HideoutTrapRecord
            {
                TrapId = TrapId ?? string.Empty,
                TypeId = TypeId ?? string.Empty,
                WorldX = WorldX,
                WorldY = WorldY,
                WorldZ = WorldZ,
                RotationY = RotationY,
                Armed = Armed,
                Triggered = Triggered,
                PlayerBuilt = PlayerBuilt
            };
        }
    }

    public sealed class HideoutFurniturePlacementRecord
    {
        public string FurnitureId { get; set; } = string.Empty;
        public float WorldX { get; set; }
        public float WorldZ { get; set; }
        public float RotationY { get; set; }
        /// <summary>
        /// For built pieces: the same place as [x, z, yaw] of a built record. The object itself may be turned, or have its
        /// origin next to its middle. Missing in older campaigns until the hideout is entered.
        /// </summary>
        public float[] Spot { get; set; }

        /// <summary>[x, z, yaw] as a built record has them.</summary>
        public float[] Stand()
        {
            return Spot != null && Spot.Length == 3 ? Spot : new[] { WorldX, WorldZ, RotationY };
        }

        public HideoutFurniturePlacementRecord Clone()
        {
            return new HideoutFurniturePlacementRecord
            {
                FurnitureId = FurnitureId ?? string.Empty,
                WorldX = WorldX,
                WorldZ = WorldZ,
                RotationY = RotationY,
                Spot = (float[])Spot?.Clone()
            };
        }
    }

    /// <summary>Furniture the player has built. The position is the center of its art; dragging it is recorded in MovedFurniture.</summary>
    public sealed class HideoutBuiltFurnitureRecord
    {
        public string FurnitureId { get; set; } = string.Empty;
        public string TypeId { get; set; } = string.Empty;
        public int Number { get; set; } = 1;
        public float WorldX { get; set; }
        public float WorldZ { get; set; }
        public float RotationY { get; set; }
        /// <summary>Barricades only. Zero is a wreck, which can still be repaired.</summary>
        public int Health { get; set; }
        /// <summary>What grows in a mushroom bed, or empty, and for how many raids.</summary>
        public string CropTypeId { get; set; } = string.Empty;
        public int CropAge { get; set; }

        public HideoutBuiltFurnitureRecord Clone()
        {
            return (HideoutBuiltFurnitureRecord)MemberwiseClone();
        }
    }

    /// <summary>A pile of junk or a stain on the floor of the house.</summary>
    public sealed class HideoutMessRecord
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        public int Look { get; set; }

        public HideoutMessRecord Clone()
        {
            return (HideoutMessRecord)MemberwiseClone();
        }
    }

    public sealed class HideoutState
    {
        public const string DefaultLayoutId = "med_hideout_04";
        public const int DefaultLayoutVersion = 1;
        public const int BaseGeneratorCapacity = 200;
        public const int StarterGeneratorFuelUnits = 50;

        public string LayoutId { get; set; } = DefaultLayoutId;
        public int LayoutVersion { get; set; } = DefaultLayoutVersion;
        public int GeneratorFuelUnits { get; set; } = StarterGeneratorFuelUnits;
        public bool GeneratorOn { get; set; }
        public bool PreparedEmergencyTreatment { get; set; }
        public int RawEssence { get; set; }
        public int CookedEssence { get; set; }
        /// <summary>The player's health as a share of the maximum; see HealthPolicy.</summary>
        public float HealthShare { get; set; } = 1f;
        public Dictionary<string, int> PerkRanks { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public List<string> UnlockedSkills { get; set; } = new List<string>();
        public int Heat { get; set; }
        public PendingSiegeRecord PendingSiege { get; set; }
        public List<HideoutFortificationRecord> Fortifications { get; set; } = new List<HideoutFortificationRecord>();
        public List<HideoutTrapRecord> PlacedTraps { get; set; } = new List<HideoutTrapRecord>();
        public List<HideoutFurniturePlacementRecord> MovedFurniture { get; set; } = new List<HideoutFurniturePlacementRecord>();
        /// <summary>Missing in campaigns from before build mode, which simply have none.</summary>
        public List<HideoutBuiltFurnitureRecord> BuiltFurniture { get; set; } = new List<HideoutBuiltFurnitureRecord>();
        /// <summary>Keys of the starter furniture this campaign has already been given.</summary>
        public List<string> StartersGiven { get; set; } = new List<string>();
        /// <summary>Furniture id of the bed claimed by the player, or empty to fall back to the starter personal bed.</summary>
        public string PlayerBedId { get; set; } = string.Empty;
        /// <summary>Custom hideout position and facing for the visiting merchant, or null for the default spot.</summary>
        public HomeStation MerchantSpot { get; set; }
        /// <summary>Furniture ids of the lamps the player has switched off. All others burn whenever there is power.</summary>
        public List<string> LampsOff { get; set; } = new List<string>();
        /// <summary>Null for the house as it was found. A plan is replaced, never changed.</summary>
        public HideoutPlan Plan { get; set; }
        /// <summary>Null until the house has been given its first dirt; empty when everything is clean.</summary>
        public List<HideoutMessRecord> Mess { get; set; }
        /// <summary>By sector. Null until the first extraction that counts them; read it through HideoutTrophyPolicy.</summary>
        public Dictionary<string, int> BossKills { get; set; }
        /// <summary>The boss parts that lay in a raid the player came home from.</summary>
        public List<string> BossPartsLeft { get; set; } = new List<string>();

        public HideoutState Clone()
        {
            var copy = new HideoutState
            {
                LayoutId = LayoutId ?? DefaultLayoutId,
                LayoutVersion = LayoutVersion,
                GeneratorFuelUnits = GeneratorFuelUnits,
                GeneratorOn = GeneratorOn,
                PreparedEmergencyTreatment = PreparedEmergencyTreatment,
                RawEssence = RawEssence,
                CookedEssence = CookedEssence,
                HealthShare = HealthShare,
                PerkRanks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                UnlockedSkills = new List<string>((UnlockedSkills ?? new List<string>()).Where(s => !string.IsNullOrEmpty(s))),
                Heat = Heat,
                PendingSiege = PendingSiege?.Clone(),
                Fortifications = new List<HideoutFortificationRecord>(),
                PlacedTraps = new List<HideoutTrapRecord>(),
                MovedFurniture = new List<HideoutFurniturePlacementRecord>(),
                StartersGiven = new List<string>(StartersGiven ?? new List<string>()),
                PlayerBedId = PlayerBedId ?? string.Empty,
                MerchantSpot = MerchantSpot == null ? null : new HomeStation { X = MerchantSpot.X, Z = MerchantSpot.Z, Yaw = MerchantSpot.Yaw },
                LampsOff = new List<string>(LampsOff ?? new List<string>()),
                Plan = Plan?.Clone(),
                Mess = Mess?.Where(m => m != null).Select(m => m.Clone()).ToList(),
                BossKills = BossKills == null ? null : new Dictionary<string, int>(BossKills, BossKills.Comparer),
                BossPartsLeft = new List<string>(BossPartsLeft ?? new List<string>())
            };
            if (PerkRanks != null)
            {
                foreach (var kv in PerkRanks)
                {
                    if (!string.IsNullOrEmpty(kv.Key))
                        copy.PerkRanks[kv.Key] = kv.Value;
                }
            }
            if (Fortifications != null)
            {
                foreach (var f in Fortifications)
                {
                    if (f != null)
                        copy.Fortifications.Add(f.Clone());
                }
            }
            if (PlacedTraps != null)
            {
                foreach (var t in PlacedTraps)
                {
                    if (t != null)
                        copy.PlacedTraps.Add(t.Clone());
                }
            }
            if (MovedFurniture != null)
            {
                foreach (var f in MovedFurniture)
                {
                    if (f != null)
                        copy.MovedFurniture.Add(f.Clone());
                }
            }
            if (BuiltFurniture != null)
            {
                foreach (var f in BuiltFurniture)
                {
                    if (f != null)
                        copy.BuiltFurniture.Add(f.Clone());
                }
            }
            return copy;
        }
    }

    public sealed class ActiveSiegeLedger
    {
        public string SiegeId { get; set; } = string.Empty;
        public SiegeKind Kind { get; set; }
        public int Seed { get; set; }
        public string AttackerFactionId { get; set; } = string.Empty;
        public int ThreatTier { get; set; } = 1;
        public SiegeLedgerStatus Status { get; set; } = SiegeLedgerStatus.Prepared;
        public LoadoutSnapshot DeployedLoadout { get; set; } = new LoadoutSnapshot();
        public int StartedCredits { get; set; }
        public int FuelReserved { get; set; }
        public int FuelConsumed { get; set; }
        public bool GeneratorOnAtStart { get; set; }
        public long DamageRevision { get; set; }
        public float SurvivalSeconds { get; set; }
        public int EnemiesDefeated { get; set; }
        public SiegeOutcomeKind CapturedOutcome { get; set; } = SiegeOutcomeKind.None;
        public LoadoutSnapshot CapturedSurvivors { get; set; }
        /// <summary>Null means not captured yet; empty means none left.</summary>
        public List<HideoutFortificationRecord> CapturedFortifications { get; set; }
        /// <summary>Null means not captured yet; empty means none left.</summary>
        public List<HideoutTrapRecord> CapturedTraps { get; set; }
        /// <summary>Health of the built barricades by furniture id. Null means not captured yet.</summary>
        public Dictionary<string, int> CapturedBarricades { get; set; }
        /// <summary>What has happened to the player's men. Null means not captured yet.</summary>
        public List<PersonFate> CapturedPeople { get; set; }
        /// <summary>Blood and mud inside the house. Null means not captured yet.</summary>
        public List<HideoutMessRecord> CapturedMess { get; set; }
        /// <summary>The player's, as a share of the maximum. Null means not captured yet.</summary>
        public float? CapturedHealth { get; set; }
        public List<SerializedItem> RewardManifest { get; set; } = new List<SerializedItem>();
        public bool CheckpointMirrorPending { get; set; }
        public string FailureReason { get; set; } = string.Empty;
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        public ActiveSiegeLedger Clone()
        {
            var copy = new ActiveSiegeLedger
            {
                SiegeId = SiegeId ?? string.Empty,
                Kind = Kind,
                Seed = Seed,
                AttackerFactionId = AttackerFactionId ?? string.Empty,
                ThreatTier = ThreatTier,
                Status = Status,
                DeployedLoadout = DeployedLoadout?.Clone() ?? new LoadoutSnapshot(),
                StartedCredits = StartedCredits,
                FuelReserved = FuelReserved,
                FuelConsumed = FuelConsumed,
                GeneratorOnAtStart = GeneratorOnAtStart,
                DamageRevision = DamageRevision,
                SurvivalSeconds = SurvivalSeconds,
                EnemiesDefeated = EnemiesDefeated,
                CapturedOutcome = CapturedOutcome,
                CapturedSurvivors = CapturedSurvivors?.Clone(),
                CapturedFortifications = CloneList(CapturedFortifications, f => f.Clone()),
                CapturedTraps = CloneList(CapturedTraps, t => t.Clone()),
                CapturedBarricades = CapturedBarricades == null ? null : new Dictionary<string, int>(CapturedBarricades),
                CapturedPeople = CloneList(CapturedPeople, p => p.Clone()),
                CapturedMess = CloneList(CapturedMess, m => m.Clone()),
                CapturedHealth = CapturedHealth,
                RewardManifest = new List<SerializedItem>(),
                CheckpointMirrorPending = CheckpointMirrorPending,
                FailureReason = FailureReason ?? string.Empty,
                StartedUtc = StartedUtc,
                UpdatedUtc = UpdatedUtc
            };
            if (RewardManifest != null)
            {
                foreach (var item in RewardManifest)
                {
                    if (item != null)
                        copy.RewardManifest.Add(item.Clone());
                }
            }
            return copy;
        }

        private static List<T> CloneList<T>(List<T> source, Func<T, T> cloner) where T : class
        {
            if (source == null)
                return null;
            var copy = new List<T>(source.Count);
            foreach (var item in source)
            {
                if (item != null)
                    copy.Add(cloner(item));
            }
            return copy;
        }
    }

    public sealed class CompletedSiegeRecord
    {
        public string SiegeId { get; set; } = string.Empty;
        public SiegeKind Kind { get; set; }
        public SiegeOutcomeKind Outcome { get; set; }
        public int ThreatTier { get; set; } = 1;
        public float SurvivalSeconds { get; set; }
        public int FuelConsumed { get; set; }
        public int CreditsDelta { get; set; }
        public int StandingDelta { get; set; }
        public int RawEssenceEarned { get; set; }
        public int HeatAfter { get; set; }
        public int LostKitValue { get; set; }
        public int EnemiesDefeated { get; set; }
        public string AttackerFactionId { get; set; } = string.Empty;
        public string FailureReason { get; set; } = string.Empty;
        public string BonusNotes { get; set; } = string.Empty;
        public DateTime CompletedUtc { get; set; } = DateTime.UtcNow;

        public CompletedSiegeRecord Clone()
        {
            return new CompletedSiegeRecord
            {
                SiegeId = SiegeId ?? string.Empty,
                Kind = Kind,
                Outcome = Outcome,
                ThreatTier = ThreatTier,
                SurvivalSeconds = SurvivalSeconds,
                FuelConsumed = FuelConsumed,
                CreditsDelta = CreditsDelta,
                StandingDelta = StandingDelta,
                RawEssenceEarned = RawEssenceEarned,
                HeatAfter = HeatAfter,
                LostKitValue = LostKitValue,
                EnemiesDefeated = EnemiesDefeated,
                AttackerFactionId = AttackerFactionId ?? string.Empty,
                FailureReason = FailureReason ?? string.Empty,
                BonusNotes = BonusNotes ?? string.Empty,
                CompletedUtc = CompletedUtc
            };
        }
    }

    public sealed class SiegeOutcomeCapture
    {
        public string SiegeId { get; set; } = string.Empty;
        public SiegeOutcomeKind Outcome { get; set; }
        public LoadoutSnapshot SurvivingLoadout { get; set; }
        /// <summary>Null means not captured; empty means none left.</summary>
        public List<HideoutFortificationRecord> Fortifications { get; set; }
        /// <summary>Null means not captured; empty means none left.</summary>
        public List<HideoutTrapRecord> Traps { get; set; }
        /// <summary>Health of the built barricades by furniture id. Null means not captured.</summary>
        public Dictionary<string, int> Barricades { get; set; }
        /// <summary>Null means not captured.</summary>
        public List<PersonFate> People { get; set; }
        /// <summary>Null means not captured.</summary>
        public List<HideoutMessRecord> Mess { get; set; }
        /// <summary>The player's, as a share of the maximum. Null means not captured.</summary>
        public float? Health { get; set; }
        public int FuelConsumed { get; set; }
        public float SurvivalSeconds { get; set; }
        public int EnemiesDefeated { get; set; }
        public string FailureReason { get; set; } = string.Empty;
    }

    public sealed class SiegeSummaryReport
    {
        public string SiegeId { get; set; } = string.Empty;
        public SiegeKind Kind { get; set; }
        public SiegeOutcomeKind Outcome { get; set; }
        public int ThreatTier { get; set; } = 1;
        public float SurvivalSeconds { get; set; }
        public int FuelConsumed { get; set; }
        public int CreditsDelta { get; set; }
        public int StandingDelta { get; set; }
        public int RawEssenceEarned { get; set; }
        public int HeatAfter { get; set; }
        public int EnemiesDefeated { get; set; }
        public int LostKitValue { get; set; }
        public int ReclaimedIssuedCount { get; set; }
        public List<SummaryItemLine> RecoveredItems { get; set; } = new List<SummaryItemLine>();
        public List<SummaryItemLine> RewardItems { get; set; } = new List<SummaryItemLine>();
        public List<SummaryItemLine> LostItems { get; set; } = new List<SummaryItemLine>();
        public List<string> ContractUpdates { get; set; } = new List<string>();
        public List<string> QuestUpdates { get; set; } = new List<string>();
        public string BonusNotes { get; set; } = string.Empty;
        /// <summary>One line for each of the player's men who was killed or wounded.</summary>
        public List<string> PeopleUpdates { get; set; } = new List<string>();
        public List<SquadReportLine> Squad { get; set; } = new List<SquadReportLine>();
        public string AttackerFactionId { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
    }

    public sealed class MerchantState
    {
        public int RotationIndex { get; set; }
        public string ActiveMerchantId { get; set; } = "wolfman";
        public string CalledMerchantId { get; set; } = string.Empty;
        public long VisitSequence { get; set; } = 1;

        public MerchantState Clone()
        {
            return new MerchantState
            {
                RotationIndex = RotationIndex,
                ActiveMerchantId = ActiveMerchantId ?? "wolfman",
                CalledMerchantId = CalledMerchantId ?? string.Empty,
                VisitSequence = VisitSequence
            };
        }
    }

    public sealed class HideoutUpgradeState
    {
        public int PackRigLevel { get; set; }
        public int FieldRadioLevel { get; set; }
        public int MedStationLevel { get; set; }
        public int WorkbenchLevel { get; set; } = 1;
        public int SmugglerStashLevel { get; set; }
        public int SecureCaseLevel { get; set; }
        public int WeaponBenchLevel { get; set; }

        public HideoutUpgradeState Clone()
        {
            return new HideoutUpgradeState
            {
                PackRigLevel = PackRigLevel,
                FieldRadioLevel = FieldRadioLevel,
                MedStationLevel = MedStationLevel,
                WorkbenchLevel = WorkbenchLevel,
                SmugglerStashLevel = SmugglerStashLevel,
                SecureCaseLevel = SecureCaseLevel,
                WeaponBenchLevel = WeaponBenchLevel
            };
        }
    }

    public sealed class LegacyCapacityEntitlements
    {
        public int MinBackpackSlots { get; set; }
        public int MinHotbarSlots { get; set; }
        public int MinStashSlots { get; set; }

        public LegacyCapacityEntitlements Clone()
        {
            return new LegacyCapacityEntitlements
            {
                MinBackpackSlots = MinBackpackSlots,
                MinHotbarSlots = MinHotbarSlots,
                MinStashSlots = MinStashSlots
            };
        }
    }

    public sealed class ContractProgressEntry
    {
        public string ContractId { get; set; } = string.Empty;
        public string InstanceId { get; set; } = Guid.NewGuid().ToString("N");
        public int Progress { get; set; }
        public int Target { get; set; } = 1;
        public bool Completed { get; set; }
        public bool Claimed { get; set; }
        public DateTime AcceptedUtc { get; set; } = DateTime.UtcNow;

        public ContractProgressEntry Clone()
        {
            return new ContractProgressEntry
            {
                ContractId = ContractId ?? string.Empty,
                InstanceId = InstanceId ?? string.Empty,
                Progress = Progress,
                Target = Target,
                Completed = Completed,
                Claimed = Claimed,
                AcceptedUtc = AcceptedUtc
            };
        }
    }

    public sealed class ContractBoardState
    {
        public List<ContractProgressEntry> ActiveContracts { get; set; } = new List<ContractProgressEntry>();
        public List<string> CompletedHistory { get; set; } = new List<string>();
        public int RerollSeed { get; set; } = 1337;

        public ContractBoardState Clone()
        {
            var copy = new ContractBoardState
            {
                ActiveContracts = new List<ContractProgressEntry>(),
                CompletedHistory = new List<string>(),
                RerollSeed = RerollSeed
            };
            if (ActiveContracts != null)
            {
                foreach (var entry in ActiveContracts)
                {
                    if (entry != null)
                        copy.ActiveContracts.Add(entry.Clone());
                }
            }
            if (CompletedHistory != null)
                copy.CompletedHistory.AddRange(CompletedHistory);
            return copy;
        }
    }

    public sealed class CapturedRaidFacts
    {
        public string SectorId { get; set; } = string.Empty;
        public string ExtractionKind { get; set; } = string.Empty;
        public int PlayerAttributedKills { get; set; }
        public int ScavKills { get; set; }
        public int MutantKills { get; set; }
        public bool HvtDefeated { get; set; }
        public string HvtName { get; set; } = string.Empty;
        /// <summary>The ids of all bosses the player killed, also of those that are no HVT.</summary>
        public List<string> BossesDefeated { get; set; } = new List<string>();
        public List<string> BossPartsLeft { get; set; } = new List<string>();
        public bool LastTransmissionIntercepted { get; set; }
        public bool NightfallReached { get; set; }
        public int VaultsUnlocked { get; set; }
        public List<string> VaultIdsUnlocked { get; set; } = new List<string>();
        public int FieldCachesLooted { get; set; }
        public int TransmissionsLooted { get; set; }
        public Dictionary<string, int> KillsByCategory { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> FactionKills { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public List<PersonFate> People { get; set; } = new List<PersonFate>();
        /// <summary>The dead of each side in each area, whoever killed them; see WarPolicy.LossKey.</summary>
        public Dictionary<string, int> AreaLosses { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Those of <see cref="AreaLosses"/> that the player or the team killed.</summary>
        public Dictionary<string, int> AreaKills { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Outposts the player has set on fire, as WarPolicy.LossKey of the area and its holder.</summary>
        public List<string> BurnedOutposts { get; set; } = new List<string>();
        /// <summary>Outposts the player has paid for, written the same way. The price is in <see cref="TradeCredits"/>.</summary>
        public List<string> ReinforcedOutposts { get; set; } = new List<string>();
        /// <summary>At the base of a faction that was not hostile at the time.</summary>
        public bool BaseTheft { get; set; }
        public bool BaseChiefKilled { get; set; }
        public bool BaseArmoryOpened { get; set; }
        /// <summary>An officer has taken what the armory of his own faction holds. Nobody minds.</summary>
        public bool BaseArmoryIssued { get; set; }
        /// <summary>The attack on that base is over, and the attackers have lost.</summary>
        public bool BaseDefended { get; set; }
        /// <summary>And the player killed the one who led the attack.</summary>
        public bool AssaultLeaderKilled { get; set; }
        /// <summary>The attackers have won: the chief or half the men fell, though not by the player's hand.</summary>
        public bool BaseLost { get; set; }
        /// <summary>Earned (or, below 0, spent) with the merchant of a base. Counts whatever the outcome.</summary>
        public int TradeCredits { get; set; }
        /// <summary>What the player sold there. It is neither lost nor insured any more.</summary>
        public List<string> SoldInstanceIds { get; set; } = new List<string>();
        /// <summary>Factions whose chief received supplies in person during this raid or visit.</summary>
        public List<string> SuppliedFactions { get; set; } = new List<string>();
        /// <summary>The player's on the way out, as a share of the maximum. Null means not captured.</summary>
        public float? Health { get; set; }

        public CapturedRaidFacts Clone()
        {
            var copy = new CapturedRaidFacts
            {
                SectorId = SectorId ?? string.Empty,
                ExtractionKind = ExtractionKind ?? string.Empty,
                PlayerAttributedKills = PlayerAttributedKills,
                ScavKills = ScavKills,
                MutantKills = MutantKills,
                HvtDefeated = HvtDefeated,
                HvtName = HvtName ?? string.Empty,
                BossesDefeated = new List<string>((BossesDefeated ?? new List<string>()).Where(id => !string.IsNullOrEmpty(id))),
                BossPartsLeft = new List<string>(BossPartsLeft ?? new List<string>()),
                LastTransmissionIntercepted = LastTransmissionIntercepted,
                NightfallReached = NightfallReached,
                VaultsUnlocked = VaultsUnlocked,
                VaultIdsUnlocked = new List<string>(),
                FieldCachesLooted = FieldCachesLooted,
                TransmissionsLooted = TransmissionsLooted,
                BurnedOutposts = new List<string>((BurnedOutposts ?? new List<string>()).Where(key => !string.IsNullOrEmpty(key))),
                ReinforcedOutposts = new List<string>((ReinforcedOutposts ?? new List<string>()).Where(key => !string.IsNullOrEmpty(key))),
                BaseTheft = BaseTheft,
                BaseChiefKilled = BaseChiefKilled,
                BaseArmoryOpened = BaseArmoryOpened,
                BaseArmoryIssued = BaseArmoryIssued,
                BaseDefended = BaseDefended,
                AssaultLeaderKilled = AssaultLeaderKilled,
                BaseLost = BaseLost,
                TradeCredits = TradeCredits,
                Health = Health,
                SoldInstanceIds = new List<string>((SoldInstanceIds ?? new List<string>()).Where(id => !string.IsNullOrEmpty(id))),
                SuppliedFactions = new List<string>((SuppliedFactions ?? new List<string>()).Where(id => !string.IsNullOrEmpty(id))),
                KillsByCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                FactionKills = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                AreaLosses = new Dictionary<string, int>(AreaLosses ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase),
                AreaKills = new Dictionary<string, int>(AreaKills ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase),
                People = new List<PersonFate>((People ?? new List<PersonFate>()).Where(fate => fate != null).Select(fate => fate.Clone()))
            };
            if (VaultIdsUnlocked != null)
            {
                foreach (var id in VaultIdsUnlocked)
                {
                    if (!string.IsNullOrEmpty(id))
                        copy.VaultIdsUnlocked.Add(id);
                }
            }
            if (KillsByCategory != null)
            {
                foreach (var kv in KillsByCategory)
                {
                    if (!string.IsNullOrEmpty(kv.Key))
                        copy.KillsByCategory[kv.Key] = kv.Value;
                }
            }
            if (FactionKills != null)
            {
                foreach (var kv in FactionKills)
                {
                    if (!string.IsNullOrEmpty(kv.Key))
                        copy.FactionKills[kv.Key] = kv.Value;
                }
            }
            return copy;
        }
    }

    public sealed class LoadoutPresetEntry
    {
        public string TypeId { get; set; } = string.Empty;
        public int Amount { get; set; }
        public int PreferredSlot { get; set; } = -1;
        public bool PutInHotbar { get; set; }

        public LoadoutPresetEntry Clone()
        {
            return new LoadoutPresetEntry
            {
                TypeId = TypeId ?? string.Empty,
                Amount = Amount,
                PreferredSlot = PreferredSlot,
                PutInHotbar = PutInHotbar
            };
        }
    }

    public sealed class LoadoutPreset
    {
        public string Name { get; set; } = string.Empty;
        public List<LoadoutPresetEntry> Entries { get; set; } = new List<LoadoutPresetEntry>();

        public LoadoutPreset Clone()
        {
            var copy = new LoadoutPreset { Name = Name ?? string.Empty };
            if (Entries != null)
            {
                foreach (var entry in Entries)
                {
                    if (entry != null)
                        copy.Entries.Add(entry.Clone());
                }
            }
            return copy;
        }
    }

    public sealed class MerchantQuestProgress
    {
        public string MerchantId { get; set; } = string.Empty;
        public List<string> CompletedStepIds { get; set; } = new List<string>();
        public string ActiveStepId { get; set; } = string.Empty;
        public int Progress { get; set; }
        public bool Completed { get; set; }

        public MerchantQuestProgress Clone()
        {
            var copy = new MerchantQuestProgress
            {
                MerchantId = MerchantId ?? string.Empty,
                ActiveStepId = ActiveStepId ?? string.Empty,
                Progress = Progress,
                Completed = Completed
            };
            if (CompletedStepIds != null)
                copy.CompletedStepIds.AddRange(CompletedStepIds);
            return copy;
        }
    }

    /// <summary>What was insured when the raid was deployed, at the terms quoted then.</summary>
    public sealed class RaidInsuranceLedger
    {
        public int FeePaid { get; set; }
        public List<string> InsuredInstanceIds { get; set; } = new List<string>();
        public int RecoveryPercent { get; set; }
        public int MaturesAfterOperations { get; set; }

        public RaidInsuranceLedger Clone()
        {
            var copy = new RaidInsuranceLedger
            {
                FeePaid = FeePaid,
                RecoveryPercent = RecoveryPercent,
                MaturesAfterOperations = MaturesAfterOperations
            };
            if (InsuredInstanceIds != null)
                copy.InsuredInstanceIds.AddRange(InsuredInstanceIds);
            return copy;
        }
    }

    public sealed class InsuranceDelivery
    {
        public string DeliveryId { get; set; } = string.Empty;
        public int RemainingOperations { get; set; }
        public List<SerializedItem> Items { get; set; } = new List<SerializedItem>();

        public InsuranceDelivery Clone()
        {
            var copy = new InsuranceDelivery
            {
                DeliveryId = DeliveryId ?? string.Empty,
                RemainingOperations = RemainingOperations
            };
            if (Items != null)
            {
                foreach (var item in Items)
                {
                    if (item != null)
                        copy.Items.Add(item.Clone());
                }
            }
            return copy;
        }
    }

    public sealed class DeploymentOptions
    {
        public bool Insure { get; set; }
        public int QuotedInsuranceFee { get; set; }
    }

    public sealed class CapacityPlan
    {
        public int BackpackSlots { get; set; } = 12;
        public int HotbarSlots { get; set; } = 3;
        public int StashSlots { get; set; } = 44;
        public int SecurePouchSlots { get; set; } = 1;
        public float BonusMaxHealth { get; set; }
        public float BonusMaxStamina { get; set; }
        public int WorkbenchLevel { get; set; } = 1;
        public float RepairDiscountFraction { get; set; }
        public float LastTransmissionLeadSeconds { get; set; }
        public bool MerchantCallInUnlocked { get; set; }
        public bool AutoHealInHideout { get; set; }
    }

    public sealed class ActiveRunLedger
    {
        public string RunId { get; set; } = string.Empty;
        public string SectorId { get; set; } = "silent_forest";
        public RunLedgerStatus Status { get; set; } = RunLedgerStatus.Prepared;
        public int WorldSeed { get; set; }
        public LoadoutSnapshot DeployedLoadout { get; set; } = new LoadoutSnapshot();
        public RunOutcomeKind CapturedOutcome { get; set; } = RunOutcomeKind.None;
        public LoadoutSnapshot CapturedInventory { get; set; }
        public SerializedInventory DeployedSecurePouch { get; set; } = SerializedInventory.Empty(1);
        public SerializedInventory SecurePouchFloor { get; set; } = SerializedInventory.Empty(1);
        public SerializedInventory CapturedSecurePouch { get; set; }
        public bool CheckpointMirrorPending { get; set; }
        public bool EmergencyTreatmentDeployed { get; set; }
        public CapturedRaidFacts CapturedFacts { get; set; } = new CapturedRaidFacts();
        public float SurvivalSeconds { get; set; }
        public bool ReachedNightfall { get; set; }
        public bool LootedLastTransmission { get; set; }
        public string ExtractionPointName { get; set; } = string.Empty;
        public string FailureReason { get; set; } = string.Empty;
        /// <summary>The key paid to enter, held here until the raid starts. Null if the sector asked for none.</summary>
        public SerializedItem EntryKeyEscrow { get; set; }
        /// <summary>Null means that the raid is not insured.</summary>
        public RaidInsuranceLedger Insurance { get; set; }
        public string ConditionId { get; set; } = string.Empty;
        public int ConditionEssenceBonus { get; set; }
        public int ConditionHeatBonus { get; set; }
        public int ConditionCreditBonus { get; set; }
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        public ActiveRunLedger Clone()
        {
            return new ActiveRunLedger
            {
                RunId = RunId,
                SectorId = SectorId,
                Status = Status,
                WorldSeed = WorldSeed,
                DeployedLoadout = DeployedLoadout?.Clone() ?? new LoadoutSnapshot(),
                CapturedOutcome = CapturedOutcome,
                CapturedInventory = CapturedInventory?.Clone(),
                DeployedSecurePouch = DeployedSecurePouch?.Clone() ?? SerializedInventory.Empty(1),
                SecurePouchFloor = SecurePouchFloor?.Clone() ?? SerializedInventory.Empty(1),
                CapturedSecurePouch = CapturedSecurePouch?.Clone(),
                CheckpointMirrorPending = CheckpointMirrorPending,
                EmergencyTreatmentDeployed = EmergencyTreatmentDeployed,
                CapturedFacts = CapturedFacts?.Clone() ?? new CapturedRaidFacts(),
                SurvivalSeconds = SurvivalSeconds,
                ReachedNightfall = ReachedNightfall,
                LootedLastTransmission = LootedLastTransmission,
                ExtractionPointName = ExtractionPointName,
                FailureReason = FailureReason,
                EntryKeyEscrow = EntryKeyEscrow?.Clone(),
                Insurance = Insurance?.Clone(),
                ConditionId = ConditionId ?? string.Empty,
                ConditionEssenceBonus = ConditionEssenceBonus,
                ConditionHeatBonus = ConditionHeatBonus,
                ConditionCreditBonus = ConditionCreditBonus,
                StartedUtc = StartedUtc,
                UpdatedUtc = UpdatedUtc
            };
        }
    }

    public sealed class CompletedRunRecord
    {
        public string RunId { get; set; } = string.Empty;
        public string SectorId { get; set; } = string.Empty;
        public RunOutcomeKind Outcome { get; set; }
        public float SurvivalSeconds { get; set; }
        public int EstimatedHaulValue { get; set; }
        public int LostKitValue { get; set; }
        public int StandingDelta { get; set; }
        public int RecoveredItemCount { get; set; }
        public int LostItemCount { get; set; }
        public bool ReachedNightfall { get; set; }
        public bool LootedLastTransmission { get; set; }
        public string ExtractionPointName { get; set; } = string.Empty;
        public string ExtractionKind { get; set; } = string.Empty;
        public int PlayerKills { get; set; }
        public int ScavKills { get; set; }
        public int MutantKills { get; set; }
        public bool HvtDefeated { get; set; }
        public string HvtName { get; set; } = string.Empty;
        public int VaultsUnlocked { get; set; }
        public List<string> VaultIdsUnlocked { get; set; } = new List<string>();
        public int SecuredItemCount { get; set; }
        public int RawEssenceEarned { get; set; }
        public int HeatDelta { get; set; }
        public int HeatAfter { get; set; }
        public bool SiegeTriggered { get; set; }
        public string EntryKeyConsumedTypeId { get; set; } = string.Empty;
        public int InsuranceFeePaid { get; set; }
        public int InsuranceRecoveredCount { get; set; }
        public int InsuranceEligibleCount { get; set; }
        public string InsuranceStatus { get; set; } = string.Empty;
        public string ConditionId { get; set; } = string.Empty;
        public int CreditsDelta { get; set; }
        /// <summary>The part of <see cref="CreditsDelta"/> paid by rivals of the factions whose members were killed.</summary>
        public int FactionBountyCredits { get; set; }
        public Dictionary<string, int> FactionStandingDeltas { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public DateTime CompletedUtc { get; set; } = DateTime.UtcNow;

        public CompletedRunRecord Clone()
        {
            var copy = new CompletedRunRecord
            {
                RunId = RunId,
                SectorId = SectorId,
                Outcome = Outcome,
                SurvivalSeconds = SurvivalSeconds,
                EstimatedHaulValue = EstimatedHaulValue,
                LostKitValue = LostKitValue,
                StandingDelta = StandingDelta,
                RecoveredItemCount = RecoveredItemCount,
                LostItemCount = LostItemCount,
                ReachedNightfall = ReachedNightfall,
                LootedLastTransmission = LootedLastTransmission,
                ExtractionPointName = ExtractionPointName,
                ExtractionKind = ExtractionKind,
                PlayerKills = PlayerKills,
                ScavKills = ScavKills,
                MutantKills = MutantKills,
                HvtDefeated = HvtDefeated,
                HvtName = HvtName,
                VaultsUnlocked = VaultsUnlocked,
                VaultIdsUnlocked = new List<string>(),
                SecuredItemCount = SecuredItemCount,
                RawEssenceEarned = RawEssenceEarned,
                HeatDelta = HeatDelta,
                HeatAfter = HeatAfter,
                SiegeTriggered = SiegeTriggered,
                EntryKeyConsumedTypeId = EntryKeyConsumedTypeId ?? string.Empty,
                InsuranceFeePaid = InsuranceFeePaid,
                InsuranceRecoveredCount = InsuranceRecoveredCount,
                InsuranceEligibleCount = InsuranceEligibleCount,
                InsuranceStatus = InsuranceStatus ?? string.Empty,
                ConditionId = ConditionId ?? string.Empty,
                CreditsDelta = CreditsDelta,
                FactionBountyCredits = FactionBountyCredits,
                FactionStandingDeltas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                CompletedUtc = CompletedUtc
            };
            if (VaultIdsUnlocked != null)
            {
                foreach (var id in VaultIdsUnlocked)
                {
                    if (!string.IsNullOrEmpty(id))
                        copy.VaultIdsUnlocked.Add(id);
                }
            }
            if (FactionStandingDeltas != null)
            {
                foreach (var kv in FactionStandingDeltas)
                {
                    if (!string.IsNullOrEmpty(kv.Key))
                        copy.FactionStandingDeltas[kv.Key] = kv.Value;
                }
            }
            return copy;
        }
    }

    public sealed class RunOutcomeCapture
    {
        public string RunId { get; set; } = string.Empty;
        public RunOutcomeKind Outcome { get; set; }
        public LoadoutSnapshot SurvivingInventory { get; set; }
        public SerializedInventory SecurePouch { get; set; }
        public CapturedRaidFacts Facts { get; set; }
        public float SurvivalSeconds { get; set; }
        public bool ReachedNightfall { get; set; }
        public bool LootedLastTransmission { get; set; }
        public string ExtractionPointName { get; set; } = string.Empty;
        public string FailureReason { get; set; } = string.Empty;
    }

    public sealed class CheckpointBurnResult
    {
        public bool Success { get; set; }
        public bool MirrorSynced { get; set; }
        public bool WasInFloor { get; set; }
        public long NewCampaignRevision { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public sealed class RaidSummaryReport
    {
        public string RunId { get; set; } = string.Empty;
        public string SectorDisplayName { get; set; } = "SILENT FOREST";
        public RunOutcomeKind Outcome { get; set; }
        public float SurvivalSeconds { get; set; }
        public bool ReachedNightfall { get; set; }
        public bool LootedLastTransmission { get; set; }
        public string ExtractionPointName { get; set; } = string.Empty;
        public string ExtractionKind { get; set; } = string.Empty;
        public int EstimatedHaulValue { get; set; }
        public int LostKitValue { get; set; }
        public int StandingDelta { get; set; }
        public int ReclaimedIssuedCount { get; set; }
        public int PlayerKills { get; set; }
        public int ScavKills { get; set; }
        public int MutantKills { get; set; }
        public bool HvtDefeated { get; set; }
        public string HvtName { get; set; } = string.Empty;
        public int VaultsUnlocked { get; set; }
        public List<string> VaultIdsUnlocked { get; set; } = new List<string>();
        public int SecuredItemCount { get; set; }
        public int RawEssenceEarned { get; set; }
        public int HeatDelta { get; set; }
        public int HeatAfter { get; set; }
        public bool SiegeTriggered { get; set; }
        public string EntryKeyConsumedName { get; set; } = string.Empty;
        public bool EntryKeyRefunded { get; set; }
        public int InsuranceFeePaid { get; set; }
        public int InsuranceRecoveredCount { get; set; }
        public int InsuranceEligibleCount { get; set; }
        public string InsuranceStatus { get; set; } = string.Empty;
        public string ConditionId { get; set; } = string.Empty;
        public string ConditionDisplayName { get; set; } = string.Empty;
        public int CreditsDelta { get; set; }
        /// <summary>The part of <see cref="CreditsDelta"/> paid by rivals of the factions whose members were killed.</summary>
        public int FactionBountyCredits { get; set; }
        public Dictionary<string, int> FactionStandingDeltas { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public int TradeCredits { get; set; }
        /// <summary>A visit to a base, for which no time passed.</summary>
        public bool IsVisit { get; set; }
        /// <summary>One line for each area that changed hands or is newly fought over.</summary>
        public List<string> WarUpdates { get; set; } = new List<string>();
        /// <summary>One line for each faction that lost or gained men.</summary>
        public List<string> PeopleUpdates { get; set; } = new List<string>();
        public List<SquadReportLine> Squad { get; set; } = new List<SquadReportLine>();
        public List<SummaryItemLine> SecuredItems { get; set; } = new List<SummaryItemLine>();
        public string NextMerchantName { get; set; } = string.Empty;
        public List<string> ContractUpdates { get; set; } = new List<string>();
        public List<string> QuestUpdates { get; set; } = new List<string>();
        public List<SummaryItemLine> RecoveredItems { get; set; } = new List<SummaryItemLine>();
        public List<SummaryItemLine> LostItems { get; set; } = new List<SummaryItemLine>();
        public string Notes { get; set; } = string.Empty;
    }

    public sealed class SummaryItemLine
    {
        public string TypeId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int Amount { get; set; }
        public int Ammo { get; set; }
        public float Durability { get; set; }
        public int EstimatedValue { get; set; }
        public ItemOrigin Origin { get; set; }
    }

    public sealed class CampaignProfile
    {
        public const int CurrentSchemaVersion = 4;
        public const int TargetMilestone3SchemaVersion = 3;
        public const int TargetMilestone4SchemaVersion = 4;
        public const int CurrentReaderMilestone = 450;
        public const int TargetMilestone4BReaderMilestone = 410;
        public const int TargetMilestone5ReaderMilestone = 420;
        public const int TargetMilestone6ReaderMilestone = 430;
        public const int TargetMilestone7ReaderMilestone = 440;
        public const int TargetMilestone8ReaderMilestone = 450;
        public const int LoadoutPresetSlots = 3;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public int MinimumReaderMilestone { get; set; } = CurrentReaderMilestone;
        public long CampaignRevision { get; set; }
        public int Credits { get; set; }
        public int Standing { get; set; }
        /// <summary>Relations in the field. Never affects shops; see <see cref="MerchantTrust"/>.</summary>
        public Dictionary<string, int> FactionStanding { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> MerchantTrust { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public HomeInventorySnapshot HomeInventory { get; set; } = new HomeInventorySnapshot();
        public SerializedInventory SecurePouch { get; set; } = SerializedInventory.Empty(1);
        public List<string> UnlockedFlags { get; set; } = new List<string>();
        public MerchantState MerchantState { get; set; } = new MerchantState();
        public HideoutUpgradeState Upgrades { get; set; } = new HideoutUpgradeState();
        public HideoutState Hideout { get; set; } = new HideoutState();
        public ContractBoardState Contracts { get; set; } = new ContractBoardState();
        public LegacyCapacityEntitlements LegacyEntitlements { get; set; } = new LegacyCapacityEntitlements();
        public List<SerializedItem> OverflowItems { get; set; } = new List<SerializedItem>();
        public ActiveRunLedger ActiveRun { get; set; }
        public ActiveSiegeLedger ActiveSiege { get; set; }
        public List<CompletedRunRecord> CompletedRuns { get; set; } = new List<CompletedRunRecord>();
        public List<CompletedSiegeRecord> CompletedSieges { get; set; } = new List<CompletedSiegeRecord>();
        public string ActiveRecoveryKitId { get; set; } = string.Empty;
        /// <summary>Null marks an empty slot. The store saves and loads exactly <see cref="LoadoutPresetSlots"/> entries.</summary>
        public List<LoadoutPreset> LoadoutPresets { get; set; } = new List<LoadoutPreset> { null, null, null };
        public List<MerchantQuestProgress> Questlines { get; set; } = new List<MerchantQuestProgress>();
        public List<InsuranceDelivery> InsuranceDeliveries { get; set; } = new List<InsuranceDelivery>();
        /// <summary>Null until the first deployment that knows about people; see PeopleRoster.</summary>
        public PeopleState Population { get; set; }
        /// <summary>Null until the first deployment that knows about the war; see WarPolicy.</summary>
        public WarState War { get; set; }
        public long ConditionEpoch { get; set; }
        public int TotalExtractions { get; set; }
        public int TotalDeaths { get; set; }
        public int TotalAbandons { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        public CampaignProfile Clone()
        {
            var copy = new CampaignProfile
            {
                SchemaVersion = SchemaVersion,
                MinimumReaderMilestone = MinimumReaderMilestone,
                CampaignRevision = CampaignRevision,
                Credits = Credits,
                Standing = Standing,
                FactionStanding = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                MerchantTrust = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                HomeInventory = HomeInventory?.Clone() ?? new HomeInventorySnapshot(),
                SecurePouch = SecurePouch?.Clone() ?? SerializedInventory.Empty(1),
                UnlockedFlags = new List<string>(),
                MerchantState = MerchantState?.Clone() ?? new MerchantState(),
                Upgrades = Upgrades?.Clone() ?? new HideoutUpgradeState(),
                Hideout = Hideout?.Clone() ?? new HideoutState(),
                Contracts = Contracts?.Clone() ?? new ContractBoardState(),
                LegacyEntitlements = LegacyEntitlements?.Clone() ?? new LegacyCapacityEntitlements(),
                OverflowItems = new List<SerializedItem>(),
                ActiveRun = ActiveRun?.Clone(),
                ActiveSiege = ActiveSiege?.Clone(),
                CompletedRuns = new List<CompletedRunRecord>(),
                CompletedSieges = new List<CompletedSiegeRecord>(),
                ActiveRecoveryKitId = ActiveRecoveryKitId,
                LoadoutPresets = LoadoutPresets?.ConvertAll(p => p?.Clone()) ?? NormalizeLoadoutPresets(null),
                Questlines = new List<MerchantQuestProgress>(),
                InsuranceDeliveries = new List<InsuranceDelivery>(),
                Population = Population?.Clone(),
                War = War?.Clone(),
                ConditionEpoch = ConditionEpoch,
                TotalExtractions = TotalExtractions,
                TotalDeaths = TotalDeaths,
                TotalAbandons = TotalAbandons,
                CreatedUtc = CreatedUtc,
                UpdatedUtc = UpdatedUtc
            };

            if (UnlockedFlags != null)
            {
                foreach (var flag in UnlockedFlags)
                {
                    if (!string.IsNullOrEmpty(flag))
                        copy.UnlockedFlags.Add(flag);
                }
            }

            if (FactionStanding != null)
            {
                foreach (var kv in FactionStanding)
                {
                    if (!string.IsNullOrEmpty(kv.Key))
                        copy.FactionStanding[kv.Key] = kv.Value;
                }
            }

            if (MerchantTrust != null)
            {
                foreach (var kv in MerchantTrust)
                {
                    if (!string.IsNullOrEmpty(kv.Key))
                        copy.MerchantTrust[kv.Key] = kv.Value;
                }
            }

            if (OverflowItems != null)
            {
                foreach (var item in OverflowItems)
                {
                    if (item != null)
                        copy.OverflowItems.Add(item.Clone());
                }
            }

            if (CompletedRuns != null)
            {
                foreach (var run in CompletedRuns)
                {
                    if (run == null) continue;
                    copy.CompletedRuns.Add(run.Clone());
                }
            }

            if (CompletedSieges != null)
            {
                foreach (var siege in CompletedSieges)
                {
                    if (siege == null) continue;
                    copy.CompletedSieges.Add(siege.Clone());
                }
            }

            if (Questlines != null)
            {
                foreach (var quest in Questlines)
                {
                    if (quest != null)
                        copy.Questlines.Add(quest.Clone());
                }
            }

            if (InsuranceDeliveries != null)
            {
                foreach (var delivery in InsuranceDeliveries)
                {
                    if (delivery != null)
                        copy.InsuranceDeliveries.Add(delivery.Clone());
                }
            }

            return copy;
        }

        /// <summary>The same presets in exactly <see cref="LoadoutPresetSlots"/> slots. Empty slots keep their position; anything beyond is dropped.</summary>
        public static List<LoadoutPreset> NormalizeLoadoutPresets(List<LoadoutPreset> presets)
        {
            var slots = new List<LoadoutPreset>(LoadoutPresetSlots);
            for (var i = 0; i < LoadoutPresetSlots; i++)
                slots.Add(presets != null && i < presets.Count ? presets[i] : null);
            return slots;
        }
    }

    public sealed class RevisionConflictException : Exception
    {
        public long ExpectedRevision { get; }
        public long ActualRevision { get; }

        public RevisionConflictException(long expectedRevision, long actualRevision)
            : base($"Campaign revision conflict: expected {expectedRevision}, actual {actualRevision}.")
        {
            ExpectedRevision = expectedRevision;
            ActualRevision = actualRevision;
        }
    }

    public sealed class InvalidRunTransitionException : Exception
    {
        public InvalidRunTransitionException(string message) : base(message) { }
    }
}
