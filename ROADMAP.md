# Roadmap & Design Notes

Ideas and future enhancements under evaluation for **FastEbAfit** (post-`v1.2.0`). Nothing here is committed to a fixed release date; priorities are driven by real-world usage and community feedback.

---

## Features & Roadmap

### 1. Weight-Aware & Dominant-Resource Item Ordering (`MultiContainerOptions`) — *Implemented*
- **Status:** Implemented in `v1.3.0` (`MultiContainerOptions.OrderingStrategy` / `MultiContainerOrderingStrategy`), with tests in `tests/FastEbAfit.Tests/MultiContainerOrderingTests.cs`.
- **Problem:** `MultiContainerPacker` currently sorts candidate items strictly by `Volume DESC`, preserving input order on equal-volume ties. On weight-constrained orders with mixed densities (e.g., identical box sizes with both heavy 12 kg and light 1 kg SKUs under a 25 kg cap), packing light items first consumes the light "weight filler" items in early boxes, leaving heavy items stranded at the end with wasted weight capacity per box (e.g., `2×12 kg = 24 kg` instead of `2×12 kg + 1×1 kg = 25 kg`, adding an extra shipping carton).
- **Empirical finding:** On our `SameDims_DiffWeights` fixture (`250 kg` total, `25 kg` cap ⇒ theoretical lower bound of 10 boxes), placing heavier items first lets the existing weight-trim logic (`TrimEntry`) pair heavy + light items automatically to hit **10 boxes at 100% weight utilization** (vs. 11 boxes in input order and 12 boxes light-first). Across 500 randomized weight-constrained multi-container orders with shared dimensions, simply breaking equal-volume ties by `Weight DESC` won **3:1** on container count (`15` wins vs. `5` losses).
- **Trade-off:** For `MaxContainers = 1` (packing maximum item count into a single box), packing lighter items first can fit more units, so the default ordering must remain backward-compatible.
- **Proposed design (opt-in `MultiContainerOrderingStrategy` on `MultiContainerOptions`):**
  - `VolumeThenInputOrder` (default — 100% backward-compatible with `v1.0.0`–`v1.2.0`).
  - `VolumeThenWeightDescending` — deterministic `Weight DESC` tie-breaker for equal-volume items so lighter SKUs stay available as weight fillers.
  - `DominantResourceDescending` — classic 2D vector bin-packing score (`max(vol / refVol, weight / weightCap)`) so dense heavy items are prioritized even across different item volumes.
  - `AutoBest` — for weight-constrained orders, evaluate both volume-first and dominant-resource/weight-first passes (sub-millisecond in `v1.2.0`) and return the solution with fewer containers / lower total shipping volume.

### 2. Opt-In Container Orientation (`PackingContainerSpec` / `ContainerTemplate`) — *Implemented*
- **Status:** Implemented in `v1.3.0` (`AllowedOrientations` defaulting to `ItemOrientations.Fixed`, `FastPackSummary.ContainerOrientation`, `PackingContainerSpec.GetEffectiveDimensions`, `PackResult.EffectiveContainer*`, and `PackedContainer.ContainerOrientation` / effective dims), with tests in `tests/FastEbAfit.Tests/ContainerOrientationTests.cs`.
- **Problem:** In `v1.1.0`, `AllowedOrientations` applies per item relative to a fixed container frame (`Length = X`, `Width = Z`, `Height = Y / up`). That models pallets, open totes, and top-loaded packaging lines accurately, but standard closed shipping cartons are often stored in catalogs as `L >= W >= H` and can be turned upright in transit (with the "This Side Up" label applied along the new vertical face) to fit tall `UprightOnly` items without marking them `IsOversized`.
- **Proposed design:**
  - Add an opt-in container orientation mask (e.g., `AllowedOrientations` on `PackingContainerSpec` and `ContainerTemplate`, defaulting to `ItemOrientations.Fixed` for 100% `v1.0.0` / `v1.1.0` backward compatibility).
  - Keep pallets / open totes as `Fixed`, while allowing standard closed cartons to opt into `All` (or a custom subset) so all `UprightOnly` items inside still align along the same world-vertical axis.
  - **Zero-cost default path:** When all items use `ItemOrientations.All` (or the container is `Fixed`), execute the unchanged fast path with 0% overhead.
  - When at least one item is constrained and the container permits multiple orientations, evaluate only the distinct valid container-up orientations (at most 3 for `UprightOnly` items, at most 6 for `Fixed`), pick the best utilization, and expose the chosen effective container dimensions/orientation on the result.
- **Explicit non-goal:** Do *not* add a container-level policy that overrides individual item rotation physics — whether an item may lie on its side belongs on the item (`PackingItemSpec` / `WeightedItemSpec`), not the carton.

### 3. Runnable Differential-Test CLI Harness (Bring Your Own Order Data) — *Implemented*
- **Status:** Implemented in [`tools/FastEbAfit.DiffHarness`](tools/FastEbAfit.DiffHarness/README.md) (`IsPackable=false`, zero impact on published NuGet packages) with dedicated tests in `tests/FastEbAfit.DiffHarness.Tests`.
- **Capabilities:**
  - Accepts user-supplied JSON and RFC 4180 CSV order datasets (preserving exact input row order and strict decimal round-trip parsing), plus deterministic multi-profile `--fuzz` mode with replayable failure exports.
  - Runs an independent, xUnit-free exact 28-digit `BigInteger` 3D geometry & bipartite max-flow orientation validator on both `CromulentBisgetti.EB_AFIT` and `FastEbAfit`, alongside `Pack`/`PackCountOnly` and `FastEbAfitAdapter.Run` parity checks.
  - Reports exact `10⁸⁴` volume comparison, equal-volume layout-diff classification (`ExactLayoutMatch`, `SameItemsDifferentCoords`, `SameVolumeDifferentSelection`), separate exit codes (`0` success, `1` correctness failure, `2` CLI/input error, `3` heuristic volume loss unless `--allow-volume-loss`, `4` internal error), steady-state `--bench` timing/allocations, Markdown stdout, and camelCase JSON reports (`--out`).
  - Ships ready-to-run samples in `tools/FastEbAfit.DiffHarness/samples/`, including the `14×5×1` equal-neighbor skyline overlap repro and a 720-case deterministic synthetic FEFCO/EU standard-carton corpus (`anonymized-ecommerce-orders.json`, fixed seed `20261223`, 12 standard EU carton sizes in cm across 5 profiles; `SyntheticOrder_0503` and `SyntheticOrder_0674` reproduce `CromulentBisgetti.EB_AFIT` overlap + out-of-bounds violations while `FastEbAfit` packs both validly).

### 4. Other Packing Constraints Under Consideration
- **Stacking / fragile rules:** Per-item `DoNotStackOnTop` (top-layer-only items) or maximum load-bearing weight above an item.
- **Base support / gravity validation:** Optional minimum bottom-face support threshold so heavy items are not cantilevered over air.
- **Single-container weight limit:** Optional weight cap directly in `FastEbAfitPacker` (currently handled in `MultiContainerPacker`).

---

## Feedback & Feature Requests

If any of these would help your project — or if you have another 3D bin-packing scenario in mind — feel free to open an issue on [GitHub](https://github.com/kritollm/FastEbAfit/issues).
