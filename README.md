# FastEbAfit

[![CI and NuGet Publish](https://github.com/kritollm/FastEbAfit/actions/workflows/ci-and-publish.yml/badge.svg)](https://github.com/kritollm/FastEbAfit/actions/workflows/ci-and-publish.yml)
[![NuGet](https://img.shields.io/nuget/v/FastEbAfit.svg)](https://www.nuget.org/packages/FastEbAfit)
[![Live 3D Demo](https://img.shields.io/badge/Live_3D_Demo-GitHub_Pages-0ea5e9)](https://kritollm.github.io/FastEbAfit/)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/kritollm/FastEbAfit/blob/main/LICENSE)

High-performance, zero-allocation **3D EB-AFIT** container and multi-container bin packing library for **.NET 8, .NET 9, .NET 10, and .NET 11** (NativeAOT & trim compatible).

**17×–48× faster** on small, uniform, and all-unique orders, **~6,000×–38,000× faster** on large multi-SKU shipments, and **~184,000× faster** on homogeneous bulk loads (via `FastEbAfitPacker.Pack` vs. classic `decimal`-based `CromulentBisgetti.ContainerPacking.EB_AFIT`), with **0 bytes** of managed heap allocation on warmed scaled-integer Span hot paths (`≤ 6` decimal places) and equal-or-better packed volume.

![FastEbAfit Benchmarks](https://raw.githubusercontent.com/kritollm/FastEbAfit/main/docs/assets/benchmarks.svg)

---

## Packages

| Package | Dependencies | Description |
|---|---|---|
| **`FastEbAfit`** | *None* | Zero-dependency 3D single-container (`FastEbAfitPacker`) and multi-container (`MultiContainerPacker`) engine. |
| **`FastEbAfit.CromulentBisgetti`** | `FastEbAfit`, `CromulentBisgetti.ContainerPacking` | Unofficial drop-in `IPackingAlgorithm` adapter for existing `CromulentBisgetti.ContainerPacking` users. |

---

## Interactive 3D WebGL Visualizer

**[Open the Live 3D Demo →](https://kritollm.github.io/FastEbAfit/)** (hosted via GitHub Pages)

[![FastEbAfit Interactive 3D WebGL Visualizer](https://raw.githubusercontent.com/kritollm/FastEbAfit/main/docs/assets/demo-preview.png)](https://kritollm.github.io/FastEbAfit/)

Inspect packed boxes, fragile top-only layers, exploded views, step-by-step placement animations, and shipping savings directly in the browser — **zero build step**. Or run it locally:

```bash
python -m http.server 8080 --directory demo
```

Open `http://localhost:8080`. It runs **100% offline** out of the box with 4 pre-computed, geometrically verified presets (*Small E-Commerce*, *Fragile Top-Only Glassware*, *Multi-Box Order*, and *Heavy vs DIM Weight*), and also supports an optional configurable HTTP endpoint URL for live visualization against any compatible packing service.

---

## Key Features

- **0-byte managed allocation hot path:** `FastEbAfitPacker.Pack(...)` and `PackCountOnly(...)` use `stackalloc` + `ArrayPool<T>` integer-indexed `ScrapPad` structures (`0 B` observed heap allocation on warmed scaled-integer Span paths up to 6 decimal places).
- **Rotation constraints ("This Side Up" & orientation locking):** Per-item `[Flags]` `ItemOrientations` bitmasks (`UprightOnly`, `Fixed`, `All`, `None`, or custom subsets of the 6 orthogonal 3D orientations) and opt-in container orientation (`AllowedOrientations`, default `ItemOrientations.Fixed`) across both `FastEbAfitPacker` and `MultiContainerPacker` with `0 B` heap allocation on warmed scaled-integer Span APIs (`≤ 6` decimal places).
- **Scaled `Int32` SoA + SIMD & `Int128` arithmetic:** Replaces 128-bit `decimal` math in inner packing loops with a specialized `Int32` Structure-of-Arrays + AVX2/Vector256 engine (for scaled dimensions `≤ 2,000,000`), an exact `long`/`Int128` scaled engine up to 6 decimal places, and a strict zero-overlap `decimal` fallback beyond 6 decimal places.
- **`O(N · U)` unique-type grouping:** Collapses duplicate dimensions into unique item types with `ulong` bitmask iteration (`BitOperations.TrailingZeroCount`), plus automatic fallback for `> 64` distinct types.
- **Analytical & branch-and-bound pruning:**
  - Single-item 6-orientation fast check.
  - Homogeneous analytical 6-orientation grid + 2-block guillotine split.
  - Symmetric container orientation deduplication (cube = 1, square prism = 3) and layer-thickness deduplication.
  - Early exit on 100% packed volume and layer-boundary upper-bound pruning.
- **Domain-free `MultiContainerPacker`:**
  - Global and per-template weight limits (`MaxWeightPerContainer`, `ContainerTemplate.MaxWeight`) and opt-in `MultiContainerOrderingStrategy` (`VolumeThenInputOrder`, `VolumeThenWeightDescending`, `DominantResourceDescending`, `AutoBest`).
  - Two-pass ceiling-first bulk cloning (`PackCountOnly` sweep + single coordinate materialization).
  - Branch-and-bound template pruning, weight-trimmed container downsizing, and identical-tail container reuse.

---

## 30-Second Quickstarts

### 1. Friendly Single-Container API (`FastEbAfit`)

```csharp
using FastEbAfit;

var container = new PackingContainerSpec(Id: 1, Length: 60m, Width: 40m, Height: 40m);
var items = new[]
{
    new PackingItemSpec(Id: 101, Dim1: 24m, Dim2: 18m, Dim3: 12m, Quantity: 10),
    new PackingItemSpec(Id: 102, Dim1: 15m, Dim2: 10m, Dim3: 8m,  Quantity: 20)
};

PackResult result = FastEbAfitPacker.Pack(in container, items);

Console.WriteLine($"Packed: {result.Summary.PackedCount}/{result.Summary.TotalItemCount} " +
                  $"({result.Summary.PercentContainerVolumePacked:F1}% fill)");
```

### 2. Zero-Allocation `Span<T>` API (`0 B` Heap Allocation)

```csharp
using FastEbAfit;

var container = new PackingContainerSpec(1, 60m, 40m, 40m);
ReadOnlySpan<PackingItemSpec> items =
[
    new PackingItemSpec(1, 24m, 18m, 12m, Quantity: 15)
];

// Count & volume only (ideal when scanning many candidate box templates)
FastPackSummary summary = FastEbAfitPacker.PackCountOnly(in container, items);

// Or materialize full 3D coordinates into a caller-owned / pooled span
Span<PackedItemPlacement> placements = stackalloc PackedItemPlacement[15];
FastPackSummary full = FastEbAfitPacker.Pack(in container, items, placements, out int written);
```

### 3. Multi-Container & Weight-Limited Packing (`MultiContainerPacker`)

```csharp
using FastEbAfit;

var templates = new ContainerTemplate[]
{
    new(1, "Small",  30m, 20m, 15m),
    new(2, "Medium", 50m, 35m, 25m),
    new(3, "Large",  60m, 40m, 40m, MaxWeight: 30m)
};

var items = new WeightedItemSpec[]
{
    new(1, 24m, 18m, 12m, Weight: 2.5m, Quantity: 15),
    new(2, 15m, 10m, 8m,  Weight: 0.5m, Quantity: 40)
};

var result = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
{
    MaxWeightPerContainer = 30m,
    MaxContainers = 40,
    // Optional (v1.3.0): VolumeThenInputOrder (default), VolumeThenWeightDescending,
    // DominantResourceDescending, or AutoBest for weight-constrained orders
    OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
});
```

| `MultiContainerOrderingStrategy` | Behavior |
|---|---|
| `VolumeThenInputOrder` *(default)* | Volume descending, preserving input order on ties (bit-for-bit identical to `v1.2.0`). |
| `VolumeThenWeightDescending` | Volume descending, then **weight descending**, keeping lighter SKUs available as weight fillers. |
| `DominantResourceDescending` | 2D vector score `max(vol / refVol, weight / refWeight)` descending (exact `10⁸⁴` `BigInteger` math; unweighted falls back to `VolumeThenWeightDescending`). |
| `AutoBest` | Evaluates distinct candidate orderings on weight-constrained multi-container orders and picks the fewest containers / lowest total shipping volume. |

_Note:_ `OrderingStrategy` controls **cross-container item selection priority** (so heavy/dense SKUs are paired with light fillers instead of being stranded at the end) — it does not enforce physical bottom-vs-top stacking inside a single box.

### 4. Rotation Constraints ("This Side Up" & Opt-In Container Orientation)

FastEbAfit follows the axis convention **`Dim1` = Length (X)**, **`Dim2` = Width (Z)**, and **`Dim3` = Height (Y / up)** — matching `PackingContainerSpec(Length, Width, Height)` and `PackedItemPlacement(PackDimX, PackDimY, PackDimZ)`.

Pass `AllowedOrientations` (defaults to `ItemOrientations.All`) on `PackingItemSpec` or `WeightedItemSpec` using presets (`UprightOnly`, `Fixed`, `All`, `None`) or bitwise combinations of the 6 orthogonal flags (`Dim1X_Dim2Z_Dim3Y`, `Dim2X_Dim1Z_Dim3Y`, `Dim1X_Dim3Z_Dim2Y`, `Dim3X_Dim1Z_Dim2Y`, `Dim2X_Dim3Z_Dim1Y`, `Dim3X_Dim2Z_Dim1Y`). Items with `ItemOrientations.None` have no legal orientation and remain unpacked.

For closed shipping cartons that can be turned upright in transit, you can also opt into container orientation (`AllowedOrientations`, default `ItemOrientations.Fixed`) on `PackingContainerSpec` and `ContainerTemplate`:

```csharp
using FastEbAfit;

// Single container: allow carton rotation so tall UprightOnly items fit upright
var container = new PackingContainerSpec(
    Id: 1, Length: 60m, Width: 25m, Height: 20m,
    AllowedOrientations: ItemOrientations.All);

var items = new[]
{
    // "This Side Up": keeps Dim3 (Height = 50m) vertical along Y, allowing 0° or 90° horizontal yaw
    new PackingItemSpec(Id: 101, Dim1: 20m, Dim2: 15m, Dim3: 50m, Quantity: 1,
        AllowedOrientations: ItemOrientations.UprightOnly),

    // Locked orientation: Dim1 -> X, Dim2 -> Z, Dim3 -> Y (no rotation)
    new PackingItemSpec(Id: 102, Dim1: 18m, Dim2: 12m, Dim3: 10m, Quantity: 2,
        AllowedOrientations: ItemOrientations.Fixed),

    // Custom [Flags] mask: allow only orientations with Dim2 vertical (along Y)
    new PackingItemSpec(Id: 103, Dim1: 18m, Dim2: 10m, Dim3: 14m, Quantity: 2,
        AllowedOrientations: ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim3X_Dim1Z_Dim2Y)
};

PackResult result = FastEbAfitPacker.Pack(in container, items);
// result.ContainerOrientation holds the chosen orientation flag;
// result.EffectiveContainerLength / Width / Height match the Placements frame.

// Multi-container: keep pallets Fixed, allow closed cartons to rotate
var templates = new ContainerTemplate[]
{
    new(1, "Pallet", 120m, 80m, 100m, MaxWeight: 500m, AllowedOrientations: ItemOrientations.Fixed),
    new(2, "Carton",  60m, 25m,  20m, MaxWeight:  25m, AllowedOrientations: ItemOrientations.All)
};
```

Effective orientation helpers added in `v1.3.0`:
- `PackingContainerSpec.GetEffectiveDimensions(orientation, out effectiveLength, out effectiveWidth, out effectiveHeight)` maps canonical dims for a chosen single orientation flag.
- `FastPackSummary.ContainerOrientation` (zero extra struct bytes) and `PackResult.ContainerOrientation` / `EffectiveContainerLength` / `EffectiveContainerWidth` / `EffectiveContainerHeight` expose the chosen orientation frame.
- `PackedContainer.ContainerOrientation` reports the chosen orientation; `PackedContainer.Length/Width/Height` hold effective dimensions matching `Placements`, while `PackedContainer.Template` keeps canonical catalog dimensions.

### 5. Drop-In `CromulentBisgetti.ContainerPacking` Adapter (`FastEbAfit.CromulentBisgetti`)

```csharp
using CromulentBisgetti.ContainerPacking.Algorithms;
using CromulentBisgetti.ContainerPacking.Entities;
using FastEbAfit.CromulentBisgetti;

IPackingAlgorithm algorithm = new FastEbAfitAlgorithm();
AlgorithmPackingResult result = algorithm.Run(container, items); // Does not mutate input Item instances
```

---

## Using with AI Coding Agents (`llms.txt`)

FastEbAfit ships a compact, token-efficient [`llms.txt`](https://github.com/kritollm/FastEbAfit/blob/main/llms.txt) guide at the repository root (and bundled at the root of both NuGet packages) for AI coding assistants and documentation tools such as Context7.

To get accurate code generation right away, point your assistant to [`llms.txt`](https://github.com/kritollm/FastEbAfit/blob/main/llms.txt) or paste this quick context snippet:

```text
Use FastEbAfit (namespace FastEbAfit) for 3D bin packing:
- Axis convention: X = Length (Dim1), Z = Width (Dim2), Y = Height / up (Dim3).
  PackingContainerSpec(Id, Length, Width, Height) -> PackDimX=X, PackDimY=Y (Height), PackDimZ=Z (Width).
- Rotation constraints: pass AllowedOrientations on PackingItemSpec / WeightedItemSpec
  (default ItemOrientations.All; UprightOnly ["This Side Up", Dim3 along Y], Fixed, None, or custom [Flags] bitmasks),
  and optionally AllowedOrientations on PackingContainerSpec / ContainerTemplate (default ItemOrientations.Fixed).
- API choice: FastEbAfitPacker.PackCountOnly / Pack(Span<T>) for 0 B hot paths;
  FastEbAfitPacker.Pack(IReadOnlyList<T>) for simple single-container runs;
  MultiContainerPacker.Pack for multi-box selection, weight caps, OrderingStrategy (VolumeThenInputOrder [default],
  VolumeThenWeightDescending, DominantResourceDescending, AutoBest), and oversize handling;
  FastEbAfitAlgorithm / FastEbAfitAdapter.Run for CromulentBisgetti drop-in compatibility.
```

---

## Benchmarks (Release x64)

_Run locally via `dotnet run --project benchmarks/FastEbAfit.Benchmarks -c Release -- --quick` (or without `--quick` for full BenchmarkDotNet):_

<!-- BENCHMARK_TABLE_START -->
### Single-Container (`CromulentBisgetti.EB_AFIT` vs `FastEbAfit` v1.2.0, Release x64, .NET 10)

_Both engines receive steady-state Tier-1 JIT warm-up, input cloning is excluded from `EB_AFIT` timing, and every row produces identical packed count and packed volume:_

| Scenario | Reference `EB_AFIT` | `FastEbAfitAdapter.Run` (Drop-in) | `FastEbAfitPacker.Pack` (0-alloc) | Speedup (`Pack` vs Ref) | What drives the speedup |
|---|---:|---:|---:|---:|---|
| Small order (`5 SKUs`, 8 items) | 0.051 ms (7.0 KB) | 0.004 ms (1.8 KB) | 0.0030 ms (**0 B**) | **17.0×** | Small complete pack |
| Unique 20 (`20 SKUs × 1`) | 0.336 ms (17.8 KB) | 0.019 ms (4.1 KB) | 0.0173 ms (**0 B**) | **19.4×** | Zero duplicate collapsing — pure `Int32` SoA + SIMD + 0 B |
| Unique 50 (`50 SKUs × 1`) | 3.047 ms (39.1 KB) | 0.114 ms (10.0 KB) | 0.1089 ms (**0 B**) | **28.0×** | Zero duplicate collapsing — pure `Int32` SoA + SIMD + 0 B |
| Medium order (`8 SKUs`, 25 items) | 0.340 ms (13.8 KB) | 0.010 ms (5.1 KB) | 0.0079 ms (**0 B**) | **43.0×** | Typical multi-unit e-commerce shipment |
| Uniform 15 (single SKU) | 0.029 ms (7.0 KB) | 0.001 ms (3.2 KB) | 0.0006 ms (**0 B**) | **47.5×** | Homogeneous analytical grid fast path |
| Mixed 160 (`8 SKUs`, 160 items) | 550.568 ms (279.4 KB) | 0.100 ms (31.5 KB) | 0.0926 ms (**0 B**) | **5,945.7×** | General 3D EB-AFIT solver (no grid shortcut) |
| Pallet Mixed 400 (`10 SKUs × 40`) | 5,696.380 ms (449.2 KB) | 0.167 ms (78.4 KB) | 0.1501 ms (**0 B**) | **37,963.2×** | General 3D EB-AFIT solver, large pallet (`5.7 s → 0.15 ms`) |
| Bulk 1000 (small SKU) | 3,092.434 ms (255.8 KB) | 0.048 ms (195.6 KB) | 0.0168 ms (**0 B**) | **184,073.5×** | Analytical grid + guillotine plan vs. classic `O(N²)` scans over 1,000 expanded items |

### Single-Container Constrained Rotations (`FastEbAfitPacker`, 0-alloc)

| Scenario | `Pack` (0-alloc) | `PackCountOnly` (0-alloc) | Quality (Packed / Vol / Fill%) |
|---|---:|---:|---|
| Mixed 160 (`UprightOnly`) | 0.1424 ms (**0 B**) | 0.1310 ms (**0 B**) | 100/160 (146,541, 87.23%) |
| Mixed 160 (`Fixed`) | 0.0688 ms (**0 B**) | 0.0657 ms (**0 B**) | 107/160 (141,036, 83.95%) |
| Mixed 160 (Mixed Masks) | 0.1288 ms (**0 B**) | 0.1262 ms (**0 B**) | 97/160 (149,157, 88.78%) |
| Bulk 1000 (`UprightOnly`) | 0.0015 ms (**0 B**) | 0.0007 ms (**0 B**) | 90/1000 (164,160, 97.71%) |
| Bulk 1000 (`Fixed`) | 0.0010 ms (**0 B**) | 0.0005 ms (**0 B**) | 75/1000 (136,800, 81.43%) |

### `MultiContainerPacker` (8 templates, weight-capped)

| Scenario | Median ms | Alloc | Containers |
|---|---:|---:|---:|
| Mixed 170 (4 item types) | 0.215 ms | 26.1 KB | 5 |
| Bulk 1000 | 0.025 ms | 150.6 KB\* | 14 |
| Scaling 300 (bulk off) | 0.092 ms | 51.7 KB | 43 |
| Mixed 170 (`UprightOnly`) | 0.130 ms | 26.0 KB | 4 |
| Mixed 170 (`Fixed`) | 0.106 ms | 26.1 KB | 5 |
| Bulk 1000 (`UprightOnly`) | 0.020 ms | 150.6 KB\* | 14 |

_\*Since `v1.2.0`, every emitted bulk container owns an independent `PackedItemPlacement[]` copy (no shared mutable array references across sibling containers), trading ~115 KB of output-array allocation on 14-box bulk orders for strict non-aliasing safety._
<!-- BENCHMARK_TABLE_END -->

### .NET 8 vs. .NET 10 vs. .NET 11 Runtime Comparison (Single-Container, `0 B` Alloc)

_Median of 3 interleaved `--quick` Release x64 runs (`net8.0` / `net10.0` / `net11.0`, SDKs `8.0.100`, `10.0.405`, `11.0.101`) on Intel Core i5-1155G7 @ 2.50 GHz (Windows 11). Identical packed counts, volumes, and **`0 B` managed heap allocation** across all three runtimes:_

| Scenario (`FastEbAfitPacker.Pack`) | `.NET 8.0` | `.NET 10.0` | `.NET 11.0` | `.NET 11` vs `.NET 10` | `.NET 11` vs `.NET 8` |
|---|---:|---:|---:|---:|---:|
| Small order (`5 SKUs`, 8 items) | 0.0165 ms | 0.0067 ms | **0.0041 ms** | **1.63×** | **4.02×** |
| Unique 20 (`20 SKUs × 1`) | **0.0231 ms** | 0.0236 ms | 0.0272 ms | 0.87× | 0.85× |
| Unique 50 (`50 SKUs × 1`) | 17.8373 ms | 13.5766 ms | **11.5744 ms** | **1.17×** | **1.54×** |
| Medium order (`8 SKUs`, 25 items) | 0.0219 ms | 0.0173 ms | **0.0166 ms** | **1.04×** | **1.32×** |
| Uniform 15 (`24×18×12`) | 0.0089 ms | **0.0079 ms** | 0.0093 ms | 0.85× | 0.96× |
| Mixed 160 (`8 SKUs`, 160 items) | 0.0454 ms | 0.0377 ms | **0.0364 ms** | **1.04×** | **1.25×** |
| Pallet Mixed 400 (`10 SKUs × 40`) | 0.3384 ms | 0.2661 ms | **0.2054 ms** | **1.30×** | **1.65×** |
| Bulk 1000 (`15×10×8`) | **0.0051 ms** | 0.0064 ms | 0.0064 ms | 1.00× | 0.80× |

_Note:_ On `MultiContainerPacker` (same 3-run mobile CPU `--quick` sweep), allocations are identical across runtimes (`26.1 KB`–`150.8 KB`) and `.NET 10` led on median latency with noticeable run-to-run jitter (0.198–0.94 ms range on `Mixed 170`). On single-container workloads, **`.NET 11` delivers the fastest median timings on 5 of 8 scenarios**, including **1.30×–1.63× faster than `.NET 10`** and **1.54×–4.02× faster than `.NET 8`** on `Small`, `Unique 50`, and `Pallet Mixed 400`.

---

## Verify on Your Own Orders

Evaluating a migration from `CromulentBisgetti.EB_AFIT`? Run the bundled differential-test CLI (`tools/FastEbAfit.DiffHarness`, not packed into NuGet) on your own JSON or CSV order datasets — or run its built-in deterministic fuzzer:

```bash
# Reproduce the 14x5x1 skyline overlap in CromulentBisgetti.EB_AFIT (FastEbAfit: 0 overlaps)
dotnet run --project tools/FastEbAfit.DiffHarness -c Release -- \
  --input tools/FastEbAfit.DiffHarness/samples/skyline-overlap-repro.json

# Replay the deterministic synthetic FEFCO/EU standard-carton corpus (12 round EU sizes)
dotnet run --project tools/FastEbAfit.DiffHarness -c Release -- \
  --input tools/FastEbAfit.DiffHarness/samples/anonymized-ecommerce-orders.json

# Compare timing, heap allocations, exact 28-digit geometry & layout diffs on your CSV/JSON
dotnet run --project tools/FastEbAfit.DiffHarness -c Release -- \
  --input orders.csv --bench --dump-layout-diffs --out artifacts/report.json

# Run deterministic fuzzing head-to-head
dotnet run --project tools/FastEbAfit.DiffHarness -c Release -- --fuzz 100 --seed 20261219
```

See [`tools/FastEbAfit.DiffHarness/README.md`](https://github.com/kritollm/FastEbAfit/blob/main/tools/FastEbAfit.DiffHarness/README.md) for JSON/CSV schemas, CLI options, exit codes, and bundled samples.

---

## Disclaimers

- **EB-AFIT Algorithm:** `FastEbAfit` is an independent clean-room .NET implementation of the academic EB-AFIT algorithm and is not affiliated with, sponsored by, or endorsed by the Air Force Institute of Technology (AFIT) or the U.S. Air Force.
- **CromulentBisgetti Adapter:** `FastEbAfit.CromulentBisgetti` is an **unofficial** compatibility adapter and is not affiliated with, sponsored by, or endorsed by CromulentBisgetti or David Chapman.

---

## Credits & Acknowledgments

- **Author, Maintainer & Project Lead:** Kristian Tolleshaug Mørch ([@kritollm](https://github.com/kritollm))
- **Co-author:** **Gemini 4 Neon** (Antigravity / Google DeepMind)
- **Original Algorithm:** Erhan Baltacıoğlu (2001), Air Force Institute of Technology — *The Distributing Container Packing Problem: A 3D Heuristic (EB-AFIT)*
- **Reference Implementation:** David Chapman — [`3DContainerPacking`](https://github.com/davidmchapman/3DContainerPacking) / `CromulentBisgetti.ContainerPacking` (MIT License)

### AI Models & Thinking Levels Used
- **v1.0.0:**
  - Architecture, planning, design & code review — **Gemini 4 Neon (High)**
  - Parallel implementation, benchmarking & verification (`/swarm`) — **Gemini 4 Hydrogen (High)**
- **v1.1.0:**
  - Architect, Swarm Conductor & parallel `/swarm` implementation, testing & verification — **Gemini 4 Neon (XHigh)** (Antigravity / Google DeepMind), directed by Kristian Tolleshaug Mørch ([@kritollm](https://github.com/kritollm))
- **v1.2.0:**
  - Performance architecture & `/swarm /boost` optimization (`Int32` SoA/SIMD engine, `OrientationMath` LUT, grouped `MultiContainerPacker`) — **Gemini 4 Neon (XHigh)** & **Gemini 4 Helium**, directed by Kristian Tolleshaug Mørch ([@kritollm](https://github.com/kritollm))
  - Independent read-only correctness, numerical & benchmark audits (`xhigh`) — **GPT-6.3-Astra** & **Claude Fable 5.2**
- **v1.3.0:**
  - Architecture, Swarm Conductor & release fixes (`ExactPackVolume`, `.NET 8.0` Tier-0 span lookup) — **Gemini 4 Neon (XHigh)** (Antigravity / Google DeepMind), directed by Kristian Tolleshaug Mørch ([@kritollm](https://github.com/kritollm))
  - Parallel `/swarm` implementation (`MultiContainerOrderingStrategy`, opt-in container orientation), adversarial stress testing & docs — **Gemini 4 Helium (Medium)**
  - Deep verification, ABI/performance & regression audits — **Gemini 4 Helium (XHigh)**
  - Independent 4-model adversarial red-team & final `VERDICT: SHIP` release gate (`xhigh`) — **GPT-6.3-Astra** (Codex CLI), **Claude Fable 5.2**, **Claude Opus 5.5**, and **Claude Sonnet 5.5** (Claude CLI)
  - Synthetic FEFCO/EU benchmark corpus, SVG speedup chart & interactive 3D WebGL demo — **Gemini 4 Neon (Medium)** & **Gemini 4 Helium (Medium / High)**
- **v1.3.1:**
  - NuGet packaging (`<PackageIcon>`, absolute README images & 3D demo preview), changelog cleanup & CI release-docs guardrail (`AGENTS.md`, `release-docs-checklist`) — **Gemini 4 Neon (High)** (Antigravity / Google DeepMind), directed by Kristian Tolleshaug Mørch ([@kritollm](https://github.com/kritollm))
- **v1.3.2:**
  - `.NET 11` (`net11.0`) multi-targeting, CI verification & NuGet release — **Gemini 4 Neon (High)** (Antigravity / Google DeepMind), directed by Kristian Tolleshaug Mørch ([@kritollm](https://github.com/kritollm))

---

## License

[MIT](https://github.com/kritollm/FastEbAfit/blob/main/LICENSE) © 2026 Kristian Tolleshaug Mørch
