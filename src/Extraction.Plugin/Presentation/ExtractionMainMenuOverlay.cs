using System;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Borderless floating menu buttons styled directly after Darkwood's native title screen.</summary>
    internal sealed class ExtractionMainMenuOverlay
    {
        private readonly GameObject _root;
        private readonly UButton _enter;
        private readonly UButton _saves;
        private readonly UButton _settings;
        private readonly Text _note;
        private bool _requested;
        private bool _saveIsolationOk;
        private bool _nativeButtonsHidden;
        private bool _titlePageShielded;
        private int _primarySlotId = 1;
        private float _enterClickedAt = -100f;

        internal ExtractionMainMenuOverlay(Transform parent)
        {
            var root = SovietUiStyle.NewRect("MainMenuOverlay", parent);
            SovietUiStyle.Stretch(root, 0f, 0f, 0f, 0f);
            _root = root.gameObject;

            var column = SovietUiStyle.NewRect("Buttons", root);
            SovietUiStyle.Anchor(column, new Vector2(0.5f, 0.5f), new Vector2(0f, -34f), new Vector2(460f, 224f));

            _enter = SovietUiStyle.CreateTitleMenuButton("Extraction", column, "NEW GAME", 38, OnEnter);
            SovietUiStyle.TopLeft((RectTransform)_enter.transform, 0f, 0f, 460f, 52f);

            _saves = SovietUiStyle.CreateTitleMenuButton("Saves", column, "SAVES", 30, OnSaves);
            SovietUiStyle.TopLeft((RectTransform)_saves.transform, 0f, 60f, 460f, 46f);

            _settings = SovietUiStyle.CreateTitleMenuButton("Settings", column, "OPTIONS", 30, OnSettings);
            SovietUiStyle.TopLeft((RectTransform)_settings.transform, 0f, 114f, 460f, 46f);

            var quit = SovietUiStyle.CreateTitleMenuButton("Quit", column, "EXIT", 30, () => Core.quitGame());
            SovietUiStyle.TopLeft((RectTransform)quit.transform, 0f, 168f, 460f, 46f);

            var statusArea = SovietUiStyle.NewRect("StatusArea", root);
            SovietUiStyle.Anchor(statusArea, new Vector2(0.5f, 0f), new Vector2(0f, 18f), new Vector2(960f, 52f));

            _note = SovietUiStyle.CreateText("Note", statusArea, string.Empty, 13, SovietUiStyle.BloodBright, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.AddOutline(_note);
            SovietUiStyle.FitText(_note, 10);
            SovietUiStyle.TopLeft(_note.rectTransform, 0f, 0f, 960f, 26f);

            var footer = SovietUiStyle.CreateText("Footer", statusArea,
                "1_4Save_Extraction  \u2022  Disable plugin for vanilla", 11, SovietUiStyle.Rgb(0x86, 0x86, 0x82), TextAnchor.MiddleCenter, FontStyle.Normal);
            SovietUiStyle.AddOutline(footer);
            SovietUiStyle.FitText(footer, 9);
            SovietUiStyle.TopLeft(footer.rectTransform, 0f, 26f, 960f, 22f);

            _root.SetActive(false);
        }

        internal void Show(bool saveIsolationOk, string statusNote)
        {
            _requested = true;
            _saveIsolationOk = saveIsolationOk;
            _enterClickedAt = -100f;
            if (statusNote != null)
            {
                _note.color = SovietUiStyle.Rgb(0xD0, 0x30, 0x30);
                _note.text = statusNote;
            }
            if (!saveIsolationOk && _note.text.Length == 0)
            {
                _note.color = SovietUiStyle.Rgb(0xD0, 0x30, 0x30);
                _note.text = "SAVE ISOLATION LOCKED";
            }
            RefreshPrimaryLabel();
            Tick(false);
        }

        internal void Hide()
        {
            _requested = false;
            Tick(false);
        }

        internal void Tick(bool modalVisible)
        {
            var menu = MainMenu.Instance;
            ShieldTitlePage(menu, modalVisible);
            var coordinator = PluginServices.Coordinator;
            bool atTitle = coordinator == null || coordinator.Phase == SessionPhase.MainMenu;
            bool visible = _requested && atTitle && menu != null && IsTitlePage(menu);
            if (_root.activeSelf != visible)
            {
                if (visible)
                {
                    SovietUiStyle.EnsureEventSystem();
                    RefreshPrimaryLabel();
                }
                _root.SetActive(visible);
            }

            if (visible)
            {
                SetNativeButtons(menu, false);
                TakeOverPad();
                bool ready = _saveIsolationOk && Time.unscaledTime - _enterClickedAt > 3f;
                _enter.interactable = ready;
                _saves.interactable = _saveIsolationOk;
            }
            else if (_nativeButtonsHidden && menu != null)
            {
                SetNativeButtons(menu, true);
            }
        }

        private void RefreshPrimaryLabel()
        {
            int recent = PluginServices.SlotStore != null ? PluginServices.SlotStore.FindMostRecentActiveSlot() : 0;
            _primarySlotId = recent > 0 ? recent : 1;
            SovietUiStyle.SetButtonLabel(_enter, recent > 0 ? "CONTINUE" : "NEW GAME");
        }

        /// <summary>
        /// Native buttons raycast the mouse on their own, outside the input gate, so the title page
        /// has to go away while a modal such as the crash recovery report covers it.
        /// </summary>
        private void ShieldTitlePage(MainMenu menu, bool modalVisible)
        {
            if (menu == null || menu.Menu0 == null)
            {
                _titlePageShielded = false;
                return;
            }
            bool recoverySummaryOnTitle = string.Equals(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name, "Darkwood", StringComparison.OrdinalIgnoreCase)
                && PluginServices.Coordinator != null
                && PluginServices.Coordinator.Phase == SessionPhase.RaidSummary;
            if (!IsTitleMenu(menu) && !recoverySummaryOnTitle)
            {
                if (_titlePageShielded)
                    menu.Menu0.SetActive(true);
                _titlePageShielded = false;
                return;
            }
            if (modalVisible && Core.mainMenu && menu.gameObject.activeInHierarchy && menu.Menu0.activeSelf)
            {
                menu.Menu0.SetActive(false);
                _titlePageShielded = true;
            }
            else if (!modalVisible && _titlePageShielded)
            {
                menu.Menu0.SetActive(true);
                _titlePageShielded = false;
            }
        }

        internal static bool IsPauseMenu(MainMenu menu)
        {
            return (PluginServices.Coordinator != null && PluginServices.Coordinator.Phase != SessionPhase.MainMenu)
                || (menu != null && menu.ResumeBtn != null && menu.ResumeBtn.gameObject.activeSelf);
        }

        private static bool IsTitleMenu(MainMenu menu)
        {
            return menu != null && !IsPauseMenu(menu);
        }

        private static bool IsTitlePage(MainMenu menu)
        {
            return menu.gameObject.activeInHierarchy
                && IsTitleMenu(menu)
                && IsOpen(menu.Menu0)
                && !IsOpen(menu.OptionsMenu)
                && !IsOpen(menu.profilesMenu)
                && !IsOpen(menu.gameProfileAdvanced)
                && !IsOpen(menu.newGameBox)
                && !IsOpen(menu.confirmBox)
                && !IsOpen(menu.gammaBox)
                && !IsOpen(menu.newVerBox)
                && !IsOpen(menu.earlyAccessBox)
                && !IsOpen(menu.restartBox)
                && !IsOpen(menu.applySettingsBox)
                && !IsOpen(menu.profileErrorBox)
                && !IsOpen(menu.profileCorruptedBox)
                && (Controller.Instance == null || !Controller.Instance.inCredits);
        }

        private void TakeOverPad()
        {
            if (!UiInput.ControllerMode)
                return;
            if (Controller.Instance != null)
                Controller.Instance.currentlySelectedControllerButton = null;
            var events = EventSystem.current;
            if (events != null && (events.currentSelectedGameObject == null || !events.currentSelectedGameObject.activeInHierarchy))
                events.SetSelectedGameObject(_saveIsolationOk ? _enter.gameObject : _settings.gameObject);
        }

        private static bool IsOpen(GameObject go)
        {
            return go != null && go.activeInHierarchy;
        }

        private void SetNativeButtons(MainMenu menu, bool active)
        {
            _nativeButtonsHidden = !active;
            Toggle(menu.playBtn, active && !IsPauseMenu(menu));
            Toggle(menu.optionsBtn, active);
            Toggle(menu.creditsBtn, active && !IsPauseMenu(menu));
            Toggle(menu.quitBtn, active);
        }

        private static void Toggle(GameObject go, bool active)
        {
            if (go != null && go.activeSelf != active)
                go.SetActive(active);
        }

        private void OnEnter()
        {
            var coordinator = PluginServices.Coordinator;
            if (!_saveIsolationOk || !PluginServices.SaveIsolationVerified || coordinator == null)
            {
                _note.color = SovietUiStyle.Rgb(0xD0, 0x30, 0x30);
                _note.text = "EXTRACTION UNAVAILABLE";
                return;
            }
            _enterClickedAt = Time.unscaledTime;
            _enter.interactable = false;
            _note.color = SovietUiStyle.Bone;
            _note.text = "LOADING...";
            try
            {
                coordinator.EnterExtractionMode(_primarySlotId);
                if (!string.IsNullOrEmpty(coordinator.LastError))
                {
                    _note.color = SovietUiStyle.Rgb(0xD0, 0x30, 0x30);
                    _note.text = coordinator.LastError;
                }
            }
            catch (Exception ex)
            {
                _note.color = SovietUiStyle.Rgb(0xD0, 0x30, 0x30);
                _note.text = "START FAILED: " + ex.Message;
                PluginServices.Diagnostics?.LogError("[MainMenu] EnterExtractionMode failed: " + ex);
            }
        }

        private void OnSaves()
        {
            if (!_saveIsolationOk || !PluginServices.SaveIsolationVerified || MainMenu.Instance == null)
                return;
            _note.text = string.Empty;
            MainMenu.Instance.displayProfilesMenu();
        }

        private static void OnSettings()
        {
            if (MainMenu.Instance != null)
                MainMenu.Instance.goToOptionsMenu();
        }
    }
}
