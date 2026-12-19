#nullable enable

using System;
using System.IO;
using Xunit;

namespace FastEbAfit.DiffHarness.Tests;

public sealed class LayoutComparerAndExitCodeTests
{
    private static string SamplePath(string fileName) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools", "FastEbAfit.DiffHarness", "samples", fileName));

    [Fact]
    public void ClassifyEqualVolume_HandlesAllThreeClasses()
    {
        PackedItemPlacement[] a =
        [
            new(1, 3m, 2m, 1m, 0m, 0m, 0m, 3m, 1m, 2m),
            new(2, 4m, 2m, 1m, 3m, 0m, 0m, 4m, 1m, 2m)
        ];

        // ExactLayoutMatch (reordered)
        PackedItemPlacement[] exactReordered = [a[1], a[0]];
        Assert.Equal(ComparisonOutcome.ExactLayoutMatch, LayoutComparer.ClassifyEqualVolume(a, exactReordered));

        // SameItemsDifferentCoords
        PackedItemPlacement[] diffCoords =
        [
            new(1, 3m, 2m, 1m, 4m, 0m, 0m, 3m, 1m, 2m),
            new(2, 4m, 2m, 1m, 0m, 0m, 0m, 4m, 1m, 2m)
        ];
        Assert.Equal(ComparisonOutcome.SameItemsDifferentCoords, LayoutComparer.ClassifyEqualVolume(a, diffCoords));

        // SameVolumeDifferentSelection
        PackedItemPlacement[] diffSel =
        [
            new(1, 3m, 2m, 1m, 0m, 0m, 0m, 3m, 1m, 2m),
            new(3, 4m, 2m, 1m, 3m, 0m, 0m, 4m, 1m, 2m)
        ];
        Assert.Equal(ComparisonOutcome.SameVolumeDifferentSelection, LayoutComparer.ClassifyEqualVolume(a, diffSel));
    }

    [Fact]
    public void EmpiricalCounterexample_1x2x6DuplicateIdPermutation_ClassifiesAsDifferentSelection()
    {
        var orderCase = new OrderCase(
            "DupIdPermutation_1x2x6",
            new PackingContainerSpec(1, 1m, 2m, 6m),
            [
                new PackingItemSpec(7, 3m, 2m, 1m, 1, ItemOrientations.All),
                new PackingItemSpec(7, 2m, 3m, 1m, 1, ItemOrientations.All),
                new PackingItemSpec(7, 3m, 2m, 1m, 1, ItemOrientations.All)
            ],
            3,
            false);

        var opts = new CliOptions(null, InputFormat.Auto, null, 1, FuzzProfile.Mixed, false, null, 500, 1000, false, null, false, 25, false, false, false);
        HarnessReport report = ComparisonRunner.Execute(opts, [orderCase]);

        Assert.Equal(ExitCodes.Success, report.ExitCode);
        var c = Assert.Single(report.Cases);
        Assert.Equal("12", c.FastExactVolume);
        Assert.Equal("12", c.RefExactVolume);
        Assert.Equal(ComparisonOutcome.SameVolumeDifferentSelection, c.Outcome);
    }

    [Fact]
    public void EmpiricalCounterexample_11x5x11InterleavedDuplicates_ReturnsExit3AndMergedReturnsExit0()
    {
        var interleaved = new OrderCase(
            "Interleaved_11x5x11",
            new PackingContainerSpec(1, 11m, 5m, 11m),
            [
                new PackingItemSpec(1, 3m, 5m, 6m, 1, ItemOrientations.All),
                new PackingItemSpec(2, 4m, 6m, 4m, 1, ItemOrientations.All),
                new PackingItemSpec(1, 3m, 5m, 6m, 3, ItemOrientations.All)
            ],
            5,
            false);

        var strictOpts = new CliOptions(null, InputFormat.Auto, null, 1, FuzzProfile.Mixed, false, null, 500, 1000, AllowVolumeLoss: false, null, false, 25, false, false, false);
        HarnessReport strictReport = ComparisonRunner.Execute(strictOpts, [interleaved]);
        Assert.Equal(ExitCodes.VolumeRegression, strictReport.ExitCode);
        var c = Assert.Single(strictReport.Cases);
        Assert.Equal(FastEngineStatus.Valid, c.FastStatus);
        Assert.Equal(ReferenceEngineStatus.Valid, c.ReferenceStatus);
        Assert.Equal("360", c.FastExactVolume);
        Assert.Equal("366", c.RefExactVolume);
        Assert.Equal(ComparisonOutcome.FastVolumeLoss, c.Outcome);
        Assert.Single(strictReport.ReplayableFailures);

        // With --allow-volume-loss -> exit 0
        var allowOpts = strictOpts with { AllowVolumeLoss = true };
        HarnessReport allowReport = ComparisonRunner.Execute(allowOpts, [interleaved]);
        Assert.Equal(ExitCodes.Success, allowReport.ExitCode);

        // Merged duplicate rows -> both engines get 360 -> exit 0
        var merged = new OrderCase(
            "Merged_11x5x11",
            new PackingContainerSpec(1, 11m, 5m, 11m),
            [
                new PackingItemSpec(1, 3m, 5m, 6m, 4, ItemOrientations.All),
                new PackingItemSpec(2, 4m, 6m, 4m, 1, ItemOrientations.All)
            ],
            5,
            false);
        HarnessReport mergedReport = ComparisonRunner.Execute(strictOpts, [merged]);
        Assert.Equal(ExitCodes.Success, mergedReport.ExitCode);
        var mc = Assert.Single(mergedReport.Cases);
        Assert.Equal("360", mc.FastExactVolume);
        Assert.Equal("360", mc.RefExactVolume);
    }

    [Fact]
    public void BundledSamples_RunCleanlyWithExitCode0()
    {
        using (var out1 = new StringWriter())
        using (var err1 = new StringWriter())
        {
            int code1 = HarnessApp.Run(["--input", SamplePath("skyline-overlap-repro.json")], out1, err1);
            Assert.Equal(ExitCodes.Success, code1);
            Assert.Contains("OVERLAP(1)", out1.ToString());
            Assert.Contains("NotComparableRefInvalid", out1.ToString());
        }

        using (var out2 = new StringWriter())
        using (var err2 = new StringWriter())
        {
            int code2 = HarnessApp.Run(["--input", SamplePath("mixed-orders.json")], out2, err2);
            Assert.Equal(ExitCodes.Success, code2);
            Assert.Contains("NotComparableConstrained", out2.ToString());
        }

        using (var out3 = new StringWriter())
        using (var err3 = new StringWriter())
        {
            int code3 = HarnessApp.Run(["--input", SamplePath("warehouse-orders.csv")], out3, err3);
            Assert.Equal(ExitCodes.Success, code3);
            Assert.Contains("Skyline_14x5x1", out3.ToString());
        }
    }

    [Fact]
    public void SkipRefOverZero_EmitsZeroComparableCasesWarningAndExit0()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = HarnessApp.Run(["--input", SamplePath("mixed-orders.json"), "--skip-ref-over", "0"], stdout, stderr);
        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("Zero cases were directly comparable", stdout.ToString());
    }

    [Fact]
    public void ComputeExitCode_FollowsPrecedence1Over3Over0()
    {
        Assert.Equal(ExitCodes.CorrectnessFailure, ComparisonRunner.ComputeExitCode(hardFailures: 1, fastLosses: 1, allowVolumeLoss: false));
        Assert.Equal(ExitCodes.CorrectnessFailure, ComparisonRunner.ComputeExitCode(hardFailures: 1, fastLosses: 1, allowVolumeLoss: true));
        Assert.Equal(ExitCodes.VolumeRegression, ComparisonRunner.ComputeExitCode(hardFailures: 0, fastLosses: 1, allowVolumeLoss: false));
        Assert.Equal(ExitCodes.Success, ComparisonRunner.ComputeExitCode(hardFailures: 0, fastLosses: 1, allowVolumeLoss: true));
        Assert.Equal(ExitCodes.Success, ComparisonRunner.ComputeExitCode(hardFailures: 0, fastLosses: 0, allowVolumeLoss: false));
    }
}
