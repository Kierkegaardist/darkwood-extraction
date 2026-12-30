using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>One item a person in a raid or base offers to sell.</summary>
    public sealed class PersonOffer
    {
        public string OfferId { get; set; } = string.Empty;
        public string TypeId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int Amount { get; set; } = 1;
        public int Price { get; set; }
    }

    /// <summary>What a man thinks of the player at the moment of a deal.</summary>
    public sealed class DealStance
    {
        public bool IsOutsider { get; set; }
        public bool IsMember { get; set; }
        public bool IsFriendly { get; set; }
        public bool IsFriend { get; set; }
        /// <summary>0 to PersonBondPolicy.FriendBond.</summary>
        public int Bond { get; set; }
        /// <summary>By which he multiplies his prices since the player has haggled.</summary>
        public double Haggle { get; set; } = 1.0;
    }

    /// <summary>What a man wants for coming along: nothing, credits or goods.</summary>
    public sealed class EscortTerms
    {
        public bool Available { get; set; }
        public string Refusal { get; set; } = string.Empty;
        public int Price { get; set; }
        public string GoodsTypeId { get; set; } = string.Empty;
        public string GoodsName { get; set; } = string.Empty;
        public int GoodsAmount { get; set; }
        /// <summary>After which he leaves. 0 for the whole raid.</summary>
        public int Minutes { get; set; }
    }

    /// <summary>Mutants to kill during this raid.</summary>
    public sealed class PersonJob
    {
        public int Kills { get; set; }
        public int Credits { get; set; }
        public int Bond { get; set; }
    }

    /// <summary>
    /// Pure rules for interacting with people in raids and bases: intel, stash tips, escort hiring, field medical aid,
    /// pocket barter and small jobs. Everybody has prices of his own, which follow the quality of what he sells, and
    /// goods always cost more than any merchant pays for them. For gifts see <see cref="PersonBondPolicy"/>.
    /// </summary>
    public static class PersonDealPolicy
    {
        private const int MarkPrice = 10;
        private const int OutsiderMarkPrice = 13;
        private const int FactionIntelMarks = 5;
        private const int OutsiderIntelMarks = 3;
        private const int FactionStashPrice = 75;
        private const int OutsiderStashPrice = 60;
        private const double SecondTipShare = 0.7;
        private const int EscortBase = 100;
        private const double MemberEscortShare = 0.5;
        private const double StrangerEscortShare = 1.25;
        private const int MedicPatchPrice = 55;
        private const int PlainPatchPrice = 35;

        private const double FriendlyDiscount = 0.90;
        private const double FriendDiscount = 0.80;
        private const int MinProfitMarginPerUnit = 5;
        private const double SecondPocketChance = 0.55;

        /// <summary>How far apart people are: some are cheap, some are dear, and they stay that way.</summary>
        private const double GreedSpread = 0.15;
        /// <summary>On top of that, from raid to raid and from one matter to the next.</summary>
        private const double MoodSpread = 0.05;

        private sealed class PoolEntry
        {
            public string TypeId;
            public int Amount;

            public PoolEntry(string typeId, int amount = 1)
            {
                TypeId = typeId;
                Amount = amount;
            }
        }

        private static readonly PoolEntry[] MedicPocket =
        {
            new PoolEntry("bandages"),
            new PoolEntry("alcohol"),
            new PoolEntry("pills")
        };

        private static readonly PoolEntry[] MedicHighPocket =
        {
            new PoolEntry("bandages_alcohol"),
            new PoolEntry("bandages"),
            new PoolEntry("pills")
        };

        private static readonly PoolEntry[] ScoutPocket =
        {
            new PoolEntry("flare"),
            new PoolEntry("battery9v"),
            new PoolEntry("lockpick")
        };

        private static readonly PoolEntry[] CarrierPocket =
        {
            new PoolEntry("rag", 2),
            new PoolEntry("wire", 2),
            new PoolEntry("tape"),
            new PoolEntry("junk", 2)
        };

        private static readonly PoolEntry[] GeneralPocket =
        {
            new PoolEntry("bandages"),
            new PoolEntry("bread"),
            new PoolEntry("alcohol"),
            new PoolEntry("flare"),
            new PoolEntry("lockpick"),
            new PoolEntry("rag", 2),
            new PoolEntry("nail", 4),
            new PoolEntry("wire", 2),
            new PoolEntry("matchstick", 8),
            new PoolEntry("potato_01")
        };

        /// <summary>What he is paid with, if he does not want credits.</summary>
        private static readonly string[] EscortGoods = { "bandages", "alcohol", "bread", "meat", "lockpick", "flare", "battery9v", "pills", "tape" };

        /// <summary>0.85 to 1.15, for good.</summary>
        public static double Greed(Person person)
        {
            return 1.0 + GreedSpread * (2.0 * Rng(person, "greed", 0).NextDouble() - 1.0);
        }

        private static double PriceFactor(Person person, string matter, int worldSeed)
        {
            return Greed(person) * (1.0 + MoodSpread * (2.0 * Rng(person, "mood/" + matter, worldSeed).NextDouble() - 1.0));
        }

        internal static Random Rng(Person person, string matter, int worldSeed)
        {
            return new Random(PeopleRoster.Hash((person?.Id ?? string.Empty) + "|" + matter + "|" + worldSeed));
        }

        /// <summary>What he is worth as a fighter, 1 for a plain man with some skill: his gun, his traits and what he has been through.</summary>
        public static double Worth(Person person)
        {
            if (person == null)
                return 1.0;
            var worth = 0.75 + (PeopleRoster.IsGunman(person.Model) ? 0.3 : 0.0) + Math.Min(0.2, 0.02 * Math.Max(0, person.Raids));
            foreach (var trait in person.Traits ?? new List<string>())
                worth += trait == PeopleRoster.GoodShot || trait == PeopleRoster.Tough ? 0.2 : trait == PeopleRoster.Carrier ? 0.1 : 0.15;
            return worth;
        }

        private static double Discount(DealStance stance)
        {
            if (stance.IsFriend)
                return FriendDiscount;
            var bond = 1.0 - (1.0 - FriendDiscount) * Math.Max(0, Math.Min(PersonBondPolicy.FriendBond, stance.Bond)) / PersonBondPolicy.FriendBond;
            return Math.Min(stance.IsFriendly || stance.IsMember ? FriendlyDiscount : 1.0, bond);
        }

        private static int Credits(double value)
        {
            return Math.Max(1, (int)Math.Round(value, MidpointRounding.AwayFromZero));
        }

        /// <summary>To the next 5, for prices nobody would haggle over by the credit.</summary>
        private static int Round5(double value)
        {
            return Math.Max(5, (int)Math.Round(value / 5.0, MidpointRounding.AwayFromZero) * 5);
        }

        /// <summary>Map marks are never sold by people inside their own base.</summary>
        public static bool CanBuyMapMarks(bool isBase)
        {
            return !isBase;
        }

        /// <summary>How much of the map he knows. A scout knows more.</summary>
        public static int MapMarksCount(Person person, bool isOutsider, int worldSeed)
        {
            return (isOutsider ? OutsiderIntelMarks : FactionIntelMarks) + Rng(person, "marks", worldSeed).Next(-1, 2) + (person != null && person.Has(PeopleRoster.Scout) ? 2 : 0);
        }

        /// <summary>By the mark.</summary>
        public static int MapMarksPrice(Person person, DealStance stance, int worldSeed, int marks)
        {
            if (stance.IsMember || stance.IsFriend)
                return 0;
            return Credits(marks * (stance.IsOutsider ? OutsiderMarkPrice : MarkPrice) * PriceFactor(person, "marks", worldSeed) * ServiceDiscount(stance));
        }

        /// <summary>Those his faction likes pay half.</summary>
        private static double ServiceDiscount(DealStance stance)
        {
            return (stance.IsFriendly && !stance.IsOutsider ? 0.5 : Discount(stance)) * stance.Haggle;
        }

        /// <summary>Stash tips only apply in field raids while at least one unraided stash remains.</summary>
        public static bool CanBuyStashTip(bool isBase, bool hasUnraidedStash)
        {
            return !isBase && hasUnraidedStash;
        }

        /// <summary>A scout knows of two.</summary>
        public static int StashTipCount(Person person)
        {
            return person != null && person.Has(PeopleRoster.Scout) ? 2 : 1;
        }

        public static int StashTipPrice(Person person, DealStance stance, int worldSeed, int stashes)
        {
            if (stance.IsMember || stance.IsFriend)
                return 0;
            return Credits((stance.IsOutsider ? OutsiderStashPrice : FactionStashPrice) * (1.0 + SecondTipShare * Math.Max(0, stashes - 1))
                * PriceFactor(person, "stash", worldSeed) * ServiceDiscount(stance));
        }

        /// <summary>
        /// On what terms he comes along. The better the man the more he costs, and not everybody wants credits or has
        /// time for a whole raid. Friends come for nothing.
        /// </summary>
        /// <param name="health">His health now, as a share of the maximum.</param>
        public static EscortTerms TermsFor(Person person, DealStance stance, int worldSeed, ContentCatalog catalog, double health)
        {
            if (stance.IsFriend)
                return new EscortTerms { Available = true };
            if (!stance.IsMember && !stance.IsFriendly && stance.Bond < PersonBondPolicy.TrustedBond)
                return new EscortTerms { Refusal = "REP +3 OR BOND " + PersonBondPolicy.TrustedBond };

            var rng = Rng(person, "escort", worldSeed);
            var roll = rng.NextDouble();
            if (!stance.IsMember && roll < 0.12)
                return new EscortTerms { Refusal = "NOT FOR HIRE" };

            var share = stance.IsMember ? MemberEscortShare : stance.IsFriendly ? 1.0 : StrangerEscortShare;
            var full = EscortBase * Worth(person) * share * PriceFactor(person, "escort", worldSeed) * (0.5 + 0.5 * Math.Max(0.0, Math.Min(1.0, health)))
                * (1.0 - 0.2 * Math.Max(0, Math.Min(PersonBondPolicy.FriendBond, stance.Bond)) / PersonBondPolicy.FriendBond);
            var terms = new EscortTerms { Available = true };
            if (roll >= 0.72)
            {
                var goods = EscortGoods.Select(id => catalog?.FindItem(id)).Where(item => item != null && item.BaseBuyPrice > 0).ToList();
                if (goods.Count > 0)
                {
                    var item = goods[rng.Next(goods.Count)];
                    terms.GoodsTypeId = item.TypeId;
                    terms.GoodsName = item.DisplayName;
                    // Goods have to be found and carried, so they count for a little more than they cost.
                    terms.GoodsAmount = Math.Max(1, Math.Min(4, (int)Math.Round(full * 0.9 / item.BaseBuyPrice)));
                    return terms;
                }
            }

            if (roll >= 0.45)
            {
                terms.Minutes = rng.Next(5, 10);
                full *= 0.2 + terms.Minutes / 18.0;
            }

            terms.Price = Round5(full * stance.Haggle);
            return terms;
        }

        public const int ExtendMinutes = 5;

        /// <summary>For more time from a man who has come along for a while.</summary>
        public static int ExtendPrice(Person person, DealStance stance, int worldSeed)
        {
            return Round5(EscortBase * 0.4 * Worth(person) * (stance.IsMember ? MemberEscortShare : 1.0) * PriceFactor(person, "extend", worldSeed) * stance.Haggle);
        }

        /// <summary>Who can dress the player's wounds on the spot.</summary>
        public static bool CanPatchPlayer(bool isMedic, bool isFriend, bool isMember, bool isFriendly, bool isBase)
        {
            return isMedic || isFriend || isMember || (isBase && isFriendly);
        }

        /// <summary>A medic does it better, and wants more for it.</summary>
        public static int PatchPlayerPrice(Person person, DealStance stance, int worldSeed)
        {
            if (stance.IsFriend || stance.IsMember)
                return 0;
            return Credits((person != null && person.Has(PeopleRoster.Medic) ? MedicPatchPrice : PlainPatchPrice) * PriceFactor(person, "patch", worldSeed) * Discount(stance) * stance.Haggle);
        }

        /// <summary>Deterministic 1-2 pocket items this person will sell in this raid.</summary>
        public static List<PersonOffer> PocketOffers(
            Person person,
            string sectorId,
            int worldSeed,
            ContentCatalog catalog,
            DealStance stance,
            bool isChief)
        {
            var offers = new List<PersonOffer>();
            if (person == null || catalog == null)
                return offers;

            var rng = Rng(person, "pocket", worldSeed);
            var primary = PickPrimaryPool(person, sectorId);
            var first = PickValid(primary, catalog, rng, null);
            if (first != null)
                offers.Add(ToOffer("pocket/0", first.TypeId, first.Amount, catalog, person, stance, worldSeed));

            var wantsSecond = isChief || person.Has(PeopleRoster.Carrier) || rng.NextDouble() < SecondPocketChance;
            if (wantsSecond)
            {
                var pool = new List<PoolEntry>(GeneralPocket);
                if (IsSwamp(sectorId))
                    pool.Add(new PoolEntry("antidote_poison"));
                var second = PickValid(pool, catalog, rng, first?.TypeId);
                if (second != null)
                    offers.Add(ToOffer("pocket/1", second.TypeId, second.Amount, catalog, person, stance, worldSeed));
            }

            return offers;
        }

        /// <summary>Price for buying an item the person scavenged during the raid. 0 if not sellable.</summary>
        public static int CarriedPrice(Person person, SerializedItem item, ContentCatalog catalog, DealStance stance, int worldSeed)
        {
            return IsGoods(item, catalog) ? BuyPrice(person, item, catalog, stance, worldSeed) : 0;
        }

        /// <summary>Something people trade in: no keys, no essence, nothing issued.</summary>
        public static bool IsGoods(SerializedItem item, ContentCatalog catalog)
        {
            var def = item == null || string.IsNullOrEmpty(item.TypeId) ? null : catalog?.FindItem(item.TypeId);
            return def != null && def.Sellable && def.Category != "key" && def.Category != "essence" && item.Origin != ItemOrigin.IssuedRecovery && !item.IsRecipe;
        }

        /// <summary>How much of it is left, 0 to 1. Worn things are worth less, to everybody.</summary>
        public static double Condition(SerializedItem item, ItemCatalogEntry def)
        {
            if (item != null && def != null && def.HasAmmo)
                return GunCondition.Worth(item);
            if (item == null || def == null || def.IgnoreDurabilityInValue || def.NominalDurability <= 0f || item.Durability < 0f)
                return 1.0;
            return Math.Min(1.0, item.Durability / (double)def.NominalDurability);
        }

        /// <summary>What one unit would cost, by its condition and the rounds in it.</summary>
        public static double UnitValue(SerializedItem item, ContentCatalog catalog)
        {
            var def = item == null ? null : catalog?.FindItem(item.TypeId);
            if (def == null)
                return 0.0;
            var full = def.BaseBuyPrice > 0 ? def.BaseBuyPrice : Math.Max(25, def.BaseSellPrice * 2);
            var rounds = def.HasAmmo && item.Ammo > 0 ? def.MaxAmmo > 0 ? Math.Min(item.Ammo, def.MaxAmmo) : item.Ammo : 0;
            return full * Condition(item, def) * WeaponPartPolicy.LooseShare(catalog.WeaponParts, item) + rounds * 2.0 * def.AmmoValueEach
                + WeaponPartPolicy.WorthOnWeapon(catalog.WeaponParts, item, id => catalog.FindItem(id)?.BaseBuyPrice ?? 0);
        }

        /// <summary>Always strictly above the highest merchant sell value so buying and reselling cannot turn a profit.</summary>
        public static int BuyPrice(Person person, SerializedItem item, ContentCatalog catalog, DealStance stance, int worldSeed)
        {
            if (item == null || catalog?.FindItem(item.TypeId) == null)
                return 0;
            var count = Math.Max(1, item.Amount);
            var quoted = (int)Math.Ceiling(UnitValue(item, catalog) * count * PriceFactor(person, "goods/" + item.TypeId, worldSeed) * Discount(stance) * stance.Haggle);
            var floor = (Math.Max(1, EconomyCalculator.GetBestSellPrice(item, catalog)) + MinProfitMarginPerUnit) * count;
            return Math.Max(floor, quoted);
        }

        // ---- what he buys ----

        /// <summary>What he has on him to spend, for the whole raid.</summary>
        public static int Purse(Person person, int worldSeed, bool isOutsider, bool isChief)
        {
            return Round5((50 + 90 * Rng(person, "purse", worldSeed).NextDouble()) * (isChief ? 2.0 : isOutsider ? 0.75 : 1.0));
        }

        /// <summary>What he pays for one unit, or 0 if he has no use for it. Never more than the best merchant.</summary>
        public static int SellPrice(Person person, SerializedItem item, ContentCatalog catalog, int worldSeed)
        {
            if (!IsGoods(item, catalog))
                return 0;
            var wanted = string.Equals(PersonBondPolicy.Wanted(person, worldSeed, catalog)?.TypeId, item.TypeId, StringComparison.OrdinalIgnoreCase);
            if (!wanted && PersonBondPolicy.KindOf(catalog.FindItem(item.TypeId)) != PersonBondPolicy.Likes(person))
                return 0;
            var best = EconomyCalculator.GetBestSellPrice(item, catalog);
            return best <= 0 ? 0 : Math.Max(1, Math.Min(best, (int)Math.Floor(best * (wanted ? 1.05 : 0.9) / Greed(person))));
        }

        // ---- haggling, threats and work ----

        public const double HaggleWin = 0.8;
        public const double HaggleLoss = 1.1;

        /// <summary>In percent.</summary>
        public static int HaggleChance(Person person, DealStance stance)
        {
            return Percent(0.45 + 0.3 * Math.Min(PersonBondPolicy.FriendBond, stance.Bond) / PersonBondPolicy.FriendBond + (stance.IsFriendly || stance.IsMember ? 0.1 : 0.0)
                - 2.0 * (Greed(person) - 1.0));
        }

        /// <summary>In percent. Nobody hands over his things to a lone man with a stick.</summary>
        public static int DemandChance(Person person, bool playerHasGun, int menWithPlayer, double health)
        {
            return Percent(0.2 + (playerHasGun ? 0.2 : 0.0) + 0.12 * Math.Min(3, Math.Max(0, menWithPlayer)) + 0.3 * (1.0 - Math.Max(0.0, Math.Min(1.0, health)))
                - (person != null && PeopleRoster.IsGunman(person.Model) ? 0.12 : 0.0)
                - (person != null && person.Has(PeopleRoster.Tough) ? 0.1 : 0.0) - (person != null && person.Has(PeopleRoster.Brawler) ? 0.05 : 0.0));
        }

        public static bool Succeeds(Person person, string matter, int worldSeed, int percent)
        {
            return Rng(person, matter, worldSeed).NextDouble() * 100.0 < percent;
        }

        private static int Percent(double share)
        {
            return (int)Math.Round(Math.Max(0.05, Math.Min(0.9, share)) * 20.0) * 5;
        }

        /// <summary>Work he has in this raid, or null.</summary>
        public static PersonJob JobOf(Person person, int worldSeed)
        {
            var rng = Rng(person, "job", worldSeed);
            if (person == null || rng.NextDouble() >= 0.5)
                return null;
            var kills = rng.Next(2, 6);
            return new PersonJob { Kills = kills, Credits = Round5(kills * 16 * (2.0 - Greed(person)) * (1.0 + MoodSpread * (2.0 * rng.NextDouble() - 1.0))), Bond = 10 + 4 * kills };
        }

        private static IReadOnlyList<PoolEntry> PickPrimaryPool(Person person, string sectorId)
        {
            if (person.Has(PeopleRoster.Medic))
                return IsHighTier(sectorId) ? MedicHighPocket : MedicPocket;
            if (PeopleRoster.IsGunman(person.Model))
                return AmmoPool(sectorId);
            if (person.Has(PeopleRoster.Scout))
                return ScoutPocket;
            if (person.Has(PeopleRoster.Carrier))
                return CarrierPocket;
            return GeneralPocket;
        }

        private static PoolEntry[] AmmoPool(string sectorId)
        {
            var id = sectorId ?? string.Empty;
            if (id.IndexOf("dry_meadow", StringComparison.OrdinalIgnoreCase) >= 0 || id.IndexOf("trader", StringComparison.OrdinalIgnoreCase) >= 0)
                return new[] { new PoolEntry("ammo_single_pellet", 4), new PoolEntry("ammo_single_smallCal", 3) };
            if (id.IndexOf("silent_forest", StringComparison.OrdinalIgnoreCase) >= 0 || id.IndexOf("piotrek", StringComparison.OrdinalIgnoreCase) >= 0)
                return new[] { new PoolEntry("ammo_single_smallCal", 4), new PoolEntry("ammo_single_shotgun", 2) };
            return new[] { new PoolEntry("ammo_single_shotgun", 2), new PoolEntry("ammo_single_mediumCal", 3) };
        }

        private static bool IsHighTier(string sectorId)
        {
            var id = sectorId ?? string.Empty;
            return id.IndexOf("old_woods", StringComparison.OrdinalIgnoreCase) >= 0
                || id.IndexOf("wolfman", StringComparison.OrdinalIgnoreCase) >= 0
                || IsSwamp(id);
        }

        private static bool IsSwamp(string sectorId)
        {
            var id = sectorId ?? string.Empty;
            return id.IndexOf("swamp", StringComparison.OrdinalIgnoreCase) >= 0
                || id.IndexOf("the_three", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static PoolEntry PickValid(IReadOnlyList<PoolEntry> pool, ContentCatalog catalog, Random rng, string excludeTypeId)
        {
            var candidates = pool.Where(e => catalog.FindItem(e.TypeId) != null
                && (string.IsNullOrEmpty(excludeTypeId) || !string.Equals(e.TypeId, excludeTypeId, StringComparison.OrdinalIgnoreCase))).ToList();
            return candidates.Count == 0 ? null : candidates[rng.Next(candidates.Count)];
        }

        private static PersonOffer ToOffer(string id, string typeId, int amount, ContentCatalog catalog, Person person, DealStance stance, int worldSeed)
        {
            var def = catalog.FindItem(typeId);
            return new PersonOffer
            {
                OfferId = id,
                TypeId = def.TypeId,
                DisplayName = def.DisplayName,
                Amount = amount,
                Price = BuyPrice(person, new SerializedItem { TypeId = def.TypeId, Amount = amount, Durability = -1f }, catalog, stance, worldSeed)
            };
        }
    }
}
