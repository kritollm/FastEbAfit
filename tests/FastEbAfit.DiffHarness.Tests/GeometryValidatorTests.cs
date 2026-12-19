#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using CromulentBisgetti.ContainerPacking.Algorithms;
using CromulentBisgetti.ContainerPacking.Entities;
using Xunit;

namespace FastEbAfit.DiffHarness.Tests;

public sealed class GeometryValidatorTests
{
    private static OrderCase Skyline14x5x1Case() => new(
        "EqualNeighborSkyline_14x5x1",
        new PackingContainerSpec(1, 14m, 5m, 1m),
        [
            new PackingItemSpec(1, 6m, 5m, 1m, 1, ItemOrientations.All),
            new PackingItemSpec(2, 5m, 3m, 1m, 1, ItemOrientations.All),
            new PackingItemSpec(3, 3m, 5m, 1m, 1, ItemOrientations.All),
            new PackingItemSpec(4, 4m, 2m, 1m, 1, ItemOrientations.All)
        ],
        TotalExpandedUnits: 4,
        HasOrientationConstraints: false);

    [Fact]
    public void Skyline14x5x1_CatchesReferenceOverlapAndValidatesFastEbAfit()
    {
        OrderCase orderCase = Skyline14x5x1Case();
        var refContainer = new Container(1, 14m, 5m, 1m);
        var refItems = orderCase.Items.Select(i => new Item(i.Id, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList();
        AlgorithmPackingResult refResult = new EB_AFIT().Run(refContainer, refItems);

        EngineValidationSummary refVal = GeometryValidator.ValidateReferenceResult(in orderCase, refResult);
        Assert.False(refVal.IsValid);
        Assert.Equal(1, refVal.OverlapCount);
        Assert.Contains(refVal.Violations, v => v.Kind == ViolationKind.Overlap && v.Message.Contains("3") && v.Message.Contains("4"));

        PackingContainerSpec cSpec = orderCase.Container;
        PackingItemSpec[] specs = orderCase.Items.ToArray();
        var placements = new PackedItemPlacement[orderCase.TotalExpandedUnits];
        var perSpec = new int[specs.Length];
        FastPackSummary pack = FastEbAfitPacker.Pack(in cSpec, specs, placements, perSpec, out int written);
        FastPackSummary countOnly = FastEbAfitPacker.PackCountOnly(in cSpec, specs);

        EngineValidationSummary fastVal = GeometryValidator.ValidateFastResult(
            in orderCase, pack, placements, perSpec, written, countOnly, adapterResult: null);
        Assert.True(fastVal.IsValid);
        Assert.Equal(0, fastVal.TotalViolationCount);
    }

    [Fact]
    public void TouchingFacesEdgesAndCorners_AreValidWithZeroOverlaps()
    {
        var orderCase = new OrderCase(
            "Touching",
            new PackingContainerSpec(1, 2m, 2m, 2m),
            [new PackingItemSpec(1, 1m, 1m, 1m, 8, ItemOrientations.All)],
            8,
            false);

        var placements = new PackedItemPlacement[8];
        int idx = 0;
        for (int x = 0; x < 2; x++)
        {
            for (int y = 0; y < 2; y++)
            {
                for (int z = 0; z < 2; z++)
                {
                    placements[idx++] = new PackedItemPlacement(1, 1m, 1m, 1m, x, y, z, 1m, 1m, 1m);
                }
            }
        }

        int[] perSpec = [8];
        var summary = new FastPackSummary(true, 8, 8, 0, 8m, 8m, 8m, 100m, 100m);
        EngineValidationSummary val = GeometryValidator.ValidateFastResult(in orderCase, summary, placements, perSpec, 8, summary, null);
        Assert.True(val.IsValid);
    }

    [Fact]
    public void Synthetic1e28OverlapAndOutOfBounds_AreCaughtExactly()
    {
        const decimal eps = 0.0000000000000000000000000001m;

        // 1e-28 overlap: item 1 has exact decimal extent 1.0000000000000000000000000001m (10^28 + 1), item 2 starts at 1m
        const decimal onePlusEps = 1.0000000000000000000000000001m;
        var overlapCase = new OrderCase(
            "Overlap1e28",
            new PackingContainerSpec(1, 3m, 1m, 1m),
            [
                new PackingItemSpec(1, onePlusEps, 1m, 1m, 1, ItemOrientations.Fixed),
                new PackingItemSpec(2, 1m, 1m, 1m, 1, ItemOrientations.Fixed)
            ],
            2,
            true);
        PackedItemPlacement[] overlapPlacements =
        [
            new(1, onePlusEps, 1m, 1m, 0m, 0m, 0m, onePlusEps, 1m, 1m),
            new(2, 1m, 1m, 1m, 1m, 0m, 0m, 1m, 1m, 1m)
        ];
        var overlapSummary = new FastPackSummary(true, 2, 2, 0, 2m + eps, 3m, 2m + eps, 66.67m, 100m);
        EngineValidationSummary overlapVal = GeometryValidator.ValidateFastResult(
            in overlapCase, overlapSummary, overlapPlacements, [1, 1], 2, overlapSummary, null);
        Assert.False(overlapVal.IsValid);
        Assert.Equal(1, overlapVal.OverlapCount);

        // Positive 1e-28 OOB where ordinary decimal addition (10m + 1e-28m == 10m) silently rounds!
        Assert.Equal(10m, 10m + eps);
        var oobCase = new OrderCase(
            "Oob1e28",
            new PackingContainerSpec(1, 10m, 1m, 1m),
            [new PackingItemSpec(1, eps, 1m, 1m, 1, ItemOrientations.Fixed)],
            1,
            true);
        PackedItemPlacement[] oobPlacements =
        [
            new(1, eps, 1m, 1m, 10m, 0m, 0m, eps, 1m, 1m)
        ];
        var oobSummary = new FastPackSummary(true, 1, 1, 0, eps, 10m, eps, 0m, 100m);
        EngineValidationSummary oobVal = GeometryValidator.ValidateFastResult(
            in oobCase, oobSummary, oobPlacements, [1], 1, oobSummary, null);
        Assert.False(oobVal.IsValid);
        Assert.Contains(oobVal.Violations, v => v.Kind == ViolationKind.OutOfBounds);

        // Negative coordinate
        PackedItemPlacement[] negPlacements =
        [
            new(1, eps, 1m, 1m, -eps, 0m, 0m, eps, 1m, 1m)
        ];
        EngineValidationSummary negVal = GeometryValidator.ValidateFastResult(
            in oobCase, oobSummary, negPlacements, [1], 1, oobSummary, null);
        Assert.False(negVal.IsValid);
        Assert.Contains(negVal.Violations, v => v.Kind == ViolationKind.NegativeCoordinate);
    }

    [Fact]
    public void SweepAndPrune_MatchesBruteForceOnTallVerticalStacksOver64Items()
    {
        var rng = new Random(9911);
        var container = new PackingContainerSpec(1, 10m, 10m, 100m);
        var placements = new PackedItemPlacement[120];

        // Pack many items sharing identical X intervals [0, 2) stacked along Y with deliberate random overlaps
        for (int i = 0; i < placements.Length; i++)
        {
            decimal x = i < 80 ? 0m : rng.Next(0, 8);
            decimal y = rng.Next(0, 95);
            decimal z = rng.Next(0, 8);
            placements[i] = new PackedItemPlacement(i + 1, 2m, 2m, 2m, x, y, z, 2m, 2m, 2m);
        }

        int brute = GeometryValidator.CountOverlapsBruteForceExact(placements);
        int sweep = GeometryValidator.CountOverlapsSweepAndPruneExact(in container, placements);
        Assert.True(brute > 0);
        Assert.Equal(brute, sweep);
    }

    [Fact]
    public void MixedMaskReportedPackedPerSpec_CatchesMisattributedOrientation()
    {
        // Two specs share (Id=1, 2x3x4): index 0 is Fixed (Dim1=2->X, Dim2=3->Z, Dim3=4->Y), index 1 is All.
        // Solver reports packedPerSpec = [1, 0] (claiming the Fixed unit was packed) but emits sideways (4, 2, 3)!
        var orderCase = new OrderCase(
            "MixedMaskAttribution",
            new PackingContainerSpec(1, 10m, 10m, 10m),
            [
                new PackingItemSpec(1, 2m, 3m, 4m, 1, ItemOrientations.Fixed),
                new PackingItemSpec(1, 2m, 3m, 4m, 1, ItemOrientations.All)
            ],
            2,
            true);

        PackedItemPlacement[] placements =
        [
            new(1, 2m, 3m, 4m, 0m, 0m, 0m, 4m, 2m, 3m) // Illegal for Fixed!
        ];
        var summary = new FastPackSummary(false, 2, 1, 1, 24m, 1000m, 48m, 2.4m, 50m);
        EngineValidationSummary val = GeometryValidator.ValidateFastResult(
            in orderCase, summary, placements, [1, 0], 1, summary, null);

        Assert.False(val.IsValid);
        Assert.Equal(1, val.OrientationErrorCount);
        Assert.Contains(val.Violations, v => v.Kind == ViolationKind.DisallowedOrientation);
    }

    [Fact]
    public void GenuineMultiMaskEdmondsKarpMaxFlow_DistinguishesValidAndInvalidAssignments()
    {
        // Two specs share (Id=1, 2x3x4): spec 0 is All (qty 1), spec 1 is Fixed (qty 1, expected (2,4,3)).
        // BOTH have positive reported packedPerSpec = [1, 1], forcing the Edmonds-Karp max-flow path.
        var orderCase = new OrderCase(
            "TrueMultiMask",
            new PackingContainerSpec(1, 20m, 20m, 20m),
            [
                new PackingItemSpec(1, 2m, 3m, 4m, 1, ItemOrientations.All),
                new PackingItemSpec(1, 2m, 3m, 4m, 1, ItemOrientations.Fixed)
            ],
            2,
            true);
        var summary = new FastPackSummary(true, 2, 2, 0, 48m, 8000m, 48m, 0.6m, 100m);

        // Valid: 1 sideways (4,2,3) assigned to All + 1 fixed (2,4,3) assigned to Fixed
        PackedItemPlacement[] validPlacements =
        [
            new(1, 2m, 3m, 4m, 0m, 0m, 0m, 4m, 2m, 3m),
            new(1, 2m, 3m, 4m, 5m, 0m, 0m, 2m, 4m, 3m)
        ];
        EngineValidationSummary ok = GeometryValidator.ValidateFastResult(
            in orderCase, summary, validPlacements, [1, 1], 2, summary, null);
        Assert.True(ok.IsValid);

        // Invalid: 2 sideways placements cannot both fit into {All:1, Fixed:1}
        PackedItemPlacement[] invalidPlacements =
        [
            new(1, 2m, 3m, 4m, 0m, 0m, 0m, 4m, 2m, 3m),
            new(1, 2m, 3m, 4m, 5m, 0m, 0m, 4m, 2m, 3m)
        ];
        EngineValidationSummary bad = GeometryValidator.ValidateFastResult(
            in orderCase, summary, invalidPlacements, [1, 1], 2, summary, null);
        Assert.False(bad.IsValid);
        Assert.True(bad.OrientationErrorCount > 0);
        Assert.Contains(bad.Violations, v => v.Kind == ViolationKind.DisallowedOrientation);
    }

    [Fact]
    public void IdenticallyWrongSummaryPackedVolume_IsCaughtIndependently()
    {
        var orderCase = new OrderCase(
            "WrongSummaryVol",
            new PackingContainerSpec(1, 1m, 1m, 1m),
            [new PackingItemSpec(1, 1m, 1m, 1m, 1, ItemOrientations.All)],
            1,
            false);
        PackedItemPlacement[] placements = [new(1, 1m, 1m, 1m, 0m, 0m, 0m, 1m, 1m, 1m)];
        var wrongSummary = new FastPackSummary(true, 1, 1, 0, 999m, 1m, 1m, 100m, 100m);

        EngineValidationSummary val = GeometryValidator.ValidateFastResult(
            in orderCase, wrongSummary, placements, [1], 1, wrongSummary, null);
        Assert.False(val.IsValid);
        Assert.Contains(val.Violations, v => v.Kind == ViolationKind.SummaryMismatch && v.Message.Contains("999"));
    }

    [Fact]
    public void AdapterParity_CatchesWrongUnpackedIdAndPercentages_EvenPast50Violations()
    {
        var orderCase = new OrderCase(
            "AdapterParity",
            new PackingContainerSpec(1, 10m, 10m, 10m),
            [
                new PackingItemSpec(1, 2m, 2m, 2m, 1, ItemOrientations.All),
                new PackingItemSpec(2, 3m, 3m, 3m, 1, ItemOrientations.All)
            ],
            2,
            false);
        PackedItemPlacement[] placements = [new(1, 2m, 2m, 2m, 0m, 0m, 0m, 2m, 2m, 2m)];
        var summary = new FastPackSummary(false, 2, 1, 1, 8m, 1000m, 35m, 0.8m, 22.86m);

        // Wrong unpacked ID (reports item 1 unpacked instead of item 2!)
        var badUnpacked = new AlgorithmPackingResult
        {
            IsCompletePack = false,
            PercentContainerVolumePacked = 0.8m,
            PercentItemVolumePacked = 22.86m,
            PackedItems = [new Item(1, 2m, 2m, 2m, 1) { IsPacked = true, CoordX = 0, CoordY = 0, CoordZ = 0, PackDimX = 2, PackDimY = 2, PackDimZ = 2 }],
            UnpackedItems = [new Item(1, 2m, 2m, 2m, 1) { IsPacked = false }]
        };
        var v1 = GeometryValidator.ValidateFastResult(in orderCase, summary, placements, [1, 0], 1, summary, badUnpacked);
        Assert.True(v1.HasAdapterParityMismatch);

        // Wrong percentage
        var badPct = new AlgorithmPackingResult
        {
            IsCompletePack = false,
            PercentContainerVolumePacked = 99m,
            PercentItemVolumePacked = 22.86m,
            PackedItems = [new Item(1, 2m, 2m, 2m, 1) { IsPacked = true, CoordX = 0, CoordY = 0, CoordZ = 0, PackDimX = 2, PackDimY = 2, PackDimZ = 2 }],
            UnpackedItems = [new Item(2, 3m, 3m, 3m, 1) { IsPacked = false }]
        };
        var v2 = GeometryValidator.ValidateFastResult(in orderCase, summary, placements, [1, 0], 1, summary, badPct);
        Assert.True(v2.HasAdapterParityMismatch);

        // HasAdapterParityMismatch must remain true even when >50 earlier violations fill the diagnostic cap
        var bigCase = new OrderCase(
            "ManyViolationsPlusAdapter",
            new PackingContainerSpec(1, 1m, 1m, 1m),
            [new PackingItemSpec(1, 2m, 2m, 2m, 60, ItemOrientations.All)],
            60,
            false);
        var bigPlacements = Enumerable.Range(0, 60)
            .Select(_ => new PackedItemPlacement(1, 2m, 2m, 2m, -1m, 0m, 0m, 2m, 2m, 2m))
            .ToArray();
        var bigSummary = new FastPackSummary(true, 60, 60, 0, 480m, 1m, 480m, 100m, 100m);
        var badAdapter = new AlgorithmPackingResult
        {
            IsCompletePack = false,
            PackedItems = [],
            UnpackedItems = []
        };
        var v3 = GeometryValidator.ValidateFastResult(in bigCase, bigSummary, bigPlacements, [60], 60, bigSummary, badAdapter);
        Assert.Equal(GeometryValidator.MaxStoredDiagnostics, v3.Violations.Count);
        Assert.True(v3.HasAdapterParityMismatch);
    }

    [Fact]
    public void SweepAndPrune_Boundary64And65Items_MatchesBruteForce()
    {
        var rng = new Random(6465);
        var container = new PackingContainerSpec(1, 20m, 20m, 20m);
        foreach (int n in new[] { 64, 65 })
        {
            var placements = new PackedItemPlacement[n];
            for (int i = 0; i < n; i++)
            {
                placements[i] = new PackedItemPlacement(i + 1, 3m, 3m, 3m, rng.Next(0, 17), rng.Next(0, 17), rng.Next(0, 17), 3m, 3m, 3m);
            }
            Assert.Equal(
                GeometryValidator.CountOverlapsBruteForceExact(placements),
                GeometryValidator.CountOverlapsSweepAndPruneExact(in container, placements));
        }
    }

    [Fact]
    public void PackVsCountOnlyMismatch_AndNoneOrientationPlaced_AreCaught()
    {
        var orderCase = new OrderCase(
            "ParityAndNone",
            new PackingContainerSpec(1, 10m, 10m, 10m),
            [new PackingItemSpec(1, 2m, 2m, 2m, 1, ItemOrientations.None)],
            1,
            true);

        PackedItemPlacement[] placements =
        [
            new(1, 2m, 2m, 2m, 0m, 0m, 0m, 2m, 2m, 2m)
        ];
        var s1 = new FastPackSummary(true, 1, 1, 0, 8m, 1000m, 8m, 0.8m, 100m);
        var s2 = new FastPackSummary(false, 1, 0, 1, 0m, 1000m, 8m, 0m, 0m);

        EngineValidationSummary val = GeometryValidator.ValidateFastResult(
            in orderCase, s1, placements, [1], 1, s2, null);

        Assert.False(val.IsValid);
        Assert.Contains(val.Violations, v => v.Kind == ViolationKind.PackVsCountOnlyMismatch);
        Assert.Contains(val.Violations, v => v.Kind == ViolationKind.NoneOrientationPlaced);
    }

    [Fact]
    public void ReferenceUnpackedSupplyMismatch_IsCaught()
    {
        var orderCase = new OrderCase(
            "RefUnpackedMismatch",
            new PackingContainerSpec(1, 10m, 10m, 10m),
            [new PackingItemSpec(1, 2m, 2m, 2m, 2, ItemOrientations.All)],
            2,
            false);

        var refRes = new AlgorithmPackingResult
        {
            IsCompletePack = false,
            PackedItems = [new Item(1, 2m, 2m, 2m, 1) { CoordX = 0, CoordY = 0, CoordZ = 0, PackDimX = 2, PackDimY = 2, PackDimZ = 2 }],
            UnpackedItems = [] // Missing 1 unpacked unit!
        };

        EngineValidationSummary val = GeometryValidator.ValidateReferenceResult(in orderCase, refRes);
        Assert.False(val.IsValid);
        Assert.Contains(val.Violations, v => v.Kind == ViolationKind.UnpackedSupplyMismatch);
    }

    [Fact]
    public void ReferenceConstructorOverflow_HandledAsRefExceptionWhileFastSucceeds()
    {
        // 1e20 x 1e10 x 1e-20 has exact representable volume 1e10, yet CromulentBisgetti.Container ctor throws OverflowException.
        var orderCase = new OrderCase(
            "ExtremeCtorOverflow",
            new PackingContainerSpec(1, 100_000_000_000_000_000_000m, 10_000_000_000m, 0.00000000000000000001m),
            [new PackingItemSpec(1, 100_000_000_000_000_000_000m, 10_000_000_000m, 0.00000000000000000001m, 1, ItemOrientations.All)],
            1,
            false);

        var opts = new CliOptions(null, InputFormat.Auto, null, 1, FuzzProfile.Mixed, false, null, 500, 1000, false, null, false, 25, false, false, false);
        HarnessReport report = ComparisonRunner.Execute(opts, [orderCase]);

        Assert.Equal(ExitCodes.Success, report.ExitCode);
        var c = Assert.Single(report.Cases);
        Assert.Equal(FastEngineStatus.Valid, c.FastStatus);
        Assert.Equal(ReferenceEngineStatus.Exception, c.ReferenceStatus);
        Assert.Equal(ComparisonOutcome.NotComparableRefException, c.Outcome);
        Assert.Equal("10000000000", c.FastExactVolume);
    }

    [Fact]
    public void SubDecimalExactVolume_ReportedAccuratelyWithoutUnderflowingToZero()
    {
        var orderCase = new OrderCase(
            "SubDecimalVolume",
            new PackingContainerSpec(1, 0.00000000000000000001m, 0.0000000001m, 1m),
            [new PackingItemSpec(1, 0.00000000000000000001m, 0.0000000001m, 1m, 1, ItemOrientations.All)],
            1,
            false);

        var opts = new CliOptions(null, InputFormat.Auto, null, 1, FuzzProfile.Mixed, false, null, 500, 1000, false, null, false, 25, false, false, false);
        HarnessReport report = ComparisonRunner.Execute(opts, [orderCase]);

        var c = Assert.Single(report.Cases);
        Assert.Equal(FastEngineStatus.Valid, c.FastStatus);
        Assert.Equal(0m, c.FastReportedVolume);
        Assert.Equal("0.000000000000000000000000000001", c.FastExactVolume);
    }
}
