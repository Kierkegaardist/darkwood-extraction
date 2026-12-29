using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>On the field radio: a red lamp blinks while calls wait for an answer, and the prompt counts them.</summary>
    internal sealed class RadioCallSign : MonoBehaviour
    {
        internal const string Label = "FIELD RADIO";
        private const float PollSeconds = 1f;
        private const float BlinkSeconds = 1.2f;
        private const float Height = 40f;
        /// <summary>Where the main set of each desk level has its lamp, from the middle of the desk.</summary>
        private static readonly Vector2[] LampSpots = { new Vector2(5f, 22f), new Vector2(-29f, 12f), new Vector2(-21f, 9f) };
        private static readonly Color Lamp = new Color(1f, 0.16f, 0.08f, 0.95f);
        private static readonly Color Glow = new Color(1f, 0.2f, 0.08f, 0.4f);

        private GameObject _host;
        private Transform _place;
        private int _level;
        private Material _lamp;
        private Material _glow;
        private float _nextPoll;
        private int _open;

        internal static void Attach(GameObject radio)
        {
            if (radio != null && radio.GetComponent<RadioCallSign>() == null)
                radio.AddComponent<RadioCallSign>();
        }

        private void Update()
        {
            if (Time.unscaledTime >= _nextPoll)
            {
                _nextPoll = Time.unscaledTime + PollSeconds;
                Poll();
            }

            if (_open == 0 || _host == null || _place == null)
                return;
            Vector2 spot = LampSpots[Mathf.Clamp(_level, 0, LampSpots.Length - 1)];
            _host.transform.position = new Vector3(_place.position.x, transform.position.y + Height, _place.position.z)
                + Quaternion.Euler(0f, _place.eulerAngles.y, 0f) * new Vector3(spot.x, 0f, spot.y);
            float level = Mathf.Repeat(Time.unscaledTime, BlinkSeconds) < BlinkSeconds * 0.5f ? 1f : 0.12f;
            _lamp.color = new Color(Lamp.r, Lamp.g, Lamp.b, Lamp.a * level);
            _glow.color = new Color(Glow.r, Glow.g, Glow.b, Glow.a * level);
        }

        private void Poll()
        {
            _open = DiplomacyPolicy.OpenCalls(PluginServices.Coordinator?.CurrentProfile?.War).FindAll(call => !call.Accepted).Count;
            var prompt = GetComponent<ExtractionInteractable>();
            if (prompt != null)
                prompt.PromptText = Label + (_open == 0 ? string.Empty : "  \u2022  " + _open + (_open == 1 ? " CALL" : " CALLS"));
            // A new level comes with new pictures.
            FurnitureDisplay display = GetComponentInChildren<FurnitureDisplay>();
            _place = display != null ? display.transform : null;
            _level = HideoutVisualPolicy.LevelOf(PluginServices.Coordinator?.CurrentProfile, "field_radio");
            if (_open > 0 && _host == null)
                Build();
            if (_host != null && _host.activeSelf != _open > 0)
                _host.SetActive(_open > 0);
        }

        /// <summary>A light of Darkwood would not show by day.</summary>
        private void Build()
        {
            _host = new GameObject("DWX_CallLamp") { layer = gameObject.layer };
            // Not a part of the radio, whose scale would flatten it.
            _host.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            _glow = SecurityDevice.Disc(_host.transform, "Glow", Vector3.zero, 75f, 0f);
            _lamp = SecurityDevice.Disc(_host.transform, "Lamp", Vector3.zero, 6f, 0.7f);
        }

        private void OnDisable()
        {
            if (_host != null)
                _host.SetActive(false);
            _nextPoll = 0f;
        }

        private void OnDestroy()
        {
            Destroy(_host);
            Destroy(_lamp);
            Destroy(_glow);
        }
    }
}
