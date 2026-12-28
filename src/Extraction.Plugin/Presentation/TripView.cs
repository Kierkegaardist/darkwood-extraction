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
        private const float TasksTop = 32f;
        private const float NoteTop = 68f;
        private const float SuppliesTop = 92f;
        private const float SupplyHeight = 54f;
        private const float Top = 154f;
        private const float CellGap = 5f;
        private const int CellsPerRow = 6;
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
        private readonly List<UButton> _tasks = new List<UButton>();
        private readonly Text _note;
        private readonly RectTransform _supplyCells;
        private readonly float _cellWidth;
        private readonly Action _onChange;
        private readonly List<string> _supplies = new List<string>();
        private string _taskId;
        private string _drawnTask;

        internal string TaskId
        {
            get { return _taskId; }
        }

        internal List<string> Supplies
        {
            get { return _supplies.ToList(); }
        }

        internal TripView(Transform card, float x, float y, float width, float height, Action<string> onSend, Action onChange)
        {
            _onChange = onChange;
            _cellWidth = (width - (CellsPerRow - 1) * CellGap) / CellsPerRow;
            RectTransform root = SovietUiStyle.NewRect("Trips", card);
            SovietUiStyle.TopLeft(root, x, y, width, height);
            _root = root.gameObject;
            _party = SovietUiStyle.CreateHeading("Party", root, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_party.rectTransform, 0f, 0f, width, 28f);
            SovietUiStyle.FitText(_party, 10);
            foreach (TripTask task in PluginServices.Catalog.Team.TripTasks)
            {
                string id = task.Id;
                UButton button = SovietUiStyle.CreateButton("Task", root, task.Label, 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => SetTask(id));
                SovietUiStyle.TopLeft((RectTransform)button.transform, _tasks.Count * (_cellWidth + CellGap), TasksTop, _cellWidth, 32f);
                _tasks.Add(button);
            }
            _note = Line(root, "Note", SovietUiStyle.Ember, NoteTop);
            SovietUiStyle.TopLeft(_note.rectTransform, 0f, NoteTop, width, 20f);
            _supplyCells = SovietUiStyle.NewRect("Supplies", root);
            SovietUiStyle.TopLeft(_supplyCells, 0f, SuppliesTop, width, SupplyHeight);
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
        private void DrawFinds(TripTask task)
        {
            if (_drawnTask == task.Id)
                return;
            _drawnTask = task.Id;
            foreach (Row row in _rows)
            {
                SovietUiStyle.Clear(row.Icons);
                List<TeamFind> finds = row.Trip.FindsFor(task).Take(IconsPerRow * 2).ToList();
                for (int i = 0; i < finds.Count; i++)
                    SovietUiStyle.CreateItemSlot(row.Icons, finds[i].TypeId, i % IconsPerRow * (IconSize + 4f), i / IconsPerRow * (IconSize + 6f), IconSize);
            }
        }

        private void SetTask(string taskId)
        {
            _taskId = taskId;
            _onChange();
        }

        /// <summary>One more of it, or none after the last one that is there or fits.</summary>
        private void PickSupply(string typeId, int most)
        {
            if (_supplies.Count(id => id == typeId) < most)
                _supplies.Add(typeId);
            else
                _supplies.RemoveAll(id => id == typeId);
            _onChange();
        }

        internal void ClearSupplies()
        {
            _supplies.Clear();
        }

        private void DrawSupplies(CampaignProfile profile, TeamConfig config, TripTask task, int slots)
        {
            List<TripSupply> useful = config.TripSupplies.Where(s => s.HelpsWith(task)).Take(CellsPerRow).ToList();
            Dictionary<string, int> owned = useful.ToDictionary(s => s.TypeId, s => InventoryOperations.CountItems(
                InventoryOperations.EnumerateItems(profile.HomeInventory).Where(i => !InventoryOperations.IsIssued(i)), s.TypeId));
            _supplies.RemoveAll(id => !owned.ContainsKey(id));
            foreach (string id in owned.Keys)
            {
                while (_supplies.Count(s => s == id) > owned[id])
                    _supplies.Remove(id);
            }
            while (_supplies.Count > slots)
                _supplies.RemoveAt(_supplies.Count - 1);

            SovietUiStyle.Clear(_supplyCells);
            for (int i = 0; i < useful.Count; i++)
            {
                TripSupply supply = useful[i];
                int packed = _supplies.Count(id => id == supply.TypeId);
                int most = Mathf.Min(owned[supply.TypeId], packed + slots - _supplies.Count);
                UButton cell = SovietUiStyle.CreateButton("Supply", _supplyCells, string.Empty, 11, packed > 0 ? SovietUiStyle.Blood : SovietUiStyle.SurfaceRow,
                    SovietUiStyle.Bone, () => PickSupply(supply.TypeId, most));
                SovietUiStyle.TopLeft((RectTransform)cell.transform, i * (_cellWidth + CellGap), 0f, _cellWidth, SupplyHeight);
                cell.interactable = most > 0;
                SovietUiStyle.CreateItemSlot(cell.transform, supply.TypeId, 4f, 4f, 30f);
                Text count = Line(cell.transform, "Count", owned[supply.TypeId] > 0 ? SovietUiStyle.Bone : SovietUiStyle.Ash, 4f);
                SovietUiStyle.TopLeft(count.rectTransform, 38f, 4f, _cellWidth - 41f, 30f);
                count.text = packed + "/" + owned[supply.TypeId] + (supply.UsedUp ? "\n1 USE" : string.Empty);
                Text effect = Line(cell.transform, "Effect", most > 0 ? SovietUiStyle.MossBright : SovietUiStyle.Ash, 35f);
                SovietUiStyle.TopLeft(effect.rectTransform, 4f, 35f, _cellWidth - 8f, 16f);
                effect.alignment = TextAnchor.MiddleCenter;
                effect.text = EffectOf(supply, task);
            }
        }

        private static string EffectOf(TripSupply supply, TripTask task)
        {
            return supply.Wound < 1f ? "-" + Percent(1f - supply.Wound) + " WOUND"
                : supply.Missing < 1f ? "-" + Percent(1f - supply.Missing) + " MISSING"
                : supply.Effect > 0f && !string.IsNullOrEmpty(task.Effect) ? "+" + Percent(supply.Effect) + " INTEL"
                : "+" + supply.Finds + (supply.Finds == 1 ? " FIND" : " FINDS");
        }

        private static string NoteOf(TripTask task)
        {
            List<string> parts = new List<string>();
            if (task.NeedsTool)
                parts.Add("NEEDS 1: " + PluginServices.TeamGear.ToolNames(task).ToUpperInvariant());
            if (task.ToolFinds > 0)
                parts.Add("+" + task.ToolFinds + " PER MAN WITH " + string.Join(" / ", task.Tools.Select(id => id == TripTask.AnyGun
                    ? TripPolicy.RoundsPerRaid + "+ ROUNDS" : ItemText.Name(id).ToUpperInvariant()).ToArray()));
            return parts.Count == 0 ? "NO TOOLS NEEDED" : string.Join("  \u2022  ", parts.ToArray());
        }

        private static string ResultOf(TripTask task)
        {
            return task.Effect == TripTask.Scouted ? "ENEMIES ON MAP" : "-1 MUTANT PACK";
        }

        internal static string KnownOf(CampaignProfile profile, string sectorId)
        {
            return string.Join("  \u2022  ", new[] { TripPolicy.IsScouted(profile, sectorId) ? "SCOUTED: ENEMIES ON MAP" : null, TripPolicy.IsHunted(profile, sectorId) ? "HUNTED: -1 MUTANT PACK" : null }
                .Where(text => text != null).ToArray());
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        internal void Show(CampaignProfile profile, List<Person> party)
        {
            _root.SetActive(true);
            TeamConfig config = PluginServices.Catalog.Team;
            TripTask task = TripPolicy.TaskOf(config, _taskId);
            _taskId = task.Id;
            int slots = party.Sum(TripPolicy.SlotsOf);
            DrawFinds(task);
            DrawSupplies(profile, config, task, slots);
            for (int i = 0; i < _tasks.Count; i++)
                SovietUiStyle.SetButtonChosen(_tasks[i], config.TripTasks[i].Id == task.Id);
            _note.text = NoteOf(task);
            List<string> ids = party.ConvertAll(p => p.Id);
            _party.text = "PARTY " + party.Count + "/" + config.TripMen + (party.Count > 0 ? "  \u2022  " + string.Join(", ", party.Select(p => p.Name + (TripPolicy.SkillOf(config, p, task) > 0 ? " +" + TripPolicy.SkillOf(config, p, task) : string.Empty)).ToArray())
                + "  \u2022  SUPPLIES " + _supplies.Count + "/" + slots : string.Empty);
            foreach (Row row in _rows)
            {
                TripOdds odds = TripPolicy.OddsOf(config, row.Trip, party, task, _supplies, profile);
                List<Person> away = TripPolicy.PartyIn(profile, row.Trip.SectorId);
                List<Person> missing = TripPolicy.MissingIn(profile, row.Trip.SectorId);
                bool open = SectorUnlockPolicy.IsUnlocked(profile, row.Raid);
                float needed = row.Trip.Strength * task.Strength;
                bool plans = open && away.Count == 0 && party.Count > 0;
                row.Info.text = Raids(row.Trip.Raids) + "  \u2022  STRENGTH " + (plans ? odds.Strength.ToString("0.#") + "/" : string.Empty) + needed.ToString("0.#");
                row.Info.color = !plans ? SovietUiStyle.Ash : odds.Strength >= needed ? SovietUiStyle.MossBright
                    : odds.Strength >= needed * 0.6f ? SovietUiStyle.Ember : SovietUiStyle.BloodBright;
                row.Odds.text = !open ? SectorUnlockPolicy.FormatRequirement(profile, row.Raid, PluginServices.Catalog)
                    : away.Count > 0 ? TripPolicy.TaskOf(config, away[0].TripTask).Label + ": " + string.Join(", ", away.Select(p => p.Name).ToArray()) + ", BACK IN " + Raids(away.Max(p => p.TripRaids))
                    : plans ? (odds.Finds > 0 ? odds.Finds + (odds.Finds == 1 ? " FIND  " : " FINDS  ") + "\u2022  " : string.Empty) + "WOUND " + Percent(odds.Wound) + "  \u2022  MISSING " + Percent(odds.Missing) : string.Empty;
                row.State.text = missing.Count == 0 ? string.Empty
                    : "MISSING: " + string.Join(", ", missing.Select(p => p.Name + " (" + Raids(p.MissingFor) + " LEFT)").ToArray()) + (plans ? "  \u2022  FIND " + Percent(odds.Rescue) : string.Empty);
                string known = KnownOf(profile, row.Trip.SectorId);
                if (plans && odds.Effect > 0f)
                    known = "NEXT RAID: " + ResultOf(task) + " " + Percent(odds.Effect);
                if (known.Length > 0)
                    row.State.text = known + (row.State.text.Length > 0 ? "  \u2022  " + row.State.text : string.Empty);
                bool canCall = PluginServices.TeamGear.CanCallBack(profile, row.Trip.SectorId);
                SovietUiStyle.SetButtonLabel(row.Send, canCall ? "CALL BACK" : away.Count > 0 ? "AWAY" : !open ? "LOCKED" : party.Count > 0 ? "SEND " + party.Count : "PICK MEN");
                row.Send.interactable = canCall || PluginServices.TeamGear.FindTripRefusal(profile, row.Trip.SectorId, ids, task.Id, _supplies).Length == 0;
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
