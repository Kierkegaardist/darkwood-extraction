using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The player's men: who comes along, and what they carry.</summary>
    internal sealed class TeamPanel
    {
        private const int AmmoStep = 5;
        private const float Width = 940f;
        private const float Height = 830f;
        private const float ListWidth = 290f;
        private const float ManHeight = 58f;
        private const float WeaponHeight = 48f;
        private const float RightX = 24f + ListWidth + 16f;
        private const float RightWidth = Width - RightX - 24f;
        private const float UnitsPerMetre = 20f;
        private const float GearHeight = 214f;
        private const float RulesHeight = 128f;
        private static readonly FireRule[] Rules = { FireRule.Free, FireRule.Return, FireRule.Hold };

        private readonly GameObject _root;
        private readonly UButton _close;
        private readonly Text _counts;
        private readonly RectTransform _men;
        private readonly GameObject _detail;
        private readonly Text _empty;
        private readonly Text _name;
        private readonly Text _state;
        private readonly Text _record;
        private readonly RectTransform _weaponIcon;
        private readonly Text _weapon;
        private readonly Text _weaponStats;
        private readonly Text _rounds;
        private readonly RectTransform _roundsBar;
        private readonly UButton _ammoOne;
        private readonly UButton _ammoFill;
        private readonly UButton _unarm;
        private readonly RectTransform _meleeIcon;
        private readonly Text _melee;
        private readonly Text _meleeStats;
        private readonly UButton _meleeBack;
        private readonly UButton[] _fire = new UButton[3];
        private readonly UButton[] _targets = new UButton[4];
        private readonly UButton _lastResort;
        private readonly UButton _copyRules;
        private readonly Text _bandages;
        private readonly UButton _bandageGive;
        private readonly UButton _bandageTake;
        private readonly Text _storage;
        private readonly RectTransform _weapons;
        private readonly UButton _squad;
        private readonly UButton _duty;
        private readonly UButton _dismiss;
        private readonly HideoutFeedback _feedback;

        private readonly TripView _trips;
        private readonly UButton _tripsButton;
        private readonly UButton _meal;
        private readonly UButton _supply;
        private readonly UButton _autoSupply;
        private readonly List<string> _party = new List<string>();

        private bool _plansTrip;
        private string _chosen;
        private bool _dismissArmed;

        internal TeamPanel(Transform parent, Action onClose)
        {
            RectTransform card = SovietUiStyle.CreateDocumentCard("Team", parent, new Vector2(Width, Height), "TEAM", string.Empty);
            _root = card.gameObject;
            _close = HideoutPower.CreateCloseButton(card, onClose);
            _counts = SovietUiStyle.CreateHeading("Counts", card, string.Empty, 16, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_counts.rectTransform, 24f, 64f, ListWidth, 30f);
            SovietUiStyle.FitText(_counts, 11);
            _men = SovietUiStyle.CreateScrollArea("Men", card, 24f, 98f, ListWidth, Height - 98f - 78f - 92f, 4f);
            _supply = SovietUiStyle.CreateButton("Supply", card, "SUPPLY ALL", 13, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => Change("hand out supplies", s => s.SupplyAll()));
            SovietUiStyle.TopLeft((RectTransform)_supply.transform, 24f, Height - 78f - 84f, ListWidth * 0.5f - 3f, 38f);
            _autoSupply = SovietUiStyle.CreateButton("AutoSupply", card, string.Empty, 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone,
                () => Change("change auto supply", s => s.SetAutoSupply(Profile?.Population?.AutoSupply != true)));
            SovietUiStyle.TopLeft((RectTransform)_autoSupply.transform, 24f + ListWidth * 0.5f + 3f, Height - 78f - 84f, ListWidth * 0.5f - 3f, 38f);
            _tripsButton = SovietUiStyle.CreateButton("TripsButton", card, "TRIPS", 15, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, ToggleTrips);
            SovietUiStyle.TopLeft((RectTransform)_tripsButton.transform, 24f, Height - 78f - 42f, ListWidth * 0.5f - 3f, 42f);
            _meal = SovietUiStyle.CreateButton("Meal", card, string.Empty, 12, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () =>
            {
                Change("serve a meal", s => s.Feed());
                if (TeamPolicy.Hungry(Profile).Count == 0)
                    PluginServices.Team?.ServeMeal();
            });
            SovietUiStyle.TopLeft((RectTransform)_meal.transform, 24f + ListWidth * 0.5f + 3f, Height - 78f - 42f, ListWidth * 0.5f - 3f, 42f);
            _trips = new TripView(card, RightX, 64f, RightWidth, Height - 64f - 78f, SendParty, () =>
            {
                _feedback.Clear();
                Refresh();
            });

            _empty = SovietUiStyle.CreateHeading("Empty", card, string.Empty, 16, SovietUiStyle.Ash, TextAnchor.MiddleCenter);
            SovietUiStyle.TopLeft(_empty.rectTransform, RightX, 98f, RightWidth, 120f);

            RectTransform detail = SovietUiStyle.NewRect("Detail", card);
            SovietUiStyle.TopLeft(detail, RightX, 64f, RightWidth, Height - 64f - 78f);
            _detail = detail.gameObject;
            _name = SovietUiStyle.CreateHeading("Name", detail, string.Empty, 24, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_name.rectTransform, 0f, 0f, 290f, 34f);
            SovietUiStyle.FitText(_name, 14);
            _squad = SovietUiStyle.CreateButton("Squad", detail, string.Empty, 14, SovietUiStyle.Moss, SovietUiStyle.Bone, ToggleSquad);
            SovietUiStyle.TopLeft((RectTransform)_squad.transform, RightWidth - 290f, 0f, 170f, 38f);
            _dismiss = SovietUiStyle.CreateButton("Dismiss", detail, string.Empty, 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Ash, Dismiss);
            SovietUiStyle.TopLeft((RectTransform)_dismiss.transform, RightWidth - 112f, 0f, 112f, 38f);
            _state = Line(detail, "State", 13, SovietUiStyle.Ember, 0f, 40f, RightWidth - 300f, 22f);
            _record = Line(detail, "Record", 12, SovietUiStyle.Ash, 0f, 62f, RightWidth - 300f, 20f);
            _duty = SovietUiStyle.CreateButton("Duty", detail, string.Empty, 11, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, ToggleDuty);
            SovietUiStyle.TopLeft((RectTransform)_duty.transform, RightWidth - 290f, 44f, 290f, 34f);

            Image plate = SovietUiStyle.CreatePanel("Gear", detail, SovietUiStyle.SurfaceInset, false);
            SovietUiStyle.TopLeft(plate.rectTransform, 0f, 90f, RightWidth, GearHeight);
            SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.BorderMid);
            _weaponIcon = SovietUiStyle.NewRect("Icon", plate.transform);
            SovietUiStyle.TopLeft(_weaponIcon, 12f, 10f, 56f, 56f);
            _weapon = SovietUiStyle.CreateHeading("Weapon", plate.transform, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_weapon.rectTransform, 82f, 6f, RightWidth - 212f, 24f);
            SovietUiStyle.FitText(_weapon, 11);
            _weaponStats = Line(plate.transform, "Stats", 12, SovietUiStyle.Ash, 82f, 28f, RightWidth - 212f, 18f);
            _rounds = Line(plate.transform, "Rounds", 13, SovietUiStyle.Bone, 82f, 47f, RightWidth - 212f, 20f);
            _unarm = SovietUiStyle.CreateButton("Unarm", plate.transform, "TAKE BACK", 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone,
                () => Change("take back a weapon", s => s.Unarm(_chosen)));
            SovietUiStyle.TopLeft((RectTransform)_unarm.transform, RightWidth - 122f, 12f, 110f, 34f);
            _roundsBar = SovietUiStyle.CreateProgressBar("RoundsBar", plate.transform, BarStyle.Neutral);
            SovietUiStyle.TopLeft(_roundsBar, 12f, 77f, RightWidth - 24f - 272f, 26f);
            _ammoOne = SovietUiStyle.CreateButton("AmmoOne", plate.transform, "+" + AmmoStep, 13, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => GiveAmmo(AmmoStep));
            SovietUiStyle.TopLeft((RectTransform)_ammoOne.transform, RightWidth - 274f, 73f, 80f, 34f);
            _ammoFill = SovietUiStyle.CreateButton("AmmoFill", plate.transform, "FILL", 13, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => GiveAmmo(int.MaxValue));
            SovietUiStyle.TopLeft((RectTransform)_ammoFill.transform, RightWidth - 186f, 73f, 174f, 34f);

            SovietUiStyle.CreateDivider(plate.transform, 12f, 113f, RightWidth - 24f, 1f, SovietUiStyle.BorderMid);
            _meleeIcon = SovietUiStyle.NewRect("MeleeIcon", plate.transform);
            SovietUiStyle.TopLeft(_meleeIcon, 12f, 120f, 44f, 44f);
            _melee = SovietUiStyle.CreateHeading("Melee", plate.transform, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_melee.rectTransform, 82f, 119f, RightWidth - 212f, 24f);
            SovietUiStyle.FitText(_melee, 11);
            _meleeStats = Line(plate.transform, "MeleeStats", 12, SovietUiStyle.Ash, 82f, 142f, RightWidth - 212f, 18f);
            _meleeBack = SovietUiStyle.CreateButton("MeleeBack", plate.transform, "TAKE BACK", 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone,
                () => Change("take back a weapon", s => s.Unarm(_chosen, true)));
            SovietUiStyle.TopLeft((RectTransform)_meleeBack.transform, RightWidth - 122f, 125f, 110f, 34f);
            SovietUiStyle.CreateDivider(plate.transform, 12f, 169f, RightWidth - 24f, 1f, SovietUiStyle.BorderMid);

            _bandages = Line(plate.transform, "Bandages", 13, SovietUiStyle.Bone, 12f, 174f, RightWidth - 24f - 272f, 34f);
            _bandageGive = SovietUiStyle.CreateButton("BandageGive", plate.transform, "+1", 13, SovietUiStyle.EmberDeep, SovietUiStyle.Bone,
                () => Change("hand over a bandage", s => s.GiveBandage(_chosen, false)));
            SovietUiStyle.TopLeft((RectTransform)_bandageGive.transform, RightWidth - 274f, 174f, 80f, 34f);
            _bandageTake = SovietUiStyle.CreateButton("BandageTake", plate.transform, "TAKE BACK", 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone,
                () => Change("take back a bandage", s => s.GiveBandage(_chosen, true)));
            SovietUiStyle.TopLeft((RectTransform)_bandageTake.transform, RightWidth - 186f, 174f, 174f, 34f);

            Image rules = SovietUiStyle.CreatePanel("Rules", detail, SovietUiStyle.SurfaceInset, false);
            SovietUiStyle.TopLeft(rules.rectTransform, 0f, 90f + GearHeight + 8f, RightWidth, RulesHeight);
            SovietUiStyle.CreateFrame("Rule", rules.transform, SovietUiStyle.BorderMid);
            Line(rules.transform, "RuleLabel", 12, SovietUiStyle.Ember, 12f, 8f, 92f, 32f).text = "RULE";
            float third = (RightWidth - 24f - 92f - 12f) / 3f;
            for (int i = 0; i < _fire.Length; i++)
            {
                FireRule rule = Rules[i];
                _fire[i] = SovietUiStyle.CreateButton("Fire" + i, rules.transform, FirePolicy.LabelOf(rule), 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => SetRules(man => man.Fire = rule));
                SovietUiStyle.TopLeft((RectTransform)_fire[i].transform, 104f + i * (third + 6f), 8f, third, 32f);
            }
            Line(rules.transform, "TargetLabel", 12, SovietUiStyle.Ember, 12f, 46f, 92f, 32f).text = "SHOOT AT";
            float fourth = (RightWidth - 24f - 92f - 18f) / 4f;
            for (int i = 0; i < _targets.Length; i++)
            {
                GunTargets kind = FirePolicy.Kinds[i];
                _targets[i] = SovietUiStyle.CreateButton("Target" + i, rules.transform, FirePolicy.LabelOf(kind), 12, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => SetRules(man => man.GunTargets ^= kind));
                SovietUiStyle.TopLeft((RectTransform)_targets[i].transform, 104f + i * (fourth + 6f), 46f, fourth, 32f);
            }
            _lastResort = SovietUiStyle.CreateButton("LastResort", rules.transform, "LAST RESORT: SHOOT ANYTHING WHEN BADLY HURT", 11, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => SetRules(man => man.LastResort = !man.LastResort));
            SovietUiStyle.TopLeft((RectTransform)_lastResort.transform, 12f, 86f, RightWidth - 24f - 136f, 32f);
            _copyRules = SovietUiStyle.CreateButton("CopyRules", rules.transform, "COPY TO ALL", 12, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => Change("copy the rules", s => s.CopyRules(_chosen)));
            SovietUiStyle.TopLeft((RectTransform)_copyRules.transform, RightWidth - 142f, 86f, 130f, 32f);
            float below = 90f + GearHeight + 8f + RulesHeight + 6f;

            _storage = Line(detail, "Storage", 12, SovietUiStyle.Ember, 0f, below, RightWidth, 22f);
            _weapons = SovietUiStyle.CreateScrollArea("Weapons", detail, 0f, below + 24f, RightWidth, Height - 64f - 78f - below - 24f, 3f);

            _feedback = new HideoutFeedback(card, "Team", 24f, Height - 66f, Width - 48f, 42f);
            _root.SetActive(false);
        }

        private static Text Line(Transform parent, string name, int size, Color color, float x, float y, float width, float height)
        {
            Text text = SovietUiStyle.CreateText(name, parent, string.Empty, size, color, TextAnchor.MiddleLeft, FontStyle.Bold);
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
            get { return _detail.activeSelf ? _squad.gameObject : _close.gameObject; }
        }

        private static CampaignProfile Profile
        {
            get { return PluginServices.Coordinator?.CurrentProfile; }
        }

        internal void Show(string personId)
        {
            _feedback.Clear();
            if (!string.IsNullOrEmpty(personId))
                _chosen = personId;
            _dismissArmed = false;
            _plansTrip = false;
            _party.Clear();
            _trips.ClearSupplies();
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

        // ---- what it shows ----

        private void Refresh()
        {
            CampaignProfile profile = Profile;
            List<Person> men = TeamPolicy.Members(profile);
            FurnitureCatalogConfig furniture = PluginServices.Catalog.Furniture;
            TeamConfig config = PluginServices.Catalog.Team;
            int free = TeamPolicy.FreeBeds(furniture, profile);
            int squad = men.Count(p => p.InSquad && p.WoundedFor == 0);
            _counts.text = "SQUAD " + squad + "/" + config.SquadSize + "  \u2022  FREE BEDS " + free;

            Person chosen = men.Find(p => p.Id == _chosen) ?? men.FirstOrDefault();
            _chosen = chosen?.Id;
            SovietUiStyle.Clear(_men);
            _party.RemoveAll(id => !men.Exists(p => p.Id == id && CanGo(p)));
            _plansTrip &= men.Count > 0;
            foreach (Person man in men)
                AddMan(man, _plansTrip ? _party.Contains(man.Id) : man == chosen);
            _tripsButton.gameObject.SetActive(men.Count > 0);
            _meal.gameObject.SetActive(men.Count > 0);
            int hungry = TeamPolicy.Hungry(profile).Count;
            bool cooks = TeamPolicy.MealHealth(furniture, profile) > 0;
            SovietUiStyle.SetButtonLabel(_meal, !cooks ? "MEAL: NO KITCHEN" : hungry == 0 ? "MEAL: ALL FED" : "MEAL: FOOD " + TeamPolicy.CountPortions(PluginServices.Catalog, profile) + "/" + hungry);
            _meal.interactable = cooks && hungry > 0;
            _supply.gameObject.SetActive(men.Count > 0);
            _autoSupply.gameObject.SetActive(men.Count > 0);
            bool auto = profile?.Population?.AutoSupply == true;
            SovietUiStyle.SetButtonLabel(_autoSupply, auto ? "AFTER RAIDS: ON" : "AFTER RAIDS: OFF");
            SovietUiStyle.SetButtonChosen(_autoSupply, auto);
            int away = men.Count(TripPolicy.IsAway);
            SovietUiStyle.SetButtonLabel(_tripsButton, away > 0 ? "TRIPS  \u2022  " + away + " AWAY" : "TRIPS");
            SovietUiStyle.SetButtonChosen(_tripsButton, _plansTrip);
            if (_plansTrip)
            {
                _detail.SetActive(false);
                _empty.gameObject.SetActive(false);
                _trips.Show(profile, men.FindAll(p => _party.Contains(p.Id)));
                return;
            }

            _trips.Hide();
            _detail.SetActive(chosen != null);
            _empty.gameObject.SetActive(chosen == null);
            _empty.text = free > 0 ? "NO MEN\nRECRUIT OUTSIDERS ON RAIDS" : "NO MEN\nNO FREE BED: BUILD " + ModKeys.Tag(ModKey.Build) + " > LIVING";
            if (chosen != null)
                FillDetail(profile, config, furniture, chosen);
        }

        private void AddMan(Person man, bool chosen)
        {
            RectTransform row = SovietUiStyle.CreateRow(_men, ManHeight, Color.clear);
            string id = man.Id;
            UButton button = SovietUiStyle.CreateButton("Man", row, string.Empty, 14, chosen ? SovietUiStyle.Blood : SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => Choose(id));
            SovietUiStyle.Stretch((RectTransform)button.transform, 0f, 0f, 0f, 0f);
            Text name = SovietUiStyle.CreateHeading("Name", button.transform, man.Name, 16, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(name, 11);
            SovietUiStyle.Stretch(name.rectTransform, 12f, 5f, 70f, 28f);
            Text state = Line(button.transform, "State", 11, man.WoundedFor > 0 || man.MissingFor > 0 ? SovietUiStyle.BloodBright : man.TripRaids > 0 ? SovietUiStyle.Ember : man.InSquad ? SovietUiStyle.MossBright : SovietUiStyle.Ash, 0f, 0f, 1f, 1f);
            SovietUiStyle.Stretch(state.rectTransform, 12f, 30f, 70f, 6f);
            state.text = man.MissingFor > 0 ? "MISSING  \u2022  " + TripView.Raids(man.MissingFor) + " LEFT"
                : man.TripRaids > 0 ? TripPolicy.TaskOf(PluginServices.Catalog.Team, man.TripTask).Label + "  \u2022  " + TripPolicy.SectorName(PluginServices.Catalog, man.TripSector) + "  \u2022  " + TripView.Raids(man.TripRaids) : StateOf(man) + "  \u2022  " + GearOf(man);
            string[] items = new[] { TeamPolicy.MeleeItemOf(PluginServices.Catalog.Team, man), TeamPolicy.GunOf(PluginServices.Catalog.Team, man) != null ? man.Weapon : null }
                .Where(item => item != null).Select(item => item.TypeId).ToArray();
            for (int i = 0; i < items.Length; i++)
                SovietUiStyle.CreateItemSlot(button.transform, items[i], ListWidth - 21f - 8f - (items.Length - i) * 38f, 11f, 36f);
            SovietUiStyle.Stretch(name.rectTransform, 12f, 5f, 26f + items.Length * 38f, 28f);
            SovietUiStyle.Stretch(state.rectTransform, 12f, 30f, 26f + items.Length * 38f, 6f);
        }

        private static string StateOf(Person man)
        {
            if (TripPolicy.IsAway(man))
                return TripPolicy.SectorName(PluginServices.Catalog, man.TripSector) + ": " + (man.MissingFor > 0 ? "MISSING, " + TripView.Raids(man.MissingFor) + " LEFT" : "BACK IN " + TripView.Raids(man.TripRaids));
            return man.WoundedFor > 0 ? "WOUNDED: " + man.WoundedFor + (man.WoundedFor == 1 ? " RAID" : " RAIDS") : man.InSquad ? "SQUAD" + FedText(man) : (string.IsNullOrEmpty(man.Duty) ? "HOME" : TeamPolicy.LabelOf(man.Duty)) + FedText(man);
        }

        private static string FedText(Person man)
        {
            return man.FedHealth > 0 ? "  \u2022  FED +" + man.FedHealth + "%" : string.Empty;
        }

        private static string RankOf(TeamConfig config, Person man)
        {
            int rank = TeamPolicy.RankOf(config, man);
            string next = rank + 1 < config.Ranks.Count ? " " + TeamPolicy.ExperienceOf(config, man) + "/" + config.Ranks[rank + 1].Experience : string.Empty;
            return TeamPolicy.Rank(config, man).Label + next;
        }

        private static string GearOf(Person man)
        {
            return TeamPolicy.GunOf(PluginServices.Catalog.Team, man) != null ? man.Rounds + " RDS" : TeamPolicy.IsUnarmed(man) ? "UNARMED" : "MELEE";
        }

        private static string StatsOf(TeamWeapon weapon)
        {
            if (weapon == null)
                return "FISTS  \u2022  DMG " + Raid.ArmedScavConfigurator.GunmanFistDamage;
            string damage = "DMG " + weapon.Damage + (weapon.Shotgun ? " x PELLETS" : weapon.Burst > 1 ? " x " + weapon.Burst : string.Empty);
            return weapon.IsGun ? damage + "  \u2022  RANGE " + Mathf.RoundToInt(weapon.Range / UnitsPerMetre) + "m  \u2022  " + ItemText.Name(weapon.AmmoTypeId).ToUpperInvariant() : damage;
        }

        private void FillDetail(CampaignProfile profile, TeamConfig config, FurnitureCatalogConfig furniture, Person man)
        {
            bool home = !TripPolicy.IsAway(man);
            _dismiss.interactable = _duty.interactable = home;
            _name.text = man.Name;
            _state.text = StateOf(man) + (man.Traits.Count > 0 ? "  \u2022  " + string.Join("  \u2022  ", man.Traits.ToArray()) : string.Empty);
            _record.text = RankOf(config, man) + "  \u2022  RAIDS " + man.Raids + "  \u2022  KILLS " + man.Kills
                + string.Concat(config.TripTasks.Where(t => TripPolicy.SkillOf(config, man, t) > 0).Select(t => "  \u2022  " + t.Label + " " + TripPolicy.SkillOf(config, man, t)).ToArray());
            string refusal = man.InSquad ? string.Empty : PluginServices.TeamGear.FindSquadRefusal(profile, man);
            SovietUiStyle.SetButtonLabel(_squad, man.InSquad ? "SEND HOME" : TripPolicy.IsAway(man) ? "AWAY" : man.WoundedFor > 0 ? "WOUNDED" : refusal.Length > 0 ? "SQUAD FULL" : "ADD TO SQUAD");
            _squad.interactable = refusal.Length == 0;
            MessConfig mess = PluginServices.Catalog.Mess;
            SovietUiStyle.SetButtonLabel(_duty, "HOME: " + TeamPolicy.LabelOf(man.Duty) + "  \u2022  " + (man.Duty == TeamPolicy.DutyScavenge
                ? (config.ScavengeFinds + HideoutRoomPolicy.ExtraFinds(furniture, profile) + TeamPolicy.RankOf(config, man) + (man.Has(PeopleRoster.Carrier) ? 1 : 0)) + " FINDS  \u2022  "
                    + Mathf.RoundToInt((float)(TeamPolicy.IsUnarmed(man) ? config.ScavengeUnarmedWoundChance : config.ScavengeWoundChance) * 100f) + "% WOUND"
                : man.Duty == TeamPolicy.DutyGuard ? "-" + config.GuardHeat + " HEAT / RAID  \u2022  MAX " + config.MaxGuards
                : man.Duty == TeamPolicy.DutyTrain ? HideoutBuildPolicy.CountKind(furniture, profile, HideoutBuildPolicy.IsTraining) == 0 ? "NEEDS DUMMY"
                    : TeamPolicy.TrainingLeft(config, man) == 0 ? "MAX" : "+" + TeamPolicy.TrainingGain(PluginServices.Catalog, profile) + " XP / RAID"
                : man.Duty == TeamPolicy.DutyFarm ? FarmPolicy.Beds(furniture, profile).Count == 0 ? "NEEDS MUSHROOM BED" : "TENDS " + furniture.BedsPerFarmer + " BEDS  \u2022  +" + furniture.FarmerYield + " EACH"
                : man.Duty == TeamPolicy.DutyRepair ? HideoutBuildPolicy.Damaged(furniture, profile).Count + " DAMAGED"
                : "HOUSE " + HideoutMessPolicy.PercentClean(mess, profile) + "% CLEAN"));
            SovietUiStyle.SetButtonChosen(_duty, !string.IsNullOrEmpty(man.Duty));
            SovietUiStyle.SetButtonLabel(_dismiss, _dismissArmed ? "CONFIRM" : "DISMISS");

            TeamWeapon weapon = TeamPolicy.GunOf(config, man);
            bool gun = weapon != null;
            SovietUiStyle.Clear(_weaponIcon);
            SovietUiStyle.CreateItemSlot(_weaponIcon, gun ? man.Weapon.TypeId : null, 0f, 0f, 56f, gun);
            _weapon.text = gun ? ItemText.Name(man.Weapon.TypeId).ToUpperInvariant() : "NO GUN";
            _weaponStats.text = gun ? StatsOf(weapon) : string.Empty;
            _unarm.interactable = home && gun;
            SerializedItem melee = TeamPolicy.MeleeItemOf(config, man);
            SovietUiStyle.Clear(_meleeIcon);
            SovietUiStyle.CreateItemSlot(_meleeIcon, melee?.TypeId, 0f, 0f, 44f, melee != null);
            _melee.text = melee != null ? ItemText.Name(melee.TypeId).ToUpperInvariant() : "NO MELEE WEAPON";
            _meleeStats.text = StatsOf(TeamPolicy.MeleeOf(config, man));
            _meleeBack.interactable = home && melee != null;
            for (int i = 0; i < _fire.Length; i++)
            {
                SovietUiStyle.SetButtonChosen(_fire[i], man.Fire == Rules[i]);
                _fire[i].interactable = home;
            }
            for (int i = 0; i < _targets.Length; i++)
            {
                SovietUiStyle.SetButtonChosen(_targets[i], (man.GunTargets & FirePolicy.Kinds[i]) != 0);
                _targets[i].interactable = home;
            }
            SovietUiStyle.SetButtonChosen(_lastResort, man.LastResort);
            _lastResort.interactable = home;
            _copyRules.interactable = home && TeamPolicy.Members(profile).Count > 1;
            _rounds.gameObject.SetActive(gun);
            _roundsBar.gameObject.SetActive(gun);
            _ammoOne.gameObject.SetActive(gun);
            _ammoFill.gameObject.SetActive(gun);
            if (gun)
            {
                int fill = Mathf.Min(AmmoPolicy.CountRounds(profile, PluginServices.Catalog, weapon), PluginServices.TeamGear.RoomForAmmo(man));
                _rounds.text = "ROUNDS " + man.Rounds + "/" + weapon.MaxRounds + "  \u2022  " + (weapon.UsesMagazines ? Supplies(profile, weapon.AmmoTypeId, weapon.RoundsPerItem, weapon.LooseTypeId) : Supplies(profile, weapon.AmmoTypeId, 1));
                _rounds.color = man.Rounds > 0 ? SovietUiStyle.Bone : SovietUiStyle.BloodBright;
                SovietUiStyle.SetProgress(_roundsBar, man.Rounds / (float)Mathf.Max(1, weapon.MaxRounds));
                SovietUiStyle.SetButtonLabel(_ammoOne, "+" + Mathf.Clamp(fill, 1, AmmoStep));
                SovietUiStyle.SetButtonLabel(_ammoFill, "FILL (+" + fill + ")");
                _ammoOne.interactable = _ammoFill.interactable = home && fill > 0;
            }

            int bandages = InventoryOperations.CountItems(InventoryOperations.EnumerateItems(profile.HomeInventory).Where(i => !InventoryOperations.IsIssued(i)), config.BandageTypeId);
            _bandages.text = "BANDAGES " + man.Bandages + "/" + config.MaxBandages + "  \u2022  " + Supplies(profile, config.BandageTypeId, 1) + "  \u2022  BAG " + config.BagOf(man);
            _bandageGive.interactable = home && bandages > 0 && man.Bandages < config.MaxBandages;
            _bandageTake.interactable = home && man.Bandages > 0;

            List<SerializedItem> weapons = PluginServices.TeamGear.Weapons(profile);
            _storage.text = weapons.Count > 0 ? "WEAPONS IN STORAGE" : "NO WEAPONS IN STORAGE";
            SovietUiStyle.Clear(_weapons);
            foreach (SerializedItem item in weapons)
                AddWeapon(item, config.Find(item.TypeId), home);
        }

        private void AddWeapon(SerializedItem item, TeamWeapon weapon, bool canGive)
        {
            RectTransform row = SovietUiStyle.CreateRow(_weapons, WeaponHeight, SovietUiStyle.RowTint);
            SovietUiStyle.CreateItemSlot(row, item.TypeId, 6f, 4f, 40f);
            Text name = Line(row, "Name", 13, SovietUiStyle.Bone, 56f, 4f, RightWidth - 200f, 22f);
            name.text = ItemText.Name(item.TypeId).ToUpperInvariant();
            Text stats = Line(row, "Stats", 11, SovietUiStyle.Ash, 56f, 25f, RightWidth - 200f, 18f);
            stats.text = StatsOf(weapon) + (weapon.IsGun && item.Ammo > 0 ? "  \u2022  LOADED " + item.Ammo : string.Empty);
            string id = item.InstanceId;
            UButton give = SovietUiStyle.CreateButton("Give", row, "GIVE", 13, SovietUiStyle.EmberDeep, SovietUiStyle.Bone,
                () => Change("hand over a weapon", s => s.Arm(_chosen, id)));
            give.interactable = canGive;
            SovietUiStyle.TopLeft((RectTransform)give.transform, RightWidth - 21f - 106f, 6f, 100f, 36f);
        }

        // ---- what it does ----

        private static bool CanGo(Person man)
        {
            return man.WoundedFor == 0 && !TripPolicy.IsAway(man);
        }

        private void ToggleTrips()
        {
            _plansTrip = !_plansTrip;
            _dismissArmed = false;
            _feedback.Clear();
            Refresh();
        }

        /// <summary>Or calls back the party that has just left for there.</summary>
        private void SendParty(string sectorId)
        {
            bool back = PluginServices.TeamGear.CanCallBack(Profile, sectorId);
            List<string> ids = _party.ToList();
            string task = _trips.TaskId;
            List<string> supplies = _trips.Supplies;
            Change(back ? "call them back" : "send them out", s => back ? s.CallBack(sectorId) : s.SendOnTrip(sectorId, ids, task, supplies));
        }

        /// <summary>For a party, puts him in or takes him out.</summary>
        private void PickForTrip(string personId)
        {
            Person man = TeamPolicy.Find(Profile, personId);
            bool full = !_party.Contains(personId) && _party.Count >= PluginServices.Catalog.Team.TripMen;
            if (man == null || !CanGo(man) || full)
                _feedback.Set(full ? "PARTY FULL" : man != null && man.WoundedFor > 0 ? "WOUNDED" : "AWAY", false);
            else if (!_party.Remove(personId))
                _party.Add(personId);
            Refresh();
        }

        private void Choose(string personId)
        {
            if (_plansTrip)
            {
                _feedback.Clear();
                PickForTrip(personId);
                return;
            }

            _chosen = personId;
            _dismissArmed = false;
            _feedback.Clear();
            Refresh();
        }

        private void ToggleSquad()
        {
            Person man = TeamPolicy.Find(Profile, _chosen);
            if (man != null)
                Change("change the squad", s => s.SetSquad(_chosen, !man.InSquad));
        }

        private void ToggleDuty()
        {
            Person man = TeamPolicy.Find(Profile, _chosen);
            if (man != null)
                Change("give him a duty", s => s.SetDuty(_chosen, TeamPolicy.NextDuty(man.Duty)));
        }

        private void SetRules(Action<Person> change)
        {
            Person man = TeamPolicy.Find(Profile, _chosen)?.Clone();
            if (man == null)
                return;
            change(man);
            Change("set his rules", s => s.SetRules(_chosen, man.Fire, man.GunTargets, man.LastResort));
        }

        /// <summary>"STORAGE 5  •  ON YOU 2"</summary>
        /// <param name="loose">Counted as well, one by one.</param>
        private static string Supplies(CampaignProfile profile, string typeId, int each, string loose = null)
        {
            int all = InventoryOperations.CountItems(InventoryOperations.EnumerateItems(profile.HomeInventory).Where(i => !InventoryOperations.IsIssued(i)), typeId);
            int stored = InventoryOperations.CountItems(InventoryOperations.EnumerateStorageInventories(profile.HomeInventory).SelectMany(InventoryOperations.EnumerateItems).Where(i => !InventoryOperations.IsIssued(i)), typeId);
            all *= each;
            stored *= each;
            if (loose != null)
            {
                all += InventoryOperations.CountItems(InventoryOperations.EnumerateItems(profile.HomeInventory).Where(i => !InventoryOperations.IsIssued(i)), loose);
                stored += InventoryOperations.CountItems(InventoryOperations.EnumerateStorageInventories(profile.HomeInventory).SelectMany(InventoryOperations.EnumerateItems).Where(i => !InventoryOperations.IsIssued(i)), loose);
            }
            return "STORAGE " + stored + (all > stored ? "  \u2022  ON YOU " + (all - stored) : string.Empty);
        }

        private void GiveAmmo(int rounds)
        {
            Change("hand over ammo", s => s.GiveAmmo(_chosen, rounds));
        }

        private void Dismiss()
        {
            if (!_dismissArmed)
            {
                _dismissArmed = true;
                SovietUiStyle.SetButtonLabel(_dismiss, "CONFIRM");
                return;
            }

            Change("dismiss him", s => s.Dismiss(_chosen));
        }

        private void Change(string actionName, Func<TeamService, TradeResult> execute)
        {
            _dismissArmed = false;
            RaidCoordinator coordinator = PluginServices.Coordinator as RaidCoordinator;
            TradeResult result = coordinator?.RequestTeamChange(actionName, execute);
            bool done = result != null && result.Success;
            string text = result != null ? result.Message : coordinator?.LastError;
            _feedback.Set((string.IsNullOrEmpty(text) ? "NOT POSSIBLE NOW" : text).ToUpperInvariant(), done);
            Refresh();
        }
    }
}
