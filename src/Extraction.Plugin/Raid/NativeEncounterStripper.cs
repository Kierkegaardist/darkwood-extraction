using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CharacterSpawner = global::CharacterSpawner;
    using CharacterSpawnPoint = global::CharacterSpawnPoint;
    using CharacterType = global::CharacterType;
    using Faction = global::Faction;
    using GameEvent = global::GameEvent;
    using GameEvents = global::GameEvents;
    using HidingPlace = global::HidingPlace;
    using Inventory = global::Inventory;
    using Location = global::Location;
    using NPC = global::NPC;

    /// <summary>
    /// Removes the enemies the game always puts at the same places, with whatever would bring them back later. People go
    /// everywhere; creatures stay in boss areas and, in some raids, at the "sometimes" sites.
    /// </summary>
    internal sealed class NativeEncounterStripper
    {
        private const string SowName = "pig_big_mutant";
        private const string PigName = "Pig";

        /// <summary>One place: a grid object, a landmark or a whole border scene.</summary>
        internal sealed class Site
        {
            public readonly EncounterSite Info = new EncounterSite();
            public Transform Root;
            public bool IsBorder;
            /// <summary>Its own creatures are gone and must not come back.</summary>
            public bool Stripped;
            public readonly List<SectorRect> Areas = new List<SectorRect>();
            /// <summary>Where the game had its creatures.</summary>
            public readonly List<Vector3> Slots = new List<Vector3>();
            public readonly List<Vector3> Containers = new List<Vector3>();
            /// <summary>Pigs and the Sow. Nobody is put next to them.</summary>
            public readonly List<Character> Residents = new List<Character>();
            public Vector3 Center;
        }

        /// <summary>Of the running raid. Null while its world is still being made.</summary>
        internal static NativeEncounterStripper Current { get; private set; }

        private readonly IDiagnosticsService _diagnostics;
        private readonly Func<Vector3, bool> _isInSector;
        private readonly Dictionary<Transform, Site> _byRoot = new Dictionary<Transform, Site>();
        private readonly HashSet<GameObject> _removed = new HashSet<GameObject>();
        private readonly SortedDictionary<string, int> _removedTypes = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int _creatures, _people, _spawnPoints, _hidingPlaces, _events, _sounds;

        public List<Site> Sites { get; } = new List<Site>();
        public int WorldSeed { get; }

        private NativeEncounterStripper(IDiagnosticsService diagnostics, Func<Vector3, bool> isInSector, int worldSeed)
        {
            _diagnostics = diagnostics;
            _isInSector = isInSector;
            WorldSeed = worldSeed;
        }

        public static void Run(IDiagnosticsService diagnostics, NativeEncountersConfig config, int worldSeed, Func<Vector3, bool> isInSector)
        {
            Current = null;
            NativeEncounterStripper stripper = new NativeEncounterStripper(diagnostics, isInSector, worldSeed);
            stripper.CollectSites(config ?? new NativeEncountersConfig());
            // From here on the guards against late spawns work, whatever happens below.
            Current = stripper;
            stripper.Strip();
            stripper.Report();
        }

        public static void Forget()
        {
            Current = null;
        }

        // ---- Sites ----

        private void CollectSites(NativeEncountersConfig config)
        {
            foreach (Location location in Find<Location>())
            {
                if (location.isOutsideLocation)
                    continue;
                string sceneId;
                Transform border = SectorLayout.FindBorderScene(location.transform, out sceneId);
                Transform root = border != null ? border : OutermostLocation(location.transform);
                Site site;
                if (!_byRoot.TryGetValue(root, out site))
                {
                    site = new Site { Root = root, IsBorder = border != null };
                    site.Info.Ids.Add(SectorLayout.CleanName(root.name));
                    _byRoot[root] = site;
                    Sites.Add(site);
                }

                string id = SectorLayout.CleanName(location.name);
                if (!site.Info.Is(id))
                    site.Info.Ids.Add(id);
                SectorRect area;
                if (SectorLayout.TryGetFootprint(location, out area) && (site.IsBorder || location.transform == root))
                    site.Areas.Add(area);
            }

            foreach (Site site in Sites)
            {
                site.Center = site.Areas.Count > 0
                    ? new Vector3(site.Areas.Average(a => a.CenterX), 0f, site.Areas.Average(a => a.CenterZ)) : site.Root.position;
                site.Info.Class = NativeEncounterPolicy.Classify(config, site.Info.Ids);
            }

            // The order in which Unity lists objects changes from run to run.
            Sites.Sort((a, b) =>
            {
                int order = string.CompareOrdinal(a.Info.Id, b.Info.Id);
                if (order == 0)
                    order = Mathf.RoundToInt(a.Root.position.x).CompareTo(Mathf.RoundToInt(b.Root.position.x));
                return order != 0 ? order : Mathf.RoundToInt(a.Root.position.z).CompareTo(Mathf.RoundToInt(b.Root.position.z));
            });
            Dictionary<string, int> met = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Site site in Sites)
            {
                int ordinal;
                met.TryGetValue(site.Info.Id, out ordinal);
                met[site.Info.Id] = ordinal + 1;
                site.Info.KeptNative = site.Info.Class == EncounterSiteClass.Boss
                    || (site.Info.Class == EncounterSiteClass.Sometimes && NativeEncounterPolicy.KeepsNative(config, WorldSeed, site.Info.Id, ordinal));
                site.Stripped = !site.Info.KeptNative;
            }
        }

        private static Transform OutermostLocation(Transform from)
        {
            Transform root = from;
            for (Transform at = from.parent; at != null; at = at.parent)
            {
                if (at.GetComponent<Location>() != null)
                    root = at;
            }

            return root;
        }

        /// <summary>By every parent of the object. Null for whatever roams the open.</summary>
        public Site SiteOf(Transform part)
        {
            for (Transform at = part; at != null; at = at.parent)
            {
                Site site;
                if (_byRoot.TryGetValue(at, out site))
                    return site;
            }

            return null;
        }

        /// <summary>By position. Of several that overlap, the one whose middle is nearest.</summary>
        public Site SiteAt(Vector3 position)
        {
            return Sites.Where(site => site.Areas.Exists(area => area.Contains(position.x, position.z, 0f)))
                .OrderBy(site => RaidWorldUtil.FlatDistance(site.Center, position)).FirstOrDefault();
        }

        /// <summary>Swept away, though Unity keeps the object until the end of the frame.</summary>
        public bool IsRemoved(Character character)
        {
            return _removed.Contains(character.gameObject);
        }

        // ---- Removal ----

        private void Strip()
        {
            List<Character> doomed = new List<Character>();
            Dictionary<Character, Site> listed = new Dictionary<Character, Site>();
            List<Location> locations = Find<Location>();
            foreach (Location location in locations)
            {
                Site site = SiteOf(location.transform);
                foreach (Character character in location.charactersList)
                {
                    if (character != null && site != null)
                        listed[character] = site;
                }
            }

            foreach (Character character in Find<Character>())
            {
                Site site = SiteOf(character.transform);
                if (site == null)
                    listed.TryGetValue(character, out site);
                Guard(character.name, () => Sort(character, site, doomed));
            }

            foreach (Inventory inventory in Find<Inventory>())
            {
                Site site = SiteOf(inventory.transform);
                if (site != null && inventory.GetComponentInParent<Character>() == null)
                    site.Containers.Add(inventory.transform.position);
            }

            List<HidingPlace> hidingPlaces = Find<HidingPlace>();
            List<CharacterSpawnPoint> spawnPoints = Find<CharacterSpawnPoint>();
            foreach (HidingPlace place in hidingPlaces)
                Guard("hiding place", () => RemoveHidingPlace(place, doomed));
            foreach (CharacterSpawnPoint point in spawnPoints)
                Guard("spawn point", () => RemoveSpawnPoint(point, locations));

            foreach (Character character in doomed)
                _removed.Add(character.gameObject);
            // While whoever they are about can still be found.
            foreach (GameEvents group in Find<GameEvents>())
                Guard("events", () => DisableEvents(group));

            CharacterSpawner spawner = Singleton<CharacterSpawner>.Instance;
            foreach (Location location in locations)
                location.charactersList.RemoveAll(one => one == null || _removed.Contains(one.gameObject));
            foreach (Character character in doomed)
                Guard(character.name, () => Remove(character, spawner));

            foreach (Site site in Sites)
                site.Info.IsScenery = site.Info.Class == EncounterSiteClass.Ordinary && site.Slots.Count == 0 && site.Containers.Count == 0;
        }

        private void Sort(Character character, Site site, List<Character> doomed)
        {
            if (IsExempt(character))
                return;
            bool human = IsHuman(character);
            string name = SectorLayout.CleanName(character.name);
            if (!human)
            {
                // The free-roaming wildlife was never at a fixed place.
                if (site == null)
                    return;
                bool resident = string.Equals(name, PigName, StringComparison.OrdinalIgnoreCase) || string.Equals(name, SowName, StringComparison.OrdinalIgnoreCase);
                if (resident)
                    site.Residents.Add(character);
                if (resident || character.faction == Faction.animalPassive || character.dummy || character.fakeCharacter)
                    return;
                site.Slots.Add(character.transform.position);
                if (!site.Stripped)
                {
                    site.Info.NativeCount++;
                    return;
                }
            }
            else
            {
                site?.Slots.Add(character.transform.position);
            }

            if (doomed.Contains(character))
                return;
            doomed.Add(character);
            Count(name, human);
        }

        private void Count(string name, bool human)
        {
            int before;
            _removedTypes.TryGetValue(name, out before);
            _removedTypes[name] = before + 1;
            if (human)
                _people++;
            else
                _creatures++;
        }

        /// <summary>Corpses, story characters and whoever belongs to this mod.</summary>
        internal static bool IsExempt(Character character)
        {
            if (!character.alive || character.dying || character.npc != null || character.GetComponent<NPC>() != null || character.isNightTrader
                || TeamMate.Of(character) != null)
                return true;
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            // Every banshee baby is tagged as it wakes up, also those that the game itself put somewhere.
            return identity != null && identity.EncounterId != EncounterPatches.BansheeBroodId;
        }

        internal static bool IsHuman(Character character)
        {
            return NativeEncounterPolicy.IsHuman(
                SectorLayout.CleanName(character.name), character.GetType().Name, (int)character.type, (int)character.faction);
        }

        private static bool IsHuman(CharacterType type)
        {
            return NativeEncounterPolicy.IsHumanType((int)type);
        }

        private static bool IsPassive(CharacterType type)
        {
            return type == CharacterType.Pig || type == CharacterType.Chicken || type == CharacterType.Deer;
        }

        private void RemoveSpawnPoint(CharacterSpawnPoint point, List<Location> locations)
        {
            Site site = SiteOf(point.transform);
            bool human = IsHuman(point.type);
            if (!human && (site == null || IsPassive(point.type)))
                return;
            // Those that have already spawned someone were counted by him.
            if (site != null && point.spawnedCharacter == null)
            {
                site.Slots.Add(point.transform.position);
                if (!human && !site.Stripped)
                    site.Info.NativeCount++;
            }

            if (!human && !site.Stripped)
                return;
            foreach (Location location in locations)
                location.spawnPoints.Remove(point);
            // At once: the player is moved into the world later in this very frame.
            UnityEngine.Object.DestroyImmediate(point);
            _spawnPoints++;
        }

        private void RemoveHidingPlace(HidingPlace place, List<Character> doomed)
        {
            Site site = SiteOf(place.transform);
            bool human = IsHuman(place.characterType);
            if (!human && (site == null || IsPassive(place.characterType)))
                return;
            if (site != null && place.character == null)
            {
                site.Slots.Add(place.transform.position);
                if (!human && !site.Stripped)
                    site.Info.NativeCount++;
            }

            if (!human && !site.Stripped)
                return;
            if (place.character != null)
                Sort(place.character, site, doomed);
            UnityEngine.Object.DestroyImmediate(place);
            _hidingPlaces++;
        }

        private static void Remove(Character character, CharacterSpawner spawner)
        {
            GameObject body = character.gameObject;
            body.SetActive(false);
            if (spawner != null)
                spawner.spawnedCharacters.Remove(body);
            UnityEngine.Object.Destroy(body);
        }

        // ---- Events ----

        /// <summary>
        /// Ambushes whose enemy is gone, with the sound that goes with them. Where creatures stayed, only what is
        /// about removed people alone.
        /// </summary>
        private void DisableEvents(GameEvents group)
        {
            if (group.events == null)
                return;
            Site site = SiteOf(group.transform);
            bool stripped = site != null && site.Stripped;
            bool ambush = false;
            foreach (GameEvent one in group.events)
            {
                if (one == null || one.disabled || !(Spawns(one) ? BlocksSpawn(site, one) : IsOnlyAboutRemoved(one)))
                    continue;
                one.disabled = true;
                ambush = true;
                _events++;
            }

            if (!ambush || !stripped)
                return;
            foreach (GameEvent one in group.events)
            {
                if (one == null || one.disabled || one.type != GameEvent.Type.sound || one.soundModifyType != GameEvent.SoundModify.play)
                    continue;
                one.disabled = true;
                _sounds++;
            }
        }

        private static bool Spawns(GameEvent one)
        {
            return one.type == GameEvent.Type.spawnCharacter || one.type == GameEvent.Type.replaceCharacter
                || (one.type == GameEvent.Type.gameObject && one.gameObjectModifyType == GameEvent.GameObjectModify.spawn && TemplateOf(one) != null);
        }

        private static IEnumerable<Character> PrefabsOf(GameEvent one)
        {
            return (one.prefabList ?? new List<UnityEngine.Object>()).OfType<GameObject>().Select(prefab => prefab.GetComponent<Character>()).Where(c => c != null);
        }

        /// <summary>The object that the event copies or puts in someone's place. It may stand in the scene or be a prefab.</summary>
        private static Character TemplateOf(GameEvent one)
        {
            return one.type != GameEvent.Type.spawnCharacter && one.targetTransform != null ? one.targetTransform.GetComponent<Character>() : null;
        }

        /// <summary>Whether an event may not bring anyone to a site: people never, creatures only where they stayed.</summary>
        private static bool BlocksSpawn(Site site, GameEvent one)
        {
            List<Character> prefabs = PrefabsOf(one).ToList();
            Character template = TemplateOf(one);
            if (template != null)
                prefabs.Add(template);
            if ((template == null && IsHuman(one.spawnCharacterType)) || prefabs.Any(IsHuman))
                return true;
            return site != null && site.Stripped && (prefabs.Count == 0 ? !IsPassive(one.spawnCharacterType) : prefabs.Any(p => p.faction != Faction.animalPassive));
        }

        internal bool BlocksSpawn(Transform at, GameEvent one)
        {
            return Spawns(one) && BlocksSpawn(SiteOf(at), one);
        }

        internal bool BlocksSpawn(Transform at, CharacterType type)
        {
            if (IsHuman(type))
                return true;
            Site site = SiteOf(at);
            return site != null && site.Stripped && !IsPassive(type);
        }

        private bool IsOnlyAboutRemoved(GameEvent one)
        {
            if (one.type != GameEvent.Type.modifyCharacter && one.type != GameEvent.Type.attack && one.type != GameEvent.Type.gameObject
                && one.type != GameEvent.Type.activateGameObject_NIEUZYWAJ && one.type != GameEvent.Type.runFunction)
                return false;
            // Whatever it looks up by name only when it fires is unknown now, and finds nobody once they are gone.
            if (one.targetUniqueObjects.Count > 0 || one.locationObjects.Count > 0 || one.getTargetFromLocation)
                return false;
            List<GameObject> targets = one.targetGameObjects.Where(target => target != null).ToList();
            if (one.getTargetGameObjectsFromParent)
            {
                foreach (Transform parent in one.targetParents)
                {
                    if (parent != null)
                        targets.AddRange(parent.GetComponentsInChildren<global::CharBase>(true).Select(c => c.gameObject));
                }
            }

            return targets.Count > 0 && targets.TrueForAll(_removed.Contains);
        }

        // ---- Helpers ----

        private void Report()
        {
            Func<EncounterSiteClass, string> perClass = kind =>
            {
                List<Site> of = Sites.FindAll(site => site.Info.Class == kind);
                return kind + " " + of.Count + " (kept " + of.Count(site => site.Info.KeptNative) + ")";
            };
            _diagnostics?.RecordCheck("scene_sanitizer", "native_encounters", true,
                "removed creatures " + _creatures + ", people " + _people + ", spawn points " + _spawnPoints + ", hiding places " + _hidingPlaces
                + ", events " + _events + ", sounds " + _sounds
                + "; sites " + perClass(EncounterSiteClass.Boss) + ", " + perClass(EncounterSiteClass.Sometimes) + ", " + perClass(EncounterSiteClass.Ordinary)
                + "; types " + (_removedTypes.Count == 0 ? "none" : string.Join(", ", _removedTypes.Select(pair => pair.Key + " " + pair.Value).ToArray()))
                + "; kept " + string.Join(", ", Sites.Where(s => s.Info.KeptNative).Select(s => s.Info.Id + " " + s.Info.NativeCount + "+" + s.Residents.Count).ToArray())
                + "; seed " + WorldSeed);
        }

        private List<T> Find<T>() where T : Component
        {
            return Resources.FindObjectsOfTypeAll<T>()
                .Where(one => one != null && one.gameObject.scene.IsValid() && _isInSector(one.transform.position)).ToList();
        }

        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Native encounters: " + what + " skipped: " + ex.Message);
            }
        }
    }
}
