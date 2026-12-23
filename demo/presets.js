// Pre-computed, geometrically verified offline presets matching the FastEbAfit
// POST /v1/cartonize JSON contract verbatim.
// Axis convention: X = Length (coordX, packDimX), Y = Height/Up (coordY, packDimY), Z = Width (coordZ, packDimZ).

const STANDARD_CARTONS = [
  { id: 1, name: "EU-XS (25x20x15)", length: 25, width: 20, height: 15, maxWeight: 15, boxCost: 0.75, tareWeight: 0.22, innerPadding: 0.5, allowBoxRotation: true },
  { id: 2, name: "EU-S (30x20x15)",  length: 30, width: 20, height: 15, maxWeight: 15, boxCost: 0.85, tareWeight: 0.25, innerPadding: 0.5, allowBoxRotation: true },
  { id: 3, name: "EU-M (40x30x25)",  length: 40, width: 30, height: 25, maxWeight: 20, boxCost: 1.45, tareWeight: 0.45, innerPadding: 0.5, allowBoxRotation: true },
  { id: 4, name: "EU-L (50x40x30)",  length: 50, width: 40, height: 30, maxWeight: 25, boxCost: 2.15, tareWeight: 0.70, innerPadding: 0.5, allowBoxRotation: true },
  { id: 5, name: "EU-XL (60x40x40)", length: 60, width: 40, height: 40, maxWeight: 31.5, boxCost: 3.40, tareWeight: 1.05, innerPadding: 0.5, allowBoxRotation: true }
];

const STANDARD_COST_MODEL = {
  dimDivisor: 5000,
  currency: "EUR",
  weightTiers: [
    { maxWeight: 2, cost: 4.90 },
    { maxWeight: 5, cost: 6.90 },
    { maxWeight: 10, cost: 8.90 },
    { maxWeight: 15, cost: 11.90 },
    { maxWeight: 20, cost: 15.90 },
    { maxWeight: 31.5, cost: 22.90 }
  ]
};

export const PRESETS = [
  {
    id: "small-ecommerce",
    name: "Small E-Commerce",
    tagline: "Single EU-S carton · 11 mixed SKUs",
    description: "Books, electronics, and accessories densely interleaved inside one compact EU-S box—slashing shipping cost by nearly 60% compared to a standard EU-XL baseline.",
    request: {
      cartons: STANDARD_CARTONS,
      items: [
        { id: 101, sku: "BOOK-SET",     dim1: 22, dim2: 15, dim3: 4.5, weight: 1.15, quantity: 2, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 102, sku: "EARBUDS-PRO",  dim1: 11, dim2: 9,  dim3: 4.5, weight: 0.28, quantity: 2, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 103, sku: "USB-HUB",      dim1: 14, dim2: 6,  dim3: 4.5, weight: 0.32, quantity: 1, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 104, sku: "SMART-CASE",   dim1: 14, dim2: 10, dim3: 7,   weight: 0.45, quantity: 1, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 105, sku: "SCREEN-WIPES", dim1: 7,  dim2: 5,  dim3: 4,   weight: 0.15, quantity: 1, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 106, sku: "CHARGER-65W",  dim1: 8,  dim2: 6,  dim3: 4.5, weight: 0.22, quantity: 1, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 107, sku: "CABLE-BRAID",  dim1: 19, dim2: 4,  dim3: 4,   weight: 0.18, quantity: 1, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 108, sku: "ADAPTER-KIT",  dim1: 10, dim2: 4,  dim3: 4,   weight: 0.16, quantity: 1, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 109, sku: "MOUSE-PAD",    dim1: 19, dim2: 9,  dim3: 4,   weight: 0.24, quantity: 1, allowedOrientations: "All", doNotStackOnTop: false }
      ],
      costModel: STANDARD_COST_MODEL,
      allowBoxRotation: true,
      maxContainers: 20
    },
    response: {
      elapsedMicroseconds: 142.5,
      currency: "EUR",
      allItemsPacked: true,
      cartons: [
        {
          cartonId: 2,
          name: "EU-S (30x20x15)",
          outerLength: 30,
          outerWidth: 20,
          outerHeight: 15,
          innerLength: 29,
          innerWidth: 19,
          innerHeight: 14,
          boxRotated: false,
          actualWeight: 4.83,
          dimWeight: 1.80,
          billableWeight: 4.83,
          boxCost: 0.85,
          shippingCost: 6.90,
          totalCost: 7.75,
          volumeUtilizationPercent: 87.2,
          placements: [
            { id: 101, sku: "BOOK-SET",     dim1: 22, dim2: 15, dim3: 4.5, coordX: 0,  coordY: 0,   coordZ: 0,  packDimX: 22, packDimY: 4.5, packDimZ: 15, weight: 1.15, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 101, sku: "BOOK-SET",     dim1: 22, dim2: 15, dim3: 4.5, coordX: 0,  coordY: 4.5, coordZ: 0,  packDimX: 22, packDimY: 4.5, packDimZ: 15, weight: 1.15, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 104, sku: "SMART-CASE",   dim1: 14, dim2: 10, dim3: 7,   coordX: 22, coordY: 0,   coordZ: 0,  packDimX: 7,  packDimY: 10,  packDimZ: 14, weight: 0.45, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 107, sku: "CABLE-BRAID",  dim1: 19, dim2: 4,  dim3: 4,   coordX: 0,  coordY: 0,   coordZ: 15, packDimX: 19, packDimY: 4,   packDimZ: 4,  weight: 0.18, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 108, sku: "ADAPTER-KIT",  dim1: 10, dim2: 4,  dim3: 4,   coordX: 19, coordY: 0,   coordZ: 15, packDimX: 10, packDimY: 4,   packDimZ: 4,  weight: 0.16, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 109, sku: "MOUSE-PAD",    dim1: 19, dim2: 9,  dim3: 4,   coordX: 0,  coordY: 4,   coordZ: 15, packDimX: 19, packDimY: 9,   packDimZ: 4,  weight: 0.24, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 102, sku: "EARBUDS-PRO",  dim1: 11, dim2: 9,  dim3: 4.5, coordX: 0,  coordY: 9,   coordZ: 0,  packDimX: 11, packDimY: 4.5, packDimZ: 9,  weight: 0.28, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 102, sku: "EARBUDS-PRO",  dim1: 11, dim2: 9,  dim3: 4.5, coordX: 11, coordY: 9,   coordZ: 0,  packDimX: 11, packDimY: 4.5, packDimZ: 9,  weight: 0.28, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 103, sku: "USB-HUB",      dim1: 14, dim2: 6,  dim3: 4.5, coordX: 0,  coordY: 9,   coordZ: 9,  packDimX: 14, packDimY: 4.5, packDimZ: 6,  weight: 0.32, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 106, sku: "CHARGER-65W",  dim1: 8,  dim2: 6,  dim3: 4.5, coordX: 14, coordY: 9,   coordZ: 9,  packDimX: 8,  packDimY: 4.5, packDimZ: 6,  weight: 0.22, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 105, sku: "SCREEN-WIPES", dim1: 7,  dim2: 5,  dim3: 4,   coordX: 22, coordY: 10,  coordZ: 0,  packDimX: 7,  packDimY: 4,   packDimZ: 5,  weight: 0.15, doNotStackOnTop: false, allowedOrientations: "All" }
          ]
        }
      ],
      savingsReport: {
        chosenTotalCost: 7.75,
        baselineTotalCost: 19.30,
        baselineCartonName: "EU-XL (60x40x40)",
        savingsAmount: 11.55,
        savingsPercent: 59.8,
        averageFillPercent: 87.2,
        totalActualWeight: 4.83,
        totalDimWeight: 1.80,
        totalBillableWeight: 4.83,
        cartonCount: 1
      }
    }
  },
  {
    id: "fragile-glassware",
    name: "Fragile Top-Only Glassware",
    tagline: "Heavy base + 4 DoNotStackOnTop items",
    description: "Sturdy ceramic & espresso bases form a flat, load-bearing floor so fragile crystal glassware (red-accented) rests strictly on top with zero weight above it.",
    request: {
      cartons: [
        { id: 3, name: "EU-M (40x30x25)", length: 40, width: 30, height: 25, maxWeight: 20, boxCost: 1.45, tareWeight: 0.45, innerPadding: 1.0, allowBoxRotation: true },
        { id: 4, name: "EU-L (50x40x30)", length: 50, width: 40, height: 30, maxWeight: 25, boxCost: 2.15, tareWeight: 0.70, innerPadding: 1.0, allowBoxRotation: true },
        { id: 5, name: "EU-XL (60x40x40)", length: 60, width: 40, height: 40, maxWeight: 31.5, boxCost: 3.40, tareWeight: 1.05, innerPadding: 1.0, allowBoxRotation: true }
      ],
      items: [
        { id: 201, sku: "ESPRESSO-BASE",    dim1: 19, dim2: 14, dim3: 11,   weight: 2.40, quantity: 2, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 202, sku: "CERAMIC-PLATES",   dim1: 19, dim2: 14, dim3: 11,   weight: 2.10, quantity: 2, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 203, sku: "WINE-GOBLET-2PK",  dim1: 18, dim2: 13, dim3: 11,   weight: 0.65, quantity: 2, allowedOrientations: "UprightOnly",    doNotStackOnTop: true },
        { id: 204, sku: "DECANTER-CRYSTAL", dim1: 18, dim2: 13, dim3: 11.5, weight: 0.85, quantity: 1, allowedOrientations: "UprightOnly",    doNotStackOnTop: true },
        { id: 205, sku: "CHAMPAGNE-FLUTES", dim1: 18, dim2: 13, dim3: 11,   weight: 0.58, quantity: 1, allowedOrientations: "UprightOnly",    doNotStackOnTop: true }
      ],
      costModel: STANDARD_COST_MODEL,
      allowBoxRotation: true,
      maxContainers: 20
    },
    response: {
      elapsedMicroseconds: 196.4,
      currency: "EUR",
      allItemsPacked: true,
      cartons: [
        {
          cartonId: 3,
          name: "EU-M (40x30x25)",
          outerLength: 40,
          outerWidth: 30,
          outerHeight: 25,
          innerLength: 38,
          innerWidth: 28,
          innerHeight: 23,
          boxRotated: false,
          actualWeight: 12.18,
          dimWeight: 6.00,
          billableWeight: 12.18,
          boxCost: 1.45,
          shippingCost: 11.90,
          totalCost: 13.35,
          volumeUtilizationPercent: 90.4,
          placements: [
            { id: 201, sku: "ESPRESSO-BASE",    dim1: 19, dim2: 14, dim3: 11,   coordX: 0,  coordY: 0,  coordZ: 0,  packDimX: 19, packDimY: 11,   packDimZ: 14, weight: 2.40, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 201, sku: "ESPRESSO-BASE",    dim1: 19, dim2: 14, dim3: 11,   coordX: 19, coordY: 0,  coordZ: 0,  packDimX: 19, packDimY: 11,   packDimZ: 14, weight: 2.40, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 202, sku: "CERAMIC-PLATES",   dim1: 19, dim2: 14, dim3: 11,   coordX: 0,  coordY: 0,  coordZ: 14, packDimX: 19, packDimY: 11,   packDimZ: 14, weight: 2.10, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 202, sku: "CERAMIC-PLATES",   dim1: 19, dim2: 14, dim3: 11,   coordX: 19, coordY: 0,  coordZ: 14, packDimX: 19, packDimY: 11,   packDimZ: 14, weight: 2.10, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 203, sku: "WINE-GOBLET-2PK",  dim1: 18, dim2: 13, dim3: 11,   coordX: 0,  coordY: 11, coordZ: 0,  packDimX: 18, packDimY: 11,   packDimZ: 13, weight: 0.65, doNotStackOnTop: true,  allowedOrientations: "UprightOnly" },
            { id: 203, sku: "WINE-GOBLET-2PK",  dim1: 18, dim2: 13, dim3: 11,   coordX: 19, coordY: 11, coordZ: 0,  packDimX: 18, packDimY: 11,   packDimZ: 13, weight: 0.65, doNotStackOnTop: true,  allowedOrientations: "UprightOnly" },
            { id: 204, sku: "DECANTER-CRYSTAL", dim1: 18, dim2: 13, dim3: 11.5, coordX: 0,  coordY: 11, coordZ: 14, packDimX: 18, packDimY: 11.5, packDimZ: 13, weight: 0.85, doNotStackOnTop: true,  allowedOrientations: "UprightOnly" },
            { id: 205, sku: "CHAMPAGNE-FLUTES", dim1: 18, dim2: 13, dim3: 11,   coordX: 19, coordY: 11, coordZ: 14, packDimX: 18, packDimY: 11,   packDimZ: 13, weight: 0.58, doNotStackOnTop: true,  allowedOrientations: "UprightOnly" }
          ]
        }
      ],
      savingsReport: {
        chosenTotalCost: 13.35,
        baselineTotalCost: 26.30,
        baselineCartonName: "EU-XL (60x40x40)",
        savingsAmount: 12.95,
        savingsPercent: 49.2,
        averageFillPercent: 90.4,
        totalActualWeight: 12.18,
        totalDimWeight: 6.00,
        totalBillableWeight: 12.18,
        cartonCount: 1
      }
    }
  },
  {
    id: "multi-box",
    name: "Multi-Box Order",
    tagline: "3 cartons side-by-side · Kitchen bundle",
    description: "Splits a large kitchen bundle across one EU-M and two EU-S cartons so fragile mugs stay separated from the heavy blender base.",
    request: {
      cartons: STANDARD_CARTONS,
      items: [
        { id: 301, sku: "BLENDER-PRO", dim1: 22, dim2: 20, dim3: 18, weight: 3.10, quantity: 1, allowedOrientations: "UprightOnly", doNotStackOnTop: false },
        { id: 302, sku: "BLENDER-JAR", dim1: 22, dim2: 18, dim3: 18, weight: 1.40, quantity: 1, allowedOrientations: "All",     doNotStackOnTop: false },
        { id: 303, sku: "RECIPE-BOOK", dim1: 22, dim2: 11, dim3: 10, weight: 0.80, quantity: 1, allowedOrientations: "All",     doNotStackOnTop: false },
        { id: 304, sku: "BLADE-SET",   dim1: 16, dim2: 11, dim3: 10, weight: 0.60, quantity: 1, allowedOrientations: "All",     doNotStackOnTop: false },
        { id: 305, sku: "LID-PACK",    dim1: 36, dim2: 10, dim3: 9,  weight: 0.50, quantity: 1, allowedOrientations: "All",     doNotStackOnTop: false },
        { id: 306, sku: "BEANS-1KG",   dim1: 18, dim2: 14, dim3: 13, weight: 1.05, quantity: 1, allowedOrientations: "All",     doNotStackOnTop: false },
        { id: 307, sku: "BEANS-DECAF", dim1: 18, dim2: 14, dim3: 13, weight: 1.05, quantity: 1, allowedOrientations: "All",     doNotStackOnTop: false },
        { id: 308, sku: "FILTER-BOX",  dim1: 18, dim2: 16, dim3: 5,  weight: 0.35, quantity: 1, allowedOrientations: "All",     doNotStackOnTop: false },
        { id: 309, sku: "STIRRER-KIT", dim1: 16, dim2: 9,  dim3: 4,  weight: 0.25, quantity: 1, allowedOrientations: "All",     doNotStackOnTop: false },
        { id: 310, sku: "MUG-SET-A",   dim1: 14, dim2: 12, dim3: 9,  weight: 0.72, quantity: 1, allowedOrientations: "UprightOnly", doNotStackOnTop: true },
        { id: 311, sku: "MUG-SET-B",   dim1: 14, dim2: 12, dim3: 9,  weight: 0.72, quantity: 1, allowedOrientations: "UprightOnly", doNotStackOnTop: true }
      ],
      costModel: STANDARD_COST_MODEL,
      allowBoxRotation: true,
      maxContainers: 20
    },
    response: {
      elapsedMicroseconds: 486.2,
      currency: "EUR",
      allItemsPacked: true,
      cartons: [
        {
          cartonId: 3,
          name: "EU-M #1 (40x30x25)",
          outerLength: 40,
          outerWidth: 30,
          outerHeight: 25,
          innerLength: 39,
          innerWidth: 29,
          innerHeight: 24,
          boxRotated: false,
          actualWeight: 6.85,
          dimWeight: 6.00,
          billableWeight: 6.85,
          boxCost: 1.45,
          shippingCost: 8.90,
          totalCost: 10.35,
          volumeUtilizationPercent: 82.8,
          placements: [
            { id: 301, sku: "BLENDER-PRO", dim1: 22, dim2: 20, dim3: 18, coordX: 0,  coordY: 0,  coordZ: 0,  packDimX: 20, packDimY: 22, packDimZ: 18, weight: 3.10, doNotStackOnTop: false, allowedOrientations: "UprightOnly" },
            { id: 302, sku: "BLENDER-JAR", dim1: 22, dim2: 18, dim3: 18, coordX: 20, coordY: 0,  coordZ: 0,  packDimX: 18, packDimY: 22, packDimZ: 18, weight: 1.40, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 303, sku: "RECIPE-BOOK", dim1: 22, dim2: 11, dim3: 10, coordX: 0,  coordY: 0,  coordZ: 18, packDimX: 22, packDimY: 11, packDimZ: 10, weight: 0.80, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 304, sku: "BLADE-SET",   dim1: 16, dim2: 11, dim3: 10, coordX: 22, coordY: 0,  coordZ: 18, packDimX: 16, packDimY: 11, packDimZ: 10, weight: 0.60, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 305, sku: "LID-PACK",    dim1: 36, dim2: 10, dim3: 9,  coordX: 0,  coordY: 11, coordZ: 18, packDimX: 36, packDimY: 9,  packDimZ: 10, weight: 0.50, doNotStackOnTop: false, allowedOrientations: "All" }
          ]
        },
        {
          cartonId: 2,
          name: "EU-S #2 (30x20x15)",
          outerLength: 30,
          outerWidth: 20,
          outerHeight: 15,
          innerLength: 29,
          innerWidth: 19,
          innerHeight: 14,
          boxRotated: false,
          actualWeight: 2.35,
          dimWeight: 1.80,
          billableWeight: 2.35,
          boxCost: 0.85,
          shippingCost: 6.90,
          totalCost: 7.75,
          volumeUtilizationPercent: 84.9,
          placements: [
            { id: 306, sku: "BEANS-1KG",   dim1: 18, dim2: 14, dim3: 13, coordX: 0,  coordY: 0, coordZ: 0, packDimX: 14, packDimY: 13, packDimZ: 18, weight: 1.05, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 307, sku: "BEANS-DECAF", dim1: 18, dim2: 14, dim3: 13, coordX: 14, coordY: 0, coordZ: 0, packDimX: 14, packDimY: 13, packDimZ: 18, weight: 1.05, doNotStackOnTop: false, allowedOrientations: "All" }
          ]
        },
        {
          cartonId: 2,
          name: "EU-S #3 (30x20x15)",
          outerLength: 30,
          outerWidth: 20,
          outerHeight: 15,
          innerLength: 29,
          innerWidth: 19,
          innerHeight: 14,
          boxRotated: false,
          actualWeight: 2.29,
          dimWeight: 1.80,
          billableWeight: 2.29,
          boxCost: 0.85,
          shippingCost: 6.90,
          totalCost: 7.75,
          volumeUtilizationPercent: 65.3,
          placements: [
            { id: 308, sku: "FILTER-BOX",  dim1: 18, dim2: 16, dim3: 5,  coordX: 0,  coordY: 0, coordZ: 0, packDimX: 18, packDimY: 5, packDimZ: 16, weight: 0.35, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 309, sku: "STIRRER-KIT", dim1: 16, dim2: 9,  dim3: 4,  coordX: 19, coordY: 0, coordZ: 0, packDimX: 9,  packDimY: 4, packDimZ: 16, weight: 0.25, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 310, sku: "MUG-SET-A",   dim1: 14, dim2: 12, dim3: 9,  coordX: 0,  coordY: 5, coordZ: 0, packDimX: 14, packDimY: 9, packDimZ: 12, weight: 0.72, doNotStackOnTop: true,  allowedOrientations: "UprightOnly" },
            { id: 311, sku: "MUG-SET-B",   dim1: 14, dim2: 12, dim3: 9,  coordX: 14, coordY: 5, coordZ: 0, packDimX: 14, packDimY: 9, packDimZ: 12, weight: 0.72, doNotStackOnTop: true,  allowedOrientations: "UprightOnly" }
          ]
        }
      ],
      savingsReport: {
        chosenTotalCost: 25.85,
        baselineTotalCost: 39.20,
        baselineCartonName: "2× EU-XL (60x40x40)",
        savingsAmount: 13.35,
        savingsPercent: 34.1,
        averageFillPercent: 77.7,
        totalActualWeight: 11.49,
        totalDimWeight: 9.60,
        totalBillableWeight: 11.49,
        cartonCount: 3
      }
    }
  },
  {
    id: "heavy-vs-dim",
    name: "Heavy vs DIM Weight",
    tagline: "12.47 kg actual vs 19.20 kg baseline DIM",
    description: "Dense steel hardware fits snugly inside EU-XS (1.50 kg DIM). Compared to an oversized EU-XL baseline billed at 19.20 kg DIM weight, right-sizing cuts total shipping cost by 51.9%.",
    request: {
      cartons: STANDARD_CARTONS,
      items: [
        { id: 401, sku: "STEEL-FLANGE",  dim1: 11.5, dim2: 9, dim3: 6.5, weight: 2.10, quantity: 4, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 402, sku: "HEX-BOLT-KIT",  dim1: 11.5, dim2: 9, dim3: 6.5, weight: 1.35, quantity: 2, allowedOrientations: "All", doNotStackOnTop: false },
        { id: 403, sku: "TORQUE-WRENCH", dim1: 23.5, dim2: 9, dim3: 6.5, weight: 1.15, quantity: 1, allowedOrientations: "All", doNotStackOnTop: false }
      ],
      costModel: STANDARD_COST_MODEL,
      allowBoxRotation: true,
      maxContainers: 20
    },
    response: {
      elapsedMicroseconds: 168.0,
      currency: "EUR",
      allItemsPacked: true,
      cartons: [
        {
          cartonId: 1,
          name: "EU-XS (25x20x15)",
          outerLength: 25,
          outerWidth: 20,
          outerHeight: 15,
          innerLength: 24,
          innerWidth: 19,
          innerHeight: 14,
          boxRotated: false,
          actualWeight: 12.47,
          dimWeight: 1.50,
          billableWeight: 12.47,
          boxCost: 0.75,
          shippingCost: 11.90,
          totalCost: 12.65,
          volumeUtilizationPercent: 84.8,
          placements: [
            { id: 401, sku: "STEEL-FLANGE",  dim1: 11.5, dim2: 9, dim3: 6.5, coordX: 0,  coordY: 0,   coordZ: 0,   packDimX: 11.5, packDimY: 6.5, packDimZ: 9, weight: 2.10, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 401, sku: "STEEL-FLANGE",  dim1: 11.5, dim2: 9, dim3: 6.5, coordX: 12, coordY: 0,   coordZ: 0,   packDimX: 11.5, packDimY: 6.5, packDimZ: 9, weight: 2.10, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 401, sku: "STEEL-FLANGE",  dim1: 11.5, dim2: 9, dim3: 6.5, coordX: 0,  coordY: 6.5, coordZ: 0,   packDimX: 11.5, packDimY: 6.5, packDimZ: 9, weight: 2.10, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 401, sku: "STEEL-FLANGE",  dim1: 11.5, dim2: 9, dim3: 6.5, coordX: 12, coordY: 6.5, coordZ: 0,   packDimX: 11.5, packDimY: 6.5, packDimZ: 9, weight: 2.10, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 402, sku: "HEX-BOLT-KIT",  dim1: 11.5, dim2: 9, dim3: 6.5, coordX: 0,  coordY: 0,   coordZ: 9.5, packDimX: 11.5, packDimY: 6.5, packDimZ: 9, weight: 1.35, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 402, sku: "HEX-BOLT-KIT",  dim1: 11.5, dim2: 9, dim3: 6.5, coordX: 12, coordY: 0,   coordZ: 9.5, packDimX: 11.5, packDimY: 6.5, packDimZ: 9, weight: 1.35, doNotStackOnTop: false, allowedOrientations: "All" },
            { id: 403, sku: "TORQUE-WRENCH", dim1: 23.5, dim2: 9, dim3: 6.5, coordX: 0,  coordY: 6.5, coordZ: 9.5, packDimX: 23.5, packDimY: 6.5, packDimZ: 9, weight: 1.15, doNotStackOnTop: false, allowedOrientations: "All" }
          ]
        }
      ],
      savingsReport: {
        chosenTotalCost: 12.65,
        baselineTotalCost: 26.30,
        baselineCartonName: "EU-XL (60x40x40)",
        savingsAmount: 13.65,
        savingsPercent: 51.9,
        averageFillPercent: 84.8,
        totalActualWeight: 12.47,
        totalDimWeight: 1.50,
        totalBillableWeight: 12.47,
        cartonCount: 1
      }
    }
  }
];
