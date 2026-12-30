using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// The factions' fight over the areas of the sectors. A raid's dead weaken whoever holds the area they fell in, and
    /// after each raid the factions and the mutants make a move of their own. A faction never loses its base.
    /// </summary>
    public static class WarPolicy
    {
        public const string Mutants = "mutants";
        public const int MaxHold = 100;
        /// <summary>A base is never weaker than this.</summary>
        public const int BaseHold = 40;
        /// <summary>With a rival and below this, both sides are there.</summary>
        public const int ContestedBelow = 50;
        /// <summary>From here on the holder has an outpost in the area.</summary>
        public const int OutpostFrom = 68;
        /// <summary>What the holder loses with it.</summary>
        public const int HoldLostWithOutpost = 20;
        /// <summary>What a friend pays at an outpost. Its men go where the holder needs them in that sector, see <see cref="PushTargets"/>.</summary>
        public const int ReinforceCost = 100;
        /// <summary>With so many areas paid men take no more, or money would win the war.</summary>
        public const int MostAreasByPush = 10;
        /// <summary>For ground of their own. Attacks on it then do half the damage once.</summary>
        public const int HoldGainedReinforced = 25;
        public const int StandingPerReinforcedRaid = 1;
        /// <summary>From here on the last attacker has given up.</summary>
        public const int FirmHold = 70;
        /// <summary>What a new holder starts with.</summary>
        public const int TakenHold = 35;
        public const int MaxTakenPerRaid = 2;
        /// <summary>Off-screen fights leave a faction this many men.</summary>
        public const int MinMenInField = 10;

        /// <summary>A faction with no more ground than this strikes back.</summary>
        public const int CorneredAreas = 2;
        private const double CounterForce = 1.8;

        // Every faction has a way of its own to wage war. All of it only counts in the fights between raids.
        /// <summary>COURIERS: what a quiet area gains in a raid. The others gain HoldGain.</summary>
        public const int CourierHoldGain = 4;
        public const int HoldGain = 2;
        /// <summary>SALVAGERS: dug in.</summary>
        public const double SalvagerDamageTaken = 0.8;
        /// <summary>THE PACK: strikes hard.</summary>
        public const double PackDamage = 1.5;
        /// <summary>SWAMPFOLK: mutants mostly let them be.</summary>
        public const double SwampMutantShare = 0.5;

        /// <summary>Ground that nobody attacks gets no firmer than this by itself: at home, and elsewhere. A base has no limit.</summary>
        public const int QuietHoldAtHome = 90;
        public const int QuietHoldAbroad = 75;
        /// <summary>A fight that goes on for longer is decided: from then on every raid adds this much to each attack.</summary>
        public const int LongFight = 6;
        private const double LongFightForce = 0.15;
        private const double MostLongFightForce = 1.5;
        /// <summary>Chance that a faction goes for the base of an enemy after a raid.</summary>
        public const double BaseRaidChance = 0.07;
        /// <summary>Chance that a faction starts an offensive after a raid without one, and how long it goes on.</summary>
        public const double OffensiveChance = 0.2;
        public const int OffensiveRaids = 5;
        /// <summary>Nobody starts one who is not strong, and whoever is much weakened gives it up.</summary>
        private const double OffensiveStartPower = 0.75;
        private const double OffensivePower = 0.5;
        /// <summary>Whoever holds this much has enough to do with keeping it.</summary>
        private const int OffensiveUpTo = 7;

        /// <summary>An enemy that is not its rival, but fights it over some area, is a target this much less often.</summary>
        private const double OtherEnemyShare = 0.25;

        private const int LossPerDead = 9;
        private const int MaxLossPerRaid = 36;
        private const int GainPerRivalDead = 6;
        private const int MaxGainPerRaid = 18;
        /// <summary>At most. Every other raid it is one less.</summary>
        private const int MutantMoves = 2;
        private const double CasualtyChance = 0.3;
        /// <summary>From this loss of hold on, an attack leaves traces.</summary>
        public const int FoughtFrom = 10;
        private const int MaxFlippedPatrols = 2;
        /// <summary>Chance that men stand where two sides fight. More than anywhere else.</summary>
        private const float FrontPresence = 0.8f;

        // ---- State ----

        /// <summary>The areas as they are, or as they start in a campaign without a war. Never null, never saved by itself.</summary>
        public static WarState StateOf(CampaignProfile profile, ContentCatalog catalog)
        {
            var state = profile?.War?.Clone() ?? new WarState();
            var known = Raids(catalog).SelectMany(r => (r.Territory ?? new List<RaidAreaConfig>()).Where(a => a != null)
                .Select(a => new { Raid = r, Area = a })).ToList();
            // Areas that the game's files no longer know, or know only now.
            state.Areas = known.Select(k => Repair(state.Areas.Find(a => Is(a, k.Raid.SectorId, k.Area.LandmarkId)), k.Raid, k.Area)).ToList();
            return state;
        }

        public static void EnsureInitialized(CampaignProfile profile, ContentCatalog catalog)
        {
            if (profile != null && catalog != null)
                profile.War = StateOf(profile, catalog);
        }

        private static WarArea Repair(WarArea area, RaidDefinition raid, RaidAreaConfig config)
        {
            if (area == null)
                area = new WarArea { Holder = config.Holder ?? string.Empty, Hold = config.Hold };
            area.SectorId = raid.SectorId;
            area.LandmarkId = config.LandmarkId;
            if (!IsSide(area.Holder))
                area.Holder = string.Empty;
            if (config.IsBase)
                area.Holder = config.Holder;
            if (!IsSide(area.Rival) || Same(area.Rival, area.Holder))
                area.Rival = string.Empty;
            area.Hold = area.Holder.Length == 0 ? 0 : Math.Max(config.IsBase ? BaseHold : 1, Math.Min(MaxHold, area.Hold));
            return area;
        }

        public static bool IsSide(string side)
        {
            return Same(side, Mutants) || FactionStandingPolicy.IsKnownFaction(side);
        }

        public static bool IsContested(string holder, int hold, string rival)
        {
            return !string.IsNullOrEmpty(holder) && !string.IsNullOrEmpty(rival) && hold < ContestedBelow;
        }

        public static string NameOf(string side)
        {
            return Same(side, Mutants) ? "MUTANTS" : FactionStandingPolicy.Find(side)?.ShortName ?? "NOBODY";
        }

        /// <summary>"landmark|side", as raids count their dead.</summary>
        public static string LossKey(string landmarkId, string side)
        {
            return landmarkId + "|" + side;
        }

        // ---- In a raid ----

        /// <summary>
        /// Puts the war into a raid that is about to start: who defends which landmark, who patrols and where. The raid
        /// has to be a copy of the catalog's.
        /// </summary>
        public static void ApplyToRaid(RaidDefinition raid, WarState war, int worldSeed)
        {
            if (raid?.Territory == null || raid.Territory.Count == 0 || raid.IsBase)
                return;
            var defaults = raid.Territory.Count(a => Same(a.Holder, Mutants));
            foreach (var area in raid.Territory)
            {
                var now = war?.Areas?.Find(a => Is(a, raid.SectorId, area.LandmarkId));
                if (now == null)
                    continue;
                area.Holder = now.Holder;
                area.Hold = now.Hold;
                area.Rival = now.Rival;
                area.TakenFrom = now.TakenFrom ?? string.Empty;
                area.Burned = now.Burned ?? string.Empty;
                area.Fought = now.Fought;
                area.Fallen = now.Clone().Fallen;
            }

            raid.PoiDefenders = Defenders(raid);
            raid.DaytimePatrols = Patrols(raid, raid.Territory.Count(a => Same(a.Holder, Mutants)) - defaults, new Random(worldSeed ^ 0x57415221));
        }

        /// <summary>For the areas of a running raid. The base has more than that.</summary>
        public static bool HasOutpost(RaidAreaConfig area)
        {
            return area != null && !area.IsBase && area.Hold >= OutpostFrom && FactionStandingPolicy.IsKnownFaction(area.Holder) && !LeavesRuin(area);
        }

        /// <summary>A faction was there until just now.</summary>
        public static bool LeavesRuin(RaidAreaConfig area)
        {
            return RuinOf(area).Length > 0;
        }

        /// <summary>Whose outpost lies in ruins there, or empty.</summary>
        public static string RuinOf(RaidAreaConfig area)
        {
            if (area == null || area.IsBase)
                return string.Empty;
            return FactionStandingPolicy.IsKnownFaction(area.Burned) ? area.Burned
                : FactionStandingPolicy.IsKnownFaction(area.TakenFrom) && !Same(area.TakenFrom, area.Holder) ? area.TakenFrom : string.Empty;
        }

        /// <summary>Whether the next raid finds one there, of whoever holds the area now.</summary>
        public static bool HasOutpost(ContentCatalog catalog, WarArea area)
        {
            return area != null && HasOutpost(new RaidAreaConfig { Holder = area.Holder, Hold = area.Hold, TakenFrom = area.TakenFrom, Burned = area.Burned,
                IsBase = ConfigOf(catalog, area)?.IsBase == true });
        }

        /// <summary>
        /// Where men paid for at an outpost go, the first payment to the first of them: own ground that is not firm,
        /// the weakest first, then ground of others that is easiest to take. Empty where there is nothing to do.
        /// </summary>
        public static List<WarArea> PushTargets(CampaignProfile profile, ContentCatalog catalog, string sectorId, string factionId)
        {
            var here = (profile?.War?.Areas ?? new List<WarArea>()).FindAll(a => Same(a.SectorId, sectorId) && ConfigOf(catalog, a)?.IsBase != true);
            var full = profile != null && here.Count > 0 && profile.War.Areas.Count(a => Same(a.Holder, factionId)) >= MostAreasByPush;
            return here.Where(a => Same(a.Holder, factionId) && a.Hold < OutpostFrom).OrderBy(a => a.Hold)
                .Concat(here.Where(a => !full && DiplomacyPolicy.CanAttack(profile, catalog, a, factionId)).OrderBy(a => a.Hold)).ToList();
        }

        /// <summary>Where the next payment goes, after so many in this raid. The outpost itself when nothing else is left.</summary>
        public static WarArea PushTarget(CampaignProfile profile, ContentCatalog catalog, string sectorId, string landmarkId, string factionId, int paidBefore)
        {
            var targets = PushTargets(profile, catalog, sectorId, factionId);
            return paidBefore < targets.Count ? targets[paidBefore] : profile?.War?.Areas.Find(a => Is(a, sectorId, landmarkId));
        }

        public static int CountReinforced(CapturedRaidFacts facts, string factionId)
        {
            return facts?.ReinforcedOutposts?.Count(k => k.EndsWith("|" + factionId, StringComparison.OrdinalIgnoreCase)) ?? 0;
        }

        /// <summary>Paid by the player: his men strengthen own ground, or attack like men sent over the radio.</summary>
        private static void Push(Turn turn, CapturedRaidFacts facts, bool timePasses)
        {
            var paid = turn.Profile.War.Areas.Where(a => Same(a.SectorId, facts?.SectorId) && a.Holder.Length > 0 && IsReinforced(facts, a.LandmarkId, a.Holder)).ToList();
            var ways = new List<KeyValuePair<string, WarArea>>();
            // All chosen before anything moves: that is what the player was promised.
            foreach (var post in paid)
                ways.Add(new KeyValuePair<string, WarArea>(post.Holder, PushTarget(turn.Profile, turn.Catalog, post.SectorId, post.LandmarkId, post.Holder, ways.Count(w => Same(w.Key, post.Holder)))));
            foreach (var way in ways)
            {
                var area = way.Value;
                if (Same(area.Holder, way.Key))
                {
                    turn.Reinforced.Add(area);
                    area.Hold = Math.Min(MaxHold, area.Hold + HoldGainedReinforced);
                    turn.Lines.Add(AreaName(turn.Catalog, area) + ": " + NameOf(way.Key) + " REINFORCED");
                }
                else if (timePasses)
                {
                    turn.Lines.Add(AreaName(turn.Catalog, area) + ": " + NameOf(way.Key) + " ATTACKED");
                    CarryOut(turn, new WarOrder { FactionId = way.Key, SectorId = area.SectorId, LandmarkId = area.LandmarkId });
                }
            }
        }

        public static bool IsReinforced(CapturedRaidFacts facts, string landmarkId, string holder)
        {
            return facts?.ReinforcedOutposts != null && facts.ReinforcedOutposts.Contains(LossKey(landmarkId, holder), StringComparer.OrdinalIgnoreCase)
                && !IsBurned(facts, landmarkId, holder);
        }

        public static bool IsBurned(CapturedRaidFacts facts, string landmarkId, string holder)
        {
            return facts?.BurnedOutposts != null && facts.BurnedOutposts.Contains(LossKey(landmarkId, holder), StringComparer.OrdinalIgnoreCase);
        }

        private static List<PoiDefenderGroupConfig> Defenders(RaidDefinition raid)
        {
            var configured = (raid.PoiDefenders ?? new List<PoiDefenderGroupConfig>()).Where(d => d != null).ToList();
            var result = configured.Where(d => !raid.Territory.Any(a => Same(a.LandmarkId, d.LandmarkId))).ToList();
            foreach (var area in raid.Territory)
            {
                var isContested = IsContested(area.Holder, area.Hold, area.Rival);
                var sides = isContested ? new[] { area.Holder, area.Rival } : new[] { area.Holder };
                foreach (var side in sides)
                {
                    var human = FactionStandingPolicy.IsKnownFaction(side);
                    if (!human && !Same(side, Mutants))
                        continue;
                    var role = human ? LandmarkEncounterPolicy.ScavRole : "mutant";
                    // Whoever the config names for this very place, or else whoever is usual in the sector.
                    var model = configured.Find(d => Same(d.Role, role) && Same(d.LandmarkId, area.LandmarkId)) ?? configured.Find(d => Same(d.Role, role));
                    if (model == null)
                        continue;
                    var group = model.Clone();
                    group.GroupId = "area_" + area.LandmarkId + "_" + side.ToLowerInvariant();
                    group.LandmarkId = area.LandmarkId;
                    group.FactionId = human ? FactionStandingPolicy.Find(side).FactionId : string.Empty;
                    group.IsFront = isContested;
                    group.PresenceChance = isContested ? FrontPresence : 0.35f + 0.3f * area.Hold / MaxHold;
                    if (area.Hold < ContestedBelow)
                        group.MaxCount = Math.Max(group.MinCount, group.MaxCount - 1);
                    result.Add(group);
                }
            }
            return result;
        }

        /// <summary>One entry for each patrol of the raid, with its side and the area it walks in.</summary>
        private static List<DaytimePatrolGroupConfig> Patrols(RaidDefinition raid, int moreMutants, Random rng)
        {
            var configs = (raid.DaytimePatrols ?? new List<DaytimePatrolGroupConfig>()).Where(p => p != null && p.MaxCount > 0 && p.Prefabs?.Count > 0).ToList();
            if (configs.Count == 0 || raid.MaxDaytimePatrolGroups <= 0)
                return configs;
            var slots = Enumerable.Range(0, raid.MaxDaytimePatrolGroups).Select(i => configs[i % configs.Count].Clone()).ToList();
            var men = configs.Where(IsHuman).ToList();
            var beasts = configs.Where(c => !IsHuman(c)).ToList();
            var from = moreMutants > 0 ? men : beasts;
            var to = moreMutants > 0 ? beasts : men;
            for (var n = Math.Min(MaxFlippedPatrols, Math.Abs(moreMutants)); n > 0 && to.Count > 0; n--)
            {
                // The first patrol of either kind stays.
                var i = slots.FindLastIndex(s => IsHuman(s) == (moreMutants > 0));
                if (i < 0 || slots.Count(s => IsHuman(s) == (moreMutants > 0)) < 2)
                    break;
                slots[i] = to[rng.Next(to.Count)].Clone();
            }

            var home = FactionStandingPolicy.Find(raid.HomeFactionId)?.FactionId ?? string.Empty;
            var contested = raid.Territory.Where(a => IsContested(a.Holder, a.Hold, a.Rival)).OrderBy(_ => rng.Next()).ToList();
            var isFirst = true;
            foreach (var slot in slots.Where(IsHuman))
            {
                // The home faction always has someone out. After it come the attackers, each at the area it wants.
                var attacked = isFirst ? null : contested.Find(a => FactionStandingPolicy.IsKnownFaction(a.Rival));
                if (attacked != null)
                {
                    contested.Remove(attacked);
                    slot.FactionId = attacked.Rival;
                    slot.AreaId = attacked.LandmarkId;
                    continue;
                }
                var area = Draw(raid.Territory.Where(a => isFirst && home.Length > 0 ? Same(a.Holder, home) : FactionStandingPolicy.IsKnownFaction(a.Holder)).ToList(), rng);
                slot.FactionId = area?.Holder ?? home;
                slot.AreaId = area?.LandmarkId ?? string.Empty;
                isFirst = false;
            }
            foreach (var slot in slots.Where(s => !IsHuman(s)))
                slot.AreaId = Draw(raid.Territory.Where(a => Same(a.Holder, Mutants) || Same(a.Rival, Mutants)).ToList(), rng)?.LandmarkId ?? string.Empty;
            return slots;

            bool IsHuman(DaytimePatrolGroupConfig config) => LandmarkEncounterPolicy.IsHumanRole(config.Role);
        }

        private static RaidAreaConfig Draw(List<RaidAreaConfig> areas, Random rng)
        {
            var roll = rng.Next(Math.Max(1, areas.Sum(a => Math.Max(1, a.Hold))));
            return areas.Find(a => (roll -= Math.Max(1, a.Hold)) < 0);
        }

        /// <summary>How a faction wages war, in short.</summary>
        public static string StyleOf(string factionId)
        {
            switch ((factionId ?? string.Empty).ToLowerInvariant())
            {
                case "trader": return "HOLD GAIN x" + CourierHoldGain / HoldGain;
                case "piotrek": return "DAMAGE TAKEN \u2212" + Math.Round(100 - SalvagerDamageTaken * 100) + "%";
                case "wolfman": return "ATTACK +" + Math.Round(PackDamage * 100 - 100) + "%";
                case "the_three": return "MUTANTS \u2212" + Math.Round(100 - SwampMutantShare * 100) + "%";
                default: return string.Empty;
            }
        }

        /// <summary>What an attack between raids does, with the ways of both sides.</summary>
        public static int Damage(string attacker, string holder, double plain)
        {
            return (int)(plain * (Same(attacker, "wolfman") ? PackDamage : 1.0) * (Same(holder, "piotrek") ? SalvagerDamageTaken : 1.0)
                * (Same(attacker, Mutants) && Same(holder, "the_three") ? SwampMutantShare : 1.0));
        }

        // ---- After a raid ----

        /// <summary>Returns one line for each area that changed hands or is newly fought over.</summary>
        /// <param name="timePasses">False after an abandoned raid: its dead count, but nobody moves.</param>
        public static List<string> AfterRaid(CampaignProfile profile, CapturedRaidFacts facts, string runId, bool timePasses, ContentCatalog catalog)
        {
            var lines = new List<string>();
            if (profile == null || catalog?.Raids?.Raids == null)
                return lines;
            EnsureInitialized(profile, catalog);
            if (profile.War.Areas.Count == 0)
                return lines;
            var turn = new Turn { Lines = lines, Profile = profile, Catalog = catalog, Rng = new Random(HideoutFortificationCatalog.ComputeFnv1a((runId ?? string.Empty) + "/war")) };
            foreach (var area in profile.War.Areas)
            {
                turn.Before[area] = new KeyValuePair<string, int>(area.Holder, area.Hold);
                turn.WasContested[area] = IsContested(area.Holder, area.Hold, area.Rival);
                area.Delta = 0;
                area.Taken = false;
                area.TakenFrom = string.Empty;
                area.Burned = string.Empty;
                area.Fought = false;
                area.Fallen = new List<FallenMan>();
            }

            Push(turn, facts, timePasses);
            CountDead(turn, facts);
            foreach (var area in profile.War.Areas.Where(a => Same(a.SectorId, facts?.SectorId) && a.Holder.Length > 0 && IsBurned(facts, a.LandmarkId, turn.Before[a].Key)).ToList())
            {
                area.Burned = turn.Before[area].Key;
                lines.Add(AreaName(catalog, area) + ": " + NameOf(area.Burned) + " OUTPOST BURNED");
                if (!Same(area.Holder, area.Burned))
                    continue;
                var heir = area.Rival.Length > 0 ? area.Rival : Heir(turn, area);
                if (string.IsNullOrEmpty(heir))
                    area.Hold = Math.Max(1, area.Hold - HoldLostWithOutpost);
                else
                    Attack(turn, area, heir, HoldLostWithOutpost);
            }
            if (timePasses)
            {
                foreach (var order in profile.War.Orders.ToList())
                    CarryOut(turn, order);
                profile.War.Orders.Clear();
                foreach (var faction in FactionStandingPolicy.All.OrderBy(_ => turn.Rng.Next()).ToList())
                    MoveFaction(turn, faction);
                for (var i = turn.Rng.Next(2) == 0 ? 0 : 1; i < MutantMoves; i++)
                    MoveMutants(turn);
                PressOn(turn);
                foreach (var area in profile.War.Areas.Where(a => a.Holder.Length > 0 && !turn.Attacked.Contains(a)))
                    area.Hold = Math.Max(area.Hold, Math.Min(QuietHold(area, catalog), area.Hold + (Same(area.Holder, Mutants) ? 4 : BasePolicy.StateOf(profile.War, area.Holder).HitFor > 0 ? 0 : Same(area.Holder, "trader") ? CourierHoldGain : HoldGain)));
                RaidBase(turn);
            }

            foreach (var area in profile.War.Areas)
            {
                if (area.Hold >= FirmHold)
                    area.Rival = string.Empty;
                var before = turn.Before[area];
                area.Taken = !Same(before.Key, area.Holder);
                area.Delta = area.Taken ? 0 : area.Hold - before.Value;
                area.TakenFrom = area.Taken ? before.Key : string.Empty;
                area.ContestedFor = !area.Taken && IsContested(area.Holder, area.Hold, area.Rival) ? area.ContestedFor + (timePasses ? 1 : 0) : 0;
                area.Fought = area.TakenFrom.Length > 0 || area.Delta <= -FoughtFrom || area.Fallen.Count > 0;
                var name = (turn.Counter.Contains(area) ? "COUNTERATTACK, " : string.Empty) + AreaName(catalog, area);
                if (area.Taken)
                    lines.Add(name + ": " + NameOf(before.Key) + " \u2192 " + NameOf(area.Holder));
                else if (!turn.WasContested[area] && IsContested(area.Holder, area.Hold, area.Rival))
                    lines.Add(name + ": " + NameOf(area.Holder) + " VS " + NameOf(area.Rival));
            }
            foreach (var faction in FactionStandingPolicy.All)
            {
                if (turn.Fallen.TryGetValue(faction.FactionId, out var dead))
                    lines.Add(faction.ShortName + " MEN " + turn.Profile.Population.People.Count(p => string.Equals(p.FactionId, faction.FactionId, StringComparison.OrdinalIgnoreCase)) + "/" + PeopleRoster.FactionSize + "  -" + dead);
            }
            return lines;
        }

        private static int QuietHold(WarArea area, ContentCatalog catalog)
        {
            return ConfigOf(catalog, area)?.IsBase == true ? MaxHold
                : Same(FactionStandingPolicy.Find(area.Holder)?.HomeSectorId, area.SectorId) ? QuietHoldAtHome : QuietHoldAbroad;
        }

        /// <summary>How much harder an attack hits where the same two have fought for long.</summary>
        public static double LongFightFactor(int contestedFor)
        {
            return 1.0 + Math.Min(MostLongFightForce, Math.Max(0, contestedFor - LongFight) * LongFightForce);
        }

        /// <summary>At most one faction in a raid sends its men against the base of an enemy.</summary>
        private static void RaidBase(Turn turn)
        {
            // On the offensive all its men are out already.
            foreach (var faction in FactionStandingPolicy.All.Where(f => !Same(f.FactionId, OffensiveOf(turn.Profile.War)?.FactionId)).OrderBy(_ => turn.Rng.Next()).ToList())
            {
                if (turn.Rng.NextDouble() >= BaseRaidChance * Power(turn.Profile, faction.FactionId))
                    continue;
                var others = FactionStandingPolicy.All.Where(f => !Same(f.FactionId, faction.FactionId) && !Same(f.FactionId, faction.RivalFactionId) && AreFighting(turn.Profile.War, faction.FactionId, f.FactionId)).ToList();
                var enemy = others.Count > 0 && turn.Rng.NextDouble() < OtherEnemyShare ? others[turn.Rng.Next(others.Count)].FactionId : faction.RivalFactionId;
                if (!BasePolicy.CanRaidBase(turn.Profile, turn.Catalog, faction.FactionId, enemy))
                    continue;
                // Whoever would call the player for help does so while there is time.
                if (DiplomacyPolicy.CallForHelp(turn.Profile, turn.Catalog, enemy, faction.FactionId, turn.Rng))
                    turn.Lines.Add("RADIO: " + NameOf(enemy));
                else
                    turn.Lines.AddRange(BasePolicy.RaidBase(turn.Profile, turn.Catalog, faction.FactionId, enemy, turn.Rng));
                return;
            }
        }

        /// <summary>The offensive that goes on now, or null.</summary>
        public static WarOffensive OffensiveOf(WarState war)
        {
            return war?.Offensive != null && war.Offensive.RaidsLeft > 0 && FactionStandingPolicy.IsKnownFaction(war.Offensive.FactionId) ? war.Offensive : null;
        }

        /// <summary>One more attack for the faction on the offensive, always in its sector. Without one, another may begin.</summary>
        private static void PressOn(Turn turn)
        {
            var war = turn.Profile.War;
            var now = OffensiveOf(war);
            if (now == null)
            {
                if (turn.Rng.NextDouble() < OffensiveChance)
                    StartOffensive(turn);
                return;
            }

            // The base of its own can fall under its feet, or it has made peace, or there is nothing left to take.
            var targets = Targets(turn, now.FactionId, now.SectorId);
            if (targets.Count > 0 && CanGoOn(turn.Profile, now.FactionId, OffensivePower))
            {
                // Where it has begun it goes on, then where it is easiest. Empty ground is no use while nothing more can change hands.
                var isFull = turn.Taken >= MaxTakenPerRaid || HasChanged(turn, now.SectorId);
                var target = targets.OrderBy(a => isFull && a.Holder.Length == 0 ? 1 : 0).ThenBy(a => Same(a.Rival, now.FactionId) ? 0 : 1).ThenBy(a => a.Hold).First();
                var defender = target.Holder;
                Attack(turn, target, now.FactionId, Damage(now.FactionId, defender, turn.Rng.Next(18, 34) * (0.4 + 0.6 * Power(turn.Profile, now.FactionId)) * LongFightFactor(target.ContestedFor)));
                Casualty(turn, target, now.FactionId);
                Casualty(turn, target, defender);
                now.RaidsLeft--;
            }
            else
            {
                now.RaidsLeft = 0;
            }

            now.Taken += turn.Profile.War.Areas.Count(a => Same(a.SectorId, now.SectorId) && Same(a.Holder, now.FactionId) && !Same(turn.Before[a].Key, a.Holder));
            if (now.RaidsLeft == 0)
                turn.Lines.Add("OFFENSIVE OVER: " + NameOf(now.FactionId) + ", " + SectorName(turn.Catalog, now.SectorId) + ", " + now.Taken + (now.Taken == 1 ? " AREA TAKEN" : " AREAS TAKEN"));
        }

        private static List<WarArea> Targets(Turn turn, string factionId, string sectorId)
        {
            return turn.Profile.War.Areas.FindAll(a => Same(a.SectorId, sectorId) && DiplomacyPolicy.CanAttack(turn.Profile, turn.Catalog, a, factionId));
        }

        private static bool CanGoOn(CampaignProfile profile, string factionId, double least)
        {
            return BasePolicy.CountAreas(profile.War, factionId) < MostAreasByPush && Power(profile, factionId) >= least;
        }

        private static void StartOffensive(Turn turn)
        {
            var war = turn.Profile.War;
            var able = FactionStandingPolicy.All.Where(f => !Same(f.FactionId, war.Offensive?.FactionId) && CanGoOn(turn.Profile, f.FactionId, OffensiveStartPower)
                && BasePolicy.CountAreas(war, f.FactionId) <= OffensiveUpTo).ToList();
            if (able.Count == 0)
                return;
            var faction = able[turn.Rng.Next(able.Count)];
            // Its own sector while others are in it, else that of its rival or, now and then, any other.
            var sectors = turn.Catalog.Raids.Raids.Where(r => r != null && !r.IsBase && Targets(turn, faction.FactionId, r.SectorId).Count >= 2)
                .Select(r => new KeyValuePair<string, double>(r.SectorId, Same(r.SectorId, faction.HomeSectorId) ? Targets(turn, faction.FactionId, r.SectorId).Count
                    : Same(r.HomeFactionId, faction.RivalFactionId) ? 3.0 : 1.0)).ToList();
            var roll = turn.Rng.NextDouble() * sectors.Sum(s => s.Value);
            foreach (var sector in sectors)
            {
                if ((roll -= sector.Value) >= 0)
                    continue;
                war.Offensive = new WarOffensive { FactionId = faction.FactionId, SectorId = sector.Key, RaidsLeft = OffensiveRaids };
                turn.Lines.Add("OFFENSIVE: " + NameOf(faction.FactionId) + ", " + SectorName(turn.Catalog, sector.Key) + ", " + OffensiveRaids + " RAIDS");
                return;
            }
        }

        public static string SectorName(ContentCatalog catalog, string sectorId)
        {
            return catalog?.FindRaid(sectorId)?.DisplayName ?? sectorId ?? string.Empty;
        }

        private static bool AreFighting(WarState war, string a, string b)
        {
            return war.Areas.Any(o => IsContested(o.Holder, o.Hold, o.Rival) && ((Same(o.Holder, a) && Same(o.Rival, b)) || (Same(o.Holder, b) && Same(o.Rival, a))));
        }

        private sealed class Turn
        {
            public List<string> Lines;
            public CampaignProfile Profile;
            public ContentCatalog Catalog;
            public Random Rng;
            public int Taken;
            public readonly Dictionary<WarArea, KeyValuePair<string, int>> Before = new Dictionary<WarArea, KeyValuePair<string, int>>();
            public readonly Dictionary<WarArea, bool> WasContested = new Dictionary<WarArea, bool>();
            public readonly HashSet<WarArea> Attacked = new HashSet<WarArea>();
            public readonly HashSet<WarArea> Reinforced = new HashSet<WarArea>();
            /// <summary>Where a faction with hardly any ground left has struck back.</summary>
            public readonly HashSet<WarArea> Counter = new HashSet<WarArea>();
            public readonly Dictionary<string, int> Fallen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        private static void CountDead(Turn turn, CapturedRaidFacts facts)
        {
            foreach (var area in turn.Profile.War.Areas.Where(a => Same(a.SectorId, facts?.SectorId)).ToList())
            {
                var lost = Dead(area, area.Holder);
                var gained = Dead(area, area.Rival);
                if (gained > 0)
                    area.Hold = Math.Min(MaxHold, area.Hold + Math.Min(MaxGainPerRaid, gained * GainPerRivalDead));
                if (lost == 0)
                    continue;
                // Without an attacker, whoever is likeliest to make use of it.
                var attacker = area.Rival.Length > 0 ? area.Rival : Heir(turn, area);
                Attack(turn, area, attacker, Math.Min(MaxLossPerRaid, lost * LossPerDead));
            }

            int Dead(WarArea area, string side) => side.Length > 0 && facts.AreaLosses != null && facts.AreaLosses.TryGetValue(LossKey(area.LandmarkId, side), out var n) ? n : 0;
        }

        /// <summary>Mutant ground goes to the sector's own faction, a faction's to its rival or to the mutants.</summary>
        private static string Heir(Turn turn, WarArea area)
        {
            var home = turn.Catalog.FindRaid(area.SectorId)?.HomeFactionId ?? string.Empty;
            if (Same(area.Holder, Mutants))
                return home;
            if (!Same(area.Holder, home) && turn.Rng.Next(2) == 0)
                return home;
            return turn.Rng.Next(2) == 0 ? FactionStandingPolicy.RivalOf(area.Holder) : Mutants;
        }

        /// <summary>Only one area of a sector changes hands in a raid.</summary>
        private static bool HasChanged(Turn turn, string sectorId)
        {
            return turn.Profile.War.Areas.Any(a => Same(a.SectorId, sectorId) && !Same(turn.Before[a].Key, a.Holder));
        }

        private static void Attack(Turn turn, WarArea area, string attacker, int damage)
        {
            if (string.IsNullOrEmpty(attacker) || Same(attacker, area.Holder))
                return;
            // At peace: whatever they lost there, mutants make use of it instead.
            if (DiplomacyPolicy.AreAtPeace(turn.Profile.War, attacker, area.Holder))
                attacker = Mutants;
            turn.Attacked.Add(area);
            var isBase = ConfigOf(turn.Catalog, area)?.IsBase == true;
            if (area.Holder.Length > 0)
            {
                if (turn.Reinforced.Contains(area))
                    damage /= 2;
                area.Rival = attacker;
                area.Hold = Math.Max(isBase ? BaseHold : 0, area.Hold - damage);
                if (area.Hold > 0)
                    return;
            }

            if (turn.Taken >= MaxTakenPerRaid || HasChanged(turn, area.SectorId))
            {
                area.Hold = area.Holder.Length > 0 ? 5 : 0;
                return;
            }
            turn.Taken++;
            area.Rival = area.Holder;
            area.Holder = attacker;
            area.Hold = TakenHold;
        }

        /// <summary>An attack the player asked for: harder than one of the faction's own, and always at that area.</summary>
        private static void CarryOut(Turn turn, WarOrder order)
        {
            var area = turn.Profile.War.Areas.Find(a => Is(a, order.SectorId, order.LandmarkId));
            if (area == null || !DiplomacyPolicy.CanAttack(turn.Profile, turn.Catalog, area, order.FactionId))
                return;
            var defender = area.Holder;
            var power = Power(turn.Profile, order.FactionId);
            Attack(turn, area, order.FactionId, Damage(order.FactionId, defender, turn.Rng.Next(28, 46) * (0.4 + 0.6 * power)));
            Casualty(turn, area, order.FactionId);
            Casualty(turn, area, defender);
        }

        private static void MoveFaction(Turn turn, FactionDescriptor faction)
        {
            var power = Power(turn.Profile, faction.FactionId);
            var areas = turn.Profile.War.Areas;
            // With its back to the wall it never sits still, and it hits harder.
            var cornered = areas.Count(a => Same(a.Holder, faction.FactionId)) <= CorneredAreas;
            if (!cornered && turn.Rng.NextDouble() > 0.35 + 0.5 * power)
                return;
            var weakest = areas.Where(a => Same(a.Holder, faction.FactionId) && a.Hold < ContestedBelow).OrderBy(a => a.Hold).FirstOrDefault();
            if (weakest != null && turn.Rng.NextDouble() < (cornered ? 0.3 : 0.6))
            {
                weakest.Hold = Math.Min(MaxHold, weakest.Hold + (int)(8 + 14 * power));
                turn.Attacked.Add(weakest);
                return;
            }

            // The further from home and the more it already has, the less it wants.
            var abroad = areas.Count(a => Same(a.Holder, faction.FactionId) && !Same(a.SectorId, faction.HomeSectorId));
            var target = DrawArea(areas.Where(a => DiplomacyPolicy.CanAttack(turn.Profile, turn.Catalog, a, faction.FactionId)).ToList(), Want, turn.Rng);
            if (target == null)
                return;
            var defender = target.Holder;
            if (cornered)
                turn.Counter.Add(target);
            Attack(turn, target, faction.FactionId, Damage(faction.FactionId, defender, turn.Rng.Next(16, 34) * (0.4 + 0.6 * power) * (cornered ? CounterForce : 1.0) * LongFightFactor(target.ContestedFor)));
            Casualty(turn, target, faction.FactionId);
            Casualty(turn, target, defender);

            double Want(WarArea area)
            {
                var raid = turn.Catalog.FindRaid(area.SectorId);
                var near = Same(area.SectorId, faction.HomeSectorId) ? 4.0
                    : Same(raid?.HomeFactionId, faction.RivalFactionId) ? 1.8 / (1 + abroad) : 0.5 / (1 + abroad);
                var side = Same(area.Holder, faction.RivalFactionId) ? 1.6 : area.Holder.Length == 0 ? 1.4 : 1.0;
                return near * side * (130 - area.Hold) / 100.0 * (Same(area.Rival, faction.FactionId) ? 1.8 : 1.0);
            }
        }

        private static void MoveMutants(Turn turn)
        {
            var areas = turn.Profile.War.Areas.Where(a => !Same(a.Holder, Mutants) && ConfigOf(turn.Catalog, a)?.IsBase != true).ToList();
            var target = DrawArea(areas, a =>
            {
                var held = turn.Profile.War.Areas.Count(o => Same(o.SectorId, a.SectorId) && Same(o.Holder, Mutants));
                return (130 - a.Hold) / 100.0 / (1 + held) * (Same(a.Rival, Mutants) ? 1.8 : 1.0) * (Same(a.Holder, "the_three") ? SwampMutantShare : 1.0);
            }, turn.Rng);
            if (target == null)
                return;
            var defender = target.Holder;
            Attack(turn, target, Mutants, Damage(Mutants, defender, turn.Rng.Next(12, 27) * LongFightFactor(target.ContestedFor)));
            Casualty(turn, target, defender);
        }

        /// <summary>Whoever has just lost the area has always lost a man there too.</summary>
        private static void Casualty(Turn turn, WarArea area, string side)
        {
            if (!FactionStandingPolicy.IsKnownFaction(side) || turn.Profile.Population == null)
                return;
            var isRouted = Same(turn.Before[area].Key, side) && !Same(area.Holder, side);
            if (turn.Rng.NextDouble() >= CasualtyChance && !isRouted)
                return;
            // Whoever has met the player is not lost behind his back.
            var men = FitMen(turn.Profile, side);
            BasePolicy.Residents(turn.Profile, side, out var chief);
            var strangers = men.Where(p => p != chief && !p.Grateful && p.GrudgeFor == 0).ToList();
            if (men.Count <= MinMenInField || strangers.Count == 0)
                return;
            var man = strangers[turn.Rng.Next(strangers.Count)];
            turn.Profile.Population.People.Remove(man);
            area.Fallen.Add(new FallenMan { Name = man.Name, Model = man.Model, FactionId = man.FactionId });
            turn.Fallen.TryGetValue(side, out var before);
            turn.Fallen[side] = before + 1;
        }

        internal static double Power(CampaignProfile profile, string factionId)
        {
            return Math.Min(1.0, FitMen(profile, factionId).Count / (double)PeopleRoster.FactionSize) * BasePolicy.Strength(profile.War, factionId);
        }

        /// <summary>Without those whom the enemy holds: they neither fight nor fall in the field.</summary>
        private static List<Person> FitMen(CampaignProfile profile, string factionId)
        {
            return (profile.Population?.People ?? new List<Person>()).FindAll(p => p != null && p.WoundedFor == 0 && Same(p.FactionId, factionId)
                && !DiplomacyPolicy.IsHeld(profile.War, p.Id));
        }

        private static WarArea DrawArea(List<WarArea> areas, Func<WarArea, double> weight, Random rng)
        {
            var weights = areas.ConvertAll(a => Math.Max(0.0, weight(a)));
            var roll = rng.NextDouble() * weights.Sum();
            for (var i = 0; i < areas.Count; i++)
            {
                if (weights[i] > 0 && (roll -= weights[i]) < 0)
                    return areas[i];
            }
            return null;
        }

        internal static RaidAreaConfig ConfigOf(ContentCatalog catalog, WarArea area)
        {
            return catalog?.FindRaid(area.SectorId)?.Territory?.Find(a => Same(a.LandmarkId, area.LandmarkId));
        }

        public static string AreaName(ContentCatalog catalog, WarArea area)
        {
            return (ConfigOf(catalog, area)?.DisplayName ?? area.LandmarkId) + ", " + (catalog.FindRaid(area.SectorId)?.DisplayName ?? area.SectorId);
        }

        private static IEnumerable<RaidDefinition> Raids(ContentCatalog catalog)
        {
            return (catalog?.Raids?.Raids ?? new List<RaidDefinition>()).Where(r => r != null);
        }

        private static bool Is(WarArea area, string sectorId, string landmarkId)
        {
            return area != null && Same(area.SectorId, sectorId) && Same(area.LandmarkId, landmarkId);
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }
}
