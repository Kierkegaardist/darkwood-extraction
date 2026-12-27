using System.Collections.Generic;
using System.Linq;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Splits an outline into triangles, for pictures that show only a piece of a sheet.</summary>
    public static class PolygonCut
    {
        /// <summary>Three corner indices per triangle, clockwise. Empty when the outline crosses itself.</summary>
        public static int[] Triangles(IReadOnlyList<float[]> outline)
        {
            var left = Enumerable.Range(0, outline?.Count ?? 0).ToList();
            var area = 0f;
            for (var i = 0; i < left.Count; i++)
            {
                var next = outline[(i + 1) % left.Count];
                area += outline[i][0] * next[1] - next[0] * outline[i][1];
            }
            if (area > 0f)
                left.Reverse();

            var triangles = new List<int>();
            while (left.Count > 2)
            {
                var ear = left.FindIndex(corner => IsEar(outline, left, left.IndexOf(corner)));
                if (ear < 0)
                    return new int[0];
                triangles.Add(left[(ear + left.Count - 1) % left.Count]);
                triangles.Add(left[ear]);
                triangles.Add(left[(ear + 1) % left.Count]);
                left.RemoveAt(ear);
            }
            return triangles.ToArray();
        }

        private static bool IsEar(IReadOnlyList<float[]> outline, List<int> left, int i)
        {
            int a = left[(i + left.Count - 1) % left.Count], b = left[i], c = left[(i + 1) % left.Count];
            return Side(outline[a], outline[b], outline[c]) < 0f
                && !left.Any(p => p != a && p != b && p != c
                    && Side(outline[a], outline[b], outline[p]) <= 0f
                    && Side(outline[b], outline[c], outline[p]) <= 0f
                    && Side(outline[c], outline[a], outline[p]) <= 0f);
        }

        /// <summary>Below zero when p lies to the right of the line from a to b.</summary>
        private static float Side(float[] a, float[] b, float[] p)
        {
            return (b[0] - a[0]) * (p[1] - a[1]) - (b[1] - a[1]) * (p[0] - a[0]);
        }
    }
}
