using System;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The oven: cooks raw essence in batches and imprints perks for what comes out.</summary>
    internal sealed class OvenPerkPanel
    {
        private const float Width = 1240f;
        private const float Height = 886f;
        private const float Inner = Width - 80f;
        private const float ColumnGap = 16f;
        private const float ColumnWidth = (Inner - 2f * ColumnGap) / 3f;
        private const float CardHeight = 156f;
        private const float PollSeconds = 0.25f;
        private const int MaxBatch = 3;

        private static readonly string[] Numerals = { "0", "I", "II", "III" };
        private static readonly HideoutPerkBranch[] Branches = { HideoutPerkBranch.Survivor, HideoutPerkBranch.Scavenger, HideoutPerkBranch.Engineer };

        private readonly GameObject _root;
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

            _raw = CreateReadout(card, "Raw", 0);
            _cooked = CreateReadout(card, "Cooked", 1);
            _power = CreateReadout(card, "Power", 2);

            var bar = SovietUiStyle.CreatePanel("Cooking", card, SovietUiStyle.SurfaceInset, false);
            SovietUiStyle.TopLeft(bar.rectTransform, 40f, 152f, Inner, 98f);
            SovietUiStyle.CreateFrame("Rule", bar.transform, SovietUiStyle.BorderMid);
            _cookText = SovietUiStyle.CreateHeading("Text", bar.transform, string.Empty, 23, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_cookText, 14);
            SovietUiStyle.TopLeft(_cookText.rectTransform, 18f, 12f, Inner - 296f, 40f);
            _cookHint = SovietUiStyle.CreateText("Hint", bar.transform, string.Empty, 16, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_cookHint, 11);
            SovietUiStyle.TopLeft(_cookHint.rectTransform, 18f, 56f, Inner - 296f, 28f);
            _cook = SovietUiStyle.CreateButton("Cook", bar.transform, "[COOK BATCH]", 21, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, Cook);
            SovietUiStyle.TopLeft((RectTransform)_cook.transform, Inner - 258f, 20f, 240f, 58f);

            _tree = SovietUiStyle.NewRect("Tree", card);
            SovietUiStyle.TopLeft(_tree, 40f, 262f, Inner, 34f + 3f * CardHeight + 16f);

            _feedback = new HideoutFeedback(card, "Oven", 40f, 792f, Inner, 46f);
            _root.SetActive(false);
        }

        private static Text CreateReadout(RectTransform card, string name, int column)
        {
            var plate = SovietUiStyle.CreatePanel(name, card, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(plate.rectTransform, 40f + column * (ColumnWidth + ColumnGap), 98f, ColumnWidth, 42f);
            SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.BorderDim);
            var text = SovietUiStyle.CreateHeading("Text", plate.transform, string.Empty, 20, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.FitText(text, 12);
            SovietUiStyle.Stretch(text.rectTransform, 10f, 2f, 10f, 2f);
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
            _root.SetActive(false);
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh(true);
        }

        /// <summary>Follows essence and fuel that change without this panel.</summary>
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
                _nextPoll = Time.unscaledTime + 2f; // do not flood the log every frame
                _feedback.Set("OVEN UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Oven] Refresh failed: " + ex);
            }
        }

        // ---- contents --------------------------------------------------------------------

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

            // Rebuilding destroys the button under the pointer, so polling only does it when something changed.
            string signature = new StringBuilder().Append(profile != null ? profile.CampaignRevision : -1L).Append('/').Append(Raw(profile))
                .Append('/').Append(Cooked(profile)).Append('/').Append(HideoutPower.Fuel(profile)).Append('/').Append(HideoutPower.MaxFuel(profile))
                .Append(HideoutPower.IsOn(profile) ? '+' : '-').ToString();
            if (!force && signature == _shown)
                return;
            _shown = signature;

            bool on = HideoutPower.IsOn(profile);
            _raw.text = "RAW ESSENCE: " + Raw(profile);
            _cooked.text = "COOKED ESSENCE: " + Cooked(profile);
            _cooked.color = SovietUiStyle.Ember;
            _power.text = "GENERATOR " + (on ? "ON" : "OFF") + " \u2014 " + HideoutPower.Fuel(profile) + " / " + HideoutPower.MaxFuel(profile) + " FUEL";
            _power.color = on ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright;
            FillCooking(profile);
            FillTree(profile);
            HideoutPower.KeepPadSelection(FirstSelected);
        }

        /// <summary>The exact result of the next batch stands here before anything can be confirmed.</summary>
        private void FillCooking(CampaignProfile profile)
        {
            var service = PluginServices.OvenPerks;
            int batch = profile == null ? 0 : service != null ? service.GetCookBatchCount(profile) : Math.Min(MaxBatch, Raw(profile));
            var quote = profile != null ? PluginServices.HideoutActions?.QuoteCookEssenceBatch(profile) : null;
            int cost = quote != null && quote.Allowed ? quote.ResolvedFuelCost : HideoutPower.Cost(profile, HideoutPower.OvenBatchCost);

            string refusal;
            if (batch <= 0)
            {
                _cookText.text = "NO RAW ESSENCE \u2014 EXTRACT FROM RAIDS TO HARVEST (MAX 4/RAID)";
                refusal = "NOTHING TO COOK";
            }
            else
            {
                int output = quote != null && quote.Allowed && quote.EssenceOutput > 0 ? quote.EssenceOutput : batch;
                _cookText.text = "COOK " + batch + " RAW -> +" + output + " COOKED ESSENCE (" + cost + " FUEL)";
                if (!HideoutPower.IsOn(profile))
                    refusal = "GENERATOR OFF \u2014 TURN IT ON FIRST";
                else if (HideoutPower.Fuel(profile) < cost)
                    refusal = "INSUFFICIENT FUEL \u2014 " + HideoutPower.Fuel(profile) + " OF " + cost + " IN THE TANK";
                else
                    refusal = HideoutPower.Refusal(quote);
            }
            _cookText.color = batch > 0 ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            _cookHint.text = refusal ?? "UP TO " + MaxBatch + " RAW PER BATCH. THE FUEL COST IS PER BATCH.";
            _cookHint.color = refusal != null ? SovietUiStyle.BloodBright : SovietUiStyle.Ash;
            _cook.interactable = refusal == null;
        }

        private void FillTree(CampaignProfile profile)
        {
            SovietUiStyle.Clear(_tree);
            var perks = PluginServices.OvenPerks?.GetAllPerks();
            if (perks == null || perks.Count == 0 || profile == null)
            {
                var empty = SovietUiStyle.CreateText("Empty", _tree, "\u2014 NO IMPRINTS KNOWN \u2014", 20, SovietUiStyle.Ash, TextAnchor.MiddleCenter, FontStyle.Bold);
                SovietUiStyle.Stretch(empty.rectTransform, 0f, 0f, 0f, 0f);
                return;
            }

            for (int column = 0; column < Branches.Length; column++)
            {
                float x = column * (ColumnWidth + ColumnGap);
                var heading = SovietUiStyle.CreateHeading("Branch", _tree, Branches[column].ToString().ToUpperInvariant(), 21, SovietUiStyle.Ember, TextAnchor.MiddleCenter);
                SovietUiStyle.TopLeft(heading.rectTransform, x, 0f, ColumnWidth, 28f);
                SovietUiStyle.CreateDivider(_tree, x, 29f, ColumnWidth, 1f, SovietUiStyle.BorderMid);
                foreach (var perk in perks)
                {
                    if (perk != null && perk.Branch == Branches[column] && perk.Rank >= 1 && perk.Rank <= 3)
                        AddPerkCard(profile, perk, x, 34f + (perk.Rank - 1) * (CardHeight + 8f));
                }
            }
        }

        private void AddPerkCard(CampaignProfile profile, HideoutPerkDefinition perk, float x, float y)
        {
            const float inner = ColumnWidth - 28f;
            int rank = Rank(profile, perk.BranchId);
            bool owned = perk.Rank <= rank;
            bool next = perk.Rank == rank + 1;
            bool affordable = Cooked(profile) >= perk.CookedEssenceCost;

            var card = SovietUiStyle.CreatePanel("Perk", _tree, owned ? SovietUiStyle.Alpha(SovietUiStyle.Moss, 0.5f) : SovietUiStyle.RowTint, false);
            SovietUiStyle.TopLeft(card.rectTransform, x, y, ColumnWidth, CardHeight);
            SovietUiStyle.CreateFrame("Rule", card.transform, SovietUiStyle.Alpha(owned ? SovietUiStyle.MossBright : next ? SovietUiStyle.Ember : SovietUiStyle.BorderDim, 0.6f));

            var ink = owned || next ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            AddText(card.transform, (perk.Title ?? string.Empty).ToUpperInvariant(), 18, ink, FontStyle.Bold, TextAnchor.MiddleLeft, 14f, 7f, inner - 134f, 26f);
            AddText(card.transform, "RANK " + Numerals[perk.Rank] + "  " + perk.CookedEssenceCost + " COOKED", 14,
                next && !affordable ? SovietUiStyle.BloodBright : SovietUiStyle.Ash, FontStyle.Bold, TextAnchor.MiddleRight, 14f + inner - 130f, 7f, 130f, 26f);
            bool noted = !string.IsNullOrEmpty(perk.FutureNote);
            AddText(card.transform, perk.Description, 15, ink, FontStyle.Normal, TextAnchor.UpperLeft, 14f, 36f, inner, noted ? 42f : 68f);
            if (noted)
                AddText(card.transform, perk.FutureNote, 13, SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.75f), FontStyle.Italic, TextAnchor.MiddleLeft, 14f, 79f, inner, 28f);

            if (owned)
            {
                var badge = SovietUiStyle.CreatePanel("Imprinted", card.transform, SovietUiStyle.Moss, false);
                SovietUiStyle.TopLeft(badge.rectTransform, 14f, 110f, inner, 36f);
                SovietUiStyle.CreateFrame("Rule", badge.transform, SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.7f));
                AddText(badge.transform, "IMPRINTED", 17, SovietUiStyle.MossBright, FontStyle.Bold, TextAnchor.MiddleCenter, 6f, 2f, inner - 12f, 32f);
                return;
            }
            if (!next)
            {
                AddText(card.transform, "LOCKED \u2014 RANK " + Numerals[perk.Rank - 1] + " FIRST", 16, SovietUiStyle.Ash, FontStyle.Bold, TextAnchor.MiddleCenter, 14f, 110f, inner, 36f);
                return;
            }

            string reason = null;
            bool allowed = affordable && PluginServices.OvenPerks.CanUnlockPerk(profile, perk.BranchId, perk.Rank, out reason);
            string label = !affordable ? "NEED " + perk.CookedEssenceCost + " COOKED"
                : allowed ? "[IMPRINT]"
                : string.IsNullOrEmpty(reason) ? "NOT POSSIBLE NOW" : reason.ToUpperInvariant();
            var imprint = SovietUiStyle.CreateButton("Imprint", card.transform, label, 17, allowed ? SovietUiStyle.EmberDeep : SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => Imprint(perk));
            SovietUiStyle.TopLeft((RectTransform)imprint.transform, 14f, 110f, inner, 36f);
            imprint.interactable = allowed;
        }

        private static void AddText(Transform parent, string content, int size, Color color, FontStyle style, TextAnchor anchor, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText("Text", parent, content, size, color, anchor, style);
            SovietUiStyle.FitText(text, 10);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
        }

        // ---- actions ---------------------------------------------------------------------

        private void Cook()
        {
            _feedback.Run(c => c.RequestCookEssenceBatch(), Cooked,
                change => SovietUiStyle.Signed(change) + " COOKED ESSENCE", "THE OVEN STAYED COLD", () => Refresh(true));
        }

        private void Imprint(HideoutPerkDefinition perk)
        {
            _feedback.Run(c => c.RequestUnlockPerk(perk.BranchId, perk.Rank), p => Rank(p, perk.BranchId),
                change => "IMPRINTED: " + (perk.Title ?? string.Empty).ToUpperInvariant(), "IMPRINT REFUSED", () => Refresh(true));
        }
    }
}
