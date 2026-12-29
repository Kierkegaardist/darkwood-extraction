using System;
using System.Collections.Generic;
using System.Globalization;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using EventTriggers = global::EventTriggers;
    using Examinable = global::Examinable;
    using GameEvents = global::GameEvents;
    using Inventory = global::Inventory;
    using InventoryRandom = global::InventoryRandom;
    using Item = global::Item;
    using ItemsDatabase = global::ItemsDatabase;
    using Light2D = global::Light2D;
    using Locked = global::Locked;
    using OnSelected = global::OnSelected;
    using Padlock = global::Padlock;
    using Player = global::Player;
    using SaveableObject = global::SaveableObject;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// One locked safe per raid. It stays empty until its key has been paid; the contents are rolled up front and kept
    /// in memory. A paid key buys exactly one filling: if that fails, the next attempt is free.
    /// </summary>
    public sealed class VaultService : IVaultService
    {
        private const string SafePrefabPath = "Prefabs/Objects/safeFloor_01";
        private const string LampPrefabPath = "Prefabs/FX/candle_light";
        private const string ReservationOwner = "vault";

        private const int PlacementSeedSalt = 0x56504C43;
        private const int ManifestSeedOffset = 0x564C54;

        private const float SectorInset = -150f;
        private const float MinLandmarkOffset = 150f;
        private const float MaxLandmarkOffset = 600f;
        private const float MinExtractDistance = 500f;
        private const float MinHvtDistance = 500f;
        private const float MinSpawnDistance = 900f;
        private const float ExclusionRadius = 250f;
        private const float ClearRadius = 45f;
        private const float InteractionRadius = 50f;
        private const int SpotAttempts = 24;

        // Path checks run A* across the sector, so they are capped. Each limit is cumulative, which leaves every later
        // tier a share of the budget.
        private const int OwnLandmarkCheckLimit = 8;
        private const int SharedLandmarkCheckLimit = 11;
        private const int PathCheckBudget = 16;
        private const int OpenGroundRounds = 4;

        private const float DefaultChannelSeconds = 3f;
        private const float MaxChannelDrift = 8f;
        private const float MaxChannelRange = 200f;
        private const float KeyCheckInterval = 0.5f;
        private const float HealthEpsilon = 0.001f;
        private const int MaxMaterializeFailures = 3;
        private const string DamagedReason = "DAMAGED";
        private const string LockpickAudioId = "door_lockpick";
        private const float LockpickAudioInterval = 1.5f;

        private static readonly Color AmberLamp = new Color(1f, 0.72f, 0.38f, 1f);

        private readonly IDiagnosticsService _diagnostics;

        private VaultDefinitionConfig _vault;
        private long _sessionId;
        private List<SerializedItem> _manifest = new List<SerializedItem>();
        private ILootService _loot;
        private GameObject _nursery;
        private GameObject _safe;
        private Inventory _vaultInventory;
        private ExtractionInteractable _interactable;
        private bool _announceMissing;

        private IDisposable _lease;
        private float _channelDuration;
        private Vector3 _channelStart;
        // The highest health seen during the channel, so that slow damage adds up.
        private float _channelStartHealth;
        // The time is up, but damage and cancel input later in the same frame still win. See ResolvePendingCompletion.
        private bool _pendingCompletion;
        private float _keyCheckTimer;
        private AudioObject _lockpickAudio;
        private float _lockpickTimer;
        private int _materializeFailures;

        public VaultService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
            HudState = new VaultHudState();
        }

        public VaultHudState HudState { get; private set; }

        /// <summary>Where the safe stands.</summary>
        internal bool TryGetPosition(out Vector3 position)
        {
            position = _safe != null ? _safe.transform.position : Vector3.zero;
            return _safe != null;
        }

        public bool IsUnlockChannelActive
        {
            get { return HudState.State == VaultLifecycleState.Unlocking; }
        }

        public bool IsVaultInventory(object inventoryComponent)
        {
            Inventory inventory = inventoryComponent as Inventory;
            return inventory != null && _vaultInventory != null && inventory == _vaultInventory;
        }

        /// <summary>True until the contents are in place, so also while the key is paid but the safe is still empty.</summary>
        public bool IsVaultLocked(object inventoryComponent)
        {
            return IsVaultInventory(inventoryComponent) && HudState.State != VaultLifecycleState.Unlocked;
        }

        // ---- Placement ----

        /// <summary>Best effort: a raid without a vault is still a raid, so this never throws.</summary>
        public void InitializeForSession(
            long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector,
            ILandmarkReservationRegistry reservations, ILootService loot)
        {
            try
            {
                Cleanup();
                if (raid == null || raid.Vault == null || !raid.Vault.Enabled)
                    return;

                _sessionId = sessionGenerationId;
                _vault = raid.Vault;
                _loot = loot;
                string failure;
                // Darkwood's own helpers draw from UnityEngine.Random.
                using (new UnityRandomScope(worldSeed ^ PlacementSeedSalt))
                    failure = Place(raid, worldSeed, sector, reservations);
                if (failure != null)
                    SetMissing(failure);
            }
            catch (Exception ex)
            {
                try
                {
                    _diagnostics?.LogError("Vault: setup failed: " + ex);
                    SetMissing("setup failed: " + ex.Message);
                }
                catch (Exception)
                {
                    // Deployment must go on whatever happens here.
                }
            }
        }

        private sealed class PlacementContext
        {
            public ISectorContainment Sector;
            public ILandmarkReservationRegistry Reservations;
            public System.Random Rng;
            public Vector3 Spawn;
            public bool HasHvt;
            public Vector3 Hvt;
            public int PathChecks;
        }

        /// <summary>Returns null on success, otherwise the reason there is no vault.</summary>
        private string Place(RaidDefinition raid, int worldSeed, ISectorContainment sector, ILandmarkReservationRegistry reservations)
        {
            Vector3 spawn;
            if (sector == null || _loot == null || AstarPath.active == null || !RaidWorldUtil.TryGetPlayerPosition(out spawn))
                return "sector, loot, pathfinding or player missing";

            ItemsDatabase database = ItemsDatabase.Instance;
            if (string.IsNullOrEmpty(_vault.KeyTypeId) || database == null || !database.hasItem(_vault.KeyTypeId))
                return "key '" + _vault.KeyTypeId + "' does not exist";

            // The loot service mixes the world seed in itself; passing it here as well would cancel it out and give
            // every raid the same contents.
            _manifest = _loot.RollRewardManifest(_vault.LootTierId, _vault.GuaranteedItems, ManifestSeedOffset) ?? new List<SerializedItem>();
            if (_manifest.Count == 0)
                return "the reward manifest is empty";

            PlacementContext context = new PlacementContext
            {
                Sector = sector,
                Reservations = reservations,
                Rng = new System.Random(worldSeed ^ PlacementSeedSalt),
                Spawn = spawn
            };
            float hvtX, hvtY, hvtZ;
            if (PluginServices.Encounters != null && PluginServices.Encounters.TryGetHvtPosition(out hvtX, out hvtY, out hvtZ))
            {
                context.HasHvt = true;
                context.Hvt = new Vector3(hvtX, 0f, hvtZ);
            }

            string landmark;
            Vector3 position;
            if (!TryFindPlace(raid, context, out landmark, out position))
                return "no reachable spot after " + context.PathChecks + " path checks";

            BuildSafe(position);
            PublishIntel(sector, landmark, position, spawn);

            if (reservations != null)
            {
                if (landmark.Length > 0)
                    reservations.TryReserve(landmark, ReservationOwner);
                reservations.AddExclusion(position.x, position.z, ExclusionRadius, ReservationOwner);
            }

            _diagnostics?.RecordCheck("vault", "placed", true, _vault.DisplayName + " near "
                + (landmark.Length > 0 ? landmark : "open ground") + ", " + _manifest.Count + " stacks, " + context.PathChecks + " path checks");
            return null;
        }

        private bool TryFindPlace(RaidDefinition raid, PlacementContext context, out string landmark, out Vector3 position)
        {
            List<string> own;
            List<string> shared;
            OrderLandmarks(context, out own, out shared);
            return TryLandmarks(context, own, OwnLandmarkCheckLimit, out landmark, out position)
                || TryLandmarks(context, shared, SharedLandmarkCheckLimit, out landmark, out position)
                || TryOpenGround(raid, context, out position);
        }

        /// <summary>Preferred landmarks first. The boss's own landmark is in neither list.</summary>
        private void OrderLandmarks(PlacementContext context, out List<string> own, out List<string> shared)
        {
            List<string> preferred = _vault.PreferredLandmarks != null ? new List<string>(_vault.PreferredLandmarks) : new List<string>();
            RaidWorldUtil.Shuffle(preferred, context.Rng);
            List<string> others = new List<string>(context.Sector.GetAllLandmarkNames());
            others.Sort(StringComparer.Ordinal);
            RaidWorldUtil.Shuffle(others, context.Rng);
            preferred.AddRange(others);

            EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
            string bossLandmark = encounters != null ? encounters.HvtLandmarkId : string.Empty;
            LandmarkReservationRegistry registry = context.Reservations as LandmarkReservationRegistry;

            own = new List<string>();
            shared = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in preferred)
            {
                float x, y, z;
                if (string.IsNullOrEmpty(name) || !seen.Add(name) || !context.Sector.TryGetLandmarkPosition(name, out x, out y, out z))
                    continue;
                if (string.Equals(name, bossLandmark, StringComparison.OrdinalIgnoreCase)
                    || (registry != null && string.Equals(registry.GetOwner(name), EncounterDirector.HvtOwner, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (context.Reservations != null && context.Reservations.IsReserved(name))
                    shared.Add(name);
                else
                    own.Add(name);
            }
        }

        /// <summary>One path check per landmark and round, so a single bad landmark cannot use up the budget.</summary>
        private static bool TryLandmarks(PlacementContext context, List<string> landmarks, int checkLimit, out string landmark, out Vector3 position)
        {
            for (int round = 0; round < 2; round++)
            {
                foreach (string name in landmarks)
                {
                    if (context.PathChecks >= checkLimit)
                        break;
                    float x, y, z;
                    if (!context.Sector.TryGetLandmarkPosition(name, out x, out y, out z))
                        continue;

                    Vector3 center = new Vector3(x, 0f, z);
                    for (int attempt = 0; attempt < SpotAttempts; attempt++)
                    {
                        float angle = RaidWorldUtil.Range(context.Rng, 0f, Mathf.PI * 2f);
                        float radius = RaidWorldUtil.Range(context.Rng, MinLandmarkOffset, MaxLandmarkOffset);
                        position = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                        if (!IsUsable(context, position))
                            continue;
                        if (IsReachable(context, position))
                        {
                            landmark = name;
                            return true;
                        }

                        break;
                    }
                }
            }

            landmark = string.Empty;
            position = Vector3.zero;
            return false;
        }

        private static bool TryOpenGround(RaidDefinition raid, PlacementContext context, out Vector3 position)
        {
            position = Vector3.zero;
            string error;
            SectorLayout layout = SectorLayout.Capture(raid, out error);
            if (layout == null)
                return false;

            List<SectorRect> chunks = new List<SectorRect>(layout.Chunks);
            RaidWorldUtil.Shuffle(chunks, context.Rng);
            for (int round = 0; round < OpenGroundRounds; round++)
            {
                foreach (SectorRect chunk in chunks)
                {
                    if (context.PathChecks >= PathCheckBudget)
                        return false;
                    for (int attempt = 0; attempt < SpotAttempts; attempt++)
                    {
                        position = layout.RandomInteriorPoint(context.Rng, chunk);
                        if (!IsUsable(context, position))
                            continue;
                        if (IsReachable(context, position))
                            return true;
                        break;
                    }
                }
            }

            return false;
        }

        private static bool IsUsable(PlacementContext context, Vector3 position)
        {
            if (RaidWorldUtil.FlatDistance(position, context.Spawn) < MinSpawnDistance
                || (context.HasHvt && RaidWorldUtil.FlatDistance(position, context.Hvt) < MinHvtDistance)
                || !IsClearOfExtracts(position)
                // Core chunks only; a landmark in a border skirt fails here without costing a path check.
                || !context.Sector.IsPointInCoreSector(position.x, position.z, SectorInset)
                || !RaidWorldUtil.IsValidSpawnPosition(context.Sector, position.x, position.z, SectorInset)
                || (context.Reservations != null && context.Reservations.IsExcluded(position.x, position.z, ReservationOwner)))
                return false;

            // Distant locations are inactive, so the physics check misses their walls. The pathfinding graph has them.
            return Core.isPointWalkable(position)
                && Core.isPointWalkable(position + new Vector3(ClearRadius, 0f, 0f))
                && Core.isPointWalkable(position + new Vector3(-ClearRadius, 0f, 0f))
                && Core.isPointWalkable(position + new Vector3(0f, 0f, ClearRadius))
                && Core.isPointWalkable(position + new Vector3(0f, 0f, -ClearRadius))
                && Core.canSpawnHere(position, ClearRadius, false)
                && Core.canWalkFromTo(context.Spawn, position);
        }

        private static bool IsClearOfExtracts(Vector3 position)
        {
            if (PluginServices.Extracts == null || PluginServices.Extracts.Points == null)
                return true;
            foreach (ExtractionPointInfo point in PluginServices.Extracts.Points)
            {
                if (RaidWorldUtil.FlatDistance(position, new Vector3(point.WorldX, 0f, point.WorldZ)) < MinExtractDistance)
                    return false;
            }

            return true;
        }

        private static bool IsReachable(PlacementContext context, Vector3 position)
        {
            context.PathChecks++;
            float pathLength;
            return context.Sector.ValidatePathStaysInSector(context.Spawn.x, context.Spawn.z, position.x, position.z, out pathLength);
        }

        private void SetMissing(string reason)
        {
            DestroySafe();
            _manifest.Clear();
            HudState = new VaultHudState
            {
                Present = false,
                State = VaultLifecycleState.NotPresent,
                DisplayName = _vault != null ? _vault.DisplayName : string.Empty,
                KeyTypeId = _vault != null ? _vault.KeyTypeId : string.Empty
            };
            // Said on the first tick: right now the player is still behind the loading screen.
            _announceMissing = true;
            _diagnostics?.RecordCheck("vault", "placed", false, "NO VAULT SIGNAL: " + reason);
        }

        // ---- The safe ----

        private void BuildSafe(Vector3 position)
        {
            GameObject prefab = Resources.Load<GameObject>(SafePrefabPath);
            if (prefab == null)
                throw new InvalidOperationException(SafePrefabPath + " is missing");

            // Under an inactive parent nothing wakes up, so the native lock and loot roll are gone before they can run.
            _nursery = new GameObject("ExtractionVaultNursery");
            _nursery.SetActive(false);
            _safe = UnityEngine.Object.Instantiate(prefab, _nursery.transform);
            _safe.name = "ExtractionVault";

            // The prefab's own Inventory has to stay: Item.Awake caches it, and a replacement would come too late.
            _vaultInventory = _safe.GetComponent<Inventory>();
            if (_vaultInventory == null)
                _vaultInventory = _safe.GetComponentInChildren<Inventory>(true);
            if (_vaultInventory == null)
                throw new InvalidOperationException("the safe prefab has no Inventory");
            GameObject host = _vaultInventory.gameObject;

            foreach (InventoryRandom roll in _safe.GetComponentsInChildren<InventoryRandom>(true))
            {
                roll.disabled = true;
                roll.spawnedItems = true;
            }

            Strip<InventoryRandom>();
            Strip<Locked>();
            Strip<Padlock>();
            Strip<Examinable>();
            Strip<OnSelected>();
            Strip<EventTriggers>();
            Strip<GameEvents>();

            _vaultInventory.removeWhenEmpty = false;
            _vaultInventory.init();
            _vaultInventory.clear();

            _safe.transform.position = Core.getYPos(position, PosType.objects, false);
            _safe.transform.rotation = Quaternion.Euler(90f, 0f, 0f);

            _interactable = ExtractionInteractable.EnsureSelectableProxy(
                host, InteractionKind.LockedVault, _vault.VaultId, _sessionId.ToString(CultureInfo.InvariantCulture),
                LockedPrompt(), InteractionRadius);
            foreach (Item item in _safe.GetComponentsInChildren<Item>(true))
                MakeInert(item);

            AttachLamp();
            foreach (SaveableObject saveable in _safe.GetComponentsInChildren<SaveableObject>(true))
                saveable.dontSave = true;

            _safe.transform.SetParent(null, true);
            _safe.SetActive(true);
            if (_vaultInventory.getAllItems().Count > 0)
                _vaultInventory.clear();

            // Lets the world grid hide the safe with the rest of its surroundings.
            if (Singleton<WorldGrid>.Instance != null)
                Singleton<WorldGrid>.Instance.registerToNode(_safe, WorldGrid.Cullable.Type.normal);
        }

        /// <summary>No way in except the mod's own interaction: not by force, fire, dragging or a switch.</summary>
        private static void MakeInert(Item item)
        {
            item.destructible = false;
            item.destroyed = false;
            item.maxHealth = 1000000;
            item.health = 1000000;
            item.removeOnDestroy = false;
            item.destroyToAccessInventory = false;
            item.burnable = false;
            item.draggable = false;
            item.switchable = false;
            item.isDroppedItem = false;
            item.disarmTime = 0f;
        }

        private void Strip<T>() where T : Component
        {
            foreach (T component in _safe.GetComponentsInChildren<T>(true))
                UnityEngine.Object.DestroyImmediate(component);
        }

        private void AttachLamp()
        {
            try
            {
                GameObject prefab = Resources.Load<GameObject>(LampPrefabPath);
                if (prefab == null)
                {
                    _diagnostics?.LogWarning("Vault: " + LampPrefabPath + " is missing.");
                    return;
                }

                GameObject lamp = UnityEngine.Object.Instantiate(prefab, _safe.transform.position, prefab.transform.rotation, _safe.transform);
                lamp.name = "ExtractionVaultLamp";
                foreach (Light2D light in lamp.GetComponentsInChildren<Light2D>(true))
                    light.LightColor = new Color(AmberLamp.r, AmberLamp.g, AmberLamp.b, light.LightColor.a);
            }
            catch (Exception ex)
            {
                // Only a decoration.
                _diagnostics?.LogWarning("Vault: the lamp failed: " + ex.Message);
            }
        }

        /// <summary>Deliberately vague, like the boss intel: an area and one of eight directions, never a position.</summary>
        private void PublishIntel(ISectorContainment sector, string landmark, Vector3 position, Vector3 spawn)
        {
            string area = EncounterDirector.DeepSectorName;
            Vector3 areaPosition = position;
            float x, y, z;
            if (landmark.Length > 0 && sector.TryGetLandmarkPosition(landmark, out x, out y, out z))
            {
                areaPosition = new Vector3(x, 0f, z);
                area = EncounterDirector.DescribeLandmark(sector, landmark, areaPosition);
            }

            int octant = Mathf.RoundToInt(RaidWorldUtil.Bearing(spawn, areaPosition) / 45f) % 8;
            HudState = new VaultHudState
            {
                Present = true,
                State = VaultLifecycleState.Locked,
                VaultId = _vault.VaultId,
                DisplayName = _vault.DisplayName,
                KeyTypeId = _vault.KeyTypeId,
                KeyDisplayName = ResolveKeyName(_vault.KeyTypeId),
                ApproximateArea = area,
                CardinalHint = EncounterDirector.CompassNames[octant],
                ApproximateBearingDegrees = octant * 45f
            };
        }

        private static string ResolveKeyName(string typeId)
        {
            ItemCatalogEntry entry = PluginServices.Catalog != null ? PluginServices.Catalog.FindItem(typeId) : null;
            if (entry != null && !string.IsNullOrEmpty(entry.DisplayName))
                return entry.DisplayName;
            string name = PluginServices.TradeService != null ? PluginServices.TradeService.ResolveDisplayName(typeId) : null;
            return string.IsNullOrEmpty(name) ? typeId : name;
        }

        // ---- Unlocking ----

        public void OnVaultInteracted(long sessionGenerationId, string targetId)
        {
            if (_vault == null || _vaultInventory == null || sessionGenerationId != _sessionId || !RaidWorldUtil.IsPlayerAlive()
                || !string.Equals(targetId, _vault.VaultId, StringComparison.Ordinal))
                return;

            switch (HudState.State)
            {
                case VaultLifecycleState.Unlocked:
                    OpenVault();
                    break;
                case VaultLifecycleState.PaidPendingMaterialization:
                    TryMaterializeAndOpen();
                    break;
                case VaultLifecycleState.Locked:
                    TryBeginUnlock();
                    break;
            }
        }

        private void TryBeginUnlock()
        {
            if (IsExtracting())
                return;

            Player player = Player.Instance;
            if (player == null || !player.alive || player.dying)
                return;
            string unstable;
            if ((player.Inventory != null && player.Inventory.open) || player.openedItemInventory != null
                || (PluginServices.InventoryBridge != null && !PluginServices.InventoryBridge.IsInventoryStateStable(out unstable)))
            {
                RaidWorldUtil.Say("CLOSE INVENTORY FIRST");
                return;
            }
            if (player.inMenu())
                return;

            bool inPouch;
            bool hasKey = RefreshKeyState(out inPouch);
            if (!hasKey)
            {
                RaidWorldUtil.Say("LOCKED \u2014 REQUIRES " + HudState.KeyDisplayName.ToUpperInvariant());
                return;
            }

            _lease = PluginServices.InputGate != null
                ? PluginServices.InputGate.AcquireModalLease("VaultUnlock", ModalInputPolicy.CombatVulnerable)
                : null;
            // Taken after the lease, which brings the player to a halt.
            _channelStart = player.transform.position;
            _channelStartHealth = player.Health;
            float baseDuration = _vault.UnlockChannelSeconds > 0f ? _vault.UnlockChannelSeconds : DefaultChannelSeconds;
            float delta = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile).VaultUnlockDurationDeltaSeconds ?? 0f;
            _channelDuration = Mathf.Max(0.5f, baseDuration + delta);
            HudState.UnlockProgress01 = 0f;
            HudState.UnlockRemainingSeconds = _channelDuration;
            HudState.State = VaultLifecycleState.Unlocking;
            PlayLockpickAudio();

            try
            {
                Character.alertInArea(_safe.transform.position, _vault.UnlockAlertRadius, true, 1f, false);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Vault: the noise alert failed: " + ex.Message);
            }

            RaidWorldUtil.Say("UNLOCKING " + _vault.DisplayName + "...");
        }

        public void CancelUnlockChannel(string reason)
        {
            if (!IsUnlockChannelActive)
                return;
            StopChannel(VaultLifecycleState.Locked);
            _diagnostics?.LogInfo("Vault: unlocking cancelled (" + reason + ").");
            if (RaidWorldUtil.IsPlayerAlive())
                RaidWorldUtil.Say("UNLOCK INTERRUPTED");
        }

        public void OnPlayerDamaged(long sessionGenerationId)
        {
            if (sessionGenerationId == _sessionId)
                Interrupt(DamagedReason);
        }

        /// <summary>A hit also gives movement back at once, without waiting for held buttons to be let go.</summary>
        private void Interrupt(string reason)
        {
            CancelUnlockChannel(reason);
            if (reason == DamagedReason)
                InputGate.Current?.ReleaseMovementForDamageInterrupt();
        }

        public void Tick(long sessionGenerationId, float deltaTime)
        {
            if (_vault == null || sessionGenerationId != _sessionId || deltaTime <= 0f)
                return;

            if (_announceMissing)
            {
                _announceMissing = false;
                RaidWorldUtil.Say("NO VAULT SIGNAL");
            }

            if (!HudState.Present)
                return;

            _keyCheckTimer += deltaTime;
            if (_keyCheckTimer >= KeyCheckInterval)
            {
                _keyCheckTimer = 0f;
                bool inPouch;
                RefreshKeyState(out inPouch);
            }

            if (!IsUnlockChannelActive)
                return;

            string interruption = FindInterruption();
            if (interruption != null)
            {
                Interrupt(interruption);
                return;
            }

            HudState.UnlockRemainingSeconds = Mathf.Max(0f, HudState.UnlockRemainingSeconds - deltaTime);
            HudState.UnlockProgress01 = Mathf.Clamp01(1f - HudState.UnlockRemainingSeconds / _channelDuration);
            if (HudState.UnlockRemainingSeconds <= 0f)
            {
                _pendingCompletion = true;
                return;
            }

            _lockpickTimer += deltaTime;
            if (_lockpickTimer >= LockpickAudioInterval)
                PlayLockpickAudio();
        }

        /// <summary>
        /// Runs in LateUpdate, once this frame's combat has landed: a hit or a cancel on the last frame of the channel
        /// beats its completion, and the key is not spent.
        /// </summary>
        public void ResolvePendingCompletion(long sessionGenerationId)
        {
            if (!_pendingCompletion || !IsUnlockChannelActive || sessionGenerationId != _sessionId)
                return;
            string interruption = FindInterruption();
            if (interruption != null)
                Interrupt(interruption);
            else
                CompleteUnlock();
        }

        private string FindInterruption()
        {
            Player player = Player.Instance;
            if (player == null || !RaidWorldUtil.IsPlayerAlive())
                return "OPERATIVE DOWN";
            if (_safe == null || _vaultInventory == null)
                return "VAULT GONE";
            // OnPlayerDamaged normally reports this first. Damage that bypasses getHit only shows up here.
            if (player.Health < _channelStartHealth - HealthEpsilon)
                return DamagedReason;
            if (player.Health > _channelStartHealth)
                _channelStartHealth = player.Health;
            if (IsExtracting())
                return "EXTRACTING";
            Vector3 position = player.transform.position;
            if (RaidWorldUtil.FlatDistance(position, _channelStart) > MaxChannelDrift)
                return "MOVED";
            if (RaidWorldUtil.FlatDistance(position, _safe.transform.position) > MaxChannelRange)
                return "OUT OF RANGE";
            if (Input.GetKeyDown(KeyCode.Escape) || UiInput.PadDown("B"))
                return "CANCELLED";
            InputGate gate = PluginServices.InputGate as InputGate;
            return gate != null && gate.ConsumeMovementCancelIntent() ? "MOVED" : null;
        }

        private static bool IsExtracting()
        {
            return PluginServices.Extracts != null && PluginServices.Extracts.Phase != ExtractionPhase.Idle;
        }

        private void PlayLockpickAudio()
        {
            StopLockpickAudio();
            _lockpickTimer = 0f;
            if (_safe != null)
                _lockpickAudio = RaidWorldUtil.PlayFirstValid(_safe.transform.position, 0.8f, LockpickAudioId);
        }

        private void StopLockpickAudio()
        {
            AudioObject audio = _lockpickAudio;
            _lockpickAudio = null;
            try
            {
                // Audio objects are pooled: one that finished may by now be playing somebody else's sound.
                if (audio != null && audio.audioID == LockpickAudioId && audio.IsPlaying())
                    audio.Stop(0.1f);
            }
            catch (Exception)
            {
                // The audio pool may already be gone during a scene change.
            }
        }

        /// <summary>Ends the channel and gives input back.</summary>
        private void StopChannel(VaultLifecycleState next)
        {
            _pendingCompletion = false;
            StopLockpickAudio();
            HudState.State = next;
            HudState.UnlockProgress01 = 0f;
            HudState.UnlockRemainingSeconds = 0f;
            IDisposable lease = _lease;
            _lease = null;
            if (lease == null)
                return;
            try
            {
                lease.Dispose();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Vault: releasing the input lease failed: " + ex.Message);
            }
        }

        private void CompleteUnlock()
        {
            StopChannel(VaultLifecycleState.Locked);
            if (!RaidWorldUtil.IsPlayerAlive())
                return;

            string error;
            if (!TryPayKey(out error))
            {
                _diagnostics?.LogWarning("Vault: the key was not taken: " + error);
                RaidWorldUtil.Say(string.IsNullOrEmpty(error) ? "THE KEY COULD NOT BE USED" : error);
                return;
            }

            // From here on nothing may ask for another key.
            HudState.State = VaultLifecycleState.PaidPendingMaterialization;
            _materializeFailures = 0;
            _diagnostics?.LogInfo("Vault: key '" + _vault.KeyTypeId + "' spent.");
            TryMaterializeAndOpen();
        }

        // ---- The key ----

        /// <summary>Backpack before hotbar, as the campaign's key priority demands. Null when neither has one.</summary>
        private NativeItemReference FindCarriedKey()
        {
            IInventoryBridge bridge = PluginServices.InventoryBridge;
            IReadOnlyList<NativeItemReference> items = bridge != null ? bridge.ListCarryableItems(false) : null;
            if (items == null)
                return null;

            NativeItemReference inHotbar = null;
            foreach (NativeItemReference item in items)
            {
                if (item == null || item.NativeIsRecipe || item.Amount != 1
                    || !string.Equals(item.TypeId, _vault.KeyTypeId, StringComparison.Ordinal))
                    continue;
                if (!string.Equals(item.ContainerKind, "hotbar", StringComparison.OrdinalIgnoreCase))
                    return item;
                if (inHotbar == null)
                    inHotbar = item;
            }

            return inHotbar;
        }

        private bool IsKeyInPouch()
        {
            int slotIndex;
            SerializedItem item;
            return PluginServices.SecurePouch != null && PluginServices.SecurePouch.TryFindKeyInPouch(_vault.KeyTypeId, out slotIndex, out item);
        }

        private bool RefreshKeyState(out bool inPouch)
        {
            inPouch = IsKeyInPouch();
            HudState.KeyInSecurePouch = inPouch;
            HudState.PlayerHasKey = inPouch || FindCarriedKey() != null;
            return HudState.PlayerHasKey;
        }

        /// <summary>Takes exactly one key. If this returns false, no key was spent.</summary>
        private bool TryPayKey(out string error)
        {
            NativeItemReference carried = FindCarriedKey();
            if (carried != null)
                return TryPayCarriedKey(carried, out error);

            if (!IsKeyInPouch())
            {
                error = "LOCKED \u2014 REQUIRES " + HudState.KeyDisplayName.ToUpperInvariant();
                return false;
            }

            IRaidCoordinator coordinator = PluginServices.Coordinator;
            string runId = coordinator != null && coordinator.CurrentProfile != null && coordinator.CurrentProfile.ActiveRun != null
                ? coordinator.CurrentProfile.ActiveRun.RunId
                : string.Empty;
            try
            {
                return PluginServices.SecurePouch.TryConsumePouchedKey(_sessionId, runId, _vault.KeyTypeId, out error);
            }
            catch (Exception ex)
            {
                // It may have failed after the key was gone. Whoever has lost the key has paid.
                _diagnostics?.LogError("Vault: spending the pouched key failed: " + ex);
                error = "THE KEY COULD NOT BE USED";
                return !IsKeyInPouch();
            }
        }

        private bool TryPayCarriedKey(NativeItemReference key, out string error)
        {
            if (key.Amount != 1)
            {
                error = "MALFORMED KEY STACK \u2014 CANNOT USE";
                return false;
            }

            IInventoryBridge bridge = PluginServices.InventoryBridge;
            SerializedItem removed = null;
            try
            {
                if (!bridge.TryRemoveFullStack(key, out removed, out error))
                    return false;
            }
            catch (Exception ex)
            {
                // The check below decides: whoever has lost the key has paid.
                _diagnostics?.LogError("Vault: taking the key failed: " + ex);
            }

            error = "THE KEY COULD NOT BE USED";
            if (IsStillCarried(bridge, key))
                return false;

            // The bridge only takes whole stacks; the vault costs one key.
            if (removed != null && removed.Amount > 1)
            {
                SerializedItem rest = removed.Clone();
                rest.Amount--;
                ReturnRest(bridge, key, rest);
            }

            return true;
        }

        private static bool IsStillCarried(IInventoryBridge bridge, NativeItemReference key)
        {
            foreach (NativeItemReference item in bridge.ListCarryableItems(false))
            {
                if (item != null && string.Equals(item.InstanceId, key.InstanceId, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private void ReturnRest(IInventoryBridge bridge, NativeItemReference key, SerializedItem rest)
        {
            string error;
            if (bridge.TryMaterializeItemToSlot(key.ContainerKind, key.SlotIndex, rest, out error))
                return;
            string container;
            int slot;
            if (bridge.TryFindEmptyCarrySlot(false, out container, out slot) && bridge.TryMaterializeItemToSlot(container, slot, rest, out error))
                return;
            _diagnostics?.LogError("Vault: " + rest.Amount + " leftover keys could not be returned: " + error);
        }

        // ---- Contents ----

        /// <summary>
        /// Only ever called with the key paid. Can be repeated and never costs anything. After three failures the player
        /// gets whatever could be placed, or the key back if nothing could.
        /// </summary>
        private void TryMaterializeAndOpen()
        {
            LootPopulationResult result;
            try
            {
                result = _loot != null ? _loot.MaterializeManifest(_vaultInventory, _manifest) : null;
            }
            catch (Exception ex)
            {
                result = new LootPopulationResult { Error = ex.Message };
            }

            if (result == null || !result.Success)
            {
                _diagnostics?.LogError("Vault: filling failed: " + (result != null ? result.Error : "no loot service"));
                _materializeFailures++;
                bool giveUp = _materializeFailures >= MaxMaterializeFailures;
                if (!giveUp || result == null || result.PlacedCount <= 0)
                {
                    if (giveUp && TryReturnKey())
                        return;
                    SetPrompt("OPEN JAMMED VAULT \u2014 " + _vault.DisplayName);
                    RaidWorldUtil.Say(giveUp
                        ? "VAULT JAMMED \u2014 FREE A SLOT AND INTERACT AGAIN TO GET THE KEY BACK"
                        : "VAULT JAMMED \u2014 INTERACT AGAIN TO OPEN (KEY ALREADY SPENT)", 6f);
                    return;
                }

                _diagnostics?.LogWarning("Vault: opening with a partial fill after " + _materializeFailures + " failures: "
                    + result.PlacedCount + " of " + _manifest.Count + " stacks.");
            }

            HudState.State = VaultLifecycleState.Unlocked;
            HudState.UnlockProgress01 = 1f;
            RaidWorldUtil.PlayFirstValid(_vaultInventory.transform.position, 1f, "lever_metal_01", "bunkerDoor_open");
            SetPrompt("OPEN " + _vault.DisplayName);
            _diagnostics?.LogInfo("Vault: " + _vault.DisplayName + " unlocked with " + result.PlacedCount + " stacks.");
            try
            {
                PluginServices.Coordinator?.NotifyVaultUnlocked(_sessionId, _vault.VaultId, _vault.DisplayName);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Vault: reporting the unlock failed: " + ex);
            }

            OpenVault();
        }

        /// <summary>Locks the vault again if the key could be handed back. Otherwise it stays paid.</summary>
        private bool TryReturnKey()
        {
            string error = "no free slot";
            try
            {
                IInventoryBridge bridge = PluginServices.InventoryBridge;
                string container;
                int slot;
                SerializedItem key = new SerializedItem
                {
                    InstanceId = Guid.NewGuid().ToString("N"),
                    TypeId = _vault.KeyTypeId,
                    Amount = 1,
                    Origin = ItemOrigin.Standard
                };
                if (bridge == null || !bridge.TryFindEmptyCarrySlot(false, out container, out slot)
                    || !bridge.TryMaterializeItemToSlot(container, slot, key, out error))
                {
                    _diagnostics?.LogWarning("Vault: the key could not be returned: " + error);
                    return false;
                }
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Vault: returning the key failed: " + ex);
                return false;
            }

            _materializeFailures = 0;
            HudState.State = VaultLifecycleState.Locked;
            HudState.UnlockProgress01 = 0f;
            bool inPouch;
            RefreshKeyState(out inPouch);
            SetPrompt(LockedPrompt());
            _diagnostics?.LogWarning("Vault: nothing could be placed; the key was returned.");
            RaidWorldUtil.Say("VAULT MECHANISM BROKEN \u2014 KEY RETURNED", 6f);
            return true;
        }

        private string LockedPrompt()
        {
            return "LOCKED VAULT \u2014 " + _vault.DisplayName;
        }

        private void SetPrompt(string text)
        {
            if (_interactable != null)
                _interactable.PromptText = text;
        }

        private void OpenVault()
        {
            Player player = Player.Instance;
            // Reporting the unlock may have ended the session.
            if (player == null || _vaultInventory == null || _vaultInventory.open)
                return;

            // Same sequence as Item.openInventory.
            try
            {
                player.initiateOpenCloseInventory(_vaultInventory);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Vault: opening the safe failed: " + ex.Message);
                // Inventory.show sets this first; left on, it would block every later attempt.
                _vaultInventory.open = false;
                return;
            }

            if (!_vaultInventory.open)
                return;
            _vaultInventory.RefreshingItems = true;
            RaidWorldUtil.Caption(_vaultInventory, "VAULT");
            RaidWorldUtil.PlayFirstValid(_vaultInventory.transform.position, 1f, "open_drawer");
            player.deselectObject(true);
        }

        // ---- Teardown ----

        public void Cleanup()
        {
            StopChannel(VaultLifecycleState.NotPresent);
            DestroySafe();
            // New objects, so a caller still holding the old state keeps it.
            HudState = new VaultHudState();
            _manifest = new List<SerializedItem>();
            _vault = null;
            _loot = null;
            _sessionId = 0;
            _announceMissing = false;
            _channelDuration = 0f;
            _channelStart = Vector3.zero;
            _channelStartHealth = 0f;
            _pendingCompletion = false;
            _keyCheckTimer = 0f;
            _lockpickTimer = 0f;
            _materializeFailures = 0;
        }

        private void DestroySafe()
        {
            if (_safe != null)
                UnityEngine.Object.Destroy(_safe);
            if (_nursery != null)
                UnityEngine.Object.Destroy(_nursery);
            _safe = null;
            _nursery = null;
            _vaultInventory = null;
            _interactable = null;
        }

        /// <summary>
        /// Second line of defence: whichever native path tries to open the safe (the right-click menu, for one), it
        /// goes through here. Until the vault is unlocked, that counts as an ordinary click on it.
        /// </summary>
        [HarmonyPatch(typeof(Player), "initiateOpenCloseInventory", new[] { typeof(Inventory) })]
        internal static class NativeOpenGuardPatch
        {
            private static bool Prefix(Inventory __0)
            {
                IVaultService vaults = PluginServices.Vaults;
                if (__0 == null || !PluginServices.IsInExtractionRun || vaults == null || !vaults.IsVaultLocked(__0))
                    return true;

                try
                {
                    IRaidCoordinator coordinator = PluginServices.Coordinator;
                    bool modal = PluginServices.InputGate != null && PluginServices.InputGate.IsModalActive;
                    if (coordinator != null && !modal && !vaults.IsUnlockChannelActive)
                        vaults.OnVaultInteracted(coordinator.SessionGenerationId, vaults.HudState.VaultId);
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogError("Vault: a blocked native open failed: " + ex);
                }

                return false;
            }
        }
    }
}
