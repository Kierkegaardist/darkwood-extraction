using System;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// Finds the clothes in a sprite sheet of Darkwood's villagers by color alone, so a faction's color
    /// can go on the cloth while skin, hair, metal and wood keep their own.
    /// </summary>
    public static class ClothTint
    {
        /// <summary>The coats are dark brown. Seen from above at dusk their color has to stand out.</summary>
        private const float CoatGain = 1.2f;
        /// <summary>The pale shirt would glow next to the dark coats.</summary>
        private const float ShirtGain = 0.72f;

        /// <summary>
        /// How much of each pixel is cloth, 0 to 255. Coats are strongly colored, unlike the grey caps and guns,
        /// and darker than hands. A man with bare arms wears a pale shirt; everything pink or brown on him is not cloth.
        /// </summary>
        /// <param name="rgba">Four bytes per pixel, row by row.</param>
        public static byte[] FindCloth(byte[] rgba, int width, int height, bool bareArms)
        {
            if (rgba == null || width <= 0 || height <= 0 || rgba.Length != width * height * 4)
                throw new ArgumentException("The pixels do not fit the size.", nameof(rgba));

            var cloth = new byte[width * height];
            float[] pink = bareArms ? new float[width * height] : null;
            for (int i = 0; i < cloth.Length; i++)
            {
                if (rgba[i * 4 + 3] == 0)
                    continue;
                float hue, saturation, value;
                Measure(rgba, i * 4, out hue, out saturation, out value);
                if (bareArms)
                {
                    pink[i] = hue < 0f ? 0f : Ramp(value, 0.22f, 0.34f) * (1f - Ramp(hue, 0.076f, 0.092f)) * Ramp(saturation, 0.10f, 0.16f);
                    cloth[i] = ToByte(1f - Ramp(saturation, 0.20f, 0.30f));
                }
                else
                {
                    cloth[i] = ToByte((1f - Ramp(value, 0.46f, 0.58f)) * Ramp(saturation, 0.12f, 0.24f));
                }
            }

            if (bareArms)
                LeaveOutSkin(cloth, pink, width, height);
            return cloth;
        }

        /// <summary>A copy of the pixels with the cloth dyed: it keeps its light and shade, and its own color goes. Alpha stays.</summary>
        public static byte[] Paint(byte[] rgba, byte[] cloth, float red, float green, float blue, bool bareArms)
        {
            if (rgba == null || cloth == null || rgba.Length != cloth.Length * 4)
                throw new ArgumentException("The cloth does not fit the pixels.", nameof(cloth));
            float gain = bareArms ? ShirtGain : CoatGain;
            var dye = new[] { red * gain, green * gain, blue * gain };
            var painted = (byte[])rgba.Clone();
            for (int i = 0; i < cloth.Length; i++)
            {
                if (cloth[i] == 0)
                    continue;
                float weight = cloth[i] / 255f;
                float light = Math.Max(rgba[i * 4], Math.Max(rgba[i * 4 + 1], rgba[i * 4 + 2]));
                for (int c = 0; c < 3; c++)
                    painted[i * 4 + c] = (byte)Math.Min(255f, rgba[i * 4 + c] * (1f - weight) + light * dye[c] * weight + 0.5f);
            }

            return painted;
        }

        /// <summary>Shaded skin and shirt folds share colors, so the neighbours of a pixel have a say too.</summary>
        private static void LeaveOutSkin(byte[] cloth, float[] pink, int width, int height)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    if (cloth[i] == 0)
                        continue;
                    float around = 0f;
                    for (int ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
                    {
                        for (int nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                            around += pink[ny * width + nx];
                    }

                    float skin = Ramp(around / 9f * 0.5f + pink[i] * 0.5f, 0.3f, 0.6f);
                    cloth[i] = ToByte(cloth[i] / 255f * (1f - skin));
                }
            }
        }

        /// <summary>Hue runs from 0 (red) to 1/6 (yellow); -1 where red does not lead.</summary>
        private static void Measure(byte[] rgba, int at, out float hue, out float saturation, out float value)
        {
            float r = rgba[at] / 255f, g = rgba[at + 1] / 255f, b = rgba[at + 2] / 255f;
            value = Math.Max(r, Math.Max(g, b));
            float range = value - Math.Min(r, Math.Min(g, b));
            saturation = value > 0f ? range / value : 0f;
            hue = range > 0f && r >= g && r >= b ? Math.Max(0f, (g - b) / range / 6f) : -1f;
        }

        private static float Ramp(float value, float from, float to)
        {
            return Math.Max(0f, Math.Min(1f, (value - from) / (to - from)));
        }

        private static byte ToByte(float weight)
        {
            return (byte)(weight * 255f + 0.5f);
        }
    }
}
