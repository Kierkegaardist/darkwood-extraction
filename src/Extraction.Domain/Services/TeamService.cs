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
        /// <summary>For guns with magazines: the loose rounds that fit as well.</summary>
        public string LooseTypeId { get; set; } = string.Empty;

        public bool UsesMagazines
        {
            get { return !string.IsNullOrEmpty(LooseTypeId) && RoundsPerItem > 1; }
        }

        /// <summary>The item that is a single round.</summary>
        public string RoundTypeId
        {
            get { return UsesMagazines ? LooseTypeId : AmmoTypeId; }
        }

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
        /// <summary>What is fitted to it. The values above count them in.</summary>
        internal List<WeaponPart> Fitted;
        /// <summary>By how much farther he reaches with it, and how much faster he strikes.</summary>
        public float ReachFactor { get; internal set; } = 1f;
        public float SwingFactor { get; internal set; } = 1f;

        public IReadOnlyList<WeaponPart> PartsOn
        {
            get { return Fitted ?? (IReadOnlyList<WeaponPart>)new WeaponPart[0]; }
        }

        public bool IsGun
        {
            get { return !string.IsNullOrEmpty(AmmoTypeId); }
        }

        /// <summary>The same weapon with parts fitted to it.</summary>
        internal TeamWeapon With(List<WeaponPart> parts, int nativeClip)
        {
            var copy = (TeamWeapon)MemberwiseClone();
            var change = MansParts.Of(TypeId, parts, nativeClip);
            copy.Fitted = parts;
            copy.Damage = Math.Max(1, (int)Math.Round(Damage * change.Damage));
            copy.ReachFactor = change.Reach;
            copy.SwingFactor = change.Swing;
            if (!IsGun)
                return copy;
            copy.Range = MansParts.RangeOf(Range, MinRange, change.Range, parts);
            copy.Spread *= change.Spread;
            copy.Recover /= change.Pace;
            copy.Interval /= change.Pace;
            return copy;
        }

        /// <summary>The same weapon in more practised hands.</summary>
        public TeamWeapon InHandsOf(TeamRank rank)
        {
            var copy = (TeamWeapon)MemberwiseClone();
            if (rank == null)
                return copy;
            copy.Spread *= rank.Spread;
            copy.Recover *= rank.Interval;
            copy.Interval *= rank.Interval;
            return copy;
        }
    }

    /// <summary>What experience is worth. All factors are relative to a newcomer.</summary>
    public sealed class TeamRank
    {
        public string Label { get; set; } = string.Empty;
        /// <summary>Experience it takes: 1 per kill, more per raid.</summary>
        public int Experience { get; set; }
        public float Health { get; set; } = 1f;
        public float Spread { get; set; } = 1f;
        public float Interval { get; set; } = 1f;
    }

    /// <summary>Something a man on his own may bring home.</summary>
    public sealed class TeamFind
    {
        public string TypeId { get; set; } = string.Empty;
        public int Amount { get; set; } = 1;
        /// <summary>How often, compared with the others.</summary>
        public int Weight { get; set; } = 1;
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
        /// <summary>How long someone who has gone down can be saved.</summary>
        public float DownSeconds { get; set; } = 45f;
        /// <summary>Share of his health he gets up with.</summary>
        public float RevivedHealth { get; set; } = 0.4f;
        /// <summary>In which a man gets back all of his health on his own, on a raid as well. 0 for never.</summary>
        public float HealSeconds { get; set; } = 300f;
        /// <summary>Of that speed, during a fight.</summary>
        public float FightHealing { get; set; } = 0.25f;
        /// <summary>Share of his health that a bandage gives back at once.</summary>
        public float BandagedHealth { get; set; } = 0.5f;
        /// <summary>In which it heals the rest.</summary>
        public float BandageSeconds { get; set; } = 25f;
        public int ExperiencePerRaid { get; set; } = 2;
        /// <summary>From the lowest up.</summary>
        public List<TeamRank> Ranks { get; set; } = new List<TeamRank>();
        /// <summary>Finds of a man who scavenges during one raid. One more per rank.</summary>
        public int ScavengeFinds { get; set; }
        public double ScavengeWoundChance { get; set; }
        /// <summary>Instead of the chance above, for a man without a weapon.</summary>
        public double ScavengeUnarmedWoundChance { get; set; }
        public List<TeamFind> Finds { get; set; } = new List<TeamFind>();
        /// <summary>Stacks a man can carry home from a raid.</summary>
        public int BagStacks { get; set; } = 5;
        /// <summary>For the Carrier trait.</summary>
        public int CarrierBagStacks { get; set; } = 3;
        public float SearchSeconds { get; set; } = 5f;
        /// <summary>What auto supply leaves at home of each kind of ammo, and of bandages.</summary>
        public int AutoKeepAmmo { get; set; } = 4;
        public int AutoKeepBandages { get; set; } = 3;
        /// <summary>That he can be given.</summary>
        public int MaxBandages { get; set; } = 3;
        public string BandageTypeId { get; set; } = "bandages";
        /// <summary>What the men eat. The first ones are used up first.</summary>
        public List<FoodDefinition> Foods { get; set; } = new List<FoodDefinition>();
        /// <summary>More health on top if a meal has two kinds of food or more, in percent.</summary>
        public int VarietyHealth { get; set; }
        /// <summary>More health from a meal without a seat, in percent.</summary>
        public int StandingHealth { get; set; } = 5;
        /// <summary>Barricades that one man repairs during a raid. One more per rank.</summary>
        public int AwayRepairs { get; set; } = 1;
        /// <summary>For one barricade, while the player is at home.</summary>
        public float RepairSeconds { get; set; } = 8f;

        /// <summary>By which a man on guard lowers the heat of a raid.</summary>
        public int GuardHeat { get; set; } = 4;
        /// <summary>More than these make no difference.</summary>
        public int MaxGuards { get; set; } = 2;
        public int ExperiencePerTraining { get; set; } = 2;
        /// <summary>Men who can train at one dummy.</summary>
        public int MenPerDummy { get; set; } = 2;
        /// <summary>The rank, from 0, beyond which only raids help.</summary>
        public int MaxTrainedRank { get; set; } = 2;

        public List<TeamTrip> Trips { get; set; } = new List<TeamTrip>();
        /// <summary>What a party can be sent for. The first one is the default.</summary>
        public List<TripTask> TripTasks { get; set; } = new List<TripTask>();
        public List<TripSupply> TripSupplies { get; set; } = new List<TripSupply>();
        /// <summary>Trips for the same task per level of skill.</summary>
        public int TripsPerSkill { get; set; } = 2;
        /// <summary>One find more per level.</summary>
        public int MaxTripSkill { get; set; } = 2;
        /// <summary>The largest party without the player.</summary>
        public int TripMen { get; set; } = 3;
        /// <summary>Raids until a missing man is lost for good.</summary>
        public int MissingRaids { get; set; } = 3;

        public int BagOf(Person person)
        {
            return Math.Max(0, BagStacks) + (person != null && person.Has(PeopleRoster.Carrier) ? Math.Max(0, CarrierBagStacks) : 0);
        }

        internal ContentCatalog Catalog;
        private readonly Dictionary<string, TeamWeapon> _fitted = new Dictionary<string, TeamWeapon>(StringComparer.Ordinal);

        /// <summary>What a man makes of this very weapon. Always the same object for the same parts.</summary>
        public TeamWeapon Find(SerializedItem item)
        {
            var weapon = Find(item?.TypeId);
            if (weapon == null || Catalog == null || item.UpgradeIds == null || item.UpgradeIds.Count == 0)
                return weapon;
            var parts = WeaponPartPolicy.PartsOf(Catalog.WeaponParts, item.UpgradeIds).Where(p => WeaponPartPolicy.Fits(p, item.TypeId)).OrderBy(p => p.PartId, StringComparer.Ordinal).ToList();
            if (parts.Count == 0)
                return weapon;
            var key = weapon.TypeId + "+" + string.Join("+", parts.Select(p => p.PartId));
            if (!_fitted.TryGetValue(key, out var made))
                _fitted[key] = made = weapon.With(parts, Catalog.FindItem(weapon.TypeId)?.MaxAmmo ?? 0);
            return made;
        }

        public TeamWeapon Find(string typeId)
        {
            return string.IsNullOrEmpty(typeId) ? null : Weapons?.FirstOrDefault(w => w != null && string.Equals(w.TypeId, typeId, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Pure rules for the men who live in the hideout and follow the player.</summary>
    public static partial class TeamPolicy
    {
        public const string TeamId = "team";
        public const string DutyClean = "clean";
        public const string DutyScavenge = "scavenge";
        public const string DutyRepair = "repair";
        private const float OwnWeaponDurability = 0.2f;
        public const string DutyGuard = "guard";
        public const string DutyTrain = "train";
        public const string DutyFarm = "farm";
        /// <summary>In the order in which the panel goes through them. The first is none.</summary>
        public static readonly IReadOnlyList<string> Duties = new[] { string.Empty, DutyClean, DutyScavenge, DutyRepair, DutyGuard, DutyTrain, DutyFarm };

        public static string NextDuty(string duty)
        {
            for (var i = 0; i < Duties.Count; i++)
            {
                if (Duties[i] == (duty ?? string.Empty))
                    return Duties[(i + 1) % Duties.Count];
            }
            return string.Empty;
        }

        public static string LabelOf(string duty)
        {
            return duty == DutyClean ? "CLEANING" : duty == DutyScavenge ? "SCAVENGING" : duty == DutyRepair ? "REPAIRS" : duty == DutyGuard ? "GUARD" : duty == DutyTrain ? "TRAINING" : duty == DutyFarm ? "FARMING" : "OFF DUTY";
        }

        public static int ExperienceOf(TeamConfig config, Person person)
        {
            return person == null ? 0 : Math.Max(0, person.Raids) * Math.Max(0, config?.ExperiencePerRaid ?? 0) + Math.Max(0, person.Kills) + Math.Max(0, person.Training);
        }

        /// <summary>The men at home and in good health who have this duty.</summary>
        public static List<Person> OnDuty(CampaignProfile profile, string duty)
        {
            return Members(profile).FindAll(p => p.Duty == duty && IsAtHome(p) && p.WoundedFor == 0);
        }

        /// <summary>How much less heat a raid brings.</summary>
        public static int GuardRelief(TeamConfig config, CampaignProfile profile)
        {
            if (config == null)
                return 0;
            var bonus = new OvenPerkService().ResolveModifiers(profile).BonusGuardHeatRelief;
            return Math.Min(OnDuty(profile, DutyGuard).Count, Math.Max(0, config.MaxGuards)) * (Math.Max(0, config.GuardHeat) + bonus);
        }

        /// <summary>The men who have a place at a dummy, in the order they joined.</summary>
        public static List<Person> Trainees(ContentCatalog catalog, CampaignProfile profile)
        {
            var places = HideoutBuildPolicy.CountKind(catalog.Furniture, profile, HideoutBuildPolicy.IsTraining) * Math.Max(0, catalog.Team.MenPerDummy);
            return OnDuty(profile, DutyTrain).FindAll(p => TrainingLeft(catalog.Team, p) > 0).Take(places).ToList();
        }

        /// <summary>The experience he can still get from training.</summary>
        public static int TrainingLeft(TeamConfig config, Person person)
        {
            var rank = config?.Ranks?.ElementAtOrDefault(config.MaxTrainedRank);
            return rank == null ? 0 : Math.Max(0, rank.Experience - ExperienceOf(config, person));
        }

        /// <summary>The experience a man gets at a dummy during one raid.</summary>
        public static int TrainingGain(ContentCatalog catalog, CampaignProfile profile)
        {
            return Math.Max(0, catalog.Team.ExperiencePerTraining)
                + HideoutRoomPolicy.BonusOf(catalog.Furniture, profile).Training
                + new OvenPerkService().ResolveModifiers(profile).BonusTrainingExperience;
        }

        internal static void Train(ContentCatalog catalog, CampaignProfile profile)
        {
            var gain = TrainingGain(catalog, profile);
            foreach (var man in Trainees(catalog, profile))
                man.Training += Math.Min(TrainingLeft(catalog.Team, man), gain);
        }

        /// <summary>His place in the list of ranks, from 0.</summary>
        public static int RankOf(TeamConfig config, Person person)
        {
            var experience = ExperienceOf(config, person);
            return Math.Max(0, (config?.Ranks ?? new List<TeamRank>()).FindLastIndex(r => r != null && r.Experience <= experience));
        }

        public static TeamRank Rank(TeamConfig config, Person person)
        {
            return config?.Ranks?.ElementAtOrDefault(RankOf(config, person)) ?? new TeamRank();
        }

        /// <summary>
        /// What the men with that duty bring home from the time of one raid. Whoever is hurt on the way is added to
        /// the wounded. One line per man.
        /// </summary>
        internal static List<string> Scavenge(ContentCatalog catalog, CampaignProfile profile, IEnumerable<Person> men, Random rng)
        {
            var lines = new List<string>();
            var config = catalog.Team;
            var finds = config.Finds.FindAll(f => f != null && f.Weight > 0);
            var extra = HideoutRoomPolicy.ExtraFinds(catalog.Furniture, profile) + new OvenPerkService().ResolveModifiers(profile).BonusHomeScavengeFinds;
            foreach (var man in men)
            {
                var found = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var count = finds.Count == 0 ? 0 : config.ScavengeFinds + extra + RankOf(config, man) + (man.Has(PeopleRoster.Carrier) ? 1 : 0);
                for (var i = 0; i < count; i++)
                {
                    var roll = rng.Next(finds.Sum(f => f.Weight));
                    var find = finds.First(f => (roll -= f.Weight) < 0);
                    found.TryGetValue(find.TypeId, out var before);
                    found[find.TypeId] = before + find.Amount;
                }
                foreach (var pair in found)
                {
                    var stack = Math.Max(1, catalog.FindItem(pair.Key)?.MaxStack ?? 1);
                    for (var left = pair.Value; left > 0; left -= stack)
                        TeamService.Store(profile, new SerializedItem { TypeId = pair.Key, Amount = Math.Min(stack, left), Durability = -1f }, catalog);
                }
                var hurt = rng.NextDouble() < (IsUnarmed(man) ? config.ScavengeUnarmedWoundChance : config.ScavengeWoundChance);
                if (hurt)
                    man.WoundedFor = PeopleRoster.WoundedRaids;
                lines.Add(man.Name + ": " + string.Join(", ", found.Select(f => "+" + f.Value + " " + (catalog.FindItem(f.Key)?.DisplayName ?? f.Key).ToUpperInvariant()))
                    + (hurt ? "  \u2022  WOUNDED" : string.Empty));
            }
            return lines;
        }

        /// <summary>
        /// The men with that duty repair the worst barricades first, as far as the materials at home go. One line per man.
        /// </summary>
        internal static List<string> RepairWhileAway(ContentCatalog catalog, CampaignProfile profile)
        {
            var lines = new List<string>();
            var bonus = new OvenPerkService().ResolveModifiers(profile).BonusAwayRepairs;
            foreach (var man in OnDuty(profile, DutyRepair))
            {
                var done = 0;
                foreach (var barricade in HideoutBuildPolicy.Damaged(catalog.Furniture, profile))
                {
                    if (done >= catalog.Team.AwayRepairs + bonus + RankOf(catalog.Team, man))
                        break;
                    var definition = catalog.Furniture.Find(barricade.TypeId);
                    var health = HideoutBuildPolicy.MaxHealth(definition, profile);
                    var cost = HideoutBuildPolicy.RepairCost(catalog.Furniture, definition, barricade.Health, health);
                    if (cost.Exists(m => ProfileTransaction.CountOwned(profile.HomeInventory, m.Key, catalog) < m.Value))
                        continue;
                    foreach (var material in cost)
                        ProfileTransaction.TakeOwned(profile.HomeInventory, material.Key, material.Value, catalog);
                    barricade.Health = health;
                    done++;
                }
                if (done > 0)
                    lines.Add(man.Name + ": " + done + " REPAIRED");
            }
            return lines;
        }

        public static bool IsMember(Person person)
        {
            return person != null && string.Equals(person.FactionId, TeamId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Neither on a raid with the player nor on his own.</summary>
        public static bool IsAtHome(Person person)
        {
            return person != null && !person.InSquad && !TripPolicy.IsAway(person);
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

        /// <summary>First the beds the player gave away. Of the others the wounded get the best, everyone else keeps to the order in which he joined.</summary>
        public static Dictionary<string, HideoutBuiltFurnitureRecord> AssignBeds(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var beds = HideoutBuildPolicy.TeamBeds(config, profile).OrderByDescending(b => config.Find(b.TypeId).Rest).ToList();
            var assigned = new Dictionary<string, HideoutBuiltFurnitureRecord>(StringComparer.Ordinal);
            foreach (var man in Members(profile))
            {
                var own = string.IsNullOrEmpty(man.BedId) ? null : beds.Find(b => b.FurnitureId == man.BedId);
                if (own == null)
                    continue;
                assigned[man.Id] = own;
                beds.Remove(own);
            }
            var men = Members(profile).Where(p => !assigned.ContainsKey(p.Id)).OrderByDescending(p => p.WoundedFor).ToList();
            for (var i = 0; i < men.Count && i < beds.Count; i++)
                assigned[men[i].Id] = beds[i];
            return assigned;
        }

        /// <summary>Raids by which his bed, its room and the comfort of the house speed up the healing.</summary>
        public static int RestOf(FurnitureCatalogConfig config, CampaignProfile profile, Person person)
        {
            return (AssignBeds(config, profile).TryGetValue(person.Id, out var bed) ? Math.Max(0, config.Find(bed.TypeId).Rest) + HideoutRoomPolicy.RestAt(config, profile, bed.FurnitureId) : 0)
                + Math.Max(0, HideoutBuildPolicy.ComfortNow(config, profile).Rest)
                + new OvenPerkService().ResolveModifiers(profile).BonusWoundRecoveryRaids;
        }

        /// <summary>What a raid takes off the melee weapon of whoever comes along, whether he used it or not.</summary>
        public const float MeleeWearPerRaid = 0.1f;

        /// <summary>After the raid, so that nothing breaks during one. A broken weapon goes back to the storage. One line for each.</summary>
        public static List<string> WearMelee(ContentCatalog catalog, CampaignProfile profile, IEnumerable<Person> squad)
        {
            var lines = new List<string>();
            foreach (var person in squad)
            {
                var item = MeleeItemOf(catalog.Team, person);
                var full = catalog.FindItem(item?.TypeId)?.NominalDurability ?? 0f;
                if (item == null || full <= 0f)
                    continue;
                var parts = WeaponPartPolicy.PartsOf(catalog.WeaponParts, item.UpgradeIds).Where(p => WeaponPartPolicy.Fits(p, item.TypeId));
                var left = (item.Durability < 0f ? full : Math.Min(full, item.Durability)) - full * MeleeWearPerRaid * WeaponPartPolicy.Factor(parts, p => p.Wear);
                item.Durability = left < full * 0.005f ? 0f : left;
                if (item.Durability > 0f)
                    continue;
                if (person.Melee == item)
                    person.Melee = null;
                else
                    person.Weapon = null;
                TeamService.Store(profile, item, catalog);
                lines.Add(person.Name + ": " + (catalog.FindItem(item.TypeId)?.DisplayName ?? item.TypeId).ToUpperInvariant() + " BROKEN");
            }

            return lines;
        }

        /// <summary>His gun, or null.</summary>
        public static TeamWeapon GunOf(TeamConfig config, Person person)
        {
            var weapon = config?.Find(person?.Weapon);
            return weapon != null && weapon.IsGun ? weapon : null;
        }

        public static SerializedItem MeleeItemOf(TeamConfig config, Person person)
        {
            return person?.Melee ?? (person?.Weapon != null && GunOf(config, person) == null ? person.Weapon : null);
        }

        /// <summary>His melee weapon, or null for bare hands.</summary>
        public static TeamWeapon MeleeOf(TeamConfig config, Person person)
        {
            return config?.Find(MeleeItemOf(config, person));
        }

        public static bool IsUnarmed(Person person)
        {
            return person == null || person.Weapon == null && person.Melee == null;
        }

        /// <summary>The model he goes out with. Without a weapon he has his fists.</summary>
        public static string ModelFor(TeamConfig config, Person person)
        {
            return (GunOf(config, person) ?? MeleeOf(config, person))?.Model ?? PeopleRoster.GunmanModel;
        }

        /// <summary>The health he gains in this time.</summary>
        /// <param name="mending">A bandage is at work.</param>
        /// <param name="bonus">By how much faster he heals without one, in percent.</param>
        public static float Healing(TeamConfig config, float maxHealth, float seconds, bool fights, bool mending, int bonus = 0)
        {
            if (config == null || maxHealth <= 0f || seconds <= 0f)
                return 0f;
            if (mending && config.BandageSeconds > 0f)
                return maxHealth * Math.Max(0f, 1f - config.BandagedHealth) * seconds / config.BandageSeconds;
            return config.HealSeconds <= 0f ? 0f : maxHealth * seconds / config.HealSeconds * (fights ? config.FightHealing : 1f) * (100 + bonus) / 100f;
        }

        public static int PriceOf(TeamConfig config, Person person, bool helped)
        {
            if (helped || person != null && person.Grateful)
                return 0;
            // A better man asks for more.
            var price = Math.Max(0, config?.RecruitCredits ?? 0) * PersonDealPolicy.Worth(person) * PersonDealPolicy.Greed(person);
            return (int)Math.Round(price / 5.0) * 5;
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

        /// <summary>Takes him in, with the worn weapon he fought with. False without a bed for him.</summary>
        public static bool Join(ContentCatalog catalog, CampaignProfile profile, Person person, int price, string ownWeapon = "", IEnumerable<string> ownParts = null)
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
            person.Melee = null;
            person.Rounds = 0;
            person.Bandages = 0;
            person.Fire = FireRule.Free;
            person.GunTargets = FirePolicy.DefaultTargets;
            person.LastResort = true;
            person.Station = null;
            person.BedId = string.Empty;
            person.SeatFirst = false;
            person.Raids = 0;
            person.Kills = 0;
            person.Training = 0;
            var weapon = catalog?.Team?.Find(ownWeapon);
            if (weapon != null)
            {
                var item = new SerializedItem
                {
                    // A new id each time: the weapon of an earlier stay may still be in the stash.
                    InstanceId = Guid.NewGuid().ToString("N"), TypeId = weapon.TypeId, Amount = 1,
                    Durability = (catalog.FindItem(weapon.TypeId)?.NominalDurability ?? 100f) * OwnWeaponDurability,
                    UpgradeIds = (ownParts ?? Enumerable.Empty<string>()).ToList()
                };
                if (weapon.IsGun)
                    person.Weapon = item;
                else
                    person.Melee = item;
            }

            return true;
        }
    }

    /// <summary>Gear and orders for the men at home. Each action is one atomic write.</summary>
    public sealed partial class TeamService
    {
        private const string BusyMessage = "Closed while a raid or siege is unresolved.";

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public TeamService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        private bool IsBroken(SerializedItem item)
        {
            return item.Durability == 0f && _catalog.FindItem(item.TypeId)?.IsMeleeWeapon == true;
        }

        /// <summary>The weapons at home that he could be given.</summary>
        public List<SerializedItem> Weapons(CampaignProfile profile)
        {
            return InventoryOperations.EnumerateItems(profile?.HomeInventory)
                .Where(i => !i.IsRecipe && !InventoryOperations.IsIssued(i) && _catalog.Team.Find(i.TypeId) != null && !IsBroken(i))
                .OrderByDescending(i => _catalog.Team.Find(i.TypeId).IsGun).ThenByDescending(i => _catalog.FindItem(i.TypeId)?.BaseBuyPrice ?? 0).ToList();
        }

        /// <summary>
        /// Hands him a weapon from home, on top of the other kind. What he had of the same kind goes back, a gun with
        /// its ammo if the new one takes another kind.
        /// </summary>
        public TradeResult Arm(string personId, string itemInstanceId)
        {
            SerializedItem given = null;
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
                    if (IsBroken(item))
                        return "Broken.";
                    inventory.Slots.Remove(slot);
                    break;
                }
                if (item == null)
                    return "That weapon is no longer there.";
                given = item;
                Sort(person);
                var weapon = _catalog.Team.Find(item.TypeId);
                item.Amount = 1;
                if (!weapon.IsGun)
                {
                    ReturnMelee(updated, person, _catalog);
                    person.Melee = item;
                    return string.Empty;
                }
                var before = TeamPolicy.GunOf(_catalog.Team, person);
                var keep = before != null && before.AmmoTypeId == weapon.AmmoTypeId && before.RoundsPerItem == weapon.RoundsPerItem;
                var rounds = keep ? person.Rounds : 0;
                if (keep)
                    person.Rounds = 0;
                ReturnGun(updated, person, _catalog);
                person.Weapon = item;
                // Whatever is loaded counts as his ammo.
                person.Rounds = rounds + Math.Max(0, item.Ammo);
                item.Ammo = 0;
                // The other gun may have held more than he can carry for this one.
                AmmoPolicy.StoreLoose(updated, _catalog, weapon, person.Rounds - weapon.MaxRounds);
                person.Rounds = Math.Min(person.Rounds, weapon.MaxRounds);
                return string.Empty;
            }, person => person.Name + ": " + ItemName(given.TypeId) + ".");
        }

        /// <summary>Takes back his gun with its ammo, or his melee weapon.</summary>
        public TradeResult Unarm(string personId, bool melee = false)
        {
            return Change(personId, (updated, person) =>
            {
                Sort(person);
                if ((melee ? person.Melee : person.Weapon) == null)
                    return melee ? "He has no melee weapon." : "He has no gun.";
                if (melee)
                    ReturnMelee(updated, person, _catalog);
                else
                    ReturnGun(updated, person, _catalog);
                return string.Empty;
            }, person => person.Name + (TeamPolicy.IsUnarmed(person) ? ": unarmed." : melee ? ": no melee weapon." : ": no gun."));
        }

        /// <summary>In older campaigns a melee weapon lies where the gun belongs.</summary>
        private void Sort(Person person)
        {
            if (person.Weapon == null || TeamPolicy.GunOf(_catalog.Team, person) != null || person.Melee != null)
                return;
            person.Melee = person.Weapon;
            person.Weapon = null;
            person.Rounds = 0;
        }

        /// <summary>When he fights, and on whom he spends his rounds.</summary>
        public TradeResult SetRules(string personId, FireRule fire, GunTargets targets, bool lastResort)
        {
            return Change(personId, (updated, person) =>
            {
                person.Fire = Enum.IsDefined(typeof(FireRule), fire) ? fire : FireRule.Free;
                person.GunTargets = targets & FirePolicy.AllTargets;
                person.LastResort = lastResort;
                return string.Empty;
            }, person => person.Name + ": rules set.");
        }

        /// <summary>Gives everyone else the rules of this man, those who are away as well.</summary>
        public TradeResult CopyRules(string personId)
        {
            var men = 0;
            return Change(personId, (updated, person) =>
            {
                foreach (var man in TeamPolicy.Members(updated).Where(p => p.Id != person.Id))
                {
                    man.Fire = person.Fire;
                    man.GunTargets = person.GunTargets;
                    man.LastResort = person.LastResort;
                    men++;
                }
                return men == 0 ? "No other men." : string.Empty;
            }, person => "Rules of " + person.Name + " for " + men + " more.");
        }

        /// <summary>How many rounds he can still take.</summary>
        public int RoomForAmmo(Person person)
        {
            var weapon = TeamPolicy.GunOf(_catalog.Team, person);
            return weapon == null ? 0 : Math.Max(0, weapon.MaxRounds - person.Rounds);
        }

        /// <summary>Gives him up to this many rounds for his weapon, as far as there are any.</summary>
        public TradeResult GiveAmmo(string personId, int rounds)
        {
            var given = 0;
            return Change(personId, (updated, person) =>
            {
                var weapon = TeamPolicy.GunOf(_catalog.Team, person);
                if (weapon == null)
                    return "He has no gun.";
                var room = RoomForAmmo(person);
                if (room == 0)
                    return "He carries all he can.";
                given = AmmoPolicy.TakeRounds(updated, _catalog, weapon, Math.Min(rounds, room));
                if (given <= 0)
                    return "No " + ItemName(weapon.AmmoTypeId) + " at home.";
                person.Rounds += given;
                return string.Empty;
            }, person => person.Name + ": +" + given + " rounds.");
        }

        /// <summary>One bandage more for him, or one back into the stash.</summary>
        public TradeResult GiveBandage(string personId, bool take)
        {
            var typeId = _catalog.Team.BandageTypeId;
            return Change(personId, (updated, person) =>
            {
                if (take)
                {
                    if (person.Bandages <= 0)
                        return "He has none to give back.";
                    person.Bandages--;
                    Store(updated, new SerializedItem { TypeId = typeId, Amount = 1, Durability = -1f }, _catalog);
                    return string.Empty;
                }
                if (person.Bandages >= _catalog.Team.MaxBandages)
                    return "He carries all he can.";
                if (!ProfileTransaction.TakeOwned(updated.HomeInventory, typeId, 1, _catalog))
                    return "No " + ItemName(typeId) + " at home.";
                person.Bandages++;
                return string.Empty;
            }, person => person.Name + ": " + person.Bandages + "/" + _catalog.Team.MaxBandages + " " + ItemName(typeId) + ".");
        }

        public string FindSquadRefusal(CampaignProfile profile, Person person)
        {
            if (person == null)
                return "He is no longer here.";
            if (TripPolicy.IsAway(person))
                return "Away.";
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
                if (!TeamPolicy.Duties.Contains(duty))
                    return "Unknown duty.";
                person.Duty = duty;
                return string.Empty;
            }, person => person.Name + ": " + TeamPolicy.LabelOf(duty) + ".");
        }

        /// <summary>Sends him back into the woods. His gear stays here, and he bears no grudge.</summary>
        public TradeResult Dismiss(string personId)
        {
            return Change(personId, (updated, person) =>
            {
                ReturnGear(updated, person, _catalog);
                ReturnBandages(updated, person, _catalog);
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
            if (TripPolicy.IsAway(person))
                return ProfileTransaction.Fail(profile, person.Name + " is away.");
            var refusal = change(updated, person);
            return refusal.Length > 0 ? ProfileTransaction.Fail(profile, refusal) : ProfileTransaction.Commit(_store, profile, updated, describe(person));
        }

        /// <summary>Weapons and ammo go back home, or wait with the unclaimed items if there is no room.</summary>
        internal static void ReturnGear(CampaignProfile profile, Person person, ContentCatalog catalog)
        {
            ReturnGun(profile, person, catalog);
            ReturnMelee(profile, person, catalog);
        }

        private static void ReturnMelee(CampaignProfile profile, Person person, ContentCatalog catalog)
        {
            var item = person.Melee;
            person.Melee = null;
            if (item != null)
                Store(profile, item, catalog);
        }

        private static void ReturnGun(CampaignProfile profile, Person person, ContentCatalog catalog)
        {
            var item = person.Weapon;
            var weapon = catalog.Team.Find(item?.TypeId);
            var rounds = Math.Max(0, person.Rounds);
            person.Weapon = null;
            person.Rounds = 0;
            if (item == null)
                return;
            foreach (var ammo in AmmoPolicy.Unload(catalog, weapon, rounds, item))
                Store(profile, ammo, catalog);
            Store(profile, item, catalog);
        }

        internal static void ReturnBandages(CampaignProfile profile, Person person, ContentCatalog catalog)
        {
            var amount = Math.Max(0, person.Bandages);
            person.Bandages = 0;
            var stack = Math.Max(1, catalog.FindItem(catalog.Team.BandageTypeId)?.MaxStack ?? 1);
            for (; amount > 0; amount -= stack)
                Store(profile, new SerializedItem { TypeId = catalog.Team.BandageTypeId, Amount = Math.Min(stack, amount), Durability = -1f }, catalog);
        }

        internal static void Store(CampaignProfile profile, SerializedItem item, ContentCatalog catalog)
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
