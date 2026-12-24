# Show HN Draft — FastEbAfit

## Title

`Show HN: FastEbAfit – Zero-alloc 3D bin packing in .NET (17x–184,000x faster than EB-AFIT)`

---

## Opening Comment

Classic 3D EB-AFIT (`CromulentBisgetti.ContainerPacking`) has been the go-to open-source .NET bin packer for years, but it does 128-bit `decimal` math inside `O(N²)` linked-list scans and allocates heavily on every call. In a warehouse or checkout flow sweeping dozens of candidate cartons per order, a single large pallet load can stall a request thread for several seconds.

I built **FastEbAfit**, a clean-room, MIT-licensed 3D bin packing engine for .NET 8/9/10/11 (NativeAOT and trim compatible) that replaces those inner loops with a scaled `Int32` Structure-of-Arrays + SIMD solver, `ulong` bitmask type grouping, and `stackalloc`/`ArrayPool<T>` scratch buffers — hitting **0 B managed heap allocation** on warmed `Span<T>` hot paths. The repo includes:
- **`FastEbAfit`** — zero-dependency single-container (`FastEbAfitPacker`) and multi-container (`MultiContainerPacker`) packing engine with weight caps, opt-in weight-aware ordering (`MultiContainerOrderingStrategy`), per-item rotation constraints (`UprightOnly`, `Fixed`, custom `[Flags]` masks), and opt-in rotatable shipping cartons (`AllowedOrientations` on containers).
- **`FastEbAfit.CromulentBisgetti`** — an unofficial drop-in `IPackingAlgorithm` adapter for existing `CromulentBisgetti.ContainerPacking` users.
- **`tools/FastEbAfit.DiffHarness`** — a differential-test CLI harness so you can compare timing, heap allocations, exact 28-digit geometry, and overlaps against classic `EB_AFIT` on your own CSV/JSON orders.
- **`demo/`** — a zero-build interactive 3D WebGL visualizer (Three.js, works 100% offline with pre-computed presets, plus an optional configurable API endpoint URL).

Honest numbers (Release x64, .NET 10, identical packed count & volume vs. `CromulentBisgetti.EB_AFIT`): **17.0×–47.5×** on small/uniform/all-unique orders, **5,945.7×–37,963.2×** on large multi-SKU shipments using the general 3D solver (e.g., 5.7 s → 0.15 ms on Pallet Mixed 400), and **184,073.5×** on homogeneous bulk loads via the analytical grid fast path. It's still a heuristic (EB-AFIT isn't globally optimal), and orders with > 6 decimal places fall back to `decimal` arithmetic (no longer 0 B). Feedback on edge cases, API ergonomics, and the 3D demo is very welcome.

Repo: https://github.com/kritollm/FastEbAfit
Live 3D Demo: https://kritollm.github.io/FastEbAfit/

---

## Prepared Q&A for Common HN Questions

### 1. Why EB-AFIT instead of CP-SAT, MILP, or Extreme Points?
EB-AFIT is fast, predictable, deterministic, and produces clean layered layouts that warehouse pickers can actually build. Exact solvers (CP-SAT/MILP) find tighter theoretical packings on small instances, but typically take hundreds of milliseconds to seconds with variable tail latency — awkward when you're quoting shipping rates at checkout across 10–20 box templates per request. Extreme Points is a great alternative too; EB-AFIT just happens to have a well-known .NET ecosystem baseline (`CromulentBisgetti`) where a direct drop-in replacement and differential benchmark are immediately useful.

### 2. How does 184,000× actually happen?
Full transparency: **184,073.5×** is on `Bulk 1000` (1,000 identical small items), where `FastEbAfit` uses an analytical 6-orientation grid + 2-block guillotine split in **16.8 µs**, while classic `EB_AFIT` runs `O(N²)` scans over all 1,000 expanded items for **3.1 s**. On general multi-SKU orders where no grid shortcut applies, the real apples-to-apples solver speedup is **5,945.7×** (`Mixed 160`) to **37,963.2×** (`Pallet Mixed 400`, 5.7 s → 0.15 ms). On small all-unique orders with zero duplicate collapsing (`Unique 20` / `Unique 50`), it's **19.4×–28.0×** purely from `Int32` SoA + SIMD + 0 B allocation.

### 3. How does 0 B managed heap allocation work?
The `Span<T>` APIs (`FastEbAfitPacker.Pack` and `PackCountOnly`) keep all solver working state — `ScrapPad` linked-list nodes, layer candidates, and type counts — in caller-sized `stackalloc` buffers for small inputs and `ArrayPool<T>.Shared` rentals (returned in `finally`) for larger ones. No per-call lists, dictionaries, or LINQ closures. Input structs are passed via `in` / `ReadOnlySpan<T>`, and placements are written directly into the caller's `Span<PackedItemPlacement>`.

### 4. How accurate is `Int32` scaling compared to `decimal`?
Every input dimension is scaled by a common power of 10 so exact decimal coordinates become integers:
- When all scaled dimensions fit in `≤ 2,000,000` (up to 6 decimal places), the specialized `Int32` SoA + AVX2/`Vector256` engine runs with exact integer arithmetic (zero floating-point rounding drift).
- Larger scaled values up to 6 decimal places use an exact `long`/`Int128` path.
- Inputs with > 6 decimal places fall back to a strict zero-overlap `decimal` engine.
The differential harness checks exact 28-digit geometry and zero overlap on every test case — and actually caught a skyline overlap bug in classic `EB_AFIT` (`samples/skyline-overlap-repro.json`).

### 5. How do rotation constraints ("This Side Up") work?
Every `PackingItemSpec` and `WeightedItemSpec` accepts a `[Flags]` `ItemOrientations` bitmask (`All`, `UprightOnly`, `Fixed`, `None`, or any combination of the 6 orthogonal orientations). Under the engine's axis convention (`X = Length / Dim1`, `Z = Width / Dim2`, `Y = Height / Dim3`), `UprightOnly` locks `Dim3` vertically along `Y` while still allowing 0°/90° horizontal yaw. Closed shipping cartons can also opt into `AllowedOrientations` (default `ItemOrientations.Fixed`) on `PackingContainerSpec` and `ContainerTemplate` so tall `UprightOnly` items can fit upright without marking them oversized. Both `FastEbAfitPacker` and `MultiContainerPacker` enforce these masks natively with `0 B` heap allocation on the scaled-integer `Span<T>` hot paths.

### 6. Why MIT license?
I wanted zero friction for commercial WMS/e-commerce teams to adopt it, benchmark it, or embed the core library in closed-source services. The reference `CromulentBisgetti.ContainerPacking` library is also MIT-licensed, so MIT keeps the ecosystem clean and straightforward.
