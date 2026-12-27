using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class FirePolicyTests
    {
        private const string Shotgun = "weapon_shotgun_02_pumpAction";
        private static readonly ContentCatalog Catalog = Content.Load();

        [Theory]
        [InlineData("Dog(Clone)", false, false, GunTargets.Animals)]
        [InlineData("DogMutated", false, false, GunTargets.Animals)]
        [InlineData("Characters/Deer", false, false, GunTargets.Animals)]
        [InlineData("Pig", false, false, GunTargets.Animals)]
        [InlineData("pig_big_mutant", false, false, GunTargets.Mutants)]
        [InlineData("ChomperBlack(Clone)", false, false, GunTargets.Mutants)]
        [InlineData("Swamper1", false, false, GunTargets.Mutants)]
        [InlineData("VillagerTorch", true, false, GunTargets.Men)]
        [InlineData("Villager", true, true, GunTargets.Gunmen)]
        [InlineData(null, false, false, GunTargets.Mutants)]
        public void EveryEnemyIsOfOneKind(string prefab, bool human, bool gun, GunTargets expected)
        {
            Assert.Equal(expected, FirePolicy.KindOf(prefab, human, gun));
        }

        [Fact]
        public void NoRoundsAreSpentOnAnimalsUnlessAllowed()
        {
            Assert.False(FirePolicy.UsesGun(FirePolicy.DefaultTargets, GunTargets.Animals, false, true, true, true, false, 400f));
            Assert.True(FirePolicy.UsesGun(FirePolicy.AllTargets, GunTargets.Animals, false, true, true, true, false, 400f));
            // Ordered to shoot.
            Assert.True(FirePolicy.UsesGun(GunTargets.None, GunTargets.Animals, true, false, true, false, false, 400f));
            foreach (var kind in FirePolicy.Kinds.Where(k => k != GunTargets.Animals))
                Assert.True(FirePolicy.UsesGun(FirePolicy.DefaultTargets, kind, false, true, true, true, false, 400f));
        }

        [Fact]
        public void TheLastResortIsForTheWoundedAndForThoseWithoutAMeleeWeapon()
        {
            Assert.True(FirePolicy.UsesGun(GunTargets.None, GunTargets.Animals, false, true, true, true, true, 300f));
            Assert.False(FirePolicy.UsesGun(GunTargets.None, GunTargets.Animals, false, true, true, false, true, 300f));
            Assert.True(FirePolicy.UsesGun(GunTargets.None, GunTargets.Animals, false, true, false, true, false, 120f));
            Assert.False(FirePolicy.UsesGun(GunTargets.None, GunTargets.Animals, false, true, false, true, false, 300f));
            Assert.False(FirePolicy.UsesGun(GunTargets.None, GunTargets.Animals, false, true, true, true, false, 120f));
        }

        [Fact]
        public void WithBothWeaponsHeStrikesUpCloseAndDoesNotChangeBackAtOnce()
        {
            bool Gun(bool inHand, bool melee, float distance) => FirePolicy.UsesGun(FirePolicy.AllTargets, GunTargets.Mutants, false, inHand, melee, true, false, distance);
            Assert.True(Gun(true, true, FirePolicy.MeleeDistance + 1f));
            Assert.False(Gun(true, true, FirePolicy.MeleeDistance - 1f));
            Assert.False(Gun(false, true, FirePolicy.GunDistance - 1f));
            Assert.True(Gun(false, true, FirePolicy.GunDistance + 1f));
            Assert.True(Gun(true, false, 20f));
        }

        [Fact]
        public void WhoeverHoldsHisFireWaitsForThePlayer()
        {
            Assert.True(FirePolicy.MayFight(FireRule.Free, false, false, false));
            Assert.False(FirePolicy.MayFight(FireRule.Return, false, false, true));
            Assert.True(FirePolicy.MayFight(FireRule.Return, true, false, false));
            Assert.True(FirePolicy.MayFight(FireRule.Return, false, true, false));
            Assert.False(FirePolicy.MayFight(FireRule.Hold, true, false, false));
            Assert.True(FirePolicy.MayFight(FireRule.Hold, true, false, true));
            Assert.True(FirePolicy.MayFight(FireRule.Hold, false, true, false));
        }

        [Fact]
        public void MenHealOnTheirOwnAndMuchFasterWithABandage()
        {
            var team = Catalog.Team;
            var alone = TeamPolicy.Healing(team, 100f, 10f, false, false);
            Assert.True(alone > 0f);
            Assert.InRange(TeamPolicy.Healing(team, 100f, 10f, true, false), 0.01f, alone * 0.5f);
            Assert.True(TeamPolicy.Healing(team, 100f, 10f, true, true) > alone * 4f);
            // At once and over its time a bandage makes up for everything.
            Assert.Equal(100f, team.BandagedHealth * 100f + TeamPolicy.Healing(team, 100f, team.BandageSeconds, false, true), 2);
            Assert.Equal(0f, TeamPolicy.Healing(new TeamConfig { HealSeconds = 0f }, 100f, 10f, false, false));
        }

        private static (MemoryStore Store, TeamService Service, string Id) OneMan(params SerializedItem[] items)
        {
            var profile = Make.NewCampaign(1000);
            PeopleRoster.EnsureInitialized(profile);
            foreach (var number in new[] { 0, 1 })
            {
                profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed" + number, TypeId = "bed_mattress" });
                Assert.True(TeamPolicy.Join(Catalog, profile, profile.Population.People.First(p => p.FactionId == string.Empty), 0));
            }
            for (var i = 0; i < items.Length; i++)
                InventoryOperations.SetSlot(profile.HomeInventory.Stash, i, items[i]);
            var store = new MemoryStore(profile);
            return (store, new TeamService(store, Catalog), TeamPolicy.Members(profile)[0].Id);
        }

        private static int Home(MemoryStore store, string typeId)
        {
            return InventoryOperations.CountItems(InventoryOperations.EnumerateItems(store.Current.HomeInventory), typeId);
        }

        [Fact]
        public void AManCarriesAGunAndAMeleeWeapon()
        {
            var gun = Make.Item(Shotgun, 1, ammo: 4);
            var axe = Make.Item("axe");
            var knife = Make.Item("knife");
            var (store, service, id) = OneMan(gun, axe, knife);
            Assert.True(service.Arm(id, axe.InstanceId).Success);
            Assert.True(service.Arm(id, gun.InstanceId).Success);
            var man = TeamPolicy.Find(store.Current, id);
            Assert.Equal((Shotgun, "axe", 4), (man.Weapon.TypeId, man.Melee.TypeId, man.Rounds));
            Assert.Equal(PeopleRoster.GunmanModel, TeamPolicy.ModelFor(Catalog.Team, man));

            Assert.True(service.Arm(id, knife.InstanceId).Success);
            man = TeamPolicy.Find(store.Current, id);
            Assert.Equal((Shotgun, "knife", 4), (man.Weapon.TypeId, man.Melee.TypeId, man.Rounds));
            Assert.Equal((1, 0), (Home(store, "axe"), Home(store, "knife")));

            Assert.True(service.Unarm(id, true).Success);
            Assert.False(service.Unarm(id, true).Success);
            Assert.Equal(4, TeamPolicy.Find(store.Current, id).Rounds);
            Assert.True(service.Arm(id, axe.InstanceId).Success);
            Assert.True(service.Dismiss(id).Success);
            Assert.Equal((1, 1, 1), (Home(store, "axe"), Home(store, "knife"), Home(store, Shotgun)));
        }

        [Fact]
        public void AnOlderMeleeWeaponMakesRoomForAGun()
        {
            var gun = Make.Item(Shotgun);
            var (store, service, id) = OneMan(gun);
            var profile = store.Current.Clone();
            TeamPolicy.Find(profile, id).Weapon = Make.Item("axe");
            store = new MemoryStore(profile);
            service = new TeamService(store, Catalog);
            Assert.Null(TeamPolicy.GunOf(Catalog.Team, TeamPolicy.Find(profile, id)));
            Assert.Equal("axe", TeamPolicy.MeleeOf(Catalog.Team, TeamPolicy.Find(profile, id)).TypeId);
            Assert.True(service.Arm(id, gun.InstanceId).Success);
            var man = TeamPolicy.Find(store.Current, id);
            Assert.Equal((Shotgun, "axe"), (man.Weapon.TypeId, man.Melee.TypeId));
            Assert.Equal(0, Home(store, "axe"));
        }

        [Fact]
        public void TwoWeaponsAreWorthMoreOnATripButNotTwice()
        {
            var man = new Person { Weapon = Make.Item(Shotgun), Rounds = 20 };
            var gun = TripPolicy.StrengthOf(Catalog.Team, man);
            man.Melee = Make.Item("axe");
            var both = TripPolicy.StrengthOf(Catalog.Team, man);
            man.Weapon = null;
            var melee = TripPolicy.StrengthOf(Catalog.Team, man);
            Assert.True(melee < gun && gun < both && both < gun + melee);
        }

        [Fact]
        public void RulesAreKeptPerManAndCanBeCopied()
        {
            var (store, service, id) = OneMan();
            Assert.Equal(FirePolicy.DefaultTargets, TeamPolicy.Find(store.Current, id).GunTargets);
            Assert.True(service.SetRules(id, FireRule.Hold, GunTargets.Gunmen | (GunTargets)64, false).Success);
            var other = TeamPolicy.Members(store.Current).First(p => p.Id != id).Id;
            Assert.Equal(FireRule.Free, TeamPolicy.Find(store.Current, other).Fire);
            Assert.True(service.CopyRules(id).Success);
            foreach (var man in TeamPolicy.Members(store.Current))
                Assert.Equal((FireRule.Hold, GunTargets.Gunmen, false), (man.Fire, man.GunTargets, man.LastResort));
        }
    }
}
