using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>content/weapon_parts.json: what can be fitted to weapons. All values are factors, 1 changes nothing.</summary>
    public sealed class WeaponPartsConfig
    {
        public int Version { get; set; } = 1;
        public List<WeaponPart> Parts { get; set; } = new List<WeaponPart>();
    }

    public sealed class WeaponPart
    {
        public string PartId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        /// <summary>For the page of the bench.</summary>
        public string ShortName { get; set; } = string.Empty;
        /// <summary>A weapon carries one part per slot.</summary>
        public string Slot { get; set; } = string.Empty;
        /// <summary>The weapons it fits.</summary>
        public List<string> TypeIds { get; set; } = new List<string>();
        /// <summary>The loose part. Empty for a change to the weapon itself.</summary>
        public string ItemTypeId { get; set; } = string.Empty;
        /// <summary>Never comes off again.</summary>
        public bool Permanent { get; set; }
        /// <summary>Shots or hits until it is worn out, 0 for never.</summary>
        public int Shots { get; set; }

        public float Damage { get; set; } = 1f;
        public float Spread { get; set; } = 1f;
        /// <summary>How fast the aim narrows.</summary>
        public float Handling { get; set; } = 1f;
        public float Recoil { get; set; } = 1f;
        /// <summary>How much further the aim opens while walking.</summary>
        public float WalkSpread { get; set; } = 1f;
        public float Noise { get; set; } = 1f;
        /// <summary>No flash, and a muffled shot.</summary>
        public bool Quiet { get; set; }
        /// <summary>Units. Damage falls from here on, down to <see cref="LeastDamage"/>. 0: the same at any distance.</summary>
        public float FullDamageTo { get; set; }
        public float LeastDamageFrom { get; set; }
        public float LeastDamage { get; set; } = 1f;
        /// <summary>How fast it reloads and fires.</summary>
        public float Reload { get; set; } = 1f;
        public float Rate { get; set; } = 1f;
        /// <summary>The angle of sight while aiming.</summary>
        public float Fov { get; set; } = 1f;
        /// <summary>How much farther one sees while aiming. 1: no farther.</summary>
        public float Zoom { get; set; } = 1f;
        /// <summary>The stamina and the condition a swing costs, how far it reaches and how fast it is.</summary>
        public float Stamina { get; set; } = 1f;
        public float Wear { get; set; } = 1f;
        public float Reach { get; set; } = 1f;
        public float Swing { get; set; } = 1f;
        /// <summary>Damage per second after a hit, and for how long.</summary>
        public float Bleed { get; set; }
        public float BleedSeconds { get; set; }
        /// <summary>The victim's speed after a hit, and for how long.</summary>
        public float Slow { get; set; } = 1f;
        public float SlowSeconds { get; set; }
        /// <summary>How often a hit breaks off what the victim does.</summary>
        public float Stagger { get; set; }
        /// <summary>Units the victim is dragged closer.</summary>
        public float Pull { get; set; }
        /// <summary>Seconds it burns once lit. The first swing lights it, then it is used up.</summary>
        public float Burn { get; set; }
        /// <summary>Damage per second to whoever is hit while it burns.</summary>
        public float BurnDamage { get; set; }
        /// <summary>The boss who leaves it. A weapon takes one such part.</summary>
        public string BossId { get; set; } = string.Empty;
        /// <summary>Damage to whoever looks the other way.</summary>
        public float Behind { get; set; } = 1f;
        /// <summary>Seconds a charged blow puts the victim on the ground.</summary>
        public float Down { get; set; }
        /// <summary>Seconds one can see where whoever was hit is.</summary>
        public float Marks { get; set; }
        /// <summary>Seconds dogs wait before their first bite.</summary>
        public float DogsWait { get; set; }
        /// <summary>How fast he walks while aiming.</summary>
        public float AimWalk { get; set; } = 1f;
        /// <summary>Seconds of light from one battery, while aiming.</summary>
        public int Light { get; set; }
        /// <summary>Rounds in the weapon, by weapon.</summary>
        public Dictionary<string, int> Clips { get; set; } = new Dictionary<string, int>();

        /// <summary>The bench level that makes it, or that makes the change if it is no item.</summary>
        public int Level { get; set; } = 1;
        public int Fuel { get; set; }
        public List<RecipeIngredientSpec> Materials { get; set; } = new List<RecipeIngredientSpec>();

        public bool IsBoss => !string.IsNullOrEmpty(BossId);
        /// <summary>What is counted down on the part itself.</summary>
        internal int Life => Shots > 0 ? Shots : Light;
    }

    /// <summary>A value that a change of parts moves. The weapon as it is counts as 100, unless it is a number of its own.</summary>
    public sealed class WeaponPartChange
    {
        public string Name { get; set; }
        public string Value { get; set; }
        public bool Better { get; set; }
    }

    /// <summary>
    /// Fitted parts are kept in the list of upgrades every item already has, as "part:id" or "part:id:shots left", so
    /// they go wherever the weapon goes.
    /// </summary>
    public static class WeaponPartPolicy
    {
        public const string Prefix = "part:";

        public static bool IsPart(string upgradeId)
        {
            return upgradeId != null && upgradeId.StartsWith(Prefix, StringComparison.Ordinal);
        }

        /// <summary>The id without what is left of it, or null for an ordinary upgrade.</summary>
        public static string PartIdOf(string upgradeId)
        {
            if (!IsPart(upgradeId))
                return null;
            var end = upgradeId.IndexOf(':', Prefix.Length);
            return end < 0 ? upgradeId.Substring(Prefix.Length) : upgradeId.Substring(Prefix.Length, end - Prefix.Length);
        }

        /// <summary>Shots left, or 0 for a part that does not wear. Nonsense counts as a new part.</summary>
        public static int ShotsLeft(WeaponPart part, string upgradeId)
        {
            if (part == null || part.Life <= 0)
                return 0;
            var end = IsPart(upgradeId) ? upgradeId.IndexOf(':', Prefix.Length) : -1;
            return end >= 0 && int.TryParse(upgradeId.Substring(end + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var left) && left > 0
                ? Math.Min(left, part.Life)
                : part.Life;
        }

        public static string UpgradeIdOf(WeaponPart part, int shotsLeft = 0)
        {
            if (part == null) throw new ArgumentNullException(nameof(part));
            return part.Life <= 0 || shotsLeft <= 0 || shotsLeft >= part.Life
                ? Prefix + part.PartId
                : Prefix + part.PartId + ":" + shotsLeft.ToString(CultureInfo.InvariantCulture);
        }

        public static WeaponPart Find(WeaponPartsConfig config, string partId)
        {
            return string.IsNullOrEmpty(partId) ? null : config?.Parts?.FirstOrDefault(p => p != null && string.Equals(p.PartId, partId, StringComparison.Ordinal));
        }

        public static WeaponPart FindByItem(WeaponPartsConfig config, string itemTypeId)
        {
            return string.IsNullOrEmpty(itemTypeId) ? null : config?.Parts?.FirstOrDefault(p => p != null && string.Equals(p.ItemTypeId, itemTypeId, StringComparison.Ordinal));
        }

        public static bool Fits(WeaponPart part, string weaponTypeId)
        {
            return part?.TypeIds != null && weaponTypeId != null && part.TypeIds.Contains(weaponTypeId, StringComparer.Ordinal);
        }

        /// <summary>The parts on a weapon, in the order they were fitted.</summary>
        public static List<WeaponPart> PartsOf(WeaponPartsConfig config, IEnumerable<string> upgradeIds)
        {
            return (upgradeIds ?? Enumerable.Empty<string>()).Select(id => Find(config, PartIdOf(id))).Where(p => p != null).ToList();
        }

        /// <summary>Why this part cannot go on this weapon, or null.</summary>
        public static string Refusal(WeaponPartsConfig config, SerializedItem weapon, WeaponPart part)
        {
            if (weapon == null || part == null)
                return "NO PART";
            if (InventoryOperations.IsIssued(weapon))
                return "ISSUED";
            if (weapon.IsRecipe || !Fits(part, weapon.TypeId))
                return "DOES NOT FIT";
            var fitted = PartsOf(config, weapon.UpgradeIds);
            if (part.IsBoss && fitted.Any(p => p.IsBoss && p.Slot != part.Slot))
                return "BOSS LIMIT";
            var there = fitted.FirstOrDefault(p => p.Slot == part.Slot);
            return there == null ? null : there.PartId == part.PartId && part.Shots <= 0 ? "ALREADY FITTED" : there.Permanent ? "PERMANENT PART" : null;
        }

        /// <summary>
        /// Puts the part on. <paramref name="removed"/> is the part that was in its slot and must go back to the owner,
        /// as it is kept on the weapon. Null when the slot was empty.
        /// </summary>
        public static void Fit(WeaponPartsConfig config, SerializedItem weapon, WeaponPart part, int shotsLeft, out string removed)
        {
            var refusal = Refusal(config, weapon, part);
            if (refusal != null)
                throw new InvalidOperationException(refusal);
            weapon.UpgradeIds = weapon.UpgradeIds ?? new List<string>();
            removed = weapon.UpgradeIds.FirstOrDefault(id => Find(config, PartIdOf(id))?.Slot == part.Slot);
            if (removed != null)
                weapon.UpgradeIds.Remove(removed);
            weapon.UpgradeIds.Add(UpgradeIdOf(part, shotsLeft));
        }

        /// <summary>Takes the part out of a slot. Null when there is none, or none that comes off.</summary>
        public static string Remove(WeaponPartsConfig config, SerializedItem weapon, string slot)
        {
            var id = weapon?.UpgradeIds?.FirstOrDefault(u => Find(config, PartIdOf(u))?.Slot == slot);
            if (id == null || Find(config, PartIdOf(id)).Permanent)
                return null;
            weapon.UpgradeIds.Remove(id);
            return id;
        }

        /// <summary>
        /// The upgrade after one shot: the same text if it does not wear, null once it is worn out.
        /// </summary>
        public static string AfterShot(WeaponPartsConfig config, string upgradeId)
        {
            var part = Find(config, PartIdOf(upgradeId));
            if (part == null || part.Shots <= 0)
                return upgradeId;
            var left = ShotsLeft(part, upgradeId) - 1;
            return left <= 0 ? null : UpgradeIdOf(part, left);
        }

        /// <summary>How a shot sounds with these parts. 1 and 1 for the weapon as it is.</summary>
        public static void ShotSound(IEnumerable<WeaponPart> parts, out float volume, out float pitch)
        {
            var fitted = (parts ?? Enumerable.Empty<WeaponPart>()).Where(p => p != null).ToList();
            var quiet = fitted.Any(p => p.Quiet);
            volume = quiet ? 0.35f : 1f;
            // A cut barrel booms, a brake on the muzzle cracks.
            pitch = quiet ? 0.8f : fitted.Any(p => p.Permanent) ? 0.84f : fitted.Any(p => p.Noise > 1f) ? 1.12f : 1f;
        }

        /// <summary>The share of the damage that is left at this distance.</summary>
        public static float DamageAt(IEnumerable<WeaponPart> parts, float distance)
        {
            var share = 1f;
            foreach (var part in parts ?? Enumerable.Empty<WeaponPart>())
            {
                if (part == null || part.FullDamageTo <= 0f || distance <= part.FullDamageTo)
                    continue;
                var way = part.LeastDamageFrom <= part.FullDamageTo ? 1f : Math.Min(1f, (distance - part.FullDamageTo) / (part.LeastDamageFrom - part.FullDamageTo));
                share *= 1f + (part.LeastDamage - 1f) * way;
            }

            return share;
        }

        /// <summary>Rounds this weapon holds with these parts.</summary>
        public static int ClipOf(string weaponTypeId, IEnumerable<WeaponPart> parts, int native)
        {
            foreach (var part in parts ?? Enumerable.Empty<WeaponPart>())
            {
                if (part?.Clips != null && weaponTypeId != null && part.Clips.TryGetValue(weaponTypeId, out var clip) && clip > 0)
                    return clip;
            }

            return native;
        }

        /// <summary>What it changes to go from some parts to others.</summary>
        public static List<WeaponPartChange> Compare(string weaponTypeId, int nativeClip, List<WeaponPart> before, List<WeaponPart> after)
        {
            var changes = new List<WeaponPartChange>();
            void Add(string name, Func<WeaponPart, float> value, bool moreIsBetter, bool asTime = false)
            {
                var ratio = Factor(after, value) / Factor(before, value);
                if (asTime)
                    ratio = 1f / ratio;
                var percent = (int)Math.Round(ratio * 100f);
                if (percent != 100)
                    changes.Add(new WeaponPartChange { Name = name, Value = "100 > " + percent.ToString(CultureInfo.InvariantCulture), Better = percent > 100 == moreIsBetter });
            }

            Add("DAMAGE", p => p.Damage, true);
            Add("SWING", p => p.Swing, true);
            Add("REACH", p => p.Reach, true);
            Add("STAMINA", p => p.Stamina, false);
            Add("WEAR", p => p.Wear, false);
            Add("SPREAD", p => p.Spread, false);
            Add("AIM TIME", p => p.Handling, false, true);
            Add("RECOIL", p => p.Recoil, false);
            Add("WALK AIM", p => p.WalkSpread, false);
            Add("NOISE", p => p.Noise, false);
            Add("RELOAD", p => p.Reload, false, true);
            Add("FIRE RATE", p => p.Rate, true);
            Add("AIM WALK", p => p.AimWalk, true);
            Add("BEHIND", p => p.Behind, true);
            Add("VIEW", p => p.Zoom, true);
            Add("ANGLE", p => p.Fov, true);
            int clip = ClipOf(weaponTypeId, before, nativeClip), larger = ClipOf(weaponTypeId, after, nativeClip);
            if (clip != larger)
                changes.Add(new WeaponPartChange { Name = "ROUNDS", Value = clip + " > " + larger, Better = larger > clip });
            float reach = Reach(before), next = Reach(after);
            if (reach != next)
                changes.Add(new WeaponPartChange { Name = "RANGE", Value = next <= 0f ? "FULL" : (int)Math.Round(next / 20f) + " M", Better = next <= 0f });
            void Effect(string name, Func<List<WeaponPart>, string> of)
            {
                string old = of(before), now = of(after);
                if (old != now)
                    changes.Add(new WeaponPartChange { Name = name, Value = now ?? "NONE", Better = now != null });
            }

            string Number(float value) => value.ToString("0.#", CultureInfo.InvariantCulture);
            Effect("BLEEDING", all => all.Where(p => p.Bleed > 0f).Select(p => Number(p.Bleed * p.BleedSeconds) + " IN " + Number(p.BleedSeconds) + " S").FirstOrDefault());
            Effect("SLOWS", all => all.Where(p => p.SlowSeconds > 0f).Select(p => Number(100f - 100f * p.Slow) + "%  " + Number(p.SlowSeconds) + " S").FirstOrDefault());
            Effect("STAGGERS", all => all.Where(p => p.Stagger > 0f).Select(p => Number(100f * p.Stagger) + "%").FirstOrDefault());
            Effect("PULLS", all => all.Where(p => p.Pull > 0f).Select(p => Number(p.Pull / 20f) + " M").FirstOrDefault());
            Effect("BURNS", all => all.Where(p => p.Burn > 0f).Select(p => Number(p.Burn) + " S ONCE").FirstOrDefault());
            Effect("KNOCKS", all => all.Where(p => p.Down > 0f).Select(p => "DOWN  " + Number(p.Down) + " S").FirstOrDefault());
            Effect("MARKS", all => all.Where(p => p.Marks > 0f).Select(p => Number(p.Marks) + " S").FirstOrDefault());
            Effect("DOGS WAIT", all => all.Where(p => p.DogsWait > 0f).Select(p => Number(p.DogsWait) + " S").FirstOrDefault());
            Effect("LIGHT", all => all.Where(p => p.Light > 0).Select(p => Number(p.Light / 60f) + " MIN").FirstOrDefault());
            void Flaw(string name, Func<List<WeaponPart>, string> of)
            {
                string old = of(before), now = of(after);
                if (old != now)
                    changes.Add(new WeaponPartChange { Name = name, Value = now ?? "NONE", Better = now == null });
            }

            Flaw("SEEN", all => all.Where(p => p.Light > 0).Select(p => "FARTHER").FirstOrDefault());
            var worn = after.FirstOrDefault(p => p.Shots > 0 && !before.Contains(p));
            if (worn != null)
                changes.Add(new WeaponPartChange { Name = "LASTS", Value = worn.Shots + (MeleeSlots.Contains(worn.Slot) ? " HITS" : " SHOTS"), Better = false });
            return changes;
        }

        private static float Reach(IEnumerable<WeaponPart> parts)
        {
            return parts.Select(p => p.FullDamageTo).Where(d => d > 0f).DefaultIfEmpty(0f).Min();
        }

        public static bool IsGun(ContentCatalog catalog, string typeId)
        {
            return string.Equals(catalog?.FindItem(typeId)?.Category, "firearm", StringComparison.OrdinalIgnoreCase) && SlotsOf(catalog.WeaponParts, typeId).Count > 0;
        }

        /// <summary>Guns of v0.8.9 and v0.8.10 kept their dirt among their upgrades.</summary>
        public static bool IsFormerDirt(string upgradeId)
        {
            return upgradeId != null && upgradeId.StartsWith("dirt:", StringComparison.Ordinal);
        }

        /// <summary>The slots of this very weapon. Parts from before its type stopped taking them can still be removed.</summary>
        public static List<string> SlotsOn(WeaponPartsConfig config, SerializedItem weapon)
        {
            var own = SlotsOf(config, weapon?.TypeId);
            var fitted = PartsOf(config, weapon?.UpgradeIds);
            return Slots.Where(slot => own.Contains(slot) || fitted.Any(p => p.Slot == slot && !p.Permanent)).ToList();
        }

        /// <summary>The slots a weapon has, in the order of the bench. None for the staff and the knife, which cannot be repaired.</summary>
        public static List<string> SlotsOf(WeaponPartsConfig config, string weaponTypeId)
        {
            return Slots.Where(slot => config?.Parts?.Any(p => p != null && p.Slot == slot && Fits(p, weaponTypeId)) ?? false).ToList();
        }

        public static readonly string[] MeleeSlots = { "head", "handle", "wrap" };
        public static readonly string[] Slots = { "top", "action", "stock", "muzzle", "barrel", "feed", "head", "handle", "wrap" };

        /// <summary>What the upgrades of the game's own workbench are now, by the end of their name. The first that fits.</summary>
        private static readonly Dictionary<string, string[]> Former = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "moreNails", new[] { "nails" } }, { "sharper", new[] { "ground_edge" } }, { "lighter", new[] { "rag_wrap" } }, { "hardened", new[] { "wire_wrap" } },
            { "betterMaterials", new[] { "pipe_handle", "wire_wrap" } }, { "doubleEdge", new[] { "pipe_handle", "wire_wrap" } }
        };

        /// <summary>Upgrades as they are kept now. One that finds its slot taken stays what it was, and goes on working.</summary>
        public static List<string> Renewed(WeaponPartsConfig config, string weaponTypeId, IEnumerable<string> upgradeIds)
        {
            var kept = (upgradeIds ?? Enumerable.Empty<string>()).Where(id => !IsFormerDirt(id)).ToList();
            for (var i = 0; i < kept.Count; i++)
            {
                if (string.IsNullOrEmpty(kept[i]) || IsPart(kept[i]) || !Former.TryGetValue(kept[i].Substring(kept[i].LastIndexOf('_') + 1), out var now))
                    continue;
                var part = now.Select(id => Find(config, id)).FirstOrDefault(p => Fits(p, weaponTypeId) && PartsOf(config, kept).All(other => other.Slot != p.Slot));
                if (part != null)
                    kept[i] = UpgradeIdOf(part);
            }

            return kept;
        }

        /// <summary>What the parts on a weapon add to its price. A part that wears counts for what is left of it.</summary>
        public static double WorthOnWeapon(WeaponPartsConfig config, SerializedItem weapon, Func<string, double> priceOf)
        {
            if (weapon?.UpgradeIds == null || weapon.UpgradeIds.Count == 0 || FindByItem(config, weapon.TypeId) != null)
                return 0.0;
            return weapon.UpgradeIds.Select(id => new { Id = id, Part = Find(config, PartIdOf(id)) })
                .Where(p => p.Part != null && !p.Part.Permanent && Fits(p.Part, weapon.TypeId)).Sum(p => priceOf(p.Part.ItemTypeId) * ShareLeft(p.Part, p.Id));
        }

        /// <summary>How much of a loose part is left, 1 for everything else.</summary>
        public static double LooseShare(WeaponPartsConfig config, SerializedItem item)
        {
            var id = item?.UpgradeIds?.FirstOrDefault(IsPart);
            var part = id != null ? FindByItem(config, item.TypeId) : null;
            return part != null ? ShareLeft(part, id) : 1.0;
        }

        private static double ShareLeft(WeaponPart part, string upgradeId)
        {
            return part.Shots <= 0 ? 1.0 : ShotsLeft(part, upgradeId) / (double)part.Shots;
        }

        /// <summary>One factor of all parts together.</summary>
        public static float Factor(IEnumerable<WeaponPart> parts, Func<WeaponPart, float> value)
        {
            return (parts ?? Enumerable.Empty<WeaponPart>()).Where(p => p != null).Aggregate(1f, (all, p) => all * value(p));
        }
    }
}
