# FastEbAfit.DiffHarness

Runnable differential-test and benchmark CLI for verifying **FastEbAfit** side-by-side against **`CromulentBisgetti.ContainerPacking.EB_AFIT`** (`1.0.0`) on your own real order data or deterministic randomized fuzz suites.

This tool is **not packed into NuGet** (`IsPackable=false`) and does not add any dependencies or API changes to `FastEbAfit`.

## Quickstart

Run from the repository root with `-c Release`:

```bash
# 1. Verify the bundled 14x5x1 equal-neighbor skyline overlap repro
dotnet run --project tools/FastEbAfit.DiffHarness -c Release -- \
  --input tools/FastEbAfit.DiffHarness/samples/skyline-overlap-repro.json

# 2. Run mixed sample orders with steady-state benchmarks (Tier-1 JIT warmup)
dotnet run --project tools/FastEbAfit.DiffHarness -c Release -- \
  --input tools/FastEbAfit.DiffHarness/samples/mixed-orders.json --bench

# 3. Run multi-case CSV orders
dotnet run --project tools/FastEbAfit.DiffHarness -c Release -- \
  --input tools/FastEbAfit.DiffHarness/samples/warehouse-orders.csv

# 4. Run against the bundled 720-case deterministic synthetic FEFCO/EU carton corpus
dotnet run --project tools/FastEbAfit.DiffHarness -c Release -- \
  --input tools/FastEbAfit.DiffHarness/samples/anonymized-ecommerce-orders.json

# 5. Run 100 deterministic randomized trials and export JSON + layout diffs (write to git-ignored artifacts/)
dotnet run --project tools/FastEbAfit.DiffHarness -c Release -- \
  --fuzz 100 --seed 20261219 --dump-layout-diffs --allow-volume-loss --out artifacts/report.json
```

> **Note:** Generated JSON reports can contain full input paths and failing order payloads. Write them to a git-ignored path such as `artifacts/report.json` if running against proprietary orders.

## CLI Options

| Option | Description |
|---|---|
| `-i, --input <path>` | Input dataset (`.json` or `.csv`). |
| `--format <json\|csv>` | Override format inferred from file extension (`--input` only). |
| `--fuzz <N>` | Run `N` deterministic randomized trials (`1..100000`). |
| `--seed <S>` | 32-bit integer seed for `--fuzz` (default: `20261219`). |
| `--fuzz-profile <profile>` | `mixed` (default), `small-int`, `reals`, `many-unique`, `int64-scale`, `decimal-fallback`, `homogeneous`, `constrained`. |
| `--bench` | Warmed microbenchmark reporting median timing & allocation bytes (pilot warmup + post-promotion pass, input cloning excluded from `EB_AFIT` timing, batched sub-ms ops; use `benchmarks/FastEbAfit.Benchmarks` for full BenchmarkDotNet runs). Headline speedups aggregate strictly over valid, unconstrained comparable cases. |
| `--bench-iters <N>` | Override adaptive benchmark iterations per engine (`1..10000`, `--bench` only). |
| `--skip-ref-over <N>` | Skip reference `EB_AFIT` when expanded item units `> N` (default: `500`; `0` skips reference on all cases). |
| `--no-ref-limit` | Disable the default reference unit limit. |
| `--max-units <N>` | Reject cases (input or fuzz) with expanded units `> N` (default: `100000`, max: `1000000`). |
| `--allow-volume-loss` | Return exit code `0` instead of `3` when `FastEbAfit` is valid but packs less volume than a valid unconstrained `EB_AFIT`. |
| `-o, --out <path>` | Write machine-readable camelCase JSON report to `<path>` (exact volumes serialized as strings). Includes up to `50` pure input-compatible `replayableFailures` entries that can be passed directly back to `--input`. |
| `--dump-layout-diffs` | Capture concrete placement diffs for equal-volume cases (`--out` includes full coordinates; stdout shows a concise summary). |
| `--max-layout-diffs <N>` | Max layout diff samples to store (default: `25`, `--dump-layout-diffs` only). |
| `-v, --verbose` | Print per-case rows in `--fuzz` mode. |
| `--version` / `-h, --help` | Print version or help text and exit `0`. |

> **Note on `int64-scale` fuzz profile:** Upstream `CromulentBisgetti.EB_AFIT` (`1.0.0`) contains hard-coded magnitude sentinels, so scaling identical integer orders by `10⁶` can lower the reference's packed volume while `FastEbAfit` remains scale-invariant.

## Exit Codes

| Code | Meaning |
|---:|---|
| `0` | Success: zero `FastEbAfit` correctness failures (and zero unallowed volume losses). Informational layout diffs and reference-only overlaps/exceptions exit `0`. |
| `1` | Correctness failure in `FastEbAfit` (overlap, OOB, orientation, permutation, accounting, exception, `Pack`/`PackCountOnly` mismatch, or `FastEbAfitAdapter.Run` parity mismatch). |
| `2` | Invalid CLI flags, missing/malformed input, lossy decimal literal, `--max-units` exceeded, or output write error (when no failure exit code already occurred). |
| `3` | Heuristic volume loss vs. a geometrically valid unconstrained `CromulentBisgetti.EB_AFIT` baseline (suppressed by `--allow-volume-loss`). |
| `4` | Unexpected internal harness error. |

## What Is Validated

An independent, xUnit-free validator runs identically on both engines:

- **Zero-epsilon exact 28-digit `BigInteger` geometry:** container bounds `[0, Length] × [0, Height] × [0, Width]` (`X=Length, Y=Height, Z=Width`), positive extents, exact dimension permutations, `Σ volume ≤ container volume`, and half-open pairwise 3D AABB non-overlap (touching faces are valid).
- **Exact unit & orientation accounting:** uses the 5-argument `FastEbAfitPacker.Pack(..., packedPerSpec, out written)` overload so bipartite max-flow verifies reported packed quantities per orientation mask (catching misattributed orientations and `ItemOrientations.None`). Also checks full `FastPackSummary` parity with `PackCountOnly`, `FastEbAfitAdapter.Run` parity on unconstrained cases, and `Packed + Unpacked == Requested` on the reference.
- **Exact `10⁸⁴` volume comparison:** computes `ToExact28(d1) * ToExact28(d2) * ToExact28(d3)` in `BigInteger` (never via `decimal` multiplication) and serializes exact volumes as invariant strings.
- **Equal-volume layout diff classification (informational, exit `0`):**
  1. `ExactLayoutMatch`: identical multiset of `(Id, Dim1, Dim2, Dim3, CoordX, CoordY, CoordZ, PackDimX, PackDimY, PackDimZ)`.
  2. `SameItemsDifferentCoords`: identical selected item multiset `(Id, Dim1, Dim2, Dim3)`, different coordinates or orientations.
  3. `SameVolumeDifferentSelection`: equal exact packed volume, different count or selected items.

## Input Schemas

Duplicate item rows are **preserved in exact input order** (never auto-merged). CSV `CaseId` values preserve exact whitespace (e.g. `"A"` and `"A "` are distinct orders). Decimals must use `.` without thousands separators, have at most 200 mantissa digits, and round-trip exactly as `System.Decimal` (lossy values such as `1e-29` are rejected).

### JSON

Accepts `{ "cases": [ ... ] }`, a root array `[ ... ]`, or a single case object:

```json
{
  "cases": [
    {
      "name": "EqualNeighborSkyline_14x5x1",
      "container": { "id": 1, "length": 14, "width": 5, "height": 1 },
      "items": [
        { "id": 1, "dim1": 6, "dim2": 5, "dim3": 1, "quantity": 1 },
        { "id": 2, "dim1": 5, "dim2": 3, "dim3": 1, "quantity": 1, "allowedOrientations": "All" }
      ]
    }
  ]
}
```

- `container.id` (default: 1-based index) and `allowedOrientations` (default: `"All"`) are optional.
- `allowedOrientations` accepts named presets (`All`, `UprightOnly`, `Fixed`, `None`) or `|` / `,`-separated orthogonal flag names (`Dim1X_Dim2Z_Dim3Y`, etc.). Numeric enum strings are rejected.

### CSV

Header-based RFC 4180 CSV (comma-delimited, invariant `.` decimals, UTF-8/BOM and UTF-16 BOM supported):

```csv
CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity,AllowedOrientations
Skyline_14x5x1,14,5,1,1,6,5,1,1,All
Skyline_14x5x1,14,5,1,2,5,3,1,1,All
```

- **Required columns:** `CaseId,ContainerL,ContainerW,ContainerH,ItemId,Dim1,Dim2,Dim3,Quantity`.
- **Optional columns:** `ContainerId`, `AllowedOrientations` (blank defaults to `All`).
- Grouped by `CaseId` preserving order; inconsistent container dimensions or `ContainerId` within the same `CaseId` are rejected.

## Bundled Samples (`samples/`)

- `skyline-overlap-repro.json`: the `14×5×1` equal-neighbor skyline case where `CromulentBisgetti.EB_AFIT` overlaps items 3 & 4 (`X=[11,14), Y=[0,1), Z=[3,5)`) while `FastEbAfit` passes with zero overlap (exit `0`).
- `mixed-orders.json`: small mixed order, cubic symmetric container, fractional dimensions, uniform bulk order, and a constrained `UprightOnly`/`Fixed`/custom-mask case.
- `warehouse-orders.csv`: multi-case CSV combining the `14×5×1` repro, mixed order, uniform bulk, and an `UprightOnly`/`Fixed` order.
- `anonymized-ecommerce-orders.json`: **720** unique deterministic synthetic packing cases (fixed seed `20261223`, generated across 12 standard round FEFCO/EU carton sizes in cm: `20×15×10`, `25×20×15`, `30×20×15`, `30×25×20`, `35×25×20`, `40×30×20`, `40×30×30`, `45×35×25`, `50×35×25`, `50×40×30`, `60×40×30`, `60×40×40`). Profiles: 140 single-item fits, 240 multi-SKU orders, 140 tight partial fits, 110 fractional decimal orders (1–2 decimal places), and 90 bulk quantity orders (10–40 identical units). Zero `FastEbAfit` failures/volume losses across all 720 cases; `SyntheticOrder_0503` and `SyntheticOrder_0674` reproduce `CromulentBisgetti.EB_AFIT` overlap + out-of-bounds violations while `FastEbAfit` packs both validly.
