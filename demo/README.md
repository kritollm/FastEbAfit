# FastEbAfit 3D Packing Visualizer

Zero-build interactive WebGL demo for FastEbAfit cartonization.

## Run Locally (Zero Build Step)

```bash
python -m http.server 8080 --directory demo
```

Open `http://localhost:8080` in any modern browser.

## Features

- **4 Verified Offline Presets** — Works out of the box with zero backend:
  1. **Small E-Commerce** — 11 mixed SKUs in one `EU-S (30x20x15)` carton.
  2. **Fragile Top-Only Glassware** — Heavy base layer with `doNotStackOnTop: true` crystal glassware placed strictly on top.
  3. **Multi-Box Order** — 3 cartons rendered side-by-side with floating labels.
  4. **Heavy vs DIM Weight** — Compact steel hardware vs oversized `EU-XL` baseline (51.9% savings).
- **Live API Mode** — Click **Optimize via Live API** to POST the active JSON payload to `http://localhost:5080/v1/cartonize` (editable endpoint URL & JSON drawer). Falls back gracefully if unreachable.
- **Interactive Controls**
  - OrbitControls: drag to rotate, scroll to zoom, right-drag to pan, `R` to reset.
  - Step-by-step packing slider & Play/Pause (`Space`).
  - Exploded view toggle (`E`) to inspect interior placements.
  - Hover raycast tooltip with SKU, packed dimensions, origin `(coordX, coordY, coordZ)`, weight, allowed orientations, and `DO NOT STACK ON TOP` badge.

## Axis Convention

Matches FastEbAfit strictly:

- `X` = Length (`coordX`, `packDimX`)
- `Y` = Height / Up (`coordY`, `packDimY`)
- `Z` = Width (`coordZ`, `packDimZ`)

## Note on Three.js CDN

Loads `three@0.170.0` via ES module `<script type="importmap">` from `cdn.jsdelivr.net`. If offline or the CDN is blocked, the app displays a clear fallback error banner while keeping KPIs and the JSON editor usable.
