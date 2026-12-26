using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class Milestone5MapOverhaulTests
    {
        private const string Meadow = "dry_meadow";
        private const string Forest = "silent_forest";
        private const string Woods = "old_woods";
        private const string Swamp = "swamp";

        private readonly ContentCatalog _catalog = Content.Load();

        // ---- real content ----

        [Theory]
        [InlineData(Meadow, 3, 3, "med_cottage_tree_01", 2, "field_stash_meadow")]
        [InlineData(Forest, 3, 4, "big_farm_02", 3, "field_stash_forest")]
        [InlineData(Woods, 3, 4, "big_hideout_03", 3, "field_stash_woods")]
        [InlineData(Swamp, 3, 4, "med_hideout_05", 3, "field_stash_swamp")]
        public void ExpandedSectorsHaveTheirNewShape(string sectorId, int width, int height, string unsealed, int caches, string stashTier)
        {
            var raid = _catalog.FindRaid(sectorId);
            var layout = raid.MapLayout;
            Assert.True(layout.Enabled);
            Assert.Equal((width, height), (layout.PlayableColMax - layout.PlayableColMin + 1, layout.PlayableRowMax - layout.PlayableRowMin + 1));
            Assert.Equal(width * height, raid.ExpectedChunkCount);
            Assert.Equal(3, raid.RequiredExtractionCount);
            Assert.Empty(raid.SealedTransitionLocations);
            Assert.Equal(new[] { unsealed }, layout.UnsealLocationIds);
            Assert.True(raid.FieldCaches.Enabled);
            Assert.Equal((caches, stashTier), (raid.FieldCaches.Count, raid.FieldCaches.LootTierId));
        }

        [Theory]
        [InlineData(Meadow, 3, 3)]
        [InlineData(Forest, 3, 4)]
        [InlineData(Woods, 3, 4)]
        [InlineData(Swamp, 3, 4)]
        public void BordersFitTheSectorAndUseNoForbiddenPieces(string sectorId, int width, int height)
        {
            var variants = _catalog.FindRaid(sectorId).MapLayout.BorderVariants;
            Assert.Equal(3, variants.Count);
            foreach (var variant in variants)
            {
                Assert.Equal((width, width, height, height), (variant.South.Count, variant.North.Count, variant.West.Count, variant.East.Count));
                Assert.DoesNotContain(Pieces(variant), p => p.Contains("cottageTrailer", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(Pieces(variant), p => p.StartsWith("border_gate_", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(Pieces(variant), p => p.StartsWith("border_main_gate_", StringComparison.OrdinalIgnoreCase));
            }
        }

        [Theory]
        [InlineData(Meadow)]
        [InlineData(Forest)]
        [InlineData(Woods)]
        [InlineData(Swamp)]
        public void NoMajorLocationIsAlsoAGridObject(string sectorId)
        {
            var layout = _catalog.FindRaid(sectorId).MapLayout;
            Assert.NotEmpty(layout.MajorLocationPool);
            Assert.NotEmpty(layout.GridObjects);
            Assert.Empty(layout.MajorLocationPool.Intersect(layout.GridObjects.Select(g => g.PresetName), StringComparer.OrdinalIgnoreCase));
        }

        [Fact]
        public void TheForestKeepsItsSouthEdgeInsideThePathfindingGrid()
        {
            var allowed = new[] { "border_main_01", "border_main_02", "border_main_03", "border_main_cottage_01", "border_main_railroad_01" };
            var layout = _catalog.FindRaid(Forest).MapLayout;
            Assert.Equal(1, layout.PlayableRowMin);
            foreach (var variant in layout.BorderVariants)
            {
                Assert.All(variant.South, piece => Assert.Contains(piece, allowed));
                Assert.InRange(Pieces(variant).Count(p => p.Contains("wolfmanHideout", StringComparison.OrdinalIgnoreCase)), 0, 1);
            }
        }

        [Fact]
        public void OldWoodsKeepsItsSpecialPlacesAndSouthEdge()
        {
            var raid = _catalog.FindRaid(Woods);
            var layout = raid.MapLayout;
            Assert.Equal(new[] { "gridObj_med_cottage_tree_01_clone", "mini_mutated_roots_02" }, layout.StripNativeGridObjects);

            // The game itself spells it "musican"; the corrected spelling would match nothing.
            const string house = "med_musican_house_01";
            Assert.Contains(house, layout.MajorLocationPool);
            Assert.Contains(house, raid.HotZoneLandmarks);
            Assert.Contains(house, raid.Vault.PreferredLandmarks);
            Assert.DoesNotContain(layout.MajorLocationPool.Concat(raid.HotZoneLandmarks), id => id.Contains("musician", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(new[] { "big_church_ruins_01", "big_hideout_03", house }, raid.PoiDefenders.Select(d => d.LandmarkId));

            Assert.Equal(1, layout.PlayableRowMin);
            foreach (var variant in layout.BorderVariants)
            {
                Assert.DoesNotContain(variant.South, p => p.Contains("_road_", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(variant.South, p => p.Contains("wolfmanHideout", StringComparison.OrdinalIgnoreCase));
            }
        }

        [Theory]
        [InlineData("field_stash_meadow")]
        [InlineData("field_stash_forest")]
        [InlineData("field_stash_woods")]
        [InlineData("field_stash_swamp")]
        public void FieldStashItemsAreKnownAndWellFormed(string tierId)
        {
            var tier = Assert.Single(_catalog.Loot.Tiers, t => t.TierId == tierId);
            Assert.InRange(tier.MinRolls, 1, tier.MaxRolls);
            Assert.True(tier.Entries.Count >= tier.MaxRolls);
            Assert.Equal(tier.Entries.Count, tier.Entries.Select(e => e.TypeId).Distinct().Count());
            Assert.All(tier.Entries, entry =>
            {
                Assert.True(_catalog.FindItem(entry.TypeId) != null, entry.TypeId);
                Assert.True(entry.Weight > 0, entry.TypeId);
                Assert.True(entry.MinAmount >= 1 && entry.MaxAmount >= entry.MinAmount, entry.TypeId);
            });
        }

        // ---- validation ----

        [Fact]
        public void RealContentPassesValidation()
        {
            var issues = EconomyCalculator.ValidateNoArbitrage(_catalog);
            Assert.True(issues.Count == 0, string.Join(Environment.NewLine, issues.Select(i => i.Rule + ": " + i.Detail)));
        }

        [Fact]
        public void UnknownFieldCacheTiersAreReported()
        {
            var caches = _catalog.FindRaid(Meadow).FieldCaches;
            caches.LootTierId = "no_such_stash";
            caches.GuardDropTierId = "no_such_drop";
            Assert.Equal(2, EconomyCalculator.ValidateNoArbitrage(_catalog).Count);
            AssertIssue("LootTierId", "no_such_stash");
            AssertIssue("LootTierId", "no_such_drop");

            caches.Enabled = false;
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        [Fact]
        public void UnknownPoiDefenderTiersAreReported()
        {
            var defenders = _catalog.FindRaid(Forest).PoiDefenders;
            defenders[0].DropTierId = string.Empty; // no drop is fine
            defenders[1].DropTierId = "no_such_drop";
            AssertOnlyIssue("LootTierId", "no_such_drop");
        }

        [Fact]
        public void AWrongChunkCountIsReported()
        {
            _catalog.FindRaid(Meadow).ExpectedChunkCount = 8;
            AssertOnlyIssue("MapLayout", "expectedChunkCount is 8");
        }

        [Theory]
        [InlineData(4, 2, 4, "gridSide")]
        [InlineData(7, -1, 1, "columns -1..1")]
        [InlineData(7, 4, 2, "columns 4..2")]
        [InlineData(7, 5, 7, "columns 5..7")]
        public void APlayableAreaOutsideTheGridIsReported(int gridSide, int colMin, int colMax, string detail)
        {
            var layout = _catalog.FindRaid(Meadow).MapLayout;
            (layout.GridSide, layout.PlayableColMin, layout.PlayableColMax) = (gridSide, colMin, colMax);
            AssertIssue("MapLayout", detail);
        }

        [Theory]
        [InlineData("south")]
        [InlineData("north")]
        [InlineData("west")]
        [InlineData("east")]
        public void AWrongBorderLengthIsReported(string side)
        {
            Side(Forest, side).RemoveAt(0);
            AssertOnlyIssue("MapLayout", side + " has ");
        }

        [Theory]
        [InlineData(Meadow, "north", "border_main_cottageTrailer_01")]
        [InlineData(Meadow, "west", "BORDER_MAIN_COTTAGETRAILER_01")]
        [InlineData(Meadow, "east", "border_gate_04_burned_cottage")]
        [InlineData(Meadow, "east", "border_main_gate_doctorEntrance_01")]
        [InlineData(Woods, "north", "border_main_gate_doctorEntrance_01")]
        [InlineData(Forest, "south", "border_main_cottageTrailer_01")]
        [InlineData(Forest, "south", "border_main_wolfmanHideout_01")]
        [InlineData(Forest, "south", "border_main_road_01")]
        public void ForbiddenBorderPiecesAreReported(string sectorId, string side, string piece)
        {
            Side(sectorId, side)[0] = piece;
            AssertOnlyIssue("MapLayout", piece);
        }

        [Theory]
        [InlineData(Meadow, "south", "border_main_wolfmanHideout_01")]
        [InlineData(Meadow, "south", "border_main_road_01")]
        [InlineData(Forest, "south", "border_main_railroad_01")]
        [InlineData(Forest, "north", "border_main_road_01")]
        public void PiecesAreAllowedWhereTheyFit(string sectorId, string side, string piece)
        {
            Side(sectorId, side)[0] = piece;
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        [Fact]
        public void ALocationInBothPoolsIsReported()
        {
            var layout = _catalog.FindRaid(Meadow).MapLayout;
            layout.GridObjects.Add(new RaidGridObjectConfig { PresetName = layout.MajorLocationPool[0].ToUpperInvariant() });
            AssertOnlyIssue("MapLayout", layout.MajorLocationPool[0]);
        }

        [Fact]
        public void ADisabledLayoutIsNotChecked()
        {
            var raid = _catalog.FindRaid(Meadow);
            raid.MapLayout.Enabled = false;
            raid.ExpectedChunkCount = 4;
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        // ---- helpers ----

        private static IEnumerable<string> Pieces(RaidBorderVariantConfig variant)
        {
            return variant.South.Concat(variant.North).Concat(variant.West).Concat(variant.East);
        }

        private List<string> Side(string sectorId, string side)
        {
            var variant = _catalog.FindRaid(sectorId).MapLayout.BorderVariants[0];
            return side switch
            {
                "south" => variant.South,
                "north" => variant.North,
                "west" => variant.West,
                _ => variant.East
            };
        }

        private void AssertIssue(string rule, string detail)
        {
            Assert.Contains(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == rule && i.Detail.Contains(detail));
        }

        private void AssertOnlyIssue(string rule, string detail)
        {
            var issue = Assert.Single(EconomyCalculator.ValidateNoArbitrage(_catalog));
            Assert.Equal(rule, issue.Rule);
            Assert.Contains(detail, issue.Detail);
        }
    }
}
