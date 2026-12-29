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
            Rooms,
            Storage,
            Living,
            Furniture,
            Rugs,
            Defense,
            Trophies,
            Team
        }

        private const float Width = 1560f;
        private const float Height = 236f;
        private const float CardHeight = 178f;
        private const float MinCard = 150f;
        private const float ArrowWidth = 34f;
        private const float CountLine = 18f;
        private const float CountLetters = 40f;

        private readonly HideoutBuilder _builder;
        private readonly GameObject _root;
        private readonly RectTransform _canvas;
        private readonly RectTransform _cards;
        private readonly RectTransform _supplies;
        private readonly BuilderTags _tags;
        private readonly Text _hint;
        private readonly Text _count;
        private readonly UButton _undo;
        private readonly UButton _exit;
        private int _keysVersion;
        private readonly UButton _repair;
        private readonly UButton _seal;
        private readonly UButton _autoOpen;
        private readonly RectTransform _counts;
        private readonly float _countsAt;
        private readonly RectTransform _tag;
        private readonly Text _tagLabel;
        private readonly Text _tagProblem;
        private readonly RectTransform _tagCosts;
        private readonly Dictionary<Tab, UButton> _tabs = new Dictionary<Tab, UButton>();
        private readonly List<Action> _choices = new List<Action>();
        private Tab _tab;
        private int _page;
        private int _pages = 1;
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
            _tags = new BuilderTags(_canvas, root);

            var bar = SovietUiStyle.CreatePanel("Bar", root, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.93f), true);
            SovietUiStyle.Anchor(bar.rectTransform, new Vector2(0.5f, 0f), new Vector2(0f, 14f), new Vector2(Width, Height));
            SovietUiStyle.CreateFrame("Rule", bar.transform, SovietUiStyle.BorderMid);
            var x = 0f;
            foreach (Tab tab in Enum.GetValues(typeof(Tab)))
            {
                var chosen = tab;
                var button = SovietUiStyle.CreateButton("Tab" + tab, bar.transform, tab.ToString().ToUpperInvariant(), 13, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => Open(chosen));
                SovietUiStyle.TopLeft((RectTransform)button.transform, x, -44f, 90f, 42f);
                _tabs[tab] = button;
                x += 93f;
            }
            var counts = SovietUiStyle.CreatePanel("Counts", bar.transform, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.93f), false);
            _counts = counts.rectTransform;
            _countsAt = x + 2f;
            _count = SovietUiStyle.CreateHeading("Count", counts.transform, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_count, 9);
            SovietUiStyle.AddOutline(_count);
            var exit = _exit = SovietUiStyle.CreateButton("Exit", bar.transform, "EXIT  " + ModKeys.Tag(ModKey.Build), 15, SovietUiStyle.Blood, SovietUiStyle.Bone, onExit);
            SovietUiStyle.TopLeft((RectTransform)exit.transform, Width - 150f, -44f, 150f, 42f);
            _undo = SovietUiStyle.CreateButton("Undo", bar.transform, "UNDO", 15, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => _builder.Undo());
            SovietUiStyle.TopLeft((RectTransform)_undo.transform, Width - 304f, -44f, 150f, 42f);
            _repair = SovietUiStyle.CreateButton("Repair", bar.transform, "REPAIR ALL", 13, SovietUiStyle.Moss, SovietUiStyle.Bone, () => _builder.RepairAll());
            SovietUiStyle.TopLeft((RectTransform)_repair.transform, Width - 304f, -88f, 304f, 40f);
            _seal = SovietUiStyle.CreateButton("Seal", bar.transform, "SEAL", 13, SovietUiStyle.Moss, SovietUiStyle.Bone, () => _builder.SealAll());
            SovietUiStyle.TopLeft((RectTransform)_seal.transform, 0f, -88f, 369f, 40f);
            _autoOpen = SovietUiStyle.CreateButton("AutoOpen", bar.transform, "AUTO-OPEN", 13, SovietUiStyle.Blood, SovietUiStyle.Bone, () => _builder.AutoFixOpenings());
            SovietUiStyle.TopLeft((RectTransform)_autoOpen.transform, 376f, -88f, 220f, 40f);
            _autoOpen.gameObject.SetActive(false);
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
            if (_shownRevision != _builder.Revision)
            {
                _shownRevision = _builder.Revision;
                Redraw();
            }
            if (_keysVersion != ModKeys.Version)
            {
                _keysVersion = ModKeys.Version;
                SovietUiStyle.SetButtonLabel(_exit, "EXIT  " + ModKeys.Tag(ModKey.Build));
            }
            if (_hint.text != _builder.Hint)
                _hint.text = _builder.Hint;
            _tags.Tick();
            TickTag();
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
                Open((Tab)(((int)_tab + (held.y < 0f ? 1 : _tabs.Count - 1)) % _tabs.Count));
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
            var undo = PluginServices.Undo.Count(profile);
            _undo.interactable = undo > 0;
            SovietUiStyle.SetButtonLabel(_undo, undo > 0 ? "UNDO (" + undo + ")" : "UNDO");
            var repairs = PluginServices.Building.QuoteRepair(profile, null);
            _repair.gameObject.SetActive(repairs.Count > 0);
            _repair.interactable = repairs.Count > 0 && PluginServices.Building.FindRepairRefusal(profile, null).Length == 0;
            SovietUiStyle.SetButtonLabel(_repair, "REPAIR ALL: " + HideoutBuilder.Amounts(repairs));
            var audit = _builder.OpeningAudit;
            _autoOpen.gameObject.SetActive(audit != null && !audit.IsCompliant);

            DrawSupplies(profile, config);
            DrawTab(profile, config);
            // As high as its text needs.
            var height = Mathf.Max(42f, _count.text.Split('\n').Sum(l => Mathf.CeilToInt(l.Length / CountLetters)) * CountLine + 8f);
            SovietUiStyle.TopLeft(_counts, _countsAt, -2f - height, 322f, height);
            SovietUiStyle.TopLeft(_count.rectTransform, 10f, 2f, 308f, height - 4f);
        }

        private void DrawTab(CampaignProfile profile, FurnitureCatalogConfig config)
        {
            _pages = 1;
            var audit = _builder.OpeningAudit;
            _builder.ShowDefense(_tab == Tab.Defense);
            DrawSeal(profile);
            _builder.ShowStations(_tab == Tab.Team || _tab == Tab.Defense);
            if (_tab == Tab.Team)
            {
                _tags.ShowMen(config, profile, _builder.ManId);
                _tags.AppendCompliance(audit);
                DrawTeam(profile, config);
                return;
            }
            if (_tab == Tab.Defense)
            {
                DrawDefense(profile, config, audit);
                return;
            }
            _tags.ShowRooms(config, profile);
            _tags.AppendCompliance(audit);
            if (_tab == Tab.Structure)
            {
                _count.text = "FLOOR " + PluginServices.StructureView.Grid.FloorCount + "/" + config.Structure.MaxFloor
                    + (audit != null ? "   WAYS IN " + audit.MainEffectiveOpenings + "/" + audit.MainRequiredOpenings + "  " + audit.CompactSidesText() : string.Empty)
                    + InvalidText(audit);
                DrawStructure(profile, config.Structure);
                return;
            }
            if (_tab == Tab.Rooms)
            {
                _count.text = "FLOOR " + PluginServices.StructureView.Grid.FloorCount + "/" + config.Structure.MaxFloor
                    + "   BEDS " + HideoutBuildPolicy.TeamBeds(config, profile).Count + "/" + config.MaxBeds + "\n" + HideoutRoomPolicy.Effects(HideoutRoomPolicy.BonusOf(config, profile));
                DrawRooms(profile, config);
                return;
            }
            var pieces = config.Pieces.Where(p => !p.Personal && (_tab == Tab.Trophies ? HideoutBuildPolicy.IsTrophy(p)
                : _tab == Tab.Storage ? HideoutBuildPolicy.StoresItems(p)
                : _tab == Tab.Furniture ? HideoutBuildPolicy.IsDecor(p) && !p.Flat : _tab == Tab.Rugs ? HideoutBuildPolicy.IsDecor(p) && p.Flat
                : HideoutBuildPolicy.IsBed(p) || HideoutBuildPolicy.IsLamp(p) || HideoutBuildPolicy.IsTraining(p) || FarmPolicy.IsFarm(p))).ToList();
            if (_tab == Tab.Furniture)
                pieces.InsertRange(0, HideoutBuildPolicy.Unplaced(config, profile));
            _count.text = _tab == Tab.Storage ? "STORAGE " + HideoutBuildPolicy.CountLimited(config, profile) + "/" + config.MaxPieces
                : _tab == Tab.Living ? "BEDS " + HideoutBuildPolicy.TeamBeds(config, profile).Count + "/" + config.MaxBeds
                    + "   LAMPS " + HideoutBuildPolicy.CountKind(config, profile, HideoutBuildPolicy.IsLamp) + "/" + config.MaxLamps
                : ComfortText(config, profile);
            DrawPages(pieces, 0f, (piece, x, width) => DrawPiece(piece, profile, x, width));
        }

        private static string InvalidText(HideoutOpeningReport audit)
        {
            return audit != null && !audit.IsCompliant ? "\nINVALID: " + audit.Summary : string.Empty;
        }

        private void DrawSeal(CampaignProfile profile)
        {
            var needed = 0;
            var works = _tab == Tab.Defense ? PluginServices.Defense.PlanAll(profile, out needed) : null;
            _seal.gameObject.SetActive(needed > 0);
            if (needed == 0)
                return;
            _seal.interactable = works.Count > 0;
            SovietUiStyle.SetButtonLabel(_seal, "SEAL HOUSE " + (works.Count < needed ? works.Count + "/" : string.Empty) + needed
                + (works.Count > 0 ? ": " + HideoutBuilder.Amounts(HideoutDefenseService.Total(works)) : ": MISSING MATERIALS"));
        }

        private void DrawDefense(CampaignProfile profile, FurnitureCatalogConfig config, HideoutOpeningReport audit)
        {
            var openings = _builder.Openings;
            _tags.ShowDefense(openings);
            _tags.AppendCompliance(audit);
            _count.text = "WAYS IN " + openings.Count + "   OPEN " + openings.Count(o => o.IsOpen) + "   NO COVER " + openings.Count(o => !o.IsCovered)
                + (audit != null ? "\nSIDES " + audit.CompactSidesText() : string.Empty)
                + "\nBARRICADES " + HideoutBuildPolicy.Barricades(config, profile).Count + "/" + config.MaxBarricades
                + "   TRAPS " + (profile.Hideout.PlacedTraps?.Count ?? 0) + "/" + HideoutFortificationCatalog.MaxPlacedTraps
                + "\nDEVICES " + HideoutBuildPolicy.CountKind(config, profile, HideoutBuildPolicy.IsDevice) + "/" + config.MaxDevices
                + "   SIEGE FUEL +" + HideoutBuildPolicy.DeviceFuelPercent(config, profile) + "%"
                + InvalidText(audit);
            var pieces = config.Pieces.Where(p => !p.Personal && (HideoutBuildPolicy.IsBarricade(p) || HideoutBuildPolicy.IsDevice(p))).Cast<object>()
                .Concat(HideoutFortificationCatalog.SupportedTrapTypes).ToList();
            DrawPages(pieces, 0f, (piece, x, width) =>
            {
                if (piece is FurnitureDefinition definition)
                    DrawPiece(definition, profile, x, width);
                else
                    DrawTrap((string)piece, profile, x, width);
            });
        }

        private void DrawTrap(string typeId, CampaignProfile profile, float x, float width)
        {
            var refusal = PluginServices.Defense.FindTrapRefusal(profile, typeId);
            var card = Card(x, width, _builder.TrapType == typeId, refusal.Length == 0, () => _builder.PickTrap(typeId));
            var back = SovietUiStyle.CreatePanel("Back", card, refusal.Length == 0 ? new Color(0.36f, 0.31f, 0.25f, 1f) : new Color(0.2f, 0.18f, 0.15f, 1f), false);
            SovietUiStyle.TopLeft(back.rectTransform, 6f, 6f, width - 12f, 98f);
            AddIcon(back.transform, typeId, width / 2f - 46f, 9f, 80f);
            Line(card, (PluginServices.Catalog.FindItem(typeId)?.DisplayName ?? typeId).ToUpperInvariant(), 13, SovietUiStyle.Bone, 4f, 105f, width - 8f, 20f);
            Line(card, "TRAP", 11, SovietUiStyle.MossBright, 4f, 123f, width - 8f, 16f);
            Line(card, refusal.Length > 0 ? refusal : "OWNED " + PluginServices.Defense.CountTraps(profile, typeId), 12, refusal.Length > 0 ? SovietUiStyle.BloodBright : SovietUiStyle.Bone, 4f, 145f, width - 8f, 24f);
        }

        /// <summary>Cards side by side, with arrows if there are more than fit.</summary>
        private void DrawPages<T>(List<T> pieces, float left, Action<T, float, float> draw)
        {
            const float gap = 8f;
            var start = left;
            var room = Width - 28f - left;
            var perPage = Mathf.FloorToInt((room + gap) / (MinCard + gap));
            if (pieces.Count > perPage)
            {
                left += ArrowWidth + gap;
                room -= 2f * (ArrowWidth + gap);
                perPage = Mathf.FloorToInt((room + gap) / (MinCard + gap));
                _pages = (pieces.Count + perPage - 1) / perPage;
                _page = Mathf.Clamp(_page, 0, _pages - 1);
                Arrow("<", start, _page > 0, -1);
                Arrow(">", Width - 28f - ArrowWidth, _page < _pages - 1, 1);
            }
            var width = Mathf.Min(190f, (room - gap * (perPage - 1)) / perPage);
            if (_pages == 1)
                width = Mathf.Min(190f, (room - gap * (pieces.Count - 1)) / Mathf.Max(1, pieces.Count));
            var shown = _pages > 1 ? pieces.Skip(_page * perPage).Take(perPage).ToList() : pieces;
            for (var i = 0; i < shown.Count; i++)
                draw(shown[i], left + i * (width + gap), width);
        }

        private void DrawTeam(CampaignProfile profile, FurnitureCatalogConfig config)
        {
            var men = TeamPolicy.Members(profile);
            var teamBeds = HideoutBuildPolicy.TeamBeds(config, profile).Count;
            _count.text = "TEAM BEDS " + Mathf.Min(men.Count, teamBeds) + "/" + teamBeds
                + "   POSTS " + men.Count(m => TeamPolicy.StationOf(config, profile, m) != null) + "/" + men.Count;
            var entries = new List<object>(men.Count + 2) { TeamPolicy.PlayerId, TeamPolicy.TraderId };
            entries.AddRange(men);
            DrawPages(entries, 0f, (entry, x, width) =>
            {
                if (entry is Person man)
                    DrawMan(man, profile, config, x, width);
                else if (Equals(entry, TeamPolicy.TraderId))
                    DrawTraderCard(profile, x, width);
                else
                    DrawPlayerCard(profile, config, x, width);
            });
        }

        private void DrawTraderCard(CampaignProfile profile, float x, float width)
        {
            var hideout = PluginServices.Hideout as HideoutController;
            var hasCustom = profile.Hideout?.MerchantSpot != null;
            var card = Card(x, width, _builder.ManId == TeamPolicy.TraderId, true, () => _builder.PickMan(TeamPolicy.TraderId));
            Line(card, "TRADER", 14, SovietUiStyle.Bone, 4f, 8f, width - 8f, 22f);
            Line(card, hideout != null ? hideout.ActiveMerchantName : "MERCHANT", 11, SovietUiStyle.Ember, 4f, 28f, width - 8f, 16f);
            Line(card, hasCustom ? "CUSTOM SPOT" : "DEFAULT SPOT", 12, hasCustom ? SovietUiStyle.MossBright : SovietUiStyle.Ash, 4f, 108f, width - 8f, 20f);
            if (!hasCustom)
                return;
            var reset = SovietUiStyle.CreateButton("Reset", card, "RESET", 11, SovietUiStyle.Blood, SovietUiStyle.Bone, () => _builder.ClearMerchantSpot());
            SovietUiStyle.TopLeft((RectTransform)reset.transform, width / 2f - 48f, 151f, 96f, 22f);
        }

        private void DrawPlayerCard(CampaignProfile profile, FurnitureCatalogConfig config, float x, float width)
        {
            var card = Card(x, width, _builder.ManId == TeamPolicy.PlayerId, true, () => _builder.PickMan(TeamPolicy.PlayerId));
            Line(card, "YOU", 14, SovietUiStyle.Bone, 4f, 8f, width - 8f, 22f);
            Line(card, "PLAYER", 11, SovietUiStyle.MossBright, 4f, 28f, width - 8f, 16f);
            var stamina = HideoutRoomPolicy.StaminaOf(config, profile);
            Line(card, stamina > 0 ? "+" + stamina + " STAMINA" : "STAMINA +0", 12, stamina > 0 ? SovietUiStyle.MossBright : SovietUiStyle.Ash, 4f, 86f, width - 8f, 22f);
            var ownBed = HideoutBuildPolicy.PlayerBed(config, profile);
            Line(card, ownBed == null ? "NO BED" : HideoutBuildPolicy.LabelOf(config, profile, ownBed), 12, ownBed == null ? SovietUiStyle.BloodBright : SovietUiStyle.MossBright, 4f, 128f, width - 8f, 20f);
        }

        private void DrawMan(Person man, CampaignProfile profile, FurnitureCatalogConfig config, float x, float width)
        {
            var away = TripPolicy.IsAway(man);
            var card = Card(x, width, _builder.ManId == man.Id, !away, () => _builder.PickMan(man.Id));
            Line(card, man.Name, 14, SovietUiStyle.Bone, 4f, 8f, width - 8f, 22f);
            Line(card, away ? "AWAY" : man.WoundedFor > 0 ? "WOUNDED" : TeamPolicy.Rank(PluginServices.Catalog.Team, man).Label, 11, away || man.WoundedFor > 0 ? SovietUiStyle.Ember : SovietUiStyle.Ash, 4f, 28f, width - 8f, 16f);
            var gear = new[] { TeamPolicy.GunOf(PluginServices.Catalog.Team, man) != null ? man.Weapon : null, TeamPolicy.MeleeItemOf(PluginServices.Catalog.Team, man) }.Where(i => i != null).ToList();
            for (var i = 0; i < gear.Count; i++)
                AddIcon(card, gear[i].TypeId, width / 2f - gear.Count * 30f + i * 60f + 4f, 48f, 52f);
            if (gear.Count == 0)
                Line(card, "UNARMED", 12, SovietUiStyle.BloodBright, 4f, 60f, width - 8f, 22f);
            var station = TeamPolicy.StationOf(config, profile, man);
            var gun = TeamPolicy.PostAt(config, profile, station?.X ?? float.NaN, station?.Z ?? float.NaN) != null;
            Line(card, station == null ? man.Station != null ? "POST GONE" : "NO POST" : gun ? "POST: SANDBAGS" : "POST: HOUSE", 12, station != null ? SovietUiStyle.MossBright : man.Station != null ? SovietUiStyle.BloodBright : SovietUiStyle.Ash, 4f, 108f, width - 8f, 20f);
            TeamPolicy.AssignBeds(config, profile).TryGetValue(man.Id, out var bed);
            Line(card, bed == null ? "NO BED" : HideoutBuildPolicy.LabelOf(config, profile, bed) + (bed.FurnitureId == man.BedId ? "  (OWN)" : string.Empty), 12, bed == null ? SovietUiStyle.BloodBright : bed.FurnitureId == man.BedId ? SovietUiStyle.MossBright : SovietUiStyle.Ash, 4f, 128f, width - 8f, 20f);
            if (man.Station == null || away)
                return;
            var clear = SovietUiStyle.CreateButton("Clear", card, "CLEAR POST", 11, SovietUiStyle.Blood, SovietUiStyle.Bone, () => _builder.ClearStation(man.Id));
            SovietUiStyle.TopLeft((RectTransform)clear.transform, width / 2f - 48f, 151f, 96f, 22f);
        }

        private void DrawRooms(CampaignProfile profile, FurnitureCatalogConfig config)
        {
            const float wide = 100f;
            DrawTool(BuilderTool.CopyRoom, "COPY ROOM", null, 0f, wide, new[] { -0.8f, 0.7f, 0.25f, 0.7f, 0.13f }, new[] { -0.8f, -0.2f, 0.25f, -0.2f, 0.13f },
                new[] { -0.74f, -0.2f, -0.74f, 0.7f, 0.13f }, new[] { 0.19f, -0.2f, 0.19f, 0.7f, 0.13f }, new[] { -0.2f, -0.7f, 0.8f, -0.7f, 0.13f },
                new[] { 0.74f, -0.7f, 0.74f, 0.25f, 0.13f }, new[] { 0.4f, 0.25f, 0.8f, 0.25f, 0.13f }, new[] { -0.2f, -0.7f, -0.2f, -0.4f, 0.13f });
            SovietUiStyle.CreateDivider(_cards, wide + 11f, 6f, 1f, CardHeight - 12f, SovietUiStyle.BorderMid);
            DrawPages(PluginServices.SavedRooms.Rooms.Concat(config.Rooms).ToList(), wide + 22f, (room, x, width) => DrawRoom(room, profile, config, x, width));
        }

        private void DrawRoom(RoomBlueprint room, CampaignProfile profile, FurnitureCatalogConfig config, float x, float width)
        {
            var cost = PluginServices.Rooms.Quote(profile, room, _builder.Furnished, out var credits, out var allowed);
            var card = Card(x, width, ReferenceEquals(_builder.Room, room), true, () => _builder.PickRoom(room));
            var back = SovietUiStyle.CreatePanel("Back", card, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(back.rectTransform, 6f, 6f, width - 12f, 88f);
            var sketch = SovietUiStyle.NewRect("Sketch", back.transform).gameObject.AddComponent<RoomSketch>();
            SovietUiStyle.Stretch(sketch.rectTransform, 5f, 5f, 5f, 5f);
            sketch.raycastTarget = false;
            sketch.Set(room, config);
            var pieces = room.Pieces.ConvertAll(p => config.Find(p.TypeId));
            var kind = HideoutRoomPolicy.KindOf(config, pieces, out var missing);
            if (HideoutRoomPolicy.IsCrowded(kind, pieces))
                kind = kind.Half();
            if (_builder.Furnished && kind != null && missing.Count == 0)
            {
                var strip = SovietUiStyle.CreatePanel("Effect", back.transform, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.85f), false);
                strip.raycastTarget = false;
                SovietUiStyle.TopLeft(strip.rectTransform, 0f, 71f, width - 12f, 17f);
                Line(strip.transform, HideoutRoomPolicy.Effects(kind), 11, SovietUiStyle.MossBright, 2f, 0f, width - 16f, 17f);
            }
            Line(card, room.DisplayName, 13, SovietUiStyle.Bone, 4f, 95f, width - 8f, 19f);
            Line(card, room.Width + "x" + room.Depth + (_builder.Furnished && room.Pieces.Count > 0 ? "   " + allowed + "/" + room.Pieces.Count + " PIECES" : string.Empty), 11,
                allowed < room.Pieces.Count && _builder.Furnished ? SovietUiStyle.Ember : SovietUiStyle.MossBright, 4f, 112f, width - 8f, 15f);
            const int perRow = 3;
            for (var row = 0; row * perRow < Mathf.Min(cost.Count, 2 * perRow); row++)
                DrawPrice(card, cost.Skip(row * perRow).Take(perRow).Select(m => new KeyValuePair<string, float>(m.Key, m.Value)).ToList(), profile, width - (row == 1 && credits > 0 ? 52f : 0f), 125f + row * 25f);
            if (credits > 0)
                Line(card, credits + " CR", 11, profile.Credits >= credits ? SovietUiStyle.Ember : SovietUiStyle.BloodBright, width - 60f, 150f, 54f, 24f, TextAnchor.MiddleRight);
            if (!PluginServices.SavedRooms.Rooms.Contains(room))
                return;
            var isAsked = ReferenceEquals(_forgetting, room);
            var forget = SovietUiStyle.CreateButton("Forget", card, isAsked ? "DELETE" : "X", 11, SovietUiStyle.Blood, SovietUiStyle.Bone, () =>
            {
                _forgetting = isAsked ? null : room;
                if (isAsked)
                    _builder.ForgetRoom(room);
                Refresh();
            });
            SovietUiStyle.TopLeft((RectTransform)forget.transform, width - (isAsked ? 64f : 30f), 6f, isAsked ? 58f : 24f, 22f);
        }

        /// <summary>The saved room whose button was pressed once.</summary>
        private RoomBlueprint _forgetting;

        private void Arrow(string label, float x, bool enabled, int pages)
        {
            var button = SovietUiStyle.CreateButton("Page", _cards, label, 22, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => Turn(pages));
            button.interactable = enabled;
            SovietUiStyle.TopLeft((RectTransform)button.transform, x, 0f, ArrowWidth, CardHeight);
        }

        private static string ComfortText(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var level = HideoutBuildPolicy.ComfortLevelOf(config, profile);
            var now = HideoutBuildPolicy.ComfortNow(config, profile);
            var text = "COMFORT " + HideoutBuildPolicy.Comfort(config, profile) + (level < config.ComfortLevels.Count ? "/" + config.ComfortLevels[level].Points : string.Empty);
            return text + (level > 0 ? "   TEAM: " + Effects(now) : string.Empty) + (level < config.ComfortLevels.Count ? "\nNEXT: " + Effects(config.ComfortLevels[level]) : string.Empty);
        }

        private static string Effects(ComfortLevel level)
        {
            return "+" + Mathf.RoundToInt((level.Health - 1f) * 100f) + "% HP" + (level.Rest > 0 ? ", HEAL +" + level.Rest : string.Empty) + (level.Finds > 0 ? ", FINDS +" + level.Finds : string.Empty);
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
                SovietUiStyle.TopLeft(art.rectTransform, 9f, 9f, width - 18f, 98f);
                BuilderArt.AddFloor(art.transform, styles[i]);
                SovietUiStyle.CreateFrame("Rule", art.transform, active ? SovietUiStyle.Ember : SovietUiStyle.BorderDim);
                Line(card, styles[i].DisplayName, 12, SovietUiStyle.Bone, 5f, 112f, width - 10f, 22f);
                if (refusal.Length > 0)
                    Line(card, refusal, 12, SovietUiStyle.BloodBright, 4f, 138f, width - 8f, 28f);
                else
                    DrawPrice(card, Sum(rules.Floor, styles[i].Price), profile, width, 138f);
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
            SovietUiStyle.TopLeft(glyph.rectTransform, width / 2f - 38f, 18f, 76f, 76f);
            glyph.raycastTarget = false;
            glyph.color = chosen ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            glyph.Set(lines);
            Line(card, label, 13, SovietUiStyle.Bone, 4f, 108f, width - 8f, 22f);
            if (price == null)
                return;
            var mats = Sum(price);
            if (mats.Count > 0)
                DrawPrice(card, mats, PluginServices.Coordinator.CurrentProfile, width, 138f);
            else
                Line(card, "FREE", 12, SovietUiStyle.MossBright, 4f, 138f, width - 8f, 26f);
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
            // Dark art needs something lighter behind it.
            var back = SovietUiStyle.CreatePanel("Back", card, refusal.Length == 0 ? new Color(0.36f, 0.31f, 0.25f, 1f) : new Color(0.2f, 0.18f, 0.15f, 1f), false);
            SovietUiStyle.TopLeft(back.rectTransform, 6f, 6f, width - 12f, 98f);
            var art = SovietUiStyle.NewRect("Art", back.transform);
            SovietUiStyle.Stretch(art, 5f, 5f, 5f, 5f);
            BuilderArt.AddFurniture(art, definition, locked ? new Color(0.22f, 0.22f, 0.22f, 1f) : refusal.Length > 0 ? new Color(0.62f, 0.62f, 0.62f, 1f) : Color.white);
            Line(card, definition.DisplayName, 13, SovietUiStyle.Bone, 4f, 105f, width - 8f, 20f);
            Line(card, count + "/" + definition.MaxCount, 11, count >= definition.MaxCount ? SovietUiStyle.BloodBright : SovietUiStyle.Bone, width - 46f, 8f, 36f, 18f, TextAnchor.MiddleRight);
            var corner = HideoutBuildPolicy.IsBarricade(definition) ? HideoutBuildPolicy.MaxHealth(definition, profile) + " HP"
                : HideoutBuildPolicy.IsDevice(definition) ? "+" + definition.FuelPercent + "% FUEL" : string.Empty;
            if (corner.Length > 0)
                Line(card, corner, 11, SovietUiStyle.Bone, 11f, 8f, width - 60f, 18f, TextAnchor.MiddleLeft);
            if (locked)
            {
                Line(card, trophy ? "KILL " + HideoutTrophyPolicy.BossName(PluginServices.Catalog, definition).ToUpperInvariant() : "WORKBENCH " + definition.WorkbenchLevel, 12,
                    SovietUiStyle.BloodBright, 4f, 130f, width - 8f, 34f);
                return;
            }
            Line(card, Contents(definition, profile), 11, SovietUiStyle.MossBright, 4f, 123f, width - 8f, 16f);
            if (trophy || HideoutBuildPolicy.IsUpgrade(definition))
                return;
            DrawPrice(card, HideoutBuildPolicy.Materials(definition).Select(m => new KeyValuePair<string, float>(m.Key, m.Value)).ToList(), profile, width - 52f, 142f);
            Line(card, definition.Credits + " CR", 11, profile.Credits >= definition.Credits ? SovietUiStyle.Ember : SovietUiStyle.BloodBright, width - 60f, 145f, 54f, 24f, TextAnchor.MiddleRight);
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
            var info = problem.Length > 0 ? problem : _shownChange != null && _shownChange.DoorIncluded ? "DOOR INCLUDED" : _builder.Note;
            _tagProblem.text = info;
            _tagProblem.color = problem.Length > 0 ? SovietUiStyle.BloodBright : info == _builder.Note ? SovietUiStyle.Ember : SovietUiStyle.MossBright;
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
