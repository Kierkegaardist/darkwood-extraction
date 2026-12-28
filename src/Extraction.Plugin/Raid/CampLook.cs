using System;
using System.Collections.Generic;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>What stands around the fire of a faction's camp. Its men stand 125 from the fire, to its sides and below it.</summary>
    internal sealed class CampLook
    {
        internal sealed class Piece
        {
            public string Prefab;
            public float X;
            public float Z;
            public float Yaw;
            public float Scale = 1f;
            /// <summary>Width and depth of what cannot be walked over. Zero for things flat on the ground.</summary>
            public float Width;
            public float Depth;
        }

        private static readonly Piece[] Plain =
        {
            Put("Objects/WoodLogs/log_medium_01", 0f, -190f, 55f),
            Put("Objects/WoodLogs/log_medium_02", -185f, 25f, -30f),
            Put("Objects/WoodLogs/log_big_cut_01", 262f, -30f, -15f),
            Put("Objects/tent_01", -95f, 265f, -14f, 116f, 170f),
            Put("Objects/tent_02", 150f, 255f, 12f, 156f, 110f)
        };

        /// <summary>A halt on the road: tents, a cart, freight.</summary>
        private static readonly Piece[] Couriers =
        {
            Put("objects/tent_02", 160f, 245f, 12f, 132f, 97f, 0.88f),
            Put("objects/tent_01", -110f, 255f, -14f, 93f, 132f, 0.8f),
            Put("objects/barrow_03", -250f, 60f, 70f, 150f, 80f),
            Put("furnitures/cottage/sacks", -230f, -95f, 20f),
            Put("furnitures/cottage/applebox", -165f, -195f, -25f),
            Put("loot_containers/_locations/lootcontainer_woodencrate_1b", 245f, -40f, 82f, 84f, 34f),
            Put("loot_containers/_locations/lootcontainer_woodencrate_1b", 215f, -135f, 25f, 84f, 34f),
            Put("objects/bike", 30f, -250f, 100f)
        };

        /// <summary>Whatever they have dragged together.</summary>
        private static readonly Piece[] Salvagers =
        {
            Put("objects/cote_3", -125f, 250f, 78f, 60f, 200f),
            Put("objects/oxygentanks_01", 95f, 255f, 10f, 90f, 90f),
            Put("objects/junk_rubbishheap_big_01", 235f, 185f, 35f, 0f, 0f, 0.26f),
            Put("objects/junk_metal_5", -260f, 45f, 20f, 110f, 100f),
            Put("objects/tractor_wheel_01", 250f, -20f, 0f, 95f, 95f),
            Put("objects/junk_metal_2", -215f, -125f, 40f, 0f, 0f, 0.65f),
            Put("objects/junk_metal_7", 210f, -165f, -35f, 0f, 0f, 0.75f),
            Put("objects/junk_wood_2", -130f, -225f, 65f),
            Put("objects/pipes_01", 60f, -250f, 95f)
        };

        /// <summary>Logs, torches, dogs and the last kill.</summary>
        private static readonly Piece[] Pack =
        {
            Put("objects/doghouse_big_01", -165f, 245f, -12f, 140f, 140f),
            Put("objects/hay_small_01", 0f, 260f, 30f, 0f, 0f, 0.7f),
            Put("objects/woodlogs/wood_logs_1", 160f, 255f, 8f, 140f, 44f),
            Put("objects/woodlogs/wood_logs_1", -275f, 45f, 84f, 140f, 44f),
            Put("objects/woodlogs/wood_logs_1", 275f, 80f, 95f, 140f, 44f),
            Put("objects/standingtorch_medium_03", -225f, -120f, 0f, 40f, 40f),
            Put("objects/standingtorch_medium_03", 240f, -60f, 0f, 40f, 40f),
            Put("loot_containers/_locations/deadbody_deer_1", 165f, -200f, 35f, 0f, 0f, 1.2f),
            Put("objects/woodlogs/log_medium_01", -40f, -205f, 60f)
        };

        /// <summary>They pray before they eat.</summary>
        private static readonly Piece[] Swampfolk =
        {
            Put("objects/shrine_04", 0f, 250f, 0f, 100f, 110f, 1.15f),
            Put("furnitures/lamps/candles_02", -85f, 205f, 0f),
            Put("furnitures/lamps/candles_02", 80f, 210f, 70f),
            Put("objects/grave_01", -220f, 165f, 9f, 0f, 0f, 0.62f),
            Put("objects/grave_01", 215f, 175f, -13f, 0f, 0f, 0.58f),
            Put("objects/bimber_01", -245f, -35f, 0f, 110f, 110f),
            Put("objects/jars", -190f, -150f, 25f),
            Put("objects/trough_01", 255f, -40f, 84f, 180f, 65f, 0.8f),
            Put("objects/hay_small_01", 120f, -215f, 40f, 0f, 0f, 0.7f)
        };

        internal static IReadOnlyList<Piece> Of(string factionId)
        {
            switch ((factionId ?? string.Empty).ToLowerInvariant())
            {
                case "trader": return Couriers;
                case "piotrek": return Salvagers;
                case "wolfman": return Pack;
                case "the_three": return Swampfolk;
                default: return Plain;
            }
        }

        private static Piece Put(string prefab, float x, float z, float yaw, float width = 0f, float depth = 0f, float scale = 1f)
        {
            return new Piece { Prefab = "Prefabs/" + prefab, X = x, Z = z, Yaw = yaw, Width = width, Depth = depth, Scale = scale };
        }
    }
}
