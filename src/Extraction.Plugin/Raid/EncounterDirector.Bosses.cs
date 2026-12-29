using System.Collections.Generic;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>One boss of this raid, for the map. Stays in the list when he is dead.</summary>
    internal sealed class BossRecord
    {
        internal string SpawnId = string.Empty;
        internal string Name = string.Empty;
        /// <summary>Where he was when the raid began.</summary>
        internal Vector3 Post;
        /// <summary>The rolled one, which contracts ask for.</summary>
        internal bool IsTarget;
        internal bool Dead;
    }

    public sealed partial class EncounterDirector
    {
        private readonly List<BossRecord> _bosses = new List<BossRecord>();

        /// <summary>In the order in which they were placed. Never sorted: the letters on the map go by it.</summary>
        internal IReadOnlyList<BossRecord> Bosses
        {
            get { return _bosses; }
        }

        private void NoteBoss(RaidEncounterIdentity identity, Vector3 post)
        {
            _bosses.Add(new BossRecord { SpawnId = identity.SpawnId, Name = identity.HvtName, Post = post, IsTarget = identity.IsHvt });
        }

        private void NoteBossDeath(RaidEncounterIdentity identity)
        {
            BossRecord record = _bosses.Find(one => one.SpawnId == identity.SpawnId);
            if (record != null)
                record.Dead = true;
        }
    }
}
