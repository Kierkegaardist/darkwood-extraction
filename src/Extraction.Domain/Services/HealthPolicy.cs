using System;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// The player's health goes along between the hideout and the raids, as a share of the maximum. Only what heals
    /// heals: the med station, bandages, food and time.
    /// </summary>
    public static class HealthPolicy
    {
        /// <summary>Whoever got away with less still stands.</summary>
        public const float Least = 0.1f;
        /// <summary>After a death, a lost siege or an abandoned raid.</summary>
        public const float AfterLoss = 0.5f;

        public static float Clamp(float share)
        {
            return float.IsNaN(share) ? 1f : Math.Max(Least, Math.Min(1f, share));
        }

        public static float Of(CampaignProfile profile)
        {
            return Clamp(profile?.Hideout?.HealthShare ?? 1f);
        }

        /// <summary>A null share was not captured and changes nothing.</summary>
        public static void AfterRaid(HideoutState hideout, RunOutcomeKind outcome, float? share)
        {
            if (outcome == RunOutcomeKind.Extracted)
                hideout.HealthShare = Clamp(share ?? hideout.HealthShare);
            else if (outcome == RunOutcomeKind.KilledInAction || outcome == RunOutcomeKind.Abandoned)
                hideout.HealthShare = AfterLoss;
        }

        /// <summary>A null share was not captured and changes nothing.</summary>
        public static void AfterSiege(HideoutState hideout, SiegeOutcomeKind outcome, float? share)
        {
            if (outcome == SiegeOutcomeKind.Victory)
                hideout.HealthShare = Clamp(share ?? hideout.HealthShare);
            else if (outcome == SiegeOutcomeKind.Defeat)
                hideout.HealthShare = AfterLoss;
        }
    }
}
