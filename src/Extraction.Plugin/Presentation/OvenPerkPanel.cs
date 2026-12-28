using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The Essence Lab: specimen cooking, Cook All, Purge/Respec, and the 5-branch 46-skill DAG.</summary>
    internal sealed class OvenPerkPanel
    {
        private const float Width = 1420f;
        private const float Height = 940f;
        private const float Inner = Width - 48f;
        private const float GraphX = 24f;
        private const float GraphY = 200f;
        private const float GraphW = 924f;
        private const float GraphH = 676f;
        private const float InspectorX = 962f;
        private const float InspectorY = 200f;
        private const float InspectorW = 434f;
        private const float InspectorH = 676f;
        private const float NodeW = 268f;
        private const float NodeH = 98f;
        private const float ColPitch = 286f;
        private const float RowPitch = 128f;
        private const float GridOriginX = 52f;
        private const float GridOriginY = 30f;
        private const float PollSeconds = 0.25f;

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

        private readonly GameObject _root;
        private readonly Text _headerCount;
        private readonly RawImage _picture;
        private readonly Text _raw;
        private readonly Text _cooked;
        private readonly Text _power;
        private readonly Text _actives;
        private readonly Text _cookText;
        private readonly Text _cookHint;
        private readonly UButton _cook;
        private readonly UButton _cookAll;
        private readonly UButton _purge;
        private readonly Text _purgeLabel;
        private readonly UButton[] _tabButtons = new UButton[5];
        private readonly Text[] _tabLabels = new Text[5];
        private readonly Image[] _tabRules = new Image[5];
        private readonly RectTransform _graph;
        private readonly RectTransform _inspector;
        private readonly Text _summaryHeader;
        private readonly RectTransform _summaryList;
        private readonly HideoutFeedback _feedback;
        private readonly UButton _close;

        private HideoutPerkBranch _activeBranch = HideoutPerkBranch.Survivor;
        private string _selectedSkillId = string.Empty;
        private bool _purgeArmed;
        private string _shown;
        private float _nextPoll;

        internal OvenPerkPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("Oven", parent, new Vector2(Width, Height), "ESSENCE LAB", string.Empty);
            _root = card.gameObject;
            _close = HideoutPower.CreateCloseButton(card, onClose);

            _headerCount = SovietUiStyle.CreateHeading("HeaderCount", card, string.Empty, 14, SovietUiStyle.Ember, TextAnchor.MiddleRight);
            SovietUiStyle.Anchor(_headerCount.rectTransform, new Vector2(1f, 1f), new Vector2(-118f, -10f), new Vector2(220f, 34f));

            // Top strip: picture + 4 stat plates + cooking/purge bar.
            _picture = BuilderArt.AddImage(card, "essence_vat.png", 32f, 64f, 76f);

            const float rightX = 122f;
            const float rightW = Width - 24f - rightX;
            const float statGap = 10f;
            float statW = (rightW - 3f * statGap) / 4f;
            _raw = CreateReadout(card, "Raw", rightX, statW);
            _cooked = CreateReadout(card, "Cooked", rightX + (statW + statGap), statW);
            _power = CreateReadout(card, "Power", rightX + 2f * (statW + statGap), statW);
            _actives = CreateReadout(card, "Actives", rightX + 3f * (statW + statGap), statW);

            var bar = SovietUiStyle.CreatePanel("Cooking", card, SovietUiStyle.SurfaceInset, false);
            SovietUiStyle.TopLeft(bar.rectTransform, rightX, 98f, rightW, 46f);
            SovietUiStyle.CreateFrame("Rule", bar.transform, SovietUiStyle.BorderMid);
            _cookText = SovietUiStyle.CreateHeading("Text", bar.transform, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_cookText, 9);
            SovietUiStyle.TopLeft(_cookText.rectTransform, 12f, 4f, rightW - 504f, 20f);
            _cookHint = SovietUiStyle.CreateText("Hint", bar.transform, string.Empty, 10, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_cookHint, 8);
            SovietUiStyle.TopLeft(_cookHint.rectTransform, 12f, 24f, rightW - 504f, 18f);

            _cook = SovietUiStyle.CreateButton("Cook", bar.transform, "COOK BATCH", 12, SovietUiStyle.Blood, SovietUiStyle.Bone, Cook, true);
            SovietUiStyle.TopLeft((RectTransform)_cook.transform, rightW - 480f, 6f, 146f, 34f);

            _cookAll = SovietUiStyle.CreateButton("CookAll", bar.transform, "COOK ALL", 12, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, CookAll, true);
            SovietUiStyle.TopLeft((RectTransform)_cookAll.transform, rightW - 326f, 6f, 162f, 34f);

            _purge = SovietUiStyle.CreateButton("Purge", bar.transform, "PURGE (200 CR)", 11, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnPurgeClicked, true);
            SovietUiStyle.TopLeft((RectTransform)_purge.transform, rightW - 156f, 6f, 148f, 34f);
            _purgeLabel = _purge.GetComponentInChildren<Text>(true);

            // 5 Branch tabs.
            const float tabGap = 8f;
            float tabW = (Inner - 4f * tabGap) / 5f;
            for (int i = 0; i < Branches.Length; i++)
            {
                var branch = Branches[i];
                var btn = SovietUiStyle.CreateButton("Tab_" + BranchLabels[i], card, string.Empty, 13, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => SelectBranch(branch), false);
                SovietUiStyle.TopLeft((RectTransform)btn.transform, 24f + i * (tabW + tabGap), 156f, tabW, 36f);
                var rule = SovietUiStyle.CreateFrame("ActiveRule", btn.transform, SovietUiStyle.BorderMid);
                _tabButtons[i] = btn;
                _tabLabels[i] = btn.GetComponentInChildren<Text>(true);
                if (_tabLabels[i] != null)
                    SovietUiStyle.FitText(_tabLabels[i], 10);
                _tabRules[i] = rule;
            }

            // Left pane: branching graph.
            var graphPanel = SovietUiStyle.CreatePanel("GraphFrame", card, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(graphPanel.rectTransform, GraphX, GraphY, GraphW, GraphH);
            SovietUiStyle.CreateFrame("Rule", graphPanel.transform, SovietUiStyle.BorderMid);
            _graph = SovietUiStyle.NewRect("Graph", graphPanel.transform);
            SovietUiStyle.Stretch(_graph, 0f, 0f, 0f, 0f);

            // Right pane: inspector (top) + active modifiers summary (bottom).
            var inspectorPanel = SovietUiStyle.CreatePanel("InspectorFrame", card, SovietUiStyle.SurfaceInset, false);
            SovietUiStyle.TopLeft(inspectorPanel.rectTransform, InspectorX, InspectorY, InspectorW, 326f);
            SovietUiStyle.CreateFrame("Rule", inspectorPanel.transform, SovietUiStyle.BorderMid);
            _inspector = SovietUiStyle.NewRect("Inspector", inspectorPanel.transform);
            SovietUiStyle.Stretch(_inspector, 12f, 12f, 12f, 12f);

            var summaryPanel = SovietUiStyle.CreatePanel("SummaryFrame", card, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(summaryPanel.rectTransform, InspectorX, InspectorY + 338f, InspectorW, InspectorH - 338f);
            SovietUiStyle.CreateFrame("Rule", summaryPanel.transform, SovietUiStyle.BorderMid);
            _summaryHeader = SovietUiStyle.CreateHeading("Header", summaryPanel.transform, string.Empty, 12, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_summaryHeader.rectTransform, 12f, 8f, InspectorW - 24f, 22f);
            SovietUiStyle.CreateDivider(summaryPanel.transform, 12f, 32f, InspectorW - 24f, 1f, SovietUiStyle.BorderMid);
            _summaryList = SovietUiStyle.CreateScrollArea("SummaryList", summaryPanel.transform, 12f, 38f, InspectorW - 24f, InspectorH - 338f - 48f, 3f);

            _feedback = new HideoutFeedback(card, "Oven", 24f, 886f, Inner, 38f);
            _root.SetActive(false);
        }

        private static Text CreateReadout(RectTransform card, string name, float x, float width)
        {
            var plate = SovietUiStyle.CreatePanel(name, card, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(plate.rectTransform, x, 62f, width, 30f);
            SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.BorderDim);
            var text = SovietUiStyle.CreateHeading("Text", plate.transform, string.Empty, 12, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.Stretch(text.rectTransform, 6f, 2f, 6f, 2f);
            return text;
        }

        internal bool IsVisible => _root.activeSelf;

        internal GameObject FirstSelected => _cook.interactable ? _cook.gameObject : _close.gameObject;

        internal void Show()
        {
            if (!IsVisible)
            {
                _feedback.Clear();
                _purgeArmed = false;
                _root.SetActive(true);
            }
            Refresh(true);
        }

        internal void Hide()
        {
            _purgeArmed = false;
            _root.SetActive(false);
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
                _feedback.Set("ESSENCE LAB UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Oven] Refresh failed: " + ex);
            }
        }

        private void SelectBranch(HideoutPerkBranch branch)
        {
            if (_activeBranch == branch)
                return;
            _activeBranch = branch;
            _purgeArmed = false;
            _selectedSkillId = string.Empty;
            DarkwoodAssetBridge.PlayTab();
            Refresh(true);
        }

        private static int Raw(CampaignProfile profile) => profile != null && profile.Hideout != null ? profile.Hideout.RawEssence : 0;
        private static int Cooked(CampaignProfile profile) => profile != null && profile.Hideout != null ? profile.Hideout.CookedEssence : 0;

        private void Refresh(bool force)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            var profile = PluginServices.Coordinator?.CurrentProfile;
            var service = PluginServices.OvenPerks;
            var home = profile != null ? Home(profile) : null;
            int specimens = HideoutActionService.CountSpecimenEssence(home, PluginServices.Catalog);

            string signature = new StringBuilder()
                .Append(profile != null ? profile.CampaignRevision : -1L).Append('/')
                .Append(Raw(profile)).Append('/').Append(specimens).Append('/').Append(Cooked(profile)).Append('/')
                .Append(HideoutPower.Fuel(profile)).Append('/').Append(HideoutPower.MaxFuel(profile))
                .Append(HideoutPower.IsOn(profile) ? '+' : '-')
                .Append('/').Append((int)_activeBranch)
                .Append('/').Append(_selectedSkillId ?? string.Empty)
                .Append('/').Append(_purgeArmed ? 'P' : '_')
                .Append('/').Append(service != null ? service.GetUnlockedSkillCount(profile) : 0)
                .ToString();
            if (!force && signature == _shown)
                return;
            _shown = signature;

            var allSkills = service?.GetAllSkills() ?? new List<HideoutPerkDefinition>();
            var unlocked = service?.GetUnlockedSkillIds(profile) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var mods = service?.ResolveModifiers(profile) ?? HideoutPerkModifiers.Default;

            _headerCount.text = unlocked.Count + "/" + allSkills.Count + " IMPRINTED";

            bool on = HideoutPower.IsOn(profile);
            _picture.color = on ? Color.white : new Color(0.35f, 0.35f, 0.35f);
            _raw.text = "SPECIMENS: +" + specimens + "  \u2022  RAW: " + Raw(profile);
            _cooked.text = "COOKED: " + Cooked(profile);
            _cooked.color = SovietUiStyle.Ember;
            _power.text = "GEN " + (on ? "ON" : "OFF") + "  \u2022  " + HideoutPower.Fuel(profile) + "/" + HideoutPower.MaxFuel(profile) + " FUEL";
            _power.color = on ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright;
            _actives.text = "ACTIVES: "
                + (mods.ActiveAdrenalineUnlocked ? ModKeys.Tag(ModKey.Adrenaline) + " " : "")
                + (mods.ActiveThirdEyeUnlocked ? ModKeys.Tag(ModKey.ThirdEye) + " " : "")
                + (mods.ActiveScreamUnlocked ? ModKeys.Tag(ModKey.Scream) : "");
            if (!mods.ActiveAdrenalineUnlocked && !mods.ActiveThirdEyeUnlocked && !mods.ActiveScreamUnlocked)
                _actives.text = "ACTIVES: NONE";
            _actives.color = mods.ActiveAdrenalineUnlocked || mods.ActiveThirdEyeUnlocked || mods.ActiveScreamUnlocked
                ? SovietUiStyle.MossBright
                : SovietUiStyle.AshDim;

            FillCookingAndPurge(profile, home, service, mods);
            FillTabs(profile, allSkills, unlocked, service);

            var branchSkills = allSkills.Where(s => s.Branch == _activeBranch).OrderBy(s => s.Row).ThenBy(s => s.Column).ToList();
            EnsureSelectedSkill(profile, branchSkills, unlocked, service);
            FillGraph(profile, branchSkills, unlocked, service);
            FillInspector(profile, allSkills, unlocked, service);
            FillSummary(unlocked.Count, allSkills.Count, service, mods);
            HideoutPower.KeepPadSelection(FirstSelected);
        }

        private void EnsureSelectedSkill(CampaignProfile profile, List<HideoutPerkDefinition> branchSkills, HashSet<string> unlocked, Domain.Contracts.IOvenPerkService service)
        {
            if (branchSkills.Count == 0)
            {
                _selectedSkillId = string.Empty;
                return;
            }
            if (!string.IsNullOrEmpty(_selectedSkillId) && branchSkills.Any(s => string.Equals(s.SkillId, _selectedSkillId, StringComparison.OrdinalIgnoreCase)))
                return;

            string reason;
            var firstUnlockable = branchSkills.FirstOrDefault(s => !unlocked.Contains(s.SkillId) && service != null && service.CanUnlockSkill(profile, s.SkillId, out reason));
            var firstLockedNext = branchSkills.FirstOrDefault(s => !unlocked.Contains(s.SkillId));
            _selectedSkillId = (firstUnlockable ?? firstLockedNext ?? branchSkills[0]).SkillId;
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

        private void FillCookingAndPurge(CampaignProfile profile, HomeInventorySnapshot home, Domain.Contracts.IOvenPerkService service, HideoutPerkModifiers mods)
        {
            var actions = PluginServices.HideoutActions;
            var quote = profile != null && actions != null ? actions.QuoteCookEssenceBatch(profile, home) : null;
            var allQuote = profile != null && actions != null ? actions.QuoteCookAllEssence(profile, home) : null;
            var purgeQuote = profile != null && actions != null ? actions.QuotePurgeSkills(profile) : null;

            int maxBatch = service != null ? service.GetMaxCookBatch(profile) : OvenPerkService.MaxCookBatch;
            int cost = quote != null ? quote.ResolvedFuelCost : HideoutPower.Cost(profile, GeneratorFuelService.BaseOvenCookFuelCost);
            int output = quote != null ? quote.EssenceOutput : 0;

            string refusal;
            if (output <= 0)
            {
                _cookText.text = "NEEDS GLOWING/NIGHT MUSHROOMS, ODD MEAT, INSECTS, EGGS OR FISH";
                refusal = "NOTHING TO COOK";
            }
            else
            {
                var parts = new List<string>();
                if (quote != null)
                {
                    foreach (var delta in quote.MaterialDeltas)
                    {
                        int count = Math.Abs(delta.Amount);
                        if (count <= 0) continue;
                        string name = PluginServices.Catalog?.FindItem(delta.TypeId)?.DisplayName ?? delta.TypeId;
                        parts.Add(count + "x " + name.ToUpperInvariant());
                    }
                    if (quote.EssenceCost > 0)
                        parts.Add(quote.EssenceCost + " RAW");
                }
                string inputText = parts.Count > 0 ? string.Join(" + ", parts.ToArray()) : output + " RAW";
                _cookText.text = "COOK " + inputText + " \u2192 +" + output + " COOKED (" + cost + " FUEL)";
                refusal = !HideoutPower.IsOn(profile) ? "GEN OFF"
                    : HideoutPower.Fuel(profile) < cost ? "LOW FUEL (" + HideoutPower.Fuel(profile) + "/" + cost + ")"
                    : HideoutPower.Refusal(quote);
            }
            _cookText.color = output > 0 ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            string bonusTag = mods.BonusCookEssenceOutput > 0 ? "  \u2022  +" + mods.BonusCookEssenceOutput + " BONUS" : string.Empty;
            _cookHint.text = refusal ?? "BATCH MAX " + maxBatch + bonusTag + "  \u2022  SPOILING FIRST";
            _cookHint.color = refusal != null ? SovietUiStyle.BloodBright : SovietUiStyle.Ash;
            _cook.interactable = refusal == null;

            bool canCookAll = allQuote != null && allQuote.Allowed && allQuote.BatchCount > 0;
            var allLabel = _cookAll.GetComponentInChildren<Text>(true);
            if (allLabel != null)
                allLabel.text = canCookAll ? "COOK ALL (+" + allQuote.EssenceOutput + ")" : "COOK ALL";
            _cookAll.interactable = canCookAll;

            bool canPurge = purgeQuote != null && purgeQuote.Allowed;
            if (!canPurge)
                _purgeArmed = false;
            _purge.interactable = canPurge;
            if (_purgeLabel != null)
                _purgeLabel.text = _purgeArmed ? "CONFIRM PURGE" : "PURGE (" + OvenPerkService.PurgeSkillsCreditCost + " CR)";
            var purgeBg = _purge.GetComponent<Image>();
            if (purgeBg != null)
                purgeBg.color = _purgeArmed ? SovietUiStyle.Blood : SovietUiStyle.SurfaceRow;
        }

        private void FillTabs(CampaignProfile profile, IReadOnlyList<HideoutPerkDefinition> allSkills, HashSet<string> unlocked, Domain.Contracts.IOvenPerkService service)
        {
            for (int i = 0; i < Branches.Length; i++)
            {
                var branch = Branches[i];
                var branchNodes = allSkills.Where(s => s.Branch == branch).ToList();
                int owned = branchNodes.Count(s => unlocked.Contains(s.SkillId));
                string reason;
                bool hasAffordable = service != null && branchNodes.Any(s => !unlocked.Contains(s.SkillId) && service.CanUnlockSkill(profile, s.SkillId, out reason));
                bool active = branch == _activeBranch;

                if (_tabLabels[i] != null)
                {
                    _tabLabels[i].text = BranchLabels[i] + " (" + owned + "/" + branchNodes.Count + ")" + (hasAffordable ? " \u2022" : string.Empty);
                    _tabLabels[i].color = active ? SovietUiStyle.Bone : (hasAffordable ? SovietUiStyle.Ember : SovietUiStyle.Ash);
                }
                var img = _tabButtons[i].GetComponent<Image>();
                if (img != null)
                    img.color = active ? SovietUiStyle.Rgb(0x30, 0x16, 0x16) : SovietUiStyle.SurfaceRow;
                if (_tabRules[i] != null)
                    _tabRules[i].color = active ? SovietUiStyle.BloodBright : (hasAffordable ? SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.7f) : SovietUiStyle.BorderMid);
            }
        }

        private void FillGraph(CampaignProfile profile, List<HideoutPerkDefinition> branchSkills, HashSet<string> unlocked, Domain.Contracts.IOvenPerkService service)
        {
            SovietUiStyle.Clear(_graph);

            // Tier rail on left edge.
            for (int r = 0; r < 5; r++)
            {
                float ry = GridOriginY + r * RowPitch;
                var tierLabel = SovietUiStyle.CreateHeading("Tier" + (r + 1), _graph, Numerals[r + 1], 13, SovietUiStyle.AshDim, TextAnchor.MiddleCenter);
                SovietUiStyle.TopLeft(tierLabel.rectTransform, 10f, ry + (NodeH - 24f) * 0.5f, 30f, 24f);
            }

            var byId = branchSkills.ToDictionary(s => s.SkillId, StringComparer.OrdinalIgnoreCase);

            // Draw orthogonal connector lines BEFORE nodes so cards sit cleanly on top.
            foreach (var child in branchSkills)
            {
                if (child.PrerequisiteIds == null)
                    continue;
                Vector2 childTop = NodeCenterTop(child.Row, child.Column);
                bool childOwned = unlocked.Contains(child.SkillId);
                string reason;
                bool childOpen = service != null && service.CanUnlockSkill(profile, child.SkillId, out reason);

                foreach (var prereqId in child.PrerequisiteIds)
                {
                    if (!byId.TryGetValue(prereqId, out var parent))
                        continue;
                    Vector2 parentBot = NodeCenterBottom(parent.Row, parent.Column);
                    bool parentOwned = unlocked.Contains(parent.SkillId);
                    Color lineColor = parentOwned && childOwned ? SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.85f)
                        : parentOwned && childOpen ? SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.80f)
                        : parentOwned ? SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.45f)
                        : SovietUiStyle.Alpha(SovietUiStyle.BorderMid, 0.50f);

                    DrawOrthogonalLink(parentBot, childTop, lineColor);
                }
            }

            // Place node cards.
            foreach (var skill in branchSkills)
                AddNodeCard(profile, skill, unlocked, service);
        }

        private static Vector2 NodeCenterTop(int row, int col)
        {
            return new Vector2(GridOriginX + col * ColPitch + NodeW * 0.5f, GridOriginY + row * RowPitch);
        }

        private static Vector2 NodeCenterBottom(int row, int col)
        {
            return new Vector2(GridOriginX + col * ColPitch + NodeW * 0.5f, GridOriginY + row * RowPitch + NodeH);
        }

        private void DrawOrthogonalLink(Vector2 from, Vector2 to, Color color)
        {
            const float thickness = 3f;
            if (Mathf.Abs(from.x - to.x) < 1f)
            {
                AddSegment(from.x - thickness * 0.5f, from.y, thickness, Mathf.Max(thickness, to.y - from.y), color);
                return;
            }
            float midY = (from.y + to.y) * 0.5f;
            AddSegment(from.x - thickness * 0.5f, from.y, thickness, Mathf.Max(thickness, midY - from.y), color);
            float minX = Mathf.Min(from.x, to.x);
            float spanX = Mathf.Abs(to.x - from.x) + thickness;
            AddSegment(minX - thickness * 0.5f, midY - thickness * 0.5f, spanX, thickness, color);
            AddSegment(to.x - thickness * 0.5f, midY, thickness, Mathf.Max(thickness, to.y - midY), color);
        }

        private void AddSegment(float x, float y, float w, float h, Color color)
        {
            var seg = SovietUiStyle.CreatePanel("Link", _graph, color, false);
            SovietUiStyle.TopLeft(seg.rectTransform, x, y, w, h);
        }

        private void AddNodeCard(CampaignProfile profile, HideoutPerkDefinition skill, HashSet<string> unlocked, Domain.Contracts.IOvenPerkService service)
        {
            float x = GridOriginX + skill.Column * ColPitch;
            float y = GridOriginY + skill.Row * RowPitch;
            bool owned = unlocked.Contains(skill.SkillId);
            string reason = string.Empty;
            bool canUnlock = !owned && service != null && service.CanUnlockSkill(profile, skill.SkillId, out reason);
            bool prereqsMet = skill.PrerequisiteIds == null || skill.PrerequisiteIds.All(unlocked.Contains);
            bool selected = string.Equals(_selectedSkillId, skill.SkillId, StringComparison.OrdinalIgnoreCase);

            Color bg = owned ? SovietUiStyle.Rgb(0x1D, 0x28, 0x1B)
                : canUnlock ? SovietUiStyle.Rgb(0x27, 0x21, 0x18)
                : prereqsMet ? SovietUiStyle.SurfaceRow
                : SovietUiStyle.SurfaceInset;
            Color frameColor = selected ? SovietUiStyle.BloodBright
                : owned ? SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.80f)
                : canUnlock ? SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.85f)
                : prereqsMet ? SovietUiStyle.BorderLit
                : SovietUiStyle.BorderMid;

            var card = SovietUiStyle.CreatePanel("Node_" + skill.SkillId, _graph, bg, true);
            SovietUiStyle.TopLeft(card.rectTransform, x, y, NodeW, NodeH);
            if (selected)
            {
                var outer = SovietUiStyle.CreateFrame("SelOuter", card.transform, SovietUiStyle.BloodBright);
                SovietUiStyle.Stretch(outer.rectTransform, -2f, -2f, -2f, -2f);
            }
            var border = SovietUiStyle.CreateFrame("Rule", card.transform, frameColor);
            SovietUiStyle.Stretch(border.rectTransform, 0f, 0f, 0f, 0f);

            var btn = card.gameObject.AddComponent<UButton>();
            btn.transition = UnityEngine.UI.Selectable.Transition.None;
            btn.onClick.AddListener(() => OnNodeClicked(profile, skill));

            // Darkwood skill icon slot.
            var slot = SovietUiStyle.CreatePanel("SkillFrame", card.transform, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(slot.rectTransform, 8f, 20f, 58f, 58f);
            var frameSprite = DarkwoodAssetBridge.SkillFrame;
            if (frameSprite != null)
            {
                slot.sprite = frameSprite;
                slot.color = Color.white;
            }
            var iconSprite = DarkwoodAssetBridge.GetSkillIcon(skill.IconSpriteName);
            if (iconSprite != null)
            {
                var icon = SovietUiStyle.CreatePanel("Icon", slot.transform, owned || canUnlock || prereqsMet ? Color.white : new Color(0.45f, 0.45f, 0.45f, 0.72f), false);
                icon.sprite = iconSprite;
                icon.preserveAspect = true;
                SovietUiStyle.Stretch(icon.rectTransform, 3f, 3f, 3f, 3f);
            }
            if (owned && DarkwoodAssetBridge.SkillChosenOverlay != null)
            {
                var overlay = SovietUiStyle.CreatePanel("Chosen", slot.transform, SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.45f), false);
                overlay.sprite = DarkwoodAssetBridge.SkillChosenOverlay;
                SovietUiStyle.Stretch(overlay.rectTransform, 0f, 0f, 0f, 0f);
            }

            // Text stack.
            var titleInk = owned || canUnlock || prereqsMet ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            AddText(card.transform, skill.Title, 12, titleInk, FontStyle.Bold, TextAnchor.MiddleLeft, 74f, 10f, NodeW - 82f, 22f);

            string badge = !string.IsNullOrEmpty(skill.ActiveHotkey) ? " [" + skill.ActiveHotkey + "]" : skill.IsCapstone ? " \u2022 CAP" : string.Empty;
            string stateText = owned ? "IMPRINTED" + badge
                : canUnlock ? skill.CookedEssenceCost + " COOKED" + badge
                : prereqsMet ? "NEED " + skill.CookedEssenceCost + badge
                : "LOCKED" + badge;
            Color stateColor = owned ? SovietUiStyle.MossBright
                : canUnlock ? SovietUiStyle.Ember
                : prereqsMet ? SovietUiStyle.BloodBright
                : SovietUiStyle.AshDim;
            AddText(card.transform, stateText, 10, stateColor, FontStyle.Bold, TextAnchor.MiddleLeft, 74f, 34f, NodeW - 82f, 18f);

            AddText(card.transform, skill.ShortTag, 11, owned ? SovietUiStyle.Bone : (prereqsMet ? SovietUiStyle.Ash : SovietUiStyle.AshDim),
                FontStyle.Normal, TextAnchor.UpperLeft, 74f, 56f, NodeW - 82f, 34f);
        }

        private void OnNodeClicked(CampaignProfile profile, HideoutPerkDefinition skill)
        {
            _purgeArmed = false;
            var current = PluginServices.Coordinator?.CurrentProfile;
            bool wasSelected = string.Equals(_selectedSkillId, skill.SkillId, StringComparison.OrdinalIgnoreCase);
            _selectedSkillId = skill.SkillId;
            if (wasSelected)
            {
                string reason;
                if (current != null && PluginServices.OvenPerks != null && PluginServices.OvenPerks.CanUnlockSkill(current, skill.SkillId, out reason))
                {
                    Imprint(skill);
                    return;
                }
            }
            DarkwoodAssetBridge.PlayHover();
            Refresh(true);
        }

        private void FillInspector(CampaignProfile profile, IReadOnlyList<HideoutPerkDefinition> allSkills, HashSet<string> unlocked, Domain.Contracts.IOvenPerkService service)
        {
            SovietUiStyle.Clear(_inspector);
            var skill = allSkills.FirstOrDefault(s => string.Equals(s.SkillId, _selectedSkillId, StringComparison.OrdinalIgnoreCase));
            if (skill == null)
            {
                AddText(_inspector, "SELECT SKILL", 14, SovietUiStyle.Ash, FontStyle.Bold, TextAnchor.MiddleCenter, 0f, 120f, InspectorW - 24f, 30f);
                return;
            }

            const float w = InspectorW - 24f;
            bool owned = unlocked.Contains(skill.SkillId);
            string reason = string.Empty;
            bool canUnlock = !owned && service != null && service.CanUnlockSkill(profile, skill.SkillId, out reason);

            var slot = SovietUiStyle.CreatePanel("InspIconFrame", _inspector, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(slot.rectTransform, 0f, 0f, 72f, 72f);
            if (DarkwoodAssetBridge.SkillFrame != null)
            {
                slot.sprite = DarkwoodAssetBridge.SkillFrame;
                slot.color = Color.white;
            }
            var iconSprite = DarkwoodAssetBridge.GetSkillIcon(skill.IconSpriteName);
            if (iconSprite != null)
            {
                var icon = SovietUiStyle.CreatePanel("Icon", slot.transform, Color.white, false);
                icon.sprite = iconSprite;
                icon.preserveAspect = true;
                SovietUiStyle.Stretch(icon.rectTransform, 4f, 4f, 4f, 4f);
            }
            if (owned && DarkwoodAssetBridge.SkillChosenOverlay != null)
            {
                var overlay = SovietUiStyle.CreatePanel("Chosen", slot.transform, SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.45f), false);
                overlay.sprite = DarkwoodAssetBridge.SkillChosenOverlay;
                SovietUiStyle.Stretch(overlay.rectTransform, 0f, 0f, 0f, 0f);
            }

            AddText(_inspector, skill.Title, 17, SovietUiStyle.Bone, FontStyle.Bold, TextAnchor.MiddleLeft, 84f, 2f, w - 84f, 26f);
            string meta = skill.BranchDisplayName + "  \u2022  TIER " + Numerals[Mathf.Clamp(skill.Tier, 1, 5)];
            if (!string.IsNullOrEmpty(skill.ActiveHotkey))
                meta += "  \u2022  [" + skill.ActiveHotkey + "] ACTIVE";
            else if (skill.IsCapstone)
                meta += "  \u2022  CAPSTONE";
            AddText(_inspector, meta, 11, SovietUiStyle.Ember, FontStyle.Bold, TextAnchor.MiddleLeft, 84f, 28f, w - 84f, 20f);
            AddText(_inspector, skill.CookedEssenceCost + " COOKED ESSENCE", 12,
                owned ? SovietUiStyle.MossBright : (Cooked(profile) >= skill.CookedEssenceCost ? SovietUiStyle.Bone : SovietUiStyle.BloodBright),
                FontStyle.Bold, TextAnchor.MiddleLeft, 84f, 50f, w - 84f, 20f);

            SovietUiStyle.CreateDivider(_inspector, 0f, 84f, w, 1f, SovietUiStyle.BorderMid);
            AddText(_inspector, skill.Description, 14, SovietUiStyle.Bone, FontStyle.Normal, TextAnchor.UpperLeft, 0f, 96f, w, 78f);

            SovietUiStyle.CreateDivider(_inspector, 0f, 182f, w, 1f, SovietUiStyle.BorderMid);
            float reqY = 192f;
            if (skill.PrerequisiteIds == null || skill.PrerequisiteIds.Count == 0)
            {
                AddText(_inspector, "ROOT SKILL", 11, SovietUiStyle.Ash, FontStyle.Bold, TextAnchor.MiddleLeft, 0f, reqY, w, 22f);
            }
            else
            {
                foreach (var prereqId in skill.PrerequisiteIds)
                {
                    var prereq = allSkills.FirstOrDefault(s => string.Equals(s.SkillId, prereqId, StringComparison.OrdinalIgnoreCase));
                    bool met = unlocked.Contains(prereqId);
                    string label = "REQUIRES: " + (prereq != null ? prereq.Title : prereqId.ToUpperInvariant()) + (met ? " \u2713" : " \u2717");
                    AddText(_inspector, label, 11, met ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright, FontStyle.Bold, TextAnchor.MiddleLeft, 0f, reqY, w, 20f);
                    reqY += 20f;
                }
            }

            if (owned)
            {
                var badge = SovietUiStyle.CreatePanel("ImprintedPlate", _inspector, SovietUiStyle.Rgb(0x1D, 0x28, 0x1B), false);
                SovietUiStyle.TopLeft(badge.rectTransform, 0f, 256f, w, 42f);
                SovietUiStyle.CreateFrame("Rule", badge.transform, SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.80f));
                AddText(badge.transform, "IMPRINTED", 14, SovietUiStyle.MossBright, FontStyle.Bold, TextAnchor.MiddleCenter, 0f, 0f, w, 42f);
            }
            else
            {
                string btnLabel = canUnlock ? "IMPRINT (" + skill.CookedEssenceCost + " COOKED)"
                    : string.IsNullOrEmpty(reason) ? "LOCKED" : reason.ToUpperInvariant();
                var imprint = SovietUiStyle.CreateButton("Imprint", _inspector, btnLabel, 13,
                    canUnlock ? SovietUiStyle.Blood : SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => Imprint(skill), true);
                SovietUiStyle.TopLeft((RectTransform)imprint.transform, 0f, 256f, w, 42f);
                imprint.interactable = canUnlock;
            }
        }

        private void FillSummary(int ownedCount, int totalCount, Domain.Contracts.IOvenPerkService service, HideoutPerkModifiers mods)
        {
            _summaryHeader.text = "ACTIVE MODIFIERS (" + ownedCount + "/" + totalCount + ")";
            SovietUiStyle.Clear(_summaryList);
            var lines = service != null ? service.SummarizeActiveModifiers(mods) : new List<string>();
            if (lines.Count == 0)
            {
                var empty = SovietUiStyle.CreateText("None", _summaryList, "NONE", 12, SovietUiStyle.AshDim, TextAnchor.MiddleCenter, FontStyle.Bold);
                SovietUiStyle.TopLeft(empty.rectTransform, 0f, 8f, InspectorW - 44f, 24f);
                return;
            }

            for (int i = 0; i < lines.Count; i++)
            {
                var row = SovietUiStyle.CreatePanel("Mod" + i, _summaryList, i % 2 == 0 ? SovietUiStyle.RowTint : SovietUiStyle.SurfaceInset, false);
                var layout = row.gameObject.AddComponent<LayoutElement>();
                layout.preferredHeight = 22f;
                layout.minHeight = 22f;
                var txt = SovietUiStyle.CreateText("Text", row.transform, ModKeys.Skills(lines[i]), 11, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
                SovietUiStyle.FitText(txt, 9);
                SovietUiStyle.Stretch(txt.rectTransform, 8f, 1f, 8f, 1f);
            }
        }

        private static void AddText(Transform parent, string content, int size, Color color, FontStyle style, TextAnchor anchor, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText("Text", parent, ModKeys.Skills(content), size, color, anchor, style);
            SovietUiStyle.FitText(text, 8);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
        }

        private void Cook()
        {
            _purgeArmed = false;
            _feedback.Run(c => c.RequestCookEssenceBatch(), Cooked,
                change => SovietUiStyle.Signed(change) + " COOKED ESSENCE", "OVEN REFUSED", () => Refresh(true), DarkwoodAssetBridge.PlayCook);
        }

        private void CookAll()
        {
            _purgeArmed = false;
            _feedback.Run(c => c.RequestCookAllEssence(), Cooked,
                change => SovietUiStyle.Signed(change) + " COOKED ESSENCE", "OVEN REFUSED", () => Refresh(true), DarkwoodAssetBridge.PlayCook);
        }

        private void OnPurgeClicked()
        {
            if (!_purgeArmed)
            {
                _purgeArmed = true;
                Refresh(true);
                return;
            }
            _purgeArmed = false;
            _feedback.Run(c => c.RequestPurgeSkills(), Cooked,
                change => "PURGED +" + change + " COOKED", "PURGE REFUSED", () => Refresh(true), DarkwoodAssetBridge.PlayConfirm);
        }

        private void Imprint(HideoutPerkDefinition skill)
        {
            _purgeArmed = false;
            _feedback.Run(c => c.RequestUnlockSkill(skill.SkillId), p => PluginServices.OvenPerks != null && PluginServices.OvenPerks.IsSkillUnlocked(p, skill.SkillId) ? 1 : 0,
                change => "IMPRINTED: " + skill.Title, "IMPRINT REFUSED", () => Refresh(true), DarkwoodAssetBridge.PlayConfirm);
        }
    }
}
