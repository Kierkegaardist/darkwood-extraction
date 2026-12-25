using System;
using System.Collections.Generic;
using System.Globalization;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Presentation;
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
        private const float PreferredMinimumRadius = 2200f;
        private const float FallbackMinimumRadius = 1600f;
        private const float MinimumSanitizeRadius = 2800f;
        private const float BoundsOutlierDistance = 4000f;
        private const float BoundsMargin = 150f;
        private const float StationSpacing = 80f;
        private const int StationCount = 3;

        private const string CratePrefab = "Loot_Containers/_Locations/LootContainer_MetalCrate_big_2A";
        private const string RadioPrefab = "Furnitures/Cottage/radio";
        private const string WolfmanPrefab = "Characters/NPC/Wolfman_att";
        private const string WolfmanName = "DWX_Merchant_Wolfman";
        private const string LampPrefab = "FX/candle_light";

        private static readonly Color WarmLamp = new Color(1f, 0.72f, 0.38f, 1f);
        private static readonly Color CrimsonLamp = new Color(0.95f, 0.32f, 0.2f, 1f);

        private readonly IRaidCoordinator _coordinator;
        private readonly IInventoryBridge _inventoryBridge;
        private readonly IInputGate _inputGate;
        private readonly IDiagnosticsService _diagnostics;

        private readonly List<GameObject> _spawned = new List<GameObject>();
        private readonly List<ExtractionInteractable> _marked = new List<ExtractionInteractable>();
        private readonly List<Vector3> _occupied = new List<Vector3>();

        private long _sessionId;
        private Workbench _workbench;
        private Location _location;
        private Vector3 _hubCenter;
        private float _hubRadius;
        private float _sanitizeRadius;
        private Vector3 _lastInsidePosition;
        private bool _wasModalActive;
        private float _perimeterPromptCooldownUntil;
        private HideoutRuntime _runtime;

        private bool _wasInventoryOpen;
        private bool _commitPending;
        private float _nextCommitAttempt;
        private float _nextHostileSweep;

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

        /// <summary>Stations wired into the world: stash trunk, Wolfman merchant and deploy map.</summary>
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

            Guard("environment", FreezeMorning);
            Guard("clutter", DisableCampaignClutter);
            Guard("hostiles", ClearHostiles);
            // Before the saved inventory is applied, so it can never empty restored gear.
            Guard("native containers", () => EmptyNativeContainers(player));

            // Fail closed: marking the hub ready without a live stash would let the next
            // commit overwrite the saved stash with an empty one.
            if (!BindInventory())
            {
                Check("HideoutReady", false, "stash or home inventory unavailable");
                return;
            }

            Physics.SyncTransforms();
            _occupied.Add(player.transform.position);
            if (_workbench != null)
                _occupied.Add(_workbench.transform.position);

            Guard("stash trunk", () => SetupStash(player));
            Guard("merchant", () => SetupMerchantWolfman(player));
            Guard("deploy map", () => SetupDeployMap(player));

            // Diagnostics only: the yard perimeter always offers a way to deploy.
            PhysicalStationsReady = _marked.Count;
            bool deployMapWired = _marked.Exists(marker => marker != null && marker.Kind == InteractionKind.DeployMap);
            string stations = PhysicalStationsReady + "/" + StationCount + " wired, deploy map " + (deployMapWired ? "yes" : "no");
            Check("PhysicalStationsReady", PhysicalStationsReady == StationCount, stations);
            _diagnostics?.LogInfo(LogTag + "Physical stations " + stations);

            _runtime = HideoutRuntime.Create(this);
            _wasInventoryOpen = IsAnyInventoryOpen();
            IsHideoutReady = true;
            Check("HideoutReady", true, "at " + (_location != null ? _location.name : "unknown location")
                + ", perimeter at " + Mathf.RoundToInt(_hubRadius) + " units");
        }

        public void Cleanup()
        {
            IsHideoutReady = false;
            PhysicalStationsReady = 0;
            InputGate.PointerOverChrome = false;
            _wasModalActive = false;
            _perimeterPromptCooldownUntil = 0f;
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
            _marked.Clear();

            foreach (var go in _spawned)
            {
                if (go != null)
                    UObject.Destroy(go);
            }
            _spawned.Clear();
            _occupied.Clear();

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
            if (!_coordinator.IsSessionCurrent(_sessionId) || _coordinator.Phase != SessionPhase.Hideout)
            {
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
        }

        // ---- perimeter -------------------------------------------------------------------

        /// <summary>Sizes the hub so the whole house and the whole yard lie inside the perimeter.</summary>
        private void ComputeHideoutBounds(Player player)
        {
            var playerPosition = player.transform.position;
            var anchor = _workbench != null ? _workbench.transform.position : playerPosition;
            bool preferred = _workbench != null ? IsUnderPreferredHideout(_workbench.transform)
                : _location != null && IsUnderPreferredHideout(_location.transform);

            var compound = new Bounds();
            int parts = 0;
            if (_location != null)
            {
                try
                {
                    // Grounds and doors may use any collider type, everything else counts by its box.
                    foreach (var ground in _location.GetComponentsInChildren<Ground>())
                        AddColliders(ground, anchor, playerPosition, ref compound, ref parts);
                    foreach (var door in _location.GetComponentsInChildren<Door>())
                        AddColliders(door, anchor, playerPosition, ref compound, ref parts);
                    foreach (var box in _location.GetComponentsInChildren<BoxCollider>())
                    {
                        if (box.enabled)
                            AddPart(box.bounds, anchor, playerPosition, ref compound, ref parts);
                    }
                    foreach (var renderer in _location.GetComponentsInChildren<Renderer>())
                    {
                        // Light cones, particles and wandering characters reach past the walls.
                        if (!renderer.enabled || renderer is ParticleSystemRenderer
                            || renderer.GetComponent<Light2D>() != null
                            || renderer.GetComponentInParent<Character>() != null)
                            continue;
                        AddPart(renderer.bounds, anchor, playerPosition, ref compound, ref parts);
                    }
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError(LogTag + "Measuring the compound failed: " + ex.Message);
                }
            }

            float radius = preferred ? PreferredMinimumRadius : FallbackMinimumRadius;
            if (parts > 0)
            {
                _hubCenter = compound.center;
                var extents = compound.extents;
                radius = Mathf.Max(radius, Mathf.Sqrt(extents.x * extents.x + extents.z * extents.z) + BoundsMargin);
            }
            else
            {
                _hubCenter = (anchor + playerPosition) * 0.5f;
            }
            _hubCenter.y = anchor.y;

            // Neither the bench nor a distant spawn may ever count as outside.
            radius = Mathf.Max(radius, FlatDistance(anchor, _hubCenter) + BoundsMargin);
            radius = Mathf.Max(radius, FlatDistance(playerPosition, _hubCenter) + BoundsMargin);
            _hubRadius = radius;
            _sanitizeRadius = Mathf.Max(MinimumSanitizeRadius, _hubRadius + 600f);

            _diagnostics?.LogInfo(LogTag + "Compound of " + parts + " parts, size " + compound.size
                + ", center " + _hubCenter + ", radius " + Mathf.RoundToInt(_hubRadius)
                + ", sanitized to " + Mathf.RoundToInt(_sanitizeRadius));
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
        /// Walking off the yard offers a deployment. The player is invulnerable here, so the
        /// surrounding world itself must stay out of reach.
        /// </summary>
        private void CheckHideoutPerimeter(float now)
        {
            bool modalActive = _inputGate.IsModalActive;
            if (_wasModalActive && !modalActive)
                _perimeterPromptCooldownUntil = Mathf.Max(_perimeterPromptCooldownUntil, now + 2.5f);
            _wasModalActive = modalActive;

            var player = Player.Instance;
            if (player == null || !player.alive)
                return;
            var position = player.transform.position;
            float distance = FlatDistance(position, _hubCenter);
            if (distance <= _hubRadius)
            {
                // Remembering ground the player stood on avoids returning them into a wall.
                if (distance <= _hubRadius * 0.94f)
                    _lastInsidePosition = position;
                return;
            }

            if (!modalActive && !Core.mainMenu && now >= _perimeterPromptCooldownUntil)
            {
                _perimeterPromptCooldownUntil = now + 3f;
                ReturnPlayer(player, FindReturnSpot(position));
                try
                {
                    _coordinator.HandleInteraction(InteractionKind.DeployMap, "perimeter_exit", _sessionId);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError(LogTag + "Perimeter deploy prompt failed: " + ex);
                }
            }
            else if (distance > _hubRadius + 150f)
            {
                ReturnPlayer(player, _lastInsidePosition);
            }
        }

        private Vector3 FindReturnSpot(Vector3 position)
        {
            var direction = position - _hubCenter;
            direction.y = 0f;
            var spot = _hubCenter + direction.normalized * (_hubRadius * 0.96f);
            spot.y = position.y;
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
                    || !IsInHub(character.transform))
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

        private void SetupStash(Player player)
        {
            var anchor = _workbench != null ? _workbench.transform.position : player.transform.position;
            var crate = FindExisting("lootcontainer_metalcrate_big", anchor, 450f);
            if (crate == null)
                crate = SpawnProp(CratePrefab, "DWX_StashTrunk", PickSpot(anchor, player, 90f));
            Mark(crate, InteractionKind.StashTrunk, "stash_trunk", "OPEN STASH", 45f);
        }

        private void SetupMerchantWolfman(Player player)
        {
            var anchor = _workbench != null ? _workbench.transform.position : player.transform.position;
            GameObject wolfman = null;
            try
            {
                var spot = PickMerchantSpot(anchor, player);
                var facing = player.transform.position - spot;
                if (facing.x * facing.x + facing.z * facing.z < 1f)
                    facing = anchor - spot;
                float rotY = Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg;

                wolfman = SpawnWolfman(spot, rotY);
                Mark(wolfman, InteractionKind.QuartermasterHatch, "merchant_wolfman", "TRADE WITH WOLFMAN", 45f);
                Check("merchant_wolfman", true, wolfman.name + " at " + spot);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + "Wolfman merchant failed, using the radio: " + ex);
                Check("merchant_wolfman", false, ex.Message);
                if (wolfman != null)
                {
                    _spawned.Remove(wolfman);
                    wolfman.SetActive(false);
                    UObject.Destroy(wolfman);
                }
                SetupMerchantRadio(anchor, player);
                return;
            }

            // Beside him rather than on him, so the flame frames the sprite instead of bleaching it.
            var side = wolfman.transform.right;
            side.y = 0f;
            Guard("merchant lamp", () => SpawnLamp(wolfman.transform.position + side.normalized * 60f, WarmLamp));
        }

        private void SetupMerchantRadio(Vector3 anchor, Player player)
        {
            var radio = FindExisting("radio", anchor, 700f);
            if (radio == null)
                radio = SpawnProp(RadioPrefab, "DWX_QuartermasterRadio", PickSpot(anchor, player, 110f));
            Mark(radio, InteractionKind.QuartermasterHatch, "quartermaster_hatch", "RAISE THE QUARTERMASTER", 45f);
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
            return FlatDistance(spot, _hubCenter) <= _hubRadius * 0.94f && !IsOccupied(spot) && IsStandable(spot);
        }

        private GameObject SpawnWolfman(Vector3 position, float rotY)
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + WolfmanPrefab);
            if (prefab == null)
                throw new InvalidOperationException("missing prefab " + WolfmanPrefab);

            // Core.AddPrefab would wake him before he is configured, and NPC.OnEnable removes him
            // when the campaign flags call the Wolfman dead. Below an inactive parent he sleeps.
            GameObject go = null;
            var nursery = new GameObject("DWX_Nursery");
            nursery.SetActive(false);
            try
            {
                // 90 degrees on X lays the sprite flat, exactly as Location.spawnWolf does.
                go = UObject.Instantiate(prefab, position, Quaternion.Euler(90f, rotY, 0f), nursery.transform);
                go.name = WolfmanName;
                if (go.GetComponent<NPC>() == null || go.GetComponent<Character>() == null)
                    throw new InvalidOperationException(WolfmanPrefab + " carries no NPC or Character");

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
                    // His own identity keeps him apart from the campaign Wolfman's dead or hostile state.
                    npc.name = WolfmanName;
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

        private void SetupDeployMap(Player player)
        {
            var door = FindExitDoor(player.transform.position);
            var anchor = door != null ? door.transform.position : player.transform.position;
            var spot = PickSpot(anchor, player, 70f);

            var map = new GameObject("DWX_DeployMap");
            map.transform.position = new Vector3(spot.x, player.transform.position.y + 1f, spot.z);
            // The world lies in the XZ plane and the camera looks straight down.
            map.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            _spawned.Add(map);

            var renderer = map.AddComponent<SpriteRenderer>();
            renderer.sprite = SovietUiStyle.MapSprite;
            float width = renderer.sprite.bounds.size.x;
            map.transform.localScale = Vector3.one * (52f / Mathf.Max(0.01f, width));

            Mark(map, InteractionKind.DeployMap, "deploy_map", "STUDY SECTOR MAP", 42f);
            SpawnLamp(map.transform.position, CrimsonLamp);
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

        private void SpawnLamp(Vector3 position, Color color)
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + LampPrefab);
            if (prefab == null)
            {
                _diagnostics?.LogWarning(LogTag + "Missing lamp prefab " + LampPrefab);
                return;
            }
            var lamp = UObject.Instantiate(prefab, position, prefab.transform.rotation);
            lamp.name = "DWX_StationLamp";
            foreach (var light in lamp.GetComponentsInChildren<Light2D>(true))
                light.LightColor = new Color(color.r, color.g, color.b, light.LightColor.a);
            _spawned.Add(lamp);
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
                // The map is placed up to 290 units from the door and has to stay inside the hub.
                if (!IsInHub(door.transform) || FlatDistance(door.transform.position, _hubCenter) > _hubRadius - 300f)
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
