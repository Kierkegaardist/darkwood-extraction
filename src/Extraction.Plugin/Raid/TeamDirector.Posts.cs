using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using PosType = global::PosType;

    /// <summary>Gunmen who defend the house from behind sandbags.</summary>
    internal sealed partial class TeamDirector
    {
        private const int WindowTag = 4;
        private const int BarricadedTag = 5;
        /// <summary>For each step, in thousandths of a unit.</summary>
        private const int WindowPenalty = 400000;
        private const float PostReach = 60f;
        private const float PostLeash = 160f;
        /// <summary>He does not run to sandbags that someone is about to reach.</summary>
        private const float PostThreatDistance = 380f;
        private const float PostHoldDistance = 170f;
        private const float PostOrderReach = 110f;
        private const float PostOverrunDistance = 260f;
        private const float PostFacingBonus = 600f;
        private const float PostStayBonus = 600f;
        private const float PostWalkSeconds = 25f;

        private static List<FiringPost> FiringPosts()
        {
            return PluginServices.Furniture?.Barricades.Posts() ?? new List<FiringPost>();
        }

        private const float BonusSeconds = 3f;
        private static RoomKind _houseBonus = new RoomKind();
        private static List<HouseRoom> _workingRooms = new List<HouseRoom>();
        private static float _nextBonusAt = float.NegativeInfinity;

        /// <summary>What the rooms at home give the men, looked up every few seconds.</summary>
        private static RoomKind HouseBonus
        {
            get
            {
                LookAtRooms();
                return _houseBonus;
            }
        }

        /// <summary>The rooms at home whose furniture is complete.</summary>
        private static List<HouseRoom> WorkingRooms
        {
            get
            {
                LookAtRooms();
                return _workingRooms;
            }
        }

        private static void LookAtRooms()
        {
            if (Time.time < _nextBonusAt && Time.time >= _nextBonusAt - BonusSeconds)
                return;
            _nextBonusAt = Time.time + BonusSeconds;
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            _houseBonus = HideoutRoomPolicy.BonusOf(PluginServices.Catalog.Furniture, profile);
            _workingRooms = HideoutRoomPolicy.RoomsOf(PluginServices.Catalog.Furniture, profile).FindAll(room => room.Works);
        }

        private static bool IsTaken(FiringPost post, TeamMate except)
        {
            return TeamMate.All.Any(one => one != null && one != except && one.IsUp && !one.Down && one.PostId == post.Id);
        }

        private static bool IsAtPost(TeamMate mate)
        {
            return mate.PostId != null && RaidWorldUtil.FlatDistance(mate.transform.position, mate.Spot) < PostReach;
        }

        /// <summary>His aim is better there, but only there, and only as long as the sandbags stand.</summary>
        private static void TickPost(TeamMate mate)
        {
            FiringPost post = mate.PostId != null ? FiringPosts().Find(one => one.Id == mate.PostId) : null;
            if (mate.PostId != null && post == null)
            {
                mate.PostId = null;
                mate.NextErrandAt = 0f;
            }

            bool rests = post != null && IsAtPost(mate);
            mate.Steady(100 - (100 - (rests ? post.Definition.Aim : 0)) * (100 - HouseBonus.Aim) / 100);
            if (rests)
                mate.PostSince = Time.time;
        }

        /// <summary>
        /// At home he rather takes the door, as he easily gets stuck in a window, unless it is a long way around. He does
        /// not break barricades.
        /// </summary>
        private static void KeepToDoors(TeamMate mate)
        {
            if (mate.Seeker == null)
                mate.Seeker = mate.GetComponent<Seeker>();
            if (mate.Seeker == null)
                return;
            mate.Seeker.traversableTags &= ~(1 << BarricadedTag);
            mate.Seeker.tagPenalties[WindowTag] = WindowPenalty;
        }

        /// <summary>
        /// The post that faces the enemies and is not far. Before they come, the men spread over all of them. False if he
        /// is better off in the house.
        /// </summary>
        private static bool TryTakePost(TeamMate mate, IReadOnlyList<Character> hostiles)
        {
            // He has not found a way there.
            if (mate.PostId != null && !IsAtPost(mate) && Time.time - mate.PostSince > PostWalkSeconds)
            {
                mate.LostPosts.Add(mate.PostId);
                mate.PostId = null;
            }

            FiringPost best = null;
            float bestCost = float.PositiveInfinity;
            if (mate.HasLoadedGun && !mate.Hurt)
            {
                Vector3 here = mate.transform.position;
                List<Vector3> enemies = (hostiles ?? new List<Character>()).Where(one => one != null && one.alive).Select(one => one.transform.position).ToList();
                foreach (FiringPost post in FiringPosts())
                {
                    if (mate.LostPosts.Contains(post.Id) || IsTaken(post, mate) || IsOverrun(post, enemies))
                        continue;
                    float walk = RaidWorldUtil.FlatDistance(here, post.Stand);
                    float cost = walk;
                    if (enemies.Count > 0)
                    {
                        float closest = enemies.Min(one => RaidWorldUtil.FlatDistance(one, post.Stand));
                        // They would be there before him.
                        if (walk > PostReach && (walk > closest * 1.2f || closest < PostThreatDistance))
                            continue;
                        bool faces = enemies.Exists(one => Vector3.Angle(post.Front, new Vector3(one.x - post.Center.x, 0f, one.z - post.Center.z)) < post.Definition.Angle * 0.5f);
                        cost = walk * 0.5f + closest - (faces ? PostFacingBonus : 0f);
                    }

                    if (mate.PostId == post.Id)
                        cost -= PostStayBonus;
                    if (cost >= bestCost || !Core.canWalkFromTo(here, post.Stand))
                        continue;
                    bestCost = cost;
                    best = post;
                }
            }

            if (best == null)
            {
                mate.PostId = null;
                return false;
            }

            ManPost(mate, best);
            return true;
        }

        private const float StationReach = 350f;
        private const float StationStuckSeconds = 12f;
        private const float StationProgress = 90f;

        private static Vector3 StationPoint(HomeStation station)
        {
            return new Vector3(station.X, Core.getYpos(PosType.character, false), station.Z);
        }

        /// <summary>Goes to where the player has posted him and stays there. False without a post, or if he cannot hold it.</summary>
        private static bool TryKeepStation(TeamMate mate, IReadOnlyList<Character> hostiles)
        {
            HomeStation station = mate.LostStation ? null
                : TeamPolicy.StationOf(PluginServices.Catalog.Furniture, PluginServices.Coordinator?.CurrentProfile, mate.Person);
            bool had = mate.AtStation;
            mate.AtStation = false;
            if (station == null)
                return false;
            Vector3 spot = StationPoint(station);
            Vector3 here = mate.transform.position;
            // Outside he only stays for as long as he can fight there.
            if (!IsInside(spot) && mate.Hurt)
                return false;
            float away = RaidWorldUtil.FlatDistance(here, spot);
            // Time that he spends fighting on the way does not count, and neither does a long way around.
            bool busy = Time.time - mate.StationTick > 2f * DefendTickSeconds;
            mate.StationTick = Time.time;
            if (!had || busy || away < PostReach || RaidWorldUtil.FlatDistance(here, mate.StationFrom) > StationProgress)
            {
                mate.StationSince = Time.time;
                mate.StationFrom = here;
            }
            else if (Time.time - mate.StationSince > StationStuckSeconds)
            {
                mate.LostStation = true;
                return false;
            }

            List<Vector3> enemies = (hostiles ?? new List<Character>()).Where(one => one != null && one.alive).Select(one => one.transform.position).ToList();
            FiringPost post = FiringPosts().Find(one => RaidWorldUtil.FlatDistance(one.Stand, spot) < PostReach);
            if (post != null && mate.HasLoadedGun)
            {
                if (IsOverrun(post, enemies))
                    return false;
                mate.AtStation = true;
                ManPost(mate, post);
                return true;
            }

            mate.AtStation = true;
            mate.PostId = null;
            Vector3 front = Quaternion.Euler(0f, station.Yaw, 0f) * Vector3.forward;
            Vector3 near = enemies.OrderBy(one => RaidWorldUtil.FlatDistance(one, spot)).FirstOrDefault();
            mate.View = enemies.Count > 0 && RaidWorldUtil.FlatDistance(near, spot) < StationReach ? near - spot : front;
            if (RaidWorldUtil.FlatDistance(mate.Spot, spot) >= 1f)
            {
                mate.Spot = spot;
                mate.Settled = false;
            }
            return true;
        }

        /// <summary>Someone is close by who did not come from the front.</summary>
        private static bool IsOverrun(FiringPost post, List<Vector3> enemies)
        {
            return enemies.Exists(one => RaidWorldUtil.FlatDistance(one, post.Stand) < PostOverrunDistance && !post.Faces(one));
        }

        private static void ManPost(TeamMate mate, FiringPost post)
        {
            mate.View = post.Front;
            if (mate.PostId == post.Id && RaidWorldUtil.FlatDistance(mate.Spot, post.Stand) < 1f)
                return;
            mate.PostId = post.Id;
            mate.PostSince = Time.time;
            mate.Spot = post.Stand;
            mate.Settled = false;
        }

        /// <summary>The closest gunman mans the sandbags the player points at. Null if there are none, or nobody can shoot.</summary>
        private TeamMate OrderToPost(Vector3 point)
        {
            if (!_siege)
                return null;
            FiringPost post = FiringPosts().Where(one => Mathf.Min(RaidWorldUtil.FlatDistance(one.Center, point), RaidWorldUtil.FlatDistance(one.Stand, point)) < PostOrderReach)
                .OrderBy(one => RaidWorldUtil.FlatDistance(one.Center, point)).FirstOrDefault();
            TeamMate gunner = post == null ? null : Ordered().Where(one => one.HasLoadedGun).OrderBy(one => RaidWorldUtil.FlatDistance(one.transform.position, post.Stand)).FirstOrDefault();
            if (gunner == null)
                return null;
            foreach (TeamMate other in _mates.Where(one => one != null && one != gunner && one.PostId == post.Id))
            {
                other.PostId = null;
                other.NextErrandAt = 0f;
            }

            EndBreakOff(gunner);
            gunner.Container = null;
            gunner.Order = MateOrder.Go;
            ManPost(gunner, post);
            gunner.Settled = false;
            return gunner;
        }

        /// <summary>A guard on his round stands at the sandbags of that side instead of in the open.</summary>
        private static bool TryFindPostNear(Rect house, int corner, out FiringPost post)
        {
            post = FiringPosts().Find(one => !IsInside(one.Stand)
                && Enumerable.Range(0, Posts).OrderBy(i => RaidWorldUtil.FlatDistance(PostAt(house, i), one.Stand)).First() == corner);
            return post != null;
        }
    }
}
