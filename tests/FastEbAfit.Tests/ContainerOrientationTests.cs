#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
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

        // Verify struct sizes strictly match v1.2.0 baseline (0 extra bytes).
        Assert.Equal(56, Unsafe.SizeOf<PackingContainerSpec>());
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

    #region Red-Team Regression Tests (Claude Fable/Opus & Codex Astra)

    [Fact]
    public void RedTeam_ZeroInitializedContainerAndSummary_DecodeToFixed_AndPackNormally()
    {
        PackingContainerSpec defCont = default;
        var newCont = new PackingContainerSpec();
        Assert.Equal(ItemOrientations.Fixed, defCont.AllowedOrientations);
        Assert.Equal(defCont, newCont);
        Assert.Equal(new PackingContainerSpec(0, 0m, 0m, 0m), defCont);
        Assert.Contains($"AllowedOrientations = {ItemOrientations.Fixed}", defCont.ToString());

        FastPackSummary defSum = default;
        var newSum = new FastPackSummary();
        Assert.Equal(ItemOrientations.Fixed, defSum.ContainerOrientation);
        Assert.Equal(defSum, newSum);
        Assert.Contains($"ContainerOrientation = {ItemOrientations.Fixed}", defSum.ToString());

        // Simulates v1.2.0 compiled object initializer (initobj + property setters, no parameterless ctor call)
        var initialized = default(PackingContainerSpec) with { Id = 1, Length = 10m, Width = 10m, Height = 10m };
        var items = new[] { new PackingItemSpec(1, 5m, 5m, 5m, 1) };
        var res = FastEbAfitPacker.Pack(in initialized, items);
        Assert.True(res.Summary.IsCompletePack);
        Assert.Equal(1, res.Summary.PackedCount);
        Assert.Equal(ItemOrientations.Fixed, res.ContainerOrientation);

        // Explicit None still decodes to None and packs 0 items
        var explicitNone = default(PackingContainerSpec) with
        {
            Id = 2,
            Length = 10m,
            Width = 10m,
            Height = 10m,
            AllowedOrientations = ItemOrientations.None
        };
        Assert.Equal(ItemOrientations.None, explicitNone.AllowedOrientations);
        var resNone = FastEbAfitPacker.Pack(in explicitNone, items);
        Assert.False(resNone.Summary.IsCompletePack);
        Assert.Equal(0, resNone.Summary.PackedCount);
        Assert.Equal(ItemOrientations.None, resNone.ContainerOrientation);
    }

    [Fact]
    public void RedTeam_TightDestinationBuffer_WhenLosingOrientationPacksMoreUnits_DoesNotThrow()
    {
        // Int32 path (Claude #2 / Astra #2)
        var cont32 = new PackingContainerSpec(1, 4m, 10m, 10m, ItemOrientations.All);
        var items32 = new PackingItemSpec[]
        {
            new(1, 10m, 10m, 4m, 1, ItemOrientations.Fixed),
            new(2, 1m, 1m, 1m, 5, ItemOrientations.Fixed)
        };
        var count32 = FastEbAfitPacker.PackCountOnly(in cont32, items32);
        Assert.Equal(1, count32.PackedCount);
        var dest32 = new PackedItemPlacement[count32.PackedCount];
        var pack32 = FastEbAfitPacker.Pack(in cont32, items32, dest32, out int w32);
        Assert.Equal(count32, pack32);
        Assert.Equal(count32.PackedCount, w32);

        // Int64 path
        var cont64 = new PackingContainerSpec(1, 4_000_000m, 10_000_000m, 10_000_000m, ItemOrientations.All);
        var items64 = new PackingItemSpec[]
        {
            new(1, 10_000_000m, 10_000_000m, 4_000_000m, 1, ItemOrientations.Fixed),
            new(2, 1_000_000m, 1_000_000m, 1_000_000m, 5, ItemOrientations.Fixed)
        };
        var count64 = FastEbAfitPacker.PackCountOnly(in cont64, items64);
        Assert.Equal(1, count64.PackedCount);
        var dest64 = new PackedItemPlacement[count64.PackedCount];
        var pack64 = FastEbAfitPacker.Pack(in cont64, items64, dest64, out int w64);
        Assert.Equal(count64, pack64);
        Assert.Equal(count64.PackedCount, w64);

        // Decimal fallback path
        var contDec = new PackingContainerSpec(1, 4.0000001m, 10.0000001m, 10.0000001m, ItemOrientations.All);
        var itemsDec = new PackingItemSpec[]
        {
            new(1, 10.0000001m, 10.0000001m, 4.0000001m, 1, ItemOrientations.Fixed),
            new(2, 1.0000001m, 1.0000001m, 1.0000001m, 5, ItemOrientations.Fixed)
        };
        var countDec = FastEbAfitPacker.PackCountOnly(in contDec, itemsDec);
        Assert.Equal(1, countDec.PackedCount);
        var destDec = new PackedItemPlacement[countDec.PackedCount];
        var packDec = FastEbAfitPacker.Pack(in contDec, itemsDec, destDec, out int wDec);
        Assert.Equal(countDec, packDec);
        Assert.Equal(countDec.PackedCount, wDec);
    }

    [Fact]
    public void RedTeam_SystemTextJson_RoundTrips_V12AndV13_Records()
    {
        // v1.2 JSON without AllowedOrientations / ContainerOrientation / EffectiveContainer*
        var tmplV12 = JsonSerializer.Deserialize<ContainerTemplate>(
            """{"Id":1,"Name":"BoxA","Length":10,"Width":20,"Height":30}""");
        Assert.NotNull(tmplV12);
        Assert.Equal(1, tmplV12!.Id);
        Assert.Equal(ItemOrientations.Fixed, tmplV12.AllowedOrientations);

        var packedV12 = JsonSerializer.Deserialize<PackedContainer>(
            """{"Template":{"Id":1,"Name":"BoxA","Length":10,"Width":20,"Height":30},"Length":10,"Width":20,"Height":30,"TotalWeight":5,"VolumeUtilizationPercent":50,"IsOversized":false,"Placements":[]}""");
        Assert.NotNull(packedV12);
        Assert.Equal(ItemOrientations.Fixed, packedV12!.ContainerOrientation);

        // v1.3 full round-trip including PackResult and MultiContainerPackResult
        var container = new PackingContainerSpec(1, 60m, 40m, 20m, ItemOrientations.All);
        var items = new[] { new PackingItemSpec(1, 15m, 15m, 50m, 1, ItemOrientations.UprightOnly) };
        var packResult = FastEbAfitPacker.Pack(in container, items);
        var packJson = JsonSerializer.Serialize(packResult);
        var packRoundTrip = JsonSerializer.Deserialize<PackResult>(packJson);
        Assert.NotNull(packRoundTrip);
        Assert.Equal(packResult.Summary.PackedCount, packRoundTrip!.Summary.PackedCount);
        Assert.Equal(packResult.ContainerOrientation, packRoundTrip.ContainerOrientation);
        Assert.Equal(packResult.EffectiveContainerHeight, packRoundTrip.EffectiveContainerHeight);

        var mcResult = MultiContainerPacker.Pack(
            new[] { new WeightedItemSpec(1, 15m, 15m, 50m, 2m, 1, ItemOrientations.UprightOnly) },
            new[] { new ContainerTemplate(1, "Rot", 60m, 40m, 20m, 10m, ItemOrientations.All) });
        var mcJson = JsonSerializer.Serialize(mcResult);
        var mcRoundTrip = JsonSerializer.Deserialize<MultiContainerPackResult>(mcJson);
        Assert.NotNull(mcRoundTrip);
        Assert.True(mcRoundTrip!.IsSuccessful);
        Assert.Equal(mcResult.Containers[0].ContainerOrientation, mcRoundTrip.Containers[0].ContainerOrientation);
    }

    [Fact]
    public void RedTeam_Astra4_WeightConstrainedRotatableTemplate_FindsFeasibleOrientation()
    {
        var items = new[]
        {
            new WeightedItemSpec(1, 1m, 1m, 1m, Weight: 3m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed),
            new WeightedItemSpec(2, 3m, 2m, 1m, Weight: 2m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed),
            new WeightedItemSpec(3, 2m, 1m, 1m, Weight: 1m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed)
        };
        var templates = new[]
        {
            new ContainerTemplate(1, "RotCap", 2m, 4m, 1m, MaxWeight: 4m, AllowedOrientations: ItemOrientations.UprightOnly)
        };

        var result = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions { MaxContainers = 2 });
        Assert.True(result.IsSuccessful, $"Expected feasible 2-box packing, got Error={result.ErrorMessage}");
        Assert.Equal(2, result.Containers.Count);
        Assert.All(result.Containers, c =>
        {
            Assert.False(c.IsOversized);
            Assert.True(c.TotalWeight <= 4m);
            AssertValidMultiContainer(c, items);
        });
    }

    [Fact]
    public void RedTeam_Astra5_DecimalRoundingTie_PicksStrictlyLargerExactVolumeOrientation()
    {
        decimal x = 3.0000000000000000000000000001m;
        var container = new PackingContainerSpec(1, 2m, 4m, 0.5m, ItemOrientations.UprightOnly);
        var items = new PackingItemSpec[]
        {
            new(1, 2m, x, 0.5m, 1, ItemOrientations.Fixed),
            new(2, 3m, 1m, 0.5m, 2, ItemOrientations.Fixed)
        };

        var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);
        var result = FastEbAfitPacker.Pack(in container, items);

        // Fixed fits item 1 (exact vol 2 * x * 0.5 = x > 3); Yaw fits two of item 2 (exact vol 3).
        Assert.Equal(ItemOrientations.Fixed, countOnly.ContainerOrientation);
        Assert.Equal(1, countOnly.PackedCount);
        Assert.Equal(ItemOrientations.Fixed, result.ContainerOrientation);
        Assert.Equal(1, result.Summary.PackedCount);
        AssertValidPacking(in container, result.ContainerOrientation, items, result.PackedItems);
    }

    [Fact]
    public void ReleaseGate_IntMaxValueQuantity_RotatableContainer_NoOomAndZeroAlloc()
    {
        // Repro from Codex 6.3 Astra & Claude Fable 5.2 release gate: previously threw OutOfMemoryException
        // by renting PackedItemPlacement[totalPositiveCount] during multi-orientation volume tie-breaking.
        var c = new PackingContainerSpec(1, 60.00000m, 40.00000m, 40.00000m, ItemOrientations.All);
        var items = new PackingItemSpec[]
        {
            new(1, 10.00000m, 10.00000m, 10.00000m, int.MaxValue, ItemOrientations.UprightOnly)
        };

        for (int i = 0; i < 16; i++)
        {
            _ = FastEbAfitPacker.PackCountOnly(in c, items);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        var summary = FastEbAfitPacker.PackCountOnly(in c, items);
        long alloc = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(96, summary.PackedCount);
        Assert.Equal(ItemOrientations.Fixed, summary.ContainerOrientation);
        Assert.Equal(0L, alloc);
    }

    [Fact]
    public void ReleaseGate_SixDecimalOrientationTie_ZeroAllocOnBothSpanApis()
    {
        // Repro from Codex 6.3 Astra release gate: 6-decimal orientation ties must stay strictly 0 B.
        var c = new PackingContainerSpec(1, 20.000001m, 10.000001m, 10.000001m, ItemOrientations.All);
        var items = new PackingItemSpec[]
        {
            new(1, 10.000001m, 10.000001m, 10.000001m, 5, ItemOrientations.UprightOnly)
        };
        var dest = new PackedItemPlacement[5];

        for (int i = 0; i < 16; i++)
        {
            _ = FastEbAfitPacker.Pack(in c, items, dest, out _);
            _ = FastEbAfitPacker.PackCountOnly(in c, items);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        var sPack = FastEbAfitPacker.Pack(in c, items, dest, out int written);
        long allocPack = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        var sCount = FastEbAfitPacker.PackCountOnly(in c, items);
        long allocCount = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(sCount, sPack);
        Assert.Equal(sPack.PackedCount, written);
        Assert.Equal(0L, allocPack);
        Assert.Equal(0L, allocCount);
    }

    [Fact]
    public void ReleaseGate_UnderflowedAndRoundedPositiveOrientationTies_PickStrictlyLargerExactVolume()
    {
        // 1. Underflowed decimal volume (< 1e-28): Fixed fits 42e-30 (0m), Yaw fits 48e-30 (0m).
        var tinyContainer = new PackingContainerSpec(1, 0.0000000006m, 0.0000000008m, 0.0000000001m, ItemOrientations.UprightOnly);
        var tinyItems = new PackingItemSpec[]
        {
            new(1, 0.0000000006m, 0.0000000007m, 0.0000000001m, 1, ItemOrientations.Fixed),
            new(2, 0.0000000008m, 0.0000000006m, 0.0000000001m, 1, ItemOrientations.Fixed)
        };
        var tinyCount = FastEbAfitPacker.PackCountOnly(in tinyContainer, tinyItems);
        var tinyPack = FastEbAfitPacker.Pack(in tinyContainer, tinyItems);
        Assert.Equal(ItemOrientations.Dim2X_Dim1Z_Dim3Y, tinyCount.ContainerOrientation);
        Assert.Equal(ItemOrientations.Dim2X_Dim1Z_Dim3Y, tinyPack.ContainerOrientation);
        Assert.Equal(2, Assert.Single(tinyPack.PackedItems).Id);

        // 2. Positive rounded decimal tie at n=990_000 (12e-12 difference at the 30th digit lost in 28-digit
        //    decimal rounding, preserved in Int128 scaled arithmetic with 0 B heap allocation).
        decimal n = 990_000m;
        var bigContainer = new PackingContainerSpec(2, n + 0.0002m, n + 0.0003m, n, ItemOrientations.UprightOnly);
        var bigItems = new PackingItemSpec[]
        {
            new(1, n + 0.0001m, n + 0.0002m, n - 0.0003m, 1, ItemOrientations.Fixed), // exact: n^3 - 7e-8*n - 6e-12 (fits Fixed)
            new(2, n + 0.0003m, n - 0.0002m, n - 0.0001m, 1, ItemOrientations.Fixed)  // exact: n^3 - 7e-8*n + 6e-12 (fits Yaw only; +12e-12 larger!)
        };
        var bigCount = FastEbAfitPacker.PackCountOnly(in bigContainer, bigItems);
        var bigPack = FastEbAfitPacker.Pack(in bigContainer, bigItems);
        Assert.Equal(ItemOrientations.Dim2X_Dim1Z_Dim3Y, bigCount.ContainerOrientation);
        Assert.Equal(ItemOrientations.Dim2X_Dim1Z_Dim3Y, bigPack.ContainerOrientation);
        Assert.Equal(2, Assert.Single(bigPack.PackedItems).Id);
    }

    [Fact]
    public void ReleaseGate_OptionalParameterDefaultNew_CompilesWithoutCS1736_AndDecodesToFixed()
    {
        static (ItemOrientations c, ItemOrientations s) CheckDefaults(
            PackingContainerSpec container = new(),
            FastPackSummary summary = new())
            => (container.AllowedOrientations, summary.ContainerOrientation);

        var (cOrient, sOrient) = CheckDefaults();
        Assert.Equal(ItemOrientations.Fixed, cOrient);
        Assert.Equal(ItemOrientations.Fixed, sOrient);
    }

    #endregion
}
