using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>At the crosshair: the gun is jammed, and the button that clears it.</summary>
    internal sealed class JamCue
    {
        private const float Below = 32f, Width = 220f, Height = 20f, EdgeMargin = 60f;

        private readonly RectTransform _canvas;
        private readonly Text _label;

        internal JamCue(Transform canvas)
        {
            _canvas = (RectTransform)canvas;
            _label = SovietUiStyle.CreateText("Jam", canvas, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.AddOutline(_label);
            RectTransform rect = _label.rectTransform;
            rect.anchorMin = rect.anchorMax = Vector2.zero;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(Width, Height);
            _label.gameObject.SetActive(false);
        }

        internal void Tick(bool visible)
        {
            Player player = Player.Instance;
            bool shows = visible && GunJams.ShowsCue(player);
            if (_label.gameObject.activeSelf != shows)
                _label.gameObject.SetActive(shows);
            if (!shows)
                return;
            string text = "JAMMED [" + MainMenu.Instance.ControlsMenu.getButtonName("Reload").ToUpperInvariant() + "]";
            if (_label.text != text)
                _label.text = text;
            Vector2 at = Core.cursorPos(), size = _canvas.rect.size;
            at /= _canvas.localScale.x > 0f ? _canvas.localScale.x : 1f;
            float y = at.y - Below < EdgeMargin ? at.y + Below : at.y - Below;
            _label.rectTransform.anchoredPosition = new Vector2(Mathf.Clamp(at.x, EdgeMargin, size.x - EdgeMargin), Mathf.Clamp(y, EdgeMargin, size.y - EdgeMargin));
        }
    }
}
