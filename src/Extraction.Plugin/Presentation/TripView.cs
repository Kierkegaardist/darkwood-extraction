using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The part of the team panel that sends men into a sector without the player.</summary>
    internal sealed class TripView
    {
        private const float Top = 34f;
        private const float RowHeight = 104f;
        private const float RowGap = 6f;
        private const float ButtonWidth = 116f;
        private const float IconSize = 32f;
        private const int IconsPerRow = 4;
        private const float TextWidth = 280f;

        private sealed class Row
        {
            internal RaidDefinition Raid;
            internal TeamTrip Trip;
            internal Text Info;
            internal Text Odds;
            internal Text State;
            internal UButton Send;
            internal RectTransform Icons;
        }

        private readonly GameObject _root;
        private readonly Text _party;
        private readonly List<Row> _rows = new List<Row>();

        internal TripView(Transform card, float x, float y, float width, float height, Action<string> onSend)
        {
            RectTransform root = SovietUiStyle.NewRect("Trips", card);
            SovietUiStyle.TopLeft(root, x, y, width, height);
            _root = root.gameObject;
            _party = SovietUiStyle.CreateHeading("Party", root, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_party.rectTransform, 0f, 0f, width, 28f);
            SovietUiStyle.FitText(_party, 10);
            foreach (TeamTrip trip in PluginServices.Catalog.Team.Trips)
            {
                RaidDefinition raid = PluginServices.Catalog.Raids.Raids.FirstOrDefault(r => r != null && r.SectorId == trip.SectorId);
                if (raid == null)
                    continue;
                Image plate = SovietUiStyle.CreatePanel("Sector", root, SovietUiStyle.SurfaceInset, false);
                SovietUiStyle.TopLeft(plate.rectTransform, 0f, Top + _rows.Count * (RowHeight + RowGap), width, RowHeight);
                SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.BorderMid);
                Text name = SovietUiStyle.CreateHeading("Name", plate.transform, raid.DisplayName, 17, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
                SovietUiStyle.TopLeft(name.rectTransform, 12f, 5f, TextWidth, 26f);
                Row row = new Row
                {
                    Raid = raid, Trip = trip, Info = Line(plate.transform, "Info", SovietUiStyle.Ash, 32f),
                    Odds = Line(plate.transform, "Odds", SovietUiStyle.Bone, 53f), State = Line(plate.transform, "State", SovietUiStyle.Ember, 81f)
                };
                SovietUiStyle.TopLeft(row.State.rectTransform, 12f, 81f, width - ButtonWidth - 36f, 20f);
                row.Icons = SovietUiStyle.NewRect("Icons", plate.transform);
                SovietUiStyle.TopLeft(row.Icons, width - ButtonWidth - 24f - IconsPerRow * (IconSize + 4f), 8f, IconsPerRow * (IconSize + 4f), 2f * (IconSize + 6f));
                string sector = trip.SectorId;
                row.Send = SovietUiStyle.CreateButton("Send", plate.transform, string.Empty, 13, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => onSend(sector));
                SovietUiStyle.TopLeft((RectTransform)row.Send.transform, width - ButtonWidth - 12f, 31f, ButtonWidth, 42f);
                _rows.Add(row);
            }
            _root.SetActive(false);
        }

        private static Text Line(Transform parent, string name, Color color, float y)
        {
            Text text = SovietUiStyle.CreateText(name, parent, string.Empty, 13, color, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.TopLeft(text.rectTransform, 12f, y, TextWidth, 20f);
            return text;
        }

        /// <summary>Not before the panel opens: the game's list of items is not there yet when the panel is made.</summary>
        private void DrawFinds()
        {
            foreach (Row row in _rows)
            {
                if (row.Icons.childCount > 0)
                    continue;
                List<TeamFind> finds = row.Trip.Finds.Take(IconsPerRow * 2).ToList();
                for (int i = 0; i < finds.Count; i++)
                    SovietUiStyle.CreateItemSlot(row.Icons, finds[i].TypeId, i % IconsPerRow * (IconSize + 4f), i / IconsPerRow * (IconSize + 6f), IconSize);
            }
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        internal void Show(CampaignProfile profile, List<Person> party)
        {
            _root.SetActive(true);
            DrawFinds();
            TeamConfig config = PluginServices.Catalog.Team;
            List<string> ids = party.ConvertAll(p => p.Id);
            _party.text = "PARTY " + party.Count + "/" + config.TripMen + (party.Count > 0 ? "  \u2022  " + string.Join(", ", party.Select(p => p.Name).ToArray()) : string.Empty);
            foreach (Row row in _rows)
            {
                TripOdds odds = TripPolicy.OddsOf(config, row.Trip, party);
                List<Person> away = TripPolicy.PartyIn(profile, row.Trip.SectorId);
                List<Person> missing = TripPolicy.MissingIn(profile, row.Trip.SectorId);
                bool open = SectorUnlockPolicy.IsUnlocked(profile, row.Raid);
                bool plans = open && away.Count == 0 && party.Count > 0;
                row.Info.text = Raids(row.Trip.Raids) + "  \u2022  STRENGTH " + (plans ? odds.Strength.ToString("0.#") + "/" : string.Empty) + row.Trip.Strength.ToString("0.#");
                row.Info.color = !plans ? SovietUiStyle.Ash : odds.Strength >= row.Trip.Strength ? SovietUiStyle.MossBright
                    : odds.Strength >= row.Trip.Strength * 0.6f ? SovietUiStyle.Ember : SovietUiStyle.BloodBright;
                row.Odds.text = !open ? SectorUnlockPolicy.FormatRequirement(row.Raid)
                    : away.Count > 0 ? string.Join(", ", away.Select(p => p.Name).ToArray()) + ": BACK IN " + Raids(away.Max(p => p.TripRaids))
                    : plans ? odds.Finds + (odds.Finds == 1 ? " FIND  " : " FINDS  ") + "\u2022  WOUND " + Percent(odds.Wound) + "  \u2022  MISSING " + Percent(odds.Missing) : string.Empty;
                row.State.text = missing.Count == 0 ? string.Empty
                    : "MISSING: " + string.Join(", ", missing.Select(p => p.Name + " (" + Raids(p.MissingFor) + " LEFT)").ToArray()) + (plans ? "  \u2022  FIND " + Percent(odds.Rescue) : string.Empty);
                bool canCall = PluginServices.TeamGear.CanCallBack(profile, row.Trip.SectorId);
                SovietUiStyle.SetButtonLabel(row.Send, canCall ? "CALL BACK" : away.Count > 0 ? "AWAY" : !open ? "LOCKED" : party.Count > 0 ? "SEND " + party.Count : "PICK MEN");
                row.Send.interactable = canCall || PluginServices.TeamGear.FindTripRefusal(profile, row.Trip.SectorId, ids).Length == 0;
            }
        }

        internal static string Raids(int count)
        {
            return count + (count == 1 ? " RAID" : " RAIDS");
        }

        private static string Percent(float chance)
        {
            return Mathf.RoundToInt(chance * 100f) + "%";
        }
    }
}
