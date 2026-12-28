using System.Runtime.CompilerServices;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The key that cleans and bandages.</summary>
    internal static class CleanInput
    {
        private const string PadAction = "Primary Action";

        internal static string PadLabel
        {
            get { return UiInput.PadName(PadAction); }
        }

        internal static string Label
        {
            get { return UiInput.ControllerMode ? PadLabel : ModKeys.Label(ModKey.Help); }
        }

        internal static bool Held
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get { return ModKeys.Held(ModKey.Help) || UiInput.PadHeld(PadAction); }
        }
    }

    /// <summary>Above the spot that the player can clean or the man he can bandage: what it is, the key, and how far he is.</summary>
    internal sealed class CleanHud
    {
        private const float Width = 150f;
        private const float Height = 42f;
        private const float Above = 58f;

        private readonly RectTransform _card;
        private readonly RectTransform _canvas;
        private readonly Text _label;
        private readonly RectTransform _bar;

        internal CleanHud(Transform canvas)
        {
            _canvas = (RectTransform)canvas;
            var card = SovietUiStyle.CreatePanel("Clean", canvas, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.78f), false);
            _card = card.rectTransform;
            _card.anchorMin = _card.anchorMax = Vector2.zero;
            _card.pivot = new Vector2(0.5f, 0f);
            _card.sizeDelta = new Vector2(Width, Height);
            SovietUiStyle.CreateFrame("Outer", card.transform, SovietUiStyle.BorderDim);
            _label = SovietUiStyle.CreateText("Label", card.transform, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.FitText(_label, 9);
            SovietUiStyle.TopLeft(_label.rectTransform, 6f, 5f, Width - 12f, 20f);
            _bar = SovietUiStyle.CreateProgressBar("Bar", card.transform, SovietUiStyle.SurfaceInset, SovietUiStyle.MossBright);
            SovietUiStyle.TopLeft(_bar, 10f, 29f, Width - 20f, 6f);
            card.gameObject.SetActive(false);
        }

        internal void Tick()
        {
            var pile = PluginServices.MessView?.InReach;
            var team = PluginServices.Team;
            var patient = team?.Patient;
            var camera = (pile != null || patient != null) && CamMain.Instance != null ? CamMain.Instance.GetComponent<Camera>() : null;
            if (_card.gameObject.activeSelf != (camera != null))
                _card.gameObject.SetActive(camera != null);
            if (camera == null)
                return;
            var scale = _canvas.localScale.x > 0f ? _canvas.localScale.x : 1f;
            Vector2 screen = camera.WorldToScreenPoint((patient != null ? patient.transform.position : pile.Position) + new Vector3(0f, 0f, Above));
            _card.anchoredPosition = screen / scale;
            var text = patient == null ? pile.Kind.Label + "  [HOLD " + CleanInput.Label + "]"
                : team.GivesRounds ? "GIVE " + team.HandfulRounds + " RDS  [HOLD " + CleanInput.Label + "]"
                : team.PlayerHasBandage ? "BANDAGE  [HOLD " + CleanInput.Label + "]" : "NEEDS 1 BANDAGE";
            if (_label.text != text)
                _label.text = text;
            SovietUiStyle.SetProgress(_bar, patient != null ? team.AidDone : pile.Done);
        }
    }
}
