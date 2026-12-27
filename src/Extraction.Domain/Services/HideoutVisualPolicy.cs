using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>One native prop of an upgrade. X and Z are the world position of the center of its art.</summary>
    public sealed class HideoutVisualPiece
    {
        public string Name { get; set; } = string.Empty;
        public string Prefab { get; set; } = string.Empty;
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        /// <summary>The longest side is shrunk to this. 0 keeps the native size.</summary>
        public float Size { get; set; }
        /// <summary>Smaller art is enlarged to the size as well.</summary>
        public bool Enlarge { get; set; }
        /// <summary>A picture of the mod itself from content/art. The prefab only lends its light and place.</summary>
        public string Image { get; set; } = string.Empty;
        /// <summary>Red, green and blue on top of the native color.</summary>
        public float[] Tint { get; set; }
        /// <summary>Only this piece of the main picture, as for the parts of furniture.</summary>
        public List<float[]> Cut { get; set; } = new List<float[]>();
        public string Layer { get; set; } = "furniture";
        /// <summary>decor: only a picture. solid: blocks the way. station: also what the player clicks.</summary>
        public string Role { get; set; } = "decor";
        public int MinLevel { get; set; } = 1;
        public int MaxLevel { get; set; } = int.MaxValue;
    }

    public sealed class HideoutVisualFamily
    {
        public string UpgradeId { get; set; } = string.Empty;
        public List<HideoutVisualPiece> Pieces { get; set; } = new List<HideoutVisualPiece>();
    }

    public sealed class HideoutFloorRect
    {
        public float X0 { get; set; }
        public float Z0 { get; set; }
        public float X1 { get; set; }
        public float Z1 { get; set; }
    }

    /// <summary>A room whose floor is restored by cleaning it.</summary>
    public sealed class HideoutRoomRestoration
    {
        public string Room { get; set; } = string.Empty;
        /// <summary>Also takes away the branches that hang over the house.</summary>
        public bool ClearBranches { get; set; }
        public List<HideoutFloorRect> Rects { get; set; } = new List<HideoutFloorRect>();
    }

    public sealed class HideoutVisualsConfig
    {
        public int Version { get; set; } = 1;
        public string FloorPrefab { get; set; } = string.Empty;
        public List<float> FloorTint { get; set; } = new List<float>();
        public List<HideoutRoomRestoration> Rooms { get; set; } = new List<HideoutRoomRestoration>();
        public List<HideoutVisualFamily> Families { get; set; } = new List<HideoutVisualFamily>();
    }

    /// <summary>What the standalone hideout looks like for a set of bought upgrades.</summary>
    public static class HideoutVisualPolicy
    {
        public const string RoleDecor = "decor";
        public const string RoleSolid = "solid";
        public const string RoleStation = "station";
        public const string StashUpgradeId = "smuggler_stash";
        public const string EssenceStoveId = "essence_stove";

        public static bool HasBody(HideoutVisualPiece piece)
        {
            return Is(piece?.Role, RoleSolid) || IsStation(piece);
        }

        public static bool IsStation(HideoutVisualPiece piece)
        {
            return Is(piece?.Role, RoleStation);
        }

        /// <summary>In drawing order.</summary>
        public static List<HideoutVisualPiece> PiecesAt(HideoutVisualsConfig config, string upgradeId, int level)
        {
            var family = config?.Families?.FirstOrDefault(f => Is(f?.UpgradeId, upgradeId));
            return (family?.Pieces ?? new List<HideoutVisualPiece>())
                .Where(p => p != null && level >= p.MinLevel && level <= p.MaxLevel).ToList();
        }

        /// <summary>The height of a layer. Characters stand at 14, the native furniture between 0 and 10.</summary>
        public static bool TryGetLayerHeight(string layer, out float height)
        {
            switch ((layer ?? string.Empty).ToLowerInvariant())
            {
                case "floor": height = 2f; return true;
                case "furniture": height = 6f; return true;
                case "top": height = 10f; return true;
                case "high": height = 12f; return true;
                default: height = 6f; return false;
            }
        }

        /// <summary>Also for the essence stove, which gets better with the skills that are cooked on it.</summary>
        public static int LevelOf(CampaignProfile profile, string upgradeId)
        {
            return Is(upgradeId, EssenceStoveId) ? EssenceLook(profile) : LevelOf(profile?.Upgrades, upgradeId);
        }

        /// <summary>From 1. The last look takes every skill.</summary>
        public static int EssenceLook(CampaignProfile profile)
        {
            const int skillsPerLook = 3;
            return 1 + (profile?.Hideout?.PerkRanks?.Values.Sum(rank => Math.Max(0, rank)) ?? 0) / skillsPerLook;
        }

        public static int LevelOf(HideoutUpgradeState upgrades, string upgradeId)
        {
            if (upgrades == null)
                return 0;
            switch ((upgradeId ?? string.Empty).ToLowerInvariant())
            {
                case "pack_rig": return upgrades.PackRigLevel;
                case "field_radio": return upgrades.FieldRadioLevel;
                case "med_station": return upgrades.MedStationLevel;
                case "workbench": return upgrades.WorkbenchLevel;
                case StashUpgradeId: return upgrades.SmugglerStashLevel;
                case "secure_case": return upgrades.SecureCaseLevel;
                default: return 0;
            }
        }

        /// <summary>Levels bought. The first workbench level comes with every campaign.</summary>
        public static int TotalLevels(HideoutUpgradeState upgrades)
        {
            if (upgrades == null)
                return 0;
            return Math.Max(0, upgrades.PackRigLevel) + Math.Max(0, upgrades.FieldRadioLevel) + Math.Max(0, upgrades.MedStationLevel)
                + Math.Max(0, upgrades.WorkbenchLevel - 1) + Math.Max(0, upgrades.SmugglerStashLevel) + Math.Max(0, upgrades.SecureCaseLevel);
        }

        private static bool Is(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
