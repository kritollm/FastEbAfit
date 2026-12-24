# Changelog

All notable changes to **FastEbAfit** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.3.2] - 2026-12-24

### Added
- **`.NET 11` (`net11.0`) target framework support:** Added `net11.0` to `FastEbAfit` and `FastEbAfit.CromulentBisgetti` NuGet packages (`net8.0;net9.0;net10.0;net11.0`), as well as `FastEbAfit.Tests`, `FastEbAfit.DiffHarness`, `FastEbAfit.DiffHarness.Tests`, and `FastEbAfit.Benchmarks`, with full `.NET 11` (`11.0.x`) build, test, and zero-allocation verification in GitHub Actions CI.

## [1.3.1] - 2026-12-24

### Added
- **NuGet package icon (`<PackageIcon>icon.png</PackageIcon>`):** Added a custom 128×128 isometric 3D packed-cube icon (`docs/assets/icon.png`) bundled inside both `FastEbAfit` and `FastEbAfit.CromulentBisgetti` NuGet packages.
- **3D WebGL demo preview image in `README.md`:** Embedded a clickable `demo-preview.png` screenshot of the interactive 3D visualizer linking directly to `https://kritollm.github.io/FastEbAfit/`.
- **Release documentation & NuGet guardrail:** Added `AGENTS.md`, `.agents/skills/release-docs-checklist/` (with automated `check_release_docs.py` validation for changelog integrity, AI credits, public enum docs, HTTPS-only README images, and `<PackageIcon>`), and enforced it in `.github/workflows/ci-and-publish.yml`.

### Fixed
- **NuGet.org README images & links:** Replaced relative image and repository paths (`docs/assets/benchmarks.svg`, `LICENSE`, `llms.txt`, `tools/FastEbAfit.DiffHarness/README.md`) with absolute `raw.githubusercontent.com` / `github.com` HTTPS URLs so images and links render properly on NuGet.org as well as GitHub.

## [1.3.0] - 2026-12-24

### Added
- **Weight-aware & dominant-resource multi-container ordering (`MultiContainerOrderingStrategy`):** Added opt-in `MultiContainerOptions.OrderingStrategy` with four strategies:
  - `VolumeThenInputOrder` (`0`, default) — preserves the exact unchanged `v1.2.0` path (bit-for-bit identical output, 0% overhead).
  - `VolumeThenWeightDescending` (`1`) — sorts groups by volume descending, weight descending, and input order ascending so lighter items stay available as weight fillers (hits the theoretical 10-box / 100% weight utilization lower bound on `SameDims_DiffWeights`).
  - `DominantResourceDescending` (`2`) — 2D vector bin-packing score `max(volume / refVolume, weight / refWeight)` descending using exact `10⁸⁴` `BigInteger` rational arithmetic (immune to precision loss and `< 1e-28` underflow), falling back to `VolumeThenWeightDescending` when unweighted.
  - `AutoBest` (`3`) — evaluates distinct candidate orderings on weight-constrained multi-container orders (skipping duplicates and extra passes when unweighted or single-container packing succeeds) and selects the best result by success, fewest unpacked items, fewest containers, and lowest total shipping container volume.
  - Invalid enum values are rejected with zero-allocation `(uint)` bounds validation (`ArgumentOutOfRangeException`).
- **Opt-in container orientation (`PackingContainerSpec` & `ContainerTemplate`):**
  - Added `AllowedOrientations` (default `ItemOrientations.Fixed`) to `PackingContainerSpec` (56 B) and `ContainerTemplate`, allowing closed shipping cartons to rotate into `All` or custom orientation subsets while keeping pallets/open totes `Fixed`.
  - Zero-cost default path: when `AllowedOrientations` is `Fixed` (or all items allow `ItemOrientations.All`), `FastEbAfitPacker` executes the unchanged fast path with 0% overhead and **0 B heap allocation** on warmed scaled-integer `Span<T>` paths.
  - Distinct container-up orientation pruning: evaluates at most 3 orientations for yaw-symmetric/`UprightOnly` items and at most 6 for asymmetric/`Fixed` items, using a Phase A count-only sweep (`writePlacements: false`) followed by a single Phase B materialization pass directly into caller spans, with exact zero-allocation `ExactPackVolume` tie-breaking on high-scale/large decimal ties.
  - Weight-aware rotatable template evaluation in `MultiContainerPacker` evaluates each distinct valid container orientation independently under weight limits.
  - Exposed effective orientation and dimensions via `PackingContainerSpec.GetEffectiveDimensions`, `FastPackSummary.ContainerOrientation` (96 B, zero extra struct bytes), `PackResult` (`ContainerOrientation`, `EffectiveContainerLength`, `EffectiveContainerWidth`, `EffectiveContainerHeight`), and `PackedContainer` (`ContainerOrientation`, effective `Length`, `Width`, `Height` matching `Placements`).
- **100% `v1.2.0` binary & source backward compatibility:** Preserved exact `v1.0.0`–`v1.2.0` constructors, `Deconstruct` overloads, and struct sizes (`Unsafe.SizeOf<PackingContainerSpec>() == 56 B`, `Unsafe.SizeOf<FastPackSummary>() == 96 B`) using XOR-encoded padding bytes so zero-initialized `default`/`initobj` structs decode to `ItemOrientations.Fixed` (while explicit `ItemOrientations.None` still packs 0 items), plus `[JsonConstructor]` attributes for `System.Text.Json` round-trips on `PackResult`, `ContainerTemplate`, and `PackedContainer`.
- **Test suites:** Added `MultiContainerOrderingTests`, `ContainerOrientationTests`, and `AdversarialV13BreakTests` covering ordering strategies, exact `10⁸⁴` rational scoring, opt-in container orientations, 0 B Span allocations, zero-init/`initobj` & JSON round-trips, and `v1.2.0` ABI compatibility.
- **Interactive 3D WebGL visualizer & benchmark graphic:** Added a zero-build Three.js demo in `demo/` (deployed to GitHub Pages via `.github/workflows/pages.yml`) with 4 pre-computed FEFCO/EU order examples, an Input/Output JSON inspector, and an optional collapsed local API connector, plus the self-contained log-scale speedup SVG (`docs/assets/benchmarks.svg`) and `docs/SHOW-HN-DRAFT.md`.

### Fixed
- **Zero-allocation `.NET 8.0` Tier-0 span lookup (`FastEbAfitPacker`):** Replaced multi-byte `ReadOnlySpan<long>` (`Pow10Table`) and `ReadOnlySpan<int>` (Ciura ShellSort gaps) collection expressions with inline switch/loop helpers (`Pow10`, `CiuraGap`), eliminating `RuntimeHelpers.CreateSpan<T>` `System.RuntimeFieldInfoStub` (64 B / 128 B) per-call allocations on `.NET 8.0` Tier-0 and fixing all five `.NET 8.0` zero-allocation CI test failures without adding any static constructor or runtime overhead.
- **Zero-allocation `ExactPackVolume` tie-breaking & struct `new()` compatibility (`17fc8a9`):** Replaced `ArrayPool` + `BigInteger` orientation tie-breaking with stack-only `ExactPackVolume` (eliminating `OutOfMemoryException` on `int.MaxValue` quantities and 960 B heap allocation on 6-decimal ties), and removed redundant explicit parameterless constructors on `PackingContainerSpec` and `FastPackSummary` so `= new()` compiles cleanly without `CS1736`.

### Changed
- **Documentation:** Updated `ROADMAP.md` §1 and §2 to mark both features as implemented and corrected §3's bundled sample description from the old 1,871-case claim to the 720-case deterministic synthetic FEFCO/EU carton corpus (`anonymized-ecommerce-orders.json`).

## [1.2.0] - 2026-12-19

### Added
- **Specialized `Int32` SoA + SIMD + compact skyline engine (`FastEbAfitPacker`):** When scaled dimensions fit within `2,000,000` (covering virtually all real-world millimeter/sub-millimeter shipments), `FastEbAfitPacker` now dispatches to an `Int32` Structure-of-Arrays orientation table with 64-bit bitmask filtering, AVX2/Vector256-accelerated candidate-layer scoring, compact array-backed skyline state, dead-volume branch-and-bound pruning, and an ultra-fast single-spec bypass — delivering **~11×–14× speedup on `Mixed 160`**, **~3× speedup on `Bulk 1000` (`Pack`)**, and strong speedups across constrained-rotation workloads vs. `v1.1.0`, while preserving **0 B observed heap allocation** on warmed scaled-integer Span APIs (`≤ 6` decimal places).
- **Static `6×64` orientation lookup table (`OrientationMath.VariantSolverMaskLut`):** Replaces per-variant bit-shuffling switches with a single 384-byte static PE data-segment lookup table (exhaustively unit-tested against all 384 variant × mask permutations).
- **Grouped `MultiContainerPacker` pipeline:** Eliminates flat per-unit `List<UnitMeta>` expansion via pooled `ItemGroup` + `OrigRun` accounting, pre-scored `(UpperCount DESC, TemplateIdx ASC)` template probing, homogeneous single-group weight-capped fast path, and exact complete-pack pruning (`PackCompleteOnly`), delivering **1.7×–3.6× faster multi-container packing** and **38%–74% lower allocations** across mixed and scaling workloads.
- **Quality-floor, numeric-hardening & concurrency test suites:** Added `QualityFloorAndRegressionTests` (48 single-container + 24 multi-container fixtures + 0 B Span assertions) and `AstraAuditRegressionTests` (30 targeted edge-case, 28-digit precision, extreme-magnitude overflow/underflow, 384-entry LUT, non-aliasing, and multi-threaded `Parallel.For` concurrency tests).

### Fixed
- **Skyline equal-neighbor coordinate capture (`FastEbAfitPacker`):** Fixed an inherited `v1.0.0`/`v1.1.0` bug in the `Int64` and `decimal` engines where `nodes[pre].CumX += state.CBoxX` was mutated before capturing `coordX`, which could emit overlapping placements on flush equal-neighbor skylines.
- **Independent per-container `Placements` ownership (`MultiContainerPacker`):** Bulk-cloned containers now each own an independent `PackedItemPlacement[]` copy instead of sharing one array reference across sibling containers (matches identical-tail reuse). Note: for pure `Bulk 1000` workloads with 14 emitted containers, independent array ownership increases total allocations (~151 KB vs. ~35 KB aliased in `v1.1.0`) as an intentional memory-safety trade-off.
- **Strict weight enforcement at 28-digit precision & high magnitudes (`MultiContainerPacker`):** Eliminated overweight normal containers caused by grouped decimal rounding (`SafeCap`, `ComputeWeightBounds`, downsizing, identical-tail reuse, and winner materialization) or rounded volume underestimation (`ComputeMaxByVol`), using exact `BigInteger` verification whenever scales exceed 12 digits or magnitudes reach `10¹⁵` (zero overhead on ordinary weights).
- **Strict zero-epsilon `decimal` fallback geometry (`FastEbAfitPacker`):** Added directed upward rounding (`DecimalAddRoundUp`) for skyline coordinates (`CumX`, `CumZ`, `PackedY`, and `LayerInLayer`) with exact `BigInteger` fallback for high scales (`> 12`) and high magnitudes (`≥ 10¹⁵`), plus exact boundary checks in `AnalyzeBoxDecimal`, eliminating 1-ULP overlapping and out-of-bounds placements; aligned search/replay early-stop semantics when tiny volumes round away.
- **Extreme magnitude overflow & underflow hardening:** Added `Int128` saturating volume/layer-evaluation math, `ComputeVolumeSafe` (smallest × largest first) to avoid intermediate overflow/underflow on representable volumes, widened homogeneous guillotine `c1 + c2` arithmetic for `int.MaxValue` quantities, and overflow-safe saturation across `MultiContainerPacker` (`ti.Volume * 3`, `ComputeStopCount`, `SumLargestVolume`/`SumSmallestVolume`, utilization bounds, and extreme `10²⁸` weights/volumes).
- **Equal-volume ordering & downsizing pruning (`MultiContainerPacker`):** Preserves deterministic input ordering (including non-adjacent equal-volume interleaving) instead of relying on unstable `List<T>.Sort` (`IntroSort`), and avoids skipping weight-trimmed downsizing candidates in the early utilization guard.
- **Adapter timing & pool exception safety:** Replaced `Stopwatch.StartNew()` heap allocation with `Stopwatch.GetTimestamp()` in `FastEbAfitAdapter.Run`, and ensured all `ArrayPool<T>.Shared` rentals are exception-safe inside `try`/`finally` blocks.

### Changed
- **Equal-volume multi-container tie-breaking:** Deterministic input-order grouping replaces `v1.1.0`'s unstable `List<T>.Sort` (`IntroSort` for `> 16` units) on equal-volume items; on mixed-weight identical-dimension inputs this is strictly deterministic and packs higher item counts on early containers.
- **Engine tie-breaking consistency:** `Int32`, `Int64`, and `decimal` engines consistently prefer higher packed item counts on equal-volume ties.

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
