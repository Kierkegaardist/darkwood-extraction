using System.Runtime.CompilerServices;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    using InputScript = global::InputScript;

    /// <summary>LB and a direction of the D-pad: what the keyboard has keys for. LB+UP is the secure case.</summary>
    internal static class PadChords
    {
        internal const string OrdersLabel = "LB+DOWN";
        internal const string HoldLabel = "LB+RIGHT";
        internal const string PickLabel = "LB+LEFT";

        private static Vector2 _before;

        internal static bool Down { get; private set; }
        internal static bool Left { get; private set; }
        internal static bool Right { get; private set; }

        /// <summary>The D-pad while LB is held.</summary>
        internal static Vector2 Chord
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                Rewired.Player pad = UiInput.ControllerMode && InputScript.Instance != null ? InputScript.Instance.rewiredPlayer : null;
                return pad == null || !pad.GetButton("LB") ? Vector2.zero
                    : new Vector2(Mathf.Round(pad.GetAxisRaw("Dpad Horizontal")), Mathf.Round(pad.GetAxisRaw("Dpad Vertical")));
            }
        }

        internal static Vector2 Stick
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            get
            {
                Rewired.Player pad = UiInput.ControllerMode && InputScript.Instance != null ? InputScript.Instance.rewiredPlayer : null;
                return pad == null ? Vector2.zero : new Vector2(pad.GetAxisRaw("Cursor Horizontal"), pad.GetAxisRaw("Cursor Vertical"));
            }
        }

        /// <summary>Once per frame, before anyone asks.</summary>
        internal static void Tick()
        {
            Vector2 chord = Chord;
            Down = chord.y < -0.5f && _before.y >= -0.5f;
            Left = chord.x < -0.5f && _before.x >= -0.5f;
            Right = chord.x > 0.5f && _before.x <= 0.5f;
            _before = chord;
        }
    }
}
