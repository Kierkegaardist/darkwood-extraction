using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>A piece of a ring with soft edges. Angles in degrees, clockwise from the top.</summary>
    internal sealed class RingPiece : MaskableGraphic
    {
        private const float Soft = 1.5f;
        private const float StepDegrees = 3f;

        private float _inner;
        private float _outer;
        private float _from;
        private float _to;

        internal void Shape(float inner, float outer, float from, float to)
        {
            _inner = inner;
            _outer = outer;
            _from = from;
            _to = to;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (_outer <= _inner || _to <= _from)
                return;
            float edge = Soft / ((_inner + _outer) * 0.5f) * Mathf.Rad2Deg;
            int steps = Mathf.Max(1, Mathf.CeilToInt((_to - _from) / StepDegrees));
            Color solid = color;
            Color clear = new Color(solid.r, solid.g, solid.b, 0f);
            for (int i = -1; i <= steps + 1; i++)
            {
                bool side = i < 0 || i > steps;
                float angle = (i < 0 ? _from - edge : i > steps ? _to + edge : Mathf.Lerp(_from, _to, i / (float)steps)) * Mathf.Deg2Rad;
                Vector2 way = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
                Add(mesh, way * (_inner - Soft), clear);
                Add(mesh, way * _inner, side ? clear : solid);
                Add(mesh, way * _outer, side ? clear : solid);
                Add(mesh, way * (_outer + Soft), clear);
            }

            for (int i = 0; i < steps + 2; i++)
            {
                for (int k = 0; k < 3; k++)
                {
                    int at = i * 4 + k;
                    mesh.AddTriangle(at, at + 1, at + 5);
                    mesh.AddTriangle(at, at + 5, at + 4);
                }
            }
        }

        private static void Add(VertexHelper mesh, Vector2 at, Color color)
        {
            mesh.AddVert(at, color, Vector2.zero);
        }
    }

    /// <summary>
    /// Every order in one place. It opens around the pointer while the key is held; letting go gives the order the
    /// pointer is on, and nothing in the middle.
    /// </summary>
    internal sealed class CommandWheel
    {
        private const float HubRadius = 58f;
        private const float InnerRadius = 64f;
        private const float RingRadius = 158f;
        private const float OuterInner = 164f;
        private const float OuterRadius = 252f;
        private const float Gap = 1f;
        private const float ChildDegrees = 27f;
        private const float Margin = 262f;
        private const int MaxChildren = 7;
        private const float PadReach = 0.5f;
        private const float UnitsPerMetre = 20f;

        private sealed class Entry
        {
            internal string Label;
            /// <summary>The second line: what is set, or the key that does the same.</summary>
            internal string State = string.Empty;
            internal bool On;
            internal bool Enabled = true;
            /// <summary>The wheel stays open after a click.</summary>
            internal bool Stays;
            internal Action Run;
            internal List<Entry> Children = new List<Entry>();
        }

        private sealed class Piece
        {
            internal RingPiece Back;
            internal RingPiece Rim;
            internal Text Label;
            internal Text State;
        }

        private readonly RectTransform _canvas;
        private readonly RectTransform _root;
        private readonly Piece[] _ring;
        private readonly Piece[] _fan = new Piece[MaxChildren];
        private readonly Text _who;
        private readonly Text _target;
        private List<Entry> _entries = new List<Entry>();
        private Vector3 _point;
        private global::Character _victim;
        private int _open = -1;
        private int _child = -1;
        private readonly Text _padKeys;
        private bool _pad;
        /// <summary>The stick goes through the choices of the order, and not through the orders.</summary>
        private bool _inFan;
        private static bool _padOpen;
        private static int _padClosedFrame = -10;

        internal CommandWheel(Transform canvas)
        {
            _canvas = (RectTransform)canvas;
            _root = SovietUiStyle.NewRect("CommandWheel", canvas);
            _root.anchorMin = _root.anchorMax = Vector2.zero;
            _root.pivot = new Vector2(0.5f, 0.5f);
            _root.sizeDelta = Vector2.zero;
            RingPiece hub = NewPiece("Hub", _root, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.9f));
            hub.Shape(0f, HubRadius, 0f, 360f);
            _ring = new Piece[10];
            for (int i = 0; i < _ring.Length; i++)
                _ring[i] = CreatePiece("Order" + i, 74f);
            for (int i = 0; i < _fan.Length; i++)
                _fan[i] = CreatePiece("Choice" + i, 90f);
            _who = CreateLabel("Who", 14, SovietUiStyle.Ember, 96f);
            _who.rectTransform.anchoredPosition = new Vector2(0f, 9f);
            _target = CreateLabel("Target", 11, SovietUiStyle.Ash, 100f);
            _target.rectTransform.anchoredPosition = new Vector2(0f, -11f);
            _padKeys = CreateLabel("PadKeys", 12, SovietUiStyle.Ash, 420f);
            _padKeys.rectTransform.anchoredPosition = new Vector2(0f, -OuterRadius - 16f);
            _root.gameObject.SetActive(false);
        }

        /// <summary>The pad works the wheel, so the player stands still. The button that closed it does nothing else.</summary>
        internal static bool HoldsPad
        {
            get { return _padOpen || Time.frameCount <= _padClosedFrame + 1; }
        }

        internal bool IsOpen
        {
            get { return _root.gameObject.activeSelf; }
        }

        private static RingPiece NewPiece(string name, Transform parent, Color color)
        {
            RectTransform rect = SovietUiStyle.NewRect(name, parent);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.one * OuterRadius * 2f;
            RingPiece piece = rect.gameObject.AddComponent<RingPiece>();
            piece.raycastTarget = false;
            piece.color = color;
            return piece;
        }

        private Piece CreatePiece(string name, float width)
        {
            return new Piece
            {
                Back = NewPiece(name, _root, SovietUiStyle.SurfaceDeep),
                Rim = NewPiece(name + "Rim", _root, SovietUiStyle.Ember),
                Label = CreateLabel(name + "Label", 13, SovietUiStyle.Bone, width),
                State = CreateLabel(name + "State", 11, SovietUiStyle.Ash, width)
            };
        }

        private Text CreateLabel(string name, int size, Color color, float width)
        {
            Text text = SovietUiStyle.CreateText(name, _root, string.Empty, size, color, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.AddOutline(text);
            SovietUiStyle.FitText(text, 8);
            text.rectTransform.anchorMin = text.rectTransform.anchorMax = text.rectTransform.pivot = new Vector2(0.5f, 0.5f);
            text.rectTransform.sizeDelta = new Vector2(width, 18f);
            return text;
        }

        // ---- opening and closing ----

        internal void Open(Vector3 point, Vector2 screen)
        {
            if (PluginServices.Team == null || PluginServices.Team.Selectable().Count == 0)
                return;
            _point = point;
            _victim = PluginServices.Team.VictimAt(point);
            float scale = _canvas.localScale.x > 0f ? _canvas.localScale.x : 1f;
            Vector2 size = _canvas.rect.size;
            Vector2 at = screen / scale;
            _root.anchoredPosition = new Vector2(Mathf.Clamp(at.x, Margin, Mathf.Max(Margin, size.x - Margin)), Mathf.Clamp(at.y, Margin, Mathf.Max(Margin, size.y - Margin)));
            _open = _child = -1;
            _pad = _inFan = false;
            _padKeys.text = string.Empty;
            _root.gameObject.SetActive(true);
            _root.SetAsLastSibling();
            Fill();
        }

        internal void Close()
        {
            _root.gameObject.SetActive(false);
            _victim = null;
            if (_padOpen)
                _padClosedFrame = Time.frameCount;
            _padOpen = false;
        }

        internal void OpenForPad(Vector3 point)
        {
            Open(point, new Vector2(Screen.width, Screen.height) * 0.5f);
            _pad = _padOpen = IsOpen;
            if (!IsOpen)
                return;
            _open = 0;
            Fill();
        }

        internal void TickPad(Vector2 stick, bool choose, bool more, bool back)
        {
            if (!_pad || PluginServices.Team == null || PluginServices.Team.Selectable().Count == 0 || back && !_inFan)
            {
                Close();
                return;
            }

            if (back)
            {
                _inFan = false;
                _child = -1;
            }
            else if (stick.magnitude > PadReach)
            {
                Steer(Mathf.Repeat(Mathf.Atan2(stick.x, stick.y) * Mathf.Rad2Deg, 360f));
            }

            Entry entry = Pointed();
            bool opens = !_inFan && entry != null && entry.Children.Count > 0;
            bool runs = entry != null && entry.Enabled && entry.Run != null;
            if (opens && (more || choose && !runs))
            {
                _inFan = true;
                _child = Mathf.Max(0, entry.Children.FindIndex(one => one.On && one.Enabled));
            }
            else if (choose && runs)
            {
                entry.Run();
                if (!entry.Stays)
                {
                    Close();
                    return;
                }
            }

            _padKeys.text = _inFan ? "[A] CHOOSE   [B] BACK" : "[A] CHOOSE" + (opens ? "   [RB] MORE" : string.Empty) + "   [B] CLOSE";
            Fill();
        }

        private void Steer(float angle)
        {
            if (!_inFan)
            {
                _open = Mathf.FloorToInt(Mathf.Repeat(angle + Sector * 0.5f, 360f) / Sector) % _ring.Length;
                return;
            }

            int count = _open >= 0 && _open < _entries.Count ? _entries[_open].Children.Count : 0;
            if (count == 0)
            {
                _inFan = false;
                _child = -1;
                return;
            }

            float into = Mathf.Repeat(angle - FanStart(_open, Sector, count) - count * ChildDegrees * 0.5f + 180f, 360f) - 180f + count * ChildDegrees * 0.5f;
            _child = Mathf.Clamp(Mathf.FloorToInt(into / ChildDegrees), 0, count - 1);
        }

        /// <param name="screen">Where the pointer is.</param>
        internal void Tick(Vector2 screen, bool clicked)
        {
            if (!IsOpen)
                return;
            if (PluginServices.Team == null || PluginServices.Team.Selectable().Count == 0)
            {
                Close();
                return;
            }

            float scale = _canvas.localScale.x > 0f ? _canvas.localScale.x : 1f;
            Aim(screen / scale - _root.anchoredPosition);
            Entry entry = Pointed();
            if (clicked && entry != null && entry.Stays && entry.Enabled)
                entry.Run?.Invoke();
            Fill();
        }

        /// <summary>The key was let go.</summary>
        internal void Release()
        {
            Entry entry = Pointed();
            if (entry != null && entry.Enabled)
                entry.Run?.Invoke();
            Close();
        }

        private Entry Pointed()
        {
            if (_open < 0 || _open >= _entries.Count)
                return null;
            Entry entry = _entries[_open];
            return _child >= 0 && _child < entry.Children.Count ? entry.Children[_child] : entry;
        }

        private float Sector
        {
            get { return 360f / _ring.Length; }
        }

        private static float FanStart(int parent, float sector, int children)
        {
            return parent * sector - children * ChildDegrees * 0.5f;
        }

        private void Aim(Vector2 way)
        {
            float distance = way.magnitude;
            _child = -1;
            if (distance < HubRadius)
            {
                _open = -1;
                return;
            }

            float angle = Mathf.Repeat(Mathf.Atan2(way.x, way.y) * Mathf.Rad2Deg, 360f);
            if (distance > RingRadius && _open >= 0 && _open < _entries.Count && _entries[_open].Children.Count > 0)
            {
                int count = _entries[_open].Children.Count;
                float into = Mathf.Repeat(angle - FanStart(_open, Sector, count) + 180f, 360f) - 180f;
                // A little beside the last one still counts.
                if (into > -ChildDegrees * 0.5f && into < (count + 0.5f) * ChildDegrees)
                {
                    _child = Mathf.Clamp(Mathf.FloorToInt(into / ChildDegrees), 0, count - 1);
                    return;
                }
            }

            _open = Mathf.FloorToInt(Mathf.Repeat(angle + Sector * 0.5f, 360f) / Sector) % _ring.Length;
        }

        // ---- what it offers ----

        private void Fill()
        {
            TeamDirector team = PluginServices.Team;
            if (_victim != null && (!_victim.alive || _victim.dying))
                _victim = null;
            _entries = Entries(team);
            _who.text = team.Selected == null ? "ALL" : team.Selected.Person.Name;
            global::Player player = global::Player.Instance;
            _target.text = _victim == null || player == null ? string.Empty
                : FirePolicy.LabelOf(TeamDirector.KindOf(_victim)) + "  " + Mathf.RoundToInt(RaidWorldUtil.FlatDistance(_victim.transform.position, player.transform.position) / UnitsPerMetre) + "m";
            for (int i = 0; i < _ring.Length; i++)
                Paint(_ring[i], _entries[i], InnerRadius, RingRadius, (i - 0.5f) * Sector, (i + 0.5f) * Sector, i == _open && _child < 0, i == _open);
            List<Entry> children = _open >= 0 ? _entries[_open].Children : new List<Entry>();
            for (int i = 0; i < _fan.Length; i++)
            {
                bool used = i < children.Count;
                Show(_fan[i], used);
                float from = used ? FanStart(_open, Sector, children.Count) + i * ChildDegrees : 0f;
                if (used)
                    Paint(_fan[i], children[i], OuterInner, OuterRadius, from, from + ChildDegrees, i == _child, i == _child);
            }
        }

        private static void Show(Piece piece, bool on)
        {
            foreach (Graphic part in new Graphic[] { piece.Back, piece.Rim, piece.Label, piece.State })
                part.gameObject.SetActive(on);
        }

        private static void Paint(Piece piece, Entry entry, float inner, float outer, float from, float to, bool pointed, bool open)
        {
            float gap = Gap * RingRadius / outer;
            piece.Back.Shape(inner, outer, from + gap, to - gap);
            piece.Back.color = pointed && entry.Enabled ? SovietUiStyle.Alpha(SovietUiStyle.Blood, 0.94f)
                : SovietUiStyle.Alpha(open ? SovietUiStyle.SurfaceHover : entry.On ? SovietUiStyle.Moss : SovietUiStyle.SurfaceCard, 0.88f);
            piece.Rim.Shape(outer - 4f, outer, from + gap, to - gap);
            piece.Rim.color = entry.On ? SovietUiStyle.MossBright : pointed && entry.Enabled ? SovietUiStyle.BloodBright : SovietUiStyle.Alpha(SovietUiStyle.BorderMid, 0.9f);
            float middle = (from + to) * 0.5f * Mathf.Deg2Rad;
            Vector2 at = new Vector2(Mathf.Sin(middle), Mathf.Cos(middle)) * ((inner + outer) * 0.5f);
            bool two = entry.State.Length > 0;
            piece.Label.text = entry.Label;
            piece.Label.color = entry.Enabled ? SovietUiStyle.Bone : SovietUiStyle.AshDim;
            piece.Label.rectTransform.anchoredPosition = at + new Vector2(0f, two ? 8f : 0f);
            piece.State.text = entry.State;
            piece.State.color = entry.On ? SovietUiStyle.MossBright : entry.Enabled ? SovietUiStyle.Ember : SovietUiStyle.AshDim;
            piece.State.rectTransform.anchoredPosition = at - new Vector2(0f, 9f);
        }

        private List<Entry> Entries(TeamDirector team)
        {
            List<TeamMate> men = team.Commanded();
            bool raid = !PluginServices.IsInSiege;
            List<Entry> all = new List<Entry>();

            Entry go = new Entry { Label = _victim != null ? "ATTACK" : "GO HERE", State = KeyOf(SquadInput.SendKey), Enabled = men.Count > 0 };
            if (_victim != null)
            {
                go.Run = () => team.OrderAttack(_victim, AttackWith.Rules);
                go.Children.Add(new Entry { Label = "SHOOT", Enabled = men.Exists(one => one.HasLoadedGun), Run = () => team.OrderAttack(_victim, AttackWith.Gun) });
                go.Children.Add(new Entry { Label = "MELEE", Run = () => team.OrderAttack(_victim, AttackWith.Melee) });
                bool gunman = _victim.hasRangedAttack;
                go.Children.Add(new Entry { Label = "SUPPRESS", Enabled = gunman && men.Exists(TeamDirector.CanSuppress), Run = () => team.OrderAttack(_victim, AttackWith.Suppress) });
                go.Children.Add(new Entry { Label = "FLANK", Enabled = men.Count > 0, Run = () => team.OrderAttack(_victim, AttackWith.Flank) });
                go.Children.Add(new Entry { Label = "PINCER", State = "1 + " + Mathf.Max(1, men.Count - 1), Enabled = gunman && men.Count > 1 && men.Exists(TeamDirector.CanSuppress), Run = () => team.OrderPincer(_victim) });
            }
            else
            {
                go.Run = () => team.OrderTo(_point);
            }

            all.Add(go);

            int bags = men.Sum(one => one.Identity.Carried.Count);
            Entry search = new Entry { Label = "SEARCH", State = bags > 0 ? bags + " IN BAGS" : string.Empty, Enabled = raid && men.Count > 0 && team.CanSearch(_point) };
            search.Run = () => team.OrderSearch(_point);
            search.Children.Add(new Entry { Label = "DROP BAGS", Enabled = raid && bags > 0, Run = team.OrderDropBags });
            all.Add(search);

            Entry guns = new Entry { Label = "SHOOT AT", State = Count(FirePolicy.Kinds.Count(kind => men.Exists(one => (one.Targets & kind) != 0)), FirePolicy.Kinds.Length) };
            foreach (GunTargets kind in FirePolicy.Kinds)
            {
                GunTargets one = kind;
                guns.Children.Add(Toggle(FirePolicy.LabelOf(kind), men, mate => (mate.Targets & one) != 0, () => team.ToggleTarget(one)));
            }

            guns.Children.Add(Toggle("LAST RESORT", men, mate => mate.LastResort, team.ToggleLastResort));
            all.Add(guns);

            Entry fire = new Entry { Label = "RULE", State = men.Count == 0 ? string.Empty : men.TrueForAll(one => one.Fire == men[0].Fire) ? FirePolicy.LabelOf(men[0].Fire) : "MIXED" };
            foreach (FireRule rule in new[] { FireRule.Free, FireRule.Return, FireRule.Hold })
            {
                FireRule one = rule;
                fire.Children.Add(new Entry { Label = FirePolicy.LabelOf(rule), On = men.Count > 0 && men.TrueForAll(mate => mate.Fire == one), Run = () => team.SetFireRule(one) });
            }

            all.Add(fire);

            TeamMate nurse = team.FindNurse();
            int hurt = men.Count(TeamDirector.NeedsBandage);
            Entry bandage = new Entry { Label = "BANDAGE", State = men.Sum(one => one.Bandages + (one.OwnBandage ? 1 : 0)) + " LEFT", Enabled = nurse != null || hurt > 0 };
            bandage.Children.Add(new Entry { Label = "YOU", State = nurse != null ? nurse.Person.Name : string.Empty, Enabled = nurse != null, Run = team.OrderNurse });
            bandage.Children.Add(new Entry { Label = "THEMSELVES", State = hurt > 0 ? hurt + " HURT" : string.Empty, Enabled = hurt > 0, Run = team.OrderBandage });
            all.Add(bandage);

            Entry shape = new Entry { Label = "FORMATION", State = team.Shape.ToString().ToUpperInvariant() };
            foreach (SquadShape form in new[] { SquadShape.Close, SquadShape.Line, SquadShape.Ahead, SquadShape.Circle })
            {
                SquadShape one = form;
                shape.Children.Add(new Entry { Label = form.ToString().ToUpperInvariant(), On = team.Shape == form, Run = () => team.SetShape(one) });
            }

            all.Add(shape);

            Entry who = new Entry { Label = "MEN", State = team.Selected == null ? "ALL" : team.Selected.Person.Name };
            who.Children.Add(new Entry { Label = "ALL", On = team.Selected == null, Stays = true, Run = () => team.Select(null) });
            foreach (TeamMate mate in team.Selectable().Take(MaxChildren - 1))
            {
                TeamMate one = mate;
                who.Children.Add(new Entry { Label = mate.Person.Name, State = mate.HasLoadedGun ? mate.Rounds + " RDS" : "MELEE", On = team.Selected == mate, Stays = true, Run = () => team.Select(one) });
            }

            all.Add(who);
            int steps = men.Sum(one => one.RunsPlan ? 0 : one.Steps.Count);
            Entry plan = new Entry { Label = "PLAN", State = team.Planning ? steps == 0 ? "ON" : "GO " + KeyOf(SquadInput.HoldKey) : "OFF", On = team.Planning, Enabled = men.Count > 0 };
            plan.Run = () =>
            {
                if (team.Planning && team.HasPlan)
                    team.StartPlan();
                else
                    team.SetPlanning(!team.Planning);
            };
            plan.Children.Add(new Entry { Label = "GO", State = steps + (steps == 1 ? " STEP" : " STEPS"), Enabled = team.Planning && team.HasPlan, Run = team.StartPlan });
            bool open = team.Planning && steps > 0;
            plan.Children.Add(new Entry { Label = "THEN", State = SquadHud.WaitText(team.NextWait), On = team.NextWait != PlanWait.None, Enabled = open, Stays = true, Run = team.CycleWait });
            plan.Children.Add(new Entry { Label = "FIRE", State = SquadHud.FireText(team.NextFire), On = team.NextFire.HasValue, Enabled = open, Stays = true, Run = team.CyclePlanFire });
            plan.Children.Add(new Entry { Label = "LOOK HERE", State = KeyOf(SquadInput.LookKey), Enabled = team.CanLook, Run = () => team.LookAt(_point) });
            plan.Children.Add(new Entry { Label = "CLEAR", Enabled = team.HasPlan, Run = team.ClearPlan });
            plan.Children.Add(new Entry { Label = "CANCEL", Enabled = team.Planning, Run = () => team.SetPlanning(false) });
            all.Add(plan);
            all.Add(new Entry { Label = "HOLD", State = KeyOf(SquadInput.HoldKey), Enabled = men.Count > 0, On = men.Count > 0 && men.TrueForAll(one => one.Order == MateOrder.Hold), Run = team.OrderHold });
            all.Add(new Entry { Label = "FOLLOW", State = KeyOf(SquadInput.HoldKey), Enabled = men.Count > 0, On = men.Count > 0 && men.TrueForAll(one => one.Order == MateOrder.Follow), Run = team.OrderFollow });
            return all;
        }

        private string KeyOf(KeyCode key)
        {
            return _pad ? string.Empty : "[" + key + "]";
        }

        private static string Count(int used, int all)
        {
            return used == 0 ? "NOBODY" : used + "/" + all;
        }

        private static Entry Toggle(string label, List<TeamMate> men, Func<TeamMate, bool> has, Action run)
        {
            int on = men.Count(has);
            return new Entry { Label = label, On = on > 0 && on == men.Count, State = on == 0 ? "OFF" : on == men.Count ? "ON" : on + "/" + men.Count, Enabled = men.Count > 0, Stays = true, Run = run };
        }
    }
}
