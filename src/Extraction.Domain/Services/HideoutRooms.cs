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
        /// <summary>Anything people can sit on. Every place counts.</summary>
        public bool Seats { get; set; }
        public int Count { get; set; } = 1;

        public bool Takes(FurnitureDefinition definition)
        {
            return definition != null && (Seats && definition.Seats.Count > 0 || Types.Contains(definition.TypeId, StringComparer.OrdinalIgnoreCase) || Kinds.Contains(definition.Kind, StringComparer.OrdinalIgnoreCase));
        }

        public int CountIn(List<FurnitureDefinition> pieces)
        {
            return pieces.Where(Takes).Sum(p => Seats ? p.Seats.Count : 1);
        }
    }

    /// <summary>What a room with walls all around is good for once its furniture is complete.</summary>
    public sealed class RoomKind
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        /// <summary>The first one makes the room recognizable while others are missing.</summary>
        public List<RoomNeed> Needs { get; set; } = new List<RoomNeed>();
        /// <summary>With more of these the room is something else.</summary>
        public List<RoomNeed> Limits { get; set; } = new List<RoomNeed>();
        /// <summary>With more beds than this it is crowded and does half as much. Null for any number.</summary>
        public int? MaxBeds { get; set; }
        /// <summary>More health for the team, in percent.</summary>
        public int Health { get; set; }
        /// <summary>Raids by which wounds heal faster for whoever sleeps in this room.</summary>
        public int Rest { get; set; }
        /// <summary>More health for whoever sleeps in this room, in percent.</summary>
        public int Sleep { get; set; }
        /// <summary>More stamina for the player, whose own bed stands in this room.</summary>
        public int Stamina { get; set; }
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

        /// <summary>What is left of it in a crowded room.</summary>
        public RoomKind Half()
        {
            return new RoomKind
            {
                Id = Id, DisplayName = DisplayName, Needs = Needs, Limits = Limits, MaxBeds = MaxBeds, Health = Health / 2, Rest = Rest / 2, Sleep = Sleep / 2, Stamina = Stamina / 2,
                Finds = Finds / 2, Training = Training / 2, Meals = Meals / 2, Healing = Healing / 2, Aim = Aim / 2, DeviceFuel = DeviceFuel / 2
            };
        }
    }

    /// <summary>A room of the house as it stands.</summary>
    public sealed class HouseRoom
    {
        public List<int[]> Cells { get; set; } = new List<int[]>();
        /// <summary>What it is, or comes closest to. Null for any other room.</summary>
        public RoomKind Kind { get; set; }
        /// <summary>More beds than the room is made for: it does half as much.</summary>
        public bool Crowded { get; set; }
        /// <summary>How many people can sit here.</summary>
        public int Places { get; set; }
        public List<KeyValuePair<string, int>> Missing { get; set; } = new List<KeyValuePair<string, int>>();
        /// <summary>The built furniture in it, by id.</summary>
        public List<string> Pieces { get; set; } = new List<string>();

        public bool Works
        {
            get { return Kind != null && Missing.Count == 0; }
        }

        /// <summary>What the room does once it works.</summary>
        public RoomKind Gives
        {
            get { return Crowded ? Kind?.Half() : Kind; }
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
                if (kind.Needs.Count == 0 || !pieces.Any(kind.Needs[0].Takes) || kind.Limits.Any(l => l.CountIn(pieces) > l.Count))
                    continue;
                var left = kind.Needs.Select(n => new KeyValuePair<string, int>(n.Label, n.Count - n.CountIn(pieces))).Where(n => n.Value > 0).ToList();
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
                var spot = moves.Find(m => m != null && string.Equals(m.FurnitureId, record.FurnitureId, StringComparison.OrdinalIgnoreCase))?.Stand();
                var key = Key(HideoutPlanGrid.ToCell(spot?[0] ?? record.WorldX), HideoutPlanGrid.ToCell(spot?[1] ?? record.WorldZ));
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
                var definitions = pieces.ConvertAll(p => config.Find(p.TypeId));
                room.Kind = KindOf(config, definitions, out var missing);
                room.Missing = missing;
                room.Crowded = IsCrowded(room.Kind, definitions);
                room.Places = definitions.Sum(d => d.Seats.Count);
                rooms.Add(room);
            }
            return rooms;
        }

        public static bool IsCrowded(RoomKind kind, List<FurnitureDefinition> pieces)
        {
            return kind?.MaxBeds != null && pieces.Count(HideoutBuildPolicy.IsBed) > kind.MaxBeds;
        }

        /// <summary>What the house gives to everyone. A second room of the same kind adds nothing.</summary>
        public static RoomKind BonusOf(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var kinds = RoomsOf(config, profile).Where(r => r.Works).OrderBy(r => r.Crowded).Select(r => r.Gives).GroupBy(k => k.Id).Select(g => g.First()).ToList();
            return new RoomKind
            {
                Health = kinds.Sum(k => k.Health), Finds = kinds.Sum(k => k.Finds), Training = kinds.Sum(k => k.Training), Healing = kinds.Sum(k => k.Healing),
                Aim = Math.Min(90, kinds.Sum(k => k.Aim) + HideoutBuildPolicy.RackAim(config, profile)), DeviceFuel = Math.Min(100, kinds.Sum(k => k.DeviceFuel))
            };
        }

        /// <summary>What a meal is cooked on.</summary>
        public static bool IsStove(FurnitureCatalogConfig config, FurnitureDefinition definition)
        {
            return definition != null && config.RoomKinds.Exists(k => k.Meals > 0 && k.Needs.Count > 0 && k.Needs[0].Takes(definition));
        }

        private static RoomKind RoomAt(FurnitureCatalogConfig config, CampaignProfile profile, string furnitureId)
        {
            return RoomsOf(config, profile).Find(r => r.Works && r.Pieces.Contains(furnitureId, StringComparer.OrdinalIgnoreCase))?.Gives;
        }

        /// <summary>More health for whoever sleeps in this bed, in percent.</summary>
        public static int SleepAt(FurnitureCatalogConfig config, CampaignProfile profile, string furnitureId)
        {
            return RoomAt(config, profile, furnitureId)?.Sleep ?? 0;
        }

        /// <summary>Stamina from the room of the player's own bed.</summary>
        public static int StaminaOf(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var bed = HideoutBuildPolicy.PlayerBed(config, profile);
            return bed == null ? 0 : RoomAt(config, profile, bed.FurnitureId)?.Stamina ?? 0;
        }

        /// <summary>Raids by which the room of this piece speeds up the healing of whoever sleeps in it.</summary>
        public static int RestAt(FurnitureCatalogConfig config, CampaignProfile profile, string furnitureId)
        {
            return RoomAt(config, profile, furnitureId)?.Rest ?? 0;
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
            Add(kind.Sleep, "SLEEPER +{0}% HP");
            Add(kind.Rest, "SLEEPER HEAL +{0}");
            Add(kind.Stamina, "YOUR BED +{0} STAMINA");
            Add(kind.Healing, "HP REGEN +{0}%");
            Add(kind.Aim, "AIM +{0}%");
            Add(kind.Training, "TRAINING +{0} XP");
            Add(kind.Finds, "SCAVENGE +{0}");
            Add(kind.DeviceFuel, "DEVICE FUEL -{0}%");
            return string.Join(", ", parts.ToArray());
        }

        /// <summary>Only the bonuses that actually apply to the beds standing in this room.</summary>
        public static string Effects(FurnitureCatalogConfig config, CampaignProfile profile, HouseRoom room)
        {
            var gives = room?.Gives;
            if (gives == null)
                return string.Empty;
            if (gives.Sleep == 0 && gives.Rest == 0 && gives.Stamina == 0)
                return Effects(gives);
            var playerBed = HideoutBuildPolicy.PlayerBed(config, profile);
            var hasPlayerBed = playerBed != null && room.Pieces.Contains(playerBed.FurnitureId, StringComparer.OrdinalIgnoreCase);
            var hasTeamBed = HideoutBuildPolicy.TeamBeds(config, profile).Any(b => room.Pieces.Contains(b.FurnitureId, StringComparer.OrdinalIgnoreCase));
            var shown = new RoomKind
            {
                Id = gives.Id,
                DisplayName = gives.DisplayName,
                Health = gives.Health,
                Meals = gives.Meals,
                Sleep = hasTeamBed ? gives.Sleep : 0,
                Rest = hasTeamBed ? gives.Rest : 0,
                Stamina = hasPlayerBed ? gives.Stamina : 0,
                Healing = gives.Healing,
                Aim = gives.Aim,
                Training = gives.Training,
                Finds = gives.Finds,
                DeviceFuel = gives.DeviceFuel
            };
            return Effects(shown);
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
