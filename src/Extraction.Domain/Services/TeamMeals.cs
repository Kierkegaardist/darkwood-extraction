using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public sealed class FoodDefinition
    {
        public string TypeId { get; set; } = string.Empty;
        /// <summary>How many men one is enough for.</summary>
        public int Feeds { get; set; } = 1;
    }

    public static partial class TeamPolicy
    {
        /// <summary>More health from a meal in this house, in percent. 0 without a working kitchen.</summary>
        public static int MealHealth(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return HideoutRoomPolicy.RoomsOf(config, profile).Where(r => r.Works).Select(r => Math.Max(0, r.Kind.Meals)).DefaultIfEmpty(0).Max();
        }

        /// <summary>The men at home who have not eaten since the last raid or siege.</summary>
        public static List<Person> Hungry(CampaignProfile profile)
        {
            return Members(profile).FindAll(p => !TripPolicy.IsAway(p) && p.FedHealth <= 0);
        }

        /// <summary>How many men the food in storage is enough for.</summary>
        public static int CountPortions(ContentCatalog catalog, CampaignProfile profile)
        {
            return catalog.Team.Foods.Sum(f => f.Feeds * ProfileTransaction.CountOwnedInStorage(profile.HomeInventory, f.TypeId, catalog));
        }

        /// <summary>What a meal for so many men takes from storage: the plain food first, and nothing that is not needed. Null if there is not enough.</summary>
        public static List<KeyValuePair<string, int>> PlanMeal(ContentCatalog catalog, CampaignProfile profile, int men)
        {
            var plan = new List<KeyValuePair<FoodDefinition, int>>();
            var left = men;
            foreach (var food in catalog.Team.Foods.Where(f => f.Feeds > 0))
            {
                var taken = Math.Min(ProfileTransaction.CountOwnedInStorage(profile.HomeInventory, food.TypeId, catalog), (Math.Max(0, left) + food.Feeds - 1) / food.Feeds);
                if (taken <= 0)
                    continue;
                plan.Add(new KeyValuePair<FoodDefinition, int>(food, taken));
                left -= taken * food.Feeds;
            }
            if (left > 0)
                return null;
            // The last one may feed more than are left.
            return plan.Select(p =>
            {
                var spare = Math.Min(p.Value, -left / p.Key.Feeds);
                left += spare * p.Key.Feeds;
                return new KeyValuePair<string, int>(p.Key.TypeId, p.Value - spare);
            }).Where(p => p.Value > 0).ToList();
        }

        /// <summary>Factor on his health: the house, and what he has eaten.</summary>
        public static float HealthFactor(FurnitureCatalogConfig config, CampaignProfile profile, Person person)
        {
            return HideoutRoomPolicy.TeamHealth(config, profile) + Math.Max(0, person?.FedHealth ?? 0) / 100f;
        }

        internal static void EndMeals(CampaignProfile profile)
        {
            foreach (var man in Members(profile))
                man.FedHealth = 0;
        }
    }

    public sealed partial class TeamService
    {
        /// <summary>Everyone at home eats, from storage. It lasts until the end of the next raid or siege.</summary>
        public TradeResult Feed()
        {
            var profile = _store.Current;
            if (profile == null)
                return ProfileTransaction.Fail(null, "No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, BusyMessage);
            var health = TeamPolicy.MealHealth(_catalog.Furniture, profile);
            if (health == 0)
                return ProfileTransaction.Fail(profile, "NEEDS KITCHEN");
            var updated = profile.Clone();
            var men = TeamPolicy.Hungry(updated);
            if (men.Count == 0)
                return ProfileTransaction.Fail(profile, "ALL FED");
            var meal = TeamPolicy.PlanMeal(_catalog, updated, men.Count);
            if (meal == null)
                return ProfileTransaction.Fail(profile, "FOOD FOR " + TeamPolicy.CountPortions(_catalog, profile) + " OF " + men.Count + " IN STORAGE");
            foreach (var food in meal)
                ProfileTransaction.TakeOwnedFromStorage(updated.HomeInventory, food.Key, food.Value, _catalog);
            if (meal.Count > 1)
                health += Math.Max(0, _catalog.Team.VarietyHealth);
            foreach (var man in men)
                man.FedHealth = health;
            return ProfileTransaction.Commit(_store, profile, updated, men.Count + (men.Count == 1 ? " MAN" : " MEN") + " FED: +" + health + "% HP  \u2022  "
                + TeamPolicy.Amounts(_catalog, meal.ToDictionary(m => m.Key, m => m.Value)).ToUpperInvariant());
        }
    }
}
