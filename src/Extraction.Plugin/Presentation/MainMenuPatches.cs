using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Persistence;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    internal static class MainMenuHooks
    {
        private static readonly string[] HiddenAdvancedChildren =
        {
            "StartFromCh2Info", "DifficultyBtn", "Difficulty", "CurrentDifficulty",
            "SkipPrologueBtn", "SkipPrologueText", "BackerContentBtn", "BackerContentText", "CurrentBackerContent"
        };

        internal static void ShowOnTitle(MainMenu menu, string note)
        {
            if (PluginServices.Presentation == null || ExtractionMainMenuOverlay.IsPauseMenu(menu))
                return;
            try
            {
                PluginServices.Presentation.ShowMainMenuOverlay(PluginServices.SaveIsolationVerified, note);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[MainMenu] Overlay failed: " + ex);
            }
        }

        internal static void PopulateProfilesMenu(MainMenu menu)
        {
            var store = PluginServices.SlotStore;
            var slots = store.ListSlots(PluginServices.Catalog);

            if (Core.profiles == null)
                Core.profiles = new List<GameProfile>();
            Core.profiles.Clear();

            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                var profile = new GameProfile(slot.SlotId, slot.Exists, Math.Max(1, slot.TotalExtractions + slot.TotalDeaths))
                {
                    chapter = 1,
                    majorVersion = 1,
                    minorVersion = 4,
                    fullRelease = true,
                    timeSaved = slot.Exists ? slot.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : string.Empty
                };
                Core.profiles.Add(profile);
            }

            if (menu.Menu0 != null)
                menu.Menu0.SetActive(false);
            if (menu.gameProfileAdvanced != null)
                menu.gameProfileAdvanced.SetActive(false);
            if (menu.newVerBox != null)
                menu.newVerBox.SetActive(false);
            if (menu.confirmBox != null)
                menu.confirmBox.SetActive(false);
            if (menu.newGameBox != null)
                menu.newGameBox.SetActive(false);

            if (menu.profilesMenu == null)
                return;

            var parent = menu.profilesMenu.transform;
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i);
                if (child != null && child.name != "Back")
                    UnityEngine.Object.Destroy(child.gameObject);
            }

            if (menu.gameProfilesBtn == null)
                menu.gameProfilesBtn = new List<global::Button>();
            menu.gameProfilesBtn.Clear();

            menu.profilesMenu.SetActive(true);
            for (int i = 0; i < Core.profiles.Count; i++)
            {
                var pos = new Vector3(0f, 0f, -i * 50 + 150);
                var go = Core.AddPrefab("UI/MainMenu/GameProfile", pos, Quaternion.Euler(90f, 0f, 0f), menu.profilesMenu, false);
                if (go == null)
                    continue;
                var btn = go.GetComponent<GameProfileBtn>();
                if (btn == null)
                    continue;
                btn.transform.localScale = Vector3.one;
                btn.profile = Core.profiles[i];
                FormatProfileButton(btn, slots[i]);
                var uiButton = btn.GetComponent<global::Button>();
                if (uiButton != null)
                    menu.gameProfilesBtn.Add(uiButton);
            }

            if (Controller.Instance != null)
                Controller.Instance.waitFramesAndRun(() => menu.populateSelectProfileButtons(), 1);
        }

        internal static void FormatProfileButton(GameProfileBtn btn, CampaignSlotSummary slot)
        {
            if (btn == null || slot == null)
                return;
            var title = btn.GetComponent<tk2dTextMesh>();
            if (title != null)
                title.text = "SLOT " + slot.SlotId;

            if (btn.dayText != null)
            {
                btn.dayText.gameObject.SetActive(true);
                btn.dayText.text = !slot.Exists
                    ? "EMPTY"
                    : slot.IsCorrupt
                        ? "CORRUPT"
                        : slot.Credits + " CR | " + slot.TotalExtractions + " EXT | RENOWN " + slot.Standing;
            }

            if (btn.alphaText != null)
                btn.alphaText.gameObject.SetActive(false);
        }

        internal static void DisplayProfileDetails(MainMenu menu, int id)
        {
            var store = PluginServices.SlotStore;
            int slotId = Math.Max(1, Math.Min(SlotCampaignStore.SlotCount, id));
            var slot = store.GetSlotSummary(slotId, PluginServices.Catalog);

            if (Core.profiles == null || Core.profiles.Count < slotId)
                PopulateProfilesMenu(menu);

            menu.currentProfileID = slotId;
            Core.currentProfile = Core.profiles != null && Core.profiles.Count >= slotId ? Core.profiles[slotId - 1] : null;
            menu.creatingProfile = !slot.Exists;

            if (menu.profilesMenu != null)
                menu.profilesMenu.SetActive(false);
            if (menu.gameProfileAdvanced == null)
                return;
            menu.gameProfileAdvanced.SetActive(true);

            var root = menu.gameProfileAdvanced.transform;
            for (int i = 0; i < HiddenAdvancedChildren.Length; i++)
                SetChildActive(root, HiddenAdvancedChildren[i], false);

            var playBtn = menu.gameProfileAdvanced.GetComponent<global::Button>();
            var playMesh = playBtn != null && playBtn.textMesh != null
                ? playBtn.textMesh
                : menu.gameProfileAdvanced.GetComponent<tk2dTextMesh>();
            if (playMesh != null)
                playMesh.text = slot.Exists ? "CONTINUE" : "NEW GAME";

            SetChildText(root, "Timesaved", true,
                slot.Exists
                    ? "SLOT " + slotId + "  -  " + slot.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                    : "SLOT " + slotId + "  -  EMPTY");

            if (slot.Exists && !slot.IsCorrupt)
            {
                SetChildText(root, "Chapter", true, "CREDITS " + slot.Credits + "  |  RENOWN " + slot.Standing);
                SetChildText(root, "Day", true, "EXTRACTIONS " + slot.TotalExtractions + "  |  DEATHS " + slot.TotalDeaths);
            }
            else if (slot.IsCorrupt)
            {
                SetChildText(root, "Chapter", true, "CORRUPT SAVE");
                SetChildActive(root, "Day", false);
            }
            else
            {
                SetChildActive(root, "Chapter", false);
                SetChildActive(root, "Day", false);
            }

            SetChildActive(root, "DeleteBtn", slot.Exists);
            SetChildActive(root, "BackBtn", true);

            if (Globals.Instance != null && Globals.Instance.controllerMode && menu.controllerButtons != null)
            {
                menu.controllerButtons.Clear();
                if (playBtn != null)
                    menu.controllerButtons.Add(playBtn);
                if (slot.Exists)
                    AddChildButton(menu, root, "DeleteBtn");
                AddChildButton(menu, root, "BackBtn");
                menu.rolloutControllerButtons();
                menu.currentlySelectedControllerButton = 0;
                menu.selectMenuOption(0);
            }
        }

        internal static void LaunchSelectedSlot(int slotId)
        {
            var menu = MainMenu.Instance;
            if (menu != null)
            {
                if (menu.gameProfileAdvanced != null)
                    menu.gameProfileAdvanced.SetActive(false);
                if (menu.profilesMenu != null)
                    menu.profilesMenu.SetActive(false);
                if (menu.confirmBox != null)
                    menu.confirmBox.SetActive(false);
            }
            int clamped = Math.Max(1, Math.Min(SlotCampaignStore.SlotCount, slotId));
            PluginServices.Coordinator?.EnterExtractionMode(clamped);
        }

        private static void SetChildActive(Transform root, string childName, bool active)
        {
            var child = root.Find(childName);
            if (child != null && child.gameObject.activeSelf != active)
                child.gameObject.SetActive(active);
        }

        private static void SetChildText(Transform root, string childName, bool active, string text)
        {
            var child = root.Find(childName);
            if (child == null)
                return;
            child.gameObject.SetActive(active);
            var mesh = child.GetComponent<tk2dTextMesh>();
            if (mesh != null)
                mesh.text = text;
        }

        private static void AddChildButton(MainMenu menu, Transform root, string childName)
        {
            var child = root.Find(childName);
            var btn = child != null ? child.GetComponent<global::Button>() : null;
            if (btn != null)
                menu.controllerButtons.Add(btn);
        }
    }

    /// <summary>
    /// The native pause menu treats a scene without a WorldGenerator, such as the hideout, as the title screen.
    /// These hooks give it pause behavior whenever an extraction session is running.
    /// </summary>
    internal static class PauseMenuHooks
    {
        internal static bool InSession
        {
            get { return PluginServices.Coordinator != null && PluginServices.Coordinator.Phase != SessionPhase.MainMenu; }
        }

        private static bool InLivePlay
        {
            get
            {
                var coordinator = PluginServices.Coordinator;
                return coordinator != null
                    && (coordinator.Phase == SessionPhase.Hideout || coordinator.Phase == SessionPhase.InRaid);
            }
        }

        internal static void ApplyPauseLayout(MainMenu menu)
        {
            SetActive(menu.playBtn, false);
            SetActive(menu.creditsBtn, false);
            if (menu.ResumeBtn != null)
                SetActive(menu.ResumeBtn.gameObject, true);
            if (menu.HelpBtn != null)
                SetActive(menu.HelpBtn.gameObject, true);
            SetActive(menu.mainMenuBtn, true);

            Place(menu.optionsBtn, -60f);
            Place(menu.mainMenuBtn, -120f);
            Place(menu.quitBtn, -180f);
        }

        internal static void ResumePlay()
        {
            Core.mainMenu = false;

            if (!InLivePlay || Core.loadingGame)
                return;
            if (PluginServices.InputGate != null && PluginServices.InputGate.IsModalActive)
                return;

            if (Core.Paused)
            {
                Core.Paused = false;
                Guarded("audio", () => AudioController.UnpauseAll(0f));
            }
            Time.timeScale = 1f;

            var player = Player.Instance;
            bool dying = player != null && (player.dying || !player.alive);
            if (!dying)
                Core.ForbidInputs = false;

            var input = InputScript.Instance;
            if (input != null)
            {
                input.clicked = false;
                input.lmbDown = false;
            }
            if (player == null || dying)
                return;
            if (player.aiming && !player.aimingReturn)
                Guarded("aim", player.onReleaseAim);
            if (input != null)
                Guarded("inputs", player.checkInputs);
        }

        internal static bool IsSubMenuOpen(MainMenu menu)
        {
            return IsOpen(menu.helpBox)
                || IsOpen(menu.applySettingsBox)
                || IsOpen(menu.resolutionBox)
                || IsOpen(menu.OptionsMenu)
                || IsOpen(menu.gammaBox)
                || IsOpen(menu.profilesMenu)
                || IsOpen(menu.gameProfileAdvanced)
                || IsOpen(menu.newVerBox)
                || IsOpen(menu.confirmBox)
                || IsOpen(menu.restartBox)
                || (menu.ControlsMenu != null && menu.ControlsMenu.assigningMapping);
        }

        internal static void Guarded(string step, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[PauseMenu] " + step + " failed: " + ex);
            }
        }

        private static bool IsOpen(GameObject go)
        {
            return go != null && go.activeInHierarchy;
        }

        private static void SetActive(GameObject go, bool active)
        {
            if (go != null && go.activeSelf != active)
                go.SetActive(active);
        }

        private static void Place(GameObject go, float y)
        {
            var position = go != null ? go.GetComponent<PositionMe>() : null;
            if (position == null)
                return;
            position.offset = new Vector2(0f, y);
            position.init();
        }
    }

    [HarmonyPatch(typeof(MainMenu), "OnEnable", new Type[0])]
    internal static class MainMenuOnEnablePatch
    {
        private static void Postfix(MainMenu __instance)
        {
            if (PauseMenuHooks.InSession)
                PauseMenuHooks.Guarded("layout", () => PauseMenuHooks.ApplyPauseLayout(__instance));
        }
    }

    [HarmonyPatch(typeof(MainMenu), "close", new Type[0])]
    internal static class MainMenuClosePatch
    {
        private static void Postfix()
        {
            if (PauseMenuHooks.InSession)
                PauseMenuHooks.ResumePlay();
        }
    }

    [HarmonyPatch(typeof(InputScript), "pressEscInMainMenu", new Type[0])]
    internal static class PressEscInMainMenuPatch
    {
        private static bool Prefix(ref bool __result)
        {
            if (!PauseMenuHooks.InSession || WorldGenerator.Instance != null)
                return true;
            var menu = MainMenu.Instance;
            if (menu == null || !menu.gameObject.activeInHierarchy || PauseMenuHooks.IsSubMenuOpen(menu))
                return true;
            Core.showHidePauseMenu();
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(global::Button), "resumeGame", new Type[0])]
    internal static class ButtonResumeGamePatch
    {
        private static bool Prefix()
        {
            if (!PauseMenuHooks.InSession)
                return true;
            if (Controller.Instance != null)
                Controller.Instance.waitFramesAndRun(() => Core.showHidePauseMenu(), 1);
            else
                Core.showHidePauseMenu();
            return false;
        }
    }

    [HarmonyPatch(typeof(MainMenu), "Start", new Type[0])]
    internal static class MainMenuStartPatch
    {
        private static void Postfix(MainMenu __instance)
        {
            MainMenuHooks.ShowOnTitle(__instance, null);
        }
    }

    [HarmonyPatch(typeof(MainMenu), "open", new[] { typeof(bool) })]
    internal static class MainMenuOpenPatch
    {
        private static void Postfix(MainMenu __instance)
        {
            MainMenuHooks.ShowOnTitle(__instance, null);
        }
    }

    [HarmonyPatch(typeof(MainMenu), "displayProfilesMenu", new Type[0])]
    internal static class MainMenuProfilesPatch
    {
        private static bool Prefix(MainMenu __instance)
        {
            if (PluginServices.Presentation == null)
                return true;
            if (PluginServices.SlotStore == null || !PluginServices.SaveIsolationVerified)
            {
                if (__instance.profilesMenu != null)
                    __instance.profilesMenu.SetActive(false);
                if (__instance.gameProfileAdvanced != null)
                    __instance.gameProfileAdvanced.SetActive(false);
                if (__instance.newVerBox != null)
                    __instance.newVerBox.SetActive(false);
                if (__instance.Menu0 != null)
                    __instance.Menu0.SetActive(true);
                MainMenuHooks.ShowOnTitle(__instance, "SAVE ISOLATION LOCKED");
                return false;
            }

            try
            {
                MainMenuHooks.PopulateProfilesMenu(__instance);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[MainMenu] Populating saves failed: " + ex);
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(GameProfileBtn), "Start", new Type[0])]
    internal static class GameProfileBtnStartPatch
    {
        private static void Postfix(GameProfileBtn __instance)
        {
            if (PluginServices.SlotStore == null || !PluginServices.SaveIsolationVerified || __instance?.profile == null)
                return;
            int id = __instance.profile.id;
            if (id < 1 || id > SlotCampaignStore.SlotCount)
                return;
            try
            {
                MainMenuHooks.FormatProfileButton(__instance, PluginServices.SlotStore.GetSlotSummary(id, PluginServices.Catalog));
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[MainMenu] Formatting slot failed: " + ex);
            }
        }
    }

    [HarmonyPatch(typeof(MainMenu), "displayProfile", new[] { typeof(int) })]
    internal static class MainMenuDisplayProfilePatch
    {
        private static bool Prefix(MainMenu __instance, int id)
        {
            if (PluginServices.SlotStore == null || !PluginServices.SaveIsolationVerified)
                return true;
            try
            {
                MainMenuHooks.DisplayProfileDetails(__instance, id);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[MainMenu] Displaying slot failed: " + ex);
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(global::Button), "playProfile", new Type[0])]
    internal static class ButtonPlayProfilePatch
    {
        private static bool Prefix()
        {
            if (PluginServices.Coordinator == null || PluginServices.SlotStore == null)
                return true;
            int slotId = MainMenu.Instance != null ? MainMenu.Instance.currentProfileID : 1;
            MainMenuHooks.LaunchSelectedSlot(slotId);
            return false;
        }
    }

    [HarmonyPatch(typeof(global::Button), "newGame", new Type[0])]
    internal static class ButtonNewGamePatch
    {
        private static bool Prefix()
        {
            if (PluginServices.Coordinator == null || PluginServices.SlotStore == null)
                return true;
            int slotId = MainMenu.Instance != null ? MainMenu.Instance.currentProfileID : 1;
            MainMenuHooks.LaunchSelectedSlot(slotId);
            return false;
        }
    }

    [HarmonyPatch(typeof(SaveManager), "deleteCurrentProfile", new[] { typeof(bool) })]
    internal static class SaveManagerDeleteCurrentProfilePatch
    {
        private static bool Prefix()
        {
            if (PluginServices.SlotStore == null)
                return true;
            int slotId = MainMenu.Instance != null ? MainMenu.Instance.currentProfileID : 1;
            if (!PluginServices.SlotStore.DeleteSlot(slotId, out var error))
                PluginServices.Diagnostics?.LogError("[MainMenu] Deleting slot " + slotId + " failed: " + error);
            return false;
        }
    }
}
