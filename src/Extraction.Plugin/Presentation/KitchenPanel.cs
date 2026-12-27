using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>A stove: what its room is worth as a kitchen, and a meal for the men at home.</summary>
    internal sealed class KitchenPanel
    {
        private const float Width = 680f;
        private const float Height = 680f;
        private const float ListTop = 356f;
        private const float ListHeight = 180f;
        private const float RowHeight = 32f;
        private const float Inner = Width - 48f;
        private const float IconSize = 48f;
        private const float IconStep = 76f;
        private const int MaxFoods = 8;

        private readonly GameObject _root;
        private readonly Text _room;
        private readonly Text _effect;
        private readonly RectTransform _foods;
        private readonly Text _portions;
        private readonly Text _men;
        private readonly Text _status;
        private readonly UButton _cook;
        private readonly UButton _close;
        private readonly HideoutFeedback _feedback;
        private readonly RectTransform _seats;
        private readonly Dictionary<string, SeatRow> _rows = new Dictionary<string, SeatRow>();
        private string _stoveId;

        private sealed class SeatRow
        {
            internal UButton Button;
            internal Text First;
            internal Text Gets;
        }

        internal KitchenPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("Kitchen", parent, new Vector2(Width, Height), "STOVE", string.Empty);
            _root = card.gameObject;
            _close = HideoutPower.CreateCloseButton(card, onClose);

            _room = SovietUiStyle.CreateHeading("Room", card, string.Empty, 19, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_room, 12);
            SovietUiStyle.TopLeft(_room.rectTransform, 24f, 66f, Inner, 28f);
            _effect = CreateLine(card, "Effect", 14, 24f, 94f, Inner, 24f);

            var plate = SovietUiStyle.CreatePanel("Readout", card, SovietUiStyle.SurfaceInset, false);
            SovietUiStyle.TopLeft(plate.rectTransform, 24f, 128f, Inner, 184f);
            SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.BorderMid);
            _portions = CreateLine(plate.transform, "Portions", 14, 14f, 8f, Inner - 28f, 24f);
            _foods = SovietUiStyle.NewRect("Foods", plate.transform);
            SovietUiStyle.TopLeft(_foods, 14f, 36f, Inner - 28f, 70f);
            SovietUiStyle.CreateDivider(plate.transform, 14f, 116f, Inner - 28f, 1f, SovietUiStyle.BorderMid);
            _men = CreateLine(plate.transform, "Men", 14, 14f, 122f, Inner - 28f, 24f);
            _status = CreateLine(plate.transform, "Status", 13, 14f, 150f, Inner - 28f, 24f);

            var title = CreateLine(card, "Seats", 13, 24f, ListTop - 28f, Inner, 24f);
            title.text = "MEN  \u2022  CLICK: SEAT FIRST";
            title.color = SovietUiStyle.Ash;
            _seats = SovietUiStyle.CreateScrollArea("SeatList", card, 24f, ListTop, Inner, ListHeight, 2f);

            _cook = SovietUiStyle.CreateButton("Cook", card, "COOK MEAL", 15, SovietUiStyle.Blood, SovietUiStyle.Bone, Cook, true);
            SovietUiStyle.TopLeft((RectTransform)_cook.transform, 24f, ListTop + ListHeight + 14f, Inner, 48f);
            _feedback = new HideoutFeedback(card, "Kitchen", 24f, ListTop + ListHeight + 76f, Inner, 42f);
            _root.SetActive(false);
        }

        private static Text CreateLine(Transform parent, string name, int size, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText(name, parent, string.Empty, size, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
            return text;
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _cook.interactable ? _cook.gameObject : _close.gameObject; }
        }

        private static CampaignProfile Profile
        {
            get { return PluginServices.Coordinator?.CurrentProfile; }
        }

        internal void Show(string stoveId)
        {
            _stoveId = stoveId;
            if (!IsVisible)
                _feedback.Clear();
            _root.SetActive(true);
            Refresh();
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh();
        }

        private void Refresh()
        {
            var profile = Profile;
            if (profile == null)
                return;
            var config = PluginServices.Catalog.Furniture;
            var room = HideoutRoomPolicy.RoomsOf(config, profile).Find(r => r.Pieces.Contains(_stoveId, StringComparer.OrdinalIgnoreCase));
            var cooks = room != null && room.Works && room.Gives.Meals > 0;
            _room.text = room?.Kind == null ? "NO KITCHEN" : room.Kind.DisplayName + "   SEATS " + room.Places + (room.Crowded ? "   CROWDED" : string.Empty);
            _effect.text = room?.Kind == null ? "NEEDS CLOSED ROOM" : room.Works ? HideoutRoomPolicy.Effects(room.Gives) : HideoutRoomPolicy.MissingText(room);
            _effect.color = cooks ? SovietUiStyle.MossBright : SovietUiStyle.Ember;

            var hungry = TeamPolicy.Hungry(profile);
            var portions = TeamPolicy.CountPortions(PluginServices.Catalog, profile);
            _portions.text = "FOOD IN STORAGE: " + portions + (portions == 1 ? " PORTION" : " PORTIONS");
            _portions.color = portions > 0 ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            SovietUiStyle.Clear(_foods);
            var x = 0f;
            foreach (var food in TeamPolicy.FoodIn(PluginServices.Catalog, profile).Take(MaxFoods))
            {
                SovietUiStyle.CreateItemSlot(_foods, food.Key, x, 0f, IconSize);
                var count = CreateLine(_foods, "Count", 12, x, IconSize + 2f, IconSize, 18f);
                count.alignment = TextAnchor.MiddleCenter;
                count.text = "x" + food.Value;
                x += IconStep;
            }

            var home = TeamPolicy.Members(profile).Count(p => !TripPolicy.IsAway(p));
            _men.text = "HUNGRY " + hungry.Count + "/" + home;
            var health = TeamPolicy.MealFor(PluginServices.Catalog, profile, hungry.Count, out var standing);
            var refusal = home == 0 ? "NO MEN" : hungry.Count == 0 ? "ALL FED" : !cooks ? "NEEDS KITCHEN" : portions < hungry.Count ? "FOOD FOR " + portions + " OF " + hungry.Count : string.Empty;
            _status.text = refusal.Length > 0 ? refusal : TeamPolicy.MealText(health, standing);
            _status.color = refusal.Length == 0 ? SovietUiStyle.MossBright : hungry.Count == 0 ? SovietUiStyle.Ash : SovietUiStyle.BloodBright;
            _cook.interactable = refusal.Length == 0;
            ShowSeats(profile, hungry, health, standing);
            HideoutPower.KeepPadSelection(FirstSelected);
        }

        /// <summary>Every man at home, and what a meal gives him now.</summary>
        private void ShowSeats(CampaignProfile profile, List<Person> hungry, List<int> health, int standing)
        {
            var men = TeamPolicy.Members(profile).FindAll(p => !TripPolicy.IsAway(p));
            if (men.Count != _rows.Count || !men.TrueForAll(m => _rows.ContainsKey(m.Id)))
            {
                SovietUiStyle.Clear(_seats);
                _rows.Clear();
                foreach (var man in men)
                    _rows[man.Id] = AddRow(man);
            }
            foreach (var man in men)
            {
                var row = _rows[man.Id];
                var place = hungry.FindIndex(p => p.Id == man.Id);
                var seated = place < hungry.Count - standing;
                SovietUiStyle.SetButtonChosen(row.Button, man.SeatFirst);
                row.First.text = man.SeatFirst ? "SEAT FIRST" : man.InSquad ? "SQUAD" : string.Empty;
                row.Gets.text = place < 0 ? "FED +" + man.FedHealth + "%" : place >= health.Count ? "NO KITCHEN" : (seated ? "SEAT +" : "STANDING +") + health[place] + "%";
                row.Gets.color = place < 0 || place >= health.Count ? SovietUiStyle.Ash : seated ? SovietUiStyle.MossBright : SovietUiStyle.Ember;
            }
        }

        private SeatRow AddRow(Person man)
        {
            var id = man.Id;
            var rect = SovietUiStyle.CreateRow(_seats, RowHeight, Color.clear);
            var button = SovietUiStyle.CreateButton("Man", rect, string.Empty, 13, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => ToggleSeat(id));
            SovietUiStyle.Stretch((RectTransform)button.transform, 0f, 0f, 0f, 0f);
            var name = CreateLine(button.transform, "Name", 14, 12f, 4f, 240f, 24f);
            name.text = man.Name;
            var row = new SeatRow { Button = button, First = CreateLine(button.transform, "First", 12, 262f, 4f, 140f, 24f), Gets = CreateLine(button.transform, "Gets", 13, 412f, 4f, 186f, 24f) };
            row.Gets.alignment = TextAnchor.MiddleRight;
            return row;
        }

        private void ToggleSeat(string personId)
        {
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            var result = coordinator?.RequestTeamChange("choose who sits", s => s.ToggleSeat(personId));
            if (result == null || !result.Success)
            {
                var text = result != null ? result.Message : coordinator?.LastError;
                _feedback.Set((string.IsNullOrEmpty(text) ? "NOT POSSIBLE NOW" : text).ToUpperInvariant(), false);
            }
            else
            {
                _feedback.Clear();
            }
            Refresh();
        }

        private void Cook()
        {
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            var result = coordinator?.RequestTeamChange("serve a meal", s => s.Feed());
            var text = result != null ? result.Message : coordinator?.LastError;
            _feedback.Set((string.IsNullOrEmpty(text) ? "NOT POSSIBLE NOW" : text).ToUpperInvariant(), result != null && result.Success);
            if (result != null && result.Success)
                PluginServices.Team?.ServeMeal();
            Refresh();
        }
    }
}
