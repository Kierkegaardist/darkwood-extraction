using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The page that sends men into a sector without the player.</summary>
    internal sealed partial class TeamPanel
    {
        private const int MostSupplies = 6;
        private const int MostFinds = 8;
        private const float Bottom = 982f;
        private static readonly float[] TaskX = { 1040f, 1214f, 1376f };

        private readonly List<string> _supplies = new List<string>();
        private string _taskId;

        private List<Person> Party
        {
            get { return _men.FindAll(man => _party.Contains(man.Id)); }
        }

        private void DrawTrips()
        {
            TripTask task = TripPolicy.TaskOf(Config, _taskId);
            _taskId = task.Id;
            List<Person> party = Party;
            int slots = party.Sum(TripPolicy.SlotsOf);
            List<TripSupply> useful = Config.TripSupplies.Where(s => s.HelpsWith(task)).Take(MostSupplies).ToList();
            Dictionary<string, int> owned = useful.ToDictionary(s => s.TypeId, s => InventoryOperations.CountItems(
                InventoryOperations.EnumerateItems(_profile.HomeInventory).Where(i => !InventoryOperations.IsIssued(i)), s.TypeId));
            Unpack(owned, slots);

            Paper.Write(_part, R, 166f, "PARTY " + party.Count + "/" + Config.TripMen, 2.5f, Paper.Ink, Side.Left);
            if (party.Count > 0)
                Paper.Write(_part, RR, 161f, "SUPPLIES " + _supplies.Count + "/" + slots, Paper.Body, Paper.Ink, Side.Right);
            Paper.Rule(_part, R, 185f, Leaf);

            RectTransform page = Paper.Layer("Detail", _part);
            float top = DrawPlan(page, task, party, useful, owned, slots) + 15f;
            if (Bottom - top >= 240f)
            {
                RectTransform list = Roll("Sectors", 1020f, top, 524f, Bottom - top, page);
                Paper.SetHeight(list, DrawSectors(OnPage(list, 1020f, top), top + 43f, task, party) - top);
                return;
            }

            RectTransform all = Again(page, 0, "Trip", 194f, Bottom - 194f);
            top = DrawPlan(all, task, party, useful, owned, slots) + 15f;
            Paper.SetHeight((RectTransform)all.parent, DrawSectors(all, top + 43f, task, party) - 194f);
        }

        /// <summary>Only what is there, helps and fits.</summary>
        private void Unpack(Dictionary<string, int> owned, int slots)
        {
            _supplies.RemoveAll(id => !owned.ContainsKey(id));
            foreach (string id in owned.Keys)
            {
                while (_supplies.Count(s => s == id) > owned[id])
                    _supplies.Remove(id);
            }

            while (_supplies.Count > slots)
                _supplies.RemoveAt(_supplies.Count - 1);
        }

        /// <summary>The task and what they take along. Returns the y of the rule below.</summary>
        private float DrawPlan(Transform page, TripTask task, List<Person> party, List<TripSupply> useful, Dictionary<string, int> owned, int slots)
        {
            float shift = 0f;
            // Who has scrolled out of sight on the other leaf.
            foreach (Person man in party.Where(one => IsHidden(one.Id, _firstSeen, _lastSeen)))
            {
                Pair(page, R, 240f + shift, man.Name, SkillText(man), Paper.Body, Paper.Ink, Paper.Ink);
                shift += 42f;
            }

            List<InkButton> line = new List<InkButton>();
            for (int i = 0; i < Config.TripTasks.Count; i++)
            {
                TripTask one = Config.TripTasks[i];
                line.Add(Option(page, "Task" + one.Id, TaskX[i % TaskX.Length], 240f + shift + i / TaskX.Length * 60f, one.Label, one.Id == task.Id, true, 148f, () =>
                {
                    _taskId = one.Id;
                    SetStatus(string.Empty, true);
                    Refresh();
                }));
                if (line.Count < TaskX.Length && i + 1 < Config.TripTasks.Count)
                    continue;
                Next(line.ToArray());
                line.Clear();
            }

            List<string> note = Groups(NoteOf(task), Paper.Body, Leaf);
            Stack(page, R, 355f + shift, note, Paper.Body, Paper.Grey);
            shift += (note.Count - 1) * Pitch;
            for (int i = 0; i < useful.Count; i++)
            {
                line.Add(DrawSupply(page, useful[i], task, owned[useful[i].TypeId], slots, i % 2 == 0 ? 1040f : 1290f, 421f + shift + i / 2 * 89f));
                if (i % 2 == 0 && i + 1 < useful.Count)
                    continue;
                Next(line.ToArray());
                line.Clear();
            }

            float rule = 664f + shift - (MostSupplies / 2 - (useful.Count + 1) / 2) * 89f;
            Paper.Rule(page, R, rule, Leaf);
            return rule;
        }

        private InkButton DrawSupply(Transform page, TripSupply supply, TripTask task, int owned, int slots, float x, float y)
        {
            string id = supply.TypeId;
            int packed = _supplies.Count(one => one == id);
            int most = Mathf.Min(owned, packed + slots - _supplies.Count);
            string count = packed + "/" + owned + (supply.UsedUp ? "  1 USE" : string.Empty);
            float width = Writing.WidthOf(count, Paper.Body);
            Paper.Item(page, id, x + 23f, y + 5f, 44f);
            Paper.Write(page, x + 60f, y, count, Paper.Body, most > 0 ? Paper.Ink : Paper.Grey, Side.Left);
            Put(page, x + 60f, y + 37f, EffectOf(supply, task), Small, Paper.Grey, Side.Left, 174f);
            if (most <= 0)
                return null;
            Paper.Underline(page, x + 60f, y + 7f, width, Paper.Ink);
            // One more of it, or none after the last one that is there or fits.
            return Paper.Zone(page, "Supply" + id, x - 4f, y - 34f, 238f, 82f, x + 60f, y + 11f, width, () =>
            {
                if (packed < most)
                    _supplies.Add(id);
                else
                    _supplies.RemoveAll(one => one == id);
                SetStatus(string.Empty, true);
                Refresh();
            });
        }

        /// <summary>Returns the lower end.</summary>
        private float DrawSectors(Transform page, float y, TripTask task, List<Person> party)
        {
            foreach (TeamTrip trip in Config.Trips)
            {
                RaidDefinition raid = PluginServices.Catalog.Raids.Raids.FirstOrDefault(r => r != null && r.SectorId == trip.SectorId);
                if (raid != null)
                    y = DrawSector(page, y, raid, trip, task, party);
            }

            return y - 19f;
        }

        /// <summary>Returns the first line of the next one.</summary>
        private float DrawSector(Transform page, float y, RaidDefinition raid, TeamTrip trip, TripTask task, List<Person> party)
        {
            string sector = trip.SectorId;
            List<string> ids = party.ConvertAll(man => man.Id);
            TripOdds odds = TripPolicy.OddsOf(Config, trip, party, task, _supplies, _profile);
            List<Person> away = TripPolicy.PartyIn(_profile, sector), missing = TripPolicy.MissingIn(_profile, sector);
            bool open = SectorUnlockPolicy.IsUnlocked(_profile, raid);
            bool plans = open && away.Count == 0 && party.Count > 0;
            bool canCall = PluginServices.TeamGear.CanCallBack(_profile, sector);
            string verb = canCall ? "CALL BACK" : away.Count > 0 ? "AWAY" : !open ? "LOCKED" : party.Count > 0 ? "SEND " + party.Count : "PICK MEN";
            Do("Send" + sector, RR, y, verb, canCall || PluginServices.TeamGear.FindTripRefusal(_profile, sector, ids, task.Id, _supplies).Length == 0, page, () => Send(sector));
            Put(page, R, y, raid.DisplayName.ToUpperInvariant(), 2.25f, Paper.Ink, Side.Left, Leaf - Writing.WidthOf(verb, Paper.Body) - 16f);

            float needed = trip.Strength * task.Strength;
            string before = Raids(trip.Raids) + " / STRENGTH ", actual = plans ? odds.Strength.ToString("0.#") : string.Empty;
            Paper.Write(page, R, y + 47f, before + (plans ? actual + "/" : string.Empty) + needed.ToString("0.#"), Paper.Body, !plans ? Paper.Grey : odds.Strength >= needed ? Paper.Ink : Paper.Red, Side.Left);
            if (plans && odds.Strength < needed * 0.6f)
                Paper.Underline(page, R + Writing.WidthOf(before, Paper.Body), y + 54f, Writing.WidthOf(actual, Paper.Body), Paper.Red);

            y += 93f;
            if (!open)
                y = Stack(page, R, y, Paper.Wrap(SectorUnlockPolicy.FormatRequirement(_profile, raid, PluginServices.Catalog), Paper.Body, Leaf), Paper.Body, Paper.Ink);
            else if (away.Count > 0)
                y = Stack(page, R, y, Groups(new[] { TripPolicy.TaskOf(Config, away[0].TripTask).Label }.Concat(away.Select(man => man.Name)).Concat(new[] { "BACK IN " + Raids(away.Max(man => man.TripRaids)) }), Paper.Body, Leaf), Paper.Body, Paper.Ink);
            else if (plans)
                y = Stack(page, R, y, Groups(new[] { odds.Finds > 0 ? odds.Finds + (odds.Finds == 1 ? " FIND" : " FINDS") : null, "WOUND " + Percent(odds.Wound), "MISSING " + Percent(odds.Missing) }, Paper.Body, Leaf), Paper.Body, Paper.Ink);

            string known = plans && odds.Effect > 0f ? "NEXT RAID: " + ResultOf(task) + " " + Percent(odds.Effect) : KnownOf(_profile, sector);
            y = Stack(page, R, y, Groups(new[] { known }, Paper.Body, Leaf), Paper.Body, Paper.Grey);
            if (missing.Count > 0)
            {
                y = Stack(page, R, y, Groups(missing.Select((man, i) => (i == 0 ? "MISSING: " : string.Empty) + man.Name + " " + Raids(man.MissingFor) + " LEFT")
                    .Concat(new[] { plans ? "FIND " + Percent(odds.Rescue) : null }), Paper.Body, Leaf), Paper.Body, Paper.Red);
            }

            List<TeamFind> finds = trip.FindsFor(task).Take(MostFinds).ToList();
            y -= Pitch;
            if (finds.Count == 0)
                return y + 67f;
            for (int i = 0; i < finds.Count; i++)
                Paper.Item(page, finds[i].TypeId, 1067f + i * 61f, y + 47f, 42f);
            return y + 133f;
        }

        // ---- Words ----

        private string SkillText(Person man)
        {
            int skill = TripPolicy.SkillOf(Config, man, TripPolicy.TaskOf(Config, _taskId));
            return skill > 0 ? "+" + skill : string.Empty;
        }

        private static string EffectOf(TripSupply supply, TripTask task)
        {
            return supply.Wound < 1f ? "-" + Percent(1f - supply.Wound) + " WOUND"
                : supply.Missing < 1f ? "-" + Percent(1f - supply.Missing) + " MISSING"
                : supply.Effect > 0f && !string.IsNullOrEmpty(task.Effect) ? "+" + Percent(supply.Effect) + " INTEL"
                : "+" + supply.Finds + (supply.Finds == 1 ? " FIND" : " FINDS");
        }

        private static List<string> NoteOf(TripTask task)
        {
            List<string> parts = new List<string>();
            if (task.NeedsTool)
                parts.Add("NEEDS 1: " + PluginServices.TeamGear.ToolNames(task).ToUpperInvariant());
            if (task.ToolFinds > 0)
                parts.Add("+" + task.ToolFinds + " PER MAN WITH " + string.Join(" / ", task.Tools.Select(id => id == TripTask.AnyGun
                    ? TripPolicy.RoundsPerRaid + "+ ROUNDS" : ItemText.Name(id).ToUpperInvariant()).ToArray()));
            if (parts.Count == 0)
                parts.Add("NO TOOLS NEEDED");
            return parts;
        }

        private static string ResultOf(TripTask task)
        {
            return task.Effect == TripTask.Scouted ? "ENEMIES ON MAP" : "-1 MUTANT PACK";
        }

        /// <summary>What men have found out or done in this sector for the next raid.</summary>
        internal static string KnownOf(CampaignProfile profile, string sectorId)
        {
            return string.Join(" / ", new[] { TripPolicy.IsScouted(profile, sectorId) ? "SCOUTED: ENEMIES ON MAP" : null, TripPolicy.IsHunted(profile, sectorId) ? "HUNTED: -1 MUTANT PACK" : null }
                .Where(text => text != null).ToArray());
        }

        internal static string Raids(int count)
        {
            return count + (count == 1 ? " RAID" : " RAIDS");
        }

        private static string Percent(float chance)
        {
            return Mathf.RoundToInt(chance * 100f) + "%";
        }

        // ---- What it does ----

        /// <summary>Or calls back the party that has just left for there.</summary>
        private void Send(string sectorId)
        {
            List<string> ids = _party.ToList(), supplies = _supplies.ToList();
            bool back = PluginServices.TeamGear.CanCallBack(Profile, sectorId);
            Change(back ? "call them back" : "send them out", s => back ? s.CallBack(sectorId) : s.SendOnTrip(sectorId, ids, _taskId, supplies));
        }

        /// <summary>Puts him into the party or takes him out.</summary>
        private void PickForTrip(string personId)
        {
            Person man = TeamPolicy.Find(Profile, personId);
            bool full = !_party.Contains(personId) && _party.Count >= Config.TripMen;
            SetStatus(string.Empty, true);
            if (man == null || !CanGo(man) || full)
                SetStatus(full ? "PARTY FULL" : man != null && man.WoundedFor > 0 ? "WOUNDED" : "AWAY", false);
            else if (!_party.Remove(personId))
                _party.Add(personId);
            Refresh();
        }
    }
}
