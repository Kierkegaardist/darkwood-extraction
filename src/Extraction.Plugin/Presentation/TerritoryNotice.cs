using System;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    using UI = global::UI;

    /// <summary>Top right, when the player comes into another area: whose it is, what they think of him and how dangerous it is.</summary>
    internal sealed class TerritoryNotice
    {
        private const float FadeIn = 0.12f;
        private const float Stay = 4.5f;
        private const float FadeOut = 0.45f;
        private const float Width = 620f;
        private const float FullHeight = 170f;
        private const float ShortHeight = 144f;
        private const float Left = 164f;
        private const float TextWidth = 412f;
        private static readonly Color White = new Color32(222, 217, 204, 255);
        private static readonly Color Muted = new Color32(175, 169, 151, 255);
        private static readonly Color DangerInk = new Color32(223, 161, 114, 255);
        private static readonly Color ScratchOn = new Color32(200, 132, 91, 255);
        private static readonly Color ScratchOff = new Color32(71, 67, 62, 255);

        private readonly RectTransform _card;
        private readonly CanvasGroup _fade;
        private readonly Text _area;
        private readonly Text _holder;
        private readonly Text _stance;
        private readonly Text _danger;
        private readonly Text _detail;
        private readonly Image[] _scratches = new Image[TerritoryDanger.Highest];
        private int _seen;
        private EncounterDirector _of;
        private float _since = float.NegativeInfinity;

        internal TerritoryNotice(Transform parent)
        {
            Image card = SovietUiStyle.CreatePanel("TerritoryNotice", parent, Color.white, false);
            card.sprite = DarkwoodAssetBridge.InfoPopupBand ?? SovietUiStyle.FadeLeftSprite;
            _card = SovietUiStyle.Anchor(card.rectTransform, Vector2.one, new Vector2(-26f, -22f), new Vector2(Width, FullHeight));
            _fade = card.gameObject.AddComponent<CanvasGroup>();
            Line("Entering", "ENTERING", 17f, Muted, FontStyle.Normal, TextAnchor.MiddleLeft);
            _area = Line("Area", string.Empty, 17f, White, FontStyle.Bold, TextAnchor.MiddleRight);
            _holder = Line("Holder", string.Empty, 47f, White, FontStyle.Bold, TextAnchor.MiddleLeft);
            _stance = Line("Stance", string.Empty, 47f, White, FontStyle.Bold, TextAnchor.MiddleRight);
            SovietUiStyle.CreateDivider(card.transform, Left, 82f, TextWidth, 1f, SovietUiStyle.Rgb(0x3A, 0x38, 0x34));
            Line("Danger", "DANGER", 87f, Muted, FontStyle.Normal, TextAnchor.MiddleLeft);
            _danger = Line("Level", string.Empty, 87f, DangerInk, FontStyle.Bold, TextAnchor.MiddleRight);
            _detail = Line("Detail", string.Empty, 121f, Muted, FontStyle.Normal, TextAnchor.MiddleRight);
            System.Random hand = new System.Random(9);
            for (int i = 0; i < _scratches.Length; i++)
            {
                _scratches[i] = SovietUiStyle.CreatePanel("Scratch" + i, card.transform, Color.white, false);
                _scratches[i].sprite = Scratch(hand);
                SovietUiStyle.TopLeft(_scratches[i].rectTransform, Left + 112f + i * 18f, 86f, 16f, 34f);
            }

            card.gameObject.SetActive(false);
        }

        private Text Line(string name, string content, float y, Color color, FontStyle style, TextAnchor anchor)
        {
            Text text = SovietUiStyle.CreateText(name, _card, content, 21, color, anchor, style);
            SovietUiStyle.TopLeft(text.rectTransform, Left, y, TextWidth, 32f);
            SovietUiStyle.FitText(text, 13);
            return text;
        }

        internal void Tick(bool visible)
        {
            EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
            if (encounters != _of || (encounters != null && encounters.Entered < _seen))
            {
                _of = encounters;
                _seen = 0;
                _since = float.NegativeInfinity;
            }

            visible &= ModKeys.IsOn(ModKeys.ShowNotice);
            if (encounters != null && visible && encounters.Here != null && encounters.Entered != _seen)
            {
                _seen = encounters.Entered;
                _since = Time.time;
                Fill(encounters.Here);
            }

            float age = Time.time - _since;
            bool shown = visible && encounters != null && encounters.Here != null && age < FadeIn + Stay + FadeOut;
            if (_card.gameObject.activeSelf != shown)
                _card.gameObject.SetActive(shown);
            if (!shown)
                return;
            // The game tells about new places in the same corner.
            UI ui = Singleton<UI>.Instance;
            bool isTaken = ui != null && ui.JournalInfoPopup != null && ui.JournalInfoPopup.gameObject.activeInHierarchy;
            _card.anchoredPosition = new Vector2(-26f, isTaken ? -104f : -22f);
                _fade.alpha = age < FadeIn ? age / FadeIn : Mathf.Clamp01((FadeIn + Stay + FadeOut - age) / FadeOut);
        }

        private void Fill(AreaFacts here)
        {
            bool isFaction = FactionStandingPolicy.IsKnownFaction(here.Area.Holder);
            _area.text = here.Area.DisplayName + (here.Area.IsBase ? " (HOME)" : string.Empty);
            _holder.text = here.IsHeld ? WarPolicy.NameOf(here.Area.Holder) : "UNCLAIMED";
            _holder.color = isFaction ? FactionCombatAdapter.GetFactionTint(here.Area.Holder) : here.IsHeld ? new Color32(190, 149, 209, 255) : (Color32)Muted;
            _stance.text = here.IsHeld ? FactionStandingPolicy.FormatStanceLabel(here.Stance) : string.Empty;
            _danger.text = TerritoryDanger.NameOf(here.Danger);
            _detail.text = here.IsContested ? "CONTESTED  /  " + WarPolicy.NameOf(here.Area.Rival)
                : !string.IsNullOrEmpty(here.Area.TakenFrom) ? "TAKEN FROM  /  " + WarPolicy.NameOf(here.Area.TakenFrom) : string.Empty;
            for (int i = 0; i < _scratches.Length; i++)
                _scratches[i].color = i < here.Danger ? ScratchOn : ScratchOff;
            _card.sizeDelta = new Vector2(Width, _detail.text.Length > 0 ? FullHeight : ShortHeight);
        }

        private static Sprite Scratch(System.Random hand)
        {
            const int width = 16, height = 34;
            Color32[] pixels = new Color32[width * height];
            for (int pass = 0; pass < 3; pass++)
            {
                Vector2[] points =
                {
                    new Vector2(6f + hand.Next(7), height - 2 - hand.Next(6)), new Vector2(6f, height / 2f), new Vector2(2f + hand.Next(5), 1 + hand.Next(6))
                };
                for (int part = 0; part < 2; part++)
                {
                    for (int step = 0; step <= 40; step++)
                    {
                        Vector2 at = Vector2.Lerp(points[part], points[part + 1], step / 40f);
                        for (int wide = 0; wide < 2; wide++)
                        {
                            int x = Mathf.Clamp((int)at.x + wide, 0, width - 1), y = Mathf.Clamp((int)at.y, 0, height - 1);
                            pixels[y * width + x] = new Color32(255, 255, 255, 255);
                        }
                    }
                }
            }

            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), 100f);
        }
    }
}
