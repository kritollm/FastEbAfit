# Changelog

All notable changes to **FastEbAfit** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.1.0] - 2026-12-18

### Added
- **`ItemOrientations` `[Flags]` enum (`byte`):** Per-item 3D orthogonal rotation constraints with presets `All` (`0x3F`, default), `UprightOnly` ("This Side Up"), `Fixed`, and `None`, plus all 6 individual orthogonal orientation flags (`Dim1X_Dim2Z_Dim3Y`, `Dim2X_Dim1Z_Dim3Y`, `Dim1X_Dim3Z_Dim2Y`, `Dim3X_Dim1Z_Dim2Y`, `Dim2X_Dim3Z_Dim1Y`, `Dim3X_Dim2Z_Dim1Y`) using the documented `Dim1 = Length (X)`, `Dim2 = Width (Z)`, `Dim3 = Height (Y / up)` convention.
- **Backward-compatible `AllowedOrientations` API:** Optional `AllowedOrientations` parameter and `init` property (default `ItemOrientations.All`) on `PackingItemSpec` and `WeightedItemSpec`, preserving full v1.0.0 constructor, object-initializer, and `Deconstruct` compatibility.
- **Single-container rotation constraints (`FastEbAfitPacker`):** Full orientation-mask enforcement across all 6 container variants (disabling symmetric container-variant deduplication when constrained), candidate layer generation, `FindBox`, single-item fast path, homogeneous grid + 2-block guillotine fast path, unique-type grouping (keeping distinct orientation masks separate), `> 64` unique-type fallback, and exact `decimal` fallback. Items with `ItemOrientations.None` remain unpacked without illegal placement.
- **Multi-container rotation constraints (`MultiContainerPacker`):** Orientation-aware template dimension filtering, bulk optimization, oversize detection and legally oriented oversize containers, weight-trimmed container downsizing, identical-tail container reuse validation, and unpacked handling for `ItemOrientations.None`.
- **Rotation constraint test coverage:** Comprehensive unit, differential, and randomized fuzz tests covering all 6 orientation flags across all 6 container variants, `UprightOnly`, `Fixed`, `None`, custom bitmasks, fast paths, `decimal` fallback, `> 64` unique types, multi-container flows, and 0-byte hot-path allocation verification.
- **AI coding agent integration guide (`llms.txt`):** Added a token-efficient [`llms.txt`](llms.txt) reference at the repository root (and bundled at the root of both NuGet packages) plus a README AI-agent integration section documenting API selection, the `X=Length, Z=Width, Y=Height` convention, `ItemOrientations`, and common pitfalls.

### Changed
- Preserved **0 B managed heap allocation** on `FastEbAfitPacker` `Span<T>` APIs and **exact v1.0.0 parity** when using the default `ItemOrientations.All`.

## [1.0.0] - 2026-12-18

### Added
- **`FastEbAfit` package** (zero dependencies, multi-targeted for `net8.0`, `net9.0`, `net10.0`, NativeAOT & trim compatible):
  - `FastEbAfitPacker`: zero-allocation 3D EB-AFIT single-container packing engine with `Span<T>` (`Pack`, `PackCountOnly`) and convenience `IReadOnlyList<PackingItemSpec>` overloads.
  - Scaled `long`/`Int128` geometry engine (with automatic exact `decimal` fallback beyond 6 decimal places), `ulong` bitmask iteration for up to 64 unique item types (with automatic fallback for >64 types), homogeneous 6-orientation grid + 2-block guillotine split, symmetric container orientation deduplication, and branch-and-bound pruning.
  - `MultiContainerPacker`: domain-independent multi-container packer supporting global (`MultiContainerOptions.MaxWeightPerContainer`) and per-template (`ContainerTemplate.MaxWeight`) weight limits, two-pass ceiling-first bulk cloning (`PackCountOnly` sweep + single coordinate materialization), branch-and-bound template pruning, weight-trimmed container downsizing, identical-tail container reuse, and oversized item handling.
  - Input validation (`ArgumentNullException` for null inputs; `ArgumentOutOfRangeException` for invalid `MultiContainerOptions` thresholds).
- **`FastEbAfit.CromulentBisgetti` package**:
  - Unofficial drop-in `IPackingAlgorithm` (`FastEbAfitAlgorithm`) and static `FastEbAfitAdapter.Run` helper for `CromulentBisgetti.ContainerPacking` that never mutates input `Item` instances.
- **Test & Benchmark Suites**:
  - Differential parity and 150-trial randomized fuzz tests verifying zero overlaps, strict bounds, 0-byte hot-path allocation, and equal-or-better volume vs. reference `EB_AFIT`.
  - 50-trial multi-container differential/invariant fuzz tests (bulk on/off, global & per-template weight caps) and edge-case tests.
  - BenchmarkDotNet + quick-runner console suite (`benchmarks/FastEbAfit.Benchmarks`).
