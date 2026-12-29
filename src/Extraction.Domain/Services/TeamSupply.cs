using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public static partial class TeamPolicy
    {
        /// <summary>Rounds a man has to be short of before a magazine is opened for him.</summary>
        private const int LeastToOpen = 5;

        /// <summary>
        /// Fills up everyone who is here from stash and furniture, in turns, so that nobody gets it all: squad first, then in
        /// the order they joined. What the player carries stays with them. Returns what was handed out, by item.
        /// </summary>
        /// <param name="keepAmmo">Of each kind of ammo this many items stay at home.</param>
        /// <param name="keepBandages">The same for bandages.</param>
        internal static Dictionary<string, int> Supply(ContentCatalog catalog, CampaignProfile profile, int keepAmmo, int keepBandages)
        {
            var given = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var config = catalog.Team;
            var men = Members(profile).Where(p => !TripPolicy.IsAway(p)).OrderByDescending(p => p.InSquad && p.WoundedFor == 0).ToList();
            bool Hand(string typeId, int keep)
            {
                if (ProfileTransaction.CountOwnedInStorage(profile.HomeInventory, typeId, catalog) <= Math.Max(0, keep)
                    || !ProfileTransaction.TakeOwnedFromStorage(profile.HomeInventory, typeId, 1, catalog))
                    return false;
                given.TryGetValue(typeId, out var before);
                given[typeId] = before + 1;
                return true;
            }
            for (var more = true; more;)
            {
                more = false;
                foreach (var man in men)
                {
                    var gun = GunOf(config, man);
                    var room = gun == null ? 0 : gun.MaxRounds - man.Rounds;
                    if (gun != null && gun.UsesMagazines && room > 0)
                    {
                        var loose = 0;
                        while (loose < Math.Min(room, gun.RoundsPerItem) && Hand(gun.LooseTypeId, 0))
                            loose++;
                        man.Rounds += loose;
                        room -= loose;
                        more |= loose > 0;
                        // Not for the last few rounds.
                        if (loose == 0 && room >= LeastToOpen && Hand(gun.AmmoTypeId, keepAmmo))
                        {
                            var rounds = Math.Min(room, gun.RoundsPerItem);
                            man.Rounds += rounds;
                            AmmoPolicy.StoreLoose(profile, catalog, gun, gun.RoundsPerItem - rounds);
                            more = true;
                        }
                    }
                    else if (room >= 1 && Hand(gun.AmmoTypeId, keepAmmo))
                    {
                        man.Rounds++;
                        more = true;
                    }
                    if (man.Bandages < config.MaxBandages && Hand(config.BandageTypeId, keepBandages))
                    {
                        man.Bandages++;
                        more = true;
                    }
                }
            }
            return given;
        }

        /// <summary>After a raid or siege, if the player wants that. Some is left for the player.</summary>
        internal static IEnumerable<string> SupplyOnReturn(ContentCatalog catalog, CampaignProfile profile)
        {
            if (catalog?.Team == null || profile?.Population?.AutoSupply != true)
                yield break;
            var given = Supply(catalog, profile, catalog.Team.AutoKeepAmmo, catalog.Team.AutoKeepBandages);
            if (given.Count > 0)
                yield return "SUPPLIED: " + Amounts(catalog, given);
        }

        internal static string Amounts(ContentCatalog catalog, Dictionary<string, int> items)
        {
            return string.Join(", ", items.Select(i => i.Value + " " + (catalog.FindItem(i.Key)?.DisplayName ?? i.Key)).ToArray());
        }
    }

    public sealed partial class TeamService
    {
        /// <summary>Ammo and bandages for everyone at home, as much as they can carry.</summary>
        public TradeResult SupplyAll()
        {
            var profile = _store.Current;
            if (profile == null)
                return ProfileTransaction.Fail(null, "No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, BusyMessage);
            var updated = profile.Clone();
            var given = TeamPolicy.Supply(_catalog, updated, 0, 0);
            return given.Count == 0 ? ProfileTransaction.Fail(profile, "Nothing in storage to hand out.")
                : ProfileTransaction.Commit(_store, profile, updated, "Supplied: " + TeamPolicy.Amounts(_catalog, given) + ".");
        }

        public TradeResult SetAutoSupply(bool on)
        {
            var profile = _store.Current;
            if (profile == null)
                return ProfileTransaction.Fail(null, "No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, BusyMessage);
            var updated = profile.Clone();
            // Before the first raid there is nobody yet.
            PeopleRoster.EnsureInitialized(updated);
            updated.Population.AutoSupply = on;
            return ProfileTransaction.Commit(_store, profile, updated, on ? "Auto supply on: keeps " + _catalog.Team.AutoKeepAmmo + " of each ammo and " + _catalog.Team.AutoKeepBandages + " bandages." : "Auto supply off.");
        }
    }
}
