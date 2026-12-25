using System;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    internal static class MainMenuHooks
    {
        internal static void ShowOnTitle(MainMenu menu, string note)
        {
            // MainMenu doubles as the in-game pause menu; the dossier belongs to the title only.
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

        /// <summary>Phases in which closing the menu hands control back to the player.</summary>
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

            // Core.initUI() also closes the menu while a scene loads, and settlement closes it after locking
            // the player. Both rely on inputs staying forbidden.
            if (!InLivePlay || Core.loadingGame)
                return;
            if (PluginServices.InputGate != null && PluginServices.InputGate.IsModalActive)
                return;

            // Core.unpause() gives up when Player.inMenu() is true, which would leave the game frozen.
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
            // MainMenu.OnDisable normally releases the aim already; twice would drop a second throwable.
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
            // With a WorldGenerator the native method already closes the pause menu.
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
            // Without a finished WorldGenerator the native method starts loading a vanilla save.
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
            // Without a dossier to fall back on, blocking would leave a dead title screen.
            if (PluginServices.Presentation == null)
                return true;

            // Callers hide the title page first, so put it back instead of leaving a blank screen.
            if (__instance.profilesMenu != null)
                __instance.profilesMenu.SetActive(false);
            if (__instance.gameProfileAdvanced != null)
                __instance.gameProfileAdvanced.SetActive(false);
            if (__instance.newVerBox != null)
                __instance.newVerBox.SetActive(false);
            if (__instance.Menu0 != null)
                __instance.Menu0.SetActive(true);
            MainMenuHooks.ShowOnTitle(__instance, "VANILLA PROFILES ARE SEALED WHILE EXTRACTION IS INSTALLED. DISABLE THE PLUGIN TO PLAY THEM.");
            return false;
        }
    }
}
