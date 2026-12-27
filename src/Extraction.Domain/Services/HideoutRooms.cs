using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Furniture that a room must have. Types and kinds are alternatives.</summary>
    public sealed class RoomNeed
    {
        public string Label { get; set; } = string.Empty;
        public List<string> Types { get; set; } = new List<string>();
        public List<string> Kinds { get; set; } = new List<string>();
        public int Count { get; set; } = 1;

        public bool Takes(FurnitureDefinition definition)
        {
            return definition != null && (Types.Contains(definition.TypeId, StringComparer.OrdinalIgnoreCase) || Kinds.Contains(definition.Kind, StringComparer.OrdinalIgnoreCase));
        }
    }

    /// <summary>What a room with walls all around is good for once its furniture is complete.</summary>
    public sealed class RoomKind
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        /// <summary>The first one makes the room recognizable while others are missing.</summary>
        public List<RoomNeed> Needs { get; set; } = new List<RoomNeed>();
        /// <summary>More health for the team, in percent.</summary>
        public int Health { get; set; }
        /// <summary>Raids by which wounds heal faster for whoever sleeps in this room.</summary>
        public int Rest { get; set; }
        /// <summary>Additional finds of a man who scavenges.</summary>
        public int Finds { get; set; }
        /// <summary>Additional experience of a man who trains.</summary>
        public int Training { get; set; }
        /// <summary>More health for whoever has eaten here, in percent.</summary>
        public int Meals { get; set; }
        /// <summary>By how much faster men get their health back without a bandage, in percent.</summary>
        public int Healing { get; set; }
        /// <summary>By how much less the shots of the team stray, in percent.</summary>
        public int Aim { get; set; }
        /// <summary>By how much less the devices raise what a siege burns, in percent.</summary>
        public int DeviceFuel { get; set; }
    }

    /// <summary>A room of the house as it stands.</summary>
    public sealed class HouseRoom
    {
        public List<int[]> Cells { get; set; } = new List<int[]>();
        /// <summary>What it is, or comes closest to. Null for any other room.</summary>
        public RoomKind Kind { get; set; }
        public List<KeyValuePair<string, int>> Missing { get; set; } = new List<KeyValuePair<string, int>>();
        /// <summary>The built furniture in it, by id.</summary>
        public List<string> Pieces { get; set; } = new List<string>();

        public bool Works
        {
            get { return Kind != null && Missing.Count == 0; }
        }
    }

    /// <summary>Pure rules for what the rooms of the house do.</summary>
    public static class HideoutRoomPolicy
    {
        /// <summary>
        /// The first kind whose furniture is complete, or else the one that is closest to it among those whose first need is met.
        /// </summary>
        public static RoomKind KindOf(FurnitureCatalogConfig config, List<FurnitureDefinition> pieces, out List<KeyValuePair<string, int>> missing)
        {
            RoomKind best = null;
            var share = -1f;
            missing = new List<KeyValuePair<string, int>>();
            foreach (var kind in config?.RoomKinds ?? new List<RoomKind>())
            {
                if (kind.Needs.Count == 0 || !pieces.Any(kind.Needs[0].Takes))
                    continue;
                var left = kind.Needs.Select(n => new KeyValuePair<string, int>(n.Label, n.Count - pieces.Count(n.Takes))).Where(n => n.Value > 0).ToList();
                var has = 1f - left.Sum(n => n.Value) / (float)kind.Needs.Sum(n => n.Count);
                if (has <= share)
                    continue;
                best = kind;
                share = has;
                missing = left;
            }
            return best;
        }

        /// <summary>Every room with walls all around. Doors and windows belong to the walls.</summary>
        public static List<HouseRoom> RoomsOf(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var rooms = new List<HouseRoom>();
            var built = profile?.Hideout?.BuiltFurniture;
            if (config == null || built == null)
                return rooms;
            var moves = profile.Hideout.MovedFurniture ?? new List<HideoutFurniturePlacementRecord>();
            var inside = new Dictionary<long, List<HideoutBuiltFurnitureRecord>>();
            var native = config.Native.ConvertAll(n => new HideoutBuiltFurnitureRecord { FurnitureId = n.Id, TypeId = n.TypeId, WorldX = n.X, WorldZ = n.Z });
            foreach (var record in built.Concat(native))
            {
                if (config.Find(record?.TypeId) == null)
                    continue;
                var spot = moves.Find(m => m != null && string.Equals(m.FurnitureId, record.FurnitureId, StringComparison.OrdinalIgnoreCase));
                var key = Key(HideoutPlanGrid.ToCell(spot?.WorldX ?? record.WorldX), HideoutPlanGrid.ToCell(spot?.WorldZ ?? record.WorldZ));
                if (!inside.TryGetValue(key, out var list))
                    inside[key] = list = new List<HideoutBuiltFurnitureRecord>();
                list.Add(record);
            }
            var grid = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile));
            var seen = new HashSet<long>();
            foreach (var key in inside.Keys)
            {
                if (seen.Contains(key))
                    continue;
                var cells = grid.RoomAt((int)(key >> 32), (int)key);
                seen.UnionWith(cells.Select(c => Key(c[0], c[1])));
                if (cells.Count == 0 || !cells.All(c => IsClosed(grid, c[0], c[1])))
                    continue;
                var pieces = cells.Where(c => inside.ContainsKey(Key(c[0], c[1]))).SelectMany(c => inside[Key(c[0], c[1])]).ToList();
                var room = new HouseRoom { Cells = cells, Pieces = pieces.Where(p => !native.Contains(p)).Select(p => p.FurnitureId).ToList() };
                room.Kind = KindOf(config, pieces.ConvertAll(p => config.Find(p.TypeId)), out var missing);
                room.Missing = missing;
                rooms.Add(room);
            }
            return rooms;
        }

        /// <summary>What the house gives to everyone. A second room of the same kind adds nothing.</summary>
        public static RoomKind BonusOf(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var kinds = RoomsOf(config, profile).Where(r => r.Works).Select(r => r.Kind).Distinct().ToList();
            return new RoomKind
            {
                Health = kinds.Sum(k => k.Health), Finds = kinds.Sum(k => k.Finds), Training = kinds.Sum(k => k.Training), Healing = kinds.Sum(k => k.Healing),
                Aim = Math.Min(90, kinds.Sum(k => k.Aim)), DeviceFuel = Math.Min(100, kinds.Sum(k => k.DeviceFuel))
            };
        }

        /// <summary>Raids by which the room of this piece speeds up the healing of whoever sleeps in it.</summary>
        public static int RestAt(FurnitureCatalogConfig config, CampaignProfile profile, string furnitureId)
        {
            return RoomsOf(config, profile).Find(r => r.Works && r.Pieces.Contains(furnitureId, StringComparer.OrdinalIgnoreCase))?.Kind.Rest ?? 0;
        }

        /// <summary>Factor on the health of the team, with the comfort of the house.</summary>
        public static float TeamHealth(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return HideoutBuildPolicy.ComfortNow(config, profile).Health + BonusOf(config, profile).Health / 100f;
        }

        /// <summary>What a man finds on top because of the house he comes from.</summary>
        public static int ExtraFinds(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return HideoutBuildPolicy.ComfortNow(config, profile).Finds + BonusOf(config, profile).Finds;
        }

        /// <summary>"+5% HP, AIM +10%"</summary>
        public static string Effects(RoomKind kind)
        {
            var parts = new List<string>();
            void Add(int value, string text)
            {
                if (value > 0)
                    parts.Add(string.Format(text, value));
            }
            Add(kind.Health, "+{0}% HP");
            Add(kind.Meals, "MEALS +{0}% HP");
            Add(kind.Rest, "BEDS HERE: HEAL +{0}");
            Add(kind.Healing, "HP REGEN +{0}%");
            Add(kind.Aim, "AIM +{0}%");
            Add(kind.Training, "TRAINING +{0} XP");
            Add(kind.Finds, "SCAVENGE +{0}");
            Add(kind.DeviceFuel, "DEVICE FUEL -{0}%");
            return string.Join(", ", parts.ToArray());
        }

        public static string MissingText(HouseRoom room)
        {
            return "NEEDS " + string.Join(", ", room.Missing.Select(m => m.Value + " " + m.Key).ToArray());
        }

        private static bool IsClosed(HideoutPlanGrid grid, int x, int z)
        {
            return (grid.HasFloor(x - 1, z) || grid.HasWall(true, x, z)) && (grid.HasFloor(x + 1, z) || grid.HasWall(true, x + 1, z))
                && (grid.HasFloor(x, z - 1) || grid.HasWall(false, z, x)) && (grid.HasFloor(x, z + 1) || grid.HasWall(false, z + 1, x));
        }

        private static long Key(int x, int z)
        {
            return ((long)x << 32) | (uint)z;
        }
    }
}
