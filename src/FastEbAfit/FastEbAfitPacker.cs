#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace FastEbAfit;

/// <summary>
/// High-performance, zero-allocation 3D EB-AFIT bin packing engine.
/// </summary>
public static class FastEbAfitPacker
{
    private const long MaxScaledDimBound = 1_000_000_000_000L; // 10^12 -> leaves >10^6x headroom in Int64 for layer eval sums

    /// <summary>
    /// Zero-allocation packing entry point writing placements into a caller-provided span.
    /// <paramref name="destinationPlacements"/> must have capacity at least equal to the number of packed items
    /// (passing a buffer of length &gt;= sum of positive item quantities is always safe).
    /// </summary>
    public static FastPackSummary Pack(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        Span<PackedItemPlacement> destinationPlacements,
        out int writtenPlacements)
    {
        return PackCore(in container, items, destinationPlacements, Span<int>.Empty, writePlacements: true, out writtenPlacements);
    }

    /// <summary>
    /// Zero-allocation packing entry point that also records how many units were packed for each input item specification.
    /// </summary>
    /// <param name="container">Target container dimensions.</param>
    /// <param name="items">Input item specifications.</param>
    /// <param name="destinationPlacements">Destination buffer receiving packed 3D placements.</param>
    /// <param name="packedCountPerInputSpec">Buffer of length &gt;= <paramref name="items"/> length (or empty) receiving packed counts per input index.</param>
    /// <param name="writtenPlacements">Number of placements written to <paramref name="destinationPlacements"/>.</param>
    public static FastPackSummary Pack(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedCountPerInputSpec,
        out int writtenPlacements)
    {
        if (!packedCountPerInputSpec.IsEmpty)
        {
            if (packedCountPerInputSpec.Length < items.Length)
            {
                throw new ArgumentException("packedCountPerInputSpec span must be at least as long as items.", nameof(packedCountPerInputSpec));
            }
            packedCountPerInputSpec.Slice(0, items.Length).Clear();
        }

        return PackCore(in container, items, destinationPlacements, packedCountPerInputSpec, writePlacements: true, out writtenPlacements);
    }

    /// <summary>
    /// Computes packing counts and volume utilization without materializing per-item placement coordinates.
    /// Useful for fast container selection before building final 3D coordinates.
    /// </summary>
    public static FastPackSummary PackCountOnly(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items)
    {
        return PackCore(in container, items, Span<PackedItemPlacement>.Empty, Span<int>.Empty, writePlacements: false, out _);
    }

    /// <summary>
    /// Convenience overload that packs a list of item specifications and returns packed placements and unpacked remainders.
    /// </summary>
    public static PackResult Pack(
        in PackingContainerSpec container,
        IReadOnlyList<PackingItemSpec> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        int specCount = items.Count;
        PackingItemSpec[]? rentedSpecs = null;
        int[]? rentedPackedPerSpec = null;
        PackedItemPlacement[]? rentedPlacements = null;

        try
        {
            Span<PackingItemSpec> specs = specCount <= 32
                ? stackalloc PackingItemSpec[specCount]
                : (rentedSpecs = ArrayPool<PackingItemSpec>.Shared.Rent(specCount)).AsSpan(0, specCount);

            Span<int> packedPerSpec = specCount <= 32
                ? stackalloc int[specCount]
                : (rentedPackedPerSpec = ArrayPool<int>.Shared.Rent(specCount)).AsSpan(0, specCount);
            if (specCount > 32)
            {
                packedPerSpec.Clear();
            }

            int totalExpanded = 0;
            for (int i = 0; i < specCount; i++)
            {
                var item = items[i];
                specs[i] = item;
                if (item.Quantity > 0)
                {
                    totalExpanded = checked(totalExpanded + item.Quantity);
                }
            }

            Span<PackedItemPlacement> placements = totalExpanded <= 32
                ? stackalloc PackedItemPlacement[totalExpanded]
                : (rentedPlacements = ArrayPool<PackedItemPlacement>.Shared.Rent(totalExpanded)).AsSpan(0, totalExpanded);

            var summary = PackCore(in container, specs, placements, packedPerSpec, writePlacements: true, out int written);

            var packedList = new List<PackedItemPlacement>(written);
            for (int i = 0; i < written; i++)
            {
                packedList.Add(placements[i]);
            }

            var unpackedList = new List<PackingItemSpec>(Math.Max(0, summary.UnpackedCount));
            for (int i = 0; i < specCount; i++)
            {
                var orig = specs[i];
                if (orig.Quantity <= 0)
                {
                    continue;
                }

                int remaining = orig.Quantity - packedPerSpec[i];
                for (int r = 0; r < remaining; r++)
                {
                    unpackedList.Add(orig with { Quantity = 1 });
                }
            }

            return new PackResult(summary, packedList, unpackedList);
        }
        finally
        {
            if (rentedPlacements != null) ArrayPool<PackedItemPlacement>.Shared.Return(rentedPlacements);
            if (rentedPackedPerSpec != null) ArrayPool<int>.Shared.Return(rentedPackedPerSpec);
            if (rentedSpecs != null) ArrayPool<PackingItemSpec>.Shared.Return(rentedSpecs);
        }
    }
    private static FastPackSummary PackCore(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements)
    {
        writtenPlacements = 0;

        decimal containerVol = container.Length > 0m && container.Width > 0m && container.Height > 0m
            ? container.Length * container.Width * container.Height
            : 0m;

        int totalItemCount = 0;
        int totalValidCount = 0;
        decimal totalItemVol = 0m;
        decimal maxDim = Math.Max(container.Length, Math.Max(container.Width, container.Height));
        bool anyInvalidItem = false;
        bool allFreeRotation = true;

        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var spec = ref items[i];
            if (spec.Quantity <= 0)
            {
                continue;
            }

            totalItemCount = checked(totalItemCount + spec.Quantity);
            if (spec.Dim1 <= 0m || spec.Dim2 <= 0m || spec.Dim3 <= 0m)
            {
                anyInvalidItem = true;
                continue;
            }

            totalItemVol += (spec.Dim1 * spec.Dim2 * spec.Dim3) * spec.Quantity;

            ItemOrientations allowed = OrientationMath.Normalize(spec.AllowedOrientations);
            if (allowed == ItemOrientations.None)
            {
                anyInvalidItem = true;
                continue;
            }

            if (allowed != ItemOrientations.All)
            {
                allFreeRotation = false;
            }

            totalValidCount = checked(totalValidCount + spec.Quantity);
            decimal specMax = Math.Max(spec.Dim1, Math.Max(spec.Dim2, spec.Dim3));
            if (specMax > maxDim)
            {
                maxDim = specMax;
            }
        }

        if (totalItemCount == 0)
        {
            return new FastPackSummary(
                IsCompletePack: true,
                TotalItemCount: 0,
                PackedCount: 0,
                UnpackedCount: 0,
                PackedVolume: 0m,
                ContainerVolume: containerVol,
                TotalItemVolume: 0m,
                PercentContainerVolumePacked: 0m,
                PercentItemVolumePacked: 0m);
        }

        if (containerVol <= 0m || totalValidCount == 0)
        {
            return new FastPackSummary(
                IsCompletePack: false,
                TotalItemCount: totalItemCount,
                PackedCount: 0,
                UnpackedCount: totalItemCount,
                PackedVolume: 0m,
                ContainerVolume: containerVol,
                TotalItemVolume: totalItemVol,
                PercentContainerVolumePacked: 0m,
                PercentItemVolumePacked: 0m);
        }

        // Fast-path 1: Single valid item fit check
        if (totalValidCount == 1)
        {
            return SolveSingleItem(
                in container,
                items,
                totalItemCount,
                containerVol,
                totalItemVol,
                anyInvalidItem,
                destinationPlacements,
                packedPerSpec,
                writePlacements,
                out writtenPlacements);
        }

        // Try exact scaled long arithmetic; fall back to decimal only if inputs cannot be scaled cleanly
        if (TryDetermineScale(in container, items, maxDim, out long scale))
        {
            return SolveScaled(
                in container,
                items,
                scale,
                totalItemCount,
                totalValidCount,
                containerVol,
                totalItemVol,
                anyInvalidItem,
                allFreeRotation,
                destinationPlacements,
                packedPerSpec,
                writePlacements,
                out writtenPlacements);
        }

        return SolveDecimalFallback(
            in container,
            items,
            totalItemCount,
            totalValidCount,
            containerVol,
            totalItemVol,
            anyInvalidItem,
            allFreeRotation,
            destinationPlacements,
            packedPerSpec,
            writePlacements,
            out writtenPlacements);
    }

    private static FastPackSummary SolveSingleItem(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        int totalItemCount,
        decimal containerVol,
        decimal totalItemVol,
        bool anyInvalidItem,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements)
    {
        writtenPlacements = 0;

        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var spec = ref items[i];
            if (spec.Quantity <= 0 || spec.Dim1 <= 0m || spec.Dim2 <= 0m || spec.Dim3 <= 0m)
            {
                continue;
            }

            ItemOrientations allowed = OrientationMath.Normalize(spec.AllowedOrientations);
            if (allowed == ItemOrientations.None)
            {
                continue;
            }

            if (OrientationMath.TryFindSingleFit(
                spec.Dim1, spec.Dim2, spec.Dim3,
                allowed,
                container.Length, container.Height, container.Width,
                out decimal px, out decimal py, out decimal pz))
            {
                if (writePlacements)
                {
                    if (destinationPlacements.Length < 1)
                    {
                        throw new ArgumentException("Destination span is smaller than packed item count.", nameof(destinationPlacements));
                    }

                    destinationPlacements[0] = new PackedItemPlacement(
                        spec.Id, spec.Dim1, spec.Dim2, spec.Dim3,
                        0m, 0m, 0m, px, py, pz);
                    writtenPlacements = 1;
                }

                if (!packedPerSpec.IsEmpty)
                {
                    packedPerSpec[i] = 1;
                }

                decimal packedVol = spec.Dim1 * spec.Dim2 * spec.Dim3;
                return BuildSummary(
                    isCompletePack: !anyInvalidItem,
                    totalItemCount: totalItemCount,
                    packedCount: 1,
                    packedVol: packedVol,
                    containerVol: containerVol,
                    totalItemVol: totalItemVol);
            }

            break;
        }

        return BuildSummary(
            isCompletePack: false,
            totalItemCount: totalItemCount,
            packedCount: 0,
            packedVol: 0m,
            containerVol: containerVol,
            totalItemVol: totalItemVol);
    }

    private static bool TryDetermineScale(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        decimal maxDim,
        out long scale)
    {
        ReadOnlySpan<long> candidateScales = [10_000L, 1_000_000L, 1_000L, 100L, 10L, 1L];
        foreach (long s in candidateScales)
        {
            if (maxDim * s > MaxScaledDimBound)
            {
                continue;
            }

            if (!IsExactScaled(container.Length, s) ||
                !IsExactScaled(container.Width, s) ||
                !IsExactScaled(container.Height, s))
            {
                continue;
            }

            bool allExact = true;
            for (int i = 0; i < items.Length; i++)
            {
                ref readonly var item = ref items[i];
                if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m ||
                    OrientationMath.Normalize(item.AllowedOrientations) == ItemOrientations.None)
                {
                    continue;
                }

                if (!IsExactScaled(item.Dim1, s) ||
                    !IsExactScaled(item.Dim2, s) ||
                    !IsExactScaled(item.Dim3, s))
                {
                    allExact = false;
                    break;
                }
            }

            if (allExact)
            {
                scale = s;
                return true;
            }
        }

        scale = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsExactScaled(decimal value, long scale)
    {
        decimal scaled = value * scale;
        return decimal.Truncate(scaled) == scaled;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static FastPackSummary BuildSummary(
        bool isCompletePack,
        int totalItemCount,
        int packedCount,
        decimal packedVol,
        decimal containerVol,
        decimal totalItemVol)
    {
        decimal pctContainer = containerVol > 0m ? Math.Round((packedVol / containerVol) * 100m, 2) : 0m;
        decimal pctItem = totalItemVol > 0m ? Math.Round((packedVol / totalItemVol) * 100m, 2) : 0m;

        return new FastPackSummary(
            IsCompletePack: isCompletePack,
            TotalItemCount: totalItemCount,
            PackedCount: packedCount,
            UnpackedCount: totalItemCount - packedCount,
            PackedVolume: packedVol,
            ContainerVolume: containerVol,
            TotalItemVolume: totalItemVol,
            PercentContainerVolumePacked: pctContainer,
            PercentItemVolumePacked: pctItem);
    }

    #region Scaled Int64 Engine

    private struct OrientEntryScaled
    {
        public long Dx, Dy, Dz;
        public byte OrigIdx;
    }

    [InlineArray(6)]
    private struct OrientArray6Scaled
    {
        private OrientEntryScaled _element0;
    }

    private struct UniqueTypeScaled
    {
        public long D1, D2, D3;
        public long MinDim, MidDim, MaxDim;
        public decimal OrigD1, OrigD2, OrigD3;
        public Int128 Volume;
        public int TotalCount;
        public int RemainingCount;
        public int RunStart;
        public int RunCount;
        public int CurrentRunOffset;
        public int CurrentRunRemaining;
        public byte AllowedMask;

        // Deduplicated orientations for AnalyzeBox (up to 6)
        public int OrientCount;
        public OrientArray6Scaled Orients;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void GetOrient(int idx, out long ox, out long oy, out long oz, out byte origIdx)
        {
            ref readonly var e = ref Orients[idx];
            ox = e.Dx;
            oy = e.Dy;
            oz = e.Dz;
            origIdx = e.OrigIdx;
        }

        public void InitOrientations()
        {
            OrientCount = 0;
            TryAddOrient(D1, D2, D3, 0);
            TryAddOrient(D1, D3, D2, 1);
            TryAddOrient(D2, D1, D3, 2);
            TryAddOrient(D2, D3, D1, 3);
            TryAddOrient(D3, D1, D2, 4);
            TryAddOrient(D3, D2, D1, 5);
        }

        public void InitOrientationsForVariant(int variant)
        {
            byte solverMask = OrientationMath.GetSolverOrigIdxMaskForVariant(variant, (ItemOrientations)AllowedMask);
            OrientCount = 0;
            if ((solverMask & (1 << 0)) != 0) TryAddOrient(D1, D2, D3, 0);
            if ((solverMask & (1 << 1)) != 0) TryAddOrient(D1, D3, D2, 1);
            if ((solverMask & (1 << 2)) != 0) TryAddOrient(D2, D1, D3, 2);
            if ((solverMask & (1 << 3)) != 0) TryAddOrient(D2, D3, D1, 3);
            if ((solverMask & (1 << 4)) != 0) TryAddOrient(D3, D1, D2, 4);
            if ((solverMask & (1 << 5)) != 0) TryAddOrient(D3, D2, D1, 5);
        }

        private void TryAddOrient(long x, long y, long z, byte origIdx)
        {
            for (int i = 0; i < OrientCount; i++)
            {
                ref readonly var e = ref Orients[i];
                if (e.Dx == x && e.Dy == y && e.Dz == z)
                {
                    return;
                }
            }

            Orients[OrientCount++] = new OrientEntryScaled { Dx = x, Dy = y, Dz = z, OrigIdx = origIdx };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void GetOriginalDims(byte origIdx, out decimal dx, out decimal dy, out decimal dz)
        {
            switch (origIdx)
            {
                case 0: dx = OrigD1; dy = OrigD2; dz = OrigD3; return;
                case 1: dx = OrigD1; dy = OrigD3; dz = OrigD2; return;
                case 2: dx = OrigD2; dy = OrigD1; dz = OrigD3; return;
                case 3: dx = OrigD2; dy = OrigD3; dz = OrigD1; return;
                case 4: dx = OrigD3; dy = OrigD1; dz = OrigD2; return;
                default: dx = OrigD3; dy = OrigD2; dz = OrigD1; return;
            }
        }
    }

    private struct IdRun
    {
        public int SpecIndex;
        public int UserId;
        public int Count;
    }

    private struct ScrapPadNodeScaled
    {
        public long CumX;
        public long CumZ;
        public int Pre;
        public int Post;
    }

    private struct CandidateLayerScaled
    {
        public long LayerDim;
        public long LayerEval;
    }

    private readonly struct HomogeneousOrientScaled
    {
        public readonly long Dx, Dy, Dz;
        public readonly byte OrigIdx;

        public HomogeneousOrientScaled(long dx, long dy, long dz, byte origIdx)
        {
            Dx = dx; Dy = dy; Dz = dz; OrigIdx = origIdx;
        }
    }

    private static FastPackSummary SolveScaled(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        long scale,
        int totalItemCount,
        int totalValidCount,
        decimal containerVol,
        decimal totalItemVol,
        bool anyInvalidItem,
        bool allFreeRotation,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements)
    {
        writtenPlacements = 0;

        long sL = (long)(container.Length * scale);
        long sW = (long)(container.Width * scale);
        long sH = (long)(container.Height * scale);

        int maxSpecs = items.Length;
        UniqueTypeScaled[]? rentedTypes = null;
        IdRun[]? rentedRuns = null;
        int[]? rentedHashBuckets = null;
        int[]? rentedSpecNextRun = null;
        int[]? rentedTypeLastRun = null;

        try
        {
            Span<UniqueTypeScaled> types = maxSpecs <= 32
                ? stackalloc UniqueTypeScaled[maxSpecs]
                : (rentedTypes = ArrayPool<UniqueTypeScaled>.Shared.Rent(maxSpecs)).AsSpan(0, maxSpecs);

            Span<IdRun> runsTemp = maxSpecs <= 32
                ? stackalloc IdRun[maxSpecs]
                : (rentedRuns = ArrayPool<IdRun>.Shared.Rent(maxSpecs)).AsSpan(0, maxSpecs);

            int hashSize = 1;
            int minHash = Math.Max(8, maxSpecs * 2);
            while (hashSize < minHash) hashSize <<= 1;

            Span<int> buckets = hashSize <= 64
                ? stackalloc int[hashSize]
                : (rentedHashBuckets = ArrayPool<int>.Shared.Rent(hashSize)).AsSpan(0, hashSize);
            buckets.Fill(-1);

            Span<int> specNextRun = maxSpecs <= 32
                ? stackalloc int[maxSpecs]
                : (rentedSpecNextRun = ArrayPool<int>.Shared.Rent(maxSpecs)).AsSpan(0, maxSpecs);
            specNextRun.Fill(-1);

            Span<int> typeLastRun = maxSpecs <= 32
                ? stackalloc int[maxSpecs]
                : (rentedTypeLastRun = ArrayPool<int>.Shared.Rent(maxSpecs)).AsSpan(0, maxSpecs);
            typeLastRun.Fill(-1);

            int typeCount = 0;
            int runWriteCount = 0;
            int hashMask = hashSize - 1;

            bool allSameSortedDims = true;
            long canonA = 0, canonB = 0, canonC = 0;

            for (int i = 0; i < items.Length; i++)
            {
                ref readonly var spec = ref items[i];
                if (spec.Quantity <= 0 || spec.Dim1 <= 0m || spec.Dim2 <= 0m || spec.Dim3 <= 0m)
                {
                    continue;
                }

                byte allowedMask = (byte)OrientationMath.Normalize(spec.AllowedOrientations);
                if (allowedMask == 0)
                {
                    continue;
                }

                long sd1 = (long)(spec.Dim1 * scale);
                long sd2 = (long)(spec.Dim2 * scale);
                long sd3 = (long)(spec.Dim3 * scale);

                Sort3(sd1, sd2, sd3, out long sa, out long sb, out long sc);
                if (typeCount == 0 && runWriteCount == 0)
                {
                    canonA = sa; canonB = sb; canonC = sc;
                }
                else if (allSameSortedDims && (sa != canonA || sb != canonB || sc != canonC))
                {
                    allSameSortedDims = false;
                }

                int hash = HashCode.Combine(sd1, sd2, sd3, allowedMask);
                int slot = hash & hashMask;
                int foundType = -1;

                while (buckets[slot] != -1)
                {
                    int candidate = buckets[slot];
                    ref readonly var t = ref types[candidate];
                    if (t.D1 == sd1 && t.D2 == sd2 && t.D3 == sd3 && t.AllowedMask == allowedMask)
                    {
                        foundType = candidate;
                        break;
                    }
                    slot = (slot + 1) & hashMask;
                }

                if (foundType == -1)
                {
                    foundType = typeCount++;
                    buckets[slot] = foundType;
                    types[foundType] = new UniqueTypeScaled
                    {
                        D1 = sd1,
                        D2 = sd2,
                        D3 = sd3,
                        MinDim = sa,
                        MidDim = sb,
                        MaxDim = sc,
                        OrigD1 = spec.Dim1,
                        OrigD2 = spec.Dim2,
                        OrigD3 = spec.Dim3,
                        Volume = (Int128)sd1 * sd2 * sd3,
                        TotalCount = 0,
                        RemainingCount = 0,
                        RunStart = -1,
                        RunCount = 0,
                        AllowedMask = allowedMask
                    };
                    if (allFreeRotation)
                    {
                        types[foundType].InitOrientations();
                    }
                    else
                    {
                        types[foundType].InitOrientationsForVariant(1);
                    }
                }

                int runIdx = runWriteCount++;
                runsTemp[runIdx] = new IdRun { SpecIndex = i, UserId = spec.Id, Count = spec.Quantity };
                if (types[foundType].RunStart == -1)
                {
                    types[foundType].RunStart = runIdx;
                }
                else
                {
                    specNextRun[typeLastRun[foundType]] = runIdx;
                }
                typeLastRun[foundType] = runIdx;
                types[foundType].RunCount++;
                types[foundType].TotalCount += spec.Quantity;
            }

            // Flatten runs contiguously per type so RunStart..RunStart+RunCount is a direct slice
            IdRun[]? rentedFlatRuns = null;
            try
            {
                Span<IdRun> runs = runWriteCount <= 32
                    ? stackalloc IdRun[runWriteCount]
                    : (rentedFlatRuns = ArrayPool<IdRun>.Shared.Rent(runWriteCount)).AsSpan(0, runWriteCount);

                int flatPos = 0;
                for (int u = 0; u < typeCount; u++)
                {
                    int head = types[u].RunStart;
                    types[u].RunStart = flatPos;
                    int curr = head;
                    while (curr != -1)
                    {
                        runs[flatPos++] = runsTemp[curr];
                        curr = specNextRun[curr];
                    }
                }

                var activeTypes = types.Slice(0, typeCount);

                // Fast-path 2: Homogeneous identical items
                // (when free rotation: all items share sorted dimensions; when constrained: single unique (D1,D2,D3,AllowedMask) type)
                if (allFreeRotation ? allSameSortedDims : typeCount == 1)
                {
                    var plan = FindBestHomogeneousPlanScaled(sL, sW, sH, totalValidCount, ref types[0]);
                    if (plan.TotalCap == 0)
                    {
                        return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
                    }

                    if (plan.TotalCap >= totalValidCount)
                    {
                        return EmitPlanPlacementsScaled(
                            in plan, scale,
                            totalItemCount, totalValidCount,
                            containerVol, totalItemVol, anyInvalidItem,
                            activeTypes, runs,
                            destinationPlacements, packedPerSpec, writePlacements,
                            out writtenPlacements);
                    }

                    // Compare with EB-AFIT (only when analyticalBestCount < totalValidCount and < 1000)
                    if (plan.TotalCap < 1000)
                    {
                        var ebSummary = SolveGeneralScaled(
                            sL, sW, sH, scale,
                            totalItemCount, totalValidCount,
                            containerVol, totalItemVol, anyInvalidItem,
                            allFreeRotation,
                            activeTypes, runs,
                            destinationPlacements, packedPerSpec, writePlacements,
                            out int ebWritten,
                            minAcceptedPackedCount: plan.TotalCap + 1);

                        if (ebSummary.PackedCount > plan.TotalCap)
                        {
                            writtenPlacements = ebWritten;
                            return ebSummary;
                        }
                    }

                    // Emit the analytical solution (which packed >= EB-AFIT)
                    return EmitPlanPlacementsScaled(
                        in plan, scale,
                        totalItemCount, totalValidCount,
                        containerVol, totalItemVol, anyInvalidItem,
                        activeTypes, runs,
                        destinationPlacements, packedPerSpec, writePlacements,
                        out writtenPlacements);
                }

                return SolveGeneralScaled(
                    sL, sW, sH, scale,
                    totalItemCount, totalValidCount,
                    containerVol, totalItemVol, anyInvalidItem,
                    allFreeRotation,
                    activeTypes, runs,
                    destinationPlacements, packedPerSpec, writePlacements,
                    out writtenPlacements,
                    minAcceptedPackedCount: 0);
            }
            finally
            {
                if (rentedFlatRuns != null) ArrayPool<IdRun>.Shared.Return(rentedFlatRuns);
            }
        }
        finally
        {
            if (rentedTypeLastRun != null) ArrayPool<int>.Shared.Return(rentedTypeLastRun);
            if (rentedSpecNextRun != null) ArrayPool<int>.Shared.Return(rentedSpecNextRun);
            if (rentedHashBuckets != null) ArrayPool<int>.Shared.Return(rentedHashBuckets);
            if (rentedRuns != null) ArrayPool<IdRun>.Shared.Return(rentedRuns);
            if (rentedTypes != null) ArrayPool<UniqueTypeScaled>.Shared.Return(rentedTypes);
        }
    }

    private readonly struct HomogeneousPlanScaled
    {
        public readonly int TotalCap;
        public readonly bool IsSplit;
        public readonly int Cap1, Cap2;
        public readonly long Dx1, Dy1, Dz1;
        public readonly byte OrigIdx1;
        public readonly long Nx1, Ny1, Nz1;
        public readonly long OffsetX2, OffsetY2, OffsetZ2;
        public readonly long Dx2, Dy2, Dz2;
        public readonly byte OrigIdx2;
        public readonly long Nx2, Ny2, Nz2;

        public HomogeneousPlanScaled(
            int totalCap, bool isSplit,
            int cap1, int cap2,
            long dx1, long dy1, long dz1, byte origIdx1, long nx1, long ny1, long nz1,
            long offsetX2, long offsetY2, long offsetZ2,
            long dx2, long dy2, long dz2, byte origIdx2, long nx2, long ny2, long nz2)
        {
            TotalCap = totalCap; IsSplit = isSplit;
            Cap1 = cap1; Cap2 = cap2;
            Dx1 = dx1; Dy1 = dy1; Dz1 = dz1; OrigIdx1 = origIdx1; Nx1 = nx1; Ny1 = ny1; Nz1 = nz1;
            OffsetX2 = offsetX2; OffsetY2 = offsetY2; OffsetZ2 = offsetZ2;
            Dx2 = dx2; Dy2 = dy2; Dz2 = dz2; OrigIdx2 = origIdx2; Nx2 = nx2; Ny2 = ny2; Nz2 = nz2;
        }
    }

    private static HomogeneousPlanScaled FindBestHomogeneousPlanScaled(
        long sL, long sW, long sH,
        int targetCount,
        ref UniqueTypeScaled firstType)
    {
        // Orientations are in firstType.OrientCount (real-world Variant 1 orientations filtered by AllowedMask)
        int oCount = firstType.OrientCount;
        Span<HomogeneousOrientScaled> orients = stackalloc HomogeneousOrientScaled[6];
        long minDx = long.MaxValue, minDy = long.MaxValue, minDz = long.MaxValue;
        for (int o = 0; o < oCount; o++)
        {
            firstType.GetOrient(o, out long dx, out long dy, out long dz, out byte origIdx);
            orients[o] = new HomogeneousOrientScaled(dx, dy, dz, origIdx);
            if (dx < minDx) minDx = dx;
            if (dy < minDy) minDy = dy;
            if (dz < minDz) minDz = dz;
        }

        // 1. Best 1-block grid
        int bestCap = 0;
        HomogeneousPlanScaled bestPlan = default;

        for (int o = 0; o < oCount; o++)
        {
            var ori = orients[o];
            long nx = sL / ori.Dx;
            long ny = sH / ori.Dy;
            long nz = sW / ori.Dz;
            if (nx <= 0 || ny <= 0 || nz <= 0) continue;

            int cap = ClampToTarget(nx, ny, nz, targetCount);
            if (cap > bestCap)
            {
                bestCap = cap;
                bestPlan = new HomogeneousPlanScaled(
                    cap, isSplit: false,
                    cap, 0,
                    ori.Dx, ori.Dy, ori.Dz, ori.OrigIdx, nx, ny, nz,
                    0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

                if (bestCap >= targetCount)
                {
                    return bestPlan;
                }
            }
        }

        if (bestCap == 0)
        {
            return default;
        }

        // 2. 2-block guillotine split along X, Y, or Z
        for (int o1 = 0; o1 < oCount; o1++)
        {
            var p = orients[o1];
            long nx1 = sL / p.Dx;
            long ny1 = sH / p.Dy;
            long nz1 = sW / p.Dz;
            if (nx1 <= 0 || ny1 <= 0 || nz1 <= 0) continue;

            // Cut along X
            long minKx = nx1 > 64 ? nx1 - 63 : 1;
            for (long k = nx1; k >= minKx; k--)
            {
                long remL = sL - k * p.Dx;
                if (remL < minDx) continue;
                int c1 = ClampToTarget(k, ny1, nz1, targetCount);
                if (BestGridForBox(remL, sH, sW, orients.Slice(0, oCount), targetCount, out int c2, out var o2, out long nx2, out long ny2, out long nz2))
                {
                    int tot = Math.Min(targetCount, c1 + c2);
                    if (tot > bestCap)
                    {
                        bestCap = tot;
                        bestPlan = new HomogeneousPlanScaled(
                            tot, isSplit: true,
                            c1, c2,
                            p.Dx, p.Dy, p.Dz, p.OrigIdx, k, ny1, nz1,
                            k * p.Dx, 0, 0,
                            o2.Dx, o2.Dy, o2.Dz, o2.OrigIdx, nx2, ny2, nz2);
                        if (bestCap >= targetCount) return bestPlan;
                    }
                }
            }

            // Cut along Y
            long minKy = ny1 > 64 ? ny1 - 63 : 1;
            for (long k = ny1; k >= minKy; k--)
            {
                long remH = sH - k * p.Dy;
                if (remH < minDy) continue;
                int c1 = ClampToTarget(nx1, k, nz1, targetCount);
                if (BestGridForBox(sL, remH, sW, orients.Slice(0, oCount), targetCount, out int c2, out var o2, out long nx2, out long ny2, out long nz2))
                {
                    int tot = Math.Min(targetCount, c1 + c2);
                    if (tot > bestCap)
                    {
                        bestCap = tot;
                        bestPlan = new HomogeneousPlanScaled(
                            tot, isSplit: true,
                            c1, c2,
                            p.Dx, p.Dy, p.Dz, p.OrigIdx, nx1, k, nz1,
                            0, k * p.Dy, 0,
                            o2.Dx, o2.Dy, o2.Dz, o2.OrigIdx, nx2, ny2, nz2);
                        if (bestCap >= targetCount) return bestPlan;
                    }
                }
            }

            // Cut along Z
            long minKz = nz1 > 64 ? nz1 - 63 : 1;
            for (long k = nz1; k >= minKz; k--)
            {
                long remW = sW - k * p.Dz;
                if (remW < minDz) continue;
                int c1 = ClampToTarget(nx1, ny1, k, targetCount);
                if (BestGridForBox(sL, sH, remW, orients.Slice(0, oCount), targetCount, out int c2, out var o2, out long nx2, out long ny2, out long nz2))
                {
                    int tot = Math.Min(targetCount, c1 + c2);
                    if (tot > bestCap)
                    {
                        bestCap = tot;
                        bestPlan = new HomogeneousPlanScaled(
                            tot, isSplit: true,
                            c1, c2,
                            p.Dx, p.Dy, p.Dz, p.OrigIdx, nx1, ny1, k,
                            0, 0, k * p.Dz,
                            o2.Dx, o2.Dy, o2.Dz, o2.OrigIdx, nx2, ny2, nz2);
                        if (bestCap >= targetCount) return bestPlan;
                    }
                }
            }
        }

        return bestPlan;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ClampToTarget(long a, long b, long c, int target)
    {
        Int128 p = (Int128)a * b * c;
        return p >= target ? target : (int)p;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool BestGridForBox(
        long bL, long bH, long bW,
        ReadOnlySpan<HomogeneousOrientScaled> orients,
        int target,
        out int bestCap,
        out HomogeneousOrientScaled bestOrient,
        out long bestNx, out long bestNy, out long bestNz)
    {
        bestCap = 0;
        bestOrient = default;
        bestNx = bestNy = bestNz = 0;

        for (int i = 0; i < orients.Length; i++)
        {
            var o = orients[i];
            long nx = bL / o.Dx;
            long ny = bH / o.Dy;
            long nz = bW / o.Dz;
            if (nx <= 0 || ny <= 0 || nz <= 0) continue;

            int cap = ClampToTarget(nx, ny, nz, target);
            if (cap > bestCap)
            {
                bestCap = cap;
                bestOrient = o;
                bestNx = nx;
                bestNy = ny;
                bestNz = nz;
            }
        }

        return bestCap > 0;
    }

    private static FastPackSummary EmitPlanPlacementsScaled(
        in HomogeneousPlanScaled plan, long scale,
        int totalItemCount, int totalValidCount,
        decimal containerVol, decimal totalItemVol, bool anyInvalidItem,
        Span<UniqueTypeScaled> types,
        Span<IdRun> runs,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements)
    {
        writtenPlacements = 0;
        int toPack = Math.Min(totalValidCount, plan.TotalCap);

        if (writePlacements && destinationPlacements.Length < toPack)
        {
            throw new ArgumentException("Destination span is smaller than packed item count.", nameof(destinationPlacements));
        }

        // Single-type volume (all items have same sorted dims so exact same volume)
        decimal itemUnitVol = types[0].OrigD1 * types[0].OrigD2 * types[0].OrigD3;
        decimal packedVol = itemUnitVol * toPack;

        if (!writePlacements && packedPerSpec.IsEmpty)
        {
            return BuildSummary(
                isCompletePack: !anyInvalidItem && toPack == totalValidCount,
                totalItemCount: totalItemCount,
                packedCount: toPack,
                packedVol: packedVol,
                containerVol: containerVol,
                totalItemVol: totalItemVol);
        }

        // Cursor across types/runs to assign exact UserIds and original Dim1/2/3
        int curType = 0;
        int curRun = types[0].RunStart;
        int curRunRem = runs[curRun].Count;

        decimal invScale = 1m / scale;
        int emitted = 0;

        // Emit Block 1
        int block1Limit = Math.Min(toPack, plan.Cap1);
        for (long iy = 0; iy < plan.Ny1 && emitted < block1Limit; iy++)
        {
            long y = iy * plan.Dy1;
            for (long iz = 0; iz < plan.Nz1 && emitted < block1Limit; iz++)
            {
                long z = iz * plan.Dz1;
                for (long ix = 0; ix < plan.Nx1 && emitted < block1Limit; ix++)
                {
                    EmitHomogeneousOne(
                        ix * plan.Dx1, y, z, plan.Dx1, plan.Dy1, plan.Dz1,
                        invScale, writePlacements, types, runs, destinationPlacements, packedPerSpec,
                        ref curType, ref curRun, ref curRunRem, ref emitted);
                }
            }
        }

        // Emit Block 2 (if split)
        if (plan.IsSplit && emitted < toPack)
        {
            for (long iy = 0; iy < plan.Ny2 && emitted < toPack; iy++)
            {
                long y = plan.OffsetY2 + iy * plan.Dy2;
                for (long iz = 0; iz < plan.Nz2 && emitted < toPack; iz++)
                {
                    long z = plan.OffsetZ2 + iz * plan.Dz2;
                    for (long ix = 0; ix < plan.Nx2 && emitted < toPack; ix++)
                    {
                        EmitHomogeneousOne(
                            plan.OffsetX2 + ix * plan.Dx2, y, z, plan.Dx2, plan.Dy2, plan.Dz2,
                            invScale, writePlacements, types, runs, destinationPlacements, packedPerSpec,
                            ref curType, ref curRun, ref curRunRem, ref emitted);
                    }
                }
            }
        }

        if (writePlacements)
        {
            writtenPlacements = emitted;
        }

        return BuildSummary(
            isCompletePack: !anyInvalidItem && toPack == totalValidCount,
            totalItemCount: totalItemCount,
            packedCount: toPack,
            packedVol: packedVol,
            containerVol: containerVol,
            totalItemVol: totalItemVol);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EmitHomogeneousOne(
        long xScaled, long yScaled, long zScaled, long dxScaled, long dyScaled, long dzScaled,
        decimal invScale, bool writePlacements,
        Span<UniqueTypeScaled> types, Span<IdRun> runs,
        Span<PackedItemPlacement> destinationPlacements, Span<int> packedPerSpec,
        ref int curType, ref int curRun, ref int curRunRem, ref int emitted)
    {
        while (curRunRem == 0)
        {
            curRun++;
            if (curRun >= types[curType].RunStart + types[curType].RunCount)
            {
                curType++;
                curRun = types[curType].RunStart;
            }
            curRunRem = runs[curRun].Count;
        }

        ref readonly var t = ref types[curType];
        ref readonly var r = ref runs[curRun];

        if (!packedPerSpec.IsEmpty)
        {
            packedPerSpec[r.SpecIndex]++;
        }

        if (writePlacements)
        {
            destinationPlacements[emitted] = new PackedItemPlacement(
                r.UserId,
                t.OrigD1, t.OrigD2, t.OrigD3,
                xScaled * invScale,
                yScaled * invScale,
                zScaled * invScale,
                dxScaled * invScale,
                dyScaled * invScale,
                dzScaled * invScale);
        }

        curRunRem--;
        emitted++;
    }

    private struct ScaledSolverState
    {
        public long Px, Py, Pz;
        public long LayerThickness;
        public long RemainPy, RemainPz;
        public long PackedY;
        public long PreLayer, PrePackedY, PreRemainPy, LilZ, LayerInLayer;

        public long BoxX, BoxY, BoxZ, Bfx, Bfy, Bfz;
        public int BoxType;
        public byte BoxOrient;

        public long BBoxX, BBoxY, BBoxZ, BBfx, BBfy, BBfz;
        public int BBoxType;
        public byte BBoxOrient;

        public long CBoxX, CBoxY, CBoxZ;
        public int CBoxType;
        public byte CBoxOrient;

        public bool Packing;
        public bool LayerDone;
        public bool Evened;
        public bool PackingBest;
        public bool HundredPercentPacked;

        public Int128 PackedVolume;
        public Int128 TotalContainerVolume;
        public Int128 TotalItemVolume;
        public int PackedItemCount;
        public int TotalValidItems;

        public int SmallestZ;
        public int ScrapCount;
        public ScrapPadNodeScaled[]? RentedScrap;

        public ulong ActiveMask;
        public bool UseMask;
        public bool AllFreeRotation;
        public long GlobalMinDim;
    }

    private static FastPackSummary SolveGeneralScaled(
        long sL, long sW, long sH, long scale,
        int totalItemCount, int totalValidCount,
        decimal containerVol, decimal totalItemVol, bool anyInvalidItem,
        bool allFreeRotation,
        Span<UniqueTypeScaled> types,
        Span<IdRun> runs,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements,
        int minAcceptedPackedCount)
    {
        writtenPlacements = 0;

        int maxCandidateLayers = types.Length * 3;
        CandidateLayerScaled[]? rentedLayers = null;

        long globalMinDim = long.MaxValue;
        for (int u = 0; u < types.Length; u++)
        {
            if (types[u].MinDim < globalMinDim) globalMinDim = types[u].MinDim;
        }

        var state = new ScaledSolverState
        {
            TotalContainerVolume = (Int128)sL * sH * sW,
            TotalItemVolume = ComputeScaledTotalVolume(types),
            TotalValidItems = totalValidCount,
            UseMask = types.Length <= 64,
            AllFreeRotation = allFreeRotation,
            GlobalMinDim = globalMinDim
        };
        ulong initialMask = types.Length >= 64 ? ulong.MaxValue : (1UL << types.Length) - 1UL;

        try
        {
            Span<CandidateLayerScaled> layers = maxCandidateLayers <= 64
                ? stackalloc CandidateLayerScaled[maxCandidateLayers]
                : (rentedLayers = ArrayPool<CandidateLayerScaled>.Shared.Rent(maxCandidateLayers)).AsSpan(0, maxCandidateLayers);

            int initialScrapCap = Math.Min(64, totalValidCount + 2);
            Span<ScrapPadNodeScaled> initialScrap = stackalloc ScrapPadNodeScaled[initialScrapCap];

            Int128 bestVolume = 0;
            int bestVariant = 0;
            long bestLayerThickness = 0;
            int bestPackedCount = 0;

            Span<(long px, long py, long pz)> seenVariants = stackalloc (long, long, long)[6];
            int seenCount = 0;

            for (int variant = 1; variant <= 6; variant++)
            {
                GetVariantContainerDims(variant, sL, sW, sH, out long vpx, out long vpy, out long vpz);

                if (allFreeRotation)
                {
                    // Deduplicate symmetric container orientations (cube=1, square prism=3, general=6)
                    bool dup = false;
                    for (int s = 0; s < seenCount; s++)
                    {
                        if (seenVariants[s].px == vpx && seenVariants[s].py == vpy && seenVariants[s].pz == vpz)
                        {
                            dup = true;
                            break;
                        }
                    }
                    if (dup) continue;
                    seenVariants[seenCount++] = (vpx, vpy, vpz);
                }
                else
                {
                    for (int u = 0; u < types.Length; u++)
                    {
                        types[u].InitOrientationsForVariant(variant);
                    }
                }

                state.Px = vpx;
                state.Py = vpy;
                state.Pz = vpz;

                int layerCount = allFreeRotation
                    ? ListCandidateLayersScaled(types, vpx, vpy, vpz, layers)
                    : ListCandidateLayersScaledConstrained(types, vpx, vpy, vpz, layers);
                if (layerCount == 0) continue;

                // Stable sort by LayerEval ascending
                SortLayersScaled(layers.Slice(0, layerCount));

                for (int li = 0; li < layerCount; li++)
                {
                    ResetTypesForIteration(types, runs);
                    state.ActiveMask = initialMask;
                    state.PackedVolume = 0;
                    state.PackedItemCount = 0;
                    state.PackedY = 0;
                    state.Packing = true;
                    state.LayerThickness = layers[li].LayerDim;
                    state.RemainPy = vpy;
                    state.RemainPz = vpz;

                    do
                    {
                        state.LayerInLayer = 0;
                        state.LayerDone = false;
                        PackLayerScaled(ref state, types, runs, initialScrap, destinationPlacements, packedPerSpec, writePlacements: false, 0, 0);
                        state.PackedY += state.LayerThickness;
                        state.RemainPy = vpy - state.PackedY;

                        if (state.LayerInLayer != 0 && !state.HundredPercentPacked)
                        {
                            state.PrePackedY = state.PackedY;
                            state.PreRemainPy = state.RemainPy;
                            state.RemainPy = state.LayerThickness - state.PreLayer;
                            state.PackedY = state.PackedY - state.LayerThickness + state.PreLayer;
                            state.RemainPz = state.LilZ;
                            state.LayerThickness = state.LayerInLayer;
                            state.LayerDone = false;
                            PackLayerScaled(ref state, types, runs, initialScrap, destinationPlacements, packedPerSpec, writePlacements: false, 0, 0);
                            state.PackedY = state.PrePackedY;
                            state.RemainPy = state.PreRemainPy;
                            state.RemainPz = vpz;
                        }

                        if (!state.HundredPercentPacked)
                        {
                            if (state.RemainPy <= 0 || (state.UseMask && state.ActiveMask == 0))
                            {
                                state.Packing = false;
                                break;
                            }

                            Int128 remBound = ComputeRemainingUpperBound(ref state, types, vpx, state.RemainPy, vpz);
                            if (remBound == 0 || state.PackedVolume + remBound <= bestVolume)
                            {
                                state.Packing = false;
                                break;
                            }

                            FindNextLayerScaled(ref state, types);
                        }
                    }
                    while (state.Packing);

                    if (state.PackedVolume > bestVolume)
                    {
                        bestVolume = state.PackedVolume;
                        bestVariant = variant;
                        bestLayerThickness = layers[li].LayerDim;
                        bestPackedCount = state.PackedItemCount;
                    }

                    if (state.HundredPercentPacked)
                    {
                        break;
                    }
                }

                if (state.HundredPercentPacked)
                {
                    break;
                }
            }

            if (bestVariant == 0 || bestPackedCount == 0 || bestPackedCount < minAcceptedPackedCount)
            {
                return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
            }

            // If caller only wanted counts and doesn't need placements, we already have exact bestPackedCount & bestVolume!
            if (!writePlacements && packedPerSpec.IsEmpty)
            {
                decimal exactPackedVol = bestVolume <= (Int128)decimal.MaxValue
                    ? (decimal)bestVolume / scale / scale / scale
                    : ComputeExactDecimalVolumeFromScaledReport(ref state, types, runs, bestVariant, bestLayerThickness, sL, sW, sH, initialScrap);
                return BuildSummary(
                    isCompletePack: !anyInvalidItem && bestPackedCount == totalValidCount,
                    totalItemCount: totalItemCount,
                    packedCount: bestPackedCount,
                    packedVol: exactPackedVol,
                    containerVol: containerVol,
                    totalItemVol: totalItemVol);
            }

            if (writePlacements && destinationPlacements.Length < bestPackedCount)
            {
                throw new ArgumentException("Destination span is smaller than packed item count.", nameof(destinationPlacements));
            }

            // Report pass: replay best (variant, initialLayerThickness) to emit coordinates & compute exact decimal volume
            decimal packedVolDecimal = ReplayBestScaled(
                ref state, types, runs,
                bestVariant, bestLayerThickness,
                sL, sW, sH, scale,
                initialScrap,
                destinationPlacements, packedPerSpec,
                writePlacements,
                out writtenPlacements);

            return BuildSummary(
                isCompletePack: !anyInvalidItem && state.PackedItemCount == totalValidCount,
                totalItemCount: totalItemCount,
                packedCount: state.PackedItemCount,
                packedVol: packedVolDecimal,
                containerVol: containerVol,
                totalItemVol: totalItemVol);
        }
        finally
        {
            if (state.RentedScrap != null) ArrayPool<ScrapPadNodeScaled>.Shared.Return(state.RentedScrap);
            if (rentedLayers != null) ArrayPool<CandidateLayerScaled>.Shared.Return(rentedLayers);
        }
    }

    private static Int128 ComputeScaledTotalVolume(Span<UniqueTypeScaled> types)
    {
        Int128 sum = 0;
        for (int u = 0; u < types.Length; u++)
        {
            sum += types[u].Volume * types[u].TotalCount;
        }
        return sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetVariantContainerDims(int variant, long l, long w, long h, out long px, out long py, out long pz)
    {
        switch (variant)
        {
            case 1: px = l; py = h; pz = w; return;
            case 2: px = w; py = h; pz = l; return;
            case 3: px = w; py = l; pz = h; return;
            case 4: px = h; py = l; pz = w; return;
            case 5: px = l; py = w; pz = h; return;
            default: px = h; py = w; pz = l; return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ResetTypesForIteration(Span<UniqueTypeScaled> types, Span<IdRun> runs)
    {
        for (int u = 0; u < types.Length; u++)
        {
            ref var t = ref types[u];
            t.RemainingCount = t.TotalCount;
            t.CurrentRunOffset = 0;
            t.CurrentRunRemaining = runs[t.RunStart].Count;
        }
    }

    private static int ListCandidateLayersScaled(
        Span<UniqueTypeScaled> types,
        long px, long py, long pz,
        Span<CandidateLayerScaled> layers)
    {
        int len = 0;
        int uCount = types.Length;

        for (int u = 0; u < uCount; u++)
        {
            ref readonly var tu = ref types[u];
            for (int y = 0; y < 3; y++)
            {
                long exdim, dim2, dim3;
                if (y == 0) { exdim = tu.D1; dim2 = tu.D2; dim3 = tu.D3; }
                else if (y == 1) { exdim = tu.D2; dim2 = tu.D1; dim3 = tu.D3; }
                else { exdim = tu.D3; dim2 = tu.D1; dim3 = tu.D2; }

                if (exdim > py || !((dim2 <= px && dim3 <= pz) || (dim3 <= px && dim2 <= pz)))
                {
                    continue;
                }

                // Deduplicate exdim
                bool exists = false;
                for (int i = 0; i < len; i++)
                {
                    if (layers[i].LayerDim == exdim)
                    {
                        exists = true;
                        break;
                    }
                }
                if (exists) continue;

                long eval = 0;
                for (int v = 0; v < uCount; v++)
                {
                    ref readonly var tv = ref types[v];
                    long d1 = Math.Abs(exdim - tv.D1);
                    long d2 = Math.Abs(exdim - tv.D2);
                    long d3 = Math.Abs(exdim - tv.D3);
                    long minD = d1 < d2 ? d1 : d2;
                    if (d3 < minD) minD = d3;
                    eval += minD * tv.TotalCount;
                }

                layers[len++] = new CandidateLayerScaled { LayerDim = exdim, LayerEval = eval };
            }
        }

        return len;
    }

    private static int ListCandidateLayersScaledConstrained(
        Span<UniqueTypeScaled> types,
        long px, long py, long pz,
        Span<CandidateLayerScaled> layers)
    {
        int len = 0;
        int uCount = types.Length;

        for (int u = 0; u < uCount; u++)
        {
            ref readonly var tu = ref types[u];
            int oCount = tu.OrientCount;
            for (int o = 0; o < oCount; o++)
            {
                ref readonly var ori = ref tu.Orients[o];
                long exdim = ori.Dy;
                if (exdim > py || ori.Dx > px || ori.Dz > pz)
                {
                    continue;
                }

                // Deduplicate exdim
                bool exists = false;
                for (int i = 0; i < len; i++)
                {
                    if (layers[i].LayerDim == exdim)
                    {
                        exists = true;
                        break;
                    }
                }
                if (exists) continue;

                long eval = 0;
                for (int v = 0; v < uCount; v++)
                {
                    ref readonly var tv = ref types[v];
                    int voCount = tv.OrientCount;
                    long minD = Math.Abs(exdim - tv.Orients[0].Dy);
                    for (int vo = 1; vo < voCount; vo++)
                    {
                        long diff = Math.Abs(exdim - tv.Orients[vo].Dy);
                        if (diff < minD) minD = diff;
                    }
                    eval += minD * tv.TotalCount;
                }

                layers[len++] = new CandidateLayerScaled { LayerDim = exdim, LayerEval = eval };
            }
        }

        return len;
    }

    private static void SortLayersScaled(Span<CandidateLayerScaled> layers)
    {
        // Insertion sort: layer counts are small (typically 1..50), fast and strictly stable
        for (int i = 1; i < layers.Length; i++)
        {
            var key = layers[i];
            int j = i - 1;
            while (j >= 0 && layers[j].LayerEval > key.LayerEval)
            {
                layers[j + 1] = layers[j];
                j--;
            }
            layers[j + 1] = key;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Int128 ComputeRemainingUpperBound(
        ref ScaledSolverState state,
        Span<UniqueTypeScaled> types,
        long px, long remainPy, long pz)
    {
        Int128 maxContainerRemVol = (Int128)px * remainPy * pz;
        if (!state.AllFreeRotation)
        {
            return ComputeRemainingUpperBoundConstrained(ref state, types, px, remainPy, pz, maxContainerRemVol);
        }

        Sort3(px, remainPy, pz, out long c0, out long c1, out long c2);

        Int128 fitVol = 0;
        if (state.UseMask)
        {
            ulong m = state.ActiveMask;
            while (m != 0)
            {
                int u = BitOperations.TrailingZeroCount(m);
                m &= m - 1;
                ref readonly var t = ref types[u];
                if (t.MinDim <= c0 && t.MidDim <= c1 && t.MaxDim <= c2)
                {
                    fitVol += t.Volume * t.RemainingCount;
                    if (fitVol >= maxContainerRemVol) return maxContainerRemVol;
                }
            }
        }
        else
        {
            for (int u = 0; u < types.Length; u++)
            {
                ref readonly var t = ref types[u];
                if (t.RemainingCount > 0 && t.MinDim <= c0 && t.MidDim <= c1 && t.MaxDim <= c2)
                {
                    fitVol += t.Volume * t.RemainingCount;
                    if (fitVol >= maxContainerRemVol) return maxContainerRemVol;
                }
            }
        }

        return fitVol;
    }

    private static Int128 ComputeRemainingUpperBoundConstrained(
        ref ScaledSolverState state,
        Span<UniqueTypeScaled> types,
        long px, long remainPy, long pz,
        Int128 maxContainerRemVol)
    {
        Int128 fitVol = 0;
        if (state.UseMask)
        {
            ulong m = state.ActiveMask;
            while (m != 0)
            {
                int u = BitOperations.TrailingZeroCount(m);
                m &= m - 1;
                ref readonly var t = ref types[u];
                int oCount = t.OrientCount;
                for (int o = 0; o < oCount; o++)
                {
                    ref readonly var ori = ref t.Orients[o];
                    if (ori.Dx <= px && ori.Dy <= remainPy && ori.Dz <= pz)
                    {
                        fitVol += t.Volume * t.RemainingCount;
                        if (fitVol >= maxContainerRemVol) return maxContainerRemVol;
                        break;
                    }
                }
            }
        }
        else
        {
            for (int u = 0; u < types.Length; u++)
            {
                ref readonly var t = ref types[u];
                if (t.RemainingCount <= 0) continue;
                int oCount = t.OrientCount;
                for (int o = 0; o < oCount; o++)
                {
                    ref readonly var ori = ref t.Orients[o];
                    if (ori.Dx <= px && ori.Dy <= remainPy && ori.Dz <= pz)
                    {
                        fitVol += t.Volume * t.RemainingCount;
                        if (fitVol >= maxContainerRemVol) return maxContainerRemVol;
                        break;
                    }
                }
            }
        }

        return fitVol;
    }

    private static void FindNextLayerScaled(ref ScaledSolverState state, Span<UniqueTypeScaled> types)
    {
        if (!state.AllFreeRotation)
        {
            FindNextLayerScaledConstrained(ref state, types);
            return;
        }

        long eval = long.MaxValue;
        long bestThickness = 0;
        long remainPy = state.RemainPy;
        long px = state.Px;
        long pz = state.Pz;

        Span<long> tested = stackalloc long[32];
        int testedCount = 0;

        if (state.UseMask)
        {
            ulong mask = state.ActiveMask;
            if (BitOperations.PopCount(mask) == 1)
            {
                int u = BitOperations.TrailingZeroCount(mask);
                ref readonly var tu = ref types[u];
                for (int y = 0; y < 3; y++)
                {
                    long exdim, dim2, dim3;
                    if (y == 0) { exdim = tu.D1; dim2 = tu.D2; dim3 = tu.D3; }
                    else if (y == 1) { exdim = tu.D2; dim2 = tu.D1; dim3 = tu.D3; }
                    else { exdim = tu.D3; dim2 = tu.D1; dim3 = tu.D2; }

                    if (exdim <= remainPy && ((dim2 <= px && dim3 <= pz) || (dim3 <= px && dim2 <= pz)))
                    {
                        bestThickness = exdim;
                        break;
                    }
                }
                state.LayerThickness = bestThickness;
                if (bestThickness == 0 || bestThickness > remainPy) state.Packing = false;
                return;
            }

            ulong mU = mask;
            while (mU != 0)
            {
                int u = BitOperations.TrailingZeroCount(mU);
                mU &= mU - 1;
                ref readonly var tu = ref types[u];

                for (int y = 0; y < 3; y++)
                {
                    long exdim, dim2, dim3;
                    if (y == 0) { exdim = tu.D1; dim2 = tu.D2; dim3 = tu.D3; }
                    else if (y == 1) { exdim = tu.D2; dim2 = tu.D1; dim3 = tu.D3; }
                    else { exdim = tu.D3; dim2 = tu.D1; dim3 = tu.D2; }

                    if (exdim > remainPy || !((dim2 <= px && dim3 <= pz) || (dim3 <= px && dim2 <= pz)))
                    {
                        continue;
                    }

                    bool seen = false;
                    for (int t = 0; t < testedCount; t++)
                    {
                        if (tested[t] == exdim) { seen = true; break; }
                    }
                    if (seen) continue;
                    if (testedCount < tested.Length) tested[testedCount++] = exdim;

                    long layereval = 0;
                    ulong mV = mask;
                    while (mV != 0)
                    {
                        int v = BitOperations.TrailingZeroCount(mV);
                        mV &= mV - 1;
                        ref readonly var tv = ref types[v];

                        long d1 = Math.Abs(exdim - tv.D1);
                        long d2 = Math.Abs(exdim - tv.D2);
                        long d3 = Math.Abs(exdim - tv.D3);
                        long minD = d1 < d2 ? d1 : d2;
                        if (d3 < minD) minD = d3;
                        layereval += minD * tv.RemainingCount;
                        if (layereval >= eval) break;
                    }

                    if (layereval < eval)
                    {
                        eval = layereval;
                        bestThickness = exdim;
                        if (eval == 0) goto Done;
                    }
                }
            }
        }
        else
        {
            for (int u = 0; u < types.Length; u++)
            {
                ref readonly var tu = ref types[u];
                if (tu.RemainingCount <= 0) continue;

                for (int y = 0; y < 3; y++)
                {
                    long exdim, dim2, dim3;
                    if (y == 0) { exdim = tu.D1; dim2 = tu.D2; dim3 = tu.D3; }
                    else if (y == 1) { exdim = tu.D2; dim2 = tu.D1; dim3 = tu.D3; }
                    else { exdim = tu.D3; dim2 = tu.D1; dim3 = tu.D2; }

                    if (exdim > remainPy || !((dim2 <= px && dim3 <= pz) || (dim3 <= px && dim2 <= pz)))
                    {
                        continue;
                    }

                    bool seen = false;
                    for (int t = 0; t < testedCount; t++)
                    {
                        if (tested[t] == exdim) { seen = true; break; }
                    }
                    if (seen) continue;
                    if (testedCount < tested.Length) tested[testedCount++] = exdim;

                    long layereval = 0;
                    for (int v = 0; v < types.Length; v++)
                    {
                        ref readonly var tv = ref types[v];
                        if (tv.RemainingCount <= 0) continue;

                        long d1 = Math.Abs(exdim - tv.D1);
                        long d2 = Math.Abs(exdim - tv.D2);
                        long d3 = Math.Abs(exdim - tv.D3);
                        long minD = d1 < d2 ? d1 : d2;
                        if (d3 < minD) minD = d3;
                        layereval += minD * tv.RemainingCount;
                        if (layereval >= eval) break;
                    }

                    if (layereval < eval)
                    {
                        eval = layereval;
                        bestThickness = exdim;
                        if (eval == 0) goto Done;
                    }
                }
            }
        }

    Done:
        state.LayerThickness = bestThickness;
        if (bestThickness == 0 || bestThickness > remainPy)
        {
            state.Packing = false;
        }
    }

    private static void FindNextLayerScaledConstrained(ref ScaledSolverState state, Span<UniqueTypeScaled> types)
    {
        long eval = long.MaxValue;
        long bestThickness = 0;
        long remainPy = state.RemainPy;
        long px = state.Px;
        long pz = state.Pz;

        Span<long> tested = stackalloc long[32];
        int testedCount = 0;

        if (state.UseMask)
        {
            ulong mask = state.ActiveMask;
            if (BitOperations.PopCount(mask) == 1)
            {
                int u = BitOperations.TrailingZeroCount(mask);
                ref readonly var tu = ref types[u];
                int oCount = tu.OrientCount;
                for (int o = 0; o < oCount; o++)
                {
                    ref readonly var ori = ref tu.Orients[o];
                    if (ori.Dy <= remainPy && ori.Dx <= px && ori.Dz <= pz)
                    {
                        bestThickness = ori.Dy;
                        break;
                    }
                }
                state.LayerThickness = bestThickness;
                if (bestThickness == 0 || bestThickness > remainPy) state.Packing = false;
                return;
            }

            ulong mU = mask;
            while (mU != 0)
            {
                int u = BitOperations.TrailingZeroCount(mU);
                mU &= mU - 1;
                ref readonly var tu = ref types[u];
                int oCount = tu.OrientCount;

                for (int o = 0; o < oCount; o++)
                {
                    ref readonly var ori = ref tu.Orients[o];
                    long exdim = ori.Dy;
                    if (exdim > remainPy || ori.Dx > px || ori.Dz > pz)
                    {
                        continue;
                    }

                    bool seen = false;
                    for (int t = 0; t < testedCount; t++)
                    {
                        if (tested[t] == exdim) { seen = true; break; }
                    }
                    if (seen) continue;
                    if (testedCount < tested.Length) tested[testedCount++] = exdim;

                    long layereval = 0;
                    ulong mV = mask;
                    while (mV != 0)
                    {
                        int v = BitOperations.TrailingZeroCount(mV);
                        mV &= mV - 1;
                        ref readonly var tv = ref types[v];
                        int voCount = tv.OrientCount;
                        long minD = Math.Abs(exdim - tv.Orients[0].Dy);
                        for (int vo = 1; vo < voCount; vo++)
                        {
                            long diff = Math.Abs(exdim - tv.Orients[vo].Dy);
                            if (diff < minD) minD = diff;
                        }
                        layereval += minD * tv.RemainingCount;
                        if (layereval >= eval) break;
                    }

                    if (layereval < eval)
                    {
                        eval = layereval;
                        bestThickness = exdim;
                        if (eval == 0) goto Done;
                    }
                }
            }
        }
        else
        {
            for (int u = 0; u < types.Length; u++)
            {
                ref readonly var tu = ref types[u];
                if (tu.RemainingCount <= 0) continue;
                int oCount = tu.OrientCount;

                for (int o = 0; o < oCount; o++)
                {
                    ref readonly var ori = ref tu.Orients[o];
                    long exdim = ori.Dy;
                    if (exdim > remainPy || ori.Dx > px || ori.Dz > pz)
                    {
                        continue;
                    }

                    bool seen = false;
                    for (int t = 0; t < testedCount; t++)
                    {
                        if (tested[t] == exdim) { seen = true; break; }
                    }
                    if (seen) continue;
                    if (testedCount < tested.Length) tested[testedCount++] = exdim;

                    long layereval = 0;
                    for (int v = 0; v < types.Length; v++)
                    {
                        ref readonly var tv = ref types[v];
                        if (tv.RemainingCount <= 0) continue;
                        int voCount = tv.OrientCount;
                        long minD = Math.Abs(exdim - tv.Orients[0].Dy);
                        for (int vo = 1; vo < voCount; vo++)
                        {
                            long diff = Math.Abs(exdim - tv.Orients[vo].Dy);
                            if (diff < minD) minD = diff;
                        }
                        layereval += minD * tv.RemainingCount;
                        if (layereval >= eval) break;
                    }

                    if (layereval < eval)
                    {
                        eval = layereval;
                        bestThickness = exdim;
                        if (eval == 0) goto Done;
                    }
                }
            }
        }

    Done:
        state.LayerThickness = bestThickness;
        if (bestThickness == 0 || bestThickness > remainPy)
        {
            state.Packing = false;
        }
    }

    private static void FindBoxScaled(
        ref ScaledSolverState state,
        Span<UniqueTypeScaled> types,
        long hmx, long hy, long hmy, long hz, long hmz,
        bool allowLayerInLayer)
    {
        state.BoxType = -1;
        state.BBoxType = -1;

        long effectiveHmy = allowLayerInLayer ? hmy : hy;
        long minGap = hmx < effectiveHmy ? hmx : effectiveHmy;
        if (hmz < minGap) minGap = hmz;
        if (minGap < state.GlobalMinDim) return;

        long maxGap = hmx > effectiveHmy ? hmx : effectiveHmy;
        if (hmz > maxGap) maxGap = hmz;

        long bfx = long.MaxValue, bfy = long.MaxValue, bfz = long.MaxValue;
        long boxX = 0, boxY = 0, boxZ = 0;
        int boxType = -1;
        byte boxOrient = 0;

        if (!allowLayerInLayer)
        {
            if (state.UseMask)
            {
                ulong m = state.ActiveMask;
                while (m != 0)
                {
                    int u = BitOperations.TrailingZeroCount(m);
                    m &= m - 1;
                    ref var t = ref types[u];
                    if (t.MinDim > minGap || t.MaxDim > maxGap) continue;

                    int oCount = t.OrientCount;
                    for (int o = 0; o < oCount; o++)
                    {
                        ref readonly var ori = ref t.Orients[o];
                        if (ori.Dx <= hmx && ori.Dy <= hy && ori.Dz <= hmz)
                        {
                            long sy = hmy - ori.Dy;
                            if (sy > bfy) continue;
                            long sx = hmx - ori.Dx;
                            if (sy == bfy && sx > bfx) continue;
                            long sz = Math.Abs(hz - ori.Dz);
                            if (sy < bfy || sx < bfx || sz < bfz)
                            {
                                boxX = ori.Dx; boxY = ori.Dy; boxZ = ori.Dz;
                                bfx = sx; bfy = sy; bfz = sz;
                                boxType = u; boxOrient = ori.OrigIdx;
                                if (bfy == 0 && bfx == 0 && bfz == 0) goto CommitInLayer;
                            }
                        }
                    }
                }
            }
            else
            {
                for (int u = 0; u < types.Length; u++)
                {
                    ref var t = ref types[u];
                    if (t.RemainingCount <= 0 || t.MinDim > minGap || t.MaxDim > maxGap) continue;

                    int oCount = t.OrientCount;
                    for (int o = 0; o < oCount; o++)
                    {
                        ref readonly var ori = ref t.Orients[o];
                        if (ori.Dx <= hmx && ori.Dy <= hy && ori.Dz <= hmz)
                        {
                            long sy = hmy - ori.Dy;
                            if (sy > bfy) continue;
                            long sx = hmx - ori.Dx;
                            if (sy == bfy && sx > bfx) continue;
                            long sz = Math.Abs(hz - ori.Dz);
                            if (sy < bfy || sx < bfx || sz < bfz)
                            {
                                boxX = ori.Dx; boxY = ori.Dy; boxZ = ori.Dz;
                                bfx = sx; bfy = sy; bfz = sz;
                                boxType = u; boxOrient = ori.OrigIdx;
                                if (bfy == 0 && bfx == 0 && bfz == 0) goto CommitInLayer;
                            }
                        }
                    }
                }
            }

        CommitInLayer:
            state.BoxX = boxX; state.BoxY = boxY; state.BoxZ = boxZ;
            state.Bfx = bfx; state.Bfy = bfy; state.Bfz = bfz;
            state.BoxType = boxType; state.BoxOrient = boxOrient;
            return;
        }

        state.Bfx = long.MaxValue;
        state.Bfy = long.MaxValue;
        state.Bfz = long.MaxValue;
        state.BBfx = long.MaxValue;
        state.BBfy = long.MaxValue;
        state.BBfz = long.MaxValue;

        if (state.UseMask)
        {
            ulong m = state.ActiveMask;
            while (m != 0)
            {
                int u = BitOperations.TrailingZeroCount(m);
                m &= m - 1;
                ref var t = ref types[u];
                if (t.MinDim > minGap || t.MaxDim > maxGap) continue;

                int oCount = t.OrientCount;
                for (int o = 0; o < oCount; o++)
                {
                    ref readonly var ori = ref t.Orients[o];
                    if (ori.Dx <= hmx && ori.Dy <= hmy && ori.Dz <= hmz)
                    {
                        AnalyzeFittingBoxScaled(ref state, u, ori.OrigIdx, hmx, hy, hmy, hz, ori.Dx, ori.Dy, ori.Dz);
                        if (state.Bfy == 0 && state.Bfx == 0 && state.Bfz == 0)
                        {
                            return;
                        }
                    }
                }
            }
        }
        else
        {
            for (int u = 0; u < types.Length; u++)
            {
                ref var t = ref types[u];
                if (t.RemainingCount <= 0 || t.MinDim > minGap || t.MaxDim > maxGap) continue;

                int oCount = t.OrientCount;
                for (int o = 0; o < oCount; o++)
                {
                    ref readonly var ori = ref t.Orients[o];
                    if (ori.Dx <= hmx && ori.Dy <= hmy && ori.Dz <= hmz)
                    {
                        AnalyzeFittingBoxScaled(ref state, u, ori.OrigIdx, hmx, hy, hmy, hz, ori.Dx, ori.Dy, ori.Dz);
                        if (state.Bfy == 0 && state.Bfx == 0 && state.Bfz == 0)
                        {
                            return;
                        }
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AnalyzeFittingBoxScaled(
        ref ScaledSolverState state,
        int typeIdx, byte origIdx,
        long hmx, long hy, long hmy, long hz,
        long dim1, long dim2, long dim3)
    {
        if (dim2 <= hy)
        {
            long sy = hmy - dim2;
            if (sy > state.Bfy) return;
            long sx = hmx - dim1;
            if (sy == state.Bfy && sx > state.Bfx) return;
            long sz = Math.Abs(hz - dim3);
            if (sy < state.Bfy || sx < state.Bfx || sz < state.Bfz)
            {
                state.BoxX = dim1;
                state.BoxY = dim2;
                state.BoxZ = dim3;
                state.Bfx = sx;
                state.Bfy = sy;
                state.Bfz = sz;
                state.BoxType = typeIdx;
                state.BoxOrient = origIdx;
            }
        }
        else
        {
            long sy = dim2 - hy;
            if (sy > state.BBfy) return;
            long sx = hmx - dim1;
            if (sy == state.BBfy && sx > state.BBfx) return;
            long sz = Math.Abs(hz - dim3);
            if (sy < state.BBfy || sx < state.BBfx || sz < state.BBfz)
            {
                state.BBoxX = dim1;
                state.BBoxY = dim2;
                state.BBoxZ = dim3;
                state.BBfx = sx;
                state.BBfy = sy;
                state.BBfz = sz;
                state.BBoxType = typeIdx;
                state.BBoxOrient = origIdx;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FindSmallestZScaled(Span<ScrapPadNodeScaled> nodes)
    {
        int curr = 0;
        int smallest = 0;
        long minZ = nodes[0].CumZ;

        while (nodes[curr].Post != -1)
        {
            int next = nodes[curr].Post;
            if (nodes[next].CumZ < minZ)
            {
                minZ = nodes[next].CumZ;
                smallest = next;
            }
            curr = next;
        }

        return smallest;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int AllocScrapNode(ref ScaledSolverState state, ref Span<ScrapPadNodeScaled> nodes)
    {
        if (state.ScrapCount >= nodes.Length)
        {
            int newSize = nodes.Length * 2;
            var newArr = ArrayPool<ScrapPadNodeScaled>.Shared.Rent(newSize);
            nodes.CopyTo(newArr);
            if (state.RentedScrap != null)
            {
                ArrayPool<ScrapPadNodeScaled>.Shared.Return(state.RentedScrap);
            }
            state.RentedScrap = newArr;
            nodes = newArr;
        }
        return state.ScrapCount++;
    }

    private static void CheckFoundScaled(ref ScaledSolverState state, Span<ScrapPadNodeScaled> nodes)
    {
        state.Evened = false;

        if (state.BoxType != -1)
        {
            state.CBoxType = state.BoxType;
            state.CBoxOrient = state.BoxOrient;
            state.CBoxX = state.BoxX;
            state.CBoxY = state.BoxY;
            state.CBoxZ = state.BoxZ;
            return;
        }

        int szIdx = state.SmallestZ;
        int pre = nodes[szIdx].Pre;
        int post = nodes[szIdx].Post;

        if (state.BBoxType != -1 && (state.LayerInLayer != 0 || (pre == -1 && post == -1)))
        {
            if (state.LayerInLayer == 0)
            {
                state.PreLayer = state.LayerThickness;
                state.LilZ = nodes[szIdx].CumZ;
            }
            state.CBoxType = state.BBoxType;
            state.CBoxOrient = state.BBoxOrient;
            state.CBoxX = state.BBoxX;
            state.CBoxY = state.BBoxY;
            state.CBoxZ = state.BBoxZ;
            state.LayerInLayer = state.LayerInLayer + state.BBoxY - state.LayerThickness;
            state.LayerThickness = state.BBoxY;
            return;
        }

        if (pre == -1 && post == -1)
        {
            state.LayerDone = true;
            return;
        }

        state.Evened = true;

        if (pre == -1)
        {
            nodes[szIdx].CumX = nodes[post].CumX;
            nodes[szIdx].CumZ = nodes[post].CumZ;
            int postPost = nodes[post].Post;
            nodes[szIdx].Post = postPost;
            if (postPost != -1)
            {
                nodes[postPost].Pre = szIdx;
            }
        }
        else if (post == -1)
        {
            nodes[pre].Post = -1;
            nodes[pre].CumX = nodes[szIdx].CumX;
        }
        else if (nodes[pre].CumZ == nodes[post].CumZ)
        {
            int postPost = nodes[post].Post;
            nodes[pre].Post = postPost;
            if (postPost != -1)
            {
                nodes[postPost].Pre = pre;
            }
            nodes[pre].CumX = nodes[post].CumX;
        }
        else
        {
            nodes[pre].Post = post;
            nodes[post].Pre = pre;
            if (nodes[pre].CumZ < nodes[post].CumZ)
            {
                nodes[pre].CumX = nodes[szIdx].CumX;
            }
        }
    }

    private static decimal PackLayerScaled(
        ref ScaledSolverState state,
        Span<UniqueTypeScaled> types,
        Span<IdRun> runs,
        Span<ScrapPadNodeScaled> initialScrap,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        int bestVariant,
        decimal invScale)
    {
        if (state.LayerThickness == 0)
        {
            state.Packing = false;
            return 0m;
        }

        Span<ScrapPadNodeScaled> nodes = state.RentedScrap != null ? state.RentedScrap : initialScrap;
        nodes[0] = new ScrapPadNodeScaled { CumX = state.Px, CumZ = 0, Pre = -1, Post = -1 };
        state.ScrapCount = 1;

        decimal packedVolDecimal = 0m;

        while (true)
        {
            int szIdx = FindSmallestZScaled(nodes);
            state.SmallestZ = szIdx;
            int pre = nodes[szIdx].Pre;
            int post = nodes[szIdx].Post;

            long coordX = 0;
            long coordY = state.PackedY;
            long coordZ = nodes[szIdx].CumZ;

            if (pre == -1 && post == -1)
            {
                long lenx = nodes[szIdx].CumX;
                long lpz = state.RemainPz - nodes[szIdx].CumZ;
                FindBoxScaled(ref state, types, lenx, state.LayerThickness, state.RemainPy, lpz, lpz, allowLayerInLayer: true);
                CheckFoundScaled(ref state, nodes);
                if (state.LayerDone) break;
                if (state.Evened) continue;

                coordX = 0;
                if (state.CBoxX == nodes[szIdx].CumX)
                {
                    nodes[szIdx].CumZ += state.CBoxZ;
                }
                else
                {
                    int newNode = AllocScrapNode(ref state, ref nodes);
                    nodes[newNode] = new ScrapPadNodeScaled
                    {
                        Pre = szIdx,
                        Post = -1,
                        CumX = nodes[szIdx].CumX,
                        CumZ = nodes[szIdx].CumZ
                    };
                    nodes[szIdx].Post = newNode;
                    nodes[szIdx].CumX = state.CBoxX;
                    nodes[szIdx].CumZ += state.CBoxZ;
                }
            }
            else if (pre == -1)
            {
                long lenx = nodes[szIdx].CumX;
                long lenz = nodes[post].CumZ - nodes[szIdx].CumZ;
                long lpz = state.RemainPz - nodes[szIdx].CumZ;
                FindBoxScaled(ref state, types, lenx, state.LayerThickness, state.RemainPy, lenz, lpz, allowLayerInLayer: state.LayerInLayer != 0);
                CheckFoundScaled(ref state, nodes);
                if (state.LayerDone) break;
                if (state.Evened) continue;

                if (state.CBoxX == nodes[szIdx].CumX)
                {
                    coordX = 0;
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[post].CumZ)
                    {
                        nodes[szIdx].CumZ = nodes[post].CumZ;
                        nodes[szIdx].CumX = nodes[post].CumX;
                        int postPost = nodes[post].Post;
                        nodes[szIdx].Post = postPost;
                        if (postPost != -1) nodes[postPost].Pre = szIdx;
                    }
                    else
                    {
                        nodes[szIdx].CumZ += state.CBoxZ;
                    }
                }
                else
                {
                    coordX = nodes[szIdx].CumX - state.CBoxX;
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[post].CumZ)
                    {
                        nodes[szIdx].CumX -= state.CBoxX;
                    }
                    else
                    {
                        int newNode = AllocScrapNode(ref state, ref nodes);
                        nodes[newNode] = new ScrapPadNodeScaled
                        {
                            Pre = szIdx,
                            Post = post,
                            CumX = nodes[szIdx].CumX,
                            CumZ = nodes[szIdx].CumZ + state.CBoxZ
                        };
                        nodes[post].Pre = newNode;
                        nodes[szIdx].Post = newNode;
                        nodes[szIdx].CumX -= state.CBoxX;
                    }
                }
            }
            else if (post == -1)
            {
                long lenx = nodes[szIdx].CumX - nodes[pre].CumX;
                long lenz = nodes[pre].CumZ - nodes[szIdx].CumZ;
                long lpz = state.RemainPz - nodes[szIdx].CumZ;
                FindBoxScaled(ref state, types, lenx, state.LayerThickness, state.RemainPy, lenz, lpz, allowLayerInLayer: state.LayerInLayer != 0);
                CheckFoundScaled(ref state, nodes);
                if (state.LayerDone) break;
                if (state.Evened) continue;

                coordX = nodes[pre].CumX;
                if (state.CBoxX == nodes[szIdx].CumX - nodes[pre].CumX)
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ)
                    {
                        nodes[pre].CumX = nodes[szIdx].CumX;
                        nodes[pre].Post = -1;
                    }
                    else
                    {
                        nodes[szIdx].CumZ += state.CBoxZ;
                    }
                }
                else
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ)
                    {
                        nodes[pre].CumX += state.CBoxX;
                    }
                    else
                    {
                        int newNode = AllocScrapNode(ref state, ref nodes);
                        nodes[newNode] = new ScrapPadNodeScaled
                        {
                            Pre = pre,
                            Post = szIdx,
                            CumX = nodes[pre].CumX + state.CBoxX,
                            CumZ = nodes[szIdx].CumZ + state.CBoxZ
                        };
                        nodes[pre].Post = newNode;
                        nodes[szIdx].Pre = newNode;
                    }
                }
            }
            else if (nodes[pre].CumZ == nodes[post].CumZ)
            {
                long lenx = nodes[szIdx].CumX - nodes[pre].CumX;
                long lenz = nodes[pre].CumZ - nodes[szIdx].CumZ;
                long lpz = state.RemainPz - nodes[szIdx].CumZ;
                FindBoxScaled(ref state, types, lenx, state.LayerThickness, state.RemainPy, lenz, lpz, allowLayerInLayer: state.LayerInLayer != 0);
                CheckFoundScaled(ref state, nodes);
                if (state.LayerDone) break;
                if (state.Evened) continue;

                if (state.CBoxX == nodes[szIdx].CumX - nodes[pre].CumX)
                {
                    coordX = nodes[pre].CumX;
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[post].CumZ)
                    {
                        nodes[pre].CumX = nodes[post].CumX;
                        int postPost = nodes[post].Post;
                        nodes[pre].Post = postPost;
                        if (postPost != -1) nodes[postPost].Pre = pre;
                    }
                    else
                    {
                        nodes[szIdx].CumZ += state.CBoxZ;
                    }
                }
                else if (nodes[pre].CumX < state.Px - nodes[szIdx].CumX)
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ)
                    {
                        nodes[szIdx].CumX -= state.CBoxX;
                        coordX = nodes[szIdx].CumX;
                    }
                    else
                    {
                        coordX = nodes[pre].CumX;
                        int newNode = AllocScrapNode(ref state, ref nodes);
                        nodes[newNode] = new ScrapPadNodeScaled
                        {
                            Pre = pre,
                            Post = szIdx,
                            CumX = nodes[pre].CumX + state.CBoxX,
                            CumZ = nodes[szIdx].CumZ + state.CBoxZ
                        };
                        nodes[pre].Post = newNode;
                        nodes[szIdx].Pre = newNode;
                    }
                }
                else
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ)
                    {
                        nodes[pre].CumX += state.CBoxX;
                        coordX = nodes[pre].CumX;
                    }
                    else
                    {
                        coordX = nodes[szIdx].CumX - state.CBoxX;
                        int newNode = AllocScrapNode(ref state, ref nodes);
                        nodes[newNode] = new ScrapPadNodeScaled
                        {
                            Pre = szIdx,
                            Post = post,
                            CumX = nodes[szIdx].CumX,
                            CumZ = nodes[szIdx].CumZ + state.CBoxZ
                        };
                        nodes[post].Pre = newNode;
                        nodes[szIdx].Post = newNode;
                        nodes[szIdx].CumX -= state.CBoxX;
                    }
                }
            }
            else
            {
                long lenx = nodes[szIdx].CumX - nodes[pre].CumX;
                long lenz = nodes[pre].CumZ - nodes[szIdx].CumZ;
                long lpz = state.RemainPz - nodes[szIdx].CumZ;
                FindBoxScaled(ref state, types, lenx, state.LayerThickness, state.RemainPy, lenz, lpz, allowLayerInLayer: state.LayerInLayer != 0);
                CheckFoundScaled(ref state, nodes);
                if (state.LayerDone) break;
                if (state.Evened) continue;

                coordX = nodes[pre].CumX;
                if (state.CBoxX == nodes[szIdx].CumX - nodes[pre].CumX)
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ)
                    {
                        nodes[pre].CumX = nodes[szIdx].CumX;
                        nodes[pre].Post = post;
                        nodes[post].Pre = pre;
                    }
                    else
                    {
                        nodes[szIdx].CumZ += state.CBoxZ;
                    }
                }
                else
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ)
                    {
                        nodes[pre].CumX += state.CBoxX;
                    }
                    else if (nodes[szIdx].CumZ + state.CBoxZ == nodes[post].CumZ)
                    {
                        coordX = nodes[szIdx].CumX - state.CBoxX;
                        nodes[szIdx].CumX -= state.CBoxX;
                    }
                    else
                    {
                        int newNode = AllocScrapNode(ref state, ref nodes);
                        nodes[newNode] = new ScrapPadNodeScaled
                        {
                            Pre = pre,
                            Post = szIdx,
                            CumX = nodes[pre].CumX + state.CBoxX,
                            CumZ = nodes[szIdx].CumZ + state.CBoxZ
                        };
                        nodes[pre].Post = newNode;
                        nodes[szIdx].Pre = newNode;
                    }
                }
            }

            // Record packed item
            ref var packedType = ref types[state.CBoxType];
            if (--packedType.RemainingCount == 0 && state.UseMask)
            {
                state.ActiveMask &= ~(1UL << state.CBoxType);
            }
            state.PackedVolume += packedType.Volume;
            int emitIdx = state.PackedItemCount++;

            if (state.PackingBest)
            {
                packedVolDecimal += packedType.OrigD1 * packedType.OrigD2 * packedType.OrigD3;

                if (writePlacements || !packedPerSpec.IsEmpty)
                {
                    if (packedType.CurrentRunRemaining == 0)
                    {
                        packedType.CurrentRunOffset++;
                        packedType.CurrentRunRemaining = runs[packedType.RunStart + packedType.CurrentRunOffset].Count;
                    }
                    ref readonly var run = ref runs[packedType.RunStart + packedType.CurrentRunOffset];
                    packedType.CurrentRunRemaining--;

                    if (!packedPerSpec.IsEmpty)
                    {
                        packedPerSpec[run.SpecIndex]++;
                    }

                    if (writePlacements)
                    {
                        packedType.GetOriginalDims(state.CBoxOrient, out decimal odx, out decimal ody, out decimal odz);
                        MapVariantCoordinates(
                            bestVariant,
                            coordX * invScale, coordY * invScale, coordZ * invScale,
                            odx, ody, odz,
                            out decimal outX, out decimal outY, out decimal outZ,
                            out decimal outDx, out decimal outDy, out decimal outDz);

                        destinationPlacements[emitIdx] = new PackedItemPlacement(
                            run.UserId,
                            packedType.OrigD1, packedType.OrigD2, packedType.OrigD3,
                            outX, outY, outZ,
                            outDx, outDy, outDz);
                    }
                }

                if (state.PackedItemCount == state.TotalValidItems || state.PackedVolume == state.TotalContainerVolume)
                {
                    state.Packing = false;
                    break;
                }
            }
            else
            {
                if (state.PackedVolume == state.TotalContainerVolume || state.PackedVolume == state.TotalItemVolume)
                {
                    state.Packing = false;
                    state.HundredPercentPacked = true;
                    break;
                }
            }
        }

        return packedVolDecimal;
    }

    private static decimal ComputeExactDecimalVolumeFromScaledReport(
        ref ScaledSolverState state,
        Span<UniqueTypeScaled> types,
        Span<IdRun> runs,
        int bestVariant,
        long bestLayerThickness,
        long sL, long sW, long sH,
        Span<ScrapPadNodeScaled> initialScrap)
    {
        return ReplayBestScaled(
            ref state, types, runs, bestVariant, bestLayerThickness,
            sL, sW, sH, 1L, initialScrap,
            Span<PackedItemPlacement>.Empty, Span<int>.Empty,
            writePlacements: false, out _);
    }

    private static decimal ReplayBestScaled(
        ref ScaledSolverState state,
        Span<UniqueTypeScaled> types,
        Span<IdRun> runs,
        int bestVariant,
        long bestLayerThickness,
        long sL, long sW, long sH, long scale,
        Span<ScrapPadNodeScaled> initialScrap,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements)
    {
        if (!state.AllFreeRotation)
        {
            for (int u = 0; u < types.Length; u++)
            {
                types[u].InitOrientationsForVariant(bestVariant);
            }
        }

        GetVariantContainerDims(bestVariant, sL, sW, sH, out long vpx, out long vpy, out long vpz);
        state.Px = vpx;
        state.Py = vpy;
        state.Pz = vpz;
        state.PackingBest = true;
        state.HundredPercentPacked = false;
        state.PackedVolume = 0;
        state.PackedItemCount = 0;
        state.PackedY = 0;
        state.Packing = true;
        state.LayerThickness = bestLayerThickness;
        state.RemainPy = vpy;
        state.RemainPz = vpz;

        ResetTypesForIteration(types, runs);
        state.ActiveMask = types.Length >= 64 ? ulong.MaxValue : (1UL << types.Length) - 1UL;

        decimal invScale = 1m / scale;
        decimal totalVol = 0m;

        do
        {
            state.LayerInLayer = 0;
            state.LayerDone = false;
            totalVol += PackLayerScaled(ref state, types, runs, initialScrap, destinationPlacements, packedPerSpec, writePlacements, bestVariant, invScale);
            state.PackedY += state.LayerThickness;
            state.RemainPy = vpy - state.PackedY;

            if (state.LayerInLayer > 0 && state.Packing)
            {
                state.PrePackedY = state.PackedY;
                state.PreRemainPy = state.RemainPy;
                state.RemainPy = state.LayerThickness - state.PreLayer;
                state.PackedY = state.PackedY - state.LayerThickness + state.PreLayer;
                state.RemainPz = state.LilZ;
                state.LayerThickness = state.LayerInLayer;
                state.LayerDone = false;
                totalVol += PackLayerScaled(ref state, types, runs, initialScrap, destinationPlacements, packedPerSpec, writePlacements, bestVariant, invScale);
                state.PackedY = state.PrePackedY;
                state.RemainPy = state.PreRemainPy;
                state.RemainPz = vpz;
            }

            if (state.Packing)
            {
                FindNextLayerScaled(ref state, types);
            }
        }
        while (state.Packing);

        writtenPlacements = writePlacements ? state.PackedItemCount : 0;
        return totalVol;
    }

    #endregion

    #region Exact Decimal Fallback (for >6 decimal place inputs or extreme magnitudes)

    private struct OrientEntryDecimal
    {
        public decimal Dx, Dy, Dz;
    }

    [InlineArray(6)]
    private struct OrientArray6Decimal
    {
        private OrientEntryDecimal _element0;
    }

    private struct UniqueTypeDecimal
    {
        public decimal D1, D2, D3;
        public decimal Volume;
        public int TotalCount;
        public int RemainingCount;
        public int RunStart;
        public int RunCount;
        public int CurrentRunOffset;
        public int CurrentRunRemaining;
        public byte AllowedMask;
        public int OrientCount;
        public OrientArray6Decimal Orients;

        public void InitOrientationsForVariant(int variant)
        {
            byte solverMask = OrientationMath.GetSolverOrigIdxMaskForVariant(variant, (ItemOrientations)AllowedMask);
            OrientCount = 0;
            if ((solverMask & (1 << 0)) != 0) TryAddOrient(D1, D2, D3);
            if ((solverMask & (1 << 1)) != 0) TryAddOrient(D1, D3, D2);
            if ((solverMask & (1 << 2)) != 0) TryAddOrient(D2, D1, D3);
            if ((solverMask & (1 << 3)) != 0) TryAddOrient(D2, D3, D1);
            if ((solverMask & (1 << 4)) != 0) TryAddOrient(D3, D1, D2);
            if ((solverMask & (1 << 5)) != 0) TryAddOrient(D3, D2, D1);
        }

        private void TryAddOrient(decimal x, decimal y, decimal z)
        {
            for (int i = 0; i < OrientCount; i++)
            {
                ref readonly var e = ref Orients[i];
                if (e.Dx == x && e.Dy == y && e.Dz == z)
                {
                    return;
                }
            }

            Orients[OrientCount++] = new OrientEntryDecimal { Dx = x, Dy = y, Dz = z };
        }
    }

    private struct ScrapPadNodeDecimal
    {
        public decimal CumX;
        public decimal CumZ;
        public int Pre;
        public int Post;
    }

    private struct CandidateLayerDecimal
    {
        public decimal LayerDim;
        public decimal LayerEval;
    }

    private struct DecimalSolverState
    {
        public decimal Px, Py, Pz;
        public decimal LayerThickness;
        public decimal RemainPy, RemainPz;
        public decimal PackedY;
        public decimal PreLayer, PrePackedY, PreRemainPy, LilZ, LayerInLayer;

        public decimal BoxX, BoxY, BoxZ, Bfx, Bfy, Bfz;
        public int BoxType;

        public decimal BBoxX, BBoxY, BBoxZ, BBfx, BBfy, BBfz;
        public int BBoxType;

        public decimal CBoxX, CBoxY, CBoxZ;
        public int CBoxType;

        public bool Packing;
        public bool LayerDone;
        public bool Evened;
        public bool PackingBest;
        public bool HundredPercentPacked;
        public bool AllFreeRotation;

        public decimal PackedVolume;
        public decimal TotalContainerVolume;
        public decimal TotalItemVolume;
        public int PackedItemCount;
        public int TotalValidItems;

        public int SmallestZ;
        public int ScrapCount;
        public ScrapPadNodeDecimal[]? RentedScrap;
    }

    private static FastPackSummary SolveDecimalFallback(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        int totalItemCount,
        int totalValidCount,
        decimal containerVol,
        decimal totalItemVol,
        bool anyInvalidItem,
        bool allFreeRotation,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements)
    {
        writtenPlacements = 0;

        int maxSpecs = items.Length;
        var types = new UniqueTypeDecimal[maxSpecs];
        var runsTemp = new IdRun[maxSpecs];
        var specNextRun = new int[maxSpecs];
        var typeLastRun = new int[maxSpecs];
        Array.Fill(specNextRun, -1);
        Array.Fill(typeLastRun, -1);

        int typeCount = 0;
        int runWriteCount = 0;

        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var spec = ref items[i];
            if (spec.Quantity <= 0 || spec.Dim1 <= 0m || spec.Dim2 <= 0m || spec.Dim3 <= 0m) continue;

            byte allowedMask = (byte)OrientationMath.Normalize(spec.AllowedOrientations);
            if (allowedMask == 0) continue;

            int found = -1;
            for (int u = 0; u < typeCount; u++)
            {
                if (types[u].D1 == spec.Dim1 && types[u].D2 == spec.Dim2 && types[u].D3 == spec.Dim3 && types[u].AllowedMask == allowedMask)
                {
                    found = u;
                    break;
                }
            }

            if (found == -1)
            {
                found = typeCount++;
                types[found] = new UniqueTypeDecimal
                {
                    D1 = spec.Dim1,
                    D2 = spec.Dim2,
                    D3 = spec.Dim3,
                    Volume = spec.Dim1 * spec.Dim2 * spec.Dim3,
                    RunStart = -1,
                    AllowedMask = allowedMask
                };
            }

            int runIdx = runWriteCount++;
            runsTemp[runIdx] = new IdRun { SpecIndex = i, UserId = spec.Id, Count = spec.Quantity };
            if (types[found].RunStart == -1) types[found].RunStart = runIdx;
            else specNextRun[typeLastRun[found]] = runIdx;
            typeLastRun[found] = runIdx;
            types[found].RunCount++;
            types[found].TotalCount += spec.Quantity;
        }

        var runs = new IdRun[runWriteCount];
        int fp = 0;
        decimal validItemVol = 0m;
        for (int u = 0; u < typeCount; u++)
        {
            validItemVol += types[u].Volume * types[u].TotalCount;
            int curr = types[u].RunStart;
            types[u].RunStart = fp;
            while (curr != -1)
            {
                runs[fp++] = runsTemp[curr];
                curr = specNextRun[curr];
            }
        }

        var activeTypes = types.AsSpan(0, typeCount);
        var layers = new CandidateLayerDecimal[typeCount * 3];
        var initialScrap = new ScrapPadNodeDecimal[128];

        var state = new DecimalSolverState
        {
            TotalContainerVolume = container.Length * container.Height * container.Width,
            TotalItemVolume = validItemVol,
            TotalValidItems = totalValidCount,
            AllFreeRotation = allFreeRotation
        };

        decimal bestVolume = 0m;
        int bestVariant = 0;
        decimal bestLayerThickness = 0m;
        int bestPackedCount = 0;

        Span<(decimal px, decimal py, decimal pz)> seenVariants = stackalloc (decimal, decimal, decimal)[6];
        int seenCount = 0;

        for (int variant = 1; variant <= 6; variant++)
        {
            GetVariantContainerDimsDecimal(variant, container.Length, container.Width, container.Height, out decimal vpx, out decimal vpy, out decimal vpz);
            if (allFreeRotation)
            {
                bool dup = false;
                for (int s = 0; s < seenCount; s++)
                {
                    if (seenVariants[s].px == vpx && seenVariants[s].py == vpy && seenVariants[s].pz == vpz)
                    {
                        dup = true;
                        break;
                    }
                }
                if (dup) continue;
                seenVariants[seenCount++] = (vpx, vpy, vpz);
            }
            else
            {
                for (int u = 0; u < activeTypes.Length; u++)
                {
                    activeTypes[u].InitOrientationsForVariant(variant);
                }
            }

            state.Px = vpx; state.Py = vpy; state.Pz = vpz;
            int layerCount = allFreeRotation
                ? ListCandidateLayersDecimal(activeTypes, vpx, vpy, vpz, layers)
                : ListCandidateLayersDecimalConstrained(activeTypes, vpx, vpy, vpz, layers);
            if (layerCount == 0) continue;

            for (int i = 1; i < layerCount; i++)
            {
                var key = layers[i];
                int j = i - 1;
                while (j >= 0 && layers[j].LayerEval > key.LayerEval) { layers[j + 1] = layers[j]; j--; }
                layers[j + 1] = key;
            }

            for (int li = 0; li < layerCount; li++)
            {
                for (int u = 0; u < activeTypes.Length; u++)
                {
                    activeTypes[u].RemainingCount = activeTypes[u].TotalCount;
                    activeTypes[u].CurrentRunOffset = 0;
                    activeTypes[u].CurrentRunRemaining = runs[activeTypes[u].RunStart].Count;
                }

                state.PackedVolume = 0m;
                state.PackedItemCount = 0;
                state.PackedY = 0m;
                state.Packing = true;
                state.LayerThickness = layers[li].LayerDim;
                state.RemainPy = vpy;
                state.RemainPz = vpz;

                do
                {
                    state.LayerInLayer = 0m;
                    state.LayerDone = false;
                    PackLayerDecimal(ref state, activeTypes, runs, initialScrap, destinationPlacements, packedPerSpec, false, 0);
                    state.PackedY += state.LayerThickness;
                    state.RemainPy = vpy - state.PackedY;

                    if (state.LayerInLayer != 0m && !state.HundredPercentPacked)
                    {
                        state.PrePackedY = state.PackedY;
                        state.PreRemainPy = state.RemainPy;
                        state.RemainPy = state.LayerThickness - state.PreLayer;
                        state.PackedY = state.PackedY - state.LayerThickness + state.PreLayer;
                        state.RemainPz = state.LilZ;
                        state.LayerThickness = state.LayerInLayer;
                        state.LayerDone = false;
                        PackLayerDecimal(ref state, activeTypes, runs, initialScrap, destinationPlacements, packedPerSpec, false, 0);
                        state.PackedY = state.PrePackedY;
                        state.RemainPy = state.PreRemainPy;
                        state.RemainPz = vpz;
                    }

                    if (!state.HundredPercentPacked)
                    {
                        FindNextLayerDecimal(ref state, activeTypes);
                    }
                }
                while (state.Packing);

                if (state.PackedVolume > bestVolume)
                {
                    bestVolume = state.PackedVolume;
                    bestVariant = variant;
                    bestLayerThickness = layers[li].LayerDim;
                    bestPackedCount = state.PackedItemCount;
                }

                if (state.HundredPercentPacked) break;
            }

            if (state.HundredPercentPacked) break;
        }

        if (bestVariant == 0 || bestPackedCount == 0)
        {
            return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
        }

        if (writePlacements && destinationPlacements.Length < bestPackedCount)
        {
            throw new ArgumentException("Destination span is smaller than packed item count.", nameof(destinationPlacements));
        }

        if (!allFreeRotation)
        {
            for (int u = 0; u < activeTypes.Length; u++)
            {
                activeTypes[u].InitOrientationsForVariant(bestVariant);
            }
        }

        GetVariantContainerDimsDecimal(bestVariant, container.Length, container.Width, container.Height, out decimal bpx, out decimal bpy, out decimal bpz);
        state.Px = bpx; state.Py = bpy; state.Pz = bpz;
        state.PackingBest = true;
        state.HundredPercentPacked = false;
        state.PackedVolume = 0m;
        state.PackedItemCount = 0;
        state.PackedY = 0m;
        state.Packing = true;
        state.LayerThickness = bestLayerThickness;
        state.RemainPy = bpy;
        state.RemainPz = bpz;

        for (int u = 0; u < activeTypes.Length; u++)
        {
            activeTypes[u].RemainingCount = activeTypes[u].TotalCount;
            activeTypes[u].CurrentRunOffset = 0;
            activeTypes[u].CurrentRunRemaining = runs[activeTypes[u].RunStart].Count;
        }

        do
        {
            state.LayerInLayer = 0m;
            state.LayerDone = false;
            PackLayerDecimal(ref state, activeTypes, runs, initialScrap, destinationPlacements, packedPerSpec, writePlacements, bestVariant);
            state.PackedY += state.LayerThickness;
            state.RemainPy = bpy - state.PackedY;

            if (state.LayerInLayer > 0m && state.Packing)
            {
                state.PrePackedY = state.PackedY;
                state.PreRemainPy = state.RemainPy;
                state.RemainPy = state.LayerThickness - state.PreLayer;
                state.PackedY = state.PackedY - state.LayerThickness + state.PreLayer;
                state.RemainPz = state.LilZ;
                state.LayerThickness = state.LayerInLayer;
                state.LayerDone = false;
                PackLayerDecimal(ref state, activeTypes, runs, initialScrap, destinationPlacements, packedPerSpec, writePlacements, bestVariant);
                state.PackedY = state.PrePackedY;
                state.RemainPy = state.PreRemainPy;
                state.RemainPz = bpz;
            }

            if (state.Packing) FindNextLayerDecimal(ref state, activeTypes);
        }
        while (state.Packing);

        writtenPlacements = writePlacements ? state.PackedItemCount : 0;
        return BuildSummary(
            isCompletePack: !anyInvalidItem && state.PackedItemCount == totalValidCount,
            totalItemCount: totalItemCount,
            packedCount: state.PackedItemCount,
            packedVol: state.PackedVolume,
            containerVol: containerVol,
            totalItemVol: totalItemVol);
    }

    private static void GetVariantContainerDimsDecimal(int variant, decimal l, decimal w, decimal h, out decimal px, out decimal py, out decimal pz)
    {
        switch (variant)
        {
            case 1: px = l; py = h; pz = w; return;
            case 2: px = w; py = h; pz = l; return;
            case 3: px = w; py = l; pz = h; return;
            case 4: px = h; py = l; pz = w; return;
            case 5: px = l; py = w; pz = h; return;
            default: px = h; py = w; pz = l; return;
        }
    }

    private static int ListCandidateLayersDecimal(Span<UniqueTypeDecimal> types, decimal px, decimal py, decimal pz, Span<CandidateLayerDecimal> layers)
    {
        int len = 0;
        for (int u = 0; u < types.Length; u++)
        {
            ref readonly var tu = ref types[u];
            for (int y = 0; y < 3; y++)
            {
                decimal exdim = y == 0 ? tu.D1 : y == 1 ? tu.D2 : tu.D3;
                decimal dim2 = y == 0 ? tu.D2 : tu.D1;
                decimal dim3 = y == 2 ? tu.D2 : tu.D3;

                if (exdim > py || !((dim2 <= px && dim3 <= pz) || (dim3 <= px && dim2 <= pz))) continue;
                bool exists = false;
                for (int i = 0; i < len; i++) { if (layers[i].LayerDim == exdim) { exists = true; break; } }
                if (exists) continue;

                decimal eval = 0m;
                for (int v = 0; v < types.Length; v++)
                {
                    ref readonly var tv = ref types[v];
                    decimal minD = Math.Min(Math.Abs(exdim - tv.D1), Math.Min(Math.Abs(exdim - tv.D2), Math.Abs(exdim - tv.D3)));
                    eval += minD * tv.TotalCount;
                }
                layers[len++] = new CandidateLayerDecimal { LayerDim = exdim, LayerEval = eval };
            }
        }
        return len;
    }

    private static int ListCandidateLayersDecimalConstrained(Span<UniqueTypeDecimal> types, decimal px, decimal py, decimal pz, Span<CandidateLayerDecimal> layers)
    {
        int len = 0;
        for (int u = 0; u < types.Length; u++)
        {
            ref readonly var tu = ref types[u];
            int oCount = tu.OrientCount;
            for (int o = 0; o < oCount; o++)
            {
                ref readonly var ori = ref tu.Orients[o];
                decimal exdim = ori.Dy;
                if (exdim > py || ori.Dx > px || ori.Dz > pz) continue;

                bool exists = false;
                for (int i = 0; i < len; i++) { if (layers[i].LayerDim == exdim) { exists = true; break; } }
                if (exists) continue;

                decimal eval = 0m;
                for (int v = 0; v < types.Length; v++)
                {
                    ref readonly var tv = ref types[v];
                    int voCount = tv.OrientCount;
                    decimal minD = Math.Abs(exdim - tv.Orients[0].Dy);
                    for (int vo = 1; vo < voCount; vo++)
                    {
                        decimal diff = Math.Abs(exdim - tv.Orients[vo].Dy);
                        if (diff < minD) minD = diff;
                    }
                    eval += minD * tv.TotalCount;
                }
                layers[len++] = new CandidateLayerDecimal { LayerDim = exdim, LayerEval = eval };
            }
        }
        return len;
    }

    private static void FindNextLayerDecimal(ref DecimalSolverState state, Span<UniqueTypeDecimal> types)
    {
        decimal eval = decimal.MaxValue;
        decimal bestThickness = 0m;

        if (state.AllFreeRotation)
        {
            for (int u = 0; u < types.Length; u++)
            {
                ref readonly var tu = ref types[u];
                if (tu.RemainingCount <= 0) continue;
                for (int y = 0; y < 3; y++)
                {
                    decimal exdim = y == 0 ? tu.D1 : y == 1 ? tu.D2 : tu.D3;
                    decimal dim2 = y == 0 ? tu.D2 : tu.D1;
                    decimal dim3 = y == 2 ? tu.D2 : tu.D3;
                    if (exdim > state.RemainPy || !((dim2 <= state.Px && dim3 <= state.Pz) || (dim3 <= state.Px && dim2 <= state.Pz))) continue;

                    decimal layereval = 0m;
                    for (int v = 0; v < types.Length; v++)
                    {
                        ref readonly var tv = ref types[v];
                        if (tv.RemainingCount <= 0) continue;
                        decimal minD = Math.Min(Math.Abs(exdim - tv.D1), Math.Min(Math.Abs(exdim - tv.D2), Math.Abs(exdim - tv.D3)));
                        layereval += minD * tv.RemainingCount;
                    }
                    if (layereval < eval) { eval = layereval; bestThickness = exdim; }
                }
            }
        }
        else
        {
            for (int u = 0; u < types.Length; u++)
            {
                ref readonly var tu = ref types[u];
                if (tu.RemainingCount <= 0) continue;
                int oCount = tu.OrientCount;
                for (int o = 0; o < oCount; o++)
                {
                    ref readonly var ori = ref tu.Orients[o];
                    decimal exdim = ori.Dy;
                    if (exdim > state.RemainPy || ori.Dx > state.Px || ori.Dz > state.Pz) continue;

                    decimal layereval = 0m;
                    for (int v = 0; v < types.Length; v++)
                    {
                        ref readonly var tv = ref types[v];
                        if (tv.RemainingCount <= 0) continue;
                        int voCount = tv.OrientCount;
                        decimal minD = Math.Abs(exdim - tv.Orients[0].Dy);
                        for (int vo = 1; vo < voCount; vo++)
                        {
                            decimal diff = Math.Abs(exdim - tv.Orients[vo].Dy);
                            if (diff < minD) minD = diff;
                        }
                        layereval += minD * tv.RemainingCount;
                    }
                    if (layereval < eval) { eval = layereval; bestThickness = exdim; }
                }
            }
        }

        state.LayerThickness = bestThickness;
        if (bestThickness == 0m || bestThickness > state.RemainPy) state.Packing = false;
    }

    private static void FindBoxDecimal(ref DecimalSolverState state, Span<UniqueTypeDecimal> types, decimal hmx, decimal hy, decimal hmy, decimal hz, decimal hmz)
    {
        state.Bfx = state.Bfy = state.Bfz = decimal.MaxValue;
        state.BBfx = state.BBfy = state.BBfz = decimal.MaxValue;
        state.BoxType = -1;
        state.BBoxType = -1;

        if (state.AllFreeRotation)
        {
            for (int u = 0; u < types.Length; u++)
            {
                ref readonly var t = ref types[u];
                if (t.RemainingCount <= 0) continue;
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, t.D1, t.D2, t.D3);
                if (t.D1 == t.D3 && t.D3 == t.D2) continue;
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, t.D1, t.D3, t.D2);
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, t.D2, t.D1, t.D3);
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, t.D2, t.D3, t.D1);
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, t.D3, t.D1, t.D2);
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, t.D3, t.D2, t.D1);
            }
        }
        else
        {
            for (int u = 0; u < types.Length; u++)
            {
                ref readonly var t = ref types[u];
                if (t.RemainingCount <= 0) continue;
                int oCount = t.OrientCount;
                for (int o = 0; o < oCount; o++)
                {
                    ref readonly var ori = ref t.Orients[o];
                    AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, ori.Dx, ori.Dy, ori.Dz);
                }
            }
        }
    }

    private static void AnalyzeBoxDecimal(ref DecimalSolverState state, int typeIdx, decimal hmx, decimal hy, decimal hmy, decimal hz, decimal hmz, decimal dim1, decimal dim2, decimal dim3)
    {
        if (dim1 > hmx || dim2 > hmy || dim3 > hmz) return;
        decimal sx = hmx - dim1, sz = Math.Abs(hz - dim3);
        if (dim2 <= hy)
        {
            decimal sy = hmy - dim2;
            if (sy < state.Bfy || (sy == state.Bfy && (sx < state.Bfx || (sx == state.Bfx && sz < state.Bfz))))
            {
                state.BoxX = dim1; state.BoxY = dim2; state.BoxZ = dim3;
                state.Bfx = sx; state.Bfy = sy; state.Bfz = sz; state.BoxType = typeIdx;
            }
        }
        else
        {
            decimal sy = dim2 - hy;
            if (sy < state.BBfy || (sy == state.BBfy && (sx < state.BBfx || (sx == state.BBfx && sz < state.BBfz))))
            {
                state.BBoxX = dim1; state.BBoxY = dim2; state.BBoxZ = dim3;
                state.BBfx = sx; state.BBfy = sy; state.BBfz = sz; state.BBoxType = typeIdx;
            }
        }
    }

    private static void PackLayerDecimal(
        ref DecimalSolverState state,
        Span<UniqueTypeDecimal> types,
        Span<IdRun> runs,
        ScrapPadNodeDecimal[] initialScrap,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        int bestVariant)
    {
        if (state.LayerThickness == 0m) { state.Packing = false; return; }
        ScrapPadNodeDecimal[] nodes = state.RentedScrap ?? initialScrap;
        nodes[0] = new ScrapPadNodeDecimal { CumX = state.Px, CumZ = 0m, Pre = -1, Post = -1 };
        state.ScrapCount = 1;

        while (true)
        {
            int curr = 0, szIdx = 0; decimal minZ = nodes[0].CumZ;
            while (nodes[curr].Post != -1)
            {
                int next = nodes[curr].Post;
                if (nodes[next].CumZ < minZ) { minZ = nodes[next].CumZ; szIdx = next; }
                curr = next;
            }
            state.SmallestZ = szIdx;
            int pre = nodes[szIdx].Pre, post = nodes[szIdx].Post;

            decimal lenx = pre == -1 ? nodes[szIdx].CumX : nodes[szIdx].CumX - nodes[pre].CumX;
            decimal lpz = state.RemainPz - nodes[szIdx].CumZ;
            decimal lenz = (pre == -1 && post == -1) ? lpz : (pre == -1 ? nodes[post].CumZ - nodes[szIdx].CumZ : nodes[pre].CumZ - nodes[szIdx].CumZ);
            FindBoxDecimal(ref state, types, lenx, state.LayerThickness, state.RemainPy, lenz, lpz);

            state.Evened = false;
            if (state.BoxType != -1)
            {
                state.CBoxType = state.BoxType; state.CBoxX = state.BoxX; state.CBoxY = state.BoxY; state.CBoxZ = state.BoxZ;
            }
            else if (state.BBoxType != -1 && (state.LayerInLayer != 0m || (pre == -1 && post == -1)))
            {
                if (state.LayerInLayer == 0m) { state.PreLayer = state.LayerThickness; state.LilZ = nodes[szIdx].CumZ; }
                state.CBoxType = state.BBoxType; state.CBoxX = state.BBoxX; state.CBoxY = state.BBoxY; state.CBoxZ = state.BBoxZ;
                state.LayerInLayer += state.BBoxY - state.LayerThickness;
                state.LayerThickness = state.BBoxY;
            }
            else if (pre == -1 && post == -1) { state.LayerDone = true; break; }
            else
            {
                state.Evened = true;
                if (pre == -1)
                {
                    nodes[szIdx].CumX = nodes[post].CumX; nodes[szIdx].CumZ = nodes[post].CumZ;
                    int pp = nodes[post].Post; nodes[szIdx].Post = pp; if (pp != -1) nodes[pp].Pre = szIdx;
                }
                else if (post == -1) { nodes[pre].Post = -1; nodes[pre].CumX = nodes[szIdx].CumX; }
                else if (nodes[pre].CumZ == nodes[post].CumZ)
                {
                    int pp = nodes[post].Post; nodes[pre].Post = pp; if (pp != -1) nodes[pp].Pre = pre;
                    nodes[pre].CumX = nodes[post].CumX;
                }
                else
                {
                    nodes[pre].Post = post; nodes[post].Pre = pre;
                    if (nodes[pre].CumZ < nodes[post].CumZ) nodes[pre].CumX = nodes[szIdx].CumX;
                }
                continue;
            }

            decimal coordX = 0m, coordY = state.PackedY, coordZ = nodes[szIdx].CumZ;
            if (pre == -1 && post == -1)
            {
                if (state.CBoxX == nodes[szIdx].CumX) nodes[szIdx].CumZ += state.CBoxZ;
                else
                {
                    int n = AllocScrapNodeDecimal(ref state, ref nodes);
                    nodes[n] = new ScrapPadNodeDecimal { Pre = szIdx, Post = -1, CumX = nodes[szIdx].CumX, CumZ = nodes[szIdx].CumZ };
                    nodes[szIdx].Post = n; nodes[szIdx].CumX = state.CBoxX; nodes[szIdx].CumZ += state.CBoxZ;
                }
            }
            else if (pre == -1)
            {
                if (state.CBoxX == nodes[szIdx].CumX)
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[post].CumZ)
                    {
                        nodes[szIdx].CumZ = nodes[post].CumZ; nodes[szIdx].CumX = nodes[post].CumX;
                        int pp = nodes[post].Post; nodes[szIdx].Post = pp; if (pp != -1) nodes[pp].Pre = szIdx;
                    }
                    else nodes[szIdx].CumZ += state.CBoxZ;
                }
                else
                {
                    coordX = nodes[szIdx].CumX - state.CBoxX;
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[post].CumZ) nodes[szIdx].CumX -= state.CBoxX;
                    else
                    {
                        int n = AllocScrapNodeDecimal(ref state, ref nodes);
                        nodes[n] = new ScrapPadNodeDecimal { Pre = szIdx, Post = post, CumX = nodes[szIdx].CumX, CumZ = nodes[szIdx].CumZ + state.CBoxZ };
                        nodes[post].Pre = n; nodes[szIdx].Post = n; nodes[szIdx].CumX -= state.CBoxX;
                    }
                }
            }
            else if (post == -1)
            {
                coordX = nodes[pre].CumX;
                if (state.CBoxX == nodes[szIdx].CumX - nodes[pre].CumX)
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ) { nodes[pre].CumX = nodes[szIdx].CumX; nodes[pre].Post = -1; }
                    else nodes[szIdx].CumZ += state.CBoxZ;
                }
                else if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ) nodes[pre].CumX += state.CBoxX;
                else
                {
                    int n = AllocScrapNodeDecimal(ref state, ref nodes);
                    nodes[n] = new ScrapPadNodeDecimal { Pre = pre, Post = szIdx, CumX = nodes[pre].CumX + state.CBoxX, CumZ = nodes[szIdx].CumZ + state.CBoxZ };
                    nodes[pre].Post = n; nodes[szIdx].Pre = n;
                }
            }
            else if (nodes[pre].CumZ == nodes[post].CumZ)
            {
                if (state.CBoxX == nodes[szIdx].CumX - nodes[pre].CumX)
                {
                    coordX = nodes[pre].CumX;
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[post].CumZ)
                    {
                        nodes[pre].CumX = nodes[post].CumX; int pp = nodes[post].Post; nodes[pre].Post = pp; if (pp != -1) nodes[pp].Pre = pre;
                    }
                    else nodes[szIdx].CumZ += state.CBoxZ;
                }
                else if (nodes[pre].CumX < state.Px - nodes[szIdx].CumX)
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ) { nodes[szIdx].CumX -= state.CBoxX; coordX = nodes[szIdx].CumX; }
                    else
                    {
                        coordX = nodes[pre].CumX; int n = AllocScrapNodeDecimal(ref state, ref nodes);
                        nodes[n] = new ScrapPadNodeDecimal { Pre = pre, Post = szIdx, CumX = nodes[pre].CumX + state.CBoxX, CumZ = nodes[szIdx].CumZ + state.CBoxZ };
                        nodes[pre].Post = n; nodes[szIdx].Pre = n;
                    }
                }
                else if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ) { nodes[pre].CumX += state.CBoxX; coordX = nodes[pre].CumX; }
                else
                {
                    coordX = nodes[szIdx].CumX - state.CBoxX; int n = AllocScrapNodeDecimal(ref state, ref nodes);
                    nodes[n] = new ScrapPadNodeDecimal { Pre = szIdx, Post = post, CumX = nodes[szIdx].CumX, CumZ = nodes[szIdx].CumZ + state.CBoxZ };
                    nodes[post].Pre = n; nodes[szIdx].Post = n; nodes[szIdx].CumX -= state.CBoxX;
                }
            }
            else
            {
                coordX = nodes[pre].CumX;
                if (state.CBoxX == nodes[szIdx].CumX - nodes[pre].CumX)
                {
                    if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ) { nodes[pre].CumX = nodes[szIdx].CumX; nodes[pre].Post = post; nodes[post].Pre = pre; }
                    else nodes[szIdx].CumZ += state.CBoxZ;
                }
                else if (nodes[szIdx].CumZ + state.CBoxZ == nodes[pre].CumZ) nodes[pre].CumX += state.CBoxX;
                else if (nodes[szIdx].CumZ + state.CBoxZ == nodes[post].CumZ) { coordX = nodes[szIdx].CumX - state.CBoxX; nodes[szIdx].CumX -= state.CBoxX; }
                else
                {
                    int n = AllocScrapNodeDecimal(ref state, ref nodes);
                    nodes[n] = new ScrapPadNodeDecimal { Pre = pre, Post = szIdx, CumX = nodes[pre].CumX + state.CBoxX, CumZ = nodes[szIdx].CumZ + state.CBoxZ };
                    nodes[pre].Post = n; nodes[szIdx].Pre = n;
                }
            }

            ref var pt = ref types[state.CBoxType];
            pt.RemainingCount--;
            state.PackedVolume += pt.Volume;
            int emitIdx = state.PackedItemCount++;

            if (state.PackingBest)
            {
                if (writePlacements || !packedPerSpec.IsEmpty)
                {
                    if (pt.CurrentRunRemaining == 0)
                    {
                        pt.CurrentRunOffset++;
                        pt.CurrentRunRemaining = runs[pt.RunStart + pt.CurrentRunOffset].Count;
                    }
                    ref readonly var run = ref runs[pt.RunStart + pt.CurrentRunOffset];
                    pt.CurrentRunRemaining--;
                    if (!packedPerSpec.IsEmpty) packedPerSpec[run.SpecIndex]++;
                    if (writePlacements)
                    {
                        MapVariantCoordinates(bestVariant, coordX, coordY, coordZ, state.CBoxX, state.CBoxY, state.CBoxZ,
                            out decimal outX, out decimal outY, out decimal outZ, out decimal outDx, out decimal outDy, out decimal outDz);
                        destinationPlacements[emitIdx] = new PackedItemPlacement(run.UserId, pt.D1, pt.D2, pt.D3, outX, outY, outZ, outDx, outDy, outDz);
                    }
                }
                if (state.PackedItemCount == state.TotalValidItems || state.PackedVolume == state.TotalContainerVolume)
                {
                    state.Packing = false;
                    break;
                }
            }
            else if (state.PackedVolume == state.TotalContainerVolume || state.PackedVolume == state.TotalItemVolume)
            {
                state.Packing = false;
                state.HundredPercentPacked = true;
                break;
            }
        }
    }

    private static int AllocScrapNodeDecimal(ref DecimalSolverState state, ref ScrapPadNodeDecimal[] nodes)
    {
        if (state.ScrapCount >= nodes.Length)
        {
            Array.Resize(ref nodes, nodes.Length * 2);
            state.RentedScrap = nodes;
        }
        return state.ScrapCount++;
    }

    #endregion

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sort3(long a, long b, long c, out long s0, out long s1, out long s2)
    {
        if (a > b) (a, b) = (b, a);
        if (b > c) (b, c) = (c, b);
        if (a > b) (a, b) = (b, a);
        s0 = a; s1 = b; s2 = c;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MapVariantCoordinates(
        int variant,
        decimal cx, decimal cy, decimal cz,
        decimal dx, decimal dy, decimal dz,
        out decimal outX, out decimal outY, out decimal outZ,
        out decimal outDx, out decimal outDy, out decimal outDz)
    {
        switch (variant)
        {
            case 1: outX = cx; outY = cy; outZ = cz; outDx = dx; outDy = dy; outDz = dz; return;
            case 2: outX = cz; outY = cy; outZ = cx; outDx = dz; outDy = dy; outDz = dx; return;
            case 3: outX = cy; outY = cz; outZ = cx; outDx = dy; outDy = dz; outDz = dx; return;
            case 4: outX = cy; outY = cx; outZ = cz; outDx = dy; outDy = dx; outDz = dz; return;
            case 5: outX = cx; outY = cz; outZ = cy; outDx = dx; outDy = dz; outDz = dy; return;
            default: outX = cz; outY = cx; outZ = cy; outDx = dz; outDy = dx; outDz = dy; return;
        }
    }
}