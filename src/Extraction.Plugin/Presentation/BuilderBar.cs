using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The interface of the builder: tools and furniture along the bottom, supplies on top, and the price at the pointer.</summary>
    internal sealed class BuilderBar
    {
        private enum Tab
        {
            Structure,
            Storage,
            Living,
            Defense,
            Trophies
        }

        private const float Width = 1560f;
        private const float Height = 208f;
        private const float CardHeight = 150f;

        private readonly HideoutBuilder _builder;
        private readonly GameObject _root;
        private readonly RectTransform _canvas;
        private readonly RectTransform _cards;
        private readonly RectTransform _supplies;
        private readonly Text _hint;
        private readonly Text _count;
        private readonly UButton _undo;
        private readonly UButton _repair;
        private readonly RectTransform _tag;
        private readonly Text _tagLabel;
        private readonly Text _tagProblem;
        private readonly RectTransform _tagCosts;
        private readonly Dictionary<Tab, UButton> _tabs = new Dictionary<Tab, UButton>();
        private readonly List<Action> _choices = new List<Action>();
        private Tab _tab;
        private int _shownRevision = -1;
        private HideoutPlanChange _shownChange;
        private string _shownProblem;
        private string _shownLabel;
        private int _padIndex = -1;
        private Vector2 _padHeld;

        internal BuilderBar(Transform canvas, HideoutBuilder builder, Action onExit)
        {
            _builder = builder;
            _canvas = (RectTransform)canvas;
            var root = SovietUiStyle.NewRect("Builder", canvas);
            SovietUiStyle.Stretch(root, 0f, 0f, 0f, 0f);
            _root = root.gameObject;

            var bar = SovietUiStyle.CreatePanel("Bar", root, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.93f), true);
            SovietUiStyle.Anchor(bar.rectTransform, new Vector2(0.5f, 0f), new Vector2(0f, 14f), new Vector2(Width, Height));
            SovietUiStyle.CreateFrame("Rule", bar.transform, SovietUiStyle.BorderMid);
            var x = 0f;
            foreach (Tab tab in Enum.GetValues(typeof(Tab)))
            {
                var chosen = tab;
                var button = SovietUiStyle.CreateButton("Tab" + tab, bar.transform, tab.ToString().ToUpperInvariant(), 15, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => Open(chosen));
                SovietUiStyle.TopLeft((RectTransform)button.transform, x, -44f, 146f, 42f);
                _tabs[tab] = button;
                x += 150f;
            }
            _count = SovietUiStyle.CreateHeading("Count", bar.transform, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.AddOutline(_count);
            SovietUiStyle.TopLeft(_count.rectTransform, x + 12f, -44f, 340f, 42f);
            var exit = SovietUiStyle.CreateButton("Exit", bar.transform, "EXIT  [B]", 15, SovietUiStyle.Blood, SovietUiStyle.Bone, onExit);
            SovietUiStyle.TopLeft((RectTransform)exit.transform, Width - 150f, -44f, 150f, 42f);
            _undo = SovietUiStyle.CreateButton("Undo", bar.transform, "UNDO", 15, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => _builder.Undo());
            SovietUiStyle.TopLeft((RectTransform)_undo.transform, Width - 304f, -44f, 150f, 42f);
            _repair = SovietUiStyle.CreateButton("Repair", bar.transform, "REPAIR ALL", 13, SovietUiStyle.Moss, SovietUiStyle.Bone, () => _builder.RepairAll());
            SovietUiStyle.TopLeft((RectTransform)_repair.transform, Width - 564f, -44f, 256f, 42f);
            _cards = SovietUiStyle.NewRect("Cards", bar.transform);
            SovietUiStyle.TopLeft(_cards, 14f, 14f, Width - 28f, CardHeight);
            _hint = SovietUiStyle.CreateText("Hint", bar.transform, string.Empty, 14, SovietUiStyle.Ash, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.TopLeft(_hint.rectTransform, 14f, CardHeight + 20f, Width - 28f, 28f);

            var top = SovietUiStyle.CreatePanel("Supplies", root, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.88f), true);
            SovietUiStyle.Anchor(top.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -14f), new Vector2(900f, 52f));
            SovietUiStyle.CreateFrame("Rule", top.transform, SovietUiStyle.BorderMid);
            _supplies = SovietUiStyle.NewRect("Rows", top.transform);
            SovietUiStyle.Stretch(_supplies, 0f, 0f, 0f, 0f);

            var tag = SovietUiStyle.CreatePanel("Tag", root, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.9f), false);
            _tag = tag.rectTransform;
            _tag.anchorMin = _tag.anchorMax = Vector2.zero;
            _tag.pivot = new Vector2(0f, 1f);
            SovietUiStyle.CreateFrame("Rule", _tag, SovietUiStyle.BorderMid);
            _tagLabel = SovietUiStyle.CreateText("Label", _tag, string.Empty, 15, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.TopLeft(_tagLabel.rectTransform, 10f, 4f, 280f, 24f);
            _tagCosts = SovietUiStyle.NewRect("Costs", _tag);
            SovietUiStyle.TopLeft(_tagCosts, 10f, 30f, 280f, 34f);
            _tagProblem = SovietUiStyle.CreateText("Problem", _tag, string.Empty, 13, SovietUiStyle.BloodBright, TextAnchor.MiddleLeft, FontStyle.Bold);
            _root.SetActive(false);
        }

        internal void Show(bool visible)
        {
            if (_root.activeSelf == visible)
                return;
            _root.SetActive(visible);
            if (!visible)
                return;
            _shownRevision = -1;
            _tab = Tab.Structure;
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
            if (_shownRevision != _builder.Revision)
            {
                _shownRevision = _builder.Revision;
                Redraw();
            }
            if (_hint.text != _builder.Hint)
                _hint.text = _builder.Hint;
            TickTag();
        }

        private void Open(Tab tab)
        {
            _tab = tab;
            _padIndex = -1;
            _shownRevision = -1;
        }

        /// <summary>The D-pad goes through the cards, and up and down through the tabs.</summary>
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
            if (Mathf.Abs(held.y) > 0.5f)
                Open((Tab)(((int)_tab + (held.y < 0f ? 1 : 4)) % 5));
            else if (Mathf.Abs(held.x) > 0.5f && _choices.Count > 0)
            {
                _padIndex = ((_padIndex < 0 && held.x < 0f ? 0 : _padIndex) + (held.x > 0f ? 1 : -1) + _choices.Count) % _choices.Count;
                _choices[_padIndex]();
            }
        }

        // ---- cards -----------------------------------------------------------------------

        private void Redraw()
        {
            SovietUiStyle.Clear(_cards);
            _choices.Clear();
            var profile = PluginServices.Coordinator?.CurrentProfile;
            var config = PluginServices.Catalog?.Furniture;
            if (profile == null || config == null)
                return;
            foreach (var tab in _tabs)
                SovietUiStyle.SetButtonChosen(tab.Value, tab.Key == _tab);
            var undo = PluginServices.Structure.CountUndo(profile);
            _undo.interactable = undo > 0;
            SovietUiStyle.SetButtonLabel(_undo, undo > 0 ? "UNDO (" + undo + ")" : "UNDO");
            var repairs = PluginServices.Building.QuoteRepair(profile, null);
            _repair.gameObject.SetActive(repairs.Count > 0);
            _repair.interactable = repairs.Count > 0 && PluginServices.Building.FindRepairRefusal(profile, null).Length == 0;
            SovietUiStyle.SetButtonLabel(_repair, "REPAIR ALL: " + HideoutBuilder.Amounts(repairs));

            DrawSupplies(profile, config);
            if (_tab == Tab.Structure)
            {
                _count.text = "FLOOR " + PluginServices.StructureView.Grid.FloorCount + "/" + config.Structure.MaxFloor;
                DrawStructure(profile, config.Structure);
                return;
            }
            var pieces = config.Pieces.Where(p => !p.Personal && (_tab == Tab.Trophies ? HideoutBuildPolicy.IsTrophy(p)
                : _tab == Tab.Defense ? HideoutBuildPolicy.IsBarricade(p) : _tab == Tab.Storage ? HideoutBuildPolicy.StoresItems(p)
                : HideoutBuildPolicy.IsBed(p) || HideoutBuildPolicy.IsLamp(p))).ToList();
            _count.text = _tab == Tab.Storage ? "STORAGE " + HideoutBuildPolicy.CountLimited(config, profile) + "/" + config.MaxPieces
                : _tab == Tab.Living ? "BEDS " + HideoutBuildPolicy.TeamBeds(config, profile).Count + "/" + config.MaxBeds
                    + "   LAMPS " + HideoutBuildPolicy.CountKind(config, profile, HideoutBuildPolicy.IsLamp) + "/" + config.MaxLamps
                : _tab == Tab.Defense ? "BARRICADES " + HideoutBuildPolicy.Barricades(config, profile).Count + "/" + config.MaxBarricades : string.Empty;
            const float gap = 8f;
            var width = Mathf.Min(176f, (Width - 28f - gap * (pieces.Count - 1)) / Mathf.Max(1, pieces.Count));
            for (var i = 0; i < pieces.Count; i++)
                DrawPiece(pieces[i], profile, i * (width + gap), width);
        }

        private RectTransform Card(float x, float width, bool chosen, bool enabled, Action choose)
        {
            var button = SovietUiStyle.CreateButton("Card", _cards, string.Empty, 13, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, choose);
            SovietUiStyle.SetButtonChosen(button, chosen);
            button.interactable = enabled;
            if (enabled)
                _choices.Add(choose);
            return SovietUiStyle.TopLeft((RectTransform)button.transform, x, 0f, width, CardHeight);
        }

        private static Text Line(Transform parent, string content, int size, Color color, float x, float y, float width, float height, TextAnchor anchor = TextAnchor.MiddleCenter)
        {
            var text = SovietUiStyle.CreateText("Text", parent, content, size, color, anchor, FontStyle.Bold);
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
            return text;
        }

        private void DrawStructure(CampaignProfile profile, StructureConfig rules)
        {
            const float wide = 100f;
            const float gap = 6f;
            var x = 0f;
            DrawTool(BuilderTool.Select, "SELECT", null, x, wide, new[] { -0.45f, 0.7f, -0.45f, -0.5f, 0.13f }, new[] { -0.45f, 0.7f, 0.45f, -0.1f, 0.13f },
                new[] { -0.45f, -0.5f, -0.1f, -0.2f, 0.13f }, new[] { 0.45f, -0.1f, -0.02f, -0.16f, 0.13f }, new[] { -0.08f, -0.18f, 0.2f, -0.75f, 0.17f });
            x += wide + gap;
            DrawTool(BuilderTool.Room, "ROOM", rules.Wall, x, wide, new[] { -0.75f, 0.6f, 0.75f, 0.6f, 0.2f }, new[] { -0.75f, -0.6f, 0.75f, -0.6f, 0.2f },
                new[] { -0.66f, -0.6f, -0.66f, 0.6f, 0.2f }, new[] { 0.66f, -0.6f, 0.66f, 0.6f, 0.2f });
            x += wide + gap;
            DrawTool(BuilderTool.Wall, "WALL", rules.Wall, x, wide, new[] { -0.8f, 0f, 0.8f, 0f, 0.3f });
            x += wide + gap;
            DrawTool(BuilderTool.SmallDoor, "SMALL DOOR", rules.DoorSmall, x, wide, new[] { -0.9f, -0.3f, -0.35f, -0.3f, 0.24f }, new[] { 0.35f, -0.3f, 0.9f, -0.3f, 0.24f }, new[] { -0.3f, -0.3f, 0.12f, 0.35f, 0.09f });
            x += wide + gap;
            DrawTool(BuilderTool.Door, "DOOR", rules.Door, x, wide, new[] { -0.95f, -0.3f, -0.55f, -0.3f, 0.24f }, new[] { 0.55f, -0.3f, 0.95f, -0.3f, 0.24f }, new[] { -0.5f, -0.3f, 0.2f, 0.62f, 0.13f });
            x += wide + gap;
            DrawTool(BuilderTool.Window, "WINDOW", rules.Window, x, wide, new[] { -0.95f, 0f, -0.5f, 0f, 0.28f }, new[] { 0.5f, 0f, 0.95f, 0f, 0.28f }, new[] { -0.5f, 0.09f, 0.5f, 0.09f, 0.06f },
                new[] { -0.5f, -0.09f, 0.5f, -0.09f, 0.06f }, new[] { 0f, -0.1f, 0f, 0.1f, 0.06f });
            x += wide + gap;
            DrawTool(BuilderTool.Demolish, "DEMOLISH", null, x, wide, new[] { -0.55f, -0.55f, 0.55f, 0.55f, 0.2f }, new[] { -0.55f, 0.55f, 0.55f, -0.55f, 0.2f });
            x += wide + 22f;
            SovietUiStyle.CreateDivider(_cards, x - 12f, 6f, 1f, CardHeight - 12f, SovietUiStyle.BorderMid);

            var styles = rules.FloorStyles;
            var width = Mathf.Min(120f, (Width - 28f - x - gap * (styles.Count - 1)) / Mathf.Max(1, styles.Count));
            for (var i = 0; i < styles.Count; i++)
            {
                var style = i;
                var active = _builder.FloorStyle == i;
                var refusal = HideoutStructurePolicy.FindStyleRefusal(PluginServices.Catalog.Furniture, profile, i);
                var card = Card(x + i * (width + gap), width, active && _builder.Tool == BuilderTool.Floor, refusal.Length == 0, () => _builder.PickFloor(style));
                var art = SovietUiStyle.CreatePanel("Frame", card, SovietUiStyle.SurfaceDeep, false);
                SovietUiStyle.TopLeft(art.rectTransform, 9f, 9f, width - 18f, 76f);
                BuilderArt.AddFloor(art.transform, styles[i]);
                SovietUiStyle.CreateFrame("Rule", art.transform, active ? SovietUiStyle.Ember : SovietUiStyle.BorderDim);
                Line(card, styles[i].DisplayName, 12, SovietUiStyle.Bone, 5f, 88f, width - 10f, 22f);
                if (refusal.Length > 0)
                    Line(card, refusal, 12, SovietUiStyle.BloodBright, 4f, 110f, width - 8f, 28f);
                else
                    DrawPrice(card, Sum(rules.Floor, styles[i].Price), profile, width, 112f);
            }
        }

        private static List<KeyValuePair<string, float>> Sum(params StructurePrice[] prices)
        {
            return prices.Where(p => p?.Materials != null).SelectMany(p => p.Materials.Select(m => new KeyValuePair<string, float>(m.TypeId, (float)m.Amount / Mathf.Max(1, p.Per))))
                .GroupBy(m => m.Key).Select(g => new KeyValuePair<string, float>(g.Key, g.Sum(m => m.Value))).ToList();
        }

        private void DrawTool(BuilderTool tool, string label, StructurePrice price, float x, float width, params float[][] lines)
        {
            var chosen = _builder.Tool == tool;
            var card = Card(x, width, chosen, true, () => _builder.Pick(tool));
            var glyph = SovietUiStyle.NewRect("Glyph", card).gameObject.AddComponent<LineGlyph>();
            SovietUiStyle.TopLeft(glyph.rectTransform, width / 2f - 34f, 14f, 68f, 68f);
            glyph.raycastTarget = false;
            glyph.color = chosen ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            glyph.Set(lines);
            Line(card, label, 13, SovietUiStyle.Bone, 4f, 88f, width - 8f, 22f);
            if (price != null)
                DrawPrice(card, Sum(price), PluginServices.Coordinator.CurrentProfile, width, 112f);
        }

        /// <summary>Icons with amounts, for one tile or one piece.</summary>
        private static void DrawPrice(Transform card, List<KeyValuePair<string, float>> materials, CampaignProfile profile, float width, float y)
        {
            if (materials.Count == 0)
                return;
            var step = Mathf.Min(54f, (width - 8f) / materials.Count);
            var x = (width - step * materials.Count) / 2f;
            foreach (var m in materials)
            {
                var enough = PluginServices.Building.CountMaterial(profile, m.Key) >= m.Value;
                AddIcon(card, m.Key, x, y, 26f);
                Line(card, m.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), 12, enough ? SovietUiStyle.Bone : SovietUiStyle.BloodBright, x + 26f, y, step - 27f, 26f, TextAnchor.MiddleLeft);
                x += step;
            }
        }

        private static void AddIcon(Transform parent, string typeId, float x, float y, float size)
        {
            var sprite = DarkwoodAssetBridge.GetItemIcon(typeId);
            if (sprite == null)
                return;
            var icon = SovietUiStyle.CreatePanel("Icon", parent, Color.white, false);
            icon.sprite = sprite;
            icon.preserveAspect = true;
            SovietUiStyle.TopLeft(icon.rectTransform, x, y, size, size);
        }

        private void DrawPiece(FurnitureDefinition definition, CampaignProfile profile, float x, float width)
        {
            var refusal = PluginServices.Building.FindBuildRefusal(profile, definition.TypeId);
            var trophy = HideoutBuildPolicy.IsTrophy(definition);
            var locked = trophy ? HideoutTrophyPolicy.KillsFor(profile, definition) == 0 : (profile.Upgrades?.WorkbenchLevel ?? 1) < definition.WorkbenchLevel;
            var count = PluginServices.Building.CountOf(profile, definition.TypeId);
            var card = Card(x, width, _builder.Placing == definition.TypeId, refusal.Length == 0, () => _builder.PickFurniture(definition.TypeId));
            var art = SovietUiStyle.NewRect("Art", card);
            SovietUiStyle.TopLeft(art, 10f, 8f, width - 20f, 66f);
            BuilderArt.AddFurniture(art, definition, locked ? new Color(0.22f, 0.22f, 0.22f, 1f) : refusal.Length > 0 ? new Color(0.62f, 0.62f, 0.62f, 1f) : Color.white);
            Line(card, definition.DisplayName, 12, SovietUiStyle.Bone, 4f, 76f, width - 8f, 20f);
            Line(card, count + "/" + definition.MaxCount, 11, count >= definition.MaxCount ? SovietUiStyle.BloodBright : SovietUiStyle.Ash, width - 40f, 4f, 34f, 18f, TextAnchor.MiddleRight);
            if (locked)
            {
                Line(card, trophy ? "KILL " + HideoutTrophyPolicy.BossName(PluginServices.Catalog, definition).ToUpperInvariant() : "WORKBENCH " + definition.WorkbenchLevel, 12,
                    SovietUiStyle.BloodBright, 4f, 104f, width - 8f, 34f);
                return;
            }
            Line(card, Contents(definition, profile), 11, SovietUiStyle.MossBright, 4f, 94f, width - 8f, 18f);
            if (trophy)
                return;
            DrawPrice(card, HideoutBuildPolicy.Materials(definition).Select(m => new KeyValuePair<string, float>(m.Key, m.Value)).ToList(), profile, width, 109f);
            Line(card, definition.Credits + " CR", 11, profile.Credits >= definition.Credits ? SovietUiStyle.Ember : SovietUiStyle.BloodBright, 4f, 132f, width - 8f, 16f);
        }

        private static string Contents(FurnitureDefinition definition, CampaignProfile profile)
        {
            if (HideoutBuildPolicy.IsBarricade(definition))
                return HideoutBuildPolicy.MaxHealth(definition, profile) + " HP" + (definition.Thorns > 0 ? "  " + definition.Thorns + " DMG" : string.Empty);
            if (HideoutBuildPolicy.IsBed(definition))
                return definition.Personal ? string.Empty : definition.Rest > 0 ? "SLEEPS 1, HEALS FASTER" : "SLEEPS 1";
            if (HideoutBuildPolicy.IsLamp(definition))
                return "NEEDS GENERATOR";
            if (!HideoutBuildPolicy.StoresItems(definition))
                return string.Empty;
            return definition.Slots + (HideoutBuildPolicy.IsKind(definition, FurnitureDefinition.KindWeapons) ? " WEAPONS" : " SLOTS");
        }

        // ---- supplies --------------------------------------------------------------------

        private void DrawSupplies(CampaignProfile profile, FurnitureCatalogConfig config)
        {
            SovietUiStyle.Clear(_supplies);
            var rules = config.Structure;
            var materials = new[] { rules.Floor, rules.Wall, rules.Door, rules.Window }.Concat(rules.FloorStyles.Select(s => s.Price))
                .Where(p => p?.Materials != null).SelectMany(p => p.Materials).Select(m => m.TypeId)
                .Concat(config.Pieces.SelectMany(HideoutBuildPolicy.Materials).Select(m => m.Key)).Distinct().Take(9).ToList();
            const float step = 92f;
            var width = materials.Count * step + 150f;
            ((RectTransform)_supplies.parent).sizeDelta = new Vector2(width, 52f);
            var x = 12f;
            foreach (var material in materials)
            {
                AddIcon(_supplies, material, x, 8f, 36f);
                Line(_supplies, PluginServices.Building.CountMaterial(profile, material).ToString(), 16, SovietUiStyle.Bone, x + 40f, 8f, step - 44f, 36f, TextAnchor.MiddleLeft);
                x += step;
            }
            Line(_supplies, profile.Credits + " CR", 16, SovietUiStyle.Ember, x, 8f, 126f, 36f, TextAnchor.MiddleRight);
        }

        // ---- at the pointer --------------------------------------------------------------

        private void TickTag()
        {
            var visible = _builder.Label.Length > 0 && !BuilderInput.OverUi;
            if (_tag.gameObject.activeSelf != visible)
                _tag.gameObject.SetActive(visible);
            if (!visible)
                return;
            var scale = _canvas.localScale.x > 0f ? _canvas.localScale.x : 1f;
            Vector2 screen = UiInput.ControllerMode ? new Vector2(Screen.width / 2f, Screen.height / 2f) : (Vector2)BuilderInput.Pointer;
            var at = screen / scale + new Vector2(28f, -22f);
            at.x = Mathf.Min(at.x, Screen.width / scale - _tag.sizeDelta.x - 8f);
            at.y = Mathf.Max(at.y, Height + 80f + _tag.sizeDelta.y);
            _tag.anchoredPosition = at;

            if (ReferenceEquals(_shownChange, _builder.Change) && _shownProblem == _builder.Problem && _shownLabel == _builder.Label)
                return;
            _shownChange = _builder.Change;
            _shownProblem = _builder.Problem;
            _shownLabel = _builder.Label;
            SovietUiStyle.Clear(_tagCosts);
            _tagLabel.text = _builder.Label;
            var profile = PluginServices.Coordinator?.CurrentProfile;
            var x = 0f;
            if (_shownChange != null && profile != null)
            {
                foreach (var m in _shownChange.Cost)
                {
                    var owned = PluginServices.Building.CountMaterial(profile, m.Key);
                    AddIcon(_tagCosts, m.Key, x, 2f, 30f);
                    Line(_tagCosts, owned + "/" + m.Value, 13, owned >= m.Value ? SovietUiStyle.Bone : SovietUiStyle.BloodBright, x + 33f, 2f, 60f, 30f, TextAnchor.MiddleLeft);
                    x += 94f;
                }
                foreach (var m in _shownChange.Refund)
                {
                    AddIcon(_tagCosts, m.Key, x, 2f, 30f);
                    Line(_tagCosts, "+" + m.Value, 13, SovietUiStyle.MossBright, x + 33f, 2f, 40f, 30f, TextAnchor.MiddleLeft);
                    x += 74f;
                }
            }
            var y = x > 0f ? 66f : 30f;
            var problem = _shownProblem == "NOTHING TO CHANGE" ? string.Empty : _shownProblem;
            var info = problem.Length > 0 ? problem : _shownChange != null && _shownChange.DoorIncluded ? "DOOR INCLUDED" : string.Empty;
            _tagProblem.text = info;
            _tagProblem.color = problem.Length > 0 ? SovietUiStyle.BloodBright : SovietUiStyle.MossBright;
            var width = Mathf.Max(150f, Mathf.Max(x + 14f, Mathf.Max(_tagLabel.preferredWidth, _tagProblem.preferredWidth) + 24f));
            SovietUiStyle.TopLeft(_tagLabel.rectTransform, 10f, 4f, width - 20f, 24f);
            SovietUiStyle.TopLeft(_tagProblem.rectTransform, 10f, y, width - 20f, 22f);
            _tag.sizeDelta = new Vector2(width, info.Length > 0 ? y + 28f : y + 2f);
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
