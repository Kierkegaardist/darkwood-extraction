using System;
using System.Linq;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Who somebody is and what can be asked of him.</summary>
    internal sealed class TalkPanel
    {
        private const float Width = 520f;
        private const float MostRows = 5f;
        private const float Gap = 4f;
        private const float RowHeight = 50f;
        private const float Top = 138f;

        private readonly RectTransform _card;
        private readonly GameObject _root;
        private readonly UButton _close;
        private readonly Text _name;
        private readonly Text _side;
        private readonly Text _state;
        private readonly RectTransform _options;
        private readonly Action _onClose;
        private global::Character _who;
        private bool _stoodStill;

        internal TalkPanel(Transform parent, Action onClose)
        {
            _onClose = onClose;
            var card = SovietUiStyle.CreateDocumentCard("Talk", parent, new Vector2(Width, HeightFor(1)), "TALK", string.Empty);
            _card = card;
            _root = card.gameObject;
            _close = HideoutPower.CreateCloseButton(card, onClose);
            _name = SovietUiStyle.CreateHeading("Name", card, string.Empty, 22, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_name.rectTransform, 24f, 56f, Width - 48f, 30f);
            _side = Line(card, 88f, SovietUiStyle.Ash);
            _state = Line(card, 108f, SovietUiStyle.Ash);
            _options = SovietUiStyle.CreateScrollArea("Options", card, 24f, Top, Width - 48f, RowsHeight(1), Gap);
            _root.SetActive(false);
        }

        private static float RowsHeight(int rows)
        {
            float shown = Mathf.Clamp(rows, 1, MostRows);
            return shown * RowHeight + (shown - 1f) * Gap + 10f;
        }

        private static float HeightFor(int rows)
        {
            return Top + RowsHeight(rows) + 24f;
        }

        private static Text Line(Transform card, float y, Color color)
        {
            Text text = SovietUiStyle.CreateText("Line", card, string.Empty, 13, color, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.TopLeft(text.rectTransform, 24f, y, Width - 48f, 20f);
            return text;
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get
            {
                UButton first = _options.GetComponentsInChildren<UButton>().FirstOrDefault(b => b.interactable);
                return (first ?? _close).gameObject;
            }
        }

        private static EncounterDirector Director
        {
            get { return PluginServices.Encounters as EncounterDirector; }
        }

        internal void Show(global::Character who)
        {
            _who = who;
            _stoodStill = who.dontMoveTemporary;
            who.dontMoveTemporary = true;
            _root.SetActive(true);
            Refresh();
        }

        internal void Hide()
        {
            if (_who != null)
                _who.dontMoveTemporary = _stoodStill;
            _who = null;
            _root.SetActive(false);
        }

        /// <summary>He is gone, busy or angry.</summary>
        internal void Tick()
        {
            if (!IsVisible)
                return;
            Vector3 player;
            if (_who == null || Director == null || !Director.CanTalk(_who) || !RaidWorldUtil.TryGetPlayerPosition(out player)
                || RaidWorldUtil.FlatDistance(player, _who.transform.position) > EncounterDirector.TalkReach)
                _onClose();
        }

        private void Refresh()
        {
            RaidEncounterIdentity identity = _who.GetComponent<RaidEncounterIdentity>();
            _name.text = identity.Person.Name;
            _name.color = FactionCombatAdapter.GetFactionAccentColor(identity.FactionId);
            _side.text = Director.SideOf(_who);
            _state.text = EncounterDirector.StateOf(_who);
            SovietUiStyle.Clear(_options);
            var options = Director.TalkOptions(_who).ToList();
            _card.sizeDelta = new Vector2(Width, HeightFor(options.Count));
            var area = (RectTransform)_options.parent.parent;
            area.sizeDelta = new Vector2(area.sizeDelta.x, RowsHeight(options.Count));
            foreach (TalkOption option in options)
            {
                TalkOption one = option;
                RectTransform row = SovietUiStyle.CreateRow(_options, RowHeight, SovietUiStyle.RowTint);
                UButton button = SovietUiStyle.CreateButton("Option", row, one.Label + (one.Note.Length > 0 ? "   " + one.Note : string.Empty), 14, SovietUiStyle.SurfaceHover, SovietUiStyle.Bone, () => Choose(one));
                SovietUiStyle.TopLeft((RectTransform)button.transform, 4f, 4f, Width - 72f, RowHeight - 8f);
                button.interactable = one.Enabled;
            }
        }

        private void Choose(TalkOption option)
        {
            if (_who == null || !Director.CanTalk(_who))
                return;
            option.Run();
            _onClose();
        }
    }
}
