#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using CromulentBisgetti.ContainerPacking.Algorithms;
using CromulentBisgetti.ContainerPacking.Entities;
using FastEbAfit.CromulentBisgetti;

namespace FastEbAfit.DiffHarness;

internal static class ComparisonRunner
{
    public const int MaxReplayableFailures = 50;

    internal static int ComputeExitCode(int hardFailures, int fastLosses, bool allowVolumeLoss) =>
        hardFailures > 0
            ? ExitCodes.CorrectnessFailure
            : (fastLosses > 0 && !allowVolumeLoss)
                ? ExitCodes.VolumeRegression
                : ExitCodes.Success;

    internal static bool IsComparableOutcome(ComparisonOutcome outcome) =>
        outcome is ComparisonOutcome.ExactLayoutMatch
            or ComparisonOutcome.SameItemsDifferentCoords
            or ComparisonOutcome.SameVolumeDifferentSelection
            or ComparisonOutcome.FastVolumeWin
            or ComparisonOutcome.FastVolumeLoss;

    public static HarnessReport Execute(CliOptions options, IReadOnlyList<OrderCase> cases)
    {
        var totalSw = Stopwatch.StartNew();

        var results = new List<CaseRunResult>(cases.Count);
        var layoutDiffs = new List<LayoutDiffSample>();
        var replayableFailures = new List<ReplayCaseDto>();
        var warnings = new List<string>();
        int replayableTruncated = 0;

#if DEBUG
        if (options.Bench)
        {
            warnings.Add("Running --bench in a DEBUG build; run with '-c Release' for meaningful timing measurements.");
        }
#endif

        if (options.Bench)
        {
            BenchmarkRunner.EnsureDatasetWarmup(cases);
        }

        int hardFailures = 0;
        int exactMatches = 0;
        int sameItemsDiffCoords = 0;
        int sameVolDiffSelection = 0;
        int fastWins = 0;
        int fastLosses = 0;
        int constrained = 0;
        int notCompRefInvalid = 0;
        int notCompRefEx = 0;
        int notCompRefSkipped = 0;
        int fewerCountAtEqVol = 0;

        int refInvalidTotal = 0;
        int refExTotal = 0;
        int refSkippedTotal = 0;

        double benchPackRefSum = 0;
        double benchPackSum = 0;
        int benchPackCompCount = 0;

        double benchAdapterRefSum = 0;
        double benchAdapterSum = 0;
        int benchAdapterCompCount = 0;

        foreach (OrderCase orderCase in cases)
        {
            CaseRunResult r = RunSingleCase(orderCase, options, layoutDiffs, replayableFailures, warnings, ref replayableTruncated);
            results.Add(r);

            if (r.ReferenceStatus is ReferenceEngineStatus.InvalidGeometry or ReferenceEngineStatus.InvalidAccounting)
            {
                refInvalidTotal++;
            }
            else if (r.ReferenceStatus == ReferenceEngineStatus.Exception)
            {
                refExTotal++;
            }
            else if (r.ReferenceStatus == ReferenceEngineStatus.Skipped)
            {
                refSkippedTotal++;
            }

            if (r.FastFewerCountAtEqualVolume)
            {
                fewerCountAtEqVol++;
            }

            switch (r.Outcome)
            {
                case ComparisonOutcome.FastHardFailure: hardFailures++; break;
                case ComparisonOutcome.ExactLayoutMatch: exactMatches++; break;
                case ComparisonOutcome.SameItemsDifferentCoords: sameItemsDiffCoords++; break;
                case ComparisonOutcome.SameVolumeDifferentSelection: sameVolDiffSelection++; break;
                case ComparisonOutcome.FastVolumeWin: fastWins++; break;
                case ComparisonOutcome.FastVolumeLoss: fastLosses++; break;
                case ComparisonOutcome.NotComparableConstrained: constrained++; break;
                case ComparisonOutcome.NotComparableRefInvalid: notCompRefInvalid++; break;
                case ComparisonOutcome.NotComparableRefException: notCompRefEx++; break;
                case ComparisonOutcome.NotComparableRefSkipped: notCompRefSkipped++; break;
            }

            // Aggregate headline speedups strictly over comparable (valid, unconstrained) cases
            // with independent matched denominators for Pack and Adapter.
            if (IsComparableOutcome(r.Outcome) && r.Benchmark != null && r.Benchmark.RefMedianMs.HasValue)
            {
                if (r.Benchmark.FastPackMedianMs.HasValue)
                {
                    benchPackRefSum += r.Benchmark.RefMedianMs.Value;
                    benchPackSum += r.Benchmark.FastPackMedianMs.Value;
                    benchPackCompCount++;
                }

                if (r.Benchmark.AdapterMedianMs.HasValue)
                {
                    benchAdapterRefSum += r.Benchmark.RefMedianMs.Value;
                    benchAdapterSum += r.Benchmark.AdapterMedianMs.Value;
                    benchAdapterCompCount++;
                }
            }
        }

        totalSw.Stop();

        int comparableCases = exactMatches + sameItemsDiffCoords + sameVolDiffSelection + fastWins + fastLosses;
        if (comparableCases == 0)
        {
            warnings.Add("Zero cases were directly comparable against a geometrically valid unconstrained EB_AFIT reference.");
        }

        if (replayableTruncated > 0)
        {
            warnings.Add($"Replayable failure exports truncated: stored {MaxReplayableFailures}, omitted {replayableTruncated}.");
        }

        double? totalSpeedupPack = (benchPackCompCount > 0 && benchPackSum > 0) ? benchPackRefSum / benchPackSum : null;
        double? totalSpeedupAdapter = (benchAdapterCompCount > 0 && benchAdapterSum > 0) ? benchAdapterRefSum / benchAdapterSum : null;

        var summary = new AggregateSummary(
            TotalCases: cases.Count,
            ComparableCases: comparableCases,
            FastHardFailures: hardFailures,
            ExactLayoutMatches: exactMatches,
            SameItemsDifferentCoords: sameItemsDiffCoords,
            SameVolumeDifferentSelection: sameVolDiffSelection,
            FastVolumeWins: fastWins,
            FastVolumeLosses: fastLosses,
            NotComparableConstrained: constrained,
            NotComparableRefInvalid: notCompRefInvalid,
            NotComparableRefExceptions: notCompRefEx,
            NotComparableRefSkipped: notCompRefSkipped,
            FastFewerCountAtEqualVolume: fewerCountAtEqVol,
            RefInvalidTotal: refInvalidTotal,
            RefExceptionTotal: refExTotal,
            RefSkippedTotal: refSkippedTotal,
            TotalElapsedMs: totalSw.Elapsed.TotalMilliseconds,
            BenchTotalRefMedianMs: benchPackCompCount > 0 ? benchPackRefSum : null,
            BenchTotalFastPackMedianMs: benchPackCompCount > 0 ? benchPackSum : null,
            BenchTotalAdapterRefMedianMs: benchAdapterCompCount > 0 ? benchAdapterRefSum : null,
            BenchTotalAdapterMedianMs: benchAdapterCompCount > 0 ? benchAdapterSum : null,
            BenchTotalSpeedupPackVsRef: totalSpeedupPack,
            BenchTotalSpeedupAdapterVsRef: totalSpeedupAdapter,
            BenchComparableCaseCount: benchPackCompCount,
            BenchAdapterComparableCaseCount: benchAdapterCompCount);

        int exitCode = ComputeExitCode(hardFailures, fastLosses, options.AllowVolumeLoss);

        string buildConfig =
#if DEBUG
            "Debug";
#else
            "Release";
#endif

        return new HarnessReport(
            SchemaVersion: "1.0",
            ToolVersion: GetAssemblyVersion(typeof(ComparisonRunner).Assembly),
            FastEbAfitVersion: GetAssemblyVersion(typeof(FastEbAfitPacker).Assembly),
            ReferenceVersion: GetAssemblyVersion(typeof(EB_AFIT).Assembly),
            RuntimeVersion: RuntimeInformation.FrameworkDescription,
            OsArchitecture: RuntimeInformation.OSArchitecture.ToString(),
            BuildConfiguration: buildConfig,
            Mode: options.FuzzCount.HasValue ? "fuzz" : "input",
            InputPath: options.InputPath,
            Seed: options.FuzzCount.HasValue ? options.Seed : null,
            FuzzProfile: options.FuzzCount.HasValue ? options.FuzzProfile.ToString() : null,
            GeneratorVersion: options.FuzzCount.HasValue ? FuzzGenerator.GeneratorVersion : null,
            SkipRefOver: options.SkipRefOver,
            MaxUnits: options.MaxUnits,
            AllowVolumeLoss: options.AllowVolumeLoss,
            BenchEnabled: options.Bench,
            TimestampUtc: DateTimeOffset.UtcNow,
            ExitCode: exitCode,
            Summary: summary,
            Warnings: warnings,
            Cases: results,
            LayoutDiffSamples: layoutDiffs,
            ReplayableFailures: replayableFailures);
    }

    private static CaseRunResult RunSingleCase(
        OrderCase orderCase,
        CliOptions options,
        List<LayoutDiffSample> layoutDiffs,
        List<ReplayCaseDto> replayableFailures,
        List<string> warnings,
        ref int replayableTruncated)
    {
        PackingContainerSpec cSpec = orderCase.Container;
        PackingItemSpec[] specs = orderCase.Items is PackingItemSpec[] arr ? arr : orderCase.Items.ToArray();
        var placementBuffer = new PackedItemPlacement[orderCase.TotalExpandedUnits];
        var packedPerSpec = new int[specs.Length];

        // 1. Run FastEbAfitPacker.Pack, PackCountOnly, and Adapter in separate exception boundaries
        //    so a failure in one API does not discard valid results from Pack.
        FastEngineStatus fastStatus = FastEngineStatus.Valid;
        bool packSucceeded = false;
        bool countOnlySucceeded = false;
        FastPackSummary packSummary = default;
        FastPackSummary countOnlySummary = default;
        int written = 0;
        string? fastError = null;
        EngineValidationSummary? fastValidation = null;
        bool? countOnlyParity = null;
        bool? adapterParity = null;
        AlgorithmPackingResult? adapterResult = null;
        bool canConstructCromulentEntities = true;

        try
        {
            packSummary = FastEbAfitPacker.Pack(in cSpec, specs, placementBuffer, packedPerSpec, out written);
            packSucceeded = true;
        }
        catch (Exception ex)
        {
            fastStatus = FastEngineStatus.Exception;
            fastError = $"{ex.GetType().Name}: {ex.Message}";
        }

        if (packSucceeded)
        {
            try
            {
                countOnlySummary = FastEbAfitPacker.PackCountOnly(in cSpec, specs);
                countOnlySucceeded = true;
                countOnlyParity = packSummary == countOnlySummary;
            }
            catch (Exception ex)
            {
                countOnlyParity = false;
                fastStatus = FastEngineStatus.Exception;
                fastError = $"PackCountOnly threw {ex.GetType().Name}: {ex.Message}";
            }
        }

        if (packSucceeded && !orderCase.HasOrientationConstraints)
        {
            Container? cEntity = null;
            List<Item>? iEntities = null;
            try
            {
                cEntity = new Container(cSpec.Id, cSpec.Length, cSpec.Width, cSpec.Height);
                iEntities = new List<Item>(specs.Length);
                for (int i = 0; i < specs.Length; i++)
                {
                    ref readonly PackingItemSpec s = ref specs[i];
                    iEntities.Add(new Item(s.Id, s.Dim1, s.Dim2, s.Dim3, s.Quantity));
                }
            }
            catch (OverflowException)
            {
                canConstructCromulentEntities = false;
            }

            if (canConstructCromulentEntities && cEntity != null && iEntities != null)
            {
                try
                {
                    adapterResult = FastEbAfitAdapter.Run(cEntity, iEntities);
                }
                catch (Exception ex)
                {
                    adapterParity = false;
                    fastStatus = FastEngineStatus.Exception;
                    fastError ??= $"Adapter threw {ex.GetType().Name}: {ex.Message}";
                }
            }
        }

        BigInteger fastExactVol = BigInteger.Zero;
        int fastPackedCount = 0;
        if (packSucceeded)
        {
            int safeWritten = Math.Clamp(written, 0, placementBuffer.Length);
            fastPackedCount = safeWritten;
            fastExactVol = LayoutComparer.SumExactVolume84(placementBuffer.AsSpan(0, safeWritten));

            fastValidation = GeometryValidator.ValidateFastResult(
                in orderCase,
                packSummary,
                placementBuffer,
                packedPerSpec,
                written,
                countOnlySucceeded ? countOnlySummary : packSummary,
                adapterResult);

            if (adapterResult != null)
            {
                adapterParity = !fastValidation.HasAdapterParityMismatch;
            }

            if (fastStatus == FastEngineStatus.Valid && !fastValidation.IsValid)
            {
                fastStatus = ClassifyFastFailureStatus(fastValidation);
            }
        }

        // 2. Run Reference CromulentBisgetti.EB_AFIT (wrap ONLY entity ctors + EB_AFIT.Run in ref catch)
        ReferenceEngineStatus refStatus;
        string? refError = null;
        EngineValidationSummary? refValidation = null;
        PackedItemPlacement[]? refPlacements = null;
        int? refPackedCount = null;
        BigInteger? refExactVol = null;
        AlgorithmPackingResult? refResult = null;

        if (options.SkipRefOver.HasValue && orderCase.TotalExpandedUnits > options.SkipRefOver.Value)
        {
            refStatus = ReferenceEngineStatus.Skipped;
        }
        else
        {
            try
            {
                var refContainer = new Container(cSpec.Id, cSpec.Length, cSpec.Width, cSpec.Height);
                var refItems = new List<Item>(specs.Length);
                for (int i = 0; i < specs.Length; i++)
                {
                    ref readonly PackingItemSpec s = ref specs[i];
                    refItems.Add(new Item(s.Id, s.Dim1, s.Dim2, s.Dim3, s.Quantity));
                }

                refResult = new EB_AFIT().Run(refContainer, refItems);
                refStatus = ReferenceEngineStatus.Valid;
            }
            catch (Exception ex)
            {
                refStatus = ReferenceEngineStatus.Exception;
                refError = $"{ex.GetType().Name}: {ex.Message}";
                canConstructCromulentEntities = false;
            }

            if (refStatus == ReferenceEngineStatus.Valid && refResult != null)
            {
                refValidation = GeometryValidator.ValidateReferenceResult(in orderCase, refResult);

                if (refResult.PackedItems != null)
                {
                    refPlacements = new PackedItemPlacement[refResult.PackedItems.Count];
                    for (int i = 0; i < refResult.PackedItems.Count; i++)
                    {
                        Item? item = refResult.PackedItems[i];
                        if (item != null)
                        {
                            refPlacements[i] = new PackedItemPlacement(
                                item.ID, item.Dim1, item.Dim2, item.Dim3,
                                item.CoordX, item.CoordY, item.CoordZ,
                                item.PackDimX, item.PackDimY, item.PackDimZ);
                        }
                    }
                    refPackedCount = refPlacements.Length;
                    refExactVol = LayoutComparer.SumExactVolume84(refPlacements);
                }

                if (!refValidation.IsValid)
                {
                    refStatus = (refValidation.OverlapCount > 0 || refValidation.OutOfBoundsCount > 0 || refValidation.PermutationErrorCount > 0)
                        ? ReferenceEngineStatus.InvalidGeometry
                        : ReferenceEngineStatus.InvalidAccounting;
                }
            }
        }

        // 3. Determine single mutually-exclusive ComparisonOutcome
        bool fewerCountAtEqVol = false;
        ComparisonOutcome outcome;
        string? note = null;

        if (fastStatus != FastEngineStatus.Valid)
        {
            outcome = ComparisonOutcome.FastHardFailure;
            note = fastError ?? (fastValidation?.Violations.Count > 0 ? fastValidation.Violations[0].Message : "Fast validation failed.");
        }
        else if (refStatus == ReferenceEngineStatus.Skipped)
        {
            outcome = ComparisonOutcome.NotComparableRefSkipped;
            note = $"Units ({orderCase.TotalExpandedUnits}) > skip-ref-over ({options.SkipRefOver})";
        }
        else if (refStatus == ReferenceEngineStatus.Exception)
        {
            outcome = ComparisonOutcome.NotComparableRefException;
            note = $"Ref exception: {refError}";
        }
        else if (refStatus != ReferenceEngineStatus.Valid)
        {
            outcome = ComparisonOutcome.NotComparableRefInvalid;
            note = refValidation != null
                ? $"Ref invalid (overlap={refValidation.OverlapCount}, oob={refValidation.OutOfBoundsCount}, acct={refValidation.AccountingErrorCount}, perm={refValidation.PermutationErrorCount})"
                : "Ref invalid";
        }
        else if (orderCase.HasOrientationConstraints)
        {
            outcome = ComparisonOutcome.NotComparableConstrained;
            note = refValidation is { InformationalOrientationViolationCount: > 0 }
                ? $"N/A (constrained; ref ignores AllowedOrientations: {refValidation.InformationalOrientationViolationCount} unit(s))"
                : "N/A (constrained)";
        }
        else
        {
            int volCmp = fastExactVol.CompareTo(refExactVol!.Value);
            if (volCmp > 0)
            {
                outcome = ComparisonOutcome.FastVolumeWin;
                note = $"Fast +{ExactMath.FormatExactVolume84(fastExactVol - refExactVol.Value)} vol";
            }
            else if (volCmp < 0)
            {
                outcome = ComparisonOutcome.FastVolumeLoss;
                note = $"Fast -{ExactMath.FormatExactVolume84(refExactVol.Value - fastExactVol)} vol";
            }
            else
            {
                outcome = LayoutComparer.ClassifyEqualVolume(
                    placementBuffer.AsSpan(0, fastPackedCount),
                    refPlacements.AsSpan());
                fewerCountAtEqVol = fastPackedCount < refPackedCount!.Value;
                if (fewerCountAtEqVol)
                {
                    note = $"Equal vol, fewer items ({fastPackedCount} vs {refPackedCount.Value})";
                }
            }
        }

        // Capture layout diff samples (if enabled and diffing equal volume)
        if (options.DumpLayoutDiffs &&
            layoutDiffs.Count < options.MaxLayoutDiffs &&
            outcome is ComparisonOutcome.SameItemsDifferentCoords or ComparisonOutcome.SameVolumeDifferentSelection &&
            refPlacements != null)
        {
            layoutDiffs.Add(new LayoutDiffSample(
                orderCase.Name,
                outcome,
                ExactMath.FormatExactVolume84(fastExactVol),
                fastPackedCount,
                refPlacements.Length,
                ToDtos(placementBuffer.AsSpan(0, fastPackedCount)),
                ToDtos(refPlacements)));
        }

        // Capture pure input-compatible replay object for any Fast hard failure or volume loss
        if (outcome is ComparisonOutcome.FastHardFailure or ComparisonOutcome.FastVolumeLoss)
        {
            if (replayableFailures.Count < MaxReplayableFailures)
            {
                replayableFailures.Add(ToReplayDto(orderCase));
            }
            else
            {
                replayableTruncated++;
            }
        }

        // 4. Optional microbenchmark (isolated so a benchmark error never discards the correctness verdict)
        CaseBenchmarkMetrics? benchmark = null;
        if (options.Bench)
        {
            bool isComparable = IsComparableOutcome(outcome);
            bool benchRef = refStatus is ReferenceEngineStatus.Valid or ReferenceEngineStatus.InvalidGeometry or ReferenceEngineStatus.InvalidAccounting;
            bool benchAdapter = benchRef && !orderCase.HasOrientationConstraints && canConstructCromulentEntities && adapterResult != null;
            bool benchFast = packSucceeded && fastStatus == FastEngineStatus.Valid;
            try
            {
                benchmark = BenchmarkRunner.MeasureCase(in orderCase, benchRef, benchAdapter, benchFast, isComparable, options.BenchIters);
            }
            catch (Exception ex)
            {
                warnings.Add($"Benchmark skipped for '{ExactMath.SanitizeConsoleText(orderCase.Name)}': {ex.GetType().Name}: {ExactMath.SanitizeConsoleText(ex.Message)}");
            }
        }

        return new CaseRunResult(
            Name: orderCase.Name,
            TotalUnits: orderCase.TotalExpandedUnits,
            ItemSpecCount: specs.Length,
            HasOrientationConstraints: orderCase.HasOrientationConstraints,
            FastStatus: fastStatus,
            FastPackedCount: fastPackedCount,
            FastExactVolume: ExactMath.FormatExactVolume84(fastExactVol),
            FastReportedVolume: packSucceeded ? packSummary.PackedVolume : null,
            FastCountOnlyParity: countOnlyParity,
            FastAdapterParity: adapterParity,
            FastError: fastError,
            FastValidation: fastValidation,
            ReferenceStatus: refStatus,
            RefPackedCount: refPackedCount,
            RefExactVolume: refExactVol.HasValue ? ExactMath.FormatExactVolume84(refExactVol.Value) : null,
            RefError: refError,
            RefValidation: refValidation,
            Outcome: outcome,
            FastFewerCountAtEqualVolume: fewerCountAtEqVol,
            Benchmark: benchmark,
            Note: note,
            FuzzTrialIndex: orderCase.FuzzTrialIndex,
            FuzzTrialSeed: orderCase.FuzzTrialSeed,
            GeneratorVersion: orderCase.FuzzTrialIndex.HasValue ? FuzzGenerator.GeneratorVersion : null);
    }

    private static FastEngineStatus ClassifyFastFailureStatus(EngineValidationSummary v)
    {
        if (v.OverlapCount > 0 || v.OutOfBoundsCount > 0 || v.PermutationErrorCount > 0 || v.OrientationErrorCount > 0)
        {
            return FastEngineStatus.InvalidGeometry;
        }
        if (v.HasPackVsCountOnlyMismatch || v.HasAdapterParityMismatch)
        {
            return FastEngineStatus.ParityMismatch;
        }
        return FastEngineStatus.InvalidAccounting;
    }

    private static PlacementDto[] ToDtos(ReadOnlySpan<PackedItemPlacement> placements)
    {
        var arr = new PlacementDto[placements.Length];
        for (int i = 0; i < placements.Length; i++)
        {
            ref readonly PackedItemPlacement p = ref placements[i];
            arr[i] = new PlacementDto(p.Id, p.Dim1, p.Dim2, p.Dim3, p.CoordX, p.CoordY, p.CoordZ, p.PackDimX, p.PackDimY, p.PackDimZ);
        }
        return arr;
    }

    private static ReplayCaseDto ToReplayDto(OrderCase c)
    {
        var items = new ReplayItemDto[c.Items.Count];
        for (int i = 0; i < c.Items.Count; i++)
        {
            PackingItemSpec s = c.Items[i];
            items[i] = new ReplayItemDto(s.Id, s.Dim1, s.Dim2, s.Dim3, s.Quantity, FormatOrientations(s.AllowedOrientations));
        }

        return new ReplayCaseDto(
            c.Name,
            new ReplayContainerDto(c.Container.Id, c.Container.Length, c.Container.Width, c.Container.Height),
            items);
    }

    private static string FormatOrientations(ItemOrientations mask)
    {
        ItemOrientations norm = mask & ItemOrientations.All;
        if (norm == ItemOrientations.All) return nameof(ItemOrientations.All);
        if (norm == ItemOrientations.UprightOnly) return nameof(ItemOrientations.UprightOnly);
        if (norm == ItemOrientations.Fixed) return nameof(ItemOrientations.Fixed);
        if (norm == ItemOrientations.None) return nameof(ItemOrientations.None);

        var parts = new List<string>(6);
        if ((norm & ItemOrientations.Dim1X_Dim2Z_Dim3Y) != 0) parts.Add(nameof(ItemOrientations.Dim1X_Dim2Z_Dim3Y));
        if ((norm & ItemOrientations.Dim2X_Dim1Z_Dim3Y) != 0) parts.Add(nameof(ItemOrientations.Dim2X_Dim1Z_Dim3Y));
        if ((norm & ItemOrientations.Dim1X_Dim3Z_Dim2Y) != 0) parts.Add(nameof(ItemOrientations.Dim1X_Dim3Z_Dim2Y));
        if ((norm & ItemOrientations.Dim3X_Dim1Z_Dim2Y) != 0) parts.Add(nameof(ItemOrientations.Dim3X_Dim1Z_Dim2Y));
        if ((norm & ItemOrientations.Dim2X_Dim3Z_Dim1Y) != 0) parts.Add(nameof(ItemOrientations.Dim2X_Dim3Z_Dim1Y));
        if ((norm & ItemOrientations.Dim3X_Dim2Z_Dim1Y) != 0) parts.Add(nameof(ItemOrientations.Dim3X_Dim2Z_Dim1Y));
        return string.Join("|", parts);
    }

    private static string GetAssemblyVersion(Assembly asm)
    {
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(info))
        {
            int plusIdx = info.IndexOf('+');
            return plusIdx > 0 ? info[..plusIdx] : info;
        }
        return asm.GetName().Version?.ToString() ?? "unknown";
    }
}
