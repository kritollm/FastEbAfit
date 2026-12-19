#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace FastEbAfit.DiffHarness;

internal sealed record CliOptions(
    string? InputPath,
    InputFormat Format,
    int? FuzzCount,
    int Seed,
    FuzzProfile FuzzProfile,
    bool Bench,
    int? BenchIters,
    int? SkipRefOver,
    int MaxUnits,
    bool AllowVolumeLoss,
    string? OutPath,
    bool DumpLayoutDiffs,
    int MaxLayoutDiffs,
    bool Verbose,
    bool ShowHelp,
    bool ShowVersion)
{
    public const int DefaultSeed = 20261219;
    public const int DefaultSkipRefOver = 500;
    public const int DefaultMaxUnits = 100_000;
    public const int DefaultMaxLayoutDiffs = 25;
    public const int MaxFuzzCount = 100_000;
    public const int MaxBenchIters = 10_000;
    public const int MaxAllowedUnits = 1_000_000;
    public const int MaxAllowedLayoutDiffs = 10_000;

    public static string HelpText =>
        """
        FastEbAfit.DiffHarness — Differential-test & benchmark CLI for FastEbAfit vs. CromulentBisgetti.EB_AFIT

        Usage:
          FastEbAfit.DiffHarness --input <path> [options]
          FastEbAfit.DiffHarness --fuzz <N> [--seed <S>] [--fuzz-profile <profile>] [options]

        Modes (pick one):
          -i, --input <path>          Input dataset (.json or .csv)
          --fuzz <N>                  Run N deterministic randomized trials (1..100000)
          --version                   Print version information and exit
          -h, --help                  Show this help message and exit

        Options:
          --format <json|csv>         Override input format inferred from file extension (--input only)
          --seed <S>                  32-bit integer seed for --fuzz (default: 20261219)
          --fuzz-profile <profile>    mixed|small-int|reals|many-unique|int64-scale|decimal-fallback|homogeneous|constrained
          --bench                     Measure steady-state timing & allocations (Tier-1 JIT warmup)
          --bench-iters <N>           Override benchmark sample iterations per engine (1..10000, --bench only)
          --skip-ref-over <N>         Skip reference EB_AFIT when total units > N (default: 500; 0 skips all)
          --no-ref-limit              Disable the default reference unit limit
          --max-units <N>             Reject input cases with total expanded units > N (default: 100000, max: 1000000)
          --allow-volume-loss         Return exit code 0 instead of 3 on valid FastEbAfit volume loss
          -o, --out <path>            Write machine-readable camelCase JSON report to <path>
          --dump-layout-diffs         Include concrete placement diffs for equal-volume cases
          --max-layout-diffs <N>      Max layout diff samples to store (default: 25, --dump-layout-diffs only)
          -v, --verbose               Print per-case rows in --fuzz mode

        Exit codes:
          0  Success (no FastEbAfit correctness failures, and no unallowed volume losses)
          1  Correctness failure in FastEbAfit (geometry, accounting, parity, or exception)
          2  Invalid CLI arguments, invalid/missing input file, limit exceeded, or output write error
          3  Heuristic volume loss vs. geometrically valid unconstrained EB_AFIT (disable via --allow-volume-loss)
          4  Unexpected internal harness error
        """;

    public static CliOptions Parse(string[] args)
    {
        if (args == null)
        {
            throw new CliParseException("Arguments array cannot be null.");
        }

        string? inputPath = null;
        InputFormat format = InputFormat.Auto;
        int? fuzzCount = null;
        int seed = DefaultSeed;
        bool hasSeed = false;
        FuzzProfile fuzzProfile = FuzzProfile.Mixed;
        bool hasFuzzProfile = false;
        bool bench = false;
        int? benchIters = null;
        int? skipRefOver = null;
        bool noRefLimit = false;
        int maxUnits = DefaultMaxUnits;
        bool allowVolumeLoss = false;
        string? outPath = null;
        bool dumpLayoutDiffs = false;
        int maxLayoutDiffs = DefaultMaxLayoutDiffs;
        bool hasMaxLayoutDiffs = false;
        bool verbose = false;
        bool showHelp = false;
        bool showVersion = false;

        var seen = new HashSet<string>(StringComparer.Ordinal);

        void MarkSeen(string canonicalFlag)
        {
            if (!seen.Add(canonicalFlag))
            {
                throw new CliParseException($"Duplicate option '{canonicalFlag}'.");
            }
        }

        string RequireValue(int index, string flag)
        {
            if (index + 1 >= args.Length)
            {
                throw new CliParseException($"Option '{flag}' requires a value.");
            }
            return args[index + 1];
        }

        string RequirePathValue(int index, string flag)
        {
            string val = RequireValue(index, flag);
            if (string.IsNullOrWhiteSpace(val))
            {
                throw new CliParseException($"Option '{flag}' requires a non-empty file path.");
            }
            if (val.StartsWith("--", StringComparison.Ordinal))
            {
                throw new CliParseException($"Option '{flag}' received '{val}' which looks like another option. Use './{val}' for a file name starting with '--'.");
            }
            return val;
        }

        int ParseIntInRange(string raw, string flag, int min, int max)
        {
            if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int val))
            {
                throw new CliParseException($"Option '{flag}' expects an integer, got '{raw}'.");
            }
            if (val < min || val > max)
            {
                throw new CliParseException($"Option '{flag}' must be between {min} and {max}, got {val}.");
            }
            return val;
        }

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "-h":
                case "--help":
                    MarkSeen("--help");
                    showHelp = true;
                    break;

                case "--version":
                    MarkSeen("--version");
                    showVersion = true;
                    break;

                case "-i":
                case "--input":
                    MarkSeen("--input");
                    inputPath = RequirePathValue(i++, arg);
                    break;

                case "--format":
                    MarkSeen("--format");
                    string fmt = RequireValue(i++, arg);
                    format = fmt.ToLowerInvariant() switch
                    {
                        "json" => InputFormat.Json,
                        "csv" => InputFormat.Csv,
                        _ => throw new CliParseException($"Invalid '--format' value '{fmt}'. Expected 'json' or 'csv'.")
                    };
                    break;

                case "--fuzz":
                    MarkSeen("--fuzz");
                    fuzzCount = ParseIntInRange(RequireValue(i++, arg), arg, 1, MaxFuzzCount);
                    break;

                case "--seed":
                    MarkSeen("--seed");
                    string rawSeed = RequireValue(i++, arg);
                    if (!int.TryParse(rawSeed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out seed))
                    {
                        throw new CliParseException($"Option '--seed' expects a 32-bit integer, got '{rawSeed}'.");
                    }
                    hasSeed = true;
                    break;

                case "--fuzz-profile":
                    MarkSeen("--fuzz-profile");
                    string rawProfile = RequireValue(i++, arg);
                    fuzzProfile = ParseFuzzProfile(rawProfile);
                    hasFuzzProfile = true;
                    break;

                case "--bench":
                    MarkSeen("--bench");
                    bench = true;
                    break;

                case "--bench-iters":
                    MarkSeen("--bench-iters");
                    benchIters = ParseIntInRange(RequireValue(i++, arg), arg, 1, MaxBenchIters);
                    break;

                case "--skip-ref-over":
                    MarkSeen("--skip-ref-over");
                    skipRefOver = ParseIntInRange(RequireValue(i++, arg), arg, 0, int.MaxValue);
                    break;

                case "--no-ref-limit":
                    MarkSeen("--no-ref-limit");
                    noRefLimit = true;
                    break;

                case "--max-units":
                    MarkSeen("--max-units");
                    maxUnits = ParseIntInRange(RequireValue(i++, arg), arg, 1, MaxAllowedUnits);
                    break;

                case "--allow-volume-loss":
                    MarkSeen("--allow-volume-loss");
                    allowVolumeLoss = true;
                    break;

                case "-o":
                case "--out":
                    MarkSeen("--out");
                    outPath = RequirePathValue(i++, arg);
                    break;

                case "--dump-layout-diffs":
                    MarkSeen("--dump-layout-diffs");
                    dumpLayoutDiffs = true;
                    break;

                case "--max-layout-diffs":
                    MarkSeen("--max-layout-diffs");
                    maxLayoutDiffs = ParseIntInRange(RequireValue(i++, arg), arg, 1, MaxAllowedLayoutDiffs);
                    hasMaxLayoutDiffs = true;
                    break;

                case "-v":
                case "--verbose":
                    MarkSeen("--verbose");
                    verbose = true;
                    break;

                default:
                    if (arg.StartsWith('-'))
                    {
                        throw new CliParseException($"Unknown option '{arg}'. Run with --help for usage.");
                    }
                    throw new CliParseException($"Unexpected positional argument '{arg}'. Run with --help for usage.");
            }
        }

        if (showHelp || showVersion)
        {
            if (showHelp && showVersion)
            {
                throw new CliParseException("Options '--help' and '--version' cannot be combined.");
            }
            if (args.Length > 1)
            {
                throw new CliParseException($"Option '{(showHelp ? "--help" : "--version")}' cannot be combined with other options.");
            }
            return new CliOptions(
                inputPath, format, fuzzCount, seed, fuzzProfile, bench, benchIters,
                noRefLimit ? null : (skipRefOver ?? DefaultSkipRefOver),
                maxUnits, allowVolumeLoss, outPath, dumpLayoutDiffs, maxLayoutDiffs,
                verbose, showHelp, showVersion);
        }

        if (inputPath == null && fuzzCount == null)
        {
            throw new CliParseException("Specify either '--input <path>' or '--fuzz <N>'. Run with --help for usage.");
        }

        if (inputPath != null && fuzzCount != null)
        {
            throw new CliParseException("Options '--input' and '--fuzz' are mutually exclusive.");
        }

        if (format != InputFormat.Auto && inputPath == null)
        {
            throw new CliParseException("Option '--format' can only be used with '--input'.");
        }

        if (hasSeed && fuzzCount == null)
        {
            throw new CliParseException("Option '--seed' can only be used with '--fuzz'.");
        }

        if (hasFuzzProfile && fuzzCount == null)
        {
            throw new CliParseException("Option '--fuzz-profile' can only be used with '--fuzz'.");
        }

        if (benchIters != null && !bench)
        {
            throw new CliParseException("Option '--bench-iters' can only be used with '--bench'.");
        }

        if (hasMaxLayoutDiffs && !dumpLayoutDiffs)
        {
            throw new CliParseException("Option '--max-layout-diffs' can only be used with '--dump-layout-diffs'.");
        }

        if (noRefLimit && skipRefOver != null)
        {
            throw new CliParseException("Options '--skip-ref-over' and '--no-ref-limit' are mutually exclusive.");
        }

        if (inputPath != null && outPath != null)
        {
            if (PathsReferToSameFile(inputPath, outPath))
            {
                throw new CliParseException("Option '--out' cannot point to the same file as '--input'.");
            }
        }

        return new CliOptions(
            inputPath,
            format,
            fuzzCount,
            seed,
            fuzzProfile,
            bench,
            benchIters,
            noRefLimit ? null : (skipRefOver ?? DefaultSkipRefOver),
            maxUnits,
            allowVolumeLoss,
            outPath,
            dumpLayoutDiffs,
            maxLayoutDiffs,
            verbose,
            ShowHelp: false,
            ShowVersion: false);
    }

    internal static bool PathsReferToSameFile(string pathA, string pathB)
    {
        string resolvedA = ResolvePathThroughDirectoryLinks(pathA);
        string resolvedB = ResolvePathThroughDirectoryLinks(pathB);
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(resolvedA, resolvedB, cmp);
    }

    private static string ResolvePathThroughDirectoryLinks(string path)
    {
        string full = Path.GetFullPath(path);
        try
        {
            if (File.Exists(full))
            {
                FileSystemInfo? target = File.ResolveLinkTarget(full, returnFinalTarget: true);
                if (target != null)
                {
                    full = Path.GetFullPath(target.FullName);
                }
            }

            // Walk upward to resolve directory symlinks / Windows junctions
            string? fileName = Path.GetFileName(full);
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
            {
                var suffix = new Stack<string>();
                if (!string.IsNullOrEmpty(fileName))
                {
                    suffix.Push(fileName);
                }

                string? cur = dir;
                while (!string.IsNullOrEmpty(cur))
                {
                    if (Directory.Exists(cur))
                    {
                        FileSystemInfo? dirTarget = Directory.ResolveLinkTarget(cur, returnFinalTarget: true);
                        string resolvedDir = dirTarget != null ? Path.GetFullPath(dirTarget.FullName) : cur;
                        foreach (string segment in suffix)
                        {
                            resolvedDir = Path.Combine(resolvedDir, segment);
                        }
                        return resolvedDir;
                    }

                    string? seg = Path.GetFileName(cur);
                    if (!string.IsNullOrEmpty(seg))
                    {
                        suffix.Push(seg);
                    }
                    string? parent = Path.GetDirectoryName(cur);
                    if (string.Equals(parent, cur, StringComparison.Ordinal))
                    {
                        break;
                    }
                    cur = parent;
                }
            }
        }
        catch (IOException)
        {
            // Fall back to lexical full path if target is inaccessible
        }
        catch (UnauthorizedAccessException)
        {
            // Fall back to lexical full path if target is inaccessible
        }

        return full;
    }

    private static FuzzProfile ParseFuzzProfile(string raw) => raw.ToLowerInvariant() switch
    {
        "mixed" => FuzzProfile.Mixed,
        "small-int" or "smallint" => FuzzProfile.SmallInt,
        "reals" => FuzzProfile.Reals,
        "many-unique" or "manyunique" => FuzzProfile.ManyUnique,
        "int64-scale" or "int64scale" => FuzzProfile.Int64Scale,
        "decimal-fallback" or "decimalfallback" => FuzzProfile.DecimalFallback,
        "homogeneous" => FuzzProfile.Homogeneous,
        "constrained" => FuzzProfile.Constrained,
        _ => throw new CliParseException(
            $"Invalid '--fuzz-profile' value '{raw}'. Allowed: mixed, small-int, reals, many-unique, int64-scale, decimal-fallback, homogeneous, constrained.")
    };
}
