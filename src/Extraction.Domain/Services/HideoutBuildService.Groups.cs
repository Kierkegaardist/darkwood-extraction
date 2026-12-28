using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Where one piece of a group goes.</summary>
    public sealed class GroupSpot
    {
        /// <summary>The piece to move. Not used for copies.</summary>
        public string FurnitureId { get; set; } = string.Empty;
        /// <summary>The type to copy. Not used for moves.</summary>
        public string TypeId { get; set; } = string.Empty;
        /// <summary>Only for furniture that came with the house, which the catalog does not know.</summary>
        public FurnitureDefinition Body { get; set; }
        /// <summary>The middle of the body.</summary>
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        /// <summary>Of the object itself, for furniture that came with the house.</summary>
        public float ObjectX { get; set; }
        public float ObjectZ { get; set; }
    }

    /// <summary>Several pieces at once: all of them or none, and one step to undo.</summary>
    public sealed partial class HideoutBuildService
    {
        public TradeResult MoveGroup(IEnumerable<GroupSpot> spots)
        {
            var profile = _store.Current;
            var group = (spots ?? new List<GroupSpot>()).Where(s => s != null).ToList();
            if (profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : BusyMessage);
            if (group.Count == 0 || group.Select(s => s.FurnitureId).Distinct(StringComparer.OrdinalIgnoreCase).Count() < group.Count)
                return ProfileTransaction.Fail(profile, "Nothing to move.");
            var updated = profile.Clone();
            foreach (var spot in group)
            {
                var record = Built(updated).FirstOrDefault(b => Same(b.FurnitureId, spot.FurnitureId));
                var native = record == null && spot.Body != null && !string.IsNullOrEmpty(spot.FurnitureId) && !HideoutBuildPolicy.IsBuiltId(spot.FurnitureId);
                if (record == null && !native)
                    return ProfileTransaction.Fail(profile, "That furniture is no longer there.");
                if (!IsFloorFree(native ? spot.Body : _catalog.Furniture?.Find(record.TypeId), spot.X, spot.Z, spot.Yaw, out var blocked))
                    return ProfileTransaction.Fail(profile, blocked);
                updated.Hideout.MovedFurniture.RemoveAll(m => m == null || Same(m.FurnitureId, spot.FurnitureId));
                if (native)
                {
                    updated.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord
                    {
                        FurnitureId = spot.FurnitureId, WorldX = spot.ObjectX, WorldZ = spot.ObjectZ, RotationY = spot.Yaw
                    });
                    continue;
                }
                record.WorldX = spot.X;
                record.WorldZ = spot.Z;
                record.RotationY = spot.Yaw;
            }
            return ProfileTransaction.Commit(_store, profile, updated, group.Count + " pieces moved.");
        }

        public TradeResult CopyGroup(IEnumerable<GroupSpot> spots)
        {
            var profile = _store.Current;
            var group = (spots ?? new List<GroupSpot>()).Where(s => s != null).ToList();
            var refusal = FindBuildRefusal(profile, group.Select(s => s.TypeId), out _);
            if (refusal.Length > 0)
                return ProfileTransaction.Fail(profile, refusal);
            foreach (var spot in group)
            {
                if (!IsFloorFree(_catalog.Furniture.Find(spot.TypeId), spot.X, spot.Z, spot.Yaw, out var blocked))
                    return ProfileTransaction.Fail(profile, blocked);
            }
            var updated = profile.Clone();
            if (group.Any(spot => Add(updated, _catalog.Furniture.Find(spot.TypeId), spot.X, spot.Z, spot.Yaw) == null))
                return ProfileTransaction.Fail(profile, "The materials are no longer there.");
            return ProfileTransaction.Commit(_store, profile, updated, group.Count + " pieces built.");
        }

        /// <summary>Pays for pieces and puts them up in a campaign that is not saved yet. Returns why not, or an empty string.</summary>
        internal string AddTo(CampaignProfile updated, IEnumerable<GroupSpot> spots)
        {
            var dirt = HideoutMessPolicy.Reserved(updated);
            foreach (var spot in spots)
            {
                var refusal = FindBuildRefusal(updated, spot.TypeId);
                if (refusal.Length > 0)
                    return refusal;
                var definition = _catalog.Furniture.Find(spot.TypeId);
                var error = HideoutBuildPolicy.FindFloorError(_catalog.Furniture, HideoutStructurePolicy.PlanOf(updated), HideoutBuildPolicy.AsStanding(definition, updated), spot.X, spot.Z, spot.Yaw, dirt);
                if (error.Length > 0)
                    return "Blocked: " + error + ".";
                if (Add(updated, definition, spot.X, spot.Z, spot.Yaw) == null)
                    return "The materials are no longer there.";
            }
            return string.Empty;
        }

        /// <summary>Why these cannot all be built now, or an empty string. The price is for all of them.</summary>
        public string FindBuildRefusal(CampaignProfile profile, IEnumerable<string> typeIds, out List<KeyValuePair<string, int>> price)
        {
            var definitions = (typeIds ?? new List<string>()).Select(id => _catalog.Furniture?.Find(id)).ToList();
            price = Total(definitions.SelectMany(HideoutBuildPolicy.Materials));
            if (profile == null)
                return "No campaign is loaded.";
            if (definitions.Count == 0 || definitions.Contains(null))
                return "Unknown furniture.";
            var credits = definitions.Sum(d => Math.Max(0, d.Credits));
            // What is short is told for the whole group, and the limits by adding one after the other.
            var missing = profile.Credits < credits ? $"Not enough credits: {credits} needed, {profile.Credits} available." : FindMissing(profile, price);
            var updated = profile.Clone();
            foreach (var definition in definitions)
            {
                var refusal = FindBuildRefusal(updated, definition.TypeId);
                if (refusal.Length > 0)
                    return missing.Length > 0 ? missing : refusal;
                if (Add(updated, definition, 0f, 0f, 0f) == null)
                    return missing.Length > 0 ? missing : "The materials are no longer there.";
            }
            return missing;
        }

        /// <summary>Why these cannot all be scrapped now, or an empty string.</summary>
        public string FindScrapRefusal(CampaignProfile profile, IEnumerable<string> furnitureIds)
        {
            var updated = profile?.Clone();
            foreach (var id in (furnitureIds ?? new List<string>()).ToList())
            {
                var refusal = FindScrapRefusal(updated, id);
                var record = Built(updated).FirstOrDefault(b => Same(b.FurnitureId, id));
                if (refusal.Length > 0)
                    return record != null ? HideoutBuildPolicy.LabelOf(_catalog.Furniture, record) + ": " + refusal : refusal;
                // A bed that is gone cannot be the free one for the next.
                updated.Hideout.BuiltFurniture.Remove(record);
                if (Same(updated.Hideout.PlayerBedId, record.FurnitureId))
                    updated.Hideout.PlayerBedId = string.Empty;
            }
            return string.Empty;
        }

        public TradeResult ScrapGroup(IEnumerable<string> furnitureIds)
        {
            var profile = _store.Current;
            var ids = (furnitureIds ?? new List<string>()).ToList();
            var refusal = ids.Count == 0 ? "Nothing to scrap." : FindScrapRefusal(profile, ids);
            if (refusal.Length > 0)
                return ProfileTransaction.Fail(profile, refusal);
            var updated = profile.Clone();
            var waiting = ids.Sum(id => Remove(updated, Built(updated).First(b => Same(b.FurnitureId, id))));
            return ProfileTransaction.Commit(_store, profile, updated, ids.Count + " pieces scrapped." + WaitingText(waiting));
        }

        /// <summary>The refund for all of them together.</summary>
        public List<KeyValuePair<string, int>> QuoteScrap(CampaignProfile profile, IEnumerable<string> furnitureIds)
        {
            return Total(Built(profile).Where(b => furnitureIds.Contains(b.FurnitureId, StringComparer.OrdinalIgnoreCase))
                .SelectMany(b => HideoutBuildPolicy.Refund(_catalog.Furniture, b, profile)));
        }

        private static List<KeyValuePair<string, int>> Total(IEnumerable<KeyValuePair<string, int>> materials)
        {
            return materials.GroupBy(m => m.Key, StringComparer.Ordinal).Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(m => m.Value))).ToList();
        }
    }
}
