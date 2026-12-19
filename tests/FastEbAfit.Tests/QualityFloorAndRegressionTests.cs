#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FastEbAfit.Tests;

/// <summary>
/// Authoritative v1.1.0 quality-floor, zero-allocation, non-aliasing, and edge-case regression suite.
/// Any optimization must meet or exceed every recorded v1.1.0 baseline floor with strict geometric,
/// orientation, determinism, and PackCountOnly parity.
/// </summary>
public sealed class QualityFloorAndRegressionTests
{
    private static readonly PackingContainerSpec BenchBox = new(1, 70m, 40m, 60m);

    private static readonly PackingItemSpec[] Mixed160Base =
    [
        new(1, 22m, 14m, 9m, 25),
        new(2, 18m, 12m, 8m, 30),
        new(3, 15m, 10m, 6m, 40),
        new(4, 28m, 19m, 11m, 12),
        new(5, 11m, 9m, 5m, 35),
        new(6, 24m, 16m, 7m, 6),
        new(7, 19m, 8m, 12m, 8),
        new(8, 30m, 20m, 10m, 4)
    ];

    private static readonly ContainerTemplate[] BenchTemplates =
    [
        new(1, "S1", 20m, 15m, 10m),
        new(2, "S2", 30m, 20m, 15m),
        new(3, "S3", 40m, 30m, 20m),
        new(4, "M1", 50m, 35m, 25m),
        new(5, "M2", 60m, 40m, 30m),
        new(6, "L1", 70m, 40m, 60m),
        new(7, "L2", 80m, 60m, 50m),
        new(8, "Pallet", 120m, 80m, 180m)
    ];

    private static readonly WeightedItemSpec[] Mixed170Base =
    [
        new(1, 24m, 16m, 7m, 0.25m, 4),
        new(2, 19m, 8m, 12m, 0.46m, 155),
        new(3, 55m, 35m, 22m, 8.50m, 4),
        new(4, 48m, 32m, 14m, 4.20m, 7)
    ];

    [Fact]
    public void BenchmarkScenarios_SingleContainer_MeetOrExceedV110QualityFloor_ZeroAlloc_AndCountOnlyParity()
    {
        var mixedMaskPalette = new[]
        {
            ItemOrientations.UprightOnly,
            ItemOrientations.Fixed,
            ItemOrientations.All,
            ItemOrientations.UprightOnly,
            ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim3X_Dim2Z_Dim1Y,
            ItemOrientations.Fixed,
            ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim2X_Dim1Z_Dim3Y | ItemOrientations.Dim1X_Dim3Z_Dim2Y,
            ItemOrientations.UprightOnly
        };

        var scenarios = new (string Name, PackingItemSpec[] Items, decimal V110MinVolume, int V110MinCount)[]
        {
            ("Uniform15_All", [new PackingItemSpec(1, 27m, 20m, 12m, 15)], 97200m, 15),
            ("Mixed160_All", Mixed160Base, 160965m, 88),
            ("Mixed160_UprightOnly", Mixed160Base.Select(i => i with { AllowedOrientations = ItemOrientations.UprightOnly }).ToArray(), 146541m, 100),
            ("Mixed160_Fixed", Mixed160Base.Select(i => i with { AllowedOrientations = ItemOrientations.Fixed }).ToArray(), 141036m, 107),
            ("Mixed160_MixedMasks", Mixed160Base.Select((item, idx) => item with { AllowedOrientations = mixedMaskPalette[idx % mixedMaskPalette.Length] }).ToArray(), 149157m, 97),
            ("Bulk1000_All", [new PackingItemSpec(1, 19m, 8m, 12m, 1000)], 164160m, 90),
            ("Bulk1000_UprightOnly", [new PackingItemSpec(1, 19m, 8m, 12m, 1000, ItemOrientations.UprightOnly)], 164160m, 90),
            ("Bulk1000_Fixed", [new PackingItemSpec(1, 19m, 8m, 12m, 1000, ItemOrientations.Fixed)], 136800m, 75)
        };

        var placements = new PackedItemPlacement[1024];
        var placements2 = new PackedItemPlacement[1024];
        var packedPerSpec = new int[16];

        foreach (var (name, items, v110MinVol, v110MinCount) in scenarios)
        {
            var perSpecSlice = packedPerSpec.AsSpan(0, items.Length);

            // Warmup past Tier-1 JIT
            for (int w = 0; w < 5; w++)
            {
                _ = FastEbAfitPacker.Pack(in BenchBox, items, placements, out _);
                _ = FastEbAfitPacker.Pack(in BenchBox, items, placements, perSpecSlice, out _);
                _ = FastEbAfitPacker.PackCountOnly(in BenchBox, items);
            }

            long a0 = GC.GetAllocatedBytesForCurrentThread();
            var s1 = FastEbAfitPacker.Pack(in BenchBox, items, placements, out int w1);
            long allocPack4 = GC.GetAllocatedBytesForCurrentThread() - a0;

            long a1 = GC.GetAllocatedBytesForCurrentThread();
            var s2 = FastEbAfitPacker.Pack(in BenchBox, items, placements2, perSpecSlice, out int w2);
            long allocPack5 = GC.GetAllocatedBytesForCurrentThread() - a1;

            long a2 = GC.GetAllocatedBytesForCurrentThread();
            var countOnly = FastEbAfitPacker.PackCountOnly(in BenchBox, items);
            long allocCount = GC.GetAllocatedBytesForCurrentThread() - a2;

            Assert.True(allocPack4 == 0L, $"[{name}] 4-arg Pack allocated {allocPack4} B (must be 0 B).");
            Assert.True(allocPack5 == 0L, $"[{name}] 5-arg Pack allocated {allocPack5} B (must be 0 B).");
            Assert.True(allocCount == 0L, $"[{name}] PackCountOnly allocated {allocCount} B (must be 0 B).");

            Assert.Equal(s1, s2);
            Assert.Equal(w1, w2);
            Assert.Equal(s1.PackedCount, w1);
            Assert.True(placements.AsSpan(0, w1).SequenceEqual(placements2.AsSpan(0, w2)), $"[{name}] Non-deterministic placements.");

            Assert.Equal(s1.PackedCount, countOnly.PackedCount);
            Assert.Equal(s1.UnpackedCount, countOnly.UnpackedCount);
            Assert.Equal(s1.IsCompletePack, countOnly.IsCompletePack);
            Assert.Equal(s1.PackedVolume, countOnly.PackedVolume);

            int perSpecSum = 0;
            for (int i = 0; i < items.Length; i++) perSpecSum += perSpecSlice[i];
            Assert.Equal(w2, perSpecSum);

            Assert.True(
                s1.PackedVolume >= v110MinVol,
                $"[{name}] Volume regression: got {s1.PackedVolume}, v1.1.0 floor is {v110MinVol}.");
            if (v110MinCount > 0)
            {
                Assert.True(
                    s1.PackedCount >= v110MinCount,
                    $"[{name}] Count regression: got {s1.PackedCount}, v1.1.0 floor is {v110MinCount}.");
            }

            GeometryTestAssertions.AssertGeometricallyValid(in BenchBox, items, placements.AsSpan(0, w1).ToArray());
        }
    }

    [Fact]
    public void BenchmarkScenarios_MultiContainer_MeetOrExceedV110QualityFloor_AndNonAliasing()
    {
        var bulk1000 = new WeightedItemSpec[] { new(1, 19m, 8m, 12m, 0.46m, 1000) };
        var scaling300 = new WeightedItemSpec[] { new(1, 27m, 20m, 12m, 4.60m, 300) };

        var scenarios = new (string Name, WeightedItemSpec[] Items, MultiContainerOptions Opts, int V110MaxContainers, decimal V110MaxBoxVol)[]
        {
            ("Mixed170_All", Mixed170Base, new MultiContainerOptions { MaxWeightPerContainer = 35m }, 5, 787750m),
            ("Bulk1000_All", bulk1000, new MultiContainerOptions { MaxWeightPerContainer = 35m }, 14, 2227750m),
            ("Scaling300_NoBulk", scaling300, new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = false }, 43, 3096000m),
            ("Mixed170_UprightOnly", Mixed170Base.Select(i => i with { AllowedOrientations = ItemOrientations.UprightOnly }).ToArray(), new MultiContainerOptions { MaxWeightPerContainer = 35m }, 4, 816000m),
            ("Mixed170_Fixed", Mixed170Base.Select(i => i with { AllowedOrientations = ItemOrientations.Fixed }).ToArray(), new MultiContainerOptions { MaxWeightPerContainer = 35m }, 5, 2616000m),
            ("Bulk1000_UprightOnly", bulk1000.Select(i => i with { AllowedOrientations = ItemOrientations.UprightOnly }).ToArray(), new MultiContainerOptions { MaxWeightPerContainer = 35m }, 14, 2227750m)
        };

        var poisonItems = new WeightedItemSpec[]
        {
            new(999, 13m, 11m, 7m, 1.5m, 80, ItemOrientations.Fixed),
            new(998, 29m, 17m, 13m, 3.2m, 25, ItemOrientations.UprightOnly)
        };

        foreach (var (name, items, opts, v110MaxContainers, v110MaxBoxVol) in scenarios)
        {
            var res1 = MultiContainerPacker.Pack(items, BenchTemplates, opts);
            var snapshot = res1.Containers.Select(c => c.Placements.ToArray()).ToArray();

            // Run an unrelated pack to detect any returned ArrayPool buffers being overwritten
            _ = MultiContainerPacker.Pack(poisonItems, BenchTemplates, new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = false });

            for (int c = 0; c < res1.Containers.Count; c++)
            {
                Assert.True(
                    snapshot[c].SequenceEqual(res1.Containers[c].Placements),
                    $"[{name}] Container {c} Placements mutated after subsequent Pack call (pooled buffer leak!).");
                for (int c2 = c + 1; c2 < res1.Containers.Count; c2++)
                {
                    Assert.False(
                        ReferenceEquals(res1.Containers[c].Placements, res1.Containers[c2].Placements),
                        $"[{name}] Container {c} and container {c2} share the same Placements reference!");
                }
            }

            Assert.True(res1.IsSuccessful, $"[{name}] Expected success, got error: {res1.ErrorMessage}");
            Assert.True(
                res1.Containers.Count <= v110MaxContainers,
                $"[{name}] Container count regression: got {res1.Containers.Count}, v1.1.0 ceiling is {v110MaxContainers}.");

            decimal totalBoxVol = res1.Containers.Sum(c => c.Length * c.Width * c.Height);
            if (res1.Containers.Count == v110MaxContainers)
            {
                Assert.True(
                    totalBoxVol <= v110MaxBoxVol + 0.01m,
                    $"[{name}] Total box volume regression at {res1.Containers.Count} containers: got {totalBoxVol}, v1.1.0 ceiling is {v110MaxBoxVol}.");
            }

            GeometryTestAssertions.AssertMultiContainerValid(items, res1, opts.MaxWeightPerContainer);

            // Determinism
            var res2 = MultiContainerPacker.Pack(items, BenchTemplates, opts);
            Assert.Equal(res1.Containers.Count, res2.Containers.Count);
            for (int c = 0; c < res1.Containers.Count; c++)
            {
                Assert.Equal(res1.Containers[c].Template?.Id, res2.Containers[c].Template?.Id);
                Assert.Equal(res1.Containers[c].TotalWeight, res2.Containers[c].TotalWeight);
                Assert.Equal(res1.Containers[c].Placements, res2.Containers[c].Placements);
            }
        }
    }

    // Recorded exact v1.1.0 (commit 9a2966a) PackedVolume floors for the 48 diverse single-container cases.
    private static readonly decimal[] V110SingleCorpusMinVolume =
    [
        20598.826332m, 73719.794448m, 53727.247040m, 63897.498624m,
        148707.545976m, 92262.386859m, 92178.129140m, 75729.747732m,
        133213.555899m, 128791.764863m, 122022.999286m, 170432.205821m,
        68814.042252m, 38185.009454m, 37649.013757m, 51765.857490m,
        49703.849812m, 56955.553403m, 52987.242876m, 61040.692676m,
        63829.757862m, 68114.116068m, 65561.941258m, 106945.834024m,
        115636.084362m, 121784.815431m, 86072.611336m, 62643.950225m,
        133384.480430m, 207117.365985m, 61520m, 77416m,
        64320m, 71992m, 62920m, 79616m,
        28024m, 26624m, 28024m, 28416m,
        72806.578180m, 67963.139408m, 66881.316916m, 70206.153708m,
        170170m, 170170m, 20672.000645600006580000022m, 20672.000645600006580000022m
    ];

    // Recorded exact v1.1.0 (commit 9a2966a) floors for the 24 diverse multi-container cases.
    private static readonly (bool ExpectedSuccess, int MaxContainers, decimal MaxTotalBoxVol)[] V110MultiCorpusFloors =
    [
        (true, 13, 297000m),
        (true, 4, 576000m),
        (true, 11, 148750m), // Exact v1.1.0 IntroSort value; Case 2 asserts the explicit determinism trade-off separately below.
        (true, 4, 576000m),
        (true, 4, 133125m),
        (true, 4, 84375m),
        (true, 2, 648000m),
        (true, 2, 1752000m),
        (true, 3, 504000m),
        (true, 6, 1008000m),
        (false, 2, 336000m),
        (false, 2, 1350000m),
        (false, 2, 211750m),
        (false, 1, 72000m),
        (true, 2, 283750m),
        (true, 9, 1137000m),
        (true, 26, 4147750m),
        (true, 1, 168000m),
        (true, 26, 393000m),
        (true, 4, 81000m),
        (true, 2, 408000m),
        (true, 13, 321500m),
        (true, 7, 7320000m),
        (true, 1, 1728000m)
    ];

    [Fact]
    public void DiverseSingleContainerCorpus_48Cases_MeetOrExceedV110QualityFloor_ZeroAlloc_AndValid()
    {
        var cases = BuildDiverseSingleContainerCorpus();
        Assert.Equal(V110SingleCorpusMinVolume.Length, cases.Count);

        for (int idx = 0; idx < cases.Count; idx++)
        {
            var (name, container, items, checkZeroAlloc) = cases[idx];
            int totalQty = items.Sum(i => Math.Max(0, i.Quantity));
            var placements = new PackedItemPlacement[Math.Max(1, totalQty)];
            var placements2 = new PackedItemPlacement[Math.Max(1, totalQty)];
            var perSpec = new int[items.Length];

            for (int w = 0; w < 3; w++)
            {
                _ = FastEbAfitPacker.Pack(in container, items, placements, perSpec, out _);
                _ = FastEbAfitPacker.PackCountOnly(in container, items);
            }

            long a0 = GC.GetAllocatedBytesForCurrentThread();
            var summary = FastEbAfitPacker.Pack(in container, items, placements, perSpec, out int written);
            long allocPack = GC.GetAllocatedBytesForCurrentThread() - a0;

            long a1 = GC.GetAllocatedBytesForCurrentThread();
            var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);
            long allocCount = GC.GetAllocatedBytesForCurrentThread() - a1;

            if (checkZeroAlloc)
            {
                Assert.True(allocPack == 0L, $"Case {idx} ({name}) Pack allocated {allocPack} B.");
                Assert.True(allocCount == 0L, $"Case {idx} ({name}) PackCountOnly allocated {allocCount} B.");
            }

            Assert.Equal(summary.PackedCount, written);
            Assert.Equal(summary.PackedCount, countOnly.PackedCount);
            Assert.Equal(summary.UnpackedCount, countOnly.UnpackedCount);
            Assert.Equal(summary.IsCompletePack, countOnly.IsCompletePack);
            Assert.Equal(summary.PackedVolume, countOnly.PackedVolume);
            Assert.Equal(written, perSpec.Sum());

            decimal floorVol = V110SingleCorpusMinVolume[idx];
            Assert.True(
                summary.PackedVolume >= floorVol - 0.0001m,
                $"Case {idx} ({name}) volume regression: got {summary.PackedVolume}, v1.1.0 floor is {floorVol}.");

            var summary2 = FastEbAfitPacker.Pack(in container, items, placements2, out int written2);
            Assert.Equal(summary, summary2);
            Assert.Equal(written, written2);
            Assert.True(placements.AsSpan(0, written).SequenceEqual(placements2.AsSpan(0, written2)));

            GeometryTestAssertions.AssertGeometricallyValid(in container, items, placements.AsSpan(0, written).ToArray());
        }
    }

    [Fact]
    public void DiverseMultiContainerCorpus_24Cases_MeetOrExceedV110QualityFloor_AndNonAliasing()
    {
        var cases = BuildDiverseMultiContainerCorpus();
        Assert.Equal(V110MultiCorpusFloors.Length, cases.Count);

        var poisonItems = new WeightedItemSpec[]
        {
            new(888, 14m, 9m, 6m, 1.1m, 70, ItemOrientations.Fixed)
        };

        for (int idx = 0; idx < cases.Count; idx++)
        {
            var (name, items, templates, opts) = cases[idx];
            var (expectedSuccess, maxContainers, maxBoxVol) = V110MultiCorpusFloors[idx];

            var res = MultiContainerPacker.Pack(items, templates, opts);
            var snapshot = res.Containers.Select(c => c.Placements.ToArray()).ToArray();

            _ = MultiContainerPacker.Pack(poisonItems, BenchTemplates, new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = false });

            for (int c = 0; c < res.Containers.Count; c++)
            {
                Assert.True(snapshot[c].SequenceEqual(res.Containers[c].Placements), $"Case {idx} ({name}) container {c} mutated after subsequent Pack.");
                for (int c2 = c + 1; c2 < res.Containers.Count; c2++)
                {
                    Assert.False(
                        ReferenceEquals(res.Containers[c].Placements, res.Containers[c2].Placements),
                        $"Case {idx} ({name}) containers {c} and {c2} share the same Placements reference!");
                }
            }

            Assert.Equal(expectedSuccess, res.IsSuccessful);
            GeometryTestAssertions.AssertMultiContainerValid(items, res, opts.MaxWeightPerContainer);

            if (expectedSuccess)
            {
                Assert.True(
                    res.Containers.Count <= maxContainers,
                    $"Case {idx} ({name}) container count regression: got {res.Containers.Count}, v1.1.0 ceiling is {maxContainers}.");

                decimal totalBoxVol = res.Containers.Sum(c => c.Length * c.Width * c.Height);
                if (idx == 2)
                {
                    // Intentional determinism trade-off on Case 2 (SameDims_DiffWeights):
                    // v1.1.0 used unstable List<T>.Sort (IntroSort for n=45>16), scrambling heavy items first and packing only 3 units in box 0
                    // (11 boxes, 148,750 vol). Deterministic input-order grouping packs 13 units in box 0 (still 11 boxes, 178,750 vol).
                    Assert.Equal(13, res.Containers[0].Placements.Count);
                    Assert.True(totalBoxVol <= 178750m + 0.01m, $"Case 2 ({name}) box volume exceeded deterministic baseline: got {totalBoxVol}");
                }
                else if (res.Containers.Count == maxContainers)
                {
                    Assert.True(
                        totalBoxVol <= maxBoxVol + 0.01m,
                        $"Case {idx} ({name}) box volume regression at {res.Containers.Count} containers: got {totalBoxVol}, v1.1.0 ceiling is {maxBoxVol}.");
                }
            }
        }
    }

    [Fact]
    public void SpanApi_PackedCountPerSpec_StressWithDuplicateDimsIdsAndInvalidSpecs_ExactAndZeroAlloc()
    {
        var container = new PackingContainerSpec(1, 55m, 45m, 40m);
        var items = new PackingItemSpec[]
        {
            new(10, 0m, 10m, 10m, 2, ItemOrientations.All),                    // invalid dim
            new(11, 20m, 15m, 10m, 0, ItemOrientations.All),                   // zero qty
            new(12, 20m, 15m, 10m, 3, ItemOrientations.None),                  // None orient
            new(100, 20m, 15m, 10m, 2, ItemOrientations.Fixed),                // same dims, Fixed, id 100
            new(101, 20m, 15m, 10m, 2, ItemOrientations.Fixed),                // same dims, Fixed, id 101
            new(102, 20m, 15m, 10m, 3, ItemOrientations.UprightOnly),          // same dims, UprightOnly, id 102
            new(100, 20m, 15m, 10m, 4, ItemOrientations.All),                  // same dims AND id 100, All
            new(200, 18m, 12m, 9m, 5, ItemOrientations.UprightOnly),
            new(201, 18m, 12m, 9m, 5, ItemOrientations.UprightOnly),
            new(300, 60m, 10m, 10m, 2, ItemOrientations.Fixed)                 // too long for 55 along X
        };

        var placements = new PackedItemPlacement[items.Sum(i => Math.Max(0, i.Quantity))];
        var packedPerSpec = new int[items.Length];

        for (int w = 0; w < 5; w++)
        {
            _ = FastEbAfitPacker.Pack(in container, items, placements, packedPerSpec, out _);
            _ = FastEbAfitPacker.PackCountOnly(in container, items);
        }

        long a0 = GC.GetAllocatedBytesForCurrentThread();
        var summary = FastEbAfitPacker.Pack(in container, items, placements, packedPerSpec, out int written);
        long allocPack = GC.GetAllocatedBytesForCurrentThread() - a0;

        long a1 = GC.GetAllocatedBytesForCurrentThread();
        var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);
        long allocCount = GC.GetAllocatedBytesForCurrentThread() - a1;

        Assert.Equal(0L, allocPack);
        Assert.Equal(0L, allocCount);
        Assert.False(summary.IsCompletePack);
        Assert.Equal(0, packedPerSpec[0]);
        Assert.Equal(0, packedPerSpec[1]);
        Assert.Equal(0, packedPerSpec[2]);
        Assert.Equal(0, packedPerSpec[9]);
        Assert.Equal(summary.PackedCount, written);
        Assert.Equal(summary.PackedCount, countOnly.PackedCount);
        Assert.Equal(summary.PackedVolume, countOnly.PackedVolume);
        Assert.Equal(written, packedPerSpec.Sum());

        // Verify per-Id counts match packedPerSpec exactly
        var expectedById = new Dictionary<int, int>();
        for (int i = 0; i < items.Length; i++)
        {
            if (packedPerSpec[i] > 0)
            {
                expectedById[items[i].Id] = expectedById.TryGetValue(items[i].Id, out int cur) ? cur + packedPerSpec[i] : packedPerSpec[i];
            }
        }
        var actualById = new Dictionary<int, int>();
        for (int i = 0; i < written; i++)
        {
            int id = placements[i].Id;
            actualById[id] = actualById.TryGetValue(id, out int cur) ? cur + 1 : 1;
        }
        Assert.Equal(expectedById.Count, actualById.Count);
        foreach (var kv in expectedById)
        {
            Assert.Equal(kv.Value, actualById[kv.Key]);
        }

        GeometryTestAssertions.AssertGeometricallyValid(in container, items, placements.AsSpan(0, written).ToArray());
    }

    [Fact]
    public void TryPackBulk_FullBoxesExceedRemainingBudget_StillPacksMultiContainerRemainder()
    {
        // Regression guard: when bulk emits boxesToEmit > (MaxContainers - boxesToEmit),
        // multi-container packing for otherItems + bulk remainder must still receive its full remaining budget.
        var items = new WeightedItemSpec[]
        {
            new(1, 19m, 8m, 12m, Weight: 0.46m, Quantity: 600, ItemOrientations.All),  // 7 full boxes (532) + 68 rem
            new(2, 55m, 35m, 22m, Weight: 8.50m, Quantity: 4, ItemOrientations.All),   // large other items
            new(3, 48m, 32m, 14m, Weight: 4.20m, Quantity: 7, ItemOrientations.All)
        };

        // 7 full boxes emitted by TryPackBulk; remaining budget = 12 - 7 = 5 (< 7!).
        var opts = new MultiContainerOptions
        {
            MaxWeightPerContainer = 35m,
            EnableBulkOptimization = true,
            MaxContainers = 12
        };

        var res = MultiContainerPacker.Pack(items, BenchTemplates, opts);

        Assert.True(res.IsSuccessful, $"Expected success within MaxContainers=12, got error: {res.ErrorMessage}");
        Assert.InRange(res.Containers.Count, 8, 12);
        GeometryTestAssertions.AssertMultiContainerValid(items, res, globalMaxWeight: 35m);
    }

    [Fact]
    public void Over64UniqueTypes_WithUnder64FittingOrientations_ValidZeroAllocAndCountOnlyParity()
    {
        // Regression guard: uCount > 64 (70 types) while fitting orientation count oLen <= 64 (20 Fixed types fit, 50 do not).
        var container = new PackingContainerSpec(1, 40m, 35m, 30m);
        var items = new PackingItemSpec[70];
        for (int i = 0; i < 20; i++)
        {
            items[i] = new PackingItemSpec(i + 1, 8m + i * 0.25m, 7m + (i % 5) * 0.5m, 6m + (i % 4) * 0.5m, 2, ItemOrientations.Fixed);
        }
        for (int i = 20; i < 70; i++)
        {
            // Too large along X to fit container (40m) in Fixed orientation
            items[i] = new PackingItemSpec(i + 1, 45m + i * 0.25m, 10m, 10m, 1, ItemOrientations.Fixed);
        }

        var placements = new PackedItemPlacement[items.Sum(x => x.Quantity)];
        var packedPerSpec = new int[items.Length];

        for (int w = 0; w < 3; w++)
        {
            _ = FastEbAfitPacker.Pack(in container, items, placements, packedPerSpec, out _);
            _ = FastEbAfitPacker.PackCountOnly(in container, items);
        }

        long a0 = GC.GetAllocatedBytesForCurrentThread();
        var summary = FastEbAfitPacker.Pack(in container, items, placements, packedPerSpec, out int written);
        long allocPack = GC.GetAllocatedBytesForCurrentThread() - a0;

        long a1 = GC.GetAllocatedBytesForCurrentThread();
        var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);
        long allocCount = GC.GetAllocatedBytesForCurrentThread() - a1;

        Assert.Equal(0L, allocPack);
        Assert.Equal(0L, allocCount);
        Assert.True(written > 0);
        Assert.Equal(summary.PackedCount, written);
        Assert.Equal(summary.PackedCount, countOnly.PackedCount);
        Assert.Equal(summary.PackedVolume, countOnly.PackedVolume);
        Assert.Equal(written, packedPerSpec.Sum());
        for (int i = 20; i < 70; i++) Assert.Equal(0, packedPerSpec[i]);
        GeometryTestAssertions.AssertGeometricallyValid(in container, items, placements.AsSpan(0, written).ToArray());
    }

    [Fact]
    public void TrailingZeroDecimals_AndLargeAsymmetricHomogeneousDims_PackCorrectlyAndZeroAlloc()
    {
        // Regression guard 1: Trailing-zero decimal Scale (e.g., SQL DECIMAL(18,4) 500.0000m -> Scale == 4)
        var trailBox = new PackingContainerSpec(1, 500.0000m, 400.0000m, 300.0000m);
        var trailItems = new PackingItemSpec[]
        {
            new(1, 150.0000m, 120.0000m, 90.0000m, 8, ItemOrientations.All),
            new(2, 100.0000m, 80.0000m, 60.0000m, 12, ItemOrientations.UprightOnly)
        };
        var trailPlacements = new PackedItemPlacement[20];
        for (int w = 0; w < 3; w++) _ = FastEbAfitPacker.Pack(in trailBox, trailItems, trailPlacements, out _);

        long a0 = GC.GetAllocatedBytesForCurrentThread();
        var trailSummary = FastEbAfitPacker.Pack(in trailBox, trailItems, trailPlacements, out int trailWritten);
        long trailAlloc = GC.GetAllocatedBytesForCurrentThread() - a0;
        var trailCount = FastEbAfitPacker.PackCountOnly(in trailBox, trailItems);

        Assert.Equal(0L, trailAlloc);
        Assert.True(trailSummary.IsCompletePack);
        Assert.Equal(20, trailWritten);
        Assert.Equal(trailSummary.PackedCount, trailCount.PackedCount);
        Assert.Equal(trailSummary.PackedVolume, trailCount.PackedVolume);
        GeometryTestAssertions.AssertGeometricallyValid(in trailBox, trailItems, trailPlacements.AsSpan(0, trailWritten).ToArray());

        // Regression guard 2: Large asymmetric homogeneous dims exceeding int.MaxValue on Y & Z (not X)
        var tallBox = new PackingContainerSpec(2, 100m, 3_000_000_000m, 3_000_000_000m);
        var tallItems = new PackingItemSpec[]
        {
            new(1, 50m, 1_500_000_000m, 1_500_000_000m, 8, ItemOrientations.Fixed)
        };
        var tallPlacements = new PackedItemPlacement[8];
        var tallSummary = FastEbAfitPacker.Pack(in tallBox, tallItems, tallPlacements, out int tallWritten);
        var tallCount = FastEbAfitPacker.PackCountOnly(in tallBox, tallItems);

        Assert.True(tallSummary.IsCompletePack);
        Assert.Equal(8, tallWritten);
        Assert.Equal(8, tallCount.PackedCount);
        Assert.Equal(100m, tallSummary.PercentContainerVolumePacked);
        GeometryTestAssertions.AssertGeometricallyValid(in tallBox, tallItems, tallPlacements.AsSpan(0, tallWritten).ToArray());
    }

    private static List<(string Name, PackingContainerSpec Container, PackingItemSpec[] Items, bool CheckZeroAlloc)> BuildDiverseSingleContainerCorpus()
    {
        var cases = new List<(string, PackingContainerSpec, PackingItemSpec[], bool)>(48);
        var rng = new Random(20261225);

        // 0..11: Mixed All (including 11, 12, 14 unique types => > 64 total orientations!)
        int[] typeCounts = [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 14];
        for (int i = 0; i < 12; i++)
        {
            decimal cL = Math.Round((decimal)(45 + rng.NextDouble() * 55), 2);
            decimal cW = Math.Round((decimal)(35 + rng.NextDouble() * 45), 2);
            decimal cH = Math.Round((decimal)(30 + rng.NextDouble() * 50), 2);
            int tc = typeCounts[i];
            var items = new PackingItemSpec[tc];
            for (int t = 0; t < tc; t++)
            {
                decimal d1 = Math.Round((decimal)(7 + rng.NextDouble() * 24), 2);
                decimal d2 = Math.Round((decimal)(5 + rng.NextDouble() * 19), 2);
                decimal d3 = Math.Round((decimal)(4 + rng.NextDouble() * 15), 2);
                int qty = rng.Next(2, 8);
                items[t] = new PackingItemSpec(t + 1, d1, d2, d3, qty, ItemOrientations.All);
            }
            cases.Add(($"MixedAll_{tc}types", new PackingContainerSpec(i + 1, cL, cW, cH), items, true));
        }

        // 12..19: Cubic & Prismatic containers (All + Constrained)
        var symBoxes = new (string Label, PackingContainerSpec Box, ItemOrientations Mode)[]
        {
            ("Cube_All", new(13, 50m, 50m, 50m), ItemOrientations.All),
            ("Cube_Upright", new(14, 50m, 50m, 50m), ItemOrientations.UprightOnly),
            ("Cube_Fixed", new(15, 50m, 50m, 50m), ItemOrientations.Fixed),
            ("Cube_Custom", new(16, 50m, 50m, 50m), ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim2X_Dim1Z_Dim3Y),
            ("SqBase_All", new(17, 50m, 50m, 35m), ItemOrientations.All),
            ("SqBase_Upright", new(18, 50m, 50m, 35m), ItemOrientations.UprightOnly),
            ("SqSide_Upright", new(19, 60m, 40m, 40m), ItemOrientations.UprightOnly),
            ("SqSide_Fixed", new(20, 60m, 40m, 40m), ItemOrientations.Fixed)
        };
        for (int i = 0; i < symBoxes.Length; i++)
        {
            var items = new PackingItemSpec[5];
            for (int t = 0; t < 5; t++)
            {
                decimal d1 = Math.Round((decimal)(8 + rng.NextDouble() * 22), 2);
                decimal d2 = Math.Round((decimal)(6 + rng.NextDouble() * 18), 2);
                decimal d3 = Math.Round((decimal)(5 + rng.NextDouble() * 16), 2);
                items[t] = new PackingItemSpec(t + 1, d1, d2, d3, rng.Next(2, 7), symBoxes[i].Mode);
            }
            cases.Add((symBoxes[i].Label, symBoxes[i].Box, items, true));
        }

        // 20..29: Constrained rotations (UprightOnly, Fixed, random 1..5-bit masks, mixed masks, including 14 types > 64 orients)
        for (int i = 0; i < 10; i++)
        {
            decimal cL = Math.Round((decimal)(50 + rng.NextDouble() * 45), 2);
            decimal cW = Math.Round((decimal)(40 + rng.NextDouble() * 35), 2);
            decimal cH = Math.Round((decimal)(35 + rng.NextDouble() * 45), 2);
            int tc = i >= 8 ? 14 : rng.Next(4, 9);
            var items = new PackingItemSpec[tc];
            for (int t = 0; t < tc; t++)
            {
                decimal d1 = Math.Round((decimal)(6 + rng.NextDouble() * 22), 2);
                decimal d2 = Math.Round((decimal)(5 + rng.NextDouble() * 18), 2);
                decimal d3 = Math.Round((decimal)(4 + rng.NextDouble() * 16), 2);
                ItemOrientations mask = (i % 4) switch
                {
                    0 => ItemOrientations.UprightOnly,
                    1 => ItemOrientations.Fixed,
                    2 => (ItemOrientations)rng.Next(1, 63),
                    _ => (t % 3) switch { 0 => ItemOrientations.UprightOnly, 1 => ItemOrientations.Fixed, _ => (ItemOrientations)rng.Next(1, 64) }
                };
                items[t] = new PackingItemSpec(t + 1, d1, d2, d3, rng.Next(2, 8), mask);
            }
            cases.Add(($"Constrained_{i}_{tc}types", new PackingContainerSpec(21 + i, cL, cW, cH), items, true));
        }

        // 30..35: Layer-in-Layer (BBox) tight partial-pack stress cases (tall blocks + short fillers)
        for (int i = 0; i < 6; i++)
        {
            var box = new PackingContainerSpec(31 + i, 45m + (i % 3) * 4m, 35m + (i % 2) * 5m, 40m + (i % 2) * 5m);
            ItemOrientations mA = i % 2 == 0 ? ItemOrientations.All : ItemOrientations.UprightOnly;
            ItemOrientations mB = i % 3 == 0 ? ItemOrientations.All : ItemOrientations.Fixed;
            var items = new PackingItemSpec[]
            {
                new(1, 25m, 20m, 10m, 6, mA),
                new(2, 24m, 18m, 27m, 5, mB),
                new(3, 15m, 12m, 8m, 18, mA),
                new(4, 19m, 14m, 16m, 8, mB),
                new(5, 10m, 10m, 7m, 20, ItemOrientations.All)
            };
            cases.Add(($"LayerInLayer_{i}", box, items, true));
        }

        // 36..39: Duplicate dims with distinct IDs, distinct masks, invalid/zero/None interleaved (tight partial pack)
        for (int i = 0; i < 4; i++)
        {
            var box = new PackingContainerSpec(37 + i, 38m, 30m, 28m);
            var items = new PackingItemSpec[]
            {
                new(1, 20m, 15m, 12m, 4, ItemOrientations.Fixed),
                new(2, 20m, 15m, 12m, 4, ItemOrientations.UprightOnly),
                new(3, 20m, 15m, 12m, 5, ItemOrientations.All),
                new(4, 20m, 15m, 12m, 2, ItemOrientations.None),
                new(5, 14m, 11m, 8m, 8, i % 2 == 0 ? ItemOrientations.All : ItemOrientations.UprightOnly),
                new(6, 14m, 11m, 8m, 0, ItemOrientations.All),
                new(7, -1m, 10m, 10m, 2, ItemOrientations.All),
                new(8, 12m, 9m, 7m, 10, (ItemOrientations)((i % 5) + 1))
            };
            cases.Add(($"DupAndInvalid_{i}", box, items, true));
        }

        // 40..43: Over-64 unique types (72 unique types, UseMask == false, tight partial pack)
        for (int i = 0; i < 4; i++)
        {
            var box = new PackingContainerSpec(41 + i, 55m, 40m, 38m);
            var items = new PackingItemSpec[72];
            for (int t = 0; t < 72; t++)
            {
                decimal d1 = 9m + t * 0.23m;
                decimal d2 = 7m + (t % 11) * 0.41m;
                decimal d3 = 5m + (t % 7) * 0.53m;
                ItemOrientations orient = i switch
                {
                    0 => ItemOrientations.All,
                    1 => ItemOrientations.UprightOnly,
                    2 => ItemOrientations.Fixed,
                    _ => (ItemOrientations)((t % 63) + 1)
                };
                items[t] = new PackingItemSpec(t + 1, d1, d2, d3, (t % 2) + 1, orient);
            }
            cases.Add(($"Over64Types_{i}", box, items, true));
        }

        // 44..45: Homogeneous guillotine + EB-AFIT fallback (plan.TotalCap < qty && < 1000)
        cases.Add(("HomoFallback_All", new PackingContainerSpec(45, 73m, 47m, 59m), [new PackingItemSpec(1, 17m, 13m, 11m, 200, ItemOrientations.All)], true));
        cases.Add(("HomoFallback_Upright", new PackingContainerSpec(46, 73m, 47m, 59m), [new PackingItemSpec(1, 17m, 13m, 11m, 200, ItemOrientations.UprightOnly)], true));

        // 46..47: High-precision decimal fallback (> 6 decimal places)
        cases.Add(("DecimalFallback_All", new PackingContainerSpec(47, 40.0000007m, 30.0000007m, 25.0000007m),
        [
            new(1, 15.0000001m, 12.0000001m, 8.0000001m, 6, ItemOrientations.All),
            new(2, 13.0000001m, 10.0000001m, 7.0000001m, 8, ItemOrientations.All),
            new(3, 11.0000001m, 9.0000001m, 6.0000001m, 8, ItemOrientations.All)
        ], false));
        cases.Add(("DecimalFallback_Constrained", new PackingContainerSpec(48, 40.0000007m, 30.0000007m, 25.0000007m),
        [
            new(1, 15.0000001m, 12.0000001m, 8.0000001m, 6, ItemOrientations.UprightOnly),
            new(2, 13.0000001m, 10.0000001m, 7.0000001m, 8, ItemOrientations.Fixed),
            new(3, 11.0000001m, 9.0000001m, 6.0000001m, 8, ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim2X_Dim1Z_Dim3Y)
        ], false));

        return cases;
    }

    private static List<(string Name, WeightedItemSpec[] Items, ContainerTemplate[] Templates, MultiContainerOptions Opts)> BuildDiverseMultiContainerCorpus()
    {
        var cases = new List<(string, WeightedItemSpec[], ContainerTemplate[], MultiContainerOptions)>(24);

        // 0: Same (Dims, Weight, Orient), DISTINCT OrigIds (non-bulk + tail reuse)
        cases.Add(("DistinctOrigIds_TailReuse",
            [
                new(101, 20m, 15m, 10m, 4m, 25, ItemOrientations.All),
                new(102, 20m, 15m, 10m, 4m, 25, ItemOrientations.All),
                new(103, 20m, 15m, 10m, 4m, 25, ItemOrientations.All)
            ],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 25m, EnableBulkOptimization = false, MaxContainers = 50 }));

        // 1: Same (Dims, Weight, Orient), DISTINCT OrigIds, Constrained UprightOnly
        cases.Add(("DistinctOrigIds_Upright",
            [
                new(201, 20m, 15m, 22m, 3m, 15, ItemOrientations.UprightOnly),
                new(202, 20m, 15m, 22m, 3m, 15, ItemOrientations.UprightOnly),
                new(203, 45m, 30m, 18m, 6m, 3, ItemOrientations.Fixed)
            ],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 30m, EnableBulkOptimization = false, MaxContainers = 50 }));

        // 2: Same (Dims, Orient), DIFFERENT Weights (weight trimming + downsizing)
        cases.Add(("SameDims_DiffWeights",
            [
                new(1, 20m, 15m, 10m, 1m, 20, ItemOrientations.All),
                new(2, 20m, 15m, 10m, 12m, 15, ItemOrientations.All),
                new(3, 20m, 15m, 10m, 5m, 10, ItemOrientations.All)
            ],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 25m, EnableBulkOptimization = false, DownsizeWeightTrimmedContainers = true, MaxContainers = 50 }));

        // 3: Same (Dims, Weight), DIFFERENT Orientations
        cases.Add(("SameDims_DiffOrients",
            [
                new(1, 20m, 15m, 28m, 2m, 12, ItemOrientations.All),
                new(2, 20m, 15m, 28m, 2m, 12, ItemOrientations.UprightOnly),
                new(3, 20m, 15m, 28m, 2m, 12, ItemOrientations.Fixed)
            ],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 20m, EnableBulkOptimization = false, MaxContainers = 50 }));

        // 4..5: Downsize OFF vs ON (heavy items force weight trimming in L2 -> downsizes to S3/M1)
        var downsizeTemplates = new ContainerTemplate[]
        {
            new(1, "Small", 30m, 25m, 20m),
            new(2, "Medium", 45m, 35m, 25m),
            new(3, "Large", 80m, 60m, 50m)
        };
        var downsizeItems = new WeightedItemSpec[]
        {
            new(1, 25m, 18m, 9m, 10m, 5, ItemOrientations.All),
            new(2, 15m, 12m, 8m, 1.5m, 12, ItemOrientations.UprightOnly)
        };
        cases.Add(("Downsize_Off",
            downsizeItems,
            downsizeTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 22m, EnableBulkOptimization = false, DownsizeWeightTrimmedContainers = false, MaxContainers = 50 }));

        cases.Add(("Downsize_On",
            downsizeItems,
            downsizeTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 22m, EnableBulkOptimization = false, DownsizeWeightTrimmedContainers = true, MaxContainers = 50 }));

        // 6: Per-template MaxWeight caps with null global limit
        var perCapTemplates = new ContainerTemplate[]
        {
            new(1, "S", 25m, 20m, 15m, MaxWeight: 10m),
            new(2, "M", 45m, 35m, 25m, MaxWeight: 22m),
            new(3, "L", 70m, 45m, 50m, MaxWeight: 30m),
            new(4, "XL", 90m, 60m, 60m, MaxWeight: null)
        };
        cases.Add(("PerTemplateCaps_NoGlobal",
            [
                new(1, 18m, 12m, 10m, 1.5m, 75, ItemOrientations.All),
                new(2, 35m, 25m, 15m, 7m, 5, ItemOrientations.UprightOnly),
                new(3, 12m, 10m, 8m, 0.8m, 12, ItemOrientations.Fixed)
            ],
            perCapTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = null, EnableBulkOptimization = true, MaxContainers = 50 }));

        // 7: Bulk Pass B (volume limited, Fixed orientation)
        cases.Add(("Bulk_PassB_Fixed",
            [
                new(1, 20m, 14m, 22m, 0.1m, 90, ItemOrientations.Fixed),
                new(2, 15m, 10m, 8m, 0.5m, 5, ItemOrientations.UprightOnly)
            ],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 500m, EnableBulkOptimization = true, MaxContainers = 50 }));

        // 8: Bulk Pass A pure (no otherItems)
        cases.Add(("Bulk_PassA_PureUpright",
            [new(1, 16m, 12m, 14m, 0.6m, 120, ItemOrientations.UprightOnly)],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 24m, EnableBulkOptimization = true, MaxContainers = 50 }));

        // 9: Adaptive candidate limit (> 100 items, mixed sizes)
        cases.Add(("AdaptiveCandidateLimit",
            [
                new(1, 45m, 30m, 20m, 5m, 15, ItemOrientations.All),
                new(2, 22m, 16m, 11m, 1.2m, 65, ItemOrientations.UprightOnly),
                new(3, 12m, 9m, 6m, 0.3m, 110, ItemOrientations.All)
            ],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = false, InitialCandidateLimit = 60, MaxAdaptiveCandidateLimit = 140, MaxContainers = 50 }));

        // 10: MaxContainers exceeded mid-bulk
        cases.Add(("MaxContainers_ExceededBulk",
            [new(1, 19m, 8m, 12m, 0.46m, 300, ItemOrientations.All)],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = true, MaxContainers = 2 }));

        // 11: MaxContainers exceeded with oversize
        cases.Add(("MaxContainers_Oversize",
            [
                new(1, 150m, 90m, 50m, 10m, 2, ItemOrientations.UprightOnly),
                new(2, 25m, 20m, 15m, 2m, 10, ItemOrientations.All)
            ],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = false, MaxContainers = 2 }));

        // 12..13: Mixed with ItemOrientations.None (must fail cleanly and leave None unpacked)
        cases.Add(("WithNone_BulkOn",
            [
                new(1, 18m, 12m, 10m, 0.5m, 60, ItemOrientations.All),
                new(2, 12m, 10m, 8m, 1m, 4, ItemOrientations.None),
                new(3, 25m, 15m, 12m, 2m, 3, ItemOrientations.Fixed)
            ],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 25m, EnableBulkOptimization = true, MaxContainers = 50 }));

        cases.Add(("WithNone_BulkOff",
            [
                new(1, 18m, 12m, 10m, 0.5m, 10, ItemOrientations.UprightOnly),
                new(2, 12m, 10m, 8m, 1m, 4, ItemOrientations.None),
                new(3, 25m, 15m, 12m, 2m, 3, ItemOrientations.Fixed)
            ],
            BenchTemplates,
            new MultiContainerOptions { MaxWeightPerContainer = 25m, EnableBulkOptimization = false, MaxContainers = 50 }));

        // 14..23: 10 seeded randomized multi-container trials (bulk on/off, mixed constraints & weights)
        var rng = new Random(20261226);
        for (int trial = 0; trial < 10; trial++)
        {
            int tc = rng.Next(2, 6);
            var items = new WeightedItemSpec[tc];
            for (int t = 0; t < tc; t++)
            {
                decimal d1 = Math.Round((decimal)(6 + rng.NextDouble() * 34), 2);
                decimal d2 = Math.Round((decimal)(5 + rng.NextDouble() * 26), 2);
                decimal d3 = Math.Round((decimal)(4 + rng.NextDouble() * 22), 2);
                decimal w = rng.Next(6) == 0 ? 0m : Math.Round((decimal)(0.3 + rng.NextDouble() * 9), 2);
                int qty = (t == 0 && trial % 2 == 0) ? rng.Next(55, 110) : rng.Next(2, 14);
                ItemOrientations orient = (trial % 4) switch
                {
                    0 => ItemOrientations.All,
                    1 => ItemOrientations.UprightOnly,
                    2 => ItemOrientations.Fixed,
                    _ => (ItemOrientations)rng.Next(1, 64)
                };
                items[t] = new WeightedItemSpec(t + 1, d1, d2, d3, w, qty, orient);
            }

            var opts = new MultiContainerOptions
            {
                MaxWeightPerContainer = trial % 3 == 0 ? null : Math.Round((decimal)(15 + rng.NextDouble() * 25), 2),
                EnableBulkOptimization = trial % 2 == 0,
                MaxContainers = 80
            };

            cases.Add(($"RandMulti_{trial}", items, BenchTemplates, opts));
        }

        return cases;
    }
}
