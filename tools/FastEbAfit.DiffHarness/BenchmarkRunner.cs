#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using CromulentBisgetti.ContainerPacking.Algorithms;
using CromulentBisgetti.ContainerPacking.Entities;
using FastEbAfit.CromulentBisgetti;

namespace FastEbAfit.DiffHarness;

internal static class BenchmarkRunner
{
    private static long s_sink;
    private static int s_warmed;

    public static void EnsureDatasetWarmup(IReadOnlyList<OrderCase>? cases = null)
    {
        if (Volatile.Read(ref s_warmed) != 0)
        {
            return;
        }

        // Build a small pilot workload (default mixed box + up to 10 small cases from the dataset)
        var pilot = new List<(Container Box, List<Item> Items, PackingContainerSpec Spec, PackingItemSpec[] Specs, bool Unconstrained)>();

        var defBox = new Container(1, 50m, 35m, 25m);
        var defItems = new List<Item>
        {
            new(1, 22m, 15m, 10m, 2),
            new(2, 18m, 12m, 8m, 2),
            new(3, 14m, 9m, 7m, 2),
            new(4, 25m, 16m, 11m, 1),
            new(5, 10m, 10m, 10m, 1)
        };
        var defSpec = new PackingContainerSpec(1, 50m, 35m, 25m);
        var defSpecs = defItems.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();
        pilot.Add((defBox, defItems, defSpec, defSpecs, true));

        int maxUnits = defItems.Sum(i => i.Quantity);
        int maxSpecs = defSpecs.Length;

        if (cases != null)
        {
            int added = 0;
            for (int i = 0; i < cases.Count && added < 10; i++)
            {
                OrderCase c = cases[i];
                if (c.TotalExpandedUnits <= 0 || c.TotalExpandedUnits > 120)
                {
                    continue;
                }
                try
                {
                    var b = new Container(c.Container.Id, c.Container.Length, c.Container.Width, c.Container.Height);
                    var items = new List<Item>(c.Items.Count);
                    var specs = new PackingItemSpec[c.Items.Count];
                    for (int k = 0; k < c.Items.Count; k++)
                    {
                        PackingItemSpec s = c.Items[k];
                        items.Add(new Item(s.Id, s.Dim1, s.Dim2, s.Dim3, s.Quantity));
                        specs[k] = s;
                    }
                    pilot.Add((b, items, c.Container, specs, !c.HasOrientationConstraints));
                    if (c.TotalExpandedUnits > maxUnits) maxUnits = c.TotalExpandedUnits;
                    if (specs.Length > maxSpecs) maxSpecs = specs.Length;
                    added++;
                }
                catch (OverflowException)
                {
                    // Skip extreme magnitude cases from warmup pilot
                }
            }
        }

        var placements = new PackedItemPlacement[maxUnits];
        var perSpec = new int[maxSpecs];
        long sink = 0;

        void RunPilotRound()
        {
            for (int i = 0; i < pilot.Count; i++)
            {
                var p = pilot[i];
                var cClone = new Container(p.Box.ID, p.Box.Length, p.Box.Width, p.Box.Height);
                var iClone = CloneItems(p.Items);
                sink += new EB_AFIT().Run(cClone, iClone).PackedItems.Count;
                if (p.Unconstrained)
                {
                    sink += FastEbAfitAdapter.Run(p.Box, p.Items).PackedItems.Count;
                }
                sink += FastEbAfitPacker.Pack(in p.Spec, p.Specs, placements, perSpec.AsSpan(0, p.Specs.Length), out _).PackedCount;
                sink += FastEbAfitPacker.PackCountOnly(in p.Spec, p.Specs).PackedCount;
            }
        }

        // Phase 1: trigger call-count thresholds for tiered JIT compilation across both engines
        long start = Stopwatch.GetTimestamp();
        for (int round = 0; round < 60 || Stopwatch.GetElapsedTime(start).TotalMilliseconds < 250; round++)
        {
            RunPilotRound();
            if (round >= 600 || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 450)
            {
                break;
            }
        }

        // Pause briefly so .NET's background Tier-1 Dynamic PGO thread completes promotion
        Thread.Sleep(120);

        // Phase 2: post-promotion pass to patch call stubs before Case 0 is measured
        long postStart = Stopwatch.GetTimestamp();
        for (int round = 0; round < 20 || Stopwatch.GetElapsedTime(postStart).TotalMilliseconds < 120; round++)
        {
            RunPilotRound();
            if (round >= 300 || Stopwatch.GetElapsedTime(postStart).TotalMilliseconds >= 200)
            {
                break;
            }
        }

        Volatile.Write(ref s_sink, sink);
        Volatile.Write(ref s_warmed, 1);
    }

    public static CaseBenchmarkMetrics MeasureCase(
        in OrderCase orderCase,
        bool measureReference,
        bool measureAdapter,
        bool measureFast,
        bool isComparableCase,
        int? iterOverride)
    {
        EnsureDatasetWarmup();

        PackingContainerSpec cSpec = orderCase.Container;
        PackingItemSpec[] specs = orderCase.Items is PackingItemSpec[] arr ? arr : orderCase.Items.ToArray();
        var placements = new PackedItemPlacement[orderCase.TotalExpandedUnits];
        var packedPerSpec = new int[specs.Length];

        double? refMedian = null;
        long? refMinAlloc = null;
        long? refMaxAlloc = null;
        int? refIters = null;

        double? adapterMedian = null;
        long? adapterMinAlloc = null;
        long? adapterMaxAlloc = null;
        int? adapterIters = null;

        double? packMedian = null;
        long? packMinAlloc = null;
        long? packMaxAlloc = null;
        int? packIters = null;
        int? packBatch = null;

        double? countMedian = null;
        long? countMinAlloc = null;
        long? countMaxAlloc = null;
        int? countIters = null;

        long sink = Volatile.Read(ref s_sink);

        if (measureReference)
        {
            var baseContainer = new Container(cSpec.Id, cSpec.Length, cSpec.Width, cSpec.Height);
            var baseItems = CreateCromulentItems(specs);

            // Warm up FIRST, then probe for batch calibration so cold calls don't skew batching
            long wStart = Stopwatch.GetTimestamp();
            for (int w = 0; w < 10 && Stopwatch.GetElapsedTime(wStart).TotalMilliseconds < 40; w++)
            {
                sink += new EB_AFIT().Run(
                    new Container(baseContainer.ID, baseContainer.Length, baseContainer.Width, baseContainer.Height),
                    CloneItems(baseItems)).PackedItems.Count;
            }

            var probeBox = new Container(baseContainer.ID, baseContainer.Length, baseContainer.Width, baseContainer.Height);
            var probeItems = CloneItems(baseItems);
            long tProbe = Stopwatch.GetTimestamp();
            sink += new EB_AFIT().Run(probeBox, probeItems).PackedItems.Count;
            double warmedMs = Math.Max(0.0001, Stopwatch.GetElapsedTime(tProbe).TotalMilliseconds);

            int batch = warmedMs < 0.05 ? Math.Clamp((int)Math.Ceiling(1.0 / warmedMs), 1, 200) : 1;
            int iters = iterOverride ?? ChooseAdaptiveIterations(warmedMs * batch, minIters: 3, maxIters: 21, targetBudgetMs: 120);

            Container[]? batchBoxes = batch > 1 ? new Container[batch] : null;
            List<Item>[]? batchItems = batch > 1 ? new List<Item>[batch] : null;
            Container singleBox = null!;
            List<Item> singleItems = null!;

            var (med, minA, maxA) = MeasureBatchedWithSetup(
                setup: () =>
                {
                    if (batch == 1)
                    {
                        singleBox = new Container(baseContainer.ID, baseContainer.Length, baseContainer.Width, baseContainer.Height);
                        singleItems = CloneItems(baseItems);
                    }
                    else
                    {
                        for (int b = 0; b < batch; b++)
                        {
                            batchBoxes![b] = new Container(baseContainer.ID, baseContainer.Length, baseContainer.Width, baseContainer.Height);
                            batchItems![b] = CloneItems(baseItems);
                        }
                    }
                },
                action: () =>
                {
                    if (batch == 1)
                    {
                        sink += new EB_AFIT().Run(singleBox, singleItems).PackedItems.Count;
                    }
                    else
                    {
                        for (int b = 0; b < batch; b++)
                        {
                            sink += new EB_AFIT().Run(batchBoxes![b], batchItems![b]).PackedItems.Count;
                        }
                    }
                },
                iterations: iters,
                batchSize: batch);

            refMedian = med;
            refMinAlloc = minA;
            refMaxAlloc = maxA;
            refIters = iters;
        }

        if (measureAdapter)
        {
            var baseContainer = new Container(cSpec.Id, cSpec.Length, cSpec.Width, cSpec.Height);
            var baseItems = CreateCromulentItems(specs);

            long wStart = Stopwatch.GetTimestamp();
            for (int w = 0; w < 20 && Stopwatch.GetElapsedTime(wStart).TotalMilliseconds < 30; w++)
            {
                sink += FastEbAfitAdapter.Run(baseContainer, baseItems).PackedItems.Count;
            }

            long tProbe = Stopwatch.GetTimestamp();
            sink += FastEbAfitAdapter.Run(baseContainer, baseItems).PackedItems.Count;
            double warmedMs = Math.Max(0.0001, Stopwatch.GetElapsedTime(tProbe).TotalMilliseconds);

            int batch = warmedMs < 0.25 ? Math.Clamp((int)Math.Ceiling(1.0 / warmedMs), 1, 2000) : 1;
            int iters = iterOverride ?? ChooseAdaptiveIterations(warmedMs * batch, minIters: 5, maxIters: 21, targetBudgetMs: 80);

            var (med, minA, maxA) = MeasureBatchedWithSetup(
                setup: null,
                action: () =>
                {
                    for (int b = 0; b < batch; b++)
                    {
                        sink += FastEbAfitAdapter.Run(baseContainer, baseItems).PackedItems.Count;
                    }
                },
                iterations: iters,
                batchSize: batch);

            adapterMedian = med;
            adapterMinAlloc = minA;
            adapterMaxAlloc = maxA;
            adapterIters = iters;
        }

        if (measureFast)
        {
            long wStart = Stopwatch.GetTimestamp();
            for (int w = 0; w < 20 && Stopwatch.GetElapsedTime(wStart).TotalMilliseconds < 30; w++)
            {
                sink += FastEbAfitPacker.Pack(in cSpec, specs, placements, packedPerSpec, out _).PackedCount;
                sink += FastEbAfitPacker.PackCountOnly(in cSpec, specs).PackedCount;
            }

            // Calibrate Pack independently after warmup
            long tPackProbe = Stopwatch.GetTimestamp();
            sink += FastEbAfitPacker.Pack(in cSpec, specs, placements, packedPerSpec, out _).PackedCount;
            double packWarmedMs = Math.Max(0.0001, Stopwatch.GetElapsedTime(tPackProbe).TotalMilliseconds);
            int pBatch = packWarmedMs < 0.25 ? Math.Clamp((int)Math.Ceiling(1.0 / packWarmedMs), 1, 10_000) : 1;
            int pIters = iterOverride ?? ChooseAdaptiveIterations(packWarmedMs * pBatch, minIters: 7, maxIters: 25, targetBudgetMs: 80);

            var (pMed, pMinA, pMaxA) = MeasureBatchedWithSetup(
                setup: null,
                action: () =>
                {
                    for (int b = 0; b < pBatch; b++)
                    {
                        sink += FastEbAfitPacker.Pack(in cSpec, specs, placements, packedPerSpec, out _).PackedCount;
                    }
                },
                iterations: pIters,
                batchSize: pBatch);

            // Calibrate PackCountOnly independently after warmup
            long tCountProbe = Stopwatch.GetTimestamp();
            sink += FastEbAfitPacker.PackCountOnly(in cSpec, specs).PackedCount;
            double countWarmedMs = Math.Max(0.0001, Stopwatch.GetElapsedTime(tCountProbe).TotalMilliseconds);
            int cBatch = countWarmedMs < 0.25 ? Math.Clamp((int)Math.Ceiling(1.0 / countWarmedMs), 1, 10_000) : 1;
            int cIters = iterOverride ?? ChooseAdaptiveIterations(countWarmedMs * cBatch, minIters: 7, maxIters: 25, targetBudgetMs: 80);

            var (cMed, cMinA, cMaxA) = MeasureBatchedWithSetup(
                setup: null,
                action: () =>
                {
                    for (int b = 0; b < cBatch; b++)
                    {
                        sink += FastEbAfitPacker.PackCountOnly(in cSpec, specs).PackedCount;
                    }
                },
                iterations: cIters,
                batchSize: cBatch);

            packMedian = pMed;
            packMinAlloc = pMinA;
            packMaxAlloc = pMaxA;
            packIters = pIters;
            packBatch = pBatch;

            countMedian = cMed;
            countMinAlloc = cMinA;
            countMaxAlloc = cMaxA;
            countIters = cIters;
        }

        Volatile.Write(ref s_sink, sink);

        double? speedupPack = (isComparableCase && refMedian.HasValue && packMedian.HasValue && packMedian.Value > 0)
            ? refMedian.Value / packMedian.Value
            : null;
        double? speedupAdapter = (isComparableCase && refMedian.HasValue && adapterMedian.HasValue && adapterMedian.Value > 0)
            ? refMedian.Value / adapterMedian.Value
            : null;

        return new CaseBenchmarkMetrics(
            refMedian, refMinAlloc, refMaxAlloc, refIters,
            adapterMedian, adapterMinAlloc, adapterMaxAlloc, adapterIters,
            packMedian, packMinAlloc, packMaxAlloc, packIters, packBatch,
            countMedian, countMinAlloc, countMaxAlloc, countIters,
            speedupPack, speedupAdapter);
    }

    private static int ChooseAdaptiveIterations(double sampleMs, int minIters, int maxIters, double targetBudgetMs)
    {
        if (sampleMs <= 0.0)
        {
            return maxIters;
        }
        int computed = (int)Math.Floor(targetBudgetMs / sampleMs);
        int clamped = Math.Clamp(computed, minIters, maxIters);
        return (clamped & 1) == 0 && clamped < maxIters ? clamped + 1 : clamped;
    }

    private static (double MedianMs, long MinAllocPerOp, long MaxAllocPerOp) MeasureBatchedWithSetup(
        Action? setup,
        Action action,
        int iterations,
        int batchSize)
    {
        var times = new double[iterations];
        long minAlloc = long.MaxValue;
        long maxAlloc = 0;

        for (int i = 0; i < iterations; i++)
        {
            setup?.Invoke();
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            long t0 = Stopwatch.GetTimestamp();
            action();
            TimeSpan elapsed = Stopwatch.GetElapsedTime(t0);
            long a1 = GC.GetAllocatedBytesForCurrentThread();

            double perOpMs = elapsed.TotalMilliseconds / batchSize;
            // Ceiling division ensures a non-zero allocation across a batch is never silently rounded to 0 B.
            long rawAlloc = Math.Max(0L, a1 - a0);
            long perOpAlloc = rawAlloc == 0L ? 0L : (rawAlloc + batchSize - 1L) / batchSize;

            times[i] = perOpMs;
            if (perOpAlloc < minAlloc) minAlloc = perOpAlloc;
            if (perOpAlloc > maxAlloc) maxAlloc = perOpAlloc;
        }

        Array.Sort(times);
        double median = (iterations & 1) == 1
            ? times[iterations / 2]
            : (times[(iterations / 2) - 1] + times[iterations / 2]) * 0.5;

        return (median, Math.Max(0L, minAlloc), maxAlloc);
    }

    private static List<Item> CreateCromulentItems(PackingItemSpec[] specs)
    {
        var list = new List<Item>(specs.Length);
        for (int i = 0; i < specs.Length; i++)
        {
            ref readonly PackingItemSpec s = ref specs[i];
            list.Add(new Item(s.Id, s.Dim1, s.Dim2, s.Dim3, s.Quantity));
        }
        return list;
    }

    private static List<Item> CloneItems(List<Item> source)
    {
        var list = new List<Item>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            Item s = source[i];
            list.Add(new Item(s.ID, s.Dim1, s.Dim2, s.Dim3, s.Quantity));
        }
        return list;
    }
}
