using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class WeaponPartTests
    {
        private const string Pistol = "weapon_pistol_02_semi";
        private const string Shotgun = "weapon_shotgun_01_breakAction_Double";

        private static readonly ContentCatalog Catalog = Content.Load();
        private static readonly WeaponPartsConfig Config = Catalog.WeaponParts;
        private static readonly WeaponPart Silencer = WeaponPartPolicy.Find(Config, "silencer_pipe");
        private static readonly WeaponPart Sawnoff = WeaponPartPolicy.Find(Config, "sawnoff");

        private static SerializedItem Weapon(string typeId, params string[] upgrades) => new SerializedItem { TypeId = typeId, UpgradeIds = upgrades.ToList() };

        [Fact]
        public void PicturesOfPartsNameKnownPartsAndStayOnTheSheet()
        {
            var art = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(Content.Directory, "weapon_part_art.json")));
            var png = System.IO.File.ReadAllBytes(System.IO.Path.Combine(Content.Directory, "art", "weapon_parts.png"));
            int Size(int at) => (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
            int width = Size(16), height = Size(20);
            foreach (var library in ((Newtonsoft.Json.Linq.JObject)art["libraries"]).Properties())
            {
                Assert.All(library.Name.Split('+').Skip(1), p => Assert.NotNull(WeaponPartPolicy.Find(Config, p)));
                foreach (var sprite in ((Newtonsoft.Json.Linq.JObject)library.Value["sprites"]).Properties())
                {
                    var r = sprite.Value.ToObject<int[]>();
                    Assert.True(r[4] >= 0 && r[5] >= 0 && r[4] + r[6] <= width && r[5] + r[7] <= height && r[8] >= 0 && r[9] >= 0 && r[8] + r[6] <= r[2] && r[9] + r[7] <= r[3], library.Name + " " + sprite.Name);
                }
            }

            Assert.All(Config.Parts.Where(p => !p.Permanent), p => Assert.NotNull(art["icons"][p.ItemTypeId]));
            foreach (var icon in ((Newtonsoft.Json.Linq.JObject)art["icons"]).Properties())
            {
                var name = icon.Name.Split('+');
                Assert.NotNull(Catalog.FindItem(name[0]));
                Assert.Equal(name.Skip(1).OrderBy(p => p, StringComparer.Ordinal), name.Skip(1));
                // The staff and the knife took parts once. Those that still carry some keep their looks.
                foreach (var part in name.Skip(1))
                    Assert.True(name[0] == "stick" || name[0] == "knife" || WeaponPartPolicy.Find(Config, part).TypeIds.Contains(name[0]), icon.Name);
                var r = icon.Value.ToObject<int[]>();
                Assert.True(r[0] >= 0 && r[1] >= 0 && r[0] + r[2] <= width && r[1] + r[3] <= height, icon.Name);
            }
        }

        [Fact]
        public void EveryPartFitsKnownWeaponsAndCostsSomething()
        {
            Assert.Equal(Config.Parts.Count, Config.Parts.Select(p => p.PartId).Distinct().Count());
            foreach (var part in Config.Parts)
            {
                Assert.False(string.IsNullOrEmpty(part.Slot) || part.PartId.Contains(':') || part.PartId.Contains('+'), part.PartId);
                Assert.NotEmpty(part.TypeIds);
                Assert.All(part.TypeIds, t => Assert.NotNull(Catalog.FindItem(t)));
                // Either it is an item that can be taken off again, or it is for good.
                Assert.NotEqual(part.Permanent, !string.IsNullOrEmpty(part.ItemTypeId));
                if (!part.Permanent)
                    Assert.Equal(1, Catalog.FindItem(part.ItemTypeId).MaxStack);
                var gains = part.Damage > 1 || part.Spread < 1 || part.Handling > 1 || part.Recoil < 1 || part.Noise < 1 || part.Reload > 1 || part.Rate > 1 || part.Zoom > 1 || part.Clips.Count > 0
                    || part.Swing > 1 || part.Reach > 1 || part.Stamina < 1 || part.Wear < 1 || part.Bleed > 0 || part.Stagger > 0 || part.Pull > 0 || part.Burn > 0 || part.Light > 0;
                var costs = part.Damage < 1 || part.Spread > 1 || part.Handling < 1 || part.Recoil > 1 || part.Noise > 1 || part.Rate < 1 || part.Reload < 1 || part.Fov < 1 || part.Shots > 0
                    || part.Swing < 1 || part.Reach < 1 || part.Stamina > 1 || part.WalkSpread > 1 || part.Wear > 1 || part.Burn > 0 || part.Light > 0;
                // One of its kind, and hard enough to get.
                if (string.IsNullOrEmpty(part.BossId))
                    Assert.True(gains && costs, part.PartId);
            }
        }

        [Theory]
        [InlineData("part:silencer_pipe", "silencer_pipe", 40)]
        [InlineData("part:silencer_pipe:7", "silencer_pipe", 7)]
        [InlineData("part:silencer_pipe:999", "silencer_pipe", 40)]
        [InlineData("part:silencer_pipe:-3", "silencer_pipe", 40)]
        [InlineData("part:silencer_pipe:x", "silencer_pipe", 40)]
        public void WhatIsLeftOfAPartIsReadFromItsId(string id, string partId, int left)
        {
            Assert.Equal((partId, left), (WeaponPartPolicy.PartIdOf(id), WeaponPartPolicy.ShotsLeft(Silencer, id)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("axe_upgrade_01")]
        public void OrdinaryUpgradesAreNotParts(string id)
        {
            Assert.Null(WeaponPartPolicy.PartIdOf(id));
            Assert.Equal(id, WeaponPartPolicy.AfterShot(Config, id));
        }

        [Fact]
        public void ASilencerLastsExactlyItsShots()
        {
            var id = WeaponPartPolicy.UpgradeIdOf(Silencer);
            var shots = 0;
            while (id != null && shots < 100)
            {
                id = WeaponPartPolicy.AfterShot(Config, id);
                shots++;
            }
            Assert.Equal(Silencer.Shots, shots);
            Assert.Equal("part:sawnoff", WeaponPartPolicy.AfterShot(Config, "part:sawnoff"));
        }

        [Fact]
        public void APartComesOffWithWhatIsLeftOfIt()
        {
            var pistol = Weapon(Pistol, "other_upgrade");
            WeaponPartPolicy.Fit(Config, pistol, Silencer, 12, out var removed);
            Assert.Null(removed);
            Assert.Equal(new[] { "other_upgrade", "part:silencer_pipe:12" }, pistol.UpgradeIds);
            // A new one in place of the old one.
            WeaponPartPolicy.Fit(Config, pistol, Silencer, 0, out removed);
            Assert.Equal("part:silencer_pipe:12", removed);
            Assert.Equal("part:silencer_pipe", WeaponPartPolicy.Remove(Config, pistol, "muzzle"));
            Assert.Null(WeaponPartPolicy.Remove(Config, pistol, "muzzle"));
            Assert.Equal(new[] { "other_upgrade" }, pistol.UpgradeIds);
        }

        [Fact]
        public void ASawnOffBarrelStays()
        {
            var shotgun = Weapon(Shotgun);
            WeaponPartPolicy.Fit(Config, shotgun, Sawnoff, 0, out _);
            Assert.Null(WeaponPartPolicy.Remove(Config, shotgun, "barrel"));
            Assert.Equal("ALREADY FITTED", WeaponPartPolicy.Refusal(Config, shotgun, Sawnoff));
            Assert.Throws<InvalidOperationException>(() => WeaponPartPolicy.Fit(Config, shotgun, Sawnoff, 0, out _));
            Assert.Single(shotgun.UpgradeIds);
        }

        [Fact]
        public void PartsAreRefusedWhereTheyDoNotBelong()
        {
            Assert.Equal("DOES NOT FIT", WeaponPartPolicy.Refusal(Config, Weapon(Shotgun), Silencer));
            Assert.Equal("DOES NOT FIT", WeaponPartPolicy.Refusal(Config, new SerializedItem { TypeId = Pistol, IsRecipe = true }, Silencer));
            Assert.Equal("ISSUED", WeaponPartPolicy.Refusal(Config, new SerializedItem { TypeId = Pistol, Origin = ItemOrigin.IssuedRecovery, IssuedKitId = "k" }, Silencer));
            Assert.Equal("NO PART", WeaponPartPolicy.Refusal(Config, Weapon(Pistol), null));
            Assert.Null(WeaponPartPolicy.Refusal(Config, Weapon(Pistol), Silencer));
        }

        [Fact]
        public void ASawnOffIsStrongerCloseAndWeakerFar()
        {
            var parts = new List<WeaponPart> { Sawnoff };
            Assert.Equal(1f, WeaponPartPolicy.DamageAt(parts, Sawnoff.FullDamageTo));
            Assert.Equal(Sawnoff.LeastDamage, WeaponPartPolicy.DamageAt(parts, 2000f), 3);
            float before = 1f;
            for (var d = 0f; d < 700f; d += 10f)
            {
                var now = WeaponPartPolicy.DamageAt(parts, d);
                Assert.True(now <= before);
                before = now;
            }
            Assert.True(Sawnoff.Damage * WeaponPartPolicy.DamageAt(parts, 100f) > 1.2f);
            Assert.True(Sawnoff.Damage * WeaponPartPolicy.DamageAt(parts, 400f) < 0.8f);
            Assert.Equal(1f, WeaponPartPolicy.DamageAt(new List<WeaponPart> { Silencer }, 900f));
        }

        [Theory]
        [InlineData("axe", "itemUpgrade_sharper,itemUpgrade_lighter", "part:ground_edge,part:rag_wrap")]
        [InlineData("axe", "itemUpgrade_betterMaterials,itemUpgrade_axe_doubleEdge", "part:pipe_handle,part:wire_wrap")]
        [InlineData("plank_nails", "itemUpgrade_moreNails,itemUpgrade_hardened", "part:nails,part:wire_wrap")]
        [InlineData("plank_nails", "itemUpgrade_lighter,itemUpgrade_hardened", "part:rag_wrap,itemUpgrade_hardened")]
        [InlineData("pitchfork", "itemUpgrade_betterMaterials,itemUpgrade_lighter", "part:wire_wrap,itemUpgrade_lighter")]
        [InlineData("shovel", "part:nails,itemUpgrade_sharper", "part:nails,itemUpgrade_sharper")]
        [InlineData("torch", "itemUpgrade_lighter", "itemUpgrade_lighter")]
        [InlineData("axe", "", "")]
        public void UpgradesOfTheOldWorkbenchBecomePartsAndNoneIsLost(string typeId, string before, string after)
        {
            List<string> Ids(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            var now = WeaponPartPolicy.Renewed(Config, typeId, Ids(before));
            Assert.Equal(Ids(after), now);
            Assert.Equal(now, WeaponPartPolicy.Renewed(Config, typeId, now));
            Assert.Equal(Ids(before), WeaponPartPolicy.Renewed(null, typeId, Ids(before)));
        }

        [Fact]
        public void MeleePartsSayWhatTheyDo()
        {
            string Of(string typeId, string partId) => string.Join("; ", WeaponPartPolicy.Compare(typeId, 0, new List<WeaponPart>(), new List<WeaponPart> { WeaponPartPolicy.Find(Config, partId) })
                .Select(c => c.Name + " " + c.Value + (c.Better ? " +" : " -")));
            Assert.Equal("DAMAGE 100 > 110 +; STAMINA 100 > 110 -; WEAR 100 > 120 -; BLEEDING 12 IN 6 S +", Of("shovel", "nails"));
            Assert.Equal("WEAR 100 > 130 -; BLEEDING 9 IN 6 S +; SLOWS 40%  3 S +", Of("shovel", "barbed_wire"));
            Assert.Equal("SWING 100 > 88 -; REACH 100 > 120 +", Of("axe", "long_handle"));
            Assert.Equal("STAMINA 100 > 80 +; LASTS 40 HITS -", Of("axe", "rag_wrap"));
            Assert.Equal("DAMAGE 100 > 90 -; PULLS 2 M +", Of("sickle", "hooked_tines"));
            Assert.Equal("BURNS 15 S ONCE +", Of("plank_nails", "oil_rag"));
            Assert.Contains("WALK AIM 100 > 50 +", Of("weapon_rifle_02_boltAction", "solid_stock"));
        }

        [Fact]
        public void PartsSurviveCloningAndKeepStacksApart()
        {
            var one = Weapon(Pistol, "part:silencer_pipe:9");
            Assert.Equal(one.UpgradeIds, one.Clone().UpgradeIds);
            Assert.False(InventoryOperations.CanMerge(one, Weapon(Pistol)));
        }

        [Fact]
        public void WithoutTheFileNothingFits()
        {
            Assert.Empty(WeaponPartPolicy.PartsOf(null, new[] { "part:sawnoff" }));
            Assert.Null(WeaponPartPolicy.Find(null, "sawnoff"));
            Assert.Equal(1f, WeaponPartPolicy.DamageAt(null, 500f));
        }
    }
}
