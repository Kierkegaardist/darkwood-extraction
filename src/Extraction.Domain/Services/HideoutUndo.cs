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
    /// <summary>
    /// Takes back what was built, moved or scrapped, the last thing first and at full price. Rooms and walls keep steps of
    /// their own in the structure service, so this one only remembers when it was their turn.
    /// </summary>
    public sealed class HideoutUndoService
    {
        private sealed class Step
        {
            public bool IsStructure;
            /// <summary>Furniture before and after. Both are null for rooms and walls that came without any.</summary>
            public List<HideoutBuiltFurnitureRecord> Before;
            public List<HideoutBuiltFurnitureRecord> After;
            public List<HideoutFurniturePlacementRecord> MovedBefore;
            public List<HideoutFurniturePlacementRecord> MovedAfter;
            /// <summary>Paid is above zero, received is below.</summary>
            public Dictionary<string, int> Materials;
            public int Credits;
            /// <summary>The player's own bed, if it was taken down.</summary>
            public string PlayerBedId = string.Empty;
            /// <summary>Doors, windows and traps before and after, or null.</summary>
            public Defense DefenseBefore;
            public Defense DefenseAfter;
        }

        private sealed class Defense
        {
            public List<HideoutFortificationRecord> Fixtures;
            public List<HideoutTrapRecord> Traps;

            public static Defense Of(CampaignProfile profile)
            {
                return new Defense
                {
                    Fixtures = (profile.Hideout.Fortifications ?? new List<HideoutFortificationRecord>()).Where(f => f != null).Select(f => f.Clone()).ToList(),
                    Traps = (profile.Hideout.PlacedTraps ?? new List<HideoutTrapRecord>()).Where(t => t != null).Select(t => t.Clone()).ToList()
                };
            }

            public bool Same(Defense other)
            {
                return Fixtures.Count == other.Fixtures.Count && Traps.Count == other.Traps.Count
                    && Fixtures.All(a => other.Fixtures.Exists(b => a.FixtureId == b.FixtureId && a.Barricaded == b.Barricaded && a.BarricadeHealth == b.BarricadeHealth
                        && a.DoorDestroyed == b.DoorDestroyed && a.DoorHealth == b.DoorHealth))
                    && Traps.All(a => other.Traps.Exists(b => a.TrapId == b.TrapId && a.Triggered == b.Triggered && a.WorldX.Equals(b.WorldX) && a.WorldZ.Equals(b.WorldZ)
                        && a.RotationY.Equals(b.RotationY)));
            }
        }

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;
        private readonly HideoutStructureService _structure;
        private readonly HideoutBuildService _building;
        private readonly List<Step> _steps = new List<Step>();

        public HideoutUndoService(ICampaignStore store, ContentCatalog catalog, HideoutStructureService structure, HideoutBuildService building)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _structure = structure ?? throw new ArgumentNullException(nameof(structure));
            _building = building ?? throw new ArgumentNullException(nameof(building));
        }

        /// <summary>After every action of the builder that went through, except for undoing.</summary>
        public void Note(CampaignProfile before, CampaignProfile after)
        {
            if (before?.Hideout == null || after?.Hideout == null)
                return;
            var step = new Step { IsStructure = !HideoutStructureService.SamePlan(HideoutStructurePolicy.PlanOf(before), HideoutStructurePolicy.PlanOf(after)) };
            var isSame = SameSpots(Copy(before.Hideout.BuiltFurniture), after.Hideout.BuiltFurniture) && SameMoves(CopyMoved(before), CopyMoved(after));
            if (isSame && !step.IsStructure)
            {
                step.DefenseBefore = Defense.Of(before);
                step.DefenseAfter = Defense.Of(after);
                if (step.DefenseBefore.Same(step.DefenseAfter))
                    return;
                // Nothing else changes hands with it.
                step.Materials = new[] { HideoutFortificationCatalog.WoodTypeId, HideoutFortificationCatalog.NailTypeId, HideoutFortificationCatalog.ScrapTypeId }
                    .Concat(HideoutFortificationCatalog.SupportedTrapTypes)
                    .ToDictionary(t => t, t => ProfileTransaction.CountOwned(before.HomeInventory, t, _catalog) - ProfileTransaction.CountOwned(after.HomeInventory, t, _catalog));
            }
            if (!isSame)
            {
                step.Before = Copy(before.Hideout.BuiltFurniture);
                step.After = Copy(after.Hideout.BuiltFurniture);
                step.MovedBefore = CopyMoved(before);
                step.MovedAfter = CopyMoved(after);
                step.Credits = before.Credits - after.Credits;
                step.Materials = new Dictionary<string, int>(StringComparer.Ordinal);
                // By the price and not by the stock, as part of it may wait with the unclaimed items.
                foreach (var gone in step.Before.Where(b => step.After.All(a => a.FurnitureId != b.FurnitureId)))
                {
                    Add(step.Materials, HideoutBuildPolicy.Refund(_catalog.Furniture, gone, before).Concat(FarmPolicy.Uprooted(_catalog.Furniture, gone)), -1);
                    if (gone.FurnitureId == before.Hideout.PlayerBedId)
                        step.PlayerBedId = gone.FurnitureId;
                }
                foreach (var added in step.After.Where(a => step.Before.All(b => b.FurnitureId != a.FurnitureId)))
                    Add(step.Materials, HideoutBuildPolicy.Materials(_catalog.Furniture.Find(added.TypeId)), 1);
            }
            _steps.Add(step);
            if (_steps.Count > HideoutStructureService.MaxUndo)
                _steps.RemoveAt(0);
        }

        private static void Add(Dictionary<string, int> total, IEnumerable<KeyValuePair<string, int>> materials, int sign)
        {
            foreach (var m in materials)
                total[m.Key] = (total.TryGetValue(m.Key, out var had) ? had : 0) + sign * m.Value;
        }

        /// <summary>How many steps can be taken back. All are forgotten once the house is not what they left behind.</summary>
        public int Count(CampaignProfile profile)
        {
            if (_steps.Count == 0)
                return 0;
            // Damage in a siege, or work by hand.
            var defense = _steps.FindLast(s => s.DefenseAfter != null);
            if (defense != null && profile?.Hideout != null && !defense.DefenseAfter.Same(Defense.Of(profile)))
                _steps.RemoveAll(s => s.DefenseAfter != null);
            if (_steps.Count == 0)
                return 0;
            var last = _steps.FindLast(s => s.After != null);
            if (profile?.Hideout == null || _structure.CountUndo(profile) < _steps.Count(s => s.IsStructure) || last != null && !SameSpots(last.After, profile.Hideout.BuiltFurniture))
                _steps.Clear();
            return _steps.Count;
        }

        /// <summary>What an undo would change: rooms and walls, or furniture.</summary>
        public bool IsStructureNext(CampaignProfile profile)
        {
            return Count(profile) > 0 && _steps[_steps.Count - 1].IsStructure;
        }

        public TradeResult Undo(IEnumerable<PlanObstacle> scenery = null)
        {
            var profile = _store.Current;
            if (profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : "Building is closed while a raid or siege is unresolved.");
            if (Count(profile) == 0)
                return ProfileTransaction.Fail(profile, "Nothing to undo.");
            var step = _steps[_steps.Count - 1];
            var result = step.IsStructure ? _structure.Undo(scenery, updated => step.After == null ? string.Empty : Restore(profile, updated, step)) : Restore(profile, step);
            if (result.Success)
                _steps.RemoveAt(_steps.Count - 1);
            return result;
        }

        private TradeResult Restore(CampaignProfile profile, Step step)
        {
            var updated = profile.Clone();
            var error = step.DefenseBefore != null ? RestoreDefense(profile, updated, step) : Restore(profile, updated, step);
            return error.Length > 0 ? ProfileTransaction.Fail(profile, error) : ProfileTransaction.Commit(_store, profile, updated, "Undone.");
        }

        /// <summary>The step built, scrapped or moved it.</summary>
        private static bool IsOfStep(Step step, string furnitureId)
        {
            HideoutBuiltFurnitureRecord was = step.Before.Find(b => b.FurnitureId == furnitureId), now = step.After.Find(b => b.FurnitureId == furnitureId);
            if (was == null != (now == null) || was != null && !SameSpot(was, now))
                return true;
            return !SameMoves(step.MovedBefore.FindAll(m => m.FurnitureId == furnitureId), step.MovedAfter.FindAll(m => m.FurnitureId == furnitureId));
        }

        private string RestoreDefense(CampaignProfile profile, CampaignProfile updated, Step step)
        {
            updated.Hideout.Fortifications = step.DefenseBefore.Fixtures.Select(f => f.Clone()).ToList();
            updated.Hideout.PlacedTraps = step.DefenseBefore.Traps.Select(t => t.Clone()).ToList();
            return Settle(profile, updated, step);
        }

        /// <summary>Returns why it cannot go back, or an empty string.</summary>
        private string Restore(CampaignProfile profile, CampaignProfile updated, Step step)
        {
            var refusal = _building.FindScrapRefusal(profile, step.After.Where(a => step.Before.All(b => b.FurnitureId != a.FurnitureId))
                // It then waits to be placed again.
                .Where(a => !HideoutBuildPolicy.IsUpgrade(_catalog.Furniture.Find(a.TypeId))).Select(a => a.FurnitureId));
            if (refusal.Length > 0)
                return refusal;
            // Damage since then stays.
            foreach (var record in step.Before)
            {
                var now = profile.Hideout.BuiltFurniture.Find(b => b != null && b.FurnitureId == record.FurnitureId);
                if (now != null)
                    record.Health = now.Health;
            }
            updated.Hideout.BuiltFurniture = Copy(step.Before);
            // He may have picked another one since.
            if (updated.Hideout.BuiltFurniture.All(b => b.FurnitureId != updated.Hideout.PlayerBedId))
                updated.Hideout.PlayerBedId = step.PlayerBedId;
            // What was dragged or pushed since then, and has nothing to do with this step, stays where it is.
            updated.Hideout.MovedFurniture = CopyMoved(profile).Where(m => !IsOfStep(step, m.FurnitureId))
                .Concat(step.MovedBefore.Where(m => IsOfStep(step, m.FurnitureId)).Select(m => m.Clone())).ToList();
            updated.HomeInventory.FurnitureContainers.RemoveAll(c => c == null || step.After.Any(a => a.FurnitureId == c.ContainerId)
                && step.Before.All(b => b.FurnitureId != c.ContainerId));

            // What is back or has gone back must still have its place.
            foreach (var record in step.Before.Where(b => !step.After.Any(a => a.FurnitureId == b.FurnitureId && SameSpot(a, b))))
            {
                var definition = HideoutBuildPolicy.AsStanding(_catalog.Furniture.Find(record.TypeId), profile);
                var error = HideoutBuildPolicy.FindFloorError(_catalog.Furniture, HideoutStructurePolicy.PlanOf(profile), definition, record.WorldX, record.WorldZ, record.RotationY,
                    HideoutMessPolicy.Reserved(profile));
                if (error.Length > 0)
                    return "Blocked: " + error + ".";
            }

            return Settle(profile, updated, step);
        }

        /// <summary>Gives back what was paid and takes back what was received.</summary>
        private string Settle(CampaignProfile profile, CampaignProfile updated, Step step)
        {
            updated.Credits += step.Credits;
            var missing = step.Materials.Where(m => m.Value < 0)
                .Select(m => new { m.Key, Value = -m.Value, Owned = ProfileTransaction.CountOwned(profile.HomeInventory, m.Key, _catalog) })
                .Where(m => m.Owned < m.Value).Select(m => (_catalog.FindItem(m.Key)?.DisplayName ?? m.Key) + " " + m.Owned + "/" + m.Value).ToArray();
            if (missing.Length > 0 || updated.Credits < 0)
                return missing.Length > 0 ? "Missing materials: " + string.Join(", ", missing) + "." : "Not enough credits.";
            foreach (var material in step.Materials)
            {
                if (material.Value < 0)
                {
                    if (!ProfileTransaction.TakeOwned(updated.HomeInventory, material.Key, -material.Value, _catalog))
                        return "The materials are no longer there.";
                    continue;
                }
                if (material.Value == 0)
                    continue;
                TeamService.Store(updated, new SerializedItem { TypeId = material.Key, Amount = material.Value, Durability = -1f }, _catalog);
            }
            return string.Empty;
        }

        private static List<HideoutBuiltFurnitureRecord> Copy(IEnumerable<HideoutBuiltFurnitureRecord> records)
        {
            return (records ?? new List<HideoutBuiltFurnitureRecord>()).Where(b => b != null).Select(b => b.Clone()).ToList();
        }

        private static List<HideoutFurniturePlacementRecord> CopyMoved(CampaignProfile profile)
        {
            return (profile.Hideout.MovedFurniture ?? new List<HideoutFurniturePlacementRecord>()).Where(m => m != null).Select(m => m.Clone()).ToList();
        }

        private static bool SameSpot(HideoutBuiltFurnitureRecord a, HideoutBuiltFurnitureRecord b)
        {
            return a.WorldX.Equals(b.WorldX) && a.WorldZ.Equals(b.WorldZ) && a.RotationY.Equals(b.RotationY);
        }

        private static bool SameSpots(List<HideoutBuiltFurnitureRecord> a, List<HideoutBuiltFurnitureRecord> b)
        {
            return a.Count == (b?.Count ?? 0) && a.All(one => b.Exists(other => other != null && other.FurnitureId == one.FurnitureId && SameSpot(one, other)
                && (other.CropTypeId ?? string.Empty) == (one.CropTypeId ?? string.Empty) && other.CropAge == one.CropAge));
        }

        private static bool SameMoves(List<HideoutFurniturePlacementRecord> a, List<HideoutFurniturePlacementRecord> b)
        {
            return a.Count == b.Count && a.All(one => b.Exists(other => other.FurnitureId == one.FurnitureId && other.WorldX.Equals(one.WorldX)
                && other.WorldZ.Equals(one.WorldZ) && other.RotationY.Equals(one.RotationY)));
        }
    }
}
