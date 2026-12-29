using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// How close a man is to the player, 0 to <see cref="FriendBond"/>, and what a gift does for it: that depends on what
    /// it is worth, on what he likes, and on how often he has been given the same.
    /// </summary>
    public static class PersonBondPolicy
    {
        public const int FriendBond = 100;
        /// <summary>From here on he does things for the player that his faction would not ask of him.</summary>
        public const int TrustedBond = 50;
        /// <summary>For a man who came along and got out alive with the player.</summary>
        public const int EscortBond = 20;

        public const string Food = "FOOD";
        public const string Medical = "MEDICAL";
        public const string Arms = "ARMS";
        public const string Tools = "TOOLS";
        public const string Material = "MATERIAL";
        public const string Valuables = "VALUABLES";

        private const double BondPerCredit = 0.5;
        private const double WantedTaste = 2.0;
        private const double LikedTaste = 1.4;
        private const double DislikedTaste = 0.4;
        private const double Again = 0.6;
        private const double MostPerGift = 70.0;
        /// <summary>Of things that are worth next to nothing a handful is given.</summary>
        private const int HandfulValue = 24;

        private static readonly string[] Kinds = { Food, Medical, Arms, Tools, Material, Valuables };
        private static readonly string[] CommonWants = { "alcohol", "bread", "bandages", "rag", "wire", "meat", "potato_01", "lockpick" };
        private static readonly string[] MedicWants = { "alcohol", "rag", "bandages", "pills" };
        private static readonly string[] GunmanWants = { "rag", "tape", "alcohol", "bread", "ammo_single_smallCal" };
        private static readonly string[] ScoutWants = { "battery9v", "bread", "lockpick", "flare" };
        private static readonly string[] CarrierWants = { "meat", "bread", "tape", "wire" };

        /// <summary>Null for what nobody takes as a gift.</summary>
        public static string KindOf(ItemCatalogEntry item)
        {
            switch (item?.Category)
            {
                case "food": return Food;
                case "medical": return item.TypeId == "bread" || item.TypeId == "soup_01" ? Food : Medical;
                case "ammo":
                case "melee":
                case "firearm": return Arms;
                case "light":
                case "utility": return Tools;
                case "material": return Material;
                case "valuable": return Valuables;
                default: return null;
            }
        }

        /// <summary>The same in every raid.</summary>
        public static string Likes(Person person)
        {
            if (person == null)
                return Food;
            var rng = PersonDealPolicy.Rng(person, "likes", 0);
            if (rng.NextDouble() < 0.6)
            {
                if (person.Has(PeopleRoster.Medic))
                    return Medical;
                if (person.Has(PeopleRoster.Scout))
                    return Tools;
                if (person.Has(PeopleRoster.Carrier))
                    return Material;
                if (PeopleRoster.IsGunman(person.Model))
                    return Arms;
            }

            return Kinds[rng.Next(Kinds.Length)];
        }

        public static string Dislikes(Person person)
        {
            var others = Kinds.Where(kind => kind != Likes(person)).ToList();
            return others[PersonDealPolicy.Rng(person, "dislikes", 0).Next(others.Count)];
        }

        /// <summary>What he is short of in this raid. Null only without a catalog.</summary>
        public static ItemCatalogEntry Wanted(Person person, int worldSeed, ContentCatalog catalog)
        {
            if (person == null || catalog == null)
                return null;
            var pool = person.Has(PeopleRoster.Medic) ? MedicWants : PeopleRoster.IsGunman(person.Model) ? GunmanWants
                : person.Has(PeopleRoster.Scout) ? ScoutWants : person.Has(PeopleRoster.Carrier) ? CarrierWants : CommonWants;
            var disliked = Dislikes(person);
            var known = pool.Select(catalog.FindItem).Where(item => item != null).ToList();
            var valid = known.Where(item => KindOf(item) != disliked).ToList();
            if (valid.Count == 0)
                valid = known;
            return valid.Count == 0 ? null : valid[PersonDealPolicy.Rng(person, "gift", worldSeed).Next(valid.Count)];
        }

        /// <summary>How many he is given at once.</summary>
        public static int GiftAmount(SerializedItem item, ContentCatalog catalog)
        {
            var value = PersonDealPolicy.UnitValue(item, catalog);
            return item == null ? 0 : value <= 0.0 ? 1 : Math.Max(1, Math.Min(Math.Max(1, item.Amount), (int)Math.Ceiling(HandfulValue / value)));
        }

        /// <summary>0 if he does not take it.</summary>
        /// <param name="givenBefore">How often he has been given this kind of item in this raid.</param>
        public static int GiftBond(Person person, SerializedItem item, int amount, int worldSeed, ContentCatalog catalog, int givenBefore)
        {
            if (person == null || amount <= 0 || !PersonDealPolicy.IsGoods(item, catalog))
                return 0;
            var def = catalog.FindItem(item.TypeId);
            var kind = KindOf(def);
            if (kind == null)
                return 0;
            var taste = string.Equals(Wanted(person, worldSeed, catalog)?.TypeId, def.TypeId, StringComparison.OrdinalIgnoreCase) ? WantedTaste
                : kind == Likes(person) ? LikedTaste : kind == Dislikes(person) ? DislikedTaste : 1.0;
            var bond = PersonDealPolicy.UnitValue(item, catalog) * amount * BondPerCredit * taste / PersonDealPolicy.Greed(person) * Math.Pow(Again, Math.Max(0, givenBefore));
            // No single gift buys a friend.
            return Math.Max(1, (int)Math.Round(MostPerGift * (1.0 - Math.Exp(-bond / MostPerGift))));
        }

        /// <summary>For seeing to his wounds: more the worse they were.</summary>
        /// <param name="health">Before, as a share of the maximum.</param>
        public static int CareBond(double health)
        {
            return 30 + (int)Math.Round(40.0 * (1.0 - Math.Max(0.0, Math.Min(1.0, health))));
        }

        public static int Add(int bond, int more)
        {
            return Math.Max(0, Math.Min(FriendBond, bond + more));
        }
    }
}
