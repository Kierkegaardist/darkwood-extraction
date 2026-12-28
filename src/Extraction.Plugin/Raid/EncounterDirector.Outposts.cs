using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>
    /// What a faction puts up in an area it holds firmly, and what is left of it where the area has just been taken.
    /// Whoever guards the area stays at the fire. Without guards it is cold.
    /// </summary>
    public sealed partial class EncounterDirector
    {
        private const int OutpostSeedSalt = 0x4F555450;
        private const float OutpostNear = 300f;
        private const float OutpostFar = 1300f;
        /// <summary>Where there is no room any closer.</summary>
        private const float OutpostFarthest = 2800f;
        private const float OutpostGuardReach = 700f;
        private const string OutpostTargetPrefix = "outpost/";
        private const float RestShare = 0.5f;
        /// <summary>From this much of full health on there is no need to rest.</summary>
        private const float RestBelow = 0.95f;
        private const int OutpostTries = 160;
        private const float OutpostSpacing = 1200f;
        private const float OutpostWatchNear = 330f;
        private const float OutpostWatchFar = 480f;

        private const float OutpostPromptSeconds = 0.4f;
        private float _outpostTimer;

        /// <summary>By landmark.</summary>
        private readonly Dictionary<string, RaidCamp> _outposts = new Dictionary<string, RaidCamp>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RaidCamp> _ruins = new Dictionary<string, RaidCamp>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Before anybody is placed. It has a random stream of its own.</summary>
        private void BuildOutposts(Vector3 spawn, int worldSeed)
        {
            if (_raid.IsBase || _areas.Count == 0)
                return;
            System.Random before = _rng;
            _rng = new System.Random(worldSeed ^ OutpostSeedSalt);
            List<string> placed = new List<string>();
            try
            {
                List<Vector3> obstacles = null;
                foreach (PlacedArea one in _areas)
                {
                    bool ruin = WarPolicy.LeavesRuin(one.Area);
                    if (!ruin && !WarPolicy.HasOutpost(one.Area))
                        continue;
                    string owner = ruin ? WarPolicy.RuinOf(one.Area) : one.Area.Holder;
                    Vector3 fire;
                    obstacles = obstacles ?? FindObstacles();
                    if (!TryFindOutpostSite(one.Center, spawn, obstacles, OutpostFar, out fire) && !TryFindOutpostSite(one.Center, spawn, obstacles, OutpostFarthest, out fire))
                    {
                        placed.Add(one.Area.LandmarkId + "=no room");
                        continue;
                    }

                    List<Vector3> watchSpots = new List<Vector3>();
                    Vector3 watch;
                    for (int i = 0; i < 3 && !ruin; i++)
                    {
                        if (TryFindSpot(fire, OutpostWatchNear, OutpostWatchFar, spawn, MinPoiDistanceFromSpawn, null, 0f, 10, out watch))
                            watchSpots.Add(watch);
                    }

                    bool manned = !ruin && _sitePlan.Exists(entry => entry.Kind == SiteEncounterKind.Defenders && IsGarrison(entry.Defenders, one.Area));
                    RaidCamp camp = new RaidCamp(WarPolicy.NameOf(owner), owner, fire, watchSpots, new System.Random(_rng.Next()));
                    camp.Build(_diagnostics, false, manned, ruin);
                    (ruin ? _ruins : _outposts)[one.Area.LandmarkId] = camp;
                    if (!ruin)
                        camp.Prompt = AddOutpostPrompt(one.Area.LandmarkId, owner, fire);
                    placed.Add(one.Area.LandmarkId + "=" + WarPolicy.NameOf(owner) + (ruin ? " ruin" : manned ? " manned" : " empty")
                        + " at " + Mathf.RoundToInt(fire.x) + "," + Mathf.RoundToInt(fire.z));
                }
            }
            finally
            {
                _rng = before;
            }

            _diagnostics?.RecordCheck("encounters", "outposts", true, placed.Count + "; " + string.Join(", ", placed.ToArray()));
        }

        /// <summary>The defenders of the area who are of the faction that holds it, and not those of its rival.</summary>
        private static bool IsGarrison(PoiDefenderGroupConfig group, RaidAreaConfig area)
        {
            return group != null && string.Equals(group.LandmarkId, area.LandmarkId, StringComparison.OrdinalIgnoreCase)
                && group.FactionId.Length > 0 && string.Equals(group.FactionId, area.Holder, StringComparison.OrdinalIgnoreCase);
        }

        private RaidCamp OutpostOf(PoiDefenderGroupConfig group)
        {
            RaidCamp camp;
            return _outposts.TryGetValue(group.LandmarkId, out camp) && _areas.Exists(one => IsGarrison(group, one.Area)) ? camp : null;
        }

        private int ManOutpost(RaidCamp camp, PoiDefenderGroupConfig config, int count, string factionId)
        {
            List<global::Character> men = new List<global::Character>();
            for (int seat = 0; seat < Math.Min(count, RaidCamp.SeatCount); seat++)
            {
                List<string> models = config.Prefabs.Count == 0 ? config.Prefabs : new List<string> { config.Prefabs[seat % config.Prefabs.Count] };
                if (SpawnGroup(camp.SeatPosition(seat), models, 1, 1, config.GroupId, EncounterOrigin.PoiDefender, config.DropTierId, true,
                    config.RangedArmed, config.RangedArchetype, factionId) == 0)
                    continue;
                camp.AddResident(_lastGroup[0]);
                men.AddRange(_lastGroup);
            }

            _lastGroup = men;
            return men.Count;
        }

        private bool TryFindOutpostSite(Vector3 center, Vector3 spawn, List<Vector3> obstacles, float far, out Vector3 fire)
        {
            fire = Vector3.zero;
            int fewest = int.MaxValue;
            for (int i = 0; i < OutpostTries && fewest > 0; i++)
            {
                Vector3 candidate = Around(center, OutpostNear, far);
                if (!IsUsable(candidate, spawn) || RaidWorldUtil.FlatDistance(candidate, spawn) < MinPoiDistanceFromSpawn
                    || !IsClearOfHvt(candidate, MinPoiDistanceFromHvt) || !IsClearOfExtracts(candidate, MinPoiDistanceFromExtracts)
                    || _outposts.Values.Concat(_ruins.Values).Any(other => RaidWorldUtil.FlatDistance(other.Fire, candidate) < OutpostSpacing)
                    || obstacles.Exists(one => RaidWorldUtil.FlatDistance(one, candidate) < CampCoreRadius) || !IsOpenGround(candidate))
                    continue;
                int count = obstacles.FindAll(one => RaidWorldUtil.FlatDistance(one, candidate) < CampClearRadius).Count;
                if (count >= fewest)
                    continue;
                fewest = count;
                fire = candidate;
            }

            return fewest < int.MaxValue;
        }

        private ExtractionInteractable AddOutpostPrompt(string landmarkId, string owner, Vector3 fire)
        {
            GameObject proxy = new GameObject("ExtractionOutpost");
            proxy.transform.position = global::Core.getYPos(fire, global::PosType.objects, false);
            return RaidWorldUtil.MakeInteractable(proxy, WarPolicy.NameOf(owner) + " OUTPOST", InteractionKind.Outpost, OutpostTargetPrefix + landmarkId, _sessionId,
                OutpostAction.None.ToString());
        }

        private enum OutpostAction
        {
            None,
            Rest,
            Reinforce,
            Burn
        }

        /// <summary>What the player can do at the fire now. Friends help each other as long as somebody is there; friends' camps burn only for a job.</summary>
        private OutpostAction ActionAt(RaidCamp camp, RaidAreaConfig area)
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            if (camp.Burned || profile == null)
                return OutpostAction.None;
            bool member = DiplomacyPolicy.IsMember(profile.War, area.Holder), hostile = IsFactionHostile(area.Holder);
            RadioCall job = OutpostJob();
            if (!member && job != null && string.Equals(job.LandmarkId, area.LandmarkId, StringComparison.OrdinalIgnoreCase) && string.Equals(job.Enemy, area.Holder, StringComparison.OrdinalIgnoreCase))
                return OutpostAction.Burn;
            if (!hostile && (member || FactionStandingPolicy.IsFriendly(profile, area.Holder)))
            {
                if (camp.GuardsWithin(OutpostGuardReach) == 0)
                    return OutpostAction.None;
                global::Player player = global::Player.Instance;
                if (!camp.Rested && player != null && player.health < player.maxHealth * RestBelow)
                    return OutpostAction.Rest;
                return camp.Reinforced ? OutpostAction.None : OutpostAction.Reinforce;
            }

            return member ? OutpostAction.None : OutpostAction.Burn;
        }

        private static string PromptOf(OutpostAction action, string owner, string push)
        {
            switch (action)
            {
                case OutpostAction.Rest: return "REST: +" + Mathf.RoundToInt(RestShare * 100f) + "% HP";
                case OutpostAction.Reinforce: return "REINFORCE " + WarPolicy.NameOf(owner) + ": " + WarPolicy.ReinforceCost + " CR, " + push;
                default: return "BURN " + WarPolicy.NameOf(owner) + " OUTPOST";
            }
        }

        /// <summary>What the men go for if the player pays now.</summary>
        private string PushText(RaidAreaConfig area)
        {
            string sector = PluginServices.Coordinator?.CurrentProfile?.ActiveRun?.SectorId ?? string.Empty;
            WarArea target = WarPolicy.PushTarget(PluginServices.Coordinator?.CurrentProfile, PluginServices.Catalog, sector, area.LandmarkId, area.Holder, WarPolicy.CountReinforced(CapturedFacts, area.Holder));
            if (target == null)
                return string.Empty;
            string name = (PluginServices.Catalog.FindRaid(sector)?.Territory.Find(one => string.Equals(one.LandmarkId, target.LandmarkId, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? target.LandmarkId).ToUpperInvariant();
            return string.Equals(target.Holder, area.Holder, StringComparison.OrdinalIgnoreCase) ? name + " HOLD +" + WarPolicy.HoldGainedReinforced : "ATTACK " + name;
        }

        private void Rest(RaidCamp camp)
        {
            global::Player player = global::Player.Instance;
            float before = player.health;
            player.setHealth(Mathf.Min(player.maxHealth, before + player.maxHealth * RestShare));
            camp.Rested = true;
            PluginServices.Coordinator?.NotifyContractToast("HP +" + Mathf.RoundToInt((player.health - before) / player.maxHealth * 100f) + "%");
        }

        private void Reinforce(RaidCamp camp, RaidAreaConfig area)
        {
            long credits = (long)(PluginServices.Coordinator?.CurrentProfile?.Credits ?? 0) + CapturedFacts.TradeCredits;
            if (credits < WarPolicy.ReinforceCost)
            {
                PluginServices.Coordinator?.NotifyContractToast("NEED " + WarPolicy.ReinforceCost + " CR, HAVE " + credits);
                return;
            }

            string push = PushText(area);
            AddTradeCredits(-WarPolicy.ReinforceCost, null);
            string key = WarPolicy.LossKey(area.LandmarkId, area.Holder);
            bool first = !CapturedFacts.ReinforcedOutposts.Exists(one => one.EndsWith("|" + area.Holder, StringComparison.OrdinalIgnoreCase));
            CapturedFacts.ReinforcedOutposts.Add(key);
            camp.Reinforced = true;
            PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(area.Holder) + " REINFORCED: -" + WarPolicy.ReinforceCost + " CR\n" + push
                + (first ? ", REP +" + WarPolicy.StandingPerReinforcedRaid : string.Empty));
        }

        internal void OnOutpostInteracted(long sessionGenerationId, string targetId)
        {
            string landmarkId = (targetId ?? string.Empty).StartsWith(OutpostTargetPrefix, StringComparison.Ordinal) ? targetId.Substring(OutpostTargetPrefix.Length) : string.Empty;
            RaidCamp camp;
            PlacedArea place = _areas.Find(one => one.Area != null && string.Equals(one.Area.LandmarkId, landmarkId, StringComparison.OrdinalIgnoreCase));
            if (sessionGenerationId != _sessionId || !RaidWorldUtil.IsPlayerAlive() || place.Area == null || !_outposts.TryGetValue(landmarkId, out camp) || camp.Burned)
                return;
            string owner = place.Area.Holder;
            switch (ActionAt(camp, place.Area))
            {
                case OutpostAction.None:
                    return;
                case OutpostAction.Rest:
                    Rest(camp);
                    return;
                case OutpostAction.Reinforce:
                    Reinforce(camp, place.Area);
                    return;
            }

            int guards = camp.GuardsWithin(OutpostGuardReach);
            if (guards > 0)
            {
                PluginServices.Coordinator?.NotifyContractToast("GUARDS ALIVE: " + guards);
                return;
            }

            camp.Burn(_diagnostics);
            CapturedFacts.BurnedOutposts.Add(WarPolicy.LossKey(landmarkId, owner));
            bool job = OutpostJob() != null;
            PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(owner) + " OUTPOST BURNED\nHOLD -" + WarPolicy.HoldLostWithOutpost + ", REP -" + DiplomacyPolicy.StandingLostPerOutpost
                + (job && IsJobDone() ? "\nJOB DONE: PAID ON EXTRACT" : string.Empty));
            if (IsSeen(camp.Fire, owner))
                ProvokeFaction(owner, "OUTPOST BURNED", camp.Fire, BaseReach);
        }

        private RadioCall OutpostJob()
        {
            return _raid == null ? null : PluginServices.Coordinator?.CurrentProfile?.War?.Calls.Find(c => c.Accepted && c.Kind == RadioCallKind.Burn && c.Done < c.Amount
                && string.Equals(c.SectorId, _raid.SectorId, StringComparison.OrdinalIgnoreCase));
        }

        private bool IsJobDone()
        {
            RadioCall job = OutpostJob();
            return job != null && WarPolicy.IsBurned(CapturedFacts, job.LandmarkId, job.Enemy);
        }

        /// <summary>For the display, or null: where the outpost is that somebody wants burned.</summary>
        internal string OutpostText
        {
            get
            {
                RadioCall job = _outposts.Count == 0 ? null : OutpostJob();
                RaidCamp camp;
                Vector3 player;
                if (job == null || !_outposts.TryGetValue(job.LandmarkId, out camp) || !RaidWorldUtil.TryGetPlayerPosition(out player))
                    return null;
                return camp.Burned ? WarPolicy.NameOf(job.Enemy) + " OUTPOST BURNED: EXTRACT"
                    : "BURN " + WarPolicy.NameOf(job.Enemy) + " OUTPOST " + CompassOf(camp.Fire - player) + ": " + Mathf.RoundToInt(RaidWorldUtil.FlatDistance(camp.Fire, player) / 20f) + "m";
            }
        }

        private void TickOutposts(float deltaTime)
        {
            foreach (RaidCamp camp in _outposts.Values)
                camp.Tick(deltaTime);
            _outpostTimer -= deltaTime;
            if (_outpostTimer > 0f)
                return;
            _outpostTimer = OutpostPromptSeconds;
            foreach (PlacedArea one in _areas)
            {
                RaidCamp camp;
                if (one.Area == null || !_outposts.TryGetValue(one.Area.LandmarkId, out camp) || camp.Prompt == null)
                    continue;
                OutpostAction action = ActionAt(camp, one.Area);
                if (camp.Prompt.gameObject.activeSelf != (action != OutpostAction.None))
                    camp.Prompt.gameObject.SetActive(action != OutpostAction.None);
                camp.Prompt.PromptText = PromptOf(action, one.Area.Holder, action == OutpostAction.Reinforce ? PushText(one.Area) : string.Empty);
            }
        }

        private void RemoveOutposts()
        {
            foreach (RaidCamp camp in _outposts.Values.Concat(_ruins.Values))
                camp.Remove();
            _outposts.Clear();
            _ruins.Clear();
        }
    }
}
