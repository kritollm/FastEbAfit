# Contributing to FastEbAfit

Thank you for your interest in contributing to **FastEbAfit**!

## Prerequisites

- [.NET 8, .NET 9, .NET 10, and .NET 11 SDKs](https://dotnet.microsoft.com/download) (matching the multi-targeted TFMs in `FastEbAfit.csproj` and `FastEbAfit.CromulentBisgetti.csproj`).

## Building, Testing, and Benchmarking

Run all commands from the repository root:

```powershell
# Restore & build all target frameworks in Release (warnings are treated as errors)
dotnet build FastEbAfit.sln -c Release

# Run the full xUnit suite (unit, differential parity, zero-alloc, and fuzz tests)
dotnet test FastEbAfit.sln -c Release --no-build

# Pack NuGet & symbol packages locally
dotnet pack FastEbAfit.sln -c Release --no-build -o artifacts/nupkg

# Run quick Release benchmarks (or omit `-- --quick` for full BenchmarkDotNet)
dotnet run --project benchmarks/FastEbAfit.Benchmarks -c Release -- --quick
```

## Guidelines

1. **Zero-allocation hot paths:** Keep `FastEbAfitPacker.Pack` and `FastEbAfitPacker.PackCountOnly` span overloads allocation-free on managed heaps (`GC.GetAllocatedBytesForCurrentThread() == 0`) on warmed scaled-integer paths (`≤ 6` decimal places).
2. **NativeAOT & trimming:** Maintain `IsAotCompatible` and `EnableTrimAnalyzer` compliance in `FastEbAfit` with zero compiler/analyzer warnings (`TreatWarningsAsErrors` is enabled).
3. **Domain independence:** Keep `FastEbAfit` strictly domain-free (no carrier, ERP, or store-specific concepts).
4. **Geometric & differential tests:** Any packing heuristic or pruning change must preserve zero item overlap, strict container bounds, exact unit accounting, and equal-or-better packed volume against reference tests.
5. **Formatting & docs:** Follow `.editorconfig` and document all public types and members with XML doc comments.

## License

By contributing, you agree that your contributions will be licensed under the [MIT License](LICENSE).
