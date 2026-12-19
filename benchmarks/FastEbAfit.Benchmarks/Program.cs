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

    private List<Item> _unique50Items = null!;
    private PackingItemSpec[] _unique50Specs = null!;

    private List<Item> _mixed160Items = null!;
    private PackingItemSpec[] _mixed160Specs = null!;
    private PackingItemSpec[] _mixed160UprightSpecs = null!;
    private PackingItemSpec[] _mixed160FixedSpecs = null!;

    private List<Item> _bulk1000Items = null!;
    private PackingItemSpec[] _bulk1000Specs = null!;
    private PackingItemSpec[] _bulk1000UprightSpecs = null!;
    private PackingItemSpec[] _bulk1000FixedSpecs = null!;

    private PackedItemPlacement[] _placementBuffer = null!;

    [GlobalSetup]
    public void Setup()
    {
        _box = new Container(1, 70m, 40m, 60m);
        _boxSpec = new PackingContainerSpec(1, 70m, 40m, 60m);

        _uniform15Items = [new Item(1, 27m, 20m, 12m, 15)];
        _uniform15Specs = [new PackingItemSpec(1, 27m, 20m, 12m, 15)];

        _unique50Items = CreateUnique50Items();
        _unique50Specs = _unique50Items.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();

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
        _mixed160UprightSpecs = _mixed160Specs.Select(i => i with { AllowedOrientations = ItemOrientations.UprightOnly }).ToArray();
        _mixed160FixedSpecs = _mixed160Specs.Select(i => i with { AllowedOrientations = ItemOrientations.Fixed }).ToArray();

        _bulk1000Items = [new Item(1, 19m, 8m, 12m, 1000)];
        _bulk1000Specs = [new PackingItemSpec(1, 19m, 8m, 12m, 1000)];
        _bulk1000UprightSpecs = [new PackingItemSpec(1, 19m, 8m, 12m, 1000, ItemOrientations.UprightOnly)];
        _bulk1000FixedSpecs = [new PackingItemSpec(1, 19m, 8m, 12m, 1000, ItemOrientations.Fixed)];

        _placementBuffer = new PackedItemPlacement[1024];
    }

    [Benchmark]
    public AlgorithmPackingResult Reference_Uniform15() => new EB_AFIT().Run(Clone(_box), Clone(_uniform15Items));

    [Benchmark]
    public FastPackSummary FastPack_Uniform15() => FastEbAfitPacker.Pack(in _boxSpec, _uniform15Specs, _placementBuffer, out _);

    [Benchmark]
    public FastPackSummary FastCountOnly_Uniform15() => FastEbAfitPacker.PackCountOnly(in _boxSpec, _uniform15Specs);

    [Benchmark]
    public AlgorithmPackingResult Reference_Unique50() => new EB_AFIT().Run(Clone(_box), Clone(_unique50Items));

    [Benchmark]
    public FastPackSummary FastPack_Unique50() => FastEbAfitPacker.Pack(in _boxSpec, _unique50Specs, _placementBuffer, out _);

    [Benchmark]
    public FastPackSummary FastCountOnly_Unique50() => FastEbAfitPacker.PackCountOnly(in _boxSpec, _unique50Specs);

    [Benchmark]
    public AlgorithmPackingResult Reference_Mixed160_8Types() => new EB_AFIT().Run(Clone(_box), Clone(_mixed160Items));

    [Benchmark]
    public AlgorithmPackingResult FastAdapter_Mixed160_8Types() => FastEbAfitAdapter.Run(_box, _mixed160Items);

    [Benchmark]
    public FastPackSummary FastPack_Mixed160_8Types() => FastEbAfitPacker.Pack(in _boxSpec, _mixed160Specs, _placementBuffer, out _);

    [Benchmark]
    public FastPackSummary FastCountOnly_Mixed160_8Types() => FastEbAfitPacker.PackCountOnly(in _boxSpec, _mixed160Specs);

    [Benchmark]
    public FastPackSummary FastPack_Mixed160_UprightOnly() => FastEbAfitPacker.Pack(in _boxSpec, _mixed160UprightSpecs, _placementBuffer, out _);

    [Benchmark]
    public FastPackSummary FastPack_Mixed160_Fixed() => FastEbAfitPacker.Pack(in _boxSpec, _mixed160FixedSpecs, _placementBuffer, out _);

    [Benchmark]
    public AlgorithmPackingResult Reference_Bulk1000() => new EB_AFIT().Run(Clone(_box), Clone(_bulk1000Items));

    [Benchmark]
    public FastPackSummary FastPack_Bulk1000() => FastEbAfitPacker.Pack(in _boxSpec, _bulk1000Specs, _placementBuffer, out _);

    [Benchmark]
    public FastPackSummary FastPack_Bulk1000_UprightOnly() => FastEbAfitPacker.Pack(in _boxSpec, _bulk1000UprightSpecs, _placementBuffer, out _);

    [Benchmark]
    public FastPackSummary FastPack_Bulk1000_Fixed() => FastEbAfitPacker.Pack(in _boxSpec, _bulk1000FixedSpecs, _placementBuffer, out _);

    internal static List<Item> CreateUniqueItems(int count)
    {
        var list = new List<Item>(count);
        for (int i = 0; i < count; i++)
        {
            decimal d1 = 7m + (i * 7 % 19) + (i % 3) * 0.5m;
            decimal d2 = 6m + (i * 5 % 15) + (i % 4) * 0.25m;
            decimal d3 = 5m + (i * 3 % 11) + (i % 5) * 0.2m;
            list.Add(new Item(i + 1, d1, d2, d3, 1));
        }
        return list;
    }

    internal static List<Item> CreateUnique50Items() => CreateUniqueItems(50);

    private static Container Clone(Container c) => new(c.ID, c.Length, c.Width, c.Height);
    private static List<Item> Clone(List<Item> src) => src.Select(i => new Item(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList();
}

[MemoryDiagnoser]
public class MultiContainerBenchmarks
{
    private IReadOnlyList<ContainerTemplate> _templates = null!;
    private IReadOnlyList<WeightedItemSpec> _mixed170 = null!;
    private IReadOnlyList<WeightedItemSpec> _mixed170Upright = null!;
    private IReadOnlyList<WeightedItemSpec> _mixed170Fixed = null!;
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
        _mixed170Upright = _mixed170.Select(i => i with { AllowedOrientations = ItemOrientations.UprightOnly }).ToArray();
        _mixed170Fixed = _mixed170.Select(i => i with { AllowedOrientations = ItemOrientations.Fixed }).ToArray();

        _bulk1000 = [new(1, 19m, 8m, 12m, 0.46m, 1000)];
        _scaling300NoBulk = [new(1, 27m, 20m, 12m, 4.60m, 300)];
    }

    [Benchmark]
    public MultiContainerPackResult Mixed170_MultiContainer() =>
        MultiContainerPacker.Pack(_mixed170, _templates, new MultiContainerOptions { MaxWeightPerContainer = 35m });

    [Benchmark]
    public MultiContainerPackResult Mixed170_UprightOnly_MultiContainer() =>
        MultiContainerPacker.Pack(_mixed170Upright, _templates, new MultiContainerOptions { MaxWeightPerContainer = 35m });

    [Benchmark]
    public MultiContainerPackResult Mixed170_Fixed_MultiContainer() =>
        MultiContainerPacker.Pack(_mixed170Fixed, _templates, new MultiContainerOptions { MaxWeightPerContainer = 35m });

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

        var smallBox = new Container(2, 50m, 35m, 25m);
        var smallBoxSpec = new PackingContainerSpec(2, 50m, 35m, 25m);
        var smallOrder = new List<Item>
        {
            new(1, 22m, 15m, 10m, 2),
            new(2, 18m, 12m, 8m, 2),
            new(3, 14m, 9m, 7m, 2),
            new(4, 25m, 16m, 11m, 1),
            new(5, 10m, 10m, 10m, 1)
        };
        var smallOrderSpecs = smallOrder.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();

        var mediumOrder = new List<Item>
        {
            new(1, 24m, 16m, 10m, 4),
            new(2, 19m, 13m, 9m, 4),
            new(3, 15m, 11m, 8m, 4),
            new(4, 28m, 18m, 12m, 3),
            new(5, 12m, 10m, 7m, 4),
            new(6, 30m, 20m, 10m, 2),
            new(7, 17m, 14m, 6m, 2),
            new(8, 21m, 15m, 9m, 2)
        };
        var mediumOrderSpecs = mediumOrder.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();

        var uniform15 = new List<Item> { new(1, 27m, 20m, 12m, 15) };
        var uniform15Specs = new[] { new PackingItemSpec(1, 27m, 20m, 12m, 15) };

        var unique20 = SingleContainerBenchmarks.CreateUniqueItems(20);
        var unique20Specs = unique20.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();

        var unique50 = SingleContainerBenchmarks.CreateUniqueItems(50);
        var unique50Specs = unique50.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();

        var palletBox = new Container(3, 120m, 80m, 120m);
        var palletBoxSpec = new PackingContainerSpec(3, 120m, 80m, 120m);
        var pallet400 = new List<Item>
        {
            new(1, 32m, 24m, 18m, 40),
            new(2, 28m, 20m, 15m, 40),
            new(3, 25m, 18m, 14m, 40),
            new(4, 22m, 16m, 12m, 40),
            new(5, 35m, 22m, 16m, 40),
            new(6, 20m, 15m, 10m, 40),
            new(7, 30m, 25m, 12m, 40),
            new(8, 26m, 19m, 13m, 40),
            new(9, 18m, 14m, 11m, 40),
            new(10, 24m, 17m, 15m, 40)
        };
        var pallet400Specs = pallet400.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();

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

        // Pre-warm Tier-1 Dynamic PGO for both engines before Row 1 so neither engine is penalized by Tier-0 JIT
        for (int w = 0; w < 200; w++)
        {
            _ = new EB_AFIT().Run(new Container(smallBox.ID, smallBox.Length, smallBox.Width, smallBox.Height), smallOrder.Select(i => new Item(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList());
            _ = FastEbAfitAdapter.Run(smallBox, smallOrder);
            _ = FastEbAfitPacker.Pack(in smallBoxSpec, smallOrderSpecs, buffer, out _);
            _ = FastEbAfitPacker.Pack(in boxSpec, uniform15Specs, buffer, out _);
        }
        for (int w = 0; w < 100; w++)
        {
            _ = new EB_AFIT().Run(new Container(box.ID, box.Length, box.Width, box.Height), unique20.Select(i => new Item(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList());
            _ = FastEbAfitPacker.Pack(in boxSpec, unique20Specs, buffer, out _);
        }
        System.Threading.Thread.Sleep(150);

        Console.WriteLine("| Scenario | Reference `EB_AFIT` | `FastEbAfitAdapter.Run` (Drop-in) | `FastEbAfitPacker.Pack` (0-alloc) | Speedup (`Pack` vs Ref) | Quality (Fast / Ref) |");
        Console.WriteLine("|---|---:|---:|---:|---:|---|");

        MeasureSingle("Small order (5 SKUs, 8 items)", smallBox, smallBoxSpec, smallOrder, smallOrderSpecs, buffer, refIters: 25, fastIters: 200);
        MeasureSingle("Unique 20 (20 distinct SKUs x 1)", box, boxSpec, unique20, unique20Specs, buffer, refIters: 15, fastIters: 100);
        MeasureSingle("Unique 50 (50 distinct SKUs x 1)", box, boxSpec, unique50, unique50Specs, buffer, refIters: 7, fastIters: 50);
        MeasureSingle("Medium order (8 SKUs, 25 items)", box, boxSpec, mediumOrder, mediumOrderSpecs, buffer, refIters: 15, fastIters: 100);
        MeasureSingle("Uniform 15 (27x20x12)", box, boxSpec, uniform15, uniform15Specs, buffer, refIters: 25, fastIters: 200);
        MeasureSingle("Mixed 160 (8 item types)", box, boxSpec, mixed160, mixed160Specs, buffer, refIters: 3, fastIters: 50);
        MeasureSingle("Pallet Mixed 400 (10 SKUs x 40)", palletBox, palletBoxSpec, pallet400, pallet400Specs, buffer, refIters: 2, fastIters: 30);
        MeasureSingle("Bulk 1000 (19x8x12)", box, boxSpec, bulk1000, bulk1000Specs, buffer, refIters: 2, fastIters: 100);

        Console.WriteLine();
        Console.WriteLine("Single-Container Constrained Rotations (`FastEbAfitPacker`, 0-alloc):");
        Console.WriteLine("| Scenario | `Pack` (0-alloc) | `PackCountOnly` (0-alloc) | Quality (Packed / Vol / Fill%) |");
        Console.WriteLine("|---|---:|---:|---|");

        var mixed160UprightSpecs = mixed160Specs.Select(i => i with { AllowedOrientations = ItemOrientations.UprightOnly }).ToArray();
        var mixed160FixedSpecs = mixed160Specs.Select(i => i with { AllowedOrientations = ItemOrientations.Fixed }).ToArray();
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
        var mixed160MixedMaskSpecs = mixed160Specs
            .Select((item, idx) => item with { AllowedOrientations = mixedMaskPalette[idx % mixedMaskPalette.Length] })
            .ToArray();
        var bulk1000UprightSpecs = new[] { bulk1000Specs[0] with { AllowedOrientations = ItemOrientations.UprightOnly } };
        var bulk1000FixedSpecs = new[] { bulk1000Specs[0] with { AllowedOrientations = ItemOrientations.Fixed } };

        MeasureSingleConstrained("Mixed 160 (UprightOnly)", boxSpec, mixed160UprightSpecs, buffer, fastIters: 30);
        MeasureSingleConstrained("Mixed 160 (Fixed)", boxSpec, mixed160FixedSpecs, buffer, fastIters: 30);
        MeasureSingleConstrained("Mixed 160 (Mixed Masks)", boxSpec, mixed160MixedMaskSpecs, buffer, fastIters: 30);
        MeasureSingleConstrained("Bulk 1000 (UprightOnly)", boxSpec, bulk1000UprightSpecs, buffer, fastIters: 100);
        MeasureSingleConstrained("Bulk 1000 (Fixed)", boxSpec, bulk1000FixedSpecs, buffer, fastIters: 100);

        Console.WriteLine();
        Console.WriteLine("MultiContainerPacker (8 templates, 35 kg max weight):");
        Console.WriteLine("| Scenario | Median ms | Alloc | Containers | Quality (Packed / TotalBoxVol) |");
        Console.WriteLine("|---|---:|---:|---:|---|");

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

        WeightedItemSpec[] mixed170Multi =
        [
            new(1, 24m, 16m, 7m, 0.25m, 4),
            new(2, 19m, 8m, 12m, 0.46m, 155),
            new(3, 55m, 35m, 22m, 8.50m, 4),
            new(4, 48m, 32m, 14m, 4.20m, 7)
        ];
        WeightedItemSpec[] bulk1000Multi = [new(1, 19m, 8m, 12m, 0.46m, 1000)];
        WeightedItemSpec[] scaling300Multi = [new(1, 27m, 20m, 12m, 4.60m, 300)];

        MeasureMulti("Mixed 170 (4 types, 35kg)",
            mixed170Multi,
            templates, new MultiContainerOptions { MaxWeightPerContainer = 35m }, 20);
        MeasureMulti("Bulk 1000 (35kg)",
            bulk1000Multi,
            templates, new MultiContainerOptions { MaxWeightPerContainer = 35m }, 20);
        MeasureMulti("Scaling 300 (bulk off, 35kg)",
            scaling300Multi,
            templates, new MultiContainerOptions { MaxWeightPerContainer = 35m, EnableBulkOptimization = false }, 10);
        MeasureMulti("Mixed 170 (UprightOnly, 35kg)",
            mixed170Multi.Select(i => i with { AllowedOrientations = ItemOrientations.UprightOnly }).ToArray(),
            templates, new MultiContainerOptions { MaxWeightPerContainer = 35m }, 20);
        MeasureMulti("Mixed 170 (Fixed, 35kg)",
            mixed170Multi.Select(i => i with { AllowedOrientations = ItemOrientations.Fixed }).ToArray(),
            templates, new MultiContainerOptions { MaxWeightPerContainer = 35m }, 20);
        MeasureMulti("Bulk 1000 (UprightOnly, 35kg)",
            bulk1000Multi.Select(i => i with { AllowedOrientations = ItemOrientations.UprightOnly }).ToArray(),
            templates, new MultiContainerOptions { MaxWeightPerContainer = 35m }, 20);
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
        // Steady-state warmup for BOTH Reference EB_AFIT and FastEbAfit (Tier-1 Dynamic PGO)
        long refWarmStart = Stopwatch.GetTimestamp();
        for (int i = 0; ; i++)
        {
            _ = new EB_AFIT().Run(
                new Container(box.ID, box.Length, box.Width, box.Height),
                items.Select(x => new Item(x.ID, x.Dim1, x.Dim2, x.Dim3, x.Quantity)).ToList());
            double warmMs = Stopwatch.GetElapsedTime(refWarmStart).TotalMilliseconds;
            if (warmMs >= 1000 || (i >= 2 && warmMs >= 300)) break;
        }
        System.Threading.Thread.Sleep(50);
        if (Stopwatch.GetElapsedTime(refWarmStart).TotalMilliseconds < 1000)
        {
            for (int i = 0; i < 30; i++)
            {
                _ = new EB_AFIT().Run(
                    new Container(box.ID, box.Length, box.Width, box.Height),
                    items.Select(x => new Item(x.ID, x.Dim1, x.Dim2, x.Dim3, x.Quantity)).ToList());
            }
        }
        long warmStart = Stopwatch.GetTimestamp();
        for (int i = 0; i < 60 || Stopwatch.GetElapsedTime(warmStart).TotalMilliseconds < 400; i++)
        {
            _ = FastEbAfitAdapter.Run(box, items);
            _ = FastEbAfitPacker.Pack(in boxSpec, specs, buffer, out _);
        }
        System.Threading.Thread.Sleep(50);
        for (int i = 0; i < 30; i++)
        {
            _ = FastEbAfitAdapter.Run(box, items);
            _ = FastEbAfitPacker.Pack(in boxSpec, specs, buffer, out _);
        }

        AlgorithmPackingResult refResult = null!;
        FastPackSummary packSummary = default;
        long sink = 0;
        Container refBoxClone = null!;
        List<Item> refItemsClone = null!;
        var (refMs, refAlloc, refMaxAlloc) = MeasureWithSetup(
            () =>
            {
                refBoxClone = new Container(box.ID, box.Length, box.Width, box.Height);
                refItemsClone = items.Select(i => new Item(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList();
            },
            () =>
            {
                refResult = new EB_AFIT().Run(refBoxClone, refItemsClone);
                sink += refResult.PackedItems.Count;
            },
            refIters);
        var (runMs, runAlloc, runMaxAlloc) = Measure(() => { sink += FastEbAfitAdapter.Run(box, items).PackedItems.Count; }, fastIters);
        var (packMs, packAlloc, packMaxAlloc) = Measure(() =>
        {
            packSummary = FastEbAfitPacker.Pack(in boxSpec, specs, buffer, out _);
            sink += packSummary.PackedCount;
        }, fastIters);
        if (sink < 0) Console.WriteLine(sink);

        var countOnlySummary = FastEbAfitPacker.PackCountOnly(in boxSpec, specs);
        decimal refVol = refResult.PackedItems.Sum(i => i.Dim1 * i.Dim2 * i.Dim3);
        string parityNote = (countOnlySummary.PackedCount != packSummary.PackedCount || countOnlySummary.PackedVolume != packSummary.PackedVolume)
            ? " [COUNT-ONLY MISMATCH!]"
            : string.Empty;

        string refAllocStr = FormatAllocRange(refAlloc, refMaxAlloc);
        string runAllocStr = FormatAllocRange(runAlloc, runMaxAlloc);
        string packAllocStr = FormatAllocRange(packAlloc, packMaxAlloc);
        double speedup = packMs > 0 ? refMs / packMs : 0;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {name} | {refMs:F3} ms ({refAllocStr}) | {runMs:F3} ms ({runAllocStr}) | {packMs:F4} ms ({packAllocStr}) | **{speedup:F1}x** | {packSummary.PackedCount} ({packSummary.PackedVolume:F0}) / {refResult.PackedItems.Count} ({refVol:F0}){parityNote} |"));
    }

    private static void MeasureSingleConstrained(
        string name,
        PackingContainerSpec boxSpec,
        PackingItemSpec[] specs,
        PackedItemPlacement[] buffer,
        int fastIters)
    {
        long warmStart = Stopwatch.GetTimestamp();
        for (int i = 0; i < 60 || Stopwatch.GetElapsedTime(warmStart).TotalMilliseconds < 250; i++)
        {
            _ = FastEbAfitPacker.Pack(in boxSpec, specs, buffer, out _);
            _ = FastEbAfitPacker.PackCountOnly(in boxSpec, specs);
            if (i >= 2500) break;
        }

        FastPackSummary packSummary = default;
        FastPackSummary countSummary = default;
        long sink = 0;
        var (packMs, packAlloc, packMaxAlloc) = Measure(() =>
        {
            packSummary = FastEbAfitPacker.Pack(in boxSpec, specs, buffer, out _);
            sink += packSummary.PackedCount;
        }, fastIters);
        var (countMs, countAlloc, countMaxAlloc) = Measure(() =>
        {
            countSummary = FastEbAfitPacker.PackCountOnly(in boxSpec, specs);
            sink += countSummary.PackedCount;
        }, fastIters);
        if (sink < 0) Console.WriteLine(sink);

        string parityNote = (countSummary.PackedCount != packSummary.PackedCount || countSummary.PackedVolume != packSummary.PackedVolume)
            ? " [COUNT-ONLY MISMATCH!]"
            : string.Empty;

        string packAllocStr = FormatAllocRange(packAlloc, packMaxAlloc);
        string countAllocStr = FormatAllocRange(countAlloc, countMaxAlloc);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {name} | {packMs:F4} ms ({packAllocStr}) | {countMs:F4} ms ({countAllocStr}) | {packSummary.PackedCount}/{packSummary.TotalItemCount} ({packSummary.PackedVolume:F0}, {packSummary.PercentContainerVolumePacked:F2}%){parityNote} |"));
    }

    private static void MeasureMulti(string name, IReadOnlyList<WeightedItemSpec> items, IReadOnlyList<ContainerTemplate> templates, MultiContainerOptions opts, int iters)
    {
        long warmStart = Stopwatch.GetTimestamp();
        for (int i = 0; i < 30 || Stopwatch.GetElapsedTime(warmStart).TotalMilliseconds < 100; i++)
        {
            _ = MultiContainerPacker.Pack(items, templates, opts);
            if (i >= 1000) break;
        }

        MultiContainerPackResult lastResult = null!;
        int containers = 0;
        long sink = 0;
        var (ms, alloc, maxAlloc) = Measure(() =>
        {
            lastResult = MultiContainerPacker.Pack(items, templates, opts);
            containers = lastResult.Containers.Count;
            sink += containers;
        }, iters);
        if (sink < 0) Console.WriteLine(sink);

        int packedUnits = lastResult.Containers.Sum(c => c.Placements.Count);
        int oversized = lastResult.Containers.Count(c => c.IsOversized);
        decimal totalBoxVol = lastResult.Containers.Sum(c => c.Length * c.Width * c.Height);
        string containerCol = oversized > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{containers} ({oversized} ov)")
            : string.Create(CultureInfo.InvariantCulture, $"{containers}");
        string statusNote = lastResult.IsSuccessful ? string.Empty : " [FAIL]";
        string allocStr = FormatAllocRange(alloc, maxAlloc);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {name} | {ms:F3} ms | {allocStr} | {containerCol} | {packedUnits} / {totalBoxVol:F0}{statusNote} |"));
    }

    private static string FormatAllocRange(long minAlloc, long maxAlloc)
        => maxAlloc != minAlloc
            ? $"{FormatBytes(minAlloc)}..{FormatBytes(maxAlloc)}"
            : FormatBytes(minAlloc);

    private static (double MedianMs, long MinAllocBytes, long MaxAllocBytes) Measure(Action action, int iterations)
        => MeasureWithSetup(null, action, iterations);

    private static (double MedianMs, long MinAllocBytes, long MaxAllocBytes) MeasureWithSetup(Action? setup, Action action, int iterations)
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
            var elapsed = Stopwatch.GetElapsedTime(t0);
            long a1 = GC.GetAllocatedBytesForCurrentThread();
            long delta = Math.Max(0L, a1 - a0);
            times[i] = elapsed.TotalMilliseconds;
            if (delta < minAlloc) minAlloc = delta;
            if (delta > maxAlloc) maxAlloc = delta;
        }
        Array.Sort(times);
        double median = (iterations & 1) == 1
            ? times[iterations / 2]
            : (times[(iterations / 2) - 1] + times[iterations / 2]) * 0.5;
        return (median, Math.Max(0L, minAlloc), maxAlloc);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes == 0) return "0 B";
        if (bytes < 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F1} KB");
    }
}
