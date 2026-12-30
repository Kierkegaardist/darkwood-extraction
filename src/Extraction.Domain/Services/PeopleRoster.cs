using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// The people of the woods: four factions of up to <see cref="FactionSize"/> men and the outsiders they recruit
    /// from. The dead stay dead; newcomers join the outsiders, and factions short of men take them in.
    /// </summary>
    public static class PeopleRoster
    {
        public const int FactionSize = 20;
        public const int OutsiderCount = 12;
        /// <summary>Factions leave this many alone, so there is always someone to meet.</summary>
        public const int MinOutsiders = 4;
        public const int MaxNewcomersPerRaid = 6;
        public const int MaxRecruitsPerRaid = 4;
        /// <summary>One recruit per raid for each started group of this many missing men.</summary>
        public const int MissingPerRecruit = 5;
        public const int WoundedRaids = 2;
        public const int GrudgeRaids = 5;

        public const string GunmanModel = "Villager";
        public const string PitchforkModel = "VillagerPitchfork";
        public const string TorchModel = "VillagerTorch";
        public const string PlankModel = "Villager3_plank";

        public const string GoodShot = "GOOD SHOT";
        public const string Tough = "TOUGH";
        public const string Brawler = "BRAWLER";
        public const string Carrier = "CARRIES +4";
        public const string Medic = "MEDIC";
        /// <summary>Sees enemies from further away.</summary>
        public const string Scout = "SCOUT";

        private const double KnownManChance = 0.35;
        private const double SecondTraitChance = 0.25;
        private const double OutsiderGunShare = 0.4;

        private static readonly string[] Names =
        {
            "ADAM", "ALEKSY", "ALOJZY", "ANATOL", "ANDRZEJ", "ANTONI", "ANTOS", "ARTEM", "BARTEK", "BAZYL", "BENEDYKT", "BLAZEJ",
            "BOGDAN", "BOLEK", "BORYS", "BRONEK", "BRUNO", "CEZARY", "CYRYL", "CZESIEK", "DAMIAN", "DANILO", "DARIUSZ", "DIONIZY",
            "DOMINIK", "DYMITR", "EDEK", "ELIASZ", "EMIL", "ERYK", "EUGEN", "FABIAN", "FELEK", "FILIP", "FRANEK", "GERARD",
            "GIENEK", "GRZESIEK", "GUSTAW", "HENRYK", "HILARY", "HIPOLIT", "HUBERT", "IGNACY", "IGOR", "IRENEUSZ", "IWAN", "JACEK",
            "JAKUB", "JAREK", "JAROMIR", "JERZY", "JOZEF", "JULEK", "JUREK", "KAJETAN", "KAROL", "KAZIK", "KLEMENS", "KONRAD",
            "KORNEL", "KOSTEK", "KRYSTIAN", "KSAWERY", "KUBA", "LECH", "LEON", "LESZEK", "LONGIN", "LUCJAN", "LUDWIK", "LUKASZ",
            "MAREK", "MARIAN", "MATEUSZ", "MICHAL", "MIETEK", "MIKOLAJ", "MIREK", "NIKODEM", "NORBERT", "OLEK", "OSKAR", "PAWEL",
            "PATRYK", "PRZEMEK", "RADEK", "RAFAL", "ROBERT", "ROCH", "ROMEK", "RUDOLF", "RYSIEK", "SAMBOR", "SERAFIN", "SERGIUSZ",
            "SEWERYN", "SLAWEK", "STACH", "STASZEK", "STEFAN", "SYLWEK", "SZCZEPAN", "SZYMON", "TADEK", "TARAS", "TOMEK", "TYMON",
            "TYTUS", "URBAN", "WACEK", "WALDEK", "WASYL", "WIESIEK", "WIKTOR", "WINCENTY", "WIT", "WITEK", "WLADEK", "WOJTEK",
            "ZBYSZEK", "ZDZISIEK", "ZENEK", "ZYGMUNT"
        };

        public static bool IsGunman(string model)
        {
            return string.Equals(model, GunmanModel, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>For a campaign from before there were people: every faction at full strength.</summary>
        public static void EnsureInitialized(CampaignProfile profile)
        {
            if (profile == null || profile.Population != null)
                return;
            profile.Population = new PeopleState();
            var rng = new Random(Hash(profile.CreatedUtc.Ticks.ToString()));
            foreach (var faction in FactionStandingPolicy.All)
            {
                for (var i = 0; i < FactionSize; i++)
                    profile.Population.People.Add(Create(profile.Population, faction.FactionId, rng));
            }
            for (var i = 0; i < OutsiderCount; i++)
                profile.Population.People.Add(Create(profile.Population, string.Empty, rng));
        }

        /// <summary>Puts the final numbers of men into lines written before the war cost more of them.</summary>
        public static void Recount(List<string> lines, CampaignProfile profile)
        {
            foreach (var faction in FactionStandingPolicy.All)
            {
                var start = faction.ShortName + " ";
                var i = lines.FindIndex(l => l.StartsWith(start, StringComparison.Ordinal) && l.Contains("/" + FactionSize));
                if (i >= 0)
                    lines[i] = start + CountMen(profile, faction.FactionId) + lines[i].Substring(lines[i].IndexOf("/" + FactionSize, StringComparison.Ordinal));
            }
        }

        /// <summary>How many men a faction has, the wounded included.</summary>
        public static int CountMen(CampaignProfile profile, string factionId)
        {
            return profile?.Population == null ? FactionSize : MenOf(profile.Population, factionId).Count;
        }

        /// <summary>Who of a faction counts as a friend, and who attacks the player on sight, the longest grudge first.</summary>
        public static void Known(CampaignProfile profile, string factionId, out List<Person> friends, out List<Person> enemies)
        {
            var men = profile?.Population == null ? new List<Person>() : MenOf(profile.Population, factionId).ToList();
            enemies = men.Where(p => p.GrudgeFor > 0).OrderByDescending(p => p.GrudgeFor).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();
            friends = men.Where(p => p.Grateful && p.GrudgeFor == 0).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        }

        /// <summary>Whatever was between them is forgotten.</summary>
        public static void Befriend(Person person)
        {
            if (person == null)
                return;
            person.GrudgeFor = 0;
            person.Grateful = true;
        }

        /// <summary>He is no friend any more, and will not forget it for a while.</summary>
        public static void Wrong(Person person)
        {
            person.GrudgeFor = GrudgeRaids;
            person.Grateful = false;
            person.Bond = 0;
        }

        public const int BattlesForFriend = 2;
        public const int FriendsPerBattle = 2;

        /// <summary>
        /// Settles a raid: the dead go, the wounded and the wronged are remembered. If time passes, wounds heal,
        /// newcomers arrive and factions recruit. Returns one line for each faction whose numbers changed.
        /// </summary>
        /// <param name="catalog">For beds and gear. Without one the team neither rests nor grows.</param>
        /// <param name="extracted">The player came home, and whoever followed him joins.</param>
        public static List<string> AfterRaid(CampaignProfile profile, CapturedRaidFacts facts, string runId, bool timePasses,
            ContentCatalog catalog = null, bool extracted = false, List<SquadReportLine> report = null)
        {
            EnsureInitialized(profile);
            var state = profile.Population;
            state.People.RemoveAll(p => p == null);
            var lines = new List<string>();
            var squad = TeamPolicy.Squad(profile);
            var ranks = TeamPolicy.Members(profile).ToDictionary(p => p.Id, p => TeamPolicy.RankOf(catalog?.Team, p));
            var reported = new Dictionary<string, SquadReportLine>();
            if (timePasses)
                TeamPolicy.EndMeals(profile);
            if (timePasses)
            {
                var scavengers = TeamPolicy.Members(profile).FindAll(p => p.Duty == TeamPolicy.DutyScavenge && TeamPolicy.IsAtHome(p) && p.WoundedFor == 0);
                if (catalog != null)
                    lines.AddRange(HideoutMessPolicy.CleanWhileAway(catalog.Mess, profile));
                var rest = TeamPolicy.Members(profile).Where(p => p.WoundedFor > 0 && catalog != null)
                    .ToDictionary(p => p.Id, p => TeamPolicy.RestOf(catalog.Furniture, profile, p));
                foreach (var person in state.People)
                {
                    rest.TryGetValue(person.Id, out var faster);
                    person.WoundedFor = Math.Max(0, person.WoundedFor - 1 - faster);
                    person.GrudgeFor = Math.Max(0, person.GrudgeFor - 1);
                }
                if (catalog != null)
                    lines.AddRange(TeamPolicy.RepairWhileAway(catalog, profile));
                if (catalog != null)
                    lines.AddRange(GunCondition.CleanWhileAway(catalog, profile, TeamPolicy.OnDuty(profile, TeamPolicy.DutyRepair)));
                GunCondition.DirtySquad(squad, string.Equals(facts?.SectorId, "swamp", StringComparison.OrdinalIgnoreCase));
                var mended = catalog != null ? HideoutBuildPolicy.MendRacks(catalog, profile) : 0;
                if (mended > 0)
                    lines.Add("WEAPON RACKS: " + mended + " REPAIRED");
                if (catalog != null)
                    TeamPolicy.Train(catalog, profile);
                if (catalog != null)
                    lines.AddRange(FarmPolicy.Pass(catalog, profile));
                if (catalog != null)
                    lines.AddRange(TeamPolicy.Scavenge(catalog, profile, scavengers, new Random(Hash((runId ?? string.Empty) + "/scavenge"))));
            }

            var bonusRaidXp = timePasses ? new OvenPerkService().ResolveModifiers(profile).BonusRaidExperiencePerMan : 0;
            foreach (var person in timePasses ? squad : new List<Person>())
            {
                person.Raids++;
                if (bonusRaidXp > 0)
                    person.Training += bonusRaidXp;
            }

            var recruits = new List<PersonFate>();
            var comrades = new List<Person>();
            // Found by the player, who did not get out with them.
            var found = new List<string>();
            var lost = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var fate in facts?.People ?? new List<PersonFate>())
            {
                var person = fate == null ? null : state.People.Find(p => p.Id == fate.PersonId);
                if (person == null)
                    continue;
                var own = TeamPolicy.IsMember(person);
                if (own || fate.Escort)
                    reported[person.Id] = LineOf(person, fate, extracted);
                if (fate.Dead)
                {
                    if (own || fate.Escort)
                        lines.Add("KILLED: " + person.Name);
                    state.People.Remove(person);
                    lost.TryGetValue(person.FactionId, out var before);
                    lost[person.FactionId] = before + 1;
                    continue;
                }
                if (own && fate.Rescued && !extracted)
                {
                    found.Add(person.Id);
                    lines.Add("STILL MISSING: " + person.Name);
                    continue;
                }
                if (own)
                {
                    if (fate.Rescued)
                        lines.Add("FOUND: " + person.Name);
                    CameThrough(person, fate, lines);
                    if (fate.Rescued)
                        TripPolicy.BringBack(profile, person, catalog);
                    continue;
                }
                person.Kills += Math.Max(0, fate.Kills);
                if (timePasses && (fate.Escort || fate.FoughtBeside))
                    person.Raids++;
                if (fate.FoughtBeside && !fate.HitByPlayer)
                    comrades.Add(person);
                if (fate.Recruited && extracted && !fate.HitByPlayer)
                    recruits.Add(fate);
                if (fate.Helped || fate.Treated && !fate.Wounded)
                    person.WoundedFor = 0;
                else if (fate.Wounded)
                    person.WoundedFor = WoundedRaids;
                if (fate.HitByPlayer)
                {
                    Wrong(person);
                }
                else
                {
                    person.Bond = PersonBondPolicy.Add(person.Bond, Math.Max(0, fate.Bond) + (fate.Escort && extracted ? PersonBondPolicy.EscortBond : 0));
                    if (fate.Helped || person.Bond >= PersonBondPolicy.FriendBond)
                    {
                        if (fate.Escort && !fate.Helped && !person.Grateful)
                            lines.Add("NEW FRIEND: " + person.Name);
                        Befriend(person);
                    }
                }
            }

            // Of those who have been through more than one, a few do not forget it. Not all: friends are never lost behind the player's back.
            var friends = comrades.Where(p => p.Raids >= BattlesForFriend && !p.Grateful && p.GrudgeFor == 0)
                .OrderByDescending(p => p.Raids).ThenByDescending(p => p.Kills).ThenBy(p => p.Id, StringComparer.Ordinal).Take(FriendsPerBattle).ToList();
            foreach (var friend in friends)
                Befriend(friend);
            if (comrades.Count > 0)
                lines.Add("FOUGHT BESIDE YOU: " + comrades.Count + (friends.Count > 0 ? ", NEW FRIENDS: " + string.Join(", ", friends.Select(p => p.Name)) : string.Empty));

            // Whatever was known about the sector of this raid is out of date now.
            if (timePasses)
                TripPolicy.Forget(state, facts?.SectorId);
            if (timePasses && catalog != null)
                lines.AddRange(TripPolicy.Pass(catalog, profile, found, new Random(Hash((runId ?? string.Empty) + "/trips"))));
            lines.AddRange(Promotions(catalog, profile, ranks));

            foreach (var fate in recruits)
            {
                var person = state.People.Find(p => p.Id == fate.PersonId);
                if (!TeamPolicy.Join(catalog, profile, person, fate.RecruitPrice, fate.OwnWeapon, fate.OwnWeaponParts))
                    continue;
                var line = LineOf(person, fate, true);
                line.Status = SquadReportLine.Joined;
                reported[person.Id] = line;
                lines.Add("JOINED: " + person.Name + (fate.RecruitPrice > 0 ? "  -" + fate.RecruitPrice + " CR" : string.Empty));
            }

            Report(catalog, profile, ranks, reported, report);
            lines.AddRange(TeamPolicy.SupplyOnReturn(catalog, profile));

            var joined = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (timePasses)
            {
                var rng = new Random(Hash(runId ?? string.Empty));
                // Before the newcomers arrive: nobody joins a faction before he could have been met.
                Recruit(state, MenOf(state, string.Empty).Where(p => p.WoundedFor == 0).ToList(), rng, joined);
                var newcomers = Math.Min(MaxNewcomersPerRaid, OutsiderCount - MenOf(state, string.Empty).Count);
                for (var i = 0; i < newcomers; i++)
                    state.People.Add(Create(state, string.Empty, rng));
            }

            foreach (var faction in FactionStandingPolicy.All)
            {
                lost.TryGetValue(faction.FactionId, out var dead);
                joined.TryGetValue(faction.FactionId, out var names);
                if (dead == 0 && names == null)
                    continue;
                lines.Add(faction.ShortName + " " + MenOf(state, faction.FactionId).Count + "/" + FactionSize
                    + (dead > 0 ? "  -" + dead : string.Empty)
                    + (names != null ? "  +" + names.Count + ": " + string.Join(", ", names) : string.Empty));
            }
            return lines;
        }

        /// <summary>
        /// Settles what a siege did to the men at home. No time passes, and the gear of the dead stays in the house.
        /// </summary>
        public static List<string> AfterSiege(CampaignProfile profile, List<PersonFate> fates, ContentCatalog catalog, List<SquadReportLine> report = null)
        {
            var lines = new List<string>();
            var reported = new Dictionary<string, SquadReportLine>();
            TeamPolicy.EndMeals(profile);
            var ranks = TeamPolicy.Members(profile).ToDictionary(p => p.Id, p => TeamPolicy.RankOf(catalog?.Team, p));
            foreach (var fate in fates ?? new List<PersonFate>())
            {
                var person = fate == null ? null : fate.Escort ? profile.Population?.People.Find(p => p.Id == fate.PersonId) : TeamPolicy.Find(profile, fate.PersonId);
                if (person == null)
                    continue;
                reported[person.Id] = LineOf(person, fate, true);
                if (fate.Escort)
                {
                    person.Kills += Math.Max(0, fate.Kills);
                    if (fate.Dead)
                    {
                        profile.Population.People.Remove(person);
                        lines.Add("KILLED: " + person.Name);
                    }
                    else if (fate.Wounded)
                    {
                        person.WoundedFor = WoundedRaids;
                        lines.Add("WOUNDED: " + person.Name);
                    }
                    continue;
                }
                CameThrough(person, fate, fate.Dead ? new List<string>() : lines);
                if (!fate.Dead)
                    continue;
                TeamService.ReturnGear(profile, person, catalog);
                TeamService.ReturnBandages(profile, person, catalog);
                profile.Population.People.Remove(person);
                lines.Add("KILLED: " + person.Name);
            }
            lines.AddRange(Promotions(catalog, profile, ranks));
            Report(catalog, profile, ranks, reported, report);
            lines.AddRange(TeamPolicy.SupplyOnReturn(catalog, profile));
            return lines;
        }

        private static SquadReportLine LineOf(Person person, PersonFate fate, bool extracted)
        {
            return new SquadReportLine
            {
                Name = person.Name,
                Kills = Math.Max(0, fate.Kills),
                Shots = Math.Max(0, fate.Shots - Math.Max(0, fate.RoundsGiven)),
                Aid = Math.Max(0, fate.Aid),
                WentDown = fate.WentDown,
                Status = fate.Dead ? SquadReportLine.Killed : fate.Rescued && !extracted ? SquadReportLine.StillMissing : fate.Wounded ? SquadReportLine.Hurt : SquadReportLine.Unharmed
            };
        }

        /// <summary>With the ranks they have now. The dead have none any more.</summary>
        private static void Report(ContentCatalog catalog, CampaignProfile profile, Dictionary<string, int> before, Dictionary<string, SquadReportLine> lines, List<SquadReportLine> report)
        {
            if (report == null)
                return;
            foreach (var pair in lines)
            {
                var person = catalog?.Team == null ? null : TeamPolicy.Find(profile, pair.Key);
                if (person != null)
                {
                    pair.Value.Rank = TeamPolicy.Rank(catalog.Team, person).Label;
                    pair.Value.Promoted = before.TryGetValue(pair.Key, out var rank) && TeamPolicy.RankOf(catalog.Team, person) > rank;
                }
                report.Add(pair.Value);
            }
        }

        private static IEnumerable<string> Promotions(ContentCatalog catalog, CampaignProfile profile, Dictionary<string, int> before)
        {
            return TeamPolicy.Members(profile).Where(p => before.TryGetValue(p.Id, out var rank) && TeamPolicy.RankOf(catalog?.Team, p) > rank)
                .Select(p => p.Name + ": " + TeamPolicy.Rank(catalog.Team, p).Label).ToList();
        }

        private static void CameThrough(Person person, PersonFate fate, List<string> lines)
        {
            person.Rounds = Math.Max(0, person.Rounds + Math.Max(0, fate.FoundRounds) - Math.Max(0, fate.Shots));
            person.Bandages = Math.Max(0, person.Bandages - Math.Max(0, fate.BandagesUsed));
            person.Kills += Math.Max(0, fate.Kills);
            if (!fate.Wounded)
                return;
            person.WoundedFor = WoundedRaids;
            lines.Add("WOUNDED: " + person.Name);
        }

        /// <summary>One man at a time to whoever is shortest of men, so that no faction runs away with the rest.</summary>
        private static void Recruit(PeopleState state, List<Person> candidates, Random rng, Dictionary<string, List<string>> joined)
        {
            var wanted = FactionStandingPolicy.All.ToDictionary(f => f.FactionId,
                f => Math.Min(MaxRecruitsPerRaid, (FactionSize - MenOf(state, f.FactionId).Count + MissingPerRecruit - 1) / MissingPerRecruit));
            while (candidates.Count > 0 && MenOf(state, string.Empty).Count > MinOutsiders)
            {
                var neediest = FactionStandingPolicy.All.Where(f => wanted[f.FactionId] > 0)
                    .OrderBy(f => MenOf(state, f.FactionId).Count).FirstOrDefault();
                if (neediest == null)
                    return;
                var person = candidates[rng.Next(candidates.Count)];
                candidates.Remove(person);
                person.FactionId = neediest.FactionId;
                wanted[neediest.FactionId]--;
                if (!joined.TryGetValue(neediest.FactionId, out var names))
                    joined[neediest.FactionId] = names = new List<string>();
                names.Add(person.Name);
            }
        }

        /// <summary>
        /// Picks the man for a place in a raid: the wanted model, else one who fights the same way, else anyone. Null
        /// when nobody is left, or none of that model if it has to be exact.
        /// </summary>
        public static Person Pick(IEnumerable<Person> free, string factionId, string model, bool exact, Random rng)
        {
            var men = free.Where(p => p.WoundedFor == 0 && string.Equals(p.FactionId, factionId ?? string.Empty, StringComparison.OrdinalIgnoreCase)).ToList();
            var fitting = men.FindAll(p => string.Equals(p.Model, model, StringComparison.OrdinalIgnoreCase));
            if (fitting.Count == 0 && !exact)
                fitting = men.FindAll(p => IsGunman(p.Model) == IsGunman(model));
            if (fitting.Count == 0 && !exact)
                fitting = men;
            return Choose(fitting, rng);
        }

        /// <summary>Anyone, but more often someone who has met the player, or nobody would notice that he remembers.</summary>
        public static Person Choose(List<Person> men, Random rng)
        {
            var known = men.FindAll(p => p.Grateful || p.GrudgeFor > 0);
            if (known.Count > 0 && rng.NextDouble() < KnownManChance)
                men = known;
            return men.Count == 0 ? null : men[rng.Next(men.Count)];
        }

        private static List<Person> MenOf(PeopleState state, string factionId)
        {
            return state.People.FindAll(p => p != null && string.Equals(p.FactionId ?? string.Empty, factionId ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        }

        private static Person Create(PeopleState state, string factionId, Random rng)
        {
            var person = new Person
            {
                Id = "p" + state.NextNumber++,
                Name = FreeName(state, rng),
                FactionId = factionId,
                Model = rng.NextDouble() < GunShare(factionId) ? GunmanModel : MeleeModel(factionId, rng)
            };
            var traits = new List<string> { Tough, Carrier, Medic, Scout, IsGunman(person.Model) ? GoodShot : Brawler };
            var count = rng.NextDouble() < SecondTraitChance ? 2 : 1;
            for (var i = 0; i < count; i++)
            {
                var trait = traits[rng.Next(traits.Count)];
                traits.Remove(trait);
                person.Traits.Add(trait);
            }
            return person;
        }

        /// <summary>As armed as the sector they live in: nobody shoots in the Dry Meadow but passing convoys.</summary>
        private static double GunShare(string factionId)
        {
            switch (factionId)
            {
                case "trader": return 0.2;
                case "piotrek": return 0.4;
                case "wolfman":
                case "the_three": return 0.5;
                default: return OutsiderGunShare;
            }
        }

        private static string MeleeModel(string factionId, Random rng)
        {
            switch (factionId)
            {
                case "wolfman":
                case "the_three": return PlankModel;
                case "": return new[] { PitchforkModel, TorchModel, PlankModel }[rng.Next(3)];
                default: return rng.Next(2) == 0 ? PitchforkModel : TorchModel;
            }
        }

        /// <summary>No two of the living share a name.</summary>
        private static string FreeName(PeopleState state, Random rng)
        {
            var taken = new HashSet<string>(state.People.Where(p => p != null).Select(p => p.Name), StringComparer.Ordinal);
            var free = Names.Where(n => !taken.Contains(n)).ToList();
            if (free.Count > 0)
                return free[rng.Next(free.Count)];
            var name = Names[rng.Next(Names.Length)];
            var number = 2;
            while (taken.Contains(name + " " + number))
                number++;
            return name + " " + number;
        }

        /// <summary>The same in every process, unlike string.GetHashCode.</summary>
        internal static int Hash(string text)
        {
            unchecked
            {
                var hash = (int)2166136261;
                foreach (var c in text)
                    hash = (hash ^ c) * 16777619;
                return hash;
            }
        }
    }
}
