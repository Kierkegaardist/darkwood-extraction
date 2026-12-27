using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class HideoutVisualTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();
        private static HideoutVisualsConfig Config => Catalog.HideoutVisuals;

        private static HideoutUpgradeState Maxed()
        {
            return new HideoutUpgradeState { PackRigLevel = 3, FieldRadioLevel = 2, MedStationLevel = 3, WorkbenchLevel = 3, SmugglerStashLevel = 3, SecureCaseLevel = 1 };
        }

        [Fact]
        public void EveryUpgradeHasPiecesAtEveryBoughtLevelAndEveryLevelLooksDifferent()
        {
            foreach (var upgrade in Catalog.Upgrades.Upgrades)
            {
                var previous = new List<string>();
                foreach (var level in upgrade.Levels.Select(l => l.Level))
                {
                    var names = HideoutVisualPolicy.PiecesAt(Config, upgrade.UpgradeId, level).Select(p => p.Name).ToList();
                    Assert.True(names.Count > 0, upgrade.UpgradeId + " " + level);
                    Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
                    Assert.False(names.SequenceEqual(previous), upgrade.UpgradeId + " " + level);
                    previous = names;
                }
            }
        }

        [Fact]
        public void ClickedUpgradesHaveOneStationPerLevelThatHardlyMoves()
        {
            foreach (var id in new[] { "field_radio", "med_station", "secure_case" })
            {
                var stations = Catalog.Upgrades.Upgrades.Single(u => u.UpgradeId == id).Levels
                    .Select(l => HideoutVisualPolicy.PiecesAt(Config, id, l.Level).Single(HideoutVisualPolicy.IsStation)).ToList();
                Assert.All(stations, s => Assert.True(Math.Abs(s.X - stations[0].X) <= 25 && Math.Abs(s.Z - stations[0].Z) <= 25, id));
            }
            // Whatever blocks the way in the stash corner opens the stash, at every level.
            foreach (var level in Catalog.Upgrades.Upgrades.Single(u => u.UpgradeId == HideoutVisualPolicy.StashUpgradeId).Levels)
            {
                var bodies = HideoutVisualPolicy.PiecesAt(Config, HideoutVisualPolicy.StashUpgradeId, level.Level).Where(HideoutVisualPolicy.HasBody).ToList();
                Assert.NotEmpty(bodies);
                Assert.All(bodies, b => Assert.True(HideoutVisualPolicy.IsStation(b), b.Name));
            }
        }

        [Fact]
        public void PiecesStandInsideTheHouseWithKnownLayersAndRoles()
        {
            foreach (var piece in Config.Families.SelectMany(f => f.Pieces))
            {
                Assert.True(HideoutVisualPolicy.TryGetLayerHeight(piece.Layer, out _), piece.Name);
                Assert.Contains(piece.Role, new[] { HideoutVisualPolicy.RoleDecor, HideoutVisualPolicy.RoleSolid, HideoutVisualPolicy.RoleStation });
                Assert.InRange(piece.X, -524f, 588f);
                Assert.InRange(piece.Z, -76f, 590f);
                Assert.True(piece.MinLevel <= piece.MaxLevel && piece.Size >= 0f, piece.Name);
                Assert.DoesNotContain(' ', piece.Name);
            }
        }

        [Fact]
        public void BodiesNeverStandOnEachOtherOrTooCloseToADoor()
        {
            var bodies = HideoutVisualPolicy.Bodies(Config, Maxed());
            var doors = new[] { (X: -96f, Z: 448f), (X: -320f, Z: 224f), (X: 62f, Z: 608f), (X: 224f, Z: 256f) };
            for (var i = 0; i < bodies.Count; i++)
            {
                Assert.All(doors, d => Assert.True(Distance(bodies[i].X, bodies[i].Z, d.X, d.Z) > 70, bodies[i].Name));
                for (var j = i + 1; j < bodies.Count; j++)
                    Assert.True(Distance(bodies[i].X, bodies[i].Z, bodies[j].X, bodies[j].Z) > 30, bodies[i].Name + " / " + bodies[j].Name);
            }
        }

        [Fact]
        public void RoomsAreRestoredOneByOneAndAllOfThemInTheEnd()
        {
            Assert.Empty(HideoutVisualPolicy.RestoredRooms(Config, new HideoutUpgradeState()));
            Assert.Equal(14, HideoutVisualPolicy.TotalLevels(Maxed()));
            Assert.Equal(Config.Rooms.Count, HideoutVisualPolicy.RestoredRooms(Config, Maxed()).Count);
            Assert.Equal(Config.Rooms.Count, Config.Rooms.Select(r => r.TotalLevels).Distinct().Count());
            Assert.All(Config.Rooms, r => Assert.All(r.Rects, q => Assert.True(q.X1 > q.X0 && q.Z1 > q.Z0)));
            Assert.Single(Config.Rooms, r => r.ClearBranches);
        }

        [Fact]
        public void MissingContentShowsNothing()
        {
            Assert.Empty(HideoutVisualPolicy.PiecesAt(null, "workbench", 3));
            Assert.Empty(HideoutVisualPolicy.RestoredRooms(new HideoutVisualsConfig(), Maxed()));
        }

        private static double Distance(float x, float z, float x2, float z2)
        {
            return Math.Sqrt((x - x2) * (x - x2) + (z - z2) * (z - z2));
        }
    }
}
