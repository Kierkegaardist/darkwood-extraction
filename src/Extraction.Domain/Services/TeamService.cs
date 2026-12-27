using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>How a man of the team fights with a weapon. His never breaks.</summary>
    public sealed class TeamWeapon
    {
        public string TypeId { get; set; } = string.Empty;
        /// <summary>The game's prefab that holds something like it.</summary>
        public string Model { get; set; } = PeopleRoster.GunmanModel;
        /// <summary>Empty for a melee weapon.</summary>
        public string AmmoTypeId { get; set; } = string.Empty;
        /// <summary>What one item of ammo is worth: 1 for loose rounds, more for a magazine.</summary>
        public int RoundsPerItem { get; set; } = 1;
        public int MaxRounds { get; set; }
        /// <summary>Per hit, bullet or pellet.</summary>
        public int Damage { get; set; }
        public int Range { get; set; }
        public int MinRange { get; set; }
        /// <summary>Degrees.</summary>
        public float Spread { get; set; }
        /// <summary>Seconds.</summary>
        public float Recover { get; set; }
        public float Interval { get; set; }
        /// <summary>Rounds per attack.</summary>
        public int Burst { get; set; } = 1;
        public bool Shotgun { get; set; }

        public bool IsGun
        {
            get { return !string.IsNullOrEmpty(AmmoTypeId); }
        }
    }

    public sealed class TeamConfig
    {
        public int Version { get; set; } = 1;
        /// <summary>How many may come along on a raid.</summary>
        public int SquadSize { get; set; }
        /// <summary>What a man asks to join who owes the player nothing.</summary>
        public int RecruitCredits { get; set; }
        /// <summary>Without traits.</summary>
        public int Health { get; set; } = 100;
        public List<TeamWeapon> Weapons { get; set; } = new List<TeamWeapon>();

        public TeamWeapon Find(string typeId)
        {
            return string.IsNullOrEmpty(typeId) ? null : Weapons?.FirstOrDefault(w => w != null && string.Equals(w.TypeId, typeId, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Pure rules for the men who live in the hideout and follow the player.</summary>
    public static class TeamPolicy
    {
        public const string TeamId = "team";
        public const string DutyClean = "clean";

        public static bool IsMember(Person person)
        {
            return person != null && string.Equals(person.FactionId, TeamId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>In the order they joined.</summary>
        public static List<Person> Members(CampaignProfile profile)
        {
            return (profile?.Population?.People ?? new List<Person>()).Where(IsMember).OrderBy(p => p.JoinedNumber).ToList();
        }

        public static Person Find(CampaignProfile profile, string personId)
        {
            return Members(profile).Find(p => p.Id == personId);
        }

        /// <summary>Whoever comes along on the next raid.</summary>
        public static List<Person> Squad(CampaignProfile profile)
        {
            return Members(profile).FindAll(p => p.InSquad && p.WoundedFor == 0);
        }

        public static int FreeBeds(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return Math.Max(0, HideoutBuildPolicy.TeamBeds(config, profile).Count - Members(profile).Count);
        }

        /// <summary>The wounded get the best beds, everyone else keeps to the order in which he joined.</summary>
        public static Dictionary<string, HideoutBuiltFurnitureRecord> AssignBeds(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var beds = HideoutBuildPolicy.TeamBeds(config, profile).OrderByDescending(b => config.Find(b.TypeId).Rest).ToList();
            var men = Members(profile).OrderByDescending(p => p.WoundedFor).ToList();
            var assigned = new Dictionary<string, HideoutBuiltFurnitureRecord>(StringComparer.Ordinal);
            for (var i = 0; i < men.Count && i < beds.Count; i++)
                assigned[men[i].Id] = beds[i];
            return assigned;
        }

        /// <summary>Raids by which his bed speeds up the healing.</summary>
        public static int RestOf(FurnitureCatalogConfig config, CampaignProfile profile, Person person)
        {
            return AssignBeds(config, profile).TryGetValue(person.Id, out var bed) ? Math.Max(0, config.Find(bed.TypeId).Rest) : 0;
        }

        /// <summary>The model he goes out with. Without a weapon he has his fists.</summary>
        public static string ModelFor(TeamConfig config, Person person)
        {
            return config?.Find(person?.Weapon?.TypeId)?.Model ?? PeopleRoster.GunmanModel;
        }

        public static int PriceOf(TeamConfig config, Person person, bool helped)
        {
            return helped || person != null && person.Grateful ? 0 : Math.Max(0, config?.RecruitCredits ?? 0);
        }

        /// <summary>
        /// Why this outsider cannot join now, or an empty string. The men already on their way home count as well.
        /// </summary>
        public static string FindRecruitRefusal(ContentCatalog catalog, CampaignProfile profile, int alreadyJoining, int alreadyOwed, int price)
        {
            if (profile == null)
                return "NO CAMPAIGN";
            if (FreeBeds(catalog.Furniture, profile) - alreadyJoining <= 0)
                return "NEEDS FREE BED";
            return profile.Credits - alreadyOwed < price ? "NEEDS " + price + " CR" : string.Empty;
        }

        /// <summary>Takes him in. False without a bed for him.</summary>
        public static bool Join(ContentCatalog catalog, CampaignProfile profile, Person person, int price)
        {
            if (person == null || !string.IsNullOrEmpty(person.FactionId) || catalog != null && FreeBeds(catalog.Furniture, profile) <= 0)
                return false;
            profile.Credits = Math.Max(0, profile.Credits - Math.Max(0, price));
            person.FactionId = TeamId;
            person.GrudgeFor = 0;
            person.Duty = string.Empty;
            person.JoinedNumber = Members(profile).Where(p => p != person).Select(p => p.JoinedNumber).DefaultIfEmpty(0).Max() + 1;
            person.InSquad = false;
            person.Weapon = null;
            person.Rounds = 0;
            person.Raids = 0;
            person.Kills = 0;
            return true;
        }
    }

    /// <summary>Gear and orders for the men at home. Each action is one atomic write.</summary>
    public sealed class TeamService
    {
        private const string BusyMessage = "Closed while a raid or siege is unresolved.";

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public TeamService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        /// <summary>The weapons at home that he could be given.</summary>
        public List<SerializedItem> Weapons(CampaignProfile profile)
        {
            return InventoryOperations.EnumerateItems(profile?.HomeInventory)
                .Where(i => !i.IsRecipe && !InventoryOperations.IsIssued(i) && _catalog.Team.Find(i.TypeId) != null)
                .OrderByDescending(i => _catalog.Team.Find(i.TypeId).IsGun).ThenByDescending(i => _catalog.FindItem(i.TypeId)?.BaseBuyPrice ?? 0).ToList();
        }

        /// <summary>Hands him a weapon from home. What he had goes back, with its ammo if the new one takes another kind.</summary>
        public TradeResult Arm(string personId, string itemInstanceId)
        {
            return Change(personId, (updated, person) =>
            {
                SerializedItem item = null;
                foreach (var inventory in InventoryOperations.EnumerateAllInventories(updated.HomeInventory))
                {
                    var slot = inventory?.Slots.Find(s => s?.Item != null && s.Item.InstanceId == itemInstanceId);
                    if (slot == null)
                        continue;
                    item = slot.Item;
                    if (_catalog.Team.Find(item.TypeId) == null || item.IsRecipe || InventoryOperations.IsIssued(item))
                        return "Not a weapon for the team.";
                    inventory.Slots.Remove(slot);
                    break;
                }
                if (item == null)
                    return "That weapon is no longer there.";
                var before = _catalog.Team.Find(person.Weapon?.TypeId);
                var weapon = _catalog.Team.Find(item.TypeId);
                var keep = before != null && before.IsGun && before.AmmoTypeId == weapon.AmmoTypeId && before.RoundsPerItem == weapon.RoundsPerItem;
                var rounds = keep ? person.Rounds : 0;
                if (keep)
                    person.Rounds = 0;
                Disarm(updated, person);
                person.Weapon = item;
                // Whatever is loaded counts as his ammo.
                person.Rounds = weapon.IsGun ? rounds + Math.Max(0, item.Ammo) : 0;
                item.Ammo = 0;
                item.Amount = 1;
                return string.Empty;
            }, person => person.Name + ": " + ItemName(person.Weapon.TypeId) + ".");
        }

        public TradeResult Unarm(string personId)
        {
            return Change(personId, (updated, person) =>
            {
                if (person.Weapon == null)
                    return "He has no weapon.";
                Disarm(updated, person);
                return string.Empty;
            }, person => person.Name + ": unarmed.");
        }

        /// <summary>How many items of ammo he can still take.</summary>
        public int RoomForAmmo(Person person)
        {
            var weapon = _catalog.Team.Find(person?.Weapon?.TypeId);
            return weapon == null || !weapon.IsGun ? 0 : Math.Max(0, (weapon.MaxRounds - person.Rounds) / Math.Max(1, weapon.RoundsPerItem));
        }

        /// <summary>Gives him up to this many items of the ammo his weapon takes, as far as there are any.</summary>
        public TradeResult GiveAmmo(string personId, int items)
        {
            var given = 0;
            return Change(personId, (updated, person) =>
            {
                var weapon = _catalog.Team.Find(person.Weapon?.TypeId);
                if (weapon == null || !weapon.IsGun)
                    return "He has no gun.";
                var room = RoomForAmmo(person);
                if (room == 0)
                    return "He carries all he can.";
                given = Math.Min(Math.Min(items, room), ProfileTransaction.CountOwned(updated.HomeInventory, weapon.AmmoTypeId, _catalog));
                if (given <= 0)
                    return "No " + ItemName(weapon.AmmoTypeId) + " at home.";
                if (!ProfileTransaction.TakeOwned(updated.HomeInventory, weapon.AmmoTypeId, given, _catalog))
                    return "The ammo is no longer there.";
                person.Rounds += given * weapon.RoundsPerItem;
                return string.Empty;
            }, person => person.Name + ": +" + given + " " + ItemName(_catalog.Team.Find(person.Weapon.TypeId).AmmoTypeId) + ".");
        }

        public string FindSquadRefusal(CampaignProfile profile, Person person)
        {
            if (person == null)
                return "He is no longer here.";
            if (person.WoundedFor > 0)
                return "Wounded: " + person.WoundedFor + (person.WoundedFor == 1 ? " raid." : " raids.");
            var others = TeamPolicy.Members(profile).Count(p => p.InSquad && p.Id != person.Id && p.WoundedFor == 0);
            return others >= _catalog.Team.SquadSize ? "Squad full: " + others + "/" + _catalog.Team.SquadSize + "." : string.Empty;
        }

        public TradeResult SetSquad(string personId, bool comesAlong)
        {
            return Change(personId, (updated, person) =>
            {
                var refusal = comesAlong ? FindSquadRefusal(updated, person) : string.Empty;
                if (refusal.Length == 0)
                    person.InSquad = comesAlong;
                return refusal;
            }, person => person.Name + (comesAlong ? ": SQUAD." : ": HOME."));
        }

        /// <summary>What he does at home, and while the others are on a raid. Empty for nothing.</summary>
        public TradeResult SetDuty(string personId, string duty)
        {
            duty = duty ?? string.Empty;
            return Change(personId, (updated, person) =>
            {
                if (duty.Length > 0 && duty != TeamPolicy.DutyClean)
                    return "Unknown duty.";
                person.Duty = duty;
                return string.Empty;
            }, person => person.Name + (duty.Length > 0 ? ": CLEANING." : ": OFF DUTY."));
        }

        /// <summary>Sends him back into the woods. His gear stays here, and he bears no grudge.</summary>
        public TradeResult Dismiss(string personId)
        {
            return Change(personId, (updated, person) =>
            {
                Disarm(updated, person);
                person.FactionId = string.Empty;
                person.InSquad = false;
                person.Grateful = true;
                return string.Empty;
            }, person => person.Name + " left.");
        }

        private TradeResult Change(string personId, Func<CampaignProfile, Person, string> change, Func<Person, string> describe)
        {
            var profile = _store.Current;
            if (profile == null)
                return ProfileTransaction.Fail(null, "No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, BusyMessage);
            var updated = profile.Clone();
            var person = TeamPolicy.Find(updated, personId);
            if (person == null)
                return ProfileTransaction.Fail(profile, "He is no longer here.");
            var refusal = change(updated, person);
            return refusal.Length > 0 ? ProfileTransaction.Fail(profile, refusal) : ProfileTransaction.Commit(_store, profile, updated, describe(person));
        }

        private void Disarm(CampaignProfile profile, Person person)
        {
            ReturnGear(profile, person, _catalog);
        }

        /// <summary>
        /// Weapon and ammo go back home, or wait with the unclaimed items if there is no room. Rounds of an opened
        /// magazine go into the weapon as far as they fit.
        /// </summary>
        internal static void ReturnGear(CampaignProfile profile, Person person, ContentCatalog catalog)
        {
            var item = person.Weapon;
            var weapon = catalog.Team.Find(item?.TypeId);
            var rounds = Math.Max(0, person.Rounds);
            person.Weapon = null;
            person.Rounds = 0;
            if (item == null)
                return;
            if (weapon != null && weapon.IsGun)
            {
                var per = Math.Max(1, weapon.RoundsPerItem);
                var loose = rounds % per;
                var loaded = Math.Min(per > 1 ? loose : rounds, Math.Max(0, catalog.FindItem(item.TypeId)?.MaxAmmo ?? 0));
                item.Ammo = loaded;
                var items = per > 1 ? rounds / per : rounds - loaded;
                var stack = Math.Max(1, catalog.FindItem(weapon.AmmoTypeId)?.MaxStack ?? 1);
                for (; items > 0; items -= stack)
                    Store(profile, new SerializedItem { TypeId = weapon.AmmoTypeId, Amount = Math.Min(stack, items), Durability = -1f }, catalog);
            }
            Store(profile, item, catalog);
        }

        private static void Store(CampaignProfile profile, SerializedItem item, ContentCatalog catalog)
        {
            if (ProfileTransaction.Place(item, catalog, profile.HomeInventory.Stash) > 0)
                profile.OverflowItems.Add(item);
        }

        private string ItemName(string typeId)
        {
            return _catalog.FindItem(typeId)?.DisplayName ?? typeId;
        }
    }
}
