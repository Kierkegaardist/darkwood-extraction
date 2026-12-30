using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The map of the sectors, and beside it a leaf about what the player takes along.</summary>
    internal sealed class DeployBriefingPanel : PaperPanel
    {
        private const int NoSlot = -1;
        private const int MissingItemsShown = 4;
        private const int SitesPerRow = 3;
        private const int RoomyRows = 4;
        private const float LeafLeft = 1214f;
        private const float LeafRight = 1692f;
        private const float LeafMiddle = 1450f;
        private const string DeployName = "Deploy";
        private const string InsuranceVoidNote = "INSURANCE: VOID IF ABANDONED OR GAME CLOSED";
        private const string BaseInvalidPrefix = "BASE INVALID:";
        private const string ForestLocked = "HIDEOUT UNDER THREAT: DEFEND FIRST";
        private static readonly string[] TabNames = { "GEAR", "KITS", "JOBS", "SECTOR" };
        private static readonly string[] SectorIcons = { "med_cottage_tree_01", "gridObj_trees_3_01", "big_church_ruins_01", "big_swamp_lake_02" };

        private CampaignProfile _profile;
        private RaidDefinition _raid = new RaidDefinition();
        private RaidConditionDefinition _condition;
        private RecoveryEligibilityResult _recovery = new RecoveryEligibilityResult();
        private string _sectorId;
        /// <summary>A sector that is only looked at, because it cannot be chosen yet.</summary>
        private string _lockedId;
        private int _tab;
        private bool _siegePending;
        /// <summary>Empty while the openings of the hideout comply.</summary>
        private string _baseProblem = string.Empty;
        /// <summary>The preset whose next EQUIP click accepts missing items.</summary>
        private int _partialSlot = NoSlot;
        /// <summary>The terms on screen. The fee sent with a deployment is always the one shown here.</summary>
        private InsuranceQuote _quote = new InsuranceQuote();
        private bool _insureGear;
        private bool _canInsure;
        private bool _deploying;

        internal DeployBriefingPanel(Transform parent, Action onClose)
            : base(parent, "DeployBriefing", onClose)
        {
        }

        protected override string FirstName
        {
            get { return DeployName; }
        }

        internal void Show(CampaignProfile profile, RaidDefinition raid, RecoveryEligibilityResult recovery)
        {
            SetStatus(string.Empty, true);
            _partialSlot = NoSlot;
            _lockedId = null;
            _deploying = false;
            // A refused deployment shows the panel again while it is open; that must not drop the insurance silently.
            if (!IsVisible)
            {
                _insureGear = false;
                _tab = 0;
                Open();
            }

            Fill(profile, SelectedRaid() ?? raid ?? new RaidDefinition(), recovery ?? new RecoveryEligibilityResult());
        }

        internal void Hide()
        {
            _partialSlot = NoSlot;
            _insureGear = false;
            Close();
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

        private void RefreshFromServices()
        {
            RaidDefinition raid = SelectedRaid() ?? PluginServices.Catalog?.FindRaid(_sectorId);
            Fill(PluginServices.Coordinator?.CurrentProfile, raid ?? new RaidDefinition(),
                PluginServices.TradeService?.CheckRecoveryEligibility() ?? new RecoveryEligibilityResult());
        }

        private void Fill(CampaignProfile profile, RaidDefinition raid, RecoveryEligibilityResult recovery)
        {
            _profile = profile;
            _recovery = recovery;
            _sectorId = raid.SectorId;
            RaidDefinition shown = _lockedId != null ? PluginServices.Catalog?.FindRaid(_lockedId) ?? raid : raid;
            // The same roll the deployment makes, so what is shown here is what will be played.
            _condition = RaidConditionService.RollForSector(profile, shown.SectorId);
            _raid = RaidConditionService.ApplyToRaid(shown, _condition);

            var audit = HideoutOpeningPolicy.Analyze(PluginServices.Catalog?.Furniture, profile);
            _baseProblem = audit != null && !audit.IsCompliant ? BaseInvalidPrefix + " " + audit.Summary + " " + ModKeys.Tag(ModKey.Build) : string.Empty;
            _siegePending = profile?.Hideout?.PendingSiege != null;
            if (_siegePending)
                _partialSlot = NoSlot;
            if (StatusText.Length == 0 || StatusText == ForestLocked || StatusText.StartsWith(BaseInvalidPrefix, StringComparison.Ordinal))
                SetStatus(string.Empty, true);

            HomeInventorySnapshot home = profile?.HomeInventory;
            _quote = (home != null && PluginServices.Catalog != null ? RaidInsurancePolicy.Quote(home, PluginServices.Catalog, profile) : null) ?? new InsuranceQuote();
            _canInsure = _quote.Enabled && _quote.EligibleCount > 0 && profile.Credits >= _quote.Fee && !_siegePending;
            _insureGear &= _canInsure;
            Redraw();
        }

        // ---- Pages ----

        protected override void DrawSheets()
        {
            Paper.SingleLeaf(Sheets, 1118f, 61f);
            Paper.Sheet(Sheets, Paper.MapSheet, Rect.zero, 145f, 36f, 1010f, 1010f, false);
        }

        protected override void Draw()
        {
            Paper.Tabs(Under, 1750f, 118f, TabNames, _tab, index =>
            {
                _tab = index;
                Redraw();
            });
            DrawSectors();
            DrawPlace();
            switch (_tab)
            {
                case 0: DrawGear(); break;
                case 1: DrawKits(); break;
                case 2: DrawJobs(); break;
                default: DrawDetails(); break;
            }

            DrawAction();
        }

        private void DrawSectors()
        {
            Paper.Write(Body, 244f, 143f, "SECTOR", Paper.Title, Paper.Ink, Side.Left);
            HideoutState hideout = _profile?.Hideout;
            Paper.Write(Body, 1044f, 138f, "HEAT   " + SiegeText.Heat(hideout) + " / " + SiegeText.MaxHeat, Paper.Body, Paper.Red, Side.Right);
            Paper.Rule(Body, 242f, 161f, 807f);
            List<RaidDefinition> raids = (PluginServices.Catalog?.Raids?.Raids ?? new List<RaidDefinition>()).Where(raid => raid != null).ToList();
            string shown = HomeOf(_raid);
            for (int i = 0; i < raids.Count; i++)
            {
                RaidDefinition raid = raids[i];
                float x = Mathf.Round(310f + i * 635f / Mathf.Max(1, raids.Count - 1));
                bool open = SectorUnlockPolicy.IsUnlocked(_profile, raid);
                UnityEngine.UI.Image icon = Paper.MapIcon(Body, SectorIcons[i % SectorIcons.Length], x, 246f, i % 4 == 1 || i % 4 == 2 ? 3f : 2f);
                if (icon != null && !open)
                    icon.color = new Color(1f, 1f, 1f, 0.45f);
                if (string.Equals(raid.SectorId, shown, StringComparison.OrdinalIgnoreCase))
                    Paper.Ring(Body, x, 241f, 161f, 119f, Paper.Red);
                Paper.WriteFit(Body, x, 342f, raid.DisplayName, Paper.Body, open ? Paper.Ink : Paper.Grey, Side.Center, 205f);
                Paper.Zone(Body, "Sector" + raid.SectorId, x - 100f, 178f, 200f, 186f, x - 60f, 354f, 120f, () => OnPickSector(raid));
            }

            Paper.Rule(Body, 246f, 384f, 794f);
        }

        private void DrawPlace()
        {
            Writing title = Paper.WriteFit(Body, 246f, 458f, _raid.DisplayName, Paper.Title, Paper.Ink, Side.Left, 480f);
            Writing daylight = Paper.Write(Body, 1040f, 452f, "DAYLIGHT   " + SovietUiStyle.Clock(_raid.DaylightDurationSeconds), Paper.Body, Paper.Ink, Side.Right);
            WarOffensive offensive = WarPolicy.OffensiveOf(_profile?.War);
            if (offensive != null && string.Equals(offensive.SectorId, _raid.SectorId, StringComparison.OrdinalIgnoreCase))
            {
                float from = 246f + title.Width + 16f, to = 1040f - daylight.Width - 16f;
                Paper.WriteFit(Body, (from + to) / 2f, 452f, WarPolicy.NameOf(offensive.FactionId) + " OFFENSIVE", Paper.Body, Paper.Red, Side.Center, to - from);
            }

            Writing threat = Paper.Write(Body, 247f, 509f, "THREAT  " + _raid.ThreatTier + " / 4");
            Writing loot = Paper.Write(Body, 1040f, 510f, _raid.LootTierLabel, Paper.Body, Paper.Ink, Side.Right);
            if (ConditionText.IsSpecial(_condition?.DisplayName))
            {
                float from = 247f + threat.Width + 24f, to = 1040f - loot.Width - 24f;
                Paper.WriteFit(Body, (from + to) / 2f, 510f, _condition.DisplayName, Paper.Body, Paper.Red, Side.Center, to - from);
            }

            if (_raid.IsBase)
                DrawBase();
            else
                DrawSites();
            Paper.Rule(Body, 242f, 899f, 807f);
            string hold = DarkwoodExtraction.Plugin.Extraction.ExtractionService.ResolveHoldDuration(_raid.ExtractionDurationSeconds, _profile).ToString("0.#", CultureInfo.InvariantCulture);
            Paper.Write(Body, 246f, 952f, _raid.RequiredExtractionCount + "X FIELD RADIO / " + hold + "S");
            if (_raid.Vault != null && _raid.Vault.Enabled)
                Paper.WriteFit(Body, 1040f, 952f, _raid.Vault.DisplayName, Paper.Body, Paper.Ink, Side.Right, 380f);
            RaidDefinition other = OtherSide(PluginServices.Catalog?.FindRaid(_raid.SectorId));
            if (other == null)
                return;
            bool open = SectorUnlockPolicy.IsUnlocked(_profile, other);
            string name = (other.IsBase ? "BASE  " : "SECTOR  ") + other.DisplayName + (open ? string.Empty : "  /  LOCKED");
            InkButton button = Paper.Verb(Body, "OtherSide", 640f, 1001f, name, Paper.Body, open ? Paper.Red : Paper.Grey, Side.Center, 760f, () => OnPickSector(other));
            Paper.Rule(Body, 640f - button.Label.rectTransform.sizeDelta.x / 2f, 1012f, button.Label.rectTransform.sizeDelta.x);
        }

        /// <summary>Who holds what, how firmly, and what the last raid changed.</summary>
        private void DrawSites()
        {
            List<WarArea> areas = WarPolicy.StateOf(_profile, PluginServices.Catalog).Areas.FindAll(a => string.Equals(a.SectorId, _raid.SectorId, StringComparison.OrdinalIgnoreCase));
            int index = 0;
            foreach (WarArea area in areas)
            {
                RaidAreaConfig config = _raid.Territory.Find(a => string.Equals(a.LandmarkId, area.LandmarkId, StringComparison.OrdinalIgnoreCase));
                if (config == null || index >= 2 * SitesPerRow)
                    continue;
                float x = 363f + index % SitesPerRow * 277f, y = 594f + index / SitesPerRow * 174f;
                index++;
                bool contested = WarPolicy.IsContested(area.Holder, area.Hold, area.Rival);
                Paper.Swatch(Body, area.Holder, x - 87f, y - 42f, 177, 85);
                Paper.MapIcon(Body, area.LandmarkId, x, y, 2f);
                float line = y + (contested ? 64f : 73f);
                Paper.WriteFit(Body, x, line, config.DisplayName + (config.IsBase ? " (HOME)" : string.Empty), Paper.Body, Paper.Ink, Side.Center, 268f);
                line += contested ? 30f : 35f;
                string change = area.Taken ? "  NEW" : area.Delta != 0 ? "  " + SovietUiStyle.Signed(area.Delta) : string.Empty;
                Paper.WriteFit(Body, x, line, WarPolicy.NameOf(area.Holder) + (area.Holder.Length > 0 ? " " + area.Hold + "%" : string.Empty) + change,
                    Paper.Body, area.Taken ? Paper.Red : Paper.Grey, Side.Center, 268f);
                if (contested)
                    Paper.WriteFit(Body, x, line + 29f, "VS " + WarPolicy.NameOf(area.Rival), Paper.Body, Paper.Red, Side.Center, 268f);
            }
        }

        private void DrawBase()
        {
            CampaignProfile profile = _profile;
            if (profile != null && (profile.Population?.People == null || profile.Population.People.Count == 0))
            {
                // Before the first raid nobody has been counted yet.
                profile = profile.Clone();
                PeopleRoster.EnsureInitialized(profile);
            }

            string faction = _raid.HomeFactionId;
            Person chief;
            List<Person> men = BasePolicy.Residents(profile, faction, out chief), friends, enemies;
            var state = BasePolicy.StateOf(profile?.War, faction);
            int wounded = men.FindAll(p => p.WoundedFor > 0).Count;
            bool hostile = FactionStandingPolicy.GetStance(profile, faction) == FactionStance.Hostile, poor = BasePolicy.IsPoor(profile?.War, faction);
            Person next = chief == null ? BasePolicy.NextChief(profile, faction) : null;
            PeopleRoster.Known(profile, faction, out friends, out enemies);
            Paper.Swatch(Body, faction, 246f, 556f, 177, 85);
            Paper.Write(Body, 446f, 612f, WarPolicy.NameOf(faction), Paper.Title, Paper.Ink, Side.Left);
            float y = 672f;
            Line("MEN", men.Count + "/" + PeopleRoster.FactionSize + (wounded > 0 ? "  WOUNDED " + wounded : string.Empty), Paper.Ink);
            Line("TRADE", hostile ? "HOSTILE" : "STOCK +" + BasePolicy.StockOf(profile?.War, faction) + (poor ? "  PRICES +15%" : string.Empty), hostile ? Paper.Red : Paper.Ink);
            Line("CHIEF", chief != null ? chief.Name + BasePolicy.AttitudeOf(chief)
                : next == null ? "NONE" : next.Name + BasePolicy.AttitudeOf(next) + " IN " + TeamPanel.Raids(state.ChiefGoneFor), chief != null ? Paper.Ink : Paper.Grey);
            Line("ARMORY", state.ArmoryEmptyFor > 0 ? "EMPTY " + TeamPanel.Raids(state.ArmoryEmptyFor) : chief != null ? "KEY: CHIEF" : "OPEN", Paper.Ink);
            Line("KNOWN", friends.Count + enemies.Count == 0 ? "NOBODY" : "FRIENDS " + friends.Count + "  ENEMIES " + enemies.Count, enemies.Count > 0 ? Paper.Red : Paper.Ink);
            Line(state.HitFor > 0 ? "DAMAGED" : state.BeatenFor > 0 ? "WEAKER" : "DEATHS", state.HitFor > 0 ? TeamPanel.Raids(state.HitFor) : state.BeatenFor > 0 ? TeamPanel.Raids(state.BeatenFor) : "PERMANENT",
                state.HitFor > 0 || state.BeatenFor > 0 ? Paper.Red : Paper.Ink);

            void Line(string label, string text, Color color)
            {
                Paper.Write(Body, 247f, y, label, Paper.Body, Paper.Grey, Side.Left);
                Paper.WriteFit(Body, 446f, y, text, Paper.Body, color, Side.Left, 594f);
                y += 41f;
            }
        }

        // ---- The leaf ----

        private void Head(string title, string right)
        {
            Paper.Write(Body, LeafLeft, 151f, title, Paper.Title, Paper.Ink, Side.Left);
            if (right.Length > 0)
                Paper.Write(Body, 1701f, 145f, right, Paper.Body, Paper.Red, Side.Right);
            Paper.Rule(Body, 1211f, 170f, 486f);
        }

        private void DrawGear()
        {
            Head("CARRIED", "LOST ON DEATH");
            float top = 194f;
            // What waits for the player comes first.
            int overflow = OverflowCount(_profile);
            if (_profile != null && RaidInsurancePolicy.HasMaturedDeliveries(_profile))
            {
                Claim("CLAIM INSURANCE", RaidInsurancePolicy.CountMaturedItems(_profile), OnClaimInsurance);
            }

            if (overflow > 0)
                Claim("CLAIM OVERFLOW", overflow, OnClaimOverflow);

            HomeInventorySnapshot home = _profile?.HomeInventory;
            List<KeyValuePair<string, SerializedItem>> items = new List<KeyValuePair<string, SerializedItem>>();
            Collect("HOTBAR", home?.Hotbar, items);
            Collect("CARRIED", home?.PlayerInventory, items);
            float bottom = 602f;
            bool roomy = items.Count <= RoomyRows && top < 200f;
            float pitch = roomy ? 97f : 66f;
            RectTransform list = Roll("Gear", 1200f, top, 500f, bottom - top);
            int total = 0;
            for (int i = 0; i < items.Count; i++)
            {
                SerializedItem item = items[i].Value;
                int value = ItemText.Value(item);
                total += value;
                bool issued = item.Origin == ItemOrigin.IssuedRecovery;
                bool insured = _insureGear && _quote.EligibleInstanceIds != null && _quote.EligibleInstanceIds.Contains(item.InstanceId ?? string.Empty);
                float middle = i * pitch + (roomy ? 48f : pitch / 2f);
                Paper.Item(list, item, 57f, middle, roomy ? 96f : 62f);
                Writing amount = Paper.Write(list, 482f, middle + 12f, (insured ? "INS  " : string.Empty) + Mathf.Max(1, item.Amount), Paper.Body, Paper.Ink, Side.Right);
                Paper.WriteFit(list, 134f, middle + 12f, ItemText.Name(item.TypeId), Paper.Body, Paper.Ink, Side.Left, 336f - amount.Width);
                string detail = ItemText.Name(item.TypeId).ToUpperInvariant() + ItemText.Condition(item) + "   " + (issued ? "ISSUED" : value + " CR") + "   " + items[i].Key + (insured ? "   INSURED" : string.Empty);
                InkButton zone = Paper.Zone(list, "Item" + i, 0f, i * pitch, 490f, pitch, 134f, middle + 23f, 180f, null);
                zone.Entered = () => SetStatus(detail, true);
            }

            Paper.SetHeight(list, items.Count * pitch);
            if (items.Count == 0)
                Paper.Write(Body, LeafLeft, 254f, "NOTHING EQUIPPED", Paper.Body, Paper.Red, Side.Left);

            Paper.Rule(Body, 1210f, 610f, 490f);
            Paper.Write(Body, LeafLeft, 663f, "GEAR VALUE");
            Paper.Write(Body, LeafRight, 663f, total + " CR", Paper.Body, Paper.Ink, Side.Right);
            DrawInsurance();
            string slots = SecureCaseSlots.UsedSlots(_profile?.SecurePouch) + " / " + SecureCaseSlots.PlannedCapacity(_profile);
            Paper.Verb(Body, "SecureCase", LeafLeft, 782f, "SECURE CASE   " + slots, Paper.Body, Paper.Ink, Side.Left, 480f, OnOpenCase);
            Paper.Rule(Body, 1213f, 804f, 490f);

            void Claim(string text, int count, Action act)
            {
                Paper.Verb(Body, text, LeafLeft, top + 24f, text, Paper.Body, Paper.Red, Side.Left, 380f, act);
                Paper.Write(Body, LeafRight, top + 24f, count.ToString(), Paper.Body, Paper.Red, Side.Right);
                top += 48f;
            }
        }

        private void DrawInsurance()
        {
            if (!_canInsure)
            {
                string reason = !_quote.Enabled ? "UNAVAILABLE" : _quote.EligibleCount == 0 ? "NO ITEMS" : _siegePending ? "DEFEND FIRST" : "NEEDS " + _quote.Fee + " CR";
                InkButton refused = Paper.Verb(Body, "Insure", LeafLeft, 719f, "INSURE", Paper.Body, Paper.Grey, Side.Left, 240f,
                    () => SetStatus(Fallback((_quote.RefusalReason ?? string.Empty).ToUpperInvariant(), "INSURANCE: " + reason), false));
                refused.SetInk(Paper.Grey);
                Paper.Write(Body, LeafRight, 719f, reason, Paper.Body, Paper.Grey, Side.Right);
                return;
            }

            Paper.Verb(Body, "Insure", LeafLeft, 719f, (_insureGear ? "INSURED" : "INSURE") + " " + _quote.EligibleCount, Paper.Body, Paper.Ink, Side.Left, 300f, OnToggleInsurance);
            float width = Writing.WidthOf((_insureGear ? "INSURED" : "INSURE") + " " + _quote.EligibleCount, Paper.Body);
            Paper.Write(Body, LeafRight, 719f, "-" + _quote.Fee + " CR", Paper.Body, Paper.Ink, Side.Right);
            if (_insureGear)
                Paper.Ring(Body, LeafLeft + width / 2f, 706f, width + 44f, 61f, Paper.Red);
            else
                Paper.Rule(Body, LeafLeft, 730f, width);
        }

        private static void Collect(string place, SerializedInventory inventory, List<KeyValuePair<string, SerializedItem>> into)
        {
            foreach (SerializedSlot slot in inventory?.Slots ?? new List<SerializedSlot>())
            {
                if (slot?.Item != null && !string.IsNullOrEmpty(slot.Item.TypeId))
                    into.Add(new KeyValuePair<string, SerializedItem>(place, slot.Item));
            }
        }

        private void DrawKits()
        {
            Head("KITS", string.Empty);
            List<LoadoutPreset> presets = _profile?.LoadoutPresets;
            for (int i = 0; i < CampaignProfile.LoadoutPresetSlots; i++)
            {
                int slot = i;
                float y = 226f + i * 124f;
                LoadoutPreset preset = presets != null && i < presets.Count ? presets[i] : null;
                bool partial = preset != null && i == _partialSlot;
                Paper.Write(Body, LeafLeft, y, "KIT " + (i + 1));
                Paper.Write(Body, LeafRight, y, preset == null ? "EMPTY" : (preset.Entries?.Count ?? 0) + " ITEMS", Paper.Body, Paper.Grey, Side.Right);
                if (preset != null && !_siegePending)
                    Paper.Verb(Body, "Equip" + i, LeafLeft, y + 45f, partial ? "EQUIP AVAILABLE" : "EQUIP", Paper.Body, partial ? Paper.Red : Paper.Ink, Side.Left, 320f, () => OnEquipPreset(slot));
                if (_profile != null && !_siegePending)
                    Paper.Verb(Body, "Save" + i, LeafRight, y + 45f, "SAVE", Paper.Body, Paper.Ink, Side.Right, 140f, () => OnSavePreset(slot));
                Paper.Rule(Body, 1211f, y + 69f, 488f);
            }

            Paper.Write(Body, LeafLeft, 602f, "RECOVERY KIT");
            Paper.Write(Body, LeafRight, 602f, "BELOW " + _recovery.Threshold + " CR", Paper.Body, Paper.Grey, Side.Right);
            Paper.Write(Body, LeafLeft, 645f, "CREDITS " + _recovery.AvailableCredits + " + GEAR " + _recovery.LiquidatableValue, Paper.Body, Paper.Grey, Side.Left);
            Paper.Write(Body, LeafRight, 688f, _recovery.CombinedLiquidity + " CR", Paper.Body, Paper.Ink, Side.Right);
            if (_recovery.Eligible)
                Paper.Verb(Body, "Recovery", LeafLeft, 740f, "TAKE FOR FREE", Paper.Body, Paper.Red, Side.Left, 480f, OnRecovery);
            else
                Paper.WriteLines(Body, LeafLeft, 740f, _recovery.Reason, Paper.Body, Paper.Grey, 480f);
            Paper.Rule(Body, 1213f, 804f, 490f);
        }

        private void DrawJobs()
        {
            Head("JOBS", string.Empty);
            RectTransform list = Roll("Jobs", 1200f, 186f, 500f, 610f);
            float y = 40f;
            foreach (ContractProgressEntry entry in ContractText.Active(_profile))
            {
                string reason;
                bool ready = ContractText.CanTurnIn(_profile, entry, out reason);
                Job(ContractText.Objective(entry), ready ? "READY" : ContractText.Progress(_profile, entry, false) + " / " + entry.Target, "CONTRACT", ready);
            }

            foreach (RadioCall call in (_profile?.War?.Calls ?? new List<RadioCall>()).FindAll(c => c.Accepted))
            {
                int done = call.Kind == RadioCallKind.Supply ? Math.Min(call.Amount, DiplomacyPolicy.CountOwned(_profile, call, PluginServices.Catalog)) : call.Done;
                Job(DiplomacyPolicy.Describe(call, PluginServices.Catalog), done + " / " + call.Amount, WarPolicy.NameOf(call.FactionId), done >= call.Amount);
            }

            if (y < 41f)
                Paper.Write(list, 14f, y, "NONE", Paper.Body, Paper.Grey, Side.Left);
            Paper.SetHeight(list, y);
            Paper.Rule(Body, 1213f, 804f, 490f);

            void Job(string text, string progress, string from, bool ready)
            {
                Paper.Write(list, 14f, y, from, Paper.Body, Paper.Grey, Side.Left);
                Paper.Write(list, 486f, y, progress, Paper.Body, ready ? Paper.Red : Paper.Ink, Side.Right);
                y = Paper.WriteLines(list, 14f, y + 36f, text, Paper.Body, Paper.Ink, 474f);
                Paper.Zone(list, "Job" + y, 0f, y - 90f, 490f, 90f, 0f, 0f, 0f, null);
                y += 22f;
            }
        }

        /// <summary>Everything about the sector that has no place on the map.</summary>
        private void DrawDetails()
        {
            Head("SECTOR", string.Empty);
            RectTransform list = Roll("Details", 1200f, 186f, 500f, 610f);
            float y = 40f;
            if (ConditionText.IsSpecial(_condition?.DisplayName))
            {
                Entry("CONDITION", _condition.DisplayName, Paper.Red);
                Entry(string.Empty, _condition.Summary, Paper.Ink);
            }

            Entry("AREA", AreaText(_raid), Paper.Ink);
            if (_raid.FieldCaches != null && _raid.FieldCaches.Enabled && _raid.FieldCaches.Count > 0)
                Entry("STASHES", _raid.FieldCaches.Count + " UNMARKED", Paper.Ink);
            FactionDescriptor faction = FactionStandingPolicy.Find(FactionStandingPolicy.HomeFactionForSector(_raid.SectorId, PluginServices.Catalog));
            if (faction != null)
            {
                Entry("TURF", faction.ShortName + "  REP " + SovietUiStyle.Signed(FactionStandingPolicy.GetStanding(_profile, faction.FactionId))
                    + "  " + FactionStandingPolicy.FormatStanceLabel(FactionStandingPolicy.GetStance(_profile, faction.FactionId)) + "  MEN " + PeopleRoster.CountMen(_profile, faction.FactionId) + "/" + PeopleRoster.FactionSize, Paper.Ink);
                FactionDescriptor rival = FactionStandingPolicy.Find(faction.RivalFactionId);
                if (rival != null)
                    Entry("RIVAL", rival.ShortName + "  REP " + SovietUiStyle.Signed(FactionStandingPolicy.GetStanding(_profile, rival.FactionId)), Paper.Ink);
                List<Person> escort = DiplomacyPolicy.Escort(_profile, _raid);
                if (escort.Count > 0)
                    Entry("ESCORT", string.Join(", ", escort.ConvertAll(p => p.Name).ToArray()), Paper.Ink);
            }

            Entry("EXIT", _raid.RequiredExtractionCount + "X FIELD RADIO / " + Hold(_raid.ExtractionDurationSeconds), Paper.Ink);
            if (_raid.ShortcutExtract != null && _raid.ShortcutExtract.Enabled)
                Entry("SHORTCUT", "FLARE OR GAS / " + Hold(_raid.ShortcutExtract.DurationSeconds) + " / LOUD", Paper.Ink);
            if (_raid.Vault != null && _raid.Vault.Enabled)
                Entry("VAULT", _raid.Vault.DisplayName + " / KEY: " + ItemText.Name(_raid.Vault.KeyTypeId), Paper.Ink);
            if (!string.IsNullOrEmpty(_raid.EntryKeyTypeId))
                Entry("ENTRY", ItemText.Name(_raid.EntryKeyTypeId) + "  " + CountEntryKeys(_profile, _raid) + " / 1", HasEntryKey(_profile, _raid) ? Paper.Ink : Paper.Red);
            string known = TeamPanel.KnownOf(_profile, _raid.SectorId);
            if (known.Length > 0)
                Entry("KNOWN", known, Paper.Ink);
            foreach (Person man in TripPolicy.MissingIn(_profile, _raid.SectorId))
                Entry("MISSING", man.Name + " / " + TeamPanel.Raids(man.MissingFor) + " LEFT", Paper.Red);
            string heat = SiegeText.HeatNote(_profile?.Hideout);
            if (heat.Length > 0)
                Entry("HEAT", heat, Paper.Red);
            Paper.SetHeight(list, y);
            Paper.Rule(Body, 1213f, 804f, 490f);

            void Entry(string label, string text, Color color)
            {
                Paper.Write(list, 14f, y, label, Paper.Body, Paper.Grey, Side.Left);
                y = Paper.WriteLines(list, 190f, y, text, Paper.Body, color, 300f) + 10f;
            }
        }

        private string Hold(float seconds)
        {
            return DarkwoodExtraction.Plugin.Extraction.ExtractionService.ResolveHoldDuration(seconds, _profile).ToString("0.#", CultureInfo.InvariantCulture) + "S";
        }

        /// <summary>The one thing to do here, or what stands against it in the same place.</summary>
        private void DrawAction()
        {
            string reason = Refusal();
            if (reason == null)
            {
                bool defend = _siegePending;
                if (defend)
                {
                    var siege = _profile.Hideout.PendingSiege;
                    Paper.WriteFit(Body, LeafMiddle, 991f, SiegeText.Kind(siege.Kind, siege.AttackerFactionId) + "  TIER " + siege.ThreatTier, Paper.Body, Paper.Red, Side.Center, 480f);
                }
                else if (!string.IsNullOrEmpty(_raid.EntryKeyTypeId))
                {
                    Paper.WriteFit(Body, LeafMiddle, 991f, "-1 " + ItemText.Name(_raid.EntryKeyTypeId), Paper.Body, Paper.Grey, Side.Center, 480f);
                }

                Paper.Verb(Body, DeployName, LeafMiddle, 913f, defend ? "DEFEND" : "DEPLOY", Paper.Title, Paper.Red, Side.Center, 260f, defend ? (Action)OnDefend : OnDeploy);
                Paper.Ring(Body, 1452f, 893f, 284f, 103f, Paper.Red);
                return;
            }

            List<string> lines = Paper.Wrap(reason, Paper.Body, 480f);
            for (int i = 0; i < lines.Count && i < 3; i++)
                Paper.WriteFit(Body, LeafMiddle, 881f - (Mathf.Min(3, lines.Count) - 1) * 16f + i * 32f, lines[i], Paper.Body, Paper.Red, Side.Center, 480f);
            Paper.Verb(Body, DeployName, LeafMiddle, 975f, "LOCKED", Paper.Title, Paper.Grey, Side.Center, 260f, () => SetStatus(reason, false));
        }

        private string Refusal()
        {
            if (_baseProblem.Length > 0)
                return _baseProblem;
            if (_siegePending)
                return null;
            if (!SectorUnlockPolicy.IsUnlocked(_profile, _raid))
                return SectorUnlockPolicy.FormatRequirement(_profile, _raid, PluginServices.Catalog);
            if (_profile == null || HasEntryKey(_profile, _raid))
                return _profile == null ? "NO CAMPAIGN" : null;
            string key = ItemText.Name(_raid.EntryKeyTypeId).ToUpperInvariant();
            return ItemText.CountOwned(_raid.EntryKeyTypeId, new[] { _profile.SecurePouch }) > 0 ? key + " IS IN THE SECURE CASE" : "MISSING " + key;
        }

        /// <summary>Keys the deployment can use up: carried or stored, never issued ones or those in the secure case.</summary>
        private static int CountEntryKeys(CampaignProfile profile, RaidDefinition raid)
        {
            return ItemText.CountOwned(raid.EntryKeyTypeId, InventoryOperations.EnumerateAllInventories(profile?.HomeInventory));
        }

        private static bool HasEntryKey(CampaignProfile profile, RaidDefinition raid)
        {
            return raid == null || string.IsNullOrEmpty(raid.EntryKeyTypeId) || CountEntryKeys(profile, raid) > 0;
        }

        /// <summary>The sector around a base. Any other raid is its own.</summary>
        private static string HomeOf(RaidDefinition raid)
        {
            return raid == null ? string.Empty : raid.IsBase ? FactionStandingPolicy.Find(raid.HomeFactionId)?.HomeSectorId ?? raid.SectorId : raid.SectorId;
        }

        /// <summary>From a sector to the base in it, and back.</summary>
        private static RaidDefinition OtherSide(RaidDefinition raid)
        {
            ContentCatalog catalog = PluginServices.Catalog;
            return raid == null || catalog == null ? null : raid.IsBase ? catalog.FindRaid(HomeOf(raid))
                : catalog.Bases.Raids.Find(b => string.Equals(HomeOf(b), raid.SectorId, StringComparison.OrdinalIgnoreCase));
        }

        private static string AreaText(RaidDefinition raid)
        {
            string blocks = raid.ExpectedChunkCount + (raid.ExpectedChunkCount == 1 ? " BLOCK" : " BLOCKS");
            RaidMapLayoutConfig layout = raid.MapLayout;
            return layout == null || !layout.Enabled ? blocks
                : (layout.PlayableColMax - layout.PlayableColMin + 1) + "X" + (layout.PlayableRowMax - layout.PlayableRowMin + 1) + " / " + blocks;
        }

        // ---- What can be done ----

        private void OnPickSector(RaidDefinition raid)
        {
            if (!SectorUnlockPolicy.IsUnlocked(_profile, raid))
            {
                _lockedId = raid.SectorId;
                RefreshFromServices();
                SetStatus(raid.DisplayName + ": " + SectorUnlockPolicy.FormatRequirement(_profile, raid, PluginServices.Catalog), false);
                return;
            }

            IRaidCoordinator coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            _lockedId = null;
            _partialSlot = NoSlot;
            try
            {
                coordinator.SelectSector(raid.SectorId);
                bool selected = string.Equals(coordinator.SelectedSectorId, raid.SectorId, StringComparison.OrdinalIgnoreCase);
                RefreshFromServices();
                SetStatus(selected ? string.Empty : Fallback(coordinator.LastError, "SECTOR REFUSED"), selected);
            }
            catch (Exception ex)
            {
                ReportFailure("Sector selection", ex);
            }
        }

        private void OnToggleInsurance()
        {
            _insureGear = !_insureGear;
            try
            {
                RefreshFromServices();
                SetStatus(_insureGear ? InsuranceVoidNote : string.Empty, true);
            }
            catch (Exception ex)
            {
                _insureGear = false;
                ReportFailure("Insurance", ex);
            }
        }

        private void OnDefend()
        {
            string error;
            if (!SiegeText.TryStartSiege(out error))
                SetStatus(error, false);
        }

        private void OnOpenCase()
        {
            IRaidCoordinator coordinator = PluginServices.Coordinator;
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
                    ShowPresetResult(coordinator, result, "KIT " + (slot + 1) + " EQUIPPED", "KIT REFUSED");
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
                var result = coordinator.RequestSaveLoadoutPreset(slot, "KIT " + (slot + 1));
                RefreshFromServices();
                ShowPresetResult(coordinator, result, "KIT " + (slot + 1) + " SAVED", "KIT NOT SAVED");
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

        /// <summary>What keeps the player from leaving is said again whenever there is nothing newer to say.</summary>
        private new void SetStatus(string text, bool ok)
        {
            bool blocked = string.IsNullOrEmpty(text) && (_baseProblem.Length > 0 || _siegePending);
            base.SetStatus(!blocked ? text : _baseProblem.Length > 0 ? _baseProblem : ForestLocked, ok && !blocked);
        }

        private void OnRecovery()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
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

        private void OnDeploy()
        {
            IRaidCoordinator coordinator = PluginServices.Coordinator;
            if (coordinator == null || _deploying || Refusal() != null)
                return;
            _deploying = true;
            SetStatus("PREPARING DEPLOYMENT...", true);
            try
            {
                coordinator.RequestDeploy(_sectorId, _insureGear ? new DeploymentOptions { Insure = true, QuotedInsuranceFee = _quote.Fee } : null);
                if (coordinator.Phase == SessionPhase.Hideout)
                    SetStatus(Fallback(coordinator.LastError, "DEPLOYMENT REFUSED"), false);
            }
            catch (Exception ex)
            {
                ReportFailure("Deployment", ex);
            }
            finally
            {
                _deploying = false;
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
                : heat >= HotHeat ? "HIGH"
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
                case ContractObjectiveKind.EliminateHvt: return "KILL A SECTOR BOSS" + where;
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
