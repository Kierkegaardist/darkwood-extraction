using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;

namespace DarkwoodExtraction.Domain.Services
{
    public static partial class TeamPolicy
    {
        /// <summary>Two men do not stand closer than that.</summary>
        public const float StationGap = 45f;
        private const float StationAtPost = 30f;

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
                var stand = HideoutBuildPolicy.StandAt(definition, b.WorldX, b.WorldZ, b.RotationY);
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
    }
}
