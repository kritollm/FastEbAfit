#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using CromulentBisgetti.ContainerPacking.Entities;

namespace FastEbAfit.DiffHarness;

internal static class GeometryValidator
{
    public const int MaxStoredDiagnostics = 50;

    internal readonly record struct ExactKey(int Id, BigInteger D1, BigInteger D2, BigInteger D3);

    private readonly record struct ExactTriple(BigInteger X, BigInteger Y, BigInteger Z);

    private readonly record struct ExactBox(
        int Index,
        int Id,
        BigInteger D1,
        BigInteger D2,
        BigInteger D3,
        BigInteger MinX,
        BigInteger MaxX,
        BigInteger MinY,
        BigInteger MaxY,
        BigInteger MinZ,
        BigInteger MaxZ,
        BigInteger SizeX,
        BigInteger SizeY,
        BigInteger SizeZ);

    private sealed class ViolationCollector
    {
        private readonly List<GeometryViolation> _violations = new();

        public bool HasFailure { get; private set; }
        public long OverlapCount { get; private set; }
        public long OutOfBoundsCount { get; private set; }
        public long AccountingErrorCount { get; private set; }
        public long OrientationErrorCount { get; private set; }
        public long PermutationErrorCount { get; private set; }
        public long TotalCount { get; private set; }
        public bool HasPackVsCountOnlyMismatch { get; private set; }
        public bool HasAdapterParityMismatch { get; private set; }

        public bool CanStoreDiagnostic => _violations.Count < MaxStoredDiagnostics;

        public void Add(ViolationKind kind, string message)
        {
            HasFailure = true;
            TotalCount++;
            switch (kind)
            {
                case ViolationKind.Overlap:
                    OverlapCount++;
                    break;
                case ViolationKind.NegativeCoordinate:
                case ViolationKind.OutOfBounds:
                case ViolationKind.NonPositivePackedDimension:
                case ViolationKind.VolumeExceedsContainer:
                    OutOfBoundsCount++;
                    break;
                case ViolationKind.InvalidDimensionPermutation:
                    PermutationErrorCount++;
                    break;
                case ViolationKind.DisallowedOrientation:
                case ViolationKind.NoneOrientationPlaced:
                    OrientationErrorCount++;
                    break;
                case ViolationKind.PackVsCountOnlyMismatch:
                    HasPackVsCountOnlyMismatch = true;
                    AccountingErrorCount++;
                    break;
                case ViolationKind.AdapterParityMismatch:
                    HasAdapterParityMismatch = true;
                    AccountingErrorCount++;
                    break;
                default:
                    AccountingErrorCount++;
                    break;
            }

            if (_violations.Count < MaxStoredDiagnostics)
            {
                _violations.Add(new GeometryViolation(kind, message));
            }
        }

        public void AddOverlapLazy(Func<string> messageFactory)
        {
            HasFailure = true;
            TotalCount++;
            OverlapCount++;
            if (_violations.Count < MaxStoredDiagnostics)
            {
                _violations.Add(new GeometryViolation(ViolationKind.Overlap, messageFactory()));
            }
        }

        public EngineValidationSummary ToSummary(int infoOrientViolations = 0) =>
            new(
                !HasFailure,
                OverlapCount,
                OutOfBoundsCount,
                AccountingErrorCount,
                OrientationErrorCount,
                PermutationErrorCount,
                TotalCount,
                _violations,
                infoOrientViolations,
                HasPackVsCountOnlyMismatch,
                HasAdapterParityMismatch);
    }

    public static EngineValidationSummary ValidateFastResult(
        in OrderCase orderCase,
        FastPackSummary packSummary,
        ReadOnlySpan<PackedItemPlacement> placementBuffer,
        ReadOnlySpan<int> packedPerSpec,
        int written,
        FastPackSummary countOnlySummary,
        AlgorithmPackingResult? adapterResult)
    {
        var collector = new ViolationCollector();

        if (written < 0 || written > placementBuffer.Length)
        {
            collector.Add(ViolationKind.SummaryMismatch, $"Invalid written count {written} for buffer length {placementBuffer.Length}.");
            return collector.ToSummary();
        }

        ReadOnlySpan<PackedItemPlacement> placements = placementBuffer.Slice(0, written);

        if (written != packSummary.PackedCount)
        {
            collector.Add(ViolationKind.SummaryMismatch, $"Pack written count ({written}) != summary.PackedCount ({packSummary.PackedCount}).");
        }

        if (packSummary != countOnlySummary)
        {
            collector.Add(
                ViolationKind.PackVsCountOnlyMismatch,
                $"Pack summary {packSummary} != PackCountOnly summary {countOnlySummary}.");
        }

        if (packSummary.TotalItemCount != orderCase.TotalExpandedUnits)
        {
            collector.Add(
                ViolationKind.SummaryMismatch,
                $"summary.TotalItemCount ({packSummary.TotalItemCount}) != expected ({orderCase.TotalExpandedUnits}).");
        }

        if ((long)packSummary.PackedCount + packSummary.UnpackedCount != packSummary.TotalItemCount)
        {
            collector.Add(
                ViolationKind.SummaryMismatch,
                $"summary.PackedCount ({packSummary.PackedCount}) + UnpackedCount ({packSummary.UnpackedCount}) != TotalItemCount ({packSummary.TotalItemCount}).");
        }

        bool expectedComplete = packSummary.UnpackedCount == 0;
        if (packSummary.IsCompletePack != expectedComplete)
        {
            collector.Add(
                ViolationKind.SummaryMismatch,
                $"summary.IsCompletePack ({packSummary.IsCompletePack}) inconsistent with UnpackedCount ({packSummary.UnpackedCount}).");
        }

        // Validate packedPerSpec invariants and build REPORTED packed orientation supply
        var reportedPackedSupply = new Dictionary<ExactKey, Dictionary<ItemOrientations, int>>();
        if (packedPerSpec.Length != orderCase.Items.Count)
        {
            collector.Add(
                ViolationKind.SpecAccountingMismatch,
                $"packedPerSpec length ({packedPerSpec.Length}) != input spec count ({orderCase.Items.Count}).");
        }
        else
        {
            long sumPerSpec = 0;
            for (int i = 0; i < orderCase.Items.Count; i++)
            {
                PackingItemSpec spec = orderCase.Items[i];
                int packed = packedPerSpec[i];
                ItemOrientations normMask = spec.AllowedOrientations & ItemOrientations.All;

                if (packed < 0 || packed > spec.Quantity)
                {
                    collector.Add(
                        ViolationKind.SpecAccountingMismatch,
                        $"packedPerSpec[{i}] (id={spec.Id}) value {packed} outside [0, {spec.Quantity}].");
                    continue;
                }

                if (normMask == ItemOrientations.None && packed > 0)
                {
                    collector.Add(
                        ViolationKind.NoneOrientationPlaced,
                        $"Spec index {i} (id={spec.Id}) has AllowedOrientations=None but reported {packed} packed unit(s).");
                }

                sumPerSpec += packed;

                if (packed > 0)
                {
                    var key = new ExactKey(spec.Id, ExactMath.ToExact28(spec.Dim1), ExactMath.ToExact28(spec.Dim2), ExactMath.ToExact28(spec.Dim3));
                    if (!reportedPackedSupply.TryGetValue(key, out var maskCaps))
                    {
                        maskCaps = new Dictionary<ItemOrientations, int>();
                        reportedPackedSupply[key] = maskCaps;
                    }
                    maskCaps[normMask] = maskCaps.TryGetValue(normMask, out int cur) ? cur + packed : packed;
                }
            }

            if (sumPerSpec != written)
            {
                collector.Add(
                    ViolationKind.SpecAccountingMismatch,
                    $"sum(packedPerSpec) ({sumPerSpec}) != written ({written}).");
            }
        }

        // Exact geometry + bounds + non-overlap + permutation check
        BigInteger exactPackedVol84 = ValidateGeometryAndPermutations(orderCase.Container, placements, collector);

        // Independently verify FastPackSummary.PackedVolume whenever the exact 10^84 sum is representable as System.Decimal
        string exactPackedVolStr = ExactMath.FormatExactVolume84(exactPackedVol84);
        if (ExactMath.TryParseExactDecimal(exactPackedVolStr, out decimal exactPackedDec, out _) &&
            packSummary.PackedVolume != exactPackedDec)
        {
            collector.Add(
                ViolationKind.SummaryMismatch,
                string.Create(CultureInfo.InvariantCulture,
                    $"summary.PackedVolume ({packSummary.PackedVolume}) != exact sum of packed volumes ({exactPackedVolStr})."));
        }

        // Reconcile actual placements against REPORTED packedPerSpec orientation supply via max-flow
        var placementsByKey = new Dictionary<ExactKey, List<(BigInteger PX, BigInteger PY, BigInteger PZ)>>();
        for (int i = 0; i < placements.Length; i++)
        {
            ref readonly PackedItemPlacement p = ref placements[i];
            BigInteger d1 = ExactMath.ToExact28(p.Dim1);
            BigInteger d2 = ExactMath.ToExact28(p.Dim2);
            BigInteger d3 = ExactMath.ToExact28(p.Dim3);
            var key = new ExactKey(p.Id, d1, d2, d3);
            if (!reportedPackedSupply.ContainsKey(key))
            {
                collector.Add(
                    ViolationKind.UnknownItem,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Placed item id={p.Id} ({p.Dim1}x{p.Dim2}x{p.Dim3}) has no positive reported packedPerSpec entry."));
                continue;
            }

            // Exclude invalid dimension permutations from orientation matching (already flagged by ValidateGeometryAndPermutations)
            // so malformed outputs cannot blow up the bipartite max-flow matrix beyond the 6 legal permutations.
            BigInteger px = ExactMath.ToExact28(p.PackDimX);
            BigInteger py = ExactMath.ToExact28(p.PackDimY);
            BigInteger pz = ExactMath.ToExact28(p.PackDimZ);
            BigInteger od1 = d1, od2 = d2, od3 = d3;
            BigInteger pd1 = px, pd2 = py, pd3 = pz;
            ExactMath.SortThree(ref od1, ref od2, ref od3);
            ExactMath.SortThree(ref pd1, ref pd2, ref pd3);
            if (od1 != pd1 || od2 != pd2 || od3 != pd3)
            {
                continue;
            }

            if (!placementsByKey.TryGetValue(key, out var list))
            {
                list = new List<(BigInteger, BigInteger, BigInteger)>();
                placementsByKey[key] = list;
            }
            list.Add((px, py, pz));
        }

        foreach (var kv in reportedPackedSupply)
        {
            int expectedCount = 0;
            foreach (int c in kv.Value.Values)
            {
                expectedCount += c;
            }

            if (!placementsByKey.TryGetValue(kv.Key, out var actualList))
            {
                collector.Add(
                    ViolationKind.SpecAccountingMismatch,
                    $"Missing {expectedCount} valid placement(s) for item id={kv.Key.Id} ({ExactMath.FormatExactDecimal28(kv.Key.D1)}x{ExactMath.FormatExactDecimal28(kv.Key.D2)}x{ExactMath.FormatExactDecimal28(kv.Key.D3)}).");
                continue;
            }

            if (actualList.Count != expectedCount)
            {
                collector.Add(
                    ViolationKind.SpecAccountingMismatch,
                    $"Placement count mismatch for item id={kv.Key.Id}: matched {actualList.Count} vs. reported packedPerSpec {expectedCount}.");
            }

            ValidateOrientationSupplyMatching(kv.Key, actualList, kv.Value, collector);
        }

        // Adapter parity check (for unconstrained cases where adapter is run)
        if (adapterResult != null)
        {
            ValidateAdapterParity(in orderCase, packSummary, placements, packedPerSpec, adapterResult, collector);
        }

        return collector.ToSummary();
    }

    public static EngineValidationSummary ValidateReferenceResult(
        in OrderCase orderCase,
        AlgorithmPackingResult refResult)
    {
        var collector = new ViolationCollector();

        if (refResult.PackedItems == null || refResult.UnpackedItems == null)
        {
            collector.Add(ViolationKind.SummaryMismatch, "Reference result PackedItems or UnpackedItems list is null.");
            return collector.ToSummary();
        }

        var placements = new PackedItemPlacement[refResult.PackedItems.Count];
        for (int i = 0; i < refResult.PackedItems.Count; i++)
        {
            Item? item = refResult.PackedItems[i];
            if (item == null)
            {
                collector.Add(ViolationKind.UnknownItem, $"Reference PackedItems[{i}] is null.");
                continue;
            }
            if (item.Quantity != 1)
            {
                collector.Add(ViolationKind.SpecAccountingMismatch, $"Reference PackedItems[{i}] (id={item.ID}) has Quantity={item.Quantity} (expected 1).");
            }
            placements[i] = new PackedItemPlacement(
                item.ID, item.Dim1, item.Dim2, item.Dim3,
                item.CoordX, item.CoordY, item.CoordZ,
                item.PackDimX, item.PackDimY, item.PackDimZ);
        }

        // Build requested supply per exact (Id, D1, D2, D3)
        var requestedByKey = new Dictionary<ExactKey, int>();
        var maskCapsByKey = new Dictionary<ExactKey, Dictionary<ItemOrientations, int>>();
        foreach (PackingItemSpec spec in orderCase.Items)
        {
            var key = new ExactKey(spec.Id, ExactMath.ToExact28(spec.Dim1), ExactMath.ToExact28(spec.Dim2), ExactMath.ToExact28(spec.Dim3));
            requestedByKey[key] = requestedByKey.TryGetValue(key, out int cur) ? cur + spec.Quantity : spec.Quantity;

            ItemOrientations normMask = spec.AllowedOrientations & ItemOrientations.All;
            if (!maskCapsByKey.TryGetValue(key, out var masks))
            {
                masks = new Dictionary<ItemOrientations, int>();
                maskCapsByKey[key] = masks;
            }
            masks[normMask] = masks.TryGetValue(normMask, out int mCur) ? mCur + spec.Quantity : spec.Quantity;
        }

        // Exact geometry + bounds + non-overlap + permutation check
        ValidateGeometryAndPermutations(orderCase.Container, placements, collector);

        // Reconcile packed items
        var packedCountByKey = new Dictionary<ExactKey, int>();
        var infoRefPlacementsByKey = new Dictionary<ExactKey, List<(BigInteger, BigInteger, BigInteger)>>();
        for (int i = 0; i < placements.Length; i++)
        {
            ref readonly PackedItemPlacement p = ref placements[i];
            var key = new ExactKey(p.Id, ExactMath.ToExact28(p.Dim1), ExactMath.ToExact28(p.Dim2), ExactMath.ToExact28(p.Dim3));
            if (!requestedByKey.ContainsKey(key))
            {
                collector.Add(ViolationKind.UnknownItem, $"Reference placed unknown item id={p.Id} ({p.Dim1}x{p.Dim2}x{p.Dim3}).");
                continue;
            }

            packedCountByKey[key] = packedCountByKey.TryGetValue(key, out int cur) ? cur + 1 : 1;
            if (orderCase.HasOrientationConstraints)
            {
                if (!infoRefPlacementsByKey.TryGetValue(key, out var list))
                {
                    list = new List<(BigInteger, BigInteger, BigInteger)>();
                    infoRefPlacementsByKey[key] = list;
                }
                list.Add((ExactMath.ToExact28(p.PackDimX), ExactMath.ToExact28(p.PackDimY), ExactMath.ToExact28(p.PackDimZ)));
            }
        }

        // Reconcile unpacked items (use long accumulators to prevent int32 overflow)
        var unpackedCountByKey = new Dictionary<ExactKey, long>();
        long unpackedUnitsTotal = 0;
        for (int i = 0; i < refResult.UnpackedItems.Count; i++)
        {
            Item? u = refResult.UnpackedItems[i];
            if (u == null)
            {
                collector.Add(ViolationKind.UnknownItem, $"Reference UnpackedItems[{i}] is null.");
                continue;
            }
            if (u.Quantity < 1)
            {
                collector.Add(ViolationKind.UnpackedSupplyMismatch, $"Reference UnpackedItems[{i}] (id={u.ID}) has non-positive Quantity={u.Quantity}.");
                continue;
            }
            unpackedUnitsTotal += u.Quantity;
            var key = new ExactKey(u.ID, ExactMath.ToExact28(u.Dim1), ExactMath.ToExact28(u.Dim2), ExactMath.ToExact28(u.Dim3));
            if (!requestedByKey.ContainsKey(key))
            {
                collector.Add(
                    ViolationKind.UnknownItem,
                    string.Create(CultureInfo.InvariantCulture, $"Reference unpacked unknown item id={u.ID} ({u.Dim1}x{u.Dim2}x{u.Dim3})."));
                continue;
            }
            unpackedCountByKey[key] = unpackedCountByKey.TryGetValue(key, out long cur) ? cur + u.Quantity : u.Quantity;
        }

        foreach (var kv in requestedByKey)
        {
            int packed = packedCountByKey.TryGetValue(kv.Key, out int pc) ? pc : 0;
            long unpacked = unpackedCountByKey.TryGetValue(kv.Key, out long uc) ? uc : 0;

            if (packed > kv.Value)
            {
                collector.Add(ViolationKind.OverPackedSupply, $"Reference over-packed item id={kv.Key.Id}: packed {packed} > requested {kv.Value}.");
            }
            else if ((long)packed + unpacked != kv.Value)
            {
                collector.Add(
                    ViolationKind.UnpackedSupplyMismatch,
                    $"Reference supply mismatch for item id={kv.Key.Id}: packed({packed}) + unpacked({unpacked}) != requested({kv.Value}).");
            }
        }

        bool expectedComplete = unpackedUnitsTotal == 0;
        if (refResult.IsCompletePack != expectedComplete)
        {
            collector.Add(
                ViolationKind.SummaryMismatch,
                $"Reference IsCompletePack ({refResult.IsCompletePack}) inconsistent with unpacked unit count ({unpackedUnitsTotal}).");
        }

        // Compute purely informational orientation violations when input had constraints
        int infoOrientViolations = 0;
        if (orderCase.HasOrientationConstraints)
        {
            foreach (var kv in infoRefPlacementsByKey)
            {
                var masks = maskCapsByKey[kv.Key];
                int matched = ComputeMaxFlowForOrientationGroup(kv.Key, kv.Value, masks);
                if (matched < kv.Value.Count)
                {
                    infoOrientViolations += kv.Value.Count - matched;
                }
            }
        }

        return collector.ToSummary(infoOrientViolations);
    }

    internal static int CountOverlapsBruteForceExact(ReadOnlySpan<PackedItemPlacement> placements)
    {
        int n = placements.Length;
        var boxes = new ExactBox[n];
        for (int i = 0; i < n; i++)
        {
            ref readonly PackedItemPlacement p = ref placements[i];
            BigInteger minX = ExactMath.ToExact28(p.CoordX);
            BigInteger minY = ExactMath.ToExact28(p.CoordY);
            BigInteger minZ = ExactMath.ToExact28(p.CoordZ);
            BigInteger sx = ExactMath.ToExact28(p.PackDimX);
            BigInteger sy = ExactMath.ToExact28(p.PackDimY);
            BigInteger sz = ExactMath.ToExact28(p.PackDimZ);
            boxes[i] = new ExactBox(
                i, p.Id,
                ExactMath.ToExact28(p.Dim1), ExactMath.ToExact28(p.Dim2), ExactMath.ToExact28(p.Dim3),
                minX, minX + sx, minY, minY + sy, minZ, minZ + sz,
                sx, sy, sz);
        }

        int count = 0;
        for (int i = 0; i < n; i++)
        {
            ref readonly ExactBox a = ref boxes[i];
            for (int j = i + 1; j < n; j++)
            {
                ref readonly ExactBox b = ref boxes[j];
                if (a.MinX < b.MaxX && b.MinX < a.MaxX &&
                    a.MinY < b.MaxY && b.MinY < a.MaxY &&
                    a.MinZ < b.MaxZ && b.MinZ < a.MaxZ)
                {
                    count++;
                }
            }
        }
        return count;
    }

    internal static int CountOverlapsSweepAndPruneExact(
        in PackingContainerSpec container,
        ReadOnlySpan<PackedItemPlacement> placements,
        Action<int, int, int, int>? onOverlap = null)
    {
        int n = placements.Length;
        if (n < 2)
        {
            return 0;
        }

        var boxes = new ExactBox[n];
        BigInteger sumX = BigInteger.Zero;
        BigInteger sumY = BigInteger.Zero;
        BigInteger sumZ = BigInteger.Zero;

        for (int i = 0; i < n; i++)
        {
            ref readonly PackedItemPlacement p = ref placements[i];
            BigInteger minX = ExactMath.ToExact28(p.CoordX);
            BigInteger minY = ExactMath.ToExact28(p.CoordY);
            BigInteger minZ = ExactMath.ToExact28(p.CoordZ);
            BigInteger sx = ExactMath.ToExact28(p.PackDimX);
            BigInteger sy = ExactMath.ToExact28(p.PackDimY);
            BigInteger sz = ExactMath.ToExact28(p.PackDimZ);
            sumX += sx;
            sumY += sy;
            sumZ += sz;
            boxes[i] = new ExactBox(
                i, p.Id,
                ExactMath.ToExact28(p.Dim1), ExactMath.ToExact28(p.Dim2), ExactMath.ToExact28(p.Dim3),
                minX, minX + sx, minY, minY + sy, minZ, minZ + sz,
                sx, sy, sz);
        }

        BigInteger cL = ExactMath.ToExact28(container.Length);
        BigInteger cH = ExactMath.ToExact28(container.Height);
        BigInteger cW = ExactMath.ToExact28(container.Width);
        int axis = ChooseBestSweepAxis(sumX, cL, sumY, cH, sumZ, cW);

        return DetectOverlapsSweepAndPrune(boxes, axis, onOverlap);
    }

    private static BigInteger ValidateGeometryAndPermutations(
        in PackingContainerSpec container,
        ReadOnlySpan<PackedItemPlacement> placements,
        ViolationCollector collector)
    {
        BigInteger cL = ExactMath.ToExact28(container.Length);
        BigInteger cH = ExactMath.ToExact28(container.Height);
        BigInteger cW = ExactMath.ToExact28(container.Width);
        BigInteger containerVol84 = cL * cH * cW;
        BigInteger packedVol84 = BigInteger.Zero;

        int n = placements.Length;
        var boxes = new ExactBox[n];
        BigInteger sumX = BigInteger.Zero;
        BigInteger sumY = BigInteger.Zero;
        BigInteger sumZ = BigInteger.Zero;

        for (int i = 0; i < n; i++)
        {
            ref readonly PackedItemPlacement p = ref placements[i];
            BigInteger d1 = ExactMath.ToExact28(p.Dim1);
            BigInteger d2 = ExactMath.ToExact28(p.Dim2);
            BigInteger d3 = ExactMath.ToExact28(p.Dim3);
            BigInteger minX = ExactMath.ToExact28(p.CoordX);
            BigInteger minY = ExactMath.ToExact28(p.CoordY);
            BigInteger minZ = ExactMath.ToExact28(p.CoordZ);
            BigInteger sx = ExactMath.ToExact28(p.PackDimX);
            BigInteger sy = ExactMath.ToExact28(p.PackDimY);
            BigInteger sz = ExactMath.ToExact28(p.PackDimZ);

            BigInteger maxX = minX + sx;
            BigInteger maxY = minY + sy;
            BigInteger maxZ = minZ + sz;

            sumX += sx;
            sumY += sy;
            sumZ += sz;
            packedVol84 += d1 * d2 * d3;

            boxes[i] = new ExactBox(i, p.Id, d1, d2, d3, minX, maxX, minY, maxY, minZ, maxZ, sx, sy, sz);

            if (sx.Sign <= 0 || sy.Sign <= 0 || sz.Sign <= 0)
            {
                collector.Add(
                    ViolationKind.NonPositivePackedDimension,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Item id={p.Id} (idx={i}) has non-positive packed extent ({p.PackDimX}, {p.PackDimY}, {p.PackDimZ})."));
            }

            // Exact permutation check
            BigInteger od1 = d1, od2 = d2, od3 = d3;
            BigInteger pd1 = sx, pd2 = sy, pd3 = sz;
            ExactMath.SortThree(ref od1, ref od2, ref od3);
            ExactMath.SortThree(ref pd1, ref pd2, ref pd3);
            if (od1 != pd1 || od2 != pd2 || od3 != pd3)
            {
                collector.Add(
                    ViolationKind.InvalidDimensionPermutation,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Item id={p.Id} (idx={i}) packed dims ({p.PackDimX}, {p.PackDimY}, {p.PackDimZ}) are not an exact permutation of ({p.Dim1}, {p.Dim2}, {p.Dim3})."));
            }

            // Exact bounds: [0, Length] x [0, Height] x [0, Width]
            if (minX.Sign < 0 || minY.Sign < 0 || minZ.Sign < 0)
            {
                collector.Add(
                    ViolationKind.NegativeCoordinate,
                    $"Item id={p.Id} (idx={i}) has negative coordinate ({ExactMath.FormatExactDecimal28(minX)}, {ExactMath.FormatExactDecimal28(minY)}, {ExactMath.FormatExactDecimal28(minZ)}).");
            }

            if (maxX > cL)
            {
                collector.Add(
                    ViolationKind.OutOfBounds,
                    $"Item id={p.Id} (idx={i}) X overflow: {ExactMath.FormatExactDecimal28(maxX)} > {ExactMath.FormatExactDecimal28(cL)}.");
            }
            if (maxY > cH)
            {
                collector.Add(
                    ViolationKind.OutOfBounds,
                    $"Item id={p.Id} (idx={i}) Y overflow: {ExactMath.FormatExactDecimal28(maxY)} > {ExactMath.FormatExactDecimal28(cH)}.");
            }
            if (maxZ > cW)
            {
                collector.Add(
                    ViolationKind.OutOfBounds,
                    $"Item id={p.Id} (idx={i}) Z overflow: {ExactMath.FormatExactDecimal28(maxZ)} > {ExactMath.FormatExactDecimal28(cW)}.");
            }
        }

        if (packedVol84 > containerVol84)
        {
            collector.Add(
                ViolationKind.VolumeExceedsContainer,
                $"Sum of packed item volumes ({ExactMath.FormatExactVolume84(packedVol84)}) exceeds container volume ({ExactMath.FormatExactVolume84(containerVol84)}).");
        }

        if (n <= 64)
        {
            for (int i = 0; i < n; i++)
            {
                ref readonly ExactBox a = ref boxes[i];
                for (int j = i + 1; j < n; j++)
                {
                    ref readonly ExactBox b = ref boxes[j];
                    if (a.MinX < b.MaxX && b.MinX < a.MaxX &&
                        a.MinY < b.MaxY && b.MinY < a.MaxY &&
                        a.MinZ < b.MaxZ && b.MinZ < a.MaxZ)
                    {
                        int ia = i;
                        int jb = j;
                        collector.AddOverlapLazy(() => FormatOverlap(in boxes[ia], in boxes[jb]));
                    }
                }
            }
        }
        else
        {
            int axis = ChooseBestSweepAxis(sumX, cL, sumY, cH, sumZ, cW);
            DetectOverlapsSweepAndPrune(boxes, axis, (i, j, _, _) =>
            {
                collector.AddOverlapLazy(() => FormatOverlap(in boxes[i], in boxes[j]));
            });
        }

        return packedVol84;
    }

    private static string FormatOverlap(in ExactBox a, in ExactBox b)
    {
        return $"Items {a.Id} (idx={a.Index}) and {b.Id} (idx={b.Index}) overlap: " +
               $"A=({ExactMath.FormatExactDecimal28(a.MinX)},{ExactMath.FormatExactDecimal28(a.MinY)},{ExactMath.FormatExactDecimal28(a.MinZ)} + " +
               $"{ExactMath.FormatExactDecimal28(a.SizeX)}x{ExactMath.FormatExactDecimal28(a.SizeY)}x{ExactMath.FormatExactDecimal28(a.SizeZ)}) vs " +
               $"B=({ExactMath.FormatExactDecimal28(b.MinX)},{ExactMath.FormatExactDecimal28(b.MinY)},{ExactMath.FormatExactDecimal28(b.MinZ)} + " +
               $"{ExactMath.FormatExactDecimal28(b.SizeX)}x{ExactMath.FormatExactDecimal28(b.SizeY)}x{ExactMath.FormatExactDecimal28(b.SizeZ)}).";
    }

    private static int ChooseBestSweepAxis(
        BigInteger sumX, BigInteger cL,
        BigInteger sumY, BigInteger cH,
        BigInteger sumZ, BigInteger cW)
    {
        // Compare sumX/cL vs sumY/cH vs sumZ/cW using exact cross-multiplication (no floating point!)
        int best = 0;
        BigInteger bestSum = sumX;
        BigInteger bestDim = cL.Sign > 0 ? cL : BigInteger.One;

        BigInteger dimY = cH.Sign > 0 ? cH : BigInteger.One;
        if (sumY * bestDim < bestSum * dimY)
        {
            best = 1;
            bestSum = sumY;
            bestDim = dimY;
        }

        BigInteger dimZ = cW.Sign > 0 ? cW : BigInteger.One;
        if (sumZ * bestDim < bestSum * dimZ)
        {
            best = 2;
        }

        return best;
    }

    private static int DetectOverlapsSweepAndPrune(
        ExactBox[] boxes,
        int axis,
        Action<int, int, int, int>? onOverlap)
    {
        int n = boxes.Length;
        int[] order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;

        Array.Sort(order, (ia, ib) =>
        {
            BigInteger aMin = axis == 0 ? boxes[ia].MinX : axis == 1 ? boxes[ia].MinY : boxes[ia].MinZ;
            BigInteger bMin = axis == 0 ? boxes[ib].MinX : axis == 1 ? boxes[ib].MinY : boxes[ib].MinZ;
            int cmp = aMin.CompareTo(bMin);
            if (cmp != 0) return cmp;
            return ia.CompareTo(ib);
        });

        int overlaps = 0;
        for (int oi = 0; oi < n; oi++)
        {
            int ia = order[oi];
            ref readonly ExactBox a = ref boxes[ia];
            BigInteger aMax = axis == 0 ? a.MaxX : axis == 1 ? a.MaxY : a.MaxZ;

            for (int oj = oi + 1; oj < n; oj++)
            {
                int ib = order[oj];
                ref readonly ExactBox b = ref boxes[ib];
                BigInteger bMin = axis == 0 ? b.MinX : axis == 1 ? b.MinY : b.MinZ;

                // Because order is sorted by Min along sweep axis and intervals are half-open,
                // once bMin >= aMax no later box can intersect a on the sweep axis.
                if (bMin >= aMax)
                {
                    break;
                }

                bool overlap;
                if (axis == 0)
                {
                    overlap = a.MinX < b.MaxX && a.MinY < b.MaxY && b.MinY < a.MaxY && a.MinZ < b.MaxZ && b.MinZ < a.MaxZ;
                }
                else if (axis == 1)
                {
                    overlap = a.MinY < b.MaxY && a.MinX < b.MaxX && b.MinX < a.MaxX && a.MinZ < b.MaxZ && b.MinZ < a.MaxZ;
                }
                else
                {
                    overlap = a.MinZ < b.MaxZ && a.MinX < b.MaxX && b.MinX < a.MaxX && a.MinY < b.MaxY && b.MinY < a.MaxY;
                }

                if (overlap)
                {
                    overlaps++;
                    onOverlap?.Invoke(ia, ib, a.Id, b.Id);
                }
            }
        }

        return overlaps;
    }

    private static void ValidateOrientationSupplyMatching(
        ExactKey key,
        List<(BigInteger PX, BigInteger PY, BigInteger PZ)> placedList,
        Dictionary<ItemOrientations, int> maskCapacities,
        ViolationCollector collector)
    {
        if (maskCapacities.Count == 1)
        {
            ItemOrientations onlyMask = maskCapacities.Keys.First();
            foreach (var p in placedList)
            {
                if (!ExactMath.IsOrientationAllowedExact(key.D1, key.D2, key.D3, p.PX, p.PY, p.PZ, onlyMask))
                {
                    collector.Add(
                        onlyMask == ItemOrientations.None ? ViolationKind.NoneOrientationPlaced : ViolationKind.DisallowedOrientation,
                        $"Item id={key.Id} placed with orientation ({ExactMath.FormatExactDecimal28(p.PX)}, {ExactMath.FormatExactDecimal28(p.PY)}, {ExactMath.FormatExactDecimal28(p.PZ)}) which violates AllowedOrientations={onlyMask}.");
                }
            }
            return;
        }

        int maxFlow = ComputeMaxFlowForOrientationGroup(key, placedList, maskCapacities);
        if (maxFlow < placedList.Count)
        {
            collector.Add(
                ViolationKind.DisallowedOrientation,
                $"Item id={key.Id} placements violate reported mixed AllowedOrientations capacities (matched {maxFlow} of {placedList.Count}).");
        }
    }

    private static int ComputeMaxFlowForOrientationGroup(
        ExactKey key,
        List<(BigInteger PX, BigInteger PY, BigInteger PZ)> placedList,
        Dictionary<ItemOrientations, int> maskCapacities)
    {
        var placedCounts = new Dictionary<ExactTriple, int>();
        foreach (var p in placedList)
        {
            var t = new ExactTriple(p.PX, p.PY, p.PZ);
            placedCounts[t] = placedCounts.TryGetValue(t, out int c) ? c + 1 : 1;
        }

        var leftNodes = placedCounts.ToArray();
        var rightNodes = maskCapacities.ToArray();

        int source = 0;
        int leftStart = 1;
        int rightStart = leftStart + leftNodes.Length;
        int sink = rightStart + rightNodes.Length;
        int nodeCount = sink + 1;

        var cap = new int[nodeCount, nodeCount];
        for (int i = 0; i < leftNodes.Length; i++)
        {
            cap[source, leftStart + i] = leftNodes[i].Value;
            ExactTriple dims = leftNodes[i].Key;
            for (int j = 0; j < rightNodes.Length; j++)
            {
                if (ExactMath.IsOrientationAllowedExact(key.D1, key.D2, key.D3, dims.X, dims.Y, dims.Z, rightNodes[j].Key))
                {
                    cap[leftStart + i, rightStart + j] = leftNodes[i].Value;
                }
            }
        }

        for (int j = 0; j < rightNodes.Length; j++)
        {
            cap[rightStart + j, sink] = rightNodes[j].Value;
        }

        return EdmondsKarpMaxFlow(cap, nodeCount, source, sink);
    }

    private static int EdmondsKarpMaxFlow(int[,] cap, int nodeCount, int source, int sink)
    {
        int totalFlow = 0;
        var parent = new int[nodeCount];
        var queue = new Queue<int>(nodeCount);

        while (true)
        {
            Array.Fill(parent, -1);
            parent[source] = source;
            queue.Clear();
            queue.Enqueue(source);

            while (queue.Count > 0 && parent[sink] == -1)
            {
                int u = queue.Dequeue();
                for (int v = 0; v < nodeCount; v++)
                {
                    if (parent[v] == -1 && cap[u, v] > 0)
                    {
                        parent[v] = u;
                        queue.Enqueue(v);
                    }
                }
            }

            if (parent[sink] == -1)
            {
                break;
            }

            int push = int.MaxValue;
            for (int v = sink; v != source; v = parent[v])
            {
                int u = parent[v];
                if (cap[u, v] < push)
                {
                    push = cap[u, v];
                }
            }

            for (int v = sink; v != source; v = parent[v])
            {
                int u = parent[v];
                cap[u, v] -= push;
                cap[v, u] += push;
            }

            totalFlow += push;
        }

        return totalFlow;
    }

    private static void ValidateAdapterParity(
        in OrderCase orderCase,
        FastPackSummary packSummary,
        ReadOnlySpan<PackedItemPlacement> packPlacements,
        ReadOnlySpan<int> packedPerSpec,
        AlgorithmPackingResult adapterResult,
        ViolationCollector collector)
    {
        if (adapterResult.IsCompletePack != packSummary.IsCompletePack)
        {
            collector.Add(
                ViolationKind.AdapterParityMismatch,
                $"Adapter IsCompletePack ({adapterResult.IsCompletePack}) != Pack ({packSummary.IsCompletePack}).");
        }

        if (adapterResult.PercentContainerVolumePacked != packSummary.PercentContainerVolumePacked)
        {
            collector.Add(
                ViolationKind.AdapterParityMismatch,
                string.Create(CultureInfo.InvariantCulture,
                    $"Adapter PercentContainerVolumePacked ({adapterResult.PercentContainerVolumePacked}) != Pack ({packSummary.PercentContainerVolumePacked})."));
        }

        if (adapterResult.PercentItemVolumePacked != packSummary.PercentItemVolumePacked)
        {
            collector.Add(
                ViolationKind.AdapterParityMismatch,
                string.Create(CultureInfo.InvariantCulture,
                    $"Adapter PercentItemVolumePacked ({adapterResult.PercentItemVolumePacked}) != Pack ({packSummary.PercentItemVolumePacked})."));
        }

        if (adapterResult.PackedItems.Count != packPlacements.Length)
        {
            collector.Add(
                ViolationKind.AdapterParityMismatch,
                $"Adapter PackedItems.Count ({adapterResult.PackedItems.Count}) != Pack ({packPlacements.Length}).");
            return;
        }

        if (adapterResult.UnpackedItems.Count != packSummary.UnpackedCount)
        {
            collector.Add(
                ViolationKind.AdapterParityMismatch,
                $"Adapter UnpackedItems.Count ({adapterResult.UnpackedItems.Count}) != Pack UnpackedCount ({packSummary.UnpackedCount}).");
        }

        var packMultiset = new Dictionary<LayoutComparer.ExactPlacementKey, int>();
        for (int i = 0; i < packPlacements.Length; i++)
        {
            var key = LayoutComparer.ToExactPlacementKey(in packPlacements[i]);
            packMultiset[key] = packMultiset.TryGetValue(key, out int c) ? c + 1 : 1;
        }

        for (int i = 0; i < adapterResult.PackedItems.Count; i++)
        {
            Item item = adapterResult.PackedItems[i];
            if (!item.IsPacked || item.Quantity != 1)
            {
                collector.Add(
                    ViolationKind.AdapterParityMismatch,
                    $"Adapter PackedItems[{i}] (id={item.ID}) has IsPacked={item.IsPacked}, Quantity={item.Quantity} (expected true, 1).");
                return;
            }
            var p = new PackedItemPlacement(
                item.ID, item.Dim1, item.Dim2, item.Dim3,
                item.CoordX, item.CoordY, item.CoordZ,
                item.PackDimX, item.PackDimY, item.PackDimZ);
            var key = LayoutComparer.ToExactPlacementKey(in p);
            if (!packMultiset.TryGetValue(key, out int remaining) || remaining <= 0)
            {
                collector.Add(
                    ViolationKind.AdapterParityMismatch,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Adapter placement id={item.ID} at ({item.CoordX},{item.CoordY},{item.CoordZ}) does not match FastEbAfitPacker.Pack output."));
                return;
            }
            packMultiset[key] = remaining - 1;
        }

        // Reconcile Adapter unpacked items against expected remaining supply from packedPerSpec
        if (packedPerSpec.Length == orderCase.Items.Count)
        {
            var expectedUnpacked = new Dictionary<ExactKey, long>();
            for (int i = 0; i < orderCase.Items.Count; i++)
            {
                PackingItemSpec s = orderCase.Items[i];
                int rem = s.Quantity - packedPerSpec[i];
                if (rem > 0)
                {
                    var key = new ExactKey(s.Id, ExactMath.ToExact28(s.Dim1), ExactMath.ToExact28(s.Dim2), ExactMath.ToExact28(s.Dim3));
                    expectedUnpacked[key] = expectedUnpacked.TryGetValue(key, out long cur) ? cur + rem : rem;
                }
            }

            for (int i = 0; i < adapterResult.UnpackedItems.Count; i++)
            {
                Item u = adapterResult.UnpackedItems[i];
                if (u.IsPacked || u.Quantity != 1)
                {
                    collector.Add(
                        ViolationKind.AdapterParityMismatch,
                        $"Adapter UnpackedItems[{i}] (id={u.ID}) has IsPacked={u.IsPacked}, Quantity={u.Quantity} (expected false, 1).");
                    return;
                }
                var key = new ExactKey(u.ID, ExactMath.ToExact28(u.Dim1), ExactMath.ToExact28(u.Dim2), ExactMath.ToExact28(u.Dim3));
                if (!expectedUnpacked.TryGetValue(key, out long rem) || rem <= 0)
                {
                    collector.Add(
                        ViolationKind.AdapterParityMismatch,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Adapter unpacked item id={u.ID} ({u.Dim1}x{u.Dim2}x{u.Dim3}) does not match expected remaining supply."));
                    return;
                }
                expectedUnpacked[key] = rem - 1;
            }

            foreach (var kv in expectedUnpacked)
            {
                if (kv.Value != 0)
                {
                    collector.Add(
                        ViolationKind.AdapterParityMismatch,
                        $"Adapter unpacked items missing {kv.Value} unit(s) of id={kv.Key.Id}.");
                    return;
                }
            }
        }
    }
}
