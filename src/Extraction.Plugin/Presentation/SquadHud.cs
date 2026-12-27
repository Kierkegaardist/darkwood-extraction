using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The keys that command the squad.</summary>
    internal static class SquadInput
    {
        internal const KeyCode SendKey = KeyCode.G;
        internal const KeyCode HoldKey = KeyCode.H;
        internal const KeyCode SelectKey = KeyCode.T;
        internal const KeyCode FireKey = KeyCode.B;
        internal const KeyCode ShapeKey = KeyCode.N;
        internal const KeyCode LookKey = KeyCode.L;

        /// <summary>Where the pointer is in the world.</summary>
        internal static Vector3 Point
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get { return global::Core.mouseWorldPosition(true); }
        }

        internal static Vector2 Screen
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get { return Input.mousePosition; }
        }

        internal static bool Clicked
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get { return Input.GetMouseButtonDown(0); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Held(KeyCode key)
        {
            return Input.GetKey(key);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Down(KeyCode key)
        {
            return Input.GetKeyDown(key);
        }
    }

    /// <summary>The send key: a tap gives the order that fits the place, holding it opens the wheel.</summary>
    internal sealed class SquadKeys
    {
        private const float HoldSeconds = 0.2f;

        private readonly CommandWheel _wheel;
        private float _downAt = -1f;
        private Vector3 _point;
        private Vector2 _screen;

        internal SquadKeys(CommandWheel wheel)
        {
            _wheel = wheel;
        }

        /// <summary>The wheel opens at once and stays open: the thumb is on the stick now.</summary>
        private void TickPad(TeamDirector team)
        {
            _downAt = -1f;
            if (_wheel.IsOpen)
                _wheel.TickPad(PadChords.Stick, UiInput.PadDown("A"), UiInput.PadDown("RB"), UiInput.PadDown("B"));
            else if (PadChords.Down)
                _wheel.OpenForPad(team.PointAhead());
        }

        internal void Cancel()
        {
            _downAt = -1f;
            if (_wheel.IsOpen)
                _wheel.Close();
        }

        internal void Tick(TeamDirector team)
        {
            if (UiInput.ControllerMode)
            {
                TickPad(team);
                return;
            }

            bool held = SquadInput.Held(SquadInput.SendKey);
            if (_wheel.IsOpen)
            {
                _wheel.Tick(SquadInput.Screen, SquadInput.Clicked);
                if (!held)
                    _wheel.Release();
                return;
            }

            if (SquadInput.Down(SquadInput.SendKey))
            {
                _downAt = Time.unscaledTime;
                _point = SquadInput.Point;
                _screen = SquadInput.Screen;
            }

            if (_downAt < 0f)
                return;
            if (!held)
            {
                _downAt = -1f;
                if (SquadInput.Held(KeyCode.LeftAlt))
                    team.PlanTo(_point);
                else
                    team.OrderTo(_point);
            }
            else if (Time.unscaledTime - _downAt >= HoldSeconds)
            {
                _downAt = -1f;
                _wheel.Open(_point, _screen);
            }
        }
    }

    /// <summary>One line per man: health, ammo and what he is doing.</summary>
    internal sealed class SquadHud
    {
        private const int MaxRows = 6;
        private const float RowWidth = 200f;
        private const float RowHeight = 38f;
        private const float Left = 68f;
        private const float Top = 112f;
        /// <summary>Below the box with the clock of the siege.</summary>
        private const float SiegeTop = 158f;

        private sealed class Row
        {
            internal GameObject Root;
            internal Image Accent;
            internal Text Name;
            internal Text Order;
            internal Text Ammo;
            internal RectTransform Health;
        }

        private readonly GameObject _root;
        private readonly Text _keys;
        private readonly Row[] _rows = new Row[MaxRows];

        internal SquadHud(Transform parent)
        {
            RectTransform root = SovietUiStyle.NewRect("Squad", parent);
            SovietUiStyle.Anchor(root, new Vector2(0f, 1f), new Vector2(Left, -Top), new Vector2(RowWidth, 10f));
            _root = root.gameObject;
            for (int i = 0; i < MaxRows; i++)
            {
                Image card = SovietUiStyle.CreatePanel("Man" + i, root, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.72f), false);
                SovietUiStyle.TopLeft(card.rectTransform, 0f, i * (RowHeight + 4f), RowWidth, RowHeight);
                SovietUiStyle.CreateFrame("Outer", card.transform, SovietUiStyle.BorderDim);
                Row row = new Row { Root = card.gameObject, Accent = SovietUiStyle.CreateDivider(card.transform, 0f, 0f, 3f, RowHeight, SovietUiStyle.MossBright) };
                row.Name = Label(card.transform, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft, 10f, 2f, RowWidth - 76f, 18f);
                row.Ammo = Label(card.transform, 12, SovietUiStyle.Bone, TextAnchor.MiddleRight, RowWidth - 66f, 2f, 58f, 18f);
                row.Order = Label(card.transform, 10, SovietUiStyle.Ash, TextAnchor.MiddleLeft, 10f, 18f, RowWidth - 18f, 13f);
                row.Health = SovietUiStyle.CreateProgressBar("Health", card.transform, SovietUiStyle.SurfaceInset, SovietUiStyle.BloodBright);
                SovietUiStyle.TopLeft(row.Health, 10f, RowHeight - 6f, RowWidth - 18f, 3f);
                card.gameObject.SetActive(false);
                _rows[i] = row;
            }

            _keys = Label(root, 10, SovietUiStyle.Ash, TextAnchor.MiddleLeft, 2f, 0f, RowWidth + 230f, 16f);
            _root.SetActive(false);
        }

        private static Text Label(Transform parent, int size, Color color, TextAnchor anchor, float x, float y, float width, float height)
        {
            Text text = SovietUiStyle.CreateText("Text", parent, string.Empty, size, color, anchor, FontStyle.Bold);
            SovietUiStyle.AddOutline(text);
            SovietUiStyle.FitText(text, 8);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
            return text;
        }

        internal void Tick(bool visible)
        {
            TeamDirector team = PluginServices.Team;
            IReadOnlyList<TeamMate> men = team?.Mates;
            int used = 0;
            for (int i = 0; visible && men != null && i < men.Count && used < MaxRows; i++)
            {
                if (men[i] != null && men[i].IsUp)
                    Fill(_rows[used++], men[i], team.Selected);
            }

            if (_root.activeSelf != used > 0)
                _root.SetActive(used > 0);
            for (int i = 0; i < MaxRows; i++)
            {
                if (_rows[i].Root.activeSelf != i < used)
                    _rows[i].Root.SetActive(i < used);
            }

            if (used == 0)
                return;
            bool anyone = men.Any(mate => mate != null && mate.IsUp && !mate.Missing);
            _keys.color = team.Planning || team.AwaitsSignal ? SovietUiStyle.Ember : SovietUiStyle.Ash;
            Set(_keys, !anyone ? string.Empty : team.Planning ? PlanKeys(team) : team.AwaitsSignal ? "[" + GoKey + "] SIGNAL: GO ON" : UiInput.ControllerMode ? "[" + PadChords.OrdersLabel + "] ALL ORDERS  [" + PadChords.HoldLabel + "] HOLD/FOLLOW" + (used > 1 ? "  [" + PadChords.PickLabel + "] PICK" : string.Empty) : "[" + SquadInput.SendKey + "] " + team.DescribeOrder(SquadInput.Point) + "  HOLD [" + SquadInput.SendKey + "] ALL ORDERS  [" + SquadInput.HoldKey + "] HOLD/FOLLOW" + (used > 1 ? "  [" + SquadInput.SelectKey + "] PICK" : string.Empty) + "  [ALT+" + SquadInput.SendKey + "] PLAN");
            ((RectTransform)_root.transform).anchoredPosition = new Vector2(Left, PluginServices.IsInSiege ? -SiegeTop : -Top);
            _keys.rectTransform.anchoredPosition = new Vector2(2f, -used * (RowHeight + 4f));
        }

        private static string GoKey
        {
            get { return UiInput.ControllerMode ? PadChords.HoldLabel : SquadInput.HoldKey.ToString(); }
        }

        internal static string WaitText(PlanWait wait)
        {
            return wait == PlanWait.All ? "WAIT FOR ALL" : wait == PlanWait.Signal ? "WAIT FOR SIGNAL" : "NO WAIT";
        }

        internal static string FireText(FireRule? rule)
        {
            return rule.HasValue ? FirePolicy.LabelOf(rule.Value) : "OWN RULE";
        }

        private static string PlanKeys(TeamDirector team)
        {
            string add = UiInput.ControllerMode ? PadChords.OrdersLabel : SquadInput.SendKey.ToString();
            return "PLAN  \u2022  [" + add + "] ADD " + team.DescribeOrder(SquadInput.Point) + (team.HasPlan ? "  [" + GoKey + "] GO" + (UiInput.ControllerMode ? string.Empty : "  [" + SquadInput.ShapeKey + "] " + WaitText(team.NextWait) + "  [" + SquadInput.FireKey + "] " + FireText(team.NextFire) + (team.CanLook ? "  [" + SquadInput.LookKey + "] LOOK" : string.Empty)) : string.Empty)
                + (UiInput.ControllerMode ? "  [" + PadChords.PickLabel + "] PICK" : "  [" + SquadInput.SelectKey + "] PICK");
        }

        private static void Fill(Row row, TeamMate mate, TeamMate selected)
        {
            bool takesOrders = !mate.Lying && !mate.Down && (selected == null || selected == mate);
            row.Accent.color = !takesOrders ? SovietUiStyle.BorderMid : selected != null ? SovietUiStyle.Ember : SovietUiStyle.MossBright;
            row.Name.color = takesOrders ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            Set(row.Name, mate.Person.Name);
            bool gun = mate.Weapon != null && mate.Weapon.IsGun;
            Set(row.Ammo, gun ? mate.Rounds + " RDS" : string.Empty);
            // Dim while the gun is on his back.
            row.Ammo.color = mate.Rounds <= 0 ? SovietUiStyle.BloodBright : mate.AimsGun ? SovietUiStyle.Bone : SovietUiStyle.AshDim;
            bool restrained = !mate.Down && mate.FireNow != FireRule.Free;
            bool speaks = mate.Speech.Length > 0;
            Set(row.Order, (speaks ? mate.Speech : mate.StateText) + (restrained ? "  \u2022  " + FirePolicy.LabelOf(mate.FireNow) : string.Empty)
                + (mate.Identity.Carried.Count > 0 ? "  \u2022  " + TeamDirector.BagText(mate) : string.Empty));
            row.Order.color = mate.Down ? SovietUiStyle.BloodBright : restrained || speaks ? SovietUiStyle.Ember : SovietUiStyle.Ash;
            row.Health.Find("Fill").GetComponent<Image>().color = mate.MendFor > 0f ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright;
            SovietUiStyle.SetProgress(row.Health, mate.Character.health / Mathf.Max(1f, mate.Character.maxHealth));
        }

        private static void Set(Text text, string value)
        {
            if (text.text != value)
                text.text = value;
        }
    }
}
