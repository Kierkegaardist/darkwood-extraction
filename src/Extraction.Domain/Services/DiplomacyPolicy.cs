using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// What can be settled over the radio: truces, ceasefires between factions, attacks on request, jobs, and belonging
    /// to a faction. All changes are made in place, on a copy of the campaign that the caller saves.
    /// </summary>
    public static class DiplomacyPolicy
    {
        public const string Player = "player";
        public const int TruceRaids = 3;
        public const int CeasefireRaids = 4;
        public const int WorstTruceStanding = -8;
        public const int SupplyCredits = 120;
        /// <summary>Supplies alone buy no friendship.</summary>
        public const int SupplyMaxStanding = 2;
        /// <summary>By so many raids they shorten the grudge of everyone there.</summary>
        public const int SupplyGrudge = 2;
        public const int CeasefireCredits = 220;
        public const int AttackCredits = 160;
        public const int BrokerRadioLevel = 2;
        public const int JoinStanding = 5;
        public const int JoinRivalStanding = -4;
        public const int LeavePenalty = 5;
        public const int MaxCalls = 4;
        public const int CallRaids = 3;
        /// <summary>Chance of a new call after a raid. Each raid it is a little higher or lower.</summary>
        public const double CallChance = 0.65;
        private const double CallSpread = 0.2;
        /// <summary>Service needed for ranks 2, 3 and 4.</summary>
        private static readonly int[] RankService = { 8, 25, 60 };
        private static readonly string[] RankNames = { "RECRUIT", "SOLDIER", "VETERAN", "OFFICER" };
        private const int ServicePerJob = 3;
        private const int MaxServicePerRaidForKills = 3;
        private const int ServicePerChief = 5;
        private const int ServicePerArmory = 2;
        /// <summary>More of them when the chief of the rival is to die.</summary>
        public const int AssaultMen = 2;
        public const int DefendRaids = 2;
        public const int ChiefJobStanding = 3;
        private const double DefendChance = 0.14;
        private const double ChiefChance = 0.14;
        private const double RescueChance = 0.14;
        private const double StormChance = 0.12;
        private const double BurnChance = 0.3;
        /// <summary>A small loss does not take the outpost, and the job with it.</summary>
        private const int SafeAboveOutpost = 6;
        public const int StandingLostPerOutpost = 2;
        /// <summary>A faction with fewer men who can fight storms no base.</summary>
        public const int StormMen = 14;

        private static readonly KeyValuePair<string, int>[] Supplies =
        {
            new KeyValuePair<string, int>("gasoline", 2), new KeyValuePair<string, int>("bandages", 4), new KeyValuePair<string, int>("wire", 4),
            new KeyValuePair<string, int>("battery9v", 2), new KeyValuePair<string, int>("rag", 6), new KeyValuePair<string, int>("tape", 3),
            new KeyValuePair<string, int>("wood", 8)
        };

        // ---- Treaties ----

        public static int RaidsOfPeace(WarState war, string a, string b)
        {
            return war?.Treaties?.Where(t => t != null && ((Same(t.A, a) && Same(t.B, b)) || (Same(t.A, b) && Same(t.B, a)))).Select(t => t.RaidsLeft)
                .DefaultIfEmpty(0).Max() ?? 0;
        }

        public static bool AreAtPeace(WarState war, string a, string b)
        {
            return RaidsOfPeace(war, a, b) > 0;
        }

        public static bool HasTruce(WarState war, string factionId)
        {
            return AreAtPeace(war, Player, factionId);
        }

        private static void MakePeace(WarState war, string a, string b, int raids)
        {
            EndPeace(war, a, b);
            war.Treaties.Add(new WarTreaty { A = a, B = b, RaidsLeft = raids });
        }

        private static void EndPeace(WarState war, string a, string b)
        {
            war.Treaties.RemoveAll(t => (Same(t.A, a) && Same(t.B, b)) || (Same(t.A, b) && Same(t.B, a)));
        }

        public static bool CanAttack(CampaignProfile profile, ContentCatalog catalog, WarArea area, string factionId)
        {
            return area != null && !Same(area.Holder, factionId) && WarPolicy.ConfigOf(catalog, area)?.IsBase != true
                && !AreAtPeace(profile.War, factionId, area.Holder);
        }

        // ---- What the player can send. Each refusal is null when it may go ahead. ----

        public static int TruceCredits(CampaignProfile profile, string factionId)
        {
            return 60 + 30 * Math.Max(0, -FactionStandingPolicy.GetStanding(profile, factionId));
        }

        public static string TruceRefusal(CampaignProfile profile, string factionId)
        {
            var standing = FactionStandingPolicy.GetStanding(profile, factionId);
            return Common(profile, factionId, 1, TruceCredits(profile, factionId))
                ?? (standing >= 0 ? "NOT HOSTILE" : HasTruce(profile.War, factionId) ? "TRUCE ACTIVE" : null)
                ?? (IsRivalOfJoined(profile, factionId) ? "RIVAL OF YOUR FACTION" : standing < WorstTruceStanding ? "NEEDS REP " + WorstTruceStanding : null);
        }

        public static void SignTruce(CampaignProfile profile, string factionId)
        {
            profile.Credits -= TruceCredits(profile, factionId);
            MakePeace(profile.War, Player, Id(factionId), TruceRaids);
        }

        public static string SupplyRefusal(CampaignProfile profile, string factionId)
        {
            return Common(profile, factionId, 1, SupplyCredits)
                ?? SupplyTermsRefusal(profile, factionId);
        }

        /// <summary>Same terms as sending supplies over the radio, without needing a radio desk or being in the hideout.</summary>
        public static string InPersonSupplyRefusal(CampaignProfile profile, string factionId, long creditsLeft, bool sentThisRaid)
        {
            if (profile?.War == null || !FactionStandingPolicy.IsKnownFaction(factionId))
                return "UNAVAILABLE";
            if (sentThisRaid || WasSent(profile, "supplies", factionId))
                return "1 PER RAID";
            if (IsRivalOfJoined(profile, factionId))
                return "RIVAL OF YOUR FACTION";
            if (FactionStandingPolicy.GetStanding(profile, factionId) >= SupplyMaxStanding && !HasEnemies(profile, factionId))
                return "REP " + SupplyMaxStanding + " MAX";
            return creditsLeft < SupplyCredits ? "NEEDS " + SupplyCredits + " CR" : null;
        }

        private static string SupplyTermsRefusal(CampaignProfile profile, string factionId)
        {
            return (FactionStandingPolicy.GetStanding(profile, factionId) >= SupplyMaxStanding && !HasEnemies(profile, factionId) ? "REP " + SupplyMaxStanding + " MAX" : null)
                ?? (IsRivalOfJoined(profile, factionId) ? "RIVAL OF YOUR FACTION" : null)
                ?? (WasSent(profile, "supplies", factionId) ? "1 PER RAID" : null);
        }

        public static void SendSupplies(CampaignProfile profile, string factionId)
        {
            profile.Credits -= SupplyCredits;
            ApplySupplies(profile, factionId, null);
        }

        private static bool ApplySupplies(CampaignProfile profile, string factionId, Dictionary<string, int> deltas)
        {
            var id = Id(factionId);
            if (string.IsNullOrEmpty(id) || WasSent(profile, "supplies", id))
                return false;
            profile.War.Sent.Add("supplies:" + id);
            if (FactionStandingPolicy.GetStanding(profile, id) < SupplyMaxStanding)
                Count(deltas, id, FactionStandingPolicy.Adjust(profile, id, 1));
            PeopleRoster.Known(profile, id, out _, out var enemies);
            foreach (var man in enemies)
                man.GrudgeFor = Math.Max(0, man.GrudgeFor - SupplyGrudge);
            return true;
        }

        public static bool HasEnemies(CampaignProfile profile, string factionId)
        {
            PeopleRoster.Known(profile, factionId, out _, out var enemies);
            return enemies.Count > 0;
        }

        public static string CeasefireRefusal(CampaignProfile profile, string factionId)
        {
            var rival = FactionStandingPolicy.RivalOf(factionId);
            return Common(profile, factionId, BrokerRadioLevel, CeasefireCredits)
                ?? (AreAtPeace(profile.War, factionId, rival) ? "CEASEFIRE ACTIVE" : null)
                ?? (FactionStandingPolicy.GetFieldStanding(profile, factionId) < 0 || FactionStandingPolicy.GetFieldStanding(profile, rival) < 0
                    ? "BOTH SIDES MUST NOT BE HOSTILE" : null);
        }

        public static void BrokerCeasefire(CampaignProfile profile, string factionId)
        {
            var rival = FactionStandingPolicy.RivalOf(factionId);
            profile.Credits -= CeasefireCredits;
            MakePeace(profile.War, Id(factionId), rival, CeasefireRaids);
            foreach (var area in profile.War.Areas.Where(a => (Same(a.Holder, factionId) && Same(a.Rival, rival)) || (Same(a.Holder, rival) && Same(a.Rival, factionId))))
                area.Rival = string.Empty;
            profile.War.Orders.RemoveAll(o => (Same(o.FactionId, factionId) || Same(o.FactionId, rival))
                && profile.War.Areas.Any(a => Same(a.SectorId, o.SectorId) && Same(a.LandmarkId, o.LandmarkId) && AreAtPeace(profile.War, a.Holder, o.FactionId)));
        }

        /// <summary>The base that an attack on this area goes against, or null for any other area.</summary>
        public static RaidDefinition FindStormed(ContentCatalog catalog, WarArea area)
        {
            return WarPolicy.ConfigOf(catalog, area)?.IsBase == true ? catalog.FindBaseOf(area.Holder) : null;
        }

        /// <summary>Why an officer cannot lead his men against that base now, or null.</summary>
        private static string StormRefusal(CampaignProfile profile, ContentCatalog catalog, string factionId, string enemy)
        {
            var war = profile.War;
            int weaker = BasePolicy.StateOf(war, factionId).BeatenFor, damaged = BasePolicy.StateOf(war, enemy).HitFor;
            return !IsOfficer(war) ? "BASE: RANK OFFICER"
                : !Same(FactionStandingPolicy.RivalOf(factionId), enemy) ? "NO RIVAL"
                : AreAtPeace(war, factionId, enemy) ? "CEASEFIRE ACTIVE"
                : !SectorUnlockPolicy.IsUnlocked(profile, catalog.FindBaseOf(enemy)) ? "BASE LOCKED"
                : war.Calls.Any(c => IsBaseJob(c.Kind) && !c.Declined) ? "BASE JOB OPEN"
                : weaker > 0 ? "BEATEN: " + weaker + " RAIDS"
                : damaged > 0 ? "BASE DAMAGED: " + damaged + " RAIDS"
                : FitMen(profile, factionId) < StormMen ? "NEEDS " + StormMen + " FIT MEN" : null;
        }

        private static int FitMen(CampaignProfile profile, string factionId)
        {
            return BasePolicy.Residents(profile, factionId, out _).Count(p => p.WoundedFor == 0);
        }

        private static bool IsBaseJob(RadioCallKind kind)
        {
            return kind == RadioCallKind.Chief || kind == RadioCallKind.Defend || kind == RadioCallKind.Rescue || kind == RadioCallKind.Storm;
        }

        /// <summary>Officers give orders for free.</summary>
        public static int AttackCost(CampaignProfile profile, string factionId)
        {
            return IsMember(profile?.War, factionId) && IsOfficer(profile.War) ? 0 : AttackCredits;
        }

        public static string AttackRefusal(CampaignProfile profile, ContentCatalog catalog, string factionId, string sectorId, string landmarkId)
        {
            var refusal = Common(profile, factionId, BrokerRadioLevel, AttackCost(profile, factionId))
                ?? (!FactionStandingPolicy.IsFriendly(profile, factionId) && !IsMember(profile.War, factionId) ? "NEEDS REP " + FactionStandingPolicy.FriendlyThreshold : null)
                ?? (profile.War.Orders.Any(o => Same(o.FactionId, factionId)) ? "ATTACK ALREADY ORDERED" : null);
            if (refusal != null || string.IsNullOrEmpty(landmarkId))
                return refusal ?? "PICK AN AREA";
            var area = profile.War.Areas.Find(a => Same(a.SectorId, sectorId) && Same(a.LandmarkId, landmarkId));
            if (area == null || WarPolicy.ConfigOf(catalog, area) == null)
                return "PICK AN AREA";
            return Same(area.Holder, factionId) ? "OWN AREA"
                : WarPolicy.ConfigOf(catalog, area).IsBase ? IsMember(profile.War, factionId) ? StormRefusal(profile, catalog, factionId, area.Holder) : "HOME CANNOT FALL"
                : AreAtPeace(profile.War, factionId, area.Holder) ? "CEASEFIRE ACTIVE" : null;
        }

        /// <summary>For the area of a base it is a job for the player and his faction, else an attack after the next raid.</summary>
        public static void OrderAttack(CampaignProfile profile, ContentCatalog catalog, string factionId, string sectorId, string landmarkId)
        {
            profile.Credits -= AttackCost(profile, factionId);
            var area = profile.War.Areas.Find(a => Same(a.SectorId, sectorId) && Same(a.LandmarkId, landmarkId));
            if (area != null && FindStormed(catalog, area) is RaidDefinition target)
            {
                profile.War.Calls.Add(new RadioCall
                {
                    Id = "call" + profile.War.NextCallNumber++, Kind = RadioCallKind.Storm, FactionId = Id(factionId), SectorId = target.SectorId, Enemy = Id(area.Holder),
                    Amount = 1, Standing = 1, RaidsLeft = CallRaids, Accepted = true
                });
                return;
            }
            profile.War.Orders.Add(new WarOrder { FactionId = Id(factionId), SectorId = sectorId, LandmarkId = landmarkId });
        }

        private static string Common(CampaignProfile profile, string factionId, int radioLevel, int credits)
        {
            if (profile?.War == null || !FactionStandingPolicy.IsKnownFaction(factionId))
                return "NO SIGNAL";
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return "RAID OR SIEGE UNRESOLVED";
            if ((profile.Upgrades?.FieldRadioLevel ?? 0) < radioLevel)
                return "FIELD RADIO DESK LV " + radioLevel;
            return profile.Credits < credits ? "NEEDS " + credits + " CR" : null;
        }

        private static bool WasSent(CampaignProfile profile, string kind, string factionId)
        {
            return profile.War.Sent.Any(s => Same(s, kind + ":" + factionId));
        }

        // ---- Belonging to a faction ----

        public static bool IsMember(WarState war, string factionId)
        {
            return !string.IsNullOrEmpty(factionId) && Same(war?.JoinedFactionId, factionId);
        }

        /// <summary>0 for nobody's man, then 1 to 4.</summary>
        public static int Rank(WarState war)
        {
            return string.IsNullOrEmpty(war?.JoinedFactionId) ? 0 : 1 + RankService.Count(s => war.Service >= s);
        }

        /// <summary>He orders attacks for free, and the armory of his faction is open to him.</summary>
        public static bool IsOfficer(WarState war)
        {
            return Rank(war) > RankService.Length;
        }

        /// <summary>What the rank brings, in short.</summary>
        public static string RankEffect(WarState war)
        {
            var escort = EscortSize(war);
            return (escort > 0 ? "RAIDS: " + escort + " MEN. " : string.Empty) + "SIEGES: " + Math.Min(MaxSiegeHelp, Rank(war)) + (Rank(war) == 1 ? " MAN" : " MEN") + ". JOBS +40%"
                + (IsOfficer(war) ? ". ARMORY. STORM BASE" : string.Empty);
        }

        /// <summary>For each area of his faction and each rank, after every raid he comes back from.</summary>
        public const int SharePerArea = 3;

        public static int Share(WarState war)
        {
            return Rank(war) * SharePerArea * (war == null || Rank(war) == 0 ? 0 : BasePolicy.CountAreas(war, war.JoinedFactionId));
        }

        /// <summary>After the war has moved on. Returns the line for the summary, or null.</summary>
        public static string PayShare(CampaignProfile profile)
        {
            var share = Share(profile?.War);
            if (share <= 0)
                return null;
            profile.Credits += share;
            return WarPolicy.NameOf(profile.War.JoinedFactionId) + ", " + BasePolicy.CountAreas(profile.War, profile.War.JoinedFactionId) + " AREAS: +" + share + " CR";
        }

        public static string RankName(WarState war)
        {
            var rank = Rank(war);
            return rank == 0 ? string.Empty : RankNames[rank - 1];
        }

        /// <summary>Service at which the next rank comes, or 0 at the last.</summary>
        public static int NextRankAt(WarState war)
        {
            var rank = Rank(war);
            return rank == 0 || rank > RankService.Length ? 0 : RankService[rank - 1];
        }

        private const int MaxSiegeHelp = 3;

        /// <summary>How many of the faction's men come when people attack the hideout.</summary>
        public static int SiegeHelpSize(WarState war)
        {
            return Math.Min(MaxSiegeHelp, Rank(war));
        }

        /// <summary>How many of the faction's men come along on a raid.</summary>
        public static int EscortSize(WarState war)
        {
            var rank = Rank(war);
            return rank >= 3 ? 2 : rank >= 2 ? 1 : 0;
        }

        /// <summary>
        /// Those who come along on this raid: the most experienced healthy men, so that the same ones come again. Their
        /// chief stays at home, and nobody is needed for a visit there.
        /// </summary>
        public static List<Person> Escort(CampaignProfile profile, RaidDefinition raid)
        {
            var size = EscortSize(profile?.War);
            if (raid != null && profile?.War != null && profile.War.Calls.Any(c => c.Accepted && c.Kind == RadioCallKind.Chief
                && IsMember(profile.War, c.FactionId) && Same(c.SectorId, raid.SectorId)))
                size += AssaultMen;
            if (size == 0 || raid == null || (raid.IsBase && IsMember(profile.War, raid.HomeFactionId)))
                return new List<Person>();
            return BestMen(profile, size);
        }

        /// <summary>The men of the player's faction who help him against people at his hideout: one more with every rank, up to three.</summary>
        public static List<Person> SiegeHelp(CampaignProfile profile, SiegeKind kind)
        {
            var size = kind == SiegeKind.ScavengerRaid ? SiegeHelpSize(profile?.War) : 0;
            return size == 0 ? new List<Person>() : BestMen(profile, size);
        }

        private static List<Person> BestMen(CampaignProfile profile, int size)
        {
            var men = BasePolicy.Residents(profile, profile.War.JoinedFactionId, out var chief);
            return men.Where(p => p != chief && p.WoundedFor == 0 && p.GrudgeFor == 0)
                .OrderByDescending(p => p.Kills).ThenByDescending(p => p.Raids).ThenBy(p => p.Id, StringComparer.Ordinal).Take(size).ToList();
        }

        private static bool IsRivalOfJoined(CampaignProfile profile, string factionId)
        {
            return !string.IsNullOrEmpty(profile.War?.JoinedFactionId) && Same(FactionStandingPolicy.RivalOf(profile.War.JoinedFactionId), factionId);
        }

        public static string JoinRefusal(CampaignProfile profile, string factionId)
        {
            return Common(profile, factionId, 1, 0)
                ?? (IsMember(profile.War, factionId) ? "MEMBER" : !string.IsNullOrEmpty(profile.War.JoinedFactionId)
                    ? "LEAVE " + WarPolicy.NameOf(profile.War.JoinedFactionId) + " FIRST" : null)
                ?? (FactionStandingPolicy.GetStanding(profile, factionId) < JoinStanding ? "NEEDS REP " + JoinStanding : null);
        }

        public static void Join(CampaignProfile profile, string factionId)
        {
            var war = profile.War;
            war.JoinedFactionId = Id(factionId);
            war.Service = 0;
            var rival = FactionStandingPolicy.RivalOf(factionId);
            var standing = FactionStandingPolicy.GetStanding(profile, rival);
            if (standing > JoinRivalStanding)
                FactionStandingPolicy.Adjust(profile, rival, JoinRivalStanding - standing);
            EndPeace(war, Player, rival);
            war.Calls.RemoveAll(c => Same(c.FactionId, rival) || Same(c.Enemy, war.JoinedFactionId));
        }

        public static void Leave(CampaignProfile profile)
        {
            FactionStandingPolicy.Adjust(profile, profile.War.JoinedFactionId, -LeavePenalty);
            Release(profile.War);
        }

        private static void Release(WarState war)
        {
            war.Orders.RemoveAll(o => Same(o.FactionId, war.JoinedFactionId));
            war.JoinedFactionId = string.Empty;
            war.Service = 0;
        }

        // ---- Calls ----

        public static string AcceptRefusal(CampaignProfile profile, string callId)
        {
            var call = profile?.War?.Calls.Find(c => c.Id == callId);
            return call == null ? "NO SIGNAL" : Common(profile, call.FactionId, 1, 0) ?? (call.Accepted ? "ACCEPTED" : call.Declined ? "NO SIGNAL" : null);
        }

        public static void Accept(CampaignProfile profile, string callId)
        {
            var call = profile.War.Calls.Find(c => c.Id == callId);
            if (call.Kind == RadioCallKind.Truce)
            {
                MakePeace(profile.War, Player, call.FactionId, TruceRaids);
                profile.War.Calls.Remove(call);
                return;
            }
            call.Accepted = true;
            // The attack does not wait for the player.
            if (call.Kind != RadioCallKind.Defend)
                call.RaidsLeft = Math.Max(call.RaidsLeft, CallRaids);
        }

        public static void Decline(CampaignProfile profile, string callId)
        {
            var call = profile.War.Calls.Find(c => c.Id == callId);
            // Neither the attack on a base nor the fate of a prisoner depends on the player taking an interest.
            if (call != null && (call.Kind == RadioCallKind.Defend || call.Kind == RadioCallKind.Rescue))
            {
                call.Declined = true;
                call.Accepted = false;
                return;
            }
            profile.War.Calls.Remove(call);
        }

        /// <summary>What the desk lists.</summary>
        public static List<RadioCall> OpenCalls(WarState war)
        {
            return (war?.Calls ?? new List<RadioCall>()).FindAll(c => c != null && !c.Declined);
        }

        public static bool CanDeliver(CampaignProfile profile, RadioCall call, ContentCatalog catalog)
        {
            return call != null && call.Kind == RadioCallKind.Supply && call.Accepted
                && ProfileTransaction.CountOwned(profile.HomeInventory, call.TypeId, catalog) >= call.Amount;
        }

        public static int CountOwned(CampaignProfile profile, RadioCall call, ContentCatalog catalog)
        {
            return ProfileTransaction.CountOwned(profile?.HomeInventory, call.TypeId, catalog);
        }

        /// <summary>False, changing nothing, when something is missing.</summary>
        public static bool Deliver(CampaignProfile profile, string callId, ContentCatalog catalog)
        {
            var call = profile.War.Calls.Find(c => c.Id == callId);
            if (!CanDeliver(profile, call, catalog) || !ProfileTransaction.TakeOwned(profile.HomeInventory, call.TypeId, call.Amount, catalog))
                return false;
            Pay(profile, call, null);
            return true;
        }

        private static void Pay(CampaignProfile profile, RadioCall call, Dictionary<string, int> deltas)
        {
            profile.Credits = (int)Math.Min(int.MaxValue, (long)profile.Credits + call.Credits);
            Count(deltas, call.FactionId, FactionStandingPolicy.Adjust(profile, call.FactionId, call.Standing));
            if (IsMember(profile.War, call.FactionId))
                profile.War.Service += ServicePerJob;
            profile.War.Calls.Remove(call);
        }

        /// <summary>One line without prose: what is asked for, how much of it is done.</summary>
        public static string Describe(RadioCall call, ContentCatalog catalog)
        {
            switch (call.Kind)
            {
                case RadioCallKind.Kill:
                    return "KILL " + call.Amount + " " + WarPolicy.NameOf(call.Enemy) + ": "
                        + WarPolicy.AreaName(catalog, new WarArea { SectorId = call.SectorId, LandmarkId = call.LandmarkId });
                case RadioCallKind.Burn:
                    return "BURN " + WarPolicy.NameOf(call.Enemy) + " OUTPOST: "
                        + WarPolicy.AreaName(catalog, new WarArea { SectorId = call.SectorId, LandmarkId = call.LandmarkId });
                case RadioCallKind.Supply:
                    return "DELIVER " + call.Amount + "x " + (catalog.FindItem(call.TypeId)?.DisplayName ?? call.TypeId).ToUpperInvariant();
                case RadioCallKind.Chief:
                    return "KILL CHIEF: " + BaseName(call, catalog);
                case RadioCallKind.Defend:
                    return "DEFEND: " + BaseName(call, catalog) + " VS " + WarPolicy.NameOf(call.Enemy);
                case RadioCallKind.Storm:
                    return "STORM: " + BaseName(call, catalog) + " WITH " + WarPolicy.NameOf(call.FactionId);
                case RadioCallKind.Rescue:
                    return "FREE " + call.PersonName.ToUpperInvariant() + ": " + BaseName(call, catalog);
                default:
                    return "TRUCE OFFER: " + TruceRaids + " RAIDS";
            }
        }

        /// <summary>Held by the enemy of his faction. He is at nobody's service until he is free.</summary>
        public static bool IsHeld(WarState war, string personId)
        {
            return war?.Calls != null && war.Calls.Any(c => c.Kind == RadioCallKind.Rescue && c.PersonId == personId && c.Done < c.Amount);
        }

        private static string BaseName(RadioCall call, ContentCatalog catalog)
        {
            return catalog?.FindBase(call.SectorId)?.DisplayName ?? call.SectorId;
        }

        // ---- After a raid ----

        /// <summary>Jobs, broken truces and membership. Comes before the war moves on.</summary>
        public static List<string> AfterRaid(CampaignProfile profile, CapturedRaidFacts facts, bool extracted, bool timePasses, ContentCatalog catalog,
            Dictionary<string, int> deltas)
        {
            var lines = new List<string>();
            var war = profile?.War;
            if (war == null || catalog == null)
                return lines;

            foreach (var faction in FactionStandingPolicy.All)
            {
                var burned = facts?.BurnedOutposts?.Count(key => key.EndsWith("|" + faction.FactionId, StringComparison.OrdinalIgnoreCase)) ?? 0;
                if (burned > 0)
                    Count(deltas, faction.FactionId, FactionStandingPolicy.Adjust(profile, faction.FactionId, -burned * StandingLostPerOutpost));
                if (facts?.ReinforcedOutposts != null && facts.ReinforcedOutposts.Any(key => key.EndsWith("|" + faction.FactionId, StringComparison.OrdinalIgnoreCase)))
                    Count(deltas, faction.FactionId, FactionStandingPolicy.Adjust(profile, faction.FactionId, WarPolicy.StandingPerReinforcedRaid));
                if (Kills(faction.FactionId) == 0 && burned == 0)
                    continue;
                if (HasTruce(war, faction.FactionId))
                {
                    EndPeace(war, Player, faction.FactionId);
                    Count(deltas, faction.FactionId, FactionStandingPolicy.Adjust(profile, faction.FactionId, -1));
                    lines.Add("TRUCE BROKEN: " + faction.ShortName);
                }
                war.Calls.RemoveAll(c => c.Kind == RadioCallKind.Truce && Same(c.FactionId, faction.FactionId));
            }

            foreach (var call in war.Calls.Where(c => c.Accepted && c.Kind != RadioCallKind.Supply && c.Kind != RadioCallKind.Truce).ToList())
            {
                if (call.Kind == RadioCallKind.Rescue && !Lives(call.PersonId))
                {
                    war.Calls.Remove(call);
                    lines.Add("JOB FAILED, " + WarPolicy.NameOf(call.FactionId));
                    continue;
                }
                if (call.Kind == RadioCallKind.Defend && facts != null && facts.BaseLost && Same(call.SectorId, facts.SectorId))
                {
                    war.Calls.Remove(call);
                    lines.Add("JOB FAILED, " + WarPolicy.NameOf(call.FactionId));
                    Count(deltas, call.FactionId, FactionStandingPolicy.Adjust(profile, call.FactionId, -1));
                    continue;
                }
                if (call.Kind == RadioCallKind.Storm && facts != null && facts.BaseDefended && Same(call.SectorId, facts.SectorId))
                {
                    war.Calls.Remove(call);
                    lines.Add("JOB FAILED, " + WarPolicy.NameOf(call.FactionId));
                    continue;
                }
                // Who does not get out with the player is taken again.
                if (Same(call.SectorId, facts?.SectorId) && (extracted || call.Kind != RadioCallKind.Rescue))
                    call.Done = Math.Min(call.Amount, call.Done + DoneFor(call, facts));
                // Paid on return. Whoever dies out there keeps the count and is paid the next time.
                if (call.Done < call.Amount || !extracted)
                    continue;
                Pay(profile, call, deltas);
                if (call.Kind == RadioCallKind.Rescue)
                    PeopleRoster.Befriend(profile.Population.People.Find(p => p.Id == call.PersonId));
                lines.Add("JOB DONE, " + WarPolicy.NameOf(call.FactionId) + (call.Credits > 0 ? ": +" + call.Credits + " CR" : string.Empty));
            }

            if (war.JoinedFactionId.Length > 0)
            {
                var rival = FactionStandingPolicy.RivalOf(war.JoinedFactionId);
                war.Service += Math.Min(MaxServicePerRaidForKills, Kills(rival));
                var raid = catalog.FindRaid(facts?.SectorId);
                if (raid != null && raid.IsBase && Same(raid.HomeFactionId, rival))
                    war.Service += (facts.BaseChiefKilled ? ServicePerChief : 0) + (facts.BaseArmoryOpened ? ServicePerArmory : 0);
                if (FactionStandingPolicy.GetStanding(profile, war.JoinedFactionId) < 0)
                {
                    lines.Add("EXPELLED: " + WarPolicy.NameOf(war.JoinedFactionId));
                    Release(war);
                }
            }

            foreach (var supplied in facts?.SuppliedFactions ?? new List<string>())
            {
                if (!IsRivalOfJoined(profile, supplied) && ApplySupplies(profile, supplied, deltas))
                    lines.Add(WarPolicy.NameOf(supplied) + ": SUPPLIES DELIVERED");
            }

            if (!timePasses)
                return lines;
            war.Sent.Clear();
            foreach (var treaty in war.Treaties.ToList())
            {
                if (--treaty.RaidsLeft > 0)
                    continue;
                war.Treaties.Remove(treaty);
                lines.Add((Same(treaty.A, Player) ? "TRUCE OVER: " + WarPolicy.NameOf(treaty.B)
                    : "CEASEFIRE OVER: " + WarPolicy.NameOf(treaty.A) + " / " + WarPolicy.NameOf(treaty.B)));
            }
            foreach (var call in war.Calls.ToList())
            {
                // What is done waits for its pay.
                if (--call.RaidsLeft > 0 || (call.Accepted && call.Done >= call.Amount && call.Amount > 0))
                    continue;
                war.Calls.Remove(call);
                if (call.Kind == RadioCallKind.Defend && !AreAtPeace(war, call.FactionId, call.Enemy))
                    lines.AddRange(BasePolicy.RaidBase(profile, catalog, call.Enemy, call.FactionId, new Random(HideoutFortificationCatalog.ComputeFnv1a(call.Id + "/" + war.NextCallNumber))));
                if (call.Kind == RadioCallKind.Rescue && profile.Population?.People.RemoveAll(p => p.Id == call.PersonId) > 0)
                    lines.Add("PRISONER KILLED: " + call.PersonName + ", " + WarPolicy.NameOf(call.FactionId));
                if (!call.Accepted)
                    continue;
                lines.Add("JOB FAILED, " + WarPolicy.NameOf(call.FactionId));
                if (call.Kind == RadioCallKind.Defend)
                    Count(deltas, call.FactionId, FactionStandingPolicy.Adjust(profile, call.FactionId, -1));
            }
            return lines;

            bool Lives(string personId) => profile.Population != null && profile.Population.People.Exists(p => p.Id == personId);
            int Kills(string factionId) => facts?.FactionKills != null && facts.FactionKills.TryGetValue(factionId, out var n) ? n : 0;
        }

        private static int DoneFor(RadioCall call, CapturedRaidFacts facts)
        {
            switch (call.Kind)
            {
                case RadioCallKind.Chief:
                    return facts.BaseChiefKilled ? 1 : 0;
                case RadioCallKind.Defend:
                    return facts.BaseDefended ? 1 : 0;
                case RadioCallKind.Storm:
                    return facts.BaseLost ? 1 : 0;
                case RadioCallKind.Burn:
                    return WarPolicy.IsBurned(facts, call.LandmarkId, call.Enemy) ? 1 : 0;
                case RadioCallKind.Rescue:
                    return facts.People != null && facts.People.Any(p => p.PersonId == call.PersonId && p.Freed && !p.Dead) ? 1 : 0;
                default:
                    var kills = 0;
                    facts.AreaKills?.TryGetValue(WarPolicy.LossKey(call.LandmarkId, call.Enemy), out kills);
                    return kills;
            }
        }

        /// <summary>New calls, after the war has moved. Heard only with a radio desk.</summary>
        public static List<string> Broadcast(CampaignProfile profile, string runId, ContentCatalog catalog)
        {
            var lines = new List<string>();
            var war = profile?.War;
            if (war == null || catalog == null)
                return lines;
            // Whatever a job was about may be settled by now.
            foreach (var call in war.Calls.Where(c => c.Kind == RadioCallKind.Kill && c.Done < c.Amount && !IsStillWanted(war, c)).ToList())
            {
                war.Calls.Remove(call);
                if (!call.Accepted)
                    continue;
                // The enemy is gone from there. What was done of it is paid.
                var part = call.Done > 0 ? Round(call.Credits * call.Done / (double)call.Amount) : 0;
                profile.Credits = (int)Math.Min(int.MaxValue, (long)profile.Credits + part);
                lines.Add("JOB ENDED, " + WarPolicy.NameOf(call.FactionId) + ": " + WarPolicy.NameOf(call.Enemy) + " GONE" + (part > 0 ? ", +" + part + " CR" : string.Empty));
            }
            foreach (var call in war.Calls.Where(c => IsBaseJob(c.Kind) && c.Done < c.Amount).ToList())
            {
                var peace = AreAtPeace(war, call.FactionId, call.Enemy);
                if (!peace && (call.Kind != RadioCallKind.Chief || BasePolicy.StateOf(war, call.Enemy).ChiefGoneFor == 0))
                    continue;
                war.Calls.Remove(call);
                if (call.Accepted)
                    lines.Add("JOB CANCELED, " + WarPolicy.NameOf(call.FactionId) + ": " + (peace ? "CEASEFIRE" : "CHIEF GONE"));
            }
            foreach (var call in war.Calls.Where(c => c.Kind == RadioCallKind.Burn && c.Done < c.Amount).ToList())
            {
                var area = war.Areas.Find(a => Same(a.SectorId, call.SectorId) && Same(a.LandmarkId, call.LandmarkId));
                if (area != null && Same(area.Holder, call.Enemy) && WarPolicy.HasOutpost(catalog, area) && !AreAtPeace(war, call.FactionId, call.Enemy))
                    continue;
                war.Calls.Remove(call);
                if (call.Accepted)
                    lines.Add("JOB CANCELED, " + WarPolicy.NameOf(call.FactionId) + ": NO OUTPOST");
            }
            if ((profile.Upgrades?.FieldRadioLevel ?? 0) < 1 || OpenCalls(war).Count >= MaxCalls)
                return lines;
            var rng = new Random(HideoutFortificationCatalog.ComputeFnv1a((runId ?? string.Empty) + "/radio"));
            if (rng.NextDouble() >= CallChance + (rng.NextDouble() * 2 - 1) * CallSpread)
                return lines;

            // Whoever the player belongs to calls more often, and its rival never.
            var callers = FactionStandingPolicy.All.Where(f => !IsRivalOfJoined(profile, f.FactionId) && !OpenCalls(war).Any(c => Same(c.FactionId, f.FactionId)))
                .OrderBy(f => rng.NextDouble() * (IsMember(war, f.FactionId) ? 0.35 : 1.0)).ToList();
            foreach (var caller in callers)
            {
                var call = FactionStandingPolicy.GetFieldStanding(profile, caller.FactionId) >= 0 ? Job(profile, caller, rng, catalog) : Offer(profile, caller, rng);
                if (call == null)
                    continue;
                call.Id = "call" + war.NextCallNumber++;
                call.FactionId = caller.FactionId;
                call.RaidsLeft = call.Kind == RadioCallKind.Defend ? DefendRaids : CallRaids;
                war.Calls.Add(call);
                lines.Add("RADIO: " + caller.ShortName);
                break;
            }
            return lines;
        }

        private static bool IsStillWanted(WarState war, RadioCall call)
        {
            var area = war.Areas.Find(a => Same(a.SectorId, call.SectorId) && Same(a.LandmarkId, call.LandmarkId));
            return area != null && (Same(area.Holder, call.Enemy) || (Same(area.Rival, call.Enemy) && WarPolicy.IsContested(area.Holder, area.Hold, area.Rival)));
        }

        /// <summary>The weaker a hostile faction is, the sooner it asks for peace.</summary>
        private static RadioCall Offer(CampaignProfile profile, FactionDescriptor caller, Random rng)
        {
            var men = PeopleRoster.CountMen(profile, caller.FactionId);
            return FactionStandingPolicy.GetStanding(profile, caller.FactionId) >= WorstTruceStanding && rng.NextDouble() < 0.15 + 0.05 * (PeopleRoster.FactionSize - men)
                ? new RadioCall { Kind = RadioCallKind.Truce } : null;
        }

        private static RadioCall Job(CampaignProfile profile, FactionDescriptor caller, Random rng, ContentCatalog catalog)
        {
            var member = IsMember(profile.War, caller.FactionId);
            var pay = member ? 1.4 : 1.0;
            var targets = new List<KeyValuePair<WarArea, string>>();
            foreach (var area in profile.War.Areas)
            {
                if (Same(area.Holder, caller.FactionId) && WarPolicy.IsContested(area.Holder, area.Hold, area.Rival))
                    targets.Add(new KeyValuePair<WarArea, string>(area, area.Rival));
                else if (area.Holder.Length > 0 && !Same(area.Holder, caller.FactionId) && WarPolicy.ConfigOf(catalog, area)?.IsBase != true
                    && (Same(area.SectorId, caller.HomeSectorId) || Same(area.Rival, caller.FactionId)) && !AreAtPeace(profile.War, caller.FactionId, area.Holder))
                    targets.Add(new KeyValuePair<WarArea, string>(area, area.Holder));
            }
            // Not against the player's own side, nor where he would break his word.
            targets.RemoveAll(t => IsMember(profile.War, t.Value) || HasTruce(profile.War, t.Value));

            var war = BaseJob(profile, caller, rng, catalog, pay);
            if (war != null)
                return war;

            // Those of the rival anywhere, others only where the caller is after the ground.
            var outposts = targets.Concat(profile.War.Areas.Where(a => Same(a.Holder, caller.RivalFactionId) && !IsMember(profile.War, a.Holder) && !AreAtPeace(profile.War, caller.FactionId, a.Holder)
                    && !targets.Any(t => t.Key == a)).Select(a => new KeyValuePair<WarArea, string>(a, a.Holder)))
                .Where(t => Same(t.Key.Holder, t.Value) && t.Key.Hold >= WarPolicy.OutpostFrom + SafeAboveOutpost && WarPolicy.HasOutpost(catalog, t.Key)
                && !HasTruce(profile.War, t.Value) && SectorUnlockPolicy.IsUnlocked(profile, catalog.FindRaid(t.Key.SectorId))).ToList();
            if (outposts.Count > 0 && rng.NextDouble() < BurnChance)
            {
                var target = outposts[rng.Next(outposts.Count)];
                var tier = Math.Max(1, Math.Min(3, catalog.FindRaid(target.Key.SectorId)?.ThreatTier ?? 1));
                return new RadioCall
                {
                    Kind = RadioCallKind.Burn, SectorId = target.Key.SectorId, LandmarkId = target.Key.LandmarkId, Enemy = target.Value, Amount = 1,
                    Credits = Round(pay * (110 + 40 * tier) * Spread()), Standing = 2
                };
            }

            if (targets.Count > 0 && rng.NextDouble() < 0.65)
            {
                var target = targets[rng.Next(targets.Count)];
                var tier = Math.Max(1, Math.Min(3, catalog.FindRaid(target.Key.SectorId)?.ThreatTier ?? 1));
                var beasts = Same(target.Value, WarPolicy.Mutants);
                var amount = beasts ? rng.Next(3, 6) : rng.Next(2, 4);
                return new RadioCall
                {
                    Kind = RadioCallKind.Kill, SectorId = target.Key.SectorId, LandmarkId = target.Key.LandmarkId, Enemy = target.Value, Amount = amount,
                    Credits = Round(pay * amount * (beasts ? 18 + 8 * tier : 40 + 15 * tier) * Spread()), Standing = beasts ? 1 : 2
                };
            }

            var known = Supplies.Where(s => catalog.FindItem(s.Key)?.BaseSellPrice > 0).ToList();
            if (known.Count == 0)
                return null;
            var supply = known[rng.Next(known.Count)];
            var count = Math.Max(1, supply.Value + rng.Next(-1, 2));
            // Between selling and buying price: worth doing for the standing, not a way to make money from the shop.
            var item = catalog.FindItem(supply.Key);
            return new RadioCall
            {
                Kind = RadioCallKind.Supply, TypeId = supply.Key, Amount = count, Standing = 1,
                Credits = Math.Min((int)(0.9 * item.BaseBuyPrice * 0.9) * count, Round(count * item.BaseSellPrice * 1.25 * Spread()))
            };

            double Spread() => 0.85 + 0.3 * rng.NextDouble();
        }

        /// <summary>Between the bases of two enemies: an attack to be met, or a chief to be killed. Null most of the time.</summary>
        private static RadioCall BaseJob(CampaignProfile profile, FactionDescriptor caller, Random rng, ContentCatalog catalog, double pay)
        {
            var war = profile.War;
            var enemy = caller.RivalFactionId;
            RaidDefinition own = catalog.FindBaseOf(caller.FactionId), other = catalog.FindBaseOf(enemy);
            double roll = rng.NextDouble(), spread = 0.9 + 0.2 * rng.NextDouble();
            if (!IsClose(profile, caller.FactionId) || AreAtPeace(war, caller.FactionId, enemy) || HasTruce(war, enemy) || war.Calls.Any(c => IsBaseJob(c.Kind)))
                return null;
            if (roll < DefendChance)
            {
                return SectorUnlockPolicy.IsUnlocked(profile, own) && BasePolicy.StateOf(war, caller.FactionId).HitFor == 0 && BasePolicy.StateOf(war, enemy).BeatenFor == 0
                    && PeopleRoster.CountMen(profile, enemy) > BasePolicy.MinMenLeft ? DefendJob(own, enemy, pay * spread) : null;
            }
            if (roll < DefendChance + ChiefChance && SectorUnlockPolicy.IsUnlocked(profile, other) && BasePolicy.StateOf(war, enemy).ChiefGoneFor == 0)
                return new RadioCall { Kind = RadioCallKind.Chief, SectorId = other.SectorId, Enemy = enemy, Amount = 1, Credits = Round(pay * (320 + 90 * Tier(other)) * spread), Standing = 3 };
            if (roll >= DefendChance + ChiefChance && roll < DefendChance + ChiefChance + RescueChance && SectorUnlockPolicy.IsUnlocked(profile, other))
            {
                var men = BasePolicy.Residents(profile, caller.FactionId, out var chief).Where(p => p != chief && p.WoundedFor == 0).ToList();
                if (men.Count <= BasePolicy.MinMenLeft)
                    return null;
                var man = men[rng.Next(men.Count)];
                return new RadioCall
                {
                    Kind = RadioCallKind.Rescue, SectorId = other.SectorId, Enemy = enemy, PersonId = man.Id, PersonName = man.Name, Amount = 1,
                    Credits = Round(pay * (260 + 80 * Tier(other)) * spread), Standing = 3
                };
            }
            if (roll >= DefendChance + ChiefChance + RescueChance && roll < DefendChance + ChiefChance + RescueChance + StormChance && SectorUnlockPolicy.IsUnlocked(profile, other)
                && BasePolicy.StateOf(war, caller.FactionId).BeatenFor == 0 && BasePolicy.StateOf(war, enemy).HitFor == 0 && FitMen(profile, caller.FactionId) >= StormMen)
                return new RadioCall { Kind = RadioCallKind.Storm, SectorId = other.SectorId, Enemy = enemy, Amount = 1, Credits = Round(pay * (260 + 70 * Tier(other)) * spread), Standing = 3 };
            return null;

        }

        private static int Tier(RaidDefinition raid) => Math.Max(1, Math.Min(4, raid.ThreatTier));

        private static RadioCall DefendJob(RaidDefinition own, string enemy, double pay)
        {
            return new RadioCall { Kind = RadioCallKind.Defend, SectorId = own.SectorId, Enemy = enemy, Amount = 1, Credits = Round(pay * (220 + 60 * Tier(own))), Standing = 3 };
        }

        /// <summary>Close enough to be asked for help with a base.</summary>
        private static bool IsClose(CampaignProfile profile, string factionId)
        {
            return IsMember(profile.War, factionId) || FactionStandingPolicy.GetStanding(profile, factionId) >= ChiefJobStanding;
        }

        /// <summary>
        /// Its rival is on the way to the base of a faction that trusts the player: it calls him, and the attack comes
        /// when the call runs out. False when he cannot be asked.
        /// </summary>
        internal static bool CallForHelp(CampaignProfile profile, ContentCatalog catalog, string factionId, string enemy, Random rng)
        {
            var war = profile.War;
            var own = catalog.FindBaseOf(factionId);
            // The base map only knows the attack of the rival.
            if ((profile.Upgrades?.FieldRadioLevel ?? 0) < 1 || own == null || !Same(FactionStandingPolicy.RivalOf(factionId), enemy) || !IsClose(profile, factionId)
                || HasTruce(war, enemy) || IsMember(war, enemy) || OpenCalls(war).Count >= MaxCalls || war.Calls.Any(c => IsBaseJob(c.Kind)) || !SectorUnlockPolicy.IsUnlocked(profile, own))
                return false;
            var call = DefendJob(own, Id(enemy), (IsMember(war, factionId) ? 1.4 : 1.0) * (0.9 + 0.2 * rng.NextDouble()));
            call.Id = "call" + war.NextCallNumber++;
            call.FactionId = Id(factionId);
            call.RaidsLeft = DefendRaids;
            war.Calls.Add(call);
            return true;
        }

        /// <summary>Whether something is already going on between the bases of the two.</summary>
        internal static bool IsBaseJobOpen(WarState war, string a, string b)
        {
            return war.Calls.Any(c => IsBaseJob(c.Kind) && c.Done < c.Amount && ((Same(c.FactionId, a) && Same(c.Enemy, b)) || (Same(c.FactionId, b) && Same(c.Enemy, a))));
        }

        private static int Round(double credits)
        {
            return Math.Max(5, (int)Math.Round(credits / 5.0) * 5);
        }

        private static void Count(Dictionary<string, int> deltas, string factionId, int delta)
        {
            if (deltas == null || delta == 0)
                return;
            deltas.TryGetValue(factionId, out var before);
            deltas[factionId] = before + delta;
        }

        private static string Id(string factionId)
        {
            return FactionStandingPolicy.Find(factionId)?.FactionId ?? string.Empty;
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }
}
