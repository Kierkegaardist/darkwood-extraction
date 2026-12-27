using DarkwoodExtraction.Domain.Services;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>
    /// Heavy fire keeps a man of the team behind his cover: rounds from two sides, or a burst. Against a single gunman he fires in
    /// turns with him, and keeping down would gain him nothing.
    /// </summary>
    internal sealed partial class TeamDirector
    {
        private const float DuckSeconds = 1.6f;
        private const float CrossfireSeconds = 2.5f;
        private const float BurstGapSeconds = 0.6f;
        /// <summary>The higher his rank, the sooner he is out again.</summary>
        private const float DuckLessPerRank = 0.2f;
        private const float DuckWidth = 60f;
        private const float DuckReach = 800f;
        private const float MostDucked = 4f;
        private const float BraveSeconds = 5f;

        /// <summary>An enemy has fired.</summary>
        internal static void OnEnemyShot(Character shooter, Vector3 from, Vector3 way)
        {
            if (shooter == null || TeamMate.All.Count == 0)
                return;
            way.y = 0f;
            way.Normalize();
            foreach (TeamMate mate in TeamMate.All)
            {
                if (mate == null || !mate.IsUp || mate.Down || mate.Lying || !mate.AimsGun || Suppresses(mate) || !shooter.attacksFaction(mate.Character.faction))
                    continue;
                Vector3 to = Flat(mate.transform.position - from);
                float along = Vector3.Dot(to, way);
                if (along > 0f && along < DuckReach && (to - way * along).magnitude < DuckWidth && IsHeavy(mate, shooter))
                    Duck(mate);
            }
        }

        private static bool IsHeavy(TeamMate mate, Character shooter)
        {
            float gap = Time.time - mate.LastNearMissAt;
            bool isHeavy = gap < (mate.LastNearMissBy == shooter ? BurstGapSeconds : CrossfireSeconds);
            mate.LastNearMissAt = Time.time;
            mate.LastNearMissBy = shooter;
            return isHeavy;
        }

        private static void Duck(TeamMate mate)
        {
            float now = Time.time;
            if (now < mate.BraveUntil)
                return;
            if (now > mate.DucksUntil)
            {
                mate.DucksSince = now;
                // He looks for cover at once if he has none.
                mate.NextPeekAt = Mathf.Min(mate.NextPeekAt, now);
            }

            if (now - mate.DucksSince > MostDucked)
            {
                mate.BraveUntil = now + BraveSeconds;
                return;
            }

            bool wasPinned = mate.IsPinned;
            mate.DucksUntil = now + Mathf.Max(0.3f, DuckSeconds - DuckLessPerRank * TeamPolicy.RankOf(Config, mate.Person));
            if (!wasPinned && mate.IsPinned)
                mate.Say("PINNED", ReportSeconds);
        }
    }
}
