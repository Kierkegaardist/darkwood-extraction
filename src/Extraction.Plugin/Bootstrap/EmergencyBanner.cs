using DarkwoodExtraction.Plugin.Darkwood.SaveIsolation;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Bootstrap
{
    /// <summary>
    /// Last-resort warning for when the mod did not start or save isolation failed. Uses only IMGUI and no
    /// plugin services, so it still works when composing them is what failed.
    /// </summary>
    public sealed class EmergencyBanner : MonoBehaviour
    {
        private const float Margin = 16f;
        private const float MaxWidth = 1100f;

        private GUIStyle _style;
        private Texture2D _background;

        internal static void Create()
        {
            var host = new GameObject("DarkwoodExtractionEmergencyBanner") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<EmergencyBanner>();
        }

        private static string Failure
        {
            get
            {
                return SaveIsolationState.KillSwitchTripped
                    ? "save isolation failed: " + SaveIsolationState.FailureReason
                    : PluginServices.StartupFailure;
            }
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint)
                return;
            var failure = Failure;
            // The dossier on the title screen already shows the same reason.
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            if (string.IsNullOrEmpty(failure)
                || (PluginServices.Presentation != null && coordinator != null && coordinator.IsMenuOverlayShown))
                return;

            if (_style == null)
                CreateStyle();
            var content = new GUIContent("DARKWOOD EXTRACTION IS DISABLED\n" + failure + "\n" + Advice());
            var width = Mathf.Min(MaxWidth, Screen.width - Margin * 2f);
            GUI.depth = -2000;
            _style.Draw(new Rect((Screen.width - width) / 2f, Margin, width, _style.CalcHeight(content, width)),
                content, false, false, false, false);
        }

        private static string Advice()
        {
            return EmergencyWriteGuard.Installed
                ? "Your original Darkwood saves have not been deleted. They may look missing, and NOTHING YOU DO IN THE BASE GAME"
                  + " WILL BE SAVED while this message is shown. Quit, then remove the plugin or check BepInEx/LogOutput.log."
                : "Saving could not be blocked. QUIT NOW and remove the plugin before you play. Details: BepInEx/LogOutput.log.";
        }

        private void CreateStyle()
        {
            _background = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            _background.SetPixel(0, 0, new Color(0.45f, 0.05f, 0.04f, 0.96f));
            _background.Apply();
            _style = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                fontStyle = FontStyle.Bold,
                wordWrap = true,
                richText = false,
                alignment = TextAnchor.UpperLeft,
                padding = new RectOffset(16, 16, 12, 12)
            };
            _style.normal.background = _background;
            _style.normal.textColor = Color.white;
        }

        private void OnDestroy()
        {
            if (_background != null)
                Destroy(_background);
        }
    }
}
