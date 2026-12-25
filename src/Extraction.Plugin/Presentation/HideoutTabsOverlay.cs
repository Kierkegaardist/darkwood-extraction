using System;
using DarkwoodExtraction.Domain.Raids;
using UnityEngine;
using UnityEngine.EventSystems;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Paper tabs in the hideout corner, a guaranteed route to each station.</summary>
    internal sealed class HideoutTabsOverlay : MonoBehaviour
    {
        private Func<bool> _visible;
        private GameObject _strip;

        internal static HideoutTabsOverlay Create(Action<InteractionKind> onClick, Func<bool> visible)
        {
            var canvas = SovietUiStyle.CreateCanvas("DWX_HideoutTabs", null, 4900, true);
            SovietUiStyle.EnsureEventSystem();
            var overlay = canvas.gameObject.AddComponent<HideoutTabsOverlay>();
            overlay._visible = visible;

            var strip = SovietUiStyle.NewRect("Strip", canvas.transform);
            SovietUiStyle.Anchor(strip, new Vector2(1f, 1f), new Vector2(-14f, -14f), new Vector2(210f, 130f));
            overlay._strip = strip.gameObject;
            overlay.AddTab(strip, 0, "[DEPLOY MAP]", SovietUiStyle.Crimson, SovietUiStyle.Manila, () => onClick(InteractionKind.DeployMap));
            overlay.AddTab(strip, 1, "[QUARTERMASTER]", SovietUiStyle.Newsprint, SovietUiStyle.Ink, () => onClick(InteractionKind.QuartermasterHatch));
            overlay.AddTab(strip, 2, "[STASH]", SovietUiStyle.Newsprint, SovietUiStyle.Ink, () => onClick(InteractionKind.StashTrunk));
            strip.gameObject.SetActive(false);
            return overlay;
        }

        internal void Dispose()
        {
            InputGate.PointerOverChrome = false;
            Destroy(gameObject);
        }

        private void AddTab(Transform parent, int index, string label, Color fill, Color ink, Action onClick)
        {
            var button = SovietUiStyle.CreateButton("Tab" + index, parent, label, 16, SovietUiStyle.Alpha(fill, 0.88f), ink, onClick);
            SovietUiStyle.TopLeft((RectTransform)button.transform, 0f, index * 42f, 210f, 36f);
            var navigation = button.navigation;
            navigation.mode = UnityEngine.UI.Navigation.Mode.None;
            button.navigation = navigation;
            button.gameObject.AddComponent<ChromeHover>();
        }

        private void Update()
        {
            bool visible = _visible != null && _visible();
            if (_strip.activeSelf != visible)
                _strip.SetActive(visible);
        }

        private void OnDestroy()
        {
            InputGate.PointerOverChrome = false;
        }

        private sealed class ChromeHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public void OnPointerEnter(PointerEventData eventData)
            {
                InputGate.PointerOverChrome = true;
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                InputGate.PointerOverChrome = false;
            }

            private void OnDisable()
            {
                InputGate.PointerOverChrome = false;
            }
        }
    }
}
