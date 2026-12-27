using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public sealed class Milestone18FurniturePolicyTests
    {
        private const string Layout = "med_hideout_04";

        private static FurnitureSpot Spot(string name, float x, float z, float yaw = 0f)
        {
            return new FurnitureSpot { Name = name, X = x, Z = z, RotationY = yaw };
        }

        private static HideoutFurniturePlacementRecord Moved(string id, float x, float z, float yaw = 0f)
        {
            return new HideoutFurniturePlacementRecord { FurnitureId = id, WorldX = x, WorldZ = z, RotationY = yaw };
        }

        private static HideoutContainerSnapshot Box(string id, params string[] items)
        {
            var box = new HideoutContainerSnapshot { ContainerId = id, DisplayName = id, Inventory = SerializedInventory.Empty(4) };
            for (var i = 0; i < items.Length; i++)
                box.Inventory.Slots.Add(new SerializedSlot { Index = i, Item = new SerializedItem { InstanceId = items[i], TypeId = "rag", Amount = 1 } });
            return box;
        }

        private static string[] Ids(IEnumerable<string> known, params FurnitureSpot[] spots)
        {
            return HideoutFurniturePolicy.AssignIds(Layout, spots, known).ToArray();
        }

        [Theory]
        [InlineData("Stool", "Stool")]
        [InlineData("Stool(Clone)", "Stool")]
        [InlineData("Stool (3)", "Stool")]
        [InlineData("Stool (3)(Clone) ", "Stool")]
        [InlineData("Stool (old)", "Stool (old)")]
        [InlineData(null, "furniture")]
        public void NamesAreCleaned(string raw, string clean)
        {
            Assert.Equal(clean, HideoutFurniturePolicy.CleanName(raw));
        }

        [Fact]
        public void IdsUseTheRoundedOriginalSpot()
        {
            Assert.Equal(new[] { "med_hideout_04/Stool@-225,403", "med_hideout_04/Lamp@0,1" }, Ids(null, Spot("Stool(Clone)", -224.6f, 403.2f), Spot("Lamp", -0.4f, 0.5f)));
        }

        [Fact]
        public void IdsDoNotDependOnDiscoveryOrder()
        {
            var a = Spot("Chair", 10f, 10f);
            var b = Spot("Chair (1)", 10.2f, 10f);
            var c = Spot("Chair", 90f, 10f);
            var forward = Ids(null, a, b, c);
            Assert.Equal(new[] { "med_hideout_04/Chair@10,10", "med_hideout_04/Chair@10,10#2", "med_hideout_04/Chair@90,10" }, forward);
            Assert.Equal(forward.Reverse(), Ids(null, c, b, a));
            Assert.Equal(forward, Ids(forward, a, b, c));
        }

        [Fact]
        public void KnownIdsSurviveASmallNudgeAndAreNeverReusedForAnotherPiece()
        {
            var known = new[] { "med_hideout_04/Chair@10,10", "med_hideout_04/Chair@60,10", "other/Chair@90,10", "med_hideout_04/Table@90,10" };
            Assert.Equal(new[] { known[1], known[0], "med_hideout_04/Chair@90,10" }, Ids(known, Spot("Chair", 57f, 12f), Spot("Chair", 13f, 9f), Spot("Chair", 90f, 10f)));
            // The closer of two takes the id, the other one gets its own.
            Assert.Equal(new[] { "med_hideout_04/Chair@35,10", known[0] }, Ids(new[] { known[0] }, Spot("Chair", 35f, 10f), Spot("Chair", 12f, 10f)));
            Assert.Equal(new[] { "med_hideout_04/Chair@200,10" }, Ids(known, Spot("Chair", 200f, 10f)));
        }

        [Fact]
        public void LabelsAreNumberedAndNeverEmpty()
        {
            Assert.Equal(new[] { "CONTAINER", "WARDROBE", "CONTAINER 2", "FURNITURE" }, HideoutFurniturePolicy.MakeLabels(new[] { "Container", "Wardrobe ", "container", null }));
        }

        [Fact]
        public void ContainersWithoutALiveCopyAreKeptUnchanged()
        {
            var saved = new[] { Box("a", "1"), Box("gone", "2", "3"), Box("b", "4") };
            var merged = HideoutFurniturePolicy.MergeContainers(saved, new[] { Box("new", "5"), Box("B"), Box("a", "1", "4") });

            Assert.Equal(new[] { "a", "gone", "B", "new" }, merged.Select(c => c.ContainerId));
            Assert.Equal(new[] { "1,4", "2,3", "", "5" }, merged.Select(c => string.Join(",", c.Inventory.Slots.Select(s => s.Item.InstanceId))));
            Assert.NotSame(saved[1], merged[1]);
            Assert.Empty(HideoutFurniturePolicy.MergeContainers(null, null));
        }

        [Theory]
        [InlineData(50f, 50f, 0f, true)]
        [InlineData(101f, 50f, 0f, false)]
        [InlineData(50f, -1f, 0f, false)]
        [InlineData(float.NaN, 50f, 0f, false)]
        [InlineData(50f, float.PositiveInfinity, 0f, false)]
        [InlineData(50f, 50f, float.NaN, false)]
        public void PlacementsMustBeFiniteAndInBounds(float x, float z, float yaw, bool valid)
        {
            Assert.Equal(valid, HideoutFurniturePolicy.IsValidPlacement(Moved("a", x, z, yaw), 0f, 100f, 0f, 100f));
            Assert.False(HideoutFurniturePolicy.IsValidPlacement(Moved(" ", 50f, 50f), 0f, 100f, 0f, 100f));
            Assert.False(HideoutFurniturePolicy.IsValidPlacement(null, 0f, 100f, 0f, 100f));
        }

        [Theory]
        [InlineData(350f, 10f, 20f)]
        [InlineData(10f, 350f, -20f)]
        [InlineData(-90f, 270f, 0f)]
        public void AnglesWrap(float from, float to, float delta)
        {
            Assert.Equal(delta, HideoutFurniturePolicy.AngleDelta(from, to));
        }

        [Fact]
        public void MovedNeedsARealDistanceOrTurn()
        {
            Assert.False(HideoutFurniturePolicy.HasMoved(0f, 0f, 359f, 2f, 2f, 1f));
            Assert.True(HideoutFurniturePolicy.HasMoved(0f, 0f, 0f, 5f, 0f, 0f));
            Assert.True(HideoutFurniturePolicy.HasMoved(0f, 0f, 0f, 0f, 0f, -10f));
        }

        [Fact]
        public void ARefusedPieceKeepsOthersOffItsOriginalSpot()
        {
            var originals = new Dictionary<string, FurnitureSpot> { ["a"] = Spot("a", 0f, 0f), ["b"] = Spot("b", 100f, 0f), ["c"] = Spot("c", 200f, 0f) };
            // b went to a's spot, c to b's, a out of bounds: refusing a sends all of them home.
            var chain = new[] { Moved("b", 5f, 0f), Moved("c", 95f, 0f), Moved("a", 999f, 0f), Moved("unknown", 1f, 1f) };
            Assert.Empty(HideoutFurniturePolicy.ResolvePlacements(originals, chain, r => r.WorldX < 500f));

            chain[2].WorldX = 300f;
            Assert.Equal(new[] { "a", "b", "c" }, HideoutFurniturePolicy.ResolvePlacements(originals, chain, r => r.WorldX < 500f).Keys.OrderBy(k => k));
            Assert.Empty(HideoutFurniturePolicy.ResolvePlacements(originals, null, r => true));
        }

        [Fact]
        public void PlacementsMergeWithTheSavedOnes()
        {
            var saved = new[] { Moved("gone", 1f, 1f), Moved("home", 2f, 2f), Moved("same", 3f, 3f), Moved("again", 4f, 4f) };
            var merged = HideoutFurniturePolicy.MergePlacements(saved, new[] { "home", "SAME", "again", "first" },
                new[] { Moved("first", 9f, 9f), Moved("same", 3.5f, 3f, 1f), Moved("again", 40f, 4f) });

            Assert.Equal(new[] { ("gone", 1f), ("same", 3f), ("again", 40f), ("first", 9f) }, merged.Select(r => (r.FurnitureId, r.WorldX)));
            Assert.False(HideoutFurniturePolicy.SamePlacements(saved, merged));
            Assert.True(HideoutFurniturePolicy.SamePlacements(merged, HideoutFurniturePolicy.MergePlacements(merged, new[] { "same" }, new[] { Moved("same", 3f, 4f) })));
            Assert.True(HideoutFurniturePolicy.SamePlacements(null, new HideoutFurniturePlacementRecord[0]));
        }
    }
}
