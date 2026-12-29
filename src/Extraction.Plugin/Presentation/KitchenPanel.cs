using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>A stove: what its room is worth as a kitchen, and a meal for the men at home.</summary>
    internal sealed class KitchenPanel : StationSheet
    {
        private const float E = 906f;
        private const float Names = 1000f;
        private const float ListLeft = 952f;
        private const float RowHeight = 74f;
        private const float ListHeight = 6f * RowHeight;
        private const float PollSeconds = 0.25f;
        private const int MaxFoods = 8;
        private const string CookName = "Cook";

        private string _stoveId;
        private string _shown;
        private string _lastMan = string.Empty;
        private float _nextPoll;

        internal KitchenPanel(Transform parent, Action onClose)
            : base(parent, "Kitchen", onClose)
        {
        }

        protected override string FirstName
        {
            get
            {
                if (Find(CookName) != null)
                    return CookName;
                var first = Members(Profile).FirstOrDefault();
                return first != null ? NameOf(first) : string.Empty;
            }
        }

        private static CampaignProfile Profile
        {
            get { return PluginServices.Coordinator?.CurrentProfile; }
        }

        private static List<Person> Members(CampaignProfile profile)
        {
            return profile == null ? new List<Person>() : TeamPolicy.Members(profile).FindAll(p => !TripPolicy.IsAway(p));
        }

        private static string NameOf(Person man)
        {
            return "Man/" + man.Id;
        }

        internal void Show(string stoveId)
        {
            _stoveId = stoveId;
            if (!IsVisible)
            {
                SetStatus(string.Empty, true);
                _lastMan = string.Empty;
                Open();
            }
            Refresh(true);
        }

        internal void Hide()
        {
            Close();
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh(true);
        }

        internal void Tick()
        {
            if (!IsVisible || Time.unscaledTime < _nextPoll)
                return;
            try
            {
                Refresh(false);
            }
            catch (Exception ex)
            {
                _nextPoll = Time.unscaledTime + 2f;
                SetStatus("STOVE UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Kitchen] Refresh failed: " + ex);
            }
        }

        private void Refresh(bool force)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            string signature = Signature(Profile);
            if (!force && signature == _shown)
                return;
            _shown = signature;
            Redraw();
        }

        private string Signature(CampaignProfile profile)
        {
            var text = new StringBuilder(_stoveId);
            if (profile == null)
                return text.ToString();
            text.Append('/').Append(profile.CampaignRevision);
            foreach (var food in TeamPolicy.FoodIn(PluginServices.Catalog, profile))
                text.Append('|').Append(food.Key).Append('x').Append(food.Value);
            foreach (var man in Members(profile))
                text.Append('|').Append(man.Id).Append(man.SeatFirst ? 's' : '-').Append(man.InSquad ? 'q' : '-').Append(man.FedHealth);
            foreach (var man in TeamPolicy.Hungry(profile))
                text.Append(',').Append(man.Id);
            return text.ToString();
        }

        protected override void Draw()
        {
            Put(Body, L, 202f, "STOVE", Paper.Title, Paper.Ink, Side.Left, 280f);
            Paper.Rule(Body, L, 229f, Wide);
            Paper.Rule(Body, L, 785f, Wide);
            var profile = Profile;
            if (profile == null)
            {
                Put(Body, L, 859f, "COOK MEAL", 2.5f, Paper.Grey, Side.Left, 260f);
                Foot("NO CAMPAIGN LOADED", Paper.Red, 810f);
                LeadThrough(new InkButton[0], null, string.Empty);
                return;
            }

            var room = HideoutRoomPolicy.RoomsOf(PluginServices.Catalog.Furniture, profile).Find(r => r.Pieces.Contains(_stoveId, StringComparer.OrdinalIgnoreCase));
            bool cooks = room != null && room.Works && room.Gives.Meals > 0;
            var men = Members(profile);
            var hungry = TeamPolicy.Hungry(profile);
            int portions = TeamPolicy.CountPortions(PluginServices.Catalog, profile);
            int standing;
            var health = TeamPolicy.MealFor(PluginServices.Catalog, profile, hungry.Count, out standing);

            Put(Body, R, 198f, "HUNGRY " + hungry.Count + "/" + men.Count, 2.25f, Paper.Ink, Side.Right, 360f);
            DrawRoom(room, cooks);
            DrawFood(profile, portions, DrawnRoomDepth);
            List<InkButton> rows = DrawMen(men, hungry, health, standing);

            string refusal = men.Count == 0 ? "NO MEN" : hungry.Count == 0 ? "ALL FED" : !cooks ? "NEEDS KITCHEN"
                : portions < hungry.Count ? "FOOD FOR " + portions + " OF " + hungry.Count : null;
            InkButton cook = null;
            if (refusal == null)
                cook = Act(Body, CookName, L, 859f, "COOK MEAL", 2.5f, Side.Left, 260f, Cook);
            else
                Put(Body, L, 859f, "COOK MEAL", 2.5f, Paper.Grey, Side.Left, 260f);
            Foot(refusal ?? TeamPolicy.MealText(health, standing), refusal == null ? Paper.Ink : men.Count == 0 || hungry.Count == 0 ? Paper.Grey : Paper.Red, 810f);
            LeadThrough(rows, cook, _lastMan);
        }

        // ---- The room and the stores ----

        /// <summary>By how much the room's lines push the stores down.</summary>
        private float DrawnRoomDepth { get; set; }

        private void DrawRoom(HouseRoom room, bool cooks)
        {
            float down = 0f;
            if (room?.Kind == null)
            {
                Put(Body, L, 290f, "NO KITCHEN", 2.25f, Paper.Red, Side.Left, 506f);
                down = Block(Body, L, 341f, "NEEDS CLOSED ROOM", Paper.Body, Paper.Red, Side.Left, 506f);
            }
            else
            {
                Put(Body, L, 290f, room.Kind.DisplayName.ToUpperInvariant(), 2.25f, Paper.Ink, Side.Left, 288f);
                Put(Body, E, 290f, "SEATS " + room.Places, Paper.Body, Paper.Ink, Side.Right, 194f);
                if (room.Crowded)
                {
                    Paper.Write(Body, L, 341f, "CROWDED", Paper.Body, Paper.Red, Side.Left);
                    down = Pitch;
                }

                string effect = room.Works ? HideoutRoomPolicy.Effects(room.Gives) : HideoutRoomPolicy.MissingText(room);
                down += Block(Body, L, 341f + down, effect.ToUpperInvariant(), Paper.Body, cooks ? Paper.Grey : Paper.Red, Side.Left, 506f);
            }

            DrawnRoomDepth = down;
            Paper.Rule(Body, L, 387f + down, E - L);
        }

        private void DrawFood(CampaignProfile profile, int portions, float down)
        {
            Put(Body, L, 447f + down, "FOOD IN STORAGE", Paper.Body, Paper.Ink, Side.Left, 258f);
            Put(Body, E, 447f + down, portions + (portions == 1 ? " PORTION" : " PORTIONS"), Paper.Body, portions > 0 ? Paper.Ink : Paper.Grey, Side.Right, 230f);
            int i = 0;
            foreach (var food in TeamPolicy.FoodIn(PluginServices.Catalog, profile).Take(MaxFoods))
            {
                float x = 461f + 128f * (i % 4), y = 526f + 138f * (i / 4) + down;
                Paper.Item(Body, food.Key, x, y, 65f);
                Put(Body, x, y + 66f, "X" + food.Value, Paper.Body, Paper.Ink, Side.Center, 114f);
                i++;
            }
        }

        // ---- The seats ----

        /// <summary>Every man at home, and what a meal gives him now.</summary>
        private List<InkButton> DrawMen(List<Person> men, List<Person> hungry, List<int> health, int standing)
        {
            var rows = new List<InkButton>();
            Put(Body, Names, 290f, "SEAT FIRST", 2.25f, Paper.Ink, Side.Left, 260f);
            if (men.Count == 0)
                return rows;
            RectTransform list = Roll("Men", ListLeft, ListTop, 586f, ListHeight);
            RectTransform page = OnPage(list, ListLeft, ListTop);
            var tops = new List<float>();
            for (int i = 0; i < men.Count; i++)
            {
                Person man = men[i];
                float top = i * RowHeight, b = ListTop + top + 43f;
                tops.Add(top);
                string id = man.Id, name = man.Name.ToUpperInvariant();
                float size = SizeFor(name, Paper.Body, 248f), wide = Writing.WidthOf(name, size);
                InkButton row = Paper.Zone(page, NameOf(man), ListLeft, b - 43f, 580f, RowHeight, Names - 2f, b + 11f, wide + 4f, () => ToggleSeat(id));
                row.Entered = () =>
                {
                    _lastMan = "Man/" + id;
                    Reveal(list, top, top + RowHeight);
                };
                rows.Add(row);
                if (man.SeatFirst)
                    Circle(page, Names, b, wide);
                else
                    Paper.Underline(page, Names, b + 7f, wide, Paper.Ink);
                Paper.Write(page, Names, b, name, size, Paper.Ink, Side.Left);

                int place = hungry.FindIndex(p => p.Id == id);
                bool seated = place < hungry.Count - standing;
                string gets = place < 0 ? "FED +" + man.FedHealth + "%" : place >= health.Count ? "NO KITCHEN" : (seated ? "SEAT +" : "STANDING +") + health[place] + "%";
                Color ink = place < 0 || place >= health.Count ? Paper.Grey : seated ? Paper.Ink : Paper.Red;
                Put(page, R, b, gets, Small, ink, Side.Right, 230f);
                if (man.SeatFirst || man.InSquad)
                    Put(page, R, b + 34f, man.SeatFirst ? "SEAT FIRST" : "SQUAD", Small, man.SeatFirst ? Paper.Ink : Paper.Grey, Side.Right, 182f);
            }

            float full = men.Count * RowHeight;
            tops.Add(full);
            Paper.SetHeight(list, full);
            if (full > ListHeight + 1f)
            {
                Writing range = Paper.Write(Body, R, 290f, string.Empty, Paper.Body, Paper.Grey, Side.Right);
                RowSnap.On(list, tops, RowHeight, (first, last) => range.Text = (first + 1) + "-" + (last + 1) + " / " + men.Count);
            }

            return rows;
        }

        // ---- Deeds ----

        private void ToggleSeat(string personId)
        {
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            var result = coordinator?.RequestTeamChange("choose who sits", s => s.ToggleSeat(personId));
            bool done = result != null && result.Success;
            SetStatus(done ? string.Empty : TextOf(result, coordinator), done);
            Refresh(true);
        }

        private void Cook()
        {
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            var result = coordinator?.RequestTeamChange("serve a meal", s => s.Feed());
            bool done = result != null && result.Success;
            SetStatus(TextOf(result, coordinator), done);
            if (done)
                PluginServices.Team?.ServeMeal();
            Refresh(true);
        }

        private static string TextOf(Domain.Economy.TradeResult result, RaidCoordinator coordinator)
        {
            string text = result != null ? result.Message : coordinator?.LastError;
            return (string.IsNullOrEmpty(text) ? "NOT POSSIBLE NOW" : text).ToUpperInvariant();
        }
    }
}
