#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Xunit;

namespace FastEbAfit.Tests;

public class ContainerOrientationTests
{
    #region Geometry & Constraint Validation Helpers

    private static void AssertValidPacking(
        in PackingContainerSpec container,
        ItemOrientations chosenOrientation,
        IReadOnlyList<PackingItemSpec> inputSpecs,
        IReadOnlyList<PackedItemPlacement> placements)
    {
        container.GetEffectiveDimensions(chosenOrientation, out decimal effL, out decimal effW, out decimal effH);

        Assert.True(
            chosenOrientation != ItemOrientations.None
            && (chosenOrientation & (chosenOrientation - 1)) == 0
            && (chosenOrientation & ItemOrientations.All) != 0,
            $"Chosen orientation must be a single valid flag, got {chosenOrientation}.");

        Assert.True(
            (container.AllowedOrientations & chosenOrientation) != 0,
            $"Chosen orientation {chosenOrientation} must be permitted by container mask {container.AllowedOrientations}.");

        var specById = inputSpecs.ToDictionary(s => s.Id);

        for (int i = 0; i < placements.Count; i++)
        {
            var p = placements[i];
            Assert.True(p.CoordX >= 0m && p.CoordY >= 0m && p.CoordZ >= 0m, $"Negative coord at index {i}: {p}");
            Assert.True(p.CoordX + p.PackDimX <= effL, $"X overflow at {i}: {p.CoordX}+{p.PackDimX} > {effL}");
            Assert.True(p.CoordY + p.PackDimY <= effH, $"Y overflow at {i}: {p.CoordY}+{p.PackDimY} > {effH}");
            Assert.True(p.CoordZ + p.PackDimZ <= effW, $"Z overflow at {i}: {p.CoordZ}+{p.PackDimZ} > {effW}");

            var spec = specById[p.Id];
            Assert.True(
                IsItemOrientationAllowed(spec.Dim1, spec.Dim2, spec.Dim3, p.PackDimX, p.PackDimY, p.PackDimZ, spec.AllowedOrientations),
                $"Placement {p} violates item AllowedOrientations={spec.AllowedOrientations} relative to world-up Y.");

            for (int j = i + 1; j < placements.Count; j++)
            {
                var q = placements[j];
                bool overlap = p.CoordX < q.CoordX + q.PackDimX && q.CoordX < p.CoordX + p.PackDimX
                    && p.CoordY < q.CoordY + q.PackDimY && q.CoordY < p.CoordY + p.PackDimY
                    && p.CoordZ < q.CoordZ + q.PackDimZ && q.CoordZ < p.CoordZ + p.PackDimZ;
                Assert.False(overlap, $"Overlap between placements[{i}]={p} and placements[{j}]={q}");
            }
        }
    }

    private static bool IsItemOrientationAllowed(
        decimal d1, decimal d2, decimal d3,
        decimal px, decimal py, decimal pz,
        ItemOrientations allowed)
    {
        ItemOrientations m = allowed & ItemOrientations.All;
        if ((m & ItemOrientations.Dim1X_Dim2Z_Dim3Y) != 0 && px == d1 && py == d3 && pz == d2) return true;
        if ((m & ItemOrientations.Dim2X_Dim1Z_Dim3Y) != 0 && px == d2 && py == d3 && pz == d1) return true;
        if ((m & ItemOrientations.Dim1X_Dim3Z_Dim2Y) != 0 && px == d1 && py == d2 && pz == d3) return true;
        if ((m & ItemOrientations.Dim3X_Dim1Z_Dim2Y) != 0 && px == d3 && py == d2 && pz == d1) return true;
        if ((m & ItemOrientations.Dim2X_Dim3Z_Dim1Y) != 0 && px == d2 && py == d1 && pz == d3) return true;
        if ((m & ItemOrientations.Dim3X_Dim2Z_Dim1Y) != 0 && px == d3 && py == d1 && pz == d2) return true;
        return false;
    }

    private static void AssertValidMultiContainer(PackedContainer pc, IReadOnlyList<WeightedItemSpec> items)
    {
        Assert.NotNull(pc.Template);
        var template = pc.Template!;
        template.Length.CompareTo(0m);
        var spec = new PackingContainerSpec(template.Id, template.Length, template.Width, template.Height, template.AllowedOrientations);
        spec.GetEffectiveDimensions(pc.ContainerOrientation, out decimal effL, out decimal effW, out decimal effH);

        Assert.Equal(effL, pc.Length);
        Assert.Equal(effW, pc.Width);
        Assert.Equal(effH, pc.Height);

        var packingSpecs = items
            .GroupBy(i => i.Id)
            .Select(g => new PackingItemSpec(g.Key, g.First().Dim1, g.First().Dim2, g.First().Dim3, g.Sum(x => x.Quantity), g.First().AllowedOrientations))
            .ToArray();

        AssertValidPacking(in spec, pc.ContainerOrientation, packingSpecs, pc.Placements);
    }

    #endregion

    #region Core Single-Container Orientation Tests

    [Fact]
    public void FixedContainer_RejectsTallUprightItem()
    {
        var container = new PackingContainerSpec(1, 60m, 40m, 20m);
        var items = new[] { new PackingItemSpec(1, 15m, 15m, 50m, 1, ItemOrientations.UprightOnly) };

        var result = FastEbAfitPacker.Pack(in container, items);

        Assert.False(result.Summary.IsCompletePack);
        Assert.Equal(0, result.Summary.PackedCount);
        Assert.Equal(ItemOrientations.Fixed, result.Summary.ContainerOrientation);
        Assert.Equal(ItemOrientations.Fixed, result.ContainerOrientation);
        Assert.Equal(60m, result.EffectiveContainerLength);
        Assert.Equal(40m, result.EffectiveContainerWidth);
        Assert.Equal(20m, result.EffectiveContainerHeight);
    }

    [Fact]
    public void RotatableContainer_FitsTallUprightItem_AndAlignsWorldUp()
    {
        var container = new PackingContainerSpec(1, 60m, 40m, 20m, ItemOrientations.All);
        var items = new[] { new PackingItemSpec(1, 15m, 15m, 50m, 1, ItemOrientations.UprightOnly) };

        var result = FastEbAfitPacker.Pack(in container, items);

        Assert.True(result.Summary.IsCompletePack);
        Assert.Equal(1, result.Summary.PackedCount);
        Assert.NotEqual(ItemOrientations.Fixed, result.ContainerOrientation);
        Assert.Equal(result.Summary.ContainerOrientation, result.ContainerOrientation);
        Assert.True(result.EffectiveContainerHeight >= 50m);
        Assert.Equal(60m, result.EffectiveContainerHeight);

        AssertValidPacking(in container, result.ContainerOrientation, items, result.PackedItems);
        Assert.Equal(50m, result.PackedItems[0].PackDimY);
    }

    [Fact]
    public void NoneContainer_ReturnsEmptyFailureWithNoneOrientation()
    {
        var container = new PackingContainerSpec(1, 60m, 40m, 20m, ItemOrientations.None);
        var items = new[] { new PackingItemSpec(1, 10m, 10m, 10m, 2, ItemOrientations.All) };

        var result = FastEbAfitPacker.Pack(in container, items);
        var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);

        Assert.False(result.Summary.IsCompletePack);
        Assert.Equal(0, result.Summary.PackedCount);
        Assert.Equal(2, result.Summary.UnpackedCount);
        Assert.Equal(ItemOrientations.None, result.Summary.ContainerOrientation);
        Assert.Equal(result.Summary, countOnly);
    }

    [Fact]
    public void FixedItems_NeedingYawVsPitchRoll_ChooseValidContainerOrientation()
    {
        // Fixed item: 20 (X) x 50 (Z) x 10 (Y).
        // Container: 60 (L) x 30 (W) x 15 (H).
        // Needs 90-degree yaw of container (30 x 60 x 15) so Z=50 fits in effW=60.
        var container = new PackingContainerSpec(1, 60m, 30m, 15m, ItemOrientations.All);
        var items = new[] { new PackingItemSpec(1, 20m, 50m, 10m, 1, ItemOrientations.Fixed) };

        var result = FastEbAfitPacker.Pack(in container, items);

        Assert.True(result.Summary.IsCompletePack);
        Assert.Equal(ItemOrientations.Dim2X_Dim1Z_Dim3Y, result.ContainerOrientation);
        Assert.Equal(30m, result.EffectiveContainerLength);
        Assert.Equal(60m, result.EffectiveContainerWidth);
        Assert.Equal(15m, result.EffectiveContainerHeight);
        AssertValidPacking(in container, result.ContainerOrientation, items, result.PackedItems);
    }

    [Fact]
    public void AllFreeRotationItems_WithAllContainer_UsesZeroCostFixedPath()
    {
        var container = new PackingContainerSpec(1, 60m, 40m, 20m, ItemOrientations.All);
        var items = new[]
        {
            new PackingItemSpec(1, 20m, 15m, 10m, 5, ItemOrientations.All),
            new PackingItemSpec(2, 18m, 12m, 8m, 4, ItemOrientations.All)
        };

        var result = FastEbAfitPacker.Pack(in container, items);
        Assert.Equal(ItemOrientations.Fixed, result.ContainerOrientation);
        Assert.Equal(60m, result.EffectiveContainerLength);
        Assert.Equal(40m, result.EffectiveContainerWidth);
        Assert.Equal(20m, result.EffectiveContainerHeight);
        AssertValidPacking(in container, result.ContainerOrientation, items, result.PackedItems);
    }

    [Fact]
    public void CustomContainerMask_RestrictsEvaluatedOrientations()
    {
        // Only allow canonical or pitch (Dim1X_Dim3Z_Dim2Y -> 60, 20, 40).
        // Tall upright item 15 x 15 x 50 still cannot fit because max allowed height is 40.
        var mask = ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim1X_Dim3Z_Dim2Y;
        var container = new PackingContainerSpec(1, 60m, 40m, 20m, mask);
        var items = new[] { new PackingItemSpec(1, 15m, 15m, 50m, 1, ItemOrientations.UprightOnly) };

        var result = FastEbAfitPacker.Pack(in container, items);
        Assert.False(result.Summary.IsCompletePack);
        Assert.Equal(0, result.Summary.PackedCount);

        // Item of height 35 fits when pitched to (60, 20, 40).
        var shorter = new[] { new PackingItemSpec(1, 15m, 15m, 35m, 1, ItemOrientations.UprightOnly) };
        var result2 = FastEbAfitPacker.Pack(in container, shorter);
        Assert.True(result2.Summary.IsCompletePack);
        Assert.Equal(ItemOrientations.Dim1X_Dim3Z_Dim2Y, result2.ContainerOrientation);
        AssertValidPacking(in container, result2.ContainerOrientation, shorter, result2.PackedItems);
    }

    [Fact]
    public void PackAndPackCountOnly_ExactParity_IncludingContainerOrientation()
    {
        var container = new PackingContainerSpec(1, 50m, 30m, 20m, ItemOrientations.All);
        PackingItemSpec[] items =
        [
            new(1, 12m, 10m, 35m, 2, ItemOrientations.UprightOnly),
            new(2, 10m, 10m, 10m, 8, ItemOrientations.All),
            new(3, 15m, 8m, 12m, 3, ItemOrientations.Fixed)
        ];

        var dest = new PackedItemPlacement[13];
        var perSpec = new int[items.Length];

        var s4 = FastEbAfitPacker.Pack(in container, items, dest, out int w4);
        var s5 = FastEbAfitPacker.Pack(in container, items, dest, perSpec, out int w5);
        var sCount = FastEbAfitPacker.PackCountOnly(in container, items);
        var listResult = FastEbAfitPacker.Pack(in container, items);

        Assert.Equal(s4, s5);
        Assert.Equal(s4, sCount);
        Assert.Equal(s4, listResult.Summary);
        Assert.Equal(w4, w5);
        Assert.Equal(w4, listResult.PackedItems.Count);
        Assert.Equal(s4.PackedCount, perSpec.Sum());
        Assert.Equal(s4.ContainerOrientation, listResult.ContainerOrientation);

        // Verify perSpec matches actual packed items by Id.
        for (int i = 0; i < items.Length; i++)
        {
            int actualCount = listResult.PackedItems.Count(p => p.Id == items[i].Id);
            Assert.Equal(actualCount, perSpec[i]);
        }

        AssertValidPacking(in container, listResult.ContainerOrientation, items, listResult.PackedItems);
    }

    [Fact]
    public void SpanOverloads_ZeroHeapAllocation_WhenWarmed_FixedAndAll()
    {
        var fixedContainer = new PackingContainerSpec(1, 50m, 30m, 20m, ItemOrientations.Fixed);
        var allContainer = new PackingContainerSpec(1, 50m, 30m, 20m, ItemOrientations.All);
        PackingItemSpec[] items =
        [
            new(1, 12m, 10m, 28m, 2, ItemOrientations.UprightOnly),
            new(2, 10m, 8m, 6m, 6, ItemOrientations.All)
        ];

        var dest = new PackedItemPlacement[8];
        var perSpec = new int[items.Length];

        // Warm up JIT and ArrayPool buckets
        for (int i = 0; i < 16; i++)
        {
            _ = FastEbAfitPacker.Pack(in fixedContainer, items, dest, out _);
            _ = FastEbAfitPacker.Pack(in fixedContainer, items, dest, perSpec, out _);
            _ = FastEbAfitPacker.PackCountOnly(in fixedContainer, items);
            _ = FastEbAfitPacker.Pack(in allContainer, items, dest, out _);
            _ = FastEbAfitPacker.Pack(in allContainer, items, dest, perSpec, out _);
            _ = FastEbAfitPacker.PackCountOnly(in allContainer, items);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            _ = FastEbAfitPacker.Pack(in fixedContainer, items, dest, out _);
            _ = FastEbAfitPacker.Pack(in fixedContainer, items, dest, perSpec, out _);
            _ = FastEbAfitPacker.PackCountOnly(in fixedContainer, items);
        }
        long fixedAlloc = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            _ = FastEbAfitPacker.Pack(in allContainer, items, dest, out _);
            _ = FastEbAfitPacker.Pack(in allContainer, items, dest, perSpec, out _);
            _ = FastEbAfitPacker.PackCountOnly(in allContainer, items);
        }
        long allAlloc = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0L, fixedAlloc);
        Assert.Equal(0L, allAlloc);
    }

    [Fact]
    public void EnginePaths_Int64_And_DecimalFallback_SupportContainerOrientation()
    {
        // Int64 path (dimensions > MaxInt32DimBound = 2_000_000)
        var int64Cont = new PackingContainerSpec(1, 6_000_000m, 4_000_000m, 2_000_000m, ItemOrientations.All);
        var int64Items = new PackingItemSpec[]
        {
            new(1, 1_500_000m, 1_500_000m, 5_000_000m, 2, ItemOrientations.UprightOnly)
        };
        var r64 = FastEbAfitPacker.Pack(in int64Cont, int64Items);
        Assert.True(r64.Summary.IsCompletePack);
        AssertValidPacking(in int64Cont, r64.ContainerOrientation, int64Items, r64.PackedItems);

        // Decimal fallback path (high precision decimals that don't fit exact 10^6 scaling)
        var decCont = new PackingContainerSpec(1, 60.0000001m, 40.0000001m, 20.0000001m, ItemOrientations.All);
        var decItems = new PackingItemSpec[]
        {
            new(1, 15.0000001m, 15.0000001m, 50.0000001m, 2, ItemOrientations.UprightOnly)
        };
        var rDec = FastEbAfitPacker.Pack(in decCont, decItems);
        Assert.True(rDec.Summary.IsCompletePack);
        AssertValidPacking(in decCont, rDec.ContainerOrientation, decItems, rDec.PackedItems);
    }

    [Fact]
    public void Over64UniqueTypes_WithRotatableContainer_ValidPacking()
    {
        var container = new PackingContainerSpec(1, 100m, 60m, 40m, ItemOrientations.All);
        var items = new List<PackingItemSpec>();
        for (int i = 0; i < 66; i++)
        {
            decimal h = i == 0 ? 75m : 5m + (i % 7);
            var orient = i == 0 ? ItemOrientations.UprightOnly : ItemOrientations.All;
            items.Add(new PackingItemSpec(i + 1, 8m + (i % 5), 6m + (i % 4), h, 1, orient));
        }

        var result = FastEbAfitPacker.Pack(in container, items);
        Assert.True(result.Summary.PackedCount > 0);
        AssertValidPacking(in container, result.ContainerOrientation, items, result.PackedItems);
    }

    #endregion

    #region MultiContainerPacker Tests

    [Fact]
    public void MultiContainer_RotatableCartonFitsTallUpright_PalletStaysFixedOversized()
    {
        var items = new[]
        {
            new WeightedItemSpec(1, 15m, 15m, 50m, Weight: 2m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly)
        };

        // Rotatable carton: catalog dims 60 x 40 x 20
        var carton = new ContainerTemplate(1, "RotatableCarton", 60m, 40m, 20m, MaxWeight: 30m, AllowedOrientations: ItemOrientations.All);
        var cartonResult = MultiContainerPacker.Pack(items, new[] { carton });

        Assert.True(cartonResult.IsSuccessful);
        var pc = Assert.Single(cartonResult.Containers);
        Assert.False(pc.IsOversized);
        Assert.NotEqual(ItemOrientations.Fixed, pc.ContainerOrientation);
        Assert.Equal(60m, pc.Template!.Length);
        Assert.Equal(40m, pc.Template.Width);
        Assert.Equal(20m, pc.Template.Height);
        Assert.Equal(60m, pc.Height);
        AssertValidMultiContainer(pc, items);

        // Fixed pallet/tote with same catalog dims -> must mark item oversized
        var pallet = new ContainerTemplate(2, "FixedPallet", 60m, 40m, 20m, MaxWeight: 30m, AllowedOrientations: ItemOrientations.Fixed);
        var palletResult = MultiContainerPacker.Pack(items, new[] { pallet });

        Assert.True(palletResult.IsSuccessful);
        var ppc = Assert.Single(palletResult.Containers);
        Assert.True(ppc.IsOversized);
        Assert.Null(ppc.Template);
    }

    [Fact]
    public void MultiContainer_NoneTemplate_IsIgnored()
    {
        var items = new[] { new WeightedItemSpec(1, 10m, 10m, 10m, 1m, 1) };
        var templates = new[]
        {
            new ContainerTemplate(1, "Disabled", 100m, 100m, 100m, null, ItemOrientations.None)
        };

        var result = MultiContainerPacker.Pack(items, templates);
        Assert.False(result.IsSuccessful);
        Assert.Empty(result.Containers);
    }

    [Fact]
    public void MultiContainer_BulkCloning_PropagatesEffectiveDimsAndOrientation_WithoutAliasing()
    {
        var items = new[]
        {
            new WeightedItemSpec(1, 18m, 18m, 45m, Weight: 1m, Quantity: 60, AllowedOrientations: ItemOrientations.UprightOnly)
        };
        var templates = new[]
        {
            new ContainerTemplate(1, "Carton", 50m, 40m, 20m, MaxWeight: 10m, AllowedOrientations: ItemOrientations.All)
        };

        var result = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            EnableBulkOptimization = true,
            BulkMinimumQuantity = 50,
            BulkDominanceRatio = 0.8m
        });

        Assert.True(result.IsSuccessful);
        Assert.True(result.Containers.Count >= 6);
        Assert.All(result.Containers, c =>
        {
            Assert.False(c.IsOversized);
            Assert.NotEqual(ItemOrientations.Fixed, c.ContainerOrientation);
            Assert.Equal(50m, c.Height);
            AssertValidMultiContainer(c, items);
        });

        // Verify cloned containers do not alias the same Placements array instance.
        Assert.NotSame(result.Containers[0].Placements, result.Containers[1].Placements);
    }

    [Fact]
    public void MultiContainer_Downsizing_HonorsRotatableSmallerTemplate()
    {
        var items = new[]
        {
            new WeightedItemSpec(1, 15m, 15m, 45m, Weight: 6m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly),
            new WeightedItemSpec(2, 15m, 15m, 45m, Weight: 6m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly)
        };
        var templates = new[]
        {
            // Small rotatable carton fits 1 tall item upright when turned on its side (effH = 50).
            new ContainerTemplate(1, "SmallRot", 50m, 20m, 20m, MaxWeight: 10m, AllowedOrientations: ItemOrientations.All),
            // Large rotatable carton fits 2 by volume, trimmed to 1 by weight cap -> should downsize to SmallRot.
            new ContainerTemplate(2, "LargeRot", 60m, 50m, 30m, MaxWeight: 10m, AllowedOrientations: ItemOrientations.All)
        };

        var result = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            DownsizeWeightTrimmedContainers = true
        });

        Assert.True(result.IsSuccessful);
        Assert.Equal(2, result.Containers.Count);
        Assert.All(result.Containers, c =>
        {
            Assert.False(c.IsOversized);
            Assert.Equal(1, c.Template!.Id);
            Assert.Equal(50m, c.Height);
            AssertValidMultiContainer(c, items);
        });
    }

    #endregion

    #region v1.0.0 - v1.2.0 Backward Compatibility Tests

    [Fact]
    public void BackwardCompat_AllExistingCtors_Deconstructs_And_ValueEquality()
    {
        // PackingContainerSpec: 4-arg ctor, 4-arg & 5-arg Deconstruct
        var c4 = new PackingContainerSpec(1, 10m, 20m, 30m);
        var (cid, cl, cw, ch) = c4;
        var (cid2, cl2, cw2, ch2, co2) = c4;
        Assert.Equal((1, 10m, 20m, 30m), (cid, cl, cw, ch));
        Assert.Equal((1, 10m, 20m, 30m, ItemOrientations.Fixed), (cid2, cl2, cw2, ch2, co2));
        Assert.Equal(c4, new PackingContainerSpec(1, 10m, 20m, 30m, ItemOrientations.Fixed));

        // FastPackSummary: 9-arg ctor, 9-arg & 10-arg Deconstruct, value equality
        var s9 = new FastPackSummary(true, 2, 2, 0, 100m, 200m, 100m, 50m, 100m);
        var (ok, tot, pk, unp, pv, cv, tv, pc, pi) = s9;
        var (ok2, tot2, pk2, unp2, pv2, cv2, tv2, pc2, pi2, so2) = s9;
        Assert.True(ok);
        Assert.Equal(ItemOrientations.Fixed, so2);
        Assert.Equal(s9, new FastPackSummary(ok2, tot2, pk2, unp2, pv2, cv2, tv2, pc2, pi2, ItemOrientations.Fixed));

        // Verify ContainerOrientation occupies existing padding byte (v1.2.0 size is already 96 B on 64-bit).
        Assert.Equal(96, Unsafe.SizeOf<FastPackSummary>());

        // PackResult: 3-arg ctor, 3-arg & 6-arg Deconstruct
        var emptyPlacements = Array.Empty<PackedItemPlacement>();
        var emptySpecs = Array.Empty<PackingItemSpec>();
        var r3 = new PackResult(s9, emptyPlacements, emptySpecs);
        var (rs, rp, ru) = r3;
        var (rs2, rp2, ru2, rl2, rw2, rh2) = r3;
        Assert.Equal(s9, rs);
        Assert.Equal(s9, rs2);
        Assert.Same(emptyPlacements, rp);
        Assert.Same(emptySpecs, ru2);
        Assert.Equal((0m, 0m, 0m), (rl2, rw2, rh2));

        // ContainerTemplate: 5-arg call, 6-arg ctor, 6-arg & 7-arg Deconstruct
        var t5 = new ContainerTemplate(1, "T5", 10m, 20m, 30m);
        var t6 = new ContainerTemplate(1, "T6", 10m, 20m, 30m, 50m);
        Assert.Null(t5.MaxWeight);
        Assert.Equal(ItemOrientations.Fixed, t5.AllowedOrientations);
        var (tid, tn, tl, tw, th, tmw) = t6;
        var (tid2, tn2, tl2, tw2, th2, tmw2, to2) = t6;
        Assert.Equal((1, "T6", 10m, 20m, 30m, (decimal?)50m), (tid, tn, tl, tw, th, tmw));
        Assert.Equal(ItemOrientations.Fixed, to2);

        // PackedContainer: 8-arg ctor, 8-arg & 9-arg Deconstruct
        var p8 = new PackedContainer(t6, 10m, 20m, 30m, 5m, 25m, false, emptyPlacements);
        var (pt, pl, pw, ph, pwt, putil, pov, ppl) = p8;
        var (pt2, pl2, pw2, ph2, pwt2, putil2, pov2, ppl2, por2) = p8;
        Assert.Same(t6, pt);
        Assert.Equal(ItemOrientations.Fixed, por2);
    }

    #endregion
}
