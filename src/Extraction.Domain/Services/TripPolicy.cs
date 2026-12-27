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
        /// <summary>Per man.</summary>
        public int FindsPerMan { get; set; }
        public List<TeamFind> Finds { get; set; } = new List<TeamFind>();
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
        private const float RescueShare = 0.6f;
        /// <summary>Per raid. A gun with fewer counts for little.</summary>
        public const int RoundsPerRaid = 6;

        public static TeamTrip Find(TeamConfig config, string sectorId)
        {
            return (config?.Trips ?? new List<TeamTrip>()).Find(t => t != null && string.Equals(t.SectorId, sectorId, StringComparison.OrdinalIgnoreCase));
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

        public static TripOdds OddsOf(TeamConfig config, TeamTrip trip, ICollection<Person> party)
        {
            var odds = new TripOdds { Strength = party.Sum(p => StrengthOf(config, p)) };
            if (party.Count == 0)
                return odds;
            var share = odds.Strength / Math.Max(0.1f, trip.Strength);
            odds.Wound = Clamp(trip.WoundChance + 0.6f * (1f - share), trip.WoundChance / 2f, MostWounds);
            odds.Missing = Clamp(0.04f + 0.5f * (1f - share), LeastMissing, MostMissing);
            odds.Rescue = RescueShare * Math.Min(1f, share);
            odds.Finds = Math.Max(1, (int)Math.Round(party.Sum(p => trip.FindsPerMan + (p.Has(PeopleRoster.Carrier) ? 1 : 0)) * Math.Min(1f, share)));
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
                if (back.Count > 0)
                    Settle(catalog, profile, trip, back, rng, lines);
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

        private static void Settle(ContentCatalog catalog, CampaignProfile profile, TeamTrip trip, List<Person> party, Random rng, List<string> lines)
        {
            var config = catalog.Team;
            var odds = OddsOf(config, trip, party);
            var place = SectorName(catalog, trip.SectorId);
            var lost = MissingIn(profile, trip.SectorId);
            var home = new List<Person>();
            foreach (var man in party)
            {
                if (TeamPolicy.GunOf(config, man) != null)
                    man.Rounds = Math.Max(0, man.Rounds - rng.Next(RoundsPerRaid * trip.Raids / 2, RoundsPerRaid * trip.Raids + 1));
                if (rng.NextDouble() < odds.Missing)
                {
                    man.MissingFor = Math.Max(1, config.MissingRaids);
                    lines.Add("MISSING: " + man.Name + ", " + place + ", " + man.MissingFor + " RAIDS LEFT");
                    continue;
                }
                man.TripSector = string.Empty;
                man.Raids++;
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
                BringBack(man);
                lines.Add("FOUND: " + man.Name);
            }

            var found = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var finds = trip.Finds.FindAll(f => f != null && f.Weight > 0);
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
            lines.Add(place + ", " + string.Join(" + ", home.Select(p => p.Name)) + ": "
                + string.Join(", ", found.Select(f => "+" + f.Value + " " + (catalog.FindItem(f.Key)?.DisplayName ?? f.Key).ToUpperInvariant())));
        }

        /// <summary>He is home again, but not at his best.</summary>
        internal static void BringBack(Person man)
        {
            man.MissingFor = 0;
            man.TripRaids = 0;
            man.TripSector = string.Empty;
            man.WoundedFor = Math.Max(1, man.WoundedFor);
        }

        public static string SectorName(ContentCatalog catalog, string sectorId)
        {
            return catalog?.Raids?.Raids?.FirstOrDefault(r => r != null && string.Equals(r.SectorId, sectorId, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? sectorId ?? string.Empty;
        }
    }

    public sealed partial class TeamService
    {
        /// <summary>Why this party cannot go there now, or an empty string.</summary>
        public string FindTripRefusal(CampaignProfile profile, string sectorId, ICollection<string> personIds)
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
            return string.Empty;
        }

        /// <summary>They leave at once, and the next raid is the first that counts.</summary>
        public TradeResult SendOnTrip(string sectorId, ICollection<string> personIds)
        {
            var profile = _store.Current;
            var refusal = profile != null && (profile.ActiveRun != null || profile.ActiveSiege != null) ? BusyMessage : FindTripRefusal(profile, sectorId, personIds);
            if (refusal.Length > 0)
                return ProfileTransaction.Fail(profile, refusal);
            var trip = TripPolicy.Find(_catalog.Team, sectorId);
            var updated = profile.Clone();
            foreach (var id in personIds)
            {
                var person = TeamPolicy.Find(updated, id);
                person.InSquad = false;
                person.TripSector = trip.SectorId;
                person.TripRaids = Math.Max(1, trip.Raids);
            }
            return ProfileTransaction.Commit(_store, profile, updated, personIds.Count + " sent to " + TripPolicy.SectorName(_catalog, sectorId) + ".");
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
                person.TripRaids = 0;
                person.TripSector = string.Empty;
            }
            return ProfileTransaction.Commit(_store, profile, updated, "Party is back.");
        }
    }
}
