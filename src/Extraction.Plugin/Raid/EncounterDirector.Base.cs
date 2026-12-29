using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Inventory = global::Inventory;
    using PosType = global::PosType;

    /// <summary>
    /// The base of a faction, where all of its men live: some sleep, some guard the gates, and the rest go about their
    /// work, with their chief and their merchant. Whoever is not its enemy may walk in and trade; taking anything there makes him one.
    /// </summary>
    public sealed partial class EncounterDirector
    {
        internal const string ArmoryTargetId = "base_armory";
        internal const string BaseMerchantPrefix = "base_merchant_";
        private const string ArmoryPrefab = "Prefabs/Loot_containers/_locations/LootContainer_MetalCrate_1A";
        private const string ArmoryFallbackPrefab = "Prefabs/Loot_containers/_locations/LootContainer_MetalCrate_1B";
        private const string BaseGroupPrefix = "base/";
        private const string DogPrefab = "Dog";
        private const float BaseReach = 1500f;
        private const float ChiefLeastHealth = 170f;
        private const float ChiefHealth = 2.2f;
        private const float ChiefDamage = 1.25f;
        private const float TheftSight = 650f;
        private const float BasePollSeconds = 0.2f;
        private const float LooseDogSeconds = 0.5f;
        private const float AsleepShare = 0.25f;
        /// <summary>Share of the ordinary containers with nothing in them.</summary>
        private const float EmptyStores = 0.65f;
        private const float EmptyStoresAfterHit = 0.9f;
        private const float EmptyStoresWhenRich = 0.55f;
        private const float EmptyStoresWhenPoor = 0.85f;
        private const int BaseSeedSalt = 0x42415345;

        private readonly List<GameObject> _baseProps = new List<GameObject>();
        private readonly List<RaidCamp> _baseFires = new List<RaidCamp>();
        private List<Person> _baseMen = new List<Person>();
        private string _chiefId = string.Empty;
        private string _baseFactionId = string.Empty;
        private Vector3 _baseCenter;
        private BaseLife _baseLife;
        private Character _chief;
        private bool _hadChief;
        private readonly List<Character> _baseDogs = new List<Character>();
        private readonly List<Character> _looseDogs = new List<Character>();
        private float _looseDogTimer;
        private Inventory _armory;
        private GameObject _baseMerchant;
        private Inventory _watched;
        private int _watchedCount;
        private float _baseTimer;

        /// <summary>The faction whose base this map is, or empty.</summary>
        internal string BaseFactionId
        {
            get { return _baseFactionId; }
        }

        internal string BaseMerchantId
        {
            get { return _baseMerchant != null ? _baseFactionId : string.Empty; }
        }

        internal Vector3 BaseMerchantPosition
        {
            get { return _baseMerchant != null ? _baseMerchant.transform.position : Vector3.zero; }
        }

        /// <summary>Everybody who lives there is at home, so nobody of them is met on the way.</summary>
        private void ReserveChief()
        {
            _baseMen = new List<Person>();
            _chiefId = string.Empty;
            if (!_raid.IsBase)
                return;
            Person chief;
            BasePolicy.Residents(PluginServices.Coordinator?.CurrentProfile, _raid.HomeFactionId, out chief);
            _chiefId = chief != null ? chief.Id : string.Empty;
            _baseMen = RaidPeople.TakeAll(_raid.HomeFactionId);
        }

        /// <summary>A chief is met at his own base and nowhere else.</summary>
        private static List<string> ChiefsElsewhere(RaidDefinition raid)
        {
            var ids = new List<string>();
            foreach (FactionDescriptor faction in FactionStandingPolicy.All)
            {
                Person chief;
                BasePolicy.Residents(PluginServices.Coordinator?.CurrentProfile, faction.FactionId, out chief);
                if (chief != null && !(raid.IsBase && string.Equals(raid.HomeFactionId, faction.FactionId, StringComparison.OrdinalIgnoreCase)))
                    ids.Add(chief.Id);
            }

            return ids;
        }

        /// <summary>After everything else that comes with a map.</summary>
        internal void SpawnBase(long sessionGenerationId, Vector3 spawn, int worldSeed)
        {
            FactionCompound compound = FactionCompound.Current;
            if (sessionGenerationId != _sessionId || _raid == null || !_raid.IsBase || compound == null)
                return;
            PrepareAssault();
            _baseFactionId = FactionStandingPolicy.Find(_raid.HomeFactionId)?.FactionId ?? string.Empty;
            _baseCenter = compound.Center;
            (_sector as BiomeRaidSector)?.KeepClear(null);
            RemoveWildlife();

            WarBase state = BasePolicy.StateOf(PluginServices.Coordinator?.CurrentProfile?.War, _baseFactionId);
            _rng = new System.Random(worldSeed ^ BaseSeedSalt);
            using (new UnityRandomScope(worldSeed ^ BaseSeedSalt))
            {
                bool hostile = IsFactionHostile(_baseFactionId);
                FillStores(compound, state);
                foreach (Vector3 at in compound.Fires)
                {
                    RaidCamp fire = new RaidCamp(string.Empty, null, at, new List<Vector3>(), new System.Random(_rng.Next()));
                    fire.Build(_diagnostics, true);
                    _baseFires.Add(fire);
                }

                CompoundPost armory = compound.Plan.Posts.Find(p => p.Kind == CompoundPost.Armory);
                if (armory != null && state.ArmoryEmptyFor == 0)
                    PlaceArmory(compound.At(armory.X, armory.Z), armory.Yaw);
                CompoundPost stand = compound.Plan.Posts.Find(p => p.Kind == CompoundPost.Merchant);
                if (stand != null && !hostile)
                    PlaceBaseMerchant(compound.At(stand.X, stand.Z), stand.Yaw);

                _baseLife = new BaseLife(compound, new System.Random(_rng.Next()), StayAwake, MayDoze);
                PlacePrisoner(compound);
                int men = PopulateBase(compound);
                int dogs = 0;
                foreach (CompoundPost post in compound.Plan.Posts.Where(p => p.Kind == CompoundPost.Dog))
                {
                    Character dog = Spawn(compound.At(post.X, post.Z), DogPrefab, BaseGroupPrefix + "dogs", EncounterOrigin.BaseResident, "mutant_drop", false, false, null, _baseFactionId);
                    if (dog == null)
                        continue;
                    _baseDogs.Add(dog);
                    dogs++;
                }

                _diagnostics?.RecordCheck("base", "placed", men > 0 && men == _baseMen.Count, _baseFactionId + ": " + men + "/" + _baseMen.Count + " men, " + _baseLife.Asleep
                    + " asleep, " + dogs + " dogs, chief " + (_hadChief ? "yes" : "no") + ", armory " + (_armory != null ? "yes" : "no")
                    + ", merchant " + (_baseMerchant != null ? "yes" : "no") + ", " + compound.Stores.Count + " containers" + (hostile ? ", hostile" : string.Empty));
            }
        }

        /// <summary>The wounded and some others are in bed, gunmen stand at the gates, the rest are wherever there is something to do.</summary>
        private int PopulateBase(FactionCompound compound)
        {
            int placed = 0, healthy = _baseMen.Count(p => p.WoundedFor == 0), sleepers = Mathf.RoundToInt(healthy * AsleepShare * RaidWorldUtil.Range(_rng, 0.6f, 1.4f));
            int gates = compound.Plan.Posts.Count(p => p.Kind == CompoundPost.Gate);
            foreach (Person person in _baseMen.OrderBy(p => p.Id != _chiefId).ThenByDescending(p => PeopleRoster.IsGunman(p.Model) && p.WoundedFor == 0).ThenBy(_ => _rng.Next()))
            {
                bool isChief = person.Id == _chiefId;
                bool guards = !isChief && gates > 0 && person.WoundedFor == 0;
                bool sleeps = !isChief && !guards && (person.WoundedFor > 0 || sleepers > 0);
                BaseLife.Place place = _baseLife.Claim(isChief ? CompoundPost.Chief : guards ? CompoundPost.Gate : null, isChief, sleeps);
                if (place == null)
                    continue;
                Character man = Spawn(place.Spot, person.Model, BaseGroupPrefix + (isChief ? "chief" : guards ? "gate" : "men"), EncounterOrigin.BaseResident, "scav_drop", true,
                    PeopleRoster.IsGunman(person.Model), null, _baseFactionId, person);
                if (man == null)
                {
                    _baseLife.Leave(place);
                    continue;
                }

                placed++;
                // They live with what comes out of the woods at night.
                man.GetComponent<RaidEncounterIdentity>().MutantDamageTaken = HunterDamageShare;
                if (guards)
                    gates--;
                else if (sleeps && person.WoundedFor == 0)
                    sleepers--;
                if (isChief)
                    MakeChief(man);
                _baseLife.Add(man, place, isChief, guards, sleeps, person.WoundedFor > 0 && !isChief);
            }

            return placed;
        }

        private void MakeChief(Character man)
        {
            _chief = man;
            _hadChief = true;
            _chief.cowardiness = global::Cowardiness.never;
            man.maxHealth = Mathf.Max(ChiefLeastHealth, man.maxHealth * ChiefHealth);
            man.health = man.maxHealth;
            ArmedScavConfigurator.ScaleSkill(man, ChiefDamage, 0.8f);
            RaidEncounterIdentity identity = man.GetComponent<RaidEncounterIdentity>();
            identity.IsChief = true;
            identity.DropTierId = "transmission_cache";
        }

        /// <summary>Most hold nothing. Whoever was hit lately has little left.</summary>
        private void FillStores(FactionCompound compound, WarBase state)
        {
            WarState war = PluginServices.Coordinator?.CurrentProfile?.War;
            float share = BasePolicy.IsPoor(war, _baseFactionId) ? EmptyStoresWhenPoor : BasePolicy.IsRich(war, _baseFactionId) ? EmptyStoresWhenRich : EmptyStores;
            for (int i = 0; i < compound.Stores.Count; i++)
            {
                FactionCompound.Store store = compound.Stores[i];
                if (store.Inventory == null)
                    continue;
                bool empty = store.Tier == 3 ? state.ArmoryEmptyFor > 0
                    : store.Tier == 0 || _rng.NextDouble() < (state.HitFor > 0 ? EmptyStoresAfterHit : store.Tier == 2 ? share * 0.6f : share);
                store.Inventory.removeWhenEmpty = false;
                PluginServices.LootService.PopulateCacheInventory(store.Inventory, store.Tier >= 2 ? _raid.HighValueLootTierId : _raid.StandardLootTierId, BaseSeedSalt + 1 + i);
                if (empty)
                    store.Inventory.clear();
            }
        }

        /// <summary>A base keeps its surroundings clear, except for what does nobody any harm.</summary>
        private void RemoveWildlife()
        {
            int removed = 0;
            foreach (Character character in Resources.FindObjectsOfTypeAll<Character>())
            {
                if (character == null || !character.gameObject.scene.IsValid() || NativeEncounterStripper.IsExempt(character)
                    || character.GetComponent<RaidEncounterIdentity>() != null || character.faction == global::Faction.animalPassive
                    || character.dummy || character.fakeCharacter
                    || !_sector.IsPointInSector(character.transform.position.x, character.transform.position.z, 0f))
                    continue;
                RemoveStranger(character);
                removed++;
            }

            // They would grow back with every visit.
            int picked = 0;
            foreach (global::Item item in RaidSceneProbe.FindInSector<global::Item>(_sector, 0f))
            {
                if (item.gameObject.name.IndexOf("mushroom", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                item.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(item.gameObject);
                picked++;
            }
            _diagnostics?.RecordCheck("base", "cleared", true, removed + " creatures, " + picked + " mushrooms");
        }

        // ---- What stands there ----

        private void PlaceArmory(Vector3 spot, float yaw)
        {
            Vector3 at = Core.getYPos(spot, PosType.objects, false);
            bool fallback;
            GameObject crate = RaidWorldUtil.SpawnPrefab(ArmoryPrefab, at, "Armory", new Vector3(84f, 60f, 30f), out fallback);
            if (fallback || crate.GetComponent<Inventory>() == null)
            {
                UnityEngine.Object.Destroy(crate);
                crate = RaidWorldUtil.SpawnPrefab(ArmoryFallbackPrefab, at, "Armory", new Vector3(84f, 60f, 30f), out fallback);
            }

            Inventory inventory = crate.GetComponent<Inventory>();
            if (inventory == null)
            {
                UnityEngine.Object.Destroy(crate);
                _diagnostics?.RecordCheck("base", "armory", false, "no crate prefab");
                return;
            }

            foreach (global::InventoryRandom native in crate.GetComponentsInChildren<global::InventoryRandom>(true))
            {
                native.disabled = true;
                native.spawnedItems = true;
            }

            inventory.removeWhenEmpty = false;
            PluginServices.LootService.PopulateCacheInventory(inventory, _raid.BaseArmoryTierId, BaseSeedSalt);
            RaidWorldUtil.MakeInteractable(crate, "ARMORY", InteractionKind.BaseArmory, ArmoryTargetId, _sessionId, "ARMORY");
            _armory = inventory;
            crate.transform.rotation = Quaternion.Euler(0f, yaw, 0f) * crate.transform.rotation;
            _baseProps.Add(crate);
        }

        private void PlaceBaseMerchant(Vector3 spot, float yaw)
        {
            MerchantProfileConfig merchant = PluginServices.Catalog?.FindMerchant(_baseFactionId);
            if (merchant == null)
                return;
            try
            {
                _baseMerchant = MerchantBody.Spawn(merchant.PrefabPath, "DWX_BaseMerchant_" + merchant.MerchantId, spot, yaw, null, (what, step) =>
                {
                    try
                    {
                        step();
                    }
                    catch (Exception ex)
                    {
                        _diagnostics?.LogError("Base: " + what + " failed: " + ex);
                    }
                });
                ExtractionInteractable.EnsureSelectableProxy(_baseMerchant, InteractionKind.BaseMerchant, BaseMerchantPrefix + merchant.MerchantId,
                    _sessionId.ToString(System.Globalization.CultureInfo.InvariantCulture), "TRADE WITH " + merchant.DisplayName.ToUpperInvariant(), 45f);
                _baseProps.Add(_baseMerchant);
            }
            catch (Exception ex)
            {
                _baseMerchant = null;
                _diagnostics?.RecordCheck("base", "merchant", false, ex.Message);
            }
        }

        // ---- What the player does there ----

        internal void OnArmoryInteracted(long sessionGenerationId)
        {
            if (sessionGenerationId != _sessionId || _armory == null || _armory.open || !RaidWorldUtil.IsPlayerAlive())
                return;
            bool issued;
            if (!HasArmoryKey(out issued))
                return;
            Player player = Player.Instance;
            try
            {
                player.initiateOpenCloseInventory(_armory);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Base: opening the armory failed: " + ex.Message);
                _armory.open = false;
                return;
            }

            if (!_armory.open)
                return;
            _armory.RefreshingItems = true;
            RaidWorldUtil.Caption(_armory, "ARMORY");
            RaidWorldUtil.PlayFirstValid(_armory.transform.position, 1f, "open_drawer");
            player.deselectObject(true);
            if (issued)
            {
                CapturedFacts.BaseArmoryIssued = true;
                return;
            }

            if (CapturedFacts.BaseArmoryOpened)
                return;
            CapturedFacts.BaseArmoryOpened = true;
            PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(_baseFactionId) + " ARMORY OPENED");
            if (!IsFactionHostile(_baseFactionId))
                ProvokeFaction(_baseFactionId, "ARMORY OPENED", _armory.transform.position, BaseReach);
        }

        /// <summary>For the door in front of it.</summary>
        internal bool TryUnlockArmory()
        {
            return _baseFactionId.Length > 0 && RaidWorldUtil.IsPlayerAlive() && HasArmoryKey(out _);
        }

        /// <summary>The dead chief's, or that of an officer. Says so if there is none.</summary>
        private bool HasArmoryKey(out bool issued)
        {
            WarState war = PluginServices.Coordinator?.CurrentProfile?.War;
            bool member = DiplomacyPolicy.IsMember(war, _baseFactionId);
            bool guarded = _chief != null && _chief.alive && !_chief.dying;
            issued = !CapturedFacts.BaseChiefKilled && member && DiplomacyPolicy.IsOfficer(war) && !IsFactionHostile(_baseFactionId);
            if (!guarded || issued)
                return true;
            RaidWorldUtil.Say("KEY: " + WarPolicy.NameOf(_baseFactionId) + " CHIEF" + (member ? " OR RANK OFFICER" : string.Empty));
            return false;
        }

        /// <summary>Null if the merchant trades with the player now.</summary>
        internal string BaseTradeRefusal()
        {
            if (_baseMerchant == null)
                return "NO MERCHANT";
            return IsFactionHostile(_baseFactionId) ? WarPolicy.NameOf(_baseFactionId) + " HOSTILE" : null;
        }

        internal void AddTradeCredits(int credits, string soldInstanceId)
        {
            CapturedFacts.TradeCredits += credits;
            if (!string.IsNullOrEmpty(soldInstanceId))
                CapturedFacts.SoldInstanceIds.Add(soldInstanceId);
        }

        private void NoteChiefDeath(RaidEncounterIdentity identity)
        {
            if (!identity.IsChief)
                return;
            CapturedFacts.BaseChiefKilled = true;
            FactionCompound compound = FactionCompound.Current;
            Vector3 player;
            if (!_storms && compound != null && _baseLife != null && RaidWorldUtil.TryGetPlayerPosition(out player))
            {
                var gates = new List<Vector3>();
                foreach (CompoundPost post in compound.Plan.Posts.Where(p => p.Kind == CompoundPost.Gate))
                {
                    Vector3 at = compound.At(post.X, post.Z);
                    if (gates.All(g => RaidWorldUtil.FlatDistance(g, at) > BaseLife.GateWidth))
                        gates.Add(at);
                }

                _baseLife.CloseGates(gates, player);
            }

            PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(_baseFactionId) + " CHIEF KILLED" + (_armory != null ? "\nARMORY OPEN" : string.Empty)
                + (_storms ? string.Empty : "\nGATES HELD" + (LooseDogs() ? ", DOGS LOOSE" : string.Empty)));
        }

        /// <summary>They are the only ones there who can keep up with him.</summary>
        private bool LooseDogs()
        {
            bool any = false;
            foreach (Character dog in _baseDogs)
            {
                if (dog == null || !dog.alive || dog.dying || Player.Instance == null)
                    continue;
                _awaitingCulling.Remove(dog);
                StayAwake(dog);
                FactionCombatAdapter.SetHostileToPlayer(dog, false, null);
                dog.relentlessPursuit = true;
                dog.territorial = false;
                _looseDogs.Add(dog);
                any = true;
            }

            TickLooseDogs(LooseDogSeconds);
            return any;
        }

        /// <summary>
        /// One order is not enough: a sleeping dog only wakes up from it, a tired one goes on at a
        /// walk and one that has lost sight of him goes home.
        /// </summary>
        private void TickLooseDogs(float deltaTime)
        {
            _looseDogTimer += deltaTime;
            Player player = Player.Instance;
            if (_looseDogs.Count == 0 || _looseDogTimer < LooseDogSeconds || player == null)
                return;
            _looseDogTimer = 0f;
            _looseDogs.RemoveAll(dog => dog == null || !dog.alive || dog.dying);
            foreach (Character dog in _looseDogs)
            {
                dog.stamina = dog.maxStamina;
                if (dog.behaviour != Character.Behaviour.chasingTarget || dog.target == null)
                    dog.attackCharacter(player.transform);
            }
        }

        /// <summary>Looking into a container is no theft, taking something out of it is.</summary>
        private void TickBase(float deltaTime)
        {
            FactionCompound.Current?.Tick(deltaTime);
            _baseLife?.Tick(deltaTime, IsFactionHostile(_baseFactionId));
            TickAssault(deltaTime);
            TickPrisoner();
            TickLooseDogs(deltaTime);
            _baseTimer += deltaTime;
            if (_baseFactionId.Length == 0 || _baseTimer < BasePollSeconds)
                return;
            _baseTimer = 0f;
            Player player = Player.Instance;
            Inventory open = player != null ? player.openedItemInventory : null;
            if (open == null || open == _armory || IsFactionHostile(_baseFactionId) || !BelongsToBase(open))
            {
                _watched = null;
                return;
            }

            int count = CountItems(open);
            if (open == _watched && count < _watchedCount)
            {
                _watched = null;
                NoteTheft(open.transform.position);
                return;
            }

            _watched = open;
            _watchedCount = count;
        }

        private static int CountItems(Inventory inventory)
        {
            return inventory.getAllItems().Sum(item => Math.Max(1, item.amount));
        }

        private static bool BelongsToBase(Inventory inventory)
        {
            global::Item item = inventory.GetComponent<global::Item>();
            return !inventory.isWorkbench && inventory.GetComponentInParent<Character>() == null && inventory.GetComponentInParent<Player>() == null
                && (item == null || !item.isDroppedItem) && inventory.GetComponent<global::DeathDrop>() == null;
        }

        private void NoteTheft(Vector3 at)
        {
            bool first = !CapturedFacts.BaseTheft;
            CapturedFacts.BaseTheft = true;
            if (IsSeen(at))
            {
                _baseLife?.Call(at, PersonSpeech.Thief, true);
                ProvokeFaction(_baseFactionId, "THEFT", at, BaseReach);
            }
            else if (first)
                PluginServices.Coordinator?.NotifyContractToast("THEFT UNSEEN: REP " + BasePolicy.TheftPenalty);
        }

        /// <summary>By a man of the base who is awake.</summary>
        private bool IsSeen(Vector3 at)
        {
            return IsSeen(at, _baseFactionId);
        }

        private bool IsSeen(Vector3 at, string factionId)
        {
            return _trackedFactionCharacters.Exists(man => man != null && man.alive && !man.dying && !man.sleeping && !man.blind && man.gameObject.activeInHierarchy
                && RaidWorldUtil.FlatDistance(man.transform.position, at) <= TheftSight
                && !Physics.Linecast(man.transform.position, Player.Instance.transform.position, WallLayerMask)
                && string.Equals(man.GetComponent<RaidEncounterIdentity>()?.FactionId, factionId, StringComparison.OrdinalIgnoreCase));
        }

        private void CleanupBase()
        {
            CleanupAssault();
            CleanupPrisoner();
            foreach (GameObject prop in _baseProps)
            {
                if (prop != null)
                    UnityEngine.Object.Destroy(prop);
            }

            _baseProps.Clear();
            foreach (RaidCamp fire in _baseFires)
                fire.Remove();
            _baseFires.Clear();
            _baseLife?.Release();
            _baseLife = null;
            _baseMen = new List<Person>();
            _chiefId = string.Empty;
            _baseFactionId = string.Empty;
            _chief = null;
            _hadChief = false;
            _baseDogs.Clear();
            _looseDogs.Clear();
            _armory = null;
            _baseMerchant = null;
            _watched = null;
            _watchedCount = 0;
            _baseTimer = 0f;
        }
    }
}
