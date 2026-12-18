# Changelog

All notable changes to **FastEbAfit** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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
