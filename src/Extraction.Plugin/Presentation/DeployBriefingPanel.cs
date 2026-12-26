using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// <summary>Annotated sector map and kit check shown before a raid.</summary>
    internal sealed class DeployBriefingPanel
    {
        private const float Width = 1320f;
        private const float StripWidth = Width - 80f;
        private const float StripGap = 14f;
        private const int ContractLines = 3;
        private const float KitTop = 244f;
        private const float KitHeight = 326f;
        private const float KitHeightUnderSiege = 258f;
        private const string ForestLocked = "FOREST LOCKED \u2014 DEFEND HIDEOUT FIRST";

        private sealed class SectorCard
        {
            internal string SectorId;
            internal UButton Button;
            internal Text Name;
            internal Text Threat;
            internal Text Detail;
            internal GameObject Lock;
        }

        private readonly GameObject _root;
        private readonly RectTransform _strip;
        private readonly List<SectorCard> _sectorCards = new List<SectorCard>();
        private readonly Text _sector;
        private readonly Text _conditions;
        private readonly Text _exits;
        private readonly Text _description;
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
        private readonly Image _heatFill;
        private readonly Image _heatRule;
        private readonly UButton _defend;
        private string _sectorId;
        private bool _siegePending;

        internal DeployBriefingPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("DeployBriefing", parent, new Vector2(Width, 958f), "DEPLOYMENT ORDER", "FORM 12\nSIGN BEFORE DEPARTURE");
            _root = card.gameObject;

            _strip = SovietUiStyle.TopLeft(SovietUiStyle.NewRect("Sectors", card), 40f, 96f, StripWidth, 102f);

            // Left column: the selected sector and what to do there.
            var map = SovietUiStyle.CreatePanel("Map", card, Color.white, false);
            map.sprite = SovietUiStyle.MapSprite;
            SovietUiStyle.TopLeft(map.rectTransform, 40f, 212f, 206f, 206f);
            SovietUiStyle.CreateFrame("Rule", map.transform, SovietUiStyle.BorderMid);
            var stamp = SovietUiStyle.CreateStamp("Secret", map.transform, "RESTRICTED", 20, SovietUiStyle.BloodBright, new Vector2(160f, 38f), 11f);
            SovietUiStyle.Anchor((RectTransform)stamp.transform.parent, new Vector2(0.5f, 0f), new Vector2(12f, 24f), new Vector2(160f, 38f));

            _sector = SovietUiStyle.CreateHeading("Sector", card, string.Empty, 24, SovietUiStyle.Bone, TextAnchor.UpperLeft);
            SovietUiStyle.FitText(_sector, 16);
            SovietUiStyle.TopLeft(_sector.rectTransform, 262f, 212f, 280f, 60f);
            _conditions = SovietUiStyle.CreateText("Conditions", card, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.FitText(_conditions, 12);
            _conditions.lineSpacing = 1.25f;
            SovietUiStyle.TopLeft(_conditions.rectTransform, 262f, 278f, 280f, 140f);

            _exits = SovietUiStyle.CreateText("Exits", card, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_exits, 12);
            SovietUiStyle.TopLeft(_exits.rectTransform, 40f, 430f, 502f, 64f);
            _description = SovietUiStyle.CreateText("Description", card, string.Empty, 16, SovietUiStyle.Ash, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.FitText(_description, 12);
            SovietUiStyle.TopLeft(_description.rectTransform, 40f, 500f, 502f, 66f);
            _vault = SovietUiStyle.CreateText("Vault", card, string.Empty, 15, SovietUiStyle.Ember, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_vault, 12);
            SovietUiStyle.TopLeft(_vault.rectTransform, 40f, 572f, 502f, 56f);

            var contractHeading = SovietUiStyle.CreateHeading("ContractHeading", card, "ACTIVE CONTRACTS", 18, SovietUiStyle.Ember, TextAnchor.UpperLeft);
            SovietUiStyle.TopLeft(contractHeading.rectTransform, 40f, 632f, 502f, 24f);
            for (int i = 0; i < ContractLines; i++)
            {
                _contracts[i] = SovietUiStyle.CreateText("Contract" + i, card, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Normal);
                SovietUiStyle.FitText(_contracts[i], 11);
                SovietUiStyle.TopLeft(_contracts[i].rectTransform, 40f, 658f + i * 24f, 502f, 23f);
            }

            // Right column: what is carried in.
            var heading = SovietUiStyle.CreateHeading("KitHeading", card, "KIT CARRIED INTO SECTOR — LOST ON DEATH", 20, SovietUiStyle.BloodBright, TextAnchor.UpperLeft);
            SovietUiStyle.FitText(heading, 14);
            SovietUiStyle.TopLeft(heading.rectTransform, 566f, 212f, 714f, 28f);
            _kit = SovietUiStyle.CreateScrollArea("Kit", card, 566f, KitTop, 714f, KitHeight, 2f);

            // Only there while a siege is pending; the kit list then gives up the room.
            _defend = SovietUiStyle.CreateButton("Defend", card, string.Empty, 22, SovietUiStyle.Blood, SovietUiStyle.Bone, OnDefend);
            SovietUiStyle.TopLeft((RectTransform)_defend.transform, 566f, 510f, 714f, 60f);
            SovietUiStyle.Stretch(SovietUiStyle.CreateFrame("Alarm", _defend.transform, SovietUiStyle.Ember).rectTransform, 4f, 4f, 4f, 4f);
            _defend.gameObject.SetActive(false);

            _heat = SovietUiStyle.CreateHeading("Heat", card, string.Empty, 19, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_heat, 13);
            SovietUiStyle.TopLeft(_heat.rectTransform, 566f, 578f, 300f, 26f);
            _heatNote = SovietUiStyle.CreateText("HeatNote", card, string.Empty, 17, SovietUiStyle.Ember, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(_heatNote, 12);
            SovietUiStyle.TopLeft(_heatNote.rectTransform, 880f, 578f, 400f, 26f);
            _heatBar = SovietUiStyle.CreateProgressBar("HeatBar", card, SovietUiStyle.SurfaceDeep, SovietUiStyle.Ember);
            SovietUiStyle.TopLeft(_heatBar, 566f, 606f, 714f, 22f);
            _heatFill = _heatBar.Find("Fill").GetComponent<Image>();
            _heatRule = _heatBar.Find("Rule").GetComponent<Image>();

            _kitValue = SovietUiStyle.CreateText("KitValue", card, string.Empty, 22, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_kitValue, 14);
            SovietUiStyle.TopLeft(_kitValue.rectTransform, 566f, 638f, 714f, 28f);
            _liquidity = SovietUiStyle.CreateText("Liquidity", card, string.Empty, 17, SovietUiStyle.Ash, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.FitText(_liquidity, 12);
            SovietUiStyle.TopLeft(_liquidity.rectTransform, 566f, 670f, 714f, 62f);

            var overflowBar = SovietUiStyle.CreatePanel("Overflow", card, SovietUiStyle.EmberDeep, false);
            SovietUiStyle.TopLeft(overflowBar.rectTransform, 40f, 740f, StripWidth, 50f);
            SovietUiStyle.CreateFrame("Rule", overflowBar.transform, SovietUiStyle.Ember);
            _overflowBar = overflowBar.gameObject;
            _overflowText = SovietUiStyle.CreateText("Text", overflowBar.transform, string.Empty, 18, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_overflowText, 12);
            SovietUiStyle.TopLeft(_overflowText.rectTransform, 14f, 2f, 880f, 46f);
            _overflow = SovietUiStyle.CreateButton("Claim", overflowBar.transform, string.Empty, 18, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnClaimOverflow);
            SovietUiStyle.TopLeft((RectTransform)_overflow.transform, 924f, 5f, 310f, 40f);

            _case = SovietUiStyle.CreateText("SecureCase", card, string.Empty, 18, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_case, 12);
            SovietUiStyle.TopLeft(_case.rectTransform, 40f, 802f, 270f, 58f);
            var openCase = SovietUiStyle.CreateButton("OpenCase", card, "[OPEN SECURE CASE]", 17, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnOpenCase);
            SovietUiStyle.TopLeft((RectTransform)openCase.transform, 318f, 802f, 230f, 58f);

            _recovery = SovietUiStyle.CreateButton("Recovery", card, "[ISSUE RECOVERY KIT]", 19, SovietUiStyle.Moss, SovietUiStyle.Bone, OnRecovery);
            SovietUiStyle.TopLeft((RectTransform)_recovery.transform, 566f, 802f, 340f, 58f);
            _deploy = SovietUiStyle.CreateButton("Deploy", card, "[DEPLOY INTO SECTOR]", 22, SovietUiStyle.Blood, SovietUiStyle.Bone, OnDeploy);
            SovietUiStyle.TopLeft((RectTransform)_deploy.transform, 924f, 802f, 356f, 58f);
            var close = SovietUiStyle.CreateButton("Close", card, "[CLOSE]", 19, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, onClose);
            SovietUiStyle.TopLeft((RectTransform)close.transform, 1090f, 876f, 190f, 48f);

            _status = SovietUiStyle.CreateText("Status", card, string.Empty, 18, SovietUiStyle.BloodBright, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_status, 12);
            SovietUiStyle.TopLeft(_status.rectTransform, 40f, 876f, 1030f, 48f);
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
            _root.SetActive(true);
            Fill(profile, SelectedRaid() ?? raid ?? new RaidDefinition(), recovery ?? new RecoveryEligibilityResult());
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        /// <summary>Re-reads the campaign after a coordinator action; the status line stays.</summary>
        internal void RefreshIfOpen()
        {
            if (IsVisible)
                RefreshFromServices();
        }

        /// <summary>The coordinator owns the selection; null while it has none.</summary>
        private static RaidDefinition SelectedRaid()
        {
            string selected = PluginServices.Coordinator?.SelectedSectorId;
            return string.IsNullOrEmpty(selected) ? null : PluginServices.Catalog?.FindRaid(selected);
        }

        private void Fill(CampaignProfile profile, RaidDefinition raid, RecoveryEligibilityResult recovery)
        {
            _sectorId = raid.SectorId;
            _sector.text = raid.DisplayName;
            _conditions.text = "THREAT: TIER " + raid.ThreatTier + "\n"
                + "LOOT: " + raid.LootTierLabel + "\n"
                + "DAYLIGHT: " + SovietUiStyle.Clock(raid.DaylightDurationSeconds) + "\n"
                + "AREA: " + AreaText(raid) + StashText(raid);
            _exits.text = ExitText(raid, profile);
            _description.text = raid.Description;
            _vault.text = VaultText(raid);
            _case.text = "SECURE CASE: " + SecurePouchPanel.UsedSlots(profile?.SecurePouch) + "/" + SecurePouchPanel.PlannedCapacity(profile) + " SLOTS";
            FillSectors(profile);
            FillContracts(profile);

            int overflow = OverflowCount(profile);
            _overflowBar.SetActive(overflow > 0);
            _overflow.interactable = overflow > 0;
            _overflowText.text = "WARNING: " + overflow + (overflow == 1 ? " ITEM DID" : " ITEMS DID") + " NOT FIT AND WAIT IN HOLDING";
            SovietUiStyle.SetButtonLabel(_overflow, "[CLAIM OVERFLOW (" + overflow + ")]");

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
                AddLine(string.Empty, "— NOTHING EQUIPPED —", string.Empty, SovietUiStyle.BloodBright);

            _kitValue.text = "KIT VALUE AT RISK: " + total + " CR";
            var liquidity = new StringBuilder();
            liquidity.Append("CREDITS ").Append(recovery.AvailableCredits)
                .Append(" + SELLABLE GOODS ").Append(recovery.LiquidatableValue)
                .Append(" = ").Append(recovery.CombinedLiquidity).Append(" CR");
            if (recovery.Eligible)
                liquidity.Append("\nBELOW THE ").Append(recovery.Threshold).Append(" CR LINE: A RECOVERY KIT CAN BE ISSUED.");
            else if (!string.IsNullOrEmpty(recovery.Reason))
                liquidity.Append("\nRECOVERY KIT: ").Append(recovery.Reason);
            _liquidity.text = liquidity.ToString();

            _recovery.interactable = recovery.Eligible;
            _deploy.interactable = profile != null && SectorUnlockPolicy.IsUnlocked(profile, raid);
            FillHeat(profile);
        }

        /// <summary>Sectors with a fixed layout are a rectangle, so their sides can be given too.</summary>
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

        private void FillHeat(CampaignProfile profile)
        {
            var hideout = profile?.Hideout;
            var siege = hideout?.PendingSiege;
            int heat = SiegeText.Heat(hideout);
            var color = SiegeText.HeatColor(hideout);
            _heat.text = "HEAT: " + heat + " / " + SiegeText.MaxHeat;
            _heat.color = color;
            _heatNote.text = SiegeText.HeatNote(hideout);
            _heatNote.color = color;
            _heatFill.color = color;
            _heatRule.color = SovietUiStyle.Alpha(color, 0.6f);
            SovietUiStyle.SetProgress(_heatBar, heat / (float)SiegeText.MaxHeat);

            _siegePending = siege != null;
            _defend.gameObject.SetActive(_siegePending);
            // The list root is the content's grandparent (root / viewport / content).
            SovietUiStyle.TopLeft((RectTransform)_kit.parent.parent, 566f, KitTop, 714f, _siegePending ? KitHeightUnderSiege : KitHeight);
            SovietUiStyle.SetButtonLabel(_deploy, _siegePending ? "[FOREST LOCKED]" : "[DEPLOY INTO SECTOR]");
            if (_siegePending)
            {
                _deploy.interactable = false;
                SovietUiStyle.SetButtonLabel(_defend, "[DEFEND HIDEOUT \u2014 " + SiegeText.Kind(siege.Kind) + " TIER " + siege.ThreatTier + "]");
                if (_status.text.Length == 0)
                    SetStatus(string.Empty, false);
            }
            else if (_status.text == ForestLocked)
            {
                _status.text = string.Empty;
            }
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
            string text = "EXITS\n" + raid.RequiredExtractionCount + "x FIELD RADIO [" + radioHold.ToString("0.#", CultureInfo.InvariantCulture) + "s]";
            var shortcut = raid.ShortcutExtract;
            if (shortcut != null && shortcut.Enabled)
            {
                float shortcutHold = DarkwoodExtraction.Plugin.Extraction.ExtractionService.ResolveHoldDuration(shortcut.DurationSeconds, profile);
                text += "\n1x FLARE/GAS SHORTCUT [" + shortcutHold.ToString("0.#", CultureInfo.InvariantCulture) + "s, LOUDER!]";
            }
            return text;
        }

        /// <summary>Never a promise: a raid may turn out to have no room for its vault.</summary>
        private static string VaultText(RaidDefinition raid)
        {
            var vault = raid.Vault;
            return vault == null || !vault.Enabled ? string.Empty
                : vault.DisplayName + " — SIGNAL UNCONFIRMED\n" + ItemText.Name(vault.KeyTypeId) + " required. Vault presence varies by raid.";
        }

        private void OnOpenCase()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                coordinator.RequestOpenSecurePouch();
                if (IsVisible) // opening the case replaces this sheet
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

            // Cards are kept between refreshes so a gamepad does not lose its selection.
            if (_sectorCards.Count != raids.Count)
            {
                SovietUiStyle.Clear(_strip);
                _sectorCards.Clear();
                float width = (StripWidth - StripGap * (raids.Count - 1)) / Mathf.Max(1, raids.Count);
                for (int i = 0; i < raids.Count; i++)
                    _sectorCards.Add(CreateSectorCard(i * (width + StripGap), width));
            }

            for (int i = 0; i < raids.Count; i++)
            {
                var raid = raids[i];
                var card = _sectorCards[i];
                bool unlocked = SectorUnlockPolicy.IsUnlocked(profile, raid);
                bool selected = string.Equals(raid.SectorId, _sectorId, StringComparison.OrdinalIgnoreCase);
                card.SectorId = raid.SectorId;
                card.Button.interactable = unlocked;
                bool chosen = selected && unlocked;
                SovietUiStyle.SetButtonChosen(card.Button, chosen);
                card.Name.text = raid.DisplayName;
                card.Threat.text = "TIER " + raid.ThreatTier + " — " + SovietUiStyle.Clock(raid.DaylightDurationSeconds) + " DAYLIGHT";
                card.Detail.text = unlocked ? "LOOT: " + raid.LootTierLabel : SectorUnlockPolicy.FormatRequirement(raid);
                // Ash is too faint on the lit card.
                card.Name.color = unlocked ? SovietUiStyle.Bone : SovietUiStyle.Ash;
                card.Threat.color = chosen ? SovietUiStyle.Bone : SovietUiStyle.Ash;
                card.Detail.color = unlocked ? SovietUiStyle.Bone : SovietUiStyle.BloodBright;
                card.Lock.SetActive(!unlocked);
            }
        }

        private SectorCard CreateSectorCard(float x, float width)
        {
            var card = new SectorCard();
            card.Button = SovietUiStyle.CreateButton("Sector", _strip, string.Empty, 18, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => OnSelectSector(card.SectorId));
            var root = (RectTransform)card.Button.transform;
            SovietUiStyle.TopLeft(root, x, 0f, width, 102f);
            card.Name = SovietUiStyle.CreateHeading("Name", root, string.Empty, 21, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(card.Name.rectTransform, 14f, 8f, width - 160f, 30f);
            SovietUiStyle.FitText(card.Name, 13);
            card.Threat = SovietUiStyle.CreateText("Threat", root, string.Empty, 15, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Normal);
            SovietUiStyle.TopLeft(card.Threat.rectTransform, 14f, 40f, width - 160f, 22f);
            SovietUiStyle.FitText(card.Threat, 11);
            card.Detail = SovietUiStyle.CreateText("Detail", root, string.Empty, 15, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.TopLeft(card.Detail.rectTransform, 14f, 68f, width - 28f, 24f);
            SovietUiStyle.FitText(card.Detail, 10);
            var stamp = SovietUiStyle.CreateStamp("Lock", root, "LOCKED", 20, SovietUiStyle.BloodBright, new Vector2(124f, 38f), -5f);
            card.Lock = stamp.transform.parent.gameObject;
            SovietUiStyle.Anchor((RectTransform)card.Lock.transform, new Vector2(1f, 1f), new Vector2(-12f, -14f), new Vector2(124f, 38f));
            return card;
        }

        private void FillContracts(CampaignProfile profile)
        {
            var active = ContractText.Active(profile);
            for (int i = 0; i < ContractLines; i++)
            {
                var line = _contracts[i];
                line.color = SovietUiStyle.Ash;
                line.text = i == 0 && active.Count == 0 ? "— NONE POSTED —" : string.Empty;
                if (i >= active.Count)
                    continue;
                string reason;
                bool ready = ContractText.CanTurnIn(profile, active[i], out reason);
                line.color = ready ? SovietUiStyle.MossBright : SovietUiStyle.Bone;
                line.text = (ready ? "[READY] " : "[" + ContractText.Progress(profile, active[i], false) + "/" + active[i].Target + "] ")
                    + ContractText.Objective(active[i]);
            }
        }

        private void OnSelectSector(string sectorId)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null || string.IsNullOrEmpty(sectorId))
                return;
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
                    SetStatus(left == 0 ? "OVERFLOW CLAIMED" : "OVERFLOW PARTLY CLAIMED — " + left + " STILL IN HOLDING", true);
                else
                    SetStatus(Fallback(coordinator.LastError, "NO ROOM — FREE SOME STASH SLOTS FIRST"), false);
            }
            catch (Exception ex)
            {
                ReportFailure("Overflow claim", ex);
            }
        }

        /// <summary>Counts single items, not stacks, so claiming a part of a stack shows as progress.</summary>
        private static int OverflowCount(CampaignProfile profile)
        {
            return profile?.OverflowItems != null ? InventoryOperations.CountItems(profile.OverflowItems) : 0;
        }

        private void SetStatus(string text, bool ok)
        {
            // While the forest is closed, an otherwise empty line says why.
            if (_siegePending && string.IsNullOrEmpty(text))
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
                AddLine(
                    place,
                    ItemText.Name(item.TypeId) + (item.Amount > 1 ? " x" + item.Amount : string.Empty) + ItemText.Condition(item),
                    issued ? "ISSUED" : value + " CR",
                    SovietUiStyle.Bone);
            }
            return count;
        }

        private void AddLine(string place, string left, string right, Color color)
        {
            var row = SovietUiStyle.CreateRow(_kit, 32f, SovietUiStyle.RowTint);
            float nameLeft = 10f;
            if (place.Length > 0)
            {
                var origin = SovietUiStyle.CreateText("Place", row, place, 14, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Normal);
                SovietUiStyle.TopLeft(origin.rectTransform, 10f, 0f, 84f, 32f);
                nameLeft = 100f;
            }
            var name = SovietUiStyle.CreateText("Name", row, left, 18, color, TextAnchor.MiddleLeft, FontStyle.Normal);
            SovietUiStyle.FitText(name, 12);
            SovietUiStyle.Stretch(name.rectTransform, nameLeft, 0f, 130f, 0f);
            var price = SovietUiStyle.CreateText("Value", row, right, 18, color, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.Anchor(price.rectTransform, new Vector2(1f, 0.5f), new Vector2(-10f, 0f), new Vector2(120f, 32f));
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
            _deploy.interactable = false;
            _status.color = SovietUiStyle.Bone;
            _status.text = "PREPARING DEPLOYMENT...";
            try
            {
                coordinator.RequestDeploy(_sectorId);
                if (coordinator.Phase != SessionPhase.Hideout)
                    return;
                _deploy.interactable = true;
                SetStatus(Fallback(coordinator.LastError, "DEPLOYMENT REFUSED"), false);
            }
            catch (Exception ex)
            {
                _deploy.interactable = true;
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

    /// <summary>Consistent item wording across the paper surfaces.</summary>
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

        /// <summary>Sale value of the whole stack.</summary>
        internal static int Value(SerializedItem item)
        {
            return Mathf.Max(0, EconomyCalculator.GetStackSellValue(item, PluginServices.Catalog));
        }

        /// <summary>Durability and ammunition, or empty when neither applies.</summary>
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

        /// <summary>Units held in the given inventories that may be spent; issued recovery gear never counts.</summary>
        internal static int CountOwned(string typeId, params SerializedInventory[] inventories)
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

    /// <summary>Heat and siege wording shared by the briefing, the dossier, the siege readout and the debrief.</summary>
    internal static class SiegeText
    {
        internal const int MaxHeat = 100;
        private const int HotHeat = 60;

        internal static int Heat(HideoutState hideout)
        {
            return hideout != null ? Mathf.Clamp(hideout.Heat, 0, MaxHeat) : 0;
        }

        /// <summary>A siege that is already waiting outranks whatever the gauge says.</summary>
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
            return heat >= MaxHeat || hideout?.PendingSiege != null ? "SIEGE IMMINENT"
                : heat >= HotHeat ? "HOSTILE SIGNAL RISING"
                : string.Empty;
        }

        internal static string Kind(SiegeKind kind)
        {
            switch (kind)
            {
                case SiegeKind.ScavengerRaid: return "SCAVENGER RAID";
                case SiegeKind.NightfallSwarm: return "NIGHTFALL SWARM";
                default: return "HIDEOUT SIEGE";
            }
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

        /// <summary>Asks for the pending siege. The request returns nothing, so leaving the hideout phase means it began.</summary>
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

    /// <summary>Contract wording shared by the briefing and the merchant dossier.</summary>
    internal static class ContractText
    {
        /// <summary>Unclaimed contracts. A failing board is logged and reads as empty, so it cannot block a deployment.</summary>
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

        /// <summary>Recorded progress, or for deliveries the matching goods already in the stash.</summary>
        internal static int Progress(CampaignProfile profile, ContractProgressEntry entry, bool ready)
        {
            if (ready || entry.Completed)
                return entry.Target;
            int progress = entry.Progress;
            var definition = Definition(entry);
            if (definition != null && definition.Kind == ContractObjectiveKind.DeliverItems && profile != null && profile.HomeInventory != null)
                progress = Mathf.Max(progress, ItemText.CountOwned(definition.TargetItemTypeId, profile.HomeInventory.Stash));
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
                case ContractObjectiveKind.LootLastTransmission: return "OPEN A LAST TRANSMISSION CACHE" + where;
                case ContractObjectiveKind.OpenVault: return (entry.Target > 1 ? "UNLOCK " + entry.Target + " VAULTS" : "UNLOCK A VAULT") + where;
                case ContractObjectiveKind.ExtractNightfall: return "EXTRACT AFTER NIGHTFALL" + where;
                default: return definition.Title;
            }
        }
    }
}
