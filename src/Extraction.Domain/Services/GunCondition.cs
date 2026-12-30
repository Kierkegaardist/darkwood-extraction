using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Inventory;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// How dirty a gun is. Kept like its parts in the list of upgrades, as "dirt:n", so it goes wherever the gun goes.
    /// A gun without it is clean. One shot is one point.
    /// </summary>
    public static class GunCondition
    {
        public const string Prefix = "dirt:";
        /// <summary>The points of a gun that is at 0%: three shots for one percent.</summary>
        public const int Most = 300;
        /// <summary>A gun jams only below this share.</summary>
        public const float JamsBelow = 0.5f;
        public const float WorstJam = 1f / 12f;
        /// <summary>The first shot after a pause this long never jams.</summary>
        public const float PauseSeconds = 10f;
        /// <summary>In water, and anywhere in the swamp.</summary>
        public const float WetFactor = 2f;
        /// <summary>What a gun at 0% loses of its price.</summary>
        private const double PriceLoss = 0.25;
        /// <summary>One raid in the hands of a man of the team, and his men with REPAIR duty clean from here on.</summary>
        public const int RaidDirt = 30;
        public const int CleanedPerRaid = 2;

        public static bool Is(string upgradeId)
        {
            return upgradeId != null && upgradeId.StartsWith(Prefix, StringComparison.Ordinal);
        }

        public static string IdOf(int dirt)
        {
            return Prefix + Math.Min(Most, dirt).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>0 for clean, up to <see cref="Most"/>. Nonsense counts as clean.</summary>
        public static int DirtOf(IEnumerable<string> upgradeIds)
        {
            var id = upgradeIds?.FirstOrDefault(Is);
            return id != null && int.TryParse(id.Substring(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var dirt) ? Math.Max(0, Math.Min(Most, dirt)) : 0;
        }

        public static void Set(SerializedItem gun, int dirt)
        {
            gun.UpgradeIds = (gun.UpgradeIds ?? new List<string>()).Where(id => !Is(id)).ToList();
            if (dirt > 0)
                gun.UpgradeIds.Add(IdOf(dirt));
        }

        /// <summary>1 for a clean gun.</summary>
        public static float ShareOf(int dirt)
        {
            return 1f - Math.Max(0, Math.Min(Most, dirt)) / (float)Most;
        }

        public static int PercentOf(int dirt)
        {
            return (int)Math.Round(ShareOf(dirt) * 100f);
        }

        /// <summary>For a gun found in this share of its best shape.</summary>
        public static int DirtAt(double share)
        {
            return (int)Math.Round((1.0 - Math.Max(0.0, Math.Min(1.0, share))) * Most);
        }

        /// <summary>What one shot adds. Part of a point is a chance.</summary>
        public static int AfterShot(int dirt, IEnumerable<WeaponPart> parts, bool wet, double roll)
        {
            var more = WeaponPartPolicy.Factor(parts, p => p.Dirt) * (wet ? WetFactor : 1f);
            var whole = (int)Math.Floor(more);
            return Math.Min(Most, dirt + whole + (roll < more - whole ? 1 : 0));
        }

        /// <summary>Per shot.</summary>
        public static float JamChance(int dirt, IEnumerable<WeaponPart> parts)
        {
            var from = Math.Max(JamsBelow, (parts ?? Enumerable.Empty<WeaponPart>()).Select(p => p.JamsBelow).DefaultIfEmpty(0f).Max());
            var share = ShareOf(dirt);
            return share >= from ? 0f : WorstJam * (float)Math.Pow((from - share) / from, 1.5);
        }

        public static double Worth(SerializedItem item)
        {
            return 1.0 - PriceLoss * (1.0 - ShareOf(DirtOf(item?.UpgradeIds)));
        }

        public static bool IsGun(ContentCatalog catalog, string typeId)
        {
            return string.Equals(catalog?.FindItem(typeId)?.Category, "firearm", StringComparison.OrdinalIgnoreCase)
                && WeaponPartPolicy.SlotsOf(catalog.WeaponParts, typeId).Count > 0;
        }

        /// <summary>A raid in the hands of those who came along.</summary>
        public static void DirtySquad(IEnumerable<Person> squad, bool wet)
        {
            foreach (var gun in squad.Select(p => p.Weapon).Where(w => w != null))
                Set(gun, DirtOf(gun.UpgradeIds) + (int)(RaidDirt * (wet ? WetFactor : 1f)));
        }

        /// <summary>The dirtiest first. One line per man.</summary>
        public static List<string> CleanWhileAway(ContentCatalog catalog, CampaignProfile profile, IEnumerable<Person> cleaners)
        {
            var lines = new List<string>();
            var dirty = new Queue<SerializedItem>(TeamPolicy.Members(profile).Select(p => p.Weapon).Where(w => w != null && DirtOf(w.UpgradeIds) > 0).OrderByDescending(w => DirtOf(w.UpgradeIds)));
            foreach (var man in cleaners)
            {
                var done = 0;
                for (; done < CleanedPerRaid + TeamPolicy.RankOf(catalog.Team, man) && dirty.Count > 0; done++)
                    Set(dirty.Dequeue(), 0);
                if (done > 0)
                    lines.Add(man.Name + ": " + done + (done == 1 ? " GUN CLEANED" : " GUNS CLEANED"));
            }

            return lines;
        }
    }

    /// <summary>Every boss has one part that nobody can make or sell.</summary>
    public static class BossPartPolicy
    {
        public const double Chance = 0.25;

        public static WeaponPart Of(WeaponPartsConfig config, string bossId)
        {
            return string.IsNullOrEmpty(bossId) ? null : config?.Parts?.FirstOrDefault(p => p != null && string.Equals(p.BossId, bossId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The part he leaves, or null. Sure until the player has come home from a raid in which he left it.</summary>
        public static WeaponPart Roll(WeaponPartsConfig config, CampaignProfile profile, string bossId, double roll)
        {
            var part = Of(config, bossId);
            return part != null && (profile?.Hideout?.BossPartsLeft?.Contains(part.PartId) != true || roll < Chance) ? part : null;
        }

        public static void Record(CampaignProfile profile, IEnumerable<string> partIds)
        {
            foreach (var id in (partIds ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrEmpty(id) && !profile.Hideout.BossPartsLeft.Contains(id)))
                profile.Hideout.BossPartsLeft.Add(id);
        }
    }
}
