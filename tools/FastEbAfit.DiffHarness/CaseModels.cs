#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace FastEbAfit.DiffHarness;

internal static class ExitCodes
{
    public const int Success = 0;
    public const int CorrectnessFailure = 1;
    public const int InputOrCliError = 2;
    public const int VolumeRegression = 3;
    public const int InternalError = 4;
}

internal enum InputFormat
{
    Auto,
    Json,
    Csv
}

internal enum FuzzProfile
{
    Mixed,
    SmallInt,
    Reals,
    ManyUnique,
    Int64Scale,
    DecimalFallback,
    Homogeneous,
    Constrained
}

internal enum ViolationKind
{
    NegativeCoordinate,
    OutOfBounds,
    Overlap,
    NonPositivePackedDimension,
    InvalidDimensionPermutation,
    UnknownItem,
    OverPackedSupply,
    DisallowedOrientation,
    NoneOrientationPlaced,
    SpecAccountingMismatch,
    SummaryMismatch,
    UnpackedSupplyMismatch,
    VolumeExceedsContainer,
    PackVsCountOnlyMismatch,
    AdapterParityMismatch
}

internal enum FastEngineStatus
{
    Valid,
    InvalidGeometry,
    InvalidAccounting,
    ParityMismatch,
    Exception
}

internal enum ReferenceEngineStatus
{
    Valid,
    InvalidGeometry,
    InvalidAccounting,
    Exception,
    Skipped
}

internal enum ComparisonOutcome
{
    FastHardFailure,
    ExactLayoutMatch,
    SameItemsDifferentCoords,
    SameVolumeDifferentSelection,
    FastVolumeWin,
    FastVolumeLoss,
    NotComparableConstrained,
    NotComparableRefInvalid,
    NotComparableRefException,
    NotComparableRefSkipped
}

internal sealed record OrderCase(
    string Name,
    PackingContainerSpec Container,
    IReadOnlyList<PackingItemSpec> Items,
    int TotalExpandedUnits,
    bool HasOrientationConstraints,
    int? FuzzTrialIndex = null,
    int? FuzzTrialSeed = null);

internal sealed record GeometryViolation(
    ViolationKind Kind,
    string Message);

internal sealed record EngineValidationSummary(
    bool IsValid,
    long OverlapCount,
    long OutOfBoundsCount,
    long AccountingErrorCount,
    long OrientationErrorCount,
    long PermutationErrorCount,
    long TotalViolationCount,
    IReadOnlyList<GeometryViolation> Violations,
    int InformationalOrientationViolationCount = 0,
    bool HasPackVsCountOnlyMismatch = false,
    bool HasAdapterParityMismatch = false);

internal sealed record CaseBenchmarkMetrics(
    double? RefMedianMs,
    long? RefMinAllocBytes,
    long? RefMaxAllocBytes,
    int? RefIterations,
    double? AdapterMedianMs,
    long? AdapterMinAllocBytes,
    long? AdapterMaxAllocBytes,
    int? AdapterIterations,
    double? FastPackMedianMs,
    long? FastPackMinAllocBytes,
    long? FastPackMaxAllocBytes,
    int? FastPackIterations,
    int? FastPackBatchSize,
    double? FastCountOnlyMedianMs,
    long? FastCountOnlyMinAllocBytes,
    long? FastCountOnlyMaxAllocBytes,
    int? FastCountOnlyIterations,
    double? SpeedupPackVsRef,
    double? SpeedupAdapterVsRef);

internal sealed record PlacementDto(
    int Id,
    decimal Dim1,
    decimal Dim2,
    decimal Dim3,
    decimal CoordX,
    decimal CoordY,
    decimal CoordZ,
    decimal PackDimX,
    decimal PackDimY,
    decimal PackDimZ);

internal sealed record LayoutDiffSample(
    string CaseName,
    ComparisonOutcome Classification,
    string ExactVolume,
    int FastPackedCount,
    int RefPackedCount,
    IReadOnlyList<PlacementDto> FastPlacements,
    IReadOnlyList<PlacementDto> RefPlacements);

internal sealed record ReplayContainerDto(
    int Id,
    decimal Length,
    decimal Width,
    decimal Height);

internal sealed record ReplayItemDto(
    int Id,
    decimal Dim1,
    decimal Dim2,
    decimal Dim3,
    int Quantity,
    string AllowedOrientations);

internal sealed record ReplayCaseDto(
    string Name,
    ReplayContainerDto Container,
    IReadOnlyList<ReplayItemDto> Items);

internal sealed record CaseRunResult(
    string Name,
    int TotalUnits,
    int ItemSpecCount,
    bool HasOrientationConstraints,
    FastEngineStatus FastStatus,
    int FastPackedCount,
    string FastExactVolume,
    decimal? FastReportedVolume,
    bool? FastCountOnlyParity,
    bool? FastAdapterParity,
    string? FastError,
    EngineValidationSummary? FastValidation,
    ReferenceEngineStatus ReferenceStatus,
    int? RefPackedCount,
    string? RefExactVolume,
    string? RefError,
    EngineValidationSummary? RefValidation,
    ComparisonOutcome Outcome,
    bool FastFewerCountAtEqualVolume,
    CaseBenchmarkMetrics? Benchmark,
    string? Note,
    int? FuzzTrialIndex = null,
    int? FuzzTrialSeed = null,
    string? GeneratorVersion = null);

internal sealed record AggregateSummary(
    int TotalCases,
    int ComparableCases,
    int FastHardFailures,
    int ExactLayoutMatches,
    int SameItemsDifferentCoords,
    int SameVolumeDifferentSelection,
    int FastVolumeWins,
    int FastVolumeLosses,
    int NotComparableConstrained,
    int NotComparableRefInvalid,
    int NotComparableRefExceptions,
    int NotComparableRefSkipped,
    int FastFewerCountAtEqualVolume,
    int RefInvalidTotal,
    int RefExceptionTotal,
    int RefSkippedTotal,
    double TotalElapsedMs,
    double? BenchTotalRefMedianMs,
    double? BenchTotalFastPackMedianMs,
    double? BenchTotalAdapterRefMedianMs,
    double? BenchTotalAdapterMedianMs,
    double? BenchTotalSpeedupPackVsRef,
    double? BenchTotalSpeedupAdapterVsRef,
    int BenchComparableCaseCount,
    int BenchAdapterComparableCaseCount);

internal sealed record HarnessReport(
    string SchemaVersion,
    string ToolVersion,
    string FastEbAfitVersion,
    string ReferenceVersion,
    string RuntimeVersion,
    string OsArchitecture,
    string BuildConfiguration,
    string Mode,
    string? InputPath,
    int? Seed,
    string? FuzzProfile,
    string? GeneratorVersion,
    int? SkipRefOver,
    int MaxUnits,
    bool AllowVolumeLoss,
    bool BenchEnabled,
    DateTimeOffset TimestampUtc,
    int ExitCode,
    AggregateSummary Summary,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<CaseRunResult> Cases,
    IReadOnlyList<LayoutDiffSample> LayoutDiffSamples,
    IReadOnlyList<ReplayCaseDto> ReplayableFailures);

internal sealed class DatasetLoadException : Exception
{
    public DatasetLoadException(string message) : base(message)
    {
    }

    public DatasetLoadException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

internal sealed class CliParseException : Exception
{
    public CliParseException(string message) : base(message)
    {
    }
}

internal static class ReportJsonContext
{
    public static readonly System.Text.Json.JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() }
    };
}
