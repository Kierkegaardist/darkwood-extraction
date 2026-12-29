using System;
using System.Collections.Generic;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// Where a blow sweeps through in one step of its animation, read off the picture: per bearing around the attacker
    /// the nearest and the farthest pixel. Bearings run clockwise from straight ahead, three degrees wide.
    /// </summary>
    public static class BlowShape
    {
        public const int BearingWidth = 3;
        /// <summary>Pixels. Finer than anyone is wide.</summary>
        private const float Step = 2f;

        /// <summary>
        /// Whether the sweep touches a body: all points within a radius of a line. The line's ends are in the pixels of the
        /// attacker's picture, x to his right and y ahead of him.
        /// </summary>
        public static bool Touches(IList<int[]> sweep, float ax, float ay, float bx, float by, float radius)
        {
            if (sweep == null)
                return false;
            foreach (int[] slice in sweep)
            {
                double bearing = (slice[0] + BearingWidth * 0.5) * Math.PI / 180.0;
                float sin = (float)Math.Sin(bearing), cos = (float)Math.Cos(bearing);
                for (float r = slice[1]; ; r += Step)
                {
                    r = Math.Min(r, slice[2]);
                    if (Distance(sin * r, cos * r, ax, ay, bx, by) <= radius)
                        return true;
                    if (r >= slice[2])
                        break;
                }
            }

            return false;
        }

        /// <summary>How far ahead the blow reaches, in pixels. Bearings beyond the tolerance do not count.</summary>
        public static int ReachAhead(IEnumerable<IList<int[]>> steps, int tolerance)
        {
            int reach = 0;
            foreach (IList<int[]> sweep in steps)
            {
                foreach (int[] slice in sweep)
                {
                    if (slice[0] <= tolerance || slice[0] >= 360 - tolerance)
                        reach = Math.Max(reach, slice[2]);
                }
            }

            return reach;
        }

        private static float Distance(float x, float y, float ax, float ay, float bx, float by)
        {
            float dx = bx - ax, dy = by - ay, length = dx * dx + dy * dy;
            float t = length > 0f ? Math.Max(0f, Math.Min(1f, ((x - ax) * dx + (y - ay) * dy) / length)) : 0f;
            float ex = ax + dx * t - x, ey = ay + dy * t - y;
            return (float)Math.Sqrt(ex * ex + ey * ey);
        }
    }
}
