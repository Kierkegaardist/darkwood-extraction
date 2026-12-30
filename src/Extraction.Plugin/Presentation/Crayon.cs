using System;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Colored pencil on paper, drawn into a texture. Each faction has its own color and direction, mutants scribble in loops.</summary>
    internal static class Crayon
    {
        internal const string Mutants = "mutants";

        internal static Color32 ColorOf(string side)
        {
            switch ((side ?? string.Empty).ToLowerInvariant())
            {
                case "trader": return new Color32(164, 99, 15, 255);
                case "piotrek": return new Color32(34, 75, 143, 255);
                case "wolfman": return new Color32(151, 36, 24, 255);
                case "the_three": return new Color32(41, 104, 36, 255);
                default: return new Color32(72, 43, 82, 255);
            }
        }

        private static float AngleOf(string side)
        {
            switch ((side ?? string.Empty).ToLowerInvariant())
            {
                case "trader": return -37f;
                case "piotrek": return 78f;
                case "wolfman": return 35f;
                default: return -6f;
            }
        }

        /// <summary>
        /// Lays one color over the picture where the mask lets it. The firmer the hold, the closer the lines.
        /// Rows run from the top, as on paper.
        /// </summary>
        internal static void Lay(Color[] picture, int width, int height, string side, int hold, float[] mask, float gain, int seed)
        {
            System.Random rng = new System.Random(seed);
            byte[] strokes = string.Equals(side, Mutants, StringComparison.OrdinalIgnoreCase)
                ? Loops(width, height, rng) : Tracks(width, height, AngleOf(side), Mathf.Clamp(hold, 0, 100), rng);
            Color color = ColorOf(side);
            float wash = 27f + 0.24f * hold;
            for (int i = 0; i < picture.Length; i++)
            {
                float grain = 0.29f + 0.81f * (float)rng.NextDouble();
                if (mask[i] <= 0f)
                    continue;
                float alpha = Mathf.Clamp((Mathf.Min(255f, strokes[i] * grain) + wash) * mask[i] * gain, 0f, 238f) / 255f;
                Color under = picture[i];
                float sum = alpha + under.a * (1f - alpha);
                if (sum <= 0f)
                    continue;
                float share = alpha / sum;
                picture[i] = new Color(
                    Mathf.Lerp(under.r, color.r, share), Mathf.Lerp(under.g, color.g, share), Mathf.Lerp(under.b, color.b, share), sum);
            }
        }

        /// <summary>A short scribble of the color for the list of factions and the key.</summary>
        internal static Texture2D Swatch(string side, int width, int height)
        {
            float[] mask = new float[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float dx = x - width / 2f, dy = y - height / 2f;
                    if (Mathf.Abs(dx + dy * 0.33f) < width * 0.39f + 3f * Mathf.Sin(y * 2f) && Mathf.Abs(dy) < height * 0.39f + 3f * Mathf.Sin(x * 0.8f))
                        mask[y * width + x] = 1f;
                }
            }

            Color[] picture = new Color[width * height];
            Lay(picture, width, height, side, 92, mask, 1.6f, 7 + (side ?? string.Empty).Length);
            return ToTexture(RowsOf(picture, width, height), width, height);
        }

        /// <summary>The picture as a texture wants it, from the bottom up.</summary>
        internal static Color32[] RowsOf(Color[] picture, int width, int height)
        {
            Color32[] rows = new Color32[picture.Length];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                    rows[(height - 1 - y) * width + x] = picture[y * width + x];
            }

            return rows;
        }

        internal static Texture2D ToTexture(Color32[] rows, int width, int height)
        {
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            texture.SetPixels32(rows);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.Apply(false, true);
            return texture;
        }

        /// <summary>Soft uneven values around zero, each cell so many pixels wide.</summary>
        internal static float[] Noise(int width, int height, float cell, System.Random rng)
        {
            int columns = Mathf.CeilToInt(width / cell) + 2, rows = Mathf.CeilToInt(height / cell) + 2;
            float[] knots = new float[columns * rows];
            for (int i = 0; i < knots.Length; i++)
                knots[i] = (float)(rng.NextDouble() + rng.NextDouble() + rng.NextDouble() + rng.NextDouble() - 2.0) * 1.73f;
            float[] all = new float[width * height];
            for (int y = 0; y < height; y++)
            {
                float v = y / cell;
                int row = (int)v;
                float down = Mathf.SmoothStep(0f, 1f, v - row);
                for (int x = 0; x < width; x++)
                {
                    float u = x / cell;
                    int column = (int)u;
                    float along = Mathf.SmoothStep(0f, 1f, u - column);
                    int at = row * columns + column;
                    all[y * width + x] = Mathf.Lerp(Mathf.Lerp(knots[at], knots[at + 1], along), Mathf.Lerp(knots[at + columns], knots[at + columns + 1], along), down);
                }
            }

            return all;
        }

        private static byte[] Tracks(int width, int height, float angle, int hold, System.Random rng)
        {
            byte[] strokes = new byte[width * height];
            float cos = Mathf.Cos(angle * Mathf.Deg2Rad), sin = Mathf.Sin(angle * Mathf.Deg2Rad);
            float gap = 18f - 0.105f * hold;
            int reach = width + height;
            for (float across = -reach; across < reach; across += gap)
            {
                for (int along = -reach; along < reach; along += 107)
                {
                    float start = along + Range(rng, -20f, 20f), side = across + Range(rng, -3f, 3f), drift = Range(rng, -0.05f, 0.05f);
                    float x = width / 2f + start * cos - side * sin, y = height / 2f + start * sin + side * cos;
                    if (x < -170f || x > width + 170f || y < -170f || y > height + 170f)
                        continue;
                    for (int pass = 0; pass < 3; pass++)
                    {
                        float offset = Range(rng, -2.5f, 2.5f);
                        byte value = (byte)rng.Next(88, 204);
                        int thick = rng.Next(1, 4), first = rng.Next(4), last = rng.Next(9, 19);
                        float fromX = 0f, fromY = 0f;
                        for (int i = first; i <= last; i++)
                        {
                            float far = i * 9f, off = offset + drift * far + Range(rng, -1.2f, 1.2f);
                            float toX = x + cos * far - sin * off, toY = y + sin * far + cos * off;
                            if (i > first)
                                Line(strokes, width, height, fromX, fromY, toX, toY, value, thick);
                            fromX = toX;
                            fromY = toY;
                        }
                    }
                }
            }

            return strokes;
        }

        private static byte[] Loops(int width, int height, System.Random rng)
        {
            byte[] strokes = new byte[width * height];
            int count = width * height / 650;
            for (int one = 0; one < count; one++)
            {
                float x = Range(rng, 0f, width), y = Range(rng, 0f, height), slope = Range(rng, -1f, 1f);
                byte value = (byte)rng.Next(90, 211);
                float fromX = 0f, fromY = 0f;
                for (int i = 0; i < 50; i++)
                {
                    float toX = x + Mathf.Cos(i * 0.35f) * Range(rng, 10f, 16f) + i * 0.7f;
                    float toY = y + Mathf.Sin(i * 0.35f) * Range(rng, 16f, 22f) + i * slope;
                    if (i > 0)
                        Line(strokes, width, height, fromX, fromY, toX, toY, value, 2);
                    fromX = toX;
                    fromY = toY;
                }
            }

            return strokes;
        }

        private static void Line(byte[] into, int width, int height, float fromX, float fromY, float toX, float toY, byte value, int thick)
        {
            float dx = toX - fromX, dy = toY - fromY;
            int steps = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy))));
            bool steep = Mathf.Abs(dy) > Mathf.Abs(dx);
            for (int i = 0; i <= steps; i++)
            {
                int x = Mathf.RoundToInt(fromX + dx * i / steps), y = Mathf.RoundToInt(fromY + dy * i / steps);
                for (int wide = 0; wide < thick; wide++)
                {
                    int px = steep ? x + wide - thick / 2 : x, py = steep ? y : y + wide - thick / 2;
                    if (px >= 0 && py >= 0 && px < width && py < height)
                        into[py * width + px] = value;
                }
            }
        }

        internal static float Range(System.Random rng, float from, float to)
        {
            return from + (to - from) * (float)rng.NextDouble();
        }
    }
}
