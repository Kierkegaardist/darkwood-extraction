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
            return MealPlaces(config, profile).DefaultIfEmpty(0).First();
        }

        /// <summary>For every seat in a working kitchen the health a meal there gives, the best first.</summary>
        public static List<int> MealPlaces(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return HideoutRoomPolicy.RoomsOf(config, profile).Where(r => r.Works && r.Gives.Meals > 0).SelectMany(r => Enumerable.Repeat(r.Gives.Meals, r.Places)).OrderByDescending(m => m).ToList();
        }

        /// <summary>The health that each of so many men gets from a meal now, in percent. Whoever finds no seat eats standing up. Empty without a working kitchen.</summary>
        public static List<int> MealFor(ContentCatalog catalog, CampaignProfile profile, int men, out int standing)
        {
            var places = MealPlaces(catalog.Furniture, profile);
            standing = 0;
            if (places.Count == 0)
                return new List<int>();
            // Those who ate before may still sit there.
            var free = places.Skip(Members(profile).Count(p => !TripPolicy.IsAway(p) && p.FedHealth > 0)).Take(men).ToList();
            standing = men - free.Count;
            free.AddRange(Enumerable.Repeat(Math.Max(1, Math.Min(places.Last(), catalog.Team.StandingHealth)), standing));
            var variety = PlanMeal(catalog, profile, men)?.Count > 1 ? Math.Max(0, catalog.Team.VarietyHealth) : 0;
            return free.ConvertAll(h => h + variety);
        }

        /// <summary>For example "3 MEN +20% HP, 1 MAN +5% HP, 1 WITHOUT SEAT".</summary>
        public static string MealText(List<int> health, int standing)
        {
            return string.Join(", ", health.GroupBy(h => h).OrderByDescending(g => g.Key).Select(g => g.Count() + (g.Count() == 1 ? " MAN" : " MEN") + " +" + g.Key + "% HP").ToArray())
                + (standing > 0 ? ", " + standing + " WITHOUT SEAT" : string.Empty);
        }

        /// <summary>The men at home who have not eaten since the last raid or siege, in the order in which they get seats:
        /// those the player has picked, then the squad, then the others.</summary>
        public static List<Person> Hungry(CampaignProfile profile)
        {
            return Members(profile).Where(p => !TripPolicy.IsAway(p) && p.FedHealth <= 0).OrderByDescending(p => p.SeatFirst).ThenByDescending(p => p.InSquad).ToList();
        }

        /// <summary>The food in storage, by type.</summary>
        public static List<KeyValuePair<string, int>> FoodIn(ContentCatalog catalog, CampaignProfile profile)
        {
            return catalog.Team.Foods.Select(f => new KeyValuePair<string, int>(f.TypeId, ProfileTransaction.CountOwnedInStorage(profile.HomeInventory, f.TypeId, catalog))).Where(f => f.Value > 0).ToList();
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

        /// <summary>Factor on his health: the house, what he has eaten, and command skills.</summary>
        public static float HealthFactor(FurnitureCatalogConfig config, CampaignProfile profile, Person person)
        {
            var mods = new OvenPerkService().ResolveModifiers(profile);
            var mealBonus = person != null && person.FedHealth > 0 ? mods.BonusMealHealthPercent : 0;
            return (HideoutRoomPolicy.TeamHealth(config, profile) + (Math.Max(0, person?.FedHealth ?? 0) + mealBonus + SleepOf(config, profile, person)) / 100f)
                * mods.SquadHealthMultiplier;
        }

        /// <summary>More health from the room he sleeps in, in percent.</summary>
        public static int SleepOf(FurnitureCatalogConfig config, CampaignProfile profile, Person person)
        {
            return person != null && AssignBeds(config, profile).TryGetValue(person.Id, out var bed) ? HideoutRoomPolicy.SleepAt(config, profile, bed.FurnitureId) : 0;
        }

        internal static void EndMeals(CampaignProfile profile)
        {
            foreach (var man in Members(profile))
                man.FedHealth = 0;
        }
    }

    public sealed partial class TeamService
    {
        /// <summary>He gets a seat before the others from now on, or no longer.</summary>
        public TradeResult ToggleSeat(string personId)
        {
            return Change(personId, (updated, person) =>
            {
                person.SeatFirst = !person.SeatFirst;
                return string.Empty;
            }, person => person.Name + (person.SeatFirst ? ": SEAT FIRST" : ": ANY SEAT"));
        }

        /// <summary>Everyone at home eats, from storage. It lasts until the end of the next raid or siege.</summary>
        public TradeResult Feed()
        {
            var profile = _store.Current;
            if (profile == null)
                return ProfileTransaction.Fail(null, "No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, BusyMessage);
            if (TeamPolicy.MealHealth(_catalog.Furniture, profile) == 0)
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
            var health = TeamPolicy.MealFor(_catalog, profile, men.Count, out var standing);
            for (var i = 0; i < men.Count; i++)
                men[i].FedHealth = health[i];
            return ProfileTransaction.Commit(_store, profile, updated, "FED: " + TeamPolicy.MealText(health, standing) + "  \u2022  "
                + TeamPolicy.Amounts(_catalog, meal.ToDictionary(m => m.Key, m => m.Value)).ToUpperInvariant());
        }
    }
}
