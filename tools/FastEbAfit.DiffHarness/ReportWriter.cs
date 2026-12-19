#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FastEbAfit.DiffHarness;

internal static class ReportWriter
{
    public static void WriteMarkdown(HarnessReport report, CliOptions options, TextWriter stdout)
    {
        stdout.WriteLine("# FastEbAfit Differential Report");
        stdout.WriteLine();
        stdout.WriteLine(
            $"- **Mode:** `{report.Mode}`" +
            (report.InputPath != null ? $" (`{ExactMath.SanitizeConsoleText(report.InputPath)}`)" : string.Empty) +
            (report.Seed.HasValue ? $" | **Seed:** `{report.Seed.Value.ToString(CultureInfo.InvariantCulture)}` | **Profile:** `{report.FuzzProfile}` (gen v{report.GeneratorVersion})" : string.Empty));
        stdout.WriteLine($"- **Versions:** FastEbAfit `{report.FastEbAfitVersion}` vs. CromulentBisgetti.ContainerPacking `{report.ReferenceVersion}` (`{report.BuildConfiguration}`, `{report.RuntimeVersion}`, `{report.OsArchitecture}`)");
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"- **Limits:** `skip-ref-over={(report.SkipRefOver.HasValue ? report.SkipRefOver.Value.ToString(CultureInfo.InvariantCulture) : "none")}`, `max-units={report.MaxUnits}`, `allow-volume-loss={report.AllowVolumeLoss}`"));
        stdout.WriteLine();

        foreach (string warning in report.Warnings)
        {
            stdout.WriteLine($"> **WARNING:** {ExactMath.SanitizeConsoleText(warning)}");
        }
        if (report.Warnings.Count > 0)
        {
            stdout.WriteLine();
        }

        bool showAllCases = report.Mode == "input" || options.Verbose;
        var casesToPrint = showAllCases
            ? report.Cases
            : report.Cases.Where(c => c.Outcome is ComparisonOutcome.FastHardFailure or ComparisonOutcome.FastVolumeLoss).ToList();

        if (casesToPrint.Count > 0)
        {
            if (!showAllCases)
            {
                stdout.WriteLine("## Failures & Volume Losses");
                stdout.WriteLine();
            }

            if (report.BenchEnabled)
            {
                stdout.WriteLine("| Case | Units | Fast (cnt / vol / geom) | Ref EB_AFIT (cnt / vol / geom) | Outcome | Ref ms (alloc) | Adapter ms (alloc) | Fast Pack ms (alloc) | Pack Speedup |");
                stdout.WriteLine("|---|---:|---|---|---|---:|---:|---:|---:|");
            }
            else
            {
                stdout.WriteLine("| Case | Units | Fast (cnt / vol / geom) | Ref EB_AFIT (cnt / vol / geom) | Outcome | Notes |");
                stdout.WriteLine("|---|---:|---|---|---|---|");
            }

            foreach (CaseRunResult c in casesToPrint)
            {
                string safeName = ExactMath.SanitizeConsoleText(c.Name);
                string fastCol = string.Create(CultureInfo.InvariantCulture, $"{c.FastPackedCount} / {c.FastExactVolume} / {FormatFastGeom(c)}");
                string refCol = c.ReferenceStatus switch
                {
                    ReferenceEngineStatus.Skipped => "skipped",
                    ReferenceEngineStatus.Exception => "exception",
                    _ => string.Create(CultureInfo.InvariantCulture, $"{c.RefPackedCount ?? 0} / {c.RefExactVolume ?? "?"} / {FormatRefGeom(c)}")
                };

                if (report.BenchEnabled && c.Benchmark != null)
                {
                    CaseBenchmarkMetrics b = c.Benchmark;
                    string refBench = b.RefMedianMs.HasValue
                        ? string.Create(CultureInfo.InvariantCulture, $"{b.RefMedianMs.Value:F3} ms ({FormatAlloc(b.RefMinAllocBytes, b.RefMaxAllocBytes)})")
                        : "—";
                    string adpBench = b.AdapterMedianMs.HasValue
                        ? string.Create(CultureInfo.InvariantCulture, $"{b.AdapterMedianMs.Value:F3} ms ({FormatAlloc(b.AdapterMinAllocBytes, b.AdapterMaxAllocBytes)})")
                        : "—";
                    string fpkBench = b.FastPackMedianMs.HasValue
                        ? string.Create(CultureInfo.InvariantCulture, $"{b.FastPackMedianMs.Value:F4} ms ({FormatAlloc(b.FastPackMinAllocBytes, b.FastPackMaxAllocBytes)})")
                        : "—";
                    string spd = b.SpeedupPackVsRef.HasValue
                        ? string.Create(CultureInfo.InvariantCulture, $"**{b.SpeedupPackVsRef.Value:F1}x**")
                        : "—";

                    stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"| {safeName} | {c.TotalUnits} | {fastCol} | {refCol} | `{c.Outcome}` | {refBench} | {adpBench} | {fpkBench} | {spd} |"));
                }
                else
                {
                    string safeNote = ExactMath.SanitizeConsoleText(c.Note ?? string.Empty);
                    stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"| {safeName} | {c.TotalUnits} | {fastCol} | {refCol} | `{c.Outcome}` | {safeNote} |"));
                }
            }
            stdout.WriteLine();
        }

        // FastEbAfit violation details (always shown even under --bench where Notes column is omitted)
        var fastFailureDetails = report.Cases
            .Where(c => c.FastStatus != FastEngineStatus.Valid)
            .ToList();
        if (fastFailureDetails.Count > 0)
        {
            int limit = 25;
            stdout.WriteLine("## FastEbAfit Violations");
            stdout.WriteLine();
            foreach (CaseRunResult c in fastFailureDetails.Take(limit))
            {
                string safeName = ExactMath.SanitizeConsoleText(c.Name);
                if (c.FastError != null)
                {
                    stdout.WriteLine($"- **{safeName}**: `{ExactMath.SanitizeConsoleText(c.FastError)}`");
                }
                if (c.FastValidation != null && !c.FastValidation.IsValid)
                {
                    stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"- **{safeName}** (overlap={c.FastValidation.OverlapCount}, oob={c.FastValidation.OutOfBoundsCount}, acct={c.FastValidation.AccountingErrorCount}, orient={c.FastValidation.OrientationErrorCount}, perm={c.FastValidation.PermutationErrorCount}):"));
                    foreach (GeometryViolation v in c.FastValidation.Violations.Take(3))
                    {
                        stdout.WriteLine($"  - `{v.Kind}`: {ExactMath.SanitizeConsoleText(v.Message)}");
                    }
                    if (c.FastValidation.TotalViolationCount > 3)
                    {
                        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                            $"  - ... ({c.FastValidation.TotalViolationCount - 3} more)"));
                    }
                }
            }
            if (fastFailureDetails.Count > limit)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"- ... ({fastFailureDetails.Count - limit} more failed cases)"));
            }
            stdout.WriteLine();
        }

        // Reference violation details
        var allRefInvalid = report.Cases
            .Where(c => c.RefValidation != null && !c.RefValidation.IsValid)
            .ToList();
        if (allRefInvalid.Count > 0)
        {
            int limit = showAllCases ? 25 : 5;
            stdout.WriteLine("## Reference `EB_AFIT` Geometry/Accounting Violations");
            stdout.WriteLine();
            foreach (CaseRunResult c in allRefInvalid.Take(limit))
            {
                string safeName = ExactMath.SanitizeConsoleText(c.Name);
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"- **{safeName}** (overlap={c.RefValidation!.OverlapCount}, oob={c.RefValidation.OutOfBoundsCount}, acct={c.RefValidation.AccountingErrorCount}, perm={c.RefValidation.PermutationErrorCount}):"));
                foreach (GeometryViolation v in c.RefValidation.Violations.Take(3))
                {
                    stdout.WriteLine($"  - `{v.Kind}`: {ExactMath.SanitizeConsoleText(v.Message)}");
                }
                if (c.RefValidation.TotalViolationCount > 3)
                {
                    stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"  - ... ({c.RefValidation.TotalViolationCount - 3} more)"));
                }
            }
            if (allRefInvalid.Count > limit)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"- ... ({allRefInvalid.Count - limit} more reference-invalid cases)"));
            }
            stdout.WriteLine();
        }

        // Aggregate summary (outcome counts strictly partition TotalCases)
        AggregateSummary s = report.Summary;
        stdout.WriteLine("## Summary");
        stdout.WriteLine();
        stdout.WriteLine("| Metric | Count |");
        stdout.WriteLine("|---|---:|");
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Total cases | {s.TotalCases} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Comparable cases (valid unconstrained ref) | {s.ComparableCases} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Fast hard failures (exit 1) | {s.FastHardFailures} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Fast volume wins | {s.FastVolumeWins} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Fast volume losses (exit 3 unless allowed) | {s.FastVolumeLosses} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Equal volume — `ExactLayoutMatch` | {s.ExactLayoutMatches} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Equal volume — `SameItemsDifferentCoords` | {s.SameItemsDifferentCoords} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Equal volume — `SameVolumeDifferentSelection` | {s.SameVolumeDifferentSelection} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Not comparable — `Constrained` | {s.NotComparableConstrained} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Not comparable — `RefInvalid` | {s.NotComparableRefInvalid} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Not comparable — `RefException` | {s.NotComparableRefExceptions} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Not comparable — `RefSkipped` | {s.NotComparableRefSkipped} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Equal volume with fewer FastEbAfit items | {s.FastFewerCountAtEqualVolume} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Total ref invalid (all cases) | {s.RefInvalidTotal} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Total ref exceptions (all cases) | {s.RefExceptionTotal} |"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Total elapsed | {s.TotalElapsedMs:F1} ms |"));

        if (report.BenchEnabled && s.BenchComparableCaseCount > 0)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Bench total ref median ({s.BenchComparableCaseCount} comparable cases) | {s.BenchTotalRefMedianMs!.Value:F3} ms |"));
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Bench total Fast Pack median ({s.BenchComparableCaseCount} comparable cases) | {s.BenchTotalFastPackMedianMs!.Value:F4} ms |"));
            if (s.BenchTotalSpeedupPackVsRef.HasValue)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Bench total-time speedup (`Pack` vs Ref) | **{s.BenchTotalSpeedupPackVsRef.Value:F1}x** |"));
            }
            if (s.BenchAdapterComparableCaseCount > 0 && s.BenchTotalSpeedupAdapterVsRef.HasValue)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Bench total-time speedup (`Adapter` vs Ref, {s.BenchAdapterComparableCaseCount} comparable cases) | **{s.BenchTotalSpeedupAdapterVsRef.Value:F1}x** |"));
            }
        }

        // Concise stdout preview when --dump-layout-diffs is used without --out
        if (options.DumpLayoutDiffs && options.OutPath == null && report.LayoutDiffSamples.Count > 0)
        {
            stdout.WriteLine();
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"## Layout Diff Samples ({report.LayoutDiffSamples.Count})"));
            stdout.WriteLine();
            foreach (LayoutDiffSample d in report.LayoutDiffSamples.Take(5))
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"- **{ExactMath.SanitizeConsoleText(d.CaseName)}** (`{d.Classification}`, vol={d.ExactVolume}, fast={d.FastPackedCount}, ref={d.RefPackedCount})"));
            }
            if (report.LayoutDiffSamples.Count > 5)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"- ... ({report.LayoutDiffSamples.Count - 5} more; pass `--out artifacts/report.json` for full coordinates)"));
            }
        }

        stdout.WriteLine();
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Exit code: `{report.ExitCode}`"));
    }

    public static void ValidateAndPrepareOutputPath(string outPath)
    {
        string fullOut = Path.GetFullPath(outPath);
        if (Directory.Exists(fullOut))
        {
            throw new IOException($"Output path '{outPath}' points to an existing directory.");
        }

        string? dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // Probe writability early with guaranteed cleanup in finally
        string probeFile = fullOut + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var fs = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Flush();
            }
        }
        finally
        {
            if (File.Exists(probeFile))
            {
                try { File.Delete(probeFile); } catch { /* best-effort cleanup */ }
            }
        }
    }

    public static void WriteJsonAtomic(string outPath, HarnessReport report)
    {
        string fullOut = Path.GetFullPath(outPath);
        if (Directory.Exists(fullOut))
        {
            throw new IOException($"Output path '{outPath}' points to an existing directory.");
        }

        string? dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempFile = fullOut + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var fs = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, report, ReportJsonContext.Options);
            }
            File.Move(tempFile, fullOut, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempFile))
            {
                try { File.Delete(tempFile); } catch { /* best-effort cleanup */ }
            }
            throw;
        }
    }

    private static string FormatFastGeom(CaseRunResult c)
    {
        if (c.FastStatus == FastEngineStatus.Valid) return "OK";
        if (c.FastStatus == FastEngineStatus.Exception) return "ERR";
        if (c.FastValidation != null && c.FastValidation.OverlapCount > 0)
            return string.Create(CultureInfo.InvariantCulture, $"OVERLAP({c.FastValidation.OverlapCount})");
        if (c.FastValidation != null && c.FastValidation.OutOfBoundsCount > 0)
            return string.Create(CultureInfo.InvariantCulture, $"OOB({c.FastValidation.OutOfBoundsCount})");
        return c.FastStatus.ToString();
    }

    private static string FormatRefGeom(CaseRunResult c)
    {
        if (c.ReferenceStatus == ReferenceEngineStatus.Valid) return "OK";
        if (c.RefValidation != null)
        {
            if (c.RefValidation.OverlapCount > 0 && c.RefValidation.OutOfBoundsCount > 0)
            {
                return string.Create(CultureInfo.InvariantCulture,
                    $"OVERLAP({c.RefValidation.OverlapCount})+OOB({c.RefValidation.OutOfBoundsCount})");
            }
            if (c.RefValidation.OverlapCount > 0)
                return string.Create(CultureInfo.InvariantCulture, $"OVERLAP({c.RefValidation.OverlapCount})");
            if (c.RefValidation.OutOfBoundsCount > 0)
                return string.Create(CultureInfo.InvariantCulture, $"OOB({c.RefValidation.OutOfBoundsCount})");
        }
        return c.ReferenceStatus.ToString();
    }

    private static string FormatAlloc(long? minBytes, long? maxBytes)
    {
        if (!minBytes.HasValue || !maxBytes.HasValue) return "—";
        if (minBytes.Value == maxBytes.Value) return FormatBytes(minBytes.Value);
        return $"{FormatBytes(minBytes.Value)}..{FormatBytes(maxBytes.Value)}";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes == 0) return "0 B";
        if (bytes < 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F1} KB");
    }
}
