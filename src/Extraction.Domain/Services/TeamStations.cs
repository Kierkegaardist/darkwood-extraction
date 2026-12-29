using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;

namespace DarkwoodExtraction.Domain.Services
{
    public static partial class TeamPolicy
    {
        /// <summary>Id used in the builder when selecting the player for bed assignment.</summary>
        public const string PlayerId = "player";
        /// <summary>Id used in the builder when moving the visiting merchant's spawn spot.</summary>
        public const string TraderId = "trader";
        /// <summary>Two men do not stand closer than that.</summary>
        public const float StationGap = 45f;
        private const float StationAtPost = 30f;

        /// <summary>Why the visiting merchant cannot spawn here, or an empty string.</summary>
        public static string FindMerchantSpotRefusal(FurnitureCatalogConfig config, CampaignProfile profile, float x, float z)
        {
            if (float.IsNaN(x + z) || float.IsInfinity(x + z))
                return "INVALID SPOT";
            var grid = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile));
            var yard = HideoutStructurePolicy.WorldBounds(grid, config?.Structure?.YardMargin ?? 450f);
            if (x < yard[0] || x > yard[2] || z < yard[1] || z > yard[3])
                return "OUTSIDE YARD";
            const float half = 18f;
            if (HideoutStructurePolicy.WallsNear(grid, x, z, 40f).Any(w => w.X0 < x + half && w.X1 > x - half && w.Z0 < z + half && w.Z1 > z - half))
                return "WALL";
            return string.Empty;
        }

        /// <summary>Why nobody can be posted there, or an empty string. In the house, or behind sandbags.</summary>
        public static string FindStationRefusal(FurnitureCatalogConfig config, CampaignProfile profile, Person person, float x, float z)
        {
            if (float.IsNaN(x + z) || float.IsInfinity(x + z))
                return "NO FLOOR";
            if (!new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile)).HasFloor(HideoutPlanGrid.ToCell(x), HideoutPlanGrid.ToCell(z)) && PostAt(config, profile, x, z) == null)
                return "FLOOR OR SANDBAGS";
            var other = Members(profile).Find(p => p.Id != person?.Id && p.Station != null && Distance(p.Station.X, p.Station.Z, x, z) < StationGap);
            return other == null ? string.Empty : "TAKEN: " + other.Name;
        }

        /// <summary>The sandbags he stands behind at this spot, or null.</summary>
        public static HideoutBuiltFurnitureRecord PostAt(FurnitureCatalogConfig config, CampaignProfile profile, float x, float z)
        {
            return (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>()).Find(b =>
            {
                var definition = config?.Find(b?.TypeId);
                if (!HideoutBuildPolicy.IsPost(definition))
                    return false;
                var bags = HideoutFurniturePolicy.Standing(profile, b);
                var stand = HideoutBuildPolicy.StandAt(definition, bags.WorldX, bags.WorldZ, bags.RotationY);
                return Distance(stand[0], stand[1], x, z) < StationAtPost;
            });
        }

        /// <summary>Where he stands in a siege, or null if there is no such spot any more.</summary>
        public static HomeStation StationOf(FurnitureCatalogConfig config, CampaignProfile profile, Person person)
        {
            var station = person?.Station;
            return station != null && FindStationRefusal(config, profile, person, station.X, station.Z).Length == 0 ? station : null;
        }

        private static double Distance(float x, float z, float toX, float toZ)
        {
            return Math.Sqrt((x - toX) * (x - toX) + (z - toZ) * (z - toZ));
        }
    }

    public sealed partial class TeamService
    {
        /// <summary>Where he stands in a siege, and where he looks until the enemy comes.</summary>
        public TradeResult SetStation(string personId, float x, float z, float yaw)
        {
            return Change(personId, (updated, person) =>
            {
                var refusal = TeamPolicy.FindStationRefusal(_catalog.Furniture, updated, person, x, z);
                if (refusal.Length == 0)
                    person.Station = new HomeStation { X = x, Z = z, Yaw = float.IsNaN(yaw) || float.IsInfinity(yaw) ? 0f : yaw };
                return refusal;
            }, person => person.Name + ": post set.");
        }

        public TradeResult ClearStation(string personId)
        {
            return Change(personId, (updated, person) =>
            {
                if (person.Station == null)
                    return "NO POST";
                person.Station = null;
                return string.Empty;
            }, person => person.Name + ": no post.");
        }

        /// <summary>His bed from now on. The one who had it gets any other. Asked twice, he takes whichever is free again.</summary>
        public TradeResult ToggleBed(string personId, string bedId)
        {
            return Change(personId, (updated, person) =>
            {
                if (!HideoutBuildPolicy.TeamBeds(_catalog.Furniture, updated).Exists(b => b.FurnitureId == bedId))
                    return "NO BED";
                var had = person.BedId == bedId;
                foreach (var man in TeamPolicy.Members(updated).Where(p => p.BedId == bedId))
                    man.BedId = string.Empty;
                person.BedId = had ? string.Empty : bedId;
                return string.Empty;
            }, person => person.Name + (person.BedId.Length > 0 ? ": bed set." : ": any bed."));
        }

        /// <summary>Claims this bed for the player. Any teammate assigned to it reverts to any free bed.</summary>
        public TradeResult SetPlayerBed(string bedId)
        {
            var profile = _store.Current;
            if (profile == null)
                return ProfileTransaction.Fail(null, "No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, BusyMessage);
            var updated = profile.Clone();
            var bed = (updated.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
                .Find(b => b != null && string.Equals(b.FurnitureId, bedId, StringComparison.OrdinalIgnoreCase) && HideoutBuildPolicy.IsBed(_catalog.Furniture?.Find(b.TypeId)));
            if (bed == null)
                return ProfileTransaction.Fail(profile, "NO BED");
            if (HideoutBuildPolicy.IsPlayerBed(_catalog.Furniture, updated, bed.FurnitureId))
                return ProfileTransaction.Fail(profile, "ALREADY YOUR BED");
            if (HideoutBuildPolicy.PlayerBed(_catalog.Furniture, updated) == null && TeamPolicy.FreeBeds(_catalog.Furniture, updated) <= 0)
                return ProfileTransaction.Fail(profile, "BED IN USE");
            foreach (var man in TeamPolicy.Members(updated).Where(p => string.Equals(p.BedId, bed.FurnitureId, StringComparison.OrdinalIgnoreCase)))
                man.BedId = string.Empty;
            updated.Hideout.PlayerBedId = bed.FurnitureId;
            return ProfileTransaction.Commit(_store, profile, updated, "YOUR BED: " + HideoutBuildPolicy.LabelOf(_catalog.Furniture, updated, bed));
        }

        /// <summary>Moves the visiting merchant's spawn position and facing.</summary>
        public TradeResult SetMerchantSpot(float x, float z, float yaw)
        {
            var profile = _store.Current;
            if (profile == null)
                return ProfileTransaction.Fail(null, "No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, BusyMessage);
            var refusal = TeamPolicy.FindMerchantSpotRefusal(_catalog.Furniture, profile, x, z);
            if (refusal.Length > 0)
                return ProfileTransaction.Fail(profile, refusal);
            var updated = profile.Clone();
            updated.Hideout.MerchantSpot = new HomeStation
            {
                X = x,
                Z = z,
                Yaw = float.IsNaN(yaw) || float.IsInfinity(yaw) ? 0f : yaw
            };
            return ProfileTransaction.Commit(_store, profile, updated, "TRADER SPOT SET");
        }

        /// <summary>Resets the visiting merchant's spawn spot to the house default.</summary>
        public TradeResult ClearMerchantSpot()
        {
            var profile = _store.Current;
            if (profile == null)
                return ProfileTransaction.Fail(null, "No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, BusyMessage);
            if (profile.Hideout?.MerchantSpot == null)
                return ProfileTransaction.Fail(profile, "ALREADY DEFAULT");
            var updated = profile.Clone();
            updated.Hideout.MerchantSpot = null;
            return ProfileTransaction.Commit(_store, profile, updated, "TRADER SPOT RESET");
        }
    }
}
