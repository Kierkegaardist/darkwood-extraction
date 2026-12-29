using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Player = global::Player;

    /// <summary>Gifts, sales, haggling, threats, jobs and the time of a hired man. The rules are in the domain.</summary>
    public sealed partial class EncounterDirector
    {
        private const float LeaveWarning = 60f;

        /// <summary>By which a man multiplies his prices since the player has haggled with him.</summary>
        private readonly Dictionary<string, double> _haggled = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _spent = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>How often a man has been given an item of a type ("personId|typeId").</summary>
        private readonly Dictionary<string, int> _given = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Those whose job is taken, done or lost.</summary>
        private readonly HashSet<string> _jobsTaken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private PersonJob _job;
        private Character _jobGiver;
        private RaidEncounterIdentity _jobIdentity;
        private int _jobKillsBefore;

        private void CleanupDeals()
        {
            _haggled.Clear();
            _spent.Clear();
            _given.Clear();
            _jobsTaken.Clear();
            _job = null;
            _jobGiver = null;
            _jobIdentity = null;
        }

        private DealStance StanceFor(RaidEncounterIdentity identity)
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            bool outsider = string.IsNullOrEmpty(identity.FactionId);
            bool member = !outsider && DiplomacyPolicy.IsMember(profile?.War, identity.FactionId);
            double haggle;
            return new DealStance
            {
                IsOutsider = outsider,
                IsMember = member,
                IsFriendly = !outsider && (member || FactionStandingPolicy.IsFriendly(profile, identity.FactionId)),
                IsFriend = identity.IsFriend,
                Bond = identity.Bond,
                Haggle = _haggled.TryGetValue(identity.Person.Id, out haggle) ? haggle : 1.0
            };
        }

        private static string BondText(RaidEncounterIdentity identity, int bond, bool friend)
        {
            return friend ? " / NOW A FRIEND" : bond > 0 ? " / BOND +" + bond + " (" + identity.Bond + "/" + PersonBondPolicy.FriendBond + ")" : string.Empty;
        }

        private static string NameWithState(SerializedItem item, ItemCatalogEntry def)
        {
            double condition = PersonDealPolicy.Condition(item, def);
            return def.DisplayName.ToUpperInvariant() + (condition < 0.995 ? " " + Mathf.RoundToInt((float)condition * 100f) + "%" : string.Empty);
        }

        // ---- the player's things ----

        /// <summary>What the player could part with: nothing in his hands, nothing issued, no keys.</summary>
        private static List<KeyValuePair<NativeItemReference, SerializedItem>> Goods()
        {
            var all = new List<KeyValuePair<NativeItemReference, SerializedItem>>();
            DarkwoodInventoryBridge bridge = PluginServices.InventoryBridge as DarkwoodInventoryBridge;
            if (bridge == null)
                return all;
            foreach (NativeItemReference one in bridge.ListCarryableItems(false))
            {
                if (one.IsActiveOrEquipped || one.NativeIsRecipe || one.NativeIsWorkbenchUpgrade)
                    continue;
                SerializedItem item = bridge.Peek(one);
                if (item != null && PersonDealPolicy.IsGoods(item, PluginServices.Catalog))
                    all.Add(new KeyValuePair<NativeItemReference, SerializedItem>(one, item));
            }

            return all;
        }

        private static int Owned(string typeId)
        {
            return Goods().Where(one => one.Value.TypeId == typeId).Sum(one => Math.Max(1, one.Value.Amount));
        }

        /// <summary>Takes some of one stack away from the player for good. The rest stays where it was.</summary>
        private bool TakeSome(NativeItemReference reference, int amount, out SerializedItem taken, out string error)
        {
            IInventoryBridge bridge = PluginServices.InventoryBridge;
            if (!bridge.TryRemoveFullStack(reference, out taken, out error))
                return false;
            int all = Math.Max(1, taken.Amount);
            if (amount >= all)
            {
                if (!string.IsNullOrEmpty(taken.InstanceId))
                    CapturedFacts.SoldInstanceIds.Add(taken.InstanceId);
                return true;
            }

            SerializedItem rest = taken.Clone();
            rest.Amount = all - amount;
            if (!bridge.TryMaterializeItemToSlot(reference.ContainerKind, reference.SlotIndex, rest, out error))
            {
                string failed;
                bridge.TryMaterializeItemToSlot(reference.ContainerKind, reference.SlotIndex, taken, out failed);
                return false;
            }

            taken.Amount = amount;
            return true;
        }

        private bool TakeGoods(string typeId, int amount)
        {
            if (Owned(typeId) < amount)
                return false;
            foreach (KeyValuePair<NativeItemReference, SerializedItem> one in Goods().Where(one => one.Value.TypeId == typeId).OrderBy(one => one.Value.Amount).ToList())
            {
                if (amount <= 0)
                    break;
                int part = Math.Min(amount, Math.Max(1, one.Value.Amount));
                SerializedItem taken;
                string error;
                if (TakeSome(one.Key, part, out taken, out error))
                    amount -= part;
            }

            return amount <= 0;
        }

        // ---- pages ----

        internal List<TalkOption> TalkOptions(Character character, TalkPage page)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (page == TalkPage.Main || identity.IsTeammate)
                return TalkOptions(character);
            List<TalkOption> all = new List<TalkOption> { new TalkOption { Id = "back", Label = "BACK", IsChoice = true, Opens = TalkPage.Main } };
            if (page == TalkPage.Give)
                AddGifts(all, character, identity);
            else
                AddSales(all, identity);
            return all;
        }

        internal string SectionTitle(Character character, TalkSection section, TalkPage page)
        {
            if (page == TalkPage.Main)
                return SectionTitle(character, section);
            return section == TalkSection.Primary ? (page == TalkPage.Give ? "GIVE ITEM" : "SELL TO HIM") : "YOUR BAG";
        }

        private static TalkOption Fact(string label, string note, string itemTypeId = "")
        {
            return new TalkOption { Id = "fact/" + label, Label = label, Note = note, ItemTypeId = itemTypeId, Enabled = false };
        }

        private void AddGifts(List<TalkOption> all, Character character, RaidEncounterIdentity identity)
        {
            ContentCatalog catalog = PluginServices.Catalog;
            Person person = identity.Person;
            ItemCatalogEntry wanted = PersonBondPolicy.Wanted(person, _worldSeed, catalog);
            all.Add(Fact("BOND", identity.Bond + "/" + PersonBondPolicy.FriendBond));
            if (wanted != null)
                all.Add(Fact("WANTS", wanted.DisplayName.ToUpperInvariant()));
            all.Add(Fact("LIKES", PersonBondPolicy.Likes(person)));
            all.Add(Fact("DISLIKES", PersonBondPolicy.Dislikes(person)));

            var rows = new List<KeyValuePair<int, TalkOption>>();
            HashSet<string> shown = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<NativeItemReference, SerializedItem> one in Goods())
            {
                SerializedItem item = one.Value;
                NativeItemReference reference = one.Key;
                ItemCatalogEntry def = catalog.FindItem(item.TypeId);
                string name = NameWithState(item, def);
                int before;
                _given.TryGetValue(person.Id + "|" + item.TypeId, out before);
                int amount = PersonBondPolicy.GiftAmount(item, catalog);
                int bond = PersonBondPolicy.GiftBond(person, item, amount, _worldSeed, catalog, before);
                if (bond <= 0 || !shown.Add(name + "|" + amount))
                    continue;
                rows.Add(new KeyValuePair<int, TalkOption>(bond, new TalkOption
                {
                    Id = "give/" + item.TypeId + "/" + shown.Count, Section = TalkSection.Aid,
                    Label = "GIVE " + (amount > 1 ? amount + " " : string.Empty) + name,
                    Note = identity.Bond + bond >= PersonBondPolicy.FriendBond ? "FRIEND" : "BOND +" + bond,
                    ItemTypeId = item.TypeId,
                    Run = () => Give(character, identity, reference, amount, bond, name)
                }));
            }

            all.AddRange(rows.OrderByDescending(row => row.Key).Select(row => row.Value));
            if (rows.Count == 0)
                all.Add(new TalkOption { Id = "none", Section = TalkSection.Aid, Label = "NOTHING TO GIVE", Enabled = false });
        }

        private string Give(Character character, RaidEncounterIdentity identity, NativeItemReference reference, int amount, int bond, string name)
        {
            SerializedItem taken;
            string error;
            if (identity.IsFriend)
                return string.Empty;
            if (!TakeSome(reference, amount, out taken, out error))
                return "FAILED";
            string key = identity.Person.Id + "|" + taken.TypeId;
            int before;
            _given.TryGetValue(key, out before);
            _given[key] = before + 1;
            bool friend = RaidPeople.AddBond(identity, bond);
            if (friend)
                PersonSpeech.Say(character, PersonSpeech.Friend);
            string msg = identity.Person.Name + BondText(identity, bond, friend);
            if (friend)
                PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        private int PurseLeft(RaidEncounterIdentity identity)
        {
            int spent;
            _spent.TryGetValue(identity.Person.Id, out spent);
            return Math.Max(0, PersonDealPolicy.Purse(identity.Person, _worldSeed, identity.IsOutsider, identity.IsChief) - spent);
        }

        private void AddSales(List<TalkOption> all, RaidEncounterIdentity identity)
        {
            ContentCatalog catalog = PluginServices.Catalog;
            Person person = identity.Person;
            int purse = PurseLeft(identity);
            ItemCatalogEntry wanted = PersonBondPolicy.Wanted(person, _worldSeed, catalog);
            all.Add(Fact("HAS", purse + " CR"));
            all.Add(Fact("BUYS", PersonBondPolicy.Likes(person) + (wanted != null && PersonBondPolicy.KindOf(wanted) != PersonBondPolicy.Likes(person) ? ", " + wanted.DisplayName.ToUpperInvariant() : string.Empty)));
            int count = 0;
            foreach (KeyValuePair<NativeItemReference, SerializedItem> one in Goods())
            {
                SerializedItem item = one.Value;
                NativeItemReference reference = one.Key;
                int unit = PersonDealPolicy.SellPrice(person, item, catalog, _worldSeed);
                if (unit <= 0)
                    continue;
                int amount = Math.Min(Math.Max(1, item.Amount), purse / unit);
                bool can = amount > 0;
                int price = unit * Math.Max(1, amount);
                string name = NameWithState(item, catalog.FindItem(item.TypeId));
                all.Add(new TalkOption
                {
                    Id = "sell/" + count++, Section = TalkSection.Barter,
                    Label = "SELL " + (amount > 1 ? amount + " " : string.Empty) + name,
                    Note = can ? "+" + price + " CR" : "COSTS " + unit + " CR",
                    ItemTypeId = item.TypeId, Enabled = can,
                    Run = () => SellTo(identity, reference, amount, price, name)
                });
            }

            if (count == 0)
                all.Add(new TalkOption { Id = "none", Section = TalkSection.Barter, Label = "NOTHING HE BUYS", Enabled = false });
        }

        private string SellTo(RaidEncounterIdentity identity, NativeItemReference reference, int amount, int price, string name)
        {
            SerializedItem taken;
            string error;
            if (price > PurseLeft(identity) || !TakeSome(reference, amount, out taken, out error))
                return "FAILED";
            int spent;
            _spent.TryGetValue(identity.Person.Id, out spent);
            _spent[identity.Person.Id] = spent + price;
            AddTradeCredits(price, null);
            return "SOLD " + (amount > 1 ? amount + " " : string.Empty) + name + " / +" + price + " CR";
        }

        // ---- haggling ----

        private void AddHaggleOption(List<TalkOption> all, RaidEncounterIdentity identity, DealStance stance)
        {
            bool done = _haggled.ContainsKey(identity.Person.Id);
            int chance = PersonDealPolicy.HaggleChance(identity.Person, stance);
            int win = Mathf.RoundToInt((float)(1.0 - PersonDealPolicy.HaggleWin) * 100f), loss = Mathf.RoundToInt((float)(PersonDealPolicy.HaggleLoss - 1.0) * 100f);
            all.Add(new TalkOption
            {
                Id = "haggle", Section = TalkSection.Barter,
                Label = "HAGGLE",
                Note = done ? (stance.Haggle < 1.0 ? "PRICES -" + win + "%" : "PRICES +" + loss + "%") : chance + "%: -" + win + "% / ELSE +" + loss + "%",
                Enabled = !done,
                Run = () =>
                {
                    if (_haggled.ContainsKey(identity.Person.Id))
                        return string.Empty;
                    bool won = PersonDealPolicy.Succeeds(identity.Person, "haggle", _worldSeed, chance);
                    _haggled[identity.Person.Id] = won ? PersonDealPolicy.HaggleWin : PersonDealPolicy.HaggleLoss;
                    return won ? "PRICES -" + win + "%" : "REFUSED / PRICES +" + loss + "%";
                }
            });
        }

        // ---- threats ----

        private void AddDemandOption(List<TalkOption> all, Character character, RaidEncounterIdentity identity, bool isBase)
        {
            if (isBase || identity.IsFriend || identity.IsLeader || identity.IsChief)
                return;
            int chance = DemandChanceFor(character, identity);
            all.Add(new TalkOption
            {
                Id = "demand", Section = TalkSection.Aid,
                Label = "DEMAND GOODS", Note = chance + "% / ELSE HOSTILE",
                Closes = true,
                Run = () => Demand(character, identity)
            });
        }

        private static int DemandChanceFor(Character character, RaidEncounterIdentity identity)
        {
            Player player = Player.Instance;
            bool gun = player != null && !global::InvItemClass.isNull(player.currentItem) && player.currentItem.baseClass != null && player.currentItem.baseClass.isFirearm;
            int men = PluginServices.Team == null ? 0 : PluginServices.Team.Mates.Count(mate => mate != null && mate.IsUp && !mate.Down
                && RaidWorldUtil.FlatDistance(mate.transform.position, character.transform.position) < SeenRange);
            return PersonDealPolicy.DemandChance(identity.Person, gun, men, character.health / Mathf.Max(1f, character.maxHealth));
        }

        /// <summary>He hands over what he would sell and what he has on him, or he and his go for the player.</summary>
        private string Demand(Character character, RaidEncounterIdentity identity)
        {
            if (!CanTalk(character))
                return string.Empty;
            Person person = identity.Person;
            string msg;
            if (!PersonDealPolicy.Succeeds(person, "demand", _worldSeed, DemandChanceFor(character, identity)))
            {
                PersonSpeech.Say(character, PersonSpeech.Attack);
                OnHitByPlayer(character, identity);
                FactionCombatAdapter.SetHostileToPlayer(character, true, Player.Instance != null ? Player.Instance.transform : null);
                return person.Name + " REFUSED";
            }

            int items = 0;
            DealStance stance = StanceFor(identity);
            foreach (PersonOffer offer in PersonDealPolicy.PocketOffers(person, _raid != null ? _raid.SectorId : string.Empty, _worldSeed, PluginServices.Catalog, stance, false))
            {
                string kind, error;
                int slot;
                if (!_soldOffers.Contains(person.Id + "|" + offer.OfferId) && PluginServices.InventoryBridge.TryFindEmptyCarrySlot(false, out kind, out slot)
                    && PluginServices.InventoryBridge.TryMaterializeItemToSlot(kind, slot, ItemOf(offer), out error))
                    items++;
            }

            int purse = PurseLeft(identity);
            _spent[person.Id] = int.MaxValue / 2;
            AddTradeCredits(purse, null);
            RaidPeople.MarkRobbed(identity);
            if (_jobIdentity == identity)
                EndJob();
            msg = person.Name + ": +" + purse + " CR" + (items > 0 ? " / +" + items + (items == 1 ? " ITEM" : " ITEMS") : string.Empty) + " / GRUDGE";
            PluginServices.Coordinator?.NotifyContractToast(msg);
            return msg;
        }

        private static SerializedItem ItemOf(PersonOffer offer)
        {
            ItemCatalogEntry def = PluginServices.Catalog?.FindItem(offer.TypeId);
            return new SerializedItem
            {
                TypeId = offer.TypeId,
                Amount = Math.Max(1, offer.Amount),
                Durability = def != null && def.NominalDurability > 0f ? def.NominalDurability : -1f,
                Origin = ItemOrigin.Standard
            };
        }

        // ---- jobs ----

        private void AddJobOption(List<TalkOption> all, Character character, RaidEncounterIdentity identity, bool isBase)
        {
            PersonJob job = isBase || identity.IsChief ? null : PersonDealPolicy.JobOf(identity.Person, _worldSeed);
            if (job == null)
                return;
            bool mine = _jobIdentity == identity;
            bool taken = _jobsTaken.Contains(identity.Person.Id);
            all.Add(new TalkOption
            {
                Id = "job", Section = TalkSection.Primary,
                Label = "JOB: KILL " + job.Kills + " MUTANTS",
                Note = mine ? JobKills + "/" + job.Kills : taken ? "DONE" : _job != null ? "1 AT A TIME" : job.Credits + " CR" + (identity.IsFriend ? string.Empty : " / BOND +" + job.Bond),
                Enabled = !mine && !taken && _job == null,
                Run = () =>
                {
                    if (_job != null || !_jobsTaken.Add(identity.Person.Id))
                        return string.Empty;
                    _job = job;
                    _jobGiver = character;
                    _jobIdentity = identity;
                    _jobKillsBefore = CapturedFacts.MutantKills;
                    return "JOB: 0/" + job.Kills + " MUTANTS";
                }
            });
        }

        private int JobKills
        {
            get { return _job == null ? 0 : Math.Min(_job.Kills, CapturedFacts.MutantKills - _jobKillsBefore); }
        }

        private void EndJob()
        {
            _job = null;
            _jobGiver = null;
            _jobIdentity = null;
        }

        /// <summary>Paid at once, wherever he is. Nobody pays an enemy, and the dead pay nobody.</summary>
        private void TickJob()
        {
            if (_job == null)
                return;
            string name = _jobIdentity != null ? _jobIdentity.Person.Name : string.Empty;
            if (_jobGiver == null || !_jobGiver.alive || _jobIdentity == null || _jobIdentity.Robbed || !_jobIdentity.IsTeammate && GetLiveStance(_jobIdentity) == FactionStance.Hostile)
            {
                EndJob();
                PluginServices.Coordinator?.NotifyContractToast("JOB LOST" + (name.Length > 0 ? ": " + name : string.Empty));
                return;
            }

            if (JobKills < _job.Kills)
                return;
            PersonJob job = _job;
            RaidEncounterIdentity identity = _jobIdentity;
            EndJob();
            AddTradeCredits(job.Credits, null);
            int bond = identity.IsFriend ? 0 : job.Bond;
            bool friend = RaidPeople.AddBond(identity, bond);
            PluginServices.Coordinator?.NotifyContractToast("JOB DONE: " + name + " / +" + job.Credits + " CR" + BondText(identity, bond, friend));
        }

        // ---- the time of a hired man ----

        private static int MinutesLeft(TeamMate mate)
        {
            return Mathf.Max(1, Mathf.CeilToInt((mate.LeavesAt - Time.time) / 60f));
        }

        private void TickEscortTime()
        {
            if (PluginServices.Team == null)
                return;
            foreach (TeamMate mate in PluginServices.Team.Mates.Where(one => one != null && one.Escort && one.LeavesAt > 0f && one.IsUp).ToList())
            {
                float left = mate.LeavesAt - Time.time;
                if (left > LeaveWarning)
                    continue;
                if (!mate.LeaveWarned)
                {
                    mate.LeaveWarned = true;
                    PluginServices.Coordinator?.NotifyContractToast(mate.Person.Name + " LEAVES IN 1 MIN");
                }

                // Not in the middle of a fight, and not while he lies on the ground.
                if (left > 0f || IsFighting(mate.Character) || mate.Down || mate.Lying)
                    continue;
                string name = mate.Person.Name;
                TeamDirector team = PluginServices.Team;
                ForOne(team, mate, team.OrderDropBags);
                SendEscortAway(mate, false);
                PluginServices.Coordinator?.NotifyContractToast(name + " LEAVES");
            }
        }
    }
}
