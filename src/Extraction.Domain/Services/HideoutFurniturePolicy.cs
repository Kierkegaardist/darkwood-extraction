using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>A piece of furniture at the spot the native scene gives it.</summary>
    public sealed class FurnitureSpot
    {
        public string Name { get; set; } = string.Empty;
        public float X { get; set; }
        public float Z { get; set; }
        public float RotationY { get; set; }
    }

    /// <summary>Pure rules for furniture ids, labels, saved positions and saved containers.</summary>
    public static class HideoutFurniturePolicy
    {
        /// <summary>How far physics may have nudged a piece before it is identified.</summary>
        public const float MatchDistance = 40f;
        public const float MovedDistance = 4f;
        public const float MovedAngle = 3f;
        public const float ConflictDistance = 30f;

        private const string CloneSuffix = "(Clone)";

        // ---- ids -------------------------------------------------------------------------

        public static string CleanName(string objectName)
        {
            var name = (objectName ?? string.Empty).Trim();
            while (true)
            {
                if (name.EndsWith(CloneSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    name = name.Substring(0, name.Length - CloneSuffix.Length).Trim();
                    continue;
                }
                var open = name.LastIndexOf(" (", StringComparison.Ordinal);
                if (open > 0 && name.EndsWith(")", StringComparison.Ordinal)
                    && int.TryParse(name.Substring(open + 2, name.Length - open - 3), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    name = name.Substring(0, open).Trim();
                    continue;
                }
                return name.Length > 0 ? name : "furniture";
            }
        }

        public static string MakeId(string layoutId, FurnitureSpot spot)
        {
            return Prefix(layoutId, spot.Name) + Round(spot.X) + "," + Round(spot.Z);
        }

        /// <summary>
        /// One id per spot, in the order given. A known id is reused for the nearest piece of its name; the rest get new
        /// ids. The result does not depend on the order of the spots, except for pieces that are exactly alike.
        /// </summary>
        public static IReadOnlyList<string> AssignIds(string layoutId, IReadOnlyList<FurnitureSpot> spots, IEnumerable<string> knownIds)
        {
            var known = (knownIds ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.Ordinal).ToList();
            var order = Enumerable.Range(0, spots.Count)
                .OrderBy(i => CleanName(spots[i].Name), StringComparer.Ordinal).ThenBy(i => spots[i].X).ThenBy(i => spots[i].Z)
                .ThenBy(i => spots[i].RotationY).ThenBy(i => i).ToList();
            var result = new string[spots.Count];

            var pairs = new List<(float Distance, string Id, int Index)>();
            foreach (var i in order)
            {
                foreach (var id in known)
                {
                    if (!TryParsePosition(id, Prefix(layoutId, spots[i].Name), out var x, out var z))
                        continue;
                    var distance = Distance(spots[i].X, spots[i].Z, x, z);
                    if (distance <= MatchDistance)
                        pairs.Add((distance, id, i));
                }
            }
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in pairs.OrderBy(p => p.Distance).ThenBy(p => p.Id, StringComparer.Ordinal))
            {
                if (result[pair.Index] == null && used.Add(pair.Id))
                    result[pair.Index] = pair.Id;
            }

            // An unmatched known id still belongs to its own piece, which may only be missing today.
            used.UnionWith(known);
            foreach (var i in order.Where(i => result[i] == null))
            {
                var id = MakeId(layoutId, spots[i]);
                for (var n = 2; !used.Add(id); n++)
                    id = MakeId(layoutId, spots[i]) + "#" + n.ToString(CultureInfo.InvariantCulture);
                result[i] = id;
            }
            return result;
        }

        private static string Prefix(string layoutId, string name)
        {
            return CleanName(layoutId) + "/" + CleanName(name) + "@";
        }

        private static bool TryParsePosition(string id, string prefix, out float x, out float z)
        {
            x = z = 0f;
            if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;
            var parts = id.Substring(prefix.Length).Split('#')[0].Split(',');
            return parts.Length == 2
                && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out z);
        }

        private static string Round(float value)
        {
            // Through int, so that -0.4 does not read "-0".
            return ((int)Math.Round(value, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
        }

        // ---- labels ----------------------------------------------------------------------

        /// <summary>Upper case, with a number from the second piece of the same name on.</summary>
        public static IReadOnlyList<string> MakeLabels(IReadOnlyList<string> names)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            return names.Select(raw =>
            {
                var name = string.IsNullOrWhiteSpace(raw) ? "FURNITURE" : raw.Trim().ToUpperInvariant();
                counts.TryGetValue(name, out var count);
                counts[name] = ++count;
                return count == 1 ? name : name + " " + count.ToString(CultureInfo.InvariantCulture);
            }).ToList();
        }

        // ---- containers ------------------------------------------------------------------

        /// <summary>
        /// The complete furniture list for a home snapshot: live containers as captured, and saved ones without a live
        /// copy unchanged, because the store treats a missing container as an emptied one.
        /// </summary>
        public static List<HideoutContainerSnapshot> MergeContainers(
            IEnumerable<HideoutContainerSnapshot> saved, IEnumerable<HideoutContainerSnapshot> captured)
        {
            var live = (captured ?? Enumerable.Empty<HideoutContainerSnapshot>()).Where(c => c != null).ToList();
            var result = new List<HideoutContainerSnapshot>();
            foreach (var container in (saved ?? Enumerable.Empty<HideoutContainerSnapshot>()).Where(c => c != null))
            {
                var match = live.FirstOrDefault(c => SameId(c.ContainerId, container.ContainerId));
                if (match != null)
                    live.Remove(match);
                result.Add(match ?? container.Clone());
            }
            result.AddRange(live);
            return result;
        }

        // ---- positions -------------------------------------------------------------------

        /// <summary>The built piece where it stands now: dragged and pushed ones are not where they were built.</summary>
        public static HideoutBuiltFurnitureRecord Standing(CampaignProfile profile, HideoutBuiltFurnitureRecord record)
        {
            var at = record == null ? null : profile?.Hideout?.MovedFurniture?.Find(m => m != null && SameId(m.FurnitureId, record.FurnitureId))?.Stand();
            if (at == null)
                return record;
            var standing = record.Clone();
            standing.WorldX = at[0];
            standing.WorldZ = at[1];
            standing.RotationY = at[2];
            return standing;
        }

        public static bool HasMoved(float fromX, float fromZ, float fromRotationY, float toX, float toZ, float toRotationY)
        {
            return Distance(fromX, fromZ, toX, toZ) > MovedDistance || Math.Abs(AngleDelta(fromRotationY, toRotationY)) > MovedAngle;
        }

        /// <summary>The signed turn from one heading to another, in -180..180.</summary>
        public static float AngleDelta(float from, float to)
        {
            var delta = (to - from) % 360f;
            if (delta > 180f)
                delta -= 360f;
            else if (delta < -180f)
                delta += 360f;
            return delta;
        }

        public static bool IsValidPlacement(HideoutFurniturePlacementRecord record, float minX, float maxX, float minZ, float maxZ)
        {
            return record != null && !string.IsNullOrWhiteSpace(record.FurnitureId)
                && IsFinite(record.WorldX) && IsFinite(record.WorldZ) && IsFinite(record.RotationY)
                && record.WorldX >= minX && record.WorldX <= maxX && record.WorldZ >= minZ && record.WorldZ <= maxZ;
        }

        /// <summary>
        /// The saved positions that may be shown. A piece whose position is refused stays at its original spot, so a
        /// position that would then overlap it is refused as well.
        /// </summary>
        public static Dictionary<string, HideoutFurniturePlacementRecord> ResolvePlacements(
            IReadOnlyDictionary<string, FurnitureSpot> originals,
            IEnumerable<HideoutFurniturePlacementRecord> saved,
            Func<HideoutFurniturePlacementRecord, bool> isAllowed)
        {
            var shown = new Dictionary<string, HideoutFurniturePlacementRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in (saved ?? Enumerable.Empty<HideoutFurniturePlacementRecord>()).Where(r => r?.FurnitureId != null))
            {
                if (originals.Keys.Any(id => SameId(id, record.FurnitureId)) && !shown.ContainsKey(record.FurnitureId) && isAllowed(record))
                    shown[record.FurnitureId] = record;
            }

            var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in (saved ?? Enumerable.Empty<HideoutFurniturePlacementRecord>()).Where(r => r?.FurnitureId != null))
            {
                if (!shown.ContainsKey(record.FurnitureId))
                    refused.Add(record.FurnitureId);
            }
            var changed = refused.Count > 0;
            while (changed)
            {
                changed = false;
                foreach (var pair in originals.Where(o => refused.Contains(o.Key)))
                {
                    foreach (var blocked in shown.Values.Where(r => !SameId(r.FurnitureId, pair.Key)
                        && Distance(r.WorldX, r.WorldZ, pair.Value.X, pair.Value.Z) < ConflictDistance).ToList())
                    {
                        shown.Remove(blocked.FurnitureId);
                        refused.Add(blocked.FurnitureId);
                        changed = true;
                    }
                    if (changed)
                        break;
                }
            }
            return shown;
        }

        /// <summary>
        /// The positions to save. Pieces without a live copy keep their record; live ones have one only while they
        /// stand away from their original spot. A record that is still accurate is kept as it is.
        /// </summary>
        public static List<HideoutFurniturePlacementRecord> MergePlacements(
            IEnumerable<HideoutFurniturePlacementRecord> saved, IEnumerable<string> liveIds, IEnumerable<HideoutFurniturePlacementRecord> moved)
        {
            var live = new HashSet<string>(liveIds ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var current = (moved ?? Enumerable.Empty<HideoutFurniturePlacementRecord>()).Where(r => r != null).ToList();
            var result = new List<HideoutFurniturePlacementRecord>();
            foreach (var record in (saved ?? Enumerable.Empty<HideoutFurniturePlacementRecord>()).Where(r => r != null))
            {
                var match = current.FirstOrDefault(r => SameId(r.FurnitureId, record.FurnitureId));
                if (match != null)
                {
                    current.Remove(match);
                    result.Add(HasMoved(record.WorldX, record.WorldZ, record.RotationY, match.WorldX, match.WorldZ, match.RotationY) || record.Spot == null && match.Spot != null
                        ? match
                        : record.Clone());
                }
                else if (!live.Contains(record.FurnitureId ?? string.Empty))
                {
                    result.Add(record.Clone());
                }
            }
            result.AddRange(current);
            return result;
        }

        public static bool SamePlacements(IReadOnlyList<HideoutFurniturePlacementRecord> a, IReadOnlyList<HideoutFurniturePlacementRecord> b)
        {
            if ((a?.Count ?? 0) != (b?.Count ?? 0))
                return false;
            for (var i = 0; i < (a?.Count ?? 0); i++)
            {
                if (a[i] == null || b[i] == null || a[i].FurnitureId != b[i].FurnitureId || !a[i].WorldX.Equals(b[i].WorldX)
                    || !a[i].WorldZ.Equals(b[i].WorldZ) || !a[i].RotationY.Equals(b[i].RotationY)
                    || !a[i].Stand().SequenceEqual(b[i].Stand()))
                    return false;
            }
            return true;
        }

        private static bool SameId(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static float Distance(float ax, float az, float bx, float bz)
        {
            return (float)Math.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
        }
    }
}
