using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The radio desk: the four factions, what can be settled with each, who holds what, and what they ask for.</summary>
    internal sealed class RadioPanel
    {
        private const float Width = 1220f;
        private const float Height = 850f;
        private const float FactionWidth = 262f;
        private const float FactionHeight = 100f;
        private const float ActionX = 24f + FactionWidth + 16f;
        private const float ActionWidth = 420f;
        private const float MapX = ActionX + ActionWidth + 16f;
        private const float MapWidth = Width - MapX - 24f;
        private const float Top = 68f;
        private const float UpperHeight = 4f * FactionHeight + 3f * 8f;
        private const float CallsY = Top + UpperHeight + 44f;

        private sealed class FactionCard
        {
            public string Id;
            public UButton Button;
            public Text Rep;
            public Text Men;
            public Text Weak;
            public Text Peace;
            public Text Friends;
            public Text Enemies;
        }

        private sealed class ActionRow
        {
            public RadioAction Action;
            public UButton Button;
            public Text Note;
        }

        private readonly GameObject _root;
        private readonly UButton _close;
        private readonly FactionCard[] _factions = new FactionCard[4];
        private readonly List<ActionRow> _actions = new List<ActionRow>();
        private readonly Text _name;
        private readonly Text _member;
        private readonly UButton _summon;
        private readonly Text _summonNote;
        private readonly RectTransform _map;
        private readonly RectTransform _calls;
        private readonly UButton _travel;
        private readonly HideoutFeedback _feedback;

        private string _faction = "trader";
        private string _sector = string.Empty;
        private string _landmark = string.Empty;
        private bool _leaveAsked;

        internal RadioPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("Radio", parent, new Vector2(Width, Height), "FIELD RADIO", string.Empty);
            _root = card.gameObject;
            _close = HideoutPower.CreateCloseButton(card, onClose);

            for (int i = 0; i < _factions.Length; i++)
            {
                var descriptor = FactionStandingPolicy.All[i];
                var one = _factions[i] = new FactionCard { Id = descriptor.FactionId };
                one.Button = SovietUiStyle.CreateButton("Faction" + i, card, string.Empty, 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => Pick(one.Id));
                SovietUiStyle.TopLeft((RectTransform)one.Button.transform, 24f, Top + i * (FactionHeight + 8f), FactionWidth, FactionHeight);
                var bar = SovietUiStyle.CreatePanel("Colour", one.Button.transform, FactionCombatAdapter.GetFactionAccentColor(descriptor.FactionId), false);
                SovietUiStyle.TopLeft(bar.rectTransform, 0f, 0f, 5f, FactionHeight);
                Line(one.Button.transform, 16, SovietUiStyle.Bone, 16f, 8f, FactionWidth - 28f, 24f).text = descriptor.ShortName;
                var style = Line(one.Button.transform, 11, SovietUiStyle.Ember, 112f, 8f, FactionWidth - 124f, 24f);
                style.alignment = TextAnchor.MiddleRight;
                style.text = WarPolicy.StyleOf(descriptor.FactionId);
                var attack = Line(one.Button.transform, 11, SovietUiStyle.Ember, 152f, 45f, FactionWidth - 164f, 16f);
                attack.alignment = TextAnchor.MiddleRight;
                attack.text = AssaultStyle.Of(descriptor.FactionId).Text;
                one.Rep = Line(one.Button.transform, 12, SovietUiStyle.Ash, 16f, 29f, 132f, 16f);
                one.Weak = Line(one.Button.transform, 11, SovietUiStyle.BloodBright, 152f, 29f, FactionWidth - 164f, 16f);
                one.Weak.alignment = TextAnchor.MiddleRight;
                one.Men = Line(one.Button.transform, 12, SovietUiStyle.Ash, 16f, 45f, 132f, 16f);
                one.Peace = Line(one.Button.transform, 12, SovietUiStyle.MossBright, 16f, 77f, FactionWidth - 28f, 16f);
                one.Friends = Line(one.Button.transform, 12, SovietUiStyle.MossBright, 16f, 61f, 100f, 16f);
                one.Enemies = Line(one.Button.transform, 12, SovietUiStyle.BloodBright, 112f, 61f, FactionWidth - 124f, 16f);
                one.Enemies.alignment = TextAnchor.MiddleRight;
            }

            var plate = SovietUiStyle.CreatePanel("Actions", card, SovietUiStyle.SurfaceInset, false);
            SovietUiStyle.TopLeft(plate.rectTransform, ActionX, Top, ActionWidth, UpperHeight);
            SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.BorderMid);
            _name = SovietUiStyle.CreateHeading("Name", plate.transform, string.Empty, 20, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_name, 12);
            SovietUiStyle.TopLeft(_name.rectTransform, 14f, 8f, 200f, 28f);
            _member = Line(plate.transform, 12, SovietUiStyle.Ember, 216f, 10f, ActionWidth - 230f, 24f);
            _member.alignment = TextAnchor.MiddleRight;
            float y = 44f;
            foreach (var action in new[] { RadioAction.Truce, RadioAction.Supplies, RadioAction.Ceasefire, RadioAction.Attack, RadioAction.Join })
            {
                var row = new ActionRow { Action = action };
                row.Button = SovietUiStyle.CreateButton(action.ToString(), plate.transform, string.Empty, 13, SovietUiStyle.Moss, SovietUiStyle.Bone, () => Act(row.Action));
                SovietUiStyle.TopLeft((RectTransform)row.Button.transform, 14f, y, ActionWidth - 28f, 34f);
                row.Note = Line(plate.transform, 11, SovietUiStyle.Ash, 18f, y + 35f, ActionWidth - 36f, 18f);
                _actions.Add(row);
                y += 62f;
            }
            _summon = SovietUiStyle.CreateButton("Summon", plate.transform, string.Empty, 13, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, Summon);
            SovietUiStyle.TopLeft((RectTransform)_summon.transform, 14f, y, ActionWidth - 28f, 34f);
            _summonNote = Line(plate.transform, 11, SovietUiStyle.Ash, 18f, y + 35f, ActionWidth - 36f, 18f);

            _map = SovietUiStyle.CreateScrollArea("Map", card, MapX, Top, MapWidth, UpperHeight, 2f);
            var heading = SovietUiStyle.CreateHeading("CallsHeading", card, "RADIO CALLS", 14, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(heading.rectTransform, 24f, CallsY - 32f, 400f, 26f);
            _travel = SovietUiStyle.CreateButton("Travel", card, string.Empty, 13, SovietUiStyle.Moss, SovietUiStyle.Bone, Travel);
            SovietUiStyle.TopLeft((RectTransform)_travel.transform, Width - 24f - 360f, CallsY - 38f, 360f, 32f);
            _calls = SovietUiStyle.CreateScrollArea("Calls", card, 24f, CallsY, Width - 48f, 4f * 58f + 12f, 2f);
            _feedback = new HideoutFeedback(card, "Radio", 24f, Height - 52f, Width - 48f, 36f);
            _root.SetActive(false);
        }

        private static Text Line(Transform parent, int size, Color color, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText("Line", parent, string.Empty, size, color, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
            return text;
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _factions[Math.Max(0, Array.FindIndex(_factions, f => f.Id == _faction))].Button.gameObject; }
        }

        internal void Show()
        {
            _feedback.Clear();
            _leaveAsked = false;
            _root.SetActive(true);
            Refresh();
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh();
        }

        private void Pick(string factionId)
        {
            _faction = factionId;
            _leaveAsked = false;
            _feedback.Clear();
            Refresh();
        }

        private void Refresh()
        {
            var service = PluginServices.Diplomacy;
            var profile = service?.Prepare(PluginServices.Coordinator?.CurrentProfile);
            if (profile == null)
                return;
            FillFactions(profile);
            FillActions(service, profile);
            var home = PluginServices.Catalog?.FindBaseOf(_faction);
            bool open = SectorUnlockPolicy.IsUnlocked(profile, home);
            _travel.interactable = open;
            SovietUiStyle.SetButtonLabel(_travel, home == null ? "NO BASE" : open ? "DEPLOY: " + home.DisplayName : home.DisplayName + ": " + SectorUnlockPolicy.FormatRequirement(profile, home, PluginServices.Catalog));
            int area = HideoutPower.PadIndex(_map), call = HideoutPower.PadIndex(_calls);
            FillMap(profile);
            FillCalls(service, profile);
            HideoutPower.RestorePad(_map, area);
            HideoutPower.RestorePad(_calls, call);
            HideoutPower.KeepPadSelection(FirstSelected);
        }

        private void FillFactions(CampaignProfile profile)
        {
            foreach (var one in _factions)
            {
                var war = profile.War;
                int rep = FactionStandingPolicy.GetStanding(profile, one.Id);
                var stance = FactionStandingPolicy.GetStance(profile, one.Id);
                one.Rep.text = "REP " + SovietUiStyle.Signed(rep) + "  " + FactionStandingPolicy.FormatStanceLabel(stance);
                one.Rep.color = stance == FactionStance.Hostile ? SovietUiStyle.BloodBright : stance == FactionStance.Friendly ? SovietUiStyle.MossBright : SovietUiStyle.Ash;
                one.Men.text = "MEN " + PeopleRoster.CountMen(profile, one.Id) + "/" + PeopleRoster.FactionSize + "  AREAS " + war.Areas.Count(a => a.Holder == one.Id);
                int weaker = BasePolicy.WeakerFor(war, one.Id);
                one.Weak.text = weaker > 0 ? "WEAKER: " + weaker + (weaker == 1 ? " RAID" : " RAIDS") : string.Empty;
                PeopleRoster.Known(profile, one.Id, out var friends, out var enemies);
                one.Friends.text = friends.Count > 0 ? "FRIENDS " + friends.Count : string.Empty;
                one.Enemies.text = enemies.Count > 0 ? "ENEMIES " + enemies.Count + ": " + enemies[0].GrudgeFor + (enemies[0].GrudgeFor == 1 ? " RAID" : " RAIDS") : string.Empty;
                string rival = FactionStandingPolicy.RivalOf(one.Id);
                int truce = DiplomacyPolicy.RaidsOfPeace(war, DiplomacyPolicy.Player, one.Id);
                int ceasefire = DiplomacyPolicy.RaidsOfPeace(war, one.Id, rival);
                one.Peace.text = string.Join("  ", new[]
                {
                    DiplomacyPolicy.IsMember(war, one.Id) ? "MEMBER +" + DiplomacyPolicy.Share(war) + " CR/RAID" : string.Empty,
                    truce > 0 ? "TRUCE " + truce : string.Empty,
                    ceasefire > 0 ? "CEASEFIRE " + ceasefire : string.Empty,
                    war.Orders.Any(o => o.FactionId == one.Id) ? "ATTACK ORDERED" : string.Empty
                }.Where(t => t.Length > 0).ToArray());
                SovietUiStyle.SetButtonChosen(one.Button, one.Id == _faction);
            }
        }

        private void FillActions(DiplomacyService service, CampaignProfile profile)
        {
            var war = profile.War;
            string name = WarPolicy.NameOf(_faction);
            string rival = WarPolicy.NameOf(FactionStandingPolicy.RivalOf(_faction));
            bool member = DiplomacyPolicy.IsMember(war, _faction);
            _name.text = name;
            int next = DiplomacyPolicy.NextRankAt(war);
            _member.text = member ? DiplomacyPolicy.RankName(war) + "  " + war.Service + (next > 0 ? "/" + next : string.Empty) : "RIVAL: " + rival;
            foreach (var row in _actions)
            {
                string label, effect;
                switch (row.Action)
                {
                    case RadioAction.Truce:
                        label = "TRUCE  \u2212" + DiplomacyPolicy.TruceCredits(profile, _faction) + " CR";
                        effect = "NOT HOSTILE FOR " + DiplomacyPolicy.TruceRaids + " RAIDS. A KILL BREAKS IT";
                        break;
                    case RadioAction.Supplies:
                        label = "SEND SUPPLIES  \u2212" + DiplomacyPolicy.SupplyCredits + " CR";
                        effect = "REP +1, UP TO +" + DiplomacyPolicy.SupplyMaxStanding
                            + (DiplomacyPolicy.HasEnemies(profile, _faction) ? ". ENEMIES \u2212" + DiplomacyPolicy.SupplyGrudge + " RAIDS" : string.Empty);
                        break;
                    case RadioAction.Ceasefire:
                        label = "CEASEFIRE WITH " + rival + "  \u2212" + DiplomacyPolicy.CeasefireCredits + " CR";
                        effect = "NO FIGHTING BETWEEN THEM FOR " + DiplomacyPolicy.CeasefireRaids + " RAIDS";
                        break;
                    case RadioAction.Attack:
                        int cost = DiplomacyPolicy.AttackCost(profile, _faction);
                        var target = war.Areas.Find(a => a.SectorId == _sector && a.LandmarkId == _landmark);
                        var stormed = target != null && member ? DiplomacyPolicy.FindStormed(PluginServices.Catalog, target) : null;
                        label = stormed != null ? "STORM " + stormed.DisplayName : "ATTACK" + (target != null ? " " + WarPolicy.AreaName(PluginServices.Catalog, target) : string.Empty) + (cost > 0 ? "  \u2212" + cost + " CR" : string.Empty);
                        effect = stormed != null ? "JOB: TOGETHER WITH YOUR FACTION" : "AFTER THE NEXT RAID";
                        break;
                    default:
                        label = member ? (_leaveAsked ? "CONFIRM: LEAVE" : "LEAVE") + "  REP \u2212" + DiplomacyPolicy.LeavePenalty : "JOIN";
                        effect = member ? DiplomacyPolicy.RankEffect(war) : rival + " REP " + DiplomacyPolicy.JoinRivalStanding + ". JOBS PAY +40%. RANKS";
                        break;
                }
                var action = row.Action == RadioAction.Join && member ? RadioAction.Leave : row.Action;
                string refusal = service.Refusal(profile, action, _faction, _sector, _landmark);
                SovietUiStyle.SetButtonLabel(row.Button, label);
                row.Button.interactable = refusal == null;
                row.Note.text = refusal ?? effect;
                row.Note.color = refusal != null ? SovietUiStyle.BloodBright : SovietUiStyle.Ash;
            }

            int credits = PluginServices.Catalog?.Merchants?.RadioCallInCost ?? 0;
            int fuel = HideoutPower.Cost(profile, HideoutPower.RadioCost);
            string merchant = PluginServices.Catalog?.FindMerchant(_faction)?.DisplayName.ToUpperInvariant() ?? string.Empty;
            string summonRefusal = merchant.Length == 0 ? "NO SIGNAL" : HideoutPower.Refusal(PluginServices.HideoutActions?.QuoteRadioCallIn(profile, _faction));
            SovietUiStyle.SetButtonLabel(_summon, "SUMMON " + merchant + "  \u2212" + credits + " CR  \u2212" + fuel + " FUEL");
            _summon.interactable = summonRefusal == null;
            _summonNote.text = summonRefusal ?? "MERCHANT AT THE HIDEOUT";
            _summonNote.color = summonRefusal != null ? SovietUiStyle.BloodBright : SovietUiStyle.Ash;
        }

        private void FillMap(CampaignProfile profile)
        {
            SovietUiStyle.Clear(_map);
            string sector = null;
            foreach (var area in profile.War.Areas)
            {
                if (area.SectorId != sector)
                {
                    sector = area.SectorId;
                    var head = SovietUiStyle.CreateRow(_map, 26f, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.9f));
                    Line(head, 13, SovietUiStyle.Ember, 10f, 3f, MapWidth - 50f, 20f).text = (PluginServices.Catalog.FindRaid(sector)?.DisplayName ?? sector).ToUpperInvariant();
                }
                var config = PluginServices.Catalog.FindRaid(area.SectorId)?.Territory.Find(a => a.LandmarkId == area.LandmarkId);
                bool contested = WarPolicy.IsContested(area.Holder, area.Hold, area.Rival);
                bool chosen = area.SectorId == _sector && area.LandmarkId == _landmark;
                var row = SovietUiStyle.CreateRow(_map, 26f, Color.clear);
                string sectorId = area.SectorId, landmarkId = area.LandmarkId;
                var button = SovietUiStyle.CreateButton("Area", row, string.Empty, 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () =>
                {
                    _sector = sectorId;
                    _landmark = landmarkId;
                    _leaveAsked = false;
                    Refresh();
                });
                SovietUiStyle.Stretch((RectTransform)button.transform, 0f, 0f, 0f, 0f);
                SovietUiStyle.SetButtonChosen(button, chosen);
                Line(button.transform, 12, SovietUiStyle.Bone, 10f, 3f, 170f, 20f).text = (config?.DisplayName ?? area.LandmarkId) + (config?.IsBase == true ? " [HOME]" : string.Empty);
                var holder = Line(button.transform, 12, HolderColor(area.Holder), 184f, 3f, 200f, 20f);
                holder.text = WarPolicy.NameOf(area.Holder) + (contested ? " VS " + WarPolicy.NameOf(area.Rival) : string.Empty);
                var hold = Line(button.transform, 12, contested ? SovietUiStyle.Ember : SovietUiStyle.Ash, 384f, 3f, MapWidth - 384f - 30f, 20f);
                hold.alignment = TextAnchor.MiddleRight;
                hold.text = area.Holder.Length == 0 ? string.Empty : area.Hold + "%" + (area.Taken ? " NEW" : area.Delta != 0 ? " " + SovietUiStyle.Signed(area.Delta) : string.Empty);
            }
        }

        private static Color HolderColor(string side)
        {
            return side.Length == 0 ? SovietUiStyle.Ash : side == WarPolicy.Mutants ? SovietUiStyle.BloodBright : FactionCombatAdapter.GetFactionAccentColor(side);
        }

        private void FillCalls(DiplomacyService service, CampaignProfile profile)
        {
            SovietUiStyle.Clear(_calls);
            var calls = DiplomacyPolicy.OpenCalls(profile.War);
            if (calls.Count == 0)
            {
                var none = SovietUiStyle.CreateRow(_calls, 56f, SovietUiStyle.RowTint);
                Line(none, 13, SovietUiStyle.Ash, 14f, 16f, 600f, 24f).text = (profile.Upgrades?.FieldRadioLevel ?? 0) < 1 ? "FIELD RADIO DESK LV 1" : "NO CALLS";
                return;
            }
            foreach (var call in calls)
            {
                string id = call.Id;
                var row = SovietUiStyle.CreateRow(_calls, 56f, SovietUiStyle.RowTint);
                Line(row, 14, FactionCombatAdapter.GetFactionAccentColor(call.FactionId), 14f, 6f, 160f, 22f).text = WarPolicy.NameOf(call.FactionId);
                Line(row, 14, SovietUiStyle.Bone, 180f, 6f, 620f, 22f).text = DiplomacyPolicy.Describe(call, PluginServices.Catalog);
                string progress = call.Kind != RadioCallKind.Supply && call.Kind != RadioCallKind.Truce ? call.Done + "/" + call.Amount
                    : call.Kind == RadioCallKind.Supply ? DiplomacyPolicy.CountOwned(profile, call, PluginServices.Catalog) + "/" + call.Amount : string.Empty;
                string reward = call.Kind == RadioCallKind.Truce ? "FREE" : (call.Credits > 0 ? "+" + call.Credits + " CR  " : string.Empty) + "REP +" + call.Standing;
                Line(row, 12, SovietUiStyle.Ember, 180f, 29f, 360f, 20f).text = reward;
                Line(row, 12, SovietUiStyle.Ash, 14f, 29f, 160f, 20f).text = "RAIDS LEFT: " + call.RaidsLeft;
                Line(row, 12, SovietUiStyle.Bone, 550f, 29f, 250f, 20f).text = progress;

                var main = call.Accepted && call.Kind == RadioCallKind.Supply ? RadioAction.DeliverCall : RadioAction.AcceptCall;
                string refusal = service.Refusal(profile, main, id);
                var accept = SovietUiStyle.CreateButton("Accept", row, main == RadioAction.DeliverCall ? "DELIVER" : call.Accepted ? "ACCEPTED" : "ACCEPT", 13, SovietUiStyle.Moss,
                    SovietUiStyle.Bone, () => Send(main, id));
                SovietUiStyle.TopLeft((RectTransform)accept.transform, 820f, 10f, 160f, 36f);
                accept.interactable = refusal == null;
                var decline = SovietUiStyle.CreateButton("Decline", row, call.Accepted ? "ABANDON" : "DECLINE", 13, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone,
                    () => Send(RadioAction.DeclineCall, id));
                SovietUiStyle.TopLeft((RectTransform)decline.transform, 990f, 10f, 140f, 36f);
            }
        }

        private void Act(RadioAction action)
        {
            if (action == RadioAction.Join && DiplomacyPolicy.IsMember(PluginServices.Coordinator?.CurrentProfile?.War, _faction))
            {
                if (!_leaveAsked)
                {
                    _leaveAsked = true;
                    Refresh();
                    return;
                }
                action = RadioAction.Leave;
            }
            Send(action, _faction);
        }

        private void Send(RadioAction action, string subject)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            _leaveAsked = false;
            string message;
            bool done = coordinator.RequestRadio(action, subject, _sector, _landmark, out message);
            _feedback.Set(done ? message : string.IsNullOrEmpty(coordinator.LastError) ? "NO SIGNAL" : coordinator.LastError.ToUpperInvariant(), done);
            if (done)
                DarkwoodAssetBridge.PlayConfirm();
            Refresh();
        }

        /// <summary>To the deployment screen, with their base chosen.</summary>
        private void Travel()
        {
            var coordinator = PluginServices.Coordinator;
            var home = PluginServices.Catalog?.FindBaseOf(_faction);
            if (coordinator == null || home == null)
                return;
            coordinator.SelectSector(home.SectorId);
            (PluginServices.Presentation as RaidPresentationController)?.HideRadio();
            coordinator.HandleInteraction(InteractionKind.DeployMap, "radio_travel", coordinator.SessionGenerationId);
        }

        private void Summon()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            coordinator.RequestCallMerchant(_faction);
            bool done = string.IsNullOrEmpty(coordinator.LastError);
            _feedback.Set(done ? "MERCHANT ON THE WAY" : coordinator.LastError.ToUpperInvariant(), done);
            Refresh();
        }
    }
}
