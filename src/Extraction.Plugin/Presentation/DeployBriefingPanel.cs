using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Sector briefing and carried gear check styled after Darkwood's dark monochrome panels.</summary>
    internal sealed class DeployBriefingPanel
    {
        private const float Width = 1260f;
        private const float Height = 900f;
        private const float Inner = Width - 48f;
        private const float StripGap = 10f;
        private const int ContractLines = 7;
        private const float KitTop = 230f;
        private const float KitHeight = 296f;
        private const float KitHeightUnderSiege = 236f;
        private const float ConditionsHeight = 130f;
        private const float ConditionsHeightAboveEntry = 108f;
        private const int NoSlot = -1;
        private const int MissingItemsShown = 4;
        private const string InsuranceVoidNote = "VOID IF ABANDONED OR GAME CLOSED";
        private const string BaseInvalidPrefix = "BASE INVALID:";
        private const string ForestLocked = "HIDEOUT UNDER THREAT \u2014 DEFEND FIRST";

        private sealed class SectorCard
        {
            internal string SectorId;
            internal UButton Button;
            internal Text Name;
            internal Text Threat;
            internal Text Condition;
            internal Text Detail;
            internal GameObject Lock;
        }

        private readonly GameObject _root;
        private readonly RectTransform _strip;
        private readonly List<SectorCard> _sectorCards = new List<SectorCard>();
        private readonly Text _sector;
        private readonly Text _conditions;
        private readonly Text _entry;
        private readonly Text _exits;
        private readonly Text _vault;
        private readonly Text _case;
        private readonly Text[] _contracts = new Text[ContractLines];
        private readonly Text _kitValue;
        private readonly Text _liquidity;
        private readonly Text _status;
        private readonly RectTransform _kit;
        private readonly GameObject _overflowBar;
        private readonly Text _overflowText;
        private readonly UButton _overflow;
        private readonly UButton _recovery;
        private readonly UButton _deploy;
        private readonly Text _heat;
        private readonly Text _heatNote;
        private readonly RectTransform _heatBar;
        private readonly Image _heatRule;
        private readonly UButton _defend;
        private string _sectorId;
        private bool _siegePending;
        /// <summary>Empty while the openings of the hideout comply. Set by FillHeat.</summary>
        private string _baseProblem = string.Empty;
        private readonly UButton[] _presetEquip = new UButton[CampaignProfile.LoadoutPresetSlots];
        private readonly UButton[] _presetSave = new UButton[CampaignProfile.LoadoutPresetSlots];
        /// <summary>The preset whose next EQUIP click accepts missing items.</summary>
        private int _partialSlot = NoSlot;
        private readonly UButton _insure;
        private readonly Text _insureNote;
        /// <summary>The terms on screen. The fee sent with a deployment is always the one shown here.</summary>
        private InsuranceQuote _quote = new InsuranceQuote();
        private readonly Text[] _areas = new Text[6];
        private readonly UButton _base;
        private bool _insureGear;
        /// <summary>The overflow bar currently offers an insurance return instead of the overflow.</summary>
        private bool _insuranceReady;

        internal DeployBriefingPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("DeployBriefing", parent, new Vector2(Width, Height), "MAP & DEPLOY", string.Empty);
            _root = card.gameObject;

            _strip = SovietUiStyle.TopLeft(SovietUiStyle.NewRect("Sectors", card), 24f, 64f, Inner, 86f);

            // Left column: selected sector map and details.
            var map = SovietUiStyle.CreatePanel("Map", card, Color.white, false);
            map.sprite = SovietUiStyle.MapSprite;
            SovietUiStyle.TopLeft(map.rectTransform, 24f, 162f, 186f, 186f);
            SovietUiStyle.CreateFrame("Rule", map.transform, SovietUiStyle.BorderDim);

            _base = SovietUiStyle.CreateButton("Base", card, string.Empty, 12, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, OnBase);
            SovietUiStyle.TopLeft((RectTransform)_base.transform, 28f, 314f, 178f, 30f);

            _sector = SovietUiStyle.CreateHeading("Sector", card, string.Empty, 18, SovietUiStyle.Bone, TextAnchor.UpperLeft);
            SovietUiStyle.FitText(_sector, 13);
            SovietUiStyle.TopLeft(_sector.rectTransform, 224f, 162f, 312f, 52f);
            _conditions = SovietUiStyle.CreateText("Conditions", card, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.FitText(_conditions, 9);
            _conditions.lineSpacing = 1.18f;
            SovietUiStyle.TopLeft(_conditions.rectTransform, 224f, 218f, 312f, ConditionsHeight);
            _entry = SovietUiStyle.CreateText("EntryKey", card, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_entry, 9);
            SovietUiStyle.TopLeft(_entry.rectTransform, 224f, 328f, 312f, 20f);

            _exits = SovietUiStyle.CreateText("Exits", card, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_exits, 10);
            SovietUiStyle.TopLeft(_exits.rectTransform, 24f, 360f, 512f, 58f);
            _vault = SovietUiStyle.CreateText("Vault", card, string.Empty, 12, SovietUiStyle.Ember, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_vault, 10);
            SovietUiStyle.TopLeft(_vault.rectTransform, 24f, 424f, 512f, 50f);

            for (int i = 0; i < _areas.Length; i++)
            {
                _areas[i] = SovietUiStyle.CreateText("Area" + i, card, string.Empty, 12, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
                SovietUiStyle.FitText(_areas[i], 8);
                SovietUiStyle.TopLeft(_areas[i].rectTransform, 24f + i % 2 * 260f, 470f + i / 2 * 21f, 252f, 20f);
            }

            var contractHeading = SovietUiStyle.CreateHeading("ContractHeading", card, "ACTIVE CONTRACTS", 13, SovietUiStyle.Ember, TextAnchor.UpperLeft);
            SovietUiStyle.TopLeft(contractHeading.rectTransform, 24f, 548f, 512f, 24f);
            for (int i = 0; i < ContractLines; i++)
            {
                _contracts[i] = SovietUiStyle.CreateText("Contract" + i, card, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Normal);
                SovietUiStyle.FitText(_contracts[i], 10);
                SovietUiStyle.TopLeft(_contracts[i].rectTransform, 24f, 574f + i * 23f, 512f, 22f);
            }

            // Right column: carried gear with native Darkwood item slots + heat gauge.
            var heading = SovietUiStyle.CreateHeading("KitHeading", card, "CARRIED GEAR \u2014 LOST ON DEATH", 14, SovietUiStyle.BloodBright, TextAnchor.UpperLeft);
            SovietUiStyle.FitText(heading, 11);
            SovietUiStyle.TopLeft(heading.rectTransform, 556f, 162f, 680f, 24f);
            const float presetGap = 10f;
            const float presetSaveWidth = 54f;
            float presetWidth = (680f - presetGap * (_presetEquip.Length - 1)) / _presetEquip.Length;
            for (int i = 0; i < _presetEquip.Length; i++)
            {
                int slot = i;
                float x = 556f + i * (presetWidth + presetGap);
                _presetEquip[i] = SovietUiStyle.CreateButton("PresetEquip" + i, card, string.Empty, 13, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => OnEquipPreset(slot));
                SovietUiStyle.TopLeft((RectTransform)_presetEquip[i].transform, x, 190f, presetWidth - presetSaveWidth - 4f, 36f);
                _presetSave[i] = SovietUiStyle.CreateButton("PresetSave" + i, card, "SAVE", 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => OnSavePreset(slot));
                SovietUiStyle.TopLeft((RectTransform)_presetSave[i].transform, x + presetWidth - presetSaveWidth, 190f, presetSaveWidth, 36f);
            }
            _kit = SovietUiStyle.CreateScrollArea("Kit", card, 556f, KitTop, 680f, KitHeight, 2f);

            _defend = SovietUiStyle.CreateButton("Defend", card, string.Empty, 15, SovietUiStyle.Blood, SovietUiStyle.Bone, OnDefend);
            SovietUiStyle.TopLeft((RectTransform)_defend.transform, 556f, 474f, 680f, 50f);
            _defend.gameObject.SetActive(false);

            _heat = SovietUiStyle.CreateHeading("Heat", card, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_heat, 11);
            SovietUiStyle.TopLeft(_heat.rectTransform, 556f, 534f, 280f, 22f);
            _heatNote = SovietUiStyle.CreateText("HeatNote", card, string.Empty, 12, SovietUiStyle.Ember, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(_heatNote, 10);
            SovietUiStyle.TopLeft(_heatNote.rectTransform, 846f, 534f, 390f, 22f);
            _heatBar = SovietUiStyle.CreateProgressBar("HeatBar", card, BarStyle.Crimson);
            SovietUiStyle.TopLeft(_heatBar, 556f, 558f, 680f, 18f);
            _heatRule = _heatBar.Find("Rule").GetComponent<Image>();

            _kitValue = SovietUiStyle.CreateText("KitValue", card, string.Empty, 15, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_kitValue, 11);
            SovietUiStyle.TopLeft(_kitValue.rectTransform, 556f, 586f, 370f, 26f);
            _liquidity = SovietUiStyle.CreateText("Liquidity", card, string.Empty, 12, SovietUiStyle.Ash, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.FitText(_liquidity, 10);
            SovietUiStyle.TopLeft(_liquidity.rectTransform, 556f, 614f, 370f, 58f);
            _insure = SovietUiStyle.CreateButton("Insure", card, string.Empty, 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnToggleInsurance);
            SovietUiStyle.TopLeft((RectTransform)_insure.transform, 936f, 586f, 300f, 40f);
            _insureNote = SovietUiStyle.CreateText("InsureNote", card, string.Empty, 11, SovietUiStyle.Ash, TextAnchor.UpperCenter, FontStyle.Bold);
            SovietUiStyle.FitText(_insureNote, 9);
            SovietUiStyle.TopLeft(_insureNote.rectTransform, 936f, 630f, 300f, 34f);

            // Overflow bar.
            var overflowBar = SovietUiStyle.CreatePanel("Overflow", card, SovietUiStyle.EmberDeep, false);
            SovietUiStyle.TopLeft(overflowBar.rectTransform, 24f, 696f, Inner, 46f);
            SovietUiStyle.CreateFrame("Rule", overflowBar.transform, SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.72f));
            _overflowBar = overflowBar.gameObject;
            _overflowText = SovietUiStyle.CreateText("Text", overflowBar.transform, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_overflowText, 10);
            SovietUiStyle.TopLeft(_overflowText.rectTransform, 14f, 2f, 920f, 42f);
            _overflow = SovietUiStyle.CreateButton("Claim", overflowBar.transform, string.Empty, 13, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnClaimBar);
            SovietUiStyle.TopLeft((RectTransform)_overflow.transform, 956f, 6f, 242f, 34f);

            // Action row.
            _case = SovietUiStyle.CreateText("SecureCase", card, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_case, 10);
            SovietUiStyle.TopLeft(_case.rectTransform, 24f, 758f, 250f, 48f);
            var openCase = SovietUiStyle.CreateButton("OpenCase", card, "SECURE CASE", 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnOpenCase);
            SovietUiStyle.TopLeft((RectTransform)openCase.transform, 284f, 758f, 210f, 48f);

            _recovery = SovietUiStyle.CreateButton("Recovery", card, "RECOVERY KIT", 14, SovietUiStyle.Moss, SovietUiStyle.Bone, OnRecovery);
            SovietUiStyle.TopLeft((RectTransform)_recovery.transform, 556f, 758f, 300f, 48f);
            _deploy = SovietUiStyle.CreateButton("Deploy", card, "DEPLOY", 16, SovietUiStyle.Blood, SovietUiStyle.Bone, OnDeploy);
            SovietUiStyle.TopLeft((RectTransform)_deploy.transform, 870f, 758f, 366f, 48f);

            _status = SovietUiStyle.CreateText("Status", card, string.Empty, 13, SovietUiStyle.BloodBright, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.AddOutline(_status);
            SovietUiStyle.FitText(_status, 10);
            SovietUiStyle.TopLeft(_status.rectTransform, 24f, 824f, 1040f, 42f);
            var close = SovietUiStyle.CreateButton("Close", card, "CLOSE", 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, onClose);
            SovietUiStyle.TopLeft((RectTransform)close.transform, Width - 174f, 824f, 150f, 40f);
            _root.SetActive(false);
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return (_siegePending ? _defend : _deploy).gameObject; }
        }

        internal void Show(CampaignProfile profile, RaidDefinition raid, RecoveryEligibilityResult recovery)
        {
            _status.text = string.Empty;
            _partialSlot = NoSlot;
            // A refused deployment shows the panel again while it is open; that must not drop the insurance silently.
            if (!IsVisible)
                _insureGear = false;
            _root.SetActive(true);
            Fill(profile, SelectedRaid() ?? raid ?? new RaidDefinition(), recovery ?? new RecoveryEligibilityResult());
        }

        internal void Hide()
        {
            _partialSlot = NoSlot;
            _insureGear = false;
            _root.SetActive(false);
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                RefreshFromServices();
        }

        private static RaidDefinition SelectedRaid()
        {
            string selected = PluginServices.Coordinator?.SelectedSectorId;
            return string.IsNullOrEmpty(selected) ? null : PluginServices.Catalog?.FindRaid(selected);
        }

        private void Fill(CampaignProfile profile, RaidDefinition raid, RecoveryEligibilityResult recovery)
        {
            _sectorId = raid.SectorId;
            _sector.text = raid.DisplayName;
            // The same roll the deployment makes, so what is shown here is what will be played.
            var condition = RaidConditionService.RollForSector(profile, raid.SectorId);
            raid = RaidConditionService.ApplyToRaid(raid, condition);
            _conditions.text = OverviewText(profile, raid, condition);
            FillEntryKey(profile, raid);
            if (raid.IsBase)
                FillBase(profile, raid);
            else
                FillAreas(profile, raid);
            FillBaseButton(profile, raid);
            _exits.text = ExitText(raid, profile);
            _vault.text = VaultText(raid) + MissingText(profile, raid);
            _case.text = "SECURE CASE: " + SecurePouchPanel.UsedSlots(profile?.SecurePouch) + "/" + SecurePouchPanel.PlannedCapacity(profile) + " SLOTS";
            FillSectors(profile);
            FillContracts(profile);

            FillClaimBar(profile);
            FillHeat(profile, raid);
            FillInsurance(profile);

            SovietUiStyle.Clear(_kit);
            int total = 0;
            int count = 0;
            var home = profile != null ? profile.HomeInventory : null;
            if (home != null)
            {
                count += AddItems("HOTBAR", home.Hotbar, ref total);
                count += AddItems("CARRIED", home.PlayerInventory, ref total);
            }
            if (count == 0)
                AddLine(null, string.Empty, "\u2014 NOTHING EQUIPPED \u2014", string.Empty, SovietUiStyle.BloodBright);

            _kitValue.text = "GEAR AT RISK: " + total + " CR";
            var liquidity = new StringBuilder();
            liquidity.Append("CREDITS ").Append(recovery.AvailableCredits)
                .Append(" + GEAR ").Append(recovery.LiquidatableValue)
                .Append(" = ").Append(recovery.CombinedLiquidity).Append(" CR");
            if (recovery.Eligible)
                liquidity.Append("\nBELOW ").Append(recovery.Threshold).Append(" CR: FREE RECOVERY KIT AVAILABLE.");
            else if (!string.IsNullOrEmpty(recovery.Reason))
                liquidity.Append("\nRECOVERY KIT: ").Append(recovery.Reason);
            _liquidity.text = liquidity.ToString();

            _recovery.interactable = recovery.Eligible;
            _deploy.interactable = CanDeploy(profile, raid) && !_siegePending;
            FillPresets(profile);
        }

        /// <summary>A matured insurance return comes first; the overflow, which it may add to, follows once it is claimed.</summary>
        private void FillClaimBar(CampaignProfile profile)
        {
            int overflow = OverflowCount(profile);
            _insuranceReady = profile != null && RaidInsurancePolicy.HasMaturedDeliveries(profile);
            _overflowBar.SetActive(_insuranceReady || overflow > 0);
            if (_insuranceReady)
            {
                _overflowText.text = "INSURANCE RETURN READY (" + RaidInsurancePolicy.CountMaturedItems(profile) + ") \u2014 CLAIM";
                SovietUiStyle.SetButtonLabel(_overflow, "CLAIM INSURANCE");
                return;
            }
            _overflowText.text = overflow + (overflow == 1 ? " ITEM DID" : " ITEMS DID") + " NOT FIT IN THE STASH";
            SovietUiStyle.SetButtonLabel(_overflow, "CLAIM OVERFLOW (" + overflow + ")");
        }

        /// <summary>Runs after FillHeat, which decides whether a siege is pending, and before the gear list, which marks insured items.</summary>
        private void FillInsurance(CampaignProfile profile)
        {
            var home = profile?.HomeInventory;
            var catalog = PluginServices.Catalog;
            _quote = (home != null && catalog != null ? RaidInsurancePolicy.Quote(home, catalog, profile) : null) ?? new InsuranceQuote();
            bool offered = _quote.Enabled && _quote.EligibleCount > 0;
            bool affordable = profile != null && profile.Credits >= _quote.Fee;
            bool available = offered && affordable && !_siegePending;
            if (!available)
                _insureGear = false;

            _insure.interactable = available;
            SovietUiStyle.SetButtonFill(_insure, _insureGear ? SovietUiStyle.EmberDeep : SovietUiStyle.SurfaceRow);
            SovietUiStyle.SetButtonLabel(_insure, !_quote.Enabled ? "INSURANCE UNAVAILABLE"
                : _quote.EligibleCount == 0 ? "NOTHING TO INSURE"
                : (_insureGear ? "INSURED: " : "INSURE ") + _quote.EligibleCount + (_quote.EligibleCount == 1 ? " ITEM" : " ITEMS")
                    + " (\u2212" + _quote.Fee + " CR)");
            _insureNote.color = _insureGear ? SovietUiStyle.Ember : SovietUiStyle.Ash;
            _insureNote.text = available ? InsuranceVoidNote
                : offered && !affordable ? "NOT ENOUGH CREDITS TO INSURE"
                : offered ? string.Empty
                : (_quote.RefusalReason ?? string.Empty).ToUpperInvariant();
        }

        private void OnToggleInsurance()
        {
            if (PluginServices.Coordinator == null)
                return;
            _insureGear = !_insureGear;
            try
            {
                RefreshFromServices();
            }
            catch (Exception ex)
            {
                _insureGear = false;
                ReportFailure("Insurance", ex);
            }
        }

        private void FillEntryKey(CampaignProfile profile, RaidDefinition raid)
        {
            bool required = !string.IsNullOrEmpty(raid.EntryKeyTypeId);
            _entry.gameObject.SetActive(required);
            SovietUiStyle.TopLeft(_conditions.rectTransform, 224f, 218f, 312f, required ? ConditionsHeightAboveEntry : ConditionsHeight);
            if (!required)
                return;

            int owned = CountEntryKeys(profile, raid);
            string wanted = "1x " + ItemText.Name(raid.EntryKeyTypeId).ToUpperInvariant();
            if (owned > 0)
            {
                _entry.text = "ENTRY: " + wanted + " (HAVE " + owned + ")";
                _entry.color = SovietUiStyle.Bone;
            }
            else if (ItemText.CountOwned(raid.EntryKeyTypeId, new[] { profile?.SecurePouch }) > 0)
            {
                _entry.text = "ENTRY KEY IS IN SECURE CASE";
                _entry.color = SovietUiStyle.Ember;
            }
            else
            {
                _entry.text = "ENTRY KEY MISSING: " + wanted;
                _entry.color = SovietUiStyle.BloodBright;
            }
        }

        /// <summary>Keys the deployment can use up: carried or stored, never issued ones or those in the secure case.</summary>
        private static int CountEntryKeys(CampaignProfile profile, RaidDefinition raid)
        {
            var home = profile?.HomeInventory;
            return ItemText.CountOwned(raid.EntryKeyTypeId, InventoryOperations.EnumerateAllInventories(home));
        }

        private static bool HasEntryKey(CampaignProfile profile, RaidDefinition raid)
        {
            return raid == null || string.IsNullOrEmpty(raid.EntryKeyTypeId) || CountEntryKeys(profile, raid) > 0;
        }

        private bool CanDeploy(CampaignProfile profile, RaidDefinition raid)
        {
            return _baseProblem.Length == 0 && profile != null && raid != null && SectorUnlockPolicy.IsUnlocked(profile, raid) && HasEntryKey(profile, raid);
        }

        /// <summary>Runs after FillHeat, which decides whether a siege is pending.</summary>
        private void FillPresets(CampaignProfile profile)
        {
            if (_siegePending)
                _partialSlot = NoSlot;
            var presets = profile?.LoadoutPresets;
            for (int i = 0; i < _presetEquip.Length; i++)
            {
                bool saved = presets != null && i < presets.Count && presets[i] != null;
                bool partial = saved && i == _partialSlot;
                SovietUiStyle.SetButtonLabel(_presetEquip[i], partial ? "EQUIP AVAILABLE" : "P" + (i + 1) + (saved ? string.Empty : " (EMPTY)"));
                SovietUiStyle.SetButtonFill(_presetEquip[i], partial ? SovietUiStyle.Blood : SovietUiStyle.SurfaceRow);
                _presetEquip[i].interactable = saved && !_siegePending;
                _presetSave[i].interactable = profile != null && !_siegePending;
            }
        }

        private void OnEquipPreset(int slot)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null || _siegePending)
                return;
            bool allowPartial = _partialSlot == slot;
            _partialSlot = NoSlot;
            try
            {
                var result = coordinator.RequestEquipLoadoutPreset(slot, allowPartial);
                var missing = result.Success || allowPartial ? null : coordinator.QuoteEquipLoadoutPreset(slot).Missing;
                if (missing != null && missing.Count > 0)
                    _partialSlot = slot;
                RefreshFromServices();
                if (_partialSlot == slot)
                    SetStatus(MissingText(missing), false);
                else
                    ShowPresetResult(coordinator, result, "PRESET " + (slot + 1) + " EQUIPPED", "PRESET REFUSED");
            }
            catch (Exception ex)
            {
                ReportFailure("Loadout preset", ex);
            }
        }

        private void OnSavePreset(int slot)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null || _siegePending)
                return;
            _partialSlot = NoSlot;
            try
            {
                var result = coordinator.RequestSaveLoadoutPreset(slot, "PRESET " + (slot + 1));
                RefreshFromServices();
                ShowPresetResult(coordinator, result, "PRESET " + (slot + 1) + " SAVED", "PRESET NOT SAVED");
            }
            catch (Exception ex)
            {
                ReportFailure("Saving the loadout preset", ex);
            }
        }

        private void ShowPresetResult(IRaidCoordinator coordinator, HideoutActionResult result, string success, string refused)
        {
            // A change that was saved but could not be shown succeeds and still leaves an error.
            bool ok = result.Success && string.IsNullOrEmpty(coordinator.LastError);
            string message = ok || !result.Success ? result.Feedback : coordinator.LastError;
            if (ok)
                DarkwoodAssetBridge.PlayConfirm();
            SetStatus(Fallback(message, ok ? success : refused).ToUpperInvariant(), ok);
        }

        private static string MissingText(List<LoadoutPresetMissingItem> missing)
        {
            var parts = new List<string>();
            for (int i = 0; i < missing.Count && i < MissingItemsShown; i++)
                parts.Add(Mathf.Max(1, missing[i].Wanted - missing[i].Found) + "x " + ItemText.Name(missing[i].TypeId).ToUpperInvariant());
            string more = missing.Count > MissingItemsShown ? " +" + (missing.Count - MissingItemsShown) + " MORE" : string.Empty;
            return "MISSING: " + string.Join(", ", parts.ToArray()) + more + " \u2014 CLICK AGAIN TO EQUIP WHAT IS AVAILABLE";
        }

        /// <summary>A special condition needs up to three lines, so the usual ones move closer together then.</summary>
        private static string OverviewText(CampaignProfile profile, RaidDefinition raid, RaidConditionDefinition condition)
        {
            bool special = ConditionText.IsSpecial(condition.DisplayName);
            string text = "THREAT: TIER " + raid.ThreatTier + (special ? "  \u2022  " : "\n")
                + "LOOT: " + raid.LootTierLabel + "\n"
                + "DAYLIGHT: " + SovietUiStyle.Clock(raid.DaylightDurationSeconds) + "\n"
                + "AREA: " + AreaText(raid) + StashText(raid) + FactionText(profile, raid);
            return special ? text + "\nCONDITION: " + condition.DisplayName + "\n" + condition.Summary : text;
        }

        private static string FactionText(CampaignProfile profile, RaidDefinition raid)
        {
            var id = FactionStandingPolicy.HomeFactionForSector(raid.SectorId, PluginServices.Catalog);
            var faction = FactionStandingPolicy.Find(id);
            if (faction == null)
                return string.Empty;
            int homeRep = FactionStandingPolicy.GetStanding(profile, faction.FactionId);
            var homeStance = FactionStandingPolicy.GetStance(homeRep);
            var rival = FactionStandingPolicy.Find(faction.RivalFactionId);
            string text = "\nTURF: " + faction.ShortName + " (" + FactionStandingPolicy.FormatStanceLabel(homeStance) + " REP " + SovietUiStyle.Signed(homeRep) + ")  MEN " + PeopleRoster.CountMen(profile, faction.FactionId) + "/" + PeopleRoster.FactionSize;
            if (rival != null)
            {
                int rivalRep = FactionStandingPolicy.GetStanding(profile, rival.FactionId);
                text += "  VS " + rival.ShortName + " (REP " + SovietUiStyle.Signed(rivalRep) + ")";
            }
            var escort = DiplomacyPolicy.Escort(profile, raid);
            if (escort.Count > 0)
                text += "\nESCORT: " + string.Join(", ", escort.ConvertAll(p => p.Name.ToUpperInvariant()).ToArray());
            return text;
        }

        /// <summary>The sector around a base. Any other raid is its own.</summary>
        private static string HomeOf(RaidDefinition raid)
        {
            return raid == null ? string.Empty : raid.IsBase ? FactionStandingPolicy.Find(raid.HomeFactionId)?.HomeSectorId ?? raid.SectorId : raid.SectorId;
        }

        /// <summary>Where the button leads: from a sector to the base in it, and back.</summary>
        private static RaidDefinition OtherSide(RaidDefinition raid)
        {
            var catalog = PluginServices.Catalog;
            return raid == null || catalog == null ? null : raid.IsBase ? catalog.FindRaid(HomeOf(raid))
                : catalog.Bases.Raids.Find(b => string.Equals(HomeOf(b), raid.SectorId, StringComparison.OrdinalIgnoreCase));
        }

        private void FillBaseButton(CampaignProfile profile, RaidDefinition raid)
        {
            var other = OtherSide(raid);
            _base.gameObject.SetActive(other != null);
            if (other == null)
                return;
            SovietUiStyle.SetButtonLabel(_base, (other.IsBase ? "BASE: " : "SECTOR: ") + other.DisplayName);
            _base.interactable = SectorUnlockPolicy.IsUnlocked(profile, other);
        }

        private void OnBase()
        {
            var other = OtherSide(SelectedRaid());
            if (other != null)
                OnSelectSector(other.SectorId);
        }

        private void FillBase(CampaignProfile profile, RaidDefinition raid)
        {
            if (profile != null && (profile.Population?.People == null || profile.Population.People.Count == 0))
            {
                // Before the first raid nobody has been counted yet.
                profile = profile.Clone();
                PeopleRoster.EnsureInitialized(profile);
            }

            Person chief;
            var men = BasePolicy.Residents(profile, raid.HomeFactionId, out chief);
            var state = BasePolicy.StateOf(profile?.War, raid.HomeFactionId);
            int wounded = men.FindAll(p => p.WoundedFor > 0).Count;
            bool hostile = FactionStandingPolicy.GetStance(profile, raid.HomeFactionId) == FactionStance.Hostile;
            Line(0, "MEN " + men.Count + "/" + PeopleRoster.FactionSize + (wounded > 0 ? "  WOUNDED " + wounded : string.Empty), SovietUiStyle.Bone);
            Line(1, hostile ? "HOSTILE: NO TRADE" : "TRADE: STOCK +" + BasePolicy.StockOf(profile?.War, raid.HomeFactionId) + (BasePolicy.IsPoor(profile?.War, raid.HomeFactionId) ? ", PRICES +15%" : string.Empty),
                hostile ? SovietUiStyle.BloodBright : BasePolicy.IsPoor(profile?.War, raid.HomeFactionId) ? SovietUiStyle.Ember : SovietUiStyle.MossBright);
            Person next = chief == null ? BasePolicy.NextChief(profile, raid.HomeFactionId) : null;
            Line(2, chief != null ? "CHIEF: " + chief.Name.ToUpperInvariant() + BasePolicy.AttitudeOf(chief)
                : next == null ? "NO CHIEF" : "CHIEF IN " + state.ChiefGoneFor + (state.ChiefGoneFor == 1 ? " RAID: " : " RAIDS: ") + next.Name.ToUpperInvariant() + BasePolicy.AttitudeOf(next), chief != null ? SovietUiStyle.Bone : SovietUiStyle.Ash);
            Line(3, state.ArmoryEmptyFor > 0 ? "ARMORY EMPTY: " + state.ArmoryEmptyFor + (state.ArmoryEmptyFor == 1 ? " RAID" : " RAIDS") : chief != null ? "ARMORY KEY: CHIEF" : "ARMORY: OPEN", state.ArmoryEmptyFor > 0 ? SovietUiStyle.Ash : SovietUiStyle.Ember);
            PeopleRoster.Known(profile, raid.HomeFactionId, out var friends, out var enemies);
            string known = string.Join("  ", new[] { enemies.Count > 0 ? "ENEMIES " + enemies.Count : string.Empty, friends.Count > 0 ? "FRIENDS " + friends.Count : string.Empty }.Where(t => t.Length > 0).ToArray());
            Line(4, known.Length > 0 ? known : "PEACEFUL VISIT: NO TIME PASSES", enemies.Count > 0 ? SovietUiStyle.BloodBright : friends.Count > 0 ? SovietUiStyle.MossBright : SovietUiStyle.Ash);
            Line(5, state.HitFor > 0 ? "DAMAGED: " + state.HitFor + (state.HitFor == 1 ? " RAID" : " RAIDS")
                : state.BeatenFor > 0 ? "WEAKER: " + state.BeatenFor + (state.BeatenFor == 1 ? " RAID" : " RAIDS") : "DEATHS: PERMANENT", state.HitFor > 0 || state.BeatenFor > 0 ? SovietUiStyle.Ember : SovietUiStyle.Ash);

            void Line(int index, string text, Color color)
            {
                _areas[index].text = text;
                _areas[index].color = color;
            }
        }

        /// <summary>Who holds what, how firmly, and what the last raid changed.</summary>
        private void FillAreas(CampaignProfile profile, RaidDefinition raid)
        {
            var war = WarPolicy.StateOf(profile, PluginServices.Catalog).Areas.FindAll(a => string.Equals(a.SectorId, raid.SectorId, StringComparison.OrdinalIgnoreCase));
            for (int i = 0; i < _areas.Length; i++)
            {
                var area = i < war.Count ? war[i] : null;
                var config = area == null ? null : raid.Territory.Find(a => string.Equals(a.LandmarkId, area.LandmarkId, StringComparison.OrdinalIgnoreCase));
                if (config == null)
                {
                    _areas[i].text = string.Empty;
                    continue;
                }

                bool contested = WarPolicy.IsContested(area.Holder, area.Hold, area.Rival);
                _areas[i].text = config.DisplayName + (config.IsBase ? " [HOME]" : string.Empty) + ": " + WarPolicy.NameOf(area.Holder)
                    + (area.Holder.Length > 0 ? " " + area.Hold + "%" : string.Empty)
                    + (area.Taken ? " NEW" : area.Delta != 0 ? " " + SovietUiStyle.Signed(area.Delta) : string.Empty)
                    + (contested ? " VS " + WarPolicy.NameOf(area.Rival) : string.Empty);
                _areas[i].color = contested || area.Taken ? SovietUiStyle.Ember : area.Holder.Length == 0 ? SovietUiStyle.Ash
                    : area.Holder == WarPolicy.Mutants ? SovietUiStyle.BloodBright : SovietUiStyle.Bone;
            }
        }

        private static string AreaText(RaidDefinition raid)
        {
            string blocks = raid.ExpectedChunkCount + " BLOCKS";
            var layout = raid.MapLayout;
            if (layout == null || !layout.Enabled)
                return blocks;
            int width = layout.PlayableColMax - layout.PlayableColMin + 1;
            int height = layout.PlayableRowMax - layout.PlayableRowMin + 1;
            return width + "\u00d7" + height + " (" + blocks + ")";
        }

        private static string StashText(RaidDefinition raid)
        {
            var caches = raid.FieldCaches;
            return caches != null && caches.Enabled && caches.Count > 0 ? "\nSTASHES: " + caches.Count + " UNMARKED" : string.Empty;
        }

        private void FillHeat(CampaignProfile profile, RaidDefinition raid)
        {
            var hideout = profile?.Hideout;
            var siege = hideout?.PendingSiege;
            int heat = SiegeText.Heat(hideout);
            var color = SiegeText.HeatColor(hideout);
            _heat.text = "HEAT: " + heat + " / " + SiegeText.MaxHeat;
            _heat.color = color;
            _heatNote.text = SiegeText.HeatNote(hideout);
            _heatNote.color = color;
            _heatRule.color = SovietUiStyle.Alpha(color, 0.7f);
            SovietUiStyle.SetProgress(_heatBar, heat / (float)SiegeText.MaxHeat);

            var audit = HideoutOpeningPolicy.Analyze(PluginServices.Catalog?.Furniture, profile);
            bool baseInvalid = audit != null && !audit.IsCompliant;
            _baseProblem = baseInvalid ? BaseInvalidPrefix + " " + audit.Summary + " " + ModKeys.Tag(ModKey.Build) : string.Empty;

            _siegePending = siege != null;
            _defend.gameObject.SetActive(_siegePending);
            SovietUiStyle.TopLeft((RectTransform)_kit.parent.parent, 556f, KitTop, 680f, _siegePending ? KitHeightUnderSiege : KitHeight);
            SovietUiStyle.SetButtonLabel(_deploy, _siegePending ? "DEFEND FIRST" : baseInvalid ? "FIX BASE " + ModKeys.Tag(ModKey.Build) : "DEPLOY");
            if (_siegePending || baseInvalid || !HasEntryKey(profile, raid))
                _deploy.interactable = false;
            if (!baseInvalid && _status.text != null && _status.text.StartsWith(BaseInvalidPrefix, StringComparison.Ordinal))
                _status.text = string.Empty;
            if (_siegePending)
            {
                _defend.interactable = !baseInvalid;
                string kind = SiegeText.Kind(siege.Kind, siege.AttackerFactionId);
                SovietUiStyle.SetButtonLabel(_defend, baseInvalid ? "FIX BASE " + ModKeys.Tag(ModKey.Build) + " \u2014 " + kind
                    : "DEFEND HIDEOUT \u2014 " + kind + " TIER " + siege.ThreatTier);
                if (_status.text.Length == 0)
                    SetStatus(string.Empty, false);
            }
            else if (_status.text == ForestLocked)
            {
                _status.text = string.Empty;
            }
            if (baseInvalid)
                SetStatus(_baseProblem, false);
        }

        private void OnDefend()
        {
            string error;
            if (!SiegeText.TryStartSiege(out error))
                SetStatus(error, false);
        }

        private static string ExitText(RaidDefinition raid, CampaignProfile profile)
        {
            float radioHold = DarkwoodExtraction.Plugin.Extraction.ExtractionService.ResolveHoldDuration(raid.ExtractionDurationSeconds, profile);
            string text = "EXITS\n" + raid.RequiredExtractionCount + "x FIELD RADIO \u2022 " + radioHold.ToString("0.#", CultureInfo.InvariantCulture) + "s";
            var shortcut = raid.ShortcutExtract;
            if (shortcut != null && shortcut.Enabled)
            {
                float shortcutHold = DarkwoodExtraction.Plugin.Extraction.ExtractionService.ResolveHoldDuration(shortcut.DurationSeconds, profile);
                text += "\n1x FLARE/GAS SHORTCUT \u2022 " + shortcutHold.ToString("0.#", CultureInfo.InvariantCulture) + "s (LOUD)";
            }
            return text;
        }

        private static string MissingText(CampaignProfile profile, RaidDefinition raid)
        {
            var men = TripPolicy.MissingIn(profile, raid.SectorId);
            string known = TripView.KnownOf(profile, raid.SectorId);
            return (known.Length > 0 ? "\n" + known : string.Empty) + (men.Count == 0 ? string.Empty
                : "\nMISSING HERE: " + string.Join(", ", men.Select(m => m.Name + " (" + m.MissingFor + (m.MissingFor == 1 ? " RAID LEFT)" : " RAIDS LEFT)")).ToArray()));
        }

        private static string VaultText(RaidDefinition raid)
        {
            var vault = raid.Vault;
            return vault == null || !vault.Enabled ? string.Empty
                : vault.DisplayName.ToUpperInvariant() + "  \u2022  KEY: " + ItemText.Name(vault.KeyTypeId).ToUpperInvariant();
        }

        private void OnOpenCase()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                coordinator.RequestOpenSecurePouch();
                if (IsVisible)
                    SetStatus(Fallback(coordinator.LastError, "SECURE CASE UNAVAILABLE"), false);
            }
            catch (Exception ex)
            {
                ReportFailure("Secure case", ex);
            }
        }

        private void FillSectors(CampaignProfile profile)
        {
            var raids = new List<RaidDefinition>();
            var configured = PluginServices.Catalog?.Raids?.Raids;
            if (configured != null)
            {
                foreach (var raid in configured)
                {
                    if (raid != null)
                        raids.Add(raid);
                }
            }

            if (_sectorCards.Count != raids.Count)
            {
                SovietUiStyle.Clear(_strip);
                _sectorCards.Clear();
                float width = (Inner - StripGap * (raids.Count - 1)) / Mathf.Max(1, raids.Count);
                for (int i = 0; i < raids.Count; i++)
                    _sectorCards.Add(CreateSectorCard(i * (width + StripGap), width));
            }

            for (int i = 0; i < raids.Count; i++)
            {
                var raid = raids[i];
                var card = _sectorCards[i];
                bool unlocked = SectorUnlockPolicy.IsUnlocked(profile, raid);
                bool selected = string.Equals(raid.SectorId, HomeOf(PluginServices.Catalog.FindRaid(_sectorId)), StringComparison.OrdinalIgnoreCase);
                card.SectorId = raid.SectorId;
                card.Button.interactable = unlocked;
                bool chosen = selected && unlocked;
                SovietUiStyle.SetButtonChosen(card.Button, chosen);
                var condition = RaidConditionService.RollForSector(profile, raid.SectorId);
                float daylight = RaidConditionService.ApplyToRaid(raid, condition).DaylightDurationSeconds;
                card.Condition.text = ConditionText.IsSpecial(condition.DisplayName) ? condition.ShortTag : string.Empty;
                card.Name.text = raid.DisplayName;
                card.Threat.text = "TIER " + raid.ThreatTier + " \u2014 " + SovietUiStyle.Clock(daylight) + " DAYLIGHT";
                card.Detail.text = unlocked ? "LOOT: " + raid.LootTierLabel : SectorUnlockPolicy.FormatRequirement(profile, raid, PluginServices.Catalog);
                card.Name.color = unlocked ? SovietUiStyle.Bone : SovietUiStyle.Ash;
                card.Threat.color = chosen ? SovietUiStyle.Bone : SovietUiStyle.Ash;
                card.Detail.color = unlocked ? (chosen ? SovietUiStyle.Bone : SovietUiStyle.Ember) : SovietUiStyle.BloodBright;
                card.Lock.SetActive(!unlocked);
            }
        }

        private SectorCard CreateSectorCard(float x, float width)
        {
            var card = new SectorCard();
            card.Button = SovietUiStyle.CreateButton("Sector", _strip, string.Empty, 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => OnSelectSector(card.SectorId));
            var root = (RectTransform)card.Button.transform;
            SovietUiStyle.TopLeft(root, x, 0f, width, 86f);
            card.Name = SovietUiStyle.CreateHeading("Name", root, string.Empty, 15, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(card.Name.rectTransform, 14f, 8f, width - 118f, 24f);
            SovietUiStyle.FitText(card.Name, 11);
            card.Threat = SovietUiStyle.CreateText("Threat", root, string.Empty, 12, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Normal);
            SovietUiStyle.TopLeft(card.Threat.rectTransform, 14f, 34f, width - 118f, 20f);
            SovietUiStyle.FitText(card.Threat, 9);
            // Below the lock stamp, right of the threat line.
            card.Condition = SovietUiStyle.CreateText("Condition", root, string.Empty, 12, SovietUiStyle.Ember, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.TopLeft(card.Condition.rectTransform, width - 100f, 38f, 90f, 18f);
            SovietUiStyle.FitText(card.Condition, 9);
            card.Detail = SovietUiStyle.CreateText("Detail", root, string.Empty, 12, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.TopLeft(card.Detail.rectTransform, 14f, 56f, width - 28f, 20f);
            SovietUiStyle.FitText(card.Detail, 9);
            var stamp = SovietUiStyle.CreateStamp("Lock", root, "LOCKED", 12, SovietUiStyle.BloodBright, new Vector2(90f, 26f), 0f);
            card.Lock = stamp.transform.parent.gameObject;
            SovietUiStyle.Anchor((RectTransform)card.Lock.transform, new Vector2(1f, 1f), new Vector2(-10f, -10f), new Vector2(90f, 26f));
            return card;
        }

        private void FillContracts(CampaignProfile profile)
        {
            var active = ContractText.Active(profile);
            for (int i = 0; i < ContractLines; i++)
            {
                var line = _contracts[i];
                line.color = SovietUiStyle.Ash;
                line.text = i == 0 && active.Count == 0 ? "\u2014 NO CONTRACTS \u2014" : string.Empty;
                if (i >= active.Count)
                    continue;
                string reason;
                bool ready = ContractText.CanTurnIn(profile, active[i], out reason);
                line.color = ready ? SovietUiStyle.MossBright : SovietUiStyle.Bone;
                line.text = (ready ? "READY \u2022 " : ContractText.Progress(profile, active[i], false) + "/" + active[i].Target + " \u2022 ")
                    + ContractText.Objective(active[i]);
            }

            // Jobs from the radio take the lines that are left.
            int next = active.Count;
            foreach (RadioCall call in (profile?.War?.Calls ?? new List<RadioCall>()).FindAll(c => c.Accepted))
            {
                if (next >= ContractLines)
                    break;
                bool supply = call.Kind == RadioCallKind.Supply;
                int done = supply ? Math.Min(call.Amount, DiplomacyPolicy.CountOwned(profile, call, PluginServices.Catalog)) : call.Done;
                _contracts[next].color = done >= call.Amount ? SovietUiStyle.MossBright : SovietUiStyle.Bone;
                _contracts[next++].text = done + "/" + call.Amount + " \u2022 " + WarPolicy.NameOf(call.FactionId) + ": " + DiplomacyPolicy.Describe(call, PluginServices.Catalog);
            }
        }

        private void OnSelectSector(string sectorId)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null || string.IsNullOrEmpty(sectorId))
                return;
            _partialSlot = NoSlot;
            try
            {
                coordinator.SelectSector(sectorId);
                bool selected = string.Equals(coordinator.SelectedSectorId, sectorId, StringComparison.OrdinalIgnoreCase);
                RefreshFromServices();
                SetStatus(selected ? string.Empty : Fallback(coordinator.LastError, "SECTOR REFUSED"), selected);
            }
            catch (Exception ex)
            {
                ReportFailure("Sector selection", ex);
            }
        }

        private void OnClaimBar()
        {
            if (_insuranceReady)
                OnClaimInsurance();
            else
                OnClaimOverflow();
        }

        private void OnClaimInsurance()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                var result = coordinator.RequestClaimInsurance();
                RefreshFromServices();
                // A claim that was saved but could not be shown succeeds and still leaves an error.
                bool ok = result.Success && string.IsNullOrEmpty(coordinator.LastError);
                string message = ok || !result.Success ? result.Message : coordinator.LastError;
                if (ok)
                    DarkwoodAssetBridge.PlayConfirm();
                SetStatus(Fallback(message, ok ? "INSURANCE RETURN CLAIMED" : "INSURANCE CLAIM REFUSED").ToUpperInvariant(), ok);
            }
            catch (Exception ex)
            {
                ReportFailure("Insurance claim", ex);
            }
        }

        private void OnClaimOverflow()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            int before = OverflowCount(coordinator.CurrentProfile);
            try
            {
                coordinator.RequestClaimOverflow();
                int left = OverflowCount(coordinator.CurrentProfile);
                RefreshFromServices();
                if (left < before)
                    SetStatus(left == 0 ? "OVERFLOW CLAIMED" : "OVERFLOW PARTLY CLAIMED \u2014 " + left + " LEFT", true);
                else
                    SetStatus(Fallback(coordinator.LastError, "NO ROOM \u2014 FREE SOME STASH SLOTS FIRST"), false);
            }
            catch (Exception ex)
            {
                ReportFailure("Overflow claim", ex);
            }
        }

        private static int OverflowCount(CampaignProfile profile)
        {
            return profile?.OverflowItems != null ? InventoryOperations.CountItems(profile.OverflowItems) : 0;
        }

        private void SetStatus(string text, bool ok)
        {
            if (_baseProblem.Length > 0 && string.IsNullOrEmpty(text))
            {
                text = _baseProblem;
                ok = false;
            }
            else if (_siegePending && string.IsNullOrEmpty(text))
            {
                text = ForestLocked;
                ok = false;
            }
            _status.color = ok ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright;
            _status.text = text;
        }

        private int AddItems(string place, SerializedInventory inventory, ref int total)
        {
            int count = 0;
            if (inventory == null || inventory.Slots == null)
                return count;
            foreach (var slot in inventory.Slots)
            {
                if (slot == null || slot.Item == null || string.IsNullOrEmpty(slot.Item.TypeId))
                    continue;
                var item = slot.Item;
                int value = ItemText.Value(item);
                total += value;
                count++;
                bool issued = item.Origin == ItemOrigin.IssuedRecovery;
                bool insured = _insureGear && _quote.EligibleInstanceIds != null && _quote.EligibleInstanceIds.Contains(item.InstanceId ?? string.Empty);
                AddLine(
                    item.TypeId,
                    place,
                    ItemText.Name(item.TypeId) + (item.Amount > 1 ? " x" + item.Amount : string.Empty) + ItemText.Condition(item) + (insured ? "  [INS]" : string.Empty),
                    issued ? "ISSUED" : value + " CR",
                    SovietUiStyle.Bone);
            }
            return count;
        }

        private void AddLine(string typeId, string place, string left, string right, Color color)
        {
            var row = SovietUiStyle.CreateRow(_kit, 42f, SovietUiStyle.RowTint);
            float nameLeft = 10f;
            if (!string.IsNullOrEmpty(typeId))
            {
                SovietUiStyle.CreateItemSlot(row, typeId, 8f, 5f, 32f);
                nameLeft = 48f;
            }
            if (place.Length > 0)
            {
                var origin = SovietUiStyle.CreateText("Place", row, place, 11, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Normal);
                SovietUiStyle.TopLeft(origin.rectTransform, nameLeft, 0f, 64f, 42f);
                nameLeft += 68f;
            }
            var name = SovietUiStyle.CreateText("Name", row, left, 13, color, TextAnchor.MiddleLeft, FontStyle.Normal);
            SovietUiStyle.FitText(name, 10);
            SovietUiStyle.Stretch(name.rectTransform, nameLeft, 0f, 116f, 0f);
            var price = SovietUiStyle.CreateText("Value", row, right, 13, right == "ISSUED" ? SovietUiStyle.Ash : SovietUiStyle.Ember, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.Anchor(price.rectTransform, new Vector2(1f, 0.5f), new Vector2(-10f, 0f), new Vector2(104f, 42f));
        }

        private void OnRecovery()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            _recovery.interactable = false;
            string before = coordinator.CurrentProfile != null ? coordinator.CurrentProfile.ActiveRecoveryKitId : string.Empty;
            try
            {
                coordinator.RequestClaimRecoveryKit();
                var profile = coordinator.CurrentProfile;
                bool issued = profile != null && !string.IsNullOrEmpty(profile.ActiveRecoveryKitId) && profile.ActiveRecoveryKitId != before;
                RefreshFromServices();
                SetStatus(issued ? "RECOVERY KIT ISSUED" : Fallback(coordinator.LastError, "RECOVERY KIT REFUSED"), issued);
            }
            catch (Exception ex)
            {
                ReportFailure("Recovery kit", ex);
            }
        }

        private void RefreshFromServices()
        {
            var trade = PluginServices.TradeService;
            var raid = SelectedRaid() ?? PluginServices.Catalog?.FindRaid(_sectorId);
            Fill(PluginServices.Coordinator?.CurrentProfile, raid ?? new RaidDefinition(),
                trade?.CheckRecoveryEligibility() ?? new RecoveryEligibilityResult());
        }

        private void OnDeploy()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null || _siegePending)
                return;
            var raid = PluginServices.Catalog?.FindRaid(_sectorId);
            _deploy.interactable = false;
            if (!HasEntryKey(coordinator.CurrentProfile, raid))
            {
                FillEntryKey(coordinator.CurrentProfile, raid);
                SetStatus(_entry.text, false);
                return;
            }
            _status.color = SovietUiStyle.Bone;
            _status.text = "PREPARING DEPLOYMENT...";
            try
            {
                coordinator.RequestDeploy(_sectorId, _insureGear ? new DeploymentOptions { Insure = true, QuotedInsuranceFee = _quote.Fee } : null);
                if (coordinator.Phase != SessionPhase.Hideout)
                    return;
                _deploy.interactable = CanDeploy(coordinator.CurrentProfile, raid);
                SetStatus(Fallback(coordinator.LastError, "DEPLOYMENT REFUSED"), false);
            }
            catch (Exception ex)
            {
                _deploy.interactable = CanDeploy(coordinator.CurrentProfile, raid);
                ReportFailure("Deployment", ex);
            }
        }

        private void ReportFailure(string what, Exception ex)
        {
            SetStatus((what + " failed: " + ex.Message).ToUpperInvariant(), false);
            PluginServices.Diagnostics?.LogError("[DeployBriefing] " + what + " failed: " + ex);
        }

        private static string Fallback(string message, string fallback)
        {
            return string.IsNullOrEmpty(message) ? fallback : message;
        }
    }

    internal static class ConditionText
    {
        /// <summary>False for ordinary weather, which is not worth a mention.</summary>
        internal static bool IsSpecial(string displayName)
        {
            return !string.IsNullOrEmpty(displayName) && displayName != RaidConditionService.Find(RaidConditionService.ClearId).DisplayName;
        }
    }

    /// <summary>Consistent item wording across the presentation surfaces.</summary>
    internal static class ItemText
    {
        internal static string Name(string typeId)
        {
            var trade = PluginServices.TradeService;
            string name = trade != null ? trade.ResolveDisplayName(typeId) : null;
            return string.IsNullOrEmpty(name) ? typeId : name;
        }

        internal static string Category(string typeId)
        {
            var entry = PluginServices.Catalog != null ? PluginServices.Catalog.FindItem(typeId) : null;
            return entry == null || string.IsNullOrEmpty(entry.Category) ? "MISC" : entry.Category.ToUpperInvariant();
        }

        internal static int Value(SerializedItem item)
        {
            return Mathf.Max(0, EconomyCalculator.GetStackSellValue(item, PluginServices.Catalog));
        }

        internal static string Condition(SerializedItem item)
        {
            return Condition(item.TypeId, item.Durability, item.Ammo);
        }

        internal static string Condition(string typeId, float durability, int ammo)
        {
            var entry = PluginServices.Catalog != null ? PluginServices.Catalog.FindItem(typeId) : null;
            string text = string.Empty;
            if (entry != null && !entry.IgnoreDurabilityInValue && durability >= 0f && entry.NominalDurability > 0f)
                text += "  " + Mathf.RoundToInt(Mathf.Clamp01(durability / entry.NominalDurability) * 100f) + "%";
            if (entry != null && entry.HasAmmo)
                text += "  " + ammo + "/" + entry.MaxAmmo + " RDS";
            return text;
        }

        internal static int CountOwned(string typeId, IEnumerable<SerializedInventory> inventories)
        {
            var entry = PluginServices.Catalog != null ? PluginServices.Catalog.FindItem(typeId) : null;
            bool checkGasDurability = entry != null && !entry.IgnoreDurabilityInValue && entry.NominalDurability > 0f
                && string.Equals(entry.TypeId, "gasoline", StringComparison.OrdinalIgnoreCase);
            float minGasDurability = checkGasDurability ? entry.NominalDurability * 0.5f : 0f;

            int count = 0;
            foreach (var inventory in inventories)
            {
                if (inventory == null || inventory.Slots == null)
                    continue;
                foreach (var slot in inventory.Slots)
                {
                    var item = slot != null ? slot.Item : null;
                    if (item == null || item.IsRecipe || item.Origin == ItemOrigin.IssuedRecovery
                        || !string.Equals(item.TypeId, typeId, StringComparison.Ordinal))
                        continue;
                    if (checkGasDurability && item.Durability >= 0f && item.Durability < minGasDurability)
                        continue;
                    count += Mathf.Max(0, item.Amount);
                }
            }
            return count;
        }
    }

    /// <summary>Heat and siege wording shared by the briefing, trader panel, siege readout, and debrief.</summary>
    internal static class SiegeText
    {
        internal const int MaxHeat = 100;
        private const int HotHeat = 60;

        internal static int Heat(HideoutState hideout)
        {
            return hideout != null ? Mathf.Clamp(hideout.Heat, 0, MaxHeat) : 0;
        }

        internal static Color HeatColor(HideoutState hideout)
        {
            return hideout?.PendingSiege != null ? SovietUiStyle.BloodBright : HeatColor(Heat(hideout));
        }

        internal static Color HeatColor(int heat)
        {
            return heat >= MaxHeat ? SovietUiStyle.BloodBright : heat >= HotHeat ? SovietUiStyle.Ember : SovietUiStyle.Bone;
        }

        internal static string HeatNote(HideoutState hideout)
        {
            int heat = Heat(hideout);
            return heat >= MaxHeat || hideout?.PendingSiege != null ? "ATTACK IMMINENT"
                : heat >= HotHeat ? "THEY ARE GETTING CLOSER"
                : string.Empty;
        }

        internal static string Kind(SiegeKind kind)
        {
            return Kind(kind, string.Empty);
        }

        internal static string Kind(SiegeKind kind, string attackerFactionId)
        {
            if (kind == SiegeKind.ScavengerRaid)
            {
                var faction = FactionStandingPolicy.Find(attackerFactionId);
                return faction != null ? faction.DisplayName + " RAID" : "SCAVENGER RAID";
            }
            if (kind == SiegeKind.NightfallSwarm)
                return "NIGHTFALL SWARM";
            return "HIDEOUT SIEGE";
        }

        internal static string Outcome(SiegeOutcomeKind outcome)
        {
            switch (outcome)
            {
                case SiegeOutcomeKind.Victory: return "HIDEOUT DEFENDED";
                case SiegeOutcomeKind.Defeat: return "HIDEOUT OVERRUN";
                case SiegeOutcomeKind.Refunded: return "SIEGE REFUNDED";
                default: return "SIEGE UNRESOLVED";
            }
        }

        internal static bool TryStartSiege(out string error)
        {
            error = "THE SIEGE COULD NOT BE STARTED";
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return false;
            try
            {
                coordinator.RequestStartSiege();
                if (PluginServices.IsInSiege || coordinator.Phase != SessionPhase.Hideout)
                    return true;
                if (!string.IsNullOrEmpty(coordinator.LastError))
                    error = coordinator.LastError.ToUpperInvariant();
            }
            catch (Exception ex)
            {
                error += ": " + ex.Message.ToUpperInvariant();
                PluginServices.Diagnostics?.LogError("[Presentation] Starting the siege failed: " + ex);
            }
            return false;
        }
    }

    /// <summary>Contract wording shared by the briefing and the merchant panel.</summary>
    internal static class ContractText
    {
        internal static List<ContractProgressEntry> Active(CampaignProfile profile)
        {
            var result = new List<ContractProgressEntry>();
            var service = PluginServices.Contracts;
            if (service == null || profile == null)
                return result;
            try
            {
                var active = service.GetActiveContracts(profile);
                if (active == null)
                    return result;
                foreach (var entry in active)
                {
                    if (entry != null && !entry.Claimed)
                        result.Add(entry);
                }
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Presentation] Reading contracts failed: " + ex);
            }
            return result;
        }

        internal static bool CanTurnIn(CampaignProfile profile, ContractProgressEntry entry, out string reason)
        {
            reason = string.Empty;
            IContractService service = PluginServices.Contracts;
            return service != null && service.CanTurnIn(profile, entry, out reason);
        }

        internal static ContractDefinition Definition(ContractProgressEntry entry)
        {
            return PluginServices.Catalog?.FindContract(entry.ContractId);
        }

        internal static int Progress(CampaignProfile profile, ContractProgressEntry entry, bool ready)
        {
            if (ready || entry.Completed)
                return entry.Target;
            int progress = entry.Progress;
            var definition = Definition(entry);
            if (definition != null && definition.Kind == ContractObjectiveKind.DeliverItems && profile != null && profile.HomeInventory != null)
                progress = Mathf.Max(progress, ItemText.CountOwned(definition.TargetItemTypeId, InventoryOperations.EnumerateStorageInventories(profile.HomeInventory)));
            return Mathf.Clamp(progress, 0, entry.Target);
        }

        internal static string Objective(ContractProgressEntry entry)
        {
            var definition = Definition(entry);
            if (definition == null)
                return entry.ContractId.ToUpperInvariant();
            string sector = string.IsNullOrEmpty(definition.SectorId) ? null : PluginServices.Catalog?.FindRaid(definition.SectorId)?.DisplayName;
            string where = string.IsNullOrEmpty(sector) ? string.Empty : " IN " + sector;
            switch (definition.Kind)
            {
                case ContractObjectiveKind.DeliverItems: return "DELIVER " + entry.Target + "x " + ItemText.Name(definition.TargetItemTypeId).ToUpperInvariant();
                case ContractObjectiveKind.ExtractSector: return "EXTRACT FROM " + (string.IsNullOrEmpty(sector) ? "ANY SECTOR" : sector);
                case ContractObjectiveKind.EliminateAny: return "ELIMINATE " + entry.Target + " HOSTILES" + where;
                case ContractObjectiveKind.EliminateScavs: return "ELIMINATE " + entry.Target + " SCAVS" + where;
                case ContractObjectiveKind.EliminateMutants: return "ELIMINATE " + entry.Target + " MUTANTS" + where;
                case ContractObjectiveKind.EliminateHvt: return "DEFEAT A SECTOR HVT" + where;
                case ContractObjectiveKind.LootLastTransmission: return "OPEN A RADIO CACHE" + where;
                case ContractObjectiveKind.OpenVault: return (entry.Target > 1 ? "UNLOCK " + entry.Target + " VAULTS" : "UNLOCK A VAULT") + where;
                case ContractObjectiveKind.ExtractNightfall: return "EXTRACT AFTER NIGHTFALL" + where;
                case ContractObjectiveKind.ExtractShortcut: return "EXTRACT VIA FLARE/GAS SHORTCUT" + where;
                case ContractObjectiveKind.LootFieldCache: return (entry.Target > 1 ? "OPEN " + entry.Target + " FIELD STASHES" : "OPEN A FIELD STASH") + where;
                case ContractObjectiveKind.SurviveSiege: return "SURVIVE A HIDEOUT SIEGE";
                case ContractObjectiveKind.SurviveSiegePowered: return "SURVIVE A POWERED SIEGE";
                default: return definition.Title;
            }
        }
    }
}
