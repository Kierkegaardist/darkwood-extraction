using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public enum FactionStance
    {
        Hostile = -1,
        Neutral = 0,
        Friendly = 1
    }

    public sealed class FactionDescriptor
    {
        public string FactionId { get; }
        public string DisplayName { get; }
        public string ShortName { get; }
        public string MerchantId { get; }
        public string HomeSectorId { get; }
        public int NativeFactionCode { get; }
        public string RivalFactionId { get; }
        public int DefaultStanding { get; }

        public FactionDescriptor(
            string factionId,
            string displayName,
            string shortName,
            string merchantId,
            string homeSectorId,
            int nativeFactionCode,
            string rivalFactionId,
            int defaultStanding)
        {
            FactionId = factionId;
            DisplayName = displayName;
            ShortName = shortName;
            MerchantId = merchantId;
            HomeSectorId = homeSectorId;
            NativeFactionCode = nativeFactionCode;
            RivalFactionId = rivalFactionId;
            DefaultStanding = defaultStanding;
        }
    }

    /// <summary>
    /// Canonical definitions, stance tiers, clamping, rivalries, and siege hostility selection for the four factions.
    /// The factions form two rival pairs that start at a sum of -1. A kill costs the victim's faction as much as it
    /// can earn with the rival, so in a new campaign the two sides of a pair can never both be on good terms.
    /// </summary>
    public static class FactionStandingPolicy
    {
        public const int MinStanding = -10;
        public const int MaxStanding = 10;
        public const int FriendlyThreshold = 3;
        public const int ForcedSiegeHostilityThreshold = -2;
        public const int KillPenaltyPerMember = -1;
        public const int RivalKillGainPerMember = 1;
        public const int MaxRivalGainPerFactionPerRaid = 3;
        public const int FriendlyBountyBonusPerKill = 25;

        public static readonly IReadOnlyList<FactionDescriptor> All = new[]
        {
            new FactionDescriptor("trader", "THE COURIERS", "COURIERS", "trader", "dry_meadow", 301, "wolfman", 0),
            new FactionDescriptor("piotrek", "THE SALVAGERS", "SALVAGERS", "piotrek", "silent_forest", 302, "the_three", 0),
            new FactionDescriptor("wolfman", "THE PACK", "THE PACK", "wolfman", "old_woods", 303, "trader", -1),
            new FactionDescriptor("the_three", "THE SWAMPFOLK", "SWAMPFOLK", "the_three", "swamp", 304, "piotrek", -1)
        };

        public static bool IsKnownFaction(string factionId)
        {
            return Find(factionId) != null;
        }

        public static FactionDescriptor Find(string factionId)
        {
            if (string.IsNullOrEmpty(factionId))
                return null;
            for (var i = 0; i < All.Count; i++)
            {
                if (string.Equals(All[i].FactionId, factionId, StringComparison.OrdinalIgnoreCase))
                    return All[i];
            }
            return null;
        }

        public static FactionDescriptor FindBySector(string sectorId)
        {
            if (string.IsNullOrEmpty(sectorId))
                return null;
            for (var i = 0; i < All.Count; i++)
            {
                if (string.Equals(All[i].HomeSectorId, sectorId, StringComparison.OrdinalIgnoreCase))
                    return All[i];
            }
            return null;
        }

        public static string HomeFactionForSector(string sectorId, ContentCatalog catalog = null)
        {
            var configured = catalog?.FindRaid(sectorId)?.HomeFactionId;
            if (!string.IsNullOrEmpty(configured) && IsKnownFaction(configured))
                return Find(configured).FactionId;
            return FindBySector(sectorId)?.FactionId ?? string.Empty;
        }

        /// <summary>The sworn rival of the faction, or an empty string if the faction is unknown.</summary>
        public static string RivalOf(string factionId)
        {
            return Find(factionId)?.RivalFactionId ?? string.Empty;
        }

        public static int DefaultStandingFor(string factionId)
        {
            return Find(factionId)?.DefaultStanding ?? 0;
        }

        /// <summary>What a rival pays per kill before any Friendly bonus: 35, 50 or 65 credits.</summary>
        public static int BaseBountyForTier(int threatTier)
        {
            return 20 + 15 * Math.Max(1, Math.Min(3, threatTier));
        }

        public static int GetStanding(CampaignProfile profile, string factionId)
        {
            var descriptor = Find(factionId);
            if (descriptor == null || profile?.FactionStanding == null)
                return 0;
            if (profile.FactionStanding.TryGetValue(descriptor.FactionId, out var value))
                return Clamp(value);
            foreach (var kv in profile.FactionStanding)
            {
                if (string.Equals(kv.Key, descriptor.FactionId, StringComparison.OrdinalIgnoreCase))
                    return Clamp(kv.Value);
            }
            return 0;
        }

        /// <summary>The standing that decides who shoots: under a truce nobody is hostile.</summary>
        public static int GetFieldStanding(CampaignProfile profile, string factionId)
        {
            var standing = GetStanding(profile, factionId);
            return standing < 0 && DiplomacyPolicy.HasTruce(profile?.War, factionId) ? 0 : standing;
        }

        public static FactionStance GetStance(int standing)
        {
            if (standing < 0)
                return FactionStance.Hostile;
            if (standing >= FriendlyThreshold)
                return FactionStance.Friendly;
            return FactionStance.Neutral;
        }

        public static FactionStance GetStance(CampaignProfile profile, string factionId)
        {
            return GetStance(GetStanding(profile, factionId));
        }

        public static bool IsFriendly(CampaignProfile profile, string factionId)
        {
            return GetStanding(profile, factionId) >= FriendlyThreshold;
        }

        public static void EnsureInitialized(CampaignProfile profile, int defaultStanding = 0)
        {
            Normalize(profile, _ => defaultStanding);
        }

        /// <summary>Like <see cref="EnsureInitialized"/>, but each missing faction gets its own starting stance.</summary>
        public static void EnsureInitializedWithDefaults(CampaignProfile profile)
        {
            Normalize(profile, faction => faction.DefaultStanding);
        }

        private static void Normalize(CampaignProfile profile, Func<FactionDescriptor, int> missing)
        {
            if (profile == null)
                return;
            var normalized = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (profile.FactionStanding != null)
            {
                foreach (var kv in profile.FactionStanding)
                {
                    var descriptor = Find(kv.Key);
                    if (descriptor != null && !normalized.ContainsKey(descriptor.FactionId))
                        normalized[descriptor.FactionId] = Clamp(kv.Value);
                }
            }
            for (var i = 0; i < All.Count; i++)
            {
                var id = All[i].FactionId;
                if (!normalized.ContainsKey(id))
                    normalized[id] = Clamp(missing(All[i]));
            }
            profile.FactionStanding = normalized;
        }

        /// <summary>Adjusts a known faction's standing, clamped to [MinStanding, MaxStanding], and returns the applied delta.</summary>
        public static int Adjust(CampaignProfile profile, string factionId, int delta)
        {
            var descriptor = Find(factionId);
            if (profile == null || descriptor == null || delta == 0)
                return 0;
            EnsureInitialized(profile);
            var before = profile.FactionStanding[descriptor.FactionId];
            var after = Clamp((long)before + delta);
            profile.FactionStanding[descriptor.FactionId] = after;
            return after - before;
        }

        /// <summary>
        /// Of several factions that are after the player it is not always the worst enemy that comes: one time in three
        /// it is another one of them.
        /// </summary>
        public static string PickAmongHunters(CampaignProfile profile, string worst, int seed)
        {
            var others = All.Where(f => f.FactionId != worst && GetFieldStanding(profile, f.FactionId) <= ForcedSiegeHostilityThreshold).ToList();
            var roll = seed >> 8 & 0xFFFF;
            return string.IsNullOrEmpty(worst) || others.Count == 0 || roll % 3 != 0 ? worst : others[roll / 3 % others.Count].FactionId;
        }

        /// <summary>
        /// Whose men the attackers of a siege are: the faction it was announced for, else the one that likes the player
        /// least, even if that is not hostile. Ties go by seed.
        /// </summary>
        public static string PickSiegeCrew(CampaignProfile profile, string announcedFactionId, int seed)
        {
            if (IsKnownFaction(announcedFactionId))
                return Find(announcedFactionId).FactionId;
            var standings = new int[All.Count];
            for (var i = 0; i < All.Count; i++)
                standings[i] = profile != null ? GetFieldStanding(profile, All[i].FactionId) : All[i].DefaultStanding;
            var lowest = int.MaxValue;
            foreach (var standing in standings)
                lowest = Math.Min(lowest, standing);
            var tied = new List<string>();
            for (var i = 0; i < All.Count; i++)
            {
                if (standings[i] == lowest)
                    tied.Add(All[i].FactionId);
            }
            return tied[(int)(unchecked((uint)seed) % (uint)tied.Count)];
        }

        /// <summary>
        /// Picks the faction with the lowest negative standing, breaking ties deterministically by seed.
        /// Returns empty string and lowestStanding = 0 when no faction is hostile.
        /// </summary>
        public static string PickMostHostileFaction(CampaignProfile profile, int seed, out int lowestStanding)
        {
            lowestStanding = 0;
            if (profile == null)
                return string.Empty;

            var tied = new List<string>();
            for (var i = 0; i < All.Count; i++)
            {
                var id = All[i].FactionId;
                var standing = GetFieldStanding(profile, id);
                if (standing >= 0)
                    continue;
                if (tied.Count == 0 || standing < lowestStanding)
                {
                    lowestStanding = standing;
                    tied.Clear();
                    tied.Add(id);
                }
                else if (standing == lowestStanding)
                {
                    tied.Add(id);
                }
            }

            if (tied.Count == 0)
                return string.Empty;
            var index = (int)(unchecked((uint)seed) % (uint)tied.Count);
            return tied[index];
        }

        public static string FormatStanceLabel(FactionStance stance)
        {
            switch (stance)
            {
                case FactionStance.Hostile: return "HOSTILE";
                case FactionStance.Friendly: return "FRIENDLY";
                default: return "NEUTRAL";
            }
        }

        public static int Clamp(long value)
        {
            if (value < MinStanding)
                return MinStanding;
            if (value > MaxStanding)
                return MaxStanding;
            return (int)value;
        }
    }
}
