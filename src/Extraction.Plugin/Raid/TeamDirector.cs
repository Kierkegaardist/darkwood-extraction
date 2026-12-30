using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Aggressiveness = global::Aggressiveness;
    using Character = global::Character;
    using CharBase = global::CharBase;
    using Core = global::Core;
    using Inventory = global::Inventory;
    using Player = global::Player;
    using PosType = global::PosType;

    /// <summary>
    /// The player's men in the scene: the squad on a raid, everyone at home. The fighting is Darkwood's own AI; this
    /// decides where they go, whom they help and what became of them.
    /// </summary>
    internal sealed partial class TeamDirector
    {
        private const string LogTag = "Team: ";
        private const string EncounterId = "team";
        private const float TickSeconds = 0.2f;
        private const float RelationSeconds = 1f;
        private const float WalkSpeed = 3f;

        // Following.
        private const float TrailStep = 60f;
        private const int TrailLength = 40;
        private const float ArriveReach = 45f;
        /// <summary>Someone who stands where he should only moves again when his place has moved this far.</summary>
        private const float Slack = 110f;
        private const float RunDistance = 260f;
        private const float HurryDistance = 260f;
        /// <summary>The player walks 123 units per second and runs 243, they run about 185.</summary>
        private const float HurryFactor = 1.7f;
        private const float RunPace = 80f;
        private const float LeashDistance = 1100f;
        private const float BreakOffSeconds = 5f;
        private const float StuckSeconds = 2.5f;
        private const float GiveUpNear = 250f;
        private const float GiveUpNearSeconds = 5f;
        private const float GiveUpFarSeconds = 14f;
        private const float LostSeconds = 8f;
        private const float DetourSeconds = 1.8f;
        private const float PacingSeconds = 6f;
        private const float PacingReach = 100f;
        private const float PassSeconds = 4f;
        private const float PassReach = 70f;
        private const float DetourStep = 70f;
        private const int MaxDetours = 3;
        private const float RejoinDistance = 520f;
        private const float RejoinReach = 1200f;
        private static readonly Vector2[] Formation =
        {
            new Vector2(-75f, -70f), new Vector2(75f, -70f), new Vector2(0f, -140f),
            new Vector2(-130f, -140f), new Vector2(130f, -140f), new Vector2(0f, -210f)
        };

        // Fighting.
        private const float HelpDistance = 700f;
        private const float HelpBlindDistance = 320f;
        private const float NoticeDistance = 460f;
        private const float CorneredDistance = 130f;
        private const float BandageSeconds = 8f;
        private const float OrderReach = 80f;
        private const float ChoiceSeconds = 1f;
        /// <summary>Another enemy has to be this much more urgent before he turns away from the one he fights.</summary>
        private const float SwitchShare = 0.6f;
        private const int CharacterMask = 2099200;

        private static readonly Collider[] Nearby = new Collider[64];

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<TeamMate> _mates = new List<TeamMate>();
        private readonly List<Vector3> _trail = new List<Vector3>();
        /// <summary>By person: what a siege has done to the men at home so far.</summary>
        private readonly Dictionary<string, PersonFate> _fallenAtHome = new Dictionary<string, PersonFate>(StringComparer.Ordinal);
        private long _sessionId;
        private bool _raid;
        private bool _home;
        private float _timer;
        private float _relationTimer;
        private Vector3 _heading = Vector3.forward;
        private int _nextSpawnNumber;

        public TeamDirector(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        /// <summary>Everyone still in the scene, in the order in which they are counted.</summary>
        public IReadOnlyList<TeamMate> Mates
        {
            get { return _mates; }
        }

        /// <summary>The man orders go to. Null for everyone.</summary>
        public TeamMate Selected { get; private set; }

        private static TeamConfig Config
        {
            get { return PluginServices.Catalog.Team; }
        }

        // ---- coming and going ----

        /// <summary>The squad arrives with the player.</summary>
        public void BeginRaid(long sessionId, Vector3 spawn)
        {
            Cleanup();
            _sessionId = sessionId;
            _raid = true;
            _wasOut = true;
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            foreach (Person person in TeamPolicy.Squad(profile))
            {
                Vector3 spot;
                if (!TryFindPlaceNear(spawn, 60f, 200f, out spot))
                    spot = spawn;
                TeamMate mate = Spawn(person, spot);
                if (mate != null)
                    mate.Order = MateOrder.Follow;
            }

            _diagnostics?.RecordCheck("team", "squad", _mates.Count == TeamPolicy.Squad(profile).Count, _mates.Count + " men");
            PlaceMissing(profile, spawn);
        }

        public void Cleanup()
        {
            foreach (TeamMate mate in _mates)
                Remove(mate);
            _mates.Clear();
            _baseSpeed.Clear();
            _trail.Clear();
            _calm.Clear();
            _fallenAtHome.Clear();
            ForgetSights();
            Selected = null;
            Planning = false;
            Patient = null;
            _aid = 0f;
            _raid = false;
            _home = false;
            _siege = false;
            _timer = 0f;
            _relationTimer = 0f;
        }

        private static void Remove(TeamMate mate)
        {
            if (mate == null)
                return;
            // Recruits belong to the encounters, which may have destroyed them already.
            if (Singleton<global::CharacterSpawner>.Instance != null)
                Singleton<global::CharacterSpawner>.Instance.spawnedCharacters.Remove(mate.gameObject);
            mate.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(mate.gameObject);
        }

        private TeamMate Spawn(Person person, Vector3 at)
        {
            var mods = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile) ?? HideoutPerkModifiers.Default;
            TeamRank rank = TeamPolicy.Rank(Config, person);
            TeamWeapon baseGun = TeamPolicy.GunOf(Config, person);
            TeamWeapon gun = baseGun != null ? baseGun.InHandsOf(rank) : null;
            if (gun != null)
            {
                gun.Spread *= mods.SquadSpreadMultiplier;
                gun.Interval *= mods.SquadFireIntervalMultiplier;
                gun.Recover *= mods.SquadFireIntervalMultiplier;
                gun.Damage = Mathf.Max(1, Mathf.RoundToInt(gun.Damage * mods.SquadDamageMultiplier));
            }
            TeamWeapon baseMelee = TeamPolicy.MeleeOf(Config, person);
            TeamWeapon melee = baseMelee != null ? baseMelee.InHandsOf(null) : null;
            if (melee != null)
                melee.Damage = Mathf.Max(1, Mathf.RoundToInt(melee.Damage * mods.SquadDamageMultiplier));
            Character character = EncounterDirector.SpawnStationed(Player.Instance.gameObject, at, TeamPolicy.ModelFor(Config, person), _diagnostics);
            if (character == null)
                return null;
            // Darkwood's gunman would otherwise count his own health, and it only fills up when he wakes up.
            ArmedScavConfigurator.Equip(character, gun ?? melee, true, _diagnostics);
            character.maxHealth = HealthOf(person);
            character.health = character.maxHealth;
            RaidEncounterIdentity identity = RaidEncounterIdentity.Attach(
                character, _sessionId, EncounterId, "team/" + person.Id + "/" + _nextSpawnNumber++, EncounterOrigin.DaytimePatrol,
                EncounterLootPolicy.DenyAll, RaidEncounterIdentity.ScavCategory, string.Empty);
            TeamMate mate = Enlist(character, identity);
            mate.Person = person;
            mate.Weapon = gun;
            mate.Melee = melee;
            mate.Rounds = person.Rounds;
            mate.Bandages = person.Bandages;
            TakeRules(mate);
            RaidPeople.Enlist(character, identity, person);
            if (gun != null)
                mate.Carry(WeaponStance.OfModel(melee?.Model ?? PeopleRoster.GunmanModel, melee?.TypeId,
                    Mathf.RoundToInt((melee?.Damage ?? ArmedScavConfigurator.GunmanFistDamage) * RaidPeople.MeleeSkill(person)), melee?.PartsOn ?? new WeaponPart[0]));
            return mate;
        }

        private static float HealthOf(Person person)
        {
            return Config.Health * TeamPolicy.Rank(Config, person).Health
                * TeamPolicy.HealthFactor(PluginServices.Catalog.Furniture, PluginServices.Coordinator?.CurrentProfile, person);
        }

        private static void TakeRules(TeamMate mate)
        {
            mate.Fire = mate.Person.Fire;
            mate.Targets = mate.Person.GunTargets;
            mate.LastResort = mate.Person.LastResort;
            mate.UnleashedUntil = 0f;
        }

        private const float WalkingWidth = 36f;

        private TeamMate Enlist(Character character, RaidEncounterIdentity identity)
        {
            identity.IsTeammate = true;
            identity.KillCreditEligible = false;
            identity.MutantDamageTaken = 1f;
            TeamMate mate = character.gameObject.AddComponent<TeamMate>();
            mate.Character = character;
            mate.Identity = identity;
            mate.LastPosition = character.transform.position;
            // They open doors, but leave the player's barricades and furniture alone.
            character.canAttackDoor = false;
            character.canOpenDoor = true;
            character.territorial = false;
            character.enemyInSightCounterTarget = Mathf.Min(character.enemyInSightCounterTarget, 0.6f);
            character.maxStamina = Mathf.Max(character.maxStamina, 1000f);
            character.stamina = character.maxStamina;
            // The map of ways leaves 40 for a gap, his shoulders are 51 wide. Hits have a collider of their own.
            if (character.GetComponent<Collider>() is CapsuleCollider shoulders)
                shoulders.height = Mathf.Min(shoulders.height, WalkingWidth);
            LetThrough(mate, true);

            _baseSpeed[character] = character.chaseSpeed;
            _mates.Add(mate);
            UpdateRelations(mate);
            return mate;
        }

        /// <summary>They would block the player and each other in doorways.</summary>
        private void LetThrough(TeamMate mate, bool passes)
        {
            Collider body = mate.GetComponent<Collider>();
            if (body == null || !body.enabled || Player.Instance == null)
                return;
            foreach (Collider other in _mates.Where(one => one != null && one != mate).Select(one => one.GetComponent<Collider>()).Concat(Player.Instance.GetComponentsInChildren<Collider>()))
            {
                if (other != null && other.enabled && !other.isTrigger)
                    Physics.IgnoreCollision(body, other, passes);
            }
        }

        private readonly Dictionary<Character, float> _baseSpeed = new Dictionary<Character, float>();

        // ---- recruits ----

        public string FindRecruitRefusal(RaidEncounterIdentity identity)
        {
            List<TeamMate> joining = _mates.FindAll(mate => mate.Recruited && mate.IsUp);
            return TeamPolicy.FindRecruitRefusal(PluginServices.Catalog, PluginServices.Coordinator?.CurrentProfile,
                joining.Count, (int)(OwedToRecruits - Spendable), PriceOf(identity));
        }

        /// <summary>What those who are on their way home with the player cost him once they are there.</summary>
        internal int OwedToRecruits
        {
            get { return _mates.Where(mate => mate != null && mate.Recruited && mate.IsUp).Sum(mate => mate.RecruitPrice); }
        }

        /// <summary>What trade during this raid has brought in, or cost if below 0.</summary>
        private static int Spendable
        {
            get { return (PluginServices.Encounters as EncounterDirector)?.CapturedFacts.TradeCredits ?? 0; }
        }

        internal string PriceText(RaidEncounterIdentity identity)
        {
            int price = PriceOf(identity);
            return price > 0 ? price + " CR" : "FREE";
        }

        private static int PriceOf(RaidEncounterIdentity identity)
        {
            return TeamPolicy.PriceOf(Config, identity.Person, identity.Helped);
        }

        /// <summary>From now on he follows the player, with what he has. He joins if both get out.</summary>
        public void Adopt(Character character, RaidEncounterIdentity identity)
        {
            int price = PriceOf(identity);
            float health = character.health / Mathf.Max(1f, character.maxHealth);
            TeamMate mate = Enlist(character, identity);
            mate.Person = identity.Person;
            mate.Recruited = true;
            mate.RecruitPrice = price;
            mate.Order = MateOrder.Follow;
            character.maxHealth = Mathf.Max(character.maxHealth, Config.Health);
            character.health = character.maxHealth * health;
            character.target = null;
            PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + " FOLLOWS  \u2022  JOINS ON EXTRACT" + (price > 0 ? "  \u2022  " + price + " CR" : string.Empty));
        }

        /// <summary>His faction has sent him along for this raid.</summary>
        public void Accompany(Character character, RaidEncounterIdentity identity, bool fresh = true)
        {
            float health = fresh ? 1f : character.health / Mathf.Max(1f, character.maxHealth);
            TeamMate mate = Enlist(character, identity);
            mate.Person = identity.Person;
            mate.Escort = true;
            mate.Order = MateOrder.Follow;
            character.maxHealth = Mathf.Max(character.maxHealth, Config.Health);
            character.health = character.maxHealth * health;
        }

        // ---- what became of them ----

        public void OnDeath(TeamMate mate)
        {
            if (mate == null || !_mates.Remove(mate))
                return;
            if (Selected == mate)
                Selected = null;
            PluginServices.Coordinator?.NotifyContractToast("KILLED: " + mate.Person.Name);
            _diagnostics?.LogInfo(LogTag + mate.Person.Name + " died, " + mate.Shots + " shots, " + mate.Kills + " kills.");
            if (_raid)
            {
                Note(mate, RaidPeople.FateOf(mate.Identity), true);
                List<SerializedItem> gear = GearOf(mate);
                EncounterDropService drops = PluginServices.Drops as EncounterDropService;
                mate.Identity.RemoveNativeLoot();
                if (drops != null && !drops.FillPerson(mate.Identity.SpawnId, mate.Character, gear))
                    drops.SpawnGearPouch(_sessionId, mate.Identity.SpawnId, gear, mate.transform.position);
            }
            else if (_siege)
            {
                PersonFate fate = new PersonFate { PersonId = mate.Person.Id };
                Note(mate, fate, true);
                _fallenAtHome[mate.Person.Id] = fate;
            }

            // The body stays, but it is nobody's any more.
            UnityEngine.Object.Destroy(mate);
        }

        /// <summary>He goes his own way before the raid is over. What he has done until then counts.</summary>
        internal void Dismiss(TeamMate mate)
        {
            if (mate == null || !_mates.Remove(mate))
                return;
            if (Selected == mate)
                Selected = null;
            PersonFate fate = RaidPeople.FateOf(mate.Identity);
            Note(mate, fate, false);
            // His bag goes with him, not home with the player.
            fate?.Carried.Clear();
            mate.Identity.IsTeammate = false;
            mate.Identity.KillCreditEligible = true;
            LetThrough(mate, false);
            UnityEngine.Object.Destroy(mate);
        }

        private static List<SerializedItem> GearOf(TeamMate mate)
        {
            List<SerializedItem> gear = new List<SerializedItem>(mate.Identity.Carried);
            if (mate.Bandages > 0)
                gear.Add(new SerializedItem { TypeId = Config.BandageTypeId, Amount = mate.Bandages, Durability = -1f });
            SerializedItem melee = mate.IsGuest ? null : TeamPolicy.MeleeItemOf(Config, mate.Person);
            if (melee != null)
                gear.Add(melee.Clone());
            if (mate.IsGuest)
                gear.AddRange(OwnWeapon.Take(mate.Character, mate.Identity));
            if (mate.IsGuest || mate.Weapon == null || mate.Person.Weapon == null)
                return gear;
            SerializedItem weapon = mate.Person.Weapon.Clone();
            gear.Add(weapon);
            gear.AddRange(AmmoPolicy.Unload(PluginServices.Catalog, mate.Weapon, mate.Rounds, weapon));
            return gear;
        }

        private static void Note(TeamMate mate, PersonFate fate, bool dead)
        {
            if (fate == null)
                return;
            fate.Dead |= dead;
            fate.Shots = mate.Shots + mate.RoundsGiven;
            fate.Kills = mate.Kills;
            fate.FoundRounds = mate.FoundRounds;
            fate.BandagesUsed = mate.BandagesUsed;
            fate.RoundsGiven = mate.RoundsGiven;
            fate.Aid = mate.Aid;
            fate.WentDown = mate.WasDown;
            fate.Carried = dead ? new List<SerializedItem>() : mate.Identity.Carried.ConvertAll(item => item.Clone());
            fate.Recruited = mate.Recruited;
            fate.Escort = mate.Escort;
            fate.Rescued = mate.Rescued;
            fate.RecruitPrice = mate.RecruitPrice;
            fate.OwnWeapon = mate.Recruited ? OwnWeapon.TypeOf(mate.Character) ?? string.Empty : string.Empty;
            fate.OwnWeaponParts = mate.Recruited ? OwnWeapon.UpgradesNow(mate.Character) : new List<string>();
            fate.Wounded = !dead && GroupReactions.FallsBack(mate.Character.health, mate.Character.maxHealth);
        }

        /// <summary>Into the raid's facts, before they are saved.</summary>
        public void ReportRaid()
        {
            foreach (TeamMate mate in _raid ? _mates : new List<TeamMate>())
            {
                if (mate != null && mate.IsUp && !mate.Missing)
                    Note(mate, RaidPeople.FateOf(mate.Identity), false);
            }
        }

        /// <summary>For the siege's ledger. Null when there is nobody.</summary>
        public List<PersonFate> SnapshotFates()
        {
            if (!_home)
                return null;
            List<PersonFate> fates = new List<PersonFate>(_fallenAtHome.Values);
            foreach (TeamMate mate in _mates)
            {
                if (mate == null || !mate.IsUp || mate.Lying)
                    continue;
                PersonFate fate = new PersonFate { PersonId = mate.Person.Id };
                Note(mate, fate, false);
                fates.Add(fate);
            }

            return fates;
        }

        // ---- orders ----

        private IEnumerable<TeamMate> Ordered()
        {
            return _mates.Where(mate => mate != null && mate.IsUp && !mate.Lying && !mate.Down && (Selected == null || Selected == mate));
        }

        /// <summary>Attack whoever is there, else go there and hold.</summary>
        public void OrderTo(Vector3 point)
        {
            if (Planning)
            {
                PlanTo(point);
                return;
            }

            DropPlans(Ordered());
            foreach (TeamMate mate in Ordered())
                mate.NextCoverAt = Time.time + OrderedSeconds;
            Character victim = FindVictim(point);
            TeamMate porter = victim == null ? FindBag(point) : null;
            if (porter != null)
            {
                DropBag(porter);
                return;
            }

            Inventory container = victim == null ? FindContainer(point) : null;
            if (container != null)
            {
                OrderSearch(container, Ordered().ToList());
                return;
            }

            int number = 0;
            List<TeamMate> sent = new List<TeamMate>();
            Player player = Player.Instance;
            TeamMate gunner = victim == null ? OrderToPost(point) : null;
            foreach (TeamMate mate in Ordered().ToList())
            {
                EndBreakOff(mate);
                mate.Nurses = false;
                if (victim != null)
                {
                    Attack(mate, victim, AttackWith.Rules);
                    continue;
                }

                if (mate == gunner)
                    continue;
                mate.Container = null;
                mate.PostId = null;
                mate.Order = MateOrder.Go;
                mate.Spot = SpreadOut(point, number++);
                mate.View = mate.Spot - (player != null ? player.transform.position : mate.transform.position);
                mate.Settled = false;
                sent.Add(mate);
            }
            if (player != null)
                SplitSectors(sent, point - player.transform.position);
        }

        private void Halt(bool hold)
        {
            DropPlans(Ordered());
            foreach (TeamMate mate in Ordered().ToList())
            {
                mate.Nurses = false;
                mate.Victim = null;
                mate.Container = null;
                mate.PostId = null;
                mate.Settled = false;
                EndBreakOff(mate);
                mate.NextCoverAt = Time.time + OrderedSeconds;
                if (hold)
                {
                    mate.Order = MateOrder.Hold;
                    mate.Spot = mate.transform.position;
                    mate.View = Facing(mate.Character);
                }
                else
                {
                    mate.Order = MateOrder.Follow;
                    if (IsFighting(mate.Character))
                        BreakOff(mate);
                }
            }

            if (hold && Player.Instance != null)
                SplitSectors(Ordered().ToList(), Facing(Player.Instance.transform));
        }

        /// <summary>Men who hold together look in different directions: one to the front, the others share the rest.</summary>
        private static void SplitSectors(List<TeamMate> men, Vector3 front)
        {
            front.y = 0f;
            if (men.Count < 2 || front.sqrMagnitude < 0.01f)
                return;
            Vector3 middle = men.Aggregate(Vector3.zero, (sum, mate) => sum + mate.Spot) / men.Count;
            men.RemoveAll(mate => RaidWorldUtil.FlatDistance(mate.Spot, middle) > SectorReach);
            List<TeamMate> left = men.ToList();
            for (int i = 0; i < men.Count && men.Count > 1; i++)
            {
                Vector3 sector = Quaternion.Euler(0f, i * 360f / men.Count, 0f) * front.normalized;
                TeamMate best = left.OrderByDescending(mate => Vector3.Dot(sector, mate.Spot - middle)).First();
                left.Remove(best);
                best.View = sector;
            }
        }

        private static Vector3 Facing(Character character)
        {
            return Facing(character.transform);
        }

        private static Vector3 Facing(Transform body)
        {
            Vector3 view = body.up;
            view.y = 0f;
            return view;
        }

        private static Character FindVictim(Vector3 point)
        {
            Character best = null;
            float bestDistance = OrderReach;
            int count = Physics.OverlapSphereNonAlloc(point, OrderReach, Nearby, CharacterMask);
            for (int i = 0; i < count; i++)
            {
                Character one = Nearby[i] != null ? Nearby[i].GetComponentInParent<Character>() : null;
                if (one == null || !one.alive || one.dying || one.npc != null || TeamMate.Of(one) != null)
                    continue;
                float distance = RaidWorldUtil.FlatDistance(one.transform.position, point);
                if (distance >= bestDistance)
                    continue;
                bestDistance = distance;
                best = one;
            }

            return best;
        }

        private const float SectorReach = 260f;

        private static Vector3 SpreadOut(Vector3 point, int number)
        {
            for (int i = 0; i < 12 && number > 0; i++)
            {
                float angle = (number * 2.1f) + i * 0.52f;
                Vector3 spot = point + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 75f;
                if (IsOpen(point, spot))
                    return spot;
            }

            return Core.isPointWalkable(point) ? point : OnGround(Core.getWalkablePointAround(point), point);
        }

        // ---- every tick ----

        public void Tick(float deltaTime)
        {
            if (_mates.Count == 0 || !_raid && !_home)
                return;
            _timer += deltaTime;
            _relationTimer += deltaTime;
            if (_timer < TickSeconds)
                return;
            float elapsed = _timer;
            _timer = 0f;
            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            Measure(player, elapsed);
            LeaveTrail(player);
            LookOut(player);
            TickMeal();
            bool relations = _relationTimer >= RelationSeconds;
            if (relations)
                _relationTimer = 0f;

            for (int i = _mates.Count - 1; i >= 0; i--)
            {
                TeamMate mate = _mates[i];
                if (mate == null || mate.Character == null)
                {
                    _mates.RemoveAt(i);
                    continue;
                }

                if (!mate.IsUp || mate.Lying)
                    continue;
                try
                {
                    if (mate.Down)
                    {
                        TickDown(mate, elapsed);
                        continue;
                    }
                    if (relations)
                        UpdateRelations(mate);
                    if (mate.AtRest)
                    {
                        Heal(mate, elapsed, false);
                        TickRest(mate);
                        continue;
                    }
                    TickMate(mate, i, elapsed, player);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError(LogTag + mate.Person.Name + ": " + ex.Message);
                }
            }
        }

        private void TickMate(TeamMate mate, int index, float elapsed, Vector3 player)
        {
            Character character = mate.Character;
            character.stamina = character.maxStamina;
            mate.Watches = null;
            mate.CleansNow = false;
            TickWounds(mate, elapsed);
            TickPlan(mate);
            TickPost(mate);
            if (_home)
                KeepToDoors(mate);
            TickFlank(mate);
            if (mate.BreakOffUntil > 0f && (Time.time >= mate.BreakOffUntil || !mate.EscapeTo.HasValue && RaidWorldUtil.FlatDistance(player, mate.transform.position) < 160f
                || mate.EscapeTo.HasValue && !mate.Hurt && mate.Flank.Count == 0))
                EndBreakOff(mate);
            bool runs = mate.BreakOffUntil > 0f;
            bool cornered = (runs || mate.Hurt) && IsCornered(mate);
            if (mate.Hurt && !cornered && (!runs || !mate.EscapeTo.HasValue || IsFound(mate)) && TryTakeCover(mate))
                runs = true;
            if (cornered && runs)
            {
                EndBreakOff(mate);
                runs = false;
            }

            if (mate.Hurt && !runs && !cornered && !mate.HasLoadedGun && mate.Order != MateOrder.Hold && mate.Order != MateOrder.Attack && RaidWorldUtil.FlatDistance(player, mate.transform.position) > 200f)
            {
                BreakOff(mate);
                runs = true;
            }

            if (mate.Order == MateOrder.Attack && (mate.Victim == null || !mate.Victim.alive || mate.Victim.dying))
            {
                mate.Order = mate.OrderBefore;
                mate.Victim = null;
                mate.Settled = false;
            }

            if (mate.Order == MateOrder.Attack && mate.Flank.Count == 0 && character.target != mate.Victim.transform && !character.attacking)
                character.attackCharacter(mate.Victim.transform);
            Character prey = character.target != null && mate.Order != MateOrder.Attack ? character.target.GetComponent<Character>() : null;
            if (prey != null && !character.attacking && (!prey.alive || LeaveAlone(prey)))
            {
                character.target = null;
                character.superTarget = null;
                character.setBehaviour(Character.Behaviour.idle);
            }

            if (!runs && !IsFighting(character))
                Help(mate);
            ChooseWeapon(mate);
            if (!runs && IsFighting(character))
            {
                mate.StopHelping();
                mate.StopSharing();
                Fight(mate, player);
                return;
            }

            character.dontMoveTemporary = false;
            Vector3 spot = mate.Spot;
            Vector3 view = mate.View;
            bool run = runs;
            Vector3 patientSpot, patientView;
            if (!runs && TryNurse(mate, elapsed, player, out patientSpot, out patientView))
            {
                Walk(mate, patientSpot, patientView, true, elapsed, player);
                return;
            }
            if (!runs && !mate.Hurt && (TryHelpUp(mate, elapsed, out patientSpot, out patientView) || TryShare(mate, elapsed, out patientSpot, out patientView)))
            {
                Walk(mate, patientSpot, patientView, true, elapsed, player);
                return;
            }
            if (runs && mate.EscapeTo.HasValue)
            {
                Walk(mate, mate.EscapeTo.Value, mate.EscapeView, true, elapsed, player);
                return;
            }

            switch (mate.Order)
            {
                case MateOrder.Follow:
                    spot = FormationSpot(index, player);
                    view = Watch(mate, mate.transform.position - player);
                    break;
                case MateOrder.Go:
                    run = true;
                    if (RaidWorldUtil.FlatDistance(mate.transform.position, spot) <= ArriveReach)
                    {
                        mate.Order = MateOrder.Hold;
                    }
                    else if (IsBarred(mate, elapsed))
                    {
                        mate.Order = MateOrder.Hold;
                        mate.Spot = spot = mate.transform.position;
                    }

                    break;
                case MateOrder.Hold:
                    view = Watch(mate, view);
                    break;
                case MateOrder.Loot:
                    if (!TickLoot(mate, elapsed))
                    {
                        EndLoot(mate);
                        return;
                    }

                    run = RaidWorldUtil.FlatDistance(mate.transform.position, mate.Spot) > RunDistance;
                    spot = mate.Spot;
                    view = mate.View;
                    break;
                case MateOrder.Home:
                    TickHome(mate, out spot, out view, out run);
                    break;
            }

            Walk(mate, spot, view, run, elapsed, player);
        }

        private void TickWounds(TeamMate mate, float elapsed)
        {
            Character character = mate.Character;
            bool fights = IsFighting(character);
            if (mate.WasHit() && RuleOf(mate) == FireRule.Hold)
                mate.Say("UNDER ATTACK", ReportSeconds);
            Heal(mate, elapsed, fights);
            if (mate.WantsBandage)
            {
                mate.QuietFor = fights ? 0f : mate.QuietFor + elapsed;
                if (NeedsBandage(mate) && mate.QuietFor < OrderedBandageSeconds * RaidPeople.BandageTime(mate.Identity))
                    return;
                if (NeedsBandage(mate))
                {
                    mate.UseBandage();
                    Dress(mate);
                }
                mate.WantsBandage = false;
                return;
            }
            if (mate.MendFor > 0f || !GroupReactions.FallsBack(character.health, character.maxHealth))
            {
                mate.Hurt = false;
                return;
            }

            if (!mate.Hurt)
            {
                mate.Hurt = true;
                mate.QuietFor = 0f;
                PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + ": WOUNDED");
            }

            mate.QuietFor = fights ? 0f : mate.QuietFor + elapsed;
            if (!mate.HasBandage || mate.QuietFor < BandageSeconds * RaidPeople.BandageTime(mate.Identity))
                return;
            mate.UseBandage();
            Dress(mate);
        }

        private static bool IsFighting(Character character)
        {
            return character.attacking || character.behaviour == Character.Behaviour.chasingTarget || character.behaviour == Character.Behaviour.escaping
                || character.target != null && character.target.GetComponent<CharBase>() != null && character.behaviour == Character.Behaviour.listening;
        }

        /// <summary>A gunman with a clear shot stands and fires instead of running into the enemy's arms.</summary>
        private void Fight(TeamMate mate, Vector3 player)
        {
            Character character = mate.Character;
            float speed;
            if (_baseSpeed.TryGetValue(character, out speed))
                character.chaseSpeed = speed;
            mate.Settled = false;
            if (character.target == null)
            {
                character.dontMoveTemporary = false;
                // Darkwood lets him stare at the dead for a while.
                if (!character.attacking && character.behaviour == Character.Behaviour.chasingTarget)
                    character.setBehaviour(Character.Behaviour.idle);
                return;
            }

            Vector3 here = mate.transform.position;
            float distance = RaidWorldUtil.FlatDistance(here, character.target.position);
            // While he is told to stay close he does not chase anyone across the woods.
            Character foe = character.target.GetComponent<Character>();
            bool letsGo = RuleOf(mate) == FireRule.Hold && mate.Order != MateOrder.Attack && distance > CorneredDistance * 1.5f && (foe == null || !IsOpened(foe));
            if (mate.UnleashedUntil > Time.time)
                mate.UnleashedUntil = Time.time + UnleashedSeconds;
            if (letsGo && !character.attacking)
            {
                CeaseFire(mate);
                return;
            }
            bool strays = mate.Order == MateOrder.Follow && RaidWorldUtil.FlatDistance(here, player) > LeashDistance
                || mate.Order == MateOrder.Hold && RaidWorldUtil.FlatDistance(here, mate.Spot) > LeashDistance * 0.6f
                || mate.Order == MateOrder.Home && StraysFromHome(mate, foe, here, character.target.position, distance);
            if (strays && (distance > 150f || mate.Order == MateOrder.Home))
            {
                BreakOff(mate);
                return;
            }

            if (mate.Order != MateOrder.Attack && !character.attacking && Time.time >= mate.NextChoiceAt)
            {
                mate.NextChoiceAt = Time.time + ChoiceSeconds;
                Character now = character.target.GetComponent<Character>();
                Help(mate, now == null ? float.PositiveInfinity : Priority(mate, now, distance) * SwitchShare);
                if (character.target == null)
                    return;
                distance = RaidWorldUtil.FlatDistance(here, character.target.position);
            }

            if (TickSuppress(mate, distance))
                return;
            bool clear = TeamPatches.CanAttackTargetPatch.HasLineOfFire(character, character.target);
            bool peeks = TryPeek(mate, foe, distance);
            // He does not leave his cover until someone is upon him.
            character.dontMoveTemporary = peeks || mate.AimsGun && (IsAtPost(mate) || mate.AtStation && mate.Order == MateOrder.Home && RaidWorldUtil.FlatDistance(here, mate.Spot) < PostReach) && distance > (clear ? mate.Weapon.MinRange : PostHoldDistance)
                || StepsBack(mate, distance, clear)
                || mate.AimsGun && clear && distance < mate.Weapon.Range * 0.8f && distance > mate.Weapon.MinRange + 60f;
            // On his way to a better spot he has to look where he goes.
            if (peeks || clear && (character.dontMoveTemporary || (character.attacking && mate.AimsGun) || distance < 200f))
                mate.Watches = character.target;
        }

        private static void BreakOff(TeamMate mate)
        {
            Character character = mate.Character;
            mate.BreakOffUntil = Time.time + (mate.Order == MateOrder.Home ? HomeBreakOffSeconds : BreakOffSeconds);
            mate.EscapeTo = null;
            mate.Flank.Clear();
            mate.Settled = false;
            // Neutral men see their enemies and leave them alone.
            character.aggressiveness = Aggressiveness.neutral;
            character.target = null;
            character.superTarget = null;
            character.dontMoveTemporary = false;
            if (character.behaviour != Character.Behaviour.walking && character.behaviour != Character.Behaviour.running)
                character.setBehaviour(Character.Behaviour.idle);
        }

        /// <summary>Whoever is within reach of an enemy defends himself, however badly he is hurt.</summary>
        private bool IsCornered(TeamMate mate)
        {
            Vector3 here = mate.transform.position;
            int count = Physics.OverlapSphereNonAlloc(here, CorneredDistance, Nearby, CharacterMask);
            for (int i = 0; i < count; i++)
            {
                Character one = Nearby[i] != null ? Nearby[i].GetComponent<Character>() : null;
                if (one != null && one.alive && !one.dying && one.npc == null && TeamMate.Of(one) == null && TeamMate.IsOwnSide(one.target)
                    && !Physics.Linecast(here, one.transform.position, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore)
                    && !(mate.Order == MateOrder.Home && StraysFromHome(mate, one, here, one.transform.position, RaidWorldUtil.FlatDistance(here, one.transform.position))))
                    return true;
            }

            return false;
        }

        private static void EndBreakOff(TeamMate mate)
        {
            mate.Flank.Clear();
            if (mate.BreakOffUntil <= 0f)
                return;
            mate.BreakOffUntil = 0f;
            mate.EscapeTo = null;
            mate.Settled = false;
            mate.Character.aggressiveness = Aggressiveness.attackOnSight;
        }

        /// <summary>
        /// Whoever is after the player or one of his men is everyone's enemy, whatever side he is on. An enemy nearby is
        /// noticed from any side.
        /// </summary>
        private void Help(TeamMate mate, float mostUrgent = HelpDistance)
        {
            Vector3 here = mate.transform.position;
            Character best = null;
            float bestDistance = mostUrgent;
            int count = Physics.OverlapSphereNonAlloc(here, HelpDistance, Nearby, CharacterMask);
            for (int i = 0; i < count; i++)
            {
                Character one = Nearby[i] != null ? Nearby[i].GetComponent<Character>() : null;
                if (one == null || !one.alive || one.dying || one.npc != null || one.invisible || TeamMate.Of(one) != null)
                    continue;
                if (LeaveAlone(one) && one != mate.Victim)
                    continue;
                float distance = RaidWorldUtil.FlatDistance(here, one.transform.position);
                bool attacksUs = one.target != null && one.behaviour == Character.Behaviour.chasingTarget && TeamMate.IsOwnSide(one.target) || IsOpened(one);
                if (mate.Order != MateOrder.Attack && !FirePolicy.MayFight(RuleOf(mate), attacksUs, IsOpened(one), distance <= CorneredDistance) || IsHelpless(mate, one, distance))
                    continue;
                if (!attacksUs && (!(_siege && Security?.Sees(one) == true) && distance > (MayShoot(mate, one) ? Mathf.Max(NoticeDistance, mate.Weapon.Range) : NoticeDistance) || !FactionCombatAdapter.IsEnemy(mate.Character, one)))
                    continue;
                float priority = Priority(mate, one, distance);
                if (priority >= bestDistance || (!attacksUs || distance > HelpBlindDistance)
                    && Physics.Linecast(here, one.transform.position, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore)
                    || mate.Order == MateOrder.Home && StraysFromHome(mate, one, here, one.transform.position, distance))
                    continue;
                bestDistance = priority;
                best = one;
            }

            if (best != null && (mate.Character.target != best.transform || !IsFighting(mate.Character)))
                mate.Character.attackCharacter(best.transform);
        }

        /// <summary>
        /// Game that only defends itself, a deer for one. Nobody wastes a round on it until it attacks or the player
        /// orders it.
        /// </summary>
        private bool LeaveAlone(Character one)
        {
            bool calm = one.aggressiveness != Aggressiveness.attackOnSight && one.aggressiveness != Aggressiveness.stalker
                && one.behaviour != Character.Behaviour.chasingTarget && !RaidEncounterIdentity.IsHumanPrefab(one.name.Replace("(Clone)", string.Empty))
                && !_mates.Exists(mate => mate != null && mate.Victim == one);
            if (calm && !one.ignoreMe)
            {
                one.ignoreMe = true;
                _calm.Add(one);
            }
            else if (!calm && _calm.Remove(one))
            {
                one.ignoreMe = false;
            }

            return calm;
        }

        private readonly HashSet<Character> _calm = new HashSet<Character>();

        private void UpdateRelations(TeamMate mate)
        {
            EncounterDirector encounters = _raid ? PluginServices.Encounters as EncounterDirector : null;
            FactionCombatAdapter.ConfigureTeammate(mate.Character, faction => encounters == null || encounters.IsHostileFaction(faction),
                encounters != null && encounters.HasHostileOutsiders());
            if (mate.BreakOffUntil > 0f || Restrained(mate) && !IsFighting(mate.Character))
                mate.Character.aggressiveness = Aggressiveness.neutral;
            else if (mate.Character.aggressiveness == Aggressiveness.neutral)
                mate.Character.aggressiveness = Aggressiveness.attackOnSight;
        }

        // ---- walking ----

        private void LeaveTrail(Vector3 player)
        {
            Vector3 last = _trail.Count > 0 ? _trail[_trail.Count - 1] : player - _heading * TrailStep * 2f;
            if (RaidWorldUtil.FlatDistance(last, player) < TrailStep)
                return;
            Vector3 way = player - last;
            way.y = 0f;
            _heading = Vector3.Slerp(_heading, way.normalized, 0.6f).normalized;
            _trail.Add(player);
            if (_trail.Count > TrailLength)
                _trail.RemoveAt(0);
        }

        /// <summary>His place behind the player, or in the player's footsteps where there is no room beside them.</summary>
        private Vector3 FormationSpot(int index, Vector3 player)
        {
            Vector2 place = PlaceOf(index);
            Vector3 right = new Vector3(_heading.z, 0f, -_heading.x);
            Vector3 spot = player + right * place.x + _heading * place.y;
            // Where the player will be by the time he gets there.
            Vector3 ahead = spot + _pace * LeadSeconds;
            if (_pace.sqrMagnitude > 1f && IsOpen(player, ahead))
                return ahead;
            if (IsOpen(player, spot))
                return spot;
            int back = _trail.Count - 1 - Mathf.CeilToInt((index + 1) * 75f / TrailStep);
            Vector3 step = back >= 0 ? _trail[back] : _trail.Count > 0 ? _trail[0] : player;
            // Footsteps from before the player was moved lead away from him.
            return RaidWorldUtil.FlatDistance(step, player) > (index + 3) * 75f + TrailStep ? player : step;
        }

        private static bool IsOpen(Vector3 from, Vector3 to)
        {
            return Core.isPointWalkable(to) && !Physics.Linecast(from, to, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore);
        }

        private static Vector3 OnGround(Vector3 found, Vector3 otherwise)
        {
            return found == Vector3.zero ? otherwise : found;
        }

        /// <summary>He walks up and down in a gap that is on the map but too narrow for him: he squeezes past the furniture.</summary>
        private static void Squeeze(TeamMate mate, Vector3 here)
        {
            if (mate.Passed.Count > 0 && Time.time >= mate.PassUntil)
                SetPassing(mate, false);
            if (mate.Settled || RaidWorldUtil.FlatDistance(here, mate.Anchor) > PacingReach)
            {
                mate.Anchor = here;
                mate.AnchorAt = Time.time;
                return;
            }

            if (Time.time - mate.AnchorAt < PacingSeconds)
                return;
            mate.AnchorAt = Time.time;
            SetPassing(mate, false);
            foreach (Collider one in Physics.OverlapSphere(here, PassReach, 1 << LayerMask.NameToLayer("Furniture"), QueryTriggerInteraction.Ignore))
                mate.Passed.Add(one);
            mate.PassUntil = Time.time + PassSeconds;
            SetPassing(mate, true);
        }

        private static void SetPassing(TeamMate mate, bool passes)
        {
            Collider[] own = mate.GetComponentsInChildren<Collider>();
            foreach (Collider one in mate.Passed)
            {
                foreach (Collider body in own)
                {
                    if (one != null && one.enabled && body.enabled)
                        Physics.IgnoreCollision(body, one, passes);
                }
            }

            if (!passes)
                mate.Passed.Clear();
        }

        /// <summary>He gets no closer to where he was sent: the place he has reached has to do.</summary>
        private static bool IsBarred(TeamMate mate, float elapsed)
        {
            float distance = RaidWorldUtil.FlatDistance(mate.transform.position, mate.Spot);
            if (mate.GoesTo != mate.Spot || distance < mate.ClosestToSpot - 10f)
            {
                mate.GoesTo = mate.Spot;
                mate.ClosestToSpot = distance;
                mate.NoCloserFor = 0f;
                return false;
            }

            mate.NoCloserFor += elapsed;
            bool near = mate.ClosestToSpot < GiveUpNear;
            if (mate.NoCloserFor < (near ? GiveUpNearSeconds : GiveUpFarSeconds))
                return false;
            mate.GoesTo = Vector3.zero;
            mate.NoCloserFor = 0f;
            if (!near)
                mate.Say("NO WAY", ReportSeconds);
            return true;
        }

        private void Walk(TeamMate mate, Vector3 spot, Vector3 view, bool run, float elapsed, Vector3 player)
        {
            Character character = mate.Character;
            Vector3 here = mate.transform.position;
            float distance = RaidWorldUtil.FlatDistance(here, spot);
            if (mate.Waypoint == null)
                mate.Waypoint = PatrolWalker.GiveWaypoint(character, spot, WalkSpeed);
            if (mate.Waypoint == null)
                return;

            Squeeze(mate, here);
            bool exact = mate.EscapeTo.HasValue;
            if (distance <= (exact ? CoverReach : ArriveReach) || exact && distance < CoverNear && mate.StuckFor > CoverSettleSeconds || mate.Settled && distance < (exact ? ArriveReach : Slack))
            {
                if (!mate.Settled && character.behaviour != Character.Behaviour.idle)
                    character.setBehaviour(Character.Behaviour.idle);
                mate.Settled = true;
                mate.StuckFor = 0f;
                mate.LeftBehindFor = 0f;
                mate.LastPosition = here;
                view.y = 0f;
                if (view.sqrMagnitude > 1f && character.behaviour == Character.Behaviour.idle)
                {
                    mate.Facing = view;
                    mate.FacingUntil = Time.time + TickSeconds * 3f;
                }

                return;
            }

            mate.Settled = false;
            bool stands = RaidWorldUtil.FlatDistance(here, mate.LastPosition) < 4f;
            mate.StuckFor = stands ? mate.StuckFor + elapsed : 0f;
            mate.LastPosition = here;
            bool follows = mate.Order == MateOrder.Follow && mate.Patient == null && mate.Receiver == null;
            float toPlayer = RaidWorldUtil.FlatDistance(here, player);
            // Far off and not getting any closer: there may be no way to where the player is.
            if (!follows || toPlayer < RunDistance || toPlayer < mate.ClosestToPlayer - TrailStep)
            {
                mate.ClosestToPlayer = toPlayer;
                mate.LeftBehindFor = 0f;
            }
            else
            {
                mate.LeftBehindFor += elapsed;
            }

            if (mate.LeftBehindFor > LostSeconds && TryRejoin(mate, player))
                return;
            // Something is in his way that is not on the map: he follows the footsteps, or tries another spot nearby.
            if (mate.StuckFor > StuckSeconds)
            {
                mate.StuckFor = 0f;
                // The engine forgets it whenever one of them is switched off and on again.
                LetThrough(mate, true);
                mate.Detours++;
                float reach = DetourStep * mate.Detours;
                Vector3 around = Core.getWalkablePointAround(here + new Vector3(UnityEngine.Random.Range(-reach, reach), 0f, UnityEngine.Random.Range(-reach, reach)));
                if (around != Vector3.zero && mate.Detours > MaxDetours && RaidWorldUtil.FlatDistance(here, around) < DetourStep * MaxDetours)
                {
                    // Wedged in: one step sideways, whatever is in the way.
                    character.teleport(new Vector3(around.x, here.y, around.z));
                    mate.Detours = 0;
                }
                else if (around != Vector3.zero)
                {
                    mate.Detour = around;
                    mate.DetourUntil = Time.time + DetourSeconds;
                }
            }

            if (Time.time < mate.DetourUntil)
            {
                spot = mate.Detour;
                if (RaidWorldUtil.FlatDistance(here, spot) < ArriveReach)
                    mate.DetourUntil = 0f;
            }
            else if (!stands && mate.Detours > 0 && mate.StuckFor <= 0f && RaidWorldUtil.FlatDistance(here, mate.Detour) > DetourStep * MaxDetours)
            {
                mate.Detours = 0;
            }

            float speed;
            if (_baseSpeed.TryGetValue(character, out speed))
                character.chaseSpeed = follows ? speed * Mathf.Lerp(1f, HurryFactor, (distance - RunsFrom) / HurryDistance) : speed;
            Character.Behaviour gait = run || follows && (distance > RunsFrom || _pace.magnitude > RunPace) ? Character.Behaviour.running : Character.Behaviour.walking;
            mate.Waypoint.transform.position = new Vector3(spot.x, mate.Waypoint.transform.position.y, spot.z);
            mate.Waypoint.size = 0f;
            mate.Waypoint.alignToMyPosAndRot = false;
            if (character.behaviour == Character.Behaviour.running && gait == Character.Behaviour.walking && distance > ArriveReach * 3f)
                gait = Character.Behaviour.running;
            character.gotoNextWaypoint(mate.Waypoint, gait, true);
        }

        /// <summary>Out of the player's sight, he appears somewhere on the way the player came.</summary>
        private bool TryRejoin(TeamMate mate, Vector3 player)
        {
            if (IsOnScreen(mate.transform.position))
                return false;
            List<Vector3> spots = Enumerable.Reverse(_trail).ToList();
            for (int i = 0; i < 24; i++)
            {
                float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                spots.Add(player + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * UnityEngine.Random.Range(RejoinDistance * 1.3f, RejoinReach));
            }

            foreach (Vector3 spot in spots)
            {
                float distance = RaidWorldUtil.FlatDistance(spot, player);
                if (distance < RejoinDistance || distance > RejoinReach || IsOnScreen(spot) || !Core.isPointWalkable(spot))
                    continue;
                mate.Character.teleport(new Vector3(spot.x, mate.transform.position.y, spot.z));
                mate.ClosestToPlayer = distance;
                mate.LeftBehindFor = 0f;
                mate.StuckFor = 0f;
                _diagnostics?.LogInfo(LogTag + mate.Person.Name + " caught up.");
                return true;
            }

            return false;
        }

        private static bool IsOnScreen(Vector3 point)
        {
            Camera camera = global::CamMain.Instance != null ? global::CamMain.Instance.GetComponent<Camera>() : null;
            if (camera == null)
                return false;
            Vector3 view = camera.WorldToViewportPoint(point);
            return view.x > -0.08f && view.x < 1.08f && view.y > -0.08f && view.y < 1.08f;
        }

        internal static bool TryFindPlaceNear(Vector3 center, float min, float max, out Vector3 spot)
        {
            for (int i = 0; i < 40; i++)
            {
                float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                spot = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * UnityEngine.Random.Range(min, max);
                spot.y = Core.getYpos(PosType.character, false);
                Vector3 place = spot;
                if (IsOpen(center, spot) && Core.canSpawnHere(spot) && !TeamMate.All.Any(mate => mate != null && RaidWorldUtil.FlatDistance(mate.transform.position, place) < 45f))
                    return true;
            }

            spot = center;
            return false;
        }

        internal void Describe(System.Text.StringBuilder text)
        {
            foreach (TeamMate mate in _mates)
            {
                if (mate == null || mate.Character == null)
                    continue;
                text.Append("Team ").Append(mate.Person.Name).Append("   ").Append(mate.Order).Append("   ").Append(mate.Fire).Append(mate.Down ? "   DOWN" : string.Empty).Append("   ").Append(mate.Character.behaviour)
                    .Append("   HP ").Append(Mathf.RoundToInt(mate.Character.health)).Append('/').Append(Mathf.RoundToInt(mate.Character.maxHealth))
                    .Append("   ROUNDS ").Append(mate.Rounds).Append("   SHOTS ").Append(mate.Shots).Append("   KILLS ").Append(mate.Kills)
                    .Append("   ").Append(Mathf.RoundToInt(RaidWorldUtil.FlatDistance(mate.transform.position, Player.Instance.transform.position) / 20f)).Append("m\n");
            }
        }
    }
}
