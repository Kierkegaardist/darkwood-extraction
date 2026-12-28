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
        /// <summary>This close to its landmark the player is told whose area it is.</summary>
        private const float AreaNoticeRadius = 750f;
        private const float AreaNoticePause = 180f;

        private struct PlacedArea
        {
            public RaidAreaConfig Area;
            public Vector3 Center;
        }

        private readonly List<PlacedArea> _areas = new List<PlacedArea>();
        private readonly HashSet<string> _notedLosses = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, float> _areaNoticeUntil = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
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
            _areaNoticeUntil.Clear();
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

        private void TickTerritory(float deltaTime)
        {
            _areaTimer += deltaTime;
            if (_areaTimer < AreaPollSeconds || _areas.Count == 0)
                return;
            _areaTimer = 0f;
            Vector3 player;
            float distance, until;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            RaidAreaConfig area = AreaAt(player, out distance);
            if (area == null || distance > AreaNoticeRadius)
                return;
            bool known = _areaNoticeUntil.TryGetValue(area.LandmarkId, out until) && Time.time < until;
            // Staying does not repeat it.
            _areaNoticeUntil[area.LandmarkId] = Time.time + AreaNoticePause;
            if (!known)
                PluginServices.Coordinator?.NotifyContractToast(area.DisplayName + ": " + WarPolicy.NameOf(area.Holder)
                    + (WarPolicy.IsContested(area.Holder, area.Hold, area.Rival) && area.Rival != area.TakenFrom ? " VS " + WarPolicy.NameOf(area.Rival) : string.Empty)
                    + (area.TakenFrom.Length > 0 ? ", TAKEN FROM " + WarPolicy.NameOf(area.TakenFrom) : string.Empty));
        }
    }
}
