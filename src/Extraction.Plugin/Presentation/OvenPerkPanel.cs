using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The Essence Lab: on the map sheet one branch of the skills, on the leaf the cooking, the chosen skill and what all skills add up to.</summary>
    internal sealed class OvenPerkPanel : PaperPanel
    {
        private const float PollSeconds = 0.25f;
        private const float Least = 1.625f;
        private const float Left = 1180f;
        private const float Room = 520f;
        private const float Bottom = 988f;
        private const string Pending = "RAID / SIEGE PENDING";

        private static readonly Color Unlearned = new Color32(101, 94, 87, 255);
        private static readonly string[] Numerals = { "0", "I", "II", "III", "IV", "V" };
        private static readonly HideoutPerkBranch[] Branches =
        {
            HideoutPerkBranch.Survivor,
            HideoutPerkBranch.Combat,
            HideoutPerkBranch.Scavenger,
            HideoutPerkBranch.Engineer,
            HideoutPerkBranch.Command
        };
        private static readonly string[] BranchLabels = { "BODY", "COMBAT", "SCAVENGER", "ENGINEER", "COMMAND" };

        private CampaignProfile _profile;
        private IOvenPerkService _service;
        private HideoutPerkModifiers _mods;
        private IReadOnlyList<HideoutPerkDefinition> _skills = new List<HideoutPerkDefinition>();
        private List<HideoutPerkDefinition> _nodes = new List<HideoutPerkDefinition>();
        private HashSet<string> _unlocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HideoutActionQuote _quote;
        private HideoutActionQuote _allQuote;
        private HideoutActionQuote _purgeQuote;
        private int _specimens;

        private HideoutPerkBranch _branch = HideoutPerkBranch.Survivor;
        private string _selected = string.Empty;
        private bool _purgeArmed;
        private string _detail = string.Empty;
        private string _shown;
        private float _nextPoll;

        // What can be reached, for the gamepad.
        private readonly List<InkButton> _slips = new List<InkButton>();
        private readonly List<InkButton> _leaf = new List<InkButton>();
        private readonly Dictionary<string, InkButton> _nodeZones = new Dictionary<string, InkButton>(StringComparer.OrdinalIgnoreCase);
        private InkButton _cook;
        private InkButton _cookAll;
        private InkButton _imprint;
        private InkButton _purge;

        internal OvenPerkPanel(Transform parent, Action onClose)
            : base(parent, "Oven", onClose)
        {
        }

        protected override string FirstName
        {
            get { return "Cook"; }
        }

        internal void Show()
        {
            if (!IsVisible)
            {
                Say(string.Empty, true);
                _purgeArmed = false;
                Open();
            }

            Refresh(true);
        }

        internal void Hide()
        {
            _purgeArmed = false;
            Close();
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh(true);
        }

        internal void Tick()
        {
            if (!IsVisible || Time.unscaledTime < _nextPoll)
                return;
            try
            {
                Refresh(false);
            }
            catch (Exception ex)
            {
                _nextPoll = Time.unscaledTime + 2f;
                Say("ESSENCE LAB UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Oven] Refresh failed: " + ex);
            }
        }

        // ---- State ----

        private static int Raw(CampaignProfile profile)
        {
            return profile != null && profile.Hideout != null ? profile.Hideout.RawEssence : 0;
        }

        private static int Cooked(CampaignProfile profile)
        {
            return profile != null && profile.Hideout != null ? profile.Hideout.CookedEssence : 0;
        }

        private bool IsBusy
        {
            get { return _profile != null && (_profile.ActiveRun != null || _profile.ActiveSiege != null); }
        }

        private void Refresh(bool force)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            IOvenPerkService service = PluginServices.OvenPerks;
            HomeInventorySnapshot home = profile != null ? Home(profile) : null;
            int specimens = HideoutActionService.CountSpecimenEssence(home, PluginServices.Catalog);

            string signature = new StringBuilder()
                .Append(profile != null ? profile.CampaignRevision : -1L).Append('/')
                .Append(Raw(profile)).Append('/').Append(specimens).Append('/').Append(Cooked(profile)).Append('/')
                .Append(HideoutPower.Fuel(profile)).Append('/').Append(HideoutPower.MaxFuel(profile))
                .Append(HideoutPower.IsOn(profile) ? '+' : '-')
                .Append('/').Append(profile != null ? profile.Credits : 0)
                .Append(profile != null && (profile.ActiveRun != null || profile.ActiveSiege != null) ? '!' : '.')
                .Append('/').Append(ModKeys.Version)
                .Append('/').Append(service != null ? service.GetUnlockedSkillCount(profile) : 0)
                .ToString();
            if (!force && signature == _shown)
                return;
            _shown = signature;

            IHideoutActionService actions = profile != null ? PluginServices.HideoutActions : null;
            _profile = profile;
            _service = service;
            _specimens = specimens;
            _skills = service?.GetAllSkills() ?? new List<HideoutPerkDefinition>();
            _unlocked = service?.GetUnlockedSkillIds(profile) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _mods = service?.ResolveModifiers(profile) ?? HideoutPerkModifiers.Default;
            _quote = actions?.QuoteCookEssenceBatch(profile, home);
            _allQuote = actions?.QuoteCookAllEssence(profile, home);
            _purgeQuote = actions?.QuotePurgeSkills(profile);
            _purgeArmed &= _purgeQuote != null && _purgeQuote.Allowed;
            _nodes = _skills.Where(one => one.Branch == _branch).OrderBy(one => one.Row).ThenBy(one => one.Column).ToList();
            KeepSelection();

            GameObject chosen = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            string focus = chosen != null && chosen.transform.IsChildOf(Page) ? chosen.name : null;
            Redraw();
            // What was just used up leaves the focus with the skill, not at the other end of the page.
            InkButton node;
            if (focus != null && UiInput.ControllerMode && Find(focus) == null && _nodeZones.TryGetValue(_selected, out node))
                EventSystem.current.SetSelectedGameObject(node.gameObject);
        }

        private static HomeInventorySnapshot Home(CampaignProfile profile)
        {
            try
            {
                string unstable;
                var bridge = PluginServices.InventoryBridge;
                if (bridge != null && bridge.IsInventoryStateStable(out unstable))
                    return bridge.CaptureHomeInventory() ?? profile.HomeInventory;
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("[Oven] Showing the saved inventory: " + ex.Message);
            }

            return profile.HomeInventory;
        }

        private void KeepSelection()
        {
            if (_nodes.Any(one => IsSelected(one)))
                return;
            HideoutPerkDefinition first = _nodes.FirstOrDefault(CanBuy) ?? _nodes.FirstOrDefault(one => !_unlocked.Contains(one.SkillId)) ?? _nodes.FirstOrDefault();
            _selected = first != null ? first.SkillId : string.Empty;
        }

        private bool IsSelected(HideoutPerkDefinition skill)
        {
            return string.Equals(_selected, skill.SkillId, StringComparison.OrdinalIgnoreCase);
        }

        private bool CanBuy(HideoutPerkDefinition skill)
        {
            string reason;
            return !_unlocked.Contains(skill.SkillId) && _service != null && _service.CanUnlockSkill(_profile, skill.SkillId, out reason);
        }

        private bool HasParents(HideoutPerkDefinition skill)
        {
            return skill.PrerequisiteIds == null || skill.PrerequisiteIds.All(_unlocked.Contains);
        }

        // ---- Text ----

        private static string Plain(string text)
        {
            return Clean(ModKeys.Skills(text));
        }

        private static string Clean(string text)
        {
            return (text ?? string.Empty).ToUpperInvariant().Replace("\u00b0", " DEG").Replace('\u2022', '/').Replace('\u2192', '>');
        }

        /// <summary>The largest size at which the text has room, down to the smallest one that can still be read.</summary>
        private static float SizeFor(string text, float size, float width)
        {
            while (size > Least && Writing.WidthOf(text, size) > width)
                size = Mathf.Max(Least, size - 0.125f);
            return size;
        }

        /// <summary>Whole words to a line, and a word of its own only where it is longer than the line.</summary>
        private static List<string> Lines(string text, float size, float width)
        {
            List<string> lines = new List<string>();
            foreach (string whole in Paper.Wrap(text, size, width))
            {
                string line = whole;
                while (line.Length > 1 && Writing.WidthOf(line, size) > width)
                {
                    int fits = line.Length - 1;
                    while (fits > 1 && Writing.WidthOf(line.Substring(0, fits), size) > width)
                        fits--;
                    lines.Add(line.Substring(0, fits));
                    line = line.Substring(fits);
                }

                lines.Add(line);
            }

            return lines;
        }

        private Writing Fit(float x, float y, string text, float size, Color color, Side side, float width)
        {
            text = Plain(text);
            return Paper.Write(Body, x, y, text, SizeFor(text, size, width), color, side);
        }

        /// <summary>One line if it fits a little smaller, and more of them if not. The y of the last one.</summary>
        private float Several(float x, float y, string text, float size, Color color, float width, float pitch)
        {
            text = Plain(text);
            float fitting = SizeFor(text, size, width);
            if (Writing.WidthOf(text, fitting) <= width)
            {
                Paper.Write(Body, x, y, text, fitting, color, Side.Left);
                return y;
            }

            List<string> lines = Lines(text, size, width);
            for (int i = 0; i < lines.Count; i++)
                Paper.Write(Body, x, y + i * pitch, lines[i], size, color, Side.Left);
            return y + Mathf.Max(0, lines.Count - 1) * pitch;
        }

        private InkButton Act(string name, float x, float y, string text, Side side, float width, Action onClick)
        {
            text = Plain(text);
            float size = SizeFor(text, Paper.Body, width), wide = Writing.WidthOf(text, size);
            InkButton button = Paper.Verb(Body, name, x, y, text, size, Paper.Red, side, width, onClick);
            Paper.Underline(Body, x - wide * (int)side / 2f, y + 7f, wide, Paper.Red);
            return button;
        }

        internal static Image SkillPrint(Transform parent, string icon, float x, float y, float size, float alpha)
        {
            Image print = SovietUiStyle.CreatePanel("Skill", parent, new Color(1f, 1f, 1f, alpha), false);
            SovietUiStyle.TopLeft(print.rectTransform, x - size / 2f, y - size / 2f, size, size);
            print.preserveAspect = true;
            print.sprite = DarkwoodAssetBridge.GetSkillIcon(icon);
            print.enabled = print.sprite != null;
            return print;
        }

        // ---- Pages ----

        protected override void DrawSheets()
        {
            Paper.SingleLeaf(Sheets, 1118f, 61f);
            Paper.Sheet(Sheets, Paper.MapSheet, Rect.zero, 145f, 36f, 1010f, 1010f, false);
        }

        protected override void Draw()
        {
            _slips.Clear();
            _leaf.Clear();
            _nodeZones.Clear();
            _cook = _cookAll = _imprint = _purge = null;
            DrawSlips();
            DrawMap();
            DrawPurge();
            float down = DrawLab();
            DrawSkill(down);
            Connect();
        }

        private void DrawSlips()
        {
            for (int i = 0; i < Branches.Length; i++)
            {
                HideoutPerkBranch branch = Branches[i];
                List<HideoutPerkDefinition> all = _skills.Where(one => one.Branch == branch).ToList();
                bool open = branch == _branch, buyable = all.Any(CanBuy);
                float y = 96f + 177f * i, width = open ? 94f : 83f;
                Paper.SlipShadow(Under, 1746f, y + 2f, width + 10f, 176f);
                float tint = open ? 0.83f : 0.55f;
                Paper.Piece(Under, Paper.Leaf, new Rect(286f, 20f + 67f * i, Mathf.Round(width / 2.6f), 65f), 1750f, y, width, 170f, new Color(tint, tint, tint, 1f)).name = "Slip";
                InkButton button = Paper.Zone(Under, "Tab" + BranchLabels[i], 1750f, y, width, 170f, 1766f, y + 160f, width - 25f, () => PickBranch(branch));
                RectTransform turned = SovietUiStyle.NewRect("Turned", button.transform);
                SovietUiStyle.TopLeft(turned, 0f, 170f, 0f, 0f);
                turned.localRotation = Quaternion.Euler(0f, 0f, 90f);
                Paper.Write(turned, 85f, 44f, BranchLabels[i], SizeFor(BranchLabels[i], 1.875f, 154f), open ? Paper.Ink : Paper.Grey, Side.Center);
                Paper.Write(turned, 85f, 69f, all.Count(one => _unlocked.Contains(one.SkillId)) + "/" + all.Count + (buyable ? " +" : string.Empty), Least, buyable ? Paper.Red : Paper.Ink, Side.Center);
                _slips.Add(button);
            }
        }

        private void DrawMap()
        {
            Fit(242f, 142f, BranchLabels[Math.Max(0, Array.IndexOf(Branches, _branch))], Paper.Title, Paper.Ink, Side.Left, 260f);
            Fit(242f, 185f, _unlocked.Count + "/" + _skills.Count + " IMPRINTED", Paper.Body, Paper.Grey, Side.Left, 270f);
            DrawActives();
            for (int i = 0; i < 5; i++)
                Paper.Write(Body, 205f, 124f + 188f * i, Numerals[i + 1], 1.75f, Paper.Grey, Side.Center);

            foreach (HideoutPerkDefinition child in _nodes)
            {
                foreach (string id in child.PrerequisiteIds ?? new List<string>())
                {
                    HideoutPerkDefinition parent = _nodes.Find(one => string.Equals(one.SkillId, id, StringComparison.OrdinalIgnoreCase));
                    if (parent != null)
                        DrawLink(parent, child);
                }
            }

            foreach (HideoutPerkDefinition skill in _nodes)
                DrawNode(skill);
        }

        private void DrawActives()
        {
            List<ModKey> keys = new List<ModKey>();
            if (_mods.ActiveAdrenalineUnlocked)
                keys.Add(ModKey.Adrenaline);
            if (_mods.ActiveThirdEyeUnlocked)
                keys.Add(ModKey.ThirdEye);
            if (_mods.ActiveScreamUnlocked)
                keys.Add(ModKey.Scream);
            List<string> tags = keys.Select(ModKeys.Tag).ToList();
            string together = tags.Count > 0 ? string.Join(" ", tags.ToArray()) : "NONE";
            List<string> lines = Writing.WidthOf(together, Paper.Body) <= 255f ? new List<string> { together } : tags;
            float up = 12f * (lines.Count - 1);
            Paper.Write(Body, 1075f, 136f - up, "ACTIVES", Paper.Body, Paper.Grey, Side.Right);
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (tags.Count > 0 && lines.Count > 1 && Writing.WidthOf(line, Least) > 255f)
                    line = "[" + ModKeys.Short(keys[i]) + "]";
                Fit(1075f, (lines.Count == 1 ? 178f : 172f) - up + 27f * i, line, Paper.Body, tags.Count > 0 ? Paper.Ink : Paper.Grey, Side.Right, 255f);
            }
        }

        private static Vector2 At(HideoutPerkDefinition skill)
        {
            return new Vector2(355f + 295f * skill.Column, 115f + 188f * skill.Row);
        }

        private void DrawLink(HideoutPerkDefinition parent, HideoutPerkDefinition child)
        {
            Vector2 from = At(parent), to = At(child);
            bool parentOwned = _unlocked.Contains(parent.SkillId), childOwned = _unlocked.Contains(child.SkillId), strong = parentOwned && (childOwned || CanBuy(child));
            Color color = parentOwned && childOwned ? Paper.Ink : strong ? Paper.Red : parentOwned ? Paper.Grey : Unlearned;
            if (Mathf.Abs(from.x - to.x) > 1f)
            {
                float way = Mathf.Sign(to.x - from.x);
                Paper.Stroke(Body, color, strong ? 3f : 2f, new Vector2(from.x + 50f * way, from.y + 1f), new Vector2(from.x + 155f * way, from.y + 76f), new Vector2(to.x, to.y - 42f));
                return;
            }

            Paper.Stroke(Body, color, strong ? 3f : 2f, new Vector2(to.x, from.y + 125f), new Vector2(to.x + 1f, Mathf.Floor((from.y + 119f + to.y - 39f) / 2f)), new Vector2(to.x, to.y - 39f));
        }

        /// <summary>With long keys the short names of them, if there is no room for the whole ones.</summary>
        private void WriteOnNode(float x, float y, string text, float size, Color color, float width)
        {
            string whole = Plain(text);
            if (Writing.WidthOf(whole, Least) > width)
                whole = Clean(Regex.Replace(text, @"\[(Z|X|C)\]", found => "[" + ModKeys.Short(found.Groups[1].Value == "Z" ? ModKey.Adrenaline : found.Groups[1].Value == "X" ? ModKey.ThirdEye : ModKey.Scream) + "]"));
            Paper.Write(Body, x, y, whole, SizeFor(whole, size, width), color, Side.Center);
        }

        private void DrawNode(HideoutPerkDefinition skill)
        {
            Vector2 at = At(skill);
            bool owned = _unlocked.Contains(skill.SkillId), buyable = CanBuy(skill), reached = HasParents(skill);
            string state = owned ? "IMPRINTED"
                : buyable ? skill.CookedEssenceCost + " COOKED"
                : !reached ? "LOCKED"
                : IsBusy ? "PENDING"
                : Cooked(_profile) < skill.CookedEssenceCost ? "NEED " + skill.CookedEssenceCost
                : "LOCKED";
            string badge = !string.IsNullOrEmpty(skill.ActiveHotkey) ? " [" + skill.ActiveHotkey + "]" : skill.IsCapstone ? " / CAP" : string.Empty;
            Color title = owned || reached ? Paper.Ink : Paper.Grey;
            SkillPrint(Body, skill.IconSpriteName, at.x, at.y, 56f, owned || buyable ? 1f : reached ? 0.66f : 0.42f);
            WriteOnNode(at.x, at.y + 65f, skill.Title, Paper.Body, title, 278f);
            WriteOnNode(at.x, at.y + 92f, state + badge, 1.75f, owned ? Paper.Ink : reached ? Paper.Red : Paper.Grey, 278f);
            WriteOnNode(at.x, at.y + 119f, skill.ShortTag, 1.75f, owned ? Paper.Ink : Paper.Grey, 286f);
            if (IsSelected(skill))
                Paper.Ring(Body, at.x, at.y, 86f, 64f, Paper.Red);
            float wide = Mathf.Min(278f, Writing.WidthOf(Plain(skill.Title), Paper.Body));
            _nodeZones[skill.SkillId] = Paper.Zone(Body, "Node_" + skill.SkillId, at.x - 144f, at.y - 41f, 288f, 169f, at.x - wide / 2f, at.y + 69f, wide, () => PickSkill(skill));
        }

        private void DrawPurge()
        {
            bool allowed = _purgeQuote != null && _purgeQuote.Allowed;
            string label = _purgeArmed ? "CONFIRM PURGE" : "PURGE (" + OvenPerkService.PurgeSkillsCreditCost + " CR)";
            if (allowed)
            {
                _purge = Act("Purge", 222f, 918f, label, Side.Left, 266f, Purge);
                if (_purgeArmed)
                {
                    float wide = Mathf.Min(266f, Writing.WidthOf(label, Paper.Body));
                    Paper.Ring(Body, 222f + wide / 2f, 908f, wide + 40f, 62f, Paper.Red);
                }

                return;
            }

            Fit(222f, 918f, label, Paper.Body, Paper.Grey, Side.Left, 266f);
            string refusal = Compact(HideoutPower.Refusal(_purgeQuote));
            if (refusal.Length > 0)
                Several(222f, 958f, refusal, 1.75f, Paper.Ink, 272f, 28f);
        }

        /// <summary>Balances and cooking. How far everything below it has to move down.</summary>
        private float DrawLab()
        {
            bool on = HideoutPower.IsOn(_profile);
            BuilderArt.AddImage(Body, "essence_vat.png", 1191f, 110f, 52f).color = on ? Color.white : new Color(0.35f, 0.35f, 0.35f);
            Paper.Write(Body, 1268f, 150f, "ESSENCE LAB", Paper.Title, Paper.Ink, Side.Left);
            string cooked = "COOKED " + Cooked(_profile);
            bool apart = Writing.WidthOf(cooked, Least) > 194f;
            float down = apart ? 34f : 0f;
            Fit(Left, 204f, "SPECIMENS +" + _specimens + " / RAW " + Raw(_profile), Paper.Body, Paper.Ink, Side.Left, apart ? Room : 310f);
            Fit(apart ? Left : 1700f, 204f + down, cooked, Paper.Body, Paper.Red, apart ? Side.Left : Side.Right, apart ? Room : 194f);
            Fit(Left, 244f + down, "GEN " + (on ? "ON" : "OFF") + " / " + HideoutPower.Fuel(_profile) + "/" + HideoutPower.MaxFuel(_profile) + " FUEL", Paper.Body, on ? Paper.Ink : Paper.Red, Side.Left, Room);
            Paper.Rule(Body, Left, 263f + down, Room);

            int cost = _quote != null ? _quote.ResolvedFuelCost : HideoutPower.Cost(_profile, GeneratorFuelService.BaseOvenCookFuelCost);
            int output = _quote != null ? _quote.EssenceOutput : 0;
            string recipe = "NEEDS GLOWING/NIGHT MUSHROOMS, ODD MEAT, INSECTS, EGGS OR FISH", refusal;
            if (_profile == null)
            {
                refusal = "NO CAMPAIGN LOADED";
            }
            else if (output <= 0)
            {
                refusal = "NOTHING TO COOK" + (IsBusy ? " / " + Pending : string.Empty);
            }
            else
            {
                recipe = "COOK " + Ingredients(output) + " > +" + output + " COOKED (" + cost + " FUEL)";
                refusal = !on ? "GEN OFF"
                    : HideoutPower.Fuel(_profile) < cost ? "LOW FUEL (" + HideoutPower.Fuel(_profile) + "/" + cost + ")"
                    : HideoutPower.Refusal(_quote);
            }

            const float pitch = 31f;
            List<string> lines = Lines(Plain(recipe), 1.875f, Room);
            for (int i = 0; i < lines.Count; i++)
                Paper.Write(Body, Left, 302f + down + pitch * i, lines[i], 1.875f, output > 0 ? Paper.Ink : Paper.Grey, Side.Left);
            int most = _service != null ? _service.GetMaxCookBatch(_profile) : OvenPerkService.MaxCookBatch;
            string hint = "BATCH MAX " + most + (_mods.BonusCookEssenceOutput > 0 ? " / +" + _mods.BonusCookEssenceOutput + " BONUS" : string.Empty) + " / SPOILING FIRST";
            float hintAt = 302f + down + pitch * lines.Count;
            float last = Several(Left, hintAt, refusal ?? hint, 1.75f, refusal != null ? Paper.Red : Paper.Grey, Room, pitch);
            down += Mathf.Max(0f, last - down - (302f + 2f * pitch));

            if (refusal == null)
                _leaf.Add(_cook = Act("Cook", Left, 406f + down, "COOK BATCH", Side.Left, 255f, Cook));
            else
                Fit(Left, 406f + down, "COOK BATCH", Paper.Body, Paper.Grey, Side.Left, 255f);
            if (_allQuote != null && _allQuote.Allowed && _allQuote.BatchCount > 0)
                _leaf.Add(_cookAll = Act("CookAll", 1700f, 406f + down, "COOK ALL (+" + _allQuote.EssenceOutput + ")", Side.Right, 255f, CookAll));
            else
                Fit(1700f, 406f + down, "COOK ALL", Paper.Body, Paper.Grey, Side.Right, 255f);
            Paper.Rule(Body, Left, 429f + down, Room);
            return down;
        }

        private string Ingredients(int output)
        {
            List<string> parts = new List<string>();
            foreach (var delta in _quote.MaterialDeltas)
            {
                int count = Math.Abs(delta.Amount);
                if (count > 0)
                    parts.Add(count + "X " + (PluginServices.Catalog?.FindItem(delta.TypeId)?.DisplayName ?? delta.TypeId));
            }

            if (_quote.EssenceCost > 0)
                parts.Add(_quote.EssenceCost + " RAW");
            return parts.Count > 0 ? string.Join(" + ", parts.ToArray()) : output + " RAW";
        }

        private void DrawSkill(float down)
        {
            HideoutPerkDefinition skill = _nodes.Find(IsSelected);
            if (skill == null)
            {
                Paper.Write(Body, 1440f, 562f + down, "SELECT SKILL", Paper.Body, Paper.Grey, Side.Center);
                DrawModifiers(562f + down);
                return;
            }

            bool owned = _unlocked.Contains(skill.SkillId);
            string reason = string.Empty;
            bool buyable = !owned && _service != null && _service.CanUnlockSkill(_profile, skill.SkillId, out reason);
            SkillPrint(Body, skill.IconSpriteName, 1216f, 487f + down, 72f, 1f);
            Fit(1272f, 483f + down, skill.Title, 2.5f, Paper.Ink, Side.Left, 428f);
            string meta = skill.BranchDisplayName + " / TIER " + Numerals[Mathf.Clamp(skill.Tier, 1, 5)]
                + (!string.IsNullOrEmpty(skill.ActiveHotkey) ? " / [" + skill.ActiveHotkey + "] ACTIVE" : skill.IsCapstone ? " / CAPSTONE" : string.Empty);
            down += Several(1272f, 518f + down, meta, 1.875f, Paper.Grey, 428f, 31f) - 518f - down;
            Fit(Left, 562f + down, skill.CookedEssenceCost + " COOKED ESSENCE", Paper.Body, owned || Cooked(_profile) >= skill.CookedEssenceCost ? Paper.Ink : Paper.Red, Side.Left, Room);
            List<string> lines = Lines(Plain(skill.Description), Paper.Body, Room);
            for (int i = 0; i < lines.Count; i++)
                Paper.Write(Body, Left, 606f + down + Paper.LineHeight * i, lines[i], Paper.Body, Paper.Ink, Side.Left);

            float y = 616f + down + Paper.LineHeight * lines.Count;
            if (skill.PrerequisiteIds == null || skill.PrerequisiteIds.Count == 0)
            {
                Paper.Write(Body, Left, y, "ROOT SKILL", Paper.Body, Paper.Grey, Side.Left);
            }
            else
            {
                y -= Paper.LineHeight;
                foreach (string id in skill.PrerequisiteIds)
                {
                    y += Paper.LineHeight;
                    HideoutPerkDefinition parent = _skills.FirstOrDefault(one => string.Equals(one.SkillId, id, StringComparison.OrdinalIgnoreCase));
                    bool met = _unlocked.Contains(id);
                    Fit(Left, y, "REQUIRES " + (parent != null ? parent.Title : id), Paper.Body, met ? Paper.Ink : Paper.Red, Side.Left, 475f);
                    if (met)
                    {
                        Paper.Stroke(Body, Paper.Ink, 3f, new Vector2(1668f, y - 10f), new Vector2(1677f, y - 1f), new Vector2(1697f, y - 23f));
                    }
                    else
                    {
                        Paper.Stroke(Body, Paper.Red, 3f, new Vector2(1673f, y - 22f), new Vector2(1694f, y));
                        Paper.Stroke(Body, Paper.Red, 3f, new Vector2(1694f, y - 22f), new Vector2(1673f, y));
                    }
                }
            }

            if (owned)
            {
                Paper.Write(Body, Left, y + 47f, "IMPRINTED", Paper.Body, Paper.Ink, Side.Left);
            }
            else if (buyable)
            {
                _leaf.Add(_imprint = Act("Imprint", Left, y + 47f, "IMPRINT (" + skill.CookedEssenceCost + " COOKED)", Side.Left, Room, () => Imprint(skill)));
            }
            else
            {
                // The one that is missing stands crossed out above.
                string refusal = !HasParents(skill) && !IsBusy ? "LOCKED" : Compact(reason);
                y = Several(Left, y + 47f, refusal.Length > 0 ? refusal : "LOCKED", Paper.Body, Paper.Red, Room, Paper.LineHeight) - 47f;
            }

            DrawModifiers(y);
        }

        private static string Compact(string reason)
        {
            reason = (reason ?? string.Empty).ToUpperInvariant().TrimEnd('.');
            if (reason.Contains("UNRESOLVED") || reason.Contains("CLOSED"))
                return Pending;
            return reason == "NO CAMPAIGN IS LOADED" ? "NO CAMPAIGN LOADED" : reason;
        }

        private void DrawModifiers(float y)
        {
            Paper.Rule(Body, Left, y + 72f, Room);
            Fit(Left, y + 112f, "ACTIVE MODIFIERS (" + _unlocked.Count + "/" + _skills.Count + ")", Paper.Body, Paper.Grey, Side.Left, Room);
            const float pitch = 34f;
            float height = Mathf.Max(2f * pitch, Bottom - y - 122f);
            RectTransform list = Roll("Modifiers", 1168f, y + 122f, 544f, height);
            List<string> lines = new List<string>();
            if (_detail.Length > 0)
                lines.AddRange(Lines(Plain(_detail), Paper.Body, Room));
            int alarms = lines.Count;
            IReadOnlyList<string> sums = _service != null ? _service.SummarizeActiveModifiers(_mods) : new List<string>();
            foreach (string line in sums)
                lines.AddRange(Lines(Plain(line), Paper.Body, Room));
            if (sums.Count == 0)
                lines.Add("NONE");
            float end = 24f + pitch * (lines.Count - 1) + 10f;
            for (int i = 0; i < lines.Count; i++)
            {
                float at = 24f + pitch * i;
                Paper.Write(list, 12f, at, lines[i], Paper.Body, i < alarms ? Paper.Red : sums.Count == 0 ? Paper.Grey : Paper.Ink, Side.Left);
                // The gamepad scrolls by walking through them.
                if (end > height)
                    _leaf.Add(Paper.Zone(list, "Modifier" + i, 0f, at - 24f, 532f, pitch, 12f, at + 6f, Mathf.Min(Room, Writing.WidthOf(lines[i], Paper.Body)), null));
            }

            Paper.SetHeight(list, Mathf.Max(height, end));
        }

        // ---- Gamepad ----

        private static void Lead(InkButton from, InkButton up, InkButton down, InkButton left, InkButton right)
        {
            if (from != null)
                from.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = up, selectOnDown = down, selectOnLeft = left, selectOnRight = right };
        }

        private void Connect()
        {
            InkButton chosen, slip = _slips[Math.Max(0, Array.IndexOf(Branches, _branch))];
            _nodeZones.TryGetValue(_selected, out chosen);
            InkButton firstCook = _cook ?? _cookAll ?? CloseButton, toLeaf = _imprint ?? _leaf.FirstOrDefault() ?? slip;
            HideoutPerkDefinition last = _nodes.LastOrDefault();
            foreach (HideoutPerkDefinition skill in _nodes)
            {
                HideoutPerkDefinition parent = _nodes.Find(one => skill.PrerequisiteIds != null && skill.PrerequisiteIds.Contains(one.SkillId));
                bool lowest = skill == last;
                Lead(_nodeZones[skill.SkillId],
                    Zone(_nodes.LastOrDefault(one => one.Column == skill.Column && one.Row < skill.Row) ?? parent) ?? firstCook,
                    Zone(_nodes.FirstOrDefault(one => one.Column == skill.Column && one.Row > skill.Row)) ?? (lowest ? _purge ?? CloseButton : Zone(last)),
                    Zone(_nodes.LastOrDefault(one => one.Row == skill.Row && one.Column < skill.Column)) ?? (lowest ? _purge : null),
                    Zone(_nodes.FirstOrDefault(one => one.Row == skill.Row && one.Column > skill.Column)) ?? toLeaf);
            }

            Lead(_purge, Zone(last), CloseButton, null, Zone(last));
            for (int i = 0; i < _leaf.Count; i++)
            {
                InkButton one = _leaf[i];
                Lead(one, i > 0 ? _leaf[i - 1] : null, i + 1 < _leaf.Count ? _leaf[i + 1] : CloseButton,
                    one == _cookAll && _cook != null ? _cook : chosen, one == _cook && _cookAll != null ? _cookAll : slip);
            }

            for (int i = 0; i < _slips.Count; i++)
                Lead(_slips[i], i > 0 ? _slips[i - 1] : null, i + 1 < _slips.Count ? _slips[i + 1] : CloseButton, chosen, null);
            Lead(CloseButton, _leaf.LastOrDefault() ?? chosen, null, chosen, slip);
        }

        private InkButton Zone(HideoutPerkDefinition skill)
        {
            InkButton zone;
            return skill != null && _nodeZones.TryGetValue(skill.SkillId, out zone) ? zone : null;
        }

        // ---- Actions ----

        private void PickBranch(HideoutPerkBranch branch)
        {
            if (_branch == branch)
                return;
            _branch = branch;
            _purgeArmed = false;
            _selected = string.Empty;
            Say(string.Empty, true);
            DarkwoodAssetBridge.PlayTab();
            Refresh(true);
        }

        /// <summary>The first click shows it, the second one takes it.</summary>
        private void PickSkill(HideoutPerkDefinition skill)
        {
            _purgeArmed = false;
            string reason;
            CampaignProfile current = PluginServices.Coordinator?.CurrentProfile;
            if (IsSelected(skill) && current != null && PluginServices.OvenPerks != null && PluginServices.OvenPerks.CanUnlockSkill(current, skill.SkillId, out reason))
            {
                Imprint(skill);
                return;
            }

            if (!IsSelected(skill))
                Say(string.Empty, true);
            _selected = skill.SkillId;
            Refresh(true);
        }

        private void Say(string text, bool ok)
        {
            _detail = string.Empty;
            SetStatus(text, ok);
        }

        private void Run(Action<IRaidCoordinator> request, Func<CampaignProfile, int> probe, Func<int, string> success, string refused, Action sound)
        {
            _purgeArmed = false;
            IRaidCoordinator coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                int before = probe(coordinator.CurrentProfile);
                request(coordinator);
                int change = probe(coordinator.CurrentProfile) - before;
                if (change != 0)
                    sound();
                Say(change != 0 ? success(change) : string.IsNullOrEmpty(coordinator.LastError) ? refused : coordinator.LastError.ToUpperInvariant(), change != 0);
                Refresh(true);
            }
            catch (Exception ex)
            {
                string text = (refused + ": " + ex.Message).ToUpperInvariant();
                bool tooLong = Print.WidthOf(text, 1.5f, true) > 1500f;
                Say(tooLong ? refused : text, false);
                _detail = tooLong ? text : string.Empty;
                PluginServices.Diagnostics?.LogError("[Oven] Request failed: " + ex);
            }
        }

        private void Cook()
        {
            Run(one => one.RequestCookEssenceBatch(), Cooked, change => SovietUiStyle.Signed(change) + " COOKED ESSENCE", "OVEN REFUSED", DarkwoodAssetBridge.PlayCook);
        }

        private void CookAll()
        {
            Run(one => one.RequestCookAllEssence(), Cooked, change => SovietUiStyle.Signed(change) + " COOKED ESSENCE", "OVEN REFUSED", DarkwoodAssetBridge.PlayCook);
        }

        private void Purge()
        {
            if (!_purgeArmed)
            {
                _purgeArmed = true;
                Refresh(true);
                return;
            }

            Run(one => one.RequestPurgeSkills(), Cooked, change => "PURGED +" + change + " COOKED", "PURGE REFUSED", DarkwoodAssetBridge.PlayConfirm);
        }

        private void Imprint(HideoutPerkDefinition skill)
        {
            Run(one => one.RequestUnlockSkill(skill.SkillId), profile => PluginServices.OvenPerks != null && PluginServices.OvenPerks.IsSkillUnlocked(profile, skill.SkillId) ? 1 : 0,
                change => "IMPRINTED: " + skill.Title, "IMPRINT REFUSED", DarkwoodAssetBridge.PlayConfirm);
        }
    }
}
