# FastEbAfit

[![CI and NuGet Publish](https://github.com/kritollm/FastEbAfit/actions/workflows/ci-and-publish.yml/badge.svg)](https://github.com/kritollm/FastEbAfit/actions/workflows/ci-and-publish.yml)
[![NuGet](https://img.shields.io/nuget/v/FastEbAfit.svg)](https://www.nuget.org/packages/FastEbAfit)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

High-performance, zero-allocation **3D EB-AFIT** container and multi-container bin packing library for **.NET 8, .NET 9, and .NET 10** (NativeAOT & trim compatible).

Up to **100×–100,000× faster** than classic `decimal`-based `CromulentBisgetti.ContainerPacking.EB_AFIT`, with **0 bytes** of managed heap allocation on hot paths and equal-or-better packed volume.

---

## Packages

| Package | Dependencies | Description |
|---|---|---|
| **`FastEbAfit`** | *None* | Zero-dependency 3D single-container (`FastEbAfitPacker`) and multi-container (`MultiContainerPacker`) engine. |
| **`FastEbAfit.CromulentBisgetti`** | `FastEbAfit`, `CromulentBisgetti.ContainerPacking` | Unofficial drop-in `IPackingAlgorithm` adapter for existing `CromulentBisgetti.ContainerPacking` users. |

---

## Key Features

- **0-byte managed allocation hot path:** `FastEbAfitPacker.Pack(...)` and `PackCountOnly(...)` use `stackalloc` + `ArrayPool<T>` integer-indexed `ScrapPad` structures.
- **Scaled integer & `Int128` arithmetic:** Replaces 128-bit `decimal` math in inner packing loops with exact scaled `long`/`Int128` geometry (with exact `decimal` fallback when inputs exceed 6 decimal places).
- **`O(N · U)` unique-type grouping:** Collapses duplicate dimensions into unique item types with `ulong` bitmask iteration (`BitOperations.TrailingZeroCount`), plus automatic fallback for `> 64` distinct types.
- **Analytical & branch-and-bound pruning:**
  - Single-item 6-orientation fast check.
  - Homogeneous analytical 6-orientation grid + 2-block guillotine split.
  - Symmetric container orientation deduplication (cube = 1, square prism = 3) and layer-thickness deduplication.
  - Early exit on 100% packed volume and layer-boundary upper-bound pruning.
- **Domain-free `MultiContainerPacker`:**
  - Global and per-template weight limits (`MaxWeightPerContainer`, `ContainerTemplate.MaxWeight`).
  - Two-pass ceiling-first bulk cloning (`PackCountOnly` sweep + single coordinate materialization).
  - Branch-and-bound template pruning, weight-trimmed container downsizing, and identical-tail container reuse.

---

## Quickstart

### 1. Friendly Single-Container API (`FastEbAfit`)

```csharp
using FastEbAfit;

var container = new PackingContainerSpec(Id: 1, Length: 70m, Width: 40m, Height: 60m);
var items = new[]
{
    new PackingItemSpec(Id: 101, Dim1: 27m, Dim2: 20m, Dim3: 12m, Quantity: 10),
    new PackingItemSpec(Id: 102, Dim1: 19m, Dim2: 8m,  Dim3: 12m, Quantity: 25)
};

PackResult result = FastEbAfitPacker.Pack(in container, items);

Console.WriteLine($"Packed: {result.Summary.PackedCount}/{result.Summary.TotalItemCount} " +
                  $"({result.Summary.PercentContainerVolumePacked:F1}% fill)");
```

### 2. Zero-Allocation `Span<T>` API (`0 B` Heap Allocation)

```csharp
using FastEbAfit;

var container = new PackingContainerSpec(1, 70m, 40m, 60m);
ReadOnlySpan<PackingItemSpec> items =
[
    new PackingItemSpec(1, 27m, 20m, 12m, Quantity: 15)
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
    new(3, "Large",  70m, 40m, 60m, MaxWeight: 35m)
};

var items = new WeightedItemSpec[]
{
    new(1, 27m, 20m, 12m, Weight: 4.6m, Quantity: 15),
    new(2, 19m, 8m,  12m, Weight: 0.46m, Quantity: 40)
};

var result = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
{
    MaxWeightPerContainer = 35m,
    MaxContainers = 50
});
```

### 4. Drop-In `CromulentBisgetti.ContainerPacking` Adapter (`FastEbAfit.CromulentBisgetti`)

```csharp
using CromulentBisgetti.ContainerPacking.Algorithms;
using CromulentBisgetti.ContainerPacking.Entities;
using FastEbAfit.CromulentBisgetti;

IPackingAlgorithm algorithm = new FastEbAfitAlgorithm();
AlgorithmPackingResult result = algorithm.Run(container, items); // Does not mutate input Item instances
```

---

## Benchmarks (Release x64)

_Run locally via `dotnet run --project benchmarks/FastEbAfit.Benchmarks -c Release -- --quick` (or without `--quick` for full BenchmarkDotNet):_

<!-- BENCHMARK_TABLE_START -->
### Single-Container (`CromulentBisgetti.EB_AFIT` vs `FastEbAfit`, Release x64, .NET 10)

| Scenario | Reference `EB_AFIT` | `FastEbAfit.Run` (Adapter) | `FastEbAfitPacker.Pack` (0-alloc) | Speedup (`Pack` vs Ref) |
|---|---:|---:|---:|---:|
| Uniform 15 (`27×20×12`) | 0.092 ms (7.4 KB) | 0.004 ms (3.2 KB) | 0.0033 ms (**0 B**) | **27.8×** |
| Mixed 160 (8 item types) | 527.248 ms (281.2 KB) | 1.233 ms (31.5 KB) | 1.2146 ms (**0 B**) | **434.1×** |
| Bulk 1000 (`19×8×12`) | 2992.622 ms (256.2 KB) | 0.083 ms (195.6 KB) | 0.0497 ms (**0 B**) | **60,213.7×** |

### `MultiContainerPacker` (8 templates, 35 kg max weight)

| Scenario | Median ms | Alloc | Containers |
|---|---:|---:|---:|
| Mixed 170 (4 item types, 35 kg) | 0.505 ms | 43.8 KB | 5 |
| Bulk 1000 (35 kg) | 0.033 ms | 34.8 KB | 14 |
| Scaling 300 (bulk off, 35 kg) | 0.278 ms | 197.2 KB | 43 |
<!-- BENCHMARK_TABLE_END -->

---

## Disclaimers

- **EB-AFIT Algorithm:** `FastEbAfit` is an independent clean-room .NET implementation of the academic EB-AFIT algorithm and is not affiliated with, sponsored by, or endorsed by the Air Force Institute of Technology (AFIT) or the U.S. Air Force.
- **CromulentBisgetti Adapter:** `FastEbAfit.CromulentBisgetti` is an **unofficial** compatibility adapter and is not affiliated with, sponsored by, or endorsed by CromulentBisgetti or David Chapman.

---

## Credits & Acknowledgments

- **Author & Maintainer:** Kristian Tolleshaug Mørch ([@kritollm](https://github.com/kritollm))
- **Co-author:** **Gemini 4 Neon (High)** (Antigravity / Google DeepMind)
- **Original Algorithm:** Erhan Baltacıoğlu (2001), Air Force Institute of Technology — *The Distributing Container Packing Problem: A 3D Heuristic (EB-AFIT)*
- **Reference Implementation:** David Chapman — [`3DContainerPacking`](https://github.com/davidmchapman/3DContainerPacking) / `CromulentBisgetti.ContainerPacking` (MIT License)

### AI Models & Thinking Levels Used
- **Architecture, planning, design & code review:** Gemini 4 Neon (High)
- **Parallel implementation, benchmarking & verification (`/swarm`):** Gemini 4 Hydrogen (High)

---

## License

[MIT](LICENSE) © 2026 Kristian Tolleshaug Mørch
