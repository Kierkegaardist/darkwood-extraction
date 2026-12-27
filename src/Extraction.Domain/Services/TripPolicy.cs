using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>A sector the player's men can go to without him.</summary>
    public sealed class TeamTrip
    {
        public string SectorId { get; set; } = string.Empty;
        /// <summary>How long they are gone.</summary>
        public int Raids { get; set; } = 1;
        /// <summary>The strength of a party that knows what it is doing there.</summary>
        public float Strength { get; set; } = 1f;
        /// <summary>For a party of that strength.</summary>
        public float WoundChance { get; set; }
        public List<TripFinds> Finds { get; set; } = new List<TripFinds>();

        public List<TeamFind> FindsFor(TripTask task)
        {
            return Finds.Find(f => f != null && f.TaskId == task?.Id)?.Items ?? new List<TeamFind>();
        }
    }

    /// <summary>What there is to be found in a sector by those who come for one task.</summary>
    public sealed class TripFinds
    {
        public string TaskId { get; set; } = string.Empty;
        public List<TeamFind> Items { get; set; } = new List<TeamFind>();
    }

    /// <summary>What a party does in a sector.</summary>
    public sealed class TripTask
    {
        public const string AnyGun = "gun";
        public const string Scouted = "scouted";
        public const string Hunted = "hunted";

        public string Id { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        /// <summary>Of the strength that the sector asks for.</summary>
        public float Strength { get; set; } = 1f;
        public int FindsPerMan { get; set; }
        /// <summary>Weapons that help, of which AnyGun stands for every gun with enough rounds.</summary>
        public List<string> Tools { get; set; } = new List<string>();
        /// <summary>More finds for a man who carries one of them.</summary>
        public int ToolFinds { get; set; }
        /// <summary>At least one man must have one, or the party a supply that does the same.</summary>
        public bool NeedsTool { get; set; }
        /// <summary>Of the rounds that a party usually spends.</summary>
        public float Rounds { get; set; } = 1f;
        /// <summary>The chance of a party of full strength to find a missing man.</summary>
        public float Rescue { get; set; } = 0.6f;
        /// <summary>What it changes for the next raid there: Scouted, Hunted or nothing.</summary>
        public string Effect { get; set; } = string.Empty;
        /// <summary>A trait that makes the effect likelier.</summary>
        public string Trait { get; set; } = string.Empty;
    }

    /// <summary>An item that helps a party. Each man carries one, a carrier two.</summary>
    public sealed class TripSupply
    {
        public string TypeId { get; set; } = string.Empty;
        /// <summary>Tasks it helps with. Empty for all.</summary>
        public List<string> Tasks { get; set; } = new List<string>();
        /// <summary>For the whole party.</summary>
        public int Finds { get; set; }
        /// <summary>Of the usual chance.</summary>
        public float Wound { get; set; } = 1f;
        public float Missing { get; set; } = 1f;
        /// <summary>On top of the chance of the task's effect.</summary>
        public float Effect { get; set; }
        /// <summary>Does the job of the tool that the task needs.</summary>
        public bool IsTool { get; set; }
        /// <summary>Gone after the trip.</summary>
        public bool UsedUp { get; set; }

        public bool HelpsWith(TripTask task)
        {
            return Tasks == null || Tasks.Count == 0 || task != null && Tasks.Contains(task.Id);
        }
    }

    /// <summary>What a party can expect.</summary>
    public sealed class TripOdds
    {
        public float Strength { get; set; }
        /// <summary>Per man, from 0 to 1.</summary>
        public float Wound { get; set; }
        public float Missing { get; set; }
        /// <summary>To find a man who is missing there.</summary>
        public float Rescue { get; set; }
        /// <summary>For the whole party.</summary>
        public int Finds { get; set; }
        /// <summary>That the task changes the next raid there. 0 if it never does.</summary>
        public float Effect { get; set; }
    }

    /// <summary>
    /// Men on their own in the woods. They are gone for a raid or two and come back with what they found, wounded, or
    /// not at all. Whoever is missing can be found there for a while, by the player or by the next party.
    /// </summary>
    public static class TripPolicy
    {
        private const float ManStrength = 1f;
        private const float RankStrength = 0.4f;
        private const float MeleeStrength = 0.7f;
        private const float GunStrength = 2f;
        private const float SecondWeaponShare = 0.5f;
        private const float BandageStrength = 0.3f;
        private const float ToughStrength = 0.4f;
        private const float MostWounds = 0.75f;
        private const float LeastMissing = 0.02f;
        private const float MostMissing = 0.5f;
        private const float SureEffect = 0.95f;
        private const float TraitEffect = 0.25f;
        /// <summary>Per raid. A gun with fewer counts for little.</summary>
        public const int RoundsPerRaid = 6;

        public static TeamTrip Find(TeamConfig config, string sectorId)
        {
            return (config?.Trips ?? new List<TeamTrip>()).Find(t => t != null && string.Equals(t.SectorId, sectorId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The first one for an unknown id, which is also what parties of older campaigns do.</summary>
        public static TripTask TaskOf(TeamConfig config, string taskId)
        {
            var tasks = (config?.TripTasks ?? new List<TripTask>()).FindAll(t => t != null);
            return tasks.Find(t => t.Id == taskId) ?? tasks.FirstOrDefault() ?? new TripTask();
        }

        public static TripSupply SupplyOf(TeamConfig config, string typeId)
        {
            return (config?.TripSupplies ?? new List<TripSupply>()).Find(s => s != null && s.TypeId == typeId);
        }

        public static int SlotsOf(Person person)
        {
            return person.Has(PeopleRoster.Carrier) ? 2 : 1;
        }

        public static int SkillOf(TeamConfig config, Person person, TripTask task)
        {
            var done = 0;
            person?.TripsDone?.TryGetValue(task?.Id ?? string.Empty, out done);
            return Math.Min(config.MaxTripSkill, done / Math.Max(1, config.TripsPerSkill));
        }

        public static bool HasTool(TeamConfig config, Person person, TripTask task)
        {
            return task.Tools.Contains(TeamPolicy.MeleeItemOf(config, person)?.TypeId ?? string.Empty)
                || task.Tools.Contains(TripTask.AnyGun) && TeamPolicy.GunOf(config, person) != null && person.Rounds >= RoundsPerRaid;
        }

        public static bool IsScouted(CampaignProfile profile, string sectorId)
        {
            return profile?.Population?.ScoutedSectors?.Contains(sectorId ?? string.Empty) == true;
        }

        public static bool IsHunted(CampaignProfile profile, string sectorId)
        {
            return profile?.Population?.HuntedSectors?.Contains(sectorId ?? string.Empty) == true;
        }

        internal static void Forget(PeopleState state, string sectorId)
        {
            state.ScoutedSectors?.Remove(sectorId ?? string.Empty);
            state.HuntedSectors?.Remove(sectorId ?? string.Empty);
        }

        public static bool IsAway(Person person)
        {
            return person != null && (person.TripRaids > 0 || person.MissingFor > 0);
        }

        /// <summary>The men on their way there and back, without those who are missing.</summary>
        public static List<Person> PartyIn(CampaignProfile profile, string sectorId)
        {
            return TeamPolicy.Members(profile).FindAll(p => p.TripRaids > 0 && string.Equals(p.TripSector, sectorId, StringComparison.OrdinalIgnoreCase));
        }

        public static List<Person> MissingIn(CampaignProfile profile, string sectorId)
        {
            return TeamPolicy.Members(profile).FindAll(p => p.MissingFor > 0 && string.Equals(p.TripSector, sectorId, StringComparison.OrdinalIgnoreCase));
        }

        public static float StrengthOf(TeamConfig config, Person person)
        {
            var gun = TeamPolicy.GunOf(config, person) == null ? 0f : GunStrength * Math.Min(1f, person.Rounds / (float)RoundsPerRaid);
            var melee = TeamPolicy.MeleeOf(config, person) == null ? 0f : MeleeStrength;
            return ManStrength + RankStrength * TeamPolicy.RankOf(config, person)
                + Math.Max(gun, melee) + SecondWeaponShare * Math.Min(gun, melee)
                + (person.Bandages > 0 ? BandageStrength : 0f) + (person.Has(PeopleRoster.Tough) ? ToughStrength : 0f);
        }

        /// <param name="supplies">Type ids of what they take along, one entry per item.</param>
        public static TripOdds OddsOf(TeamConfig config, TeamTrip trip, ICollection<Person> party, TripTask task = null, ICollection<string> supplies = null, CampaignProfile profile = null)
        {
            var odds = new TripOdds { Strength = party.Sum(p => StrengthOf(config, p)) };
            if (party.Count == 0)
                return odds;
            task = task ?? TaskOf(config, null);
            var help = (supplies ?? new string[0]).Select(id => SupplyOf(config, id)).Where(s => s != null && s.HelpsWith(task)).ToList();
            var share = odds.Strength / Math.Max(0.1f, trip.Strength * task.Strength);
            odds.Wound = Clamp(trip.WoundChance + 0.6f * (1f - share), trip.WoundChance / 2f, MostWounds);
            odds.Missing = Clamp(0.04f + 0.5f * (1f - share), LeastMissing, MostMissing);
            foreach (var supply in help)
            {
                odds.Wound *= supply.Wound;
                odds.Missing *= supply.Missing;
            }
            var mods = profile != null ? new OvenPerkService().ResolveModifiers(profile) : HideoutPerkModifiers.Default;
            if (mods.TripRiskMultiplier < 0.999f)
            {
                odds.Wound = Clamp(odds.Wound * mods.TripRiskMultiplier, 0.01f, 1f);
                odds.Missing = Clamp(odds.Missing * mods.TripRiskMultiplier, 0.01f, 1f);
            }
            share = Math.Min(1f, share);
            odds.Rescue = task.Rescue * share;
            if (!string.IsNullOrEmpty(task.Effect))
                odds.Effect = Clamp((SureEffect - TraitEffect) * share + party.Max(p => SkillOf(config, p, task)) * 0.1f
                    + (party.Any(p => p.Has(task.Trait)) ? TraitEffect : 0f) + help.Sum(s => s.Effect), 0f, SureEffect);
            if (task.FindsPerMan + task.ToolFinds > 0)
                odds.Finds = Math.Max(1, (int)Math.Round(share * (help.Sum(s => s.Finds) + party.Sum(p => task.FindsPerMan
                    + (HasTool(config, p, task) ? task.ToolFinds : 0) + SkillOf(config, p, task) + (p.Has(PeopleRoster.Carrier) ? 1 : 0)))))
                    + mods.BonusTripFinds;
            return odds;
        }

        private static float Clamp(float value, float low, float high)
        {
            return Math.Max(low, Math.Min(high, value));
        }

        /// <summary>
        /// Time passes for everyone who is away. One line per party and one per man to whom something happened.
        /// </summary>
        /// <param name="searched">Those whom the player had found but not brought home. Their time does not run.</param>
        internal static List<string> Pass(ContentCatalog catalog, CampaignProfile profile, ICollection<string> searched, Random rng)
        {
            var lines = new List<string>();
            // Whoever goes missing now has all of his time left.
            var missing = TeamPolicy.Members(profile).FindAll(p => p.MissingFor > 0);
            foreach (var trip in catalog.Team.Trips.Where(t => t != null))
            {
                var party = PartyIn(profile, trip.SectorId);
                foreach (var man in party)
                    man.TripRaids--;
                var back = party.FindAll(p => p.TripRaids <= 0);
                foreach (var group in back.GroupBy(p => TaskOf(catalog.Team, p.TripTask).Id).ToList())
                    Settle(catalog, profile, trip, TaskOf(catalog.Team, group.Key), group.ToList(), rng, lines);
            }
            foreach (var man in missing.Where(p => p.MissingFor > 0 && !searched.Contains(p.Id)))
            {
                if (--man.MissingFor > 0)
                    continue;
                profile.Population.People.Remove(man);
                lines.Add("LOST: " + man.Name);
            }
            return lines;
        }

        private static void Settle(ContentCatalog catalog, CampaignProfile profile, TeamTrip trip, TripTask task, List<Person> party, Random rng, List<string> lines)
        {
            var config = catalog.Team;
            var odds = OddsOf(config, trip, party, task, party.SelectMany(p => p.TripGear).Select(i => i.TypeId).ToList(), profile);
            var place = SectorName(catalog, trip.SectorId);
            var lost = MissingIn(profile, trip.SectorId);
            var home = new List<Person>();
            foreach (var man in party)
            {
                if (TeamPolicy.GunOf(config, man) != null)
                    man.Rounds = Math.Max(0, man.Rounds - (int)Math.Round(task.Rounds * rng.Next(RoundsPerRaid * trip.Raids / 2, RoundsPerRaid * trip.Raids + 1)));
                man.TripGear.RemoveAll(i => SupplyOf(config, i.TypeId)?.UsedUp == true);
                if (rng.NextDouble() < odds.Missing)
                {
                    man.MissingFor = Math.Max(1, config.MissingRaids);
                    lines.Add("MISSING: " + man.Name + ", " + place + ", " + man.MissingFor + " RAIDS LEFT");
                    continue;
                }
                Unpack(profile, man, catalog);
                man.TripSector = man.TripTask = string.Empty;
                man.Raids++;
                man.TripsDone.TryGetValue(task.Id, out var done);
                man.TripsDone[task.Id] = done + 1;
                if (done + 1 <= config.MaxTripSkill * config.TripsPerSkill && (done + 1) % Math.Max(1, config.TripsPerSkill) == 0)
                    lines.Add(man.Name + ": " + task.Label + " " + SkillOf(config, man, task));
                home.Add(man);
                if (rng.NextDouble() >= odds.Wound)
                    continue;
                man.WoundedFor = PeopleRoster.WoundedRaids;
                if (man.Bandages > 0)
                {
                    man.Bandages--;
                    man.WoundedFor = Math.Max(1, man.WoundedFor - 1);
                }
                lines.Add("WOUNDED: " + man.Name);
            }
            if (home.Count == 0)
                return;
            foreach (var man in lost.Where(_ => rng.NextDouble() < odds.Rescue))
            {
                BringBack(profile, man, catalog);
                lines.Add("FOUND: " + man.Name);
            }

            if (odds.Effect > 0f)
            {
                var known = task.Effect == TripTask.Scouted ? profile.Population.ScoutedSectors : profile.Population.HuntedSectors;
                var works = rng.NextDouble() < odds.Effect;
                if (works && !known.Contains(trip.SectorId))
                    known.Add(trip.SectorId);
                lines.Add(works ? task.Effect.ToUpperInvariant() + ": " + place : task.Label + ", " + place + ": FAILED");
            }

            var found = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var finds = trip.FindsFor(task).FindAll(f => f != null && f.Weight > 0);
            for (var i = (int)Math.Round(odds.Finds * home.Count / (float)party.Count); i > 0 && finds.Count > 0; i--)
            {
                var roll = rng.Next(finds.Sum(f => f.Weight));
                var find = finds.First(f => (roll -= f.Weight) < 0);
                found.TryGetValue(find.TypeId, out var before);
                found[find.TypeId] = before + find.Amount;
            }
            foreach (var pair in found)
            {
                var item = catalog.FindItem(pair.Key);
                var stack = Math.Max(1, item?.MaxStack ?? 1);
                for (var left = pair.Value; left > 0; left -= stack)
                    TeamService.Store(profile, new SerializedItem { TypeId = pair.Key, Amount = Math.Min(stack, left), Durability = -1f }, catalog);
            }
            if (found.Count > 0)
                lines.Add(place + ", " + string.Join(" + ", home.Select(p => p.Name)) + ": "
                + string.Join(", ", found.Select(f => "+" + f.Value + " " + (catalog.FindItem(f.Key)?.DisplayName ?? f.Key).ToUpperInvariant())));
        }

        /// <summary>He is home again, but not at his best.</summary>
        internal static void BringBack(CampaignProfile profile, Person man, ContentCatalog catalog)
        {
            if (catalog != null)
                Unpack(profile, man, catalog);
            man.TripTask = string.Empty;
            man.MissingFor = 0;
            man.TripRaids = 0;
            man.TripSector = string.Empty;
            man.WoundedFor = Math.Max(1, man.WoundedFor);
        }

        /// <summary>What he took along goes back into the stash.</summary>
        internal static void Unpack(CampaignProfile profile, Person man, ContentCatalog catalog)
        {
            foreach (var item in man.TripGear)
                TeamService.Store(profile, item, catalog);
            man.TripGear.Clear();
        }

        public static string SectorName(ContentCatalog catalog, string sectorId)
        {
            return catalog?.Raids?.Raids?.FirstOrDefault(r => r != null && string.Equals(r.SectorId, sectorId, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? sectorId ?? string.Empty;
        }
    }

    public sealed partial class TeamService
    {
        /// <summary>Why this party cannot go there now, or an empty string.</summary>
        public string FindTripRefusal(CampaignProfile profile, string sectorId, ICollection<string> personIds, string taskId = null, ICollection<string> supplies = null)
        {
            var trip = TripPolicy.Find(_catalog.Team, sectorId);
            var raid = _catalog.Raids?.Raids?.FirstOrDefault(r => r != null && string.Equals(r.SectorId, sectorId, StringComparison.OrdinalIgnoreCase));
            if (profile == null)
                return "No campaign is loaded.";
            if (trip == null || raid == null)
                return "Unknown sector.";
            if (!SectorUnlockPolicy.IsUnlocked(profile, raid))
                return "Sector locked.";
            if (TripPolicy.PartyIn(profile, sectorId).Count > 0)
                return "Party already there.";
            if (personIds == null || personIds.Count == 0)
                return "Pick men.";
            if (personIds.Count > _catalog.Team.TripMen)
                return "Too many men: " + personIds.Count + "/" + _catalog.Team.TripMen + ".";
            foreach (var id in personIds)
            {
                var person = TeamPolicy.Find(profile, id);
                if (person == null)
                    return "He is no longer here.";
                if (TripPolicy.IsAway(person))
                    return person.Name + " is away.";
                if (person.WoundedFor > 0)
                    return person.Name + " is wounded.";
            }
            var task = TripPolicy.TaskOf(_catalog.Team, taskId);
            var party = personIds.Select(id => TeamPolicy.Find(profile, id)).ToList();
            supplies = supplies ?? new string[0];
            if (supplies.Count > party.Sum(TripPolicy.SlotsOf))
                return "Too many supplies: " + supplies.Count + "/" + party.Sum(TripPolicy.SlotsOf) + ".";
            foreach (var group in supplies.GroupBy(id => id))
            {
                if (TripPolicy.SupplyOf(_catalog.Team, group.Key)?.HelpsWith(task) != true)
                    return "No use: " + ItemName(group.Key) + ".";
                if (ProfileTransaction.CountOwned(profile.HomeInventory, group.Key, _catalog) < group.Count())
                    return "Not enough " + ItemName(group.Key) + " at home.";
            }
            if (task.NeedsTool && !party.Exists(p => TripPolicy.HasTool(_catalog.Team, p, task)) && !supplies.Any(id => TripPolicy.SupplyOf(_catalog.Team, id).IsTool))
                return "Needs " + ToolNames(task) + ".";
            return string.Empty;
        }

        /// <summary>What a man can carry for this task, and what the party can take instead.</summary>
        public string ToolNames(TripTask task)
        {
            return string.Join(" / ", task.Tools.Select(id => id == TripTask.AnyGun ? "Gun + " + TripPolicy.RoundsPerRaid + " rounds" : ItemName(id))
                .Concat(_catalog.Team.TripSupplies.Where(s => s.IsTool && s.HelpsWith(task)).Select(s => ItemName(s.TypeId))));
        }

        /// <summary>They leave at once, and the next raid is the first that counts.</summary>
        public TradeResult SendOnTrip(string sectorId, ICollection<string> personIds, string taskId = null, ICollection<string> supplies = null)
        {
            var profile = _store.Current;
            var refusal = profile != null && (profile.ActiveRun != null || profile.ActiveSiege != null) ? BusyMessage : FindTripRefusal(profile, sectorId, personIds, taskId, supplies);
            if (refusal.Length > 0)
                return ProfileTransaction.Fail(profile, refusal);
            var trip = TripPolicy.Find(_catalog.Team, sectorId);
            var task = TripPolicy.TaskOf(_catalog.Team, taskId);
            var updated = profile.Clone();
            var pack = new Queue<string>(supplies ?? new string[0]);
            foreach (var id in personIds)
            {
                var person = TeamPolicy.Find(updated, id);
                person.InSquad = false;
                person.TripSector = trip.SectorId;
                person.TripRaids = Math.Max(1, trip.Raids);
                person.TripTask = task.Id;
                for (var room = TripPolicy.SlotsOf(person); room > 0 && pack.Count > 0; room--)
                {
                    var item = ProfileTransaction.TakeOne(updated.HomeInventory, pack.Dequeue(), _catalog);
                    if (item == null)
                        return ProfileTransaction.Fail(profile, "The supplies are no longer there.");
                    person.TripGear.Add(item);
                }
            }
            return ProfileTransaction.Commit(_store, profile, updated, task.Label + ": " + personIds.Count + " sent to " + TripPolicy.SectorName(_catalog, sectorId) + ".");
        }

        /// <summary>Only while no raid has passed since.</summary>
        public bool CanCallBack(CampaignProfile profile, string sectorId)
        {
            var trip = TripPolicy.Find(_catalog.Team, sectorId);
            var party = TripPolicy.PartyIn(profile, sectorId);
            return trip != null && party.Count > 0 && party.TrueForAll(p => p.TripRaids >= Math.Max(1, trip.Raids));
        }

        public TradeResult CallBack(string sectorId)
        {
            var profile = _store.Current;
            if (profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : BusyMessage);
            if (!CanCallBack(profile, sectorId))
                return ProfileTransaction.Fail(profile, "Too far away.");
            var updated = profile.Clone();
            foreach (var person in TripPolicy.PartyIn(updated, sectorId))
            {
                TripPolicy.Unpack(updated, person, _catalog);
                person.TripRaids = 0;
                person.TripSector = person.TripTask = string.Empty;
            }
            return ProfileTransaction.Commit(_store, profile, updated, "Party is back.");
        }
    }
}
