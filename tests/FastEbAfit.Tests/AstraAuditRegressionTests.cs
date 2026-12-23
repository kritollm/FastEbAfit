#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Xunit;

namespace FastEbAfit.Tests;

/// <summary>
/// Targeted regression tests derived from independent differential &amp; numeric audit counterexamples.
/// Every test asserts strict geometry, bounds, orientation, weight, and v1.1.0 quality parity.
/// </summary>
public sealed class AstraAuditRegressionTests
{
    [Theory]
    [InlineData(1_000_000)]     // Exercises Int64 scaled engine (> Int32 dimension bound)
    [InlineData(1)]             // Exercises Int32 scaled engine
    public void Finding01_EqualNeighborSkyline_Int32AndInt64_ZeroOverlap(long scaleFactor)
    {
        decimal d = scaleFactor;
        var container = new PackingContainerSpec(1, 14m * d, 5m, 1m);
        var items = new PackingItemSpec[]
        {
            new(1, 6m * d, 5m, 1m, 1, ItemOrientations.Fixed),
            new(2, 5m * d, 3m, 1m, 1, ItemOrientations.Fixed),
            new(3, 3m * d, 5m, 1m, 1, ItemOrientations.Fixed),
            new(4, 4m * d, 2m, 1m, 1, ItemOrientations.Fixed)
        };

        var res = FastEbAfitPacker.Pack(in container, items);
        Assert.True(res.Summary.IsCompletePack);
        Assert.Equal(4, res.PackedItems.Count);
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, res.PackedItems);
        GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in container, res.PackedItems);

        var item4 = Assert.Single(res.PackedItems, p => p.Id == 4);
        Assert.Equal(6m * d, item4.CoordX);
    }

    [Fact]
    public void Finding01_EqualNeighborSkyline_DecimalFallback_ZeroOverlap()
    {
        decimal d = 1.0000001m; // > 6 decimal places -> exercises Decimal fallback engine
        var container = new PackingContainerSpec(1, 14m * d, 5m, 1m);
        var items = new PackingItemSpec[]
        {
            new(1, 6m * d, 5m, 1m, 1, ItemOrientations.Fixed),
            new(2, 5m * d, 3m, 1m, 1, ItemOrientations.Fixed),
            new(3, 3m * d, 5m, 1m, 1, ItemOrientations.Fixed),
            new(4, 4m * d, 2m, 1m, 1, ItemOrientations.Fixed)
        };

        var res = FastEbAfitPacker.Pack(in container, items);
        Assert.True(res.Summary.IsCompletePack);
        Assert.Equal(4, res.PackedItems.Count);
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, res.PackedItems);
        GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in container, res.PackedItems);

        var item4 = Assert.Single(res.PackedItems, p => p.Id == 4);
        Assert.Equal(6m * d, item4.CoordX);
    }

    [Fact]
    public void Finding02_PrecomputedLayerTieOrdering_MatchesV110AndReferenceVolume()
    {
        // Case A: 19x16x16 -> v1.1.0 & reference achieve 14 items / 3956 volume
        var c1 = new PackingContainerSpec(1, 19m, 16m, 16m);
        var items1 = new PackingItemSpec[]
        {
            new(1, 7m, 3m, 12m, 5),
            new(2, 6m, 9m, 3m, 4),
            new(3, 10m, 10m, 2m, 3),
            new(4, 6m, 11m, 7m, 4)
        };

        var r1 = FastEbAfitPacker.Pack(in c1, items1);
        Assert.True(r1.Summary.PackedVolume >= 3956m, $"Expected volume >= 3956, got {r1.Summary.PackedVolume}");
        Assert.Equal(r1.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in c1, items1).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in c1, items1, r1.PackedItems);

        // Case B: 7x16x14 -> v1.1.0 & reference achieve 6 items / 894 volume
        var c2 = new PackingContainerSpec(2, 7m, 16m, 14m);
        var items2 = new PackingItemSpec[]
        {
            new(1, 12m, 3m, 4m, 1),
            new(2, 1m, 10m, 12m, 5),
            new(3, 10m, 3m, 9m, 4),
            new(4, 6m, 9m, 10m, 1)
        };

        var r2 = FastEbAfitPacker.Pack(in c2, items2);
        Assert.True(r2.Summary.PackedVolume >= 894m, $"Expected volume >= 894, got {r2.Summary.PackedVolume}");
        Assert.True(r2.Summary.PackedCount >= 6, $"Expected count >= 6, got {r2.Summary.PackedCount}");
        Assert.Equal(r2.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in c2, items2).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in c2, items2, r2.PackedItems);
    }

    [Fact]
    public void Finding03_VariantTieBreaking_PreservesPackedCountAndMultiContainerSuccess()
    {
        // Single-container equal-volume tie: 19x11x10 -> v1.1.0 & reference pack 4 items (vol 1458), not 3
        var c = new PackingContainerSpec(1, 19m, 11m, 10m);
        var items = new PackingItemSpec[]
        {
            new(1, 9m, 6m, 9m, 5),
            new(2, 9m, 12m, 3m, 5)
        };

        var r = FastEbAfitPacker.Pack(in c, items);
        Assert.Equal(1458m, r.Summary.PackedVolume);
        Assert.True(r.Summary.PackedCount >= 4, $"Expected >= 4 packed items at volume 1458, got {r.Summary.PackedCount}");
        Assert.Equal(r.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in c, items).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in c, items, r.PackedItems);

        // Downstream MultiContainer failure case (MaxContainers = 3, all 16 units must pack)
        var templates = new ContainerTemplate[]
        {
            new(1, "T1", 10m, 9m, 8m, MaxWeight: 16m),
            new(2, "T2", 5m, 8m, 8m, MaxWeight: 28m)
        };
        var weightedItems = new WeightedItemSpec[]
        {
            new(1, 4m, 1m, 5m, Weight: 6m, Quantity: 6),
            new(2, 2m, 4m, 5m, Weight: 6m, Quantity: 5),
            new(3, 5m, 3m, 3m, Weight: 3m, Quantity: 1),
            new(4, 5m, 4m, 3m, Weight: 1m, Quantity: 4)
        };

        var multi = MultiContainerPacker.Pack(weightedItems, templates, new MultiContainerOptions { MaxContainers = 3 });
        Assert.True(multi.IsSuccessful, $"Expected all 16 units to pack within 3 containers, error: {multi.ErrorMessage}");
        Assert.Empty(multi.UnpackedItems);
        GeometryTestAssertions.AssertMultiContainerValid(weightedItems, multi);
    }

    [Fact]
    public void Finding04_ScaledInt128VolumeOverflow_StillPacksValidFullContainerItem()
    {
        var container = new PackingContainerSpec(1, 1_000_000m, 1_000_000m, 1_000_000m);
        var items = new PackingItemSpec[]
        {
            new(1, 1_000_000m, 1_000_000m, 1_000_000m, 171),
            new(2, 0.000001m, 1m, 1m, 1)
        };

        var res = FastEbAfitPacker.Pack(in container, items);
        Assert.Equal(1, res.Summary.PackedCount);
        Assert.Equal(1_000_000_000_000_000_000m, res.Summary.PackedVolume);
        Assert.Equal(1, FastEbAfitPacker.PackCountOnly(in container, items).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, res.PackedItems);
    }

    [Fact]
    public void Finding05_HomogeneousWeightCap_NeverExceedsMaxWeightAndNeverThrowsOnTinyWeight()
    {
        // Case A: 28-digit decimal rounding near cap (59.999... / 30 == 2 if unverified!)
        const decimal cap = 59.999999999999999999999999999m;
        var templatesA = new ContainerTemplate[] { new(1, "T1", 3m, 1m, 1m, MaxWeight: cap) };
        var itemsA = new WeightedItemSpec[] { new(1, 1m, 1m, 1m, Weight: 30m, Quantity: 3) };

        var resA = MultiContainerPacker.Pack(itemsA, templatesA, new MultiContainerOptions { EnableBulkOptimization = false });
        Assert.True(resA.IsSuccessful);
        Assert.Equal(3, resA.Containers.Count);
        Assert.All(resA.Containers, c => Assert.True(c.TotalWeight <= cap, $"Overweight container: {c.TotalWeight} > {cap}"));
        GeometryTestAssertions.AssertMultiContainerValid(itemsA, resA);

        // Also test with bulk optimization enabled
        var itemsABulk = new WeightedItemSpec[] { new(1, 1m, 1m, 1m, Weight: 30m, Quantity: 60) };
        var resABulk = MultiContainerPacker.Pack(itemsABulk, templatesA, new MultiContainerOptions { MaxContainers = 100, EnableBulkOptimization = true });
        Assert.True(resABulk.IsSuccessful);
        Assert.Equal(60, resABulk.Containers.Count);
        Assert.All(resABulk.Containers, c => Assert.True(c.TotalWeight <= cap, $"Bulk overweight container: {c.TotalWeight} > {cap}"));

        // Case B: Tiny weight 1e-28m must not throw OverflowException in SafeCap
        var templatesB = new ContainerTemplate[] { new(1, "T1", 2m, 1m, 1m, MaxWeight: 100m) };
        var itemsB = new WeightedItemSpec[] { new(1, 1m, 1m, 1m, Weight: 0.0000000000000000000000000001m, Quantity: 3) };
        var resB = MultiContainerPacker.Pack(itemsB, templatesB, new MultiContainerOptions { EnableBulkOptimization = false });
        Assert.True(resB.IsSuccessful);
        Assert.Equal(2, resB.Containers.Count);
        GeometryTestAssertions.AssertMultiContainerValid(itemsB, resB);
    }

    [Fact]
    public void Finding06_DecimalMinVolumeRounding_DoesNotRejectCompleteSingleContainerPack()
    {
        var templates = new ContainerTemplate[] { new(1, "T1", 60m, 1m, 1m) };
        var items = new WeightedItemSpec[]
        {
            new(1, 1.0000000000000000000000000001m, 1m, 1m, Weight: 0m, Quantity: 15, AllowedOrientations: ItemOrientations.Fixed)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            MaxContainers = 1,
            InitialCandidateLimit = 10,
            MaxAdaptiveCandidateLimit = 10,
            EnableBulkOptimization = false
        });

        Assert.True(res.IsSuccessful, $"Expected complete pack of 15 units, error: {res.ErrorMessage}");
        var box = Assert.Single(res.Containers);
        Assert.Equal(15, box.Placements.Count);
        GeometryTestAssertions.AssertMultiContainerValid(items, res);
    }

    [Fact]
    public void Finding07_EqualVolumeGroupOrdering_PreservesInputOrderAndPackedCount()
    {
        var templates = new ContainerTemplate[] { new(1, "T1", 2m, 1m, 1m, MaxWeight: 2m) };
        var items = new WeightedItemSpec[]
        {
            new(1, 1m, 1m, 1m, Weight: 1m, Quantity: 2), // Light items first in input
            new(2, 1m, 1m, 1m, Weight: 2m, Quantity: 2)  // Heavy items second in input
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            MaxContainers = 1,
            EnableBulkOptimization = false
        });

        var box = Assert.Single(res.Containers);
        Assert.Equal(2, box.Placements.Count);
        Assert.Equal(2m, box.TotalWeight);
        Assert.All(box.Placements, p => Assert.Equal(1, p.Id));
        GeometryTestAssertions.AssertMultiContainerValid(items, res);
    }

    [Fact]
    public void Finding08_ExtremeMagnitudes_DoNotOverflow()
    {
        // 8a: FastEbAfitPacker maxDim * candidateScale overflow (10^28 x 1.0 x 1)
        var hugeContainer = new PackingContainerSpec(1, 10_000_000_000_000_000_000_000_000_000m, 1.0m, 1m);
        var cubes = new PackingItemSpec[] { new(1, 1m, 1m, 1m, 2) };
        var hugeRes = FastEbAfitPacker.Pack(in hugeContainer, cubes);
        Assert.True(hugeRes.Summary.IsCompletePack);
        Assert.Equal(2, hugeRes.PackedItems.Count);
        GeometryTestAssertions.AssertGeometricallyValid(in hugeContainer, cubes, hugeRes.PackedItems);

        // 8b: Homogeneous guillotine c1 + c2 overflow at targetCount = int.MaxValue
        var guillotineContainer = new PackingContainerSpec(1, 5m, 450_000_000m, 6m);
        var guillotineItems = new PackingItemSpec[] { new(1, 2m, 3m, 1m, int.MaxValue, ItemOrientations.UprightOnly) };
        var gSummary = FastEbAfitPacker.PackCountOnly(in guillotineContainer, guillotineItems);
        Assert.Equal(int.MaxValue, gSummary.PackedCount);

        // 8c: MultiContainerPacker rawMin utilization * volume overflow at s = 10^9
        const decimal s = 1_000_000_000m;
        var largeTemplates = new ContainerTemplate[]
        {
            new(1, "T1", 2m * s, s, s, MaxWeight: 1m),
            new(2, "T2", s, 3m * s, s, MaxWeight: 1m)
        };
        var largeItems = new WeightedItemSpec[]
        {
            new(1, s, s, s, Weight: 1m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed),
            new(2, s, 2.5m * s, s, Weight: 1m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed)
        };
        var largeRes = MultiContainerPacker.Pack(largeItems, largeTemplates, new MultiContainerOptions { EnableBulkOptimization = false });
        Assert.True(largeRes.IsSuccessful);
        Assert.Equal(2, largeRes.Containers.Count);
        GeometryTestAssertions.AssertMultiContainerValid(largeItems, largeRes);
    }

    [Fact]
    public void Finding11_EarlyUtilizationGuard_DoesNotSkipBetterWeightTrimmedDownsize()
    {
        var templates = new ContainerTemplate[]
        {
            new(1, "Small_1kg", 3m, 2m, 1m, MaxWeight: 1m),   // Vol 6 -> fits 2.9x2x1 (5.8) at 96.67%
            new(2, "Med_5kg",   5m, 2m, 1m, MaxWeight: 5m),   // Vol 10 -> fits 3x2x1 (6.0) at 60%
            new(3, "Large_1kg", 10m, 2m, 1m, MaxWeight: 1m)   // Vol 20 -> fits both geometrically, trimmed to 2.9x2x1 -> downsizes to Small_1kg!
        };
        var items = new WeightedItemSpec[]
        {
            new(1, 3m, 2m, 1m, Weight: 5m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed),
            new(2, 2.9m, 2m, 1m, Weight: 1m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            EnableBulkOptimization = false,
            DownsizeWeightTrimmedContainers = true
        });

        Assert.True(res.IsSuccessful);
        Assert.Equal(2, res.Containers.Count);
        Assert.Contains(res.Containers, c => c.Template!.Name == "Small_1kg" && c.VolumeUtilizationPercent > 96m);
        GeometryTestAssertions.AssertMultiContainerValid(items, res);
    }

    [Fact]
    public void Round2_High01_GroupedWeightRounding_NeverEmitsOverweightContainer()
    {
        const decimal cap = 9.000000000000000000000000005m;
        var templates = new ContainerTemplate[]
        {
            new(1, "T1", 10m, 1m, 1m, MaxWeight: cap)
        };
        var items = new WeightedItemSpec[]
        {
            new(1, 1m, 1m, 1m, Weight: 1.0000000000000000000000000006m, Quantity: 9, AllowedOrientations: ItemOrientations.Fixed),
            new(2, 1m, 1m, 1m, Weight: 0m, Quantity: 2, AllowedOrientations: ItemOrientations.Fixed)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            MaxWeightPerContainer = cap,
            EnableBulkOptimization = false
        });

        Assert.True(res.IsSuccessful);
        Assert.All(res.Containers, c =>
        {
            Assert.False(c.IsOversized);
            Assert.True(c.TotalWeight <= cap, $"Overweight normal container: {c.TotalWeight} > {cap}");
            decimal summed = c.Placements.Sum(p => p.Id == 1 ? 1.0000000000000000000000000006m : 0m);
            Assert.True(summed <= cap, $"Summed placement weight exceeded cap: {summed} > {cap}");
        });
        GeometryTestAssertions.AssertMultiContainerValid(items, res, cap);
    }

    [Fact]
    public void Round2_High02_VolumeRounding_NeverBypassesWeightCap()
    {
        const decimal h = 1.0000000000000000000000000001m;
        var templates = new ContainerTemplate[]
        {
            new(1, "T1", 3m, 0.6m, h, MaxWeight: 3m)
        };
        var items = new WeightedItemSpec[]
        {
            new(1, 1m, 0.6m, h, Weight: 1m, Quantity: 2, AllowedOrientations: ItemOrientations.Fixed),
            new(2, 1m, 0.6m, h, Weight: 2m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 3m,
            EnableBulkOptimization = false
        });

        Assert.True(res.IsSuccessful);
        Assert.Equal(2, res.Containers.Count);
        Assert.All(res.Containers, c =>
        {
            Assert.False(c.IsOversized);
            Assert.True(c.TotalWeight <= 3m, $"Overweight container: {c.TotalWeight} > 3");
        });
        GeometryTestAssertions.AssertMultiContainerValid(items, res, 3m);
    }

    [Fact]
    public void Round2_High03_DecimalFallback_ZeroOverlapAndInBoundsAt28Digits()
    {
        // Repro A: strict AABB overlap from right-aligned subtraction rounding
        var boxA = new PackingContainerSpec(1, 14m, 2m, 1m);
        const decimal x = 10.000000000000000000000000001m;
        var itemsA = new PackingItemSpec[]
        {
            new(1, x, 1m, 1m, 1, ItemOrientations.Fixed),
            new(2, 14m - x, 2m, 1m, 1, ItemOrientations.Fixed),
            new(3, 0.9999999999999999999999999995m, 1m, 1m, 1, ItemOrientations.Fixed)
        };

        var resA = FastEbAfitPacker.Pack(in boxA, itemsA);
        GeometryTestAssertions.AssertGeometricallyValid(in boxA, itemsA, resA.PackedItems);
        GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in boxA, resA.PackedItems);
        Assert.Equal(resA.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in boxA, itemsA).PackedCount);

        // Repro B: container bounds overflow from rounded lenx subtraction
        var boxB = new PackingContainerSpec(2, 10.000000000000000000000000001m, 1m, 2m);
        var itemsB = new PackingItemSpec[]
        {
            new(1, 0.9999999999999999999999999995m, 1m, 2m, 1, ItemOrientations.Fixed),
            new(2, 9.000000000000000000000000002m, 1m, 1m, 1, ItemOrientations.Fixed)
        };

        var resB = FastEbAfitPacker.Pack(in boxB, itemsB);
        GeometryTestAssertions.AssertGeometricallyValid(in boxB, itemsB, resB.PackedItems);
        GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in boxB, resB.PackedItems);
        Assert.Equal(resB.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in boxB, itemsB).PackedCount);
    }

    [Fact]
    public void Round2_High04_NonAdjacentEqualVolumeGrouping_PreservesInterleaving()
    {
        var templates = new ContainerTemplate[]
        {
            new(1, "T1", 2m, 1m, 1m, MaxWeight: 3m)
        };
        var items = new WeightedItemSpec[]
        {
            new(1, 1m, 1m, 1m, Weight: 1m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed),
            new(2, 1m, 1m, 1m, Weight: 2m, Quantity: 2, AllowedOrientations: ItemOrientations.Fixed),
            new(3, 1m, 1m, 1m, Weight: 1m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            MaxContainers = 2,
            EnableBulkOptimization = false
        });

        Assert.True(res.IsSuccessful, $"Expected 2-container success, error: {res.ErrorMessage}");
        Assert.Equal(2, res.Containers.Count);
        Assert.Empty(res.UnpackedItems);
        GeometryTestAssertions.AssertMultiContainerValid(items, res);
    }

    [Fact]
    public void Round2_High05_CompletePackInt64MinVolumeFloor_DoesNotRejectCompletePack()
    {
        const decimal d = 1.000001m;
        const decimal w = 500000.000003m;
        var items = new WeightedItemSpec[]
        {
            new(1, d, w, w, Weight: 0m, Quantity: 2, AllowedOrientations: ItemOrientations.Fixed),
            new(2, d, w, w, Weight: 0m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly)
        };
        var templates = new ContainerTemplate[]
        {
            new(1, "T", 4.000004m, w, w)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            MaxContainers = 1,
            InitialCandidateLimit = 2,
            MaxAdaptiveCandidateLimit = 2,
            EnableBulkOptimization = false
        });

        Assert.True(res.IsSuccessful, $"Expected complete single-container pack, error: {res.ErrorMessage}");
        var box = Assert.Single(res.Containers);
        Assert.Equal(3, box.Placements.Count);
        GeometryTestAssertions.AssertMultiContainerValid(items, res);
    }

    [Fact]
    public void Round2_High06_BulkContainers_HaveIndependentPlacementArrays()
    {
        var templates = new ContainerTemplate[]
        {
            new(1, "T1", 25m, 1m, 1m, MaxWeight: 25m)
        };
        var items = new WeightedItemSpec[]
        {
            new(1, 1m, 1m, 1m, Weight: 1m, Quantity: 50, AllowedOrientations: ItemOrientations.Fixed)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            MaxContainers = 2,
            EnableBulkOptimization = true
        });

        Assert.True(res.IsSuccessful);
        Assert.Equal(2, res.Containers.Count);
        Assert.False(ReferenceEquals(res.Containers[0].Placements, res.Containers[1].Placements));

        // Mutating one container's underlying array must not affect any sibling container
        if (res.Containers[0].Placements is PackedItemPlacement[] arr0)
        {
            var origSibling0 = res.Containers[1].Placements[0];
            arr0[0] = arr0[0] with { Id = -999 };
            Assert.Equal(origSibling0, res.Containers[1].Placements[0]);
        }
    }

    [Fact]
    public void Round2_Medium08_RepresentableVolumeOverflowAndUnderflow_DoNotFail()
    {
        // 8a: Template 3e28 x 1 x 1 must not throw on ti.Volume * 3m
        var hugeTpl = new ContainerTemplate[] { new(1, "Huge", 30_000_000_000_000_000_000_000_000_000m, 1m, 1m, MaxWeight: 1m) };
        var twoCubes = new WeightedItemSpec[] { new(1, 1m, 1m, 1m, Weight: 1m, Quantity: 2) };
        var resHuge = MultiContainerPacker.Pack(twoCubes, hugeTpl, new MultiContainerOptions { EnableBulkOptimization = false });
        Assert.True(resHuge.IsSuccessful);
        Assert.Equal(2, resHuge.Containers.Count);

        // 8b: Container 1e20 x 1e-20 x 1e10 has representable volume 1e10 (must not overflow in Decimal fallback)
        var repBox = new PackingContainerSpec(1, 100_000_000_000_000_000_000m, 0.00000000000000000001m, 10_000_000_000m);
        var repItems = new PackingItemSpec[] { new(1, 1m, 0.00000000000000000001m, 1m, 2, ItemOrientations.Fixed) };
        var repRes = FastEbAfitPacker.Pack(in repBox, repItems);
        Assert.True(repRes.Summary.IsCompletePack);
        Assert.Equal(2, repRes.PackedItems.Count);
        GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in repBox, repRes.PackedItems);

        // 8c: Decimal candidate-layer scoring with 5e28 item dim must not overflow
        var unitBox = new PackingContainerSpec(2, 1m, 1m, 1m);
        var giantItems = new PackingItemSpec[]
        {
            new(1, 1m, 1m, 1m, 1, ItemOrientations.Fixed),
            new(2, 0.01m, 0.01m, 50_000_000_000_000_000_000_000_000_000m, 2, ItemOrientations.Fixed)
        };
        var giantRes = FastEbAfitPacker.Pack(in unitBox, giantItems);
        Assert.Equal(1, giantRes.Summary.PackedCount);

        // 8d: Underflow avoidance for 1e-20 x 1e-10 x 1e10 (true volume = 1e-20, must not underflow to 0)
        var tinyBox = new PackingContainerSpec(3, 0.00000000000000000001m, 0.0000000001m, 10_000_000_000m);
        var tinyItems = new PackingItemSpec[] { new(1, 0.00000000000000000001m, 0.0000000001m, 10_000_000_000m, 1, ItemOrientations.Fixed) };
        var tinyRes = FastEbAfitPacker.Pack(in tinyBox, tinyItems);
        Assert.True(tinyRes.Summary.IsCompletePack);
        Assert.Equal(1, tinyRes.Summary.PackedCount);
        Assert.Equal(0.00000000000000000001m, tinyRes.Summary.ContainerVolume);
    }

    [Fact]
    public void Round3_FableM1_Downsizing_EnforcesExact28DigitPerTemplateWeightCap()
    {
        const decimal wHeavy = 5.0000000000000000000000000001m;
        var templates = new ContainerTemplate[]
        {
            new(1, "Small", 20m, 10m, 10m, MaxWeight: 10m),
            new(2, "Big",   30m, 10m, 10m, MaxWeight: 12m)
        };
        var items = new WeightedItemSpec[]
        {
            new(1, 10m, 10m, 10m, Weight: wHeavy, Quantity: 2, AllowedOrientations: ItemOrientations.Fixed),
            new(2, 10m, 10m, 10m, Weight: 3m,     Quantity: 1, AllowedOrientations: ItemOrientations.Fixed)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            EnableBulkOptimization = false,
            DownsizeWeightTrimmedContainers = true
        });

        Assert.True(res.IsSuccessful);
        foreach (var c in res.Containers)
        {
            Assert.False(c.IsOversized);
            decimal cap = c.Template!.MaxWeight!.Value;
            BigInteger exactSum = BigInteger.Zero;
            foreach (var p in c.Placements)
            {
                decimal w = p.Id == 1 ? wHeavy : 3m;
                exactSum += ToExact28(w);
            }
            Assert.True(exactSum <= ToExact28(cap),
                $"Container {c.Template.Name} exceeded exact cap {cap}: exactSum={exactSum} > {ToExact28(cap)}");
        }

        // Also exercise the downsizing path directly: Big (UpperCount=3) is probed before Small (UpperCount=2),
        // packs 3 items (exceeding cap 12), trims to 2x wHeavy (> 10), and attempts downsizing into Small (cap 10).
        var downsizeTemplates = new ContainerTemplate[]
        {
            new(1, "Small", 20m, 10m, 10m, MaxWeight: 10m),
            new(2, "Big",   30m, 10m, 10m, MaxWeight: 12m)
        };
        var downsizeItems = new WeightedItemSpec[]
        {
            new(1, 10m, 10m, 10m, Weight: wHeavy, Quantity: 2, AllowedOrientations: ItemOrientations.Fixed),
            new(2, 10m, 10m, 10m, Weight: 2m,     Quantity: 2, AllowedOrientations: ItemOrientations.Fixed)
        };
        var res2 = MultiContainerPacker.Pack(downsizeItems, downsizeTemplates, new MultiContainerOptions
        {
            EnableBulkOptimization = false,
            DownsizeWeightTrimmedContainers = true
        });
        Assert.True(res2.IsSuccessful);
        foreach (var c in res2.Containers)
        {
            Assert.False(c.IsOversized);
            decimal cap = c.Template!.MaxWeight!.Value;
            BigInteger exactSum = BigInteger.Zero;
            foreach (var p in c.Placements)
            {
                decimal w = p.Id == 1 ? wHeavy : 2m;
                exactSum += ToExact28(w);
            }
            Assert.True(exactSum <= ToExact28(cap),
                $"Downsized container {c.Template.Name} exceeded exact cap {cap}: exactSum={exactSum} > {ToExact28(cap)}");
        }
    }

    [Fact]
    public void Round3_FableM2_Int64Engine_MatchesInt32EqualVolumeCountTieBreak()
    {
        // Same geometry as Finding03, scaled by 1_000_000 along X/Z to force the Int64 scaled engine
        const decimal s = 1_000_000m;
        var c32 = new PackingContainerSpec(1, 3m, 4m, 3m);
        var items32 = new PackingItemSpec[]
        {
            new(1, 3m, 2m, 2m, 1), // vol 12
            new(2, 2m, 2m, 2m, 1), // vol 8
            new(3, 1m, 2m, 2m, 1), // vol 4
            new(4, 1m, 3m, 3m, 1), // vol 9
            new(5, 1m, 1m, 1m, 3)  // vol 1 each
        };

        var c64 = new PackingContainerSpec(2, 3m * s, 4m, 3m);
        var items64 = items32.Select(i => i with { Dim1 = i.Dim1 * s, AllowedOrientations = ItemOrientations.Fixed }).ToArray();
        var items32Fixed = items32.Select(i => i with { AllowedOrientations = ItemOrientations.Fixed }).ToArray();

        // Also test a pure variant-tie equal-volume case in Int64 (container 4e6 x 3e6 x 2e6)
        var box32 = new PackingContainerSpec(3, 4m, 3m, 2m);
        var spec32 = new PackingItemSpec[]
        {
            new(1, 2m, 3m, 2m, 1, ItemOrientations.All), // vol 12
            new(2, 2m, 2m, 1m, 3, ItemOrientations.All), // vol 4 each
            new(3, 2m, 1m, 2m, 2, ItemOrientations.All), // vol 4 each
            new(4, 1m, 1m, 1m, 4, ItemOrientations.All)  // vol 1 each
        };
        var box64 = new PackingContainerSpec(4, 4m * s, 3m * s, 2m * s);
        var spec64 = spec32.Select(i => i with { Dim1 = i.Dim1 * s, Dim2 = i.Dim2 * s, Dim3 = i.Dim3 * s }).ToArray();

        var r32a = FastEbAfitPacker.Pack(in c32, items32Fixed);
        var r64a = FastEbAfitPacker.Pack(in c64, items64);
        Assert.Equal(r32a.Summary.PackedCount, r64a.Summary.PackedCount);

        var r32b = FastEbAfitPacker.Pack(in box32, spec32);
        var r64b = FastEbAfitPacker.Pack(in box64, spec64);
        Assert.Equal(9, r32b.Summary.PackedCount);
        Assert.Equal(r32b.Summary.PackedCount, r64b.Summary.PackedCount);

        // Explicit counterexample where variant 1 packs 1 large item (vol 6) and variant 2 packs 2 smaller items (vol 6)
        var tieBox32 = new PackingContainerSpec(5, 3m, 2m, 1m);
        var tieItems32 = new PackingItemSpec[]
        {
            new(1, 3m, 2m, 1m, 1, ItemOrientations.Fixed),                 // vol 6 (1 item)
            new(2, 1m, 3m, 1m, 2, ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim2X_Dim1Z_Dim3Y) // vol 3 each (2 items = vol 6!)
        };
        var tieBox64 = new PackingContainerSpec(6, 3m * s, 2m * s, 1m * s);
        var tieItems64 = tieItems32.Select(i => i with { Dim1 = i.Dim1 * s, Dim2 = i.Dim2 * s, Dim3 = i.Dim3 * s }).ToArray();

        var t32 = FastEbAfitPacker.Pack(in tieBox32, tieItems32);
        var t64 = FastEbAfitPacker.Pack(in tieBox64, tieItems64);
        Assert.Equal(t32.Summary.PackedCount, t64.Summary.PackedCount);
        Assert.Equal(2, t64.Summary.PackedCount);
        Assert.Equal(t64.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in tieBox64, tieItems64).PackedCount);
    }

    [Fact]
    public void Round3_FableM4_ConcurrentMultiThreadedPacking_MatchesSequentialDeterministically()
    {
        var box32 = new PackingContainerSpec(1, 60m, 40m, 40m);
        var mixedItems = new PackingItemSpec[]
        {
            new(1, 22m, 14m, 9m, 12, ItemOrientations.All),
            new(2, 18m, 12m, 8m, 14, ItemOrientations.UprightOnly),
            new(3, 15m, 10m, 6m, 16, ItemOrientations.Fixed),
            new(4, 28m, 19m, 11m, 6, ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim3X_Dim2Z_Dim1Y)
        };
        var over64Box = new PackingContainerSpec(2, 90m, 70m, 60m);
        var over64Items = Enumerable.Range(0, 72)
            .Select(i => new PackingItemSpec(i + 1, 8m + i * 0.13m, 7m + (i % 9) * 0.25m, 6m + (i % 7) * 0.31m, 1,
                (i % 3) switch { 0 => ItemOrientations.All, 1 => ItemOrientations.UprightOnly, _ => ItemOrientations.Fixed }))
            .ToArray();

        var templates = new ContainerTemplate[]
        {
            new(1, "S", 30m, 20m, 15m, MaxWeight: 12m),
            new(2, "M", 50m, 35m, 25m, MaxWeight: 25m),
            new(3, "L", 60m, 40m, 40m, MaxWeight: 35m)
        };
        var multiItems = new WeightedItemSpec[]
        {
            new(1, 15m, 10m, 8m, 0.5m, 120, ItemOrientations.UprightOnly),
            new(2, 24m, 18m, 12m, 2.5m, 10, ItemOrientations.All),
            new(3, 24m, 16m, 7m, 1.2m, 8, ItemOrientations.Fixed)
        };
        var multiOpts = new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = true };

        // Sequential baseline
        var seqMixed = FastEbAfitPacker.Pack(in box32, mixedItems);
        var seqOver64 = FastEbAfitPacker.Pack(in over64Box, over64Items);
        var seqMulti = MultiContainerPacker.Pack(multiItems, templates, multiOpts);

        Parallel.For(0, 32, new ParallelOptions { MaxDegreeOfParallelism = 8 }, worker =>
        {
            var buf = new PackedItemPlacement[128];
            var smallBuf = new PackedItemPlacement[1];

            // Exercise exception recovery under concurrency
            Assert.Throws<ArgumentException>(() =>
                FastEbAfitPacker.Pack(in box32, mixedItems, smallBuf, out _));

            var s1 = FastEbAfitPacker.Pack(in box32, mixedItems, buf, out int w1);
            Assert.Equal(seqMixed.Summary, s1);
            Assert.Equal(seqMixed.PackedItems.Count, w1);
            Assert.True(buf.AsSpan(0, w1).SequenceEqual(seqMixed.PackedItems.ToArray()));

            var s2 = FastEbAfitPacker.Pack(in over64Box, over64Items, buf, out int w2);
            Assert.Equal(seqOver64.Summary, s2);
            Assert.Equal(seqOver64.PackedItems.Count, w2);
            Assert.True(buf.AsSpan(0, w2).SequenceEqual(seqOver64.PackedItems.ToArray()));

            var m = MultiContainerPacker.Pack(multiItems, templates, multiOpts);
            Assert.Equal(seqMulti.IsSuccessful, m.IsSuccessful);
            Assert.Equal(seqMulti.Containers.Count, m.Containers.Count);
            for (int c = 0; c < m.Containers.Count; c++)
            {
                Assert.Equal(seqMulti.Containers[c].Template?.Id, m.Containers[c].Template?.Id);
                Assert.Equal(seqMulti.Containers[c].TotalWeight, m.Containers[c].TotalWeight);
                Assert.True(seqMulti.Containers[c].Placements.SequenceEqual(m.Containers[c].Placements));
                for (int c2 = c + 1; c2 < m.Containers.Count; c2++)
                {
                    Assert.False(ReferenceEquals(m.Containers[c].Placements, m.Containers[c2].Placements));
                }
            }
        });
    }

    [Fact]
    public void Round3_AstraA1_DecimalLayerInLayer_ZeroOverlapAt1e28()
    {
        const decimal h = 1.0000000000000000000000000001m;
        var container = new PackingContainerSpec(1, 1m, 3m, 11m);
        var items = new PackingItemSpec[]
        {
            new(0, 1m, 3m, 3.5m, 2, ItemOrientations.Fixed),
            new(1, 1m, 2m, h,    2, ItemOrientations.Fixed),
            new(2, 1m, 1m, 4m,   1, ItemOrientations.Fixed)
        };

        var res = FastEbAfitPacker.Pack(in container, items);
        GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in container, res.PackedItems);

        // Exact rational 1e-28 overlap check (catches decimal rounding where CoordY + PackDimY rounds down)
        for (int i = 0; i < res.PackedItems.Count; i++)
        {
            var a = res.PackedItems[i];
            Assert.True(ToExact28(a.CoordX) + ToExact28(a.PackDimX) <= ToExact28(container.Length));
            Assert.True(ToExact28(a.CoordY) + ToExact28(a.PackDimY) <= ToExact28(container.Height));
            Assert.True(ToExact28(a.CoordZ) + ToExact28(a.PackDimZ) <= ToExact28(container.Width));

            for (int j = i + 1; j < res.PackedItems.Count; j++)
            {
                var b = res.PackedItems[j];
                bool ox = ToExact28(a.CoordX) < ToExact28(b.CoordX) + ToExact28(b.PackDimX) && ToExact28(b.CoordX) < ToExact28(a.CoordX) + ToExact28(a.PackDimX);
                bool oy = ToExact28(a.CoordY) < ToExact28(b.CoordY) + ToExact28(b.PackDimY) && ToExact28(b.CoordY) < ToExact28(a.CoordY) + ToExact28(a.PackDimY);
                bool oz = ToExact28(a.CoordZ) < ToExact28(b.CoordZ) + ToExact28(b.PackDimZ) && ToExact28(b.CoordZ) < ToExact28(a.CoordZ) + ToExact28(a.PackDimZ);
                Assert.False(ox && oy && oz, $"Exact 1e-28 overlap between item {a.Id} (@{a.CoordX},{a.CoordY},{a.CoordZ}) and item {b.Id} (@{b.CoordX},{b.CoordY},{b.CoordZ})");
            }
        }
    }

    [Fact]
    public void Round3_AstraA2_DecimalEarlyStop_ThrowsArgumentExceptionOnUndersizedSpan()
    {
        var container = new PackingContainerSpec(1, 10m, 1m, 1m);
        var items = new PackingItemSpec[]
        {
            new(1, 9m, 1m, 1m, 1, ItemOrientations.Fixed),
            new(2, 0.0000000000000000000000000001m, 1m, 1m, 1, ItemOrientations.Fixed)
        };

        var co = FastEbAfitPacker.PackCountOnly(in container, items);
        var full = FastEbAfitPacker.Pack(in container, items);
        Assert.Equal(2, full.Summary.PackedCount);
        Assert.Equal(full.Summary.PackedCount, co.PackedCount);

        var oneSlot = new PackedItemPlacement[1];
        Assert.Throws<ArgumentException>(() =>
            FastEbAfitPacker.Pack(in container, items, oneSlot, out _));
    }

    [Fact]
    public void Round3_AstraA3_Exact28DigitSingleGroupCap_PacksAllTenUnits()
    {
        const decimal unitW = 1.0000000000000000000000000006m;
        const decimal cap = 10.000000000000000000000000006m; // Exact 10 * unitW
        var templates = new ContainerTemplate[] { new(1, "T1", 10m, 1m, 1m, MaxWeight: cap) };
        var items = new WeightedItemSpec[] { new(1, 1m, 1m, 1m, Weight: unitW, Quantity: 10, AllowedOrientations: ItemOrientations.Fixed) };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            MaxContainers = 2,
            EnableBulkOptimization = false
        });

        Assert.True(res.IsSuccessful, $"Expected success, error: {res.ErrorMessage}");
        Assert.Empty(res.UnpackedItems);
        Assert.Equal(10, res.Containers.Sum(c => c.Placements.Count));
        Assert.All(res.Containers, c => Assert.True(c.TotalWeight <= cap));
    }

    [Fact]
    public void Round3_AstraA4_ExtremeWeights4e28AndBulk1e27_DoNotThrowOverflowException()
    {
        const decimal w4 = 40_000_000_000_000_000_000_000_000_000m;
        const decimal w5 = 50_000_000_000_000_000_000_000_000_000m;
        const decimal w6 = 60_000_000_000_000_000_000_000_000_000m;
        const decimal w1e27 = 1_000_000_000_000_000_000_000_000_000m;

        // Tail reuse with 4e28 weight (must not overflow 2 * 4e28)
        var r1 = MultiContainerPacker.Pack(
            [
                new WeightedItemSpec(1, 1m, 1m, 1m, 1m, 2, ItemOrientations.Fixed),
                new WeightedItemSpec(2, 1m, 1m, 1m, w4, 2, ItemOrientations.Fixed)
            ],
            [new ContainerTemplate(1, "T1", 2m, 1m, 1m, MaxWeight: w4)],
            new MultiContainerOptions { EnableBulkOptimization = false });
        Assert.True(r1.IsSuccessful);
        Assert.All(r1.Containers, c => Assert.True(c.TotalWeight <= w4));

        // Trim addition 4e28 + 5e28 against 6e28 cap (must not overflow)
        var r2 = MultiContainerPacker.Pack(
            [
                new WeightedItemSpec(1, 1m, 1m, 1m, w4, 1, ItemOrientations.Fixed),
                new WeightedItemSpec(2, 1m, 1m, 1m, w5, 1, ItemOrientations.Fixed)
            ],
            [new ContainerTemplate(1, "T1", 2m, 1m, 1m, MaxWeight: w6)],
            new MultiContainerOptions { EnableBulkOptimization = false });
        Assert.True(r2.IsSuccessful);
        Assert.Equal(2, r2.Containers.Count);
        Assert.All(r2.Containers, c => Assert.True(c.TotalWeight <= w6));

        // Bulk with 1e27 * 500 (no cap -> saturated weight, must not throw OverflowException)
        var r3 = MultiContainerPacker.Pack(
            [new WeightedItemSpec(1, 1m, 1m, 1m, w1e27, 500, ItemOrientations.Fixed)],
            [new ContainerTemplate(1, "T1", 100m, 1m, 1m)],
            new MultiContainerOptions { EnableBulkOptimization = true });
        Assert.True(r3.IsSuccessful);
        Assert.Equal(5, r3.Containers.Count);
    }

    [Fact]
    public void Round4_FableM1_IdenticalTailReuse_NeverClonesMixed28DigitWinnerOverCap()
    {
        const decimal wLight = 4.9999999999999999999999999999m;
        const decimal wHeavy = 5.0000000000000000000000000001m;
        const decimal cap = 10m;
        var templates = new ContainerTemplate[]
        {
            new(1, "T1", 30m, 10m, 10m, MaxWeight: cap)
        };
        var items = new WeightedItemSpec[]
        {
            new(1, 5m, 5m, 5m, Weight: wLight, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed),
            new(2, 5m, 5m, 5m, Weight: wHeavy, Quantity: 4, AllowedOrientations: ItemOrientations.Fixed)
        };

        foreach (bool bulk in new[] { false, true })
        {
            var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
            {
                MaxWeightPerContainer = cap,
                EnableBulkOptimization = bulk
            });

            Assert.True(res.IsSuccessful);
            Assert.Equal(5, res.Containers.Sum(c => c.Placements.Count));
            foreach (var c in res.Containers)
            {
                Assert.False(c.IsOversized);
                BigInteger exactSum = BigInteger.Zero;
                foreach (var p in c.Placements)
                {
                    exactSum += ToExact28(p.Id == 1 ? wLight : wHeavy);
                }
                Assert.True(exactSum <= ToExact28(cap),
                    $"Identical-tail reuse emitted overweight container (bulk={bulk}): exactSum={exactSum} > {ToExact28(cap)}");
            }
        }
    }

    [Fact]
    public void Round4_FableL3_DecimalAddRoundUp_ExactAtExtremeMagnitudes()
    {
        const decimal huge = 70_000_000_000_000_000_000_000_000_000m; // 7e28
        var container = new PackingContainerSpec(1, 1m, 1m, huge);
        var items = new PackingItemSpec[]
        {
            new(1, 1m, 1m, 0.3m, 1, ItemOrientations.Fixed),
            new(2, 1m, 1m, huge, 1, ItemOrientations.Fixed)
        };

        var res = FastEbAfitPacker.Pack(in container, items);
        Assert.Equal(1, res.Summary.PackedCount);
        Assert.Equal(res.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in container, items).PackedCount);
        foreach (var p in res.PackedItems)
        {
            Assert.True(ToExact28(p.CoordY) + ToExact28(p.PackDimY) <= ToExact28(huge),
                $"Extreme magnitude item exceeded container height: {p.CoordY} + {p.PackDimY} > {huge}");
        }
    }

    [Fact]
    public void Round4_FableL4_HighMagnitudeWeightCap_7e28PlusFractional_NeverOverweight()
    {
        const decimal huge = 70_000_000_000_000_000_000_000_000_000m; // 7e28
        var templates = new ContainerTemplate[]
        {
            new(1, "T1", 10m, 10m, 10m, MaxWeight: huge)
        };
        var items = new WeightedItemSpec[]
        {
            new(1, 1m, 1m, 1m, Weight: huge, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed),
            new(2, 1m, 1m, 1m, Weight: 0.3m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            EnableBulkOptimization = false
        });

        Assert.True(res.IsSuccessful);
        Assert.Equal(2, res.Containers.Count);
        foreach (var c in res.Containers)
        {
            Assert.False(c.IsOversized);
            BigInteger exactSum = BigInteger.Zero;
            foreach (var p in c.Placements)
            {
                exactSum += ToExact28(p.Id == 1 ? huge : 0.3m);
            }
            Assert.True(exactSum <= ToExact28(huge),
                $"High-magnitude container exceeded exact cap: {exactSum} > {ToExact28(huge)}");
        }
    }

    [Fact]
    public void Round4_FableL5_ExtremeMagnitudeVolumes_DoNotThrowOverflowException()
    {
        const decimal v3e28 = 30_000_000_000_000_000_000_000_000_000m;
        const decimal v4e28 = 40_000_000_000_000_000_000_000_000_000m;
        const decimal v7e28 = 70_000_000_000_000_000_000_000_000_000m;
        const decimal v1e22 = 10_000_000_000_000_000_000_000m;
        const decimal v1e9 = 1_000_000_000m;

        var res1 = MultiContainerPacker.Pack(
            [new WeightedItemSpec(1, v3e28, 1m, 1m, Weight: 0m, Quantity: 4, AllowedOrientations: ItemOrientations.Fixed)],
            [new ContainerTemplate(1, "T1", v7e28, 1m, 1m)],
            new MultiContainerOptions { EnableBulkOptimization = false });
        Assert.True(res1.IsSuccessful);
        Assert.Equal(2, res1.Containers.Count);

        var res2 = MultiContainerPacker.Pack(
            [
                new WeightedItemSpec(1, v1e9,  1m, 1m, Weight: 0m, Quantity: 3, AllowedOrientations: ItemOrientations.Fixed),
                new WeightedItemSpec(2, v3e28, 1m, 1m, Weight: 0m, Quantity: 3, AllowedOrientations: ItemOrientations.Fixed)
            ],
            [
                new ContainerTemplate(1, "T1", v1e22, 1m, 1m, MaxWeight: 1m),
                new ContainerTemplate(2, "T2", v7e28, 1m, 1m, MaxWeight: v4e28)
            ],
            new MultiContainerOptions { EnableBulkOptimization = false });
        Assert.True(res2.IsSuccessful);
        Assert.Equal(6, res2.Containers.Sum(c => c.Placements.Count));
    }

    [Fact]
    public void Round4_FableL7_OrientationLut_ExhaustivelyMatchesAll384Permutations()
    {
        var orientationMathType = typeof(FastEbAfitPacker).Assembly.GetType("FastEbAfit.OrientationMath", throwOnError: true)!;
        var getMaskMethod = orientationMathType.GetMethod(
            "GetSolverOrigIdxMaskForVariant",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!;

        // 6 distinct solver-frame origIdx orientations (dx, dy, dz) for asymmetric dims (d1=11, d2=13, d3=17)
        const decimal d1 = 11m, d2 = 13m, d3 = 17m;
        (decimal sx, decimal sy, decimal sz)[] solverOrients =
        [
            (d1, d2, d3), // origIdx 0
            (d1, d3, d2), // origIdx 1
            (d2, d1, d3), // origIdx 2
            (d2, d3, d1), // origIdx 3
            (d3, d1, d2), // origIdx 4
            (d3, d2, d1)  // origIdx 5
        ];

        // Forward variant coordinate mapping (matches MapVariantCoordinates: solver (sx, sy, sz) -> real-world (outX, outY, outZ))
        static (decimal outX, decimal outY, decimal outZ) MapToWorld(int variant, decimal sx, decimal sy, decimal sz) => variant switch
        {
            1 => (sx, sy, sz),
            2 => (sz, sy, sx),
            3 => (sy, sz, sx),
            4 => (sy, sx, sz),
            5 => (sx, sz, sy),
            _ => (sz, sx, sy)
        };

        static ItemOrientations WorldDimsToFlag(decimal outX, decimal outY, decimal outZ)
        {
            if (outX == d1 && outZ == d2 && outY == d3) return ItemOrientations.Dim1X_Dim2Z_Dim3Y;
            if (outX == d2 && outZ == d1 && outY == d3) return ItemOrientations.Dim2X_Dim1Z_Dim3Y;
            if (outX == d1 && outZ == d3 && outY == d2) return ItemOrientations.Dim1X_Dim3Z_Dim2Y;
            if (outX == d3 && outZ == d1 && outY == d2) return ItemOrientations.Dim3X_Dim1Z_Dim2Y;
            if (outX == d2 && outZ == d3 && outY == d1) return ItemOrientations.Dim2X_Dim3Z_Dim1Y;
            if (outX == d3 && outZ == d2 && outY == d1) return ItemOrientations.Dim3X_Dim2Z_Dim1Y;
            throw new InvalidOperationException($"Unexpected dimensions ({outX},{outY},{outZ})");
        }

        int checkedEntries = 0;
        for (int variant = 1; variant <= 6; variant++)
        {
            for (int m = 0; m < 64; m++)
            {
                var allowed = (ItemOrientations)m;
                byte expectedMask = 0;
                for (int origIdx = 0; origIdx < 6; origIdx++)
                {
                    var (sx, sy, sz) = solverOrients[origIdx];
                    var (outX, outY, outZ) = MapToWorld(variant, sx, sy, sz);
                    if ((allowed & WorldDimsToFlag(outX, outY, outZ)) != 0)
                    {
                        expectedMask |= (byte)(1 << origIdx);
                    }
                }

                byte actualMask = (byte)getMaskMethod.Invoke(null, [variant, allowed])!;
                Assert.Equal(expectedMask, actualMask);
                checkedEntries++;
            }
        }

        Assert.Equal(384, checkedEntries);
    }

    [Theory]
    [InlineData(1)]           // Exercises Int32 scaled engine
    [InlineData(1_000_000)]   // Exercises Int64 scaled engine (> Int32 dimension bound)
    public void RealWorldAnonymizedOrder_15x10x10_ZeroOverlapAndParity(long scaleFactor)
    {
        // Anonymized real-world e-commerce order shape where upstream CromulentBisgetti.EB_AFIT
        // emits two pairwise 3D overlaps (at Z=[5,6]) on 15x10x10 while FastEbAfit packs cleanly.
        decimal d = scaleFactor;
        var container = new PackingContainerSpec(3, 15m * d, 10m * d, 10m * d);
        var items = new PackingItemSpec[]
        {
            new(1, 18m * d, 7m * d, 6m * d, 2),
            new(2, 2.5m * d, 6m * d, 1m * d, 6),
            new(3, 3m * d, 4m * d, 1m * d, 6),
            new(4, 3m * d, 6m * d, 2m * d, 4),
            new(5, 1m * d, 5m * d, 11m * d, 2)
        };

        var res = FastEbAfitPacker.Pack(in container, items);
        var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);

        Assert.Equal(18, res.Summary.PackedCount);
        Assert.Equal(416m * d * d * d, res.Summary.PackedVolume);
        Assert.Equal(res.Summary.PackedCount, countOnly.PackedCount);
        Assert.Equal(res.Summary.PackedVolume, countOnly.PackedVolume);

        GeometryTestAssertions.AssertGeometricallyValid(in container, items, res.PackedItems);
        GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in container, res.PackedItems);

        if (scaleFactor == 1)
        {
            var cbContainer = new global::CromulentBisgetti.ContainerPacking.Entities.Container(3, 15m, 10m, 10m);
            var cbItems = items.Select(i => new global::CromulentBisgetti.ContainerPacking.Entities.Item(i.Id, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList();
            var adapterRes = FastEbAfit.CromulentBisgetti.FastEbAfitAdapter.Run(cbContainer, cbItems);
            Assert.Equal(18, adapterRes.PackedItems.Count);
            GeometryTestAssertions.AssertCromulentResultValid(cbContainer, cbItems, adapterRes);
        }
    }

    [Fact]
    public void RealWorldAnonymizedOrder_15x10x10_DecimalFallback_ZeroOverlap()
    {
        decimal d = 1.0000001m; // > 6 decimal places -> exercises Decimal fallback engine
        var container = new PackingContainerSpec(3, 15m * d, 10m * d, 10m * d);
        var items = new PackingItemSpec[]
        {
            new(1, 18m * d, 7m * d, 6m * d, 2),
            new(2, 2.5m * d, 6m * d, 1m * d, 6),
            new(3, 3m * d, 4m * d, 1m * d, 6),
            new(4, 3m * d, 6m * d, 2m * d, 4),
            new(5, 1m * d, 5m * d, 11m * d, 2)
        };

        var res = FastEbAfitPacker.Pack(in container, items);
        Assert.Equal(18, res.Summary.PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, res.PackedItems);
        GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in container, res.PackedItems);
    }

    private static BigInteger ToExact28(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        BigInteger mant = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        int scale = (bits[3] >> 16) & 0x7F;
        BigInteger scaled = scale == 28 ? mant : mant * BigInteger.Pow(10, 28 - scale);
        return bits[3] < 0 ? -scaled : scaled;
    }
}
