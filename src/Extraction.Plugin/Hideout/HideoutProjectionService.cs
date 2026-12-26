using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// Shows the campaign's hideout in the native scene: generator, oven, purchased upgrades and the visiting
    /// merchant's camp. The scene is only a picture of the profile. Nothing is ever read back from it.
    /// </summary>
    public sealed class HideoutProjectionService : IHideoutProjectionService
    {
        private const string LogTag = "[Projection] ";
        private const string NamePrefix = "DWX_";
        private const string MerchantNamePrefix = "DWX_Merchant_";

        private const string CratePrefab = "Loot_Containers/_Locations/LootContainer_MetalCrate_big_2A";
        private const string SmallCratePrefab = "Loot_Containers/_Locations/LootContainer_MetalCrate_big_1A";
        private const string RadioDeskPrefab = "Furnitures/Cottage/tableradio";
        private const string TablePrefab = "Furnitures/Cottage/table_metal_01";
        private const string MedBagPrefab = "Objects/medical_bag";
        private const string SafePrefab = "Furnitures/safe_dream_tutorial";
        private const string SafeSpritePrefab = "Objects/safeFloor_01";
        private const string LampPrefab = "Furnitures/Lamps/lamp_old_yellow_01";
        private const string CandlePrefab = "Furnitures/Lamps/candle_02";
        private const string CandlesPrefab = "Furnitures/Lamps/candles_02";
        private const string FlamePrefab = "FX/candle_light";
        private const string WaymarkerPrefab = "Objects/standingTorch_medium_01_noFire";
        private const string CampfirePrefab = "Objects/camp_fire_02_unselectable";
        private const string LogPrefab = "Objects/woodlogs/log_big_cut_01";
        private const string TentPrefab = "Objects/tent_01";
        private const string RocketPrefab = "Objects/Piotrek_rocket_disaster_01";
        private const string MilitaryTentPrefab = "Objects/tent_military_01";

        // Darkwood sorts its flat sprites by height: furniture lies below characters, camp gear on the ground.
        private const float GroundY = -11f;
        private const float FurnitureY = 6f;
        private const float OnTopY = 10f;

        private const float LayoutTolerance = 150f;
        private const float FallbackFixtureRange = 1200f;
        private const float PlayerClearance = 45f;

        // Coordinates of the standalone med_hideout_04 scene, chosen to keep its doors and walkways free.
        private static readonly Vector2 StandaloneWorkbench = new Vector2(-452f, 550f);
        private static readonly Vector2 StandaloneMerchantCamp = new Vector2(360f, 820f);
        private static readonly Vector2[] StandaloneWaymarkers =
        {
            new Vector2(-1180f, -915f), new Vector2(1180f, -915f), new Vector2(-1180f, 1445f), new Vector2(1180f, 1445f)
        };

        // Purely visual components that a decoration may keep, besides the tk2d ones.
        private static readonly HashSet<string> VisualScripts = new HashSet<string> { "Light2D", "AnimateColor", "SpriteRandomizer" };
        private static readonly HashSet<string> LampScripts = new HashSet<string> { "Item", "ItemLight", "ItemSounds" };

        private enum Family { SmugglerStash, FieldRadio, MedStation, SecureLockbox, Workbench, PackRig }

        private sealed class FamilyState
        {
            public int Level;
            public Vector2 Base;
            public readonly List<GameObject> Props = new List<GameObject>();
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly Dictionary<Family, FamilyState> _families = new Dictionary<Family, FamilyState>();
        private readonly Dictionary<Family, Vector2> _spots = new Dictionary<Family, Vector2>();
        private readonly List<GameObject> _fixtures = new List<GameObject>();
        private readonly List<GameObject> _camp = new List<GameObject>();
        private readonly List<ExtractionInteractable> _nativeMarkers = new List<ExtractionInteractable>();
        private readonly List<Collider> _disabledColliders = new List<Collider>();
        private readonly List<Item> _lamps = new List<Item>();

        private bool _initialized;
        private string _sessionId = string.Empty;
        private Vector3 _anchor;
        private Generator _generator;
        private string _campMerchantId = string.Empty;

        public HideoutProjectionService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public bool IsStandaloneLayout { get; private set; }
        public bool IsGeneratorFixtureBound { get; private set; }
        public bool IsOvenFixtureBound { get; private set; }

        public int ActiveUpgradePropCount
        {
            get { return _families.Values.Sum(family => family.Props.Count(prop => prop != null)); }
        }

        public void InitializeForHideout(long sessionGenerationId, bool isStandaloneHideout, float anchorX, float anchorY, float anchorZ)
        {
            Cleanup();
            _sessionId = sessionGenerationId.ToString(CultureInfo.InvariantCulture);
            _anchor = new Vector3(anchorX, anchorY, anchorZ);
            IsStandaloneLayout = isStandaloneHideout && Vector2.Distance(Flat(_anchor), StandaloneWorkbench) <= LayoutTolerance;
            if (isStandaloneHideout && !IsStandaloneLayout)
                _diagnostics?.LogWarning(LogTag + "Hideout is not at its usual place (" + _anchor + "), arranging props around the workbench");
            _initialized = true;

            Guard("saws", NeutralizeSaws);
            Guard("generator", BindGenerator);
            Guard("oven", BindOven);
            if (IsStandaloneLayout)
            {
                for (int i = 0; i < StandaloneWaymarkers.Length; i++)
                {
                    var spot = StandaloneWaymarkers[i];
                    Guard("waymarker", () => SpawnDecoration(_fixtures, WaymarkerPrefab, "Waymarker", spot, GroundY, 0f));
                }
            }

            Check("GeneratorFixture", IsGeneratorFixtureBound, IsGeneratorFixtureBound ? _generator.name : "no generator found");
            Check("OvenFixture", IsOvenFixtureBound, IsOvenFixtureBound ? "bound" : "no oven found");
        }

        public void RefreshAll(CampaignProfile profile)
        {
            if (!_initialized || profile == null)
                return;
            var upgrades = profile.Upgrades ?? new HideoutUpgradeState();
            RefreshFamily(Family.SmugglerStash, upgrades.SmugglerStashLevel, 1, BuildSmugglerStash);
            RefreshFamily(Family.FieldRadio, upgrades.FieldRadioLevel, 1, BuildFieldRadio);
            RefreshFamily(Family.MedStation, upgrades.MedStationLevel, 1, BuildMedStation);
            RefreshFamily(Family.SecureLockbox, upgrades.SecureCaseLevel, 1, BuildSecureLockbox);
            // Every campaign starts with a level 1 bench.
            RefreshFamily(Family.Workbench, upgrades.WorkbenchLevel, 2, BuildWorkbenchLamps);
            RefreshFamily(Family.PackRig, upgrades.PackRigLevel, 1, BuildPackRig);
            RefreshGeneratorVisuals(profile);
        }

        public void RefreshGeneratorVisuals(CampaignProfile profile)
        {
            if (!_initialized || profile == null)
                return;

            var service = PluginServices.GeneratorFuel;
            int fuel = service != null ? service.GetCurrentFuelUnits(profile) : profile.Hideout?.GeneratorFuelUnits ?? 0;
            int capacity = service != null ? service.GetMaxFuelCapacity(profile) : HideoutState.BaseGeneratorCapacity;
            bool powered = fuel > 0 && (service != null ? service.IsGeneratorOn(profile) : profile.Hideout?.GeneratorOn ?? false);

            if (_generator != null)
                Guard("generator state", () => ShowGenerator(fuel, capacity, powered));
            Guard("workbench lamps", () => ShowLamps(powered));
        }

        public void RefreshMerchantCamp(string merchantId)
        {
            if (!_initialized)
                return;
            merchantId = (merchantId ?? string.Empty).Trim().ToLowerInvariant();
            if (merchantId == _campMerchantId && _camp.Count > 0 && _camp.All(prop => prop != null))
                return;

            Remove(_camp);
            _campMerchantId = merchantId;
            if (merchantId.Length == 0)
                return;

            if (!IsStandaloneLayout)
                return;

            // Keep oversized outdoor camp gear in the front yard, never indoors between the oven and merchant.
            var center = StandaloneMerchantCamp;

            switch (merchantId)
            {
                case "wolfman":
                    CampProp(CampfirePrefab, "Campfire", center + new Vector2(-85f, 20f), 110f);
                    CampFlame(center + new Vector2(-85f, 20f));
                    CampProp(LogPrefab, "Log", center + new Vector2(85f, -20f), 100f);
                    break;
                case "trader":
                    CampProp(TentPrefab, "Tent", center + new Vector2(-85f, 20f), 150f);
                    CampProp(SmallCratePrefab, "Crate", center + new Vector2(85f, -20f), 80f);
                    break;
                case "piotrek":
                    CampProp(RocketPrefab, "Rocket", center + new Vector2(-85f, 20f), 170f);
                    CampProp(CandlesPrefab, "Candles", center + new Vector2(85f, -20f), 60f);
                    break;
                case "the_three":
                case "doctor":
                    CampProp(MilitaryTentPrefab, "MilitaryTent", center + new Vector2(-85f, 20f), 160f);
                    CampProp(MedBagPrefab, "MedBag", center + new Vector2(85f, -20f), 60f);
                    break;
                default:
                    _diagnostics?.LogInfo(LogTag + "No camp design for merchant '" + merchantId + "'");
                    break;
            }
        }

        public void Cleanup()
        {
            _initialized = false;
            foreach (var family in _families.Values)
                Remove(family.Props);
            _families.Clear();
            _spots.Clear();
            Remove(_camp);
            Remove(_fixtures);
            _campMerchantId = string.Empty;
            _lamps.Clear();

            foreach (var marker in _nativeMarkers)
            {
                // At once: a new binding in the same frame must not pick up a marker that is about to vanish.
                if (marker != null)
                    UObject.DestroyImmediate(marker);
            }
            _nativeMarkers.Clear();
            foreach (var collider in _disabledColliders)
            {
                if (collider != null)
                    collider.enabled = true;
            }
            _disabledColliders.Clear();

            _generator = null;
            IsStandaloneLayout = false;
            IsGeneratorFixtureBound = false;
            IsOvenFixtureBound = false;
        }

        // ---- native fixtures -------------------------------------------------------------

        private void BindGenerator()
        {
            var generator = FindFixture<Generator>("Generator_02", candidate => !candidate.isSaw && candidate.GetComponent<Saw>() == null);
            if (generator == null)
                return;
            BindNative(generator.gameObject, InteractionKind.HideoutGenerator, "hideout_generator", "GENERATOR");
            if (generator.powerItems == null)
                generator.powerItems = new List<Item>();
            _generator = generator;
            IsGeneratorFixtureBound = true;

            // Never leave the fuel of the native scene on display, not even until the first full refresh.
            var profile = PluginServices.CampaignStore?.Current;
            if (profile != null)
                RefreshGeneratorVisuals(profile);
            else
                ShowGenerator(0, HideoutState.BaseGeneratorCapacity, false);
        }

        private void BindOven()
        {
            var oven = FindFixture<ExperienceMachine>("exp_machine_oven_01", candidate => true);
            if (oven == null)
                return;
            BindNative(oven.gameObject, InteractionKind.HideoutOven, "hideout_oven", "ESSENCE OVEN");
            IsOvenFixtureBound = true;
        }

        private void BindNative(GameObject go, InteractionKind kind, string targetId, string prompt)
        {
            var marker = ExtractionInteractable.EnsureSelectableProxy(go, kind, targetId, _sessionId, prompt, 45f);
            if (marker == null)
                throw new InvalidOperationException("could not mark " + go.name);
            _nativeMarkers.Add(marker);
        }

        /// <summary>The nearest fixture, preferring active ones and the named model.</summary>
        private T FindFixture<T>(string preferredName, Func<T, bool> accepts) where T : Component
        {
            T best = null;
            float bestScore = float.MaxValue;
            foreach (var candidate in SceneObjects<T>())
            {
                float distance = Vector2.Distance(Flat(candidate.transform.position), Flat(_anchor));
                if (!accepts(candidate) || (!IsStandaloneLayout && distance > FallbackFixtureRange))
                    continue;
                float score = distance;
                if (!candidate.gameObject.name.StartsWith(preferredName, StringComparison.OrdinalIgnoreCase))
                    score += 10000f;
                if (!candidate.gameObject.activeInHierarchy)
                    score += 100000f;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }
            return best;
        }

        /// <summary>Includes objects that the game has switched off, for example because they are far away.</summary>
        private static IEnumerable<T> SceneObjects<T>() where T : Component
        {
            return Resources.FindObjectsOfTypeAll<T>().Where(found => found != null && found.gameObject.scene.IsValid());
        }

        /// <summary>The saw would turn gasoline and logs into free wood. It stays as solid scenery.</summary>
        private void NeutralizeSaws()
        {
            var saws = new HashSet<GameObject>(SceneObjects<Saw>().Select(saw => saw.gameObject));
            saws.UnionWith(SceneObjects<Generator>().Where(generator => generator.isSaw).Select(generator => generator.gameObject));
            foreach (var saw in saws)
            {
                var go = saw;
                Guard("saw " + go.name, () => NeutralizeSaw(go));
            }
        }

        private void NeutralizeSaw(GameObject go)
        {
            foreach (var saw in go.GetComponents<Saw>())
                saw.fuel = 0f;
            var generator = go.GetComponent<Generator>();
            if (generator != null)
                generator.fuel = 0f;
            var item = go.GetComponent<Item>();
            if (item != null)
            {
                if (item.isOn)
                    item.turnOff();
                item.isSelectable = false;
                item.switchable = false;
            }
            if (generator != null && generator.isOn)
                generator.turnOff();

            var selectable = go.GetComponent<Selectable>();
            if (selectable != null)
                selectable.enabled = false;
            foreach (var marker in go.GetComponents<ExtractionInteractable>())
                marker.enabled = false;

            // The cursor only looks for a collider with a Selectable, enabled or not. A plain copy keeps the saw solid.
            foreach (var collider in go.GetComponents<Collider>())
            {
                if (!collider.enabled)
                    continue;
                var box = collider as BoxCollider;
                if (box != null && !box.isTrigger && go.activeInHierarchy)
                {
                    var blocker = new GameObject(NamePrefix + "SawBlocker") { layer = go.layer };
                    _fixtures.Add(blocker);
                    blocker.transform.position = go.transform.position;
                    blocker.transform.rotation = go.transform.rotation;
                    blocker.transform.localScale = go.transform.lossyScale;
                    var copy = blocker.AddComponent<BoxCollider>();
                    copy.center = box.center;
                    copy.size = box.size;
                }
                collider.enabled = false;
                _disabledColliders.Add(collider);
            }
        }

        // ---- generator -------------------------------------------------------------------

        private void ShowGenerator(int fuel, int capacity, bool powered)
        {
            _generator.maxFuel = capacity;
            _generator.fuel = fuel;

            // Location rebuilds this list from its own children, which drops our lamps.
            _generator.powerItems.RemoveAll(item => item == null);
            foreach (var lamp in _lamps)
            {
                if (lamp != null && !_generator.powerItems.Contains(lamp))
                    _generator.powerItems.Add(lamp);
            }

            var body = _generator.GetComponent<Item>();
            if (powered && fuel > 0)
            {
                // Turning on again would restart the engine sound.
                if (body != null && !(body.isOn && _generator.isOn))
                    body.turnOn();
                if (!_generator.isOn)
                    _generator.turnOn();
                if (_generator.lowPower)
                    _generator.setLowPower(false);
            }
            else
            {
                if (body != null && body.isOn)
                    body.turnOff();
                if (_generator.isOn)
                    _generator.turnOff();
            }

            foreach (var item in _generator.powerItems)
            {
                if (item.hasPower == powered)
                    continue;
                if (powered)
                    item.restorePower();
                else
                    item.cutPower();
            }
        }

        private void ShowLamps(bool powered)
        {
            _lamps.RemoveAll(lamp => lamp == null);
            foreach (var lamp in _lamps)
            {
                if (powered)
                {
                    lamp.hasPower = true;
                    if (!lamp.isOn)
                        lamp.turnOn();
                    lamp.restorePower();
                }
                else
                {
                    if (lamp.isOn)
                        lamp.turnOff();
                    lamp.cutPower();
                }
            }
        }

        // ---- upgrades --------------------------------------------------------------------

        private void RefreshFamily(Family family, int level, int firstVisibleLevel, Action<FamilyState> build)
        {
            FamilyState state;
            if (!_families.TryGetValue(family, out state))
                _families[family] = state = new FamilyState();
            if (state.Level == level && state.Props.All(prop => prop != null))
                return;

            Remove(state.Props);
            state.Level = level;
            if (level < firstVisibleLevel)
                return;
            try
            {
                state.Base = SpotFor(family);
                build(state);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning(LogTag + family + " failed: " + ex.Message);
                Remove(state.Props);
                state.Level = -1;
            }
        }

        private void BuildSmugglerStash(FamilyState state)
        {
            var primary = SpawnFurniture(state.Props, CratePrefab, "SmugglerCrate1", state.Base, FurnitureY, 0f);
            MarkStation(primary, InteractionKind.StashTrunk, "stash_trunk", "OPEN STASH");
            if (state.Level >= 2)
            {
                SpawnDecoration(state.Props, CandlePrefab, "SmugglerCandle", state.Base + new Vector2(18f, 18f), OnTopY, 0f);
                var secondary = SpawnFurniture(state.Props, SmallCratePrefab, "SmugglerCrate2", state.Base + new Vector2(0f, -114f), FurnitureY, 0f);
                MarkStation(secondary, InteractionKind.StashTrunk, "stash_trunk", "OPEN STASH");
            }
            if (state.Level >= 3)
                SpawnDecoration(state.Props, CandlesPrefab, "SmugglerCandles", state.Base + new Vector2(-28f, -114f), OnTopY, 0f);
        }

        private void BuildFieldRadio(FamilyState state)
        {
            var desk = SpawnFurniture(state.Props, RadioDeskPrefab, "FieldRadio", state.Base, FurnitureY, 0f);
            MarkStation(desk, InteractionKind.HideoutFieldRadio, "hideout_field_radio", "FIELD RADIO");
            if (state.Level >= 2)
                SpawnDecoration(state.Props, CandlePrefab, "FieldRadioCandle", state.Base + new Vector2(45f, 10f), OnTopY, 0f);
            if (state.Level >= 3)
                SpawnDecoration(state.Props, MedBagPrefab, "FieldRadioKit", state.Base + new Vector2(-48f, -5f), OnTopY, 40f);
        }

        private void BuildMedStation(FamilyState state)
        {
            var table = SpawnFurniture(state.Props, TablePrefab, "MedStation", state.Base, FurnitureY, 0f);
            MarkStation(table, InteractionKind.HideoutMedStation, "hideout_med_station", "MED STATION");
            SpawnDecoration(state.Props, MedBagPrefab, "MedBag1", state.Base + new Vector2(-35f, 0f), OnTopY, 0f);
            if (state.Level >= 2)
                SpawnDecoration(state.Props, CandlePrefab, "MedCandle", state.Base + new Vector2(5f, 15f), OnTopY, 0f);
            if (state.Level >= 3)
                SpawnDecoration(state.Props, MedBagPrefab, "MedBag2", state.Base + new Vector2(42f, -3f), OnTopY, 0f);
        }

        private void BuildSecureLockbox(FamilyState state)
        {
            // The native safe has a body but no picture, the floor safe a picture but no use for its body.
            var safe = SpawnFurniture(state.Props, SafePrefab, "SecureLockbox", state.Base, FurnitureY, 0f);
            SpawnDecoration(state.Props, SafeSpritePrefab, "SecureLockboxDoor", state.Base, FurnitureY, 0f);
            MarkStation(safe, InteractionKind.HideoutSecureBox, "hideout_secure_box", "SECURE LOCKBOX");
            if (state.Level >= 2)
                SpawnDecoration(state.Props, CandlePrefab, "SecureLockboxCandle", state.Base + new Vector2(30f, 20f), OnTopY, 0f);
        }

        private void BuildWorkbenchLamps(FamilyState state)
        {
            SpawnLamp(state.Props, "WorkbenchLamp1", state.Base + new Vector2(-48f, 20f));
            if (state.Level >= 3)
                SpawnLamp(state.Props, "WorkbenchLamp2", state.Base + new Vector2(37f, 20f));
        }

        private void BuildPackRig(FamilyState state)
        {
            var first = SpawnFurniture(state.Props, SmallCratePrefab, "PackRigCrate1", state.Base, FurnitureY, 0f);
            MarkStation(first, InteractionKind.StashTrunk, "stash_trunk", "OPEN STASH");
            if (state.Level >= 2)
                SpawnDecoration(state.Props, CandlePrefab, "PackRigCandle", state.Base, OnTopY, 0f);
            if (state.Level >= 3)
            {
                var second = SpawnFurniture(state.Props, SmallCratePrefab, "PackRigCrate2", state.Base + new Vector2(0f, 110f), FurnitureY, 0f);
                MarkStation(second, InteractionKind.StashTrunk, "stash_trunk", "OPEN STASH");
            }
        }

        /// <summary>Kept per family, so that buying a level never moves a station.</summary>
        private Vector2 SpotFor(Family family)
        {
            Vector2 spot;
            if (_spots.TryGetValue(family, out spot))
                return spot;
            if (family == Family.Workbench)
                spot = Flat(_anchor);
            else if (!IsStandaloneLayout)
                spot = FindFreeSpot();
            else
            {
                switch (family)
                {
                    case Family.SmugglerStash: spot = new Vector2(-180f, 556f); break;
                    case Family.FieldRadio: spot = new Vector2(40f, 398f); break;
                    case Family.MedStation: spot = new Vector2(330f, 305f); break;
                    case Family.SecureLockbox: spot = new Vector2(-270f, 520f); break;
                    default: spot = new Vector2(530f, 392f); break;
                }
            }
            _spots[family] = spot;
            return spot;
        }

        /// <summary>Clear floor near the workbench, apart from every station and every other upgrade.</summary>
        private Vector2 FindFreeSpot()
        {
            const int angles = 16;
            int mask = SolidMask();
            var center = Flat(_anchor);
            var taken = _spots.Values.Concat(UObject.FindObjectsOfType<ExtractionInteractable>()
                .Select(marker => Flat(marker.transform.position))).ToList();
            var player = Player.Instance;
            if (player != null)
                taken.Add(Flat(player.transform.position));

            foreach (float clearance in new[] { 55f, 30f })
            {
                for (float radius = 130f; radius <= 490f; radius += 45f)
                {
                    for (int i = 0; i < angles; i++)
                    {
                        float angle = i * Mathf.PI * 2f / angles;
                        var spot = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                        if (taken.Any(other => Vector2.Distance(other, spot) < 120f))
                            continue;
                        if (!Physics.CheckSphere(new Vector3(spot.x, _anchor.y, spot.y), clearance, mask, QueryTriggerInteraction.Ignore))
                            return spot;
                    }
                }
            }
            throw new InvalidOperationException("no free floor near the workbench");
        }

        private static int SolidMask()
        {
            int mask = (1 << 0) | (1 << 15);
            foreach (var name in new[] { "Furniture", "Blockade", "Water" })
            {
                int layer = LayerMask.NameToLayer(name);
                if (layer >= 0)
                    mask |= 1 << layer;
            }
            return mask;
        }

        private void MarkStation(GameObject go, InteractionKind kind, string targetId, string prompt)
        {
            if (go != null)
                ExtractionInteractable.EnsureSelectableProxy(go, kind, targetId, _sessionId, prompt, 50f);
        }

        // ---- merchant camp ---------------------------------------------------------------

        private void CampProp(string prefabPath, string name, Vector2 spot, float size)
        {
            Guard("camp " + name, () => SpawnDecoration(_camp, prefabPath, "Camp" + name, spot, GroundY, 0f, size));
        }

        private void CampFlame(Vector2 spot)
        {
            Guard("camp flame", () =>
            {
                var flame = SpawnDecoration(_camp, FlamePrefab, "CampFlame", spot, GroundY + 1f, 0f);
                // Candle art, on a campfire.
                if (flame != null)
                    flame.transform.localScale *= 2.5f;
            });
        }

        // ---- spawning --------------------------------------------------------------------

        /// <summary>A picture without a body. With a size, larger art is scaled down to fit and centered.</summary>
        private GameObject SpawnDecoration(List<GameObject> owner, string prefabPath, string name, Vector2 spot, float y, float yaw, float size = 0f)
        {
            var go = Spawn(owner, prefabPath, name, spot, y, yaw, false, null);
            if (go != null && size > 0f)
                FitInto(go, spot, size);
            return go;
        }

        /// <summary>Solid in the known layout. Elsewhere it could block a way, so there it is only a picture.</summary>
        private GameObject SpawnFurniture(List<GameObject> owner, string prefabPath, string name, Vector2 spot, float y, float yaw)
        {
            return Spawn(owner, prefabPath, name, spot, y, yaw, true, null);
        }

        private void SpawnLamp(List<GameObject> owner, string name, Vector2 spot)
        {
            var go = Spawn(owner, LampPrefab, name, spot, OnTopY, 0f, false, LampScripts);
            var lamp = go != null ? go.GetComponent<Item>() : null;
            if (lamp == null)
                return;
            _lamps.Add(lamp);
            if (_generator != null && !_generator.powerItems.Contains(lamp))
                _generator.powerItems.Add(lamp);
        }

        private GameObject Spawn(List<GameObject> owner, string prefabPath, string name, Vector2 spot, float y, float yaw,
            bool furniture, HashSet<string> extraScripts)
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + prefabPath);
            if (prefab == null)
            {
                _diagnostics?.LogWarning(LogTag + "Missing prefab " + prefabPath + ", leaving out " + name);
                return null;
            }

            GameObject go = null;
            // Below an inactive parent nothing wakes up, so stripped scripts never run at all.
            var nursery = new GameObject(NamePrefix + "Nursery");
            nursery.SetActive(false);
            try
            {
                go = UObject.Instantiate(prefab, new Vector3(spot.x, y, spot.y),
                    Quaternion.Euler(0f, yaw, 0f) * prefab.transform.rotation, nursery.transform);
                go.name = NamePrefix + name;
                StripInteractiveComponents(go, extraScripts);
                foreach (var collider in go.GetComponentsInChildren<Collider>(true))
                {
                    if (!furniture || collider.gameObject != go)
                        UObject.DestroyImmediate(collider);
                    else
                        collider.isTrigger = !IsStandaloneLayout || IsPlayerNear(spot);
                }

                var lamp = extraScripts != null ? go.GetComponent<Item>() : null;
                if (lamp != null)
                {
                    lamp.isOn = false;
                    lamp.hasPower = false;
                    lamp.destructible = false;
                    lamp.draggable = false;
                }

                go.transform.SetParent(null, true);
                go.SetActive(true);
            }
            catch
            {
                if (go != null)
                    UObject.DestroyImmediate(go);
                throw;
            }
            finally
            {
                UObject.Destroy(nursery);
            }

            // Sprites may build a collider of their own when they wake up.
            foreach (var collider in go.GetComponentsInChildren<Collider>(true))
            {
                if (!furniture || collider.gameObject != go)
                    collider.enabled = false;
            }
            owner.Add(go);
            return go;
        }

        /// <summary>
        /// Leaves only what draws the prop: no free loot, no vanilla lines or events, nothing to save. Works from a list
        /// of what may stay, so an unknown script can never slip through.
        /// </summary>
        private static void StripInteractiveComponents(GameObject go, HashSet<string> extraScripts = null)
        {
            // Unity refuses to remove a component that another one requires, hence the repeated passes.
            for (int pass = 0; pass < 4; pass++)
            {
                var unwanted = go.GetComponentsInChildren<Component>(true)
                    .Where(component => component != null && !IsVisual(component, extraScripts)).ToList();
                if (unwanted.Count == 0)
                    return;
                for (int i = unwanted.Count - 1; i >= 0; i--)
                {
                    if (unwanted[i] != null)
                        UObject.DestroyImmediate(unwanted[i]);
                }
            }

            var left = go.GetComponentsInChildren<Component>(true)
                .FirstOrDefault(component => component != null && !IsVisual(component, extraScripts));
            if (left != null)
                throw new InvalidOperationException(go.name + " keeps an unwanted " + left.GetType().Name);
        }

        private static bool IsVisual(Component component, HashSet<string> extraScripts)
        {
            if (component is Transform || component is Collider || component is MeshFilter)
                return true;
            if (component is Renderer)
                return !(component is ParticleSystemRenderer);
            if (!(component is MonoBehaviour))
                return false;
            string type = component.GetType().Name;
            return type.StartsWith("tk2d", StringComparison.Ordinal) || VisualScripts.Contains(type)
                || (extraScripts != null && extraScripts.Contains(type));
        }

        /// <summary>A solid prop appearing on top of the player would trap or fling them.</summary>
        private static bool IsPlayerNear(Vector2 spot)
        {
            var player = Player.Instance;
            return player != null && Vector2.Distance(Flat(player.transform.position), spot) < 70f + PlayerClearance;
        }

        private static void FitInto(GameObject go, Vector2 spot, float size)
        {
            Bounds bounds;
            if (!TryMeasure(go, out bounds))
                return;
            float largest = Mathf.Max(bounds.size.x, bounds.size.z);
            if (largest > size)
                go.transform.localScale *= size / largest;
            // Large native art is often drawn far away from its pivot.
            if (TryMeasure(go, out bounds))
                go.transform.position += new Vector3(spot.x - bounds.center.x, 0f, spot.y - bounds.center.z);
        }

        private static bool TryMeasure(GameObject go, out Bounds bounds)
        {
            bounds = new Bounds();
            bool found = false;
            foreach (var sprite in go.GetComponentsInChildren<tk2dBaseSprite>())
            {
                var renderer = sprite.GetComponent<Renderer>();
                if (renderer == null || !renderer.enabled || renderer.bounds.size.x < 0.01f
                    || sprite.GetComponentInParent<Light2D>() != null)
                    continue;
                if (found)
                    bounds.Encapsulate(renderer.bounds);
                else
                    bounds = renderer.bounds;
                found = true;
            }
            return found;
        }

        private void Remove(List<GameObject> props)
        {
            foreach (var prop in props)
            {
                if (prop == null)
                    continue;
                var go = prop;
                Guard("removing " + go.name, () =>
                {
                    var player = Player.Instance;
                    if (player != null && player.selectedObject != null && player.selectedObject.IsChildOf(go.transform))
                        player.deselectObject(true);
                    var lamp = go.GetComponent<Item>();
                    if (lamp != null && _lamps.Remove(lamp) && _generator != null)
                        _generator.powerItems.Remove(lamp);
                });
                go.SetActive(false);
                UObject.Destroy(go);
            }
            props.Clear();
        }

        // ---- helpers ---------------------------------------------------------------------

        private static Vector2 Flat(Vector3 position)
        {
            return new Vector2(position.x, position.z);
        }

        private void Guard(string stage, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + stage + " failed: " + ex);
                _diagnostics?.RecordCheck("HideoutProjection", stage, false, ex.Message);
            }
        }

        private void Check(string name, bool passed, string detail)
        {
            _diagnostics?.RecordCheck("HideoutProjection", name, passed, detail);
        }
    }
}
