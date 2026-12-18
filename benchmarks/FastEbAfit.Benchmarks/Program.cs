#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using CromulentBisgetti.ContainerPacking.Algorithms;
using CromulentBisgetti.ContainerPacking.Entities;
using FastEbAfit.CromulentBisgetti;

namespace FastEbAfit.Benchmarks;

public static class Program
{
    public static void Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--quick", StringComparison.OrdinalIgnoreCase)))
        {
            QuickRunner.Run();
            return;
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
    }
}

[MemoryDiagnoser]
public class SingleContainerBenchmarks
{
    private Container _box = null!;
    private PackingContainerSpec _boxSpec;

    private List<Item> _uniform15Items = null!;
    private PackingItemSpec[] _uniform15Specs = null!;

    private List<Item> _mixed160Items = null!;
    private PackingItemSpec[] _mixed160Specs = null!;

    private List<Item> _bulk1000Items = null!;
    private PackingItemSpec[] _bulk1000Specs = null!;

    private PackedItemPlacement[] _placementBuffer = null!;

    [GlobalSetup]
    public void Setup()
    {
        _box = new Container(1, 70m, 40m, 60m);
        _boxSpec = new PackingContainerSpec(1, 70m, 40m, 60m);

        _uniform15Items = [new Item(1, 27m, 20m, 12m, 15)];
        _uniform15Specs = [new PackingItemSpec(1, 27m, 20m, 12m, 15)];

        _mixed160Items =
        [
            new Item(1, 22m, 14m, 9m, 25),
            new Item(2, 18m, 12m, 8m, 30),
            new Item(3, 15m, 10m, 6m, 40),
            new Item(4, 28m, 19m, 11m, 12),
            new Item(5, 11m, 9m, 5m, 35),
            new Item(6, 24m, 16m, 7m, 6),
            new Item(7, 19m, 8m, 12m, 8),
            new Item(8, 30m, 20m, 10m, 4)
        ];
        _mixed160Specs = _mixed160Items.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();

        _bulk1000Items = [new Item(1, 19m, 8m, 12m, 1000)];
        _bulk1000Specs = [new PackingItemSpec(1, 19m, 8m, 12m, 1000)];

        _placementBuffer = new PackedItemPlacement[1024];
    }

    [Benchmark]
    public AlgorithmPackingResult Reference_Uniform15() => new EB_AFIT().Run(Clone(_box), Clone(_uniform15Items));

    [Benchmark]
    public FastPackSummary FastPack_Uniform15() => FastEbAfitPacker.Pack(in _boxSpec, _uniform15Specs, _placementBuffer, out _);

    [Benchmark]
    public FastPackSummary FastCountOnly_Uniform15() => FastEbAfitPacker.PackCountOnly(in _boxSpec, _uniform15Specs);

    [Benchmark]
    public AlgorithmPackingResult Reference_Mixed160_8Types() => new EB_AFIT().Run(Clone(_box), Clone(_mixed160Items));

    [Benchmark]
    public AlgorithmPackingResult FastAdapter_Mixed160_8Types() => FastEbAfitAdapter.Run(_box, _mixed160Items);

    [Benchmark]
    public FastPackSummary FastPack_Mixed160_8Types() => FastEbAfitPacker.Pack(in _boxSpec, _mixed160Specs, _placementBuffer, out _);

    [Benchmark]
    public AlgorithmPackingResult Reference_Bulk1000() => new EB_AFIT().Run(Clone(_box), Clone(_bulk1000Items));

    [Benchmark]
    public FastPackSummary FastPack_Bulk1000() => FastEbAfitPacker.Pack(in _boxSpec, _bulk1000Specs, _placementBuffer, out _);

    private static Container Clone(Container c) => new(c.ID, c.Length, c.Width, c.Height);
    private static List<Item> Clone(List<Item> src) => src.Select(i => new Item(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList();
}

[MemoryDiagnoser]
public class MultiContainerBenchmarks
{
    private IReadOnlyList<ContainerTemplate> _templates = null!;
    private IReadOnlyList<WeightedItemSpec> _mixed170 = null!;
    private IReadOnlyList<WeightedItemSpec> _bulk1000 = null!;
    private IReadOnlyList<WeightedItemSpec> _scaling300NoBulk = null!;

    [GlobalSetup]
    public void Setup()
    {
        _templates =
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

        _mixed170 =
        [
            new(1, 24m, 16m, 7m, 0.25m, 4),
            new(2, 19m, 8m, 12m, 0.46m, 155),
            new(3, 55m, 35m, 22m, 8.50m, 4),
            new(4, 48m, 32m, 14m, 4.20m, 7)
        ];

        _bulk1000 = [new(1, 19m, 8m, 12m, 0.46m, 1000)];
        _scaling300NoBulk = [new(1, 27m, 20m, 12m, 4.60m, 300)];
    }

    [Benchmark]
    public MultiContainerPackResult Mixed170_MultiContainer() =>
        MultiContainerPacker.Pack(_mixed170, _templates, new MultiContainerOptions { MaxWeightPerContainer = 35m });

    [Benchmark]
    public MultiContainerPackResult Bulk1000_MultiContainer() =>
        MultiContainerPacker.Pack(_bulk1000, _templates, new MultiContainerOptions { MaxWeightPerContainer = 35m });

    [Benchmark]
    public MultiContainerPackResult Scaling300_NoBulk() =>
        MultiContainerPacker.Pack(_scaling300NoBulk, _templates, new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = false });
}

internal static class QuickRunner
{
    public static void Run()
    {
        Console.WriteLine("Running Quick Release Benchmark (CromulentBisgetti.EB_AFIT vs FastEbAfit)...");
        Console.WriteLine();

        var box = new Container(1, 70m, 40m, 60m);
        var boxSpec = new PackingContainerSpec(1, 70m, 40m, 60m);
        var buffer = new PackedItemPlacement[1024];

        var uniform15 = new List<Item> { new(1, 27m, 20m, 12m, 15) };
        var uniform15Specs = new[] { new PackingItemSpec(1, 27m, 20m, 12m, 15) };

        var mixed160 = new List<Item>
        {
            new(1, 22m, 14m, 9m, 25),
            new(2, 18m, 12m, 8m, 30),
            new(3, 15m, 10m, 6m, 40),
            new(4, 28m, 19m, 11m, 12),
            new(5, 11m, 9m, 5m, 35),
            new(6, 24m, 16m, 7m, 6),
            new(7, 19m, 8m, 12m, 8),
            new(8, 30m, 20m, 10m, 4)
        };
        var mixed160Specs = mixed160.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();

        var bulk1000 = new List<Item> { new(1, 19m, 8m, 12m, 1000) };
        var bulk1000Specs = new[] { new PackingItemSpec(1, 19m, 8m, 12m, 1000) };

        Console.WriteLine("| Scenario | Reference `EB_AFIT` | `FastEbAfit.Run` (Adapter) | `FastEbAfitPacker.Pack` (0-alloc) | Speedup (`Pack` vs Ref) |");
        Console.WriteLine("|---|---:|---:|---:|---:|");

        MeasureSingle("Uniform 15 (27x20x12)", box, boxSpec, uniform15, uniform15Specs, buffer, refIters: 20, fastIters: 200);
        MeasureSingle("Mixed 160 (8 item types)", box, boxSpec, mixed160, mixed160Specs, buffer, refIters: 2, fastIters: 30);
        MeasureSingle("Bulk 1000 (19x8x12)", box, boxSpec, bulk1000, bulk1000Specs, buffer, refIters: 1, fastIters: 100);

        Console.WriteLine();
        Console.WriteLine("MultiContainerPacker (8 templates, 35 kg max weight):");
        Console.WriteLine("| Scenario | Median ms | Alloc | Containers |");
        Console.WriteLine("|---|---:|---:|---:|");

        var templates = new ContainerTemplate[]
        {
            new(1, "S1", 20m, 15m, 10m),
            new(2, "S2", 30m, 20m, 15m),
            new(3, "S3", 40m, 30m, 20m),
            new(4, "M1", 50m, 35m, 25m),
            new(5, "M2", 60m, 40m, 30m),
            new(6, "L1", 70m, 40m, 60m),
            new(7, "L2", 80m, 60m, 50m),
            new(8, "Pallet", 120m, 80m, 180m)
        };

        MeasureMulti("Mixed 170 (4 types, 35kg)",
            [new(1, 24m, 16m, 7m, 0.25m, 4), new(2, 19m, 8m, 12m, 0.46m, 155), new(3, 55m, 35m, 22m, 8.50m, 4), new(4, 48m, 32m, 14m, 4.20m, 7)],
            templates, new MultiContainerOptions { MaxWeightPerContainer = 35m }, 20);
        MeasureMulti("Bulk 1000 (35kg)",
            [new(1, 19m, 8m, 12m, 0.46m, 1000)],
            templates, new MultiContainerOptions { MaxWeightPerContainer = 35m }, 20);
        MeasureMulti("Scaling 300 (bulk off, 35kg)",
            [new(1, 27m, 20m, 12m, 4.60m, 300)],
            templates, new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = false }, 10);
    }

    private static void MeasureSingle(
        string name,
        Container box,
        PackingContainerSpec boxSpec,
        List<Item> items,
        PackingItemSpec[] specs,
        PackedItemPlacement[] buffer,
        int refIters,
        int fastIters)
    {
        // Warmup
        _ = new EB_AFIT().Run(new Container(box.ID, box.Length, box.Width, box.Height), items.Select(i => new Item(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList());
        for (int i = 0; i < 30; i++)
        {
            _ = FastEbAfitAdapter.Run(box, items);
            _ = FastEbAfitPacker.Pack(in boxSpec, specs, buffer, out _);
        }

        var (refMs, refAlloc) = Measure(() => new EB_AFIT().Run(new Container(box.ID, box.Length, box.Width, box.Height), items.Select(i => new Item(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList()), refIters);
        var (runMs, runAlloc) = Measure(() => FastEbAfitAdapter.Run(box, items), fastIters);
        var (packMs, packAlloc) = Measure(() => FastEbAfitPacker.Pack(in boxSpec, specs, buffer, out _), fastIters);

        double speedup = packMs > 0 ? refMs / packMs : 0;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {name} | {refMs:F3} ms ({FormatBytes(refAlloc)}) | {runMs:F3} ms ({FormatBytes(runAlloc)}) | {packMs:F4} ms ({FormatBytes(packAlloc)}) | **{speedup:F1}x** |"));
    }

    private static void MeasureMulti(string name, IReadOnlyList<WeightedItemSpec> items, IReadOnlyList<ContainerTemplate> templates, MultiContainerOptions opts, int iters)
    {
        for (int i = 0; i < 10; i++)
        {
            _ = MultiContainerPacker.Pack(items, templates, opts);
        }

        int containers = 0;
        var (ms, alloc) = Measure(() => { containers = MultiContainerPacker.Pack(items, templates, opts).Containers.Count; }, iters);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {name} | {ms:F3} ms | {FormatBytes(alloc)} | {containers} |"));
    }

    private static (double MedianMs, long AllocBytes) Measure(Action action, int iterations)
    {
        var times = new double[iterations];
        long minAlloc = long.MaxValue;
        for (int i = 0; i < iterations; i++)
        {
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            long t0 = Stopwatch.GetTimestamp();
            action();
            var elapsed = Stopwatch.GetElapsedTime(t0);
            long a1 = GC.GetAllocatedBytesForCurrentThread();
            times[i] = elapsed.TotalMilliseconds;
            if (a1 - a0 < minAlloc) minAlloc = a1 - a0;
        }
        Array.Sort(times);
        return (times[iterations / 2], Math.Max(0L, minAlloc));
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes == 0) return "0 B";
        if (bytes < 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F1} KB");
    }
}
