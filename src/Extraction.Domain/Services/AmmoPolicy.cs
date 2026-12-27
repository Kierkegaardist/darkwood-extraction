using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Loose rounds and magazines. An opened magazine leaves loose rounds behind, never nothing.</summary>
    public static class AmmoPolicy
    {
        /// <summary>What a reload or a man takes: loose rounds first, then whole magazines, the last of them opened.</summary>
        public struct Draw
        {
            public int Loose;
            public int Magazines;
            /// <summary>Loose rounds left of the last magazine.</summary>
            public int Left;
            /// <summary>What was asked for, or as much as there is.</summary>
            public int Rounds;
        }

        /// <summary>Null for anything that is not a magazine.</summary>
        public static ItemCatalogEntry FindMagazine(ContentCatalog catalog, string typeId)
        {
            var entry = catalog?.FindItem(typeId);
            return entry != null && entry.MagazineRounds > 0 && !string.IsNullOrEmpty(entry.LooseTypeId) ? entry : null;
        }

        public static Draw Take(int wanted, int loose, int magazines, int perMagazine)
        {
            wanted = Math.Max(0, wanted);
            perMagazine = Math.Max(1, perMagazine);
            var draw = new Draw { Loose = Math.Min(wanted, Math.Max(0, loose)) };
            var missing = wanted - draw.Loose;
            draw.Magazines = Math.Min(Math.Max(0, magazines), (missing + perMagazine - 1) / perMagazine);
            draw.Left = Math.Max(0, draw.Magazines * perMagazine - missing);
            draw.Rounds = draw.Loose + draw.Magazines * perMagazine - draw.Left;
            return draw;
        }

        /// <summary>The rounds a man hands back with his gun. As many as fit stay in it.</summary>
        public static List<SerializedItem> Unload(ContentCatalog catalog, TeamWeapon weapon, int rounds, SerializedItem gun)
        {
            var items = new List<SerializedItem>();
            rounds = Math.Max(0, rounds);
            if (weapon == null || !weapon.IsGun)
                return items;
            var magazines = weapon.UsesMagazines ? rounds / weapon.RoundsPerItem : 0;
            var loose = rounds - magazines * weapon.RoundsPerItem;
            if (gun != null)
            {
                gun.Ammo = Math.Min(loose, Math.Max(0, catalog.FindItem(gun.TypeId)?.MaxAmmo ?? 0));
                loose -= gun.Ammo;
            }
            Stacks(items, catalog, weapon.AmmoTypeId, magazines);
            Stacks(items, catalog, weapon.RoundTypeId, loose);
            return items;
        }

        public static void Stacks(List<SerializedItem> items, ContentCatalog catalog, string typeId, int amount)
        {
            var stack = Math.Max(1, catalog.FindItem(typeId)?.MaxStack ?? 1);
            for (; amount > 0; amount -= stack)
                items.Add(new SerializedItem { InstanceId = Guid.NewGuid().ToString("N"), TypeId = typeId, Amount = Math.Min(stack, amount), Durability = -1f });
        }

        /// <summary>All rounds for that gun the player owns at home.</summary>
        public static int CountRounds(CampaignProfile profile, ContentCatalog catalog, TeamWeapon weapon)
        {
            if (weapon == null || !weapon.IsGun)
                return 0;
            var items = ProfileTransaction.CountOwned(profile.HomeInventory, weapon.AmmoTypeId, catalog);
            return weapon.UsesMagazines ? items * weapon.RoundsPerItem + ProfileTransaction.CountOwned(profile.HomeInventory, weapon.LooseTypeId, catalog) : items;
        }

        /// <summary>Takes up to that many rounds from home and stores what is left of an opened magazine. Returns the rounds taken.</summary>
        internal static int TakeRounds(CampaignProfile profile, ContentCatalog catalog, TeamWeapon weapon, int wanted)
        {
            var home = profile.HomeInventory;
            if (!weapon.UsesMagazines)
            {
                var amount = Math.Min(Math.Max(0, wanted), ProfileTransaction.CountOwned(home, weapon.AmmoTypeId, catalog));
                return ProfileTransaction.TakeOwned(home, weapon.AmmoTypeId, amount, catalog) ? amount : 0;
            }
            var draw = Take(wanted, ProfileTransaction.CountOwned(home, weapon.LooseTypeId, catalog), ProfileTransaction.CountOwned(home, weapon.AmmoTypeId, catalog), weapon.RoundsPerItem);
            ProfileTransaction.TakeOwned(home, weapon.LooseTypeId, draw.Loose, catalog);
            ProfileTransaction.TakeOwned(home, weapon.AmmoTypeId, draw.Magazines, catalog);
            StoreLoose(profile, catalog, weapon, draw.Left);
            return draw.Rounds;
        }

        internal static void StoreLoose(CampaignProfile profile, ContentCatalog catalog, TeamWeapon weapon, int rounds)
        {
            var items = new List<SerializedItem>();
            Stacks(items, catalog, weapon.RoundTypeId, rounds);
            foreach (var item in items)
                TeamService.Store(profile, item, catalog);
        }
    }
}
