using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>Turns a loaded native hideout into the persistent extraction hub.</summary>
    public sealed class HideoutController : IHideoutService
    {
        private const string LogTag = "[Hideout] ";
        private const string PreferredHideout = "med_hideout_04";
        private const int MorningMinute = 540;
        private const float FallbackMaxHalfExtent = 1300f;
        private const float MinimumSanitizeRadius = 2800f;
        private const float BoundsOutlierDistance = 2600f;
        private const float StandalonePadding = 120f;
        private const float StationSpacing = 80f;
        private const int StationCount = 1;

        private const string RadioPrefab = "Furnitures/Cottage/radio";
        private const string FallbackMerchantId = "wolfman";
        private const string FallbackMerchantName = "THE WOLFMAN";
        private const string FallbackMerchantPrefab = "Prefabs/Characters/NPC/Wolfman_att";
        private const string MerchantNamePrefix = "DWX_Merchant_";
        private const string LampPrefab = "FX/candle_light";

        private static readonly Color WarmLamp = new Color(1f, 0.72f, 0.38f, 1f);
        private static readonly MethodInfo UpdateStaminaBarMethod = AccessTools.Method(typeof(Player), "updateStaminaBar");

        private readonly IRaidCoordinator _coordinator;
        private readonly IInventoryBridge _inventoryBridge;
        private readonly IInputGate _inputGate;
        private readonly IDiagnosticsService _diagnostics;
        private readonly PlayerRestController _rest = new PlayerRestController();

        private readonly List<GameObject> _spawned = new List<GameObject>();
        private readonly List<ExtractionInteractable> _marked = new List<ExtractionInteractable>();
        private readonly List<Vector3> _occupied = new List<Vector3>();

        private long _sessionId;
        private Workbench _workbench;
        private Location _location;
        private bool _isStandaloneHideout;
        private float _yardMinX;
        private float _yardMaxX;
        private float _yardMinZ;
        private float _yardMaxZ;
        private bool _requireReentryBeforeNextPrompt;
        private Vector3 _hubCenter;
        private float _hubRadius;
        private float _sanitizeRadius;
        private Vector3 _lastInsidePosition;
        private bool _wasModalActive;
        private float _perimeterPromptCooldownUntil;
        private HideoutRuntime _runtime;

        private GameObject _activeMerchantGo;
        private string _activeMerchantId = string.Empty;
        private Vector3 _merchantSpot;
        private float _merchantRotY;
        private bool _merchantLampPlaced;
        private GameObject _merchantLampGo;

        internal Vector2 MerchantSpotFlat
        {
            get { return new Vector2(_merchantSpot.x, _merchantSpot.z); }
        }

        internal float MerchantYaw
        {
            get { return _merchantRotY; }
        }

        internal string ActiveMerchantName
        {
            get
            {
                var merchant = ResolveActiveMerchant();
                var name = !string.IsNullOrEmpty(merchant?.DisplayName) ? merchant.DisplayName : merchant?.MerchantId;
                return string.IsNullOrWhiteSpace(name) ? "TRADER" : name.ToUpperInvariant();
            }
        }

        internal bool HasLiveMerchant
        {
            get { return _activeMerchantGo != null; }
        }

        internal Rect MerchantArea
        {
            get { return _activeMerchantGo == null ? new Rect() : new Rect(_merchantSpot.x - 28f, _merchantSpot.z - 28f, 56f, 56f); }
        }

        // Kept across Cleanup: the same player already carries the bonus, so reading it again would stack it.
        private Player _statsPlayer;
        private float _baseMaxHealth;
        private float _baseMaxStamina;
        private float _baseStaminaRegenValue;
        private float _baseStaminaRunDrain;
        private float _baseDodgeStaminaDrain;
        private float _baseWalkSpeed;
        private float _baseRunSpeed;
        private float _baseHandlingModifier;
        private float _baseDurabilityModifier;
        private float _baseElectricityModifier;
        private float _baseFovSkillModifier;
        private float _basePoisonResistance;
        private float _baseHealthRegenModifier;
        private float _baseSeeDistance = 5.2f;
        private Vector3 _baseCursorMaskScale = new Vector3(1.3f, 1.3f, 1.3f);

        private bool _wasInventoryOpen;
        private bool _commitPending;
        private float _nextCommitAttempt;
        private float _nextHostileSweep;
        private float _nextFurnitureCommit;

        private bool _environmentCaptured;
        private bool _previousDoUpdateTime;
        private CharacterSpawner _spawner;
        private int _previousSpawnMax;
        private bool _previousSpawnNocturnal;

        public HideoutController(
            IRaidCoordinator coordinator,
            IInventoryBridge inventoryBridge,
            IInputGate inputGate,
            IDiagnosticsService diagnostics)
        {
            _coordinator = coordinator;
            _inventoryBridge = inventoryBridge;
            _inputGate = inputGate;
            _diagnostics = diagnostics;
        }

        public bool IsHideoutReady { get; private set; }

        /// <summary>Stations wired into the world: the visiting merchant. The stash is the storage of the workbench.</summary>
        internal int PhysicalStationsReady { get; private set; }

        /// <summary>The bench whose storage is the bound stash.</summary>
        internal Workbench HubWorkbench
        {
            get { return _workbench; }
        }

        public void InitializeHideout(long sessionGenerationId)
        {
            Cleanup();
            InputGate.PointerOverChrome = false;
            _sessionId = sessionGenerationId;

            var player = Player.Instance;
            if (player == null)
            {
                Fail("PlayerPresent", "Player.Instance is null");
                return;
            }

            _workbench = FindWorkbench(player.transform.position);
            _location = FindLocation(player);
            ComputeHideoutBounds(player);
            _lastInsidePosition = player.transform.position;
            if (_isStandaloneHideout && _location != null && _workbench != null && HideoutProjectionService.IsKnownLayout(BenchSpot))
            {
                Guard("structure", () => PluginServices.StructureView?.InitializeForHideout(_location.transform, _coordinator.CurrentProfile));
                RefreshGrounds();
            }

            Guard("environment", FreezeMorning);
            Guard("clutter", DisableCampaignClutter);
            Guard("hostiles", ClearHostiles);
            // Before the saved inventory is applied, so it can never empty restored gear.
            Guard("native containers", () => EmptyNativeContainers(player));
            // Before the inventory is applied, which fills the furniture, and before the stations look for free floor.
            Guard("furniture", () => PluginServices.Furniture?.InitializeForHideout(_location != null ? _location.transform : null, _workbench,
                Rect.MinMaxRect(_yardMinX, _yardMinZ, _yardMaxX, _yardMaxZ), _isStandaloneHideout, _coordinator.CurrentProfile));

            // Fail closed: marking the hub ready without a live stash would let the next
            // commit overwrite the saved stash with an empty one.
            if (!BindInventory())
            {
                Check("HideoutReady", false, "stash or home inventory unavailable");
                return;
            }

            Guard("stats projection", ApplyHideoutStatsProjection);

            // After the clutter pass, which would remove placed traps, and before the stations look for free floor.
            Guard("fortifications", () => PluginServices.Fortifications?.InitializeForHideout(_sessionId, _isStandaloneHideout, _coordinator.CurrentProfile));
            Guard("traps", () => PluginServices.Traps?.InitializeForHideout(_sessionId, _isStandaloneHideout, _coordinator.CurrentProfile));

            Physics.SyncTransforms();
            _occupied.Add(player.transform.position);
            if (_workbench != null)
                _occupied.Add(_workbench.transform.position);

            Guard("merchant", () => SetupMerchant(player));

            // After the stations, whose spots the projection keeps clear.
            Guard("projection", ProjectHideout);

            // Diagnostics only: the hideout deploy button and yard perimeter always offer a way to deploy.
            PhysicalStationsReady = _marked.Count;
            string stations = PhysicalStationsReady + "/" + StationCount + " wired";
            Check("PhysicalStationsReady", PhysicalStationsReady == StationCount, stations);
            _diagnostics?.LogInfo(LogTag + "Physical stations " + stations);

            Guard("arrival", Unstick);
            _runtime = HideoutRuntime.Create(this);
            _wasInventoryOpen = IsAnyInventoryOpen();
            IsHideoutReady = true;
            Check("HideoutReady", true, "at " + (_location != null ? _location.name : "unknown location")
                + ", perimeter at " + Mathf.RoundToInt(_hubRadius) + " units");
        }

        private Vector3 BenchSpot
        {
            get { return PluginServices.Furniture != null ? PluginServices.Furniture.NativeSpot(_workbench) : _workbench.transform.position; }
        }

        private void ProjectHideout()
        {
            var projection = PluginServices.HideoutProjection;
            if (projection == null)
                return;
            var anchor = _workbench != null ? BenchSpot : _hubCenter;
            projection.InitializeForHideout(_sessionId, _isStandaloneHideout, anchor.x, anchor.y, anchor.z);
            projection.RefreshAll(_coordinator.CurrentProfile);
            projection.RefreshMerchantCamp(_activeMerchantId);
        }

        public void Cleanup()
        {
            IsHideoutReady = false;
            Guard("projection cleanup", () => PluginServices.HideoutProjection?.Cleanup());
            Guard("trap cleanup", () => PluginServices.Traps?.Cleanup());
            Guard("furniture cleanup", () => PluginServices.Furniture?.Cleanup());
            Guard("fortification cleanup", () => PluginServices.Fortifications?.Cleanup());
            Guard("structure cleanup", () => PluginServices.StructureView?.Cleanup());
            PhysicalStationsReady = 0;
            InputGate.PointerOverChrome = false;
            _wasModalActive = false;
            _perimeterPromptCooldownUntil = 0f;
            _requireReentryBeforeNextPrompt = false;
            _commitPending = false;
            _wasInventoryOpen = false;

            if (_runtime != null)
                UObject.Destroy(_runtime.gameObject);
            _runtime = null;

            foreach (var marker in _marked)
            {
                if (marker != null)
                {
                    marker.enabled = false;
                    UObject.Destroy(marker);
                }
            }
            Guard("player rest cleanup", _rest.Cleanup);
            _marked.Clear();

            foreach (var go in _spawned)
            {
                if (go != null)
                    UObject.Destroy(go);
            }
            _spawned.Clear();
            _occupied.Clear();
            _activeMerchantGo = null;
            _activeMerchantId = string.Empty;
            _merchantLampPlaced = false;
            _merchantLampGo = null;

            if (_environmentCaptured)
            {
                if (Controller.Instance != null)
                    Controller.Instance.DoUpdateTime = _previousDoUpdateTime;
                if (_spawner != null)
                {
                    _spawner.spawnMax = _previousSpawnMax;
                    _spawner.spawnNocturnalCharacters = _previousSpawnNocturnal;
                }
            }
            _environmentCaptured = false;
            _spawner = null;
            _workbench = null;
            _location = null;
        }

        internal void Tick()
        {
            if (!IsHideoutReady)
                return;
            // Also during a siege, when the power can fail.
            PluginServices.Furniture?.Lamps.Tick((PluginServices.HideoutProjection as HideoutProjectionService)?.IsPowered ?? false);
            PluginServices.Furniture?.Tick();
            if (!_coordinator.IsSessionCurrent(_sessionId) || _coordinator.Phase != SessionPhase.Hideout)
            {
                Guard("player rest", () => _rest.StandUp(true));
                // A deployment owns the inventory now; a late commit could resurrect deployed gear.
                _commitPending = false;
                _wasInventoryOpen = false;
                return;
            }

            var controller = Controller.Instance;
            if (controller != null && controller.DoUpdateTime)
                controller.DoUpdateTime = false;

            float now = Time.unscaledTime;
            if (now >= _nextHostileSweep)
            {
                _nextHostileSweep = now + 3f;
                Guard("hostile sweep", ClearHostiles);
            }

            CheckHideoutPerimeter(now);
            WatchInventory(now);
            Guard("player rest", () => _rest.Tick(_coordinator.CurrentProfile));
            var furniture = PluginServices.Furniture;
            if (furniture != null && furniture.IsDirty && furniture.IsSettled && now >= _nextFurnitureCommit)
            {
                _nextFurnitureCommit = now + 2f; // only matters if it fails
                (_coordinator as RaidCoordinator)?.CommitHideoutFurnitureIfDirty();
            }
        }

        internal void TrySitOnSeat(string furnitureId)
        {
            _rest.TrySitOnSeat(furnitureId, _coordinator.CurrentProfile);
        }

        internal void TryRestOnBed(string furnitureId)
        {
            _rest.TryRestOnBed(furnitureId, _coordinator.CurrentProfile);
        }

        internal void StandUpImmediate()
        {
            _rest.StandUp(true);
        }

        // ---- perimeter -------------------------------------------------------------------

        /// <summary>Sizes the hub from walkable ground and doors as an axis-aligned yard rectangle.</summary>
        private void ComputeHideoutBounds(Player player)
        {
            var playerPosition = player.transform.position;
            var anchor = _workbench != null ? _workbench.transform.position : playerPosition;
            _isStandaloneHideout = _workbench != null ? IsUnderPreferredHideout(_workbench.transform)
                : _location != null && IsUnderPreferredHideout(_location.transform);

            var compound = new Bounds();
            int parts = 0;
            if (_location != null)
            {
                try
                {
                    AddColliders(_location, anchor, playerPosition, ref compound, ref parts);
                    foreach (var ground in _location.GetComponentsInChildren<Ground>())
                    {
                        AddColliders(ground, anchor, playerPosition, ref compound, ref parts);
                        foreach (var renderer in ground.GetComponents<Renderer>())
                        {
                            if (!renderer.enabled || renderer is ParticleSystemRenderer)
                                continue;
                            AddPart(renderer.bounds, anchor, playerPosition, ref compound, ref parts);
                        }
                    }
                    foreach (var door in _location.GetComponentsInChildren<Door>())
                        AddColliders(door, anchor, playerPosition, ref compound, ref parts);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError(LogTag + "Measuring the compound failed: " + ex.Message);
                }
            }

            if (parts > 0)
            {
                AddPointIfNear(anchor, anchor, playerPosition, ref compound, ref parts);
                AddPointIfNear(playerPosition, anchor, playerPosition, ref compound, ref parts);
            }
            else
            {
                compound = new Bounds((anchor + playerPosition) * 0.5f, Vector3.zero);
                compound.Encapsulate(anchor);
                compound.Encapsulate(playerPosition);
                parts = 2;
            }

            if (_location != null)
            {
                if (_location.wolfPosition != null)
                    AddPointIfNear(_location.wolfPosition.transform.position, anchor, playerPosition, ref compound, ref parts);
                if (_location.traderPosition != null)
                    AddPointIfNear(_location.traderPosition.transform.position, anchor, playerPosition, ref compound, ref parts);
            }

            if (_isStandaloneHideout)
            {
                _yardMinX = compound.min.x - StandalonePadding;
                _yardMaxX = compound.max.x + StandalonePadding;
                _yardMinZ = compound.min.z - StandalonePadding;
                _yardMaxZ = compound.max.z + StandalonePadding;
            }
            else
            {
                var center = compound.center;
                float halfX = Mathf.Min(FallbackMaxHalfExtent, compound.extents.x + StandalonePadding);
                float halfZ = Mathf.Min(FallbackMaxHalfExtent, compound.extents.z + StandalonePadding);
                _yardMinX = center.x - halfX;
                _yardMaxX = center.x + halfX;
                _yardMinZ = center.z - halfZ;
                _yardMaxZ = center.z + halfZ;

                // Never leave the player, workbench, or doors outside the fallback yard.
                if (_location != null)
                {
                    foreach (var door in _location.GetComponentsInChildren<Door>())
                    {
                        var doorPos = door.transform.position;
                        var doorBounds = new Bounds(doorPos, Vector3.zero);
                        if (!IsOutlier(doorBounds, anchor) || !IsOutlier(doorBounds, playerPosition))
                            EncapsulatePoint(doorPos, StandalonePadding);
                    }
                }
            }

            // Always give the workbench and player spawn breathing room inside the yard perimeter.
            EncapsulatePoint(anchor, StandalonePadding);
            EncapsulatePoint(playerPosition, StandalonePadding);

            float width = _yardMaxX - _yardMinX;
            float depth = _yardMaxZ - _yardMinZ;
            float finalHalfX = width * 0.5f;
            float finalHalfZ = depth * 0.5f;
            _hubCenter = new Vector3(_yardMinX + finalHalfX, anchor.y, _yardMinZ + finalHalfZ);
            _hubRadius = Mathf.Max(finalHalfX, finalHalfZ);
            _sanitizeRadius = Mathf.Max(MinimumSanitizeRadius, Mathf.Sqrt(finalHalfX * finalHalfX + finalHalfZ * finalHalfZ) + 600f);
            _requireReentryBeforeNextPrompt = false;

            _diagnostics?.LogInfo(LogTag + "Yard bounds X[" + Mathf.RoundToInt(_yardMinX) + ".." + Mathf.RoundToInt(_yardMaxX)
                + "] Z[" + Mathf.RoundToInt(_yardMinZ) + ".." + Mathf.RoundToInt(_yardMaxZ)
                + "] (" + Mathf.RoundToInt(width) + "x" + Mathf.RoundToInt(depth)
                + "), standalone=" + _isStandaloneHideout
                + ", sanitized to " + Mathf.RoundToInt(_sanitizeRadius));
        }

        /// <summary>The bigger the house, the further out the player may walk. Again after every change of the floor plan.</summary>
        internal void RefreshGrounds()
        {
            var view = PluginServices.StructureView;
            if (view == null || !view.IsActive)
                return;
            var area = view.Bounds(HideoutStructureView.WalkMargin);
            _yardMinX = area.xMin;
            _yardMaxX = area.xMax;
            _yardMinZ = area.yMin;
            _yardMaxZ = area.yMax;
            _hubCenter = new Vector3(area.center.x, _hubCenter.y, area.center.y);
            _hubRadius = Mathf.Max(area.width, area.height) / 2f;
            _sanitizeRadius = Mathf.Max(MinimumSanitizeRadius, area.size.magnitude / 2f + 600f);
            PluginServices.Furniture?.SetYard(area);
        }

        private void EncapsulatePoint(Vector3 point, float margin)
        {
            if (point.x - margin < _yardMinX) _yardMinX = point.x - margin;
            if (point.x + margin > _yardMaxX) _yardMaxX = point.x + margin;
            if (point.z - margin < _yardMinZ) _yardMinZ = point.z - margin;
            if (point.z + margin > _yardMaxZ) _yardMaxZ = point.z + margin;
        }

        private static void AddPointIfNear(Vector3 point, Vector3 anchor, Vector3 player, ref Bounds compound, ref int parts)
        {
            var box = new Bounds(point, Vector3.zero);
            if (IsOutlier(box, anchor) && IsOutlier(box, player))
                return;
            compound.Encapsulate(point);
            parts++;
        }

        private bool IsInsideYardRect(Vector3 point, float margin)
        {
            return point.x >= _yardMinX + margin && point.x <= _yardMaxX - margin
                && point.z >= _yardMinZ + margin && point.z <= _yardMaxZ - margin;
        }

        private static void AddColliders(Component owner, Vector3 anchor, Vector3 player, ref Bounds compound, ref int parts)
        {
            foreach (var collider in owner.GetComponents<Collider>())
            {
                if (collider.enabled)
                    AddPart(collider.bounds, anchor, player, ref compound, ref parts);
            }
        }

        private static void AddPart(Bounds part, Vector3 anchor, Vector3 player, ref Bounds compound, ref int parts)
        {
            // Colliders that are not in the physics scene yet report an empty box at the origin.
            if (part.size.x <= 0.01f && part.size.z <= 0.01f)
                return;
            if (IsOutlier(part, anchor) && IsOutlier(part, player))
                return;
            if (parts == 0)
                compound = part;
            else
                compound.Encapsulate(part);
            parts++;
        }

        private static bool IsOutlier(Bounds part, Vector3 from)
        {
            // Measured to the far corner, so one oversized backdrop cannot inflate the yard either.
            float dx = Mathf.Abs(part.center.x - from.x) + part.extents.x;
            float dz = Mathf.Abs(part.center.z - from.z) + part.extents.z;
            return dx * dx + dz * dz > BoundsOutlierDistance * BoundsOutlierDistance;
        }

        /// <summary>
        /// Walking past the yard edge returns the player inside and opens the deployment briefing once per crossing.
        /// </summary>
        private void CheckHideoutPerimeter(float now)
        {
            bool modalActive = _inputGate.IsModalActive;
            if (_wasModalActive && !modalActive)
                _perimeterPromptCooldownUntil = Mathf.Max(_perimeterPromptCooldownUntil, now + 2.5f);
            _wasModalActive = modalActive;

            if (modalActive || Core.mainMenu)
                return;

            var player = Player.Instance;
            if (player == null || !player.alive)
                return;
            var position = player.transform.position;
            bool outsideRect = !IsInsideYardRect(position, 0f);

            if (!outsideRect)
            {
                // Remembering ground safely inside the yard avoids returning the player into a wall or edge.
                if (IsInsideYardRect(position, 60f))
                {
                    _lastInsidePosition = position;
                    _requireReentryBeforeNextPrompt = false;
                }
                return;
            }

            Guard("ending a drag", () => PluginServices.Furniture?.EndDrag());
            var edge = new Vector3(Mathf.Clamp(position.x, _yardMinX, _yardMaxX), position.y, Mathf.Clamp(position.z, _yardMinZ, _yardMaxZ));
            // On open grass the player is only held. A teleport would also snap the camera.
            if (PluginServices.StructureView != null && PluginServices.StructureView.IsActive && FlatDistance(position, edge) < 100f)
                player.transform.position = edge;
            else
                ReturnPlayer(player, FindReturnSpot(position));
            if (!_requireReentryBeforeNextPrompt && now >= _perimeterPromptCooldownUntil)
            {
                _requireReentryBeforeNextPrompt = true;
                _perimeterPromptCooldownUntil = now + 3f;
                _diagnostics?.LogInfo(LogTag + "Perimeter deploy triggered at " + position);
                try
                {
                    _coordinator.HandleInteraction(InteractionKind.DeployMap, "perimeter_exit", _sessionId);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError(LogTag + "Perimeter deploy prompt failed: " + ex);
                }
            }
        }

        private Vector3 FindReturnSpot(Vector3 position)
        {
            const float inset = 120f;
            float minX = Mathf.Min(_yardMinX + inset, _hubCenter.x);
            float maxX = Mathf.Max(_yardMaxX - inset, _hubCenter.x);
            float minZ = Mathf.Min(_yardMinZ + inset, _hubCenter.z);
            float maxZ = Mathf.Max(_yardMaxZ - inset, _hubCenter.z);
            var spot = new Vector3(
                Mathf.Clamp(position.x, minX, maxX),
                position.y,
                Mathf.Clamp(position.z, minZ, maxZ));
            return IsStandable(spot) ? spot : _lastInsidePosition;
        }

        private void ReturnPlayer(Player player, Vector3 spot)
        {
            try
            {
                player.teleportTo(spot, player.transform.rotation);
                WorldGrid.Instance?.refreshPosition(spot, true, true);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + "Returning the player to the hub failed: " + ex.Message);
            }
        }

        /// <summary>Moves the player to the nearest free spot if something was built on top of them.</summary>
        internal static void Unstick()
        {
            var player = Player.Instance;
            if (player == null || !player.alive)
                return;
            Physics.SyncTransforms();
            var from = player.transform.position;
            if (!Physics.CheckSphere(from, 16f, BlockMask, QueryTriggerInteraction.Ignore))
                return;
            for (var distance = 30f; distance < 700f; distance += 25f)
            {
                for (var turn = 0f; turn < 360f; turn += 22.5f)
                {
                    var spot = from + Quaternion.Euler(0f, turn, 0f) * Vector3.forward * distance;
                    if (!IsStandable(spot))
                        continue;
                    player.teleportTo(spot, player.transform.rotation);
                    return;
                }
            }
        }

        /// <summary>Walkable for the path grid, which snaps to the nearest node, and free of obstacles.</summary>
        private static bool IsStandable(Vector3 spot)
        {
            try
            {
                return Core.isPointWalkable(spot)
                    && !Physics.CheckSphere(spot, 26f, BlockMask, QueryTriggerInteraction.Ignore);
            }
            catch (Exception)
            {
                // No path grid loaded: treat the spot as unknown ground.
                return false;
            }
        }

        // ---- inventory -------------------------------------------------------------------

        private bool BindInventory()
        {
            try
            {
                if (_inventoryBridge == null || !_inventoryBridge.BindHideoutStashInventory())
                {
                    Fail("StashBound", "BindHideoutStashInventory failed");
                    return false;
                }

                var profile = _coordinator.CurrentProfile;
                if (profile == null || profile.HomeInventory == null)
                {
                    Fail("HomeInventoryApplied", "no campaign profile loaded");
                    return false;
                }

                _inventoryBridge.ApplyHomeInventory(profile.HomeInventory);
                _inventoryBridge.EnsureLiveInventoryTracking();
                Check("StashBound", true, _inventoryBridge.GetStashSlotCount() + " slots");
                return true;
            }
            catch (Exception ex)
            {
                Fail("HomeInventoryApplied", ex.ToString());
                return false;
            }
        }

        /// <summary>
        /// Shows the health, stamina, speed, handling, sight, and defense bonuses of upgrades and Essence skills on the live player.
        /// Always computed from the values the player started with, so it can be called as often as needed.
        /// </summary>
        public void ApplyHideoutStatsProjection()
        {
            var player = Player.Instance;
            var profile = _coordinator.CurrentProfile;
            if (player == null || profile == null)
                return;

            if (_statsPlayer != player)
            {
                _baseMaxHealth = player.maxHealth;
                _baseMaxStamina = player.maxStamina;
                _baseStaminaRegenValue = player.staminaRegenValue;
                _baseStaminaRunDrain = player.baseStaminaRunDrainValue > 0f ? player.baseStaminaRunDrainValue : player.staminaRunDrainValue;
                _baseDodgeStaminaDrain = player.dodgeStaminaDrain;
                _baseWalkSpeed = player.walkSpeed;
                _baseRunSpeed = player.runSpeed;
                _baseHandlingModifier = player.handlingModifier;
                _baseDurabilityModifier = player.durabilityModifier;
                _baseElectricityModifier = player.electricityModifier;
                _baseFovSkillModifier = player.FOVskillModifier;
                _basePoisonResistance = player.poisonResistance;
                _baseHealthRegenModifier = player.healthRegenModifier;
                _baseSeeDistance = CamMain.Instance != null ? CamMain.Instance.seeDistance : 5.2f;
                var cursorMask = player._transform != null ? player._transform.Find("CursorTopMask")?.GetComponent<tk2dSprite>() : null;
                if (cursorMask != null)
                    _baseCursorMaskScale = cursorMask.scale;
                _statsPlayer = player;
            }

            var plan = CapacityPlanResolver.Resolve(profile, PluginServices.Catalog);
            var perks = PluginServices.OvenPerks?.ResolveModifiers(profile) ?? HideoutPerkModifiers.Default;
            var adrenalineSpeed = PluginServices.ActiveSkills?.IsAdrenalineActive == true ? 1.25f : 1f;

            var previousMaxStamina = player.maxStamina;
            player.maxHealth = _baseMaxHealth + plan.BonusMaxHealth + perks.BonusMaxHealth;
            player.maxStamina = _baseMaxStamina + plan.BonusMaxStamina + perks.BonusMaxStamina + HideoutRoomPolicy.StaminaOf(PluginServices.Catalog?.Furniture, profile);
            player.staminaRegenValue = _baseStaminaRegenValue * perks.StaminaRegenMultiplier;
            player.walkSpeed = _baseWalkSpeed * perks.WalkSpeedMultiplier * adrenalineSpeed;
            player.runSpeed = _baseRunSpeed * perks.RunSpeedMultiplier * adrenalineSpeed;
            player.baseStaminaRunDrainValue = _baseStaminaRunDrain * perks.SprintDrainMultiplier;
            player.staminaRunDrainValue = PluginServices.ActiveSkills?.IsAdrenalineActive == true ? 0f : player.baseStaminaRunDrainValue;
            player.dodgeStaminaDrain = _baseDodgeStaminaDrain * perks.DodgeStaminaMultiplier;
            player.handlingModifier = _baseHandlingModifier * perks.HandlingMultiplier;
            player.durabilityModifier = _baseDurabilityModifier * perks.DurabilityDrainMultiplier;
            player.electricityModifier = _baseElectricityModifier * perks.ElectricityDrainMultiplier;
            player.FOVskillModifier = _baseFovSkillModifier + perks.FovBonusFraction;
            player.poisonResistance = Mathf.Clamp(_basePoisonResistance + perks.BonusPoisonResistance, 0f, 0.85f);
            player.healthRegenModifier = _baseHealthRegenModifier * perks.HealthRegenMultiplier;

            if (player.skills != null)
                player.skills.Vigilant = perks.VigilantInventoryVision;
            if (CamMain.Instance != null)
                CamMain.Instance.seeDistance = perks.FarsightUnlocked ? 3.4f : _baseSeeDistance;
            try
            {
                var cursorMask = player._transform != null ? player._transform.Find("CursorTopMask")?.GetComponent<tk2dSprite>() : null;
                if (cursorMask != null)
                    cursorMask.scale = perks.FarsightUnlocked ? new Vector3(1.85f, 1.85f, 1.85f) : _baseCursorMaskScale;
            }
            catch (Exception)
            {
                // Optional visual mask transform.
            }

            if (player.health > player.maxHealth)
                player.setHealth(player.maxHealth);
            if (player.stamina > player.maxStamina)
                player.stamina = player.maxStamina;
            else if (PluginServices.IsInExtractionHideout && !PluginServices.IsInSiege && previousMaxStamina > 0f && player.maxStamina > previousMaxStamina && player.stamina >= previousMaxStamina - 0.01f)
                player.stamina = player.maxStamina;

            if (plan.AutoHealInHideout && PluginServices.IsInExtractionHideout && !PluginServices.IsInSiege)
            {
                // Clamped to maxHealth by the game, which is why the maximum is raised first.
                player.setHealth(player.maxHealth);
                player.stamina = player.maxStamina;
            }

            try
            {
                player.updateHealthBar();
            }
            catch (Exception)
            {
                // HUD bars may not be initialized yet.
            }
            try
            {
                UpdateStaminaBarMethod?.Invoke(player, null);
            }
            catch (Exception)
            {
                // HUD bars may not be initialized yet.
            }
        }

        private void WatchInventory(float now)
        {
            bool open = IsAnyInventoryOpen();
            if (_wasInventoryOpen && !open)
            {
                _commitPending = true;
                _nextCommitAttempt = now;
            }
            _wasInventoryOpen = open;

            if (open || !_commitPending || now < _nextCommitAttempt)
                return;

            _nextCommitAttempt = now + 0.25f;
            try
            {
                string reason;
                if (!_inventoryBridge.IsInventoryStateStable(out reason))
                    return;
                _commitPending = false;
                _coordinator.CommitHideoutInventoryIfStable();
            }
            catch (Exception ex)
            {
                _commitPending = true;
                _nextCommitAttempt = now + 2f;
                _diagnostics?.LogError(LogTag + "Home inventory commit failed, retrying: " + ex.Message);
            }
        }

        private bool IsAnyInventoryOpen()
        {
            var player = Player.Instance;
            if (player == null)
                return false;
            if (player.Inventory != null && player.Inventory.open)
                return true;
            if (player.openedItemInventory != null || player.openedItemInventory2 != null)
                return true;
            return _workbench != null && _workbench.normalInventory != null && _workbench.normalInventory.open;
        }

        // ---- environment -----------------------------------------------------------------

        private void FreezeMorning()
        {
            var controller = Controller.Instance;
            _spawner = CharacterSpawner.Instance;
            _previousDoUpdateTime = controller != null && controller.DoUpdateTime;
            if (_spawner != null)
            {
                _previousSpawnMax = _spawner.spawnMax;
                _previousSpawnNocturnal = _spawner.spawnNocturnalCharacters;
                _spawner.spawnMax = 0;
                _spawner.spawnNocturnalCharacters = false;
            }
            _environmentCaptured = true;

            if (controller == null)
                return;
            controller.DoUpdateTime = false;
            controller.CurrentTime = MorningMinute;
            controller.refreshTime(false);
        }

        private void DisableCampaignClutter()
        {
            int disabled = 0;
            foreach (var gameEvents in UObject.FindObjectsOfType<GameEvents>())
            {
                if (!IsInHub(gameEvents.transform))
                    continue;
                gameEvents.StopAllCoroutines();
                gameEvents.fired = true;
                gameEvents.multipleFire = false;
                if (gameEvents.events != null)
                {
                    foreach (var gameEvent in gameEvents.events)
                    {
                        if (gameEvent != null)
                            gameEvent.disabled = true;
                    }
                }
                disabled++;
            }

            foreach (var triggers in UObject.FindObjectsOfType<EventTriggers>())
            {
                if (!IsInHub(triggers.transform))
                    continue;
                triggers.StopAllCoroutines();
                if (triggers.eventTriggers != null)
                {
                    foreach (var trigger in triggers.eventTriggers)
                    {
                        if (trigger != null)
                            trigger.disabled = true;
                    }
                }
                disabled++;
            }

            foreach (var trap in UObject.FindObjectsOfType<Trigger>())
            {
                if (!IsInHub(trap.transform))
                    continue;
                if (!trap.canDisarm && !trap.isBearTrap && !trap.isChainTrap && !trap.isMutatedTrap)
                    continue;
                // The callback still fires on disabled behaviours, so take the whole trap out.
                trap.active = false;
                trap.gameObject.SetActive(false);
                disabled++;
            }

            if (_location != null)
            {
                _location.despawnTrader();
                _location.despawnPorter();
                _location.despawnWolf();
            }
            _diagnostics?.LogInfo(LogTag + "Disabled " + disabled + " campaign events, triggers and traps");
        }

        /// <summary>Removes the free loot of the native location from every container but the stash.</summary>
        private void EmptyNativeContainers(Player player)
        {
            var inventories = new HashSet<Inventory>(UObject.FindObjectsOfType<Inventory>());
            if (_location != null)
                inventories.UnionWith(_location.GetComponentsInChildren<Inventory>(true));

            int emptied = 0;
            foreach (var inventory in inventories)
            {
                if (inventory == null || inventory == player.Inventory || inventory == player.Hotbar || inventory == player.Crafting)
                    continue;
                if (_workbench != null && (inventory == _workbench.normalInventory || inventory == _workbench.workbenchInventory))
                    continue;
                if (inventory.invType != Inventory.InvType.itemInv
                    && inventory.invType != Inventory.InvType.deathDrop
                    && inventory.invType != Inventory.InvType.shop)
                    continue;
                if (inventory.transform.IsChildOf(player.transform) || !IsInHub(inventory.transform))
                    continue;

                try
                {
                    // Queued by the world generator, so it is switched off rather than destroyed.
                    foreach (var random in inventory.GetComponents<InventoryRandom>())
                    {
                        random.disabled = true;
                        random.spawnedItems = true;
                    }
                    // Without this a late Start would fill the slots again.
                    inventory.init();
                    inventory.clear();
                    emptied++;
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogWarning(LogTag + "Could not empty " + inventory.name + ": " + ex.Message);
                }
            }
            _diagnostics?.LogInfo(LogTag + "Emptied " + emptied + " native containers");
        }

        private void ClearHostiles()
        {
            if (_spawner != null)
                _spawner.despawnNocturnalCharacters();

            foreach (var character in UObject.FindObjectsOfType<Character>())
            {
                if (character == null || character.GetComponent<NPC>() != null
                    || character.GetComponentInParent<ExtractionInteractable>() != null
                    || character.GetComponentInChildren<ExtractionInteractable>() != null
                    || !IsInHub(character.transform)
                    || Raid.TeamMate.Of(character) != null
                    || PluginServices.SiegeDirector?.OwnsHostile(character) == true)
                    continue;
                // Character.removeMe() kills first, which leaves drops and death effects behind.
                character.removeFromPlayerAttackers();
                character.removeCheckingOutFromLocation();
                if (_spawner != null && _spawner.spawnedCharacters != null)
                    _spawner.spawnedCharacters.Remove(character.gameObject);
                if (_location != null && _location.charactersList != null)
                    _location.charactersList.Remove(character);
                UObject.Destroy(character.gameObject);
            }
        }

        private bool IsInHub(Transform target)
        {
            if (target == null)
                return false;
            if (_location != null && target.IsChildOf(_location.transform))
                return true;
            return FlatDistance(target.position, _hubCenter) <= _sanitizeRadius;
        }

        // ---- stations --------------------------------------------------------------------

        private void SetupMerchant(Player player)
        {
            var anchor = MerchantAnchor(player);
            ResolveMerchantPose(anchor, player, out _merchantSpot, out _merchantRotY);

            if (!TryPlaceMerchant(ResolveActiveMerchant()))
                SetupMerchantRadio(anchor, player);
        }

        private void ResolveMerchantPose(Vector3 anchor, Player player, out Vector3 spot, out float rotY)
        {
            var floorY = _workbench != null ? _workbench.transform.position.y : player.transform.position.y;
            var custom = _coordinator.CurrentProfile?.Hideout?.MerchantSpot;
            if (custom != null)
            {
                var candidate = new Vector3(custom.X, floorY, custom.Z);
                if (IsInsideYardRect(candidate, 0f))
                {
                    spot = candidate;
                    rotY = custom.Yaw;
                    return;
                }
            }
            spot = PickMerchantSpot(anchor, player);
            var facing = player.transform.position - spot;
            if (facing.x * facing.x + facing.z * facing.z < 1f)
                facing = anchor - spot;
            rotY = Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg;
        }

        /// <summary>Moves the live merchant and camp lamp when the player changes or resets MerchantSpot.</summary>
        internal void RefreshMerchantPosition()
        {
            if (!IsHideoutReady)
                return;
            var player = Player.Instance;
            if (player == null)
                return;
            ResolveMerchantPose(MerchantAnchor(player), player, out var nextSpot, out var nextYaw);
            var moved = (_merchantSpot - nextSpot).sqrMagnitude > 0.01f || Mathf.Abs(Mathf.DeltaAngle(_merchantRotY, nextYaw)) > 0.1f;
            if (!moved)
                return;
            _merchantSpot = nextSpot;
            _merchantRotY = nextYaw;
            if (_activeMerchantGo == null)
                return;
            _activeMerchantGo.transform.position = _merchantSpot;
            _activeMerchantGo.transform.rotation = Quaternion.Euler(90f, _merchantRotY, 0f);
            if (_merchantLampGo != null)
            {
                var side = _activeMerchantGo.transform.right;
                side.y = 0f;
                _merchantLampGo.transform.position = _merchantSpot + side.normalized * 60f;
            }
            Physics.SyncTransforms();
        }

        /// <summary>Shows the merchant the campaign now names, in the same spot and without reloading the hideout.</summary>
        public void RefreshActiveMerchant()
        {
            if (!IsHideoutReady)
                return;
            var player = Player.Instance;
            if (player == null)
                return;

            Guard("merchant swap", () =>
            {
                var merchant = ResolveActiveMerchant();
                var previous = _activeMerchantGo;
                if (previous != null && string.Equals(_activeMerchantId, merchant.MerchantId, StringComparison.OrdinalIgnoreCase))
                    return;

                bool previousIsRadio = previous != null && previous.GetComponent<NPC>() == null;
                // Destroying takes until the end of the frame, and two bodies must never share the spot.
                if (previous != null && !previousIsRadio)
                {
                    RemoveStation(previous);
                    previous = null;
                    _activeMerchantGo = null;
                    _activeMerchantId = string.Empty;
                }

                if (TryPlaceMerchant(merchant))
                {
                    if (previous != null)
                        RemoveStation(previous);
                    _diagnostics?.LogInfo(LogTag + "Swapped merchant to " + merchant.DisplayName);
                }
                else if (previous == null)
                {
                    SetupMerchantRadio(MerchantAnchor(player), player);
                }
            });
            Guard("merchant camp", () => PluginServices.HideoutProjection?.RefreshMerchantCamp(_activeMerchantId));
        }

        private Vector3 MerchantAnchor(Player player)
        {
            return _workbench != null ? _workbench.transform.position : player.transform.position;
        }

        private MerchantProfileConfig ResolveActiveMerchant()
        {
            MerchantProfileConfig merchant = null;
            try
            {
                merchant = PluginServices.MerchantRotation?.GetActiveMerchant(_coordinator.CurrentProfile);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + "Reading the active merchant failed, using the Wolfman: " + ex);
            }
            if (merchant != null && !string.IsNullOrEmpty(merchant.MerchantId))
                return merchant;
            return new MerchantProfileConfig
            {
                MerchantId = FallbackMerchantId,
                DisplayName = FallbackMerchantName,
                PrefabPath = FallbackMerchantPrefab
            };
        }

        /// <summary>Spawns and wires the merchant at the merchant spot, or leaves nothing behind.</summary>
        private bool TryPlaceMerchant(MerchantProfileConfig merchant)
        {
            GameObject go = null;
            try
            {
                go = SpawnMerchant(merchant, _merchantSpot, _merchantRotY);
                string displayName = string.IsNullOrEmpty(merchant.DisplayName) ? merchant.MerchantId : merchant.DisplayName;
                Mark(go, InteractionKind.QuartermasterHatch, "merchant_" + merchant.MerchantId,
                    "TRADE WITH " + displayName.ToUpperInvariant(), 45f);
                _activeMerchantGo = go;
                _activeMerchantId = merchant.MerchantId;
                Check("merchant", true, go.name + " at " + _merchantSpot);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + "Merchant '" + merchant.MerchantId + "' failed: " + ex);
                Check("merchant", false, merchant.MerchantId + ": " + ex.Message);
                if (go != null)
                    RemoveStation(go);
                return false;
            }

            if (!_merchantLampPlaced)
            {
                // Beside the body rather than on it, so the flame frames the sprite instead of bleaching it.
                var side = go.transform.right;
                side.y = 0f;
                Guard("merchant lamp", () =>
                {
                    _merchantLampGo = SpawnLamp(_merchantSpot + side.normalized * 60f, WarmLamp);
                    _merchantLampPlaced = true;
                });
            }
            return true;
        }

        /// <summary>Unwires a station. Objects of the native hideout stay, spawned ones are destroyed.</summary>
        private void RemoveStation(GameObject go)
        {
            Guard("station removal", () =>
            {
                var player = Player.Instance;
                if (player != null && player.selectedObject != null && player.selectedObject.IsChildOf(go.transform))
                    player.deselectObject(true);
            });

            foreach (var marker in go.GetComponents<ExtractionInteractable>())
            {
                _marked.Remove(marker);
                marker.enabled = false;
                UObject.Destroy(marker);
            }
            if (!_spawned.Remove(go))
                return;
            if (_location != null && _location.charactersList != null)
            {
                foreach (var character in go.GetComponentsInChildren<Character>(true))
                    _location.charactersList.Remove(character);
            }
            go.SetActive(false);
            UObject.Destroy(go);
        }

        private void SetupMerchantRadio(Vector3 anchor, Player player)
        {
            var radio = FindExisting("radio", anchor, 700f);
            if (radio == null)
                radio = SpawnProp(RadioPrefab, "DWX_QuartermasterRadio", PickSpot(anchor, player, 110f));
            Mark(radio, InteractionKind.QuartermasterHatch, "quartermaster_hatch", "RAISE THE QUARTERMASTER", 45f);
            _activeMerchantGo = radio;
            _activeMerchantId = string.Empty;
            SpawnLamp(radio.transform.position, WarmLamp);
        }

        private Vector3 PickMerchantSpot(Vector3 anchor, Player player)
        {
            if (_location != null)
            {
                if (IsMerchantSpot(_location.wolfPosition))
                    return _location.wolfPosition.transform.position;
                if (IsMerchantSpot(_location.traderPosition))
                    return _location.traderPosition.transform.position;
            }
            return PickSpot(anchor, player, 140f);
        }

        private bool IsMerchantSpot(GameObject marker)
        {
            if (marker == null)
                return false;
            var spot = marker.transform.position;
            return IsInsideYardRect(spot, 80f) && !IsOccupied(spot) && IsStandable(spot);
        }

        private GameObject SpawnMerchant(MerchantProfileConfig merchant, Vector3 position, float rotY)
        {
            string prefabPath = string.IsNullOrEmpty(merchant.PrefabPath) ? FallbackMerchantPrefab : merchant.PrefabPath;
            string objectName = MerchantNamePrefix + merchant.MerchantId;
            var prefab = Resources.Load<GameObject>(prefabPath);
            if (prefab == null)
                throw new InvalidOperationException("missing prefab " + prefabPath);

            // Core.AddPrefab would wake him before he is configured, and NPC.OnEnable removes him
            // when the campaign flags call that NPC dead. Below an inactive parent he sleeps.
            GameObject go = null;
            var nursery = new GameObject("DWX_Nursery");
            nursery.SetActive(false);
            try
            {
                // 90 degrees on X lays the sprite flat, exactly as Location.spawnWolf does.
                go = UObject.Instantiate(prefab, position, Quaternion.Euler(90f, rotY, 0f), nursery.transform);
                go.name = objectName;
                if (go.GetComponent<NPC>() == null || go.GetComponent<Character>() == null)
                    throw new InvalidOperationException(prefabPath + " carries no NPC or Character");

                Guard("merchant story events", () => SilenceStory(go));
                PacifyMerchant(go);

                var parent = _location != null && _location.characters != null
                    && _location.characters.gameObject.activeInHierarchy ? _location.characters : null;
                go.transform.SetParent(parent, true);
                go.transform.position = position;
                go.SetActive(true);
            }
            catch
            {
                if (go != null)
                    UObject.Destroy(go);
                throw;
            }
            finally
            {
                UObject.Destroy(nursery);
            }

            _spawned.Add(go);
            // Character.init runs a frame later and reads these flags again.
            PacifyMerchant(go);
            Guard("merchant dialogue state", () => go.GetComponent<NPC>().setWantToTalk());
            return go;
        }

        private static void SilenceStory(GameObject go)
        {
            foreach (var random in go.GetComponentsInChildren<InventoryRandom>(true))
            {
                random.disabled = true;
                random.spawnedItems = true;
                random.enabled = false;
            }
            foreach (var triggers in go.GetComponentsInChildren<EventTriggers>(true))
            {
                if (triggers.eventTriggers != null)
                {
                    foreach (var trigger in triggers.eventTriggers)
                    {
                        if (trigger != null)
                            trigger.disabled = true;
                    }
                }
                triggers.enabled = false;
            }
            foreach (var gameEvents in go.GetComponentsInChildren<GameEvents>(true))
            {
                gameEvents.fired = true;
                gameEvents.multipleFire = false;
                gameEvents.enabled = false;
            }
        }

        /// <summary>Alive, rooted to the spot, blind to the world and impossible to hurt.</summary>
        private void PacifyMerchant(GameObject go)
        {
            Guard("merchant character", () =>
            {
                foreach (var character in go.GetComponentsInChildren<Character>(true))
                {
                    character.isActive = true;
                    // Serialized as true on NightTrader and TheThree: they skip hit effects, and their death
                    // sets a campaign flag and starts a dream transition.
                    character.isNightTrader = false;
                    character.invulnerable = true;
                    // Character.getHit skips the invulnerable check for bodies with a pre-death stage.
                    character.hasPreDeath = false;
                    character.ignoreMe = true;
                    character.blind = true;
                    character.deaf = true;
                    character.faction = Faction.villagerNeutral;
                    // NPC.standsStill only freezes the body; these stop waypoint walks and turning.
                    character.dontMove = true;
                    character.immobile = true;
                    character.dontRotate = true;
                }
            });
            Guard("merchant npc", () =>
            {
                foreach (var npc in go.GetComponentsInChildren<NPC>(true))
                {
                    // Their own identity keeps them apart from the campaign NPC's dead or hostile state.
                    npc.name = go.name;
                    npc.disabled = false;
                    npc.standsStill = true;
                    npc.wantsToTrade = true;
                    npc.noHealthBar = true;
                    npc.trader = true;
                    npc.dontRandomizeInventory = true;
                    npc.onlyOneInstance = false;
                }
            });
            Guard("merchant body", () =>
            {
                var body = go.GetComponent<Rigidbody>();
                if (body != null)
                    body.isKinematic = true;
            });
        }

        private void Mark(GameObject go, InteractionKind kind, string targetId, string prompt, float radius)
        {
            var marker = ExtractionInteractable.EnsureSelectableProxy(
                go, kind, targetId, _sessionId.ToString(CultureInfo.InvariantCulture), prompt, radius);
            if (marker == null)
                throw new InvalidOperationException("no object for station " + kind);
            _marked.Add(marker);
            _occupied.Add(go.transform.position);
            Check("Station_" + kind, true, go.name + " at " + go.transform.position);
        }

        private GameObject FindExisting(string namePrefix, Vector3 anchor, float maxDistance)
        {
            GameObject best = null;
            float bestDistance = maxDistance;
            foreach (var item in UObject.FindObjectsOfType<Item>())
            {
                if (item.destroyed || item.GetComponent<Workbench>() != null || item.GetComponent<ExtractionInteractable>() != null)
                    continue;
                if (!item.gameObject.name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                float distance = FlatDistance(item.transform.position, anchor);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = item.gameObject;
                }
            }
            return best;
        }

        private GameObject SpawnProp(string prefabPath, string name, Vector3 position)
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + prefabPath);
            GameObject go;
            if (prefab == null)
            {
                // The proxy still works without art.
                _diagnostics?.LogWarning(LogTag + "Missing prefab " + prefabPath + ", using a paper marker");
                go = new GameObject(name);
                go.transform.position = position;
                go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                var renderer = go.AddComponent<SpriteRenderer>();
                renderer.sprite = SovietUiStyle.MapSprite;
                go.transform.localScale = Vector3.one * (40f / Mathf.Max(0.01f, renderer.sprite.bounds.size.x));
                _spawned.Add(go);
                return go;
            }

            // Instantiating below an inactive parent delays Awake until random loot is stripped.
            var nursery = new GameObject("DWX_Nursery");
            nursery.SetActive(false);
            try
            {
                go = UObject.Instantiate(prefab, position, prefab.transform.rotation, nursery.transform);
                go.name = name;
                foreach (var loot in go.GetComponentsInChildren<InventoryRandom>(true))
                    UObject.DestroyImmediate(loot);
                foreach (var events in go.GetComponentsInChildren<EventTriggers>(true))
                    UObject.DestroyImmediate(events);
                go.transform.SetParent(null, true);
                go.SetActive(true);
            }
            finally
            {
                UObject.Destroy(nursery);
            }
            _spawned.Add(go);
            return go;
        }

        private GameObject SpawnLamp(Vector3 position, Color color)
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + LampPrefab);
            if (prefab == null)
            {
                _diagnostics?.LogWarning(LogTag + "Missing lamp prefab " + LampPrefab);
                return null;
            }
            var lamp = UObject.Instantiate(prefab, position, prefab.transform.rotation);
            lamp.name = "DWX_StationLamp";
            foreach (var light in lamp.GetComponentsInChildren<Light2D>(true))
                light.LightColor = new Color(color.r, color.g, color.b, light.LightColor.a);
            _spawned.Add(lamp);
            return lamp;
        }

        /// <summary>Finds clear, preferably indoor floor near the anchor that the player can see.</summary>
        private Vector3 PickSpot(Vector3 anchor, Player player, float preferredDistance)
        {
            const int angles = 20;
            int blockMask = BlockMask;
            var origin = player.transform.position;
            float floorY = _workbench != null ? _workbench.transform.position.y : origin.y;

            var best = Vector3.zero;
            float bestScore = float.MaxValue;
            for (float radius = 50f; radius <= 290f; radius += 30f)
            {
                for (int i = 0; i < angles; i++)
                {
                    float angle = i * Mathf.PI * 2f / angles;
                    var candidate = new Vector3(anchor.x + Mathf.Cos(angle) * radius, floorY, anchor.z + Mathf.Sin(angle) * radius);
                    if (IsOccupied(candidate) || Physics.CheckSphere(candidate, 26f, blockMask, QueryTriggerInteraction.Ignore))
                        continue;

                    float score = Mathf.Abs(radius - preferredDistance) + FlatDistance(candidate, origin) * 0.25f;
                    if (Physics.Linecast(origin, new Vector3(candidate.x, origin.y, candidate.z), WallMask, QueryTriggerInteraction.Ignore))
                        score += 600f;
                    if (!IsIndoors(candidate))
                        score += 250f;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = candidate;
                    }
                }
            }

            if (bestScore < float.MaxValue)
                return best;

            _diagnostics?.LogWarning(LogTag + "No clear floor near " + anchor + ", placing station beside the player");
            float fallback = _occupied.Count * 1.3f;
            return new Vector3(origin.x + Mathf.Cos(fallback) * 90f, floorY, origin.z + Mathf.Sin(fallback) * 90f);
        }

        private const int WallMask = (1 << 0) | (1 << 15);

        private static int BlockMask
        {
            get { return WallMask | LayerBit("Furniture") | LayerBit("Blockade") | LayerBit("Water"); }
        }

        private static int LayerBit(string name)
        {
            int layer = LayerMask.NameToLayer(name);
            return layer < 0 ? 0 : 1 << layer;
        }

        private bool IsOccupied(Vector3 candidate)
        {
            foreach (var taken in _occupied)
            {
                if (FlatDistance(candidate, taken) < StationSpacing)
                    return true;
            }
            return false;
        }

        private static bool IsIndoors(Vector3 position)
        {
            // Same probe as Item.checkGround: ground pieces live on layer 1.
            RaycastHit hit;
            if (!Physics.Raycast(position + Vector3.up * 300f, Vector3.down, out hit, 1000f, 2))
                return false;
            var ground = hit.collider.GetComponent<Ground>();
            return ground != null && ground.isInside;
        }

        private Door FindExitDoor(Vector3 playerPosition)
        {
            Door best = null;
            float bestScore = float.MaxValue;
            foreach (var door in UObject.FindObjectsOfType<Door>())
            {
                // The map is placed up to 290 units from the door and has to stay inside the yard.
                if (!IsInHub(door.transform) || !IsInsideYardRect(door.transform.position, 290f))
                    continue;
                float score = FlatDistance(door.transform.position, playerPosition);
                if (!HasOutdoorSide(door.transform.position))
                    score += 1000f;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = door;
                }
            }
            return best;
        }

        private static bool HasOutdoorSide(Vector3 doorPosition)
        {
            for (int i = 0; i < 8; i++)
            {
                float angle = i * Mathf.PI / 4f;
                if (!IsIndoors(doorPosition + new Vector3(Mathf.Cos(angle) * 80f, 0f, Mathf.Sin(angle) * 80f)))
                    return true;
            }
            return false;
        }

        private static Workbench FindWorkbench(Vector3 from)
        {
            Workbench best = null;
            float bestDistance = float.MaxValue;
            foreach (var workbench in UObject.FindObjectsOfType<Workbench>())
            {
                if (workbench.normalInventory == null)
                    continue;
                // Same preference as the inventory bridge, which binds the stash of this bench.
                float distance = FlatDistance(workbench.transform.position, from);
                if (!IsUnderPreferredHideout(workbench.transform))
                    distance += 1000000f;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = workbench;
                }
            }
            return best;
        }

        private static bool IsUnderPreferredHideout(Transform transform)
        {
            for (; transform != null; transform = transform.parent)
            {
                if (transform.name.IndexOf(PreferredHideout, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private Location FindLocation(Player player)
        {
            var location = _workbench != null ? _workbench.GetComponentInParent<Location>() : null;
            // The bench may stand in a sub-location that covers the house without its yard.
            if (location != null && location.bigLocation != null)
                location = location.bigLocation;
            if (location == null && player.whereAmI != null)
                location = player.whereAmI.bigLocation;
            return location;
        }

        private static float FlatDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        // ---- diagnostics -----------------------------------------------------------------

        private void Guard(string stage, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + stage + " failed: " + ex);
                _diagnostics?.RecordCheck("Hideout", stage, false, ex.Message);
            }
        }

        private void Fail(string check, string detail)
        {
            _diagnostics?.LogError(LogTag + check + " failed: " + detail);
            Check(check, false, detail);
        }

        private void Check(string name, bool passed, string detail)
        {
            _diagnostics?.RecordCheck("Hideout", name, passed, detail);
        }
    }

    /// <summary>Per-frame pump; dies with the hideout scene.</summary>
    internal sealed class HideoutRuntime : MonoBehaviour
    {
        private HideoutController _owner;

        internal static HideoutRuntime Create(HideoutController owner)
        {
            var runtime = new GameObject("DWX_HideoutRuntime").AddComponent<HideoutRuntime>();
            runtime._owner = owner;
            return runtime;
        }

        private void Update()
        {
            _owner?.Tick();
        }
    }
}
