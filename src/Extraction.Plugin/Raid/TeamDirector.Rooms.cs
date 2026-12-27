using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Core = global::Core;
    using PosType = global::PosType;
    using Random = UnityEngine.Random;

    /// <summary>What the men do in the rooms the player has furnished: meals in the kitchen, and work in the others.</summary>
    internal sealed partial class TeamDirector
    {
        private const string ControlId = "control";
        private const string StoreId = "store";
        private const string StoreErrand = "SORTING STORAGE";

        /// <summary>By how much rather he sits in a room that works.</summary>
        private const float RoomPull = 0.4f;
        private const float RoomErrandChance = 0.35f;
        private const float RoomErrandReach = 110f;
        private const float TendChance = 0.75f;

        private const float FirstMealSeconds = 40f;
        private const float MinMealPauseSeconds = 240f;
        private const float MaxMealPauseSeconds = 420f;
        /// <summary>Nobody can come right now: so long until the next try.</summary>
        private const float MealRetrySeconds = 30f;
        private const float MealSeconds = 75f;
        /// <summary>For so long at the end the cook eats with the others.</summary>
        private const float CookEatsSeconds = 35f;
        /// <summary>The way through the doors is longer than the straight one.</summary>
        private const float WayRoundShare = 1.4f;
        private const float MealLeaveSeconds = 8f;
        private const int MinEaters = 2;

        private static float _mealUntil;
        private float _nextMealAt;

        private static bool IsInWorkingRoom(HideoutBuiltFurnitureRecord piece)
        {
            return WorkingRooms.Exists(room => room.Pieces.Contains(piece.FurnitureId));
        }

        // ---- meals ----

        /// <summary>From time to time one man cooks, and whoever has nothing to do sits down in the kitchen.</summary>
        private void TickMeal()
        {
            if (!_home || _siege || Time.time < _nextMealAt)
                return;
            _nextMealAt = Time.time + MealRetrySeconds;
            List<HouseRoom> kitchens = Kitchens;
            if (kitchens.Count == 0)
                return;
            List<TeamMate> men = _mates.Where(IsIdleAtHome).OrderByDescending(mate => mate.Person.SeatFirst).ThenBy(_ => Random.value).ToList();
            if (men.Count < MinEaters)
                return;
            TeamMate cook = men.FindLast(mate => !mate.AtRest && kitchens.Exists(kitchen => TrySendToStove(mate, kitchen)));
            if (cook == null)
                return;
            // It begins when the last one has come through the house.
            _mealUntil = Time.time + MealSeconds + men.Max(mate => RaidWorldUtil.FlatDistance(mate.transform.position, cook.Spot)) * WayRoundShare / StrollSpeed;
            _nextMealAt = _mealUntil + Random.Range(MinMealPauseSeconds, MaxMealPauseSeconds);
            foreach (TeamMate mate in men)
            {
                if (mate == cook)
                    continue;
                if (!mate.AtRest)
                {
                    SitDownToEat(mate);
                }
                else if (kitchens.Exists(kitchen => kitchen.Pieces.Contains(mate.RestPiece.FurnitureId)))
                {
                    mate.Eats = true;
                    mate.RestUntil = _mealUntil + Random.Range(0f, MealLeaveSeconds);
                }
                else
                {
                    // Once he is up he comes along.
                    mate.GetsUp = true;
                }
            }
        }

        /// <summary>The player has given them something to eat.</summary>
        internal void ServeMeal()
        {
            if (_home && Time.time >= _mealUntil)
                _nextMealAt = 0f;
        }

        private static bool IsIdleAtHome(TeamMate mate)
        {
            return mate != null && mate.IsUp && !mate.Down && !mate.Lying && mate.Rest != RestKind.Nap && !mate.Cooks && mate.Order == MateOrder.Home && Time.time >= mate.WelcomesUntil
                && mate.Mess == null && mate.RepairId == null && mate.DummyId == null && !HasWork(mate);
        }

        /// <summary>The others are at the table already.</summary>
        private bool TryJoinMeal(TeamMate mate)
        {
            if (Time.time >= _mealUntil - CookEatsSeconds || mate.Person.Duty == TeamPolicy.DutyGuard)
                return false;
            SitDownToEat(mate);
            return mate.Eats;
        }

        /// <summary>Where food is cooked, the best first.</summary>
        private static List<HouseRoom> Kitchens
        {
            get { return WorkingRooms.Where(room => room.Gives.Meals > 0).OrderByDescending(room => room.Gives.Meals).ToList(); }
        }

        /// <summary>In the best kitchen with a free seat.</summary>
        private void SitDownToEat(TeamMate mate)
        {
            List<HouseRoom> kitchens = Kitchens;
            if (kitchens.Count == 0)
                return;
            mate.Errand = null;
            if (kitchens.Exists(kitchen => TryChooseSeat(mate, kitchen)))
                mate.Eats = true;
        }

        private static bool TrySendToStove(TeamMate mate, HouseRoom kitchen)
        {
            foreach (HideoutBuiltFurnitureRecord stove in PiecesOf(kitchen, definition => kitchen.Kind.Needs[0].Takes(definition)))
            {
                if (!TrySendTo(mate, kitchen, stove))
                    continue;
                mate.Errand = null;
                mate.Cooks = true;
                return true;
            }

            return false;
        }

        /// <summary>True while he stands at the stove or is on his way there.</summary>
        private bool TickCook(TeamMate mate)
        {
            if (!mate.Cooks)
                return false;
            if (Time.time < _mealUntil - CookEatsSeconds)
            {
                WorkThere(mate);
                return true;
            }

            mate.Cooks = false;
            mate.NextErrandAt = 0f;
            SitDownToEat(mate);
            return false;
        }

        private void EndMeal()
        {
            _mealUntil = 0f;
            _nextMealAt = Time.time + FirstMealSeconds;
            foreach (TeamMate mate in _mates)
            {
                mate.Cooks = false;
                mate.Eats = false;
                mate.Errand = null;
            }
        }

        // ---- work in the other rooms ----

        /// <summary>He sees to his gun, the devices or the storage, where there is a room for it.</summary>
        private static bool TryUseRoom(TeamMate mate)
        {
            if (TryTendBeds(mate))
                return true;
            if (mate.Person.Duty == TeamPolicy.DutyGuard || Random.value >= RoomErrandChance)
                return false;
            foreach (HouseRoom room in WorkingRooms.OrderBy(_ => Random.value))
            {
                string label = ErrandIn(room, mate);
                if (label == null)
                    continue;
                foreach (HideoutBuiltFurnitureRecord piece in PiecesOf(room, room.Kind.Needs[0].Takes).OrderBy(_ => Random.value))
                {
                    if (!TrySendTo(mate, room, piece))
                        continue;
                    mate.Errand = label == StoreErrand && HideoutBuildPolicy.IsKind(PluginServices.Catalog.Furniture.Find(piece.TypeId), FurnitureDefinition.KindWeapons) ? "WEAPON CHECK" : label;
                    mate.ErrandBy = Time.time + WalkToRestSeconds;
                    mate.NextErrandAt = Time.time + MaxStaySeconds;
                    return true;
                }
            }

            return false;
        }

        /// <summary>From one mushroom bed to the next, with breaks.</summary>
        private static bool TryTendBeds(TeamMate mate)
        {
            if (mate.Person.Duty != TeamPolicy.DutyFarm || Random.value >= TendChance)
                return false;
            foreach (HideoutBuiltFurnitureRecord bed in FarmPolicy.Beds(PluginServices.Catalog.Furniture, PluginServices.Coordinator?.CurrentProfile).OrderBy(_ => Random.value))
            {
                if (!TrySendTo(mate, null, bed))
                    continue;
                mate.Errand = "TENDING BEDS";
                mate.ErrandBy = Time.time + WalkToRestSeconds;
                mate.NextErrandAt = Time.time + MaxStaySeconds;
                return true;
            }

            return false;
        }

        private static string ErrandIn(HouseRoom room, TeamMate mate)
        {
            switch (room.Kind.Id)
            {
                case ControlId: return "DEVICE CHECK";
                case StoreId: return StoreErrand;
                default: return null;
            }
        }

        private static void TendErrand(TeamMate mate)
        {
            if (mate.Errand == null || mate.Besieged)
                return;
            // His time begins when he is there.
            if (!mate.Settled && Time.time < mate.ErrandBy)
                mate.NextErrandAt = Time.time + Random.Range(MinStaySeconds, MaxStaySeconds);
            WorkThere(mate);
        }

        private static void WorkThere(TeamMate mate)
        {
            mate.WorkAt = mate.ErrandAt;
            mate.CleansNow = mate.Settled && RaidWorldUtil.FlatDistance(mate.transform.position, mate.ErrandAt) < RoomErrandReach;
        }

        private static IEnumerable<HideoutBuiltFurnitureRecord> PiecesOf(HouseRoom room, Func<FurnitureDefinition, bool> fits)
        {
            List<HideoutBuiltFurnitureRecord> built = PluginServices.Coordinator?.CurrentProfile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>();
            return built.Where(piece => piece != null && room.Pieces.Contains(piece.FurnitureId) && fits(PluginServices.Catalog.Furniture.Find(piece.TypeId))).ToList();
        }

        private static bool IsIn(HouseRoom room, Vector3 spot)
        {
            int x = HideoutPlanGrid.ToCell(spot.x), z = HideoutPlanGrid.ToCell(spot.z);
            return room.Cells.Exists(cell => cell[0] == x && cell[1] == z);
        }

        private static bool TrySendTo(TeamMate mate, HouseRoom room, HideoutBuiltFurnitureRecord piece)
        {
            int first = Random.Range(0, 4);
            for (int i = 0; i < 4; i++)
            {
                Vector3 spot, view;
                if (!TryFindSideOf(piece.FurnitureId, first + i, mate, out spot, out view) || room != null && !IsIn(room, spot))
                    continue;
                Rect area = PluginServices.Furniture.AreaOf(piece.FurnitureId);
                mate.ErrandAt = new Vector3(area.center.x, Core.getYpos(PosType.character, false), area.center.y);
                mate.Rest = RestKind.None;
                mate.Spot = spot;
                mate.View = view;
                mate.Settled = false;
                return true;
            }

            return false;
        }
    }
}
