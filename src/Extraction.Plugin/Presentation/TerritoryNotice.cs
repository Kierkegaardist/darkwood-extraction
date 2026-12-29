using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    using UI = global::UI;

    /// <summary>
    /// Top right, when the player comes into another area: whose it is, what they think of him and how dangerous it is. In the same place, before
    /// that, that a boss is dead or the vault open.
    /// </summary>
    internal sealed class TerritoryNotice
    {
        private const float FadeIn = 0.12f;
        private const float Stay = 4.5f;
        private const float FadeOut = 0.45f;
        private const float EventStay = 2f;
        private const float EventFadeOut = 0.35f;
        private const float Width = 420f;
        private const float Left = 116f;
        private const float Right = 386f;
        private const float RowPitch = 28f;
        private const float Top = 14f;
        /// <summary>Room for the game's own notice, which comes to the same corner.</summary>
        private const float NativeRoom = 82f;

        private readonly RectTransform _card;
        private readonly RectTransform _rows;
        private readonly CanvasGroup _fade;
        private int _seen;
        private EncounterDirector _of;
        private float _since = float.NegativeInfinity;
        private readonly RectTransform _event;
        private readonly Print _eventWhat;
        private readonly Print _eventState;
        private readonly CanvasGroup _eventFade;
        private readonly Queue<string> _events = new Queue<string>();
        private float _eventSince = float.NegativeInfinity;
        private int _deadBosses;
        private bool _vaultOpen;

        internal TerritoryNotice(Transform parent)
        {
            Image card = SovietUiStyle.CreatePanel("TerritoryNotice", parent, Color.white, false);
            card.sprite = DarkwoodAssetBridge.InfoPopupBand ?? SovietUiStyle.FadeLeftSprite;
            _card = SovietUiStyle.Anchor(card.rectTransform, Vector2.one, new Vector2(-30f, -Top), new Vector2(Width, 112f));
            _rows = SovietUiStyle.Stretch(SovietUiStyle.NewRect("Rows", card.transform), 0f, 0f, 0f, 0f);
            _fade = card.gameObject.AddComponent<CanvasGroup>();
            card.gameObject.SetActive(false);

            Image news = SovietUiStyle.CreatePanel("EventNotice", parent, Color.white, false);
            news.sprite = card.sprite;
            _event = SovietUiStyle.Anchor(news.rectTransform, Vector2.one, new Vector2(-30f, -Top), new Vector2(Width, 73f));
            _eventWhat = Paper.Type(_event, Left, 25f, string.Empty, 2f, Paper.Rust, Side.Left, true);
            _eventState = Paper.Type(_event, Right, 25f, string.Empty, 2f, Paper.Bone, Side.Right, true);
            _eventFade = news.gameObject.AddComponent<CanvasGroup>();
            news.gameObject.SetActive(false);
        }

        /// <summary>The game tells about new places in this corner too.</summary>
        private static bool IsCornerTaken
        {
            get
            {
                UI ui = Singleton<UI>.Instance;
                return ui != null && ui.JournalInfoPopup != null && ui.JournalInfoPopup.gameObject.activeInHierarchy;
            }
        }

        internal void Tick(bool visible)
        {
            EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
            if (encounters != _of || (encounters != null && encounters.Entered < _seen))
            {
                _of = encounters;
                _seen = 0;
                _since = float.NegativeInfinity;
                _events.Clear();
                _eventSince = float.NegativeInfinity;
            }

            float top = -Top - (IsCornerTaken ? NativeRoom : 0f);
            // The area waits its turn.
            if (TellEvent(encounters, visible, top))
            {
                _since += Time.deltaTime;
                visible = false;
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
            _card.anchoredPosition = new Vector2(-30f, top);
            _fade.alpha = age < FadeIn ? age / FadeIn : Mathf.Clamp01((FadeIn + Stay + FadeOut - age) / FadeOut);
        }

        /// <summary>True while one is on the screen.</summary>
        private bool TellEvent(EncounterDirector encounters, bool visible, float top)
        {
            int dead = encounters != null ? encounters.Bosses.Count(one => one.Dead) : 0;
            bool open = PluginServices.Vaults != null && PluginServices.Vaults.HudState != null && PluginServices.Vaults.HudState.State == VaultLifecycleState.Unlocked;
            for (int i = _deadBosses; i < dead; i++)
                _events.Enqueue("BOSS|DEAD");
            if (open && !_vaultOpen)
                _events.Enqueue("VAULT|OPEN");
            _deadBosses = dead;
            _vaultOpen = open;

            const float length = FadeIn + EventStay + EventFadeOut;
            if (visible && _events.Count > 0 && Time.time - _eventSince >= length)
            {
                string[] parts = _events.Dequeue().Split('|');
                _eventWhat.Text = parts[0];
                _eventState.Text = parts[1];
                _eventSince = Time.time;
            }

            float age = Time.time - _eventSince;
            bool shown = visible && age < length;
            if (_event.gameObject.activeSelf != shown)
                _event.gameObject.SetActive(shown);
            if (!shown)
                return false;
            _event.anchoredPosition = new Vector2(-30f, top);
            _eventFade.alpha = age < FadeIn ? age / FadeIn : Mathf.Clamp01((length - age) / EventFadeOut);
            return true;
        }

        private void Fill(AreaFacts here)
        {
            SovietUiStyle.Clear(_rows);
            const float most = Right - Left;
            string name = here.Area.DisplayName + (here.Area.IsBase ? " (HOME)" : string.Empty);
            float y = 15f;
            Print entering = Paper.Type(_rows, Left, y, "ENTERING", 2f, Paper.Ash, Side.Left, false);
            if (entering.Width + 14f + Print.WidthOf(name, 2f, true) > most)
                y += RowPitch;
            foreach (string line in Print.Wrap(name, 2f, true, most))
            {
                Paper.Type(_rows, Right, y, line, 2f, Paper.Bone, Side.Right, true);
                y += RowPitch;
            }

            bool isFaction = FactionStandingPolicy.IsKnownFaction(here.Area.Holder);
            Color holder = isFaction ? FactionCombatAdapter.GetFactionTint(here.Area.Holder) : here.IsHeld ? new Color32(190, 149, 209, 255) : (Color32)Paper.Ash;
            Paper.Type(_rows, Left, y, here.IsHeld ? WarPolicy.NameOf(here.Area.Holder) : "UNCLAIMED", 2f, holder, Side.Left, true);
            if (here.IsHeld)
                Paper.Type(_rows, Right, y, FactionStandingPolicy.FormatStanceLabel(here.Stance), 2f, Paper.Bone, Side.Right, false);
            y += RowPitch;
            string other = here.IsContested ? here.Area.Rival : here.Area.TakenFrom;
            if (!string.IsNullOrEmpty(other))
            {
                Paper.Type(_rows, Left, y, here.IsContested ? "CONTESTED" : "TAKEN FROM", 2f, Paper.Ash, Side.Left, false);
                Paper.Type(_rows, Right, y, WarPolicy.NameOf(other), 2f, Paper.Bone, Side.Right, false);
                y += RowPitch;
            }

            Paper.Divider(_rows, Left, y - 6f, most);
            y += 7f;
            Print danger = Paper.Type(_rows, Left, y, "DANGER", 2f, Paper.Ash, Side.Left, false);
            Tally level = Paper.Scratches(_rows, Left + danger.Width + 12f, y - 2f, TerritoryDanger.Highest, 13f, 20f, 6f, Paper.Rust, Paper.Unlit);
            level.Lit = here.Danger;
            Paper.Type(_rows, Right, y, TerritoryDanger.NameOf(here.Danger), 2f, Paper.Rust, Side.Right, true);
            _card.sizeDelta = new Vector2(Width, y + 34f);
        }
    }
}
