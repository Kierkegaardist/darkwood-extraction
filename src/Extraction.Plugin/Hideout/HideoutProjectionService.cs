using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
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

        private const string SmallCratePrefab = "Loot_Containers/_Locations/LootContainer_MetalCrate_big_1A";
        private const string MedBagPrefab = "Objects/medical_bag";
        private const string CandlesPrefab = "Furnitures/Lamps/candles_02";
        private const string FlamePrefab = "FX/candle_light";
        private const string CampfirePrefab = "Objects/camp_fire_02_unselectable";
        private const string LogPrefab = "Objects/woodlogs/log_big_cut_01";
        private const string TentPrefab = "Objects/tent_01";
        private const string RocketPrefab = "Objects/Piotrek_rocket_disaster_01";
        private const string MilitaryTentPrefab = "Objects/tent_military_01";

        // Darkwood sorts its flat sprites by height. Upgrade props take theirs from HideoutVisualPolicy.
        private const float GroundY = -11f;
        // The painted floor of the house is at -80, native floor decals start at -70.
        private const float RestoredFloorY = -79f;

        private const float LayoutTolerance = 150f;
        private const float FallbackFixtureRange = 1200f;
        private const float PlayerClearance = 45f;

        // Coordinates of the standalone med_hideout_04 scene, chosen to keep its doors and walkways free.
        private static readonly Vector2 StandaloneWorkbench = new Vector2(-452f, 550f);
        private static readonly Vector2 StandaloneMerchantCamp = new Vector2(360f, 820f);

        // Purely visual components that a decoration may keep, besides the tk2d ones.
        private static readonly HashSet<string> VisualScripts = new HashSet<string> { "Light2D", "AnimateColor", "SpriteRandomizer" };

        private enum Family { SmugglerStash, FieldRadio, MedStation, SecureLockbox, Workbench, PackRig }

        private sealed class FamilyState
        {
            public int Level;
            public readonly List<GameObject> Props = new List<GameObject>();
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly Dictionary<Family, FamilyState> _families = new Dictionary<Family, FamilyState>();
        private readonly Dictionary<Family, Vector2> _spots = new Dictionary<Family, Vector2>();
        private readonly Dictionary<Family, Vector2> _shifts = new Dictionary<Family, Vector2>();
        private readonly List<GameObject> _fixtures = new List<GameObject>();
        private readonly List<GameObject> _camp = new List<GameObject>();
        private readonly List<ExtractionInteractable> _nativeMarkers = new List<ExtractionInteractable>();
        private readonly HashSet<string> _restoredRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
        public bool IsSawFixtureBound { get; private set; }

        public int ActiveUpgradePropCount
        {
            get { return _families.Values.Sum(family => family.Props.Count(prop => prop != null)); }
        }

        public void InitializeForHideout(long sessionGenerationId, bool isStandaloneHideout, float anchorX, float anchorY, float anchorZ)
        {
            Cleanup();
            _sessionId = sessionGenerationId.ToString(CultureInfo.InvariantCulture);
            _anchor = new Vector3(anchorX, anchorY, anchorZ);
            IsStandaloneLayout = isStandaloneHideout && IsKnownLayout(_anchor);
            if (isStandaloneHideout && !IsStandaloneLayout)
                _diagnostics?.LogWarning(LogTag + "Hideout is not at its usual place (" + _anchor + "), arranging props around the workbench");
            _initialized = true;

            Guard("generator", BindGenerator);
            Guard("oven", BindOven);
            Guard("saw", BindSaw);

            Check("GeneratorFixture", IsGeneratorFixtureBound, IsGeneratorFixtureBound ? _generator.name : "no generator found");
            Check("OvenFixture", IsOvenFixtureBound, IsOvenFixtureBound ? "bound" : "no oven found");
            Check("SawFixture", IsSawFixtureBound, IsSawFixtureBound ? "bound" : "no saw found");
        }

        /// <summary>True when the bench stands where the coordinates of this class and of hideout_visuals.json expect it.</summary>
        internal static bool IsKnownLayout(Vector3 workbench)
        {
            return Vector2.Distance(Flat(workbench), StandaloneWorkbench) <= LayoutTolerance;
        }

        /// <summary>Moves the center of the art to the spot, whatever the pivot of the prefab.</summary>
        internal static void CenterOn(GameObject go, Vector2 spot)
        {
            FitInto(go, spot, 0f);
        }

        public void RefreshAll(CampaignProfile profile)
        {
            if (!_initialized || profile == null)
                return;
            var upgrades = profile.Upgrades ?? new HideoutUpgradeState();
            RefreshFamily(Family.SmugglerStash, HideoutVisualPolicy.StashUpgradeId, upgrades);
            RefreshFamily(Family.FieldRadio, "field_radio", upgrades);
            RefreshFamily(Family.MedStation, "med_station", upgrades);
            RefreshFamily(Family.SecureLockbox, "secure_case", upgrades);
            RefreshFamily(Family.Workbench, "workbench", upgrades);
            RefreshFamily(Family.PackRig, "pack_rig", upgrades);
            Guard("rooms", () => RestoreRooms(upgrades));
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
        }

        /// <summary>The generator of the house is running now.</summary>
        internal bool IsPowered
        {
            get { return _generator != null && _generator.isOn; }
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
            _shifts.Clear();
            Remove(_camp);
            Remove(_fixtures);
            _campMerchantId = string.Empty;
            _restoredRooms.Clear();

            foreach (var marker in _nativeMarkers)
            {
                // At once: a new binding in the same frame must not pick up a marker that is about to vanish.
                if (marker != null)
                    UObject.DestroyImmediate(marker);
            }
            _nativeMarkers.Clear();

            _generator = null;
            IsStandaloneLayout = false;
            IsGeneratorFixtureBound = false;
            IsOvenFixtureBound = false;
            IsSawFixtureBound = false;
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

        /// <summary>
        /// Sawing is paid from the campaign's generator, so the saw's own tank, which is never saved, stays empty and off.
        /// </summary>
        private void BindSaw()
        {
            var saws = new HashSet<GameObject>(SceneObjects<Saw>().Select(saw => saw.gameObject));
            saws.UnionWith(SceneObjects<Generator>().Where(generator => generator.isSaw).Select(generator => generator.gameObject));
            foreach (var saw in saws)
            {
                var go = saw;
                Guard("saw " + go.name, () =>
                {
                    // Bound first: if switching it off fails, clicks must still not reach the native saw.
                    BindNative(go, InteractionKind.HideoutSaw, "hideout_saw", "TABLE SAW");
                    IsSawFixtureBound = true;
                    EmptySaw(go);
                });
            }
        }

        private static void EmptySaw(GameObject go)
        {
            foreach (var saw in go.GetComponents<Saw>())
                saw.fuel = 0f;
            var generator = go.GetComponent<Generator>();
            if (generator != null)
            {
                generator.fuel = 0f;
                // Turning off walks this list without a null check.
                if (generator.powerItems == null)
                    generator.powerItems = new List<Item>();
            }
            var item = go.GetComponent<Item>();
            if (item != null && item.isOn)
                item.turnOff();
            if (generator != null && generator.isOn)
                generator.turnOff();
        }

        // ---- generator -------------------------------------------------------------------

        private void ShowGenerator(int fuel, int capacity, bool powered)
        {
            _generator.maxFuel = capacity;
            _generator.fuel = fuel;

            _generator.powerItems.RemoveAll(item => item == null);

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
                // HideoutLamps looks after these.
                if (item.isLight || item.hasPower == powered)
                    continue;
                if (powered)
                    item.restorePower();
                else
                    item.cutPower();
            }
        }

        // ---- upgrades --------------------------------------------------------------------

        private static HideoutVisualsConfig Visuals
        {
            get { return PluginServices.Catalog?.HideoutVisuals; }
        }

        private void RefreshFamily(Family family, string upgradeId, HideoutUpgradeState upgrades)
        {
            int level = HideoutVisualPolicy.LevelOf(upgrades, upgradeId);
            FamilyState state;
            if (!_families.TryGetValue(family, out state))
                _families[family] = state = new FamilyState();
            if (state.Level == level && state.Props.All(prop => prop != null))
                return;

            Remove(state.Props);
            state.Level = level;
            try
            {
                BuildFamily(family, HideoutVisualPolicy.PiecesAt(Visuals, upgradeId, level), state.Props);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning(LogTag + family + " failed: " + ex.Message);
                _diagnostics?.RecordCheck("HideoutProjection", family.ToString(), false, ex.Message);
                Remove(state.Props);
                state.Level = -1;
            }
        }

        private void BuildFamily(Family family, List<HideoutVisualPiece> pieces, List<GameObject> props)
        {
            // The stash also opens at the workbench, so its shelves never take floor in an unknown layout.
            if (pieces.Count == 0 || family == Family.SmugglerStash && !IsStandaloneLayout)
                return;

            var shift = ShiftFor(family, pieces);
            for (int i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                if (HideoutVisualPolicy.IsStation(piece))
                    MarkStation(family, SpawnPiece(props, family, piece, shift, i)); // without it the upgrade cannot be used
                else
                    Guard(family + " " + piece.Name, () => SpawnPiece(props, family, piece, shift, i));
            }
            UpdatePaths(BodiesOf(props));
        }

        private GameObject SpawnPiece(List<GameObject> owner, Family family, HideoutVisualPiece piece, Vector2 shift, int order)
        {
            float height;
            HideoutVisualPolicy.TryGetLayerHeight(piece.Layer, out height);
            var spot = new Vector2(piece.X, piece.Z) + shift;
            var go = Spawn(owner, piece.Prefab, family + "_" + piece.Name, spot, height + order * 0.02f, piece.Yaw, HideoutVisualPolicy.HasBody(piece));
            if (go != null)
                FitInto(go, spot, piece.Size);
            return go;
        }

        private void MarkStation(Family family, GameObject go)
        {
            if (go == null)
                throw new InvalidOperationException("the station is missing");
            switch (family)
            {
                case Family.SmugglerStash: MarkStation(go, InteractionKind.HideoutStash, "hideout_stash", "OPEN STASH"); break;
                case Family.FieldRadio: MarkStation(go, InteractionKind.HideoutFieldRadio, "hideout_field_radio", "FIELD RADIO"); break;
                case Family.MedStation: MarkStation(go, InteractionKind.HideoutMedStation, "hideout_med_station", "MED STATION"); break;
                case Family.SecureLockbox: MarkStation(go, InteractionKind.HideoutSecureBox, "hideout_secure_box", "SECURE LOCKBOX"); break;
            }
        }

        /// <summary>From the known layout to where this family stands. Kept per family, so that buying a level never moves a station.</summary>
        private Vector2 ShiftFor(Family family, List<HideoutVisualPiece> pieces)
        {
            if (IsStandaloneLayout)
                return Vector2.zero;
            Vector2 shift;
            if (_shifts.TryGetValue(family, out shift))
                return shift;
            if (family == Family.Workbench)
            {
                _spots[family] = Flat(_anchor);
                shift = Flat(_anchor) - StandaloneWorkbench;
            }
            else
            {
                var core = pieces.FirstOrDefault(HideoutVisualPolicy.IsStation) ?? pieces.FirstOrDefault(HideoutVisualPolicy.HasBody) ?? pieces[0];
                var spot = FindFreeSpot();
                _spots[family] = spot;
                shift = spot - new Vector2(core.X, core.Z);
            }
            _shifts[family] = shift;
            return shift;
        }

        /// <summary>Everything bought that blocks the way in the standalone hideout. It is placed without looking for free floor.</summary>
        internal static List<Vector2> StandaloneStationSpots(HideoutUpgradeState upgrades)
        {
            return HideoutVisualPolicy.Bodies(Visuals, upgrades).Select(piece => new Vector2(piece.X, piece.Z)).ToList();
        }

        private static List<Bounds> BodiesOf(IEnumerable<GameObject> props)
        {
            Physics.SyncTransforms();
            return props.Where(prop => prop != null).SelectMany(prop => prop.GetComponents<Collider>())
                .Where(collider => collider.enabled && !collider.isTrigger).Select(collider => collider.bounds).ToList();
        }

        /// <summary>Raiders walk around what stands there now, and through what is gone.</summary>
        private void UpdatePaths(List<Bounds> changed)
        {
            if (changed.Count == 0 || AstarPath.active == null)
                return;
            Guard("updating paths", () =>
            {
                Physics.SyncTransforms();
                foreach (var bounds in changed)
                {
                    var area = bounds;
                    area.Expand(20f);
                    AstarPath.active.UpdateGraphs(area);
                }
                AstarPath.active.FlushGraphUpdates();
            });
        }

        // ---- condition of the house ------------------------------------------------------

        private void RestoreRooms(HideoutUpgradeState upgrades)
        {
            if (!IsStandaloneLayout)
                return;
            foreach (var room in HideoutVisualPolicy.RestoredRooms(Visuals, upgrades))
            {
                if (_restoredRooms.Contains(room.Room))
                    continue;
                LayFloor(room);
                if (room.ClearBranches)
                    PluginServices.StructureView?.FellHouseTree();
                _restoredRooms.Add(room.Room);
                _diagnostics?.LogInfo(LogTag + "Restored " + room.Room);
            }
        }

        /// <summary>
        /// Dirt, cables and debris are painted into one picture of the whole house, so clean native boards are laid over
        /// it. They are cut from another native floor by world position and therefore run on from room to room.
        /// </summary>
        private void LayFloor(HideoutRoomRestoration room)
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + Visuals.FloorPrefab);
            var sprite = prefab != null ? prefab.GetComponent<tk2dBaseSprite>() : null;
            var definition = sprite != null && sprite.Collection != null ? sprite.Collection.spriteDefinitions[sprite.spriteId] : null;
            if (definition == null || definition.material == null || definition.positions.Length != 4 || definition.uvs.Length != 4)
                throw new InvalidOperationException("no usable floor picture " + Visuals.FloorPrefab);

            var corners = definition.positions
                .Select(p => Flat(prefab.transform.TransformVector(Vector3.Scale(p, sprite.scale)))).ToArray();
            var right = corners[1] - corners[0];
            var up = corners[2] - corners[0];
            var tint = Visuals.FloorTint != null && Visuals.FloorTint.Count >= 3
                ? new Color(Visuals.FloorTint[0], Visuals.FloorTint[1], Visuals.FloorTint[2], 1f) : Color.white;

            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            foreach (var rect in room.Rects)
            {
                int first = vertices.Count;
                foreach (var corner in new[]
                {
                    new Vector2(rect.X0, rect.Z0), new Vector2(rect.X1, rect.Z0), new Vector2(rect.X0, rect.Z1), new Vector2(rect.X1, rect.Z1)
                })
                {
                    var from = corner - corners[0];
                    vertices.Add(new Vector3(corner.x, 0f, corner.y));
                    uvs.Add(definition.uvs[0]
                        + (definition.uvs[1] - definition.uvs[0]) * (Vector2.Dot(from, right) / right.sqrMagnitude)
                        + (definition.uvs[2] - definition.uvs[0]) * (Vector2.Dot(from, up) / up.sqrMagnitude));
                }
                triangles.AddRange(new[] { first, first + 2, first + 1, first + 1, first + 2, first + 3 });
            }

            var mesh = new Mesh { name = NamePrefix + "Floor_" + room.Room };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(Enumerable.Repeat(tint, vertices.Count).ToList());
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            mesh.RecalculateNormals();

            var go = new GameObject(mesh.name);
            go.transform.position = new Vector3(0f, RestoredFloorY, 0f);
            go.layer = prefab.layer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = definition.material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            _fixtures.Add(go);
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

        internal static int SolidMask()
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
            var go = Spawn(owner, prefabPath, name, spot, y, yaw, false);
            if (go != null && size > 0f)
                FitInto(go, spot, size);
            return go;
        }

        /// <summary>Furniture is solid in the known layout. Elsewhere it could block a way, so there it is only a picture.</summary>
        private GameObject Spawn(List<GameObject> owner, string prefabPath, string name, Vector2 spot, float y, float yaw,
            bool furniture)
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
                StripInteractiveComponents(go);
                foreach (var collider in go.GetComponentsInChildren<Collider>(true))
                {
                    if (!furniture || collider.gameObject != go)
                        UObject.DestroyImmediate(collider);
                    else
                        collider.isTrigger = !IsStandaloneLayout || IsPlayerNear(spot);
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

        /// <summary>A picture of a prefab whose body can be measured but touches nothing.</summary>
        internal static GameObject CreateGhost(GameObject prefab, string name)
        {
            GameObject go = null;
            var nursery = new GameObject(NamePrefix + "Nursery");
            nursery.SetActive(false);
            try
            {
                go = UObject.Instantiate(prefab, Vector3.zero, prefab.transform.rotation, nursery.transform);
                go.name = NamePrefix + name;
                StripInteractiveComponents(go);
                foreach (var collider in go.GetComponentsInChildren<Collider>(true))
                    collider.enabled = false;
                go.transform.SetParent(null, true);
                go.SetActive(true);
                foreach (var collider in go.GetComponentsInChildren<Collider>(true))
                    collider.enabled = false;
                return go;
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
        }

        /// <summary>
        /// Leaves only what draws the prop: no free loot, no vanilla lines or events, nothing to save. Works from a list
        /// of what may stay, so an unknown script can never slip through.
        /// </summary>
        private static void StripInteractiveComponents(GameObject go)
        {
            // Unity refuses to remove a component that another one requires, hence the repeated passes.
            for (int pass = 0; pass < 4; pass++)
            {
                var unwanted = go.GetComponentsInChildren<Component>(true)
                    .Where(component => component != null && !IsVisual(component)).ToList();
                if (unwanted.Count == 0)
                    return;
                for (int i = unwanted.Count - 1; i >= 0; i--)
                {
                    if (unwanted[i] != null)
                        UObject.DestroyImmediate(unwanted[i]);
                }
            }

            var left = go.GetComponentsInChildren<Component>(true)
                .FirstOrDefault(component => component != null && !IsVisual(component));
            if (left != null)
                throw new InvalidOperationException(go.name + " keeps an unwanted " + left.GetType().Name);
        }

        private static bool IsVisual(Component component)
        {
            if (component is Transform || component is Collider || component is MeshFilter)
                return true;
            if (component is Renderer)
                return !(component is ParticleSystemRenderer);
            if (!(component is MonoBehaviour))
                return false;
            string type = component.GetType().Name;
            return type.StartsWith("tk2d", StringComparison.Ordinal) || VisualScripts.Contains(type);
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
            if (size > 0f && largest > size)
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
                if (renderer == null || !renderer.enabled || renderer.bounds.size.x < 0.01f || sprite.GetComponentInParent<FurnitureDisplay>() != null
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
            var bodies = BodiesOf(props);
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
                });
                go.SetActive(false);
                UObject.Destroy(go);
            }
            props.Clear();
            UpdatePaths(bodies);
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
