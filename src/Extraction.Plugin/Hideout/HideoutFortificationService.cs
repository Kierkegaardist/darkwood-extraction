using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// Shows the campaign's doors and barricades on the native fixtures of the standalone hideout and reads them back
    /// after a siege. It never charges or refunds anything; that is the hideout action service's job.
    /// </summary>
    public sealed class HideoutFortificationService : IHideoutFortificationService
    {
        private const string LogTag = "[Fortifications] ";
        private const string LayoutId = HideoutState.DefaultLayoutId;
        private const string BarricadedSuffix = "_barricaded"; // Door.destroyBarricade cuts these 11 characters blindly

        // The layout has a hole in its south wall, which a native window closes and makes fortifiable.
        private const string SouthWindowPrefab = "Prefabs/Tiles/Window/Window_2x1";
        private const string SouthWindowName = "Window_2x1";
        private const string SouthWindowFixtureId = "med_hideout_04/Window_2x1@-416,-96";
        private const string BreachDebrisName = "wall_big_destroyed_1";
        private const float BreachDebrisRadius = 130f;
        private static readonly Vector3 SouthWindowPosition = new Vector3(-416f, 0f, -96f);
        private static readonly Quaternion SouthWindowRotation = Quaternion.Euler(90f, 180f, 0f);
        private static readonly Vector3 SouthBreachCenter = new Vector3(-384f, 0f, -96f);
        private static readonly Bounds SouthBreachGraphBounds = new Bounds(new Vector3(-384f, 0f, -96f), new Vector3(240f, 80f, 140f));

        private static readonly System.Reflection.MethodInfo PathfindingClosed = AccessTools.Method(typeof(Door), "setPathfindingClosed");
        private static readonly System.Reflection.MethodInfo PathfindingOpen = AccessTools.Method(typeof(Door), "setPathfindingOpen");

        private const float DamageAlertCooldownSeconds = 9f;

        /// <summary>What a fixture looked like at the previous siege alert poll.</summary>
        private sealed class AlertSnapshot
        {
            public bool Barricaded;
            public int BarricadeHealth;
            public bool DoorDestroyed;
            public int DoorHealth;
            public float NextDamageAlertAt;
        }

        private sealed class Fixture
        {
            public string Id;
            public Door Door;
            public Window Window;
            public bool Applied; // false: the live object does not show the campaign, so it must not be read back
            public AlertSnapshot Alert; // null: no baseline yet

            public bool Alive
            {
                get { return Door != null || Window != null; }
            }

            public bool Barricaded
            {
                get
                {
                    return Door != null ? Door.barricaded && !Door.destroyed && Door.barricadeHealth > 0
                        : Window != null && Window.barricaded && Window.barricadeHealth > 0;
                }
            }
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<Fixture> _fixtures = new List<Fixture>();
        private readonly List<GameObject> _disabledBreachDebris = new List<GameObject>();
        private GameObject _spawnedSouthWindow;
        private GameObject _retiredSouthWindow; // Destroy only takes effect at the end of the frame

        public HideoutFortificationService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public int BoundFixtureCount
        {
            get { return _fixtures.Count(f => f.Alive); }
        }

        /// <summary>Perimeter fixtures with a standing barricade right now.</summary>
        public int FortifiedPerimeterCount
        {
            get { return _fixtures.Count(f => f.Barricaded && IsPerimeter(f.Id)); }
        }

        public int TotalPerimeterCount
        {
            get { return Specs().Count(s => s.IsPerimeterDefense); }
        }

        public void InitializeForHideout(long sessionGenerationId, bool isStandaloneHideout, CampaignProfile profile)
        {
            Cleanup();
            if (!isStandaloneHideout)
            {
                _diagnostics?.LogInfo(LogTag + "Fallback hideout: saved fortifications are kept but not shown");
                return;
            }

            try
            {
                EnsureSouthBreachWindow();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + "Could not close the south breach: " + ex);
            }

            // Includes objects that the world grid has switched off, but not prefabs.
            foreach (var door in Resources.FindObjectsOfTypeAll<Door>())
            {
                if (IsInLayout(door))
                    _fixtures.Add(new Fixture { Id = BuildId(door), Door = door });
            }
            foreach (var window in Resources.FindObjectsOfTypeAll<Window>())
            {
                if (IsLiveLayoutWindow(window))
                    _fixtures.Add(new Fixture { Id = BuildId(window), Window = window });
            }

            var missing = Specs().Where(s => _fixtures.All(f => f.Id != s.FixtureId)).Select(s => s.FixtureId).ToArray();
            if (missing.Length > 0)
                _diagnostics?.LogWarning(LogTag + "Not found in the scene: " + string.Join("; ", missing));
            _diagnostics?.RecordCheck("Hideout", "FortificationsBound", missing.Length == 0,
                _fixtures.Count + " fixtures, " + missing.Length + " missing");

            ApplyState(profile);
        }

        public void ApplyState(CampaignProfile profile)
        {
            // Left on "dismantle", any native barricade call below would pay out free materials.
            NeutralizeConstruction();
            if (profile == null || profile.Hideout == null)
                return;

            var multiplier = Multiplier(profile);
            foreach (var fixture in _fixtures)
            {
                if (!fixture.Alive)
                    continue;
                try
                {
                    var record = HideoutFortificationCatalog.ResolveEffective(profile.Hideout, fixture.Id, multiplier);
                    if (record == null)
                        continue; // not part of the campaign's layout
                    if (fixture.Door != null)
                        ApplyDoor(fixture.Door, record, multiplier, !fixture.Applied);
                    else
                        ApplyWindow(fixture.Window, record, multiplier, !fixture.Applied);
                    fixture.Applied = true;
                }
                catch (Exception ex)
                {
                    fixture.Applied = false;
                    _diagnostics?.LogError(LogTag + "Could not restore " + fixture.Id + ": " + ex);
                }
            }
        }

        public string ResolveFixtureId(object fixtureComponent)
        {
            var fixture = Find(fixtureComponent);
            return fixture != null ? fixture.Id : string.Empty;
        }

        /// <summary>Native code leaves half-finished hammering on the fixture, where a later build would continue it.</summary>
        public void ResetFixtureBuildProgress(object fixtureComponent)
        {
            var fixture = Find(fixtureComponent);
            if (fixture == null)
                return;
            if (fixture.Door != null)
                fixture.Door.barricadeState = 0;
            if (fixture.Window != null)
                fixture.Window.barricadeState = 0;
        }

        /// <summary>
        /// The records that differ from the layout's baseline. Anything that is not live here keeps its saved record,
        /// so a fallback hideout or a missing object never erases what the player built.
        /// </summary>
        public List<HideoutFortificationRecord> SnapshotCurrentState(CampaignProfile profile)
        {
            var result = new List<HideoutFortificationRecord>();
            var multiplier = Multiplier(profile);
            var read = new HashSet<string>(StringComparer.Ordinal);
            foreach (var spec in Specs())
            {
                var fixture = _fixtures.FirstOrDefault(f => f.Applied && f.Alive && f.Id == spec.FixtureId);
                if (fixture == null)
                    continue;
                read.Add(spec.FixtureId);
                var live = Read(fixture, spec, multiplier);
                if (!SameState(live, HideoutFortificationCatalog.CreateBaseline(spec, multiplier)))
                    result.Add(live);
            }

            var saved = profile != null && profile.Hideout != null ? profile.Hideout.Fortifications : null;
            if (saved != null)
                result.AddRange(saved.Where(r => r != null && !read.Contains(r.FixtureId ?? string.Empty)).Select(r => r.Clone()));
            return result;
        }

        // ---- siege alerts ----------------------------------------------------------------

        /// <summary>Takes the fixtures as they are now, so that only damage from here on raises an alert.</summary>
        public void ResetSiegeAlertBaseline()
        {
            foreach (var fixture in _fixtures)
                fixture.Alert = fixture.Alive ? CaptureAlert(fixture, 0f) : null;
        }

        /// <summary>
        /// Reports the most serious thing that happened to a fixture since the last poll. The snapshots of all
        /// fixtures move on every time, so no event is reported twice.
        /// </summary>
        public bool PollSiegeAlerts(out string bannerText, out bool isBreach)
        {
            bannerText = string.Empty;
            isBreach = false;
            int bestPriority = 0;
            AlertSnapshot bestAlert = null;
            foreach (var fixture in _fixtures)
            {
                if (!fixture.Alive)
                    continue;
                var before = fixture.Alert;
                var now = CaptureAlert(fixture, before != null ? before.NextDamageAlertAt : 0f);
                fixture.Alert = now;
                if (before == null)
                    continue;

                string suffix;
                int priority = ClassifyAlert(fixture.Door != null, before, now, out suffix);
                if (priority <= bestPriority)
                    continue;
                var spec = HideoutFortificationCatalog.FindSpec(LayoutId, HideoutState.DefaultLayoutVersion, fixture.Id);
                if (spec == null)
                    continue;
                bestPriority = priority;
                bestAlert = now;
                bannerText = spec.DisplayName.ToUpperInvariant() + suffix;
            }

            isBreach = bestPriority >= 3;
            // Only the alert that is reported uses up its fixture's cooldown.
            if (bestPriority == 1)
                bestAlert.NextDamageAlertAt = Time.unscaledTime + DamageAlertCooldownSeconds;
            return bestPriority > 0;
        }

        private static AlertSnapshot CaptureAlert(Fixture fixture, float nextDamageAlertAt)
        {
            var door = fixture.Door;
            bool barricaded = fixture.Barricaded;
            bool destroyed = door != null && door.destroyed;
            return new AlertSnapshot
            {
                Barricaded = barricaded,
                BarricadeHealth = !barricaded ? 0 : door != null ? door.barricadeHealth : fixture.Window.barricadeHealth,
                DoorDestroyed = destroyed,
                DoorHealth = door != null && !destroyed ? door.health : 0,
                NextDamageAlertAt = nextDamageAlertAt
            };
        }

        /// <returns>3 for a breach, 2 for a door that lost its barricade, 1 for damage, 0 for nothing to report.</returns>
        private static int ClassifyAlert(bool isDoor, AlertSnapshot before, AlertSnapshot now, out string suffix)
        {
            bool barricadeLost = before.Barricaded && !now.Barricaded;
            if (isDoor ? now.DoorDestroyed && !before.DoorDestroyed : barricadeLost)
            {
                suffix = " BREACHED";
                return 3;
            }
            if (isDoor && barricadeLost && !now.DoorDestroyed)
            {
                suffix = " BARRICADE DOWN";
                return 2;
            }
            bool damaged = now.BarricadeHealth < before.BarricadeHealth || now.DoorHealth < before.DoorHealth;
            if (damaged && Time.unscaledTime >= now.NextDamageAlertAt)
            {
                suffix = " UNDER ATTACK";
                return 1;
            }
            suffix = string.Empty;
            return 0;
        }

        public void Cleanup()
        {
            _fixtures.Clear(); // the alert snapshots go with them
            foreach (var debris in _disabledBreachDebris)
            {
                if (debris != null)
                    debris.SetActive(true);
            }
            _disabledBreachDebris.Clear();
            if (_spawnedSouthWindow != null)
            {
                _spawnedSouthWindow.SetActive(false);
                UnityEngine.Object.Destroy(_spawnedSouthWindow);
                _retiredSouthWindow = _spawnedSouthWindow;
            }
            _spawnedSouthWindow = null;
        }

        // ---- south breach ----------------------------------------------------------------

        private void EnsureSouthBreachWindow()
        {
            var windows = Resources.FindObjectsOfTypeAll<Window>().Where(IsLiveLayoutWindow).ToList();
            if (windows.Any(w => BuildId(w) == SouthWindowFixtureId))
                return;

            var parent = FindLayoutParent(windows);
            if (parent == null)
            {
                _diagnostics?.LogWarning(LogTag + "No layout object to attach the south window to");
                return;
            }
            var prefab = Resources.Load<GameObject>(SouthWindowPrefab);
            if (prefab == null)
            {
                _diagnostics?.LogWarning(LogTag + "Prefab not found: " + SouthWindowPrefab);
                return;
            }

            var go = UnityEngine.Object.Instantiate(prefab, SouthWindowPosition, SouthWindowRotation, parent);
            _spawnedSouthWindow = go;
            go.name = SouthWindowName; // the fixture id is built from it
            foreach (var saveable in go.GetComponentsInChildren<SaveableObject>(true))
                saveable.dontSave = true;

            DisableBreachDebris();

            var win = go.GetComponent<Window>();
            if (win != null)
                win.init();
            Physics.SyncTransforms();
            if (AstarPath.active != null)
            {
                AstarPath.active.UpdateGraphs(SouthBreachGraphBounds);
                AstarPath.active.FlushGraphUpdates();
            }
            // After the rescan, so that the window's own path tag is the last word.
            if (win != null && win.graphUpdate != null)
            {
                win.graphUpdate.setTag = win.blocked ? 10 : 4;
                win.graphUpdate.Apply();
                if (AstarPath.active != null)
                    AstarPath.active.FlushGraphUpdates();
            }
        }

        private static Transform FindLayoutParent(List<Window> windows)
        {
            var doors = Resources.FindObjectsOfTypeAll<Door>().Where(d => d.transform.parent != null && IsInLayout(d)).ToList();
            var window = windows.FirstOrDefault(w => w.transform.parent != null && w.transform.parent.gameObject.activeInHierarchy);
            if (window != null)
                return window.transform.parent;
            var door = doors.FirstOrDefault(d => d.transform.parent.gameObject.activeInHierarchy);
            if (door != null)
                return door.transform.parent;
            var layoutRoot = Resources.FindObjectsOfTypeAll<Transform>().FirstOrDefault(t => t.gameObject.scene.IsValid()
                && t.gameObject.activeInHierarchy
                && t.name.IndexOf(LayoutId, StringComparison.OrdinalIgnoreCase) >= 0);
            if (layoutRoot != null)
                return layoutRoot;
            window = windows.FirstOrDefault(w => w.transform.parent != null);
            if (window != null)
                return window.transform.parent;
            door = doors.FirstOrDefault();
            if (door != null)
                return door.transform.parent;
            return Resources.FindObjectsOfTypeAll<Transform>().FirstOrDefault(t => t.gameObject.scene.IsValid()
                && t.name.IndexOf(LayoutId, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Only the rubble in the breach itself; the same prefab also lies around the generator shed.</summary>
        private void DisableBreachDebris()
        {
            foreach (var transform in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!transform.gameObject.activeSelf || !IsBreachDebrisName(transform.name) || !IsInLayout(transform))
                    continue;
                var dx = transform.position.x - SouthBreachCenter.x;
                var dz = transform.position.z - SouthBreachCenter.z;
                if (dx * dx + dz * dz > BreachDebrisRadius * BreachDebrisRadius)
                    continue;
                transform.gameObject.SetActive(false);
                _disabledBreachDebris.Add(transform.gameObject);
            }
        }

        /// <summary>Also matches "(Clone)" and " (1)" copies, but not another prefab such as wall_big_destroyed_10.</summary>
        private static bool IsBreachDebrisName(string name)
        {
            return name.StartsWith(BreachDebrisName, StringComparison.Ordinal)
                && (name.Length == BreachDebrisName.Length || name[BreachDebrisName.Length] == '(' || name[BreachDebrisName.Length] == ' ');
        }

        private bool IsLiveLayoutWindow(Window window)
        {
            return !ReferenceEquals(window.gameObject, _retiredSouthWindow) && IsInLayout(window);
        }

        /// <summary>The object itself must stay: native code reads it without a null check.</summary>
        internal static void NeutralizeConstruction()
        {
            var menu = ConstructionMenu.Instance;
            var current = menu != null ? menu.currentConstruction : null;
            if (current == null)
                return;
            current.type = "none";
            // A new list, as the native copy shares this one with the menu icon.
            current.requirements = new List<ConstructionRequirement>();
        }

        // ---- doors -----------------------------------------------------------------------

        private static void ApplyDoor(Door door, HideoutFortificationRecord record, float multiplier, bool firstTime)
        {
            // Does nothing the second time. A later native call would reset the path tags set below.
            door.init();
            door.barricadeState = 0;
            door.baseHealth = record.MaxDoorHealth > 0 ? record.MaxDoorHealth : HideoutFortificationCatalog.DefaultDoorHealth;
            door.maxBarricadeHealth = HideoutFortificationCatalog.ComputeMaxBarricadeHealth(HideoutFortificationCatalog.KindDoor, multiplier);

            if (record.DoorDestroyed)
            {
                Unbarricade(door);
                if (!door.destroyed)
                    door.destroyDoor(true);
                door.opened = false; // the native method turns the door shut but keeps the flag
                return;
            }

            if (door.destroyed)
            {
                door.opened = false;
                door.unDestroy();
            }

            if (record.Barricaded && record.BarricadeHealth > 0)
            {
                if (door.opened)
                    door.close(null);
                if (firstTime || !door.barricaded)
                    door.setToBarricaded();
                door.barricadeHealth = Mathf.Clamp(record.BarricadeHealth, 1, door.maxBarricadeHealth);
                door.playerBarricade = record.BarricadePlayerBuilt;
            }
            else
            {
                Unbarricade(door);
            }
            door.health = Mathf.Clamp(record.DoorHealth, 1, door.baseHealth);
        }

        private static void Unbarricade(Door door)
        {
            if (door.barricaded)
            {
                if (HasBarricadedSprite(door.sprite1) && HasBarricadedSprite(door.sprite2))
                {
                    door.destroyBarricade(true);
                }
                else
                {
                    door.barricaded = false;
                    door.setName();
                }
                // The native method marks the doorway as a window that characters may jump through.
                (door.opened || door.destroyed ? PathfindingOpen : PathfindingClosed).Invoke(door, null);
            }
            door.playerBarricade = false;
            door.barricadeHealth = 0; // hits go to the barricade as long as this is above zero
        }

        private static bool HasBarricadedSprite(tk2dSprite sprite)
        {
            return sprite != null && sprite.CurrentSprite != null
                && sprite.CurrentSprite.name.EndsWith(BarricadedSuffix, StringComparison.Ordinal);
        }

        // ---- windows ---------------------------------------------------------------------

        private static void ApplyWindow(Window window, HideoutFortificationRecord record, float multiplier, bool firstTime)
        {
            window.barricadeState = 0;
            window.barricadeMaxHealth = HideoutFortificationCatalog.ComputeMaxBarricadeHealth(HideoutFortificationCatalog.KindWindow, multiplier);

            if (record.Barricaded && record.BarricadeHealth > 0)
            {
                // Never zero, which the native method reads as full health.
                var health = Mathf.Clamp(record.BarricadeHealth, 1, window.barricadeMaxHealth);
                if (firstTime || !window.barricaded)
                {
                    window.barricadeState = 2;
                    window.barricade(health, false);
                }
                window.barricadeHealth = health;
                window.playerBarricade = record.BarricadePlayerBuilt;
                return;
            }
            if (window.barricaded)
                window.destroyBarricade(true);
            window.barricadeHealth = 0;
            window.playerBarricade = false;
            if (firstTime && window.graphUpdate != null)
            {
                window.graphUpdate.setTag = window.blocked ? 10 : 4;
                window.graphUpdate.Apply(); // the open window's path tag
                if (AstarPath.active != null)
                    AstarPath.active.FlushGraphUpdates();
            }
        }

        // ---- reading ---------------------------------------------------------------------

        private static HideoutFortificationRecord Read(Fixture fixture, FixtureBaselineSpec spec, float multiplier)
        {
            var max = HideoutFortificationCatalog.ComputeMaxBarricadeHealth(spec.Kind, multiplier);
            var record = new HideoutFortificationRecord { FixtureId = spec.FixtureId, Kind = spec.Kind, MaxBarricadeHealth = max };
            if (fixture.Barricaded)
            {
                record.Barricaded = true;
                record.BarricadeHealth = Mathf.Clamp(fixture.Door != null ? fixture.Door.barricadeHealth : fixture.Window.barricadeHealth, 1, max);
                record.BarricadePlayerBuilt = fixture.Door != null ? fixture.Door.playerBarricade : fixture.Window.playerBarricade;
            }
            if (fixture.Door != null)
            {
                record.MaxDoorHealth = fixture.Door.baseHealth;
                record.DoorDestroyed = fixture.Door.destroyed;
                record.DoorHealth = fixture.Door.destroyed ? 0 : Mathf.Clamp(fixture.Door.health, 1, fixture.Door.baseHealth);
            }
            return record;
        }

        private static bool SameState(HideoutFortificationRecord a, HideoutFortificationRecord b)
        {
            return a.DoorDestroyed == b.DoorDestroyed && a.DoorHealth == b.DoorHealth && a.MaxDoorHealth == b.MaxDoorHealth
                && a.Barricaded == b.Barricaded && a.BarricadeHealth == b.BarricadeHealth
                && a.MaxBarricadeHealth == b.MaxBarricadeHealth && a.BarricadePlayerBuilt == b.BarricadePlayerBuilt;
        }

        // ---- lookup ----------------------------------------------------------------------

        private Fixture Find(object target)
        {
            var transform = HideoutObjects.TransformOf(target);
            if (transform == null)
                return null;
            var door = Door.getDoorScript(transform);
            if (door == null)
                door = transform.GetComponentInParent<Door>();
            if (door != null)
                return _fixtures.FirstOrDefault(f => f.Door == door);
            var window = transform.GetComponentInParent<Window>();
            return window != null ? _fixtures.FirstOrDefault(f => f.Window == window) : null;
        }

        private static IReadOnlyList<FixtureBaselineSpec> Specs()
        {
            return HideoutFortificationCatalog.GetSpecs(LayoutId, HideoutState.DefaultLayoutVersion);
        }

        private static bool IsPerimeter(string fixtureId)
        {
            var spec = HideoutFortificationCatalog.FindSpec(LayoutId, HideoutState.DefaultLayoutVersion, fixtureId);
            return spec != null && spec.IsPerimeterDefense;
        }

        private static string BuildId(Component fixture)
        {
            var position = fixture.transform.position;
            // Not fixture.name, which both native classes hide behind a display name.
            return LayoutId + "/" + fixture.gameObject.name + "@" + Mathf.RoundToInt(position.x) + "," + Mathf.RoundToInt(position.z);
        }

        private static bool IsInLayout(Component component)
        {
            if (!component.gameObject.scene.IsValid())
                return false;
            if (component.gameObject.scene.name == LayoutId)
                return true;
            for (var transform = component.transform; transform != null; transform = transform.parent)
            {
                if (transform.name.IndexOf(LayoutId, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static float Multiplier(CampaignProfile profile)
        {
            var modifiers = profile != null ? PluginServices.OvenPerks?.ResolveModifiers(profile) : null;
            return modifiers != null ? modifiers.BarricadeHpMultiplier : 1f;
        }
    }

    internal static class HideoutObjects
    {
        internal static Transform TransformOf(object target)
        {
            // Unity's own null check, because the object may be destroyed already.
            var component = target as Component;
            if (component != null)
                return component.transform;
            var gameObject = target as GameObject;
            return gameObject != null ? gameObject.transform : null;
        }
    }
}
