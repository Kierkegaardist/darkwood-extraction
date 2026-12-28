using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>The war over the sector's areas as this raid found it. Every point belongs to the nearest area.</summary>
    public sealed partial class EncounterDirector
    {
        private const float AreaPollSeconds = 0.5f;
        /// <summary>The next area has to be this much nearer, so that nobody changes areas by standing on the line.</summary>
        private const float AreaBorder = 200f;
        /// <summary>Back in an area sooner than this the player is not told again.</summary>
        private const float AreaNoticePause = 45f;

        private struct PlacedArea
        {
            public RaidAreaConfig Area;
            public Vector3 Center;
        }

        private readonly List<PlacedArea> _areas = new List<PlacedArea>();
        private readonly HashSet<string> _notedLosses = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, float> _areaLeftAt = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private float _areaTimer;

        private void InitTerritory()
        {
            foreach (RaidAreaConfig area in _raid.Territory ?? new List<RaidAreaConfig>())
            {
                float x, y, z;
                if (area != null && _raid.IsBase && FactionCompound.Current != null)
                    _areas.Add(new PlacedArea { Area = area, Center = FactionCompound.Current.Center });
                else if (area != null && _sector.TryGetLandmarkPosition(area.LandmarkId, out x, out y, out z))
                    _areas.Add(new PlacedArea { Area = area, Center = new Vector3(x, 0f, z) });
            }

            int expected = _raid.Territory != null ? _raid.Territory.Count : 0;
            _diagnostics?.RecordCheck("encounters", "territory", _areas.Count == expected, _areas.Count + "/" + expected + " areas; "
                + string.Join(", ", _areas.Select(one => one.Area.DisplayName + "=" + WarPolicy.NameOf(one.Area.Holder) + " " + one.Area.Hold
                    + (one.Area.Rival.Length > 0 ? " vs " + WarPolicy.NameOf(one.Area.Rival) : string.Empty)).ToArray()));
        }

        private void CleanupTerritory()
        {
            CleanupBattlefields();
            _areas.Clear();
            _notedLosses.Clear();
            _areaLeftAt.Clear();
            Here = null;
            _areaTimer = 0f;
        }

        private RaidAreaConfig AreaAt(Vector3 position, out float distance)
        {
            RaidAreaConfig nearest = null;
            distance = float.MaxValue;
            foreach (PlacedArea one in _areas)
            {
                float away = RaidWorldUtil.FlatDistance(one.Center, position);
                if (away >= distance)
                    continue;
                distance = away;
                nearest = one.Area;
            }

            return nearest;
        }

        /// <summary>The faction that holds the area, or the sector's own where mutants or nobody do.</summary>
        internal string HumanHolderAt(Vector3 position)
        {
            float distance;
            RaidAreaConfig area = AreaAt(position, out distance);
            FactionDescriptor holder = area != null ? FactionStandingPolicy.Find(area.Holder) : null;
            return holder != null ? holder.FactionId : _homeFactionId;
        }

        /// <summary>Counts one of the dead for the area he fell in, whoever killed him.</summary>
        internal void NoteLoss(RaidEncounterIdentity identity)
        {
            // Bosses fight for themselves, and whoever the night sends comes from nowhere.
            if (_raid == null || identity == null || identity.SessionGenerationId != _sessionId || identity.IsHvt || identity.IsRenegade
                || identity.IsTeammate || identity.IsResident || identity.Origin == EncounterOrigin.HvtBoss || identity.Origin == EncounterOrigin.HvtGuard
                || identity.Origin == EncounterOrigin.NightPursuit || !_notedLosses.Add(identity.SpawnId))
                return;
            Add(CapturedFacts.AreaLosses, AreaKey(identity));
        }

        /// <summary>For jobs. Whoever the player kills in the area counts, also one sent by the night.</summary>
        private void NoteAreaKill(RaidEncounterIdentity identity)
        {
            string key = AreaKey(identity);
            if (key == null)
                return;
            Add(CapturedFacts.AreaKills, key);
            RadioCall job = PluginServices.Coordinator?.CurrentProfile?.War?.Calls.Find(c => c.Accepted && c.Kind == RadioCallKind.Kill
                && string.Equals(c.SectorId, _raid.SectorId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(WarPolicy.LossKey(c.LandmarkId, c.Enemy), key, StringComparison.OrdinalIgnoreCase));
            if (job == null)
                return;
            int done = job.Done + CapturedFacts.AreaKills[key];
            if (done <= job.Amount)
                PluginServices.Coordinator?.NotifyContractToast("JOB, " + WarPolicy.NameOf(job.FactionId) + ": " + done + "/" + job.Amount);
        }

        private static void Add(Dictionary<string, int> counts, string key)
        {
            if (key == null)
                return;
            int before;
            counts.TryGetValue(key, out before);
            counts[key] = before + 1;
        }

        private string AreaKey(RaidEncounterIdentity identity)
        {
            FactionDescriptor faction = FactionStandingPolicy.Find(identity.FactionId);
            string side = faction != null ? faction.FactionId : identity.CategoryTag == RaidEncounterIdentity.MutantCategory ? WarPolicy.Mutants : string.Empty;
            float distance;
            RaidAreaConfig area = side.Length > 0 ? AreaAt(identity.transform.position, out distance) : null;
            return area != null ? WarPolicy.LossKey(area.LandmarkId, side) : null;
        }

        /// <summary>Where the player is, for the notice and the map. Null before he is anywhere.</summary>
        internal AreaFacts Here { get; private set; }
        /// <summary>Goes up each time the player should be told that he is in another area.</summary>
        internal int Entered { get; private set; }

        private void TickTerritory(float deltaTime)
        {
            _areaTimer += deltaTime;
            if (_areaTimer < AreaPollSeconds || _areas.Count == 0)
                return;
            _areaTimer = 0f;
            Vector3 player;
            float distance;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            RaidAreaConfig area = AreaAt(player, out distance);
            if (Here != null && Here.Area != area && DistanceTo(Here.Area, player) - distance < AreaBorder)
                area = Here.Area;
            if (Here != null && Here.Area == area)
            {
                // It can change under him: the night comes, or he makes enemies.
                Here = FactsOf(area);
                _areaLeftAt[area.LandmarkId] = Time.time;
                return;
            }

            float left;
            bool fresh = !_areaLeftAt.TryGetValue(area.LandmarkId, out left) || Time.time - left > AreaNoticePause;
            Here = FactsOf(area);
            _areaLeftAt[area.LandmarkId] = Time.time;
            if (fresh)
                Entered++;
        }

        private float DistanceTo(RaidAreaConfig area, Vector3 position)
        {
            return RaidWorldUtil.FlatDistance(_areas.Find(one => one.Area == area).Center, position);
        }

        internal IEnumerable<AreaFacts> Areas()
        {
            return _areas.Select(one => FactsOf(one.Area));
        }

        private AreaFacts FactsOf(RaidAreaConfig area)
        {
            bool isFaction = FactionStandingPolicy.IsKnownFaction(area.Holder);
            FactionStance stance = isFaction ? GetLiveStance(area.Holder) : string.IsNullOrEmpty(area.Holder) ? FactionStance.Neutral : FactionStance.Hostile;
            bool night = PluginServices.Coordinator != null && PluginServices.Coordinator.LightPhase == LightPhase.Night;
            return new AreaFacts
            {
                Area = area, Center = _areas.Find(one => one.Area == area).Center, Stance = stance, IsHeld = !string.IsNullOrEmpty(area.Holder),
                Danger = TerritoryDanger.Of(area, _raid.ThreatTier, stance, night)
            };
        }
    }

    /// <summary>What the player gets to know about an area.</summary>
    internal sealed class AreaFacts
    {
        internal RaidAreaConfig Area;
        internal Vector3 Center;
        internal bool IsHeld;
        /// <summary>Hostile for mutants. Of no meaning where nobody holds it.</summary>
        internal FactionStance Stance;
        internal int Danger;

        internal bool IsContested
        {
            get { return WarPolicy.IsContested(Area.Holder, Area.Hold, Area.Rival); }
        }
    }
}
