import { PRESETS } from "./presets.js";

// Elements
const els = {
  canvas: document.getElementById("scene-canvas"),
  labelsLayer: document.getElementById("box-labels-layer"),
  errorBanner: document.getElementById("error-banner"),
  errorTitle: document.getElementById("error-banner-title"),
  errorMsg: document.getElementById("error-banner-msg"),
  errorClose: document.getElementById("error-banner-close"),
  tooltip: document.getElementById("tooltip"),
  ttSku: document.getElementById("tt-sku"),
  ttFragile: document.getElementById("tt-fragile"),
  ttContainer: document.getElementById("tt-container"),
  ttDims: document.getElementById("tt-dims"),
  ttPos: document.getElementById("tt-pos"),
  ttWeight: document.getElementById("tt-weight"),
  ttOrient: document.getElementById("tt-orient"),
  toast: document.getElementById("toast"),
  kpiTime: document.getElementById("kpi-time"),
  kpiFill: document.getElementById("kpi-fill"),
  kpiWeight: document.getElementById("kpi-weight"),
  kpiCost: document.getElementById("kpi-cost"),
  kpiSavings: document.getElementById("kpi-savings"),
  modePill: document.getElementById("mode-pill"),
  modePillText: document.getElementById("mode-pill-text"),
  presetList: document.getElementById("preset-list"),
  presetDesc: document.getElementById("preset-desc"),
  apiUrl: document.getElementById("api-url"),
  optimizeBtn: document.getElementById("optimize-btn"),
  playBtn: document.getElementById("play-btn"),
  playIcon: document.getElementById("play-icon"),
  pauseIcon: document.getElementById("pause-icon"),
  stepSlider: document.getElementById("step-slider"),
  stepLabel: document.getElementById("step-label"),
  explodeBtn: document.getElementById("explode-btn"),
  resetCamBtn: document.getElementById("reset-cam-btn"),
  inspectJsonBtn: document.getElementById("inspect-json-btn"),
  jsonDrawer: document.getElementById("json-drawer"),
  drawerSub: document.getElementById("drawer-sub"),
  closeJsonBtn: document.getElementById("close-json-btn"),
  tabOutputBtn: document.getElementById("tab-output-btn"),
  tabInputBtn: document.getElementById("tab-input-btn"),
  jsonOutput: document.getElementById("json-output"),
  jsonEditor: document.getElementById("json-editor"),
  copyJsonBtn: document.getElementById("copy-json-btn"),
  resetJsonBtn: document.getElementById("reset-json-btn"),
  applyOptimizeBtn: document.getElementById("apply-optimize-btn")
};

// Palette for standard SKUs (vibrant engineering colors on dark background)
const SKU_PALETTE = [
  0x38bdf8, // sky
  0x818cf8, // indigo
  0x34d399, // emerald
  0xa78bfa, // violet
  0x2dd4bf, // teal
  0x60a5fa, // blue
  0x22d3ee, // cyan
  0xfbbf24, // amber-soft
  0xc084fc, // purple
  0x4ade80  // green
];

const FRAGILE_COLOR = 0xf43f5e; // rose-500

// App state
const state = {
  activePreset: PRESETS[0],
  currentResponse: PRESETS[0].response,
  mode: "offline", // offline | live | loading | fallback
  exploded: false,
  explodeFactor: 0,
  stepCount: 0,
  totalSteps: 0,
  playing: false,
  playAccum: 0,
  toastTimer: null,
  hoveredMesh: null
};

// Three.js handles (loaded dynamically so offline/CDN failures show a clean banner)
let THREE = null;
let OrbitControls = null;
let renderer = null;
let scene = null;
let camera = null;
let controls = null;
let packGroup = null;
let raycaster = null;
let pointer = null;

// Scene entity tracking
let itemEntries = [];     // { mesh, data, cartonName, basePos, explodeOffset, orderIndex }
let labelEntries = [];    // { el, anchor (THREE.Vector3) }
let defaultCamPos = null;
let defaultTarget = null;

function showError(title, msg) {
  els.errorTitle.textContent = title;
  els.errorMsg.textContent = msg;
  els.errorBanner.classList.remove("hidden");
}

function showToast(msg, kind = "info", duration = 3600) {
  clearTimeout(state.toastTimer);
  els.toast.textContent = msg;
  els.toast.className = "toast";
  if (kind === "warn") els.toast.classList.add("toast--warn");
  if (kind === "ok") els.toast.classList.add("toast--ok");
  state.toastTimer = setTimeout(() => {
    els.toast.classList.add("hidden");
  }, duration);
}

function setMode(mode, label) {
  state.mode = mode;
  els.modePill.className = "status-pill";
  els.modePill.classList.add(`status-pill--${mode}`);
  els.modePillText.textContent = label;
}

function formatTime(us) {
  if (us == null || Number.isNaN(us)) return "—";
  if (us < 1000) return `${us.toFixed(1)} µs`;
  return `${(us / 1000).toFixed(2)} ms`;
}

function currencySymbol(code) {
  switch ((code || "EUR").toUpperCase()) {
    case "EUR": return "€";
    case "USD": return "$";
    case "GBP": return "£";
    default: return `${code} `;
  }
}

function formatMoney(amount, currency) {
  if (amount == null || Number.isNaN(amount)) return "—";
  const sym = currencySymbol(currency);
  return `${sym}${Number(amount).toFixed(2)}`;
}

function hashSkuColor(sku, doNotStackOnTop) {
  if (doNotStackOnTop) return FRAGILE_COLOR;
  let hash = 0;
  for (let i = 0; i < sku.length; i++) {
    hash = (hash * 31 + sku.charCodeAt(i)) >>> 0;
  }
  return SKU_PALETTE[hash % SKU_PALETTE.length];
}

function updateKpis(resp) {
  const cur = resp.currency || "EUR";
  const sr = resp.savingsReport || {};
  const cartons = resp.cartons || [];

  const avgFill = sr.averageFillPercent ?? (
    cartons.length
      ? cartons.reduce((acc, c) => acc + (c.volumeUtilizationPercent || 0), 0) / cartons.length
      : 0
  );
  const actualWt = sr.totalActualWeight ?? cartons.reduce((a, c) => a + (c.actualWeight || 0), 0);
  const dimWt = sr.totalDimWeight ?? cartons.reduce((a, c) => a + (c.dimWeight || 0), 0);
  const totalCost = sr.chosenTotalCost ?? cartons.reduce((a, c) => a + (c.totalCost || 0), 0);

  els.kpiTime.textContent = formatTime(resp.elapsedMicroseconds);
  els.kpiFill.textContent = `${Number(avgFill).toFixed(1)}%`;
  els.kpiWeight.textContent = `${Number(actualWt).toFixed(2)} / ${Number(dimWt).toFixed(2)} kg`;
  els.kpiCost.textContent = formatMoney(totalCost, cur);

  if (sr.savingsAmount != null && sr.savingsPercent != null) {
    const sign = sr.savingsAmount >= 0 ? "-" : "+";
    els.kpiSavings.textContent = `${sign}${formatMoney(Math.abs(sr.savingsAmount), cur)} (${Number(sr.savingsPercent).toFixed(1)}%)`;
  } else {
    els.kpiSavings.textContent = "—";
  }
}

function renderPresetList() {
  els.presetCount.textContent = String(PRESETS.length);
  els.presetList.innerHTML = "";
  PRESETS.forEach((preset) => {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "preset-btn";
    if (preset.id === state.activePreset.id) btn.classList.add("active");
    btn.setAttribute("role", "option");
    btn.setAttribute("aria-selected", String(preset.id === state.activePreset.id));

    const pct = preset.response?.savingsReport?.savingsPercent;
    const pillHtml = pct != null
      ? `<span class="preset-btn__pill">-${Number(pct).toFixed(0)}%</span>`
      : "";

    btn.innerHTML = `
      <div class="preset-btn__title">
        <span>${preset.name}</span>
        ${pillHtml}
      </div>
      <div class="preset-btn__tag">${preset.tagline}</div>
    `;
    btn.addEventListener("click", () => selectPreset(preset));
    els.presetList.appendChild(btn);
  });
  els.presetDesc.textContent = state.activePreset.description;
}

function selectPreset(preset) {
  state.activePreset = preset;
  els.jsonEditor.value = JSON.stringify(preset.request, null, 2);
  els.jsonOutput.value = JSON.stringify(preset.response, null, 2);
  setMode("offline", "Offline Preset");
  stopPlayback();
  renderPresetList();
  loadResponse(preset.response, true);
}

function disposeGroup(group) {
  while (group.children.length > 0) {
    const child = group.children[0];
    group.remove(child);
    if (child.traverse) {
      child.traverse((obj) => {
        if (obj.geometry) obj.geometry.dispose();
        if (obj.material) {
          if (Array.isArray(obj.material)) obj.material.forEach((m) => m.dispose());
          else obj.material.dispose();
        }
      });
    }
  }
}

function createRoundedBoxGeometry(w, h, d) {
  // Subtle visual inset so adjacent boxes show crisp dark seams like real cartons
  const gap = Math.min(0.28, Math.min(w, h, d) * 0.045);
  return new THREE.BoxGeometry(
    Math.max(0.1, w - gap),
    Math.max(0.1, h - gap),
    Math.max(0.1, d - gap)
  );
}

function loadResponse(resp, resetCamera = false) {
  state.currentResponse = resp;
  updateKpis(resp);

  if (!scene || !packGroup) return;

  disposeGroup(packGroup);
  els.labelsLayer.innerHTML = "";
  itemEntries = [];
  labelEntries = [];
  hideTooltip();

  const cartons = resp.cartons || [];
  if (cartons.length === 0) return;

  const cur = resp.currency || "EUR";
  const boxGap = 16;
  const totalWidthX =
    cartons.reduce((sum, c) => sum + c.outerLength, 0) +
    boxGap * Math.max(0, cartons.length - 1);

  let cursorX = -totalWidthX / 2;
  let globalOrder = 0;
  let maxH = 0;
  let maxZ = 0;

  cartons.forEach((carton) => {
    const oL = carton.outerLength;
    const oH = carton.outerHeight;
    const oW = carton.outerWidth;
    const iL = carton.innerLength ?? oL;
    const iH = carton.innerHeight ?? oH;
    const iW = carton.innerWidth ?? oW;

    maxH = Math.max(maxH, oH);
    maxZ = Math.max(maxZ, oW);

    const centerX = cursorX + oL / 2;
    cursorX += oL + boxGap;

    const cartonGroup = new THREE.Group();
    cartonGroup.position.set(centerX, 0, 0);

    // Outer carton glass-like shell (bottom sits on Y=0)
    const outerGeo = new THREE.BoxGeometry(oL, oH, oW);
    const outerMat = new THREE.MeshPhysicalMaterial({
      color: 0x38bdf8,
      transparent: true,
      opacity: 0.08,
      roughness: 0.2,
      metalness: 0.05,
      depthWrite: false,
      side: THREE.DoubleSide
    });
    const outerMesh = new THREE.Mesh(outerGeo, outerMat);
    outerMesh.position.set(0, oH / 2, 0);
    outerMesh.renderOrder = 2;
    cartonGroup.add(outerMesh);

    // Glowing outer wireframe edges
    const outerEdgesGeo = new THREE.EdgesGeometry(outerGeo);
    const outerEdgesMat = new THREE.LineBasicMaterial({
      color: 0x38bdf8,
      transparent: true,
      opacity: 0.85
    });
    const outerEdges = new THREE.LineSegments(outerEdgesGeo, outerEdgesMat);
    outerEdges.position.copy(outerMesh.position);
    cartonGroup.add(outerEdges);

    // Subtle inner usable boundary wireframe (shows padding)
    if (iL < oL || iH < oH || iW < oW) {
      const innerGeo = new THREE.BoxGeometry(iL, iH, iW);
      const innerEdgesGeo = new THREE.EdgesGeometry(innerGeo);
      const innerEdgesMat = new THREE.LineBasicMaterial({
        color: 0x94a3b8,
        transparent: true,
        opacity: 0.26
      });
      const innerEdges = new THREE.LineSegments(innerEdgesGeo, innerEdgesMat);
      innerEdges.position.set(0, oH / 2, 0);
      cartonGroup.add(innerEdges);
      innerGeo.dispose();
    }

    // Ground contact shadow pad under the carton
    const baseGeo = new THREE.BoxGeometry(oL + 1.2, 0.25, oW + 1.2);
    const baseMat = new THREE.MeshStandardMaterial({
      color: 0x0f172a,
      roughness: 0.9,
      metalness: 0.1
    });
    const basePad = new THREE.Mesh(baseGeo, baseMat);
    basePad.position.set(0, -0.14, 0);
    basePad.receiveShadow = true;
    cartonGroup.add(basePad);

    // Placements inside inner box centered inside outer box
    const innerOriginX = -iL / 2;
    const innerOriginY = (oH - iH) / 2;
    const innerOriginZ = -iW / 2;
    const cartonCenterLocal = new THREE.Vector3(0, oH / 2, 0);

    const placements = carton.placements || [];
    placements.forEach((p) => {
      const px = innerOriginX + p.coordX + p.packDimX / 2;
      const py = innerOriginY + p.coordY + p.packDimY / 2;
      const pz = innerOriginZ + p.coordZ + p.packDimZ / 2;

      const baseColor = hashSkuColor(p.sku, p.doNotStackOnTop);
      const geo = createRoundedBoxGeometry(p.packDimX, p.packDimY, p.packDimZ);

      const mat = new THREE.MeshStandardMaterial({
        color: baseColor,
        roughness: p.doNotStackOnTop ? 0.28 : 0.36,
        metalness: 0.14,
        emissive: p.doNotStackOnTop ? 0x4c0519 : 0x000000,
        emissiveIntensity: p.doNotStackOnTop ? 0.45 : 0.0
      });

      const mesh = new THREE.Mesh(geo, mat);
      mesh.position.set(px, py, pz);
      mesh.castShadow = true;
      mesh.receiveShadow = true;
      mesh.userData = {
        placement: p,
        cartonName: carton.name,
        baseEmissive: mat.emissive.getHex(),
        baseEmissiveIntensity: mat.emissiveIntensity
      };

      // Crisp outline edge around each item
      const edgeGeo = new THREE.EdgesGeometry(geo);
      const edgeMat = new THREE.LineBasicMaterial({
        color: p.doNotStackOnTop ? 0xfda4af : 0x0f172a,
        transparent: true,
        opacity: p.doNotStackOnTop ? 0.9 : 0.55
      });
      mesh.add(new THREE.LineSegments(edgeGeo, edgeMat));

      // Top warning stripe on DoNotStackOnTop items so it's unmistakable even from above
      if (p.doNotStackOnTop) {
        const stripeGeo = new THREE.PlaneGeometry(
          Math.max(1, p.packDimX * 0.72),
          Math.max(0.8, p.packDimZ * 0.24)
        );
        const stripeMat = new THREE.MeshBasicMaterial({
          color: 0xfbbf24,
          side: THREE.DoubleSide
        });
        const stripe = new THREE.Mesh(stripeGeo, stripeMat);
        stripe.rotation.x = -Math.PI / 2;
        stripe.position.y = p.packDimY / 2 - 0.05;
        mesh.add(stripe);
      }

      const basePos = new THREE.Vector3(px, py, pz);
      const dir = basePos.clone().sub(cartonCenterLocal);
      if (dir.lengthSq() < 0.01) dir.set(0, 1, 0);
      // Slight extra Y lift makes interior layers super clear in exploded mode
      const explodeOffset = new THREE.Vector3(
        dir.x * 0.85,
        Math.max(dir.y * 0.9, 0) + (p.coordY / Math.max(1, iH)) * 14,
        dir.z * 0.85
      );

      cartonGroup.add(mesh);
      itemEntries.push({
        mesh,
        basePos,
        explodeOffset,
        orderIndex: globalOrder
      });
      globalOrder++;
    });

    packGroup.add(cartonGroup);

    // Floating HTML label above each carton
    const labelEl = document.createElement("div");
    labelEl.className = "box-label";
    labelEl.innerHTML = `
      <div class="box-label__name">${carton.name}</div>
      <div class="box-label__meta mono">
        <strong>${Number(carton.volumeUtilizationPercent).toFixed(1)}%</strong>
        <span>${Number(carton.billableWeight).toFixed(2)} kg</span>
        <span class="cost">${formatMoney(carton.totalCost, cur)}</span>
      </div>
    `;
    els.labelsLayer.appendChild(labelEl);
    labelEntries.push({
      el: labelEl,
      anchor: new THREE.Vector3(centerX, oH + 4.5, 0)
    });
  });

  // Update step slider
  state.totalSteps = itemEntries.length;
  state.stepCount = itemEntries.length;
  els.stepSlider.min = "0";
  els.stepSlider.max = String(Math.max(1, state.totalSteps));
  els.stepSlider.value = String(state.stepCount);
  applyStepVisibility();

  // Compute ideal camera framing
  const span = Math.max(totalWidthX, maxZ * 1.4, maxH * 1.6);
  const dist = Math.max(46, span * 1.38);
  defaultTarget = new THREE.Vector3(0, maxH * 0.44, 0);
  defaultCamPos = new THREE.Vector3(dist * 0.78, dist * 0.62, dist * 0.92);

  if (resetCamera) {
    camera.position.copy(defaultCamPos);
    controls.target.copy(defaultTarget);
    controls.update();
  }
}

function applyStepVisibility() {
  itemEntries.forEach((entry) => {
    entry.mesh.visible = entry.orderIndex < state.stepCount;
  });
  els.stepLabel.textContent = `${state.stepCount} / ${state.totalSteps}`;
}

function stopPlayback() {
  state.playing = false;
  els.playIcon.classList.remove("hidden");
  els.pauseIcon.classList.add("hidden");
  els.playBtn.setAttribute("aria-label", "Play packing sequence");
}

function togglePlayback() {
  if (state.totalSteps === 0) return;
  if (state.playing) {
    stopPlayback();
    return;
  }
  if (state.stepCount >= state.totalSteps) {
    state.stepCount = 0;
    els.stepSlider.value = "0";
    applyStepVisibility();
  }
  state.playing = true;
  state.playAccum = 0;
  els.playIcon.classList.add("hidden");
  els.pauseIcon.classList.remove("hidden");
  els.playBtn.setAttribute("aria-label", "Pause packing sequence");
}

function toggleExplode() {
  state.exploded = !state.exploded;
  els.explodeBtn.setAttribute("aria-pressed", String(state.exploded));
}

function resetCamera() {
  if (!camera || !controls || !defaultCamPos || !defaultTarget) return;
  camera.position.copy(defaultCamPos);
  controls.target.copy(defaultTarget);
  controls.update();
}

function hideTooltip() {
  els.tooltip.classList.add("hidden");
  if (state.hoveredMesh) {
    state.hoveredMesh.material.emissive.setHex(state.hoveredMesh.userData.baseEmissive);
    state.hoveredMesh.material.emissiveIntensity = state.hoveredMesh.userData.baseEmissiveIntensity;
    state.hoveredMesh = null;
  }
}

function updateTooltip(clientX, clientY) {
  if (!raycaster || !camera || !pointer || itemEntries.length === 0) return;

  const rect = els.canvas.getBoundingClientRect();
  pointer.x = ((clientX - rect.left) / rect.width) * 2 - 1;
  pointer.y = -((clientY - rect.top) / rect.height) * 2 + 1;

  raycaster.setFromCamera(pointer, camera);
  const visibleMeshes = itemEntries.filter((e) => e.mesh.visible).map((e) => e.mesh);
  const hits = raycaster.intersectObjects(visibleMeshes, false);

  if (hits.length === 0) {
    hideTooltip();
    els.canvas.style.cursor = "grab";
    return;
  }

  const mesh = hits[0].object;
  if (state.hoveredMesh !== mesh) {
    hideTooltip();
    state.hoveredMesh = mesh;
    mesh.material.emissive.setHex(0x38bdf8);
    mesh.material.emissiveIntensity = 0.28;
  }

  const { placement: p, cartonName } = mesh.userData;
  els.ttSku.textContent = p.sku;
  els.ttFragile.classList.toggle("hidden", !p.doNotStackOnTop);
  els.ttContainer.textContent = cartonName;
  els.ttDims.textContent = `${p.packDimX} × ${p.packDimY} × ${p.packDimZ} cm`;
  els.ttPos.textContent = `(${p.coordX}, ${p.coordY}, ${p.coordZ})`;
  els.ttWeight.textContent = `${Number(p.weight).toFixed(2)} kg`;
  els.ttOrient.textContent = p.allowedOrientations || "All";

  const pad = 16;
  let tx = clientX + pad;
  let ty = clientY + pad;
  const maxTx = window.innerWidth - 260;
  const maxTy = window.innerHeight - 170;
  if (tx > maxTx) tx = clientX - 245;
  if (ty > maxTy) ty = clientY - 165;

  els.tooltip.style.left = `${Math.max(8, tx)}px`;
  els.tooltip.style.top = `${Math.max(8, ty)}px`;
  els.tooltip.classList.remove("hidden");
  els.canvas.style.cursor = "pointer";
}

function updateLabels() {
  if (!camera || labelEntries.length === 0) return;
  const width = els.canvas.clientWidth;
  const height = els.canvas.clientHeight;
  const temp = new THREE.Vector3();

  labelEntries.forEach(({ el, anchor }) => {
    temp.copy(anchor);
    if (state.explodeFactor > 0.01) {
      temp.y += state.explodeFactor * 10;
    }
    temp.project(camera);

    const visible = temp.z < 1 && temp.z > -1;
    el.style.opacity = visible ? "1" : "0";
    if (!visible) return;

    const x = (temp.x * 0.5 + 0.5) * width;
    const y = (-temp.y * 0.5 + 0.5) * height;
    el.style.left = `${x}px`;
    el.style.top = `${y}px`;
  });
}

async function optimizeViaLiveApi() {
  const endpoint = els.apiUrl.value.trim();
  if (!endpoint) {
    showToast("Please enter a valid API endpoint URL.", "warn");
    return;
  }

  let payload;
  try {
    payload = JSON.parse(els.jsonEditor.value);
  } catch (err) {
    showToast(`Invalid JSON payload: ${err.message}`, "warn", 4500);
    return;
  }

  setMode("loading", "Calling Live API…");
  els.optimizeBtn.disabled = true;
  els.applyOptimizeBtn.disabled = true;

  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 5000);

  try {
    const res = await fetch(endpoint, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload),
      signal: controller.signal
    });
    if (!res.ok) {
      throw new Error(`HTTP ${res.status} ${res.statusText}`);
    }
    const data = await res.json();
    if (!data || !Array.isArray(data.cartons)) {
      throw new Error("Response missing 'cartons' array");
    }
    stopPlayback();
    els.jsonOutput.value = JSON.stringify(data, null, 2);
    loadResponse(data, true);
    setMode("live", "Live API");
    setDrawerTab("output");
    showToast(`Live pack complete in ${formatTime(data.elapsedMicroseconds)}.`, "ok");
  } catch (err) {
    setMode("fallback", "Offline Fallback");
    const reason = err.name === "AbortError" ? "request timed out" : err.message;
    showToast(`Live API unreachable (${reason}) — showing offline preset.`, "warn", 4800);
    loadResponse(state.activePreset.response, false);
  } finally {
    clearTimeout(timeout);
    els.optimizeBtn.disabled = false;
    els.applyOptimizeBtn.disabled = false;
  }
}

function setDrawerTab(tab) {
  const isOutput = tab === "output";
  els.tabOutputBtn.classList.toggle("drawer__tab--active", isOutput);
  els.tabInputBtn.classList.toggle("drawer__tab--active", !isOutput);
  els.tabOutputBtn.setAttribute("aria-selected", String(isOutput));
  els.tabInputBtn.setAttribute("aria-selected", String(!isOutput));
  els.jsonOutput.classList.toggle("hidden", !isOutput);
  els.jsonEditor.classList.toggle("hidden", isOutput);
  els.resetJsonBtn.classList.toggle("hidden", isOutput);
  els.applyOptimizeBtn.classList.toggle("hidden", isOutput);
  els.drawerSub.textContent = isOutput
    ? "Exact placements & savings rendered in 3D"
    : "Order items, carton catalog & cost model (editable)";
}

function wireEvents() {
  els.errorClose.addEventListener("click", () => els.errorBanner.classList.add("hidden"));
  els.playBtn.addEventListener("click", togglePlayback);
  els.explodeBtn.addEventListener("click", toggleExplode);
  els.resetCamBtn.addEventListener("click", resetCamera);
  els.optimizeBtn.addEventListener("click", optimizeViaLiveApi);
  els.applyOptimizeBtn.addEventListener("click", optimizeViaLiveApi);

  els.stepSlider.addEventListener("input", (e) => {
    stopPlayback();
    state.stepCount = Number(e.target.value);
    applyStepVisibility();
  });

  els.inspectJsonBtn.addEventListener("click", () => {
    const opening = els.jsonDrawer.classList.contains("hidden");
    els.jsonDrawer.classList.toggle("hidden");
    if (opening) setDrawerTab("output");
  });
  els.tabOutputBtn.addEventListener("click", () => setDrawerTab("output"));
  els.tabInputBtn.addEventListener("click", () => setDrawerTab("input"));
  els.closeJsonBtn.addEventListener("click", () => {
    els.jsonDrawer.classList.add("hidden");
  });
  els.copyJsonBtn.addEventListener("click", async () => {
    const text = els.jsonOutput.classList.contains("hidden") ? els.jsonEditor.value : els.jsonOutput.value;
    try {
      await navigator.clipboard.writeText(text);
      showToast("Copied JSON to clipboard.", "ok", 2000);
    } catch {
      showToast("Clipboard unavailable — select and copy manually.", "warn", 2600);
    }
  });
  els.resetJsonBtn.addEventListener("click", () => {
    els.jsonEditor.value = JSON.stringify(state.activePreset.request, null, 2);
    showToast("Reset input JSON to active example.", "info", 2200);
  });

  els.canvas.addEventListener("pointermove", (e) => {
    updateTooltip(e.clientX, e.clientY);
  });
  els.canvas.addEventListener("pointerleave", hideTooltip);

  window.addEventListener("keydown", (e) => {
    if (["INPUT", "TEXTAREA"].includes(document.activeElement?.tagName)) return;
    if (e.code === "Space") {
      e.preventDefault();
      togglePlayback();
    } else if (e.key.toLowerCase() === "e") {
      toggleExplode();
    } else if (e.key.toLowerCase() === "r") {
      resetCamera();
    }
  });

  window.addEventListener("resize", () => {
    if (!renderer || !camera) return;
    const w = window.innerWidth;
    const h = window.innerHeight;
    camera.aspect = w / h;
    camera.updateProjectionMatrix();
    renderer.setSize(w, h);
  });
}

function initThree() {
  renderer = new THREE.WebGLRenderer({
    canvas: els.canvas,
    antialias: true,
    alpha: true
  });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
  renderer.setSize(window.innerWidth, window.innerHeight);
  renderer.shadowMap.enabled = true;
  renderer.shadowMap.type = THREE.PCFSoftShadowMap;
  renderer.toneMapping = THREE.ACESFilmicToneMapping;
  renderer.toneMappingExposure = 1.12;

  scene = new THREE.Scene();
  scene.fog = new THREE.FogExp2(0x080c14, 0.0042);

  camera = new THREE.PerspectiveCamera(42, window.innerWidth / window.innerHeight, 0.5, 600);

  controls = new OrbitControls(camera, renderer.domElement);
  controls.enableDamping = true;
  controls.dampingFactor = 0.07;
  controls.maxPolarAngle = Math.PI / 2 - 0.02;
  controls.minDistance = 16;
  controls.maxDistance = 280;

  // Lighting rig
  const hemi = new THREE.HemisphereLight(0xcbe8ff, 0x0b1220, 0.72);
  scene.add(hemi);

  const keyLight = new THREE.DirectionalLight(0xffffff, 1.5);
  keyLight.position.set(55, 95, 65);
  keyLight.castShadow = true;
  keyLight.shadow.mapSize.set(2048, 2048);
  keyLight.shadow.camera.near = 10;
  keyLight.shadow.camera.far = 260;
  const d = 110;
  keyLight.shadow.camera.left = -d;
  keyLight.shadow.camera.right = d;
  keyLight.shadow.camera.top = d;
  keyLight.shadow.camera.bottom = -d;
  keyLight.shadow.bias = -0.0005;
  scene.add(keyLight);

  const rimLight = new THREE.DirectionalLight(0x38bdf8, 0.65);
  rimLight.position.set(-70, 40, -60);
  scene.add(rimLight);

  // Clean subtle engineering grid floor
  const grid = new THREE.GridHelper(320, 64, 0x1e3a5f, 0x111f36);
  grid.position.y = -0.28;
  scene.add(grid);

  const floorGeo = new THREE.PlaneGeometry(360, 360);
  const floorMat = new THREE.MeshStandardMaterial({
    color: 0x080c14,
    roughness: 0.95,
    metalness: 0.05
  });
  const floor = new THREE.Mesh(floorGeo, floorMat);
  floor.rotation.x = -Math.PI / 2;
  floor.position.y = -0.3;
  floor.receiveShadow = true;
  scene.add(floor);

  packGroup = new THREE.Group();
  scene.add(packGroup);

  raycaster = new THREE.Raycaster();
  pointer = new THREE.Vector2();

  let lastTime = performance.now();
  function animate(now) {
    requestAnimationFrame(animate);
    const dt = Math.min(0.05, (now - lastTime) / 1000);
    lastTime = now;

    // Smooth exploded view interpolation
    const targetExplode = state.exploded ? 1 : 0;
    if (Math.abs(state.explodeFactor - targetExplode) > 0.001) {
      state.explodeFactor += (targetExplode - state.explodeFactor) * Math.min(1, dt * 8);
      itemEntries.forEach((entry) => {
        entry.mesh.position.copy(entry.basePos).addScaledVector(entry.explodeOffset, state.explodeFactor);
      });
    }

    // Step-by-step playback animation
    if (state.playing) {
      state.playAccum += dt;
      if (state.playAccum >= 0.42) {
        state.playAccum = 0;
        if (state.stepCount < state.totalSteps) {
          state.stepCount += 1;
          els.stepSlider.value = String(state.stepCount);
          applyStepVisibility();
        } else {
          stopPlayback();
        }
      }
    }

    controls.update();
    renderer.render(scene, camera);
    updateLabels();
  }
  requestAnimationFrame(animate);
}

async function bootstrap() {
  renderPresetList();
  els.jsonEditor.value = JSON.stringify(state.activePreset.request, null, 2);
  els.jsonOutput.value = JSON.stringify(state.activePreset.response, null, 2);
  updateKpis(state.activePreset.response);
  wireEvents();

  try {
    THREE = await import("three");
    const orbitMod = await import("three/addons/controls/OrbitControls.js");
    OrbitControls = orbitMod.OrbitControls;
    initThree();
    loadResponse(state.activePreset.response, true);
  } catch (err) {
    console.error("Failed to initialize Three.js:", err);
    showError(
      "3D engine unavailable (offline or CDN blocked)",
      "Could not load Three.js v0.170.0 from cdn.jsdelivr.net. KPI data and JSON editor remain active; reconnect or allow CDN access to render the 3D scene."
    );
  }
}

bootstrap();
