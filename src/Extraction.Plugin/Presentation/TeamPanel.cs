using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The player's men, in the journal: who comes along, what they carry, how they fight, and trips without the player.</summary>
    internal sealed partial class TeamPanel : BookPages
    {
        private enum Tab
        {
            Gear,
            Orders,
            Trips
        }

        private const int AmmoStep = 5;
        private const float UnitsPerMetre = 20f;
        private const float RowPitch = 88f;
        private const float RosterX = 346f;
        private const float RosterY = 261f;
        private const float RosterHeight = 528f;
        private const float NameX = 389f;
        private const float FirstRow = 301f;
        private const float WideX = 1006f;
        private const float WideWidth = 542f;
        private static readonly string[] TabLabels = { "GEAR", "ORDERS", "TRIPS" };
        private static readonly FireRule[] Rules = { FireRule.Free, FireRule.Return, FireRule.Hold };

        private readonly List<string> _party = new List<string>();
        private readonly Dictionary<string, InkButton> _rows = new Dictionary<string, InkButton>();
        private readonly Dictionary<string, GameObject> _lines = new Dictionary<string, GameObject>();
        /// <summary>What can be done at the lower end of the left leaf, and on the right one, line by line.</summary>
        private readonly List<InkButton[]> _below = new List<InkButton[]>();
        private readonly List<InkButton[]> _acts = new List<InkButton[]>();
        private List<Person> _men = new List<Person>();
        private CampaignProfile _profile;
        private RectTransform _roster;
        private RectTransform _marks;
        private RectTransform _part;
        private bool? _isBook;
        private Tab _tab;
        private string _chosen;
        private string _at;
        private bool _dismissArmed;
        private bool _asking;
        private int _firstSeen;
        private int _lastSeen;

        internal TeamPanel(Transform parent, Action onClose)
            : base(parent, "Team", onClose)
        {
        }

        private static CampaignProfile Profile
        {
            get { return PluginServices.Coordinator?.CurrentProfile; }
        }

        private static TeamConfig Config
        {
            get { return PluginServices.Catalog.Team; }
        }

        private Person Chosen
        {
            get { return _men.Find(man => man.Id == _chosen); }
        }

        protected override string FirstName
        {
            get { return "Man" + _chosen; }
        }

        internal void Show(string personId)
        {
            SetStatus(string.Empty, true);
            if (!string.IsNullOrEmpty(personId))
                _chosen = personId;
            _dismissArmed = false;
            _tab = Tab.Gear;
            _party.Clear();
            _supplies.Clear();
            _men = TeamPolicy.Members(Profile);
            _firstSeen = 0;
            _lastSeen = int.MaxValue;
            Open();
            Refresh();
        }

        internal void Hide()
        {
            Close();
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible && !_asking)
                Refresh();
        }

        // ---- Pages ----

        /// <summary>A single leaf as long as there is nobody.</summary>
        protected override void DrawSheets()
        {
            _isBook = _men.Count > 0;
            if (_isBook == true)
                base.DrawSheets();
            else
                Paper.SingleLeaf(Sheets, 639f, 60f);
        }

        private void Refresh()
        {
            _profile = Profile;
            _men = TeamPolicy.Members(_profile);
            if (_isBook != _men.Count > 0)
            {
                SovietUiStyle.Clear(Sheets);
                DrawSheets();
            }

            _chosen = (Chosen ?? _men.FirstOrDefault())?.Id;
            _party.RemoveAll(id => !_men.Exists(man => man.Id == id && CanGo(man)));
            Redraw();
        }

        private void PickTab(int index)
        {
            if ((int)_tab == index)
                return;
            DarkwoodAssetBridge.PlayTab();
            _tab = (Tab)index;
            _dismissArmed = false;
            SetStatus(string.Empty, true);
            Refresh();
            if (UiInput.ControllerMode)
                Focus(Row(_chosen));
        }

        protected override void Draw()
        {
            _rows.Clear();
            _lines.Clear();
            _below.Clear();
            _acts.Clear();
            _part = _marks = _roster = null;
            int squad = _men.Count(man => man.InSquad && man.WoundedFor == 0);
            int free = TeamPolicy.FreeBeds(PluginServices.Catalog.Furniture, _profile);
            string members = "SQUAD " + squad + "/" + Config.SquadSize, beds = "FREE BEDS " + free;
            if (_men.Count == 0)
            {
                Paper.Write(Body, 700f, 161f, "TEAM", Paper.Title, Paper.Ink, Side.Left);
                Paper.Rule(Body, 700f, 184f, 520f);
                Paper.Write(Body, 700f, 241f, members);
                Paper.Write(Body, 1220f, 241f, beds, Paper.Body, free > 0 ? Paper.Ink : Paper.Red, Side.Right);
                Paper.Write(Body, 700f, 368f, "NO MEN", 2.5f, Paper.Ink, Side.Left);
                Put(Body, 700f, 425f, free > 0 ? "RECRUIT OUTSIDERS ON RAIDS" : "NO FREE BED", Paper.Body, free > 0 ? Paper.Grey : Paper.Red, Side.Left, 520f);
                if (free == 0)
                    Put(Body, 700f, 473f, "BUILD " + ModKeys.Tag(ModKey.Build) + " > LIVING", Paper.Body, Paper.Grey, Side.Left, 520f);
                return;
            }

            Paper.Tabs(Under, 1648f, 84f, TabLabels, (int)_tab, PickTab);
            Paper.Write(Body, L, 166f, "TEAM", Paper.Title, Paper.Ink, Side.Left);
            int away = _men.Count(TripPolicy.IsAway);
            Writing range = Paper.Write(Body, LR, 161f, away > 0 ? away + " AWAY" : string.Empty, Paper.Body, Paper.Grey, Side.Right);
            Paper.Rule(Body, L, 185f, Leaf);
            Pair(Body, L, 235f, members, beds, Paper.Body, Paper.Ink, Paper.Ink);
            DrawRoster(range, away == 0);
            DrawCare();
            _part = Paper.Layer("Part", Body);
            Mark();
            DrawPart();
            Connect();
        }

        // ---- The left leaf ----

        private void DrawRoster(Writing range, bool counts)
        {
            RectTransform list = Roll("Men", RosterX, RosterY, 550f, RosterHeight);
            _roster = OnPage(list, RosterX, RosterY);
            _marks = Paper.Layer("Marks", _roster);
            List<float> tops = new List<float> { 0f };
            for (int i = 0; i < _men.Count; i++)
            {
                DrawMan(_men[i], FirstRow + i * RowPitch);
                tops.Add((i + 1) * RowPitch);
            }

            Paper.SetHeight(list, _men.Count * RowPitch);
            RowSnap.On(list, tops, RowPitch, (first, last) =>
            {
                if (counts)
                    range.Text = last - first + 1 < _men.Count ? first + 1 + "-" + (last + 1) + " / " + _men.Count : string.Empty;
                bool shifts = _tab == Tab.Trips && _party.Exists(id => IsHidden(id, _firstSeen, _lastSeen) != IsHidden(id, first, last));
                _firstSeen = first;
                _lastSeen = last;
                if (shifts)
                    RedrawPart();
            });
        }

        private bool IsHidden(string id, int first, int last)
        {
            int at = _men.FindIndex(man => man.Id == id);
            return at < first || at > last;
        }

        private void DrawMan(Person man, float y)
        {
            string id = man.Id;
            bool goes = _tab == Tab.Trips && _party.Contains(id);
            string skill = goes ? SkillText(man) : string.Empty;
            float width = 268f;
            if (skill.Length > 0)
            {
                Paper.Write(_roster, 705f, y, skill, Paper.Body, Paper.Ink, Side.Right);
                width = Mathf.Min(width, 705f - Writing.WidthOf(skill, Paper.Body) - 36f - NameX);
            }

            Writing name = Put(_roster, NameX, y, man.Name, Paper.Body, Paper.Ink, Side.Left, width);
            InkButton row = Paper.Zone(_roster, "Man" + id, RosterX, y - 40f, 550f, RowPitch, NameX, y + 11f, name.Width, () => Choose(id));
            row.Entered = () => Reach(id);
            _rows[id] = row;
            _lines[id] = Paper.Underline(_roster, NameX, y + 7f, name.Width, Paper.Ink).gameObject;

            SerializedItem melee = TeamPolicy.MeleeItemOf(Config, man);
            bool gun = TeamPolicy.GunOf(Config, man) != null;
            if (melee != null)
                Paper.Item(_roster, melee, gun ? 784f : 840f, y - 15f, 41f);
            if (gun)
                Paper.Item(_roster, man.Weapon, 840f, y - 15f, 41f);

            string gear = gun ? man.Rounds + " RDS" : TeamPolicy.IsUnarmed(man) ? "UNARMED" : "MELEE";
            Color color = man.WoundedFor > 0 || man.MissingFor > 0 ? Paper.Red : Paper.Grey;
            if (TripPolicy.IsAway(man))
            {
                Put(_roster, NameX, y + 41f, man.MissingFor > 0 ? "MISSING / " + Raids(man.MissingFor) + " LEFT"
                    : TripPolicy.TaskOf(Config, man.TripTask).Label + " / " + TripPolicy.SectorName(PluginServices.Catalog, man.TripSector) + " / " + Raids(man.TripRaids), Small, color, Side.Left, LR - NameX);
                return;
            }

            Writing right = Paper.Write(_roster, LR, y + 41f, gear, Small, Paper.Grey, Side.Right);
            Put(_roster, NameX, y + 41f, StateOf(man), Small, color, Side.Left, LR - NameX - right.Width - 16f);
        }

        /// <summary>What is done for all of them at once.</summary>
        private void DrawCare()
        {
            Paper.Rule(Body, L, 812f, Leaf);
            InkButton supply = Act(Body, "Supply", L, 872f, "SUPPLY ALL", Paper.Body, Side.Left, 180f, () => Change("hand out supplies", s => s.SupplyAll()));
            bool auto = _profile?.Population?.AutoSupply == true;
            InkButton after = Option(Body, "AutoSupply", 575f, 872f, "AFTER RAIDS " + (auto ? "ON" : "OFF"), false, true, LR - 575f, () => Change("change auto supply", s => s.SetAutoSupply(!auto)));
            _below.Add(new[] { supply, after });

            int hungry = TeamPolicy.Hungry(_profile).Count;
            bool cooks = TeamPolicy.MealHealth(PluginServices.Catalog.Furniture, _profile) > 0;
            Paper.Write(Body, LR, 945f, !cooks ? "NO KITCHEN" : hungry == 0 ? "ALL FED" : "FOOD " + TeamPolicy.CountPortions(PluginServices.Catalog, _profile) + "/" + hungry, Paper.Body, Paper.Grey, Side.Right);
            if (!cooks || hungry == 0)
            {
                Paper.Write(Body, L, 945f, "MEAL", Paper.Body, Paper.Grey, Side.Left);
                return;
            }

            _below.Add(new[]
            {
                Act(Body, "Meal", L, 945f, "MEAL", Paper.Body, Side.Left, 200f, () =>
                {
                    Change("serve a meal", s => s.Feed());
                    if (TeamPolicy.Hungry(Profile).Count == 0)
                        PluginServices.Team?.ServeMeal();
                })
            });
        }

        private void Mark()
        {
            SovietUiStyle.Clear(_marks);
            for (int i = 0; i < _men.Count; i++)
            {
                Person man = _men[i];
                bool marked = _tab == Tab.Trips ? _party.Contains(man.Id) : man.Id == _chosen;
                _lines[man.Id].SetActive(!marked);
                if (marked)
                    Circle(_marks, NameX, FirstRow + i * RowPitch, ((RectTransform)_lines[man.Id].transform).sizeDelta.x);
            }
        }

        private InkButton Row(string id)
        {
            InkButton row;
            return id != null && _rows.TryGetValue(id, out row) ? row : null;
        }

        /// <summary>With the gamepad the other leaf follows the focus. With the mouse only a click chooses.</summary>
        private void Reach(string id)
        {
            _at = id;
            if (!UiInput.ControllerMode || _part == null)
                return;
            if (_tab != Tab.Trips && id != _chosen)
                Pick(id);
            else
                Connect();
        }

        private void Pick(string id)
        {
            _chosen = id;
            _dismissArmed = false;
            SetStatus(string.Empty, true);
            Mark();
            RedrawPart();
        }

        private void Choose(string id)
        {
            if (_tab == Tab.Trips)
            {
                PickForTrip(id);
                return;
            }

            if (id != _chosen)
                Pick(id);
            if (UiInput.ControllerMode)
                Focus(FirstAct() ?? Row(id));
        }

        // ---- The right leaf ----

        private void RedrawPart()
        {
            string focus = FocusIn(_part);
            SovietUiStyle.Clear(_part);
            _acts.Clear();
            DrawPart();
            Connect();
            if (focus != null)
                Focus(Find(focus) ?? FirstAct() ?? Row(_chosen));
        }

        private void DrawPart()
        {
            if (_tab == Tab.Trips)
            {
                DrawTrips();
                return;
            }

            Person man = Chosen;
            if (man == null)
                return;
            Put(_part, R, 166f, man.Name, Paper.Title, Paper.Ink, Side.Left, Leaf);
            Paper.Rule(_part, R, 185f, Leaf);
            string refusal = man.InSquad ? string.Empty : PluginServices.TeamGear.FindSquadRefusal(_profile, man);
            string verb = man.InSquad ? "SEND HOME" : TripPolicy.IsAway(man) ? "AWAY" : man.WoundedFor > 0 ? "WOUNDED" : refusal.Length > 0 ? "SQUAD FULL" : "ADD TO SQUAD";
            Put(_part, R, 236f, RankOf(man), Paper.Body, Paper.Ink, Side.Left, Leaf - Writing.WidthOf(verb, Paper.Body) - 16f);
            Do("Squad", RR, 236f, verb, refusal.Length == 0, _part, () => Change("change the squad", s => s.SetSquad(_chosen, !man.InSquad)));
            float shift = 0f;
            if (TripPolicy.IsAway(man) || man.WoundedFor > 0)
            {
                foreach (string line in Groups(StateOf(man).Split(new[] { " / " }, StringSplitOptions.None), Paper.Body, Leaf))
                {
                    Paper.Write(_part, R, 285f + shift, line, Paper.Body, man.WoundedFor > 0 || man.MissingFor > 0 ? Paper.Red : Paper.Grey, Side.Left);
                    shift += 49f;
                }
            }

            RectTransform page = Paper.Layer("Detail", _part);
            int before = _acts.Count;
            if (_tab == Tab.Gear)
            {
                float heading = DrawGear(page, man, shift);
                if (heading <= 790f)
                {
                    DrawWeapons(page, heading, true);
                    return;
                }

                RectTransform all = Again(page, before, "Gear", 260f, 729f);
                Paper.SetHeight((RectTransform)all.parent, DrawWeapons(all, DrawGear(all, man, shift), false) - 260f);
                return;
            }

            if (DrawOrders(page, man, shift) <= 989f)
                return;
            RectTransform longer = Again(page, before, "Orders", 260f, 729f);
            Paper.SetHeight((RectTransform)longer.parent, DrawOrders(longer, man, shift) - 260f);
        }

        /// <summary>The same once more, in a place that can be scrolled.</summary>
        private RectTransform Again(RectTransform page, int acts, string name, float top, float height)
        {
            SovietUiStyle.Clear(page);
            _acts.RemoveRange(acts, _acts.Count - acts);
            return OnPage(Roll(name, WideX, top, WideWidth, height, page), WideX, top);
        }

        /// <summary>A red word at the right edge, or a grey one if it cannot be done now.</summary>
        private InkButton Word(string name, float x, float y, string text, bool can, Transform page, Side side, Action onClick, float width = Leaf)
        {
            if (can)
                return Act(page, name, x, y, text, Paper.Body, side, width, onClick);
            Put(page, x, y, text, Paper.Body, Paper.Grey, side, width);
            return null;
        }

        private void Do(string name, float x, float y, string text, bool can, Transform page, Action onClick, float width = Leaf)
        {
            Next(Word(name, x, y, text, can, page, Side.Right, onClick, width));
        }

        /// <summary>The next line of what can be done, for the gamepad.</summary>
        private void Next(params InkButton[] line)
        {
            line = line.Where(one => one != null).ToArray();
            if (line.Length > 0)
                _acts.Add(line);
        }

        private InkButton FirstAct()
        {
            return _acts.Count > 0 ? _acts[0][0] : null;
        }

        /// <summary>Returns where the heading of the storage belongs.</summary>
        private float DrawGear(Transform page, Person man, float shift)
        {
            bool home = !TripPolicy.IsAway(man);
            TeamWeapon weapon = TeamPolicy.GunOf(Config, man);
            float y = 306f + shift;
            if (weapon == null)
            {
                Paper.Write(page, R, y, "NO GUN");
                y += 77f;
            }
            else
            {
                Paper.Item(page, man.Weapon, 1080f, y + 9f, 70f);
                float size = 2.125f;
                y = Stack(page, 1140f, y, LinesOf(ItemText.Name(man.Weapon.TypeId).ToUpperInvariant(), ref size, 384f), size, Paper.Ink) - Pitch;
                y = Stack(page, 1140f, y + 39f, Groups(StatsOf(weapon), Small, 384f), Small, Paper.Grey) - Pitch - 39f;
                string ammo = ItemText.Name(weapon.AmmoTypeId).ToUpperInvariant();
                if (Writing.WidthOf(ammo, Small) > 302f)
                    ammo = ammo.Replace("CALIBER", "CAL.");
                Put(page, R, y + 90f, ammo, Small, Paper.Grey, Side.Left, 302f);
                Do("Unarm", RR, y + 90f, "TAKE BACK", home, page, () => Change("take back a weapon", s => s.Unarm(_chosen)), 160f);

                int fill = Mathf.Min(AmmoPolicy.CountRounds(_profile, PluginServices.Catalog, weapon), PluginServices.TeamGear.RoomForAmmo(man));
                bool can = home && fill > 0;
                Paper.Write(page, R, y + 141f, "ROUNDS " + man.Rounds + "/" + weapon.MaxRounds, Paper.Body, man.Rounds > 0 ? Paper.Ink : Paper.Red, Side.Left);
                Next(Word("AmmoStep", 1332f, y + 141f, "+" + Mathf.Clamp(fill, 1, AmmoStep), can, page, Side.Left, () => Change("hand over ammo", s => s.GiveAmmo(_chosen, AmmoStep))),
                    Word("AmmoFill", RR, y + 141f, "FILL (+" + fill + ")", can, page, Side.Right, () => Change("hand over ammo", s => s.GiveAmmo(_chosen, int.MaxValue))));
                Put(page, R, y + 181f, weapon.UsesMagazines ? Supplies(weapon.AmmoTypeId, weapon.RoundsPerItem, weapon.LooseTypeId) : Supplies(weapon.AmmoTypeId, 1), Small, Paper.Grey, Side.Left, Leaf);
                y += 244f;
            }

            SerializedItem melee = TeamPolicy.MeleeItemOf(Config, man);
            if (melee == null)
            {
                Paper.Write(page, R, y, "NO MELEE WEAPON");
                Paper.Write(page, R, y + 37f, "FISTS / DMG " + Raid.ArmedScavConfigurator.GunmanFistDamage, Small, Paper.Grey, Side.Left);
            }
            else
            {
                Paper.Item(page, melee, 1080f, y + 5f, 56f);
                Do("MeleeBack", RR, y, "TAKE BACK", home, page, () => Change("take back a weapon", s => s.Unarm(_chosen, true)), 152f);
                float size = Paper.Body;
                y = Stack(page, 1140f, y, LinesOf(ItemText.Name(melee.TypeId).ToUpperInvariant(), ref size, 226f), size, Paper.Ink) - Pitch;
                y = Stack(page, 1140f, y + 37f, Groups(StatsOf(TeamPolicy.MeleeOf(Config, man), melee), Small, 384f), Small, Paper.Grey) - Pitch - 37f;
            }

            y += 98f;
            Paper.Item(page, Config.BandageTypeId, 1069f, y + 5f, 54f);
            int owned = InventoryOperations.CountItems(InventoryOperations.EnumerateItems(_profile.HomeInventory).Where(i => !InventoryOperations.IsIssued(i)), Config.BandageTypeId);
            Put(page, 1118f, y, "BANDAGES " + man.Bandages + "/" + Config.MaxBandages, Paper.Body, Paper.Ink, Side.Left, 192f);
            Next(Word("BandageGive", 1325f, y, "+1", home && owned > 0 && man.Bandages < Config.MaxBandages, page, Side.Left, () => Change("hand over a bandage", s => s.GiveBandage(_chosen, false))),
                Word("BandageTake", RR, y, "TAKE BACK", home && man.Bandages > 0, page, Side.Right, () => Change("take back a bandage", s => s.GiveBandage(_chosen, true)), 156f));
            string supplies = Supplies(Config.BandageTypeId, 1);
            bool drops = Writing.WidthOf(supplies, Least) > 308f;
            Put(page, 1118f, y + 38f, supplies, Small, Paper.Grey, Side.Left, drops ? 406f : 308f);
            y += drops ? 40f : 0f;
            Paper.Write(page, RR, y + 38f, "BAG " + Config.BagOf(man), Paper.Body, Paper.Ink, Side.Right);
            return y + 105f;
        }

        /// <summary>Returns the lower end of the list.</summary>
        private float DrawWeapons(Transform page, float heading, bool rolls)
        {
            List<SerializedItem> weapons = PluginServices.TeamGear.Weapons(_profile);
            string title = weapons.Count > 0 ? "WEAPONS IN STORAGE" : "NO WEAPONS IN STORAGE";
            Paper.Write(page, R, heading, title, Paper.Body, Paper.Grey, Side.Left);
            float end = R + Writing.WidthOf(title, Paper.Body) + 20f;
            Paper.Rule(page, end, heading - 12f, RR - end);
            float top = heading + 20f, y = heading + 60f;
            RectTransform list = rolls ? Roll("Weapons", 1020f, top, 524f, 969f - heading, page) : null;
            Transform to = rolls ? OnPage(list, 1020f, top) : page;
            bool home = !TripPolicy.IsAway(Chosen);
            List<float> tops = new List<float> { 0f };
            foreach (SerializedItem item in weapons)
            {
                TeamWeapon weapon = Config.Find(item);
                string id = item.InstanceId;
                Paper.Item(to, item, 1070f, y + 5f, 50f);
                Do("Give" + id, RR, y, "GIVE", home, to, () => Change("hand over a weapon", s => s.Arm(_chosen, id)));
                float size = Paper.Body;
                y = Stack(to, 1118f, y, LinesOf(ItemText.Name(item.TypeId).ToUpperInvariant(), ref size, 326f), size, Paper.Ink) - Pitch;
                List<string> stats = StatsOf(weapon, item);
                if (weapon != null && weapon.IsGun)
                    stats.Add(ItemText.Name(weapon.AmmoTypeId).ToUpperInvariant());
                if (weapon != null && weapon.IsGun && item.Ammo > 0)
                    stats.Add("LOADED " + item.Ammo);
                y = Stack(to, 1118f, y + 36f, Groups(stats, Small, 406f), Small, Paper.Grey) - Pitch - 36f + RowPitch;
                tops.Add(y - 40f - top);
            }

            if (rolls)
            {
                Paper.SetHeight(list, tops[tops.Count - 1]);
                if (weapons.Count > 0)
                    RowSnap.On(list, tops, RowPitch, (first, last) => { });
            }

            return y - 20f;
        }

        /// <summary>Returns the lower end.</summary>
        private float DrawOrders(Transform page, Person man, float shift)
        {
            bool home = !TripPolicy.IsAway(man);
            float y = 285f + shift;
            Paper.Write(page, R, y, "RAIDS " + man.Raids + " / KILLS " + man.Kills);
            y += 43f;
            List<string> traits = Groups(man.Traits, Small, Leaf);
            y = Stack(page, R, y, traits, Small, Paper.Grey) + (traits.Count > 0 ? 5f : 0f);
            y = Stack(page, R, y, Groups(Config.TripTasks.Where(t => TripPolicy.SkillOf(Config, man, t) > 0).Select(t => t.Label + " " + TripPolicy.SkillOf(Config, man, t)), Small, Leaf), Small, Paper.Grey);
            float rule = Mathf.Max(435f, y - 12f);
            Paper.Rule(page, R, rule, Leaf);

            string dismiss = _dismissArmed ? "CONFIRM" : "DISMISS";
            Next(Option(page, "Duty", R, rule + 53f, "HOME / " + TeamPolicy.LabelOf(man.Duty), false, home, Leaf - Writing.WidthOf(dismiss, Paper.Body) - 16f, () => Change("give him a duty", s => s.SetDuty(_chosen, TeamPolicy.NextDuty(man.Duty)))),
                Word("Dismiss", RR, rule + 53f, dismiss, home, page, Side.Right, Dismiss));
            y = Stack(page, R, rule + 98f, Groups(DutyText(man), Paper.Body, Leaf), Paper.Body, Paper.Grey) - Pitch + 57f;

            Paper.Write(page, R, y, "RULE", Paper.Body, Paper.Grey, Side.Left);
            Paper.Write(page, 1290f, y, "SHOOT AT", Paper.Body, Paper.Grey, Side.Left);
            for (int i = 0; i < FirePolicy.Kinds.Length; i++)
            {
                y += i == 0 ? 56f : 57f;
                InkButton left;
                if (i < Rules.Length)
                {
                    FireRule rule_ = Rules[i];
                    left = Option(page, "Fire" + i, R, y, FirePolicy.LabelOf(rule_), man.Fire == rule_, home, 220f, () => SetRules(one => one.Fire = rule_));
                }
                else
                {
                    left = Option(page, "LastResort", R, y, "LAST RESORT " + (man.LastResort ? "ON" : "OFF"), false, home, 230f, () => SetRules(one => one.LastResort = !one.LastResort));
                }

                GunTargets kind = FirePolicy.Kinds[i];
                Next(left, Option(page, "Target" + i, 1290f, y, FirePolicy.LabelOf(kind), (man.GunTargets & kind) != 0, home, 220f, () => SetRules(one => one.GunTargets ^= kind)));
            }

            Put(page, R, y + 53f, "SHOOT ANYTHING WHEN BADLY HURT", Paper.Body, Paper.Grey, Side.Left, Leaf);
            Paper.Rule(page, R, y + 85f, Leaf);
            Next(Word("CopyRules", R, y + 145f, "COPY TO ALL", home && _men.Count > 1, page, Side.Left, () => Change("copy the rules", s => s.CopyRules(_chosen))));
            return y + 169f;
        }

        // ---- Words ----

        private static string StateOf(Person man)
        {
            if (TripPolicy.IsAway(man))
                return TripPolicy.SectorName(PluginServices.Catalog, man.TripSector) + " / " + (man.MissingFor > 0 ? "MISSING / " + Raids(man.MissingFor) + " LEFT" : "BACK IN " + Raids(man.TripRaids));
            if (man.WoundedFor > 0)
                return "WOUNDED / " + Raids(man.WoundedFor);
            return (man.InSquad ? "SQUAD" : string.IsNullOrEmpty(man.Duty) ? "HOME" : TeamPolicy.LabelOf(man.Duty)) + (man.FedHealth > 0 ? " / FED +" + man.FedHealth + "%" : string.Empty);
        }

        private static string RankOf(Person man)
        {
            int rank = TeamPolicy.RankOf(Config, man);
            return TeamPolicy.Rank(Config, man).Label + (rank + 1 < Config.Ranks.Count ? " " + TeamPolicy.ExperienceOf(Config, man) + "/" + Config.Ranks[rank + 1].Experience : string.Empty);
        }

        /// <param name="melee">With this, how much of it is left.</param>
        private static List<string> StatsOf(TeamWeapon weapon, SerializedItem melee = null)
        {
            List<string> stats = new List<string>();
            if (weapon == null)
                return stats;
            stats.Add("DMG " + weapon.Damage + (weapon.Shotgun ? " X PELLETS" : weapon.Burst > 1 ? " X " + weapon.Burst : string.Empty));
            if (weapon.IsGun)
                stats.Add(Mathf.RoundToInt(weapon.Range / UnitsPerMetre) + "M");
            float full = melee != null ? PluginServices.Catalog.FindItem(melee.TypeId)?.NominalDurability ?? 0f : 0f;
            if (!weapon.IsGun && full > 0f)
                stats.Add("CONDITION " + (melee.Durability < 0f ? 100 : Mathf.RoundToInt(Mathf.Clamp01(melee.Durability / full) * 100f)) + "%");
            stats.AddRange(weapon.PartsOn.Select(part => part.ShortName));
            return stats;
        }

        /// <summary>What his work at home brings.</summary>
        private string[] DutyText(Person man)
        {
            FurnitureCatalogConfig furniture = PluginServices.Catalog.Furniture;
            switch (man.Duty)
            {
                case TeamPolicy.DutyScavenge:
                    int finds = Config.ScavengeFinds + HideoutRoomPolicy.ExtraFinds(furniture, _profile) + TeamPolicy.RankOf(Config, man) + (man.Has(PeopleRoster.Carrier) ? 1 : 0);
                    return new[] { finds + " FINDS", Percent((float)(TeamPolicy.IsUnarmed(man) ? Config.ScavengeUnarmedWoundChance : Config.ScavengeWoundChance)) + " WOUND" };
                case TeamPolicy.DutyGuard:
                    return new[] { "-" + Config.GuardHeat + " HEAT PER RAID", "MAX " + Config.MaxGuards };
                case TeamPolicy.DutyTrain:
                    return new[]
                    {
                        HideoutBuildPolicy.CountKind(furniture, _profile, HideoutBuildPolicy.IsTraining) == 0 ? "NEEDS DUMMY"
                            : TeamPolicy.TrainingLeft(Config, man) == 0 ? "MAX" : "+" + TeamPolicy.TrainingGain(PluginServices.Catalog, _profile) + " XP PER RAID"
                    };
                case TeamPolicy.DutyFarm:
                    return FarmPolicy.Beds(furniture, _profile).Count == 0 ? new[] { "NEEDS MUSHROOM BED" } : new[] { "TENDS " + furniture.BedsPerFarmer + " BEDS", "+" + furniture.FarmerYield + " EACH" };
                case TeamPolicy.DutyRepair:
                    return new[] { HideoutBuildPolicy.Damaged(furniture, _profile).Count + " DAMAGED" };
                default:
                    return new[] { "HOUSE " + HideoutMessPolicy.PercentClean(PluginServices.Catalog.Mess, _profile) + "% CLEAN" };
            }
        }

        /// <param name="loose">Counted as well, one by one.</param>
        private string Supplies(string typeId, int each, string loose = null)
        {
            HomeInventorySnapshot home = _profile.HomeInventory;
            Func<IEnumerable<SerializedItem>, int> count = items =>
            {
                List<SerializedItem> own = items.Where(i => !InventoryOperations.IsIssued(i)).ToList();
                return InventoryOperations.CountItems(own, typeId) * each + (loose != null ? InventoryOperations.CountItems(own, loose) : 0);
            };
            int all = count(InventoryOperations.EnumerateItems(home));
            int stored = count(InventoryOperations.EnumerateStorageInventories(home).SelectMany(InventoryOperations.EnumerateItems));
            return "STORAGE " + stored + (all > stored ? " / ON YOU " + (all - stored) : string.Empty);
        }

        // ---- What it does ----

        private static bool CanGo(Person man)
        {
            return man.WoundedFor == 0 && !TripPolicy.IsAway(man);
        }

        private void SetRules(Action<Person> change)
        {
            Person man = TeamPolicy.Find(Profile, _chosen)?.Clone();
            if (man == null)
                return;
            change(man);
            Change("set his rules", s => s.SetRules(_chosen, man.Fire, man.GunTargets, man.LastResort));
        }

        private void Dismiss()
        {
            if (_dismissArmed)
            {
                Change("dismiss him", s => s.Dismiss(_chosen));
                return;
            }

            _dismissArmed = true;
            RedrawPart();
        }

        private void Change(string actionName, Func<TeamService, TradeResult> execute)
        {
            _dismissArmed = false;
            _asking = true;
            try
            {
                RaidCoordinator coordinator = PluginServices.Coordinator as RaidCoordinator;
                TradeResult result = coordinator?.RequestTeamChange(actionName, execute);
                string text = result != null ? result.Message : coordinator?.LastError;
                SetStatus((string.IsNullOrEmpty(text) ? "NOT POSSIBLE NOW" : text).ToUpperInvariant(), result != null && result.Success);
            }
            finally
            {
                _asking = false;
            }

            Refresh();
        }

        // ---- Gamepad ----

        private void Connect()
        {
            InkButton slip = Find("Tab" + TabLabels[(int)_tab]), first = FirstAct() ?? slip;
            InkButton man = Row(_tab == Tab.Trips ? _at : _chosen) ?? Row(_chosen);
            List<InkButton[]> left = _men.Select(one => new[] { Row(one.Id) }).Concat(_below).ToList();
            left.Add(new[] { CloseButton });
            Chain(left, null, first, null);
            Chain(_acts, man, slip, CloseButton);
            for (int i = 0; i < TabLabels.Length; i++)
                Lead(Find("Tab" + TabLabels[i]), i > 0 ? Find("Tab" + TabLabels[i - 1]) : null, i + 1 < TabLabels.Length ? Find("Tab" + TabLabels[i + 1]) : CloseButton, FirstAct() ?? man, null);
        }

        private static void Chain(List<InkButton[]> lines, InkButton before, InkButton after, InkButton under)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                InkButton[] line = lines[i];
                for (int k = 0; k < line.Length; k++)
                {
                    Lead(line[k], i > 0 ? lines[i - 1][Mathf.Min(k, lines[i - 1].Length - 1)] : null, i + 1 < lines.Count ? lines[i + 1][Mathf.Min(k, lines[i + 1].Length - 1)] : under,
                        k > 0 ? line[k - 1] : before, k + 1 < line.Length ? line[k + 1] : after);
                }
            }
        }
    }
}
