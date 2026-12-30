using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// The bases of the factions, each on a map of its own. Whoever leaves without having hurt or robbed anyone was only
    /// visiting, and no time passes. A base that was hit leaves its faction weaker for some raids, never for good.
    /// </summary>
    public static class BasePolicy
    {
        public const string IdPrefix = "base_";
        public const int DoorsBroken = 5;
        public const int ScarsLeft = 15;
        public const int HitRaids = 3;
        public const int ChiefRaids = 6;
        public const int ArmoryRaids = 6;
        /// <summary>For how long a faction is weaker after an attack of its own was beaten off: on a base, on one with its leader killed, on the hideout.</summary>
        public const int BeatenRaids = 3;
        public const int BeatenLeaderRaids = 5;
        public const int BeatenSiegeRaids = 2;
        public const int TheftPenalty = -1;
        public const int ChiefPenalty = -2;
        /// <summary>What each area in the home sector of a faction loses with its chief, and with its armory.</summary>
        public const int HoldLostWithChief = 12;
        public const int HoldLostWithArmory = 6;
        /// <summary>And with its base overrun.</summary>
        public const int HoldLostWithBase = 8;
        /// <summary>What a faction gains in each area that the beaten attacker was after.</summary>
        public const int HoldGainedByDefence = 10;

        /// <summary>At home a merchant shows wares that he brings only to a more trusted customer elsewhere.</summary>
        public const int StockBonus = 2;
        /// <summary>From so many areas on a faction is well supplied, and its merchant shows one step more.</summary>
        public const int RichAreas = 6;
        /// <summary>With no more than this it is cut off: one step less, and dearer.</summary>
        public const int PoorAreas = 2;
        public const double PoorPrice = 1.15;

        public static int CountAreas(WarState war, string factionId)
        {
            return war?.Areas.Count(a => Same(a.Holder, factionId)) ?? 0;
        }

        public static bool IsPoor(WarState war, string factionId)
        {
            return war != null && war.Areas.Count > 0 && CountAreas(war, factionId) <= PoorAreas;
        }

        public static bool IsRich(WarState war, string factionId)
        {
            return CountAreas(war, factionId) >= RichAreas;
        }

        /// <summary>Plain crates, of which a cut off faction has fewer standing around.</summary>
        public static bool IsGoods(CompoundPiece piece)
        {
            return piece.Tier == 1 && piece.TypeId.StartsWith("crate_", StringComparison.Ordinal);
        }

        /// <summary>The pieces of its base as they stand now. The same crates are missing on every visit.</summary>
        public static List<CompoundPiece> PiecesOf(CompoundConfig plan, WarState war, string factionId)
        {
            var goods = 0;
            return plan.Pieces.Where(p => !IsPoor(war, factionId) || !IsGoods(p) || goods++ % 5 >= 3).ToList();
        }

        public static int StockOf(WarState war, string factionId)
        {
            return StockBonus + (IsRich(war, factionId) ? 1 : IsPoor(war, factionId) ? -1 : 0);
        }

        /// <summary>With fewer men a faction neither loses more to an attack on its base nor attacks one.</summary>
        public const int MinMenLeft = 8;

        public static List<TraderOfferEntry> Offers(MerchantProfileConfig merchant, CampaignProfile profile, ContentCatalog catalog)
        {
            var trust = MerchantTrustPolicy.GetTrust(profile, merchant?.MerchantId) + StockOf(profile?.War, merchant?.MerchantId);
            return (merchant?.Offers ?? new List<TraderOfferEntry>())
                .Where(o => o != null && (o.MinStanding <= 0 || o.MinStanding <= trust) && catalog.FindItem(o.TypeId) != null
                    && (string.IsNullOrEmpty(o.RequiredFlag) || ContractProgressEvaluator.IsFlagUnlocked(profile, o.RequiredFlag)))
                .ToList();
        }

        /// <summary>The same as at the hideout, and more while the faction is cut off. Never less, or wares could be sold on at a profit.</summary>
        public static int BuyPrice(TraderOfferEntry offer, MerchantProfileConfig merchant, CampaignProfile profile, ContentCatalog catalog)
        {
            var price = EconomyCalculator.GetMarketPrice(offer, merchant?.MerchantId, profile?.MerchantState?.VisitSequence ?? 0,
                MerchantTrustPolicy.GetTrust(profile, merchant?.MerchantId), catalog);
            return IsPoor(profile?.War, merchant?.MerchantId) ? (int)Math.Ceiling(price * PoorPrice) : price;
        }

        public static bool IsBaseId(string sectorId)
        {
            return sectorId != null && sectorId.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True if nothing happened there that anyone would hold against the player.</summary>
        public static bool IsVisit(RaidDefinition raid, CapturedRaidFacts facts)
        {
            return raid != null && raid.IsBase && facts != null && !facts.BaseTheft && !facts.BaseChiefKilled && !facts.BaseArmoryOpened && !facts.BaseDefended && !facts.BaseLost
                && (facts.People == null || !facts.People.Any(p => p != null && p.Freed))
                && (facts.FactionKills == null || facts.FactionKills.All(k => k.Value <= 0));
        }

        /// <summary>Never null. Not saved by itself.</summary>
        public static WarBase StateOf(WarState war, string factionId)
        {
            return war?.Bases?.Find(b => b != null && Same(b.FactionId, factionId)) ?? new WarBase { FactionId = factionId ?? string.Empty };
        }

        /// <summary>How hard the faction still strikes, from 0 to 1.</summary>
        public static double Strength(WarState war, string factionId)
        {
            var state = StateOf(war, factionId);
            return (state.HitFor > 0 ? 0.7 : 1.0) * (state.ChiefGoneFor > 0 ? 0.7 : 1.0) * (state.BeatenFor > 0 ? 0.75 : 1.0);
        }

        /// <summary>For how many more raids the faction strikes less hard, or 0.</summary>
        public static int WeakerFor(WarState war, string factionId)
        {
            var state = StateOf(war, factionId);
            return Math.Max(state.HitFor, Math.Max(state.ChiefGoneFor, state.BeatenFor));
        }

        /// <summary>
        /// Everybody lives there: the men of the faction who are at home, the wounded last. The chief is the same one until he dies.
        /// </summary>
        public static List<Person> Residents(CampaignProfile profile, string factionId, out Person chief)
        {
            var men = (profile?.Population?.People ?? new List<Person>()).Where(p => p != null && Same(p.FactionId, factionId) && !DiplomacyPolicy.IsHeld(profile.War, p.Id))
                .OrderBy(p => p.WoundedFor > 0).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
            chief = StateOf(profile?.War, factionId).ChiefGoneFor > 0 ? null : ChosenChief(profile, factionId) ?? Successor(men);
            return men;
        }

        /// <summary>What a new chief thinks of the player rubs off on his men.</summary>
        public const int NewChiefStanding = 3;

        private static Person ChosenChief(CampaignProfile profile, string factionId)
        {
            return profile?.War?.Chiefs != null && profile.War.Chiefs.TryGetValue(factionId, out var id)
                ? profile.Population?.People.Find(p => p != null && p.Id == id && Same(p.FactionId, factionId)) : null;
        }

        /// <summary>The one who has been through the most, else the toughest.</summary>
        private static Person Successor(IEnumerable<Person> men)
        {
            return men.Where(p => p.WoundedFor == 0).OrderByDescending(p => p.Raids + p.Kills).ThenByDescending(p => p.Traits.Contains(PeopleRoster.Tough))
                .ThenByDescending(p => PeopleRoster.IsGunman(p.Model)).ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
        }

        /// <summary>While there is no chief: who would follow him today.</summary>
        public static Person NextChief(CampaignProfile profile, string factionId)
        {
            return Successor(Residents(profile, factionId, out _));
        }

        /// <summary>
        /// A chief stays until he is gone for good. Then the next one takes over, and whether he is a friend of the player
        /// or has a grudge changes the standing. The very first ones are named without a word.
        /// </summary>
        public static List<string> Appoint(CampaignProfile profile, Dictionary<string, int> deltas)
        {
            var lines = new List<string>();
            var war = profile?.War;
            if (war == null || profile.Population == null)
                return lines;
            foreach (var faction in FactionStandingPolicy.All)
            {
                if (StateOf(war, faction.FactionId).ChiefGoneFor > 0)
                {
                    war.Chiefs[faction.FactionId] = string.Empty;
                    continue;
                }
                if (ChosenChief(profile, faction.FactionId) != null)
                    continue;
                var next = NextChief(profile, faction.FactionId);
                if (next == null)
                    continue;
                var isFirst = !war.Chiefs.ContainsKey(faction.FactionId);
                war.Chiefs[faction.FactionId] = next.Id;
                if (isFirst)
                    continue;
                var applied = next.GrudgeFor > 0 ? FactionStandingPolicy.Adjust(profile, faction.FactionId, -NewChiefStanding)
                    : next.Grateful ? FactionStandingPolicy.Adjust(profile, faction.FactionId, NewChiefStanding) : 0;
                if (applied != 0)
                {
                    deltas.TryGetValue(faction.FactionId, out var before);
                    deltas[faction.FactionId] = before + applied;
                }
                lines.Add(faction.ShortName + " NEW CHIEF: " + next.Name.ToUpperInvariant() + AttitudeOf(next) + (applied == 0 ? string.Empty : ", REP " + (applied > 0 ? "+" : string.Empty) + applied));
            }
            return lines;
        }

        /// <summary>", FRIEND", ", ENEMY" or nothing.</summary>
        public static string AttitudeOf(Person person)
        {
            return person.GrudgeFor > 0 ? ", ENEMY" : person.Grateful ? ", FRIEND" : string.Empty;
        }

        /// <summary>An attack that nobody helped against: a few dead on both sides, and a base to repair. Null if nobody could attack.</summary>
        public static string Overrun(CampaignProfile profile, string factionId, string attackerId, ContentCatalog catalog, Random rng)
        {
            var home = catalog?.FindBaseOf(factionId);
            if (home == null || profile?.War == null)
                return null;
            var lost = LoseMen(profile, factionId, rng.Next(3, 7), rng);
            var fallen = LoseMen(profile, attackerId, rng.Next(1, 4), rng);
            MarkHit(profile, Own(profile.War, home.HomeFactionId));
            Weaken(profile, home.HomeFactionId, HoldLostWithBase, attackerId, catalog);
            Residents(profile, factionId, out var chief);
            foreach (var man in profile.Population.People.Where(p => p != chief && p.WoundedFor == 0 && Same(p.FactionId, factionId) && !DiplomacyPolicy.IsHeld(profile.War, p.Id))
                .OrderBy(_ => rng.Next()).Take(rng.Next(2, 5)).ToList())
                man.WoundedFor = PeopleRoster.WoundedRaids;
            return home.DisplayName + " RAIDED: " + WarPolicy.NameOf(factionId) + " -" + lost + ", " + WarPolicy.NameOf(attackerId) + " -" + fallen;
        }

        /// <summary>Chance that a base falls to an attack of an equally strong enemy, and what the ways of some factions add to it.</summary>
        private const double RaidWins = 0.5;
        private const double RaidStyle = 0.1;
        private const double ChiefFalls = 0.2;

        /// <summary>Whether a faction could go for the base of an enemy by itself now.</summary>
        public static bool CanRaidBase(CampaignProfile profile, ContentCatalog catalog, string attackerId, string defenderId)
        {
            var war = profile?.War;
            if (war == null || profile.Population == null || catalog?.FindBaseOf(defenderId) == null || Same(attackerId, defenderId)
                || DiplomacyPolicy.AreAtPeace(war, attackerId, defenderId) || StateOf(war, defenderId).HitFor > 0 || WeakerFor(war, attackerId) > 0
                || DiplomacyPolicy.IsBaseJobOpen(war, attackerId, defenderId))
                return false;
            return Residents(profile, attackerId, out _).Count(p => p.WoundedFor == 0) >= DiplomacyPolicy.StormMen;
        }

        /// <summary>From 0 to 1: how likely the attacker wins without the player.</summary>
        public static double RaidOdds(CampaignProfile profile, string attackerId, string defenderId)
        {
            return Math.Max(0.2, Math.Min(0.8, RaidWins + 0.5 * (WarPolicy.Power(profile, attackerId) - WarPolicy.Power(profile, defenderId))
                + (Same(attackerId, "wolfman") ? RaidStyle : 0) - (Same(defenderId, "piotrek") ? RaidStyle : 0)));
        }

        /// <summary>One faction attacks the base of another while the player is elsewhere. It falls, or the attackers are beaten off.</summary>
        public static List<string> RaidBase(CampaignProfile profile, ContentCatalog catalog, string attackerId, string defenderId, Random rng)
        {
            var lines = new List<string>();
            if (profile?.War == null || catalog?.FindBaseOf(defenderId) == null)
                return lines;
            if (rng.NextDouble() >= RaidOdds(profile, attackerId, defenderId))
            {
                var fallen = LoseMen(profile, attackerId, rng.Next(3, 7), rng);
                var lost = LoseMen(profile, defenderId, rng.Next(1, 4), rng);
                lines.Add(catalog.FindBaseOf(defenderId).DisplayName + " HELD: " + WarPolicy.NameOf(attackerId) + " -" + fallen + ", " + WarPolicy.NameOf(defenderId) + " -" + lost);
                lines.Add(Beat(profile.War, attackerId, BeatenRaids));
                HoldAgainst(profile.War, defenderId, attackerId);
                return lines;
            }

            lines.Add(Overrun(profile, defenderId, attackerId, catalog, rng));
            var state = Own(profile.War, defenderId);
            state.ArmoryEmptyFor = Math.Max(state.ArmoryEmptyFor, HitRaids);
            var men = Residents(profile, defenderId, out var chief);
            // Whoever has met the player is not lost behind his back.
            if (chief == null || chief.Grateful || chief.GrudgeFor > 0 || men.Count <= MinMenLeft || rng.NextDouble() >= ChiefFalls)
                return lines;
            profile.Population.People.Remove(chief);
            state.ChiefGoneFor = ChiefRaids;
            lines.Add(WarPolicy.NameOf(defenderId) + " CHIEF KILLED: WEAKER FOR " + ChiefRaids + " RAIDS");
            return lines;
        }

        /// <summary>The areas that a beaten attacker was after are firmer now.</summary>
        private static void HoldAgainst(WarState war, string factionId, string enemyId)
        {
            foreach (var area in war.Areas.Where(a => Same(a.Holder, factionId) && Same(a.Rival, enemyId)))
            {
                area.Hold = Math.Min(WarPolicy.MaxHold, area.Hold + HoldGainedByDefence);
                area.Rival = string.Empty;
            }
        }

        /// <summary>The state of a base, to be changed.</summary>
        private static WarBase Own(WarState war, string factionId)
        {
            var state = war.Bases.Find(b => Same(b.FactionId, factionId));
            if (state == null)
                war.Bases.Add(state = new WarBase { FactionId = FactionStandingPolicy.Find(factionId)?.FactionId ?? factionId });
            return state;
        }

        /// <summary>Its attack was beaten off. Returns the line for the report.</summary>
        public static string Beat(WarState war, string factionId, int raids)
        {
            var state = Own(war, factionId);
            state.BeatenFor = Math.Max(state.BeatenFor, raids);
            return WarPolicy.NameOf(factionId) + " BEATEN: WEAKER FOR " + state.BeatenFor + " RAIDS";
        }

        /// <summary>Costs a faction hold in its home sector, but never enough to lose an area by itself.</summary>
        /// <param name="enemy">Who is after those areas from now on, or null.</param>
        private static void Weaken(CampaignProfile profile, string factionId, int lost, string enemy, ContentCatalog catalog)
        {
            var home = FactionStandingPolicy.Find(factionId)?.HomeSectorId;
            foreach (var area in profile.War.Areas.Where(a => lost > 0 && Same(a.Holder, factionId) && Same(a.SectorId, home)))
            {
                var isBase = WarPolicy.ConfigOf(catalog, area)?.IsBase == true;
                area.Hold = Math.Min(area.Hold, Math.Max(isBase ? WarPolicy.BaseHold : 5, area.Hold - lost));
                if (enemy != null && !isBase && !DiplomacyPolicy.AreAtPeace(profile.War, factionId, enemy))
                    area.Rival = enemy;
            }
        }

        private static void MarkHit(CampaignProfile profile, WarBase state)
        {
            state.HitFor = HitRaids;
            state.HitSeed = PeopleRoster.Hash(state.FactionId + "|" + profile.ConditionEpoch);
        }

        /// <summary>
        /// What an attack left behind: the numbers of the openings whose doors are gone, and stains, by the gates and in those
        /// doorways. With every raid less of the same.
        /// </summary>
        public static List<BaseScar> Scars(CompoundConfig plan, WarBase state, out List<int> brokenDoors)
        {
            brokenDoors = new List<int>();
            var scars = new List<BaseScar>();
            if (plan == null || state == null || state.HitFor <= 0)
                return scars;
            var rng = new Random(state.HitSeed);
            var openings = plan.ToGrid().Openings.ToList();
            var armory = plan.ArmoryDoor();
            brokenDoors = Enumerable.Range(0, openings.Count).Where(i => i != armory && openings[i].Kind != HideoutPlanOpening.KindWindow).OrderBy(_ => rng.Next()).Take(DoorsBroken).ToList();
            var gates = plan.Posts.Where(p => p.Kind == CompoundPost.Gate).ToList();
            for (var i = 0; i < ScarsLeft; i++)
            {
                float x, z;
                var spread = 60;
                if (i % 3 == 2 || gates.Count == 0)
                {
                    if (brokenDoors.Count == 0)
                        break;
                    HideoutPlanGeometry.Pivot(openings[brokenDoors[i / 3 % brokenDoors.Count]], out x, out z, out _);
                }
                else
                {
                    var gate = gates[rng.Next(gates.Count)];
                    x = gate.X;
                    z = gate.Z;
                    spread = 170;
                }
                scars.Add(new BaseScar { X = x + rng.Next(-spread, spread + 1), Z = z + rng.Next(-spread, spread + 1), Yaw = rng.Next(360), Look = rng.Next(100),
                    Kind = rng.Next(3) == 0 ? "soot" : HideoutMessPolicy.Blood });
            }
            var left = Math.Min(HitRaids, state.HitFor);
            brokenDoors = brokenDoors.Take((DoorsBroken * left + HitRaids - 1) / HitRaids).ToList();
            return scars.Take((ScarsLeft * left + HitRaids - 1) / HitRaids).ToList();
        }

        /// <summary>Somebody but the chief dies out of the player's sight. It hurts, but it never finishes a faction.</summary>
        public static int LoseMen(CampaignProfile profile, string factionId, int count, Random rng)
        {
            var men = Residents(profile, factionId, out var chief);
            men.Remove(chief);
            count = Math.Max(0, Math.Min(count, men.Count - MinMenLeft));
            for (var i = 0; i < count; i++)
            {
                var man = men[rng.Next(men.Count)];
                men.Remove(man);
                profile.Population.People.Remove(man);
            }
            return count;
        }

        /// <summary>The men who may attack the hideout: fit, not the chief, and nobody whom the player has helped.</summary>
        public static List<Person> SiegeCrew(CampaignProfile profile, string factionId)
        {
            var men = Residents(profile, factionId, out var chief);
            return men.Where(p => p != chief && p.WoundedFor == 0 && !p.Grateful).ToList();
        }

        private const int MinSiegeCrew = 4;

        /// <summary>Whether a faction has the men for an attack on the hideout.</summary>
        public static bool CanSiege(CampaignProfile profile, string factionId)
        {
            return profile?.Population == null || SiegeCrew(profile, factionId).Count >= MinSiegeCrew;
        }

        /// <summary>How many of its fit men a faction sends against the hideout at most: a quarter stays at home.</summary>
        public static int SiegeSize(int fitMen)
        {
            return Math.Max(1, (fitMen * 3 + 3) / 4);
        }

        /// <summary>
        /// How many men each wave keeps when only so many can come. The largest wave gives one up first, of equal ones
        /// the earliest. While there are enough, every wave keeps one; the last one always does, for it has the leader.
        /// </summary>
        public static int[] TrimWaves(IEnumerable<int> men, int most)
        {
            var left = men.ToArray();
            for (var over = left.Sum() - Math.Max(1, most); over > 0; over--)
            {
                var from = 0;
                for (var i = 1; i < left.Length; i++)
                {
                    if (left[i] > left[from] && (i < left.Length - 1 || left[i] > 1))
                        from = i;
                }
                left[from]--;
            }
            return left;
        }

        /// <summary>
        /// What became of the men who attacked the hideout. The dead are gone, but a siege never finishes a faction:
        /// with too few left the rest are only wounded. Null when none of them was known.
        /// </summary>
        public static List<string> AfterSiege(CampaignProfile profile, List<PersonFate> fates)
        {
            var crew = new List<KeyValuePair<Person, PersonFate>>();
            foreach (var fate in (fates ?? new List<PersonFate>()).Where(f => f != null && !f.Escort))
            {
                var person = profile?.Population?.People.Find(p => p.Id == fate.PersonId);
                if (person != null && FactionStandingPolicy.IsKnownFaction(person.FactionId))
                    crew.Add(new KeyValuePair<Person, PersonFate>(person, fate));
            }
            if (crew.Count == 0)
                return null;
            var lines = new List<string>();
            foreach (var side in crew.GroupBy(c => c.Key.FactionId))
            {
                var spare = Math.Max(0, PeopleRoster.CountMen(profile, side.Key) - MinMenLeft);
                int dead = 0, hurt = 0;
                foreach (var one in side)
                {
                    if (one.Value.Dead && dead < spare)
                    {
                        dead++;
                        profile.Population.People.Remove(one.Key);
                    }
                    else if (one.Value.Dead || one.Value.Wounded)
                    {
                        hurt++;
                        one.Key.WoundedFor = PeopleRoster.WoundedRaids;
                        PeopleRoster.Wrong(one.Key);
                    }
                }
                lines.Add(WarPolicy.NameOf(side.Key) + " " + PeopleRoster.CountMen(profile, side.Key) + "/" + PeopleRoster.FactionSize + "  -" + dead + (hurt > 0 ? ", WOUNDED " + hurt : string.Empty));
            }
            return lines;
        }

        /// <summary>Counts what was done to a base, and lets the others recover. Comes before the factions move.</summary>
        public static List<string> AfterRaid(CampaignProfile profile, CapturedRaidFacts facts, bool timePasses, ContentCatalog catalog, Dictionary<string, int> deltas)
        {
            var lines = new List<string>();
            var war = profile?.War;
            if (war == null || catalog == null)
                return lines;
            if (timePasses)
            {
                foreach (var state in war.Bases)
                {
                    state.HitFor = Math.Max(0, state.HitFor - 1);
                    state.ChiefGoneFor = Math.Max(0, state.ChiefGoneFor - 1);
                    state.ArmoryEmptyFor = Math.Max(0, state.ArmoryEmptyFor - 1);
                    state.BeatenFor = Math.Max(0, state.BeatenFor - 1);
                }
                war.Bases.RemoveAll(IsWell);
            }

            var raid = catalog.FindRaid(facts?.SectorId);
            var faction = raid != null && raid.IsBase ? FactionStandingPolicy.Find(raid.HomeFactionId) : null;
            if (faction != null && facts.BaseArmoryIssued && !facts.BaseArmoryOpened)
            {
                Own(war, faction.FactionId).ArmoryEmptyFor = ArmoryRaids;
                lines.Add(faction.ShortName + " ARMORY EMPTY: " + ArmoryRaids + " RAIDS");
            }
            if (faction == null || IsVisit(raid, facts))
                return lines;

            var kills = facts.FactionKills != null && facts.FactionKills.TryGetValue(faction.FactionId, out var n) ? n : 0;
            var hit = Own(war, faction.FactionId);
            var lost = 0;
            if (kills > 0 || facts.BaseChiefKilled || facts.BaseArmoryOpened || facts.BaseLost)
                MarkHit(profile, hit);
            if (facts.BaseLost)
            {
                Weaken(profile, faction.FactionId, HoldLostWithBase, faction.RivalFactionId, catalog);
                lines.Add(raid.DisplayName + " LOST: " + faction.ShortName + " WEAKER FOR " + HitRaids + " RAIDS");
                // Whoever took it does not leave the weapons behind.
                if (!facts.BaseArmoryOpened)
                {
                    hit.ArmoryEmptyFor = Math.Max(hit.ArmoryEmptyFor, HitRaids);
                    lines.Add(faction.ShortName + " ARMORY EMPTY: " + hit.ArmoryEmptyFor + " RAIDS");
                }
            }
            if (facts.BaseDefended)
            {
                lines.Add(Beat(war, faction.RivalFactionId, facts.AssaultLeaderKilled ? BeatenLeaderRaids : BeatenRaids));
                HoldAgainst(war, faction.FactionId, faction.RivalFactionId);
            }
            if (facts.BaseChiefKilled)
            {
                hit.ChiefGoneFor = ChiefRaids;
                lost += HoldLostWithChief;
                Adjust(ChiefPenalty);
                lines.Add(faction.ShortName + " CHIEF KILLED: WEAKER FOR " + ChiefRaids + " RAIDS");
            }
            if (facts.BaseArmoryOpened)
            {
                hit.ArmoryEmptyFor = ArmoryRaids;
                lost += HoldLostWithArmory;
                lines.Add(faction.ShortName + " ARMORY EMPTY: " + ArmoryRaids + " RAIDS");
            }
            if (facts.BaseTheft)
            {
                Adjust(TheftPenalty);
                lines.Add("THEFT: " + faction.ShortName);
            }
            if (IsWell(hit))
                war.Bases.Remove(hit);

            Weaken(profile, faction.FactionId, lost, null, catalog);
            return lines;

            void Adjust(int amount)
            {
                var applied = FactionStandingPolicy.Adjust(profile, faction.FactionId, amount);
                if (applied == 0)
                    return;
                deltas.TryGetValue(faction.FactionId, out var before);
                deltas[faction.FactionId] = before + applied;
            }
        }

        private static bool IsWell(WarBase state)
        {
            return state.HitFor == 0 && state.ChiefGoneFor == 0 && state.ArmoryEmptyFor == 0 && state.BeatenFor == 0;
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>A stain from the middle of the compound, of one of the kinds of dirt.</summary>
    public sealed class BaseScar
    {
        public string Kind { get; set; } = string.Empty;
        public float X { get; set; }
        public float Z { get; set; }
        public int Yaw { get; set; }
        public int Look { get; set; }
    }
}
