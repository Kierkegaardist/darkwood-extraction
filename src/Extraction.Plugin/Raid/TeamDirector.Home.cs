using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using Player = global::Player;
    using PosType = global::PosType;

    /// <summary>The men at home: they walk about the house, lie in bed when wounded, and defend it in a siege.</summary>
    internal sealed partial class TeamDirector
    {
        private const float MinStaySeconds = 12f;
        private const float MaxStaySeconds = 35f;
        private const float ChatChance = 0.3f;
        private const float ChatDistance = 70f;
        private const float PillowOffset = 43f;
        private const float BedChance = 0.25f;
        private const float FurnitureChance = 0.6f;
        private const float FurnitureGap = 30f;
        private const float WallGap = 40f;
        private const float RoomView = 150f;
        private const float GreetDistance = 130f;
        private const float HomeLeash = 160f;
        private const float CleanReach = 44f;
        /// <summary>In a siege they fight from the house and do not run out after anyone.</summary>
        private const float SiegeLeash = 60f;
        private const float HomeBreakOffSeconds = 1.5f;
        private const float DefendTickSeconds = 1.5f;

        private bool _siege;
        private bool _welcomes;

        /// <summary>Everyone who lives here, once the house stands.</summary>
        public void BeginHome(long sessionId, CampaignProfile profile)
        {
            Cleanup();
            _sessionId = sessionId;
            _home = true;
            _welcomes = _wasOut;
            _wasOut = false;
            ShowHome(profile);
            EndMeal();
            if (_welcomes)
                Welcome(Player.Instance.transform.position);
            _welcomes = false;
        }

        /// <summary>Brings the men in the house in line with the campaign after something about them has changed.</summary>
        public void ShowHome(CampaignProfile profile)
        {
            if (!_home || _siege)
                return;
            List<Person> people = TeamPolicy.Members(profile).FindAll(p => !TripPolicy.IsAway(p));
            foreach (TeamMate mate in _mates.ToList())
            {
                if (mate != null && people.Exists(p => p.Id == mate.Person.Id))
                    continue;
                _mates.Remove(mate);
                Remove(mate);
            }

            Dictionary<string, HideoutBuiltFurnitureRecord> beds = TeamPolicy.AssignBeds(PluginServices.Catalog.Furniture, profile);
            foreach (Person person in people)
            {
                TeamMate mate = _mates.Find(one => one.Person.Id == person.Id);
                HideoutBuiltFurnitureRecord bed;
                beds.TryGetValue(person.Id, out bed);
                bed = HideoutFurniturePolicy.Standing(profile, bed);
                bool lies = person.WoundedFor > 0 && bed != null;
                if (mate != null && !mate.Down && mate.Lying == lies && (!lies || IsOnBed(mate, bed)) && HasSameWeapons(mate.Person, person))
                {
                    mate.Person = person;
                    mate.Identity.Person = person;
                    mate.Rounds = person.Rounds;
                    mate.Bandages = person.Bandages;
                    TakeRules(mate);
                    float share = mate.Character.health / Mathf.Max(1f, mate.Character.maxHealth);
                    mate.Character.maxHealth = HealthOf(person);
                    mate.Character.health = mate.Character.maxHealth * share;
                    continue;
                }

                Vector3 at = mate != null && !mate.Lying ? (mate.AtRest ? WayOff(mate) : mate.transform.position) : _welcomes && person.InSquad ? BesidePlayer(bed) : HomeSpot(bed);
                if (mate != null)
                {
                    _mates.Remove(mate);
                    Remove(mate);
                }

                mate = Spawn(person, at);
                if (mate == null)
                    continue;
                mate.Order = MateOrder.Home;
                mate.Spot = at;
                mate.NextErrandAt = Time.time + Random.Range(2f, MinStaySeconds);
                GameObject proxy = new GameObject("ExtractionTeammate");
                proxy.transform.SetParent(mate.transform, false);
                proxy.transform.position = Core.getYPos(at, PosType.objects, false);
                RaidWorldUtil.MakeInteractable(proxy, person.Name, InteractionKind.Teammate, person.Id, _sessionId, person.Name);
                if (lies)
                    LieDown(mate, bed);
            }

            _mates.Sort((a, b) => a.Person.JoinedNumber.CompareTo(b.Person.JoinedNumber));
        }

        /// <summary>The one who sleeps in this bed, or null.</summary>
        public static string SleeperOf(CampaignProfile profile, string furnitureId)
        {
            foreach (KeyValuePair<string, HideoutBuiltFurnitureRecord> pair in TeamPolicy.AssignBeds(PluginServices.Catalog.Furniture, profile))
            {
                if (pair.Value != null && pair.Value.FurnitureId == furnitureId)
                    return pair.Key;
            }

            return null;
        }

        private static bool HasSameWeapons(Person one, Person other)
        {
            return TeamPolicy.GunOf(Config, one) == TeamPolicy.GunOf(Config, other) && TeamPolicy.MeleeOf(Config, one) == TeamPolicy.MeleeOf(Config, other);
        }

        private static bool IsOnBed(TeamMate mate, HideoutBuiltFurnitureRecord bed)
        {
            return RaidWorldUtil.FlatDistance(mate.transform.position, new Vector3(bed.WorldX, 0f, bed.WorldZ)) < 60f;
        }

        /// <summary>The last picture of a man's death is the only one of him on his back.</summary>
        private void LieDown(TeamMate mate, HideoutBuiltFurnitureRecord bed)
        {
            mate.Lying = true;
            Character character = mate.Character;
            Collider body = character.GetComponent<Collider>();
            if (body != null)
                body.enabled = false;
            character.invulnerable = true;
            character.ignoreMe = true;
            character.StartCoroutine(StayInBed(mate, bed));
        }

        private static System.Collections.IEnumerator StayInBed(TeamMate mate, HideoutBuiltFurnitureRecord bed)
        {
            // Darkwood sets him up in the first frames.
            yield return null;
            yield return null;
            Character character = mate.Character;
            character.enableComponents(false);
            character.transform.position = new Vector3(bed.WorldX, Core.getYpos(PosType.character, false), bed.WorldZ);
            character.transform.rotation = Quaternion.Euler(90f, bed.RotationY + 180f, 0f);
            // The picture lies beside its center: head on the pillow, feet on the bed.
            character.transform.position -= character.transform.right * PillowOffset;
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            tk2dSpriteAnimationClip clip = animator != null ? animator.GetClipByName("Death1") : null;
            if (clip == null || clip.Empty)
                yield break;
            animator.enabled = true;
            animator.Play(clip);
            animator.SetFrame(clip.frames.Length - 1, false);
            animator.Pause();
        }

        // ---- the house ----

        private static HideoutPlanGrid House
        {
            get { return PluginServices.StructureView != null && PluginServices.StructureView.IsActive ? PluginServices.StructureView.Grid : null; }
        }

        private static Vector3 CellCenter(int[] cell)
        {
            return new Vector3(HideoutPlanGrid.ToWorld(cell[0]) + HideoutPlanGrid.CellSize * 0.5f, Core.getYpos(PosType.character, false),
                HideoutPlanGrid.ToWorld(cell[1]) + HideoutPlanGrid.CellSize * 0.5f);
        }

        private static bool IsInside(Vector3 point)
        {
            return House != null && House.HasFloor(HideoutPlanGrid.ToCell(point.x), HideoutPlanGrid.ToCell(point.z));
        }

        private static bool IsFree(Vector3 spot, TeamMate except)
        {
            return Core.isPointWalkable(spot) && !TeamMate.All.Any(mate => mate != null && mate != except
                && (RaidWorldUtil.FlatDistance(mate.transform.position, spot) < 50f || RaidWorldUtil.FlatDistance(mate.Spot, spot) < 50f));
        }

        /// <summary>Next to his bed, else anywhere in the house.</summary>
        private static Vector3 HomeSpot(HideoutBuiltFurnitureRecord bed)
        {
            if (bed != null)
            {
                Vector3 center = new Vector3(bed.WorldX, Core.getYpos(PosType.character, false), bed.WorldZ);
                for (int i = 0; i < 24; i++)
                {
                    float angle = i * 1.1f;
                    Vector3 spot = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (90f + i * 3f);
                    if (IsInside(spot) && IsFree(spot, null))
                        return spot;
                }
            }

            Vector3 anywhere;
            return TryFindRoom(null, out anywhere) ? anywhere : Player.Instance.transform.position;
        }

        private static bool TryFindRoom(TeamMate mate, out Vector3 spot)
        {
            List<int[]> cells = House != null ? House.Cells().ToList() : new List<int[]>();
            for (int i = 0; i < 40 && cells.Count > 0; i++)
            {
                spot = CellCenter(cells[Random.Range(0, cells.Count)]);
                // Rather not right at a wall.
                if (IsFree(spot, mate) && (i >= 30 || !Physics.CheckSphere(spot, WallGap, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore)))
                    return true;
            }

            spot = Vector3.zero;
            return false;
        }

        /// <summary>Where he goes next at home.</summary>
        private void TickHome(TeamMate mate, out Vector3 spot, out Vector3 view, out bool run)
        {
            run = _siege;
            if (!_siege)
                mate.PostId = null;
            bool welcomes = !_siege && Time.time < mate.WelcomesUntil;
            if (!_siege && !welcomes && TryClean(mate))
            {
                mate.Rest = RestKind.None;
                spot = mate.Spot;
                view = mate.View;
                return;
            }
            mate.StopCleaning();
            if (!_siege && !welcomes && TryRepair(mate))
            {
                mate.Rest = RestKind.None;
                Repair(mate, TickSeconds);
                spot = mate.Spot;
                view = mate.View;
                return;
            }
            if (mate.RepairId != null)
                mate.StopRepairing();
            if (!_siege && !welcomes && (TryTrain(mate) || TryGuard(mate)))
            {
                mate.Rest = RestKind.None;
                spot = mate.Spot;
                view = mate.Post >= 0 ? LookAbout(mate, mate.View) : mate.View;
                return;
            }
            mate.DummyId = null;
            mate.Post = -1;
            if (!_siege && !welcomes && TickCook(mate))
            {
                spot = mate.Spot;
                view = mate.View;
                return;
            }
            if (!_siege && TickRest(mate))
            {
                spot = mate.Spot;
                view = mate.View;
                return;
            }
            if (Time.time >= mate.NextErrandAt)
            {
                if (_siege)
                    ChooseDefence(mate);
                else
                    ChooseErrand(mate);
            }

            spot = mate.Spot;
            view = mate.View;
            TendErrand(mate);
            // He turns to the player who walks up to him.
            Vector3 player = Player.Instance.transform.position;
            if (!_siege && mate.Settled && RaidWorldUtil.FlatDistance(player, mate.transform.position) < GreetDistance)
                view = player - mate.transform.position;
        }

        /// <summary>Whoever has that duty goes from spot to spot until none is left.</summary>
        private static bool TryClean(TeamMate mate)
        {
            HideoutMessView dirt = PluginServices.MessView;
            if (dirt == null || mate.Person.Duty != TeamPolicy.DutyClean)
                return false;
            if (mate.Mess != null && (!dirt.Piles.Contains(mate.Mess) || mate.Mess.Cleaner != mate))
                mate.StopCleaning();
            if (mate.Mess == null)
            {
                HideoutMessView.Pile next = dirt.FindFor(mate);
                Vector3 spot;
                if (next == null || !TryFindSpotAt(next, mate, out spot))
                    return false;
                next.Cleaner = mate;
                mate.Mess = next;
                mate.Spot = spot;
                mate.View = next.Position - spot;
                mate.Settled = false;
            }

            mate.WorkAt = mate.Mess.Position;
            mate.CleansNow = mate.Settled && RaidWorldUtil.FlatDistance(mate.transform.position, mate.Mess.Position) < CleanReach * 1.8f;
            return true;
        }

        private static bool TryFindSpotAt(HideoutMessView.Pile pile, TeamMate mate, out Vector3 spot)
        {
            Vector3 way = mate.transform.position - pile.Position;
            float from = Mathf.Atan2(way.x, way.z);
            for (int i = 0; i < 12; i++)
            {
                float angle = from + (i + 1) / 2 * (i % 2 == 0 ? 1f : -1f) * Mathf.PI / 6f;
                spot = pile.Position + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * CleanReach;
                spot.y = Core.getYpos(PosType.character, false);
                if (IsInside(spot) && IsFree(spot, mate) && IsOpen(pile.Position, spot))
                    return true;
            }

            spot = Vector3.zero;
            return false;
        }

        private void ChooseErrand(TeamMate mate)
        {
            mate.Errand = null;
            if (TryJoinMeal(mate) || TryUseRoom(mate))
                return;
            if (mate.Person.Duty != TeamPolicy.DutyGuard && TryRest(mate))
                return;
            mate.NextErrandAt = Time.time + Random.Range(MinStaySeconds, MaxStaySeconds);
            List<TeamMate> others = _mates.FindAll(one => one != mate && one.IsUp && one.Settled && one.Rest == RestKind.None);
            if (others.Count > 0 && Random.value < ChatChance)
            {
                TeamMate other = others[Random.Range(0, others.Count)];
                Vector3 side = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f) * Vector3.forward * ChatDistance;
                Vector3 beside = other.transform.position + side;
                if (!other.Lying && IsInside(beside) && IsOpen(other.transform.position, beside))
                {
                    mate.Spot = beside;
                    mate.View = -side;
                    other.View = side;
                    other.NextErrandAt = Mathf.Max(other.NextErrandAt, Time.time + MinStaySeconds);
                    mate.Settled = false;
                    return;
                }
            }

            Vector3 spot;
            Vector3 view;
            if (Random.value < FurnitureChance && TryFindFurniture(mate, out spot, out view))
            {
                mate.Spot = spot;
                mate.View = view;
                mate.Settled = false;
                return;
            }

            if (!TryFindRoom(mate, out spot))
                return;
            HideoutBuiltFurnitureRecord bed;
            if (Random.value < BedChance && TeamPolicy.AssignBeds(PluginServices.Catalog.Furniture, PluginServices.Coordinator?.CurrentProfile).TryGetValue(mate.Person.Id, out bed))
                spot = HomeSpot(HideoutFurniturePolicy.Standing(PluginServices.Coordinator?.CurrentProfile, bed));
            mate.Spot = spot;
            mate.View = IntoTheRoom(spot);
            mate.Settled = false;
        }

        /// <summary>One of the four directions, never with his nose to a wall if there is another.</summary>
        private static Vector3 IntoTheRoom(Vector3 spot)
        {
            return Enumerable.Range(0, 4).Select(i => Quaternion.Euler(0f, i * 90f, 0f) * Vector3.forward).OrderBy(_ => Random.value)
                .OrderByDescending(way =>
                {
                    RaycastHit wall;
                    return Physics.Raycast(spot, way, out wall, RoomView, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore) ? wall.distance : RoomView;
                }).First();
        }

        /// <summary>In front of a table, a stove or whatever else there is to use.</summary>
        private static bool TryFindFurniture(TeamMate mate, out Vector3 spot, out Vector3 view)
        {
            spot = view = Vector3.zero;
            FurnitureCatalogConfig config = PluginServices.Catalog.Furniture;
            List<HideoutBuiltFurnitureRecord> pieces = (PluginServices.Coordinator?.CurrentProfile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
                .FindAll(b => b != null && config.Find(b.TypeId)?.Used == true && config.Find(b.TypeId).Seats.Count == 0);
            for (int i = 0; i < 6 && pieces.Count > 0; i++)
            {
                if (TryFindSideOf(pieces[Random.Range(0, pieces.Count)].FurnitureId, Random.Range(0, 4), mate, out spot, out view))
                    return true;
            }

            return false;
        }

        /// <summary>Beside this piece, on one of its four sides, with his face to it.</summary>
        private static bool TryFindSideOf(string furnitureId, int number, TeamMate mate, out Vector3 spot, out Vector3 view)
        {
            spot = view = Vector3.zero;
            Rect area = PluginServices.Furniture.AreaOf(furnitureId);
            if (area.width <= 0f)
                return false;
            Vector2 side = new[] { Vector2.up, Vector2.down, Vector2.left, Vector2.right }[number % 4];
            Vector2 along = new Vector2(side.y, side.x) * Random.Range(-0.3f, 0.3f);
            Vector2 at = area.center + new Vector2(side.x * (area.width * 0.5f + FurnitureGap) + along.x * area.width, side.y * (area.height * 0.5f + FurnitureGap) + along.y * area.height);
            spot = new Vector3(at.x, Core.getYpos(PosType.character, false), at.y);
            view = new Vector3(-side.x, 0f, -side.y);
            return IsInside(spot) && IsFree(spot, mate);
        }

        // ---- siege ----

        public void BeginSiege()
        {
            if (!_home)
                return;
            _siege = true;
            Planning = false;
            EndMeal();
            foreach (TeamMate mate in _mates)
            {
                mate.StopCleaning();
                StandUp(mate);
            }
            _fallenAtHome.Clear();
            foreach (TeamMate mate in _mates)
            {
                mate.Order = MateOrder.Home;
                mate.Besieged = true;
                mate.WelcomesUntil = 0f;
                mate.NextErrandAt = 0f;
                TakeRules(mate);
                // Nobody waits for the player while the doors break.
                if (mate.Fire == FireRule.Hold)
                    mate.Fire = FireRule.Return;
                mate.WasDown = false;
                mate.Aid = 0;
                mate.StopRepairing();
                mate.DummyId = null;
                mate.Post = -1;
                mate.PostId = null;
                mate.AtStation = false;
                mate.LostStation = false;
                mate.LostPosts.Clear();
                mate.OwnBandage = true;
                mate.Bandages = mate.Person.Bandages;
                mate.BandagesUsed = 0;
                mate.Shots = 0;
                mate.RoundsGiven = 0;
                mate.FoundRounds = 0;
                mate.Kills = 0;
            }

            CallHelp();
        }

        /// <summary>Men of the player's faction. They leave with the siege.</summary>
        private void CallHelp()
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            List<Person> help = profile?.ActiveSiege == null ? new List<Person>() : DiplomacyPolicy.SiegeHelp(profile, profile.ActiveSiege.Kind);
            int came = 0;
            foreach (Person person in help)
            {
                Vector3 at = HomeSpot(null);
                Character character = EncounterDirector.SpawnStationed(Player.Instance.gameObject, at, person.Model, _diagnostics);
                if (character == null)
                    continue;
                FactionCombatAdapter.ConfigureFactionMember(character, true, person.FactionId, false);
                if (PeopleRoster.IsGunman(person.Model))
                    GunmanCover.Arm(character, _diagnostics, null, 1, EncounterDropService.StableHash(person.Id));
                RaidEncounterIdentity identity = RaidEncounterIdentity.Attach(
                    character, _sessionId, EncounterId, "help/" + person.Id + "/" + _nextSpawnNumber++, EncounterOrigin.DaytimePatrol,
                    EncounterLootPolicy.DenyAll, RaidEncounterIdentity.ScavCategory, string.Empty, person.FactionId);
                RaidPeople.Enlist(character, identity, person);
                Accompany(character, identity);
                TeamMate mate = _mates[_mates.Count - 1];
                mate.Order = MateOrder.Home;
                mate.Besieged = true;
                mate.Spot = at;
                came++;
            }

            if (help.Count == 0)
                return;
            _diagnostics?.RecordCheck("team", "siege help", came == help.Count, came + "/" + help.Count + " men of " + help[0].FactionId);
            if (came > 0)
                PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(help[0].FactionId) + " HELP: " + came + (came == 1 ? " MAN" : " MEN"));
        }

        /// <summary>To the part of the house that is closest to the enemy, but not where another one stands.</summary>
        private static void ChooseDefence(TeamMate mate)
        {
            mate.NextErrandAt = Time.time + DefendTickSeconds;
            Vector3 here = mate.transform.position;
            IReadOnlyList<Character> hostiles = (PluginServices.SiegeDirector as HideoutSiegeDirector)?.GetActiveHostileCharacters();
            if (TryKeepStation(mate, hostiles))
                return;
            if (TryTakePost(mate, hostiles))
                return;
            Character closest = hostiles?.OrderBy(one => RaidWorldUtil.FlatDistance(one.transform.position, here)).FirstOrDefault();
            if (closest == null || House == null)
                return;
            Vector3 enemy = closest.transform.position;
            Vector3 best = Vector3.zero;
            float bestCost = float.PositiveInfinity;
            // Out of reach of a torch or a pitchfork through a window. A gunman may stand closer.
            int margin = mate.HasLoadedGun ? 1 : 2;
            foreach (int[] cell in House.Cells())
            {
                Vector3 spot = CellCenter(cell);
                // Not too far to walk, and with a wall between him and the outside.
                float cost = RaidWorldUtil.FlatDistance(spot, enemy) + RaidWorldUtil.FlatDistance(spot, here) * 0.35f;
                if (cost >= bestCost || !House.HasFloor(cell[0] - margin, cell[1]) || !House.HasFloor(cell[0] + margin, cell[1])
                    || !House.HasFloor(cell[0], cell[1] - margin) || !House.HasFloor(cell[0], cell[1] + margin) || !IsFree(spot, mate))
                    continue;
                bestCost = cost;
                best = spot;
            }

            if (best == Vector3.zero)
                return;
            mate.View = enemy - best;
            if (RaidWorldUtil.FlatDistance(best, mate.Spot) < Slack)
                return;
            mate.Spot = best;
            mate.Settled = false;
        }

        private bool StraysFromHome(TeamMate mate, Character foe, Vector3 here, Vector3 target, float toTarget)
        {
            if (PluginServices.StructureView == null || !PluginServices.StructureView.IsActive)
                return false;
            if (_siege && mate.PostId != null)
                // From his sandbags he shoots at whoever is in range, but he does not run after anyone.
                return toTarget > 150f && (RaidWorldUtil.FlatDistance(here, mate.Spot) > PostLeash || !MayShoot(mate, foe) || toTarget > mate.Weapon.Range
                    || Physics.Linecast(here, target, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore));
            if (_siege && mate.AtStation && mate.Person.Station != null)
            {
                Vector3 station = StationPoint(mate.Person.Station);
                // He fights around his post. Further away he only shoots, if he can from where he is.
                return toTarget > 150f && (RaidWorldUtil.FlatDistance(target, station) > StationReach || IsInside(target) != IsInside(station))
                    && (RaidWorldUtil.FlatDistance(here, station) > PostLeash || !MayShoot(mate, foe) || toTarget > mate.Weapon.Range
                        || Physics.Linecast(here, target, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore));
            }
            if (toTarget > 150f && !PluginServices.StructureView.Bounds(_siege ? SiegeLeash : HomeLeash).Contains(new Vector2(here.x, here.z)))
                return true;
            if (!_siege || !IsInside(here) || IsInside(target))
                return false;
            // The enemy comes to him anyway, unless he can be shot from here. At a window he would only be struck through it.
            return !MayShoot(mate, foe) || toTarget > mate.Weapon.Range
                || Physics.Linecast(here, target, EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore);
        }
    }
}
