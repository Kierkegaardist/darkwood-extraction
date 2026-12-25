using System;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Dossier card docked on the native title screen.</summary>
    internal sealed class ExtractionMainMenuOverlay
    {
        private readonly GameObject _root;
        private readonly UButton _enter;
        private readonly UButton _settings;
        private readonly Text _stamp;
        private readonly Text _note;
        private bool _requested;
        private bool _saveIsolationOk;
        private bool _nativeButtonsHidden;
        private bool _titlePageShielded;
        private float _enterClickedAt = -100f;

        internal ExtractionMainMenuOverlay(Transform parent)
        {
            var size = new Vector2(520f, 640f);
            var card = SovietUiStyle.CreateDocumentCard("MainMenuDossier", parent, size, "DOSSIER No. 41", "FORM 7-B\nFIELD USE ONLY");
            SovietUiStyle.Anchor(card, new Vector2(0f, 0.5f), new Vector2(70f, 0f), size);
            _root = card.gameObject;

            var lead = SovietUiStyle.CreateText("Lead", card,
                "SUBJECT: SALVAGE EXPEDITIONS\nSECTOR: SILENT FOREST\nRETURN BEFORE THE LIGHT DIES.", 18, SovietUiStyle.Ash, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.TopLeft(lead.rectTransform, 40f, 98f, 440f, 80f);

            _enter = SovietUiStyle.CreateButton("Extraction", card, "EXTRACTION MODE", 28, SovietUiStyle.Blood, SovietUiStyle.Bone, OnEnter);
            SovietUiStyle.TopLeft((RectTransform)_enter.transform, 40f, 192f, 440f, 74f);
            _settings = SovietUiStyle.CreateButton("Settings", card, "SETTINGS", 22, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnSettings);
            SovietUiStyle.TopLeft((RectTransform)_settings.transform, 40f, 282f, 440f, 54f);
            var quit = SovietUiStyle.CreateButton("Quit", card, "QUIT", 22, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => Core.quitGame());
            SovietUiStyle.TopLeft((RectTransform)quit.transform, 40f, 350f, 440f, 54f);
            foreach (var button in new[] { _enter, _settings, quit })
                button.transform.Find("Label").GetComponent<Text>().font = SovietUiStyle.DisplayFont;

            _stamp = SovietUiStyle.CreateStamp("Stamp", card, "CLEARED", 24, SovietUiStyle.MossBright, new Vector2(300f, 54f), -4f);
            SovietUiStyle.Anchor((RectTransform)_stamp.transform.parent, new Vector2(0.5f, 1f), new Vector2(0f, -424f), new Vector2(300f, 54f));

            _note = SovietUiStyle.CreateText("Note", card, string.Empty, 16, SovietUiStyle.BloodBright, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_note, 12);
            SovietUiStyle.TopLeft(_note.rectTransform, 40f, 494f, 440f, 64f);

            SovietUiStyle.CreateDivider(card, 40f, 564f, 440f, 1f, SovietUiStyle.BorderMid);
            var footer = SovietUiStyle.CreateText("Footer", card,
                "ISOLATED SAVE: 1_4Save_Extraction — Disable plugin to restore vanilla campaign", 14, SovietUiStyle.Ash, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.FitText(footer, 11);
            SovietUiStyle.TopLeft(footer.rectTransform, 40f, 572f, 440f, 40f);
            _root.SetActive(false);
        }

        internal void Show(bool saveIsolationOk, string statusNote)
        {
            _requested = true;
            _saveIsolationOk = saveIsolationOk;
            _enterClickedAt = -100f;
            // Null keeps whatever the coordinator last reported.
            if (statusNote != null)
                _note.text = statusNote;
            SovietUiStyle.SetStamp(_stamp, saveIsolationOk ? "CLEARED FOR ENTRY" : "SAVE NOT ISOLATED", saveIsolationOk ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright);
            if (!saveIsolationOk && _note.text.Length == 0)
                _note.text = "EXTRACTION IS LOCKED TO PROTECT YOUR VANILLA CAMPAIGN SAVE.";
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
                    SovietUiStyle.EnsureEventSystem();
                _root.SetActive(visible);
            }

            if (visible)
            {
                SetNativeButtons(menu, false);
                TakeOverPad();
                _enter.interactable = _saveIsolationOk && Time.unscaledTime - _enterClickedAt > 3f;
            }
            else if (_nativeButtonsHidden && menu != null)
            {
                // The pause menu is this same object and needs its buttons back.
                SetNativeButtons(menu, true);
            }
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
            // The pause menu is the same object during a run and must keep its page.
            // Exception: crash-recovery RaidSummary opens on the Darkwood title scene and must shield native Options/Quit.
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

        /// <summary>Stops pad presses from also reaching the hidden native buttons.</summary>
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
                _note.text = "EXTRACTION IS NOT READY. SEE THE BEPINEX LOG.";
                return;
            }
            _enterClickedAt = Time.unscaledTime;
            _enter.interactable = false;
            _note.text = "OPENING THE BUNKER...";
            try
            {
                coordinator.EnterExtractionMode();
                if (!string.IsNullOrEmpty(coordinator.LastError))
                    _note.text = coordinator.LastError;
            }
            catch (Exception ex)
            {
                _note.text = "COULD NOT START: " + ex.Message;
                PluginServices.Diagnostics?.LogError("[MainMenu] EnterExtractionMode failed: " + ex);
            }
        }

        private static void OnSettings()
        {
            if (MainMenu.Instance != null)
                MainMenu.Instance.goToOptionsMenu();
        }
    }
}
