using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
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

    internal enum TalkSection
    {
        Primary = 0,
        Aid = 1,
        Barter = 2
    }

    internal enum TalkPage
    {
        Main = 0,
        /// <summary>What the player could give him.</summary>
        Give = 1,
        /// <summary>What he would buy.</summary>
        Sell = 2
    }

    /// <summary>One thing that can be asked of somebody.</summary>
    internal sealed class TalkOption
    {
        internal string Id = string.Empty;
        internal TalkSection Section;
        internal string Label = string.Empty;
        /// <summary>The price, effect, state, or refusal reason.</summary>
        internal string Note = string.Empty;
        /// <summary>Optional native item icon to draw beside the option.</summary>
        internal string ItemTypeId = string.Empty;
        internal bool Enabled = true;
        /// <summary>True for toggles/orders drawn in ink underline; false for transactions drawn in red underline.</summary>
        internal bool IsChoice;
        /// <summary>True when this option is the currently active order/mode.</summary>
        internal bool IsActive;
        /// <summary>True when executing this option should close the talk panel.</summary>
        internal bool Closes;
        /// <summary>Set when this option turns to another page of the menu.</summary>
        internal TalkPage? Opens;
        /// <summary>Returns a short status line for the panel footer (or empty).</summary>
        internal Func<string> Run;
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
        private const float BandageShare = 0.4f;
        private const float HurtBelow = 0.75f;
        private const float PlayerHurtBelow = 0.92f;
        private const string TalkTargetPrefix = "talk/";

        private readonly Dictionary<Character, ExtractionInteractable> _talkPoints = new Dictionary<Character, ExtractionInteractable>();
        private readonly Dictionary<Character, float> _callsAt = new Dictionary<Character, float>();
        /// <summary>Factions (or outsider ids) that have told the player what they know in this raid.</summary>
        private readonly HashSet<string> _toldBy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Pocket offers already purchased this raid ("personId|offerId").</summary>
        private readonly HashSet<string> _soldOffers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>People who have already patched up the player in this raid.</summary>
        private readonly HashSet<string> _patchedBy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _stashTold;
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
            TickEscortTime();
            TickJob();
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
            if (identity == null || identity.Person == null || !character.alive || character.dying || IsFighting(character) || identity.Wounded || identity.IsPrisoner || identity.Robbed)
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
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            if (identity.IsTeammate)
            {
                TeamMate mate = MateOf(character);
                if (mate != null && mate.Escort)
                    return "ESCORT" + (mate.LeavesAt > 0f ? " / " + MinutesLeft(mate) + " MIN" : string.Empty) + (!string.IsNullOrEmpty(identity.FactionId) ? " / " + WarPolicy.NameOf(identity.FactionId) : string.Empty);
                if (mate != null && mate.Recruited)
                    return "RECRUIT / JOINS ON EXTRACT";
                string teamRank = PluginServices.Catalog?.Team != null ? TeamPolicy.Rank(PluginServices.Catalog.Team, identity.Person).Label : string.Empty;
                return "YOUR MAN" + (teamRank.Length > 0 ? " / " + teamRank : string.Empty);
            }

            string rank = identity.IsChief ? " / CHIEF" : identity.IsLeader ? " / LEADER" : string.Empty;
            if (identity.IsOutsider)
                return "OUTSIDER / " + (identity.IsFriend ? "FRIEND" : FactionStandingPolicy.FormatStanceLabel(GetLiveStance(identity)));

            int standing = FactionStandingPolicy.GetStanding(profile, identity.FactionId);
            string signed = standing > 0 ? "+" + standing : standing.ToString();
            string stance = identity.IsFriend ? "FRIEND" : DiplomacyPolicy.IsMember(profile?.War, identity.FactionId) ? "MEMBER"
                : FactionStandingPolicy.FormatStanceLabel(GetLiveStance(identity));
            return WarPolicy.NameOf(identity.FactionId) + rank + " / REP " + signed + " / " + stance;
        }

        /// <summary>Optional second context line (e.g., at base roster count).</summary>
        internal string ContextOf(Character character)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (identity == null || identity.IsTeammate || identity.IsOutsider || _raid == null || !_raid.IsBase)
                return string.Empty;
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            if (identity.IsChief)
                return "AT BASE / ROSTER " + PeopleRoster.CountMen(profile, identity.FactionId) + "/" + PeopleRoster.FactionSize;
            return "AT BASE";
        }

        internal static string StateOf(Character character)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            TeamMate mate = identity.IsTeammate ? MateOf(character) : null;
            int hp = Mathf.RoundToInt(100f * character.health / Mathf.Max(1f, character.maxHealth));
            if (mate != null)
            {
                string mateArms = mate.HasLoadedGun ? "GUN " + mate.Rounds + " RDS" : "MELEE";
                int maxBand = PluginServices.Catalog?.Team?.MaxBandages ?? 3;
                string band = !mate.IsGuest ? " / BANDAGES " + mate.Bandages + "/" + maxBand : string.Empty;
                return "HP " + hp + "% / " + mateArms + band;
            }

            string arms = PeopleRoster.IsGunman(identity.Person.Model) ? "GUN" : "MELEE";
            string wound = identity.Person.WoundedFor > 0 && !identity.Helped && !identity.Treated ? " / WOUNDED" : string.Empty;
            return "HP " + hp + "%" + wound + " / " + arms
                + (identity.Person.Traits.Count > 0 ? " / " + string.Join(", ", identity.Person.Traits.ToArray()) : string.Empty);
        }

        internal static string MateTraitsOf(Character character)
        {
            RaidEncounterIdentity identity = character != null ? character.GetComponent<RaidEncounterIdentity>() : null;
            if (identity == null || !identity.IsTeammate || identity.Person == null || identity.Person.Traits.Count == 0)
                return string.Empty;
            return string.Join(", ", identity.Person.Traits.ToArray());
        }

        internal string SectionTitle(Character character, TalkSection section)
        {
            RaidEncounterIdentity identity = character != null ? character.GetComponent<RaidEncounterIdentity>() : null;
            bool isMate = identity != null && identity.IsTeammate;
            bool isBase = _raid != null && _raid.IsBase;
            switch (section)
            {
                case TalkSection.Primary: return isMate ? "ORDERS" : isBase ? "FACTION" : "FIELD";
                case TalkSection.Aid: return isMate ? "SUPPLIES / AID" : "AID / FAVOR";
                default: return "POCKET BARTER";
            }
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

            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            ContentCatalog catalog = PluginServices.Catalog;
            bool isBase = _raid != null && _raid.IsBase;
            bool isOutsider = identity.IsOutsider;
            bool isMember = !isOutsider && DiplomacyPolicy.IsMember(profile?.War, identity.FactionId);
            bool isFriendly = !isOutsider && (isMember || FactionStandingPolicy.IsFriendly(profile, identity.FactionId));
            bool isFriend = identity.IsFriend;
            Person person = identity.Person;
            DealStance stance = StanceFor(identity);

            // ---- Primary section (Field actions or Base Chief faction action) ----
            if (isOutsider && PluginServices.Team != null)
            {
                string refusal = PluginServices.Team.FindRecruitRefusal(identity);
                all.Add(new TalkOption
                {
                    Id = "recruit", Section = TalkSection.Primary,
                    Label = "RECRUIT", Note = refusal.Length > 0 ? refusal : PluginServices.Team.PriceText(identity),
                    Enabled = refusal.Length == 0, Closes = true,
                    Run = () => { Recruit(character); return identity.Person.Name + " FOLLOWS"; }
                });
            }

            // Map marks are NEVER sold by people in their own base.
            if (PersonDealPolicy.CanBuyMapMarks(isBase))
            {
                string intelKey = isOutsider ? "outsider:" + identity.Person.Id : identity.FactionId;
                int count = PersonDealPolicy.MapMarksCount(person, isOutsider, _worldSeed);
                int price = PersonDealPolicy.MapMarksPrice(person, stance, _worldSeed, count);
                bool told = _toldBy.Contains(intelKey);
                bool afford = price <= CreditsLeft;
                all.Add(new TalkOption
                {
                    Id = "intel", Section = TalkSection.Primary,
                    Label = "BUY " + count + " MAP MARKS",
                    Note = told ? "DONE" : price == 0 ? "FREE" : afford ? price + " CR" : "NEEDS " + price + " CR",
                    Enabled = !told && afford,
                    Run = () => BuyIntel(intelKey, count, person, stance)
                });
            }

            Vector3 unusedStash;
            bool hasStash = !isBase && TryFindNearestUnraidedStash(out unusedStash);
            if (PersonDealPolicy.CanBuyStashTip(isBase, hasStash))
            {
                int count = Math.Min(PersonDealPolicy.StashTipCount(person), UnraidedStashes().Count);
                int price = PersonDealPolicy.StashTipPrice(person, stance, _worldSeed, count);
                bool afford = price <= CreditsLeft;
                all.Add(new TalkOption
                {
                    Id = "stash", Section = TalkSection.Primary,
                    Label = count > 1 ? "BUY " + count + " STASH TIPS" : "BUY STASH TIP",
                    Note = _stashTold ? "DONE" : price == 0 ? "FREE" : afford ? price + " CR" : "NEEDS " + price + " CR",
                    Enabled = !_stashTold && afford,
                    Run = () => BuyStashTip(price, count)
                });
            }

            if (!isOutsider && !isBase && PluginServices.Team != null)
            {
                EscortTerms terms = PersonDealPolicy.TermsFor(person, stance, _worldSeed, catalog, character.health / Mathf.Max(1f, character.maxHealth));
                string refusal = CompanionRefusal(identity, terms);
                all.Add(new TalkOption
                {
                    Id = "escort", Section = TalkSection.Primary,
                    Label = isFriend ? "COME ALONG" : "HIRE ESCORT", Note = refusal.Length > 0 ? refusal : TermsText(terms),
                    ItemTypeId = terms.GoodsTypeId,
                    Enabled = refusal.Length == 0, Closes = true,
                    Run = () => TakeAlong(character, identity, terms)
                });
            }

            AddJobOption(all, character, identity, isBase);

            if (!isOutsider && isBase && identity.IsChief)
            {
                bool sentThisRaid = CapturedFacts.SuppliedFactions.Exists(f => string.Equals(f, identity.FactionId, StringComparison.OrdinalIgnoreCase));
                string refusal = DiplomacyPolicy.InPersonSupplyRefusal(profile, identity.FactionId, CreditsLeft, sentThisRaid);
                bool atCap = FactionStandingPolicy.GetStanding(profile, identity.FactionId) >= DiplomacyPolicy.SupplyMaxStanding;
                string effect = atCap ? "GRUDGES -" + DiplomacyPolicy.SupplyGrudge : "REP +1";
                all.Add(new TalkOption
                {
                    Id = "supplies", Section = TalkSection.Primary,
                    Label = "SEND SUPPLIES",
                    Note = refusal ?? (DiplomacyPolicy.SupplyCredits + " CR / " + effect),
                    Enabled = refusal == null,
                    Run = () => DeliverChiefSupplies(identity.FactionId)
                });
            }

            // ---- Aid / Favor section ----
            bool needsHeal = character.health < character.maxHealth * HurtBelow || (person.WoundedFor > 0 && !identity.Helped && !identity.Treated);
            if (needsHeal)
            {
                bool has = HasBandage();
                all.Add(new TalkOption
                {
                    Id = "bandage_him", Section = TalkSection.Aid,
                    Label = "BANDAGE HIM",
                    Note = !has ? "NEEDS 1 BANDAGE" : isFriend ? "1 BANDAGE" : "1 BANDAGE / BOND +" + PersonBondPolicy.CareBond(character.health / Mathf.Max(1f, character.maxHealth)),
                    Enabled = has,
                    Run = () => Bandage(character, identity)
                });
            }

            if (!isFriend && !identity.HasGrudge)
            {
                all.Add(new TalkOption
                {
                    Id = "give", Section = TalkSection.Aid,
                    Label = "GIVE ITEM", Note = "BOND " + identity.Bond + "/" + PersonBondPolicy.FriendBond,
                    IsChoice = true, Opens = TalkPage.Give
                });
            }

            Player player = Player.Instance;
            bool playerHurt = player != null && player.alive && player.health < player.maxHealth * PlayerHurtBelow;
            if (playerHurt && PersonDealPolicy.CanPatchPlayer(person.Has(PeopleRoster.Medic), isFriend, isMember, isFriendly, isBase))
            {
                bool patched = _patchedBy.Contains(identity.Person.Id);
                int price = PersonDealPolicy.PatchPlayerPrice(person, stance, _worldSeed);
                bool afford = price <= CreditsLeft;
                all.Add(new TalkOption
                {
                    Id = "patch_me", Section = TalkSection.Aid,
                    Label = "PATCH ME UP",
                    Note = patched ? "DONE" : price == 0 ? "FREE" : afford ? price + " CR" : "NEEDS " + price + " CR",
                    Enabled = !patched && afford,
                    Run = () => PatchPlayer(character, identity, price)
                });
            }

            AddDemandOption(all, character, identity, isBase);

            // ---- Pocket Barter section ----
            AddHaggleOption(all, identity, stance);
            all.Add(new TalkOption
            {
                Id = "sell", Section = TalkSection.Barter,
                Label = "SELL TO HIM", Note = "HAS " + PurseLeft(identity) + " CR",
                IsChoice = true, Opens = TalkPage.Sell
            });
            string sectorId = _raid != null ? _raid.SectorId : string.Empty;
            string freeKind;
            int freeSlot;
            bool hasFreeSlot = PluginServices.InventoryBridge != null && PluginServices.InventoryBridge.TryFindEmptyCarrySlot(false, out freeKind, out freeSlot);
            foreach (PersonOffer offer in PersonDealPolicy.PocketOffers(person, sectorId, _worldSeed, catalog, stance, identity.IsChief))
            {
                PersonOffer one = offer;
                string key = identity.Person.Id + "|" + one.OfferId;
                bool sold = _soldOffers.Contains(key);
                bool afford = one.Price <= CreditsLeft;
                string title = "BUY " + one.DisplayName.ToUpperInvariant() + (one.Amount > 1 ? " X" + one.Amount : string.Empty);
                string note = sold ? "SOLD"
                    : !afford ? "NEEDS " + one.Price + " CR"
                    : !hasFreeSlot ? "NO FREE SLOT / " + one.Price + " CR"
                    : one.Price + " CR";
                all.Add(new TalkOption
                {
                    Id = one.OfferId, Section = TalkSection.Barter,
                    Label = title,
                    Note = note,
                    ItemTypeId = one.TypeId,
                    Enabled = !sold && afford && hasFreeSlot,
                    Run = () => BuyPocketOffer(identity, key, one)
                });
            }

            int carriedShown = 0;
            for (int i = 0; i < identity.Carried.Count && carriedShown < 2; i++)
            {
                SerializedItem loot = identity.Carried[i];
                int price = PersonDealPolicy.CarriedPrice(person, loot, catalog, stance, _worldSeed);
                ItemCatalogEntry def = loot != null && catalog != null ? catalog.FindItem(loot.TypeId) : null;
                if (price <= 0 || def == null)
                    continue;
                SerializedItem itemRef = loot;
                int itemPrice = price;
                bool afford = itemPrice <= CreditsLeft;
                string label = "BUY " + NameWithState(itemRef, def) + (itemRef.Amount > 1 ? " X" + itemRef.Amount : string.Empty);
                string note = !afford ? "NEEDS " + itemPrice + " CR"
                    : !hasFreeSlot ? "NO FREE SLOT / " + itemPrice + " CR"
                    : itemPrice + " CR";
                all.Add(new TalkOption
                {
                    Id = "carried/" + carriedShown, Section = TalkSection.Barter,
                    Label = label,
                    Note = note,
                    ItemTypeId = itemRef.TypeId,
                    Enabled = afford && hasFreeSlot,
                    Run = () => BuyCarriedItem(identity, itemRef, def.DisplayName.ToUpperInvariant(), itemPrice)
                });
                carriedShown++;
            }

            return all;
        }

        /// <summary>A friend or hired man from a faction goes with the player until the raid ends, then back to his own.</summary>
        private string CompanionRefusal(RaidEncounterIdentity identity, EscortTerms terms)
        {
            if (_companion.Length > 0)
                return "1 PER RAID";
            if (GetLiveStance(identity.FactionId) == FactionStance.Hostile)
                return "REP TOO LOW";
            if (identity.IsLeader || identity.IsChief)
                return "LEADER";
            if (!terms.Available)
                return terms.Refusal;
            if (terms.Price > CreditsLeft)
                return "NEEDS " + terms.Price + " CR";
            if (terms.GoodsAmount > 0 && Owned(terms.GoodsTypeId) < terms.GoodsAmount)
                return "NEEDS " + terms.GoodsAmount + " " + terms.GoodsName.ToUpperInvariant();
            return string.Empty;
        }

        private static string TermsText(EscortTerms terms)
        {
            return (terms.GoodsAmount > 0 ? terms.GoodsAmount + " " + terms.GoodsName.ToUpperInvariant() : terms.Price > 0 ? terms.Price + " CR" : "FREE")
                + (terms.Minutes > 0 ? " / " + terms.Minutes + " MIN" : " / THIS RAID");
        }

        private string TakeAlong(Character character, RaidEncounterIdentity identity, EscortTerms terms)
        {
            if (!CanTalk(character) || CompanionRefusal(identity, terms).Length > 0)
                return string.Empty;
            if (terms.GoodsAmount > 0 && !TakeGoods(terms.GoodsTypeId, terms.GoodsAmount))
                return "NEEDS " + terms.GoodsAmount + " " + terms.GoodsName.ToUpperInvariant();
            if (terms.Price > 0)
                AddTradeCredits(-terms.Price, null);
            _companion = identity.Person.Id;
            Detach(character);
            character.target = null;
            PluginServices.Team.Accompany(character, identity, false);
            TeamMate hired = MateOf(character);
            if (hired != null && terms.Minutes > 0)
                hired.LeavesAt = Time.time + terms.Minutes * 60f;
            PersonSpeech.Say(character, PersonSpeech.ComesAlong);
            string msg = identity.Person.Name + " FOLLOWS" + (terms.Minutes > 0 ? " / " + terms.Minutes + " MIN" : string.Empty) + (terms.Price > 0 ? " / -" + terms.Price + " CR" : string.Empty);
            PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        /// <summary>Nobody who came along from a faction fights his own people: he leaves when they become the player's enemies.</summary>
        private void LetGo()
        {
            if (PluginServices.Team == null || _raid == null)
                return;
            foreach (TeamMate mate in PluginServices.Team.Mates.Where(one => one != null && one.Escort && one.IsUp
                && !string.IsNullOrEmpty(one.Identity.FactionId) && IsFactionHostile(one.Identity.FactionId)).ToList())
            {
                SendEscortAway(mate, true);
            }
        }

        private void SendEscortAway(TeamMate mate, bool turnedHostile)
        {
            if (mate == null || PluginServices.Team == null)
                return;
            Character man = mate.Character;
            if (turnedHostile)
                PersonSpeech.Say(man, PersonSpeech.LeavesTeam);
            string factionId = mate.Identity.FactionId;
            PluginServices.Team.Dismiss(mate);
            if (!string.IsNullOrEmpty(factionId))
            {
                FactionCombatAdapter.ConfigureFactionMember(man, turnedHostile || IsFactionHostile(factionId), factionId, false);
                RegisterFactionCharacter(man);
            }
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

        private const float LeaverSpeed = 2.6f;
        private readonly List<Waypoint> _leavers = new List<Waypoint>();
        private string _companion = string.Empty;

        private void AddMateOptions(List<TalkOption> all, TeamMate mate)
        {
            TeamDirector team = PluginServices.Team;
            if (team == null || mate == null)
                return;

            all.Add(new TalkOption
            {
                Id = "follow", Section = TalkSection.Primary,
                Label = "FOLLOW", Note = mate.Order == MateOrder.Follow ? "NOW" : string.Empty,
                Enabled = mate.Order != MateOrder.Follow, IsChoice = true, IsActive = mate.Order == MateOrder.Follow, Closes = true,
                Run = () => { ForOne(team, mate, team.OrderFollow); return mate.Person.Name + ": FOLLOW"; }
            });
            all.Add(new TalkOption
            {
                Id = "hold", Section = TalkSection.Primary,
                Label = "HOLD", Note = mate.Order == MateOrder.Hold ? "NOW" : string.Empty,
                Enabled = mate.Order != MateOrder.Hold, IsChoice = true, IsActive = mate.Order == MateOrder.Hold, Closes = true,
                Run = () => { ForOne(team, mate, team.OrderHold); return mate.Person.Name + ": HOLD"; }
            });

            bool holdingFire = mate.Fire == FireRule.Hold;
            all.Add(new TalkOption
            {
                Id = "fire_rule", Section = TalkSection.Primary,
                Label = holdingFire ? "FIRE AT WILL" : "HOLD FIRE",
                Note = holdingFire ? "NOW / HOLD FIRE" : "NOW / FIRE AT WILL",
                Enabled = true, IsChoice = true, Closes = false,
                Run = () =>
                {
                    FireRule next = holdingFire ? FireRule.Free : FireRule.Hold;
                    ForOne(team, mate, () => team.SetFireRule(next));
                    return mate.Person.Name + ": " + (next == FireRule.Hold ? "HOLD FIRE" : "FIRE AT WILL");
                }
            });

            int bags = mate.Identity.Carried.Count;
            if (bags > 0)
            {
                all.Add(new TalkOption
                {
                    Id = "drop_bags", Section = TalkSection.Primary,
                    Label = "DROP BAGS", Note = bags == 1 ? "1 ITEM" : bags + " ITEMS",
                    Enabled = true, IsChoice = false, Closes = true,
                    Run = () => { ForOne(team, mate, team.OrderDropBags); return mate.Person.Name + ": BAGS DROPPED"; }
                });
            }

            if (mate.Escort)
            {
                all.Add(new TalkOption
                {
                    Id = "dismiss", Section = TalkSection.Primary,
                    Label = "DISMISS", Note = "LEAVES SQUAD",
                    Enabled = true, IsChoice = false, Closes = true,
                    Run = () =>
                    {
                        string name = mate.Person.Name;
                        ForOne(team, mate, team.OrderDropBags);
                        SendEscortAway(mate, false);
                        PluginServices.Coordinator?.NotifyContractToast(name + " DISMISSED");
                        return name + " DISMISSED";
                    }
                });
            }

            if (mate.Escort && mate.LeavesAt > 0f)
            {
                int price = PersonDealPolicy.ExtendPrice(mate.Person, StanceFor(mate.Identity), _worldSeed);
                bool afford = price <= CreditsLeft;
                all.Add(new TalkOption
                {
                    Id = "extend", Section = TalkSection.Primary,
                    Label = "+" + PersonDealPolicy.ExtendMinutes + " MIN", Note = afford ? price + " CR" : "NEEDS " + price + " CR",
                    Enabled = afford,
                    Run = () =>
                    {
                        if (price > CreditsLeft)
                            return "NEEDS " + price + " CR";
                        AddTradeCredits(-price, null);
                        mate.LeavesAt += PersonDealPolicy.ExtendMinutes * 60f;
                        mate.LeaveWarned = false;
                        return mate.Person.Name + ": " + MinutesLeft(mate) + " MIN / -" + price + " CR";
                    }
                });
            }

            // ---- Supplies / Aid ----
            if (!mate.IsGuest && mate.Weapon != null && mate.Weapon.IsGun)
            {
                int handful = team.HandfulRoundsFor(mate);
                bool full = mate.Rounds >= mate.Weapon.MaxRounds;
                all.Add(new TalkOption
                {
                    Id = "give_ammo", Section = TalkSection.Aid,
                    Label = "GIVE AMMO",
                    Note = handful > 0 ? "+" + handful + " RDS" : full ? "FULL" : "NO AMMO",
                    Enabled = handful > 0, Closes = false,
                    Run = () =>
                    {
                        int given = team.GiveRoundsTo(mate);
                        return given > 0 ? mate.Person.Name + ": +" + given + " RDS" : "NO AMMO";
                    }
                });
            }

            if (!mate.IsGuest)
            {
                string refusal;
                bool canGive = team.CanGiveBandageTo(mate, out refusal);
                int maxBand = PluginServices.Catalog?.Team?.MaxBandages ?? 3;
                all.Add(new TalkOption
                {
                    Id = "give_bandage", Section = TalkSection.Aid,
                    Label = "GIVE BANDAGE",
                    Note = canGive ? mate.Bandages + "/" + maxBand : refusal,
                    Enabled = canGive, Closes = false,
                    Run = () => team.GiveBandageTo(mate) ? mate.Person.Name + ": +1 BANDAGE" : "NEEDS 1 BANDAGE"
                });
            }

            if (team.CanNursePlayer(mate))
            {
                all.Add(new TalkOption
                {
                    Id = "bandage_me", Section = TalkSection.Aid,
                    Label = "BANDAGE ME", Note = "HEALS YOU",
                    Enabled = true, Closes = true,
                    Run = () => { team.OrderNurseFrom(mate); return mate.Person.Name + ": BANDAGING YOU"; }
                });
            }

            if (TeamDirector.NeedsBandage(mate))
            {
                all.Add(new TalkOption
                {
                    Id = "bandage_self", Section = TalkSection.Aid,
                    Label = "BANDAGE YOURSELF", Note = string.Empty,
                    Enabled = true, Closes = true,
                    Run = () => { ForOne(team, mate, team.OrderBandage); return mate.Person.Name + ": BANDAGING"; }
                });
            }
        }

        private static void ForOne(TeamDirector team, TeamMate mate, Action order)
        {
            TeamMate before = team.Selected;
            team.Select(mate);
            order();
            team.Select(before);
        }

        /// <summary>What the player can still spend. Recruits are paid at home, so what they cost is spoken for.</summary>
        internal long CreditsLeft
        {
            get
            {
                return (long)(PluginServices.Coordinator?.CurrentProfile?.Credits ?? 0) + CapturedFacts.TradeCredits - (PluginServices.Team?.OwedToRecruits ?? 0);
            }
        }

        /// <summary>The closest groups that are not of his own side. Never used inside a base.</summary>
        private string BuyIntel(string intelKey, int limit, Person person, DealStance stance)
        {
            Vector3 player;
            if (!PersonDealPolicy.CanBuyMapMarks(_raid != null && _raid.IsBase)
                || PersonDealPolicy.MapMarksPrice(person, stance, _worldSeed, limit) > CreditsLeft || !RaidWorldUtil.TryGetPlayerPosition(out player) || !_toldBy.Add(intelKey))
                return string.Empty;
            int before = _scoutMarks.Count;
            foreach (GroupSite site in _sites.Where(one => !_hasHvtPosition || RaidWorldUtil.FlatDistance(one.Center, _hvtPosition) >= 1f)
                .OrderBy(one => RaidWorldUtil.FlatDistance(one.Center, player)))
            {
                if (_scoutMarks.Count - before >= limit)
                    break;
                MarkScouted(site.Center, site.IsHuman ? "ARMED MEN" : "MUTANTS", site.IsHuman ? "gridObj_rednecks_2_01" : "gridObj_dogsEating_2_01");
            }

            // Only what he knew that the player did not is paid for.
            int marks = _scoutMarks.Count - before;
            int price = marks > 0 ? PersonDealPolicy.MapMarksPrice(person, stance, _worldSeed, marks) : 0;
            if (marks > 0 && price > 0)
                AddTradeCredits(-price, null);
            string msg = marks == 0 ? "NOTHING NEW" : marks + " MARKS / MAP " + Presentation.ModKeys.NativeTag("Map", "M") + (price > 0 ? " / -" + price + " CR" : string.Empty);
            PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        private bool TryFindNearestUnraidedStash(out Vector3 position)
        {
            List<Vector3> all = UnraidedStashes();
            position = all.Count > 0 ? all[0] : Vector3.zero;
            return all.Count > 0;
        }

        /// <summary>Those that are neither emptied nor on the map yet, the closest first.</summary>
        private List<Vector3> UnraidedStashes()
        {
            List<Vector3> all = new List<Vector3>();
            FieldCacheService caches = PluginServices.FieldCaches as FieldCacheService;
            Vector3 player;
            if (caches == null || caches.CacheCount == 0 || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return all;
            for (int i = 0; i < caches.CacheCount; i++)
            {
                string id, guards;
                Vector3 at;
                caches.DescribeCache(i, out id, out at, out guards);
                if (!caches.IsRaided(id) && !_scoutMarks.Exists(mark => mark != null && RaidWorldUtil.FlatDistance(mark.transform.position, at) < ScoutMarkSpacing))
                    all.Add(at);
            }

            return all.OrderBy(at => RaidWorldUtil.FlatDistance(at, player)).ToList();
        }

        private string BuyStashTip(int price, int count)
        {
            Vector3 stash;
            if (_stashTold || price > CreditsLeft || !PersonDealPolicy.CanBuyStashTip(_raid != null && _raid.IsBase, TryFindNearestUnraidedStash(out stash)))
                return "NO STASH FOUND";
            _stashTold = true;
            if (price > 0)
                AddTradeCredits(-price, null);
            int marked = 0;
            foreach (Vector3 at in UnraidedStashes().Take(count))
            {
                MarkScouted(at, "STASH", null);
                marked++;
            }

            string msg = (marked > 1 ? marked + " STASHES" : "STASH") + " MARKED / MAP " + Presentation.ModKeys.NativeTag("Map", "M") + (price > 0 ? " / -" + price + " CR" : string.Empty);
            PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        private string DeliverChiefSupplies(string factionId)
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            bool sent = CapturedFacts.SuppliedFactions.Exists(f => string.Equals(f, factionId, StringComparison.OrdinalIgnoreCase));
            string refusal = DiplomacyPolicy.InPersonSupplyRefusal(profile, factionId, CreditsLeft, sent);
            if (refusal != null)
                return refusal;
            AddTradeCredits(-DiplomacyPolicy.SupplyCredits, null);
            CapturedFacts.SuppliedFactions.Add(factionId);
            string msg = WarPolicy.NameOf(factionId) + ": SUPPLIES -" + DiplomacyPolicy.SupplyCredits + " CR";
            PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        private string PatchPlayer(Character character, RaidEncounterIdentity identity, int price)
        {
            Player player = Player.Instance;
            if (player == null || !player.alive || _patchedBy.Contains(identity.Person.Id) || price > CreditsLeft)
                return string.Empty;
            _patchedBy.Add(identity.Person.Id);
            if (price > 0)
                AddTradeCredits(-price, null);
            global::InvItem bandage = Singleton<global::ItemsDatabase>.Instance != null
                ? Singleton<global::ItemsDatabase>.Instance.getItem(identity.Person.Has(PeopleRoster.Medic) ? "bandages_alcohol" : "bandages", false) : null;
            if (bandage != null && bandage.effects != null && bandage.effects.Count > 0 && player.effects != null)
            {
                foreach (global::InvItemEffect effect in bandage.effects)
                    player.effects.activate(effect);
            }
            else
            {
                player.health = Mathf.Min(player.maxHealth, player.health + player.maxHealth * BandageShare);
            }

            string msg = "BANDAGED BY " + identity.Person.Name + (price > 0 ? " / -" + price + " CR" : string.Empty);
            PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        private string BuyPocketOffer(RaidEncounterIdentity identity, string key, PersonOffer offer)
        {
            if (_soldOffers.Contains(key))
                return "SOLD";
            if (offer.Price > CreditsLeft)
                return "NEEDS " + offer.Price + " CR";
            IInventoryBridge bridge = PluginServices.InventoryBridge;
            string kind;
            int slot;
            if (bridge == null || !bridge.TryFindEmptyCarrySlot(false, out kind, out slot))
                return "NO FREE SLOT";
            string error;
            if (!bridge.TryMaterializeItemToSlot(kind, slot, ItemOf(offer), out error))
                return (error ?? "FAILED").ToUpperInvariant();
            _soldOffers.Add(key);
            AddTradeCredits(-offer.Price, null);
            string msg = "BOUGHT " + offer.DisplayName.ToUpperInvariant() + (offer.Amount > 1 ? " X" + offer.Amount : string.Empty) + " / -" + offer.Price + " CR";
            PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        private string BuyCarriedItem(RaidEncounterIdentity identity, SerializedItem carried, string displayName, int price)
        {
            if (!identity.Carried.Contains(carried))
                return "SOLD";
            if (price > CreditsLeft)
                return "NEEDS " + price + " CR";
            IInventoryBridge bridge = PluginServices.InventoryBridge;
            string kind;
            int slot;
            if (bridge == null || !bridge.TryFindEmptyCarrySlot(false, out kind, out slot))
                return "NO FREE SLOT";
            string error;
            if (!bridge.TryMaterializeItemToSlot(kind, slot, carried.Clone(), out error))
                return (error ?? "FAILED").ToUpperInvariant();
            identity.Carried.Remove(carried);
            AddTradeCredits(-price, null);
            string msg = "BOUGHT " + displayName + (carried.Amount > 1 ? " X" + carried.Amount : string.Empty) + " / -" + price + " CR";
            PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        private static bool HasBandage()
        {
            Player player = Player.Instance;
            return player != null && player.Inventory != null && BandageTypes.Any(type => player.Inventory.getItemAmount(type) > 0 || (player.Hotbar != null && player.Hotbar.getItemAmount(type) > 0));
        }

        private string Bandage(Character character, RaidEncounterIdentity identity)
        {
            Player player = Player.Instance;
            if (player == null || !BandageTypes.Any(type => player.Inventory.removeItemAmountFromPlayer(type, 1, false) > 0))
                return "NEEDS 1 BANDAGE";
            int bond = identity.IsFriend ? 0 : PersonBondPolicy.CareBond(character.health / Mathf.Max(1f, character.maxHealth));
            character.health = Mathf.Min(character.maxHealth, character.health + character.maxHealth * BandageShare);
            RaidPeople.MarkTreated(identity);
            bool friend = RaidPeople.AddBond(identity, bond);
            if (friend)
                PersonSpeech.Say(character, PersonSpeech.Friend);
            _baseLife?.ClearWound(character);
            string msg = identity.Person.Name + " BANDAGED" + BondText(identity, bond, friend);
            PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        private void CleanupTalk()
        {
            _talkPoints.Clear();
            _silentSince.Clear();
            _callsAt.Clear();
            _greeted.Clear();
            _seenAt = 0f;
            _toldBy.Clear();
            _soldOffers.Clear();
            _patchedBy.Clear();
            _stashTold = false;
            _companion = string.Empty;
            CleanupDeals();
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
