using System;
using System.Collections.Generic;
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
    /// <summary>The Essence Oven styled after Darkwood's native leveling/skill screens with real perk icons and animated portrait.</summary>
    internal sealed class OvenPerkPanel
    {
        private const float Width = 1200f;
        private const float Height = 860f;
        private const float Inner = Width - 48f;
        private const float ColumnGap = 14f;
        private const float ColumnWidth = (Inner - 2f * ColumnGap) / 3f;
        private const float CardHeight = 176f;
        private const float PollSeconds = 0.25f;
        private const int MaxBatch = 3;
        private const string PortraitOnPath = "DialoguePortraits/oven_on";
        private const string PortraitOffPath = "DialoguePortraits/oven_off";

        private static readonly string[] Numerals = { "0", "I", "II", "III" };
        private static readonly HideoutPerkBranch[] Branches = { HideoutPerkBranch.Survivor, HideoutPerkBranch.Scavenger, HideoutPerkBranch.Engineer };

        private readonly GameObject _root;
        private readonly DarkwoodPortraitView _portrait;
        private readonly Text _raw;
        private readonly Text _cooked;
        private readonly Text _power;
        private readonly Text _cookText;
        private readonly Text _cookHint;
        private readonly UButton _cook;
        private readonly RectTransform _tree;
        private readonly HideoutFeedback _feedback;
        private readonly UButton _close;

        private string _shown;
        private float _nextPoll;

        internal OvenPerkPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("Oven", parent, new Vector2(Width, Height), "ESSENCE OVEN", string.Empty);
            _root = card.gameObject;
            _close = HideoutPower.CreateCloseButton(card, onClose);

            // Top banner: animated oven portrait + 3 stat plates + cooking strip.
            _portrait = DarkwoodPortraitView.Create(card, "Portrait", 24f, 64f, 128f, 96f);

            const float rightX = 166f;
            const float rightW = Width - 24f - rightX;
            const float statGap = 13f;
            float statW = (rightW - 2f * statGap) / 3f;
            _raw = CreateReadout(card, "Raw", rightX, statW);
            _cooked = CreateReadout(card, "Cooked", rightX + statW + statGap, statW);
            _power = CreateReadout(card, "Power", rightX + 2f * (statW + statGap), statW);

            var bar = SovietUiStyle.CreatePanel("Cooking", card, SovietUiStyle.SurfaceInset, false);
            SovietUiStyle.TopLeft(bar.rectTransform, rightX, 104f, rightW, 58f);
            SovietUiStyle.CreateFrame("Rule", bar.transform, SovietUiStyle.BorderMid);
            _cookText = SovietUiStyle.CreateHeading("Text", bar.transform, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_cookText, 10);
            SovietUiStyle.TopLeft(_cookText.rectTransform, 14f, 7f, rightW - 216f, 24f);
            _cookHint = SovietUiStyle.CreateText("Hint", bar.transform, string.Empty, 11, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_cookHint, 9);
            SovietUiStyle.TopLeft(_cookHint.rectTransform, 14f, 32f, rightW - 216f, 20f);
            _cook = SovietUiStyle.CreateButton("Cook", bar.transform, "COOK BATCH", 14, SovietUiStyle.Blood, SovietUiStyle.Bone, Cook, true);
            SovietUiStyle.TopLeft((RectTransform)_cook.transform, rightW - 192f, 9f, 180f, 40f);

            // 3x3 Perk Tree with Darkwood hand-drawn B&W skill icons.
            _tree = SovietUiStyle.NewRect("Tree", card);
            SovietUiStyle.TopLeft(_tree, 24f, 176f, Inner, 28f + 3f * CardHeight + 20f);

            _feedback = new HideoutFeedback(card, "Oven", 24f, 796f, Inner, 40f);
            _root.SetActive(false);
        }

        private static Text CreateReadout(RectTransform card, string name, float x, float width)
        {
            var plate = SovietUiStyle.CreatePanel(name, card, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(plate.rectTransform, x, 64f, width, 32f);
            SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.BorderDim);
            var text = SovietUiStyle.CreateHeading("Text", plate.transform, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.FitText(text, 10);
            SovietUiStyle.Stretch(text.rectTransform, 8f, 2f, 8f, 2f);
            return text;
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _cook.interactable ? _cook.gameObject : _close.gameObject; }
        }

        internal void Show()
        {
            if (!IsVisible)
            {
                _feedback.Clear();
                _root.SetActive(true);
            }
            Refresh(true);
        }

        internal void Hide()
        {
            _portrait.StopPortrait();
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
                _feedback.Set("OVEN UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Oven] Refresh failed: " + ex);
            }
        }

        private static int Raw(CampaignProfile profile)
        {
            return profile != null && profile.Hideout != null ? profile.Hideout.RawEssence : 0;
        }

        private static int Cooked(CampaignProfile profile)
        {
            return profile != null && profile.Hideout != null ? profile.Hideout.CookedEssence : 0;
        }

        private static int Rank(CampaignProfile profile, string branchId)
        {
            var service = PluginServices.OvenPerks;
            return profile != null && service != null ? service.GetPerkRank(profile, branchId) : 0;
        }

        private void Refresh(bool force)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            var profile = PluginServices.Coordinator?.CurrentProfile;
            var home = profile != null ? Home(profile) : null;
            int specimens = HideoutActionService.CountSpecimenEssence(home, PluginServices.Catalog);

            string signature = new StringBuilder().Append(profile != null ? profile.CampaignRevision : -1L).Append('/').Append(Raw(profile))
                .Append('/').Append(specimens).Append('/').Append(Cooked(profile)).Append('/').Append(HideoutPower.Fuel(profile)).Append('/').Append(HideoutPower.MaxFuel(profile))
                .Append(HideoutPower.IsOn(profile) ? '+' : '-').ToString();
            if (!force && signature == _shown)
                return;
            _shown = signature;

            bool on = HideoutPower.IsOn(profile);
            _portrait.ShowPortrait(on ? PortraitOnPath : PortraitOffPath);
            _raw.text = "SPECIMENS: +" + specimens + "  \u2022  RAW: " + Raw(profile);
            _cooked.text = "COOKED ESSENCE: " + Cooked(profile);
            _cooked.color = SovietUiStyle.Ember;
            _power.text = "GEN " + (on ? "ON" : "OFF") + " \u2022 " + HideoutPower.Fuel(profile) + "/" + HideoutPower.MaxFuel(profile) + " FUEL";
            _power.color = on ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright;
            FillCooking(profile, home);
            FillTree(profile);
            HideoutPower.KeepPadSelection(FirstSelected);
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

        private void FillCooking(CampaignProfile profile, HomeInventorySnapshot home)
        {
            var quote = profile != null ? PluginServices.HideoutActions?.QuoteCookEssenceBatch(profile, home) : null;
            int cost = quote != null ? quote.ResolvedFuelCost : HideoutPower.Cost(profile, HideoutPower.OvenBatchCost);
            int output = quote != null ? quote.EssenceOutput : 0;

            string refusal;
            if (output <= 0)
            {
                _cookText.text = "NEEDS GLOWING OR NIGHT MUSHROOMS, ODD MEAT, INSECTS, EGGS OR FISH";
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
                        if (count <= 0)
                            continue;
                        string name = PluginServices.Catalog?.FindItem(delta.TypeId)?.DisplayName ?? delta.TypeId;
                        parts.Add(count + "x " + name.ToUpperInvariant());
                    }
                    if (quote.EssenceCost > 0)
                        parts.Add(quote.EssenceCost + " RAW");
                }
                string inputText = parts.Count > 0 ? string.Join(" + ", parts.ToArray()) : output + " RAW";
                _cookText.text = "COOK " + inputText + " \u2192 +" + output + " COOKED (" + cost + " FUEL)";
                if (!HideoutPower.IsOn(profile))
                    refusal = "GENERATOR OFF \u2014 TURN IT ON FIRST";
                else if (HideoutPower.Fuel(profile) < cost)
                    refusal = "INSUFFICIENT FUEL \u2014 " + HideoutPower.Fuel(profile) + " OF " + cost + " IN THE TANK";
                else
                    refusal = HideoutPower.Refusal(quote);
            }
            _cookText.color = output > 0 ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            _cookHint.text = refusal ?? "SPECIMENS COOK BEFORE BANKED RAW. UP TO " + MaxBatch + " PER BATCH.";
            _cookHint.color = refusal != null ? SovietUiStyle.BloodBright : SovietUiStyle.Ash;
            _cook.interactable = refusal == null;
        }

        private void FillTree(CampaignProfile profile)
        {
            SovietUiStyle.Clear(_tree);
            var perks = PluginServices.OvenPerks?.GetAllPerks();
            if (perks == null || perks.Count == 0 || profile == null)
            {
                var empty = SovietUiStyle.CreateText("Empty", _tree, "\u2014 NO IMPRINTS KNOWN \u2014", 15, SovietUiStyle.Ash, TextAnchor.MiddleCenter, FontStyle.Bold);
                SovietUiStyle.Stretch(empty.rectTransform, 0f, 0f, 0f, 0f);
                return;
            }

            for (int column = 0; column < Branches.Length; column++)
            {
                float x = column * (ColumnWidth + ColumnGap);
                var heading = SovietUiStyle.CreateHeading("Branch", _tree, Branches[column].ToString().ToUpperInvariant(), 14, SovietUiStyle.Ember, TextAnchor.MiddleCenter);
                SovietUiStyle.TopLeft(heading.rectTransform, x, 0f, ColumnWidth, 24f);
                SovietUiStyle.CreateDivider(_tree, x, 25f, ColumnWidth, 1f, SovietUiStyle.BorderMid);
                foreach (var perk in perks)
                {
                    if (perk != null && perk.Branch == Branches[column] && perk.Rank >= 1 && perk.Rank <= 3)
                        AddPerkCard(profile, perk, x, 30f + (perk.Rank - 1) * (CardHeight + 10f));
                }
            }
        }

        private void AddPerkCard(CampaignProfile profile, HideoutPerkDefinition perk, float x, float y)
        {
            const float innerW = ColumnWidth - 20f;
            int rank = Rank(profile, perk.BranchId);
            bool owned = perk.Rank <= rank;
            bool next = perk.Rank == rank + 1;
            bool affordable = Cooked(profile) >= perk.CookedEssenceCost;

            var card = SovietUiStyle.CreatePanel("Perk", _tree, owned ? SovietUiStyle.Rgb(0x1E, 0x26, 0x1C) : SovietUiStyle.RowTint, false);
            SovietUiStyle.TopLeft(card.rectTransform, x, y, ColumnWidth, CardHeight);
            var border = SovietUiStyle.CreateFrame("Rule", card.transform, owned ? SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.7f) : next ? SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.65f) : SovietUiStyle.BorderMid);
            SovietUiStyle.Stretch(border.rectTransform, 1f, 1f, 1f, 1f);
            SovietUiStyle.CreateFrame("Outer", card.transform, SovietUiStyle.BorderDim);

            // Native Darkwood skill frame + hand-drawn B&W perk portrait.
            var skillBg = SovietUiStyle.CreatePanel("SkillFrame", card.transform, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(skillBg.rectTransform, 10f, 10f, 54f, 54f);
            var frameSprite = DarkwoodAssetBridge.SkillFrame;
            if (frameSprite != null)
            {
                skillBg.sprite = frameSprite;
                skillBg.color = Color.white;
            }
            var perkSprite = DarkwoodAssetBridge.GetPerkIcon(perk.Branch, perk.Rank);
            if (perkSprite != null)
            {
                var icon = SovietUiStyle.CreatePanel("Icon", skillBg.transform, owned || next ? Color.white : new Color(0.55f, 0.55f, 0.55f, 0.8f), false);
                icon.sprite = perkSprite;
                icon.preserveAspect = true;
                SovietUiStyle.Stretch(icon.rectTransform, 3f, 3f, 3f, 3f);
            }
            if (owned)
            {
                var overlaySprite = DarkwoodAssetBridge.SkillChosenOverlay;
                if (overlaySprite != null)
                {
                    var overlay = SovietUiStyle.CreatePanel("Chosen", skillBg.transform, SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.45f), false);
                    overlay.sprite = overlaySprite;
                    SovietUiStyle.Stretch(overlay.rectTransform, 0f, 0f, 0f, 0f);
                }
            }
            SovietUiStyle.CreateFrame("Outer", skillBg.transform, SovietUiStyle.BorderDim);

            var ink = owned || next ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            AddText(card.transform, (perk.Title ?? string.Empty).ToUpperInvariant(), 14, ink, FontStyle.Bold, TextAnchor.MiddleLeft, 74f, 10f, innerW - 64f, 22f);
            AddText(card.transform, "RANK " + Numerals[perk.Rank] + "  \u2022  " + perk.CookedEssenceCost + " COOKED", 11,
                next && !affordable ? SovietUiStyle.BloodBright : SovietUiStyle.Ash, FontStyle.Bold, TextAnchor.MiddleLeft, 74f, 32f, innerW - 64f, 18f);

            bool noted = !string.IsNullOrEmpty(perk.FutureNote);
            AddText(card.transform, perk.Description, 12, ink, FontStyle.Normal, TextAnchor.UpperLeft, 74f, 54f, innerW - 64f, noted ? 48f : 68f);
            if (noted)
                AddText(card.transform, perk.FutureNote, 11, SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.8f), FontStyle.Italic, TextAnchor.MiddleLeft, 74f, 104f, innerW - 64f, 22f);

            if (owned)
            {
                var badge = SovietUiStyle.CreatePanel("Imprinted", card.transform, SovietUiStyle.Rgb(0x1E, 0x26, 0x1C), false);
                SovietUiStyle.TopLeft(badge.rectTransform, 10f, 132f, innerW, 32f);
                SovietUiStyle.CreateFrame("Rule", badge.transform, SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.72f));
                AddText(badge.transform, "IMPRINTED", 12, SovietUiStyle.MossBright, FontStyle.Bold, TextAnchor.MiddleCenter, 6f, 2f, innerW - 12f, 28f);
                return;
            }
            if (!next)
            {
                AddText(card.transform, "LOCKED \u2014 RANK " + Numerals[perk.Rank - 1] + " FIRST", 12, SovietUiStyle.AshDim, FontStyle.Bold, TextAnchor.MiddleCenter, 10f, 132f, innerW, 32f);
                return;
            }

            string reason = null;
            bool allowed = affordable && PluginServices.OvenPerks.CanUnlockPerk(profile, perk.BranchId, perk.Rank, out reason);
            string label = !affordable ? "NEED " + perk.CookedEssenceCost + " COOKED"
                : allowed ? "IMPRINT"
                : string.IsNullOrEmpty(reason) ? "NOT POSSIBLE NOW" : reason.ToUpperInvariant();
            var imprint = SovietUiStyle.CreateButton("Imprint", card.transform, label, 13, allowed ? SovietUiStyle.Blood : SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => Imprint(perk), true);
            SovietUiStyle.TopLeft((RectTransform)imprint.transform, 10f, 132f, innerW, 32f);
            imprint.interactable = allowed;
        }

        private static void AddText(Transform parent, string content, int size, Color color, FontStyle style, TextAnchor anchor, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText("Text", parent, content, size, color, anchor, style);
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
        }

        private void Cook()
        {
            _feedback.Run(c => c.RequestCookEssenceBatch(), Cooked,
                change => SovietUiStyle.Signed(change) + " COOKED ESSENCE", "THE OVEN STAYED COLD", () => Refresh(true), DarkwoodAssetBridge.PlayCook);
        }

        private void Imprint(HideoutPerkDefinition perk)
        {
            _feedback.Run(c => c.RequestUnlockPerk(perk.BranchId, perk.Rank), p => Rank(p, perk.BranchId),
                change => "IMPRINTED: " + (perk.Title ?? string.Empty).ToUpperInvariant(), "IMPRINT REFUSED", () => Refresh(true), DarkwoodAssetBridge.PlayConfirm);
        }
    }
}
