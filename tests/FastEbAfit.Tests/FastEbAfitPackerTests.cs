#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;

namespace FastEbAfit.Tests;

public sealed class FastEbAfitPackerTests
{
    [Fact]
    public void EmptyAndInvalidInputs_AreHandledSafely()
    {
        var container = new PackingContainerSpec(1, 50m, 40m, 30m);

        var emptyResult = FastEbAfitPacker.Pack(in container, Array.Empty<PackingItemSpec>());
        Assert.True(emptyResult.Summary.IsCompletePack);
        Assert.Empty(emptyResult.PackedItems);
        Assert.Empty(emptyResult.UnpackedItems);

        var zeroContainer = new PackingContainerSpec(2, 0m, 40m, 30m);
        var items = new[] { new PackingItemSpec(1, 10m, 10m, 10m, 1) };
        var zeroContainerResult = FastEbAfitPacker.Pack(in zeroContainer, items);
        Assert.False(zeroContainerResult.Summary.IsCompletePack);
        Assert.Empty(zeroContainerResult.PackedItems);
        Assert.Single(zeroContainerResult.UnpackedItems);

        var invalidItems = new[]
        {
            new PackingItemSpec(1, 10m, 10m, 10m, 0),
            new PackingItemSpec(2, -5m, 10m, 10m, 1),
            new PackingItemSpec(3, 10m, 10m, 10m, 2)
        };
        var mixedValidResult = FastEbAfitPacker.Pack(in container, invalidItems);
        Assert.False(mixedValidResult.Summary.IsCompletePack);
        Assert.Equal(2, mixedValidResult.PackedItems.Count);
        GeometryTestAssertions.AssertGeometricallyValid(in container, invalidItems, mixedValidResult.PackedItems);
    }

    [Theory]
    [InlineData("50", "40", "30", "50", "40", "30", true)]
    [InlineData("50", "40", "30", "30", "50", "40", true)]
    [InlineData("50", "40", "30", "40", "30", "50", true)]
    [InlineData("50", "40", "30", "50.1", "40", "30", false)]
    [InlineData("50", "40", "30", "35", "35", "35", false)]
    [InlineData("50", "40", "30", "41", "40", "31", false)]
    public void SingleItem_AllOrientationsAndBoundaries_ExactFit(
        string cLText, string cWText, string cHText,
        string d1Text, string d2Text, string d3Text,
        bool expectedFit)
    {
        var container = new PackingContainerSpec(
            1,
            decimal.Parse(cLText, CultureInfo.InvariantCulture),
            decimal.Parse(cWText, CultureInfo.InvariantCulture),
            decimal.Parse(cHText, CultureInfo.InvariantCulture));
        var items = new[]
        {
            new PackingItemSpec(
                42,
                decimal.Parse(d1Text, CultureInfo.InvariantCulture),
                decimal.Parse(d2Text, CultureInfo.InvariantCulture),
                decimal.Parse(d3Text, CultureInfo.InvariantCulture),
                1)
        };

        var result = FastEbAfitPacker.Pack(in container, items);
        var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);

        Assert.Equal(expectedFit, result.Summary.IsCompletePack);
        Assert.Equal(expectedFit ? 1 : 0, result.PackedItems.Count);
        Assert.Equal(expectedFit ? 0 : 1, result.UnpackedItems.Count);
        Assert.Equal(result.Summary.PackedCount, countOnly.PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, result.PackedItems);
    }

    [Fact]
    public void HomogeneousGuillotineTwoBlockSplit_PacksMoreThanSingleGridAndStaysValid()
    {
        // 40x25x10 container with 15x10x10 items: a 2-block guillotine split packs 6 units (2*2 + 2*1) vs 4 in one uniform grid
        var container = new PackingContainerSpec(1, 40m, 25m, 10m);
        var items = new[] { new PackingItemSpec(1, 15m, 10m, 10m, 10) };

        var result = FastEbAfitPacker.Pack(in container, items);
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, result.PackedItems);
        Assert.True(result.PackedItems.Count >= 6, $"Expected >= 6 items via 2-block split, got {result.PackedItems.Count}.");
        Assert.Equal(result.PackedItems.Count, FastEbAfitPacker.PackCountOnly(in container, items).PackedCount);
    }

    [Fact]
    public void Over64UniqueTypes_FallbackMaskPath_ValidZeroAllocAndMatchesCountOnly()
    {
        var container = new PackingContainerSpec(1, 120m, 80m, 100m);
        var items = new PackingItemSpec[80];
        var rng = new Random(9911);
        int totalUnits = 0;

        for (int i = 0; i < 80; i++)
        {
            decimal d1 = 10m + i * 0.21m;
            decimal d2 = 8m + (i % 13) * 0.37m;
            decimal d3 = 6m + rng.Next(1, 7) * 0.43m;
            int qty = (i % 3) + 1;
            items[i] = new PackingItemSpec(i + 1, d1, d2, d3, qty);
            totalUnits += qty;
        }

        var placements = new PackedItemPlacement[totalUnits];
        var packedPerSpec = new int[items.Length];

        // Warmup past Tier-1 JIT
        for (int w = 0; w < 5; w++)
        {
            _ = FastEbAfitPacker.Pack(in container, items, placements, packedPerSpec, out _);
            _ = FastEbAfitPacker.PackCountOnly(in container, items);
        }

        long beforePack = GC.GetAllocatedBytesForCurrentThread();
        var summary = FastEbAfitPacker.Pack(in container, items, placements, packedPerSpec, out int written);
        long allocPack = GC.GetAllocatedBytesForCurrentThread() - beforePack;

        long beforeCount = GC.GetAllocatedBytesForCurrentThread();
        var countSummary = FastEbAfitPacker.PackCountOnly(in container, items);
        long allocCount = GC.GetAllocatedBytesForCurrentThread() - beforeCount;

        Assert.Equal(0L, allocPack);
        Assert.Equal(0L, allocCount);
        Assert.Equal(summary.PackedCount, written);
        Assert.Equal(summary.PackedCount, countSummary.PackedCount);
        Assert.Equal(summary.PackedCount, packedPerSpec.Sum());
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, placements.AsSpan(0, written).ToArray());
    }

    [Fact]
    public void HighPrecisionDecimalFallback_OverSixDecimalPlaces_PacksCorrectly()
    {
        var container = new PackingContainerSpec(1, 30.1234567m, 20.1234567m, 10.1234567m);
        var items = new[]
        {
            new PackingItemSpec(1, 10.0000001m, 10.0000001m, 5.0000001m, 4),
            new PackingItemSpec(2, 15.0000001m, 10.0000001m, 5.0000001m, 2)
        };

        var result = FastEbAfitPacker.Pack(in container, items);
        Assert.True(result.Summary.IsCompletePack);
        Assert.Equal(6, result.PackedItems.Count);
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, result.PackedItems);
    }

    [Fact]
    public void DestinationSpanTooSmall_ThrowsArgumentException()
    {
        var container = new PackingContainerSpec(1, 50m, 40m, 30m);
        var items = new[] { new PackingItemSpec(1, 10m, 10m, 10m, 5) };
        var tinySpan = new PackedItemPlacement[2];

        Assert.Throws<ArgumentException>(() =>
        {
            FastEbAfitPacker.Pack(in container, items, tinySpan, out _);
        });
    }

    [Fact]
    public void SpanOverload_RecordsExactPackedCountsPerInputSpec()
    {
        var container = new PackingContainerSpec(1, 30m, 20m, 10m);
        var items = new[]
        {
            new PackingItemSpec(10, 30m, 20m, 10m, 1), // Fits completely
            new PackingItemSpec(20, 40m, 20m, 10m, 2)  // Never fits
        };
        var placements = new PackedItemPlacement[3];
        var counts = new int[2];

        var summary = FastEbAfitPacker.Pack(in container, items, placements, counts, out int written);

        Assert.False(summary.IsCompletePack);
        Assert.Equal(1, written);
        Assert.Equal(1, counts[0]);
        Assert.Equal(0, counts[1]);
    }

    [Fact]
    public void NullItemsList_ThrowsArgumentNullException()
    {
        var container = new PackingContainerSpec(1, 50m, 40m, 30m);
        Assert.Throws<ArgumentNullException>(() => FastEbAfitPacker.Pack(in container, (IReadOnlyList<PackingItemSpec>)null!));
    }

    [Fact]
    public void ExtremeDimensions_LargeAndMicroscopic_PackCorrectlyWithoutOverflow()
    {
        // Large scale (1,000,000m)
        var megaContainer = new PackingContainerSpec(1, 1_000_000m, 1_000_000m, 1_000_000m);
        var megaItems = new[] { new PackingItemSpec(1, 500_000m, 500_000m, 500_000m, 8) };
        var megaResult = FastEbAfitPacker.Pack(in megaContainer, megaItems);
        Assert.True(megaResult.Summary.IsCompletePack);
        Assert.Equal(8, megaResult.PackedItems.Count);
        Assert.Equal(100m, megaResult.Summary.PercentContainerVolumePacked);
        GeometryTestAssertions.AssertGeometricallyValid(in megaContainer, megaItems, megaResult.PackedItems);

        // Microscopic scale (0.001m)
        var microContainer = new PackingContainerSpec(2, 0.003m, 0.002m, 0.001m);
        var microItems = new[] { new PackingItemSpec(2, 0.001m, 0.001m, 0.001m, 6) };
        var microResult = FastEbAfitPacker.Pack(in microContainer, microItems);
        Assert.True(microResult.Summary.IsCompletePack);
        Assert.Equal(6, microResult.PackedItems.Count);
        Assert.Equal(100m, microResult.Summary.PercentContainerVolumePacked);
        GeometryTestAssertions.AssertGeometricallyValid(in microContainer, microItems, microResult.PackedItems);

        // Wide dynamic range (1,000,000m container with 0.001m items -> exercises Int128 homogeneous clamp)
        var wideItems = new[] { new PackingItemSpec(3, 0.001m, 0.001m, 0.001m, 100) };
        var wideCountOnly = FastEbAfitPacker.PackCountOnly(in megaContainer, wideItems);
        var wideResult = FastEbAfitPacker.Pack(in megaContainer, wideItems);
        Assert.True(wideResult.Summary.IsCompletePack);
        Assert.Equal(100, wideResult.PackedItems.Count);
        Assert.Equal(100, wideCountOnly.PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in megaContainer, wideItems, wideResult.PackedItems);
    }
}
