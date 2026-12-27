using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>A door or window of the house: how much it takes, and what watches it.</summary>
    public sealed class DefenseOpening
    {
        public string Id { get; set; } = string.Empty;
        public bool IsDoor { get; set; }
        public bool Vertical { get; set; }
        /// <summary>The middle of it.</summary>
        public float X { get; set; }
        public float Z { get; set; }
        /// <summary>One step to the outside. Zero for a door between two rooms.</summary>
        public float OutX { get; set; }
        public float OutZ { get; set; }
        public bool IsInside => OutX == 0f && OutZ == 0f;
        public HideoutFortificationRecord Record { get; set; }
        public int MaxBarricadeHealth { get; set; }
        /// <summary>Men whose post has it in view, from either side.</summary>
        public int Men { get; set; }
        public int Traps { get; set; }
        public int Cameras { get; set; }

        /// <summary>Nothing stands in the way of whoever comes.</summary>
        public bool IsOpen => IsDoor ? Record.DoorDestroyed : !Record.Barricaded;

        public bool IsDamaged => !Record.DoorDestroyed
            && (Record.Barricaded && Record.BarricadeHealth < MaxBarricadeHealth || IsDoor && Record.DoorHealth < Record.MaxDoorHealth);

        public bool IsCovered => Men + Traps > 0;

        /// <summary>All that has to be broken down.</summary>
        public int Health => (IsDoor && !Record.DoorDestroyed ? Record.DoorHealth : 0) + (Record.Barricaded ? Record.BarricadeHealth : 0);

        public int MaxHealth => (IsDoor && !Record.DoorDestroyed ? Record.MaxDoorHealth : 0) + (Record.Barricaded ? MaxBarricadeHealth : 0);
    }

    public enum DefenseWork
    {
        None,
        Rebuild,
        Repair,
        Barricade
    }

    public static class HideoutDefensePolicy
    {
        public const float TrapReach = 150f;
        public const float PostReach = 600f;
        public const float TrapGap = 40f;
        private const float TrapWallGap = 36f;
        /// <summary>How far before and behind an opening its two sides are looked at.</summary>
        private const float Outside = 90f;
        private const float Inside = 60f;
        private const float CameraClear = 20f;

        /// <summary>The ways in, with what they are worth now.</summary>
        /// <param name="inside">Also the doors between the rooms.</param>
        public static List<DefenseOpening> Openings(FurnitureCatalogConfig config, CampaignProfile profile, bool inside = false)
        {
            var hideout = profile?.Hideout;
            var result = new List<DefenseOpening>();
            if (hideout == null)
                return result;
            var grid = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile));
            var multiplier = Multiplier(profile);
            var sides = grid.PerimeterSides();
            foreach (var side in inside ? sides.Concat(grid.Openings.Where(o => !sides.Exists(s => ReferenceEquals(s.Key, o))).Select(o => new KeyValuePair<HideoutPlanOpening, int>(o, 0))) : sides)
            {
                var opening = side.Key;
                var id = HideoutPlanGeometry.FixtureId(opening);
                var record = HideoutFortificationCatalog.ResolveEffective(hideout, id, multiplier);
                if (record == null)
                    continue;
                float across = HideoutPlanGrid.ToWorld(opening.Line), along = HideoutPlanGrid.ToWorld(opening.Start) + HideoutPlanGrid.OpeningEdges * HideoutPlanGrid.CellSize / 2f;
                result.Add(new DefenseOpening
                {
                    Id = id,
                    IsDoor = opening.Kind != HideoutPlanOpening.KindWindow,
                    Vertical = opening.Vertical,
                    X = opening.Vertical ? across : along,
                    Z = opening.Vertical ? along : across,
                    OutX = opening.Vertical ? side.Value : 0f,
                    OutZ = opening.Vertical ? 0f : side.Value,
                    Record = record,
                    MaxBarricadeHealth = HideoutFortificationCatalog.ComputeMaxBarricadeHealth(record.Kind, multiplier)
                });
            }

            bool IsShut(HideoutPlanOpening opening)
            {
                if (opening.Kind != HideoutPlanOpening.KindWindow)
                    return !(HideoutFortificationCatalog.ResolveEffective(hideout, HideoutPlanGeometry.FixtureId(opening), multiplier)?.DoorDestroyed ?? false);
                return HideoutFortificationCatalog.ResolveEffective(hideout, HideoutPlanGeometry.FixtureId(opening), multiplier)?.Barricaded ?? false;
            }
            var shut = new HashSet<HideoutPlanOpening>(grid.Openings.Where(IsShut));
            var posts = TeamPolicy.Members(profile).Where(m => !TripPolicy.IsAway(m)).Select(m => TeamPolicy.StationOf(config, profile, m)).Where(s => s != null).ToList();
            var cameras = (hideout.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
                .Where(b => b != null && HideoutBuildPolicy.IsDevice(config?.Find(b.TypeId), FurnitureDefinition.DeviceCamera)).ToList();
            var traps = (hideout.PlacedTraps ?? new List<HideoutTrapRecord>()).Where(t => t != null && !t.Triggered).ToList();
            var rangeMult = new OvenPerkService().ResolveModifiers(profile).SecurityDeviceRangeMultiplier;
            foreach (var o in result)
            {
                float outX = o.X + o.OutX * Outside, outZ = o.Z + o.OutZ * Outside, inX = o.X - o.OutX * Inside, inZ = o.Z - o.OutZ * Inside;
                o.Men = posts.Count(p => Distance(p.X, p.Z, o.X, o.Z) <= PostReach
                    && (CanSee(grid, p.X, p.Z, outX, outZ, shut.Contains) || CanSee(grid, p.X, p.Z, inX, inZ, shut.Contains)));
                o.Traps = traps.Count(t => Distance(t.WorldX, t.WorldZ, o.X, o.Z) <= TrapReach);
                o.Cameras = cameras.Count(c =>
                {
                    // It hangs on the wall itself.
                    var turn = c.RotationY * Math.PI / 180.0;
                    float x = c.WorldX - (float)Math.Sin(turn) * CameraClear, z = c.WorldZ - (float)Math.Cos(turn) * CameraClear;
                    return HideoutBuildPolicy.IsInView(config.Find(c.TypeId), c.WorldX, c.WorldZ, c.RotationY, outX, outZ, rangeMult) && CanSee(grid, x, z, outX, outZ, shut.Contains);
                });
            }
            return result.OrderByDescending(o => o.Z).ThenBy(o => o.X).ToList();
        }

        /// <summary>Whether no wall and no shut door or window lies between two spots.</summary>
        public static bool CanSee(HideoutPlanGrid grid, float x, float z, float toX, float toZ, Func<HideoutPlanOpening, bool> isShut)
        {
            return !Crosses(grid, true, x, z, toX, toZ, isShut) && !Crosses(grid, false, z, x, toZ, toX, isShut);
        }

        private static bool Crosses(HideoutPlanGrid grid, bool vertical, float from, float beside, float to, float toBeside, Func<HideoutPlanOpening, bool> isShut)
        {
            if (from > to)
                return Crosses(grid, vertical, to, toBeside, from, beside, isShut);
            for (var line = HideoutPlanGrid.ToCell(from) + 1; line <= HideoutPlanGrid.ToCell(to); line++)
            {
                var part = (HideoutPlanGrid.ToWorld(line) - from) / (to - from);
                var at = HideoutPlanGrid.ToCell(beside + (toBeside - beside) * part);
                if (!grid.HasWall(vertical, line, at))
                    continue;
                var opening = grid.OpeningAt(vertical, line, at);
                if (opening == null || isShut(opening))
                    return true;
            }
            return false;
        }

        /// <summary>What would be done to it next, and for what.</summary>
        public static DefenseWork NextWork(DefenseOpening opening)
        {
            return opening == null ? DefenseWork.None : opening.IsDoor && opening.Record.DoorDestroyed ? DefenseWork.Rebuild
                : opening.IsDamaged ? DefenseWork.Repair : opening.Record.Barricaded ? DefenseWork.None : DefenseWork.Barricade;
        }

        public static List<KeyValuePair<string, int>> Price(DefenseWork work)
        {
            var wood = work == DefenseWork.Rebuild ? HideoutFortificationCatalog.RebuildDoorWoodCost : work == DefenseWork.Repair ? HideoutFortificationCatalog.RepairWoodCost
                : work == DefenseWork.Barricade ? HideoutFortificationCatalog.BarricadeWoodCost : 0;
            var nails = work == DefenseWork.Rebuild ? HideoutFortificationCatalog.RebuildDoorNailCost : work == DefenseWork.Repair ? HideoutFortificationCatalog.RepairNailCost
                : work == DefenseWork.Barricade ? HideoutFortificationCatalog.BarricadeNailCost : 0;
            return Materials(wood, nails);
        }

        /// <summary>What comes back for a barricade, or null if it was there from the start.</summary>
        public static List<KeyValuePair<string, int>> Refund(DefenseOpening opening)
        {
            if (opening?.Record == null || !opening.Record.Barricaded || !opening.Record.BarricadePlayerBuilt)
                return null;
            HideoutFortificationCatalog.GetDismantleRefund(opening.Record.Kind, opening.Record.BarricadeHealth, opening.MaxBarricadeHealth, out var wood, out var nails);
            return Materials(wood, nails);
        }

        internal static List<KeyValuePair<string, int>> Materials(int wood, int nails)
        {
            return new List<KeyValuePair<string, int>>
            {
                new KeyValuePair<string, int>(HideoutFortificationCatalog.WoodTypeId, wood),
                new KeyValuePair<string, int>(HideoutFortificationCatalog.NailTypeId, nails)
            }.Where(m => m.Value > 0).ToList();
        }

        /// <summary>Why a trap cannot lie there, or an empty string. The one with the id may be moved a little.</summary>
        public static string FindTrapRefusal(FurnitureCatalogConfig config, CampaignProfile profile, float x, float z, string movedId = null)
        {
            var limit = HideoutPlanGrid.ToWorld(Math.Min(config?.Structure?.MaxLine ?? HideoutPlanGrid.HardLimit, HideoutPlanGrid.HardLimit));
            if (float.IsNaN(x + z) || Math.Abs(x) > limit || Math.Abs(z) > limit)
                return "OUT OF REACH";
            var grid = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile));
            if (OnWall(grid, true, x, z) || OnWall(grid, false, z, x))
                return "WALL IN THE WAY";
            return (profile?.Hideout?.PlacedTraps ?? new List<HideoutTrapRecord>()).Exists(t => t != null && t.TrapId != movedId && Distance(t.WorldX, t.WorldZ, x, z) < TrapGap)
                ? "TRAP IN THE WAY" : string.Empty;
        }

        private static bool OnWall(HideoutPlanGrid grid, bool vertical, float across, float along)
        {
            var line = HideoutPlanGrid.ToLine(across);
            return Math.Abs(HideoutPlanGrid.ToWorld(line) - across) < TrapWallGap && grid.HasWall(vertical, line, HideoutPlanGrid.ToCell(along));
        }

        internal static float Multiplier(CampaignProfile profile)
        {
            return new OvenPerkService().ResolveModifiers(profile).BarricadeHpMultiplier;
        }

        private static double Distance(float x, float z, float toX, float toZ)
        {
            return Math.Sqrt((x - toX) * (x - toX) + (z - toZ) * (z - toZ));
        }
    }

    /// <summary>Boards up doors and windows and lays traps from the builder. The same prices as by hand.</summary>
    public sealed class HideoutDefenseService
    {
        private const string Busy = "Building is closed while a raid or siege is unresolved.";

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public HideoutDefenseService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        /// <summary>
        /// Works on as many openings as there are materials for, the open ones first: doors are rebuilt, windows boarded up,
        /// and damage is repaired. Doors that still stand are not boarded up, as the player needs a way out.
        /// </summary>
        public List<KeyValuePair<DefenseOpening, DefenseWork>> PlanAll(CampaignProfile profile, out int needed)
        {
            var wanted = HideoutDefensePolicy.Openings(_catalog.Furniture, profile).Select(o => new KeyValuePair<DefenseOpening, DefenseWork>(o, HideoutDefensePolicy.NextWork(o)))
                .Where(w => w.Value != DefenseWork.None && !(w.Value == DefenseWork.Barricade && w.Key.IsDoor)).OrderByDescending(w => w.Key.IsOpen).ToList();
            needed = wanted.Count;
            var wood = Owned(profile, HideoutFortificationCatalog.WoodTypeId);
            var nails = Owned(profile, HideoutFortificationCatalog.NailTypeId);
            return wanted.TakeWhile(w =>
            {
                foreach (var m in HideoutDefensePolicy.Price(w.Value))
                {
                    if (m.Key == HideoutFortificationCatalog.WoodTypeId)
                        wood -= m.Value;
                    else
                        nails -= m.Value;
                }
                return wood >= 0 && nails >= 0;
            }).ToList();
        }

        public static List<KeyValuePair<string, int>> Total(IEnumerable<KeyValuePair<DefenseOpening, DefenseWork>> works)
        {
            return works.SelectMany(w => HideoutDefensePolicy.Price(w.Value)).GroupBy(m => m.Key).Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(m => m.Value))).ToList();
        }

        public TradeResult SealAll()
        {
            return Change((profile, updated) =>
            {
                var works = PlanAll(profile, out var needed);
                if (works.Count == 0)
                    return needed == 0 ? "Nothing to seal." : "Missing materials.";
                foreach (var work in works)
                    Work(updated, work.Key, work.Value);
                return Pay(updated, Total(works));
            }, "Sealed.");
        }

        /// <summary>The next thing that it needs: a new door, repairs, or boards.</summary>
        public TradeResult Fix(string fixtureId)
        {
            return Change((profile, updated) =>
            {
                var opening = Find(profile, fixtureId);
                var work = HideoutDefensePolicy.NextWork(opening);
                if (work == DefenseWork.None)
                    return "Nothing to do there.";
                Work(updated, opening, work);
                return Pay(updated, HideoutDefensePolicy.Price(work));
            }, "Done.");
        }

        public TradeResult Unseal(string fixtureId)
        {
            return Change((profile, updated) =>
            {
                var opening = Find(profile, fixtureId);
                if (opening == null || !opening.Record.Barricaded)
                    return "There is no barricade to dismantle.";
                foreach (var m in HideoutDefensePolicy.Refund(opening) ?? new List<KeyValuePair<string, int>>())
                    Give(updated, m.Key, m.Value);
                var record = opening.Record.Clone();
                record.Barricaded = record.BarricadePlayerBuilt = false;
                record.BarricadeHealth = 0;
                Save(updated, record);
                return string.Empty;
            }, "Barricade dismantled.");
        }

        public int CountTraps(CampaignProfile profile, string typeId)
        {
            return Owned(profile, typeId);
        }

        /// <summary>Why none of this kind can be laid now, or an empty string.</summary>
        public string FindTrapRefusal(CampaignProfile profile, string typeId)
        {
            if (profile?.Hideout == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return Busy;
            if (!HideoutFortificationCatalog.IsSupportedTrapType(typeId))
                return "That is not a trap.";
            if ((profile.Hideout.PlacedTraps?.Count ?? 0) >= HideoutFortificationCatalog.MaxPlacedTraps)
                return "TRAPS " + HideoutFortificationCatalog.MaxPlacedTraps + "/" + HideoutFortificationCatalog.MaxPlacedTraps;
            return Owned(profile, typeId) == 0 ? "NONE OWNED" : string.Empty;
        }

        public TradeResult PlaceTrap(string typeId, float x, float y, float z, float yaw)
        {
            return Change((profile, updated) =>
            {
                var refusal = FindTrapRefusal(profile, typeId);
                if (refusal.Length == 0)
                    refusal = HideoutDefensePolicy.FindTrapRefusal(_catalog.Furniture, profile, x, z);
                if (refusal.Length > 0)
                    return refusal;
                if (ProfileTransaction.TakeOne(updated.HomeInventory, typeId, _catalog) == null)
                    return "NONE OWNED";
                updated.Hideout.PlacedTraps = updated.Hideout.PlacedTraps ?? new List<HideoutTrapRecord>();
                updated.Hideout.PlacedTraps.Add(new HideoutTrapRecord { TypeId = typeId, WorldX = x, WorldY = y, WorldZ = z, RotationY = yaw });
                return string.Empty;
            }, "Trap placed.");
        }

        public TradeResult MoveTrap(string trapId, float x, float z, float yaw)
        {
            return Change((profile, updated) =>
            {
                var trap = updated.Hideout.PlacedTraps?.Find(t => t != null && t.TrapId == trapId);
                if (trap == null)
                    return "That trap is no longer there.";
                var refusal = HideoutDefensePolicy.FindTrapRefusal(_catalog.Furniture, profile, x, z, trapId);
                trap.WorldX = x;
                trap.WorldZ = z;
                trap.RotationY = yaw;
                return refusal;
            }, "Trap moved.");
        }

        /// <summary>A trap that is still set goes back into the stash. A sprung one leaves scrap.</summary>
        public TradeResult RemoveTrap(string trapId)
        {
            return Change((profile, updated) =>
            {
                var trap = updated.Hideout.PlacedTraps?.Find(t => t != null && t.TrapId == trapId);
                if (trap == null)
                    return "That trap is no longer there.";
                updated.Hideout.PlacedTraps.Remove(trap);
                if (!trap.Triggered)
                    Give(updated, trap.TypeId, 1);
                else if (trap.TypeId == HideoutFortificationCatalog.TrapBearTrap)
                    Give(updated, HideoutFortificationCatalog.ScrapTypeId, 1);
                return string.Empty;
            }, "Trap removed.");
        }

        private DefenseOpening Find(CampaignProfile profile, string fixtureId)
        {
            return HideoutDefensePolicy.Openings(_catalog.Furniture, profile, true).Find(o => o.Id == fixtureId);
        }

        private int Owned(CampaignProfile profile, string typeId)
        {
            return ProfileTransaction.CountOwned(profile?.HomeInventory, typeId, _catalog);
        }

        private static void Work(CampaignProfile updated, DefenseOpening opening, DefenseWork work)
        {
            var record = opening.Record.Clone();
            if (work == DefenseWork.Rebuild)
            {
                record.DoorDestroyed = record.Barricaded = record.BarricadePlayerBuilt = false;
                record.BarricadeHealth = 0;
                record.MaxDoorHealth = record.MaxDoorHealth > 0 ? record.MaxDoorHealth : HideoutFortificationCatalog.DefaultDoorHealth;
            }
            if (work == DefenseWork.Barricade)
                record.Barricaded = record.BarricadePlayerBuilt = true;
            if (record.Barricaded)
                record.BarricadeHealth = record.MaxBarricadeHealth = opening.MaxBarricadeHealth;
            if (opening.IsDoor && work != DefenseWork.Barricade)
                record.DoorHealth = record.MaxDoorHealth;
            Save(updated, record);
        }

        private static void Save(CampaignProfile updated, HideoutFortificationRecord record)
        {
            var records = updated.Hideout.Fortifications = updated.Hideout.Fortifications ?? new List<HideoutFortificationRecord>();
            records.RemoveAll(r => r == null || r.FixtureId == record.FixtureId);
            records.Add(record);
        }

        private string Pay(CampaignProfile updated, List<KeyValuePair<string, int>> materials)
        {
            return materials.All(m => ProfileTransaction.TakeOwned(updated.HomeInventory, m.Key, m.Value, _catalog)) ? string.Empty : "Missing materials.";
        }

        private void Give(CampaignProfile updated, string typeId, int amount)
        {
            TeamService.Store(updated, new SerializedItem { TypeId = typeId, Amount = amount, Durability = -1f }, _catalog);
        }

        /// <summary>The change returns why it cannot be made, or an empty string.</summary>
        private TradeResult Change(Func<CampaignProfile, CampaignProfile, string> change, string message)
        {
            var profile = _store.Current;
            if (profile?.Hideout == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, Busy);
            var updated = profile.Clone();
            var refusal = change(profile, updated);
            return refusal.Length > 0 ? ProfileTransaction.Fail(profile, refusal) : ProfileTransaction.Commit(_store, profile, updated, message);
        }
    }
}
