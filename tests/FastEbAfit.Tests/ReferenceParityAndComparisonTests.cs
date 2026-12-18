#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CromulentBisgetti.ContainerPacking.Algorithms;
using CromulentBisgetti.ContainerPacking.Entities;
using FastEbAfit.CromulentBisgetti;
using Xunit;
using Xunit.Abstractions;

namespace FastEbAfit.Tests;

/// <summary>
/// Head-to-head differential, geometric-validity, allocation, and speed comparison tests
/// against the reference <see cref="EB_AFIT"/> implementation in CromulentBisgetti.ContainerPacking.
/// </summary>
public sealed class ReferenceParityAndComparisonTests
{
    private readonly ITestOutputHelper _output;

    public ReferenceParityAndComparisonTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static AlgorithmPackingResult RunReferenceEbAfit(Container container, IReadOnlyList<Item> items)
    {
        // CromulentBisgetti.EB_AFIT mutates Item instances during execution; clone inputs for clean comparison.
        var cloned = items.Select(i => new Item(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList();
        return new EB_AFIT().Run(new Container(container.ID, container.Length, container.Width, container.Height), cloned);
    }

    [Fact]
    public void CuratedMixedAndHomogeneousScenarios_MatchOrExceedReferenceEbAfit()
    {
        var scenarios = new List<(string Name, Container Box, List<Item> Items)>
        {
            ("MediumBox_15_Uniform", new Container(1, 70m, 40m, 60m), new List<Item> { new(101, 27m, 20m, 12m, 15) }),
            ("LargeBox_158_SmallUnits", new Container(2, 70m, 40m, 60m), new List<Item> { new(102, 19m, 8m, 12m, 158) }),
            ("Pallet_Mixed_5Types", new Container(3, 120m, 80m, 185m), new List<Item>
            {
                new(201, 24m, 16m, 7m, 3),
                new(202, 19m, 8m, 12m, 60),
                new(203, 66m, 42m, 43m, 2),
                new(204, 56m, 90m, 10m, 4),
                new(205, 103m, 47m, 12m, 7)
            }),
            ("PartialPack_Overflow", new Container(4, 50m, 40m, 30m), new List<Item>
            {
                new(301, 30m, 20m, 15m, 5),
                new(302, 25m, 20m, 10m, 8),
                new(303, 15m, 15m, 10m, 10)
            }),
            ("CubicContainer_Symmetric", new Container(5, 40m, 40m, 40m), new List<Item>
            {
                new(401, 20m, 15m, 10m, 12),
                new(402, 10m, 10m, 10m, 20)
            }),
            ("FractionalDimensions", new Container(6, 45.5m, 32.25m, 28.75m), new List<Item>
            {
                new(501, 15.1m, 10.5m, 9.2m, 8),
                new(502, 22.7m, 11.1m, 7.3m, 6)
            }),
            ("ThinPlatesAndRods", new Container(7, 100m, 50m, 40m), new List<Item>
            {
                new(601, 95m, 4m, 4m, 12),
                new(602, 48m, 45m, 1.5m, 14),
                new(603, 20m, 15m, 10m, 10)
            })
        };

        foreach (var (name, box, items) in scenarios)
        {
            var reference = RunReferenceEbAfit(box, items);
            var fast = FastEbAfitAdapter.Run(box, items);

            GeometryTestAssertions.AssertCromulentResultValid(box, items, fast);

            decimal refPackedVol = reference.PackedItems.Sum(i => i.Dim1 * i.Dim2 * i.Dim3);
            decimal fastPackedVol = fast.PackedItems.Sum(i => i.Dim1 * i.Dim2 * i.Dim3);

            Assert.True(
                fastPackedVol >= refPackedVol - 0.001m,
                $"[{name}] Fast packed volume ({fastPackedVol}) < Reference ({refPackedVol}).");

            var specContainer = new PackingContainerSpec(box.ID, box.Length, box.Width, box.Height);
            var specItems = items.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();
            var countOnly = FastEbAfitPacker.PackCountOnly(in specContainer, specItems);

            Assert.Equal(fast.PackedItems.Count, countOnly.PackedCount);
            Assert.Equal(fast.IsCompletePack, countOnly.IsCompletePack);
            Assert.True(Math.Abs(fastPackedVol - countOnly.PackedVolume) <= 0.001m);

            _output.WriteLine($"{name}: Ref={reference.PackedItems.Count} ({refPackedVol:F1}), Fast={fast.PackedItems.Count} ({fastPackedVol:F1})");
        }
    }

    [Fact]
    public void RandomizedDifferentialFuzz_150Trials_ValidAndNeverWorseThanReferenceEbAfit()
    {
        var rng = new Random(20261218);

        for (int trial = 0; trial < 150; trial++)
        {
            decimal cL = Math.Round((decimal)(25 + rng.NextDouble() * 115), 2);
            decimal cW = Math.Round((decimal)(20 + rng.NextDouble() * 90), 2);
            decimal cH = Math.Round((decimal)(15 + rng.NextDouble() * 125), 2);
            var container = new Container(trial + 1, cL, cW, cH);

            int typeCount = rng.Next(1, 8);
            var items = new List<Item>(typeCount);
            for (int t = 0; t < typeCount; t++)
            {
                decimal d1 = Math.Round((decimal)(3 + rng.NextDouble() * 45), 2);
                decimal d2 = Math.Round((decimal)(2 + rng.NextDouble() * 35), 2);
                decimal d3 = Math.Round((decimal)(1.5 + rng.NextDouble() * 25), 2);
                int qty = rng.Next(1, 8);
                items.Add(new Item(t + 1, d1, d2, d3, qty));
            }

            var reference = RunReferenceEbAfit(container, items);
            var fast = FastEbAfitAdapter.Run(container, items);

            GeometryTestAssertions.AssertCromulentResultValid(container, items, fast);

            decimal refVol = reference.PackedItems.Sum(i => i.Dim1 * i.Dim2 * i.Dim3);
            decimal fastVol = fast.PackedItems.Sum(i => i.Dim1 * i.Dim2 * i.Dim3);
            Assert.True(
                fastVol >= refVol - 0.001m,
                $"Trial {trial} ({cL}x{cW}x{cH}): Fast volume {fastVol} < Ref volume {refVol}");

            var cSpec = new PackingContainerSpec(container.ID, cL, cW, cH);
            var specs = items.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();
            var countOnly = FastEbAfitPacker.PackCountOnly(in cSpec, specs);
            Assert.Equal(fast.PackedItems.Count, countOnly.PackedCount);
            Assert.Equal(fast.IsCompletePack, countOnly.IsCompletePack);
        }
    }

    [Fact]
    public void HeadToHeadSpeedAndZeroAllocation_SignificantlyOutperformsReferenceEbAfit()
    {
        var box = new Container(1, 70m, 40m, 60m);
        var mixedItems = new List<Item>
        {
            new(1, 22m, 14m, 9m, 25),
            new(2, 18m, 12m, 8m, 30),
            new(3, 15m, 10m, 6m, 40),
            new(4, 28m, 19m, 11m, 12),
            new(5, 11m, 9m, 5m, 35)
        };

        var cSpec = new PackingContainerSpec(box.ID, box.Length, box.Width, box.Height);
        var specs = mixedItems.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();
        var placements = new PackedItemPlacement[specs.Sum(s => s.Quantity)];

        // Warmup past Tier-1 JIT
        for (int w = 0; w < 20; w++)
        {
            _ = FastEbAfitPacker.Pack(in cSpec, specs, placements, out _);
            _ = FastEbAfitPacker.PackCountOnly(in cSpec, specs);
        }
        _ = RunReferenceEbAfit(box, mixedItems);

        long allocBeforePack = GC.GetAllocatedBytesForCurrentThread();
        var packSummary = FastEbAfitPacker.Pack(in cSpec, specs, placements, out int written);
        long allocPack = GC.GetAllocatedBytesForCurrentThread() - allocBeforePack;

        long allocBeforeCount = GC.GetAllocatedBytesForCurrentThread();
        var countSummary = FastEbAfitPacker.PackCountOnly(in cSpec, specs);
        long allocCount = GC.GetAllocatedBytesForCurrentThread() - allocBeforeCount;

        Assert.Equal(0L, allocPack);
        Assert.Equal(0L, allocCount);
        Assert.Equal(packSummary.PackedCount, countSummary.PackedCount);
        Assert.Equal(written, packSummary.PackedCount);

        var swRef = Stopwatch.StartNew();
        var refRes = RunReferenceEbAfit(box, mixedItems);
        swRef.Stop();

        var swFast = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
        {
            _ = FastEbAfitPacker.Pack(in cSpec, specs, placements, out _);
        }
        swFast.Stop();

        double avgFastMs = swFast.Elapsed.TotalMilliseconds / 10.0;
        _output.WriteLine($"Mixed 142 items (5 types): Reference={swRef.Elapsed.TotalMilliseconds:F2}ms ({refRes.PackedItems.Count} packed), Fast.Pack={avgFastMs:F3}ms ({packSummary.PackedCount} packed, 0 B alloc)");

        Assert.True(packSummary.PackedVolume >= refRes.PackedItems.Sum(x => x.Volume) - 0.001m);
        Assert.True(avgFastMs < swRef.Elapsed.TotalMilliseconds, $"Expected Fast.Pack ({avgFastMs:F3}ms) to be faster than Reference ({swRef.Elapsed.TotalMilliseconds:F2}ms).");
    }
}
