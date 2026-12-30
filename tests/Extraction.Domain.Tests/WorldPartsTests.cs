using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    /// <summary>Weapon parts in the hands of others, in loot and in shops.</summary>
    public class WorldPartsTests
    {
        private const string Semi = "weapon_pistol_02_semi";
        private const string Bolt = "weapon_rifle_02_boltAction";

        private static readonly ContentCatalog Catalog = Content.Load();
        private static readonly WeaponPartsConfig Config = Catalog.WeaponParts;

        private static WeaponPart Part(string id) => WeaponPartPolicy.Find(Config, id);
        private static SerializedItem Weapon(string typeId, params string[] parts) => new SerializedItem { TypeId = typeId, Amount = 1, Durability = -1f, UpgradeIds = parts.Select(p => "part:" + p).ToList() };

        private static List<List<string>> Picked(string typeId, int level, string factionId, int times = 4000)
        {
            var rng = new Random(11);
            return Enumerable.Range(0, times).Select(_ => ArmsPolicy.PickParts(Catalog.Arms, Config, typeId, level, factionId, rng)).ToList();
        }

        [Theory]
        [InlineData(0, 0.05)]
        [InlineData(1, 0.2)]
        [InlineData(2, 0.45)]
        [InlineData(3, 0.45)]
        [InlineData(9, 0.45)]
        public void TheBetterTheManTheMoreOftenHisWeaponHasParts(int level, double share)
        {
            var picked = Picked(Semi, level, "trader");
            Assert.InRange(picked.Count(p => p.Count > 0) / (double)picked.Count, share - 0.03, share + 0.03);
            Assert.All(picked, p => Assert.InRange(p.Count, 0, 2));
        }

        [Fact]
        public void EveryPickedPartFitsItsOwnSlotAndIsWorn()
        {
            foreach (var typeId in Catalog.Arms.Guns.Select(g => g.TypeId).Concat(Catalog.Arms.Melee.Select(m => m.TypeId)))
            {
                foreach (var faction in new[] { "trader", "piotrek", "wolfman", "the_three", "", null })
                {
                    foreach (var ids in Picked(typeId, 2, faction, 400).Where(p => p.Count > 0))
                    {
                        var parts = WeaponPartPolicy.PartsOf(Config, ids);
                        Assert.Equal(ids.Count, parts.Count);
                        Assert.Equal(parts.Count, parts.Select(p => p.Slot).Distinct().Count());
                        Assert.All(parts, p => Assert.True(WeaponPartPolicy.Fits(p, typeId) && p.Burn <= 0f, typeId + " " + p.PartId));
                        for (var i = 0; i < ids.Count; i++)
                            Assert.True(parts[i].Shots <= 0 || WeaponPartPolicy.ShotsLeft(parts[i], ids[i]) >= 1, ids[i]);
                    }
                }
            }
        }

        [Fact]
        public void AFactionHasItsOwnPartsAndNobodyElseHasThePoison()
        {
            double Share(string faction, string part) => Picked(Semi, 2, faction).Where(p => p.Count > 0).Average(p => p.Any(id => WeaponPartPolicy.PartIdOf(id) == part) ? 1.0 : 0.0);
            Assert.True(Share("the_three", "silencer") > 1.5 * Share("piotrek", "silencer"));
            Assert.True(Share("trader", "long_barrel") > 1.5 * Share("the_three", "long_barrel"));
            bool Poisoned(string faction) => Picked("sickle", 2, faction).Any(p => p.Any(id => WeaponPartPolicy.PartIdOf(id) == "poisoned_edge"));
            Assert.True(Poisoned("the_three"));
            Assert.False(Poisoned("trader") || Poisoned("wolfman") || Poisoned("piotrek") || Poisoned(null));
        }

        [Fact]
        public void LinesNameKnownFactionsAndParts()
        {
            var merchants = Catalog.Merchants.Merchants.Select(m => m.MerchantId).ToList();
            foreach (var line in Catalog.Arms.Parts.Lines)
            {
                Assert.Contains(line.Key, merchants);
                Assert.All(line.Value, id => Assert.NotNull(Part(id)));
                // What they carry is what they sell. A barrel that is sawn off cannot be sold.
                var offers = Catalog.Merchants.Merchants.First(m => m.MerchantId == line.Key).Offers.Select(o => o.TypeId).ToList();
                Assert.All(line.Value.Where(id => !Part(id).Permanent), id => Assert.Contains(Part(id).ItemTypeId, offers));
            }
        }

        [Fact]
        public void PartsChangeWhatAnEnemysWeaponDoes()
        {
            var bolt = ArmsPolicy.Find(Catalog.Arms, Bolt);
            var far = ArmsPolicy.With(bolt, new List<WeaponPart> { Part("scope") }, 5);
            Assert.True(far.Range > bolt.Range && far.Range <= bolt.Range * 1.25f + 1f);
            Assert.Equal(bolt.Damage, far.Damage);
            var shotgun = ArmsPolicy.Find(Catalog.Arms, "weapon_shotgun_01_breakAction_Double");
            var sawn = ArmsPolicy.With(shotgun, new List<WeaponPart> { Part("sawnoff") }, 2);
            Assert.True(sawn.Damage > shotgun.Damage && sawn.Range < shotgun.Range && sawn.MinRange < sawn.Range);
            var axe = ArmsPolicy.FindMelee(Catalog.Arms, "axe");
            var longer = ArmsPolicy.With(axe, new List<WeaponPart> { Part("long_handle") });
            Assert.True(longer.Reach > axe.Reach && longer.Recover > axe.Recover);
            Assert.Same(axe, ArmsPolicy.With(axe, new List<WeaponPart>()));
            // No mix of two parts turns a gun into something that kills at once.
            foreach (var gun in Catalog.Arms.Guns)
            {
                var fit = Config.Parts.Where(p => WeaponPartPolicy.Fits(p, gun.TypeId)).ToList();
                foreach (var a in fit)
                {
                    foreach (var b in fit.Where(p => p.Slot != a.Slot))
                    {
                        var made = ArmsPolicy.With(gun, new List<WeaponPart> { a, b }, Catalog.FindItem(gun.TypeId).MaxAmmo);
                        Assert.True(made.Damage * made.Burst <= 42 && made.MinRange < made.Range && made.Recover > 0.4f && made.Interval > made.Recover, gun.TypeId + " " + a.PartId + " " + b.PartId);
                    }
                }
            }
        }

        [Fact]
        public void TheTeamUsesWhatIsFitted()
        {
            var team = Catalog.Team;
            var plain = team.Find(Weapon(Bolt));
            Assert.Same(plain, team.Find(Bolt));
            var scoped = team.Find(Weapon(Bolt, "scope"));
            Assert.True(scoped.Range > plain.Range);
            Assert.Equal("scope", Assert.Single(scoped.PartsOn).PartId);
            // The same parts make the same weapon, in any order and however worn.
            Assert.Same(team.Find(Weapon(Bolt, "scope", "silencer:3")), team.Find(Weapon(Bolt, "silencer", "scope")));
            Assert.NotSame(scoped, team.Find(Weapon(Bolt, "silencer")));
            Assert.Same(plain, team.Find(Weapon(Bolt, "long_handle")));
            var man = new Person { Weapon = Weapon(Bolt, "scope"), Melee = Weapon("axe", "long_handle") };
            Assert.Same(scoped, TeamPolicy.GunOf(team, man));
            Assert.True(TeamPolicy.MeleeOf(team, man).ReachFactor > 1f);
            Assert.Empty(plain.PartsOn);
        }

        [Fact]
        public void ARecruitKeepsThePartsOnHisWeapon()
        {
            var profile = Make.NewCampaign(0);
            profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed", TypeId = "bed_mattress" });
            PeopleRoster.EnsureInitialized(profile);
            var man = profile.Population.People.First(p => p.FactionId == string.Empty);
            Assert.True(TeamPolicy.Join(Catalog, profile, man, 0, Semi, new[] { "part:silencer_pipe:12" }));
            Assert.Equal(new[] { "part:silencer_pipe:12" }, man.Weapon.UpgradeIds);
        }

        [Fact]
        public void PartsCountInThePriceForWhatIsLeftOfThem()
        {
            int Value(SerializedItem item) => EconomyCalculator.GetUnitSellValue(item, Catalog);
            var part = Catalog.FindItem("part_silencer_pipe").BaseSellPrice;
            Assert.True(part > 0);
            Assert.InRange(Value(Weapon(Semi, "silencer_pipe")) - Value(Weapon(Semi)), part * 0.4, part + 1);
            Assert.True(Value(Weapon(Semi, "silencer_pipe:4")) < Value(Weapon(Semi, "silencer_pipe")));
            Assert.Equal(Value(Weapon("weapon_shotgun_01_breakAction_Double")), Value(Weapon("weapon_shotgun_01_breakAction_Double", "sawnoff")));
        }

        [Fact]
        public void NoPartEarnsMoneyByFittingIt()
        {
            foreach (var part in Config.Parts.Where(p => !p.Permanent))
            {
                var loose = new SerializedItem { TypeId = part.ItemTypeId, Amount = 1, Durability = -1f };
                foreach (var typeId in part.TypeIds)
                {
                    var gain = EconomyCalculator.GetBestSellPrice(Weapon(typeId, part.PartId), Catalog) - EconomyCalculator.GetBestSellPrice(Weapon(typeId), Catalog);
                    foreach (var offer in Catalog.Merchants.Merchants.SelectMany(m => m.Offers).Where(o => o.TypeId == part.ItemTypeId))
                        Assert.True(gain < EconomyCalculator.GetBuyPriceForStanding(offer, 5, Catalog), part.PartId + " " + typeId);
                }

                Assert.True(EconomyCalculator.GetBestSellPrice(loose, Catalog) > 0, part.PartId);
            }
        }
    }
}
