using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>Keeps what someone within earshot calls out inside the picture and clear of the compass, on the side it comes from.</summary>
    internal sealed class SpeechPlace : MonoBehaviour
    {
        private const float EarShot = 900f;
        // In pixels of a screen 1080 high. The left side has the hotbar, the top the clock and the compass.
        private const float Left = 80f;
        private const float Right = 24f;
        private const float Bottom = 60f;
        private const float Top = 146f;

        private global::CharacterMessage _message;
        private Transform _speaker;
        private Renderer _renderer;

        internal static void Attach(global::CharacterMessage message, Transform speaker)
        {
            if (message == null || speaker == null)
                return;
            // The game uses its messages again, so there may be one from before.
            SpeechPlace place = message.GetComponent<SpeechPlace>() ?? message.gameObject.AddComponent<SpeechPlace>();
            place._message = message;
            place._speaker = speaker;
            place._renderer = message.GetComponent<Renderer>();
            place.enabled = true;
        }

        /// <summary>After the message has moved to its speaker.</summary>
        private void LateUpdate()
        {
            if (_message == null || _speaker == null || _renderer == null || _message.parentTransform != _speaker)
            {
                enabled = false;
                return;
            }

            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player) || RaidWorldUtil.FlatDistance(player, _speaker.position) > EarShot)
                return;
            float unit = Screen.height / 1080f;
            Bounds text = _renderer.bounds;
            Vector3 shift = new Vector3(Shift(text.min.x, text.max.x, Left * unit, Screen.width - Right * unit), 0f,
                Shift(text.min.z, text.max.z, Bottom * unit, Screen.height - Top * unit));
            if (shift != Vector3.zero)
                transform.position += new Vector3(Mathf.Round(shift.x), 0f, Mathf.Round(shift.z));
        }

        private static float Shift(float min, float max, float from, float to)
        {
            return min < from ? from - min : max > to ? to - max : 0f;
        }
    }
}
