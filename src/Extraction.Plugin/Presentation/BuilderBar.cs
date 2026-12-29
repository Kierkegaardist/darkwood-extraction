using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>
    /// The interface of the builder: a strip of paper along the bottom with tools and furniture, one on top with the supplies, and a slip with
    /// the price at the pointer. Only the two strips take clicks.
    /// </summary>
    internal sealed class BuilderBar
    {
        private enum Tab
        {
            Structure,
            Rooms,
            Storage,
            Living,
            Furniture,
            Rugs,
            Defense,
            Trophies,
            Team
        }

        private struct Price
        {
            internal string TypeId;
            internal string Amount;
            internal bool Enough;
        }

        private const float Name = 1.75f;
        private const float Number = 1.625f;
        private const float Detail = 1.5f;
        private const float Least = 1.375f;
        private const float Icon = 26f;
        private const float StatusLeft = 205f;
        private const float StatusRow = 865f;
        private const float StatusGap = 34f;
        private const float RowPitch = 26f;
        private const float FocusRow = 1033f;

        private readonly HideoutBuilder _builder;
        private readonly Action _onExit;
        private readonly GameObject _root;
        private readonly RectTransform _canvas;
        private readonly RectTransform _supplies;
        private readonly RectTransform _body;
        private readonly RectTransform _hints;
        private readonly RectTransform _tag;
        private readonly BuilderTags _tags;
        private readonly List<Action> _choices = new List<Action>();
        private Tab _tab;
        private int _page;
        private int _pages = 1;
        private int _shownRevision = -1;
        private int _keysVersion;
        private string _shownHint;
        /// <summary>How far everything makes way for a second line of keys.</summary>
        private float _lift;
        private HideoutPlanChange _shownChange;
        private string _shownProblem;
        private string _shownLabel;
        private string _shownNote;
        private Vector2 _tagSize;
        private int _padIndex = -1;
        private Vector2 _padHeld;
        /// <summary>The saved room whose button was pressed once.</summary>
        private RoomBlueprint _forgetting;

        internal BuilderBar(Transform canvas, HideoutBuilder builder, Action onExit)
        {
            _builder = builder;
            _onExit = onExit;
            _canvas = (RectTransform)canvas;
            var root = SovietUiStyle.NewRect("Builder", canvas);
            SovietUiStyle.Stretch(root, 0f, 0f, 0f, 0f);
            _root = root.gameObject;
            var page = Paper.Page("Page", root);
            _tags = new BuilderTags(_canvas, page);

            var sheets = Paper.Layer("Sheets", page);
            Block(sheets, 456f, 0f, 1008f, 70f);
            Paper.Turned(sheets, Paper.Leaf, new Rect(8f, 15f, 26f, 351f), 456f, 0f, 1008f, 70f, Paper.Lit);
            Block(sheets, 174f, 782f, 1572f, 298f);
            Paper.Turned(sheets, Paper.Leaf, new Rect(8f, 10f, 67f, 356f), 174f, 782f, 1572f, 298f, Paper.Lit);
            LongRule(sheets, 837f);

            _supplies = Paper.Layer("Supplies", page);
            _body = Paper.Layer("Body", page);
            _hints = Paper.Layer("Hints", page);
            _tag = SovietUiStyle.NewRect("Tag", Paper.Layer("Pointer", page));
            _root.SetActive(false);
        }

        /// <summary>What lies under the paper gets no clicks and no wheel.</summary>
        private static void Block(Transform parent, float x, float y, float width, float height)
        {
            SovietUiStyle.TopLeft(SovietUiStyle.CreatePanel("Block", parent, Color.clear, true).rectTransform, x, y, width, height);
        }

        private static void LongRule(Transform parent, float y)
        {
            foreach (var x in new[] { 202f, 707f, 1212f })
                Paper.Rule(parent, x, y, 508f);
        }

        internal void Show(bool visible)
        {
            if (_root.activeSelf == visible)
                return;
            _root.SetActive(visible);
            if (!visible)
                return;
            _shownRevision = -1;
            _shownHint = null;
            _tab = _builder.Placing.Length > 0 ? Tab.Furniture : Tab.Structure;
            _page = 0;
            _padIndex = -1;
        }

        internal void Refresh()
        {
            _shownRevision = -1;
        }

        internal void Tick()
        {
            if (!_root.activeSelf)
                return;
            TickPad();
            var wheel = BuilderInput.OverUi ? BuilderInput.Wheel : 0f;
            if (Mathf.Abs(wheel) > 0.01f)
                Turn(wheel < 0f ? 1 : -1);
            if (_shownHint != _builder.Hint)
                DrawHint(_builder.Hint);
            if (_shownRevision != _builder.Revision || _keysVersion != ModKeys.Version)
            {
                _shownRevision = _builder.Revision;
                _keysVersion = ModKeys.Version;
                Redraw();
            }
            _tags.Tick(TickTag(), _shownLabel);
        }

        private void Open(Tab tab)
        {
            if (tab != Tab.Team && _builder.Tool == BuilderTool.Station || tab != Tab.Defense && _builder.Tool == BuilderTool.Trap)
                _builder.Pick(BuilderTool.Select);
            _forgetting = null;
            _tab = tab;
            _page = 0;
            _padIndex = -1;
            _shownRevision = -1;
        }

        private void Turn(int pages)
        {
            var page = Mathf.Clamp(_page + pages, 0, _pages - 1);
            if (page == _page)
                return;
            _page = page;
            _padIndex = -1;
            _shownRevision = -1;
        }

        /// <summary>The D-pad goes through the choices, and up and down through the tabs.</summary>
        private void TickPad()
        {
            var pad = UiInput.ControllerMode && InputScript.Instance != null ? InputScript.Instance.rewiredPlayer : null;
            if (pad == null)
                return;
            var held = new Vector2(Mathf.Round(pad.GetAxisRaw("Dpad Horizontal")), Mathf.Round(pad.GetAxisRaw("Dpad Vertical")));
            var before = _padHeld;
            _padHeld = held;
            if (held == before)
                return;
            var tabs = Enum.GetValues(typeof(Tab)).Length;
            if (Mathf.Abs(held.y) > 0.5f)
                Open((Tab)(((int)_tab + (held.y < 0f ? 1 : tabs - 1)) % tabs));
            else if (Mathf.Abs(held.x) > 0.5f && _choices.Count > 0)
            {
                var next = _padIndex + (held.x > 0f ? 1 : -1);
                if (_pages > 1 && _padIndex >= 0 && (next < 0 || next >= _choices.Count))
                {
                    Turn(next < 0 ? -1 : 1);
                    return;
                }
                _padIndex = ((_padIndex < 0 && held.x < 0f ? 0 : _padIndex) + (held.x > 0f ? 1 : -1) + _choices.Count) % _choices.Count;
                _choices[_padIndex]();
            }
        }

        // ---- writing ---------------------------------------------------------------------

        private static float SizeFor(string text, float size, float width, float least = Detail)
        {
            while (size > least && Writing.WidthOf(text, size) > width)
                size = Mathf.Max(least, size - 0.125f);
            return size;
        }

        private static Writing Put(Transform parent, float x, float y, string text, float size, Color ink, Side side, float width, float least = Detail)
        {
            return Paper.Write(parent, x, y, text, SizeFor(text, size, width, least), ink, side);
        }

        /// <summary>Clicks leave nothing selected, or the space bar would press it again.</summary>
        private static Action Once(Action action)
        {
            return () =>
            {
                if (EventSystem.current != null)
                    EventSystem.current.SetSelectedGameObject(null);
                action();
            };
        }

        private static InkButton Alone(InkButton button)
        {
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            return button;
        }

        /// <summary>A word that does something: underlined, or grey if it cannot be done now.</summary>
        private static float Verb(Transform parent, string name, float x, float y, string text, float size, Color ink, bool can, Side side, float width, Action action, float drop = 7f)
        {
            size = SizeFor(text, size, width);
            var wide = Writing.WidthOf(text, size);
            if (!can)
            {
                Paper.Write(parent, x, y, text, size, Paper.Grey, side);
                return wide;
            }
            Paper.Underline(parent, x - wide * (int)side / 2f, y + drop, wide, ink);
            Alone(Paper.Verb(parent, name, x, y, text, size, ink, side, Mathf.Max(width, wide), Once(action)));
            return wide;
        }

        private static float WidthOf(List<Price> prices, string credits, float size, float gap)
        {
            var width = prices.Sum(p => Icon + 4f + Writing.WidthOf(p.Amount, size)) + gap * Mathf.Max(0, prices.Count - 1);
            return credits == null ? width : width + (prices.Count > 0 ? gap : 0f) + Writing.WidthOf(credits, size);
        }

        /// <summary>Pictures of materials with their amounts in one row, and what is short in red. In the middle of x, or from x on.</summary>
        private static float Costs(Transform parent, float x, float y, List<Price> prices, int credits, bool enoughCredits, float width, Side side = Side.Center, float size = Number)
        {
            var money = credits > 0 ? credits + " CR" : null;
            float gap = 16f;
            while (gap > 9f && WidthOf(prices, money, size, gap) > width)
                gap -= 1f;
            while (size > Least && WidthOf(prices, money, size, gap) > width)
                size -= 0.125f;
            var wide = WidthOf(prices, money, size, gap);
            var at = Mathf.Round(x - wide * (int)side / 2f);
            foreach (var price in prices)
            {
                Paper.ItemIn(parent, price.TypeId, at + Icon / 2f, y - 10f, Icon, Icon);
                var number = Paper.Write(parent, at + Icon + 4f, y, price.Amount, size, price.Enough ? Paper.Ink : Paper.Red, Side.Left);
                if (!price.Enough)
                    Paper.Pen(parent, at + Icon + 4f, y + 3f, Paper.Red, 3f, new Vector2(-3f, 1f), new Vector2(number.Width + 1f, 0f));
                at += Icon + 4f + number.Width + gap;
            }
            if (money == null)
                return wide;
            var cash = Paper.Write(parent, at, y, money, size, enoughCredits ? Paper.Ink : Paper.Red, Side.Left);
            if (!enoughCredits)
                Paper.Pen(parent, at, y + 3f, Paper.Red, 3f, new Vector2(0f, 1f), new Vector2(cash.Width, 0f));
            return wide;
        }

        private static List<Price> Prices(IEnumerable<KeyValuePair<string, int>> materials, CampaignProfile profile)
        {
            return Prices(materials.Select(m => new KeyValuePair<string, float>(m.Key, m.Value)), profile);
        }

        private static List<Price> Prices(IEnumerable<KeyValuePair<string, float>> materials, CampaignProfile profile)
        {
            return materials.Select(m => new Price
            {
                TypeId = m.Key, Amount = m.Value.ToString("0.##", CultureInfo.InvariantCulture), Enough = PluginServices.Building.CountMaterial(profile, m.Key) >= m.Value
            }).ToList();
        }

        // ---- the strip -------------------------------------------------------------------

        private void Redraw()
        {
            SovietUiStyle.Clear(_body);
            _choices.Clear();
            var profile = PluginServices.Coordinator?.CurrentProfile;
            var config = PluginServices.Catalog?.Furniture;
            if (profile == null || config == null)
                return;
            DrawTabs(profile);
            DrawSupplies(profile, config);
            _pages = 1;
            DrawTab(profile, config);
            DrawArrows();
        }

        private void DrawTabs(CampaignProfile profile)
        {
            var x = 206f;
            foreach (Tab tab in Enum.GetValues(typeof(Tab)))
            {
                var open = tab;
                var text = tab.ToString().ToUpperInvariant();
                var width = Writing.WidthOf(text, Name);
                if (tab == _tab)
                    Paper.Ring(_body, x + width / 2f, 809f, width + 30f, 39f, Paper.Red);
                else
                    Paper.Underline(_body, x, 827f, width, Paper.Ink);
                Paper.Write(_body, x, 820f, text, Name, Paper.Ink, Side.Left);
                Alone(Paper.Zone(_body, "Tab" + tab, x - 14f, 786f, width + 28f, 49f, x - 2f, 831f, width + 4f, Once(() => Open(open))));
                x += width + 34f;
            }
            var undo = PluginServices.Undo.Count(profile);
            Verb(_body, "Undo", 1472f, 820f, undo > 0 ? "UNDO (" + undo + ")" : "UNDO", Name, Paper.Red, undo > 0, Side.Center, 164f, _builder.Undo);
            Verb(_body, "Exit", 1645f, 820f, "EXIT " + ModKeys.Tag(ModKey.Build), Name, Paper.Red, true, Side.Center, 156f, _onExit);
        }

        private void DrawArrows()
        {
            if (_pages < 2)
                return;
            Paper.Write(_body, 1622f, StatusRow, _page + 1 + "/" + _pages, Number, Paper.Ink, Side.Center);
            foreach (var way in new[] { -1, 1 })
            {
                var by = way;
                var x = way < 0 ? 1548f : 1699f;
                var can = way < 0 ? _page > 0 : _page < _pages - 1;
                Paper.Pen(_body, x, 854f, can ? Paper.Red : Paper.Grey, 3f, new Vector2(-8f * way, -10f), new Vector2(6f * way, 0f), new Vector2(-8f * way, 10f));
                if (can)
                    Alone(Paper.Zone(_body, "Page" + way, x - 22f, 838f, 44f, 32f, 0f, 0f, 0f, Once(() => Turn(by))));
            }
        }

        private void DrawHint(string hint)
        {
            _shownHint = hint;
            SovietUiStyle.Clear(_hints);
            const float room = 1516f;
            var keys = hint.Split(new[] { "   " }, StringSplitOptions.RemoveEmptyEntries).Select(k => k.Trim()).ToList();
            var line = string.Join("   ", keys.ToArray());
            var size = SizeFor(line, Number, room, Least);
            var fits = Writing.WidthOf(line, size) <= room;
            var lift = fits ? 0f : 17f;
            if (lift != _lift)
                _shownRevision = -1;
            _lift = lift;
            LongRule(_hints, 1039f - lift);
            if (fits)
            {
                Paper.Write(_hints, 960f, 1070f, line, size, Paper.Ink, Side.Center);
                return;
            }
            // Broken only between two keys, where both halves are about as long.
            var cut = Enumerable.Range(1, Math.Max(1, keys.Count - 1)).OrderBy(n => Mathf.Abs(Writing.WidthOf(string.Join("   ", keys.Take(n).ToArray()), 1f) - Writing.WidthOf(string.Join("   ", keys.Skip(n).ToArray()), 1f))).First();
            Put(_hints, 960f, 1047f, string.Join("   ", keys.Take(cut).ToArray()), Detail, Paper.Ink, Side.Center, room, 1f);
            Put(_hints, 960f, 1072f, string.Join("   ", keys.Skip(cut).ToArray()), Detail, Paper.Ink, Side.Center, room, 1f);
        }

        /// <summary>The numbers of a tab in one line. What finds no room there goes on a slip beside the supplies, together with what is wrong.</summary>
        private void DrawStatus(CampaignProfile profile, IEnumerable<string> parts, string wrong = "")
        {
            var end = _pages > 1 ? 1510f : 1715f;
            if (_tab != Tab.Defense)
            {
                if (IsInvalid)
                    end -= Verb(_body, "AutoOpen", end, StatusRow, "AUTO-OPEN", Number, Paper.Red, true, Side.Right, 200f, _builder.AutoFixOpenings) + StatusGap;
                var repairs = PluginServices.Building.QuoteRepair(profile, null);
                if (repairs.Count > 0)
                {
                    end -= Costs(_body, end, StatusRow, Prices(repairs, profile), 0, true, 260f, Side.Right) + 16f;
                    end -= Verb(_body, "Repair", end, StatusRow, "REPAIR ALL", Number, Paper.Red, CanRepair(profile), Side.Right, 200f, _builder.RepairAll) + StatusGap;
                }
            }
            var pieces = parts.Where(p => !string.IsNullOrEmpty(p)).ToList();
            var size = Number;
            while (size > Detail && pieces.Sum(p => Writing.WidthOf(p, size) + StatusGap) - StatusGap > end - StatusLeft)
                size -= 0.125f;
            var x = StatusLeft;
            var left = new List<string>();
            foreach (var piece in pieces)
            {
                var width = Writing.WidthOf(piece, size);
                if (left.Count > 0 || x + width > end)
                {
                    left.Add(piece);
                    continue;
                }
                Paper.Write(_body, x, StatusRow, piece, size, Paper.Grey, Side.Left);
                x += width + StatusGap;
            }
            if (wrong.Length > 0 && left.Count == 0 && x + Writing.WidthOf(wrong, Detail) <= end)
            {
                Paper.Write(_body, x, StatusRow, wrong, Detail, Paper.Red, Side.Left);
                wrong = string.Empty;
            }
            if (left.Count > 0 || wrong.Length > 0)
                DrawMargin(left, wrong);
        }

        private void DrawMargin(List<string> grey, string red)
        {
            const float width = 420f;
            var lines = grey.SelectMany(g => Paper.Wrap(g, Detail, width - 28f)).Select(l => new KeyValuePair<string, Color>(l, Paper.Grey))
                .Concat(Paper.Wrap(red, Detail, width - 28f).Select(l => new KeyValuePair<string, Color>(l, Paper.Red))).ToList();
            var slip = SovietUiStyle.NewRect("Margin", _body);
            var wide = lines.Max(l => Writing.WidthOf(l.Key, Detail)) + 28f;
            BuilderTags.Slip(slip, wide, 12f + 27f * lines.Count);
            slip.anchoredPosition = new Vector2(1478f, -6f);
            for (var i = 0; i < lines.Count; i++)
                Paper.Write(slip, 14f, 27f + 27f * i, lines[i].Key, Detail, lines[i].Value, Side.Left);
        }

        private bool IsInvalid
        {
            get { return _builder.OpeningAudit != null && !_builder.OpeningAudit.IsCompliant; }
        }

        private static bool CanRepair(CampaignProfile profile)
        {
            return PluginServices.Building.FindRepairRefusal(profile, null).Length == 0;
        }

        private static string InvalidText(HideoutOpeningReport audit)
        {
            return audit != null && !audit.IsCompliant ? "INVALID: " + audit.Summary : string.Empty;
        }

        private void DrawTab(CampaignProfile profile, FurnitureCatalogConfig config)
        {
            var audit = _builder.OpeningAudit;
            _builder.ShowDefense(_tab == Tab.Defense);
            _builder.ShowStations(_tab == Tab.Team || _tab == Tab.Defense);
            if (_tab == Tab.Team)
                _tags.ShowMen(config, profile, _builder.ManId);
            else if (_tab == Tab.Defense)
                _tags.ShowDefense(_builder.Openings);
            else
                _tags.ShowRooms(config, profile);
            _tags.AppendCompliance(audit);
            switch (_tab)
            {
                case Tab.Structure:
                    DrawStructure(profile, config.Structure);
                    DrawStatus(profile, new[]
                    {
                        "FLOOR " + PluginServices.StructureView.Grid.FloorCount + "/" + config.Structure.MaxFloor,
                        audit != null ? "WAYS IN " + audit.MainEffectiveOpenings + "/" + audit.MainRequiredOpenings : string.Empty, audit != null ? audit.CompactSidesText() : string.Empty
                    }, InvalidText(audit));
                    return;
                case Tab.Rooms:
                    DrawRooms(profile, config);
                    DrawStatus(profile, new[]
                    {
                        "FLOOR " + PluginServices.StructureView.Grid.FloorCount + "/" + config.Structure.MaxFloor, "BEDS " + HideoutBuildPolicy.TeamBeds(config, profile).Count + "/" + config.MaxBeds
                    }.Concat(HideoutRoomPolicy.Effects(HideoutRoomPolicy.BonusOf(config, profile)).Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries)));
                    return;
                case Tab.Defense:
                    DrawDefense(profile, config, audit);
                    return;
                case Tab.Team:
                    DrawTeam(profile, config);
                    return;
            }
            var pieces = config.Pieces.Where(p => !p.Personal && (_tab == Tab.Trophies ? HideoutBuildPolicy.IsTrophy(p)
                : _tab == Tab.Storage ? HideoutBuildPolicy.StoresItems(p)
                : _tab == Tab.Furniture ? HideoutBuildPolicy.IsDecor(p) && !p.Flat : _tab == Tab.Rugs ? HideoutBuildPolicy.IsDecor(p) && p.Flat
                : HideoutBuildPolicy.IsBed(p) || HideoutBuildPolicy.IsLamp(p) || HideoutBuildPolicy.IsTraining(p) || FarmPolicy.IsFarm(p))).ToList();
            if (_tab == Tab.Furniture)
                pieces.InsertRange(0, HideoutBuildPolicy.Unplaced(config, profile));
            // The same for the whole tab, or the pages would not look alike.
            if (pieces.All(p => FitsIn(p, profile, 236f)))
                DrawPages(pieces, 6, 330f, 252f, (piece, x) => DrawPiece(piece, profile, x, 236f, x - 16f, 158f, x + 94f));
            else
                DrawPages(pieces, 4, 390f, 380f, (piece, x) => DrawPiece(piece, profile, x, 354f, x - 16f, 180f, x + 130f));
            DrawStatus(profile, _tab == Tab.Storage ? new[] { "STORAGE " + HideoutBuildPolicy.CountLimited(config, profile) + "/" + config.MaxPieces }
                : _tab == Tab.Living ? new[] { "BEDS " + HideoutBuildPolicy.TeamBeds(config, profile).Count + "/" + config.MaxBeds, "LAMPS " + HideoutBuildPolicy.CountKind(config, profile, HideoutBuildPolicy.IsLamp) + "/" + config.MaxLamps }
                : ComfortText(config, profile));
        }

        private void DrawPages<T>(List<T> all, int perPage, float first, float step, Action<T, float> draw)
        {
            _pages = Mathf.Max(1, (all.Count + perPage - 1) / perPage);
            _page = Mathf.Clamp(_page, 0, _pages - 1);
            var shown = all.Skip(_page * perPage).Take(perPage).ToList();
            for (var i = 0; i < shown.Count; i++)
                draw(shown[i], first + i * step);
        }

        /// <summary>One thing to pick. What cannot be picked is paper like the rest of it.</summary>
        private void Choice(string name, float x, float width, bool can, Action choose)
        {
            if (!can)
                return;
            _choices.Add(choose);
            Alone(Paper.Zone(_body, name, x - width / 2f, 870f, width, 167f - _lift, x - width / 2f + 20f, FocusRow - _lift, width - 40f, Once(choose)));
        }

        private void Ring(float x, float y, float width, float height)
        {
            Paper.Ring(_body, x, y, width, height, Paper.Red);
        }

        // ---- structure -------------------------------------------------------------------

        private void DrawStructure(CampaignProfile profile, StructureConfig rules)
        {
            var tools = new[] { BuilderTool.Select, BuilderTool.Room, BuilderTool.Wall, BuilderTool.SmallDoor, BuilderTool.Door, BuilderTool.Window, BuilderTool.Demolish };
            var names = new[] { "SELECT", "ROOM", "WALL", "SMALL DOOR", "DOOR", "WINDOW", "DEMOLISH" };
            var prices = new[] { null, rules.Wall, rules.Wall, rules.DoorSmall, rules.Door, rules.Window, null };
            const float step = 108f;
            var symbols = 908f - _lift / 2f;
            for (var i = 0; i < tools.Length; i++)
            {
                var tool = tools[i];
                var x = 253f + step * i;
                Glyph(tool, x, symbols);
                if (_builder.Tool == tool)
                    Ring(x, symbols, 100f, 76f - _lift);
                DrawNamePrice(x, names[i], prices[i] != null ? Sum(prices[i]) : null, string.Empty, profile);
                Choice(names[i], x, step, true, () => _builder.Pick(tool));
            }
            for (var i = 0; i < rules.FloorStyles.Count; i++)
            {
                var style = i;
                var x = 263f + step * (tools.Length + i);
                var refusal = HideoutStructurePolicy.FindStyleRefusal(PluginServices.Catalog.Furniture, profile, i);
                var side = 66f - _lift;
                var art = SovietUiStyle.NewRect("Floor", _body);
                SovietUiStyle.TopLeft(art, x - side / 2f, 877f, side, side);
                BuilderArt.AddFloor(art, rules.FloorStyles[i]);
                if (_builder.FloorStyle == i)
                {
                    Paper.Pen(_body, x, 946f - _lift, Paper.Red, 3f, new Vector2(-32f, 0f), new Vector2(32f, 0f));
                    if (_builder.Tool == BuilderTool.Floor)
                        Ring(x, symbols, 100f, 76f - _lift);
                }
                DrawNamePrice(x, rules.FloorStyles[i].DisplayName, Sum(rules.Floor, rules.FloorStyles[i].Price), refusal, profile);
                Choice("Floor" + i, x, step, refusal.Length == 0, () => _builder.PickFloor(style));
            }
        }

        /// <param name="price">Null for what has none, empty for what is free.</param>
        private void DrawNamePrice(float x, string name, List<KeyValuePair<string, float>> price, string refusal, CampaignProfile profile)
        {
            const float room = 104f;
            var words = Writing.WidthOf(name, Detail) <= room ? new List<string> { name } : Paper.Wrap(name, Detail, room);
            var costs = price != null ? Prices(price, profile) : new List<Price>();
            var stacked = refusal.Length == 0 && costs.Count > 1 && WidthOf(costs, null, Least, 9f) > room;
            var row = (stacked ? 969f : 994f) - _lift;
            for (var i = 0; i < words.Count; i++)
                Put(_body, x, row - RowPitch * (words.Count - 1 - i), words[i], Detail, Paper.Ink, Side.Center, room, 1f);
            if (refusal.Length > 0)
                Put(_body, x, 1026f - _lift, refusal.ToUpperInvariant(), Detail, Paper.Red, Side.Center, room, 1f);
            else if (stacked)
            {
                for (var i = 0; i < Mathf.Min(2, costs.Count); i++)
                    Costs(_body, x - 34f, 995f + 31f * i - _lift, costs.GetRange(i, 1), 0, true, room, Side.Left);
            }
            else if (costs.Count > 0)
                Costs(_body, x, 1026f - _lift, costs, 0, true, room);
            else if (price != null)
                Paper.Write(_body, x, 1026f - _lift, "FREE", Detail, Paper.Ink, Side.Center);
        }

        private static List<KeyValuePair<string, float>> Sum(params StructurePrice[] prices)
        {
            return prices.Where(p => p?.Materials != null).SelectMany(p => p.Materials.Select(m => new KeyValuePair<string, float>(m.TypeId, (float)m.Amount / Mathf.Max(1, p.Per))))
                .GroupBy(m => m.Key).Select(g => new KeyValuePair<string, float>(g.Key, g.Sum(m => m.Value))).ToList();
        }

        private void Line(float x, float y, Color ink, float width, params float[] at)
        {
            var points = new Vector2[at.Length / 2];
            for (var i = 0; i < points.Length; i++)
                points[i] = new Vector2(at[2 * i], at[2 * i + 1]);
            Paper.Pen(_body, x, y, ink, width, points);
        }

        private void Glyph(BuilderTool tool, float x, float y)
        {
            switch (tool)
            {
                case BuilderTool.Select:
                    Line(x, y, Paper.Ink, 3f, -19f, 24f, -20f, -25f, 22f, 4f, 4f, 6f, 16f, 26f, 6f, 30f, -6f, 10f, -19f, 24f);
                    break;
                case BuilderTool.Room:
                    Line(x, y, Paper.Ink, 3f, -8f, 21f, -30f, 21f, -30f, -21f, 30f, -21f, 30f, 21f, 10f, 21f);
                    Line(x, y, Paper.Ink, 3f, -8f, 24f, 3f, 9f);
                    break;
                case BuilderTool.Wall:
                    Line(x, y, Paper.Ink, 3f, -36f, -5f, 36f, -5f, 36f, 5f, -36f, 5f, -36f, -5f);
                    for (var t = -34f; t < 30f; t += 7f)
                        Line(x, y, Paper.Ink, 2f, t, 4f, t + 7f, -4f);
                    break;
                case BuilderTool.SmallDoor:
                case BuilderTool.Door:
                    var gap = tool == BuilderTool.SmallDoor ? 13f : 23f;
                    Line(x, y, Paper.Ink, 6f, -40f, 16f, -gap, 16f);
                    Line(x, y, Paper.Ink, 6f, gap, 16f, 40f, 16f);
                    Line(x, y, Paper.Ink, 3f, -gap, 16f, gap - 6f, 19f - 2f * gap);
                    Line(x, y, Paper.Ink, 2f, Enumerable.Range(0, 9).SelectMany(a => new[] { -gap + 2f * gap * Mathf.Cos(a / 10f), 16f - 2f * gap * Mathf.Sin(a / 10f) }).ToArray());
                    break;
                case BuilderTool.Window:
                    Line(x, y, Paper.Ink, 6f, -40f, 0f, -20f, 0f);
                    Line(x, y, Paper.Ink, 6f, 20f, 0f, 40f, 0f);
                    foreach (var side in new[] { -20f, 20f })
                        Line(x, y, Paper.Ink, 3f, side, -8f, side, 8f);
                    foreach (var pane in new[] { -3f, 3f })
                        Line(x, y, Paper.Ink, 2f, -20f, pane, 20f, pane);
                    break;
                case BuilderTool.Demolish:
                    Line(x, y, Paper.Red, 3f, -24f, -24f, 24f, 24f);
                    Line(x, y, Paper.Red, 3f, -24f, 24f, 24f, -24f);
                    break;
                case BuilderTool.CopyRoom:
                    Line(x, y, Paper.Ink, 3f, -33f, 10f, -33f, -27f, 10f, -27f, 10f, 10f, -33f, 10f);
                    Line(x, y, Paper.Ink, 3f, -10f, 15f, -10f, 28f, 34f, 28f, 34f, -10f, 16f, -10f);
                    break;
            }
        }

        // ---- rooms -----------------------------------------------------------------------

        private void DrawRooms(CampaignProfile profile, FurnitureCatalogConfig config)
        {
            Glyph(BuilderTool.CopyRoom, 310f, 919f - _lift);
            if (_builder.Tool == BuilderTool.CopyRoom)
                Ring(310f, 919f - _lift, 108f, 80f);
            Put(_body, 310f, 983f - _lift, "COPY ROOM", Name, Paper.Ink, Side.Center, 180f);
            Choice("CopyRoom", 310f, 190f, true, () => _builder.Pick(BuilderTool.CopyRoom));
            var rooms = PluginServices.SavedRooms.Rooms.Concat(config.Rooms).ToList();
            if (_builder.Furnished)
                DrawPages(rooms, 3, 647f, 432f, (room, x) => DrawFurnished(room, profile, config, x));
            else
                DrawPages(rooms, 4, 578f, 320f, (room, x) => DrawEmpty(room, profile, config, x));
        }

        private float Sketch(RoomBlueprint room, FurnitureCatalogConfig config, float x, float bottom, float width, float height)
        {
            var sketch = SovietUiStyle.NewRect("Sketch", _body).gameObject.AddComponent<RoomSketch>();
            SovietUiStyle.TopLeft(sketch.rectTransform, x - width / 2f, bottom - height, width, height);
            sketch.raycastTarget = false;
            sketch.Set(room, config);
            var drawn = room.Width * HideoutPlanGrid.CellSize * RoomSketch.ScaleFor(room, width, height);
            if (ReferenceEquals(_builder.Room, room))
                Ring(x, bottom - height / 2f, Mathf.Max(116f, drawn + 40f), height + 16f);
            return drawn;
        }

        private void DrawEmpty(RoomBlueprint room, CampaignProfile profile, FurnitureCatalogConfig config, float x)
        {
            var cost = PluginServices.Rooms.Quote(profile, room, false, out var credits, out _);
            Sketch(room, config, x, 947f - _lift, 120f, 70f - _lift);
            Put(_body, x, 985f - _lift, room.DisplayName, Name, Paper.Ink, Side.Center, 300f);
            Paper.Write(_body, x - 78f, 1020f - _lift, room.Width + " X " + room.Depth, Number, Paper.Grey, Side.Center);
            Costs(_body, x + 46f, 1020f - _lift, Prices(cost, profile), credits, profile.Credits >= credits, 200f);
            Choice("Room" + room.DisplayName, x, 310f, true, () => _builder.PickRoom(room));
            DrawForget(room, x + 106f, 910f - _lift);
        }

        private void DrawFurnished(RoomBlueprint room, CampaignProfile profile, FurnitureCatalogConfig config, float x)
        {
            const float half = 208f;
            var cost = PluginServices.Rooms.Quote(profile, room, true, out var credits, out var allowed);
            var pieces = room.Pieces.ConvertAll(p => config.Find(p.TypeId));
            var kind = HideoutRoomPolicy.KindOf(config, pieces, out var missing);
            if (HideoutRoomPolicy.IsCrowded(kind, pieces))
                kind = kind.Half();
            var saved = PluginServices.SavedRooms.Rooms.Contains(room);
            Sketch(room, config, x - half + 62f, 949f - _lift, 112f, 72f - _lift);
            var text = x - half + 140f;
            Put(_body, text, 893f - _lift / 3f, room.DisplayName, Name, Paper.Ink, Side.Left, saved ? 190f : 270f);
            Paper.Write(_body, text, 919f - _lift * 2f / 3f, room.Width + " X " + room.Depth, Detail, Paper.Grey, Side.Left);
            if (room.Pieces.Count > 0)
                Paper.Write(_body, text, 945f - _lift, allowed + "/" + room.Pieces.Count + " PIECES", Detail, allowed < room.Pieces.Count ? Paper.Red : Paper.Grey, Side.Left);
            if (kind != null && missing.Count == 0)
                Put(_body, x, 971f - _lift, HideoutRoomPolicy.Effects(kind).Replace(", SLEEPER HEAL", ", HEAL"), Detail, Paper.Grey, Side.Center, 2f * half, 1.125f);
            const int perRow = 4;
            var prices = Prices(cost, profile);
            var rows = Mathf.Max(1, (prices.Count + perRow - 1) / perRow);
            for (var row = 0; row < Mathf.Min(rows, 2); row++)
            {
                var isLast = row == Mathf.Min(rows, 2) - 1;
                Costs(_body, x, 999f + 29f * row - _lift, prices.Skip(row * perRow).Take(perRow).ToList(), isLast ? credits : 0, profile.Credits >= credits, 2f * half);
            }
            Choice("Room" + room.DisplayName, x, 424f, true, () => _builder.PickRoom(room));
            if (saved)
                DrawForget(room, x + half - 40f, 893f - _lift / 3f);
        }

        /// <summary>Forgets a saved room on the second press.</summary>
        private void DrawForget(RoomBlueprint room, float x, float y)
        {
            if (!PluginServices.SavedRooms.Rooms.Contains(room))
                return;
            var isAsked = ReferenceEquals(_forgetting, room);
            Verb(_body, "Forget" + room.DisplayName, x, y, isAsked ? "DELETE" : "X", Detail, Paper.Red, true, Side.Center, 120f, () =>
            {
                _forgetting = isAsked ? null : room;
                if (isAsked)
                    _builder.ForgetRoom(room);
                Refresh();
            });
        }

        // ---- furniture -------------------------------------------------------------------

        private static bool HasPrice(FurnitureDefinition definition)
        {
            return !HideoutBuildPolicy.IsTrophy(definition) && !HideoutBuildPolicy.IsUpgrade(definition);
        }

        private static bool FitsIn(FurnitureDefinition definition, CampaignProfile profile, float width)
        {
            return Writing.WidthOf(definition.DisplayName, Detail) <= width && Writing.WidthOf(Contents(definition, profile), Detail) <= width
                && (!HasPrice(definition) || WidthOf(Prices(HideoutBuildPolicy.Materials(definition), profile), definition.Credits > 0 ? definition.Credits + " CR" : null, Detail, 9f) <= width);
        }

        private static string LockOf(FurnitureDefinition definition, CampaignProfile profile)
        {
            if (HideoutBuildPolicy.IsTrophy(definition))
                return HideoutTrophyPolicy.KillsFor(profile, definition) == 0 ? "KILL " + HideoutTrophyPolicy.BossName(PluginServices.Catalog, definition).ToUpperInvariant() : string.Empty;
            return (profile.Upgrades?.WorkbenchLevel ?? 1) < definition.WorkbenchLevel ? "WORKBENCH " + definition.WorkbenchLevel : string.Empty;
        }

        private void DrawPiece(FurnitureDefinition definition, CampaignProfile profile, float x, float width, float artX, float artWidth, float countX)
        {
            var refusal = PluginServices.Building.FindBuildRefusal(profile, definition.TypeId);
            var locked = LockOf(definition, profile);
            var count = PluginServices.Building.CountOf(profile, definition.TypeId);
            var contents = locked.Length > 0 ? new List<string>() : Paper.Wrap(Contents(definition, profile), Detail, width);
            var more = contents.Count > 1 ? RowPitch : 0f;
            var height = 66f - (more > 0f ? 18f : 0f) - _lift;
            var middle = 875f + height / 2f;

            var art = SovietUiStyle.NewRect("Art", _body);
            SovietUiStyle.TopLeft(art, artX - artWidth / 2f, middle - height / 2f, artWidth, height);
            var drawn = BuilderArt.AddFurniture(art, definition, Color.white);
            if (_builder.Placing == definition.TypeId)
                Ring(artX, middle, Mathf.Max(116f, drawn.x + 24f), height + 9f);
            Paper.Write(_body, countX, 897f, count + "/" + definition.MaxCount, Detail, count >= definition.MaxCount ? Paper.Red : Paper.Grey, Side.Center);
            var corner = HideoutBuildPolicy.IsBarricade(definition) ? HideoutBuildPolicy.MaxHealth(definition, profile) + " HP" : HideoutBuildPolicy.IsDevice(definition) ? "+" + definition.FuelPercent + "% FUEL" : string.Empty;
            if (corner.Length > 0)
                Paper.Write(_body, x - 102f, 897f, corner, Detail, Paper.Grey, Side.Center);
            Put(_body, x, 974f - more - _lift, definition.DisplayName, Name, Paper.Ink, Side.Center, width);
            if (locked.Length > 0)
                Put(_body, x, 1005f - _lift, locked, Number, Paper.Red, Side.Center, width, 1.25f);
            for (var i = 0; i < Mathf.Min(2, contents.Count); i++)
                Paper.Write(_body, x, 999f - more + RowPitch * i - _lift, contents[i], Detail, Paper.Grey, Side.Center);
            if (locked.Length == 0 && HasPrice(definition))
                Costs(_body, x, 1027f - _lift, Prices(HideoutBuildPolicy.Materials(definition), profile), definition.Credits, profile.Credits >= definition.Credits, width);
            Choice(definition.TypeId, x, width + 14f, refusal.Length == 0, () => _builder.PickFurniture(definition.TypeId));
        }

        private static string Contents(FurnitureDefinition definition, CampaignProfile profile)
        {
            if (HideoutBuildPolicy.IsBarricade(definition))
                return HideoutBuildPolicy.IsPost(definition) ? "COVER " + definition.Cover + "%  AIM +" + definition.Aim + "%" : definition.Thorns > 0 ? definition.Thorns + " DMG" : string.Empty;
            if (HideoutBuildPolicy.IsDevice(definition))
                return DeviceText(definition);
            if (FarmPolicy.IsFarm(definition))
                return "GROWS MUSHROOMS";
            if (HideoutBuildPolicy.IsTraining(definition))
                return "TRAINS " + PluginServices.Catalog.Team.MenPerDummy;
            if (HideoutBuildPolicy.IsBed(definition))
                return definition.Personal ? string.Empty : definition.Rest > 0 ? "SLEEPS 1, HEALS FASTER" : "SLEEPS 1";
            if (HideoutBuildPolicy.IsLamp(definition))
                return definition.NeedsWall ? "NEEDS WALL, GENERATOR" : definition.Outdoors ? "OUTDOORS, NEEDS GENERATOR" : "NEEDS GENERATOR";
            if (HideoutBuildPolicy.IsUpgrade(definition))
                return "NOT PLACED";
            if (HideoutRoomPolicy.IsStove(PluginServices.Catalog.Furniture, definition))
                return "COOKS IN KITCHEN";
            if (definition.Comfort > 0)
                return "+" + HideoutBuildPolicy.ComfortOfNext(PluginServices.Catalog.Furniture, profile, definition) + " COMFORT";
            if (!HideoutBuildPolicy.StoresItems(definition))
                return string.Empty;
            return HideoutBuildPolicy.IsKind(definition, FurnitureDefinition.KindWeapons) ? definition.Slots + " WEAPONS, +" + definition.Mends + "% REPAIR, AIM +" + definition.Aim + "%" : definition.Slots + " SLOTS";
        }

        private static string DeviceText(FurnitureDefinition definition)
        {
            return HideoutBuildPolicy.IsDevice(definition, FurnitureDefinition.DeviceAlarm) ? "SIEGE +" + definition.Seconds + " S"
                : HideoutBuildPolicy.IsDevice(definition, FurnitureDefinition.DeviceCamera) ? "MARKS ENEMIES"
                : HideoutBuildPolicy.IsDevice(definition, FurnitureDefinition.DeviceWinder) ? "RESETS TRAPS " + definition.Seconds + " S" : "WIRE +" + definition.Shock + " DMG";
        }

        private static IEnumerable<string> ComfortText(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var level = HideoutBuildPolicy.ComfortLevelOf(config, profile);
            yield return "COMFORT " + HideoutBuildPolicy.Comfort(config, profile) + (level < config.ComfortLevels.Count ? "/" + config.ComfortLevels[level].Points : string.Empty);
            if (level > 0)
                yield return "TEAM " + Effects(HideoutBuildPolicy.ComfortNow(config, profile));
            if (level < config.ComfortLevels.Count)
                yield return "NEXT " + Effects(config.ComfortLevels[level]);
        }

        private static string Effects(ComfortLevel level)
        {
            return "+" + Mathf.RoundToInt((level.Health - 1f) * 100f) + "% HP" + (level.Rest > 0 ? ", HEAL +" + level.Rest : string.Empty) + (level.Finds > 0 ? ", FINDS +" + level.Finds : string.Empty);
        }

        // ---- defense ---------------------------------------------------------------------

        private void DrawDefense(CampaignProfile profile, FurnitureCatalogConfig config, HideoutOpeningReport audit)
        {
            var pieces = config.Pieces.Where(p => !p.Personal && (HideoutBuildPolicy.IsBarricade(p) || HideoutBuildPolicy.IsDevice(p))).Cast<object>()
                .Concat(HideoutFortificationCatalog.SupportedTrapTypes).ToList();
            DrawPages(pieces, 3, 920f, 320f, (piece, x) =>
            {
                if (piece is FurnitureDefinition definition)
                    DrawPiece(definition, profile, x, 300f, x, 96f, x + 85f);
                else
                    DrawTrap((string)piece, profile, x);
            });

            const float left = 215f;
            const float right = 760f;
            var repairs = PluginServices.Building.QuoteRepair(profile, null);
            if (repairs.Count > 0)
                DrawWork("Repair", 909f, "REPAIR ALL", Prices(repairs, profile), CanRepair(profile), left, right, _builder.RepairAll);
            var works = PluginServices.Defense.PlanAll(profile, out var needed);
            if (needed > 0)
            {
                var y = 961f - _lift / 2f;
                var label = "SEAL HOUSE " + (works.Count < needed ? works.Count + "/" : string.Empty) + needed;
                if (works.Count > 0)
                    DrawWork("Seal", y, label, Prices(HideoutDefenseService.Total(works), profile), true, left, right, _builder.SealAll);
                else
                    Paper.Write(_body, left + Verb(_body, "Seal", left, y, label, Name, Paper.Red, false, Side.Left, 260f, null) + 24f, y, "MISSING MATERIALS", Detail, Paper.Red, Side.Left);
            }
            var wrong = InvalidText(audit);
            if (IsInvalid)
            {
                var y = 1013f - _lift;
                var next = left + Verb(_body, "AutoOpen", left, y, "AUTO-OPEN", Name, Paper.Red, true, Side.Left, 260f, _builder.AutoFixOpenings) + 40f;
                if (Writing.WidthOf(wrong, Detail) <= right - next)
                {
                    Paper.Write(_body, next, y, wrong, Detail, Paper.Red, Side.Left);
                    wrong = string.Empty;
                }
            }
            var openings = _builder.Openings;
            DrawStatus(profile, new[]
            {
                "WAYS IN " + openings.Count, "OPEN " + openings.Count(o => o.IsOpen), "NO COVER " + openings.Count(o => !o.IsCovered), audit != null ? "SIDES " + audit.CompactSidesText() : string.Empty,
                "BARRICADES " + HideoutBuildPolicy.Barricades(config, profile).Count + "/" + config.MaxBarricades, "TRAPS " + (profile.Hideout.PlacedTraps?.Count ?? 0) + "/" + HideoutFortificationCatalog.MaxPlacedTraps,
                "DEVICES " + HideoutBuildPolicy.CountKind(config, profile, HideoutBuildPolicy.IsDevice) + "/" + config.MaxDevices, "SIEGE FUEL +" + HideoutBuildPolicy.DeviceFuelPercent(config, profile) + "%"
            }, wrong);
        }

        /// <summary>Work on the whole house, and what it costs.</summary>
        private void DrawWork(string name, float y, string text, List<Price> prices, bool can, float left, float right, Action action)
        {
            var from = left + Verb(_body, name, left, y, text, Name, Paper.Red, can, Side.Left, 260f, action) + 24f;
            var wide = Mathf.Min(right - from, WidthOf(prices, null, Number, 16f));
            Costs(_body, Mathf.Max(from, 577f - wide / 2f), y, prices, 0, true, right - from, Side.Left);
        }

        private void DrawTrap(string typeId, CampaignProfile profile, float x)
        {
            var refusal = PluginServices.Defense.FindTrapRefusal(profile, typeId);
            var size = 66f - _lift;
            Paper.ItemIn(_body, typeId, x, 875f + size / 2f, size, size);
            if (_builder.TrapType == typeId)
                Ring(x, 875f + size / 2f, 105f, size + 10f);
            Put(_body, x, 974f - _lift, (PluginServices.Catalog.FindItem(typeId)?.DisplayName ?? typeId).ToUpperInvariant(), Name, Paper.Ink, Side.Center, 300f);
            Paper.Write(_body, x, 999f - _lift, "TRAP", Detail, Paper.Grey, Side.Center);
            Put(_body, x, 1027f - _lift, refusal.Length > 0 ? refusal.ToUpperInvariant() : "OWNED " + PluginServices.Defense.CountTraps(profile, typeId), Detail, refusal.Length > 0 ? Paper.Red : Paper.Ink, Side.Center, 300f, 1.125f);
            Choice(typeId, x, 310f, refusal.Length == 0, () => _builder.PickTrap(typeId));
        }

        // ---- team ------------------------------------------------------------------------

        private void DrawTeam(CampaignProfile profile, FurnitureCatalogConfig config)
        {
            var men = TeamPolicy.Members(profile);
            var teamBeds = HideoutBuildPolicy.TeamBeds(config, profile).Count;
            var entries = new List<object>(men.Count + 2) { TeamPolicy.PlayerId, TeamPolicy.TraderId };
            entries.AddRange(men);
            DrawPages(entries, 5, 355f, 302f, (entry, x) =>
            {
                if (entry is Person man)
                    DrawMan(man, profile, config, x);
                else if (Equals(entry, TeamPolicy.TraderId))
                    DrawTrader(profile, x);
                else
                    DrawPlayer(profile, config, x);
            });
            DrawStatus(profile, new[] { "TEAM BEDS " + Mathf.Min(men.Count, teamBeds) + "/" + teamBeds, "POSTS " + men.Count(m => TeamPolicy.StationOf(config, profile, m) != null) + "/" + men.Count });
        }

        private void DrawHead(string id, string name, string rank, Color rankInk, bool can, float x)
        {
            const float room = 280f;
            var written = Put(_body, x, 898f, name, Paper.Body, Paper.Ink, Side.Center, room);
            if (_builder.ManId == id)
                Ring(x, 888f, written.Width + 38f, 34f);
            Put(_body, x, 929f - _lift / 2f, rank, Detail, rankInk, Side.Center, room);
            Choice("Man" + id, x, 294f, can, () => _builder.PickMan(id));
        }

        private void DrawTrader(CampaignProfile profile, float x)
        {
            var hasCustom = profile.Hideout?.MerchantSpot != null;
            DrawHead(TeamPolicy.TraderId, "TRADER", PluginServices.Hideout is HideoutController hideout ? hideout.ActiveMerchantName : "MERCHANT", Paper.Grey, true, x);
            Paper.Write(_body, x, 982f - _lift, hasCustom ? "CUSTOM SPOT" : "DEFAULT SPOT", Detail, Paper.Ink, Side.Center);
            if (hasCustom)
                Verb(_body, "Reset", x, 1027f - _lift, "RESET", Detail, Paper.Red, true, Side.Center, 200f, () => _builder.ClearMerchantSpot(), 5f);
        }

        private void DrawPlayer(CampaignProfile profile, FurnitureCatalogConfig config, float x)
        {
            DrawHead(TeamPolicy.PlayerId, "YOU", "PLAYER", Paper.Grey, true, x);
            Paper.Write(_body, x, 982f - _lift, "STAMINA +" + HideoutRoomPolicy.StaminaOf(config, profile), Detail, Paper.Ink, Side.Center);
            var ownBed = HideoutBuildPolicy.PlayerBed(config, profile);
            Put(_body, x, 1005f - _lift, ownBed == null ? "NO BED" : HideoutBuildPolicy.LabelOf(config, profile, ownBed), Detail, ownBed == null ? Paper.Red : Paper.Grey, Side.Center, 280f);
        }

        private void DrawMan(Person man, CampaignProfile profile, FurnitureCatalogConfig config, float x)
        {
            var away = TripPolicy.IsAway(man);
            DrawHead(man.Id, man.Name, away ? "AWAY" : man.WoundedFor > 0 ? "WOUNDED" : TeamPolicy.Rank(PluginServices.Catalog.Team, man).Label, away || man.WoundedFor > 0 ? Paper.Red : Paper.Grey, !away, x);
            var gear = new[] { TeamPolicy.GunOf(PluginServices.Catalog.Team, man) != null ? man.Weapon : null, TeamPolicy.MeleeItemOf(PluginServices.Catalog.Team, man) }.Where(i => i != null).ToList();
            var row = 946f - _lift * 0.8f;
            for (var i = 0; i < gear.Count; i++)
                Paper.ItemIn(_body, gear[i].TypeId, x + (i - (gear.Count - 1) / 2f) * 84f, row, 76f, 31f - _lift / 3f);
            if (gear.Count == 0)
                Paper.Write(_body, x, row + 11f, "UNARMED", Detail, Paper.Red, Side.Center);
            var station = TeamPolicy.StationOf(config, profile, man);
            var gun = TeamPolicy.PostAt(config, profile, station?.X ?? float.NaN, station?.Z ?? float.NaN) != null;
            Paper.Write(_body, x, 982f - _lift, station == null ? man.Station != null ? "POST GONE" : "NO POST" : gun ? "POST: SANDBAGS" : "POST: HOUSE", Detail,
                station == null && man.Station != null ? Paper.Red : Paper.Ink, Side.Center);
            TeamPolicy.AssignBeds(config, profile).TryGetValue(man.Id, out var bed);
            Put(_body, x, 1005f - _lift, bed == null ? "NO BED" : HideoutBuildPolicy.LabelOf(config, profile, bed) + (bed.FurnitureId == man.BedId ? " (OWN)" : string.Empty), Detail, bed == null ? Paper.Red : Paper.Grey, Side.Center, 280f);
            if (man.Station != null && !away)
                Verb(_body, "Clear" + man.Id, x, 1027f - _lift, "CLEAR POST", Detail, Paper.Red, true, Side.Center, 200f, () => _builder.ClearStation(man.Id), 5f);
        }

        // ---- supplies --------------------------------------------------------------------

        private void DrawSupplies(CampaignProfile profile, FurnitureCatalogConfig config)
        {
            SovietUiStyle.Clear(_supplies);
            var rules = config.Structure;
            var materials = new[] { rules.Floor, rules.Wall, rules.Door, rules.Window }.Concat(rules.FloorStyles.Select(s => s.Price))
                .Where(p => p?.Materials != null).SelectMany(p => p.Materials).Select(m => m.TypeId)
                .Concat(config.Pieces.SelectMany(HideoutBuildPolicy.Materials).Select(m => m.Key)).Distinct().Take(9).ToList();
            for (var i = 0; i < materials.Count; i++)
            {
                var x = 490f + 92f * i;
                Paper.ItemIn(_supplies, materials[i], x, 35f, 41f, 41f);
                Put(_supplies, x + 28f, 48f, PluginServices.Building.CountMaterial(profile, materials[i]).ToString(), Paper.Body, Paper.Ink, Side.Left, 40f, 1.25f);
            }
            Put(_supplies, 1374f, 48f, profile.Credits + " CR", Paper.Body, Paper.Ink, Side.Center, 154f, 1.25f);
        }

        // ---- at the pointer --------------------------------------------------------------

        /// <summary>Returns where the slip at the pointer lies.</summary>
        private Rect TickTag()
        {
            var visible = !string.IsNullOrEmpty(_builder.Label) && !BuilderInput.OverUi;
            if (_tag.gameObject.activeSelf != visible)
                _tag.gameObject.SetActive(visible);
            if (!visible)
                return new Rect();
            if (!ReferenceEquals(_shownChange, _builder.Change) || _shownProblem != _builder.Problem || _shownLabel != _builder.Label || _shownNote != _builder.Note)
                DrawTag();
            Vector2 screen = UiInput.ControllerMode ? new Vector2(Screen.width / 2f, Screen.height / 2f) : (Vector2)BuilderInput.Pointer;
            var pointer = BuilderTags.ToPage(_canvas, screen);
            var half = BuilderTags.HalfWidth(_canvas);
            float left = 960f - half + 8f, right = 960f + half - 8f;
            float x = pointer.x + 28f, y = pointer.y + 22f;
            if (x + _tagSize.x > right)
                x = pointer.x - 28f - _tagSize.x;
            if (y + _tagSize.y > BuilderTags.Bottom)
                y = pointer.y - 22f - _tagSize.y;
            x = Mathf.Round(Mathf.Clamp(x, left, Mathf.Max(left, right - _tagSize.x)));
            y = Mathf.Round(Mathf.Clamp(y, BuilderTags.Top, Mathf.Max(BuilderTags.Top, BuilderTags.Bottom - _tagSize.y)));
            _tag.anchoredPosition = new Vector2(x, -y);
            return new Rect(x, y, _tagSize.x, _tagSize.y);
        }

        private void DrawTag()
        {
            _shownChange = _builder.Change;
            _shownProblem = _builder.Problem;
            _shownLabel = _builder.Label;
            _shownNote = _builder.Note;
            SovietUiStyle.Clear(_tag);
            var profile = PluginServices.Coordinator?.CurrentProfile;
            var prices = new List<Price>();
            if (_shownChange != null && profile != null)
            {
                foreach (var m in _shownChange.Cost)
                {
                    var owned = PluginServices.Building.CountMaterial(profile, m.Key);
                    prices.Add(new Price { TypeId = m.Key, Amount = owned + "/" + m.Value, Enough = owned >= m.Value });
                }
                foreach (var m in _shownChange.Refund)
                    prices.Add(new Price { TypeId = m.Key, Amount = "+" + m.Value, Enough = true });
            }
            var problem = _shownProblem == "NOTHING TO CHANGE" ? string.Empty : _shownProblem ?? string.Empty;
            var info = problem.Length > 0 ? problem : _shownChange != null && _shownChange.DoorIncluded ? "DOOR INCLUDED" : _shownNote ?? string.Empty;
            const float widest = 480f;
            const int perRow = 4;
            var name = Paper.Wrap(string.Join("  ", _shownLabel.Split(new[] { "   " }, StringSplitOptions.RemoveEmptyEntries)), BuilderTags.NameSize, widest);
            var lines = Paper.Wrap(info, BuilderTags.StateSize, widest);
            var rows = Enumerable.Range(0, (prices.Count + perRow - 1) / perRow).Select(r => prices.Skip(r * perRow).Take(perRow).ToList()).ToList();
            var width = 28f + new[] { 60f }.Concat(name.Select(l => Writing.WidthOf(l, BuilderTags.NameSize))).Concat(lines.Select(l => Writing.WidthOf(l, BuilderTags.StateSize)))
                .Concat(rows.Select(r => WidthOf(r, null, Number, 16f))).Max();
            var height = BuilderTags.NameRow + 29f * (name.Count - 1) + 32f * rows.Count + BuilderTags.StateRow * lines.Count;
            BuilderTags.Slip(_tag, width, height);
            _tagSize = new Vector2(width, height);
            var y = 28f;
            for (var i = 0; i < name.Count; i++, y += 29f)
                Paper.Write(_tag, width / 2f, y, name[i], BuilderTags.NameSize, Paper.Ink, Side.Center);
            y -= 29f;
            foreach (var row in rows)
                Costs(_tag, width / 2f, y += 32f, row, 0, true, width);
            foreach (var line in lines)
                Paper.Write(_tag, width / 2f, y += BuilderTags.StateRow, line, BuilderTags.StateSize, problem.Length > 0 ? Paper.Red : Paper.Grey, Side.Center);
        }
    }

    /// <summary>Everything the builder reads from mouse and keyboard.</summary>
    internal static class BuilderInput
    {
        /// <summary>The pointer is on the interface, so clicks and the wheel belong to that.</summary>
        internal static bool OverUi
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                var events = UnityEngine.EventSystems.EventSystem.current;
                return !UiInput.ControllerMode && events != null && events.IsPointerOverGameObject();
            }
        }

        /// <summary>In pixels, from the lower left corner.</summary>
        internal static Vector3 Pointer
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get { return Input.mousePosition; }
        }

        internal static float Wheel
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get { return Input.mouseScrollDelta.y; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool GetMouseButton(int button)
        {
            return Input.GetMouseButton(button);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool GetMouseButtonDown(int button)
        {
            return Input.GetMouseButtonDown(button);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool GetKey(KeyCode key)
        {
            return Input.GetKey(key);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool GetKeyDown(KeyCode key)
        {
            return Input.GetKeyDown(key);
        }
    }
}
