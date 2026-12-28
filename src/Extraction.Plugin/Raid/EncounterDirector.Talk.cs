using System;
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

    /// <summary>One thing that can be asked of somebody.</summary>
    internal sealed class TalkOption
    {
        internal string Label = string.Empty;
        /// <summary>The price, or why not.</summary>
        internal string Note = string.Empty;
        internal bool Enabled = true;
        internal Action Run;
    }

    /// <summary>
    /// Everyone who has nothing against the player can be talked to. Who that is shows when the pointer is on him.
    /// </summary>
    public sealed partial class EncounterDirector
    {
        internal const float TalkReach = 260f;

        private const float TalkTickSeconds = 0.4f;
        /// <summary>Nobody needs to be clickable any further away than this.</summary>
        private const float TalkRange = 600f;
        /// <summary>An enemy further away than this, or asleep, keeps nobody from talking.</summary>
        private const float FightRange = 700f;
        private const float SilentSeconds = 5f;
        private const float CallRange = 480f;
        private const float CallSeconds = 12f;
        private const float GreetRange = 260f;
        private const float SeenRange = 560f;
        /// <summary>Between two groups that call out.</summary>
        private const float SeenPause = 6f;
        private const int IntelPrice = 50;
        private const int IntelMarks = 5;
        private const float BandageShare = 0.4f;
        private const float HurtBelow = 0.75f;
        private const string TalkTargetPrefix = "talk/";

        private readonly Dictionary<Character, ExtractionInteractable> _talkPoints = new Dictionary<Character, ExtractionInteractable>();
        private readonly Dictionary<Character, float> _callsAt = new Dictionary<Character, float>();
        /// <summary>Factions that have told the player what they know in this raid.</summary>
        private readonly HashSet<string> _toldBy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private float _talkTimer;

        /// <summary>Everyone with a name: men of factions, outsiders, the prisoner and the player's own men.</summary>
        internal IEnumerable<Character> People()
        {
            foreach (Character one in _trackedFactionCharacters)
                yield return one;
            if (HeldPrisoner != null)
                yield return HeldPrisoner;
            if (PluginServices.Team == null)
                yield break;
            foreach (TeamMate mate in PluginServices.Team.Mates)
            {
                if (mate != null)
                    yield return mate.Character;
            }
        }

        private void TickTalk(float deltaTime)
        {
            _talkTimer += deltaTime;
            if (_talkTimer < TalkTickSeconds)
                return;
            _talkTimer = 0f;
            Vector3 player;
            if (!RaidWorldUtil.IsPlayerAlive() || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            LetGo();
            foreach (Character character in People().ToList())
            {
                if (character == null || !character.gameObject.activeInHierarchy)
                    continue;
                float distance = RaidWorldUtil.FlatDistance(character.transform.position, player);
                CallForHelp(character, distance);
                Greet(character, distance);
                bool willing = distance < TalkRange && CanTalk(character);
                NoteSilence(character, distance, willing);
                ExtractionInteractable point;
                _talkPoints.TryGetValue(character, out point);
                if (willing && point == null)
                {
                    // On him, so that it goes where he goes and sleeps when he does.
                    GameObject proxy = new GameObject("ExtractionTalk");
                    proxy.transform.SetParent(character.transform, false);
                    proxy.transform.position = Core.getYPos(character.transform.position, global::PosType.objects, false);
                    point = RaidWorldUtil.MakeInteractable(proxy, HoverNameOf(character), InteractionKind.Talk, TalkTargetPrefix + character.GetInstanceID(), _sessionId, string.Empty);
                    _talkPoints[character] = point;
                }
                else if (point != null && point.gameObject.activeSelf != willing)
                {
                    point.gameObject.SetActive(willing);
                }
            }
        }

        /// <summary>Each once in a raid: he knows the player, for better or worse, or his group has seen an enemy.</summary>
        private void Greet(Character character, float distance)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (identity != null && character.target != null && Player.Instance != null && character.target == Player.Instance.transform)
                identity.CameAfterPlayer = true;
            if (identity == null || identity.Person == null || identity.IsTeammate || distance > SeenRange || !character.alive || character.dying || _greeted.Contains(identity.Person.Id))
                return;
            Player player = Player.Instance;
            bool after = character.target != null && character.target == player.transform;
            if (after && identity.HasGrudge)
            {
                _greeted.Add(identity.Person.Id);
                _greeted.Add(identity.EncounterId);
                _seenAt = Time.time + SeenPause;
                PersonSpeech.Say(character, PersonSpeech.Grudge);
            }
            else if (after && identity.Origin != EncounterOrigin.BaseResident && identity.EncounterId.Length > 0 && !_greeted.Contains(identity.EncounterId) && GetLiveStance(identity) == FactionStance.Hostile)
            {
                _greeted.Add(identity.EncounterId);
                if (Time.time < _seenAt)
                    return;
                _seenAt = Time.time + SeenPause;
                PersonSpeech.Say(character, PersonSpeech.Seen);
            }
            else if (!after && identity.IsFriend && !identity.Wounded && !identity.IsPrisoner && distance < GreetRange && character.target == null
                && !Physics.Linecast(character.transform.position, player.transform.position, WallLayerMask))
            {
                _greeted.Add(identity.Person.Id);
                // One speaks for all of them.
                if (identity.EncounterId.Length == 0 || _greeted.Add("friend/" + identity.EncounterId))
                    PersonSpeech.Say(character, PersonSpeech.Friend);
            }
        }

        /// <summary>Persons and groups.</summary>
        private readonly HashSet<string> _greeted = new HashSet<string>(StringComparer.Ordinal);
        private float _seenAt;

        private void CallForHelp(Character character, float distance)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (identity == null || distance > CallRange || !identity.IsPrisoner && !(identity.Wounded && identity.IsOutsider && !identity.Helped))
                return;
            float at;
            if (_callsAt.TryGetValue(character, out at) && Time.time < at)
                return;
            _callsAt[character] = Time.time + CallSeconds;
            PersonSpeech.Say(character, identity.IsPrisoner ? PersonSpeech.Free : PersonSpeech.Help);
        }

        /// <summary>Not in a fight, not down, and no enemy. The prisoner and the wounded have a prompt of their own.</summary>
        internal bool CanTalk(Character character)
        {
            RaidEncounterIdentity identity = character != null ? character.GetComponent<RaidEncounterIdentity>() : null;
            if (identity == null || identity.Person == null || !character.alive || character.dying || IsFighting(character) || identity.Wounded || identity.IsPrisoner)
                return false;
            if (identity.IsTeammate)
            {
                TeamMate mate = MateOf(character);
                return mate != null && mate.IsUp && !mate.Down && !mate.Lying;
            }

            return GetLiveStance(identity) != FactionStance.Hostile && !_encounters.Exists(one => one.Man == character && (one.Attackers != null || one.Lying));
        }

        /// <summary>The game leaves a target set long after the fight: an animal that ran off, a door, a window.</summary>
        internal static bool IsFighting(Character character)
        {
            Transform target = character.target;
            if (target == null || !target.gameObject.activeInHierarchy || RaidWorldUtil.FlatDistance(target.position, character.transform.position) > FightRange)
                return false;
            CharBase enemy = target.GetComponent<CharBase>();
            return enemy != null && enemy.alive;
        }

        private readonly Dictionary<Character, float> _silentSince = new Dictionary<Character, float>();

        /// <summary>Logs once why someone beside the player who is no enemy cannot be talked to.</summary>
        private void NoteSilence(Character character, float distance, bool willing)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (willing || distance > TalkReach || identity == null || identity.Person == null || !character.alive || identity.IsTeammate || GetLiveStance(identity) == FactionStance.Hostile)
            {
                _silentSince.Remove(character);
                return;
            }

            float since;
            if (!_silentSince.TryGetValue(character, out since))
                _silentSince[character] = Time.time;
            else if (Time.time - since > SilentSeconds)
            {
                _silentSince[character] = float.PositiveInfinity;
                Encounter one = _encounters.Find(e => e.Man == character);
                PluginServices.Diagnostics?.LogInfo("[Talk] " + identity.Person.Name + " cannot be talked to: target=" + (character.target != null ? character.target.name : "none")
                    + " behaviour=" + character.behaviour + " wounded=" + identity.Wounded + " prisoner=" + identity.IsPrisoner
                    + " attackers=" + (one?.Attackers != null ? one.Attackers.Count : 0) + " lying=" + (one != null && one.Lying));
            }
        }

        private static TeamMate MateOf(Character character)
        {
            return PluginServices.Team?.Mates.FirstOrDefault(mate => mate != null && mate.Character == character);
        }

        internal Character FindTalker(long sessionGenerationId, string targetId)
        {
            if (sessionGenerationId != _sessionId || !RaidWorldUtil.IsPlayerAlive())
                return null;
            Character character = People().FirstOrDefault(one => one != null && TalkTargetPrefix + one.GetInstanceID() == targetId);
            return CanTalk(character) ? character : null;
        }

        /// <summary>His name as the pointer shows it, with his rank.</summary>
        internal static string HoverNameOf(Character character)
        {
            RaidEncounterIdentity identity = character != null ? character.GetComponent<RaidEncounterIdentity>() : null;
            if (identity == null || identity.Person == null)
                return string.Empty;
            return PersonSpeech.NameOf(identity.Person.Name) + (identity.IsChief ? ", chief" : identity.IsLeader ? ", leader" : string.Empty)
                + (identity.IsTeammate ? string.Empty : identity.HasGrudge ? ", enemy" : identity.IsFriend ? ", friend" : string.Empty);
        }

        /// <summary>The line below his name in the menu.</summary>
        internal string SideOf(Character character)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (identity.IsTeammate)
                return "YOUR MAN";
            string rank = identity.IsChief ? "  \u2022  CHIEF" : identity.IsLeader ? "  \u2022  LEADER" : string.Empty;
            string side = identity.IsOutsider ? "OUTSIDER" : WarPolicy.NameOf(identity.FactionId) + rank + "  \u2022  REP "
                + FactionStandingPolicy.GetStanding(PluginServices.Coordinator?.CurrentProfile, identity.FactionId);
            return side + "  \u2022  " + FactionStandingPolicy.FormatStanceLabel(GetLiveStance(identity));
        }

        internal static string StateOf(Character character)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            TeamMate mate = identity.IsTeammate ? MateOf(character) : null;
            string arms = mate != null ? mate.HasLoadedGun ? "GUN, " + mate.Rounds + " RDS" : "MELEE" : PeopleRoster.IsGunman(identity.Person.Model) ? "GUN" : "MELEE";
            return "HP " + Mathf.RoundToInt(100f * character.health / Mathf.Max(1f, character.maxHealth)) + "%  \u2022  " + arms
                + (identity.Person.Traits.Count > 0 ? "  \u2022  " + string.Join(", ", identity.Person.Traits.ToArray()) : string.Empty);
        }

        internal List<TalkOption> TalkOptions(Character character)
        {
            List<TalkOption> all = new List<TalkOption>();
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (identity.IsTeammate)
            {
                AddMateOptions(all, MateOf(character));
                return all;
            }

            if (identity.IsOutsider && PluginServices.Team != null)
            {
                string refusal = PluginServices.Team.FindRecruitRefusal(identity);
                all.Add(new TalkOption
                {
                    Label = "RECRUIT", Note = refusal.Length > 0 ? refusal : PluginServices.Team.PriceText(identity), Enabled = refusal.Length == 0,
                    Run = () => Recruit(character)
                });
            }

            if (!identity.IsOutsider)
            {
                int price = IntelPriceOf(identity.FactionId);
                bool told = _toldBy.Contains(identity.FactionId);
                all.Add(new TalkOption
                {
                    Label = "BUY MAP MARKS", Note = told ? "DONE" : price == 0 ? "FREE" : price + " CR", Enabled = !told && price <= CreditsLeft,
                    Run = () => BuyIntel(identity.FactionId)
                });
                if (identity.IsFriend && PluginServices.Team != null && _raid != null && !_raid.IsBase)
                {
                    string refusal = CompanionRefusal(identity);
                    all.Add(new TalkOption { Label = "COME ALONG", Note = refusal.Length > 0 ? refusal : "THIS RAID", Enabled = refusal.Length == 0, Run = () => TakeAlong(character, identity) });
                }
            }

            if (character.health < character.maxHealth * HurtBelow)
            {
                bool has = HasBandage();
                all.Add(new TalkOption { Label = "BANDAGE", Note = has ? "BECOMES A FRIEND" : "NEEDS 1 BANDAGE", Enabled = has, Run = () => Bandage(character, identity) });
            }

            return all;
        }

        /// <summary>A friend from a faction goes with the player until the raid ends, then back to his own.</summary>
        private string CompanionRefusal(RaidEncounterIdentity identity)
        {
            return _companion.Length > 0 ? "1 PER RAID" : GetLiveStance(identity.FactionId) == FactionStance.Hostile ? "REP TOO LOW" : identity.IsLeader || identity.IsChief ? "LEADER" : string.Empty;
        }

        private void TakeAlong(Character character, RaidEncounterIdentity identity)
        {
            if (!CanTalk(character) || CompanionRefusal(identity).Length > 0)
                return;
            _companion = identity.Person.Id;
            Detach(character);
            character.target = null;
            PluginServices.Team.Accompany(character, identity, false);
            PersonSpeech.Say(character, PersonSpeech.ComesAlong);
        }

        /// <summary>Nobody who came along from a faction fights his own people: he leaves when they become the player's enemies.</summary>
        private void LetGo()
        {
            if (PluginServices.Team == null || _raid == null)
                return;
            foreach (TeamMate mate in PluginServices.Team.Mates.Where(one => one != null && one.Escort && one.IsUp
                && !string.IsNullOrEmpty(one.Identity.FactionId) && IsFactionHostile(one.Identity.FactionId)).ToList())
            {
                Character man = mate.Character;
                PersonSpeech.Say(man, PersonSpeech.LeavesTeam);
                PluginServices.Team.Dismiss(mate);
                FactionCombatAdapter.ConfigureFactionMember(man, true, mate.Identity.FactionId, false);
                RegisterFactionCharacter(man);
                man.target = null;
                foreach (Character other in _trackedFactionCharacters)
                {
                    if (other != null && other.target == man.transform)
                        other.target = null;
                }

                Vector3 away;
                if (!TryFindSpot(man.transform.position, 600f, 1500f, man.transform.position, 600f, null, 0f, 40, out away))
                    away = man.transform.position;
                Waypoint waypoint = PatrolWalker.GiveWaypoint(man, away, LeaverSpeed);
                bool settled = false;
                PatrolWalker.StandAt(man, waypoint, away, away - man.transform.position, ref settled);
                _leavers.Add(waypoint);
            }
        }

        private const float LeaverSpeed = 2.6f;
        private readonly List<Waypoint> _leavers = new List<Waypoint>();
        private string _companion = string.Empty;

        private static void AddMateOptions(List<TalkOption> all, TeamMate mate)
        {
            TeamDirector team = PluginServices.Team;
            if (team == null || mate == null)
                return;
            all.Add(new TalkOption { Label = "FOLLOW", Note = mate.Order == MateOrder.Follow ? "NOW" : string.Empty, Enabled = mate.Order != MateOrder.Follow, Run = () => ForOne(team, mate, team.OrderFollow) });
            all.Add(new TalkOption { Label = "HOLD", Note = mate.Order == MateOrder.Hold ? "NOW" : string.Empty, Enabled = mate.Order != MateOrder.Hold, Run = () => ForOne(team, mate, team.OrderHold) });
            int bags = mate.Identity.Carried.Count;
            if (bags > 0)
                all.Add(new TalkOption { Label = "DROP BAGS", Note = bags.ToString(), Run = () => ForOne(team, mate, team.OrderDropBags) });
            if (TeamDirector.NeedsBandage(mate))
                all.Add(new TalkOption { Label = "BANDAGE YOURSELF", Run = () => ForOne(team, mate, team.OrderBandage) });
        }

        private static void ForOne(TeamDirector team, TeamMate mate, Action order)
        {
            TeamMate before = team.Selected;
            team.Select(mate);
            order();
            team.Select(before);
        }

        private long CreditsLeft
        {
            get { return (long)(PluginServices.Coordinator?.CurrentProfile?.Credits ?? 0) + CapturedFacts.TradeCredits; }
        }

        private int IntelPriceOf(string factionId)
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            return DiplomacyPolicy.IsMember(profile?.War, factionId) ? 0 : FactionStandingPolicy.IsFriendly(profile, factionId) ? IntelPrice / 2 : IntelPrice;
        }

        /// <summary>The closest groups that are not of his own side.</summary>
        private void BuyIntel(string factionId)
        {
            int price = IntelPriceOf(factionId);
            Vector3 player;
            if (price > CreditsLeft || !RaidWorldUtil.TryGetPlayerPosition(out player) || !_toldBy.Add(factionId))
                return;
            int before = _scoutMarks.Count;
            foreach (GroupSite site in _sites.Where(one => !_hasHvtPosition || RaidWorldUtil.FlatDistance(one.Center, _hvtPosition) >= 1f)
                .OrderBy(one => RaidWorldUtil.FlatDistance(one.Center, player)))
            {
                if (_scoutMarks.Count - before >= IntelMarks)
                    break;
                MarkScouted(site.Center, site.IsHuman ? "ARMED MEN" : "MUTANTS", site.IsHuman ? "gridObj_rednecks_2_01" : "gridObj_dogsEating_2_01");
            }

            int marks = _scoutMarks.Count - before;
            if (marks > 0 && price > 0)
                AddTradeCredits(-price, null);
            PluginServices.Coordinator?.NotifyContractToast(marks == 0 ? "NOTHING NEW" : marks + " MARKS  \u2022  MAP " + Presentation.ModKeys.NativeTag("Map", "M") + (price > 0 ? "\n-" + price + " CR" : string.Empty));
        }

        private static bool HasBandage()
        {
            Player player = Player.Instance;
            return player != null && player.Inventory != null && BandageTypes.Any(type => player.Inventory.getItemAmount(type) > 0 || (player.Hotbar != null && player.Hotbar.getItemAmount(type) > 0));
        }

        private static void Bandage(Character character, RaidEncounterIdentity identity)
        {
            Player player = Player.Instance;
            if (player == null || !BandageTypes.Any(type => player.Inventory.removeItemAmountFromPlayer(type, 1, false) > 0))
                return;
            character.health = Mathf.Min(character.maxHealth, character.health + character.maxHealth * BandageShare);
            RaidPeople.MarkHelped(identity);
            PluginServices.Coordinator?.NotifyContractToast(identity.Person.Name + " BANDAGED");
        }

        private void CleanupTalk()
        {
            _talkPoints.Clear();
            _silentSince.Clear();
            _callsAt.Clear();
            _greeted.Clear();
            _seenAt = 0f;
            _toldBy.Clear();
            _companion = string.Empty;
            foreach (Waypoint one in _leavers)
            {
                if (one != null)
                    UnityEngine.Object.Destroy(one.gameObject);
            }

            _leavers.Clear();
            _talkTimer = 0f;
        }
    }
}
