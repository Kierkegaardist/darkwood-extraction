using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>A place on a piece of furniture, from the center of its art at yaw 0.</summary>
    public sealed class DisplaySpot
    {
        public float X { get; set; }
        public float Z { get; set; }
    }

    /// <summary>Extra art on a piece of furniture, around the same center. It has no body.</summary>
    public sealed class FurniturePart
    {
        public string Prefab { get; set; } = string.Empty;
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        /// <summary>Stretch the art along its own axes, on top of its native size.</summary>
        public float ScaleX { get; set; } = 1f;
        public float ScaleZ { get; set; } = 1f;
        /// <summary>Red, green, blue and opacity. Null for the native color.</summary>
        public float[] Color { get; set; }
        /// <summary>Pictures from the sheet of the prefab that fade into each other, over and over. Empty for its own picture.</summary>
        public List<string> Frames { get; set; } = new List<string>();
        /// <summary>
        /// Only this piece of the picture: corner points as [x, y] shares of its width and height, from the lower left.
        /// Outlines may be hollow, but not cross themselves. Empty for all of it.
        /// </summary>
        public List<float[]> Cut { get; set; } = new List<float[]>();
        /// <summary>
        /// A picture of the mod itself, by its file name in content/art. The prefab then only lends its size and material.
        /// One pixel is as large as one of the native art.
        /// </summary>
        public string Image { get; set; } = string.Empty;
        /// <summary>Turns from side to side while the piece has power. For the head of a camera.</summary>
        public bool Swivels { get; set; }
        /// <summary>Sways slowly, like something in water.</summary>
        public bool Drifts { get; set; }
        /// <summary>For a mushroom bed: shown only while they grow (1) or are ripe (2), and only for this kind if one is named.</summary>
        public int Stage { get; set; }
        public string Crop { get; set; } = string.Empty;
    }

    /// <summary>How the menu icon of a weapon lies in a rack: turned so that every weapon points at the wall, and at its real size.</summary>
    public sealed class WeaponArt
    {
        public string Icon { get; set; } = string.Empty;
        public float Yaw { get; set; }
        public float Size { get; set; }
    }

    /// <summary>A piece of furniture the player can build. Width and depth are its body along X and Z at yaw 0.</summary>
    public sealed class FurnitureDefinition
    {
        public const string KindStorage = "storage";
        public const string KindWeapons = "weapons";
        public const string KindTrophy = "trophy";
        public const string KindBarricade = "barricade";
        public const string KindBed = "bed";
        public const string KindLamp = "lamp";
        /// <summary>Furniture and rugs that only make the house a home.</summary>
        public const string KindDecor = "decor";
        /// <summary>The men train at it.</summary>
        public const string KindTraining = "training";
        /// <summary>Security that works in a siege for as long as the generator runs.</summary>
        public const string KindDevice = "device";
        /// <summary>Mushrooms grow in it.</summary>
        public const string KindFarm = "farm";
        /// <summary>The station of a hideout upgrade. It comes with buying the upgrade, and its pictures with the level.</summary>
        public const string KindUpgrade = "upgrade";

        /// <summary>Attackers come later, and each wave is marked when it appears.</summary>
        public const string DeviceAlarm = "alarm";
        /// <summary>Marks the attackers it sees.</summary>
        public const string DeviceCamera = "camera";
        /// <summary>Sets traps again that have gone off.</summary>
        public const string DeviceWinder = "winder";
        /// <summary>Electrifies wire barricades.</summary>
        public const string DeviceShock = "shock";

        /// <summary>Storage takes anything, a weapon rack weapons only. The other kinds hold no items.</summary>
        public string Kind { get; set; } = KindStorage;
        /// <summary>Stretches the native art and its body.</summary>
        public float ScaleX { get; set; } = 1f;
        public float ScaleZ { get; set; } = 1f;
        /// <summary>Where the weapons of a rack are shown, by slot.</summary>
        public List<DisplaySpot> Display { get; set; } = new List<DisplaySpot>();
        public List<FurniturePart> Parts { get; set; } = new List<FurniturePart>();
        /// <summary>A trophy is free, but this boss has to be killed first. A sector's own boss goes by the sector.</summary>
        public string BossId { get; set; } = string.Empty;
        /// <summary>Lies on the floor: it blocks nobody, and other things may stand on it.</summary>
        public bool Flat { get; set; }
        /// <summary>Hangs on a wall with its back, which is +Z at yaw 0.</summary>
        public bool NeedsWall { get; set; }
        /// <summary>The player's own: it can be moved, but neither built nor scrapped.</summary>
        public bool Personal { get; set; }
        /// <summary>Raids by which a wound heals faster for whoever sleeps in it.</summary>
        public int Rest { get; set; }
        /// <summary>What it adds to the comfort of the house.</summary>
        public int Comfort { get; set; }
        /// <summary>Where people stand to use it.</summary>
        public bool Used { get; set; }
        /// <summary>Where people sit on it, as [x, z] from its center.</summary>
        public List<float[]> Seats { get; set; } = new List<float[]>();
        /// <summary>Which way they look at yaw 0. Without it they turn to whatever is close.</summary>
        public float? Faces { get; set; }
        /// <summary>Ignores by how much the native piece is turned, so that yaw 0 is straight.</summary>
        public bool Straight { get; set; }
        /// <summary>What a barricade can take before it is a wreck, without perks.</summary>
        public int Health { get; set; }
        /// <summary>Damage to whoever hits the barricade with a melee attack.</summary>
        public int Thorns { get; set; }
        /// <summary>By how much less a hit across the barricade hurts whoever stands behind it, in percent.</summary>
        public int Cover { get; set; }
        /// <summary>By how much less the shots of a man behind it stray, in percent.</summary>
        public int Aim { get; set; }
        /// <summary>By how much a rack mends the weapons on it with every raid, in percent.</summary>
        public int Mends { get; set; }
        /// <summary>What a device does, or empty for everything else.</summary>
        public string Device { get; set; } = string.Empty;
        /// <summary>How far a device works.</summary>
        public float Reach { get; set; }
        /// <summary>The width of what a camera sees, in degrees.</summary>
        public float Angle { get; set; }
        /// <summary>Head start of an alarm, or the time it takes to set one trap.</summary>
        public float Seconds { get; set; }
        /// <summary>Damage to whoever hits an electrified barricade, on top of its own.</summary>
        public int Shock { get; set; }
        /// <summary>By how much a siege burns more fuel.</summary>
        public int FuelPercent { get; set; }
        /// <summary>May also stand in the yard, like every barricade.</summary>
        public bool Outdoors { get; set; }
        /// <summary>How much farther a lamp shines than the native one.</summary>
        public float Shine { get; set; } = 1f;
        /// <summary>Where the lamp of a device is, as [x, z] from its center.</summary>
        public float[] Lamp { get; set; }
        /// <summary>The art of a barricade that has gone down. It blocks nobody.</summary>
        public string WreckPrefab { get; set; } = string.Empty;
        public float WreckScale { get; set; } = 1f;
        /// <summary>A picture of the mod itself for the wreck, whose prefab then only lends its material.</summary>
        public string WreckImage { get; set; } = string.Empty;
        /// <summary>Which upgrade this is the station of.</summary>
        public string UpgradeId { get; set; } = string.Empty;
        /// <summary>This station stands in every house before its upgrade is bought, with the pictures of level 0.</summary>
        public bool FromStart { get; set; }
        /// <summary>[x, z, yaw] where a station stood before it could be moved. Its pictures are laid out around this spot.</summary>
        public float[] Home { get; set; }
        /// <summary>For a station: [x0, z0, x1, z1] of its pictures around that spot at yaw 0, one entry per level.</summary>
        public List<float[]> Bodies { get; set; } = new List<float[]>();
        /// <summary>From the spot where it stands to the middle of its body, at yaw 0.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public float OffsetX { get; private set; }
        [Newtonsoft.Json.JsonIgnore]
        public float OffsetZ { get; private set; }
        private FurnitureDefinition[] _levels;

        /// <summary>The same piece with the body of this level.</summary>
        internal FurnitureDefinition WithBodyOf(int level)
        {
            if (Bodies == null || Bodies.Count == 0)
                return this;
            if (_levels == null)
            {
                _levels = Bodies.Select(b =>
                {
                    var one = (FurnitureDefinition)MemberwiseClone();
                    one.Bodies = new List<float[]>();
                    one.Width = b[2] - b[0];
                    one.Depth = b[3] - b[1];
                    one.OffsetX = (b[0] + b[2]) / 2f;
                    one.OffsetZ = (b[1] + b[3]) / 2f;
                    return one;
                }).ToArray();
            }
            return _levels[Math.Max(1, Math.Min(_levels.Length, level)) - 1];
        }
        public string TypeId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Prefab { get; set; } = string.Empty;
        public float Width { get; set; }
        public float Depth { get; set; }
        public int Slots { get; set; }
        public int MaxCount { get; set; } = 1;
        public int WorkbenchLevel { get; set; } = 1;
        public int Credits { get; set; }
        public List<RecipeIngredientSpec> Materials { get; set; } = new List<RecipeIngredientSpec>();
    }

    /// <summary>Floor that stays free: doorways and the workbench.</summary>
    public sealed class ReservedFloor
    {
        public string Label { get; set; } = string.Empty;
        /// <summary>For a native machine that build mode can move: under which id its place is saved.</summary>
        public string MachineId { get; set; } = string.Empty;
        public float X0 { get; set; }
        public float Z0 { get; set; }
        public float X1 { get; set; }
        public float Z1 { get; set; }
    }

    /// <summary>Furniture every campaign gets once, free of charge.</summary>
    public sealed class StarterFurniture
    {
        public string Key { get; set; } = string.Empty;
        public string TypeId { get; set; } = string.Empty;
        /// <summary>[x, z, yaw] in the order they are tried. If none is free, any other floor will do.</summary>
        public List<float[]> Spots { get; set; } = new List<float[]>();
    }

    /// <summary>What a comfortable house does for the men who live there. The last level reached counts, not their sum.</summary>
    public sealed class ComfortLevel
    {
        public int Points { get; set; }
        /// <summary>Factor on their health.</summary>
        public float Health { get; set; } = 1f;
        /// <summary>Raids by which wounds heal faster, on top of the bed.</summary>
        public int Rest { get; set; }
        /// <summary>Additional finds of a man who scavenges.</summary>
        public int Finds { get; set; }
    }

    public sealed class NativeFurniture
    {
        public string Id { get; set; } = string.Empty;
        /// <summary>The built piece that it is as good as.</summary>
        public string TypeId { get; set; } = string.Empty;
        /// <summary>Where it stands until it is moved.</summary>
        public float X { get; set; }
        public float Z { get; set; }
    }

    public sealed class FurnitureCatalogConfig
    {
        public int Version { get; set; } = 1;
        public int MaxPieces { get; set; }
        /// <summary>The share of the materials that scrapping returns, rounded down per material. Credits are not returned.</summary>
        public int RefundPercent { get; set; }
        /// <summary>Barricades have a limit of their own.</summary>
        public int MaxBarricades { get; set; }
        /// <summary>Beds for the team, without the player's own.</summary>
        public int MaxBeds { get; set; }
        public int MaxLamps { get; set; }
        public int MaxDevices { get; set; }
        /// <summary>How many pieces of the same type add to the comfort.</summary>
        public int ComfortCopies { get; set; } = 2;
        /// <summary>What grows in the beds, the best last.</summary>
        public List<CropDefinition> Crops { get; set; } = new List<CropDefinition>();
        /// <summary>That one man can see to, and what he gets out of each on top.</summary>
        public int BedsPerFarmer { get; set; } = 1;
        public int FarmerYield { get; set; }
        public List<ComfortLevel> ComfortLevels { get; set; } = new List<ComfortLevel>();
        /// <summary>What rooms are good for, the ones that take precedence first.</summary>
        public List<RoomKind> RoomKinds { get; set; } = new List<RoomKind>();
        public List<StarterFurniture> Starters { get; set; } = new List<StarterFurniture>();
        /// <summary>The share of the materials that it takes to repair a wreck. Less damage costs less.</summary>
        public int RepairPercent { get; set; }
        /// <summary>Rooms, walls, doors, windows and floors.</summary>
        public StructureConfig Structure { get; set; } = new StructureConfig();
        public List<FurnitureDefinition> Pieces { get; set; } = new List<FurnitureDefinition>();
        /// <summary>Ready-made rooms.</summary>
        public List<RoomBlueprint> Rooms { get; set; } = new List<RoomBlueprint>();
        public List<WeaponArt> WeaponArt { get; set; } = new List<WeaponArt>();
        /// <summary>Furniture that came with the house. Rooms count it like built furniture.</summary>
        public List<NativeFurniture> Native { get; set; } = new List<NativeFurniture>();
        public List<ReservedFloor> Reserved { get; set; } = new List<ReservedFloor>();

        public FurnitureDefinition Find(string typeId)
        {
            return Pieces?.FirstOrDefault(p => p != null && string.Equals(p.TypeId, typeId, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Pure rules for built furniture: ids, names, refunds and which floor may be used.</summary>
    public static class HideoutBuildPolicy
    {
        public const string IdPrefix = "built/";

        public static bool IsKind(FurnitureDefinition definition, string kind)
        {
            return string.Equals(definition?.Kind, kind, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsTrophy(FurnitureDefinition definition)
        {
            return IsKind(definition, FurnitureDefinition.KindTrophy);
        }

        public static bool IsBarricade(FurnitureDefinition definition)
        {
            return IsKind(definition, FurnitureDefinition.KindBarricade);
        }

        public static bool IsBed(FurnitureDefinition definition)
        {
            return IsKind(definition, FurnitureDefinition.KindBed);
        }

        public static bool IsLamp(FurnitureDefinition definition)
        {
            return IsKind(definition, FurnitureDefinition.KindLamp);
        }

        public static bool IsUpgrade(FurnitureDefinition definition)
        {
            return IsKind(definition, FurnitureDefinition.KindUpgrade);
        }

        /// <summary>Whether the station of an upgrade may stand in the house.</summary>
        public static bool HasStation(FurnitureDefinition definition, CampaignProfile profile)
        {
            return IsUpgrade(definition) && (definition.FromStart || HideoutVisualPolicy.LevelOf(profile, definition.UpgradeId) > 0);
        }

        /// <summary>The level whose pictures a station shows. Before it is bought, those of the first, unless it stands there from the start.</summary>
        public static int LevelShown(FurnitureDefinition definition, CampaignProfile profile)
        {
            return Math.Max(definition.FromStart ? 0 : 1, HideoutVisualPolicy.LevelOf(profile, definition.UpgradeId));
        }

        /// <summary>The stations that belong to the house but stand nowhere yet.</summary>
        public static List<FurnitureDefinition> Unplaced(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return (config?.Pieces ?? new List<FurnitureDefinition>()).Where(p => HasStation(p, profile)
                && CountKind(config, profile, d => d == p) == 0).ToList();
        }

        /// <summary>With the body it has now: the pictures of a station change with its level.</summary>
        public static FurnitureDefinition AsStanding(FurnitureDefinition definition, CampaignProfile profile)
        {
            return IsUpgrade(definition) ? definition.WithBodyOf(HideoutVisualPolicy.LevelOf(profile, definition.UpgradeId)) : definition;
        }

        public static bool IsTraining(FurnitureDefinition definition)
        {
            return IsKind(definition, FurnitureDefinition.KindTraining);
        }

        public static bool IsDevice(FurnitureDefinition definition)
        {
            return IsKind(definition, FurnitureDefinition.KindDevice);
        }

        public static bool IsDevice(FurnitureDefinition definition, string device)
        {
            return IsDevice(definition) && string.Equals(definition.Device, device, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A barricade that gunmen fire from.</summary>
        public static bool IsPost(FurnitureDefinition definition)
        {
            return IsBarricade(definition) && definition.Cover > 0;
        }

        /// <summary>Where a man stands behind a post, as [x, z]. The post faces -Z at yaw 0.</summary>
        public static float[] StandAt(FurnitureDefinition post, float x, float z, float yaw)
        {
            double turn = yaw * Math.PI / 180.0, back = post.Depth * 0.5 + PostStand;
            return new[] { (float)(x + Math.Sin(turn) * back), (float)(z + Math.Cos(turn) * back) };
        }

        /// <summary>Whether the post is between a man close to it and whoever hits him. Its two sides are alike.</summary>
        public static bool IsBehind(FurnitureDefinition post, float x, float z, float yaw, float manX, float manZ, float fromX, float fromZ)
        {
            if (post == null)
                return false;
            double turn = yaw * Math.PI / 180.0, sin = Math.Sin(turn), cos = Math.Cos(turn);
            double manAcross = (manX - x) * cos - (manZ - z) * sin, manBack = (manX - x) * sin + (manZ - z) * cos;
            double fromAcross = (fromX - x) * cos - (fromZ - z) * sin, fromBack = (fromX - x) * sin + (fromZ - z) * cos;
            if (Math.Abs(manBack) < post.Depth * 0.25 || Math.Abs(manBack) > post.Depth * 0.5 + PostStand * 2.0 || manBack * fromBack >= 0.0)
                return false;
            var share = manBack / (manBack - fromBack);
            return Math.Abs(manAcross + (fromAcross - manAcross) * share) <= post.Width * 0.5 + PostEdge;
        }

        private const double PostStand = 34.0;
        private const double PostEdge = 8.0;

        /// <summary>Needs no floor below it.</summary>
        public static bool StandsOutdoors(FurnitureDefinition definition)
        {
            return IsBarricade(definition) || definition != null && definition.Outdoors;
        }

        /// <summary>By how much the devices of the house raise what a siege burns, in percent.</summary>
        public static int DeviceFuelPercent(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var percent = (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>()).Select(b => config?.Find(b?.TypeId)).Where(IsDevice).Sum(d => Math.Max(0, d.FuelPercent));
            if (percent == 0)
                return 0;
            var adjusted = percent * (100 - HideoutRoomPolicy.BonusOf(config, profile).DeviceFuel) / 100.0;
            var mult = new OvenPerkService().ResolveModifiers(profile).SecurityDeviceFuelMultiplier;
            return (int)Math.Round(adjusted * (double)mult);
        }

        /// <summary>
        /// Whether a camera at this spot could see the point if nothing stood between them. It looks away from its wall,
        /// which is towards -Z at yaw 0.
        /// </summary>
        public static bool IsInView(FurnitureDefinition camera, float x, float z, float yaw, float atX, float atZ, float rangeMultiplier = 1f)
        {
            if (camera == null)
                return false;
            double dx = atX - x, dz = atZ - z, far = Math.Sqrt(dx * dx + dz * dz), turn = yaw * Math.PI / 180.0;
            if (far > camera.Reach * Math.Max(0.1f, rangeMultiplier))
                return false;
            return far < 1.0 || (-Math.Sin(turn) * dx - Math.Cos(turn) * dz) / far >= Math.Cos(camera.Angle * Math.PI / 360.0) - 1e-6;
        }

        public static bool IsDecor(FurnitureDefinition definition)
        {
            return IsKind(definition, FurnitureDefinition.KindDecor);
        }

        /// <summary>What another one of this type would add.</summary>
        public static int ComfortOfNext(FurnitureCatalogConfig config, CampaignProfile profile, FurnitureDefinition definition)
        {
            return definition != null && CountKind(config, profile, d => d == definition) < config.ComfortCopies ? Math.Max(0, definition.Comfort) : 0;
        }

        /// <summary>The comfort of the house. Of each type only the first few count.</summary>
        public static int Comfort(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>()).Select(b => config?.Find(b?.TypeId)).Where(d => d != null && d.Comfort > 0)
                .GroupBy(d => d.TypeId, StringComparer.OrdinalIgnoreCase).Sum(g => Math.Min(g.Count(), Math.Max(0, config.ComfortCopies)) * g.First().Comfort);
        }

        /// <summary>From 0, for less than the first level asks for.</summary>
        public static int ComfortLevelOf(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var comfort = Comfort(config, profile);
            return (config?.ComfortLevels ?? new List<ComfortLevel>()).Count(l => l != null && l.Points <= comfort);
        }

        public static ComfortLevel ComfortNow(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var level = ComfortLevelOf(config, profile);
            return level == 0 ? new ComfortLevel() : config.ComfortLevels[level - 1];
        }

        /// <summary>The pieces that count towards the furniture limit: the ones that hold items.</summary>
        public static int CountLimited(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return CountKind(config, profile, d => d == null || StoresItems(d));
        }

        public static int CountKind(FurnitureCatalogConfig config, CampaignProfile profile, Func<FurnitureDefinition, bool> counts)
        {
            return (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>()).Count(b => b != null && counts(config?.Find(b.TypeId)));
        }

        /// <summary>The bed claimed by the player, or the starter personal bed when none is claimed.</summary>
        public static HideoutBuiltFurnitureRecord PlayerBed(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var built = profile?.Hideout?.BuiltFurniture;
            if (built == null || built.Count == 0)
                return null;
            var chosenId = profile.Hideout.PlayerBedId;
            if (!string.IsNullOrEmpty(chosenId))
            {
                var chosen = built.Find(b => b != null && string.Equals(b.FurnitureId, chosenId, StringComparison.OrdinalIgnoreCase) && IsBed(config?.Find(b.TypeId)));
                if (chosen != null)
                    return chosen;
            }
            return built.Find(b => b != null && IsBed(config?.Find(b.TypeId)) && config.Find(b.TypeId).Personal);
        }

        public static bool IsPlayerBed(FurnitureCatalogConfig config, CampaignProfile profile, string furnitureId)
        {
            var bed = PlayerBed(config, profile);
            return bed != null && !string.IsNullOrEmpty(furnitureId) && string.Equals(bed.FurnitureId, furnitureId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The beds for the team, in the order they were built.</summary>
        public static List<HideoutBuiltFurnitureRecord> TeamBeds(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var playerBedId = PlayerBed(config, profile)?.FurnitureId;
            return (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
                .Where(b => b != null && IsBed(config?.Find(b.TypeId))
                    && (string.IsNullOrEmpty(playerBedId) || !string.Equals(b.FurnitureId, playerBedId, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        public static List<HideoutBuiltFurnitureRecord> Barricades(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
                .Where(b => b != null && IsBarricade(config?.Find(b.TypeId))).ToList();
        }

        /// <summary>The worst first.</summary>
        public static List<HideoutBuiltFurnitureRecord> Damaged(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return Barricades(config, profile).Where(b => b.Health < MaxHealth(config.Find(b.TypeId), profile))
                .OrderBy(b => (double)b.Health / MaxHealth(config.Find(b.TypeId), profile)).ToList();
        }

        /// <summary>With the perk for tougher barricades. One that is already built gets it with its next repair.</summary>
        public static int MaxHealth(FurnitureDefinition definition, CampaignProfile profile)
        {
            if (!IsBarricade(definition))
                return 0;
            var multiplier = profile == null ? 1f : new OvenPerkService().ResolveModifiers(profile).BarricadeHpMultiplier;
            return Math.Max(1, (int)Math.Round(definition.Health * (double)multiplier));
        }

        /// <summary>What it takes to make a barricade whole again. Empty if nothing is missing.</summary>
        public static List<KeyValuePair<string, int>> RepairCost(FurnitureCatalogConfig config, FurnitureDefinition definition, int health, int maxHealth)
        {
            var missing = Math.Min(maxHealth, maxHealth - health);
            if (missing <= 0)
                return new List<KeyValuePair<string, int>>();
            var full = 100L * maxHealth;
            return Materials(definition).Select(m => new KeyValuePair<string, int>(m.Key,
                (int)((m.Value * (long)Math.Max(0, config?.RepairPercent ?? 0) * missing + full - 1) / full))).Where(m => m.Value > 0).ToList();
        }

        public static bool StoresItems(FurnitureDefinition definition)
        {
            return IsKind(definition, FurnitureDefinition.KindStorage) || IsKind(definition, FurnitureDefinition.KindWeapons);
        }

        /// <summary>Can be pushed around by hand. Only flat rugs and wall-mounted pieces stay fixed.</summary>
        public static bool IsDraggable(FurnitureDefinition definition)
        {
            return definition != null && !definition.Flat && !definition.NeedsWall;
        }

        public static bool IsWeapon(ItemCatalogEntry item)
        {
            return item != null && (item.IsMeleeWeapon || string.Equals(item.Category, "firearm", StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Category, "melee", StringComparison.OrdinalIgnoreCase));
        }

        public static bool Accepts(FurnitureDefinition definition, ItemCatalogEntry item)
        {
            return StoresItems(definition) && (!IsKind(definition, FurnitureDefinition.KindWeapons) || IsWeapon(item));
        }

        private static IEnumerable<KeyValuePair<FurnitureDefinition, SerializedInventory>> Racks(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var containers = profile?.HomeInventory?.FurnitureContainers ?? new List<HideoutContainerSnapshot>();
            foreach (var record in profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
            {
                var definition = config?.Find(record?.TypeId);
                var inventory = IsKind(definition, FurnitureDefinition.KindWeapons)
                    ? containers.Find(c => string.Equals(c?.ContainerId, record.FurnitureId, StringComparison.OrdinalIgnoreCase))?.Inventory : null;
                if (inventory?.Slots != null)
                    yield return new KeyValuePair<FurnitureDefinition, SerializedInventory>(definition, inventory);
            }
        }

        /// <summary>By how much less the shots of the team stray, in percent. A rack has to hold a weapon.</summary>
        public static int RackAim(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return Racks(config, profile).Where(r => r.Value.Slots.Exists(s => s?.Item != null && s.Item.Amount > 0)).Sum(r => Math.Max(0, r.Key.Aim));
        }

        /// <summary>The weapons on the racks after a raid. Returns how many are better than before.</summary>
        internal static int MendRacks(ContentCatalog catalog, CampaignProfile profile)
        {
            var mended = 0;
            foreach (var rack in Racks(catalog.Furniture, profile).ToList())
            {
                foreach (var item in rack.Value.Slots.Select(s => s?.Item).Where(i => i != null && i.Durability >= 0f))
                {
                    var full = catalog.FindItem(item.TypeId)?.NominalDurability ?? 0f;
                    if (item.Durability >= full || rack.Key.Mends <= 0)
                        continue;
                    item.Durability = Math.Min(full, item.Durability + full * rack.Key.Mends / 100f);
                    mended++;
                }
            }
            return mended;
        }

        /// <summary>Marks an upgrade whose station the player puts down, under the furniture that has been given out.</summary>
        public static string UpgradeKey(string upgradeId)
        {
            return "upgrade/" + upgradeId;
        }

        public static bool IsBuiltId(string furnitureId)
        {
            return furnitureId != null && furnitureId.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase);
        }

        public static string MakeId(string typeId, int number)
        {
            return IdPrefix + typeId + "/" + number.ToString(CultureInfo.InvariantCulture);
        }

        public static string LabelOf(FurnitureCatalogConfig config, HideoutBuiltFurnitureRecord record)
        {
            var definition = config?.Find(record?.TypeId);
            var name = definition?.DisplayName;
            if (definition != null && definition.Personal)
                return name;
            return (string.IsNullOrWhiteSpace(name) ? "FURNITURE" : name) + " " + (record?.Number ?? 0).ToString(CultureInfo.InvariantCulture);
        }

        public static string LabelOf(FurnitureCatalogConfig config, CampaignProfile profile, HideoutBuiltFurnitureRecord record)
        {
            var definition = config?.Find(record?.TypeId);
            if (IsBed(definition) && definition.Personal && !IsPlayerBed(config, profile, record?.FurnitureId))
                return "BED";
            return LabelOf(config, record);
        }

        /// <summary>The lowest free number whose id no saved container still uses.</summary>
        public static int NextNumber(CampaignProfile profile, string typeId)
        {
            var used = new HashSet<string>((profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>()).Select(b => b?.FurnitureId)
                .Concat((profile?.HomeInventory?.FurnitureContainers ?? new List<HideoutContainerSnapshot>()).Select(c => c?.ContainerId))
                .Where(id => id != null), StringComparer.OrdinalIgnoreCase);
            var number = 1;
            while (used.Contains(MakeId(typeId, number)))
                number++;
            return number;
        }

        /// <summary>Material totals by type, without empty entries.</summary>
        public static List<KeyValuePair<string, int>> Materials(FurnitureDefinition definition)
        {
            return (definition?.Materials ?? new List<RecipeIngredientSpec>()).Where(m => m != null && m.Amount > 0)
                .GroupBy(m => m.TypeId ?? string.Empty, StringComparer.Ordinal)
                .Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(m => m.Amount))).ToList();
        }

        public static List<KeyValuePair<string, int>> Refund(FurnitureCatalogConfig config, FurnitureDefinition definition)
        {
            var percent = Math.Max(0, Math.Min(100, config?.RefundPercent ?? 0));
            return Materials(definition).Select(m => new KeyValuePair<string, int>(m.Key, m.Value * percent / 100)).Where(m => m.Value > 0).ToList();
        }

        /// <summary>A damaged barricade returns less, and a wreck nothing.</summary>
        public static List<KeyValuePair<string, int>> Refund(FurnitureCatalogConfig config, HideoutBuiltFurnitureRecord record, CampaignProfile profile)
        {
            var definition = config?.Find(record?.TypeId);
            var whole = Refund(config, definition);
            if (!IsBarricade(definition))
                return whole;
            var max = MaxHealth(definition, profile);
            var health = Math.Max(0, Math.Min(max, record.Health));
            return whole.Select(m => new KeyValuePair<string, int>(m.Key, m.Value * health / max)).Where(m => m.Value > 0).ToList();
        }

        /// <summary>
        /// What is wrong with a spot as far as the floor plan goes, or an empty string. Walls and other furniture are
        /// up to the physics of the scene.
        /// </summary>
        public static string FindFloorError(FurnitureCatalogConfig config, HideoutPlan plan, FurnitureDefinition definition,
            float x, float z, float yaw, IEnumerable<ReservedFloor> dirt = null)
        {
            if (definition == null || !IsFinite(x) || !IsFinite(z) || !IsFinite(yaw))
                return "INVALID SPOT";
            var grid = new HideoutPlanGrid(plan);
            var blocked = definition.Flat ? null : (config?.Reserved ?? new List<ReservedFloor>())
                .FirstOrDefault(r => r != null && Overlaps(definition, x, z, yaw, r));
            blocked = blocked ?? dirt?.FirstOrDefault(r => Overlaps(definition, x, z, yaw, r));
            if (blocked != null)
                return blocked.Label;
            if (StandsOutdoors(definition))
            {
                var yard = HideoutStructurePolicy.WorldBounds(grid, config?.Structure?.YardMargin ?? 0f);
                if (!Corners(definition, x, z, yaw).All(c => c.X >= yard[0] && c.X <= yard[2] && c.Z >= yard[1] && c.Z <= yard[3]))
                    return "OUTSIDE YARD";
            }
            else if (!Corners(definition, x, z, yaw).All(c => grid.HasFloor(HideoutPlanGrid.ToCell(c.X), HideoutPlanGrid.ToCell(c.Z))))
                return "OUTSIDE HOUSE";
            var reach = (definition.Width + definition.Depth) / 2f + Math.Abs(definition.OffsetX) + Math.Abs(definition.OffsetZ);
            return HideoutStructurePolicy.WallsNear(grid, x, z, reach).Any(w => Overlaps(definition, x, z, yaw, w)) ? "WALL" : string.Empty;
        }

        /// <summary>
        /// Moves a spot so that the piece touches a wall or another piece, or stands in line with it, if that is close.
        /// Only for pieces that stand square to the walls.
        /// </summary>
        public static float[] Snap(HideoutPlan plan, FurnitureDefinition definition, float x, float z, float yaw, IEnumerable<ReservedFloor> pieces, float reach)
        {
            var spot = new[] { x, z };
            if (definition == null || Math.Abs(Math.IEEERemainder(yaw, 90.0)) > 0.1)
                return spot;
            var body = Around(definition, x, z, yaw);
            var walls = HideoutStructurePolicy.WallsNear(new HideoutPlanGrid(plan), x, z, (definition.Width + definition.Depth) / 2f + Math.Abs(definition.OffsetX) + Math.Abs(definition.OffsetZ) + reach, forSnap: true).ToList();
            var others = (pieces ?? new List<ReservedFloor>()).Where(p => p != null).ToList();
            float bestX = reach, bestZ = reach;
            void Try(ref float best, int axis, float from, float to)
            {
                if (Math.Abs(to - from) >= best)
                    return;
                best = Math.Abs(to - from);
                spot[axis] = (axis == 0 ? x : z) + to - from;
            }
            foreach (var box in walls.Concat(others))
            {
                var isWall = walls.Contains(box);
                var besideX = body.Z0 < box.Z1 && body.Z1 > box.Z0;
                var besideZ = body.X0 < box.X1 && body.X1 > box.X0;
                if (besideX)
                {
                    Try(ref bestX, 0, body.X0, box.X1);
                    Try(ref bestX, 0, body.X1, box.X0);
                }
                if (besideZ)
                {
                    Try(ref bestZ, 1, body.Z0, box.Z1);
                    Try(ref bestZ, 1, body.Z1, box.Z0);
                }
                if (isWall)
                    continue;
                // In line with a neighbour, by the edge or the middle.
                const float near = 140f;
                if (body.X0 < box.X1 + near && body.X1 > box.X0 - near && !besideZ || besideX)
                {
                    Try(ref bestZ, 1, body.Z0, box.Z0);
                    Try(ref bestZ, 1, body.Z1, box.Z1);
                    Try(ref bestZ, 1, z, (box.Z0 + box.Z1) / 2f);
                }
                if (body.Z0 < box.Z1 + near && body.Z1 > box.Z0 - near && !besideX || besideZ)
                {
                    Try(ref bestX, 0, body.X0, box.X0);
                    Try(ref bestX, 0, body.X1, box.X1);
                    Try(ref bestX, 0, x, (box.X0 + box.X1) / 2f);
                }
            }
            return spot;
        }

        /// <summary>The box around a piece that stands here.</summary>
        public static ReservedFloor Around(FurnitureDefinition definition, float x, float z, float yaw)
        {
            var corners = Corners(definition, x, z, yaw).ToList();
            return new ReservedFloor { X0 = corners.Min(c => c.X), X1 = corners.Max(c => c.X), Z0 = corners.Min(c => c.Z), Z1 = corners.Max(c => c.Z) };
        }

        private struct Point
        {
            public float X;
            public float Z;
        }

        /// <summary>For what hangs on a wall. Doors and windows do not count.</summary>
        public static bool HasWallBehind(HideoutPlanGrid grid, float x, float z, float yaw)
        {
            const float reach = 20f;
            var back = Turn(0f, reach, yaw);
            var vertical = Math.Abs(back[0]) > Math.Abs(back[1]);
            int line = HideoutPlanGrid.ToLine(vertical ? x + back[0] : z + back[1]), at = HideoutPlanGrid.ToCell(vertical ? z : x);
            return grid.HasWall(vertical, line, at) && grid.OpeningAt(vertical, line, at) == null;
        }

        /// <summary>Where a point next to the origin ends up when everything is turned around that. Quarter turns are exact.</summary>
        public static float[] Turn(float x, float z, float yaw)
        {
            var quarters = yaw / 90.0;
            var angle = yaw * Math.PI / 180.0;
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            if (Math.Abs(quarters - Math.Round(quarters)) < 0.0001)
            {
                cos = Math.Round(cos);
                sin = Math.Round(sin);
            }
            return new[] { (float)(x * cos + z * sin), (float)(z * cos - x * sin) };
        }

        /// <summary>Yaw turns clockwise seen from above, as in Unity.</summary>
        private static IEnumerable<Point> Corners(FurnitureDefinition definition, float x, float z, float yaw)
        {
            var angle = yaw * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            foreach (var side in new[] { -0.5, 0.5 })
            {
                foreach (var end in new[] { -0.5, 0.5 })
                {
                    var a = side * definition.Width + definition.OffsetX;
                    var b = end * definition.Depth + definition.OffsetZ;
                    yield return new Point { X = (float)(x + a * cos + b * sin), Z = (float)(z - a * sin + b * cos) };
                }
            }
        }

        /// <summary>Two boxes are apart if the sides of either one have a line between them. Touching is not overlapping.</summary>
        private static bool Overlaps(FurnitureDefinition definition, float x, float z, float yaw, ReservedFloor floor)
        {
            var corners = Corners(definition, x, z, yaw).ToList();
            if (corners.Max(c => c.X) <= floor.X0 || corners.Min(c => c.X) >= floor.X1 || corners.Max(c => c.Z) <= floor.Z0 || corners.Min(c => c.Z) >= floor.Z1)
                return false;
            var angle = yaw * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var others = new[] { floor.X0, floor.X1 }.SelectMany(fx => new[] { floor.Z0, floor.Z1 }.Select(fz => new Point { X = fx - x, Z = fz - z })).ToList();
            var along = others.Select(p => p.X * cos - p.Z * sin - definition.OffsetX).ToList();
            var across = others.Select(p => p.X * sin + p.Z * cos - definition.OffsetZ).ToList();
            return along.Min() < definition.Width / 2 && along.Max() > -definition.Width / 2
                && across.Min() < definition.Depth / 2 && across.Max() > -definition.Depth / 2;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }

    /// <summary>Builds, moves and scraps hideout furniture. Each action is one atomic write.</summary>
    public sealed partial class HideoutBuildService
    {
        private const string BusyMessage = "Building is closed while a raid or siege is unresolved.";

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public HideoutBuildService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        /// <summary>Why the piece cannot be built now, or an empty string.</summary>
        public string FindBuildRefusal(CampaignProfile profile, string typeId)
        {
            var refusal = FindLimitRefusal(profile, typeId);
            if (refusal.Length > 0)
                return refusal;
            var definition = _catalog.Furniture.Find(typeId);
            if (profile.Credits < definition.Credits)
                return $"Not enough credits: {definition.Credits} needed, {profile.Credits} available.";
            return FindMissing(profile, HideoutBuildPolicy.Materials(definition));
        }

        /// <summary>The same without a look at the price.</summary>
        internal string FindLimitRefusal(CampaignProfile profile, string typeId)
        {
            var definition = _catalog.Furniture?.Find(typeId);
            if (profile == null)
                return "No campaign is loaded.";
            if (definition == null)
                return "Unknown furniture.";
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return BusyMessage;
            if ((profile.Upgrades?.WorkbenchLevel ?? 1) < definition.WorkbenchLevel)
                return $"Workbench level {definition.WorkbenchLevel} needed.";
            if (HideoutBuildPolicy.IsUpgrade(definition))
                return !HideoutBuildPolicy.HasStation(definition, profile) ? "Upgrade not bought." : CountOf(profile, typeId) > 0 ? "One only." : string.Empty;
            if (definition.Personal)
                return "One only.";
            var trophy = HideoutBuildPolicy.IsTrophy(definition);
            if (trophy && HideoutTrophyPolicy.KillsFor(profile, definition) == 0)
                return $"Kill {HideoutTrophyPolicy.BossName(_catalog, definition)} and extract first.";
            var barricade = HideoutBuildPolicy.IsBarricade(definition);
            var barricades = HideoutBuildPolicy.Barricades(_catalog.Furniture, profile).Count;
            if (barricade && barricades >= _catalog.Furniture.MaxBarricades)
                return $"Barricade limit reached: {barricades}/{_catalog.Furniture.MaxBarricades}.";
            var beds = HideoutBuildPolicy.TeamBeds(_catalog.Furniture, profile).Count;
            if (HideoutBuildPolicy.IsBed(definition) && beds >= _catalog.Furniture.MaxBeds)
                return $"Bed limit reached: {beds}/{_catalog.Furniture.MaxBeds}.";
            var lamps = HideoutBuildPolicy.CountKind(_catalog.Furniture, profile, HideoutBuildPolicy.IsLamp);
            if (HideoutBuildPolicy.IsLamp(definition) && lamps >= _catalog.Furniture.MaxLamps)
                return $"Lamp limit reached: {lamps}/{_catalog.Furniture.MaxLamps}.";
            var devices = HideoutBuildPolicy.CountKind(_catalog.Furniture, profile, HideoutBuildPolicy.IsDevice);
            if (HideoutBuildPolicy.IsDevice(definition) && devices >= _catalog.Furniture.MaxDevices)
                return $"Device limit reached: {devices}/{_catalog.Furniture.MaxDevices}.";
            var built = HideoutBuildPolicy.CountLimited(_catalog.Furniture, profile);
            if (HideoutBuildPolicy.StoresItems(definition) && built >= _catalog.Furniture.MaxPieces)
                return $"Furniture limit reached: {built}/{_catalog.Furniture.MaxPieces}.";
            var count = CountOf(profile, typeId);
            if (count >= definition.MaxCount)
                return $"Limit reached: {count}/{definition.MaxCount}.";
            return string.Empty;
        }

        private string FindMissing(CampaignProfile profile, IEnumerable<KeyValuePair<string, int>> materials)
        {
            var missing = materials
                .Select(m => new { m.Key, m.Value, Owned = ProfileTransaction.CountOwned(profile.HomeInventory, m.Key, _catalog) })
                .Where(m => m.Owned < m.Value).Select(m => $"{ItemName(m.Key)} {m.Owned}/{m.Value}").ToArray();
            return missing.Length > 0 ? "Missing materials: " + string.Join(", ", missing) + "." : string.Empty;
        }

        /// <summary>The price of repairing one barricade, or all of them for a null id.</summary>
        public List<KeyValuePair<string, int>> QuoteRepair(CampaignProfile profile, string furnitureId)
        {
            return Damaged(profile, furnitureId).SelectMany(b =>
                {
                    var definition = _catalog.Furniture.Find(b.TypeId);
                    return HideoutBuildPolicy.RepairCost(_catalog.Furniture, definition, b.Health, HideoutBuildPolicy.MaxHealth(definition, profile));
                })
                .GroupBy(m => m.Key, StringComparer.Ordinal).Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(m => m.Value))).ToList();
        }

        /// <summary>Why the barricade cannot be repaired now, or an empty string. A null id means all of them.</summary>
        public string FindRepairRefusal(CampaignProfile profile, string furnitureId)
        {
            if (profile == null)
                return "No campaign is loaded.";
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return BusyMessage;
            if (furnitureId != null && !Built(profile).Any(b => Same(b.FurnitureId, furnitureId)))
                return "That barricade is no longer there.";
            return Damaged(profile, furnitureId).Count == 0 ? "Nothing to repair." : FindMissing(profile, QuoteRepair(profile, furnitureId));
        }

        /// <summary>One barricade, or all of them for a null id. All or nothing.</summary>
        public TradeResult Repair(string furnitureId)
        {
            var profile = _store.Current;
            var refusal = FindRepairRefusal(profile, furnitureId);
            if (refusal.Length > 0)
                return ProfileTransaction.Fail(profile, refusal);
            var updated = profile.Clone();
            foreach (var material in QuoteRepair(profile, furnitureId))
            {
                if (!ProfileTransaction.TakeOwned(updated.HomeInventory, material.Key, material.Value, _catalog))
                    return ProfileTransaction.Fail(profile, "The materials are no longer there.");
            }
            var damaged = Damaged(updated, furnitureId);
            foreach (var record in damaged)
                record.Health = HideoutBuildPolicy.MaxHealth(_catalog.Furniture.Find(record.TypeId), updated);
            return ProfileTransaction.Commit(_store, profile, updated,
                (damaged.Count == 1 ? HideoutBuildPolicy.LabelOf(_catalog.Furniture, damaged[0]) : damaged.Count + " barricades") + " repaired.");
        }

        private List<HideoutBuiltFurnitureRecord> Damaged(CampaignProfile profile, string furnitureId)
        {
            return HideoutBuildPolicy.Damaged(_catalog.Furniture, profile).Where(b => furnitureId == null || Same(b.FurnitureId, furnitureId)).ToList();
        }

        public int CountOf(CampaignProfile profile, string typeId)
        {
            return Built(profile).Count(b => Same(b.TypeId, typeId));
        }

        public int CountMaterial(CampaignProfile profile, string typeId)
        {
            return ProfileTransaction.CountOwned(profile?.HomeInventory, typeId, _catalog);
        }

        /// <summary>Why the piece cannot be scrapped now, or an empty string.</summary>
        public string FindScrapRefusal(CampaignProfile profile, string furnitureId)
        {
            if (profile == null)
                return "No campaign is loaded.";
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return BusyMessage;
            var record = Built(profile).FirstOrDefault(b => Same(b.FurnitureId, furnitureId));
            if (record == null)
                return "That furniture is no longer there.";
            if (_catalog.Furniture?.Find(record.TypeId)?.Personal ?? false)
                return "Cannot be scrapped.";
            if (HideoutBuildPolicy.IsBed(_catalog.Furniture?.Find(record.TypeId)) && TeamPolicy.FreeBeds(_catalog.Furniture, profile) == 0)
                return "Bed in use.";
            var items = CountStacks(profile, furnitureId);
            return items > 0 ? $"Empty it first: {items} slots in use." : string.Empty;
        }

        public int CountStacks(CampaignProfile profile, string furnitureId)
        {
            return (profile?.HomeInventory?.FurnitureContainers ?? new List<HideoutContainerSnapshot>())
                .Where(c => c != null && Same(c.ContainerId, furnitureId)).Sum(c => InventoryOperations.EnumerateItems(c.Inventory).Count());
        }

        public TradeResult Build(string typeId, float x, float z, float yaw)
        {
            var profile = _store.Current;
            var refusal = FindBuildRefusal(profile, typeId);
            if (refusal.Length > 0)
                return ProfileTransaction.Fail(profile, refusal);
            var definition = _catalog.Furniture.Find(typeId);
            if (!IsFloorFree(definition, x, z, yaw, out var blocked))
                return ProfileTransaction.Fail(profile, blocked);

            var updated = profile.Clone();
            var record = Add(updated, definition, x, z, yaw);
            return record == null ? ProfileTransaction.Fail(profile, "The materials are no longer there.")
                : ProfileTransaction.Commit(_store, profile, updated, HideoutBuildPolicy.LabelOf(_catalog.Furniture, record) + " built.");
        }

        /// <summary>Pays for a piece and puts it up. Null if the materials are short.</summary>
        private HideoutBuiltFurnitureRecord Add(CampaignProfile updated, FurnitureDefinition definition, float x, float z, float yaw)
        {
            updated.Credits -= Math.Max(0, definition.Credits);
            foreach (var material in HideoutBuildPolicy.Materials(definition))
            {
                if (!ProfileTransaction.TakeOwned(updated.HomeInventory, material.Key, material.Value, _catalog))
                    return null;
            }
            var number = HideoutBuildPolicy.NextNumber(updated, definition.TypeId);
            var record = new HideoutBuiltFurnitureRecord
            {
                FurnitureId = HideoutBuildPolicy.MakeId(definition.TypeId, number),
                TypeId = definition.TypeId,
                Number = number,
                WorldX = x,
                WorldZ = z,
                RotationY = yaw,
                Health = HideoutBuildPolicy.MaxHealth(definition, updated)
            };
            updated.Hideout.MovedFurniture.RemoveAll(m => m == null || Same(m.FurnitureId, record.FurnitureId));
            updated.Hideout.BuiltFurniture.Add(record);
            return record;
        }

        /// <summary>
        /// Puts up the furniture every campaign starts with, unless it has had it before. False if there was nothing to do.
        /// </summary>
        public bool PlaceStarters()
        {
            var profile = _store.Current;
            if (profile?.Hideout == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return false;
            var given = profile.Hideout.StartersGiven ?? new List<string>();
            var missing = (_catalog.Furniture?.Starters ?? new List<StarterFurniture>())
                .Where(s => s != null && !given.Contains(s.Key, StringComparer.OrdinalIgnoreCase) && _catalog.Furniture.Find(s.TypeId) != null).ToList();
            if (missing.Count == 0)
                return false;
            var updated = profile.Clone();
            updated.Hideout.StartersGiven = given.ToList();
            foreach (var starter in missing)
            {
                var definition = _catalog.Furniture.Find(starter.TypeId);
                // The first bed for a recruit. Older campaigns with beds of their own do not need it.
                if (HideoutBuildPolicy.IsBed(definition) && !definition.Personal && HideoutBuildPolicy.TeamBeds(_catalog.Furniture, profile).Count > 0)
                {
                    updated.Hideout.StartersGiven.Add(starter.Key);
                    continue;
                }
                var spot = FindSpot(updated, definition, starter.Spots);
                if (spot == null)
                    continue;
                var number = HideoutBuildPolicy.NextNumber(updated, definition.TypeId);
                updated.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord
                {
                    FurnitureId = HideoutBuildPolicy.MakeId(definition.TypeId, number), TypeId = definition.TypeId, Number = number,
                    WorldX = spot[0], WorldZ = spot[1], RotationY = spot[2]
                });
                updated.Hideout.StartersGiven.Add(starter.Key);
            }
            return updated.Hideout.StartersGiven.Count > given.Count && ProfileTransaction.Commit(_store, profile, updated, string.Empty).Success;
        }

        /// <summary>
        /// Walls are seen a little wider than furniture used to keep from them. Whatever stands partly in one comes out, if there is room.
        /// False if there was nothing to do.
        /// </summary>
        public bool FreeFromWalls()
        {
            var profile = _store.Current;
            if (profile?.Hideout == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return false;
            var plan = HideoutStructurePolicy.PlanOf(profile);
            var updated = profile.Clone();
            var moved = false;
            foreach (var record in Built(updated))
            {
                var definition = HideoutBuildPolicy.AsStanding(_catalog.Furniture.Find(record.TypeId), profile);
                if (definition == null || definition.NeedsWall || HideoutBuildPolicy.IsBarricade(definition))
                    continue;
                var dragged = updated.Hideout.MovedFurniture.Find(m => m != null && Same(m.FurnitureId, record.FurnitureId));
                var stand = dragged?.Stand();
                float x = stand?[0] ?? record.WorldX, z = stand?[1] ?? record.WorldZ, yaw = stand?[2] ?? record.RotationY;
                if (HideoutBuildPolicy.FindFloorError(_catalog.Furniture, plan, definition, x, z, yaw) != "WALL")
                    continue;
                var spot = OutOfWall(plan, definition, x, z, yaw);
                if (spot == null)
                    continue;
                moved = true;
                if (dragged != null)
                {
                    dragged.WorldX += spot[0];
                    dragged.WorldZ += spot[1];
                    if (dragged.Spot != null)
                        dragged.Spot = new[] { x + spot[0], z + spot[1], yaw };
                }
                else
                {
                    record.WorldX = x + spot[0];
                    record.WorldZ = z + spot[1];
                }
            }
            return moved && ProfileTransaction.Commit(_store, profile, updated, string.Empty).Success;
        }

        // A new level of a station may be this much larger.
        private const int MostOutOfWall = 32;
        /// <summary>How far from its old place the station of an old campaign may end up.</summary>
        private const int NearHome = 64;
        private const int HomeStep = 4;

        /// <summary>The shortest way out, or null.</summary>
        private int[] OutOfWall(HideoutPlan plan, FurnitureDefinition definition, float x, float z, float yaw)
        {
            return Enumerable.Range(1, MostOutOfWall).SelectMany(d => new[] { new[] { d, 0 }, new[] { -d, 0 }, new[] { 0, d }, new[] { 0, -d }, new[] { d, d }, new[] { d, -d }, new[] { -d, d }, new[] { -d, -d } })
                .FirstOrDefault(d => HideoutBuildPolicy.FindFloorError(_catalog.Furniture, plan, definition, x + d[0], z + d[1], yaw).Length == 0);
        }

        /// <summary>
        /// Stations of upgrades used to stand where the mod had put them. Those of older campaigns stay there and can be moved now.
        /// One without room waits to be placed. The one that is there from the start gets any free place, on every visit until it stands.
        /// False if there was nothing to do.
        /// </summary>
        public bool PlaceOldUpgrades()
        {
            var profile = _store.Current;
            if (profile?.Hideout == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return false;
            var given = profile.Hideout.StartersGiven ?? new List<string>();
            var old = HideoutBuildPolicy.Unplaced(_catalog.Furniture, profile).Where(d => d.FromStart || !given.Contains(HideoutBuildPolicy.UpgradeKey(d.UpgradeId), StringComparer.OrdinalIgnoreCase)).ToList();
            if (old.Count == 0)
                return false;
            var updated = profile.Clone();
            updated.Hideout.StartersGiven = given.ToList();
            var plan = HideoutStructurePolicy.PlanOf(profile);
            var steps = Enumerable.Range(-NearHome / HomeStep, 2 * NearHome / HomeStep + 1).Select(i => i * HomeStep).ToList();
            var around = steps.SelectMany(x => steps.Select(z => new[] { x, z })).OrderBy(d => d[0] * d[0] + d[1] * d[1]).ToList();
            var changed = false;
            foreach (var definition in old)
            {
                var key = HideoutBuildPolicy.UpgradeKey(definition.UpgradeId);
                if (!given.Contains(key, StringComparer.OrdinalIgnoreCase))
                {
                    updated.Hideout.StartersGiven.Add(key);
                    changed = true;
                }
                var home = definition.Home;
                if (home == null || home.Length != 3)
                    continue;
                var obstacles = HideoutStructurePolicy.Obstacles(_catalog.Furniture, updated);
                var free = around.Select(d => new[] { home[0] + d[0], home[1] + d[1], home[2] }).FirstOrDefault(s => IsFree(plan, obstacles, HideoutBuildPolicy.AsStanding(definition, updated), s));
                if (free == null && definition.FromStart)
                    free = FindSpot(updated, HideoutBuildPolicy.AsStanding(definition, updated), null, home);
                if (free == null)
                    continue;
                Add(updated, definition, free[0], free[1], free[2]);
                changed = true;
            }
            return changed && ProfileTransaction.Commit(_store, profile, updated, string.Empty).Success;
        }

        /// <param name="near">Any other place is searched from here on, or from the east without it.</param>
        private float[] FindSpot(CampaignProfile profile, FurnitureDefinition definition, IEnumerable<float[]> wanted, float[] near = null)
        {
            var plan = HideoutStructurePolicy.PlanOf(profile);
            var obstacles = HideoutStructurePolicy.Obstacles(_catalog.Furniture, profile);
            var grid = new HideoutPlanGrid(plan);
            var bounds = HideoutStructurePolicy.WorldBounds(grid, 0f);
            var anywhere = new List<float[]>();
            // From the east, where the house has been empty.
            for (var x = bounds[2] - 32f; x > bounds[0]; x -= 32f)
            {
                for (var z = bounds[1] + 32f; z < bounds[3]; z += 32f)
                {
                    anywhere.Add(new[] { x, z, 0f });
                    anywhere.Add(new[] { x, z, 90f });
                }
            }
            if (near != null)
                anywhere = anywhere.OrderBy(s => (s[0] - near[0]) * (s[0] - near[0]) + (s[1] - near[1]) * (s[1] - near[1])).ToList();
            var spots = (wanted ?? new List<float[]>()).Where(s => s != null && s.Length == 3);
            return definition.NeedsWall
                ? spots.FirstOrDefault(s => HideoutBuildPolicy.HasWallBehind(grid, s[0], s[1], s[2]) && IsFree(plan, obstacles, definition, s))
                : spots.Concat(anywhere).FirstOrDefault(s => IsFree(plan, obstacles, definition, s));
        }

        /// <summary>Whether a piece can stand at [x, z, yaw].</summary>
        private bool IsFree(HideoutPlan plan, List<PlanObstacle> obstacles, FurnitureDefinition definition, float[] spot)
        {
            if (HideoutBuildPolicy.FindFloorError(_catalog.Furniture, plan, definition, spot[0], spot[1], spot[2]).Length > 0)
                return false;
            var body = HideoutBuildPolicy.Around(definition, spot[0], spot[1], spot[2]);
            return !obstacles.Any(o => o.X0 < body.X1 && o.X1 > body.X0 && o.Z0 < body.Z1 && o.Z1 > body.Z0);
        }

        /// <summary>Free of charge, and possible with items inside.</summary>
        public TradeResult Move(string furnitureId, float x, float z, float yaw)
        {
            var profile = _store.Current;
            if (profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : BusyMessage);
            var updated = profile.Clone();
            var record = Built(updated).FirstOrDefault(b => Same(b.FurnitureId, furnitureId));
            if (record == null)
                return ProfileTransaction.Fail(profile, "That furniture is no longer there.");
            if (!IsFloorFree(_catalog.Furniture?.Find(record.TypeId), x, z, yaw, out var blocked))
                return ProfileTransaction.Fail(profile, blocked);
            record.WorldX = x;
            record.WorldZ = z;
            record.RotationY = yaw;
            // Where it was dragged to no longer counts.
            updated.Hideout.MovedFurniture.RemoveAll(m => m == null || Same(m.FurnitureId, furnitureId));
            return ProfileTransaction.Commit(_store, profile, updated, HideoutBuildPolicy.LabelOf(_catalog.Furniture, record) + " moved.");
        }

        /// <summary>Refuses while anything is inside. Refunds without room wait with the other unclaimed items.</summary>
        public TradeResult Scrap(string furnitureId)
        {
            var profile = _store.Current;
            var refusal = FindScrapRefusal(profile, furnitureId);
            if (refusal.Length > 0)
                return ProfileTransaction.Fail(profile, refusal);

            var updated = profile.Clone();
            var record = Built(updated).First(b => Same(b.FurnitureId, furnitureId));
            var waiting = Remove(updated, record);
            return ProfileTransaction.Commit(_store, profile, updated, HideoutBuildPolicy.LabelOf(_catalog.Furniture, record) + " scrapped." + WaitingText(waiting));
        }

        private static string WaitingText(int waiting)
        {
            return waiting > 0 ? $" {waiting} items waiting to be claimed." : string.Empty;
        }

        /// <summary>Takes a piece down and pays the refund. Returns how much of that found no room.</summary>
        private int Remove(CampaignProfile updated, HideoutBuiltFurnitureRecord record)
        {
            var furnitureId = record.FurnitureId;
            updated.Hideout.BuiltFurniture.Remove(record);
            if (Same(updated.Hideout.PlayerBedId, furnitureId))
                updated.Hideout.PlayerBedId = string.Empty;
            updated.Hideout.MovedFurniture.RemoveAll(m => m == null || Same(m.FurnitureId, furnitureId));
            updated.HomeInventory.FurnitureContainers.RemoveAll(c => c == null || Same(c.ContainerId, furnitureId));

            var waiting = 0;
            var refunds = HideoutBuildPolicy.Refund(_catalog.Furniture, record, updated).ToList();
            refunds.AddRange(FarmPolicy.Uprooted(_catalog.Furniture, record));
            foreach (var refund in refunds)
            {
                var item = new SerializedItem { TypeId = refund.Key, Amount = refund.Value, Durability = -1f };
                if (ProfileTransaction.Place(item, _catalog, updated.HomeInventory.Stash, updated.HomeInventory.PlayerInventory) <= 0)
                    continue;
                waiting += item.Amount;
                updated.OverflowItems.Add(item);
            }
            return waiting;
        }

        /// <summary>
        /// Puts a piece of the native furniture somewhere else. Its body comes from the scene, as the catalog does not know it.
        /// </summary>
        public TradeResult MoveNative(string furnitureId, FurnitureDefinition body, float x, float z, float yaw, float floorX, float floorZ)
        {
            var profile = _store.Current;
            if (profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : BusyMessage);
            if (string.IsNullOrEmpty(furnitureId) || HideoutBuildPolicy.IsBuiltId(furnitureId))
                return ProfileTransaction.Fail(profile, "That furniture is no longer there.");
            if (!IsFloorFree(body, floorX, floorZ, yaw, out var blocked))
                return ProfileTransaction.Fail(profile, blocked);
            var updated = profile.Clone();
            updated.Hideout.MovedFurniture.RemoveAll(m => m == null || Same(m.FurnitureId, furnitureId));
            updated.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = furnitureId, WorldX = x, WorldZ = z, RotationY = yaw });
            return ProfileTransaction.Commit(_store, profile, updated, body.DisplayName + " moved.");
        }

        private bool IsFloorFree(FurnitureDefinition definition, float x, float z, float yaw, out string reason)
        {
            var error = HideoutBuildPolicy.FindFloorError(_catalog.Furniture, HideoutStructurePolicy.PlanOf(_store.Current),
                HideoutBuildPolicy.AsStanding(definition, _store.Current), x, z, yaw,
                HideoutMessPolicy.Reserved(_store.Current));
            reason = "Blocked: " + error + ".";
            return error.Length == 0;
        }

        private string ItemName(string typeId)
        {
            return _catalog.FindItem(typeId)?.DisplayName ?? typeId;
        }

        private static List<HideoutBuiltFurnitureRecord> Built(CampaignProfile profile)
        {
            return (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>()).Where(b => b != null).ToList();
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
