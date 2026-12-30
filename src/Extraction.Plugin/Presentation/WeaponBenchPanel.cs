using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The weapon bench: a weapon with its slots in the middle, the weapons on the left and what goes on or comes out on the right.</summary>
    internal sealed class WeaponBenchPanel : WrittenPages
    {
        private enum Tab { Fit, Make, Strip }

        private const float L = 400f, R = 1520f, Middle = 960f, RowPitch = 112f, FirstRow = 380f, PollSeconds = 0.25f;
        private static readonly int MeleeFrom = WeaponPartPolicy.Slots.Length - WeaponPartPolicy.MeleeSlots.Length;
        private const string RemoveKey = "-";
        private const string FuelType = "gasoline";

        private static readonly Dictionary<string, string> ShortNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "weapon_pistol_01_pellet", "PELLET" }, { "weapon_pistol_03_oneShot", "ONE-SHOT" }, { "weapon_pistol_02_semi", "PISTOL" }, { "weapon_shotgun_03_singleShot", "SINGLE" },
            { "weapon_shotgun_01_breakAction_Double", "DOUBLE" }, { "weapon_shotgun_02_pumpAction", "PUMP" }, { "weapon_rifle_01_pellet", "PELLET RIFLE" }, { "weapon_rifle_02_boltAction", "HUNTING" },
            { "weapon_submachine_01_full", "SMG" }, { "weapon_assault_01_burst", "RIFLE" },
            { "stick", "STICK" }, { "plank_nails", "BOARD" }, { "knife", "KNIFE" }, { "sickle", "SICKLE" }, { "shovel", "SHOVEL" }, { "axe", "AXE" }, { "pitchfork", "PITCHFORK" }
        };

        private Tab _tab;
        private string _weaponId, _slot, _part, _shown;
        private bool _asks;
        private float _nextPoll;
        private HomeInventorySnapshot _home;

        internal WeaponBenchPanel(Transform parent, Action onClose)
            : base(parent, "WeaponBench", onClose)
        {
        }

        protected override string FirstName
        {
            get { return _asks ? "Cancel" : Find("Weapon0") != null ? "Weapon0" : "Tab1"; }
        }

        private static CampaignProfile Profile
        {
            get { return PluginServices.Coordinator?.CurrentProfile; }
        }

        private static WeaponPartsConfig Config
        {
            get { return PluginServices.Catalog?.WeaponParts; }
        }

        protected override void DrawSheets()
        {
            Paper.Shadow(Sheets, 288f, 90f, 1344f, 900f);
            var leaf = SovietUiStyle.NewRect("Leaf", Sheets);
            leaf.anchorMin = leaf.anchorMax = new Vector2(0f, 1f);
            leaf.pivot = new Vector2(0.5f, 0.5f);
            leaf.anchoredPosition = new Vector2(Middle, -540f);
            leaf.sizeDelta = new Vector2(900f, 1344f);
            leaf.localRotation = Quaternion.Euler(0f, 0f, 90f);
            Paper.Piece(leaf, Paper.Leaf, new Rect(248f, 9f, 241f, 360f), 0f, 0f, 900f, 1344f, Paper.Lit);
        }

        internal void Show()
        {
            if (!IsVisible)
            {
                SetStatus(string.Empty, true);
                _tab = Tab.Fit;
                _part = null;
                _asks = false;
                Open();
            }
            Refresh(true);
        }

        internal void Hide()
        {
            Close();
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh(true);
        }

        /// <summary>One step back on the page. False when there is none, so that the page closes.</summary>
        internal bool StepBack()
        {
            if (!_asks && _part == null)
                return false;
            _asks = false;
            _part = null;
            Refresh(true);
            Focus(Find("Slot" + _slot) ?? Find("Weapon0") ?? CloseButton);
            return true;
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
                SetStatus("WEAPON BENCH UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[WeaponBench] Refresh failed: " + ex);
            }
        }

        private void Refresh(bool force)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            CampaignProfile profile = Profile;
            _home = profile != null ? HomeOf(profile) : null;
            var text = new StringBuilder();
            text.Append(profile != null ? profile.CampaignRevision : -1L).Append('/').Append(HideoutPower.Fuel(profile)).Append(HideoutPower.IsOn(profile) ? '+' : '-');
            foreach (SerializedItem item in InventoryOperations.EnumerateItems(_home))
                text.Append('|').Append(item.InstanceId).Append(item.TypeId).Append(item.Amount).Append(item.UpgradeIds != null ? string.Join(",", item.UpgradeIds.ToArray()) : string.Empty);
            string now = text.ToString();
            if (!force && now == _shown)
                return;
            _shown = now;
            Redraw();
        }

        /// <summary>The live inventory, or the last saved one while the live one is busy or unavailable.</summary>
        private static HomeInventorySnapshot HomeOf(CampaignProfile profile)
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
                PluginServices.Diagnostics?.LogWarning("[WeaponBench] Showing the saved inventory: " + ex.Message);
            }
            return profile.HomeInventory;
        }

        // ---- the page ----

        protected override void Draw()
        {
            CampaignProfile profile = Profile;
            int level = profile != null && profile.Upgrades != null ? profile.Upgrades.WeaponBenchLevel : 0;
            List<SerializedItem> weapons = InventoryOperations.EnumerateItems(_home)
                .Where(i => !i.IsRecipe && !InventoryOperations.IsIssued(i) && WeaponPartPolicy.SlotsOf(Config, i.TypeId).Count > 0).ToList();
            SerializedItem weapon = weapons.FirstOrDefault(w => w.InstanceId == _weaponId) ?? weapons.FirstOrDefault();
            if (weapon == null || weapon.InstanceId != _weaponId)
            {
                _part = null;
                _asks = false;
            }
            _weaponId = weapon != null ? weapon.InstanceId : null;
            if (_tab == Tab.Strip && !IsGun(weapon))
                _tab = Tab.Fit;
            List<string> slots = weapon != null ? WeaponPartPolicy.SlotsOf(Config, weapon.TypeId) : new List<string>();
            if (!slots.Contains(_slot))
                _slot = slots.Contains("barrel") ? "barrel" : slots.FirstOrDefault();

            DrawHead(weapon, level);
            DrawWeapons(weapons, weapon);
            if (weapon == null)
                Paper.Write(Body, Middle, 515f, "NO WEAPON", 3f, Paper.Grey, Side.Center);
            else
                DrawWeapon(weapon, slots);
            Paper.Rule(Body, L, 785f, R - L);
            if (_tab == Tab.Fit)
                DrawFit(weapon);
            else if (_tab == Tab.Make)
                DrawMake(weapon, level);
            else
                DrawStrip(weapon);
            InkButton verb = Find("Do"), back = Find("Cancel") ?? Find("Clean");
            Lead(verb, Find("Slotstock") ?? Find("Slotwrap") ?? Find("Weapon0") ?? Find("Tab0"), CloseButton, null, back ?? Find("Part0"));
            Lead(back, Find("Slotfeed") ?? Find("Slotbarrel") ?? Find("Slothead") ?? Find("Tab1"), CloseButton, verb ?? Find("Weapon0") ?? Find("Tab0"), null);
        }

        private void DrawHead(SerializedItem weapon, int level)
        {
            Put(Body, L, 202f, "WEAPON BENCH", Paper.Title, Paper.Ink, Side.Left, 280f);
            float[] at = { 793f, 920f, 1082f };
            string[] names = { "FIT", "MAKE", "STRIP" };
            for (int i = 0; i < 3; i++)
            {
                Tab tab = (Tab)i;
                if (tab == _tab)
                {
                    Paper.Write(Body, at[i], 199f, names[i], 2.375f, Paper.Ink, Side.Left);
                    Paper.Underline(Body, at[i], 206f, Writing.WidthOf(names[i], 2.375f), Paper.Ink);
                }
                else if (tab == Tab.Strip && !IsGun(weapon))
                    Paper.Write(Body, at[i], 199f, names[i], 2.25f, Paper.Grey, Side.Left);
                else
                    Act(Body, "Tab" + i, at[i], 199f, names[i], 2.25f, Side.Left, 120f, () => Turn(tab));
            }

            Put(Body, R, 199f, "LEVEL " + level, 2.25f, Paper.Grey, Side.Right, 180f);
            Paper.Rule(Body, L, 229f, R - L);
            Paper.Write(Body, L, 285f, "WEAPONS", 2.25f, Paper.Ink, Side.Left);
        }

        private void Turn(Tab tab)
        {
            _tab = tab;
            _part = null;
            _asks = tab == Tab.Strip;
            SetStatus(string.Empty, true);
            Refresh(true);
            Focus(Find(_asks ? "Cancel" : tab == Tab.Make ? "Part0" : "Slot" + _slot) ?? Find("Weapon0") ?? CloseButton);
        }

        private void DrawWeapons(List<SerializedItem> weapons, SerializedItem chosen)
        {
            if (weapons.Count == 0)
            {
                Paper.Write(Body, L, 365f, "NONE", 2f, Paper.Grey, Side.Left);
                return;
            }

            RectTransform list = List("Weapons", L - 8f, weapons.Count, 4, true);
            for (int i = 0; i < weapons.Count; i++)
            {
                SerializedItem one = weapons[i];
                float y = FirstRow + RowPitch * i;
                bool isChosen = one == chosen;
                string name = ShortNameOf(one.TypeId);
                Paper.Weapon(list, one, 446f, y - 12f, 70f, 70f, 3f);
                float size = SizeFor(name, Small, 150f);
                Paper.Write(list, 495f, y - 14f, name, size, isChosen ? Paper.Ink : Paper.Grey, Side.Left);
                Paper.Write(list, 495f, y + 23f, ConditionOf(one) + "%", Small, Paper.Grey, Side.Left);
                if (isChosen)
                    Paper.Underline(list, 495f, y - 7f, Writing.WidthOf(name, size), Paper.Ink);
                Paper.Zone(list, "Weapon" + i, L, y - 62f, 250f, 100f, 495f, y + 34f, 80f, () =>
                {
                    _weaponId = one.InstanceId;
                    _part = null;
                    _asks = _tab == Tab.Strip && IsGun(one);
                    Refresh(true);
                });
            }
        }

        /// <summary>A list whose rows are written in the coordinates of the page.</summary>
        private RectTransform List(string name, float x, int rows, int seen, bool barLeft)
        {
            const float width = 262f, y = FirstRow - 70f;
            // The last line of a row stands a little below it.
            const float over = 12f;
            RectTransform roll = Roll(name, x, y, width, RowPitch * seen + over);
            Paper.SetHeight(roll, RowPitch * rows + over);
            if (rows > seen)
                RowSnap.On(roll, Enumerable.Range(0, rows + 1).Select(i => RowPitch * i), RowPitch, null);
            // On its right are the names of the slots.
            if (barLeft)
                ((RectTransform)roll.GetComponentInParent<ScrollRect>().verticalScrollbar.transform).anchoredPosition += new Vector2(-width - 12f, 0f);
            return OnPage(roll, x, y);
        }

        private void DrawWeapon(SerializedItem weapon, List<string> slots)
        {
            Put(Body, Middle, 285f, ItemText.Name(weapon.TypeId).ToUpperInvariant(), 2.5f, Paper.Ink, Side.Center, 360f);
            DrawCondition(weapon);
            Image picture = Paper.Weapon(Body, weapon, Middle, 514f, 300f, 250f, 11f);
            List<WeaponPart> fitted = WeaponPartPolicy.PartsOf(Config, weapon.UpgradeIds);
            Vector2[] ends = picture != null ? WeaponPartArt.EndsOf(weapon.TypeId, fitted.Select(p => p.PartId)) : null;
            for (int i = 0; i < WeaponPartPolicy.Slots.Length; i++)
            {
                string slot = WeaponPartPolicy.Slots[i];
                if (!slots.Contains(slot))
                    continue;
                bool isLeft = i < 3;
                int row = i % 3;
                if (i >= MeleeFrom && ends != null)
                {
                    // The names stand where the parts are, so that no lines cross.
                    Vector2 head = ends[MeleeFrom], wrap = ends[MeleeFrom + 2];
                    isLeft = head.x < wrap.x == (i == MeleeFrom);
                    if (row != 1 && head.y > wrap.y)
                        row = 2 - row;
                }

                float x = isLeft ? 702f : 1218f, y = 370f + 151f * row;
                bool isChosen = slot == _slot && _tab != Tab.Strip;
                if (ends != null)
                {
                    RectTransform rect = picture.rectTransform;
                    Vector2 end = (ends[i] + Vector2.one / 2f - picture.sprite.rect.size / 2f) * (rect.sizeDelta.x / picture.sprite.rect.width) + new Vector2(rect.anchoredPosition.x, -rect.anchoredPosition.y);
                    Paper.Stroke(Body, Paper.Grey, 2f, new Vector2(x + (isLeft ? 72f : -72f), y), end);
                    Dot(end);
                }

                WeaponPart part = fitted.FirstOrDefault(p => p.Slot == slot);
                Put(Body, x, y, slot.ToUpperInvariant(), 2.125f, isChosen ? Paper.Red : Paper.Ink, Side.Center, 126f);
                Put(Body, x, y + 36f, part != null ? part.ShortName : "EMPTY", Least, Paper.Grey, Side.Center, 130f);
                if (isChosen && _part == null)
                    Paper.Ring(Body, x, y + 5f, 149f, 85f, Paper.Red);
                if (_tab == Tab.Strip)
                    continue;
                Paper.Zone(Body, "Slot" + slot, x - 77f, y - 41f, 154f, 92f, x - 60f, y + 46f, 120f, () =>
                {
                    _slot = slot;
                    _part = null;
                    _asks = false;
                    Refresh(true);
                    if (UiInput.ControllerMode)
                        Focus(Find("Part0") ?? Find("Slot" + slot));
                });
            }
        }

        private void DrawCondition(SerializedItem weapon)
        {
            string text = "CONDITION  " + ConditionOf(weapon) + "%";
            float jam = IsGun(weapon) ? GunCondition.JamChance(GunCondition.DirtOf(weapon.UpgradeIds), WeaponPartPolicy.PartsOf(Config, weapon.UpgradeIds)) * 100f : 0f;
            if (jam <= 0f)
            {
                Put(Body, Middle, 752f, text, 2.25f, Paper.Ink, Side.Center, 285f);
                return;
            }

            Put(Body, 881f, 752f, text, 2.25f, Paper.Red, Side.Center, 285f);
            string chance = jam < 0.1f ? "< 0.1" : jam.ToString("0.#", CultureInfo.InvariantCulture);
            Put(Body, 1113f, 752f, "JAM  " + chance + "%", 2f, Paper.Red, Side.Center, 170f);
        }

        private void Dot(Vector2 at)
        {
            Image dot = SovietUiStyle.CreatePanel("Dot", Body, Paper.Ink, false);
            SovietUiStyle.TopLeft(dot.rectTransform, at.x - 3f, at.y - 3f, 6f, 6f);
        }

        // ---- fit ----

        private void DrawFit(SerializedItem weapon)
        {
            Paper.Write(Body, R, 285f, "PARTS", 2.25f, Paper.Ink, Side.Right);
            bool isGun = IsGun(weapon);
            if (weapon == null || _slot == null)
            {
                Paper.Write(Body, R, 365f, "-", 2f, Paper.Grey, Side.Right);
                Paper.Write(Body, L, 859f, "FIT PART", 2.5f, Paper.Grey, Side.Left);
                return;
            }

            WeaponPart there = WeaponPartPolicy.PartsOf(Config, weapon.UpgradeIds).FirstOrDefault(p => p.Slot == _slot);
            var rows = new List<WeaponPart>();
            bool canRemove = there != null && !there.Permanent;
            if (there == null || !there.Permanent)
                rows = Config.Parts.Where(p => p.Slot == _slot && WeaponPartPolicy.Fits(p, weapon.TypeId) && (p.Permanent || Owned(p.ItemTypeId) > 0)).ToList();
            if (canRemove)
                rows.Insert(0, null);
            bool isOpen = _part != null && rows.Any(p => KeyOf(p) == _part);
            if (!isOpen)
            {
                _part = null;
                _asks = false;
            }

            if (rows.Count == 0)
                Put(Body, R, 365f, there != null ? "PERMANENT" : "NONE", 2f, Paper.Grey, Side.Right, 230f);
            else
                DrawParts(rows, isOpen ? 2 : 4, p => p == null ? there.ItemTypeId : p.Permanent ? "junk" : p.ItemTypeId, p => p == null ? there.ShortName : p.Permanent ? "-" : "X" + Owned(p.ItemTypeId), p => p == null ? "REMOVE" : p.ShortName, null);

            if (!isOpen)
            {
                Paper.Write(Body, L, 859f, "SELECT PART", 2.5f, Paper.Grey, Side.Left);
                if (isGun)
                    DrawClean(weapon);
                else
                    Put(Body, R, 859f, _slot.ToUpperInvariant(), 2.25f, Paper.Grey, Side.Right, 200f);
                return;
            }

            WeaponPart part = rows.First(p => KeyOf(p) == _part);
            NativeItemReference at = At(weapon);
            HideoutActionQuote quote = part == null ? PluginServices.HideoutActions.QuoteRemoveWeaponPart(Profile, _home, at, _slot) : PluginServices.HideoutActions.QuoteFitWeaponPart(Profile, _home, at, part.PartId);
            List<WeaponPart> before = WeaponPartPolicy.PartsOf(Config, weapon.UpgradeIds), after = before.Where(p => p.Slot != _slot).ToList();
            if (part != null)
                after.Add(part);
            DrawChanges(WeaponPartPolicy.Compare(weapon.TypeId, PluginServices.Catalog.FindItem(weapon.TypeId)?.MaxAmmo ?? 0, before, after));
            string name = (part ?? there).DisplayName.ToUpperInvariant();
            bool isForGood = part != null && part.Permanent;
            Verb(part == null ? "REMOVE" : isForGood ? "CUT" : "FIT PART", quote, () => Run(c => part == null ? c.RequestRemoveWeaponPart(at, _slot) : c.RequestFitWeaponPart(at, part.PartId)));
            if (isGun && !isForGood)
            {
                if (!quote.Allowed)
                    Put(Body, L, 903f, quote.RefusalReason, Small, Paper.Red, Side.Left, 320f);
                DrawClean(weapon);
                return;
            }

            Middling(quote.Allowed ? isForGood ? name + "   PERMANENT" : name : quote.RefusalReason, !quote.Allowed || isForGood);
            if (isForGood)
                Cancel();
        }

        private void DrawClean(SerializedItem weapon)
        {
            NativeItemReference at = At(weapon);
            HideoutActionQuote quote = PluginServices.HideoutActions.QuoteCleanWeapon(Profile, _home, at);
            float x = 760f;
            foreach (RecipeIngredientSpec need in HideoutActionService.CleaningCost)
            {
                int have = Owned(need.TypeId);
                Paper.Item(Body, need.TypeId, x, 844f, 52f);
                Put(Body, x + 41f, 855f, ItemText.Name(need.TypeId).ToUpperInvariant() + "  " + have + " / " + need.Amount, Small, have < need.Amount ? Paper.Red : Paper.Ink, Side.Left, 205f);
                x += 260f;
            }

            if (quote.Allowed)
            {
                Act(Body, "Clean", R, 859f, "CLEAN", 2.5f, Side.Right, 180f, () => Run(c => c.RequestCleanWeapon(at), focus: "Weapon0"));
                return;
            }

            bool isClean = GunCondition.DirtOf(weapon.UpgradeIds) == 0;
            Paper.Write(Body, R, 859f, "CLEAN", 2.5f, Paper.Grey, Side.Right);
            Put(Body, R, 903f, quote.RefusalReason, Small, isClean && quote.RefusalReason == "CLEAN" ? Paper.Grey : Paper.Red, Side.Right, 305f);
        }

        private void DrawChanges(List<WeaponPartChange> changes)
        {
            float pitch = changes.Count > 4 ? 40f : 52f, y = changes.Count > 4 ? 756f - pitch * (changes.Count - 1) : changes.Count > 2 ? 573f : 621f;
            foreach (WeaponPartChange change in changes)
            {
                Put(Body, 1284f, y, change.Name, Least, Paper.Ink, Side.Left, 119f);
                Put(Body, 1506f, y, change.Value, Least, Paper.Ink, Side.Right, 113f);
                Paper.Write(Body, 1530f, y, change.Better ? "+" : "-", 2f, change.Better ? Paper.Ink : Paper.Red, Side.Right);
                y += pitch;
            }
        }

        private void DrawParts(List<WeaponPart> rows, int seen, Func<WeaponPart, string> icon, Func<WeaponPart, string> under, Func<WeaponPart, string> name, Func<WeaponPart, bool> can)
        {
            RectTransform list = List("Parts" + _tab + _slot, 1284f, rows.Count, seen, false);
            for (int i = 0; i < rows.Count; i++)
            {
                WeaponPart part = rows[i];
                float y = FirstRow + RowPitch * i;
                bool isOpen = KeyOf(part) == _part, isDim = can != null && !can(part);
                Paper.Item(list, icon(part), 1330f, y - 12f, 56f);
                if (part != null && part.IsBoss)
                {
                    List<string> lines = Paper.Wrap(part.DisplayName.ToUpperInvariant(), Small, 150f);
                    for (int line = 0; line < lines.Count; line++)
                        Put(list, 1382f, y - 14f + 32f * line, lines[line], Small, Paper.Ink, Side.Left, 150f);
                    Put(list, 1382f, y + 51f, under(part), Least, Paper.Grey, Side.Left, 60f);
                    Put(list, R, y + 51f, "BOSS", Least, Paper.Red, Side.Right, 86f);
                }
                else
                {
                    Put(list, 1382f, y - 14f, name(part), Small, isDim ? Paper.Grey : Paper.Ink, Side.Left, 150f);
                    Put(list, 1382f, y + 23f, under(part), Small, Paper.Grey, Side.Left, 150f);
                }

                if (isOpen)
                    Paper.Ring(list, 1330f, y - 12f, 71f, 76f, Paper.Red);
                Paper.Zone(list, "Part" + i, 1290f, y - 62f, 246f, 100f, 1382f, y + 34f, 80f, () =>
                {
                    _part = KeyOf(part);
                    _asks = part != null && part.Permanent;
                    SetStatus(string.Empty, true);
                    Refresh(true);
                    if (_asks || UiInput.ControllerMode)
                        Focus(Find(_asks ? "Cancel" : "Do") ?? Find("Part0"));
                });
            }
        }

        // ---- make ----

        private void DrawMake(SerializedItem weapon, int level)
        {
            List<WeaponPart> recipes = Config.Parts.Where(p => !p.Permanent && p.Materials.Count > 0 && (weapon == null || p.Slot == _slot && WeaponPartPolicy.Fits(p, weapon.TypeId))).ToList();
            WeaponPart part = recipes.FirstOrDefault(p => p.PartId == _part);
            Paper.Write(Body, R, 285f, part != null ? "MATERIALS" : "PARTS", 2.25f, Paper.Ink, Side.Right);
            if (part == null)
            {
                _part = null;
                DrawParts(recipes, 4, p => p.ItemTypeId, p => p.Level > level ? "LEVEL " + p.Level : "X" + Owned(p.ItemTypeId), p => p.ShortName, p => p.Level <= level);
                Paper.Write(Body, L, 859f, "SELECT PART", 2.5f, Paper.Grey, Side.Left);
                if (weapon != null && _slot != null)
                    Put(Body, R, 859f, _slot.ToUpperInvariant(), 2.25f, Paper.Grey, Side.Right, 200f);
                return;
            }

            HideoutActionQuote quote = PluginServices.HideoutActions.QuoteMakeWeaponPart(Profile, _home, part.PartId);
            float pitch = part.Materials.Count > 2 ? 80f : RowPitch;
            for (int i = 0; i < part.Materials.Count; i++)
            {
                var need = part.Materials[i];
                float y = FirstRow - (pitch < RowPitch ? 14f : 0f) + pitch * i;
                int have = Owned(need.TypeId);
                Paper.Item(Body, need.TypeId, 1330f, y - 12f, 56f);
                Put(Body, 1382f, y - 14f, ItemText.Name(need.TypeId).ToUpperInvariant(), Small, Paper.Ink, Side.Left, 150f);
                Paper.Write(Body, 1382f, y + 20f, have + " / " + need.Amount, Small, have < need.Amount ? Paper.Red : Paper.Grey, Side.Left);
            }

            if (quote.ResolvedFuelCost > 0)
            {
                bool isOn = HideoutPower.IsOn(Profile);
                int fuel = HideoutPower.Fuel(Profile);
                Put(Body, 1300f, 620f, isOn ? "GENERATOR ON" : "GENERATOR OFF", Small, isOn ? Paper.Ink : Paper.Red, Side.Left, 225f);
                Paper.Item(Body, FuelType, 1333f, 677f, 54f);
                Paper.Write(Body, 1372f, 672f, "FUEL", Small, Paper.Ink, Side.Left);
                Paper.Write(Body, 1372f, 709f, fuel + " / " + quote.ResolvedFuelCost, Small, fuel < quote.ResolvedFuelCost ? Paper.Red : Paper.Ink, Side.Left);
            }

            Verb("MAKE 1", quote, () => Run(c => c.RequestMakeWeaponPart(part.PartId), true));
            string reason = quote.RefusalReason.StartsWith("The generator", StringComparison.Ordinal) ? "GENERATOR OFF" : quote.RefusalReason.StartsWith("Not enough generator", StringComparison.Ordinal) ? "INSUFFICIENT FUEL" : quote.RefusalReason;
            Middling(quote.Allowed ? part.DisplayName.ToUpperInvariant() : reason, !quote.Allowed);
            Act(Body, "Cancel", R, 859f, "BACK", 2.5f, Side.Right, 210f, () => StepBack());
        }

        // ---- strip ----

        private void DrawStrip(SerializedItem weapon)
        {
            Paper.Write(Body, R, 285f, "SALVAGE", 2.25f, Paper.Ink, Side.Right);
            float chance;
            NativeItemReference at = At(weapon);
            HideoutActionQuote quote = PluginServices.HideoutActions.QuoteStripWeapon(Profile, _home, at, out chance);
            for (int i = 0; i < Math.Min(2, quote.Outputs.Count); i++)
            {
                var output = quote.Outputs[quote.Outputs.Count - 1 - i];
                float y = FirstRow + RowPitch * i;
                Paper.Item(Body, output.TypeId, 1330f, y - 12f, 56f);
                WeaponPart part = WeaponPartPolicy.FindByItem(Config, output.TypeId);
                Put(Body, 1382f, y - 14f, part != null ? part.ShortName : ItemText.Name(output.TypeId).ToUpperInvariant(), Small, Paper.Ink, Side.Left, 150f);
                Paper.Write(Body, 1382f, y + 23f, "X" + output.Amount, Small, Paper.Grey, Side.Left);
            }

            if (quote.Outputs.Count > 2)
                Put(Body, 1300f, 573f, "+ " + (quote.Outputs.Count - 2) + " FITTED", Small, Paper.Ink, Side.Left, 230f);
            Put(Body, 1300f, 627f, "PART   " + Mathf.RoundToInt(chance * 100f) + "%", Small, Paper.Ink, Side.Left, 210f);
            Verb("STRIP", quote, () => Run(c => c.RequestStripWeapon(at)));
            Middling(quote.Allowed ? "WEAPON IS LOST" : quote.RefusalReason, true);
            Cancel();
        }

        // ---- the foot ----

        private void Verb(string text, HideoutActionQuote quote, Action onClick)
        {
            if (quote.Allowed)
                Act(Body, "Do", L, 859f, text, 2.5f, Side.Left, 272f, onClick);
            else
                Paper.Write(Body, L, 859f, text, 2.5f, Paper.Grey, Side.Left);
        }

        private void Middling(string text, bool isWarning)
        {
            Put(Body, Middle, 859f, text, isWarning ? 2.5f : 2.25f, isWarning ? Paper.Red : Paper.Ink, Side.Center, 550f);
        }

        private void Cancel()
        {
            Act(Body, "Cancel", R, 859f, "CANCEL", 2.5f, Side.Right, 210f, () =>
            {
                if (_tab == Tab.Strip)
                    Turn(Tab.Fit);
                else
                    StepBack();
            });
        }

        private void Run(Func<RaidCoordinator, HideoutActionResult> action, bool stays = false, string focus = null)
        {
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            if (coordinator == null)
                return;
            try
            {
                HideoutActionResult result = action(coordinator);
                bool done = result != null && result.Success;
                string text = done ? result.Feedback : coordinator.LastError;
                SetStatus((text ?? string.Empty).ToUpperInvariant(), done);
                if (done && !stays)
                {
                    _part = null;
                    _asks = false;
                    if (_tab == Tab.Strip)
                        _tab = Tab.Fit;
                }

                Refresh(true);
                Focus((focus != null ? Find(focus) : null) ?? Find(stays ? "Do" : "Slot" + _slot) ?? Find("Weapon0") ?? CloseButton);
            }
            catch (Exception ex)
            {
                SetStatus("WEAPON BENCH UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[WeaponBench] Request failed: " + ex);
            }
        }

        // ---- helpers ----

        private int Owned(string typeId)
        {
            return InventoryOperations.CountItems(InventoryOperations.EnumerateItems(_home).Where(i => !InventoryOperations.IsIssued(i)), typeId);
        }

        private static string KeyOf(WeaponPart part)
        {
            return part != null ? part.PartId : RemoveKey;
        }

        private static bool IsGun(SerializedItem weapon)
        {
            return weapon != null && PluginServices.Catalog.FindItem(weapon.TypeId)?.IsMeleeWeapon == false;
        }

        private static NativeItemReference At(SerializedItem weapon)
        {
            return new NativeItemReference { InstanceId = weapon.InstanceId, TypeId = weapon.TypeId, SlotIndex = -1 };
        }

        private static string ShortNameOf(string typeId)
        {
            string name;
            return ShortNames.TryGetValue(typeId, out name) ? name : ItemText.Name(typeId).ToUpperInvariant();
        }

        private static int ConditionOf(SerializedItem weapon)
        {
            if (IsGun(weapon))
                return GunCondition.PercentOf(GunCondition.DirtOf(weapon.UpgradeIds));
            float full = ItemsDatabase.Instance.getItem(weapon.TypeId, false).maxDurability;
            return weapon.Durability < 0f || full <= 0f ? 100 : Mathf.Clamp(Mathf.RoundToInt(weapon.Durability / full * 100f), 0, 100);
        }
    }
}
