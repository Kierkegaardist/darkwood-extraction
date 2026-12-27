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
    public sealed class MessLook
    {
        public string Prefab { get; set; } = string.Empty;
        /// <summary>The longest side is shrunk to this. 0 keeps the native size.</summary>
        public float Size { get; set; }
    }

    public sealed class MessFind
    {
        public string TypeId { get; set; } = string.Empty;
        public int Amount { get; set; } = 1;
    }

    public sealed class MessKind
    {
        public string Id { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        /// <summary>How long the player needs.</summary>
        public float Seconds { get; set; } = 3f;
        /// <summary>One of these turns up when the player cleans it himself. Always the same one in the same spot.</summary>
        public List<MessFind> Finds { get; set; } = new List<MessFind>();
        public List<MessLook> Looks { get; set; } = new List<MessLook>();
    }

    public sealed class MessSpot
    {
        public string Kind { get; set; } = string.Empty;
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        public int Look { get; set; }
    }

    public sealed class MessRoom
    {
        public string Room { get; set; } = string.Empty;
        /// <summary>In campaigns from before cleaning, a room is clean from this many upgrade levels on.</summary>
        public int CleanAtLevels { get; set; }
        public List<MessSpot> Spots { get; set; } = new List<MessSpot>();
    }

    public sealed class MessConfig
    {
        public int Version { get; set; } = 1;
        /// <summary>What sieges have left behind never gets more than this.</summary>
        public int MaxSiegeMess { get; set; }
        /// <summary>What one man at home gets done during a raid.</summary>
        public int AwaySpots { get; set; }
        /// <summary>How fast the player's men are, compared with him.</summary>
        public float HelperSpeed { get; set; } = 0.5f;
        public List<MessKind> Kinds { get; set; } = new List<MessKind>();
        public List<MessRoom> Rooms { get; set; } = new List<MessRoom>();

        public MessKind Find(string kind)
        {
            return Kinds.Find(k => k != null && string.Equals(k.Id, kind, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Pure rules for the dirt in the house.</summary>
    public static class HideoutMessPolicy
    {
        public const string Blood = "blood";
        public const string Mud = "mud";
        public const string CleanFirst = "CLEAN FIRST";
        /// <summary>Half the side of the floor that a spot takes up.</summary>
        public const float Reach = 36f;
        /// <summary>A siege leaves nothing this close to another spot.</summary>
        public const float Spacing = 70f;
        private const string SiegePrefix = "siege/";

        public static List<HideoutMessRecord> Of(CampaignProfile profile)
        {
            return profile?.Hideout?.Mess ?? new List<HideoutMessRecord>();
        }

        public static string IdOf(MessRoom room, int spot)
        {
            return room.Room + "/" + (spot + 1);
        }

        public static bool IsFromSiege(HideoutMessRecord mess)
        {
            return mess?.Id != null && mess.Id.StartsWith(SiegePrefix, StringComparison.Ordinal);
        }

        /// <summary>How a house looks that has never been cleaned, apart from what the player has already done to it.</summary>
        public static List<HideoutMessRecord> Seed(MessConfig config, FurnitureCatalogConfig furniture, CampaignProfile profile)
        {
            var levels = HideoutVisualPolicy.TotalLevels(profile?.Upgrades);
            var grid = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile));
            var standing = HideoutStructurePolicy.Obstacles(furniture, profile);
            var found = new List<HideoutMessRecord>();
            foreach (var room in (config?.Rooms ?? new List<MessRoom>()).Where(r => r != null && levels < r.CleanAtLevels))
            {
                for (var i = 0; i < room.Spots.Count; i++)
                {
                    var spot = room.Spots[i];
                    int x = HideoutPlanGrid.ToCell(spot.X), z = HideoutPlanGrid.ToCell(spot.Z);
                    if (!grid.HasFloor(x, z) || CellsUnder(spot.X, spot.Z).Any(c => grid.HasFloor(c[0], c[1]) && grid.StyleAt(c[0], c[1]) > 0))
                        continue;
                    if (standing.Any(o => o.Overlaps(spot.X - Reach, spot.Z - Reach, spot.X + Reach, spot.Z + Reach)))
                        continue;
                    found.Add(new HideoutMessRecord { Id = IdOf(room, i), Kind = spot.Kind, X = spot.X, Z = spot.Z, Yaw = spot.Yaw, Look = spot.Look });
                }
            }
            return found;
        }

        /// <summary>The cells that a spot lies on.</summary>
        public static IEnumerable<int[]> CellsUnder(float x, float z)
        {
            for (var cx = HideoutPlanGrid.ToCell(x - Reach); cx <= HideoutPlanGrid.ToCell(x + Reach); cx++)
            {
                for (var cz = HideoutPlanGrid.ToCell(z - Reach); cz <= HideoutPlanGrid.ToCell(z + Reach); cz++)
                    yield return new[] { cx, cz };
            }
        }

        /// <summary>Nothing is built on dirt.</summary>
        public static List<ReservedFloor> Reserved(CampaignProfile profile)
        {
            return Of(profile).Where(m => m != null)
                .Select(m => new ReservedFloor { Label = CleanFirst, X0 = m.X - Reach, X1 = m.X + Reach, Z0 = m.Z - Reach, Z1 = m.Z + Reach }).ToList();
        }

        /// <summary>
        /// How clean the floor of a room is at one point, from 0 to 1: it belongs to whatever spot is closest, with a soft edge
        /// between the cleaned ones and the others. What a siege has left lies on top and does not count.
        /// </summary>
        public static float CleannessAt(MessRoom room, ICollection<string> dirty, float x, float z, float softness)
        {
            float toDirty = float.MaxValue, toClean = float.MaxValue;
            for (var i = 0; i < room.Spots.Count; i++)
            {
                float dx = room.Spots[i].X - x, dz = room.Spots[i].Z - z;
                var distance = (float)Math.Sqrt(dx * dx + dz * dz);
                if (dirty.Contains(IdOf(room, i)))
                    toDirty = Math.Min(toDirty, distance);
                else
                    toClean = Math.Min(toClean, distance);
            }
            if (toDirty == float.MaxValue)
                return 1f;
            if (toClean == float.MaxValue)
                return 0f;
            var t = Math.Max(0f, Math.Min(1f, (toDirty - toClean) / Math.Max(1f, softness) + 0.5f));
            return t * t * (3f - 2f * t);
        }

        /// <summary>From 0 to 100.</summary>
        public static int PercentClean(MessConfig config, CampaignProfile profile)
        {
            var all = (config?.Rooms ?? new List<MessRoom>()).Sum(r => r.Spots.Count);
            var left = Of(profile).Count;
            return all <= 0 || left <= 0 ? 100 : Math.Max(0, Math.Min(99, (int)Math.Round(100.0 * (all - left) / all)));
        }

        public static MessFind FindIn(MessConfig config, HideoutMessRecord mess)
        {
            var finds = config?.Find(mess?.Kind)?.Finds;
            if (finds == null || finds.Count == 0)
                return null;
            var hash = 17;
            foreach (var c in mess.Id ?? string.Empty)
                hash = unchecked(hash * 31 + c);
            return finds[(hash & 0x7fffffff) % finds.Count];
        }

        /// <summary>What the fight has left in the house. Only on floor, and not all over each other.</summary>
        internal static int AddFromSiege(MessConfig config, CampaignProfile profile, IEnumerable<HideoutMessRecord> traces)
        {
            if (config == null || traces == null || profile?.Hideout == null)
                return 0;
            var mess = profile.Hideout.Mess;
            // A house that has never been shown still gets its first dirt.
            if (mess == null)
                return 0;
            var grid = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile));
            var number = mess.Where(IsFromSiege).Select(m => int.TryParse(m.Id.Substring(SiegePrefix.Length), out var n) ? n : 0).DefaultIfEmpty(0).Max();
            var added = 0;
            foreach (var trace in traces.Where(t => t != null && config.Find(t.Kind) != null))
            {
                if (mess.Count(IsFromSiege) >= config.MaxSiegeMess)
                    break;
                if (!grid.HasFloor(HideoutPlanGrid.ToCell(trace.X), HideoutPlanGrid.ToCell(trace.Z))
                    || mess.Any(m => (m.X - trace.X) * (m.X - trace.X) + (m.Z - trace.Z) * (m.Z - trace.Z) < Spacing * Spacing))
                    continue;
                var copy = trace.Clone();
                copy.Id = SiegePrefix + ++number;
                mess.Add(copy);
                added++;
            }
            return added;
        }

        /// <summary>What the men who stayed at home with that duty got done. One line per man.</summary>
        internal static List<string> CleanWhileAway(MessConfig config, CampaignProfile profile)
        {
            var lines = new List<string>();
            var mess = profile?.Hideout?.Mess;
            if (config == null || mess == null)
                return lines;
            foreach (var man in TeamPolicy.Members(profile).Where(p => p.Duty == TeamPolicy.DutyClean && TeamPolicy.IsAtHome(p) && p.WoundedFor == 0))
            {
                var done = Math.Min(mess.Count, Math.Max(0, config.AwaySpots));
                if (done == 0)
                    break;
                // The fresh blood goes first.
                foreach (var spot in mess.OrderByDescending(IsFromSiege).Take(done).ToList())
                    mess.Remove(spot);
                lines.Add(man.Name + ": " + done + " CLEANED");
            }
            return lines;
        }
    }

    /// <summary>Cleaning, one spot at a time. Each is one atomic write.</summary>
    public sealed class HideoutMessService
    {
        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public HideoutMessService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        /// <summary>Gives a campaign its dirt that has none yet. True if something was written.</summary>
        public bool EnsureSeeded()
        {
            var profile = _store.Current;
            if (profile?.Hideout == null || profile.Hideout.Mess != null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return false;
            var updated = profile.Clone();
            updated.Hideout.Mess = HideoutMessPolicy.Seed(_catalog.Mess, _catalog.Furniture, profile);
            return ProfileTransaction.Commit(_store, profile, updated, string.Empty).Success;
        }

        /// <param name="byPlayer">The men throw away whatever they find.</param>
        public TradeResult Clean(string messId, bool byPlayer)
        {
            var profile = _store.Current;
            if (profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : "Closed while a raid or siege is unresolved.");
            var updated = profile.Clone();
            var mess = updated.Hideout.Mess?.Find(m => m != null && m.Id == messId);
            if (mess == null)
                return ProfileTransaction.Fail(profile, "Already clean.");
            updated.Hideout.Mess.Remove(mess);
            var message = string.Empty;
            var find = byPlayer ? HideoutMessPolicy.FindIn(_catalog.Mess, mess) : null;
            var known = _catalog.FindItem(find?.TypeId);
            if (known != null && find.Amount > 0)
            {
                var item = new SerializedItem { TypeId = find.TypeId, Amount = find.Amount, Durability = -1f };
                if (ProfileTransaction.Place(item, _catalog, updated.HomeInventory.Stash, updated.HomeInventory.PlayerInventory) > 0)
                    updated.OverflowItems.Add(item);
                message = "+" + find.Amount + " " + known.DisplayName;
            }
            return ProfileTransaction.Commit(_store, profile, updated, message);
        }
    }
}
