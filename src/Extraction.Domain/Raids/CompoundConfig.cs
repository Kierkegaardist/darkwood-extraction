using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;

namespace DarkwoodExtraction.Domain.Raids
{
    /// <summary>
    /// The compound of a faction as it stands on the map of its base. Rooms are measured in the cells of
    /// <see cref="HideoutPlanGrid"/>, everything else in world units from the middle of the compound.
    /// </summary>
    public sealed class CompoundConfig
    {
        /// <summary>In cells.</summary>
        public int HalfWidth { get; set; }
        public int HalfDepth { get; set; }
        /// <summary>Rooms with the same name that touch are one room.</summary>
        public List<CompoundRoom> Rooms { get; set; } = new List<CompoundRoom>();
        public List<HideoutPlanOpening> Openings { get; set; } = new List<HideoutPlanOpening>();
        public List<CompoundPiece> Pieces { get; set; } = new List<CompoundPiece>();
        public List<CompoundProp> Props { get; set; } = new List<CompoundProp>();
        public List<CompoundPost> Posts { get; set; } = new List<CompoundPost>();
        public List<CompoundLight> Lights { get; set; } = new List<CompoundLight>();
        public List<CompoundFire> Fires { get; set; } = new List<CompoundFire>();

        public HideoutPlanGrid ToGrid()
        {
            var grid = new HideoutPlanGrid(new HideoutPlan());
            var owner = new Dictionary<long, string>();
            foreach (var room in Rooms)
            {
                for (var x = room.X0; x <= room.X1; x++)
                {
                    for (var z = room.Z0; z <= room.Z1; z++)
                    {
                        grid.SetFloor(x, z, room.Style);
                        owner[Key(x, z)] = room.Name;
                    }
                }
            }
            foreach (var cell in grid.Cells().ToList())
            {
                int x = cell[0], z = cell[1];
                var name = owner[Key(x, z)];
                if (NameAt(x - 1, z) != name)
                    grid.AddWall(true, x, z, 1);
                if (NameAt(x + 1, z) != name)
                    grid.AddWall(true, x + 1, z, 1);
                if (NameAt(x, z - 1) != name)
                    grid.AddWall(false, z, x, 1);
                if (NameAt(x, z + 1) != name)
                    grid.AddWall(false, z + 1, x, 1);
            }
            grid.Openings.AddRange(Openings.Select(o => o.Clone()));
            return grid;

            string NameAt(int x, int z)
            {
                return owner.TryGetValue(Key(x, z), out var there) ? there : null;
            }
        }

        /// <summary>The first door into the room where the armory stands, as an index of <see cref="Openings"/>, or -1.</summary>
        public int ArmoryDoor()
        {
            var post = Posts.Find(p => p.Kind == CompoundPost.Armory);
            var name = post == null ? null : RoomAt(CellOf(post.X), CellOf(post.Z));
            return name == null ? -1 : Openings.FindIndex(o => o.Kind != HideoutPlanOpening.KindWindow
                && (o.Vertical ? RoomAt(o.Line - 1, o.Start + 1) == name || RoomAt(o.Line, o.Start + 1) == name
                    : RoomAt(o.Start + 1, o.Line - 1) == name || RoomAt(o.Start + 1, o.Line) == name));
        }

        private string RoomAt(int x, int z)
        {
            return Rooms.FindLast(r => x >= r.X0 && x <= r.X1 && z >= r.Z0 && z <= r.Z1)?.Name;
        }

        private static int CellOf(float at)
        {
            return (int)System.Math.Floor(at / HideoutPlanGrid.CellSize);
        }

        private static long Key(int x, int z)
        {
            return ((long)x << 32) ^ (uint)z;
        }
    }

    public sealed class CompoundRoom
    {
        public string Name { get; set; } = string.Empty;
        /// <summary>First and last cell.</summary>
        public int X0 { get; set; }
        public int Z0 { get; set; }
        public int X1 { get; set; }
        public int Z1 { get; set; }
        /// <summary>A floor style of the hideout.</summary>
        public int Style { get; set; }
    }

    /// <summary>Furniture: a piece of the hideout's catalog, or other art with a size of its own.</summary>
    public sealed class CompoundPiece
    {
        public string TypeId { get; set; } = string.Empty;
        public string Prefab { get; set; } = string.Empty;
        public float Width { get; set; }
        public float Depth { get; set; }
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        /// <summary>What it holds: 0 nothing, 1 goods, 2 valuables, 3 weapons.</summary>
        public int Tier { get; set; }
    }

    /// <summary>Whatever stands or lies outdoors.</summary>
    public sealed class CompoundProp
    {
        public string Prefab { get; set; } = string.Empty;
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        public float Scale { get; set; } = 1f;
        /// <summary>Width and depth of what stops people, or nothing.</summary>
        public List<float> Solid { get; set; } = new List<float>();
        public List<float> Tint { get; set; } = new List<float>();
        /// <summary>Part of the ground.</summary>
        public bool Ground { get; set; }
        /// <summary>The game's own tree or bush, placed by its trunk.</summary>
        public bool Tree { get; set; }
        /// <summary>The game's own fence, body included.</summary>
        public bool Fence { get; set; }
    }

    /// <summary>Where somebody stands, and which way he looks.</summary>
    public sealed class CompoundPost
    {
        public const string Bed = "bed";
        public const string Chief = "chief";
        public const string Merchant = "merchant";
        public const string Armory = "armory";
        public const string Dog = "dog";
        public const string Gate = "gate";
        public const string Radio = "radio";
        public const string Fire = "fire";
        public const string Train = "train";
        public const string Mess = "mess";
        public const string Pray = "pray";

        public string Kind { get; set; } = string.Empty;
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
    }

    public sealed class CompoundLight
    {
        public float X { get; set; }
        public float Z { get; set; }
        public List<float> Color { get; set; } = new List<float>();
        public float Range { get; set; } = 400f;
        public float Intensity { get; set; } = 1f;
        /// <summary>How much it flickers, from 0 to 1.</summary>
        public float Pulse { get; set; }
    }

    public sealed class CompoundFire
    {
        public float X { get; set; }
        public float Z { get; set; }
    }
}
