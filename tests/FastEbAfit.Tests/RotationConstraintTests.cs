#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FastEbAfit.Tests;

public sealed class RotationConstraintTests
{
    private static readonly (ItemOrientations Flag, decimal ContainerL, decimal ContainerW, decimal ContainerH, decimal ExpectedX, decimal ExpectedY, decimal ExpectedZ)[] SixOrientationCases =
    [
        (ItemOrientations.Dim1X_Dim2Z_Dim3Y, 11m, 17m, 29m, 11m, 29m, 17m),
        (ItemOrientations.Dim2X_Dim1Z_Dim3Y, 17m, 11m, 29m, 17m, 29m, 11m),
        (ItemOrientations.Dim1X_Dim3Z_Dim2Y, 11m, 29m, 17m, 11m, 17m, 29m),
        (ItemOrientations.Dim3X_Dim1Z_Dim2Y, 29m, 11m, 17m, 29m, 17m, 11m),
        (ItemOrientations.Dim2X_Dim3Z_Dim1Y, 17m, 29m, 11m, 17m, 11m, 29m),
        (ItemOrientations.Dim3X_Dim2Z_Dim1Y, 29m, 17m, 11m, 29m, 11m, 17m)
    ];

    private static readonly ItemOrientations[] SingleFlags =
    [
        ItemOrientations.Dim1X_Dim2Z_Dim3Y,
        ItemOrientations.Dim2X_Dim1Z_Dim3Y,
        ItemOrientations.Dim1X_Dim3Z_Dim2Y,
        ItemOrientations.Dim3X_Dim1Z_Dim2Y,
        ItemOrientations.Dim2X_Dim3Z_Dim1Y,
        ItemOrientations.Dim3X_Dim2Z_Dim1Y
    ];

    private static (decimal D1, decimal D2, decimal D3) MakeDimsForRealWorldExtents(
        ItemOrientations singleFlag,
        decimal rx,
        decimal ry,
        decimal rz)
    {
        return singleFlag switch
        {
            ItemOrientations.Dim1X_Dim2Z_Dim3Y => (rx, rz, ry),
            ItemOrientations.Dim2X_Dim1Z_Dim3Y => (rz, rx, ry),
            ItemOrientations.Dim1X_Dim3Z_Dim2Y => (rx, ry, rz),
            ItemOrientations.Dim3X_Dim1Z_Dim2Y => (rz, ry, rx),
            ItemOrientations.Dim2X_Dim3Z_Dim1Y => (ry, rx, rz),
            ItemOrientations.Dim3X_Dim2Z_Dim1Y => (ry, rz, rx),
            _ => throw new ArgumentOutOfRangeException(nameof(singleFlag), singleFlag, "Expected a single orientation flag.")
        };
    }

    [Fact]
    public void BackwardCompatibility_ConstructorsDeconstructInitializersAndWithExpressions_WorkAsExpected()
    {
        // Enum presets and bit layout
        Assert.Equal((byte)0, (byte)ItemOrientations.None);
        Assert.Equal(ItemOrientations.Dim1X_Dim2Z_Dim3Y, ItemOrientations.Fixed);
        Assert.Equal(ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim2X_Dim1Z_Dim3Y, ItemOrientations.UprightOnly);
        Assert.Equal((byte)0x3F, (byte)ItemOrientations.All);

        // PackingItemSpec: parameterless, object initializer, v1.0.0 positional/named ctors, v1.1.0 ctors
        var pDefault = new PackingItemSpec();
        Assert.Equal(ItemOrientations.All, pDefault.AllowedOrientations);

        var pInit = new PackingItemSpec { Id = 10, Dim1 = 11m, Dim2 = 12m, Dim3 = 13m, Quantity = 4 };
        Assert.Equal(10, pInit.Id);
        Assert.Equal(11m, pInit.Dim1);
        Assert.Equal(12m, pInit.Dim2);
        Assert.Equal(13m, pInit.Dim3);
        Assert.Equal(4, pInit.Quantity);
        Assert.Equal(ItemOrientations.All, pInit.AllowedOrientations);

        var p4 = new PackingItemSpec(1, 10m, 20m, 30m);
        Assert.Equal(1, p4.Quantity);
        Assert.Equal(ItemOrientations.All, p4.AllowedOrientations);

        var p5 = new PackingItemSpec(1, 10m, 20m, 30m, 5);
        Assert.Equal(5, p5.Quantity);
        Assert.Equal(ItemOrientations.All, p5.AllowedOrientations);

        var pNamedV1 = new PackingItemSpec(Id: 2, Dim1: 10m, Dim2: 20m, Dim3: 30m, Quantity: 6);
        Assert.Equal(6, pNamedV1.Quantity);
        Assert.Equal(ItemOrientations.All, pNamedV1.AllowedOrientations);

        var pNamedV11 = new PackingItemSpec(3, 10m, 20m, 30m, AllowedOrientations: ItemOrientations.UprightOnly);
        Assert.Equal(1, pNamedV11.Quantity);
        Assert.Equal(ItemOrientations.UprightOnly, pNamedV11.AllowedOrientations);

        var p6 = new PackingItemSpec(4, 10m, 20m, 30m, 7, ItemOrientations.Fixed);
        Assert.Equal(7, p6.Quantity);
        Assert.Equal(ItemOrientations.Fixed, p6.AllowedOrientations);

        // 5-param & 6-param Deconstruct on PackingItemSpec
        var (pId5, pD1_5, pD2_5, pD3_5, pQty5) = p6;
        Assert.Equal((4, 10m, 20m, 30m, 7), (pId5, pD1_5, pD2_5, pD3_5, pQty5));

        var (pId6, pD1_6, pD2_6, pD3_6, pQty6, pOrient6) = p6;
        Assert.Equal((4, 10m, 20m, 30m, 7, ItemOrientations.Fixed), (pId6, pD1_6, pD2_6, pD3_6, pQty6, pOrient6));

        // with expressions on PackingItemSpec
        var pWithQty = p5 with { Quantity = 9 };
        Assert.Equal(9, pWithQty.Quantity);
        Assert.Equal(ItemOrientations.All, pWithQty.AllowedOrientations);

        var pWithOrient = p5 with { AllowedOrientations = ItemOrientations.UprightOnly };
        Assert.Equal(5, pWithOrient.Quantity);
        Assert.Equal(ItemOrientations.UprightOnly, pWithOrient.AllowedOrientations);

        // WeightedItemSpec: parameterless, object initializer, v1.0.0 positional/named ctors, v1.1.0 ctors
        var wDefault = new WeightedItemSpec();
        Assert.Equal(ItemOrientations.All, wDefault.AllowedOrientations);

        var wInit = new WeightedItemSpec { Id = 20, Dim1 = 15m, Dim2 = 16m, Dim3 = 17m, Weight = 2.5m, Quantity = 3 };
        Assert.Equal(20, wInit.Id);
        Assert.Equal(2.5m, wInit.Weight);
        Assert.Equal(3, wInit.Quantity);
        Assert.Equal(ItemOrientations.All, wInit.AllowedOrientations);

        var w4 = new WeightedItemSpec(1, 10m, 20m, 30m);
        Assert.Equal(0m, w4.Weight);
        Assert.Equal(1, w4.Quantity);
        Assert.Equal(ItemOrientations.All, w4.AllowedOrientations);

        var w5 = new WeightedItemSpec(1, 10m, 20m, 30m, 3.5m);
        Assert.Equal(3.5m, w5.Weight);
        Assert.Equal(1, w5.Quantity);
        Assert.Equal(ItemOrientations.All, w5.AllowedOrientations);

        var w6 = new WeightedItemSpec(1, 10m, 20m, 30m, 3.5m, 8);
        Assert.Equal(8, w6.Quantity);
        Assert.Equal(ItemOrientations.All, w6.AllowedOrientations);

        var wNamedV1 = new WeightedItemSpec(Id: 2, Dim1: 10m, Dim2: 20m, Dim3: 30m, Weight: 1.5m, Quantity: 4);
        Assert.Equal(1.5m, wNamedV1.Weight);
        Assert.Equal(4, wNamedV1.Quantity);
        Assert.Equal(ItemOrientations.All, wNamedV1.AllowedOrientations);

        var wNamedV11 = new WeightedItemSpec(3, 10m, 20m, 30m, AllowedOrientations: ItemOrientations.UprightOnly);
        Assert.Equal(0m, wNamedV11.Weight);
        Assert.Equal(1, wNamedV11.Quantity);
        Assert.Equal(ItemOrientations.UprightOnly, wNamedV11.AllowedOrientations);

        var w7 = new WeightedItemSpec(5, 10m, 20m, 30m, 6.25m, 9, ItemOrientations.Fixed);
        Assert.Equal(6.25m, w7.Weight);
        Assert.Equal(9, w7.Quantity);
        Assert.Equal(ItemOrientations.Fixed, w7.AllowedOrientations);

        // 6-param & 7-param Deconstruct on WeightedItemSpec
        var (wId6, wD1_6, wD2_6, wD3_6, wWt6, wQty6) = w7;
        Assert.Equal((5, 10m, 20m, 30m, 6.25m, 9), (wId6, wD1_6, wD2_6, wD3_6, wWt6, wQty6));

        var (wId7, wD1_7, wD2_7, wD3_7, wWt7, wQty7, wOrient7) = w7;
        Assert.Equal((5, 10m, 20m, 30m, 6.25m, 9, ItemOrientations.Fixed), (wId7, wD1_7, wD2_7, wD3_7, wWt7, wQty7, wOrient7));

        // with expressions on WeightedItemSpec
        var wWithWeight = w6 with { Weight = 12m };
        Assert.Equal(12m, wWithWeight.Weight);
        Assert.Equal(ItemOrientations.All, wWithWeight.AllowedOrientations);

        var wWithOrient = w6 with { AllowedOrientations = ItemOrientations.Fixed };
        Assert.Equal(ItemOrientations.Fixed, wWithOrient.AllowedOrientations);
    }

    [Fact]
    public void AllSixSingleOrientationFlags_ExactFitConvention_FitsOnlyMatchingContainer()
    {
        for (int flagIdx = 0; flagIdx < SixOrientationCases.Length; flagIdx++)
        {
            var (flag, _, _, _, expectedX, expectedY, expectedZ) = SixOrientationCases[flagIdx];

            for (int containerIdx = 0; containerIdx < SixOrientationCases.Length; containerIdx++)
            {
                var (_, cL, cW, cH, _, _, _) = SixOrientationCases[containerIdx];
                bool shouldFit = flagIdx == containerIdx;

                var container = new PackingContainerSpec(containerIdx + 1, cL, cW, cH);

                // Single-item path (qty = 1)
                var singleItems = new[] { new PackingItemSpec(1, 11m, 17m, 29m, 1, flag) };
                var singleRes = FastEbAfitPacker.Pack(in container, singleItems);
                var singleCountOnly = FastEbAfitPacker.PackCountOnly(in container, singleItems);

                Assert.Equal(shouldFit, singleRes.Summary.IsCompletePack);
                Assert.Equal(shouldFit ? 1 : 0, singleRes.PackedItems.Count);
                Assert.Equal(singleRes.Summary.PackedCount, singleCountOnly.PackedCount);
                Assert.Equal(singleRes.Summary.IsCompletePack, singleCountOnly.IsCompletePack);
                GeometryTestAssertions.AssertGeometricallyValid(in container, singleItems, singleRes.PackedItems);

                if (shouldFit)
                {
                    var p = Assert.Single(singleRes.PackedItems);
                    Assert.Equal((expectedX, expectedY, expectedZ), (p.PackDimX, p.PackDimY, p.PackDimZ));
                    GeometryTestAssertions.AssertOrientationAllowed(11m, 17m, 29m, p.PackDimX, p.PackDimY, p.PackDimZ, flag);
                }

                // Homogeneous path (qty = 2 -> at most 1 fits in exact container)
                var homoItems = new[] { new PackingItemSpec(2, 11m, 17m, 29m, 2, flag) };
                var homoRes = FastEbAfitPacker.Pack(in container, homoItems);
                var homoCountOnly = FastEbAfitPacker.PackCountOnly(in container, homoItems);

                Assert.Equal(shouldFit ? 1 : 0, homoRes.PackedItems.Count);
                Assert.Equal(homoRes.Summary.PackedCount, homoCountOnly.PackedCount);
                GeometryTestAssertions.AssertGeometricallyValid(in container, homoItems, homoRes.PackedItems);

                if (shouldFit)
                {
                    var p = Assert.Single(homoRes.PackedItems);
                    Assert.Equal((expectedX, expectedY, expectedZ), (p.PackDimX, p.PackDimY, p.PackDimZ));
                }

                // MultiContainerPacker single template
                var templates = new List<ContainerTemplate> { new(1, "Exact", cL, cW, cH) };
                var wItems = new List<WeightedItemSpec> { new(3, 11m, 17m, 29m, 2m, 1, flag) };
                var multiRes = MultiContainerPacker.Pack(wItems, templates);

                Assert.True(multiRes.IsSuccessful);
                var packedContainer = Assert.Single(multiRes.Containers);
                Assert.Equal(!shouldFit, packedContainer.IsOversized);
                var mp = Assert.Single(packedContainer.Placements);
                Assert.Equal((expectedX, expectedY, expectedZ), (mp.PackDimX, mp.PackDimY, mp.PackDimZ));
                GeometryTestAssertions.AssertMultiContainerValid(wItems, multiRes);
            }
        }
    }

    [Fact]
    public void AllSixEbAfitVariants_TimesAllSixOrientationFlags_36Combinations_GeneralPathStrictlyObeysConstraints()
    {
        // Part A: 6 distinct container shapes (long, wide, tall, flat, narrow, cubic) x 6 single flags = 36 combinations
        var containers = new[]
        {
            new PackingContainerSpec(1, 71m, 53m, 43m), // asymmetric L > W > H
            new PackingContainerSpec(2, 43m, 71m, 53m), // asymmetric W > H > L
            new PackingContainerSpec(3, 53m, 43m, 71m), // asymmetric H > L > W
            new PackingContainerSpec(4, 83m, 67m, 37m), // wide & flat
            new PackingContainerSpec(5, 37m, 67m, 83m), // narrow & tall
            new PackingContainerSpec(6, 54m, 54m, 54m)  // cubic
        };

        foreach (var flag in SingleFlags)
        {
            var items = new[]
            {
                new PackingItemSpec(1, 7m, 11m, 13m, 5, flag),
                new PackingItemSpec(2, 9m, 13m, 17m, 4, flag),
                new PackingItemSpec(3, 5m, 11m, 19m, 6, flag)
            };

            foreach (var container in containers)
            {
                var res = FastEbAfitPacker.Pack(in container, items);
                var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);

                Assert.True(res.PackedItems.Count > 0, $"Expected items to pack for flag={flag} in container {container.Id}.");
                Assert.Equal(res.Summary.PackedCount, countOnly.PackedCount);
                Assert.Equal(res.Summary.IsCompletePack, countOnly.IsCompletePack);
                Assert.Equal(res.Summary.PackedVolume, countOnly.PackedVolume);

                GeometryTestAssertions.AssertGeometricallyValid(in container, items, res.PackedItems);
                foreach (var p in res.PackedItems)
                {
                    GeometryTestAssertions.AssertOrientationAllowed(p.Dim1, p.Dim2, p.Dim3, p.PackDimX, p.PackDimY, p.PackDimZ, flag);
                }
            }
        }

        // Part B: 6 axis-targeted exact-100%-fill puzzles (2 Y-layered, 2 X-layered, 2 Z-layered, including cubes) x 6 single flags = 36 combinations.
        // Each puzzle is constructed via inverse dimension mapping so every item has a unique real-world extent under `flag`.
        var exactPuzzles = new (string Name, PackingContainerSpec Box, (decimal Rx, decimal Ry, decimal Rz)[] Extents)[]
        {
            // Y-layered (variants 1/2): bottom Y=20 split along X (25+15), top Y=20 split along X (28+12)
            ("YLayer_Asym1", new PackingContainerSpec(101, 40m, 30m, 40m), [(25m, 20m, 30m), (15m, 20m, 30m), (28m, 20m, 30m), (12m, 20m, 30m)]),
            ("YLayer_Asym2", new PackingContainerSpec(102, 30m, 40m, 40m), [(30m, 20m, 25m), (30m, 20m, 15m), (30m, 20m, 28m), (30m, 20m, 12m)]),

            // X-layered (variants 3/4): left X=20 split along Y (25+15), right X=20 split along Y (30+10)
            ("XLayer_Cube",  new PackingContainerSpec(103, 40m, 40m, 40m), [(20m, 25m, 40m), (20m, 15m, 40m), (20m, 30m, 40m), (20m, 10m, 40m)]),
            ("XLayer_Asym",  new PackingContainerSpec(104, 40m, 30m, 40m), [(20m, 25m, 30m), (20m, 15m, 30m), (20m, 30m, 30m), (20m, 10m, 30m)]),

            // Z-layered (variants 5/6): front Z=20 split along Y (25+15), back Z=20 split along Y (30+10)
            ("ZLayer_Cube",  new PackingContainerSpec(105, 40m, 40m, 40m), [(40m, 25m, 20m), (40m, 15m, 20m), (40m, 30m, 20m), (40m, 10m, 20m)]),
            ("ZLayer_Asym",  new PackingContainerSpec(106, 30m, 40m, 40m), [(30m, 25m, 20m), (30m, 15m, 20m), (30m, 30m, 20m), (30m, 10m, 20m)])
        };

        foreach (var flag in SingleFlags)
        {
            foreach (var (name, box, extents) in exactPuzzles)
            {
                var items = new PackingItemSpec[extents.Length];
                for (int i = 0; i < extents.Length; i++)
                {
                    var (d1, d2, d3) = MakeDimsForRealWorldExtents(flag, extents[i].Rx, extents[i].Ry, extents[i].Rz);
                    items[i] = new PackingItemSpec(i + 1, d1, d2, d3, 1, flag);
                }

                var res = FastEbAfitPacker.Pack(in box, items);
                var countOnly = FastEbAfitPacker.PackCountOnly(in box, items);

                Assert.True(res.Summary.IsCompletePack, $"Puzzle {name} failed 100% pack for flag={flag}: packed {res.PackedItems.Count}/{items.Length}.");
                Assert.Equal(items.Length, res.PackedItems.Count);
                Assert.Equal(100m, res.Summary.PercentContainerVolumePacked);
                Assert.Equal(res.Summary.PackedCount, countOnly.PackedCount);
                Assert.Equal(res.Summary.IsCompletePack, countOnly.IsCompletePack);
                GeometryTestAssertions.AssertGeometricallyValid(in box, items, res.PackedItems);

                foreach (var p in res.PackedItems)
                {
                    GeometryTestAssertions.AssertOrientationAllowed(p.Dim1, p.Dim2, p.Dim3, p.PackDimX, p.PackDimY, p.PackDimZ, flag);
                }
            }
        }
    }

    [Fact]
    public void UprightOnly_ItemOnlyFittingLyingDown_RejectedAcrossSingleHomogeneousGeneralAndOversizedInMulti()
    {
        var container = new PackingContainerSpec(1, 60m, 40m, 30m);

        // Control: fits easily lying down when AllowedOrientations == All
        var controlRes = FastEbAfitPacker.Pack(in container, [new PackingItemSpec(1, 20m, 15m, 50m, 1, ItemOrientations.All)]);
        Assert.True(controlRes.Summary.IsCompletePack);
        Assert.Single(controlRes.PackedItems);

        // Single-item path: rejected when UprightOnly (Dim3=50 > Height=30)
        var singleItems = new[] { new PackingItemSpec(1, 20m, 15m, 50m, 1, ItemOrientations.UprightOnly) };
        var singleRes = FastEbAfitPacker.Pack(in container, singleItems);
        Assert.False(singleRes.Summary.IsCompletePack);
        Assert.Empty(singleRes.PackedItems);
        Assert.Single(singleRes.UnpackedItems);
        Assert.Equal(0, FastEbAfitPacker.PackCountOnly(in container, singleItems).PackedCount);

        // Homogeneous path (qty = 3): rejected when UprightOnly
        var homoItems = new[] { new PackingItemSpec(1, 20m, 15m, 50m, 3, ItemOrientations.UprightOnly) };
        var homoRes = FastEbAfitPacker.Pack(in container, homoItems);
        Assert.False(homoRes.Summary.IsCompletePack);
        Assert.Empty(homoRes.PackedItems);
        Assert.Equal(3, homoRes.UnpackedItems.Count);
        Assert.Equal(0, FastEbAfitPacker.PackCountOnly(in container, homoItems).PackedCount);

        // General mixed path: tall UprightOnly items rejected while sibling cubes pack cleanly
        var mixedItems = new[]
        {
            new PackingItemSpec(1, 20m, 15m, 50m, 2, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 10m, 10m, 10m, 3, ItemOrientations.All)
        };
        var mixedRes = FastEbAfitPacker.Pack(in container, mixedItems);
        Assert.False(mixedRes.Summary.IsCompletePack);
        Assert.Equal(3, mixedRes.PackedItems.Count);
        Assert.All(mixedRes.PackedItems, p => Assert.Equal(2, p.Id));
        Assert.Equal(2, mixedRes.UnpackedItems.Count);
        Assert.All(mixedRes.UnpackedItems, u => Assert.Equal(1, u.Id));
        Assert.Equal(3, FastEbAfitPacker.PackCountOnly(in container, mixedItems).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in container, mixedItems, mixedRes.PackedItems);

        // MultiContainerPacker: marked oversized with legal upright orientation (Height == Dim3 == 50)
        var templates = new List<ContainerTemplate>
        {
            new(1, "Medium", 40m, 30m, 20m),
            new(2, "LargeFlat", 60m, 40m, 30m)
        };
        var weighted = new List<WeightedItemSpec>
        {
            new(1, 20m, 15m, 50m, Weight: 4m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly)
        };
        var multiRes = MultiContainerPacker.Pack(weighted, templates);
        Assert.True(multiRes.IsSuccessful);
        var oversized = Assert.Single(multiRes.Containers);
        Assert.True(oversized.IsOversized);
        Assert.Null(oversized.Template);
        Assert.Equal(50m, oversized.Height);
        Assert.Equal(20m, oversized.Length);
        Assert.Equal(15m, oversized.Width);
        var op = Assert.Single(oversized.Placements);
        Assert.Equal((20m, 50m, 15m), (op.PackDimX, op.PackDimY, op.PackDimZ));
        GeometryTestAssertions.AssertMultiContainerValid(weighted, multiRes);
    }

    [Fact]
    public void UprightOnly_ItemRequiring90DegreeHorizontalRotation_PacksUprightInSingleAndMultiContainer()
    {
        var container = new PackingContainerSpec(1, 25m, 45m, 35m);

        // Single-item path: 40x20x30 rotates 90 degrees horizontally to PackDimX=20, PackDimY=30, PackDimZ=40
        var singleItems = new[] { new PackingItemSpec(1, 40m, 20m, 30m, 1, ItemOrientations.UprightOnly) };
        var singleRes = FastEbAfitPacker.Pack(in container, singleItems);
        Assert.True(singleRes.Summary.IsCompletePack);
        var sp = Assert.Single(singleRes.PackedItems);
        Assert.Equal((20m, 30m, 40m), (sp.PackDimX, sp.PackDimY, sp.PackDimZ));
        Assert.Equal(1, FastEbAfitPacker.PackCountOnly(in container, singleItems).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in container, singleItems, singleRes.PackedItems);

        // Homogeneous path (qty = 2 -> 1 fits upright via yaw)
        var homoItems = new[] { new PackingItemSpec(1, 40m, 20m, 30m, 2, ItemOrientations.UprightOnly) };
        var homoRes = FastEbAfitPacker.Pack(in container, homoItems);
        var hp = Assert.Single(homoRes.PackedItems);
        Assert.Equal((20m, 30m, 40m), (hp.PackDimX, hp.PackDimY, hp.PackDimZ));
        Assert.Equal(1, FastEbAfitPacker.PackCountOnly(in container, homoItems).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in container, homoItems, homoRes.PackedItems);

        // General mixed path
        var mixedItems = new[]
        {
            new PackingItemSpec(1, 40m, 20m, 30m, 1, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 5m, 5m, 5m, 3, ItemOrientations.All)
        };
        var mixedRes = FastEbAfitPacker.Pack(in container, mixedItems);
        Assert.True(mixedRes.Summary.IsCompletePack);
        var mp = mixedRes.PackedItems.Single(p => p.Id == 1);
        Assert.Equal((20m, 30m, 40m), (mp.PackDimX, mp.PackDimY, mp.PackDimZ));
        GeometryTestAssertions.AssertGeometricallyValid(in container, mixedItems, mixedRes.PackedItems);

        // MultiContainerPacker: fits into the template (NOT oversized) with rotated upright placement
        var templates = new List<ContainerTemplate> { new(1, "YawBox", 25m, 45m, 35m) };
        var weighted = new List<WeightedItemSpec> { new(1, 40m, 20m, 30m, Weight: 5m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly) };
        var multiRes = MultiContainerPacker.Pack(weighted, templates);
        Assert.True(multiRes.IsSuccessful);
        var mc = Assert.Single(multiRes.Containers);
        Assert.False(mc.IsOversized);
        Assert.Equal("YawBox", mc.Template!.Name);
        var mcp = Assert.Single(mc.Placements);
        Assert.Equal((20m, 30m, 40m), (mcp.PackDimX, mcp.PackDimY, mcp.PackDimZ));
        GeometryTestAssertions.AssertMultiContainerValid(weighted, multiRes);
    }

    [Fact]
    public void FixedOrientation_RejectsYawAndEnforcesExactCanonicalAxesAcrossAllPaths()
    {
        // Requires 90-degree yaw: fails when Fixed, succeeds when UprightOnly
        var yawBox = new PackingContainerSpec(1, 25m, 45m, 35m);

        var fixedSingle = new[] { new PackingItemSpec(1, 40m, 20m, 30m, 1, ItemOrientations.Fixed) };
        var fixedRes = FastEbAfitPacker.Pack(in yawBox, fixedSingle);
        Assert.False(fixedRes.Summary.IsCompletePack);
        Assert.Empty(fixedRes.PackedItems);
        Assert.Equal(0, FastEbAfitPacker.PackCountOnly(in yawBox, fixedSingle).PackedCount);

        var fixedHomo = new[] { new PackingItemSpec(1, 40m, 20m, 30m, 3, ItemOrientations.Fixed) };
        Assert.Empty(FastEbAfitPacker.Pack(in yawBox, fixedHomo).PackedItems);
        Assert.Equal(0, FastEbAfitPacker.PackCountOnly(in yawBox, fixedHomo).PackedCount);

        var uprightRes = FastEbAfitPacker.Pack(in yawBox, [new PackingItemSpec(1, 40m, 20m, 30m, 1, ItemOrientations.UprightOnly)]);
        Assert.True(uprightRes.Summary.IsCompletePack);
        Assert.Single(uprightRes.PackedItems);

        // MultiContainerPacker with Fixed in yawBox -> oversized with exact canonical (Length=Dim1, Width=Dim2, Height=Dim3)
        var yawTemplates = new List<ContainerTemplate> { new(1, "YawBox", 25m, 45m, 35m) };
        var fixedWeighted = new List<WeightedItemSpec> { new(1, 40m, 20m, 30m, Weight: 2m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed) };
        var multiYaw = MultiContainerPacker.Pack(fixedWeighted, yawTemplates);
        Assert.True(multiYaw.IsSuccessful);
        var oversized = Assert.Single(multiYaw.Containers);
        Assert.True(oversized.IsOversized);
        Assert.Equal((40m, 20m, 30m), (oversized.Length, oversized.Width, oversized.Height));
        var ovp = Assert.Single(oversized.Placements);
        Assert.Equal((40m, 30m, 20m), (ovp.PackDimX, ovp.PackDimY, ovp.PackDimZ));
        GeometryTestAssertions.AssertMultiContainerValid(fixedWeighted, multiYaw);

        // Exact PackDimX == Dim1, PackDimY == Dim3, PackDimZ == Dim2 across single, homogeneous, general, and multi-container
        var roomy = new PackingContainerSpec(2, 60m, 50m, 50m);

        var sRes = FastEbAfitPacker.Pack(in roomy, [new PackingItemSpec(10, 17m, 11m, 23m, 1, ItemOrientations.Fixed)]);
        Assert.Single(sRes.PackedItems);
        Assert.Equal((17m, 23m, 11m), (sRes.PackedItems[0].PackDimX, sRes.PackedItems[0].PackDimY, sRes.PackedItems[0].PackDimZ));

        var hItems = new[] { new PackingItemSpec(10, 17m, 11m, 23m, 8, ItemOrientations.Fixed) };
        var hRes = FastEbAfitPacker.Pack(in roomy, hItems);
        Assert.Equal(8, hRes.PackedItems.Count);
        Assert.All(hRes.PackedItems, p => Assert.Equal((17m, 23m, 11m), (p.PackDimX, p.PackDimY, p.PackDimZ)));
        GeometryTestAssertions.AssertGeometricallyValid(in roomy, hItems, hRes.PackedItems);

        var gItems = new[]
        {
            new PackingItemSpec(10, 17m, 11m, 23m, 4, ItemOrientations.Fixed),
            new PackingItemSpec(11, 13m, 19m, 7m, 5, ItemOrientations.Fixed)
        };
        var gRes = FastEbAfitPacker.Pack(in roomy, gItems);
        Assert.True(gRes.Summary.IsCompletePack);
        Assert.All(gRes.PackedItems, p => Assert.Equal((p.Dim1, p.Dim3, p.Dim2), (p.PackDimX, p.PackDimY, p.PackDimZ)));
        GeometryTestAssertions.AssertGeometricallyValid(in roomy, gItems, gRes.PackedItems);

        var mTemplates = new List<ContainerTemplate> { new(1, "Roomy", 60m, 50m, 50m) };
        var mItems = new List<WeightedItemSpec>
        {
            new(10, 17m, 11m, 23m, 1m, 6, ItemOrientations.Fixed),
            new(11, 13m, 19m, 7m, 1m, 6, ItemOrientations.Fixed)
        };
        var mRes = MultiContainerPacker.Pack(mItems, mTemplates);
        Assert.True(mRes.IsSuccessful);
        Assert.All(mRes.Containers.SelectMany(c => c.Placements), p => Assert.Equal((p.Dim1, p.Dim3, p.Dim2), (p.PackDimX, p.PackDimY, p.PackDimZ)));
        GeometryTestAssertions.AssertMultiContainerValid(mItems, mRes);
    }

    [Fact]
    public void CustomFlagMasks_AndUndefinedHighBitNormalization_AreStrictlyEnforced()
    {
        // 2-flag non-upright mask
        const ItemOrientations twoNonUpright = ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim3X_Dim2Z_Dim1Y;

        var fit1 = new PackingContainerSpec(1, 11m, 29m, 17m); // Dim1X_Dim3Z_Dim2Y
        var fit2 = new PackingContainerSpec(2, 29m, 17m, 11m); // Dim3X_Dim2Z_Dim1Y
        var rejectUpright = new PackingContainerSpec(3, 11m, 17m, 29m); // Dim1X_Dim2Z_Dim3Y
        var rejectYaw = new PackingContainerSpec(4, 17m, 11m, 29m);     // Dim2X_Dim1Z_Dim3Y

        var item = new[] { new PackingItemSpec(1, 11m, 17m, 29m, 1, twoNonUpright) };

        var r1 = FastEbAfitPacker.Pack(in fit1, item);
        Assert.True(r1.Summary.IsCompletePack);
        Assert.Equal((11m, 17m, 29m), (r1.PackedItems[0].PackDimX, r1.PackedItems[0].PackDimY, r1.PackedItems[0].PackDimZ));

        var r2 = FastEbAfitPacker.Pack(in fit2, item);
        Assert.True(r2.Summary.IsCompletePack);
        Assert.Equal((29m, 11m, 17m), (r2.PackedItems[0].PackDimX, r2.PackedItems[0].PackDimY, r2.PackedItems[0].PackDimZ));

        Assert.Empty(FastEbAfitPacker.Pack(in rejectUpright, item).PackedItems);
        Assert.Empty(FastEbAfitPacker.Pack(in rejectYaw, item).PackedItems);

        // 3-flag mask and 4-flag lying-down-only mask in mixed general packing
        const ItemOrientations threeFlagMask =
            ItemOrientations.Dim2X_Dim1Z_Dim3Y |
            ItemOrientations.Dim1X_Dim3Z_Dim2Y |
            ItemOrientations.Dim3X_Dim2Z_Dim1Y;
        const ItemOrientations lyingDownOnly = ItemOrientations.All & ~ItemOrientations.UprightOnly;

        var bigBox = new PackingContainerSpec(5, 70m, 60m, 50m);
        var mixedMaskItems = new[]
        {
            new PackingItemSpec(1, 11m, 17m, 29m, 4, twoNonUpright),
            new PackingItemSpec(2, 13m, 19m, 23m, 4, threeFlagMask),
            new PackingItemSpec(3, 9m, 15m, 21m, 5, lyingDownOnly)
        };
        var mixedRes = FastEbAfitPacker.Pack(in bigBox, mixedMaskItems);
        Assert.True(mixedRes.PackedItems.Count > 0);
        Assert.Equal(mixedRes.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in bigBox, mixedMaskItems).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in bigBox, mixedMaskItems, mixedRes.PackedItems);

        // Undefined high bits (0xC0) normalize cleanly
        var highBitsOnly = (ItemOrientations)0xC0;
        var highBitsWithUpright = (ItemOrientations)(0xC0 | (byte)ItemOrientations.UprightOnly);

        var noneRes = FastEbAfitPacker.Pack(in bigBox, [new PackingItemSpec(1, 10m, 10m, 10m, 2, highBitsOnly)]);
        Assert.False(noneRes.Summary.IsCompletePack);
        Assert.Empty(noneRes.PackedItems);
        Assert.Equal(2, noneRes.UnpackedItems.Count);

        var flatBox = new PackingContainerSpec(6, 60m, 40m, 30m);
        Assert.Empty(FastEbAfitPacker.Pack(in flatBox, [new PackingItemSpec(1, 20m, 15m, 50m, 1, highBitsWithUpright)]).PackedItems);

        var yawBox = new PackingContainerSpec(7, 25m, 45m, 35m);
        var yawRes = FastEbAfitPacker.Pack(in yawBox, [new PackingItemSpec(1, 40m, 20m, 30m, 1, highBitsWithUpright)]);
        Assert.True(yawRes.Summary.IsCompletePack);
        Assert.Equal((20m, 30m, 40m), (yawRes.PackedItems[0].PackDimX, yawRes.PackedItems[0].PackDimY, yawRes.PackedItems[0].PackDimZ));
    }

    [Fact]
    public void ItemOrientationsNone_FastEbAfitPacker_NeverPacksAndAllowsValidSiblingsToPack()
    {
        var container = new PackingContainerSpec(1, 60m, 40m, 30m);

        // Alone (qty = 1 and qty = 3)
        foreach (int qty in new[] { 1, 3 })
        {
            var noneOnly = new[] { new PackingItemSpec(1, 10m, 10m, 10m, qty, ItemOrientations.None) };
            var res = FastEbAfitPacker.Pack(in container, noneOnly);
            var countOnly = FastEbAfitPacker.PackCountOnly(in container, noneOnly);

            Assert.False(res.Summary.IsCompletePack);
            Assert.Equal(qty, res.Summary.TotalItemCount);
            Assert.Equal(0, res.Summary.PackedCount);
            Assert.Equal(qty, res.Summary.UnpackedCount);
            Assert.Equal(0m, res.Summary.PackedVolume);
            Assert.Equal(1000m * qty, res.Summary.TotalItemVolume);
            Assert.Empty(res.PackedItems);
            Assert.Equal(qty, res.UnpackedItems.Count);
            Assert.All(res.UnpackedItems, u => Assert.Equal(ItemOrientations.None, u.AllowedOrientations));

            Assert.Equal(res.Summary.PackedCount, countOnly.PackedCount);
            Assert.Equal(res.Summary.UnpackedCount, countOnly.UnpackedCount);
            Assert.Equal(res.Summary.IsCompletePack, countOnly.IsCompletePack);
            Assert.Equal(res.Summary.TotalItemVolume, countOnly.TotalItemVolume);
        }

        // Mixed with 1 valid sibling (exercises single-item fast-path with anyInvalidItem == true)
        var withSingleValid = new[]
        {
            new PackingItemSpec(1, 10m, 10m, 10m, 2, ItemOrientations.None),
            new PackingItemSpec(2, 15m, 12m, 8m, 1, ItemOrientations.UprightOnly)
        };
        var singleSibRes = FastEbAfitPacker.Pack(in container, withSingleValid);
        Assert.False(singleSibRes.Summary.IsCompletePack);
        Assert.Single(singleSibRes.PackedItems);
        Assert.Equal(2, singleSibRes.PackedItems[0].Id);
        Assert.Equal(2, singleSibRes.UnpackedItems.Count);
        Assert.All(singleSibRes.UnpackedItems, u => Assert.Equal(1, u.Id));
        Assert.Equal(1, FastEbAfitPacker.PackCountOnly(in container, withSingleValid).PackedCount);
        Assert.False(FastEbAfitPacker.PackCountOnly(in container, withSingleValid).IsCompletePack);
        GeometryTestAssertions.AssertGeometricallyValid(in container, withSingleValid, singleSibRes.PackedItems);

        // Mixed with multiple valid siblings (general path)
        var withMixedValid = new[]
        {
            new PackingItemSpec(1, 10m, 10m, 10m, 2, ItemOrientations.None),
            new PackingItemSpec(2, 20m, 15m, 10m, 3, ItemOrientations.UprightOnly),
            new PackingItemSpec(3, 12m, 10m, 8m, 4, ItemOrientations.Fixed)
        };
        var mixedSibRes = FastEbAfitPacker.Pack(in container, withMixedValid);
        Assert.False(mixedSibRes.Summary.IsCompletePack);
        Assert.Equal(7, mixedSibRes.PackedItems.Count);
        Assert.DoesNotContain(mixedSibRes.PackedItems, p => p.Id == 1);
        Assert.Equal(2, mixedSibRes.UnpackedItems.Count);
        Assert.All(mixedSibRes.UnpackedItems, u => Assert.Equal(1, u.Id));
        Assert.Equal(7, FastEbAfitPacker.PackCountOnly(in container, withMixedValid).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in container, withMixedValid, mixedSibRes.PackedItems);
    }

    [Fact]
    public void ItemOrientationsNone_MultiContainerPacker_NeverPlacedInNormalOrOversizedContainers()
    {
        var templates = new List<ContainerTemplate>
        {
            new(1, "Small", 30m, 20m, 20m),
            new(2, "Large", 60m, 40m, 40m)
        };

        // Alone (small quantity and bulk-threshold quantity)
        foreach (int qty in new[] { 2, 60 })
        {
            var noneOnly = new List<WeightedItemSpec>
            {
                new(1, 10m, 10m, 10m, Weight: 1m, Quantity: qty, AllowedOrientations: ItemOrientations.None)
            };

            foreach (bool bulk in new[] { false, true })
            {
                var res = MultiContainerPacker.Pack(noneOnly, templates, new MultiContainerOptions { EnableBulkOptimization = bulk });
                Assert.False(res.IsSuccessful);
                Assert.False(string.IsNullOrWhiteSpace(res.ErrorMessage));
                Assert.Empty(res.Containers);
                Assert.Equal(qty, res.UnpackedItems.Sum(u => u.Quantity));
                Assert.All(res.UnpackedItems, u => Assert.Equal(ItemOrientations.None, u.AllowedOrientations));
                GeometryTestAssertions.AssertMultiContainerValid(noneOnly, res);
            }
        }

        // Mixed with valid normal items, valid oversized item, and bulk-dominant None item
        var mixed = new List<WeightedItemSpec>
        {
            new(1, 10m, 10m, 10m, Weight: 1m, Quantity: 60, AllowedOrientations: ItemOrientations.None),
            new(2, 15m, 12m, 10m, Weight: 2m, Quantity: 3, AllowedOrientations: ItemOrientations.UprightOnly),
            new(3, 15m, 12m, 55m, Weight: 2m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly) // oversized
        };

        foreach (bool bulk in new[] { false, true })
        {
            var res = MultiContainerPacker.Pack(mixed, templates, new MultiContainerOptions { EnableBulkOptimization = bulk });
            Assert.False(res.IsSuccessful);
            Assert.False(string.IsNullOrWhiteSpace(res.ErrorMessage));
            Assert.Equal(60, res.UnpackedItems.Sum(u => u.Quantity));
            Assert.All(res.UnpackedItems, u => Assert.Equal(1, u.Id));
            Assert.DoesNotContain(res.Containers.SelectMany(c => c.Placements), p => p.Id == 1);
            Assert.Single(res.Containers, c => c.IsOversized);
            GeometryTestAssertions.AssertMultiContainerValid(mixed, res);
        }
    }

    [Fact]
    public void HomogeneousFastPath_GuillotineSplitAsymmetricMinDimsAndNoFalseMerging_WorkCorrectly()
    {
        // Z-cut guillotine split with UprightOnly where minDz (10) < minDy (20)
        // Container 40x25x20, item 15x10x20 (UprightOnly):
        // Single grid fits max 4; 2-block Z-split (15 + 10) fits 4 + 2 = 6 upright items.
        var zBox = new PackingContainerSpec(1, 40m, 25m, 20m);
        var zUpright = new[] { new PackingItemSpec(1, 15m, 10m, 20m, 10, ItemOrientations.UprightOnly) };
        var zUprightRes = FastEbAfitPacker.Pack(in zBox, zUpright);
        Assert.True(zUprightRes.PackedItems.Count >= 6, $"Expected >= 6 upright items via Z-split, got {zUprightRes.PackedItems.Count}.");
        Assert.All(zUprightRes.PackedItems, p => Assert.Equal(20m, p.PackDimY));
        Assert.Equal(zUprightRes.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in zBox, zUpright).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in zBox, zUpright, zUprightRes.PackedItems);

        // Same setup with Fixed: no 90-degree rotation allowed -> exactly 2x2x1 = 4 items
        var zFixed = new[] { new PackingItemSpec(1, 15m, 10m, 20m, 10, ItemOrientations.Fixed) };
        var zFixedRes = FastEbAfitPacker.Pack(in zBox, zFixed);
        Assert.Equal(4, zFixedRes.PackedItems.Count);
        Assert.All(zFixedRes.PackedItems, p => Assert.Equal((15m, 20m, 10m), (p.PackDimX, p.PackDimY, p.PackDimZ)));
        Assert.Equal(4, FastEbAfitPacker.PackCountOnly(in zBox, zFixed).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in zBox, zFixed, zFixedRes.PackedItems);

        // X-cut guillotine split with UprightOnly where remL (10) >= minDx (10) and remL < minDy (18)
        // Container 35x50x18, item 25x10x18 (UprightOnly):
        // Single grid fits max 6 (3x2); 2-block X-split (25 + 10) fits 5 + 2 = 7 upright items.
        var xBox = new PackingContainerSpec(2, 35m, 50m, 18m);
        var xUpright = new[] { new PackingItemSpec(2, 25m, 10m, 18m, 10, ItemOrientations.UprightOnly) };
        var xUprightRes = FastEbAfitPacker.Pack(in xBox, xUpright);
        Assert.True(xUprightRes.PackedItems.Count >= 7, $"Expected >= 7 upright items via X-split, got {xUprightRes.PackedItems.Count}.");
        Assert.All(xUprightRes.PackedItems, p => Assert.Equal(18m, p.PackDimY));
        Assert.Equal(xUprightRes.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in xBox, xUpright).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in xBox, xUpright, xUprightRes.PackedItems);

        // Y-cut guillotine split with custom 2-flag mask where minDy (15) < max allowed Y (25)
        // Container 10x30x40, item 10x15x25 with Dim1X_Dim2Z_Dim3Y | Dim1X_Dim3Z_Dim2Y:
        // Allowed (X,Y,Z): (10,25,15) and (10,15,25). Single grid fits max 2; 2-block Y-split (25 + 15) fits 2 + 1 = 3.
        const ItemOrientations ySplitMask = ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim1X_Dim3Z_Dim2Y;
        var yBox = new PackingContainerSpec(4, 10m, 30m, 40m);
        var yItems = new[] { new PackingItemSpec(4, 10m, 15m, 25m, 5, ySplitMask) };
        var yRes = FastEbAfitPacker.Pack(in yBox, yItems);
        Assert.True(yRes.PackedItems.Count >= 3, $"Expected >= 3 items via constrained Y-split, got {yRes.PackedItems.Count}.");
        Assert.Equal(yRes.Summary.PackedCount, FastEbAfitPacker.PackCountOnly(in yBox, yItems).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in yBox, yItems, yRes.PackedItems);

        // Two specs with identical sorted dims (30,20,10,Fixed) + (20,30,10,Fixed) MUST NOT be merged into homogeneous fast-path.
        // In 50x30x10: both fit side-by-side in their respective Fixed orientations (30x20 + 20x30 along X).
        var pairBox = new PackingContainerSpec(3, 50m, 30m, 10m);
        var pairItems = new[]
        {
            new PackingItemSpec(1, 30m, 20m, 10m, 1, ItemOrientations.Fixed),
            new PackingItemSpec(2, 20m, 30m, 10m, 1, ItemOrientations.Fixed)
        };
        var pairRes = FastEbAfitPacker.Pack(in pairBox, pairItems);
        Assert.True(pairRes.Summary.IsCompletePack);
        Assert.Equal(2, pairRes.PackedItems.Count);
        var p1 = pairRes.PackedItems.Single(p => p.Id == 1);
        var p2 = pairRes.PackedItems.Single(p => p.Id == 2);
        Assert.Equal((30m, 10m, 20m), (p1.PackDimX, p1.PackDimY, p1.PackDimZ));
        Assert.Equal((20m, 10m, 30m), (p2.PackDimX, p2.PackDimY, p2.PackDimZ));
        Assert.Equal(2, FastEbAfitPacker.PackCountOnly(in pairBox, pairItems).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in pairBox, pairItems, pairRes.PackedItems);
    }

    [Fact]
    public void SameDimensions_DifferentAllowedOrientations_NeverMergedInUniqueTypeGrouping()
    {
        // Container 20x30x30:
        // (30,20,10,Fixed) cannot fit (Dim1=30 > Length=20) -> must pack 0
        // (30,20,10,UprightOnly) fits via 90-deg yaw (20,10,30) -> must pack 1
        // (30,20,10,All) fits upright or standing -> packs cleanly
        var box = new PackingContainerSpec(1, 20m, 30m, 30m);

        // Subtest A: distinct IDs
        var distinctIdItems = new[]
        {
            new PackingItemSpec(1, 30m, 20m, 10m, 1, ItemOrientations.Fixed),
            new PackingItemSpec(2, 30m, 20m, 10m, 1, ItemOrientations.UprightOnly),
            new PackingItemSpec(3, 30m, 20m, 10m, 2, ItemOrientations.All)
        };
        var placementsA = new PackedItemPlacement[4];
        var countsA = new int[3];
        var summaryA = FastEbAfitPacker.Pack(in box, distinctIdItems, placementsA, countsA, out int writtenA);
        var countOnlyA = FastEbAfitPacker.PackCountOnly(in box, distinctIdItems);

        Assert.Equal(0, countsA[0]);
        Assert.Equal(1, countsA[1]);
        Assert.Equal(2, countsA[2]);
        Assert.Equal(3, writtenA);
        Assert.Equal(summaryA.PackedCount, countOnlyA.PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in box, distinctIdItems, placementsA.AsSpan(0, writtenA).ToArray());

        // Subtest B: IDENTICAL IDs AND IDENTICAL DIMENSIONS, DIFFERENT AllowedOrientations
        var sameIdItems = new[]
        {
            new PackingItemSpec(7, 30m, 20m, 10m, 1, ItemOrientations.Fixed),
            new PackingItemSpec(7, 30m, 20m, 10m, 1, ItemOrientations.UprightOnly),
            new PackingItemSpec(7, 30m, 20m, 10m, 2, ItemOrientations.All)
        };
        var placementsB = new PackedItemPlacement[4];
        var countsB = new int[3];
        var summaryB = FastEbAfitPacker.Pack(in box, sameIdItems, placementsB, countsB, out int writtenB);
        var countOnlyB = FastEbAfitPacker.PackCountOnly(in box, sameIdItems);

        Assert.Equal(0, countsB[0]);
        Assert.Equal(1, countsB[1]);
        Assert.Equal(2, countsB[2]);
        Assert.Equal(3, writtenB);
        Assert.Equal(summaryB.PackedCount, countOnlyB.PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in box, sameIdItems, placementsB.AsSpan(0, writtenB).ToArray());

        // Subtest C: Container where all 3 fit together (35x30x30) with same ID
        var roomy = new PackingContainerSpec(2, 35m, 30m, 30m);
        var resC = FastEbAfitPacker.Pack(in roomy, sameIdItems);
        Assert.True(resC.Summary.IsCompletePack);
        Assert.Equal(4, resC.PackedItems.Count);
        GeometryTestAssertions.AssertGeometricallyValid(in roomy, sameIdItems, resC.PackedItems);
    }

    [Fact]
    public void CubicContainer_MixedHeightConstrainedItems_DisablesVariantDeduplicationForFullPack()
    {
        var cube = new PackingContainerSpec(1, 40m, 40m, 40m);

        // X-slicing required for 100% fill: heights (25+15) and (30+10) are incompatible for Y-layering alone
        foreach (var constraint in new[] { ItemOrientations.Fixed, ItemOrientations.UprightOnly })
        {
            var xSliceItems = new[]
            {
                new PackingItemSpec(1, 20m, 40m, 25m, 1, constraint),
                new PackingItemSpec(2, 20m, 40m, 15m, 1, constraint),
                new PackingItemSpec(3, 20m, 40m, 30m, 1, constraint),
                new PackingItemSpec(4, 20m, 40m, 10m, 1, constraint)
            };

            var resX = FastEbAfitPacker.Pack(in cube, xSliceItems);
            var countOnlyX = FastEbAfitPacker.PackCountOnly(in cube, xSliceItems);
            Assert.True(resX.Summary.IsCompletePack, $"Cubic X-slice failed 100% fill for {constraint}.");
            Assert.Equal(4, resX.PackedItems.Count);
            Assert.Equal(100m, resX.Summary.PercentContainerVolumePacked);
            Assert.Equal(4, countOnlyX.PackedCount);
            GeometryTestAssertions.AssertGeometricallyValid(in cube, xSliceItems, resX.PackedItems);

            // Z-slicing required for 100% fill
            var zSliceItems = new[]
            {
                new PackingItemSpec(1, 40m, 20m, 25m, 1, constraint),
                new PackingItemSpec(2, 40m, 20m, 15m, 1, constraint),
                new PackingItemSpec(3, 40m, 20m, 30m, 1, constraint),
                new PackingItemSpec(4, 40m, 20m, 10m, 1, constraint)
            };

            var resZ = FastEbAfitPacker.Pack(in cube, zSliceItems);
            var countOnlyZ = FastEbAfitPacker.PackCountOnly(in cube, zSliceItems);
            Assert.True(resZ.Summary.IsCompletePack, $"Cubic Z-slice failed 100% fill for {constraint}.");
            Assert.Equal(4, resZ.PackedItems.Count);
            Assert.Equal(100m, resZ.Summary.PercentContainerVolumePacked);
            Assert.Equal(4, countOnlyZ.PackedCount);
            GeometryTestAssertions.AssertGeometricallyValid(in cube, zSliceItems, resZ.PackedItems);
        }
    }

    [Fact]
    public void HighPrecisionDecimalFallback_OverSixDecimalPlaces_RespectsUprightAndFixedConstraints()
    {
        var container = new PackingContainerSpec(1, 30.0000005m, 20.0000005m, 10.0000005m);
        var items = new[]
        {
            new PackingItemSpec(1, 15.0000001m, 10.0000001m, 5.0000001m, 4, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 10.0000001m, 10.0000001m, 15.0000001m, 2, ItemOrientations.UprightOnly), // Height 15.0000001 > 10.0000005
            new PackingItemSpec(3, 10.0000001m, 20.0000001m, 5.0000001m, 1, ItemOrientations.Fixed)
        };

        var placements = new PackedItemPlacement[7];
        var packedPerSpec = new int[3];
        var summary = FastEbAfitPacker.Pack(in container, items, placements, packedPerSpec, out int written);
        var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);

        Assert.False(summary.IsCompletePack);
        Assert.Equal(0, packedPerSpec[1]); // Tall UprightOnly item must be rejected
        Assert.Equal(5, written);          // All 4 of spec 0 + 1 of spec 2 fit
        Assert.Equal(4, packedPerSpec[0]);
        Assert.Equal(1, packedPerSpec[2]);
        Assert.Equal(summary.PackedCount, countOnly.PackedCount);
        Assert.Equal(summary.PackedVolume, countOnly.PackedVolume);

        var packedSlice = placements.AsSpan(0, written).ToArray();
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, packedSlice);

        // Exact zero-tolerance bounds check for high-precision decimals
        foreach (var p in packedSlice)
        {
            Assert.True(p.CoordX >= 0m && p.CoordX + p.PackDimX <= container.Length);
            Assert.True(p.CoordY >= 0m && p.CoordY + p.PackDimY <= container.Height);
            Assert.True(p.CoordZ >= 0m && p.CoordZ + p.PackDimZ <= container.Width);
        }

        // Yaw boundary in decimal fallback: Fixed rejects, UprightOnly packs both
        var yawContainer = new PackingContainerSpec(2, 15.0000005m, 25.0000005m, 10.0000005m);
        var fixedDecimal = new[] { new PackingItemSpec(1, 20.0000001m, 10.0000001m, 5.0000001m, 2, ItemOrientations.Fixed) };
        var uprightDecimal = new[] { new PackingItemSpec(1, 20.0000001m, 10.0000001m, 5.0000001m, 2, ItemOrientations.UprightOnly) };

        Assert.Empty(FastEbAfitPacker.Pack(in yawContainer, fixedDecimal).PackedItems);
        Assert.Equal(0, FastEbAfitPacker.PackCountOnly(in yawContainer, fixedDecimal).PackedCount);

        var uprightDecimalRes = FastEbAfitPacker.Pack(in yawContainer, uprightDecimal);
        Assert.True(uprightDecimalRes.Summary.IsCompletePack);
        Assert.Equal(2, uprightDecimalRes.PackedItems.Count);
        Assert.All(uprightDecimalRes.PackedItems, p => Assert.Equal((10.0000001m, 5.0000001m, 20.0000001m), (p.PackDimX, p.PackDimY, p.PackDimZ)));
        GeometryTestAssertions.AssertGeometricallyValid(in yawContainer, uprightDecimal, uprightDecimalRes.PackedItems);

        // Cubic decimal fallback with X-slicing across all 6 single flags (verifies decimal variant mapping & no cube dedup)
        var decCube = new PackingContainerSpec(3, 40.0000004m, 40.0000004m, 40.0000004m);
        (decimal Rx, decimal Ry, decimal Rz)[] decExtents =
        [
            (20.0000001m, 25.0000001m, 40.0000001m),
            (20.0000001m, 15.0000001m, 40.0000001m),
            (20.0000001m, 30.0000001m, 40.0000001m),
            (20.0000001m, 10.0000001m, 40.0000001m)
        ];
        foreach (var flag in SingleFlags)
        {
            var decItems = new PackingItemSpec[decExtents.Length];
            for (int i = 0; i < decExtents.Length; i++)
            {
                var (d1, d2, d3) = MakeDimsForRealWorldExtents(flag, decExtents[i].Rx, decExtents[i].Ry, decExtents[i].Rz);
                decItems[i] = new PackingItemSpec(i + 1, d1, d2, d3, 1, flag);
            }

            var decRes = FastEbAfitPacker.Pack(in decCube, decItems);
            Assert.True(decRes.Summary.IsCompletePack, $"Decimal fallback cubic X-slice failed for flag={flag}.");
            Assert.Equal(4, decRes.PackedItems.Count);
            Assert.Equal(4, FastEbAfitPacker.PackCountOnly(in decCube, decItems).PackedCount);
            GeometryTestAssertions.AssertGeometricallyValid(in decCube, decItems, decRes.PackedItems);
        }

        // Same high-precision dimensions with different AllowedOrientations + None in decimal fallback
        var decMixedMaskItems = new[]
        {
            new PackingItemSpec(1, 20.0000001m, 10.0000001m, 5.0000001m, 1, ItemOrientations.Fixed),       // Cannot fit in 15x25x10
            new PackingItemSpec(2, 20.0000001m, 10.0000001m, 5.0000001m, 1, ItemOrientations.UprightOnly), // Fits via yaw
            new PackingItemSpec(3, 20.0000001m, 10.0000001m, 5.0000001m, 1, ItemOrientations.None)         // Never packs
        };
        var decMixedCounts = new int[3];
        var decMixedPlacements = new PackedItemPlacement[3];
        var decMixedSummary = FastEbAfitPacker.Pack(in yawContainer, decMixedMaskItems, decMixedPlacements, decMixedCounts, out int decMixedWritten);
        Assert.Equal(0, decMixedCounts[0]);
        Assert.Equal(1, decMixedCounts[1]);
        Assert.Equal(0, decMixedCounts[2]);
        Assert.Equal(1, decMixedWritten);
        Assert.Equal(1, decMixedSummary.PackedCount);
        Assert.Equal(1, FastEbAfitPacker.PackCountOnly(in yawContainer, decMixedMaskItems).PackedCount);
        GeometryTestAssertions.AssertGeometricallyValid(in yawContainer, decMixedMaskItems, decMixedPlacements.AsSpan(0, decMixedWritten).ToArray());
    }

    [Fact]
    public void ConstrainedSpanApi_ZeroHeapAllocation_AcrossSingleHomogeneousGeneralAndOver64Types()
    {
        // 1. Single-item constrained
        VerifyZeroAllocScenario(
            new PackingContainerSpec(1, 25m, 45m, 35m),
            [new PackingItemSpec(1, 40m, 20m, 30m, 1, ItemOrientations.UprightOnly)]);

        // 2. Homogeneous + guillotine split constrained
        VerifyZeroAllocScenario(
            new PackingContainerSpec(2, 40m, 25m, 20m),
            [new PackingItemSpec(1, 15m, 10m, 20m, 10, ItemOrientations.UprightOnly)]);

        VerifyZeroAllocScenario(
            new PackingContainerSpec(3, 40m, 25m, 20m),
            [new PackingItemSpec(1, 15m, 10m, 20m, 10, ItemOrientations.Fixed)]);

        // 3. General mixed <= 64 types (UprightOnly, Fixed, custom masks, All, None)
        VerifyZeroAllocScenario(
            new PackingContainerSpec(4, 70m, 50m, 60m),
            [
                new PackingItemSpec(1, 22m, 14m, 18m, 6, ItemOrientations.UprightOnly),
                new PackingItemSpec(2, 18m, 12m, 15m, 6, ItemOrientations.Fixed),
                new PackingItemSpec(3, 15m, 10m, 20m, 8, ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim3X_Dim2Z_Dim1Y),
                new PackingItemSpec(4, 16m, 11m, 9m, 8, ItemOrientations.All),
                new PackingItemSpec(5, 10m, 10m, 10m, 2, ItemOrientations.None)
            ]);

        // 4. > 64 unique types (80 constrained unique types exercising non-bitmask fallback path)
        var over64Container = new PackingContainerSpec(5, 120m, 80m, 100m);
        var over64Items = new PackingItemSpec[80];
        var rng = new Random(9912);
        ItemOrientations[] palette =
        [
            ItemOrientations.UprightOnly,
            ItemOrientations.Fixed,
            ItemOrientations.All,
            ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim3X_Dim2Z_Dim1Y,
            ItemOrientations.Dim2X_Dim1Z_Dim3Y | ItemOrientations.Dim2X_Dim3Z_Dim1Y | ItemOrientations.Dim3X_Dim1Z_Dim2Y
        ];

        for (int i = 0; i < 80; i++)
        {
            decimal d1 = 10m + i * 0.21m;
            decimal d2 = 8m + (i % 13) * 0.37m;
            decimal d3 = 6m + rng.Next(1, 7) * 0.43m;
            int qty = (i % 3) + 1;
            over64Items[i] = new PackingItemSpec(i + 1, d1, d2, d3, qty, palette[i % palette.Length]);
        }

        VerifyZeroAllocScenario(over64Container, over64Items);
    }

    private static void VerifyZeroAllocScenario(PackingContainerSpec container, PackingItemSpec[] items)
    {
        int totalUnits = items.Sum(i => Math.Max(0, i.Quantity));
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
        Assert.Equal(summary.IsCompletePack, countSummary.IsCompletePack);
        Assert.Equal(summary.PackedVolume, countSummary.PackedVolume);
        Assert.Equal(summary.PackedCount, packedPerSpec.Sum());
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, placements.AsSpan(0, written).ToArray());
    }

    [Fact]
    public void MultiContainer_BulkOptimization_PassAPassBAndSameDimSeparation_RespectOrientations()
    {
        // Pass A (weight-limited): 100 units of (15, 10, 25, W=0.5, UprightOnly), cap 10kg -> 20 units/box.
        // SmallFlat (50x40x20) only fits lying down -> MUST be skipped in favor of MediumTall (45x35x50).
        var passATemplates = new List<ContainerTemplate>
        {
            new(1, "SmallFlat", 50m, 40m, 20m),
            new(2, "MediumTall", 45m, 35m, 50m),
            new(3, "HugeTall", 80m, 60m, 60m)
        };
        var passAItems = new List<WeightedItemSpec>
        {
            new(1, 15m, 10m, 25m, Weight: 0.5m, Quantity: 100, AllowedOrientations: ItemOrientations.UprightOnly)
        };
        var passARes = MultiContainerPacker.Pack(passAItems, passATemplates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 10m,
            EnableBulkOptimization = true
        });

        Assert.True(passARes.IsSuccessful);
        Assert.Equal(5, passARes.Containers.Count);
        Assert.All(passARes.Containers, c =>
        {
            Assert.False(c.IsOversized);
            Assert.Equal("MediumTall", c.Template!.Name);
            Assert.Equal(20, c.Placements.Count);
            Assert.All(c.Placements, p => Assert.Equal(25m, p.PackDimY));
        });
        GeometryTestAssertions.AssertMultiContainerValid(passAItems, passARes, globalMaxWeight: 10m);

        // Pass B (volume-limited): 100 units of (20, 10, 30, W=0.1, Fixed), high weight cap.
        // FlatWide (60x60x25) fails upright; RotatedTall (30x60x30) fits only 6 Fixed; FixedFriendly (60x30x30) fits 9 Fixed!
        var passBTemplates = new List<ContainerTemplate>
        {
            new(10, "FlatWide", 60m, 60m, 25m),
            new(11, "RotatedTall", 30m, 60m, 30m),
            new(12, "FixedFriendly", 60m, 30m, 30m)
        };
        var passBItems = new List<WeightedItemSpec>
        {
            new(2, 20m, 10m, 30m, Weight: 0.1m, Quantity: 100, AllowedOrientations: ItemOrientations.Fixed)
        };
        var passBRes = MultiContainerPacker.Pack(passBItems, passBTemplates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 500m,
            EnableBulkOptimization = true
        });

        Assert.True(passBRes.IsSuccessful);
        Assert.Equal(12, passBRes.Containers.Count); // ceil(100 / 9) = 12
        Assert.Equal(11, passBRes.Containers.Count(c => c.Template!.Name == "FixedFriendly" && c.Placements.Count == 9));
        Assert.All(passBRes.Containers, c =>
        {
            Assert.False(c.IsOversized);
            Assert.NotEqual("FlatWide", c.Template!.Name);
            Assert.All(c.Placements, p => Assert.Equal((20m, 30m, 10m), (p.PackDimX, p.PackDimY, p.PackDimZ)));
        });
        GeometryTestAssertions.AssertMultiContainerValid(passBItems, passBRes, globalMaxWeight: 500m);

        // Same-dim, same-weight, DIFFERENT AllowedOrientations must NEVER merge in TryAnalyzeBulk
        var flatOnlyTemplates = new List<ContainerTemplate>
        {
            new(20, "FlatOnly", 50m, 40m, 20m)
        };
        var mixedOrientBulk = new List<WeightedItemSpec>
        {
            new(1, 15m, 10m, 25m, Weight: 0.5m, Quantity: 60, AllowedOrientations: ItemOrientations.All),
            new(1, 15m, 10m, 25m, Weight: 0.5m, Quantity: 10, AllowedOrientations: ItemOrientations.UprightOnly)
        };
        var sepRes = MultiContainerPacker.Pack(mixedOrientBulk, flatOnlyTemplates, new MultiContainerOptions
        {
            EnableBulkOptimization = true,
            BulkMinimumQuantity = 50,
            BulkDominanceRatio = 0.8m
        });

        Assert.True(sepRes.IsSuccessful);
        Assert.Equal(10, sepRes.Containers.Count(c => c.IsOversized));
        Assert.All(sepRes.Containers.Where(c => c.IsOversized), c => Assert.Equal(25m, c.Height));
        Assert.All(sepRes.Containers.Where(c => !c.IsOversized), c => Assert.Equal("FlatOnly", c.Template!.Name));
        GeometryTestAssertions.AssertMultiContainerValid(mixedOrientBulk, sepRes);
    }

    [Fact]
    public void MultiContainer_OversizeDetectionAndLegalOversizeOrientation_RespectConstraints()
    {
        var templates = new List<ContainerTemplate>
        {
            new(1, "FlatBox", 60m, 50m, 25m),
            new(2, "NarrowBox", 40m, 30m, 30m)
        };

        var items = new List<WeightedItemSpec>
        {
            new(1, 20m, 15m, 45m, Weight: 3m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly),
            new(2, 15m, 25m, 45m, Weight: 3m, Quantity: 1, AllowedOrientations: ItemOrientations.Fixed),
            new(3, 15m, 25m, 45m, Weight: 3m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly),
            new(4, 20m, 15m, 45m, Weight: 3m, Quantity: 1, AllowedOrientations: ItemOrientations.All)
        };

        var res = MultiContainerPacker.Pack(items, templates);

        Assert.True(res.IsSuccessful);
        Assert.Equal(4, res.Containers.Count);
        Assert.Equal(3, res.Containers.Count(c => c.IsOversized));
        Assert.Equal(1, res.Containers.Count(c => !c.IsOversized));

        var c1 = res.Containers.Single(c => c.Placements.Any(p => p.Id == 1));
        Assert.True(c1.IsOversized);
        Assert.Equal((20m, 15m, 45m), (c1.Length, c1.Width, c1.Height));

        var c2 = res.Containers.Single(c => c.Placements.Any(p => p.Id == 2));
        Assert.True(c2.IsOversized);
        Assert.Equal((15m, 25m, 45m), (c2.Length, c2.Width, c2.Height)); // Fixed must NOT swap Dim1 and Dim2

        var c3 = res.Containers.Single(c => c.Placements.Any(p => p.Id == 3));
        Assert.True(c3.IsOversized);
        Assert.Equal((25m, 15m, 45m), (c3.Length, c3.Width, c3.Height)); // UprightOnly tie-breaks max X

        var c4 = res.Containers.Single(c => c.Placements.Any(p => p.Id == 4));
        Assert.False(c4.IsOversized);
        Assert.Equal("FlatBox", c4.Template!.Name);

        GeometryTestAssertions.AssertMultiContainerValid(items, res);
    }

    [Fact]
    public void MultiContainer_WeightTrimmedDownsizing_DoesNotDownsizeIntoIllegalRotationTemplate()
    {
        var templates = new List<ContainerTemplate>
        {
            new(1, "SmallFlat", 30m, 25m, 15m),   // 11,250 cm3: fits 2 lying down, CANNOT fit Dim3=22 upright!
            new(2, "MediumTall", 30m, 25m, 25m),  // 18,750 cm3: fits 2 upright
            new(3, "LargeTall", 70m, 50m, 50m)    // 175,000 cm3: trimmed to 2 by 22kg weight cap
        };

        var items = new List<WeightedItemSpec>
        {
            new(1, 14m, 20m, 22m, Weight: 10m, Quantity: 3, AllowedOrientations: ItemOrientations.UprightOnly)
        };

        var res = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 22m,
            EnableBulkOptimization = false,
            DownsizeWeightTrimmedContainers = true
        });

        Assert.True(res.IsSuccessful);
        Assert.Equal(2, res.Containers.Count);
        Assert.All(res.Containers, c =>
        {
            Assert.False(c.IsOversized);
            Assert.Equal("MediumTall", c.Template!.Name);
            Assert.True(c.TotalWeight <= 22m);
            Assert.All(c.Placements, p => Assert.Equal(22m, p.PackDimY));
        });
        GeometryTestAssertions.AssertMultiContainerValid(items, res, globalMaxWeight: 22m);
    }

    [Fact]
    public void MultiContainer_IdenticalTailReuse_MixedAllAndUprightOnly_NeverClonesLyingDownPlacements()
    {
        var templates = new List<ContainerTemplate>
        {
            new(1, "FlatBox", 60m, 40m, 22m),
            new(2, "TallBox", 60m, 40m, 35m)
        };

        // Identical Id, dimensions, and weight — differing ONLY in AllowedOrientations.
        // Leading 4 All units pack lying down in FlatBox (hitting 16kg cap), leaving an all-identical tail
        // of 20 UprightOnly units: AllPlacementsMatch MUST NOT clone FlatBox's lying-down placements!
        var tailTrapItems = new List<WeightedItemSpec>
        {
            new(2, 20m, 15m, 25m, Weight: 4m, Quantity: 4, AllowedOrientations: ItemOrientations.All),
            new(2, 20m, 15m, 25m, Weight: 4m, Quantity: 20, AllowedOrientations: ItemOrientations.UprightOnly)
        };

        var resTrap = MultiContainerPacker.Pack(tailTrapItems, templates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 16m,
            EnableBulkOptimization = false,
            MaxContainers = 50
        });

        Assert.True(resTrap.IsSuccessful);
        Assert.Equal(6, resTrap.Containers.Count);
        Assert.Single(resTrap.Containers, c => c.Template!.Name == "FlatBox");
        Assert.Equal(5, resTrap.Containers.Count(c => c.Template!.Name == "TallBox"));
        GeometryTestAssertions.AssertMultiContainerValid(tailTrapItems, resTrap, globalMaxWeight: 16m);

        // Mixed front item + identical Id/dims/weight All and UprightOnly items
        var mixedTailItems = new List<WeightedItemSpec>
        {
            new(1, 50m, 35m, 20m, Weight: 10m, Quantity: 1, AllowedOrientations: ItemOrientations.All),
            new(2, 20m, 15m, 25m, Weight: 4m, Quantity: 24, AllowedOrientations: ItemOrientations.All),
            new(2, 20m, 15m, 25m, Weight: 4m, Quantity: 24, AllowedOrientations: ItemOrientations.UprightOnly)
        };

        var resMixed = MultiContainerPacker.Pack(mixedTailItems, templates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 20m,
            EnableBulkOptimization = false,
            MaxContainers = 50
        });

        Assert.True(resMixed.IsSuccessful);
        GeometryTestAssertions.AssertMultiContainerValid(mixedTailItems, resMixed, globalMaxWeight: 20m);

        // Single-container fast path (TryPackSingleContainer): must skip FlatBox and choose TallBox
        var singleOrderTemplates = new List<ContainerTemplate>
        {
            new(1, "FlatBox", 60m, 40m, 22m), // Vol 52,800 (smaller, sorted dims fit, upright does NOT)
            new(2, "TallBox", 50m, 35m, 35m)  // Vol 61,250 (fits upright)
        };
        var singleOrderItems = new List<WeightedItemSpec>
        {
            new(1, 20m, 15m, 25m, Weight: 2m, Quantity: 1, AllowedOrientations: ItemOrientations.UprightOnly),
            new(2, 15m, 10m, 10m, Weight: 1m, Quantity: 1, AllowedOrientations: ItemOrientations.All)
        };
        var singleOrderRes = MultiContainerPacker.Pack(singleOrderItems, singleOrderTemplates);
        Assert.True(singleOrderRes.IsSuccessful);
        var singleC = Assert.Single(singleOrderRes.Containers);
        Assert.Equal("TallBox", singleC.Template!.Name);
        GeometryTestAssertions.AssertMultiContainerValid(singleOrderItems, singleOrderRes);

        // Pure UprightOnly identical tail reuse
        var pureUprightTail = new List<WeightedItemSpec>
        {
            new(1, 45m, 35m, 25m, Weight: 12m, Quantity: 2, AllowedOrientations: ItemOrientations.UprightOnly),
            new(2, 20m, 15m, 25m, Weight: 4m, Quantity: 60, AllowedOrientations: ItemOrientations.UprightOnly)
        };
        var resPure = MultiContainerPacker.Pack(pureUprightTail, templates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 20m,
            EnableBulkOptimization = false,
            MaxContainers = 50
        });

        Assert.True(resPure.IsSuccessful);
        Assert.All(resPure.Containers, c => Assert.Equal("TallBox", c.Template!.Name));
        Assert.All(resPure.Containers.SelectMany(c => c.Placements), p => Assert.Equal(25m, p.PackDimY));
        GeometryTestAssertions.AssertMultiContainerValid(pureUprightTail, resPure, globalMaxWeight: 20m);
    }

    [Fact]
    public void RandomizedDifferentialFuzz_SingleContainer_120Trials_ValidParityAndDeterministic()
    {
        var rng = new Random(20261220);

        for (int trial = 0; trial < 120; trial++)
        {
            PackingContainerSpec container = CreateRandomContainer(rng, trial);

            int typeCount = rng.Next(1, 9);
            var items = new PackingItemSpec[typeCount];
            for (int t = 0; t < typeCount; t++)
            {
                decimal d1, d2, d3;
                int id;
                if (t > 0 && rng.Next(5) == 0)
                {
                    // Deliberately create duplicate dims (and sometimes same Id) with a different orientation mask
                    var prev = items[t - 1];
                    d1 = prev.Dim1;
                    d2 = prev.Dim2;
                    d3 = prev.Dim3;
                    id = rng.Next(2) == 0 ? prev.Id : t + 1;
                }
                else
                {
                    d1 = Math.Round((decimal)(3 + rng.NextDouble() * 40), 2);
                    d2 = Math.Round((decimal)(2 + rng.NextDouble() * 35), 2);
                    d3 = Math.Round((decimal)(2 + rng.NextDouble() * 30), 2);
                    id = t + 1;
                }

                int qty = rng.Next(1, 8);
                ItemOrientations allowed = NextRandomOrientationMask(rng, allowNone: true);
                items[t] = new PackingItemSpec(id, d1, d2, d3, qty, allowed);
            }

            var res1 = FastEbAfitPacker.Pack(in container, items);
            var res2 = FastEbAfitPacker.Pack(in container, items);
            var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);

            // Geometric + rotation validity
            GeometryTestAssertions.AssertGeometricallyValid(in container, items, res1.PackedItems);

            // Accounting
            int totalRequested = items.Sum(i => i.Quantity);
            Assert.Equal(totalRequested, res1.Summary.TotalItemCount);
            Assert.Equal(res1.Summary.PackedCount, res1.PackedItems.Count);
            Assert.Equal(res1.Summary.UnpackedCount, res1.UnpackedItems.Count);
            Assert.Equal(totalRequested, res1.PackedItems.Count + res1.UnpackedItems.Count);

            // PackCountOnly exact parity
            Assert.Equal(res1.Summary.PackedCount, countOnly.PackedCount);
            Assert.Equal(res1.Summary.UnpackedCount, countOnly.UnpackedCount);
            Assert.Equal(res1.Summary.IsCompletePack, countOnly.IsCompletePack);
            Assert.Equal(res1.Summary.PackedVolume, countOnly.PackedVolume);

            // Strict determinism
            Assert.Equal(res1.Summary, res2.Summary);
            Assert.Equal(res1.PackedItems, res2.PackedItems);
        }
    }

    [Fact]
    public void RandomizedDifferentialFuzz_MultiContainer_60Trials_BulkOnAndOff_AllInvariantsHold()
    {
        var rng = new Random(20261221);

        for (int trial = 0; trial < 60; trial++)
        {
            int templateCount = rng.Next(2, 7);
            var templates = new List<ContainerTemplate>(templateCount);
            for (int t = 0; t < templateCount; t++)
            {
                decimal len = Math.Round((decimal)(25 + rng.NextDouble() * 85), 2);
                decimal wid = Math.Round((decimal)(20 + rng.NextDouble() * 65), 2);
                decimal hgt = Math.Round((decimal)(15 + rng.NextDouble() * 75), 2);
                decimal? tMaxWeight = rng.Next(3) == 0 ? null : Math.Round((decimal)(8 + rng.NextDouble() * 45), 2);
                templates.Add(new ContainerTemplate(t + 1, $"T{t + 1}", len, wid, hgt, tMaxWeight));
            }

            int typeCount = rng.Next(1, 7);
            var items = new List<WeightedItemSpec>(typeCount);
            bool hasNone = false;

            for (int i = 0; i < typeCount; i++)
            {
                decimal d1, d2, d3, weight;
                int id;
                if (i > 0 && rng.Next(5) == 0)
                {
                    var prev = items[i - 1];
                    d1 = prev.Dim1;
                    d2 = prev.Dim2;
                    d3 = prev.Dim3;
                    weight = rng.Next(2) == 0 ? prev.Weight : Math.Round((decimal)(0.3 + rng.NextDouble() * 10), 2);
                    id = rng.Next(2) == 0 ? prev.Id : i + 1;
                }
                else
                {
                    d1 = Math.Round((decimal)(4 + rng.NextDouble() * 34), 2);
                    d2 = Math.Round((decimal)(3 + rng.NextDouble() * 28), 2);
                    d3 = Math.Round((decimal)(3 + rng.NextDouble() * 26), 2);
                    weight = rng.Next(6) == 0 ? 0m : Math.Round((decimal)(0.2 + rng.NextDouble() * 12), 2);
                    id = i + 1;
                }

                int qty = (i == 0 && rng.Next(2) == 0) ? rng.Next(50, 90) : rng.Next(1, 10);
                ItemOrientations allowed = NextRandomOrientationMask(rng, allowNone: rng.Next(10) == 0);
                if ((allowed & ItemOrientations.All) == ItemOrientations.None)
                {
                    hasNone = true;
                }

                items.Add(new WeightedItemSpec(id, d1, d2, d3, weight, qty, allowed));
            }

            decimal? globalMaxWeight = rng.Next(2) == 0 ? null : Math.Round((decimal)(12 + rng.NextDouble() * 35), 2);
            int maxContainers = rng.Next(45, 130);

            var bulkOnOpts = new MultiContainerOptions
            {
                MaxContainers = maxContainers,
                MaxWeightPerContainer = globalMaxWeight,
                EnableBulkOptimization = true,
                BulkMinimumQuantity = 50,
                BulkDominanceRatio = 0.8m
            };
            var bulkOffOpts = bulkOnOpts with { EnableBulkOptimization = false };

            var resBulkOn = MultiContainerPacker.Pack(items, templates, bulkOnOpts);
            var resBulkOff = MultiContainerPacker.Pack(items, templates, bulkOffOpts);

            GeometryTestAssertions.AssertMultiContainerValid(items, resBulkOn, globalMaxWeight);
            GeometryTestAssertions.AssertMultiContainerValid(items, resBulkOff, globalMaxWeight);

            Assert.Equal(resBulkOn.TotalWeight, resBulkOff.TotalWeight);
            Assert.Equal(resBulkOn.TotalItemVolume, resBulkOff.TotalItemVolume);

            if (hasNone)
            {
                Assert.False(resBulkOn.IsSuccessful);
                Assert.False(resBulkOff.IsSuccessful);
            }
        }
    }

    private static PackingContainerSpec CreateRandomContainer(Random rng, int trial)
    {
        int shape = trial % 5;
        if (shape == 0)
        {
            // Cube
            decimal s = Math.Round((decimal)(25 + rng.NextDouble() * 65), 2);
            return new PackingContainerSpec(trial + 1, s, s, s);
        }

        if (shape == 1)
        {
            // Square base prism (L == W)
            decimal s = Math.Round((decimal)(25 + rng.NextDouble() * 65), 2);
            decimal h = Math.Round((decimal)(20 + rng.NextDouble() * 75), 2);
            return new PackingContainerSpec(trial + 1, s, s, h);
        }

        if (shape == 2)
        {
            // Square side prism (W == H)
            decimal l = Math.Round((decimal)(25 + rng.NextDouble() * 80), 2);
            decimal s = Math.Round((decimal)(20 + rng.NextDouble() * 65), 2);
            return new PackingContainerSpec(trial + 1, l, s, s);
        }

        decimal cL = Math.Round((decimal)(25 + rng.NextDouble() * 95), 2);
        decimal cW = Math.Round((decimal)(20 + rng.NextDouble() * 80), 2);
        decimal cH = Math.Round((decimal)(15 + rng.NextDouble() * 90), 2);
        return new PackingContainerSpec(trial + 1, cL, cW, cH);
    }

    private static ItemOrientations NextRandomOrientationMask(Random rng, bool allowNone)
    {
        int roll = rng.Next(12);
        return roll switch
        {
            0 or 1 => ItemOrientations.All,
            2 or 3 or 4 => ItemOrientations.UprightOnly,
            5 or 6 => ItemOrientations.Fixed,
            7 when allowNone => ItemOrientations.None,
            _ => (ItemOrientations)rng.Next(1, 63) // Random 1..5-bit subset of ItemOrientations.All (0x3F)
        };
    }
}
