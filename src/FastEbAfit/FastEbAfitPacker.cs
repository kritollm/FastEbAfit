#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace FastEbAfit;

/// <summary>
/// High-performance, zero-allocation 3D EB-AFIT bin packing engine.
/// </summary>
public static class FastEbAfitPacker
{
    private const long MaxScaledDimBound = 1_000_000_000_000L; // 10^12 -> leaves >10^6x headroom in Int64 for layer eval sums
    private const long MaxInt32DimBound = 2_000_000L; // (2*10^6)^3 = 8*10^18 < long.MaxValue; a+b fits safely in int32

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Pow10(int exponent) => exponent switch
    {
        0 => 1L,
        1 => 10L,
        2 => 100L,
        3 => 1_000L,
        4 => 10_000L,
        5 => 100_000L,
        _ => 1_000_000L,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CiuraGap(int index) => index switch
    {
        0 => 701,
        1 => 301,
        2 => 132,
        3 => 57,
        4 => 23,
        5 => 10,
        6 => 4,
        _ => 1,
    };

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
        return PackCore(in container, items, destinationPlacements, Span<int>.Empty, writePlacements: true, minPackedVolume: 0m, requireCompletePack: false, out writtenPlacements);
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

        return PackCore(in container, items, destinationPlacements, packedCountPerInputSpec, writePlacements: true, minPackedVolume: 0m, requireCompletePack: false, out writtenPlacements);
    }

    /// <summary>
    /// Computes packing counts and volume utilization without materializing per-item placement coordinates.
    /// Useful for fast container selection before building final 3D coordinates.
    /// </summary>
    public static FastPackSummary PackCountOnly(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items)
    {
        return PackCore(in container, items, Span<PackedItemPlacement>.Empty, Span<int>.Empty, writePlacements: false, minPackedVolume: 0m, requireCompletePack: false, out _);
    }

    /// <summary>
    /// Internal zero-allocation packing entry point that prunes any search branch unable to reach
    /// at least <paramref name="minPackedVolume"/> (inclusive). If no packing reaches the floor,
    /// returns a summary with <c>PackedCount == 0</c> and leaves <paramref name="destinationPlacements"/> untouched.
    /// </summary>
    internal static FastPackSummary PackWithMinVolume(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        Span<PackedItemPlacement> destinationPlacements,
        decimal minPackedVolume,
        out int writtenPlacements)
    {
        return PackCore(in container, items, destinationPlacements, Span<int>.Empty, writePlacements: true, minPackedVolume, requireCompletePack: false, out writtenPlacements);
    }

    /// <summary>
    /// Internal zero-allocation packing entry point for complete-pack feasibility probes.
    /// Derives the pruning floor directly from the solver's exact aggregate volume (immune to decimal rounding drift)
    /// and rejects any incomplete pack.
    /// </summary>
    internal static FastPackSummary PackCompleteOnly(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        Span<PackedItemPlacement> destinationPlacements,
        out int writtenPlacements)
    {
        return PackCore(in container, items, destinationPlacements, Span<int>.Empty, writePlacements: true, minPackedVolume: 0m, requireCompletePack: true, out writtenPlacements);
    }

    /// <summary>
    /// Internal zero-allocation count-only entry point that prunes any search branch unable to reach
    /// at least <paramref name="minPackedVolume"/> (inclusive).
    /// </summary>
    internal static FastPackSummary PackCountOnlyWithMinVolume(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        decimal minPackedVolume)
    {
        return PackCore(in container, items, Span<PackedItemPlacement>.Empty, Span<int>.Empty, writePlacements: false, minPackedVolume, requireCompletePack: false, out _);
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

            var summary = PackCore(in container, specs, placements, packedPerSpec, writePlacements: true, minPackedVolume: 0m, requireCompletePack: false, out int written);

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

            container.GetEffectiveDimensions(
                summary.ContainerOrientation,
                out decimal effL,
                out decimal effW,
                out decimal effH);
            return new PackResult(summary, packedList, unpackedList, effL, effW, effH);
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
        decimal minPackedVolume,
        bool requireCompletePack,
        out int writtenPlacements)
    {
        ItemOrientations containerOrient = OrientationMath.Normalize(container.AllowedOrientations);
        if (containerOrient == ItemOrientations.Fixed)
        {
            return PackCoreSingleOrientation(
                in container,
                items,
                destinationPlacements,
                packedPerSpec,
                writePlacements,
                minPackedVolume,
                requireCompletePack,
                out writtenPlacements);
        }

        return PackCoreMultiOrientation(
            in container,
            containerOrient,
            items,
            destinationPlacements,
            packedPerSpec,
            writePlacements,
            minPackedVolume,
            requireCompletePack,
            out writtenPlacements);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static FastPackSummary PackCoreMultiOrientation(
        in PackingContainerSpec container,
        ItemOrientations containerOrient,
        ReadOnlySpan<PackingItemSpec> items,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        decimal minPackedVolume,
        bool requireCompletePack,
        out int writtenPlacements)
    {
        if (containerOrient == ItemOrientations.None)
        {
            writtenPlacements = 0;
            bool validContainer = container.Length > 0m && container.Width > 0m && container.Height > 0m;
            decimal containerVol = validContainer
                ? ComputeVolumeSafe(container.Length, container.Width, container.Height)
                : 0m;
            int totalItemCount = 0;
            decimal totalItemVol = 0m;
            for (int i = 0; i < items.Length; i++)
            {
                ref readonly var spec = ref items[i];
                if (spec.Quantity <= 0) continue;
                totalItemCount = checked(totalItemCount + spec.Quantity);
                if (spec.Dim1 > 0m && spec.Dim2 > 0m && spec.Dim3 > 0m)
                {
                    totalItemVol = SaturatingAddMulDecimal(totalItemVol, ComputeVolumeSafe(spec.Dim1, spec.Dim2, spec.Dim3), spec.Quantity);
                }
            }

            return new FastPackSummary(
                IsCompletePack: totalItemCount == 0,
                TotalItemCount: totalItemCount,
                PackedCount: 0,
                UnpackedCount: totalItemCount,
                PackedVolume: 0m,
                ContainerVolume: containerVol,
                TotalItemVolume: totalItemVol,
                PercentContainerVolumePacked: 0m,
                PercentItemVolumePacked: 0m,
                ContainerOrientation: ItemOrientations.None);
        }

        bool allFreeRotation = true;
        bool allItemsYawSymmetric = true;
        bool hasAnyPositive = false;
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var spec = ref items[i];
            if (spec.Quantity <= 0) continue;
            hasAnyPositive = true;
            if (spec.Dim1 <= 0m || spec.Dim2 <= 0m || spec.Dim3 <= 0m) continue;
            ItemOrientations allowed = OrientationMath.Normalize(spec.AllowedOrientations);
            if (allowed == ItemOrientations.None) continue;
            if (allowed != ItemOrientations.All)
            {
                allFreeRotation = false;
                if (allItemsYawSymmetric && !OrientationMath.IsHorizontalYawSymmetric(allowed))
                {
                    allItemsYawSymmetric = false;
                }
            }
        }

        // Zero-overhead single-orientation fast path when every valid item is freely rotatable
        // (all 6 orthogonal orientations allowed). Prefer Fixed if permitted; otherwise pick the lowest set bit.
        if (!hasAnyPositive || allFreeRotation)
        {
            ItemOrientations chosen = (containerOrient & ItemOrientations.Fixed) != 0
                ? ItemOrientations.Fixed
                : (ItemOrientations)((byte)containerOrient & -(byte)containerOrient);
            if (chosen == ItemOrientations.Fixed)
            {
                return PackCoreSingleOrientation(
                    in container,
                    items,
                    destinationPlacements,
                    packedPerSpec,
                    writePlacements,
                    minPackedVolume,
                    requireCompletePack,
                    out writtenPlacements);
            }

            OrientationMath.GetEffectiveContainerDimensions(
                container.Length,
                container.Width,
                container.Height,
                chosen,
                out decimal effL,
                out decimal effW,
                out decimal effH);
            var rotatedContainer = new PackingContainerSpec(container.Id, effL, effW, effH, ItemOrientations.Fixed);
            var singleSummary = PackCoreSingleOrientation(
                in rotatedContainer,
                items,
                destinationPlacements,
                packedPerSpec,
                writePlacements,
                minPackedVolume,
                requireCompletePack,
                out writtenPlacements);
            return singleSummary with { ContainerOrientation = chosen };
        }

        Span<ItemOrientations> distinct = stackalloc ItemOrientations[6];
        int orientCount = OrientationMath.GetDistinctContainerOrientations(
            container.Length,
            container.Width,
            container.Height,
            containerOrient,
            allItemsYawSymmetric,
            distinct);

        if (orientCount <= 1)
        {
            ItemOrientations chosen = orientCount == 1 ? distinct[0] : ItemOrientations.Fixed;
            OrientationMath.GetEffectiveContainerDimensions(
                container.Length,
                container.Width,
                container.Height,
                chosen,
                out decimal effL,
                out decimal effW,
                out decimal effH);
            var rotatedContainer = new PackingContainerSpec(container.Id, effL, effW, effH, ItemOrientations.Fixed);
            var singleSummary = PackCoreSingleOrientation(
                in rotatedContainer,
                items,
                destinationPlacements,
                packedPerSpec,
                writePlacements,
                minPackedVolume,
                requireCompletePack,
                out writtenPlacements);
            return singleSummary with { ContainerOrientation = chosen };
        }

        // Phase A: Count-only sweep (zero ArrayPool placement scratch buffers, never touches destinationPlacements).
        // Uses ExactPackVolume (0 B Int128 on scaled paths; exact 10^84 BigInteger on decimal fallback) so
        // orientation ties never allocate on scaled paths, never rent placement buffers, and stay 100% exact.
        bool hasBest = false;
        FastPackSummary bestSummary = default;
        ExactPackVolume bestExact = default;
        ItemOrientations bestOrientation = distinct[0];

        for (int o = 0; o < orientCount; o++)
        {
            ItemOrientations orientFlag = distinct[o];
            OrientationMath.GetEffectiveContainerDimensions(
                container.Length,
                container.Width,
                container.Height,
                orientFlag,
                out decimal effL,
                out decimal effW,
                out decimal effH);

            var rotatedContainer = new PackingContainerSpec(container.Id, effL, effW, effH, ItemOrientations.Fixed);
            ExactPackVolume candExact = default;
            var candSummary = PackCoreSingleOrientation(
                in rotatedContainer,
                items,
                Span<PackedItemPlacement>.Empty,
                Span<int>.Empty,
                writePlacements: false,
                minPackedVolume,
                requireCompletePack,
                out _,
                ref candExact);

            bool isBetter;
            if (!hasBest)
            {
                isBetter = true;
            }
            else
            {
                int volCmp = ExactPackVolume.Compare(in candExact, in bestExact, candSummary.PackedVolume, bestSummary.PackedVolume);
                isBetter = volCmp > 0 || (volCmp == 0 && candSummary.PackedCount > bestSummary.PackedCount);
            }

            if (isBetter)
            {
                hasBest = true;
                bestSummary = candSummary with { ContainerOrientation = orientFlag };
                bestExact = candExact;
                bestOrientation = orientFlag;
            }

            if (candSummary.IsCompletePack)
            {
                break;
            }
        }

        // Phase B: Single materialization pass directly into caller's destinationPlacements / packedPerSpec.
        if (!writePlacements)
        {
            writtenPlacements = 0;
            return bestSummary with { ContainerOrientation = bestOrientation };
        }

        if (!packedPerSpec.IsEmpty)
        {
            packedPerSpec.Slice(0, items.Length).Clear();
        }

        if (bestSummary.PackedCount == 0)
        {
            writtenPlacements = 0;
            return bestSummary with { ContainerOrientation = bestOrientation };
        }

        OrientationMath.GetEffectiveContainerDimensions(
            container.Length,
            container.Width,
            container.Height,
            bestOrientation,
            out decimal winL,
            out decimal winW,
            out decimal winH);
        var winContainer = new PackingContainerSpec(container.Id, winL, winW, winH, ItemOrientations.Fixed);
        var finalSummary = PackCoreSingleOrientation(
            in winContainer,
            items,
            destinationPlacements,
            packedPerSpec,
            writePlacements: true,
            minPackedVolume,
            requireCompletePack,
            out writtenPlacements);
        return finalSummary with { ContainerOrientation = bestOrientation };
    }

    private struct ExactPackVolume
    {
        public Int128 ScaledVolume;
        public long Scale;
        public BigInteger Fallback1e84;
        public bool HasFallback1e84;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ExactPackVolume FromScaled(long scale, Int128 scaledVolume) =>
            new ExactPackVolume { Scale = scale, ScaledVolume = scaledVolume };

        public static ExactPackVolume FromFallback1e84(BigInteger exact1e84) =>
            new ExactPackVolume { Fallback1e84 = exact1e84, HasFallback1e84 = true };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Compare(
            in ExactPackVolume cand,
            in ExactPackVolume best,
            decimal candDecVol,
            decimal bestDecVol)
        {
            if (cand.Scale > 0 && best.Scale == cand.Scale)
            {
                return cand.ScaledVolume.CompareTo(best.ScaledVolume);
            }

            if (cand.HasFallback1e84 || best.HasFallback1e84)
            {
                BigInteger c = cand.HasFallback1e84 ? cand.Fallback1e84 : BigInteger.Zero;
                BigInteger b = best.HasFallback1e84 ? best.Fallback1e84 : BigInteger.Zero;
                return c.CompareTo(b);
            }

            if (cand.Scale > 0 && best.Scale == 0)
            {
                return cand.ScaledVolume > 0 ? 1 : 0;
            }

            if (cand.Scale == 0 && best.Scale > 0)
            {
                return best.ScaledVolume > 0 ? -1 : 0;
            }

            return candDecVol.CompareTo(bestDecVol);
        }
    }

    private static BigInteger ToExact28(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        uint lo = (uint)bits[0];
        uint mid = (uint)bits[1];
        uint hi = (uint)bits[2];
        int flags = bits[3];
        int scale = (flags >> 16) & 0x7F;
        bool negative = (flags & unchecked((int)0x8000_0000)) != 0;

        BigInteger mantissa = ((BigInteger)hi << 64) | ((BigInteger)mid << 32) | lo;
        int pow = 28 - scale;
        if (pow > 0)
        {
            mantissa *= BigInteger.Pow(10, pow);
        }
        return negative ? -mantissa : mantissa;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static FastPackSummary PackCoreSingleOrientation(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        decimal minPackedVolume,
        bool requireCompletePack,
        out int writtenPlacements)
    {
        return PackCoreSingleOrientation(
            in container,
            items,
            destinationPlacements,
            packedPerSpec,
            writePlacements,
            minPackedVolume,
            requireCompletePack,
            out writtenPlacements,
            ref Unsafe.NullRef<ExactPackVolume>());
    }

    private static FastPackSummary PackCoreSingleOrientation(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        decimal minPackedVolume,
        bool requireCompletePack,
        out int writtenPlacements,
        ref ExactPackVolume exactVolume)
    {
        writtenPlacements = 0;

        bool validContainer = container.Length > 0m && container.Width > 0m && container.Height > 0m;
        decimal containerVol = validContainer
            ? ComputeVolumeSafe(container.Length, container.Width, container.Height)
            : 0m;

        int totalItemCount = 0;
        int totalValidCount = 0;
        decimal totalItemVol = 0m;
        decimal maxDim = Math.Max(container.Length, Math.Max(container.Width, container.Height));
        int maxDecScale = Math.Max(container.Length.Scale, Math.Max(container.Width.Scale, container.Height.Scale));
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

            decimal unitVol = ComputeVolumeSafe(spec.Dim1, spec.Dim2, spec.Dim3);
            totalItemVol = SaturatingAddMulDecimal(totalItemVol, unitVol, spec.Quantity);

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

            int s1 = spec.Dim1.Scale;
            if (s1 > maxDecScale) maxDecScale = s1;
            int s2 = spec.Dim2.Scale;
            if (s2 > maxDecScale) maxDecScale = s2;
            int s3 = spec.Dim3.Scale;
            if (s3 > maxDecScale) maxDecScale = s3;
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

        if (!validContainer
            || totalValidCount == 0
            || (requireCompletePack && anyInvalidItem)
            || (minPackedVolume > 0m && ((containerVol > 0m && minPackedVolume > containerVol) || (totalItemVol > 0m && minPackedVolume > totalItemVol))))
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
            var singleRes = SolveSingleItem(
                in container,
                items,
                totalItemCount,
                containerVol,
                totalItemVol,
                anyInvalidItem,
                minPackedVolume,
                destinationPlacements,
                packedPerSpec,
                writePlacements,
                out writtenPlacements);
            if (!Unsafe.IsNullRef(ref exactVolume) && singleRes.PackedCount > 0)
            {
                exactVolume = ExactPackVolume.FromScaled(1L, 1);
            }
            return singleRes;
        }

        // Fast minimal exact scale determination via decimal.Scale (0 decimal multiplies on common path).
        // If trailing zeros (maxDecScale > 0) would push maxDim*scale past MaxInt32DimBound, fall through to
        // TryDetermineScale so pure integers with trailing zeros (e.g. 20.0000m) still strip down to Int32.
        long scale;
        bool hasScale;
        if (maxDecScale == 0 && maxDim <= MaxScaledDimBound)
        {
            scale = 1L;
            hasScale = true;
        }
        else if (maxDecScale <= 6)
        {
            long candidateScale = Pow10(maxDecScale);
            if (maxDim <= (decimal)MaxInt32DimBound / candidateScale)
            {
                scale = candidateScale;
                hasScale = true;
            }
            else
            {
                hasScale = TryDetermineScale(in container, items, maxDim, out scale);
            }
        }
        else
        {
            hasScale = TryDetermineScale(in container, items, maxDim, out scale);
        }

        if (hasScale)
        {
            return SolveScaled(
                in container,
                items,
                scale,
                maxDim,
                totalItemCount,
                totalValidCount,
                containerVol,
                totalItemVol,
                anyInvalidItem,
                allFreeRotation,
                minPackedVolume,
                requireCompletePack,
                destinationPlacements,
                packedPerSpec,
                writePlacements,
                out writtenPlacements,
                ref exactVolume);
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
            minPackedVolume,
            requireCompletePack,
            destinationPlacements,
            packedPerSpec,
            writePlacements,
            out writtenPlacements,
            ref exactVolume);
    }

    private static FastPackSummary SolveSingleItem(
        in PackingContainerSpec container,
        ReadOnlySpan<PackingItemSpec> items,
        int totalItemCount,
        decimal containerVol,
        decimal totalItemVol,
        bool anyInvalidItem,
        decimal minPackedVolume,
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

            decimal packedVol = ComputeVolumeSafe(spec.Dim1, spec.Dim2, spec.Dim3);
            if (minPackedVolume > 0m && packedVol < minPackedVolume)
            {
                break;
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
        for (long s = 1L; s <= 1_000_000L; s *= 10L)
        {
            if (maxDim > (decimal)MaxScaledDimBound / s)
            {
                break;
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
    private static Int128 ComputeMinScaledVolumeFloor(decimal minPackedVolume, long scale)
    {
        if (minPackedVolume <= 0m) return 0;
        if (scale == 1L)
        {
            return (Int128)decimal.Truncate(minPackedVolume);
        }

        // Guard against 28-digit decimal rounding error amplified by scale^3:
        // when the decimal floor approaches 28 significant digits, skip scaled floor pruning
        // so valid solutions are never rejected by decimal-to-Int128 conversion drift.
        decimal whole = decimal.Truncate(minPackedVolume);
        if (minPackedVolume.Scale >= 12 || whole >= 1_000_000_000m)
        {
            return 0;
        }

        Int128 scaleCubed = (Int128)scale * scale * scale;
        decimal frac = minPackedVolume - whole;
        Int128 wholePart = (Int128)whole * scaleCubed;
        Int128 fracPart = frac > 0m ? (Int128)decimal.Truncate(frac * (decimal)scaleCubed) : 0;
        return wholePart + fracPart;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal ComputeVolumeSafe(decimal d1, decimal d2, decimal d3)
    {
        // Multiply smallest * largest first to prevent avoidable intermediate overflow (1e20*1e10*1e-20)
        // and avoidable intermediate underflow (1e-20*1e-10*1e10) for representable final volumes.
        if (d1 > d2) (d1, d2) = (d2, d1);
        if (d2 > d3) (d2, d3) = (d3, d2);
        if (d1 > d2) (d1, d2) = (d2, d1);
        return (d1 * d3) * d2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal SaturatingAddMulDecimal(decimal acc, decimal val, int count)
    {
        if (val <= 0m || count <= 0 || acc == decimal.MaxValue) return acc;
        if (val > decimal.MaxValue / count) return decimal.MaxValue;
        decimal prod = val * count;
        return prod > decimal.MaxValue - acc ? decimal.MaxValue : acc + prod;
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
        decimal pctContainer = containerVol > 0m
            ? (packedVol == containerVol ? 100m : (packedVol == 0m ? 0m : Math.Round((packedVol / containerVol) * 100m, 2)))
            : 0m;
        decimal pctItem = totalItemVol > 0m
            ? (packedVol == totalItemVol ? 100m : (packedVol == 0m ? 0m : Math.Round((packedVol / totalItemVol) * 100m, 2)))
            : 0m;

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

    #region Scaled Int32 Fast Engine (SoA + Compact Skyline + SIMD)

    private struct OrientTemp32
    {
        public int Dx, Dy, Dz;
        public ushort Type;
        public byte OrigIdx;
    }

    private static void SortOrientTemp32(Span<OrientTemp32> span)
    {
        int n = span.Length;
        ref OrientTemp32 sBase = ref MemoryMarshal.GetReference(span);
        if (n <= 64)
        {
            for (int i = 1; i < n; i++)
            {
                OrientTemp32 key = Unsafe.Add(ref sBase, i);
                int j = i - 1;
                while (j >= 0 && CompareOrientTemp32(Unsafe.Add(ref sBase, j), key) > 0)
                {
                    Unsafe.Add(ref sBase, j + 1) = Unsafe.Add(ref sBase, j);
                    j--;
                }
                Unsafe.Add(ref sBase, j + 1) = key;
            }
            return;
        }

        // Zero-allocation ShellSort with Ciura gap sequence (fast & iterative for 65..2000+ orientations)
        for (int g = 0; g < 8; g++)
        {
            int gap = CiuraGap(g);
            if (gap >= n) continue;
            for (int i = gap; i < n; i++)
            {
                OrientTemp32 key = Unsafe.Add(ref sBase, i);
                int j = i;
                while (j >= gap && CompareOrientTemp32(Unsafe.Add(ref sBase, j - gap), key) > 0)
                {
                    Unsafe.Add(ref sBase, j) = Unsafe.Add(ref sBase, j - gap);
                    j -= gap;
                }
                Unsafe.Add(ref sBase, j) = key;
            }
        }
    }

    private struct CandidateLayer32
    {
        public int LayerDim;
        public long LayerEval;
    }

    private struct VariantSpec32
    {
        public int Variant, Px, Py, Pz;
    }

    private struct Int32SolverState
    {
        public int Px, Py, Pz;
        public int LayerThickness;
        public int RemainPy, RemainPz;
        public int PackedY;
        public int PreLayer, PrePackedY, PreRemainPy, LilZ, LayerInLayer;

        public long PackedVolume;
        public long TotalContainerVolume;
        public long TotalItemVolume;
        public long RemDeadVol;
        public int PackedItemCount;
        public int TotalValidItems;

        public bool Packing;
        public bool HundredPercentPacked;
        public ulong ActiveTypeMask;
        public ulong ActiveOrientMask;
        public int GlobalMinDim;
        public int[]? RentedSkyX;
        public int[]? RentedSkyZ;
    }

    private static FastPackSummary SolveGeneralInt32(
        int sL, int sW, int sH, long scale,
        int maxScaledDim,
        long scaledTotalItemVol,
        int totalItemCount, int totalValidCount,
        decimal containerVol, decimal totalItemVol, bool anyInvalidItem,
        bool allFreeRotation,
        decimal minPackedVolume, long minScaledVol,
        Span<UniqueTypeScaled> types,
        Span<IdRun> runs,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements,
        int minAcceptedPackedCount,
        ref ExactPackVolume exactVolume)
    {
        writtenPlacements = 0;

        long totalContVol = (long)sL * sH * sW;
        if (minScaledVol > totalContVol || minScaledVol > scaledTotalItemVol)
        {
            return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
        }

        int uCount = types.Length;
        int paddedU = (uCount + 7) & ~7;
        int maxOrients = uCount * 6;
        int maxOrientsPadded = maxOrients + 8;
        int maxCandLayers = uCount * 3;
        bool usePrecomputedNextLayer = uCount <= 64 && maxCandLayers * paddedU <= 2048;
        int minDiffSize = usePrecomputedNextLayer ? maxCandLayers * paddedU : 1;
        bool canUseInt32Dot = (long)maxScaledDim * totalValidCount < int.MaxValue;
        int bitsetWords = (maxOrients + 63) >> 6;

        int[]? rentedIntSlab = null;
        long[]? rentedTypeVol = null;
        ulong[]? rentedUlongSlab = null;
        ushort[]? rentedUshortSlab = null;
        byte[]? rentedByteSlab = null;
        OrientTemp32[]? rentedSortBuf = null;
        CandidateLayer32[]? rentedSortedLayers = null;

        var state = new Int32SolverState
        {
            TotalContainerVolume = totalContVol,
            TotalItemVolume = scaledTotalItemVol,
            TotalValidItems = totalValidCount
        };

        try
        {
            int varDyLen = allFreeRotation ? 1 : uCount * 3;
            bool needGeneralOrientMap = maxOrients > 64 || uCount > 64;

            int totalInts = paddedU + paddedU + uCount + maxOrientsPadded * 3 + maxCandLayers + minDiffSize + varDyLen * 2
                + (needGeneralOrientMap ? (uCount * 2 + maxOrients) : 0);
            Span<int> intSlab = totalInts <= 1024
                ? stackalloc int[totalInts]
                : (rentedIntSlab = ArrayPool<int>.Shared.Rent(totalInts)).AsSpan(0, totalInts);
            int off = 0;
            Span<int> remCount = intSlab.Slice(off, paddedU); off += paddedU;
            Span<int> totalCount = intSlab.Slice(off, paddedU); off += paddedU;
            Span<int> typeMinDy = intSlab.Slice(off, uCount); off += uCount;
            Span<int> oDx = intSlab.Slice(off, maxOrientsPadded); off += maxOrientsPadded;
            Span<int> oDy = intSlab.Slice(off, maxOrientsPadded); off += maxOrientsPadded;
            Span<int> oDz = intSlab.Slice(off, maxOrientsPadded); off += maxOrientsPadded;
            Span<int> candDims = intSlab.Slice(off, maxCandLayers); off += maxCandLayers;
            Span<int> minDiffMat = intSlab.Slice(off, minDiffSize); off += minDiffSize;
            Span<int> variantTypeDys = intSlab.Slice(off, varDyLen); off += varDyLen;
            Span<int> variantFitDys = intSlab.Slice(off, varDyLen); off += varDyLen;
            Span<int> typeOrientStart = needGeneralOrientMap ? intSlab.Slice(off, uCount) : Span<int>.Empty;
            if (needGeneralOrientMap) off += uCount;
            Span<int> typeOrientCount = needGeneralOrientMap ? intSlab.Slice(off, uCount) : Span<int>.Empty;
            if (needGeneralOrientMap) off += uCount;
            Span<int> typeOrientSlots = needGeneralOrientMap ? intSlab.Slice(off, maxOrients) : Span<int>.Empty;

            int totalUlongs = uCount + maxCandLayers + (needGeneralOrientMap ? bitsetWords : 0);
            Span<ulong> ulongSlab = totalUlongs <= 160
                ? stackalloc ulong[totalUlongs]
                : (rentedUlongSlab = ArrayPool<ulong>.Shared.Rent(totalUlongs)).AsSpan(0, totalUlongs);
            Span<ulong> typeOrientBits = ulongSlab.Slice(0, uCount);
            Span<ulong> candProvMask = ulongSlab.Slice(uCount, maxCandLayers);
            Span<ulong> activeOrientBits = needGeneralOrientMap ? ulongSlab.Slice(uCount + maxCandLayers, bitsetWords) : Span<ulong>.Empty;

            int totalUshorts = maxOrientsPadded * 3;
            Span<ushort> ushortSlab = totalUshorts <= 216
                ? stackalloc ushort[totalUshorts]
                : (rentedUshortSlab = ArrayPool<ushort>.Shared.Rent(totalUshorts)).AsSpan(0, totalUshorts);
            Span<ushort> oType = ushortSlab.Slice(0, maxOrientsPadded);
            Span<ushort> oTieSpan = ushortSlab.Slice(maxOrientsPadded, maxOrientsPadded);
            Span<ushort> oDyGroupStart = ushortSlab.Slice(maxOrientsPadded * 2, maxOrientsPadded);

            int totalBytes = allFreeRotation ? 0 : uCount * 2;
            Span<byte> byteSlab = allFreeRotation
                ? Span<byte>.Empty
                : (totalBytes <= 128
                    ? stackalloc byte[totalBytes]
                    : (rentedByteSlab = ArrayPool<byte>.Shared.Rent(totalBytes)).AsSpan(0, totalBytes));
            Span<byte> variantTypeDyCount = allFreeRotation ? Span<byte>.Empty : byteSlab.Slice(0, uCount);
            Span<byte> variantFitDyCount = allFreeRotation ? Span<byte>.Empty : byteSlab.Slice(uCount, uCount);

            Span<long> typeVol = uCount <= 64
                ? stackalloc long[uCount]
                : (rentedTypeVol = ArrayPool<long>.Shared.Rent(uCount)).AsSpan(0, uCount);
            Span<OrientTemp32> sortBuf = maxOrients <= 64
                ? stackalloc OrientTemp32[maxOrients]
                : (rentedSortBuf = ArrayPool<OrientTemp32>.Shared.Rent(maxOrients)).AsSpan(0, maxOrients);
            Span<CandidateLayer32> sortedLayers = maxCandLayers <= 64
                ? stackalloc CandidateLayer32[maxCandLayers]
                : (rentedSortedLayers = ArrayPool<CandidateLayer32>.Shared.Rent(maxCandLayers)).AsSpan(0, maxCandLayers);

            int globalMinDim = int.MaxValue;
            int maxItemDim = 0;
            for (int u = 0; u < uCount; u++)
            {
                ref readonly var t = ref types[u];
                totalCount[u] = t.TotalCount;
                typeVol[u] = (long)t.Volume;
                int md = (int)t.MinDim;
                if (md < globalMinDim) globalMinDim = md;
                int mx = (int)t.MaxDim;
                if (mx > maxItemDim) maxItemDim = mx;
            }
            for (int u = uCount; u < paddedU; u++)
            {
                totalCount[u] = 0;
                remCount[u] = 0;
            }
            state.GlobalMinDim = globalMinDim;

            Span<int> initialSkyX = stackalloc int[64];
            Span<int> initialSkyZ = stackalloc int[64];

            long bestVolume = minScaledVol > 0 ? minScaledVol - 1 : 0;
            int bestVariant = 0;
            int bestLayerThickness = 0;
            int bestPackedCount = 0;

            // Sort variants stably by Py ascending (largest floor Px*Pz first, preserving variant order on Py ties)
            // so high-volume solutions are found early, maximizing dead-volume & upper-bound pruning.
            Span<VariantSpec32> variants = stackalloc VariantSpec32[6];
            for (int v = 1; v <= 6; v++)
            {
                GetVariantContainerDims32(v, sL, sW, sH, out int vpx0, out int vpy0, out int vpz0);
                variants[v - 1] = new VariantSpec32 { Variant = v, Px = vpx0, Py = vpy0, Pz = vpz0 };
            }
            for (int i = 1; i < 6; i++)
            {
                var key = variants[i];
                int j = i - 1;
                while (j >= 0 && variants[j].Py > key.Py)
                {
                    variants[j + 1] = variants[j];
                    j--;
                }
                variants[j + 1] = key;
            }

            Span<VariantSpec32> evaluatedVariants = stackalloc VariantSpec32[6];
            int evaluatedCount = 0;
            ulong initialTypeMask = uCount >= 64 ? ulong.MaxValue : ((1UL << uCount) - 1UL);

            // When all items freely rotate and maxItemDim <= min(sL, sW, sH), every orientation fits
            // all 6 container variants identically — build & sort the SoA table + minDiffMat ONCE instead of 7 times!
            int minContainerDim = sL < sW ? (sL < sH ? sL : sH) : (sW < sH ? sW : sH);
            bool invariantAcrossVariants = allFreeRotation && maxItemDim <= minContainerDim;
            int cachedCandCount = 0;
            int cachedOrientCount = 0;
            int cachedVariantMinDim = 0;
            int lastBuiltVariant = 0;

            if (invariantAcrossVariants)
            {
                cachedCandCount = BuildVariantData32(
                    1, minContainerDim, minContainerDim, minContainerDim,
                    allFreeRotation: true, types, uCount, paddedU, totalCount,
                    sortBuf, oDx, oDy, oDz, oType, oTieSpan, oDyGroupStart,
                    typeOrientBits, typeMinDy,
                    typeOrientStart, typeOrientCount, typeOrientSlots,
                    candDims, candProvMask, sortedLayers, minDiffMat, usePrecomputedNextLayer,
                    variantTypeDys, variantTypeDyCount, variantFitDys, variantFitDyCount,
                    out cachedOrientCount, out cachedVariantMinDim);
                if (cachedCandCount == 0 || cachedOrientCount == 0)
                {
                    return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
                }
            }

            for (int vi = 0; vi < 6; vi++)
            {
                int variant = variants[vi].Variant;
                int vpx = variants[vi].Px;
                int vpy = variants[vi].Py;
                int vpz = variants[vi].Pz;

                if (allFreeRotation)
                {
                    bool dup = false;
                    for (int s = 0; s < evaluatedCount; s++)
                    {
                        if (evaluatedVariants[s].Px == vpx && evaluatedVariants[s].Py == vpy && evaluatedVariants[s].Pz == vpz)
                        {
                            dup = true;
                            break;
                        }
                    }
                    if (dup) continue;
                }
                else
                {
                    bool dup = false;
                    for (int s = 0; s < evaluatedCount; s++)
                    {
                        if (evaluatedVariants[s].Px == vpx && evaluatedVariants[s].Py == vpy && evaluatedVariants[s].Pz == vpz &&
                            AreConstrainedVariantOrientationsEqual32(types, variant, evaluatedVariants[s].Variant))
                        {
                            dup = true;
                            break;
                        }
                    }
                    if (dup) continue;
                }

                evaluatedVariants[evaluatedCount++] = variants[vi];

                int candCount, orientCount, variantMinDim;
                if (invariantAcrossVariants)
                {
                    candCount = cachedCandCount;
                    orientCount = cachedOrientCount;
                    variantMinDim = cachedVariantMinDim;
                }
                else
                {
                    candCount = BuildVariantData32(
                        variant, vpx, vpy, vpz,
                        allFreeRotation, types, uCount, paddedU, totalCount,
                        sortBuf, oDx, oDy, oDz, oType, oTieSpan, oDyGroupStart,
                        typeOrientBits, typeMinDy,
                        typeOrientStart, typeOrientCount, typeOrientSlots,
                        candDims, candProvMask, sortedLayers, minDiffMat, usePrecomputedNextLayer,
                        variantTypeDys, variantTypeDyCount, variantFitDys, variantFitDyCount,
                        out orientCount, out variantMinDim);
                    lastBuiltVariant = variant;
                    cachedCandCount = candCount;
                    cachedOrientCount = orientCount;
                    cachedVariantMinDim = variantMinDim;
                }

                if (candCount == 0 || orientCount == 0) continue;

                state.Px = vpx;
                state.Py = vpy;
                state.Pz = vpz;
                state.GlobalMinDim = variantMinDim;

                bool fast64 = orientCount <= 64 && uCount <= 64;
                ulong allOrientsMask = orientCount >= 64 ? ulong.MaxValue : ((1UL << orientCount) - 1UL);
                int activeWords = (orientCount + 63) >> 6;
                ulong tailWordMask = (orientCount & 63) == 0 ? ulong.MaxValue : ((1UL << (orientCount & 63)) - 1UL);

                for (int li = 0; li < candCount; li++)
                {
                    totalCount.Slice(0, uCount).CopyTo(remCount);
                    state.ActiveTypeMask = initialTypeMask;
                    state.ActiveOrientMask = allOrientsMask;
                    if (!fast64)
                    {
                        activeOrientBits.Slice(0, activeWords).Fill(ulong.MaxValue);
                        activeOrientBits[activeWords - 1] = tailWordMask;
                    }

                    state.PackedVolume = 0;
                    state.PackedItemCount = 0;
                    state.PackedY = 0;
                    state.Packing = true;
                    state.LayerThickness = sortedLayers[li].LayerDim;
                    state.RemainPy = vpy;
                    state.RemainPz = vpz;
                    long reqMinVol = 0;
                    if (bestVolume <= 0)
                    {
                        state.RemDeadVol = long.MaxValue;
                    }
                    else if (uCount == 1)
                    {
                        long tv = typeVol[0];
                        long needCount = (bestVolume / tv) + 1;
                        long maxContCount = totalContVol / tv;
                        if (needCount > maxContCount)
                        {
                            state.HundredPercentPacked = true;
                            break;
                        }
                        reqMinVol = needCount * tv - 1;
                        state.RemDeadVol = totalContVol - reqMinVol;
                    }
                    else
                    {
                        // Allow equal-volume candidates when a higher packed count or earlier legacy variant can win ties.
                        reqMinVol = bestVariant > 0 ? bestVolume - 1 : bestVolume;
                        state.RemDeadVol = reqMinVol >= totalContVol ? 0 : totalContVol - reqMinVol;
                    }

                    do
                    {
                        state.LayerInLayer = 0;
                        if (fast64)
                        {
                            PackLayer32Search64(
                                ref state, uCount, orientCount, allOrientsMask,
                                remCount, typeVol, typeOrientBits,
                                oDx, oDy, oDz, oType, oTieSpan, oDyGroupStart,
                                initialSkyX, initialSkyZ);
                        }
                        else
                        {
                            PackLayer32SearchGeneral(
                                ref state, uCount, orientCount,
                                remCount, typeVol,
                                typeOrientStart, typeOrientCount, typeOrientSlots, activeOrientBits,
                                oDx, oDy, oDz, oType, oTieSpan, oDyGroupStart,
                                initialSkyX, initialSkyZ);
                        }

                        state.PackedY += state.LayerThickness;
                        state.RemainPy = vpy - state.PackedY;

                        if (state.LayerInLayer != 0 && !state.HundredPercentPacked && state.Packing)
                        {
                            state.PrePackedY = state.PackedY;
                            state.PreRemainPy = state.RemainPy;
                            state.RemainPy = state.LayerThickness - state.PreLayer;
                            state.PackedY = state.PackedY - state.LayerThickness + state.PreLayer;
                            state.RemainPz = state.LilZ;
                            state.LayerThickness = state.LayerInLayer;

                            if (fast64)
                            {
                                PackLayer32Search64(
                                    ref state, uCount, orientCount, allOrientsMask,
                                    remCount, typeVol, typeOrientBits,
                                    oDx, oDy, oDz, oType, oTieSpan, oDyGroupStart,
                                    initialSkyX, initialSkyZ);
                            }
                            else
                            {
                                PackLayer32SearchGeneral(
                                    ref state, uCount, orientCount,
                                    remCount, typeVol,
                                    typeOrientStart, typeOrientCount, typeOrientSlots, activeOrientBits,
                                    oDx, oDy, oDz, oType, oTieSpan, oDyGroupStart,
                                    initialSkyX, initialSkyZ);
                            }

                            state.PackedY = state.PrePackedY;
                            state.RemainPy = state.PreRemainPy;
                            state.RemainPz = vpz;
                        }

                        if (!state.HundredPercentPacked && state.Packing)
                        {
                            if (state.RemainPy <= 0 || (uCount <= 64 && state.ActiveTypeMask == 0))
                            {
                                state.Packing = false;
                                break;
                            }

                            long remBound = ComputeRemainingUpperBound32(
                                state.ActiveTypeMask, uCount,
                                vpx, state.RemainPy, vpz,
                                remCount, typeVol, typeMinDy);
                            if (remBound == 0 || (uCount == 1 || bestVariant == 0
                                ? state.PackedVolume + remBound <= bestVolume
                                : state.PackedVolume + remBound < bestVolume))
                            {
                                state.Packing = false;
                                break;
                            }

                            if (bestVolume > 0)
                            {
                                state.RemDeadVol = state.PackedVolume + (long)vpx * state.RemainPy * vpz - reqMinVol;
                            }

                            FindNextLayer32(
                                ref state, types, uCount, paddedU,
                                allFreeRotation, usePrecomputedNextLayer, canUseInt32Dot,
                                candCount, candDims, candProvMask, minDiffMat,
                                remCount, variantTypeDys, variantTypeDyCount, variantFitDys, variantFitDyCount);
                        }
                    }
                    while (state.Packing);

                    bool isBetter = state.PackedVolume > bestVolume
                        || (state.PackedVolume == bestVolume && bestVariant > 0 && (
                            state.PackedItemCount > bestPackedCount
                            || (state.PackedItemCount == bestPackedCount && variant < bestVariant)));
                    if (isBetter)
                    {
                        bestVolume = state.PackedVolume;
                        bestVariant = variant;
                        bestLayerThickness = sortedLayers[li].LayerDim;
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

            decimal exactPackedVol = scale == 1L
                ? (decimal)bestVolume
                : (decimal)bestVolume / scale / scale / scale;

            if (minPackedVolume > 0m && !(bestPackedCount == totalValidCount && minPackedVolume <= totalItemVol) && exactPackedVol < minPackedVolume)
            {
                return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
            }

            if (!writePlacements && packedPerSpec.IsEmpty)
            {
                if (!Unsafe.IsNullRef(ref exactVolume))
                {
                    exactVolume = ExactPackVolume.FromScaled(scale, bestVolume);
                }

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

            // Replay best (bestVariant, bestLayerThickness) to emit placements / packedPerSpec
            GetVariantContainerDims32(bestVariant, sL, sW, sH, out int bpx, out int bpy, out int bpz);
            int bestCandCount, bestOrientCount, bestVariantMinDim;
            if (invariantAcrossVariants || lastBuiltVariant == bestVariant)
            {
                bestCandCount = cachedCandCount;
                bestOrientCount = cachedOrientCount;
                bestVariantMinDim = cachedVariantMinDim;
            }
            else
            {
                bestCandCount = BuildVariantData32(
                    bestVariant, bpx, bpy, bpz,
                    allFreeRotation, types, uCount, paddedU, totalCount,
                    sortBuf, oDx, oDy, oDz, oType, oTieSpan, oDyGroupStart,
                    typeOrientBits, typeMinDy,
                    typeOrientStart, typeOrientCount, typeOrientSlots,
                    candDims, candProvMask, sortedLayers, minDiffMat, usePrecomputedNextLayer,
                    variantTypeDys, variantTypeDyCount, variantFitDys, variantFitDyCount,
                    out bestOrientCount, out bestVariantMinDim);
            }

            state.Px = bpx;
            state.Py = bpy;
            state.Pz = bpz;
            state.GlobalMinDim = bestVariantMinDim;
            state.HundredPercentPacked = false;
            state.PackedVolume = 0;
            state.PackedItemCount = 0;
            state.PackedY = 0;
            state.Packing = true;
            state.LayerThickness = bestLayerThickness;
            state.RemainPy = bpy;
            state.RemainPz = bpz;

            totalCount.Slice(0, uCount).CopyTo(remCount);
            for (int u = 0; u < uCount; u++)
            {
                ref var t = ref types[u];
                t.CurrentRunOffset = 0;
                t.CurrentRunRemaining = runs[t.RunStart].Count;
            }

            bool bestFast64 = bestOrientCount <= 64 && uCount <= 64;
            ulong bestAllOrientsMask = bestOrientCount >= 64 ? ulong.MaxValue : ((1UL << bestOrientCount) - 1UL);
            state.ActiveTypeMask = initialTypeMask;
            state.ActiveOrientMask = bestAllOrientsMask;
            if (!bestFast64)
            {
                int bestActiveWords = (bestOrientCount + 63) >> 6;
                ulong bestTailMask = (bestOrientCount & 63) == 0 ? ulong.MaxValue : ((1UL << (bestOrientCount & 63)) - 1UL);
                activeOrientBits.Slice(0, bestActiveWords).Fill(ulong.MaxValue);
                activeOrientBits[bestActiveWords - 1] = bestTailMask;
            }

            byte decScale = ScaleToDecimalPlaces(scale);

            do
            {
                state.LayerInLayer = 0;
                PackLayer32Emit(
                    ref state, bestFast64, bestOrientCount, bestAllOrientsMask,
                    types, runs, remCount, typeVol, typeOrientBits,
                    typeOrientStart, typeOrientCount, typeOrientSlots, activeOrientBits,
                    oDx, oDy, oDz, oType, oTieSpan, oDyGroupStart,
                    initialSkyX, initialSkyZ,
                    destinationPlacements, packedPerSpec, writePlacements,
                    bestVariant, decScale);

                state.PackedY += state.LayerThickness;
                state.RemainPy = bpy - state.PackedY;

                if (state.LayerInLayer > 0 && state.Packing)
                {
                    state.PrePackedY = state.PackedY;
                    state.PreRemainPy = state.RemainPy;
                    state.RemainPy = state.LayerThickness - state.PreLayer;
                    state.PackedY = state.PackedY - state.LayerThickness + state.PreLayer;
                    state.RemainPz = state.LilZ;
                    state.LayerThickness = state.LayerInLayer;

                    PackLayer32Emit(
                        ref state, bestFast64, bestOrientCount, bestAllOrientsMask,
                        types, runs, remCount, typeVol, typeOrientBits,
                        typeOrientStart, typeOrientCount, typeOrientSlots, activeOrientBits,
                        oDx, oDy, oDz, oType, oTieSpan, oDyGroupStart,
                        initialSkyX, initialSkyZ,
                        destinationPlacements, packedPerSpec, writePlacements,
                        bestVariant, decScale);

                    state.PackedY = state.PrePackedY;
                    state.RemainPy = state.PreRemainPy;
                    state.RemainPz = bpz;
                }

                if (state.Packing)
                {
                    FindNextLayer32(
                        ref state, types, uCount, paddedU,
                        allFreeRotation, usePrecomputedNextLayer, canUseInt32Dot,
                        bestCandCount, candDims, candProvMask, minDiffMat,
                        remCount, variantTypeDys, variantTypeDyCount, variantFitDys, variantFitDyCount);
                }
            }
            while (state.Packing);

            // Compute exact decimal volume once at the end (uCount multiplies instead of packedCount * 2)
            decimal packedVolDecimal = 0m;
            for (int u = 0; u < uCount; u++)
            {
                int packedOfU = totalCount[u] - remCount[u];
                if (packedOfU > 0)
                {
                    ref readonly var t = ref types[u];
                    packedVolDecimal += (t.OrigD1 * t.OrigD2 * t.OrigD3) * packedOfU;
                }
            }

            writtenPlacements = writePlacements ? state.PackedItemCount : 0;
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
            if (state.RentedSkyX != null) ArrayPool<int>.Shared.Return(state.RentedSkyX);
            if (state.RentedSkyZ != null) ArrayPool<int>.Shared.Return(state.RentedSkyZ);
            if (rentedSortedLayers != null) ArrayPool<CandidateLayer32>.Shared.Return(rentedSortedLayers);
            if (rentedSortBuf != null) ArrayPool<OrientTemp32>.Shared.Return(rentedSortBuf);
            if (rentedByteSlab != null) ArrayPool<byte>.Shared.Return(rentedByteSlab);
            if (rentedUshortSlab != null) ArrayPool<ushort>.Shared.Return(rentedUshortSlab);
            if (rentedUlongSlab != null) ArrayPool<ulong>.Shared.Return(rentedUlongSlab);
            if (rentedTypeVol != null) ArrayPool<long>.Shared.Return(rentedTypeVol);
            if (rentedIntSlab != null) ArrayPool<int>.Shared.Return(rentedIntSlab);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetVariantContainerDims32(int variant, int l, int w, int h, out int px, out int py, out int pz)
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

    private static bool AreConstrainedVariantOrientationsEqual32(Span<UniqueTypeScaled> types, int curVariant, int earlierVariant)
    {
        Span<OrientTemp32> curBuf = stackalloc OrientTemp32[6];
        Span<OrientTemp32> prevBuf = stackalloc OrientTemp32[6];

        for (int u = 0; u < types.Length; u++)
        {
            ref readonly var t = ref types[u];
            byte mCur = OrientationMath.GetSolverOrigIdxMaskForVariant(curVariant, (ItemOrientations)t.AllowedMask);
            byte mPrev = OrientationMath.GetSolverOrigIdxMaskForVariant(earlierVariant, (ItemOrientations)t.AllowedMask);
            if (mCur == mPrev) continue;

            int d1 = (int)t.D1, d2 = (int)t.D2, d3 = (int)t.D3;
            int c1 = 0;
            if ((mCur & (1 << 0)) != 0) TryAddLocalOrient32(curBuf, ref c1, d1, d2, d3, 0, 0);
            if ((mCur & (1 << 1)) != 0) TryAddLocalOrient32(curBuf, ref c1, d1, d3, d2, 0, 1);
            if ((mCur & (1 << 2)) != 0) TryAddLocalOrient32(curBuf, ref c1, d2, d1, d3, 0, 2);
            if ((mCur & (1 << 3)) != 0) TryAddLocalOrient32(curBuf, ref c1, d2, d3, d1, 0, 3);
            if ((mCur & (1 << 4)) != 0) TryAddLocalOrient32(curBuf, ref c1, d3, d1, d2, 0, 4);
            if ((mCur & (1 << 5)) != 0) TryAddLocalOrient32(curBuf, ref c1, d3, d2, d1, 0, 5);

            int c2 = 0;
            if ((mPrev & (1 << 0)) != 0) TryAddLocalOrient32(prevBuf, ref c2, d1, d2, d3, 0, 0);
            if ((mPrev & (1 << 1)) != 0) TryAddLocalOrient32(prevBuf, ref c2, d1, d3, d2, 0, 1);
            if ((mPrev & (1 << 2)) != 0) TryAddLocalOrient32(prevBuf, ref c2, d2, d1, d3, 0, 2);
            if ((mPrev & (1 << 3)) != 0) TryAddLocalOrient32(prevBuf, ref c2, d2, d3, d1, 0, 3);
            if ((mPrev & (1 << 4)) != 0) TryAddLocalOrient32(prevBuf, ref c2, d3, d1, d2, 0, 4);
            if ((mPrev & (1 << 5)) != 0) TryAddLocalOrient32(prevBuf, ref c2, d3, d2, d1, 0, 5);

            if (c1 != c2) return false;
            for (int i = 0; i < c1; i++)
            {
                if (curBuf[i].Dx != prevBuf[i].Dx || curBuf[i].Dy != prevBuf[i].Dy || curBuf[i].Dz != prevBuf[i].Dz)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static int BuildVariantData32(
        int variant, int vpx, int vpy, int vpz,
        bool allFreeRotation,
        Span<UniqueTypeScaled> types,
        int uCount, int paddedU,
        Span<int> totalCounts,
        Span<OrientTemp32> sortBuf,
        Span<int> oDx, Span<int> oDy, Span<int> oDz,
        Span<ushort> oType,
        Span<ushort> oTieSpan, Span<ushort> oDyGroupStart,
        Span<ulong> typeOrientBits, Span<int> typeMinDy,
        Span<int> typeOrientStart, Span<int> typeOrientCount, Span<int> typeOrientSlots,
        Span<int> candDims, Span<ulong> candProvMask,
        Span<CandidateLayer32> sortedLayers,
        Span<int> minDiffMat, bool buildMinDiffMat,
        Span<int> variantTypeDys, Span<byte> variantTypeDyCount,
        Span<int> variantFitDys, Span<byte> variantFitDyCount,
        out int orientCount, out int variantMinDim)
    {
        int oLen = 0;
        int candLen = 0;
        int minDimAll = int.MaxValue;
        bool trackProvMask = uCount <= 64;

        Span<OrientTemp32> localOrients = stackalloc OrientTemp32[6];

        for (int u = 0; u < uCount; u++)
        {
            ref var t = ref types[u];
            int minDy = int.MaxValue;
            ulong uBit = trackProvMask ? (1UL << u) : 0UL;

            if (allFreeRotation)
            {
                int tc = t.OrientCount;
                for (int o = 0; o < tc; o++)
                {
                    ref readonly var e = ref t.Orients[o];
                    int dx = (int)e.Dx;
                    int dy = (int)e.Dy;
                    int dz = (int)e.Dz;
                    if (dx <= vpx && dy <= vpy && dz <= vpz)
                    {
                        sortBuf[oLen++] = new OrientTemp32 { Dx = dx, Dy = dy, Dz = dz, Type = (ushort)u, OrigIdx = e.OrigIdx };
                        if (dy < minDy) minDy = dy;
                        int m3 = dx < dy ? dx : dy;
                        if (dz < m3) m3 = dz;
                        if (m3 < minDimAll) minDimAll = m3;
                    }
                }

                // Candidate layers in exact ListCandidateLayersScaled order: D1, D2, D3
                int d1 = (int)t.D1, d2 = (int)t.D2, d3 = (int)t.D3;
                for (int y = 0; y < 3; y++)
                {
                    int exdim, dim2, dim3;
                    if (y == 0) { exdim = d1; dim2 = d2; dim3 = d3; }
                    else if (y == 1) { exdim = d2; dim2 = d1; dim3 = d3; }
                    else { exdim = d3; dim2 = d1; dim3 = d2; }

                    if (exdim > vpy || !((dim2 <= vpx && dim3 <= vpz) || (dim3 <= vpx && dim2 <= vpz)))
                    {
                        continue;
                    }

                    int found = -1;
                    for (int i = 0; i < candLen; i++)
                    {
                        if (candDims[i] == exdim) { found = i; break; }
                    }
                    if (found == -1)
                    {
                        candDims[candLen] = exdim;
                        if (trackProvMask) candProvMask[candLen] = uBit;
                        candLen++;
                    }
                    else if (trackProvMask)
                    {
                        candProvMask[found] |= uBit;
                    }
                }
            }
            else
            {
                int d1 = (int)t.D1, d2 = (int)t.D2, d3 = (int)t.D3;
                byte solverMask = OrientationMath.GetSolverOrigIdxMaskForVariant(variant, (ItemOrientations)t.AllowedMask);
                int locCount = 0;
                if ((solverMask & (1 << 0)) != 0) TryAddLocalOrient32(localOrients, ref locCount, d1, d2, d3, (ushort)u, 0);
                if ((solverMask & (1 << 1)) != 0) TryAddLocalOrient32(localOrients, ref locCount, d1, d3, d2, (ushort)u, 1);
                if ((solverMask & (1 << 2)) != 0) TryAddLocalOrient32(localOrients, ref locCount, d2, d1, d3, (ushort)u, 2);
                if ((solverMask & (1 << 3)) != 0) TryAddLocalOrient32(localOrients, ref locCount, d2, d3, d1, (ushort)u, 3);
                if ((solverMask & (1 << 4)) != 0) TryAddLocalOrient32(localOrients, ref locCount, d3, d1, d2, (ushort)u, 4);
                if ((solverMask & (1 << 5)) != 0) TryAddLocalOrient32(localOrients, ref locCount, d3, d2, d1, (ushort)u, 5);

                // Record unique allowed Dy values for exact minD evals in ListCand / FindNextLayer,
                // and exact fitting Dy order in variantFitDys / variantFitDyCount for legacy tie-breaking.
                int dyBase = u * 3;
                int dyCnt = 0;
                int fitDyCnt = 0;
                for (int o = 0; o < locCount; o++)
                {
                    ref readonly var lo = ref localOrients[o];
                    int dy = lo.Dy;
                    int dySlot = -1;
                    for (int d = 0; d < dyCnt; d++)
                    {
                        if (variantTypeDys[dyBase + d] == dy) { dySlot = d; break; }
                    }
                    if (dySlot == -1)
                    {
                        dySlot = dyCnt++;
                        variantTypeDys[dyBase + dySlot] = dy;
                    }

                    if (lo.Dx <= vpx && dy <= vpy && lo.Dz <= vpz)
                    {
                        bool fitSeen = false;
                        for (int f = 0; f < fitDyCnt; f++)
                        {
                            if (variantFitDys[dyBase + f] == dy) { fitSeen = true; break; }
                        }
                        if (!fitSeen)
                        {
                            variantFitDys[dyBase + fitDyCnt++] = dy;
                        }
                        sortBuf[oLen++] = lo;
                        if (dy < minDy) minDy = dy;
                        int m3 = lo.Dx < dy ? lo.Dx : dy;
                        if (lo.Dz < m3) m3 = lo.Dz;
                        if (m3 < minDimAll) minDimAll = m3;

                        int found = -1;
                        for (int i = 0; i < candLen; i++)
                        {
                            if (candDims[i] == dy) { found = i; break; }
                        }
                        if (found == -1)
                        {
                            candDims[candLen] = dy;
                            if (trackProvMask) candProvMask[candLen] = uBit;
                            candLen++;
                        }
                        else if (trackProvMask)
                        {
                            candProvMask[found] |= uBit;
                        }
                    }
                }
                variantTypeDyCount[u] = (byte)dyCnt;
                variantFitDyCount[u] = (byte)fitDyCnt;
            }

            typeMinDy[u] = minDy;
        }

        orientCount = oLen;
        variantMinDim = minDimAll;
        if (oLen == 0 || candLen == 0)
        {
            return 0;
        }

        // Sort orientations by (Dy DESC, Dx DESC, Type ASC, OrigIdx ASC) — strictly 0-alloc
        SortOrientTemp32(sortBuf.Slice(0, oLen));

        // Scatter into SoA arrays (must match fast64 = oLen <= 64 && uCount <= 64!)
        if (oLen <= 64 && uCount <= 64)
        {
            typeOrientBits.Slice(0, uCount).Clear();
            for (int i = 0; i < oLen; i++)
            {
                ref readonly var e = ref sortBuf[i];
                oDx[i] = e.Dx;
                oDy[i] = e.Dy;
                oDz[i] = e.Dz;
                oType[i] = e.Type;
                typeOrientBits[e.Type] |= 1UL << i;
            }
        }
        else
        {
            typeOrientCount.Slice(0, uCount).Clear();
            for (int i = 0; i < oLen; i++)
            {
                ref readonly var e = ref sortBuf[i];
                oDx[i] = e.Dx;
                oDy[i] = e.Dy;
                oDz[i] = e.Dz;
                oType[i] = e.Type;
                typeOrientCount[e.Type]++;
            }

            int pos = 0;
            for (int u = 0; u < uCount; u++)
            {
                typeOrientStart[u] = pos;
                pos += typeOrientCount[u];
                typeOrientCount[u] = 0;
            }

            for (int i = 0; i < oLen; i++)
            {
                int u = oType[i];
                int slot = typeOrientStart[u] + typeOrientCount[u]++;
                typeOrientSlots[slot] = i;
            }
        }

        int paddedO = oLen + 8;
        for (int i = oLen; i < paddedO; i++)
        {
            oDx[i] = int.MaxValue;
            oDy[i] = 0;
            oDz[i] = int.MaxValue;
        }

        // Compute oDyGroupStart and oTieSpan
        oDyGroupStart[0] = 0;
        for (int i = 1; i < oLen; i++)
        {
            oDyGroupStart[i] = oDy[i] == oDy[i - 1] ? oDyGroupStart[i - 1] : (ushort)i;
        }
        oTieSpan[oLen - 1] = 0;
        for (int i = oLen - 2; i >= 0; i--)
        {
            oTieSpan[i] = (oDy[i] == oDy[i + 1] && oDx[i] == oDx[i + 1]) ? (ushort)(oTieSpan[i + 1] + 1) : (ushort)0;
        }

        // Compute candidate layer evals & precompute minDiffMat
        for (int li = 0; li < candLen; li++)
        {
            int exdim = candDims[li];
            long eval = 0;
            int rowBase = li * paddedU;

            if (allFreeRotation)
            {
                for (int v = 0; v < uCount; v++)
                {
                    ref readonly var tv = ref types[v];
                    int d1 = Math.Abs(exdim - (int)tv.D1);
                    int d2 = Math.Abs(exdim - (int)tv.D2);
                    int d3 = Math.Abs(exdim - (int)tv.D3);
                    int minD = d1 < d2 ? d1 : d2;
                    if (d3 < minD) minD = d3;
                    if (buildMinDiffMat) minDiffMat[rowBase + v] = minD;
                    eval += (long)minD * totalCounts[v];
                }
            }
            else
            {
                for (int v = 0; v < uCount; v++)
                {
                    int dyBase = v * 3;
                    int dyCnt = variantTypeDyCount[v] & 0x0F;
                    int minD = Math.Abs(exdim - variantTypeDys[dyBase]);
                    for (int d = 1; d < dyCnt; d++)
                    {
                        int diff = Math.Abs(exdim - variantTypeDys[dyBase + d]);
                        if (diff < minD) minD = diff;
                    }
                    if (buildMinDiffMat) minDiffMat[rowBase + v] = minD;
                    eval += (long)minD * totalCounts[v];
                }
            }

            if (buildMinDiffMat)
            {
                for (int v = uCount; v < paddedU; v++)
                {
                    minDiffMat[rowBase + v] = 0;
                }
            }

            sortedLayers[li] = new CandidateLayer32 { LayerDim = exdim, LayerEval = eval };
        }

        // Stable insertion sort of sortedLayers by LayerEval ascending
        for (int i = 1; i < candLen; i++)
        {
            var key = sortedLayers[i];
            int j = i - 1;
            while (j >= 0 && sortedLayers[j].LayerEval > key.LayerEval)
            {
                sortedLayers[j + 1] = sortedLayers[j];
                j--;
            }
            sortedLayers[j + 1] = key;
        }

        return candLen;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompareOrientTemp32(OrientTemp32 a, OrientTemp32 b)
    {
        if (a.Dy != b.Dy) return b.Dy - a.Dy;
        if (a.Dx != b.Dx) return b.Dx - a.Dx;
        if (a.Type != b.Type) return a.Type - b.Type;
        return a.OrigIdx - b.OrigIdx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TryAddLocalOrient32(Span<OrientTemp32> buf, ref int count, int x, int y, int z, ushort type, byte origIdx)
    {
        for (int i = 0; i < count; i++)
        {
            ref readonly var e = ref buf[i];
            if (e.Dx == x && e.Dy == y && e.Dz == z) return;
        }
        buf[count++] = new OrientTemp32 { Dx = x, Dy = y, Dz = z, Type = type, OrigIdx = origIdx };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FindLayerStartIdx32(int layerThick, int orientCount, ref int dyBase)
    {
        int lo = 0, hi = orientCount;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (Unsafe.Add(ref dyBase, mid) > layerThick)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        return lo;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ScaleToDecimalPlaces(long scale) => scale switch
    {
        1L => 0,
        10L => 1,
        100L => 2,
        1_000L => 3,
        10_000L => 4,
        100_000L => 5,
        _ => 6
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MapVariantInts32(
        int variant,
        int cx, int cy, int cz,
        int dx, int dy, int dz,
        out int outX, out int outY, out int outZ,
        out int outDx, out int outDy, out int outDz)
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ResolveTieSlow32Fast64(
        int idx, int tieSpan, int szIdx, int skyLen, int minZ, int hmz, ulong m,
        ref int szBase, ref int dzBase)
    {
        int hz = skyLen == 1
            ? hmz
            : (szIdx == 0 ? Unsafe.Add(ref szBase, 1) - minZ : Unsafe.Add(ref szBase, szIdx - 1) - minZ);
        int bestIdx = idx;
        int bestSz = Math.Abs(hz - Unsafe.Add(ref dzBase, idx));
        int end = idx + tieSpan;
        for (int j = idx + 1; j <= end; j++)
        {
            if (((m >> j) & 1UL) != 0)
            {
                int dz = Unsafe.Add(ref dzBase, j);
                if (dz <= hmz)
                {
                    int sz = Math.Abs(hz - dz);
                    if (sz < bestSz)
                    {
                        bestSz = sz;
                        bestIdx = j;
                    }
                }
            }
        }
        return bestIdx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FindBox32Fast64(
        int hmx, int hmy, int hmz,
        int szIdx, int skyLen, int minZ,
        bool allowLiL,
        ulong activeOrientMask,
        int layerStartIdx, ulong layerHeightMask,
        ref int szBase, ref int dxBase, ref int dyBase, ref int dzBase,
        ref ushort tieSpanBase, ref ushort dyGroupStartBase,
        out bool isBBox)
    {
        isBBox = false;

        ulong m = activeOrientMask & layerHeightMask;
        if (m != 0)
        {
            if (Vector256.IsHardwareAccelerated)
            {
                var vHmx = Vector256.Create(hmx);
                var vHmz = Vector256.Create(hmz);
                int k = BitOperations.TrailingZeroCount(m);
                ulong shifted = m >> k;
                while (true)
                {
                    var vx = Vector256.LoadUnsafe(ref dxBase, (nuint)k);
                    var vz = Vector256.LoadUnsafe(ref dzBase, (nuint)k);
                    var tooBig = Vector256.GreaterThan(vx, vHmx) | Vector256.GreaterThan(vz, vHmz);
                    uint hits = (uint)shifted & 0xFFu & ~tooBig.ExtractMostSignificantBits();
                    if (hits != 0)
                    {
                        int idx = k + BitOperations.TrailingZeroCount(hits);
                        int tieSpan = Unsafe.Add(ref tieSpanBase, idx);
                        return tieSpan == 0 ? idx : ResolveTieSlow32Fast64(idx, tieSpan, szIdx, skyLen, minZ, hmz, m, ref szBase, ref dzBase);
                    }
                    shifted >>= 8;
                    if (shifted == 0) break;
                    int skip = BitOperations.TrailingZeroCount(shifted);
                    shifted >>= skip;
                    k += 8 + skip;
                }
            }
            else
            {
                do
                {
                    int idx = BitOperations.TrailingZeroCount(m);
                    if (Unsafe.Add(ref dxBase, idx) <= hmx && Unsafe.Add(ref dzBase, idx) <= hmz)
                    {
                        int tieSpan = Unsafe.Add(ref tieSpanBase, idx);
                        return tieSpan == 0 ? idx : ResolveTieSlow32Fast64(idx, tieSpan, szIdx, skyLen, minZ, hmz, m, ref szBase, ref dzBase);
                    }
                    m &= m - 1;
                }
                while (m != 0);
            }
        }

        if (!allowLiL || layerStartIdx == 0)
        {
            return -1;
        }

        return FindBBox32Fast64(
            hmx, hmy, szIdx, skyLen, minZ, hmz, activeOrientMask, layerStartIdx,
            ref szBase, ref dxBase, ref dyBase, ref dzBase, ref tieSpanBase, ref dyGroupStartBase,
            out isBBox);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int FindBBox32Fast64(
        int hmx, int hmy, int szIdx, int skyLen, int minZ, int hmz,
        ulong activeOrientMask, int layerStartIdx,
        ref int szBase, ref int dxBase, ref int dyBase, ref int dzBase,
        ref ushort tieSpanBase, ref ushort dyGroupStartBase,
        out bool isBBox)
    {
        isBBox = false;
        ulong aboveMask = layerStartIdx >= 64 ? activeOrientMask : (activeOrientMask & ((1UL << layerStartIdx) - 1UL));
        while (aboveMask != 0)
        {
            int idx = 63 - BitOperations.LeadingZeroCount(aboveMask);
            aboveMask &= ~(1UL << idx);

            int dy = Unsafe.Add(ref dyBase, idx);
            if (dy > hmy) break;

            if (Unsafe.Add(ref dxBase, idx) <= hmx && Unsafe.Add(ref dzBase, idx) <= hmz)
            {
                // Found minimal fitting Dy > hy; scan forward from group start to get exact (Dx DESC, Type ASC, OrigIdx ASC)
                int gStart = Unsafe.Add(ref dyGroupStartBase, idx);
                for (int k = gStart; k <= idx; k++)
                {
                    if (((activeOrientMask >> k) & 1UL) != 0 &&
                        Unsafe.Add(ref dxBase, k) <= hmx &&
                        Unsafe.Add(ref dzBase, k) <= hmz)
                    {
                        int tieSpan = Unsafe.Add(ref tieSpanBase, k);
                        int bestIdx = k;
                        if (tieSpan > 0)
                        {
                            int hz = skyLen == 1
                                ? hmz
                                : (szIdx == 0 ? Unsafe.Add(ref szBase, 1) - minZ : Unsafe.Add(ref szBase, szIdx - 1) - minZ);
                            int bestSz = Math.Abs(hz - Unsafe.Add(ref dzBase, k));
                            int end = Math.Min(idx, k + tieSpan);
                            for (int j = k + 1; j <= end; j++)
                            {
                                if (((activeOrientMask >> j) & 1UL) != 0)
                                {
                                    int dz = Unsafe.Add(ref dzBase, j);
                                    if (dz <= hmz)
                                    {
                                        int sz = Math.Abs(hz - dz);
                                        if (sz < bestSz)
                                        {
                                            bestSz = sz;
                                            bestIdx = j;
                                        }
                                    }
                                }
                            }
                        }
                        isBBox = true;
                        return bestIdx;
                    }
                }
            }
        }

        return -1;
    }

    private static int FindBox32General(
        int hmx, int hy, int hmy, int hz, int hmz,
        bool allowLiL, int globalMinDim,
        int orientCount, int layerStartIdx,
        ref ulong activeBitsBase,
        ref int dxBase, ref int dyBase, ref int dzBase,
        ref ushort tieSpanBase, ref ushort dyGroupStartBase,
        out bool isBBox)
    {
        isBBox = false;
        int effectiveHmy = allowLiL ? hmy : hy;
        int minGap = hmx < effectiveHmy ? hmx : effectiveHmy;
        if (hmz < minGap) minGap = hmz;
        if (minGap < globalMinDim) return -1;

        if (layerStartIdx < orientCount)
        {
            if (Vector256.IsHardwareAccelerated)
            {
                var vHmx = Vector256.Create(hmx);
                var vHmz = Vector256.Create(hmz);
                int k = layerStartIdx & ~7;
                uint firstShiftMask = 0xFFu << (layerStartIdx & 7);

                for (; k < orientCount; k += 8)
                {
                    ulong word = Unsafe.Add(ref activeBitsBase, k >> 6);
                    uint activeChunk = (uint)(word >> (k & 63)) & firstShiftMask & 0xFFu;
                    firstShiftMask = 0xFFu;
                    if (activeChunk == 0) continue;

                    var vx = Vector256.LoadUnsafe(ref dxBase, (nuint)k);
                    var vz = Vector256.LoadUnsafe(ref dzBase, (nuint)k);
                    var tooBig = Vector256.GreaterThan(vx, vHmx) | Vector256.GreaterThan(vz, vHmz);
                    uint hits = activeChunk & ~tooBig.ExtractMostSignificantBits();
                    if (hits != 0)
                    {
                        int idx = k + BitOperations.TrailingZeroCount(hits);
                        return ResolveTie32General(idx, hz, hmz, orientCount - 1, ref activeBitsBase, ref dzBase, ref tieSpanBase);
                    }
                }
            }
            else
            {
                for (int i = layerStartIdx; i < orientCount; i++)
                {
                    if (((Unsafe.Add(ref activeBitsBase, i >> 6) >> (i & 63)) & 1UL) != 0 &&
                        Unsafe.Add(ref dxBase, i) <= hmx &&
                        Unsafe.Add(ref dzBase, i) <= hmz)
                    {
                        return ResolveTie32General(i, hz, hmz, orientCount - 1, ref activeBitsBase, ref dzBase, ref tieSpanBase);
                    }
                }
            }
        }

        if (!allowLiL || layerStartIdx == 0)
        {
            return -1;
        }

        for (int idx = layerStartIdx - 1; idx >= 0; idx--)
        {
            if (((Unsafe.Add(ref activeBitsBase, idx >> 6) >> (idx & 63)) & 1UL) == 0) continue;
            int dy = Unsafe.Add(ref dyBase, idx);
            if (dy > hmy) break;
            if (Unsafe.Add(ref dxBase, idx) <= hmx && Unsafe.Add(ref dzBase, idx) <= hmz)
            {
                int gStart = Unsafe.Add(ref dyGroupStartBase, idx);
                for (int k = gStart; k <= idx; k++)
                {
                    if (((Unsafe.Add(ref activeBitsBase, k >> 6) >> (k & 63)) & 1UL) != 0 &&
                        Unsafe.Add(ref dxBase, k) <= hmx &&
                        Unsafe.Add(ref dzBase, k) <= hmz)
                    {
                        isBBox = true;
                        return ResolveTie32General(k, hz, hmz, idx, ref activeBitsBase, ref dzBase, ref tieSpanBase);
                    }
                }
            }
        }

        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ResolveTie32General(
        int idx, int hz, int hmz, int maxIdx,
        ref ulong activeBitsBase, ref int dzBase, ref ushort tieSpanBase)
    {
        int tieSpan = Unsafe.Add(ref tieSpanBase, idx);
        if (tieSpan == 0) return idx;

        int bestIdx = idx;
        int bestSz = Math.Abs(hz - Unsafe.Add(ref dzBase, idx));
        int end = Math.Min(maxIdx, idx + tieSpan);
        for (int j = idx + 1; j <= end; j++)
        {
            if (((Unsafe.Add(ref activeBitsBase, j >> 6) >> (j & 63)) & 1UL) != 0)
            {
                int dz = Unsafe.Add(ref dzBase, j);
                if (dz <= hmz)
                {
                    int sz = Math.Abs(hz - dz);
                    if (sz < bestSz)
                    {
                        bestSz = sz;
                        bestIdx = j;
                    }
                }
            }
        }
        return bestIdx;
    }

    private static void GrowSkyline32(ref Span<int> skyX, ref Span<int> skyZ, ref int[]? rentedX, ref int[]? rentedZ)
    {
        int newCap = skyX.Length * 2;
        var newX = ArrayPool<int>.Shared.Rent(newCap);
        int[] newZ;
        try
        {
            newZ = ArrayPool<int>.Shared.Rent(newCap);
        }
        catch
        {
            ArrayPool<int>.Shared.Return(newX);
            throw;
        }
        skyX.CopyTo(newX);
        skyZ.CopyTo(newZ);
        if (rentedX != null) ArrayPool<int>.Shared.Return(rentedX);
        if (rentedZ != null) ArrayPool<int>.Shared.Return(rentedZ);
        rentedX = newX;
        rentedZ = newZ;
        skyX = newX;
        skyZ = newZ;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SkyRemove1(ref int sxBase, ref int szBase, int pos, ref int skyLen)
    {
        int last = skyLen - 1;
        for (int i = pos; i < last; i++)
        {
            Unsafe.Add(ref sxBase, i) = Unsafe.Add(ref sxBase, i + 1);
            Unsafe.Add(ref szBase, i) = Unsafe.Add(ref szBase, i + 1);
        }
        skyLen = last;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SkyRemove2(ref int sxBase, ref int szBase, int pos, ref int skyLen)
    {
        int newLen = skyLen - 2;
        for (int i = pos; i < newLen; i++)
        {
            Unsafe.Add(ref sxBase, i) = Unsafe.Add(ref sxBase, i + 2);
            Unsafe.Add(ref szBase, i) = Unsafe.Add(ref szBase, i + 2);
        }
        skyLen = newLen;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SkyInsertFast(ref int sxBase, ref int szBase, int pos, int cumX, int cumZ, ref int skyLen)
    {
        for (int i = skyLen; i > pos; i--)
        {
            Unsafe.Add(ref sxBase, i) = Unsafe.Add(ref sxBase, i - 1);
            Unsafe.Add(ref szBase, i) = Unsafe.Add(ref szBase, i - 1);
        }
        Unsafe.Add(ref sxBase, pos) = cumX;
        Unsafe.Add(ref szBase, pos) = cumZ;
        skyLen++;
    }

    private static void PackLayer32Search64(
        ref Int32SolverState state,
        int uCount, int orientCount, ulong allOrientsMask,
        Span<int> remCount, Span<long> typeVol, Span<ulong> typeOrientBits,
        Span<int> oDx, Span<int> oDy, Span<int> oDz,
        Span<ushort> oType, Span<ushort> oTieSpan, Span<ushort> oDyGroupStart,
        Span<int> initialSkyX, Span<int> initialSkyZ)
    {
        int layerThick = state.LayerThickness;
        if (layerThick == 0)
        {
            state.Packing = false;
            return;
        }

        Span<int> skyX = state.RentedSkyX != null ? state.RentedSkyX : initialSkyX;
        Span<int> skyZ = state.RentedSkyZ != null ? state.RentedSkyZ : initialSkyZ;
        ref int sxBase = ref MemoryMarshal.GetReference(skyX);
        ref int szBase = ref MemoryMarshal.GetReference(skyZ);

        int px = state.Px;
        int remainPy = state.RemainPy;
        int remainPz = state.RemainPz;
        int layerInLayer = state.LayerInLayer;
        int globalMinDim = state.GlobalMinDim;
        long packedVol = state.PackedVolume;
        long remDeadVol = state.RemDeadVol;
        long targetFullVol = state.TotalContainerVolume < state.TotalItemVolume
            ? state.TotalContainerVolume
            : state.TotalItemVolume;
        int packedItemCount = state.PackedItemCount;
        ulong activeTypeMask = state.ActiveTypeMask;
        ulong activeOrientMask = state.ActiveOrientMask;

        ref int dxBase = ref MemoryMarshal.GetReference(oDx);
        ref int dyBase = ref MemoryMarshal.GetReference(oDy);
        ref int dzBase = ref MemoryMarshal.GetReference(oDz);
        ref ushort typeBase = ref MemoryMarshal.GetReference(oType);
        ref ushort tieSpanBase = ref MemoryMarshal.GetReference(oTieSpan);
        ref ushort dyGroupBase = ref MemoryMarshal.GetReference(oDyGroupStart);
        ref int remBase = ref MemoryMarshal.GetReference(remCount);
        ref long volBase = ref MemoryMarshal.GetReference(typeVol);
        ref ulong typeBitsBase = ref MemoryMarshal.GetReference(typeOrientBits);

        int layerStartIdx = FindLayerStartIdx32(layerThick, orientCount, ref dyBase);
        ulong layerHeightMask = layerStartIdx >= orientCount ? 0UL : (allOrientsMask & (ulong.MaxValue << layerStartIdx));

        sxBase = px;
        szBase = 0;
        int skyLen = 1;

        while (true)
        {
            int szIdx = 0;
            int minZ = szBase;
            if (skyLen > 1)
            {
                for (int i = 1; i < skyLen; i++)
                {
                    int z = Unsafe.Add(ref szBase, i);
                    if (z < minZ)
                    {
                        minZ = z;
                        szIdx = i;
                    }
                }
            }

            int segCumX = Unsafe.Add(ref sxBase, szIdx);
            int prevCumX = szIdx == 0 ? 0 : Unsafe.Add(ref sxBase, szIdx - 1);
            int lenx = segCumX - prevCumX;
            int lpz = remainPz - minZ;

            int found;
            if (lenx >= globalMinDim && lpz >= globalMinDim)
            {
                ulong m = activeOrientMask & layerHeightMask;
                if (m != 0)
                {
                    if (Vector256.IsHardwareAccelerated)
                    {
                        var vHmx = Vector256.Create(lenx);
                        var vHmz = Vector256.Create(lpz);
                        int k = BitOperations.TrailingZeroCount(m);
                        ulong shifted = m >> k;
                        while (true)
                        {
                            var vx = Vector256.LoadUnsafe(ref dxBase, (nuint)k);
                            var vz = Vector256.LoadUnsafe(ref dzBase, (nuint)k);
                            var tooBig = Vector256.GreaterThan(vx, vHmx) | Vector256.GreaterThan(vz, vHmz);
                            uint hits = (uint)shifted & 0xFFu & ~tooBig.ExtractMostSignificantBits();
                            if (hits != 0)
                            {
                                found = k + BitOperations.TrailingZeroCount(hits);
                                int tieSpan = Unsafe.Add(ref tieSpanBase, found);
                                if (tieSpan != 0)
                                {
                                    found = ResolveTieSlow32Fast64(found, tieSpan, szIdx, skyLen, minZ, lpz, m, ref szBase, ref dzBase);
                                }
                                goto PlaceFound;
                            }
                            shifted >>= 8;
                            if (shifted == 0) break;
                            int skip = BitOperations.TrailingZeroCount(shifted);
                            shifted >>= skip;
                            k += 8 + skip;
                        }
                    }
                    else
                    {
                        ulong ms = m;
                        do
                        {
                            int idx = BitOperations.TrailingZeroCount(ms);
                            if (Unsafe.Add(ref dxBase, idx) <= lenx && Unsafe.Add(ref dzBase, idx) <= lpz)
                            {
                                int tieSpan = Unsafe.Add(ref tieSpanBase, idx);
                                found = tieSpan == 0 ? idx : ResolveTieSlow32Fast64(idx, tieSpan, szIdx, skyLen, minZ, lpz, m, ref szBase, ref dzBase);
                                goto PlaceFound;
                            }
                            ms &= ms - 1;
                        }
                        while (ms != 0);
                    }
                }

                if ((skyLen == 1 || layerInLayer != 0) && layerStartIdx > 0)
                {
                    found = FindBBox32Fast64(
                        lenx, remainPy, szIdx, skyLen, minZ, lpz, activeOrientMask, layerStartIdx,
                        ref szBase, ref dxBase, ref dyBase, ref dzBase, ref tieSpanBase, ref dyGroupBase,
                        out _);
                    if (found >= 0)
                    {
                        int bBoxY = Unsafe.Add(ref dyBase, found);
                        if (layerInLayer == 0)
                        {
                            state.PreLayer = layerThick;
                            state.LilZ = minZ;
                        }
                        layerInLayer += bBoxY - layerThick;
                        layerThick = bBoxY;
                        layerStartIdx = FindLayerStartIdx32(layerThick, orientCount, ref dyBase);
                        layerHeightMask = layerStartIdx >= orientCount ? 0UL : (allOrientsMask & (ulong.MaxValue << layerStartIdx));
                        goto PlaceFound;
                    }
                }
            }

            if (skyLen == 1)
            {
                remDeadVol -= (long)px * lpz * layerThick;
                if (remDeadVol <= 0) state.Packing = false;
                break;
            }

            // Evened: raise/merge segment szIdx with lowest neighbor and accumulate disjoint dead volume
            if (szIdx == 0)
            {
                int dz = Unsafe.Add(ref szBase, 1) - minZ;
                remDeadVol -= (long)segCumX * dz * layerThick;
                if (remDeadVol <= 0) { state.Packing = false; break; }
                SkyRemove1(ref sxBase, ref szBase, 0, ref skyLen);
            }
            else if (szIdx == skyLen - 1)
            {
                int dz = Unsafe.Add(ref szBase, szIdx - 1) - minZ;
                remDeadVol -= (long)lenx * dz * layerThick;
                if (remDeadVol <= 0) { state.Packing = false; break; }
                Unsafe.Add(ref sxBase, szIdx - 1) = segCumX;
                skyLen--;
            }
            else
            {
                int preZ = Unsafe.Add(ref szBase, szIdx - 1);
                int postZ = Unsafe.Add(ref szBase, szIdx + 1);
                int minNeighborZ = preZ < postZ ? preZ : postZ;
                remDeadVol -= (long)lenx * (minNeighborZ - minZ) * layerThick;
                if (remDeadVol <= 0) { state.Packing = false; break; }
                if (preZ == postZ)
                {
                    Unsafe.Add(ref sxBase, szIdx - 1) = Unsafe.Add(ref sxBase, szIdx + 1);
                    SkyRemove2(ref sxBase, ref szBase, szIdx, ref skyLen);
                }
                else
                {
                    if (preZ < postZ)
                    {
                        Unsafe.Add(ref sxBase, szIdx - 1) = segCumX;
                    }
                    SkyRemove1(ref sxBase, ref szBase, szIdx, ref skyLen);
                }
            }
            continue;

        PlaceFound:
            int cBoxX = Unsafe.Add(ref dxBase, found);
            int cBoxY = Unsafe.Add(ref dyBase, found);
            int cBoxZ = Unsafe.Add(ref dzBase, found);
            remDeadVol -= (long)cBoxX * cBoxZ * (layerThick - cBoxY);
            if (remDeadVol <= 0)
            {
                state.Packing = false;
                break;
            }
            int cBoxType = Unsafe.Add(ref typeBase, found);

            // Update compact skyline
            int newZ = minZ + cBoxZ;
            if (skyLen == 1)
            {
                if (cBoxX == segCumX)
                {
                    szBase = newZ;
                }
                else
                {
                    sxBase = cBoxX;
                    szBase = newZ;
                    Unsafe.Add(ref sxBase, 1) = segCumX;
                    Unsafe.Add(ref szBase, 1) = minZ;
                    skyLen = 2;
                }
            }
            else if (szIdx == 0)
            {
                int postZ = Unsafe.Add(ref szBase, 1);
                if (cBoxX == segCumX)
                {
                    if (newZ == postZ) SkyRemove1(ref sxBase, ref szBase, 0, ref skyLen);
                    else szBase = newZ;
                }
                else
                {
                    if (newZ == postZ)
                    {
                        sxBase = segCumX - cBoxX;
                    }
                    else
                    {
                        if (skyLen >= skyX.Length)
                        {
                            GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                            sxBase = ref MemoryMarshal.GetReference(skyX);
                            szBase = ref MemoryMarshal.GetReference(skyZ);
                        }
                        SkyInsertFast(ref sxBase, ref szBase, 1, segCumX, newZ, ref skyLen);
                        sxBase = segCumX - cBoxX;
                    }
                }
            }
            else if (szIdx == skyLen - 1)
            {
                int preZ = Unsafe.Add(ref szBase, szIdx - 1);
                if (cBoxX == lenx)
                {
                    if (newZ == preZ)
                    {
                        Unsafe.Add(ref sxBase, szIdx - 1) = segCumX;
                        skyLen--;
                    }
                    else
                    {
                        Unsafe.Add(ref szBase, szIdx) = newZ;
                    }
                }
                else if (newZ == preZ)
                {
                    Unsafe.Add(ref sxBase, szIdx - 1) = prevCumX + cBoxX;
                }
                else
                {
                    if (skyLen >= skyX.Length)
                    {
                        GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                        sxBase = ref MemoryMarshal.GetReference(skyX);
                        szBase = ref MemoryMarshal.GetReference(skyZ);
                    }
                    SkyInsertFast(ref sxBase, ref szBase, szIdx, prevCumX + cBoxX, newZ, ref skyLen);
                }
            }
            else
            {
                int preZ = Unsafe.Add(ref szBase, szIdx - 1);
                int postZ = Unsafe.Add(ref szBase, szIdx + 1);
                if (preZ == postZ)
                {
                    if (cBoxX == lenx)
                    {
                        if (newZ == preZ)
                        {
                            Unsafe.Add(ref sxBase, szIdx - 1) = Unsafe.Add(ref sxBase, szIdx + 1);
                            SkyRemove2(ref sxBase, ref szBase, szIdx, ref skyLen);
                        }
                        else
                        {
                            Unsafe.Add(ref szBase, szIdx) = newZ;
                        }
                    }
                    else if (prevCumX < px - segCumX)
                    {
                        if (newZ == preZ)
                        {
                            Unsafe.Add(ref sxBase, szIdx) = segCumX - cBoxX;
                        }
                        else
                        {
                            if (skyLen >= skyX.Length)
                            {
                                GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                                sxBase = ref MemoryMarshal.GetReference(skyX);
                                szBase = ref MemoryMarshal.GetReference(skyZ);
                            }
                            SkyInsertFast(ref sxBase, ref szBase, szIdx, prevCumX + cBoxX, newZ, ref skyLen);
                        }
                    }
                    else
                    {
                        if (newZ == preZ)
                        {
                            Unsafe.Add(ref sxBase, szIdx - 1) = prevCumX + cBoxX;
                        }
                        else
                        {
                            if (skyLen >= skyX.Length)
                            {
                                GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                                sxBase = ref MemoryMarshal.GetReference(skyX);
                                szBase = ref MemoryMarshal.GetReference(skyZ);
                            }
                            SkyInsertFast(ref sxBase, ref szBase, szIdx + 1, segCumX, newZ, ref skyLen);
                            Unsafe.Add(ref sxBase, szIdx) = segCumX - cBoxX;
                        }
                    }
                }
                else
                {
                    if (cBoxX == lenx)
                    {
                        if (newZ == preZ)
                        {
                            Unsafe.Add(ref sxBase, szIdx - 1) = segCumX;
                            SkyRemove1(ref sxBase, ref szBase, szIdx, ref skyLen);
                        }
                        else
                        {
                            Unsafe.Add(ref szBase, szIdx) = newZ;
                        }
                    }
                    else if (newZ == preZ)
                    {
                        Unsafe.Add(ref sxBase, szIdx - 1) = prevCumX + cBoxX;
                    }
                    else if (newZ == postZ)
                    {
                        Unsafe.Add(ref sxBase, szIdx) = segCumX - cBoxX;
                    }
                    else
                    {
                        if (skyLen >= skyX.Length)
                        {
                            GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                            sxBase = ref MemoryMarshal.GetReference(skyX);
                            szBase = ref MemoryMarshal.GetReference(skyZ);
                        }
                        SkyInsertFast(ref sxBase, ref szBase, szIdx, prevCumX + cBoxX, newZ, ref skyLen);
                    }
                }
            }

            // Record packed item
            ref int rem = ref Unsafe.Add(ref remBase, cBoxType);
            if (--rem == 0)
            {
                activeTypeMask &= ~(1UL << cBoxType);
                activeOrientMask &= ~Unsafe.Add(ref typeBitsBase, cBoxType);
            }
            packedVol += Unsafe.Add(ref volBase, cBoxType);
            packedItemCount++;

            if (packedVol == targetFullVol)
            {
                state.Packing = false;
                if (uCount == 1 || packedVol == state.TotalItemVolume)
                {
                    state.HundredPercentPacked = true;
                }
                break;
            }
        }

        state.LayerThickness = layerThick;
        state.LayerInLayer = layerInLayer;
        state.PackedVolume = packedVol;
        state.RemDeadVol = remDeadVol;
        state.PackedItemCount = packedItemCount;
        state.ActiveTypeMask = activeTypeMask;
        state.ActiveOrientMask = activeOrientMask;
    }

    private static void PackLayer32SearchGeneral(
        ref Int32SolverState state,
        int uCount, int orientCount,
        Span<int> remCount, Span<long> typeVol,
        Span<int> typeOrientStart, Span<int> typeOrientCount, Span<int> typeOrientSlots,
        Span<ulong> activeOrientBits,
        Span<int> oDx, Span<int> oDy, Span<int> oDz,
        Span<ushort> oType, Span<ushort> oTieSpan, Span<ushort> oDyGroupStart,
        Span<int> initialSkyX, Span<int> initialSkyZ)
    {
        int layerThick = state.LayerThickness;
        if (layerThick == 0)
        {
            state.Packing = false;
            return;
        }

        Span<int> skyX = state.RentedSkyX != null ? state.RentedSkyX : initialSkyX;
        Span<int> skyZ = state.RentedSkyZ != null ? state.RentedSkyZ : initialSkyZ;
        ref int sxBase = ref MemoryMarshal.GetReference(skyX);
        ref int szBase = ref MemoryMarshal.GetReference(skyZ);

        int px = state.Px;
        int remainPy = state.RemainPy;
        int remainPz = state.RemainPz;
        int layerInLayer = state.LayerInLayer;
        int globalMinDim = state.GlobalMinDim;
        long packedVol = state.PackedVolume;
        long remDeadVol = state.RemDeadVol;
        long targetFullVol = state.TotalContainerVolume < state.TotalItemVolume
            ? state.TotalContainerVolume
            : state.TotalItemVolume;
        int packedItemCount = state.PackedItemCount;
        ulong activeTypeMask = state.ActiveTypeMask;
        bool useTypeMask = remCount.Length <= 64;

        ref int dxBase = ref MemoryMarshal.GetReference(oDx);
        ref int dyBase = ref MemoryMarshal.GetReference(oDy);
        ref int dzBase = ref MemoryMarshal.GetReference(oDz);
        ref ushort typeBase = ref MemoryMarshal.GetReference(oType);
        ref ushort tieSpanBase = ref MemoryMarshal.GetReference(oTieSpan);
        ref ushort dyGroupBase = ref MemoryMarshal.GetReference(oDyGroupStart);
        ref ulong activeBitsBase = ref MemoryMarshal.GetReference(activeOrientBits);
        ref int remBase = ref MemoryMarshal.GetReference(remCount);
        ref long volBase = ref MemoryMarshal.GetReference(typeVol);

        int layerStartIdx = FindLayerStartIdx32(layerThick, orientCount, ref dyBase);

        sxBase = px;
        szBase = 0;
        int skyLen = 1;

        while (true)
        {
            int szIdx = 0;
            int minZ = szBase;
            for (int i = 1; i < skyLen; i++)
            {
                int z = Unsafe.Add(ref szBase, i);
                if (z < minZ) { minZ = z; szIdx = i; }
            }

            int segCumX = Unsafe.Add(ref sxBase, szIdx);
            int prevCumX = szIdx == 0 ? 0 : Unsafe.Add(ref sxBase, szIdx - 1);
            int lenx = segCumX - prevCumX;
            int lpz = remainPz - minZ;
            int lenz = skyLen == 1 ? lpz : (szIdx == 0 ? Unsafe.Add(ref szBase, 1) - minZ : Unsafe.Add(ref szBase, szIdx - 1) - minZ);
            bool allowLiL = skyLen == 1 || layerInLayer != 0;

            int found = FindBox32General(
                lenx, layerThick, remainPy, lenz, lpz,
                allowLiL, globalMinDim, orientCount, layerStartIdx,
                ref activeBitsBase, ref dxBase, ref dyBase, ref dzBase, ref tieSpanBase, ref dyGroupBase,
                out bool isBBox);

            if (found < 0)
            {
                if (skyLen == 1)
                {
                    remDeadVol -= (long)px * lpz * layerThick;
                    if (remDeadVol <= 0) state.Packing = false;
                    break;
                }
                if (szIdx == 0)
                {
                    remDeadVol -= (long)segCumX * (Unsafe.Add(ref szBase, 1) - minZ) * layerThick;
                    if (remDeadVol <= 0) { state.Packing = false; break; }
                    SkyRemove1(ref sxBase, ref szBase, 0, ref skyLen);
                }
                else if (szIdx == skyLen - 1)
                {
                    remDeadVol -= (long)lenx * (Unsafe.Add(ref szBase, szIdx - 1) - minZ) * layerThick;
                    if (remDeadVol <= 0) { state.Packing = false; break; }
                    Unsafe.Add(ref sxBase, szIdx - 1) = segCumX;
                    skyLen--;
                }
                else
                {
                    int preZ = Unsafe.Add(ref szBase, szIdx - 1);
                    int postZ = Unsafe.Add(ref szBase, szIdx + 1);
                    int minNeighborZ = preZ < postZ ? preZ : postZ;
                    remDeadVol -= (long)lenx * (minNeighborZ - minZ) * layerThick;
                    if (remDeadVol <= 0) { state.Packing = false; break; }
                    if (preZ == postZ) { Unsafe.Add(ref sxBase, szIdx - 1) = Unsafe.Add(ref sxBase, szIdx + 1); SkyRemove2(ref sxBase, ref szBase, szIdx, ref skyLen); }
                    else { if (preZ < postZ) Unsafe.Add(ref sxBase, szIdx - 1) = segCumX; SkyRemove1(ref sxBase, ref szBase, szIdx, ref skyLen); }
                }
                continue;
            }

            int cBoxX = Unsafe.Add(ref dxBase, found);
            int cBoxY = Unsafe.Add(ref dyBase, found);
            int cBoxZ = Unsafe.Add(ref dzBase, found);
            int cBoxType = Unsafe.Add(ref typeBase, found);

            if (isBBox)
            {
                if (layerInLayer == 0) { state.PreLayer = layerThick; state.LilZ = minZ; }
                layerInLayer += cBoxY - layerThick;
                layerThick = cBoxY;
                layerStartIdx = FindLayerStartIdx32(layerThick, orientCount, ref dyBase);
            }
            remDeadVol -= (long)cBoxX * cBoxZ * (layerThick - cBoxY);
            if (remDeadVol <= 0) { state.Packing = false; break; }

            UpdateSkylineOnPlace32(
                ref state, ref skyX, ref skyZ, ref skyLen,
                px, szIdx, prevCumX, segCumX, lenx, minZ, cBoxX, cBoxZ, out _);
            sxBase = ref MemoryMarshal.GetReference(skyX);
            szBase = ref MemoryMarshal.GetReference(skyZ);

            ref int rem = ref Unsafe.Add(ref remBase, cBoxType);
            if (--rem == 0)
            {
                if (useTypeMask) activeTypeMask &= ~(1UL << cBoxType);
                int sStart = typeOrientStart[cBoxType];
                int sEnd = sStart + typeOrientCount[cBoxType];
                for (int s = sStart; s < sEnd; s++)
                {
                    int slot = typeOrientSlots[s];
                    Unsafe.Add(ref activeBitsBase, slot >> 6) &= ~(1UL << (slot & 63));
                }
            }
            packedVol += Unsafe.Add(ref volBase, cBoxType);
            packedItemCount++;

            if (packedVol == targetFullVol)
            {
                state.Packing = false;
                if (uCount == 1 || packedVol == state.TotalItemVolume)
                {
                    state.HundredPercentPacked = true;
                }
                break;
            }
        }

        state.LayerThickness = layerThick;
        state.LayerInLayer = layerInLayer;
        state.PackedVolume = packedVol;
        state.RemDeadVol = remDeadVol;
        state.PackedItemCount = packedItemCount;
        state.ActiveTypeMask = activeTypeMask;
    }

    private static void PackLayer32Emit(
        ref Int32SolverState state,
        bool fast64, int orientCount, ulong allOrientsMask,
        Span<UniqueTypeScaled> types, Span<IdRun> runs,
        Span<int> remCount, Span<long> typeVol, Span<ulong> typeOrientBits,
        Span<int> typeOrientStart, Span<int> typeOrientCount, Span<int> typeOrientSlots,
        Span<ulong> activeOrientBits,
        Span<int> oDx, Span<int> oDy, Span<int> oDz,
        Span<ushort> oType, Span<ushort> oTieSpan, Span<ushort> oDyGroupStart,
        Span<int> initialSkyX, Span<int> initialSkyZ,
        Span<PackedItemPlacement> destinationPlacements, Span<int> packedPerSpec,
        bool writePlacements, int bestVariant, byte decScale)
    {
        int layerThick = state.LayerThickness;
        if (layerThick == 0)
        {
            state.Packing = false;
            return;
        }

        Span<int> skyX = state.RentedSkyX != null ? state.RentedSkyX : initialSkyX;
        Span<int> skyZ = state.RentedSkyZ != null ? state.RentedSkyZ : initialSkyZ;
        ref int sxBase = ref MemoryMarshal.GetReference(skyX);
        ref int szBase = ref MemoryMarshal.GetReference(skyZ);

        int px = state.Px;
        int remainPy = state.RemainPy;
        int remainPz = state.RemainPz;
        int layerInLayer = state.LayerInLayer;
        int globalMinDim = state.GlobalMinDim;
        int coordY = state.PackedY;
        bool useTypeMask = types.Length <= 64;

        ref int dxBase = ref MemoryMarshal.GetReference(oDx);
        ref int dyBase = ref MemoryMarshal.GetReference(oDy);
        ref int dzBase = ref MemoryMarshal.GetReference(oDz);
        ref ushort typeBase = ref MemoryMarshal.GetReference(oType);
        ref ushort tieSpanBase = ref MemoryMarshal.GetReference(oTieSpan);
        ref ushort dyGroupBase = ref MemoryMarshal.GetReference(oDyGroupStart);

        int layerStartIdx = FindLayerStartIdx32(layerThick, orientCount, ref dyBase);
        ulong layerHeightMask = fast64
            ? (layerStartIdx >= orientCount ? 0UL : (allOrientsMask & (ulong.MaxValue << layerStartIdx)))
            : 0UL;

        sxBase = px;
        szBase = 0;
        int skyLen = 1;

        while (true)
        {
            int szIdx = 0;
            int minZ = szBase;
            for (int i = 1; i < skyLen; i++)
            {
                int z = Unsafe.Add(ref szBase, i);
                if (z < minZ) { minZ = z; szIdx = i; }
            }

            int segCumX = Unsafe.Add(ref sxBase, szIdx);
            int prevCumX = szIdx == 0 ? 0 : Unsafe.Add(ref sxBase, szIdx - 1);
            int lenx = segCumX - prevCumX;
            int lpz = remainPz - minZ;
            bool allowLiL = skyLen == 1 || layerInLayer != 0;

            int found;
            bool isBBox = false;
            if (lenx < globalMinDim || lpz < globalMinDim)
            {
                found = -1;
            }
            else
            {
                found = fast64
                    ? FindBox32Fast64(
                        lenx, remainPy, lpz,
                        szIdx, skyLen, minZ,
                        allowLiL,
                        state.ActiveOrientMask, layerStartIdx, layerHeightMask,
                        ref szBase, ref dxBase, ref dyBase, ref dzBase, ref tieSpanBase, ref dyGroupBase,
                        out isBBox)
                    : FindBox32General(
                        lenx, layerThick, remainPy,
                        skyLen == 1 ? lpz : (szIdx == 0 ? Unsafe.Add(ref szBase, 1) - minZ : Unsafe.Add(ref szBase, szIdx - 1) - minZ),
                        lpz,
                        allowLiL, globalMinDim, orientCount, layerStartIdx,
                        ref MemoryMarshal.GetReference(activeOrientBits),
                        ref dxBase, ref dyBase, ref dzBase, ref tieSpanBase, ref dyGroupBase,
                        out isBBox);
            }

            if (found < 0)
            {
                if (skyLen == 1) break;
                if (szIdx == 0) SkyRemove1(ref sxBase, ref szBase, 0, ref skyLen);
                else if (szIdx == skyLen - 1) { Unsafe.Add(ref sxBase, szIdx - 1) = segCumX; skyLen--; }
                else
                {
                    int preZ = Unsafe.Add(ref szBase, szIdx - 1);
                    int postZ = Unsafe.Add(ref szBase, szIdx + 1);
                    if (preZ == postZ) { Unsafe.Add(ref sxBase, szIdx - 1) = Unsafe.Add(ref sxBase, szIdx + 1); SkyRemove2(ref sxBase, ref szBase, szIdx, ref skyLen); }
                    else { if (preZ < postZ) Unsafe.Add(ref sxBase, szIdx - 1) = segCumX; SkyRemove1(ref sxBase, ref szBase, szIdx, ref skyLen); }
                }
                continue;
            }

            int cBoxX = Unsafe.Add(ref dxBase, found);
            int cBoxY = Unsafe.Add(ref dyBase, found);
            int cBoxZ = Unsafe.Add(ref dzBase, found);
            int cBoxType = Unsafe.Add(ref typeBase, found);

            if (isBBox)
            {
                if (layerInLayer == 0) { state.PreLayer = layerThick; state.LilZ = minZ; }
                layerInLayer += cBoxY - layerThick;
                layerThick = cBoxY;
                layerStartIdx = FindLayerStartIdx32(layerThick, orientCount, ref dyBase);
                if (fast64) layerHeightMask = layerStartIdx >= orientCount ? 0UL : (allOrientsMask & (ulong.MaxValue << layerStartIdx));
            }

            UpdateSkylineOnPlace32(
                ref state, ref skyX, ref skyZ, ref skyLen,
                px, szIdx, prevCumX, segCumX, lenx, minZ, cBoxX, cBoxZ, out int coordX);
            sxBase = ref MemoryMarshal.GetReference(skyX);
            szBase = ref MemoryMarshal.GetReference(skyZ);

            if (--remCount[cBoxType] == 0)
            {
                if (useTypeMask) state.ActiveTypeMask &= ~(1UL << cBoxType);
                if (fast64)
                {
                    state.ActiveOrientMask &= ~typeOrientBits[cBoxType];
                }
                else
                {
                    int sStart = typeOrientStart[cBoxType];
                    int sEnd = sStart + typeOrientCount[cBoxType];
                    for (int s = sStart; s < sEnd; s++)
                    {
                        int slot = typeOrientSlots[s];
                        activeOrientBits[slot >> 6] &= ~(1UL << (slot & 63));
                    }
                }
            }

            state.PackedVolume += typeVol[cBoxType];
            int emitIdx = state.PackedItemCount++;

            if (writePlacements || !packedPerSpec.IsEmpty)
            {
                ref var packedType = ref types[cBoxType];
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
                    MapVariantInts32(
                        bestVariant,
                        coordX, coordY, minZ,
                        cBoxX, cBoxY, cBoxZ,
                        out int ox, out int oy, out int oz,
                        out int odx, out int ody, out int odz);

                    if (decScale == 0)
                    {
                        destinationPlacements[emitIdx] = new PackedItemPlacement(
                            run.UserId,
                            packedType.OrigD1, packedType.OrigD2, packedType.OrigD3,
                            (decimal)ox, (decimal)oy, (decimal)oz,
                            (decimal)odx, (decimal)ody, (decimal)odz);
                    }
                    else
                    {
                        destinationPlacements[emitIdx] = new PackedItemPlacement(
                            run.UserId,
                            packedType.OrigD1, packedType.OrigD2, packedType.OrigD3,
                            new decimal(ox, 0, 0, false, decScale),
                            new decimal(oy, 0, 0, false, decScale),
                            new decimal(oz, 0, 0, false, decScale),
                            new decimal(odx, 0, 0, false, decScale),
                            new decimal(ody, 0, 0, false, decScale),
                            new decimal(odz, 0, 0, false, decScale));
                    }
                }
            }

            if (state.PackedItemCount == state.TotalValidItems || state.PackedVolume == state.TotalContainerVolume)
            {
                state.Packing = false;
                break;
            }
        }

        state.LayerThickness = layerThick;
        state.LayerInLayer = layerInLayer;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateSkylineOnPlace32(
        ref Int32SolverState state,
        ref Span<int> skyX, ref Span<int> skyZ, ref int skyLen,
        int px, int szIdx, int prevCumX, int segCumX, int lenx, int minZ, int cBoxX, int cBoxZ,
        out int coordX)
    {
        ref int sxBase = ref MemoryMarshal.GetReference(skyX);
        ref int szBase = ref MemoryMarshal.GetReference(skyZ);
        int newZ = minZ + cBoxZ;

        if (skyLen == 1)
        {
            coordX = 0;
            if (cBoxX == segCumX)
            {
                szBase = newZ;
            }
            else
            {
                sxBase = cBoxX;
                szBase = newZ;
                Unsafe.Add(ref sxBase, 1) = segCumX;
                Unsafe.Add(ref szBase, 1) = minZ;
                skyLen = 2;
            }
            return;
        }

        if (szIdx == 0)
        {
            int postZ = Unsafe.Add(ref szBase, 1);
            if (cBoxX == segCumX)
            {
                coordX = 0;
                if (newZ == postZ) SkyRemove1(ref sxBase, ref szBase, 0, ref skyLen);
                else szBase = newZ;
            }
            else
            {
                coordX = segCumX - cBoxX;
                if (newZ == postZ)
                {
                    sxBase = coordX;
                }
                else
                {
                    if (skyLen >= skyX.Length)
                    {
                        GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                        sxBase = ref MemoryMarshal.GetReference(skyX);
                        szBase = ref MemoryMarshal.GetReference(skyZ);
                    }
                    SkyInsertFast(ref sxBase, ref szBase, 1, segCumX, newZ, ref skyLen);
                    sxBase = coordX;
                }
            }
            return;
        }

        if (szIdx == skyLen - 1)
        {
            int preZ = Unsafe.Add(ref szBase, szIdx - 1);
            coordX = prevCumX;
            if (cBoxX == lenx)
            {
                if (newZ == preZ)
                {
                    Unsafe.Add(ref sxBase, szIdx - 1) = segCumX;
                    skyLen--;
                }
                else
                {
                    Unsafe.Add(ref szBase, szIdx) = newZ;
                }
            }
            else if (newZ == preZ)
            {
                Unsafe.Add(ref sxBase, szIdx - 1) = prevCumX + cBoxX;
            }
            else
            {
                if (skyLen >= skyX.Length)
                {
                    GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                    sxBase = ref MemoryMarshal.GetReference(skyX);
                    szBase = ref MemoryMarshal.GetReference(skyZ);
                }
                SkyInsertFast(ref sxBase, ref szBase, szIdx, prevCumX + cBoxX, newZ, ref skyLen);
            }
            return;
        }

        int preZ2 = Unsafe.Add(ref szBase, szIdx - 1);
        int postZ2 = Unsafe.Add(ref szBase, szIdx + 1);
        if (preZ2 == postZ2)
        {
            if (cBoxX == lenx)
            {
                coordX = prevCumX;
                if (newZ == preZ2)
                {
                    Unsafe.Add(ref sxBase, szIdx - 1) = Unsafe.Add(ref sxBase, szIdx + 1);
                    SkyRemove2(ref sxBase, ref szBase, szIdx, ref skyLen);
                }
                else
                {
                    Unsafe.Add(ref szBase, szIdx) = newZ;
                }
            }
            else if (prevCumX < px - segCumX)
            {
                if (newZ == preZ2)
                {
                    coordX = segCumX - cBoxX;
                    Unsafe.Add(ref sxBase, szIdx) = coordX;
                }
                else
                {
                    coordX = prevCumX;
                    if (skyLen >= skyX.Length)
                    {
                        GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                        sxBase = ref MemoryMarshal.GetReference(skyX);
                        szBase = ref MemoryMarshal.GetReference(skyZ);
                    }
                    SkyInsertFast(ref sxBase, ref szBase, szIdx, prevCumX + cBoxX, newZ, ref skyLen);
                }
            }
            else
            {
                if (newZ == preZ2)
                {
                    coordX = prevCumX;
                    Unsafe.Add(ref sxBase, szIdx - 1) = prevCumX + cBoxX;
                }
                else
                {
                    coordX = segCumX - cBoxX;
                    if (skyLen >= skyX.Length)
                    {
                        GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                        sxBase = ref MemoryMarshal.GetReference(skyX);
                        szBase = ref MemoryMarshal.GetReference(skyZ);
                    }
                    SkyInsertFast(ref sxBase, ref szBase, szIdx + 1, segCumX, newZ, ref skyLen);
                    Unsafe.Add(ref sxBase, szIdx) = coordX;
                }
            }
            return;
        }

        coordX = prevCumX;
        if (cBoxX == lenx)
        {
            if (newZ == preZ2)
            {
                Unsafe.Add(ref sxBase, szIdx - 1) = segCumX;
                SkyRemove1(ref sxBase, ref szBase, szIdx, ref skyLen);
            }
            else
            {
                Unsafe.Add(ref szBase, szIdx) = newZ;
            }
        }
        else if (newZ == preZ2)
        {
            Unsafe.Add(ref sxBase, szIdx - 1) = prevCumX + cBoxX;
        }
        else if (newZ == postZ2)
        {
            coordX = segCumX - cBoxX;
            Unsafe.Add(ref sxBase, szIdx) = coordX;
        }
        else
        {
            if (skyLen >= skyX.Length)
            {
                GrowSkyline32(ref skyX, ref skyZ, ref state.RentedSkyX, ref state.RentedSkyZ);
                sxBase = ref MemoryMarshal.GetReference(skyX);
                szBase = ref MemoryMarshal.GetReference(skyZ);
            }
            SkyInsertFast(ref sxBase, ref szBase, szIdx, prevCumX + cBoxX, newZ, ref skyLen);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long ComputeRemainingUpperBound32(
        ulong activeTypeMask, int uCount,
        int px, int remainPy, int pz,
        Span<int> remCount, Span<long> typeVol, Span<int> typeMinDy)
    {
        long maxContainerRemVol = (long)px * remainPy * pz;
        ref int remBase = ref MemoryMarshal.GetReference(remCount);
        ref long volBase = ref MemoryMarshal.GetReference(typeVol);
        ref int minDyBase = ref MemoryMarshal.GetReference(typeMinDy);
        if (uCount == 1)
        {
            if (minDyBase > remainPy || remBase <= 0) return 0;
            long unitVol = volBase;
            long maxItems = maxContainerRemVol / unitVol;
            int rc = remBase;
            return (maxItems < rc ? maxItems : rc) * unitVol;
        }
        long fitVol = 0;

        if (uCount <= 64)
        {
            ulong m = activeTypeMask;
            while (m != 0)
            {
                int u = BitOperations.TrailingZeroCount(m);
                m &= m - 1;
                if (Unsafe.Add(ref minDyBase, u) <= remainPy)
                {
                    fitVol += Unsafe.Add(ref volBase, u) * Unsafe.Add(ref remBase, u);
                    if (fitVol >= maxContainerRemVol) return maxContainerRemVol;
                }
            }
        }
        else
        {
            for (int u = 0; u < uCount; u++)
            {
                int rc = Unsafe.Add(ref remBase, u);
                if (rc > 0 && Unsafe.Add(ref minDyBase, u) <= remainPy)
                {
                    fitVol += Unsafe.Add(ref volBase, u) * rc;
                    if (fitVol >= maxContainerRemVol) return maxContainerRemVol;
                }
            }
        }

        return fitVol;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCandLegacyRank32(
        int exdim, ulong activeProvMask,
        bool allFreeRotation,
        Span<UniqueTypeScaled> types,
        Span<int> variantFitDys, Span<byte> variantFitDyCount)
    {
        int firstU = BitOperations.TrailingZeroCount(activeProvMask);
        int slot = 2;
        if (allFreeRotation)
        {
            ref readonly var tu = ref types[firstU];
            if ((int)tu.D1 == exdim) slot = 0;
            else if ((int)tu.D2 == exdim) slot = 1;
        }
        else
        {
            int dyBase = firstU * 3;
            int fitCnt = variantFitDyCount[firstU];
            for (int f = 0; f < fitCnt; f++)
            {
                if (variantFitDys[dyBase + f] == exdim)
                {
                    slot = f;
                    break;
                }
            }
        }
        return (firstU << 2) | slot;
    }

    private static void FindNextLayer32(
        ref Int32SolverState state,
        Span<UniqueTypeScaled> types,
        int uCount, int paddedU,
        bool allFreeRotation, bool usePrecomputed, bool canUseInt32Dot,
        int candCount, Span<int> candDims, Span<ulong> candProvMask,
        Span<int> minDiffMat, Span<int> remCount,
        Span<int> variantTypeDys, Span<byte> variantTypeDyCount,
        Span<int> variantFitDys, Span<byte> variantFitDyCount)
    {
        int remainPy = state.RemainPy;
        int bestThickness = 0;

        if (usePrecomputed)
        {
            ulong activeMask = state.ActiveTypeMask;
            if (BitOperations.PopCount(activeMask) == 1)
            {
                int u = BitOperations.TrailingZeroCount(activeMask);
                int px = state.Px, pz = state.Pz;
                if (allFreeRotation)
                {
                    ref readonly var tu = ref types[u];
                    int d1 = (int)tu.D1, d2 = (int)tu.D2, d3 = (int)tu.D3;
                    if (d1 <= remainPy && ((d2 <= px && d3 <= pz) || (d3 <= px && d2 <= pz))) bestThickness = d1;
                    else if (d2 <= remainPy && ((d1 <= px && d3 <= pz) || (d3 <= px && d1 <= pz))) bestThickness = d2;
                    else if (d3 <= remainPy && ((d1 <= px && d2 <= pz) || (d2 <= px && d1 <= pz))) bestThickness = d3;
                }
                else
                {
                    int dyBase = u * 3;
                    int fitCnt = variantFitDyCount[u];
                    for (int f = 0; f < fitCnt; f++)
                    {
                        int dy = variantFitDys[dyBase + f];
                        if (dy <= remainPy)
                        {
                            bestThickness = dy;
                            break;
                        }
                    }
                }
                state.LayerThickness = bestThickness;
                if (bestThickness == 0 || bestThickness > remainPy) state.Packing = false;
                return;
            }

            ref int candBase = ref MemoryMarshal.GetReference(candDims);
            ref ulong provBase = ref MemoryMarshal.GetReference(candProvMask);
            ref int matBase = ref MemoryMarshal.GetReference(minDiffMat);
            ref int remBase = ref MemoryMarshal.GetReference(remCount);
            int minPossibleRank = BitOperations.TrailingZeroCount(activeMask) << 2;
            ulong bestProv = 0UL;
            int bestRank = -1;

            if (canUseInt32Dot && Vector256.IsHardwareAccelerated)
            {
                int bestEval = int.MaxValue;
                if (paddedU == 8)
                {
                    var vRem = Vector256.LoadUnsafe(ref remBase);
                    for (int li = 0; li < candCount; li++)
                    {
                        int exdim = Unsafe.Add(ref candBase, li);
                        if (exdim > remainPy) continue;
                        ulong prov = Unsafe.Add(ref provBase, li) & activeMask;
                        if (prov == 0) continue;

                        var vDiff = Vector256.LoadUnsafe(ref matBase, (nuint)(li << 3));
                        int eval = Vector256.Sum(vDiff * vRem);
                        if (eval < bestEval)
                        {
                            bestEval = eval;
                            bestThickness = exdim;
                            bestProv = prov;
                            bestRank = -1;
                            if (eval == 0)
                            {
                                bestRank = GetCandLegacyRank32(exdim, prov, allFreeRotation, types, variantFitDys, variantFitDyCount);
                                if (bestRank == minPossibleRank) break;
                            }
                        }
                        else if (eval == bestEval)
                        {
                            if (bestRank < 0)
                            {
                                bestRank = GetCandLegacyRank32(bestThickness, bestProv, allFreeRotation, types, variantFitDys, variantFitDyCount);
                            }
                            int curRank = GetCandLegacyRank32(exdim, prov, allFreeRotation, types, variantFitDys, variantFitDyCount);
                            if (curRank < bestRank)
                            {
                                bestThickness = exdim;
                                bestProv = prov;
                                bestRank = curRank;
                                if (eval == 0 && bestRank == minPossibleRank) break;
                            }
                        }
                    }
                }
                else
                {
                    for (int li = 0; li < candCount; li++)
                    {
                        int exdim = Unsafe.Add(ref candBase, li);
                        if (exdim > remainPy) continue;
                        ulong prov = Unsafe.Add(ref provBase, li) & activeMask;
                        if (prov == 0) continue;

                        int rowBase = li * paddedU;
                        var vAcc = Vector256<int>.Zero;
                        for (int c = 0; c < paddedU; c += 8)
                        {
                            vAcc += Vector256.LoadUnsafe(ref matBase, (nuint)(rowBase + c))
                                  * Vector256.LoadUnsafe(ref remBase, (nuint)c);
                        }
                        int eval = Vector256.Sum(vAcc);
                        if (eval < bestEval)
                        {
                            bestEval = eval;
                            bestThickness = exdim;
                            bestProv = prov;
                            bestRank = -1;
                            if (eval == 0)
                            {
                                bestRank = GetCandLegacyRank32(exdim, prov, allFreeRotation, types, variantFitDys, variantFitDyCount);
                                if (bestRank == minPossibleRank) break;
                            }
                        }
                        else if (eval == bestEval)
                        {
                            if (bestRank < 0)
                            {
                                bestRank = GetCandLegacyRank32(bestThickness, bestProv, allFreeRotation, types, variantFitDys, variantFitDyCount);
                            }
                            int curRank = GetCandLegacyRank32(exdim, prov, allFreeRotation, types, variantFitDys, variantFitDyCount);
                            if (curRank < bestRank)
                            {
                                bestThickness = exdim;
                                bestProv = prov;
                                bestRank = curRank;
                                if (eval == 0 && bestRank == minPossibleRank) break;
                            }
                        }
                    }
                }
            }
            else
            {
                long bestEval = long.MaxValue;
                for (int li = 0; li < candCount; li++)
                {
                    int exdim = Unsafe.Add(ref candBase, li);
                    if (exdim > remainPy) continue;
                    ulong prov = Unsafe.Add(ref provBase, li) & activeMask;
                    if (prov == 0) continue;

                    int rowBase = li * paddedU;
                    long eval = 0;
                    ulong mV = activeMask;
                    while (mV != 0)
                    {
                        int v = BitOperations.TrailingZeroCount(mV);
                        mV &= mV - 1;
                        eval += (long)Unsafe.Add(ref matBase, rowBase + v) * Unsafe.Add(ref remBase, v);
                        if (eval > bestEval) break;
                    }
                    if (eval < bestEval)
                    {
                        bestEval = eval;
                        bestThickness = exdim;
                        bestProv = prov;
                        bestRank = -1;
                        if (eval == 0)
                        {
                            bestRank = GetCandLegacyRank32(exdim, prov, allFreeRotation, types, variantFitDys, variantFitDyCount);
                            if (bestRank == minPossibleRank) break;
                        }
                    }
                    else if (eval == bestEval)
                    {
                        if (bestRank < 0)
                        {
                            bestRank = GetCandLegacyRank32(bestThickness, bestProv, allFreeRotation, types, variantFitDys, variantFitDyCount);
                        }
                        int curRank = GetCandLegacyRank32(exdim, prov, allFreeRotation, types, variantFitDys, variantFitDyCount);
                        if (curRank < bestRank)
                        {
                            bestThickness = exdim;
                            bestProv = prov;
                            bestRank = curRank;
                            if (eval == 0 && bestRank == minPossibleRank) break;
                        }
                    }
                }
            }
        }
        else
        {
            // Fallback for >64 types or large candCount * paddedU
            long bestEval = long.MaxValue;
            int px = state.Px, pz = state.Pz;
            ref int remBase = ref MemoryMarshal.GetReference(remCount);
            Span<int> tested = stackalloc int[32];
            int testedCount = 0;

            for (int u = 0; u < uCount; u++)
            {
                if (Unsafe.Add(ref remBase, u) <= 0) continue;
                ref readonly var tu = ref types[u];
                int d1 = (int)tu.D1, d2 = (int)tu.D2, d3 = (int)tu.D3;

                if (allFreeRotation)
                {
                    for (int y = 0; y < 3; y++)
                    {
                        int exdim = y == 0 ? d1 : (y == 1 ? d2 : d3);
                        int dim2 = y == 0 ? d2 : d1;
                        int dim3 = y == 2 ? d2 : d3;
                        if (exdim > remainPy || !((dim2 <= px && dim3 <= pz) || (dim3 <= px && dim2 <= pz))) continue;

                        bool seen = false;
                        for (int t = 0; t < testedCount; t++) { if (tested[t] == exdim) { seen = true; break; } }
                        if (seen) continue;
                        if (testedCount < tested.Length) tested[testedCount++] = exdim;

                        long eval = 0;
                        for (int v = 0; v < uCount; v++)
                        {
                            int rc = Unsafe.Add(ref remBase, v);
                            if (rc <= 0) continue;
                            ref readonly var tv = ref types[v];
                            int a = Math.Abs(exdim - (int)tv.D1);
                            int b = Math.Abs(exdim - (int)tv.D2);
                            int c = Math.Abs(exdim - (int)tv.D3);
                            int minD = a < b ? a : b;
                            if (c < minD) minD = c;
                            eval += (long)minD * rc;
                            if (eval >= bestEval) break;
                        }
                        if (eval < bestEval)
                        {
                            bestEval = eval;
                            bestThickness = exdim;
                            if (eval == 0) goto Done;
                        }
                    }
                }
                else
                {
                    int dyBaseU = u * 3;
                    int fitCntU = variantFitDyCount[u];
                    for (int d = 0; d < fitCntU; d++)
                    {
                        int exdim = variantFitDys[dyBaseU + d];
                        if (exdim > remainPy) continue;

                        bool seen = false;
                        for (int t = 0; t < testedCount; t++) { if (tested[t] == exdim) { seen = true; break; } }
                        if (seen) continue;
                        if (testedCount < tested.Length) tested[testedCount++] = exdim;

                        long eval = 0;
                        for (int v = 0; v < uCount; v++)
                        {
                            int rc = Unsafe.Add(ref remBase, v);
                            if (rc <= 0) continue;
                            int dyBaseV = v * 3;
                            int dyCntV = variantTypeDyCount[v] & 0x0F;
                            int minD = Math.Abs(exdim - variantTypeDys[dyBaseV]);
                            for (int dv = 1; dv < dyCntV; dv++)
                            {
                                int diff = Math.Abs(exdim - variantTypeDys[dyBaseV + dv]);
                                if (diff < minD) minD = diff;
                            }
                            eval += (long)minD * rc;
                            if (eval >= bestEval) break;
                        }
                        if (eval < bestEval)
                        {
                            bestEval = eval;
                            bestThickness = exdim;
                            if (eval == 0) goto Done;
                        }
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

    #endregion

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
        public Int128 LayerEval;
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
        decimal maxDim,
        int totalItemCount,
        int totalValidCount,
        decimal containerVol,
        decimal totalItemVol,
        bool anyInvalidItem,
        bool allFreeRotation,
        decimal minPackedVolume,
        bool requireCompletePack,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements,
        ref ExactPackVolume exactVolume)
    {
        writtenPlacements = 0;

        long sL = scale == 1L ? (long)container.Length : (long)(container.Length * scale);
        long sW = scale == 1L ? (long)container.Width : (long)(container.Width * scale);
        long sH = scale == 1L ? (long)container.Height : (long)(container.Height * scale);
        Int128 minScaledVol = requireCompletePack ? 0 : ComputeMinScaledVolumeFloor(minPackedVolume, scale);

        int maxSpecs = items.Length;

        // Ultra-fast single-spec bypass (Uniform 15, Bulk 1000, MultiContainer bulk & scaling):
        // skips hash table AND avoids initializing 336-byte UniqueTypeScaled unless EB-AFIT fallback is actually needed!
        if (maxSpecs == 1)
        {
            return SolveSingleSpecScaled(
                in items[0], sL, sW, sH, scale, maxDim,
                totalItemCount, totalValidCount,
                containerVol, totalItemVol, anyInvalidItem, allFreeRotation,
                minPackedVolume, minScaledVol, requireCompletePack,
                destinationPlacements, packedPerSpec, writePlacements,
                out writtenPlacements,
                ref exactVolume);
        }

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

                long sd1 = scale == 1L ? (long)spec.Dim1 : (long)(spec.Dim1 * scale);
                long sd2 = scale == 1L ? (long)spec.Dim2 : (long)(spec.Dim2 * scale);
                long sd3 = scale == 1L ? (long)spec.Dim3 : (long)(spec.Dim3 * scale);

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
                    return SolveHomogeneousScaled(
                        sL, sW, sH, scale, maxDim,
                        totalItemCount, totalValidCount,
                        containerVol, totalItemVol, anyInvalidItem, allFreeRotation,
                        minPackedVolume, minScaledVol, requireCompletePack,
                        activeTypes, runs,
                        destinationPlacements, packedPerSpec, writePlacements,
                        out writtenPlacements,
                        ref exactVolume);
                }

                return DispatchGeneralScaled(
                    sL, sW, sH, scale, maxDim,
                    totalItemCount, totalValidCount,
                    containerVol, totalItemVol, anyInvalidItem,
                    allFreeRotation,
                    minPackedVolume, minScaledVol, requireCompletePack,
                    activeTypes, runs,
                    destinationPlacements, packedPerSpec, writePlacements,
                    out writtenPlacements,
                    minAcceptedPackedCount: 0,
                    ref exactVolume);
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

    private static FastPackSummary SolveSingleSpecScaled(
        in PackingItemSpec spec,
        long sL, long sW, long sH, long scale, decimal maxDim,
        int totalItemCount, int totalValidCount,
        decimal containerVol, decimal totalItemVol, bool anyInvalidItem, bool allFreeRotation,
        decimal minPackedVolume, Int128 minScaledVol, bool requireCompletePack,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements,
        ref ExactPackVolume exactVolume)
    {
        writtenPlacements = 0;

        byte allowedMask = (byte)OrientationMath.Normalize(spec.AllowedOrientations);
        long sd1 = scale == 1L ? (long)spec.Dim1 : (long)(spec.Dim1 * scale);
        long sd2 = scale == 1L ? (long)spec.Dim2 : (long)(spec.Dim2 * scale);
        long sd3 = scale == 1L ? (long)spec.Dim3 : (long)(spec.Dim3 * scale);

        Span<HomogeneousOrientScaled> orients = stackalloc HomogeneousOrientScaled[6];
        int oCount = 0;
        if (allFreeRotation && sd1 != sd2 && sd2 != sd3 && sd1 != sd3)
        {
            orients[0] = new HomogeneousOrientScaled(sd1, sd2, sd3, 0);
            orients[1] = new HomogeneousOrientScaled(sd1, sd3, sd2, 1);
            orients[2] = new HomogeneousOrientScaled(sd2, sd1, sd3, 2);
            orients[3] = new HomogeneousOrientScaled(sd2, sd3, sd1, 3);
            orients[4] = new HomogeneousOrientScaled(sd3, sd1, sd2, 4);
            orients[5] = new HomogeneousOrientScaled(sd3, sd2, sd1, 5);
            oCount = 6;
        }
        else
        {
            byte solverMask = allFreeRotation ? (byte)0x3F : OrientationMath.GetSolverOrigIdxMaskForVariant(1, (ItemOrientations)allowedMask);
            if ((solverMask & (1 << 0)) != 0) TryAddHomogOrient(orients, ref oCount, sd1, sd2, sd3, 0);
            if ((solverMask & (1 << 1)) != 0) TryAddHomogOrient(orients, ref oCount, sd1, sd3, sd2, 1);
            if ((solverMask & (1 << 2)) != 0) TryAddHomogOrient(orients, ref oCount, sd2, sd1, sd3, 2);
            if ((solverMask & (1 << 3)) != 0) TryAddHomogOrient(orients, ref oCount, sd2, sd3, sd1, 3);
            if ((solverMask & (1 << 4)) != 0) TryAddHomogOrient(orients, ref oCount, sd3, sd1, sd2, 4);
            if ((solverMask & (1 << 5)) != 0) TryAddHomogOrient(orients, ref oCount, sd3, sd2, sd1, 5);
        }

        var plan = FindBestHomogeneousPlanCore(sL, sW, sH, totalValidCount, orients.Slice(0, oCount), out bool provablyOptimal);
        if (plan.TotalCap == 0)
        {
            return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
        }

        if (plan.TotalCap >= totalValidCount)
        {
            if (!requireCompletePack && minPackedVolume > 0m && totalItemVol < minPackedVolume)
            {
                return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
            }

            if (!Unsafe.IsNullRef(ref exactVolume))
            {
                exactVolume = ExactPackVolume.FromScaled(scale, (Int128)totalValidCount * sd1 * sd2 * sd3);
            }

            return EmitSingleRunPlanScaled(
                in plan, scale,
                spec.Id, 0, spec.Dim1, spec.Dim2, spec.Dim3,
                totalItemCount, totalValidCount, totalItemVol,
                containerVol, totalItemVol, anyInvalidItem,
                destinationPlacements, packedPerSpec, writePlacements,
                out writtenPlacements);
        }

        Int128 itemScaledVol = (Int128)sd1 * sd2 * sd3;
        if (!provablyOptimal)
        {
            Int128 maxByVol = ((Int128)sL * sW * sH) / itemScaledVol;
            if ((Int128)plan.TotalCap >= maxByVol)
            {
                provablyOptimal = true;
            }
        }

        // Only construct UniqueTypeScaled in a separate cold frame if EB-AFIT general fallback actually needs to run
        if (!provablyOptimal && plan.TotalCap < 1000)
        {
            var ebSummary = SolveSingleSpecGeneralFallback(
                in spec, allowedMask, sd1, sd2, sd3, itemScaledVol, orients.Slice(0, oCount),
                sL, sW, sH, scale, maxDim,
                totalItemCount, totalValidCount,
                containerVol, totalItemVol, anyInvalidItem, allFreeRotation,
                minPackedVolume, minScaledVol, requireCompletePack, plan.TotalCap,
                destinationPlacements, packedPerSpec, writePlacements,
                out int ebWritten,
                ref exactVolume);

            if (ebSummary.PackedCount > plan.TotalCap)
            {
                writtenPlacements = ebWritten;
                return ebSummary;
            }
        }

        if (requireCompletePack)
        {
            return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
        }

        decimal packedVol = ComputeVolumeSafe(spec.Dim1, spec.Dim2, spec.Dim3) * plan.TotalCap;
        if (minPackedVolume > 0m && packedVol < minPackedVolume)
        {
            return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
        }

        if (!Unsafe.IsNullRef(ref exactVolume))
        {
            exactVolume = ExactPackVolume.FromScaled(scale, (Int128)plan.TotalCap * itemScaledVol);
        }

        return EmitSingleRunPlanScaled(
            in plan, scale,
            spec.Id, 0, spec.Dim1, spec.Dim2, spec.Dim3,
            totalItemCount, totalValidCount, packedVol,
            containerVol, totalItemVol, anyInvalidItem,
            destinationPlacements, packedPerSpec, writePlacements,
            out writtenPlacements);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static FastPackSummary SolveSingleSpecGeneralFallback(
        in PackingItemSpec spec, byte allowedMask,
        long sd1, long sd2, long sd3, Int128 itemScaledVol,
        ReadOnlySpan<HomogeneousOrientScaled> orients,
        long sL, long sW, long sH, long scale, decimal maxDim,
        int totalItemCount, int totalValidCount,
        decimal containerVol, decimal totalItemVol, bool anyInvalidItem, bool allFreeRotation,
        decimal minPackedVolume, Int128 minScaledVol, bool requireCompletePack, int planTotalCap,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements,
        ref ExactPackVolume exactVolume)
    {
        Sort3(sd1, sd2, sd3, out long sa, out long sb, out long sc);
        UniqueTypeScaled singleType = new UniqueTypeScaled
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
            Volume = itemScaledVol,
            TotalCount = spec.Quantity,
            RemainingCount = 0,
            RunStart = 0,
            RunCount = 1,
            AllowedMask = allowedMask,
            OrientCount = orients.Length
        };
        for (int o = 0; o < orients.Length; o++)
        {
            singleType.Orients[o] = new OrientEntryScaled { Dx = orients[o].Dx, Dy = orients[o].Dy, Dz = orients[o].Dz, OrigIdx = orients[o].OrigIdx };
        }

        IdRun singleRun = new IdRun { SpecIndex = 0, UserId = spec.Id, Count = spec.Quantity };
        Int128 requiredScaledVol = (Int128)(planTotalCap + 1) * itemScaledVol;
        if (minScaledVol > requiredScaledVol) requiredScaledVol = minScaledVol;

        return DispatchGeneralScaled(
            sL, sW, sH, scale, maxDim,
            totalItemCount, totalValidCount,
            containerVol, totalItemVol, anyInvalidItem,
            allFreeRotation,
            minPackedVolume, requiredScaledVol, requireCompletePack,
            MemoryMarshal.CreateSpan(ref singleType, 1),
            MemoryMarshal.CreateSpan(ref singleRun, 1),
            destinationPlacements, packedPerSpec, writePlacements,
            out writtenPlacements,
            minAcceptedPackedCount: planTotalCap + 1,
            ref exactVolume);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TryAddHomogOrient(Span<HomogeneousOrientScaled> orients, ref int count, long x, long y, long z, byte origIdx)
    {
        for (int i = 0; i < count; i++)
        {
            ref readonly var e = ref orients[i];
            if (e.Dx == x && e.Dy == y && e.Dz == z) return;
        }
        orients[count++] = new HomogeneousOrientScaled(x, y, z, origIdx);
    }

    private static FastPackSummary SolveHomogeneousScaled(
        long sL, long sW, long sH, long scale, decimal maxDim,
        int totalItemCount, int totalValidCount,
        decimal containerVol, decimal totalItemVol, bool anyInvalidItem, bool allFreeRotation,
        decimal minPackedVolume, Int128 minScaledVol, bool requireCompletePack,
        Span<UniqueTypeScaled> activeTypes,
        Span<IdRun> runs,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements,
        ref ExactPackVolume exactVolume)
    {
        writtenPlacements = 0;
        var plan = FindBestHomogeneousPlanScaled(sL, sW, sH, totalValidCount, ref activeTypes[0], out bool provablyOptimal);
        if (plan.TotalCap == 0)
        {
            return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
        }

        decimal itemUnitVol = ComputeVolumeSafe(activeTypes[0].OrigD1, activeTypes[0].OrigD2, activeTypes[0].OrigD3);

        if (plan.TotalCap >= totalValidCount)
        {
            if (!requireCompletePack && minPackedVolume > 0m && itemUnitVol * totalValidCount < minPackedVolume)
            {
                return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
            }

            if (!Unsafe.IsNullRef(ref exactVolume))
            {
                exactVolume = ExactPackVolume.FromScaled(scale, (Int128)totalValidCount * activeTypes[0].Volume);
            }

            return EmitPlanPlacementsScaled(
                in plan, scale,
                totalItemCount, totalValidCount,
                containerVol, totalItemVol, anyInvalidItem,
                activeTypes, runs,
                destinationPlacements, packedPerSpec, writePlacements,
                out writtenPlacements);
        }

        if (!provablyOptimal)
        {
            Int128 maxByVol = ((Int128)sL * sW * sH) / activeTypes[0].Volume;
            if ((Int128)plan.TotalCap >= maxByVol)
            {
                provablyOptimal = true;
            }
        }

        // Compare with EB-AFIT (only when analyticalBestCount < totalValidCount, not provably optimal, and < 1000)
        if (!provablyOptimal && plan.TotalCap < 1000)
        {
            Int128 requiredScaledVol = (Int128)(plan.TotalCap + 1) * activeTypes[0].Volume;
            if (minScaledVol > requiredScaledVol) requiredScaledVol = minScaledVol;

            var ebSummary = DispatchGeneralScaled(
                sL, sW, sH, scale, maxDim,
                totalItemCount, totalValidCount,
                containerVol, totalItemVol, anyInvalidItem,
                allFreeRotation,
                minPackedVolume, requiredScaledVol, requireCompletePack,
                activeTypes, runs,
                destinationPlacements, packedPerSpec, writePlacements,
                out int ebWritten,
                minAcceptedPackedCount: plan.TotalCap + 1,
                ref exactVolume);

            if (ebSummary.PackedCount > plan.TotalCap)
            {
                writtenPlacements = ebWritten;
                return ebSummary;
            }
        }

        if (requireCompletePack)
        {
            return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
        }

        if (minPackedVolume > 0m && itemUnitVol * plan.TotalCap < minPackedVolume)
        {
            return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
        }

        if (!Unsafe.IsNullRef(ref exactVolume))
        {
            exactVolume = ExactPackVolume.FromScaled(scale, (Int128)plan.TotalCap * activeTypes[0].Volume);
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

    private static FastPackSummary DispatchGeneralScaled(
        long sL, long sW, long sH, long scale, decimal maxDim,
        int totalItemCount, int totalValidCount,
        decimal containerVol, decimal totalItemVol, bool anyInvalidItem,
        bool allFreeRotation,
        decimal minPackedVolume, Int128 minScaledVol, bool requireCompletePack,
        Span<UniqueTypeScaled> activeTypes,
        Span<IdRun> runs,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements,
        int minAcceptedPackedCount,
        ref ExactPackVolume exactVolume)
    {
        if (maxDim * scale <= MaxInt32DimBound && activeTypes.Length * 6 <= ushort.MaxValue)
        {
            Int128 scaledTotalItemVol = ComputeScaledTotalVolume(activeTypes);
            if (scaledTotalItemVol <= long.MaxValue)
            {
                long effMinScaledVol = requireCompletePack
                    ? (long)scaledTotalItemVol
                    : (minScaledVol > long.MaxValue ? long.MaxValue : (long)minScaledVol);
                int effMinAcceptedCount = requireCompletePack && minAcceptedPackedCount < totalValidCount
                    ? totalValidCount
                    : minAcceptedPackedCount;
                return SolveGeneralInt32(
                    (int)sL, (int)sW, (int)sH, scale,
                    (int)(maxDim * scale),
                    (long)scaledTotalItemVol,
                    totalItemCount, totalValidCount,
                    containerVol, totalItemVol, anyInvalidItem,
                    allFreeRotation,
                    minPackedVolume,
                    effMinScaledVol,
                    activeTypes, runs,
                    destinationPlacements, packedPerSpec, writePlacements,
                    out writtenPlacements,
                    effMinAcceptedCount,
                    ref exactVolume);
            }
        }

        return SolveGeneralScaled(
            sL, sW, sH, scale,
            totalItemCount, totalValidCount,
            containerVol, totalItemVol, anyInvalidItem,
            allFreeRotation,
            minPackedVolume, minScaledVol, requireCompletePack,
            activeTypes, runs,
            destinationPlacements, packedPerSpec, writePlacements,
            out writtenPlacements,
            minAcceptedPackedCount,
            ref exactVolume);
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
        ref UniqueTypeScaled firstType,
        out bool provablyOptimal)
    {
        int oCount = firstType.OrientCount;
        Span<HomogeneousOrientScaled> orients = stackalloc HomogeneousOrientScaled[6];
        for (int o = 0; o < oCount; o++)
        {
            firstType.GetOrient(o, out long dx, out long dy, out long dz, out byte origIdx);
            orients[o] = new HomogeneousOrientScaled(dx, dy, dz, origIdx);
        }
        return FindBestHomogeneousPlanCore(sL, sW, sH, targetCount, orients.Slice(0, oCount), out provablyOptimal);
    }

    private static HomogeneousPlanScaled FindBestHomogeneousPlanCore(
        long sL, long sW, long sH,
        int targetCount,
        ReadOnlySpan<HomogeneousOrientScaled> orients,
        out bool provablyOptimal)
    {
        provablyOptimal = false;
        int oCount = orients.Length;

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
                    provablyOptimal = true;
                    return bestPlan;
                }
            }
        }

        if (bestCap == 0)
        {
            provablyOptimal = true;
            return default;
        }

        // Discrete lattice-point theorem: with only 1 distinct orientation (e.g. Fixed or cubes),
        // floor(L/Dx) * floor(H/Dy) * floor(W/Dz) is a provable upper bound over all orthogonal packings.
        if (oCount == 1)
        {
            provablyOptimal = true;
            return bestPlan;
        }

        long firstDx = orients[0].Dx, firstDy = orients[0].Dy, firstDz = orients[0].Dz;
        long minDx = firstDx, minDy = firstDy, minDz = firstDz;
        bool allSameDx = true, allSameDy = true, allSameDz = true;

        for (int o = 1; o < oCount; o++)
        {
            var ori = orients[o];
            long dx = ori.Dx, dy = ori.Dy, dz = ori.Dz;
            if (dx != firstDx) allSameDx = false;
            if (dy != firstDy) allSameDy = false;
            if (dz != firstDz) allSameDz = false;
            if (dx < minDx) minDx = dx;
            if (dy < minDy) minDy = dy;
            if (dz < minDz) minDz = dz;
        }

        // Shared-axis 2D-slice upper bound (e.g. UprightOnly where all orientations share Dy):
        // every box crosses at least one of K = floor(axis / sharedDim) parallel lattice planes,
        // and each plane can hold at most floor(crossSectionArea / itemFootprintArea) disjoint boxes.
        int sliceUpperBound = targetCount;
        if (allSameDy)
        {
            long slices = sH / firstDy;
            Int128 perSlice = ((Int128)sL * sW) / ((Int128)firstDx * firstDz);
            Int128 bound = (Int128)slices * perSlice;
            if (bound < sliceUpperBound) sliceUpperBound = (int)bound;
        }
        else if (allSameDx)
        {
            long slices = sL / firstDx;
            Int128 perSlice = ((Int128)sH * sW) / ((Int128)firstDy * firstDz);
            Int128 bound = (Int128)slices * perSlice;
            if (bound < sliceUpperBound) sliceUpperBound = (int)bound;
        }
        else if (allSameDz)
        {
            long slices = sW / firstDz;
            Int128 perSlice = ((Int128)sL * sH) / ((Int128)firstDx * firstDy);
            Int128 bound = (Int128)slices * perSlice;
            if (bound < sliceUpperBound) sliceUpperBound = (int)bound;
        }

        if (bestCap >= sliceUpperBound)
        {
            provablyOptimal = true;
            return bestPlan;
        }

        // 2. 2-block guillotine split along X, Y, or Z (skip shared axis where a cut cannot improve)
        for (int o1 = 0; o1 < oCount; o1++)
        {
            var p = orients[o1];
            long nx1 = sL / p.Dx;
            long ny1 = sH / p.Dy;
            long nz1 = sW / p.Dz;
            if (nx1 <= 0 || ny1 <= 0 || nz1 <= 0) continue;

            // Cut along X
            if (!allSameDx)
            {
                long minKx = nx1 > 64 ? nx1 - 63 : 1;
                for (long k = nx1; k >= minKx; k--)
                {
                    long remL = sL - k * p.Dx;
                    if (remL < minDx) continue;
                    int c1 = ClampToTarget(k, ny1, nz1, targetCount);
                    if (BestGridForBox(remL, sH, sW, orients.Slice(0, oCount), targetCount, out int c2, out var o2, out long nx2, out long ny2, out long nz2))
                    {
                        int tot = (int)Math.Min((long)targetCount, (long)c1 + c2);
                        if (tot > bestCap)
                        {
                            bestCap = tot;
                            bestPlan = new HomogeneousPlanScaled(
                                tot, isSplit: true,
                                c1, c2,
                                p.Dx, p.Dy, p.Dz, p.OrigIdx, k, ny1, nz1,
                                k * p.Dx, 0, 0,
                                o2.Dx, o2.Dy, o2.Dz, o2.OrigIdx, nx2, ny2, nz2);
                            if (bestCap >= sliceUpperBound) { provablyOptimal = true; return bestPlan; }
                        }
                    }
                }
            }

            // Cut along Y
            if (!allSameDy)
            {
                long minKy = ny1 > 64 ? ny1 - 63 : 1;
                for (long k = ny1; k >= minKy; k--)
                {
                    long remH = sH - k * p.Dy;
                    if (remH < minDy) continue;
                    int c1 = ClampToTarget(nx1, k, nz1, targetCount);
                    if (BestGridForBox(sL, remH, sW, orients.Slice(0, oCount), targetCount, out int c2, out var o2, out long nx2, out long ny2, out long nz2))
                    {
                        int tot = (int)Math.Min((long)targetCount, (long)c1 + c2);
                        if (tot > bestCap)
                        {
                            bestCap = tot;
                            bestPlan = new HomogeneousPlanScaled(
                                tot, isSplit: true,
                                c1, c2,
                                p.Dx, p.Dy, p.Dz, p.OrigIdx, nx1, k, nz1,
                                0, k * p.Dy, 0,
                                o2.Dx, o2.Dy, o2.Dz, o2.OrigIdx, nx2, ny2, nz2);
                            if (bestCap >= sliceUpperBound) { provablyOptimal = true; return bestPlan; }
                        }
                    }
                }
            }

            // Cut along Z
            if (!allSameDz)
            {
                long minKz = nz1 > 64 ? nz1 - 63 : 1;
                for (long k = nz1; k >= minKz; k--)
                {
                    long remW = sW - k * p.Dz;
                    if (remW < minDz) continue;
                    int c1 = ClampToTarget(nx1, ny1, k, targetCount);
                    if (BestGridForBox(sL, sH, remW, orients.Slice(0, oCount), targetCount, out int c2, out var o2, out long nx2, out long ny2, out long nz2))
                    {
                        int tot = (int)Math.Min((long)targetCount, (long)c1 + c2);
                        if (tot > bestCap)
                        {
                            bestCap = tot;
                            bestPlan = new HomogeneousPlanScaled(
                                tot, isSplit: true,
                                c1, c2,
                                p.Dx, p.Dy, p.Dz, p.OrigIdx, nx1, ny1, k,
                                0, 0, k * p.Dz,
                                o2.Dx, o2.Dy, o2.Dz, o2.OrigIdx, nx2, ny2, nz2);
                            if (bestCap >= sliceUpperBound) { provablyOptimal = true; return bestPlan; }
                        }
                    }
                }
            }
        }

        if (bestCap >= sliceUpperBound)
        {
            provablyOptimal = true;
        }
        return bestPlan;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ClampToTarget(long a, long b, long c, int target)
    {
        if (a >= target || b >= target || c >= target) return target;
        long ab = a * b;
        if (ab >= target) return target;
        long abc = ab * c;
        return abc >= target ? target : (int)abc;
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

    private static FastPackSummary EmitSingleRunPlanScaled(
        in HomogeneousPlanScaled plan, long scale,
        int userId, int specIndex, decimal od1, decimal od2, decimal od3,
        int totalItemCount, int totalValidCount, decimal packedVol,
        decimal containerVol, decimal totalItemVol, bool anyInvalidItem,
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

        if (!packedPerSpec.IsEmpty)
        {
            packedPerSpec[specIndex] += toPack;
        }

        if (writePlacements)
        {
            decimal dx1Dec = scale == 1L ? plan.Dx1 : plan.Dx1 / (decimal)scale;
            decimal dy1Dec = scale == 1L ? plan.Dy1 : plan.Dy1 / (decimal)scale;
            decimal dz1Dec = scale == 1L ? plan.Dz1 : plan.Dz1 / (decimal)scale;

            int emitted = 0;
            int block1Limit = Math.Min(toPack, plan.Cap1);
            ref PackedItemPlacement dstBase = ref MemoryMarshal.GetReference(destinationPlacements);
            byte decScale = ScaleToDecimalPlaces(scale);

            bool fastIntCoords = plan.Dx1 <= int.MaxValue && plan.Dy1 <= int.MaxValue && plan.Dz1 <= int.MaxValue
                && plan.Nx1 <= int.MaxValue && plan.Ny1 <= int.MaxValue && plan.Nz1 <= int.MaxValue
                && plan.Dx1 * plan.Nx1 <= int.MaxValue
                && plan.Dy1 * plan.Ny1 <= int.MaxValue
                && plan.Dz1 * plan.Nz1 <= int.MaxValue
                && (!plan.IsSplit || (plan.Dx2 <= int.MaxValue && plan.Dy2 <= int.MaxValue && plan.Dz2 <= int.MaxValue
                    && plan.Nx2 <= int.MaxValue && plan.Ny2 <= int.MaxValue && plan.Nz2 <= int.MaxValue
                    && plan.OffsetX2 <= int.MaxValue && plan.OffsetY2 <= int.MaxValue && plan.OffsetZ2 <= int.MaxValue
                    && plan.OffsetX2 + plan.Dx2 * plan.Nx2 <= int.MaxValue
                    && plan.OffsetY2 + plan.Dy2 * plan.Ny2 <= int.MaxValue
                    && plan.OffsetZ2 + plan.Dz2 * plan.Nz2 <= int.MaxValue));

            if (fastIntCoords && scale == 1L)
            {
                int dx1 = (int)plan.Dx1;
                int dy1 = (int)plan.Dy1;
                int dz1 = (int)plan.Dz1;
                int y = 0;
                for (long iy = 0; iy < plan.Ny1 && emitted < block1Limit; iy++, y += dy1)
                {
                    decimal yDec = y;
                    int z = 0;
                    for (long iz = 0; iz < plan.Nz1 && emitted < block1Limit; iz++, z += dz1)
                    {
                        decimal zDec = z;
                        int x = 0;
                        int nxLimit = (int)Math.Min(plan.Nx1, (long)(block1Limit - emitted));
                        for (int ix = 0; ix < nxLimit; ix++, x += dx1)
                        {
                            Unsafe.Add(ref dstBase, emitted++) = new PackedItemPlacement(
                                userId, od1, od2, od3, (decimal)x, yDec, zDec, dx1Dec, dy1Dec, dz1Dec);
                        }
                    }
                }

                if (plan.IsSplit && emitted < toPack)
                {
                    decimal dx2Dec = plan.Dx2;
                    decimal dy2Dec = plan.Dy2;
                    decimal dz2Dec = plan.Dz2;
                    int dx2 = (int)plan.Dx2;
                    int dy2 = (int)plan.Dy2;
                    int dz2 = (int)plan.Dz2;
                    int ox2 = (int)plan.OffsetX2;
                    int y2 = (int)plan.OffsetY2;
                    int oz2 = (int)plan.OffsetZ2;

                    for (long iy = 0; iy < plan.Ny2 && emitted < toPack; iy++, y2 += dy2)
                    {
                        decimal yDec2 = y2;
                        int z2 = oz2;
                        for (long iz = 0; iz < plan.Nz2 && emitted < toPack; iz++, z2 += dz2)
                        {
                            decimal zDec2 = z2;
                            int x2 = ox2;
                            int nxLimit = (int)Math.Min(plan.Nx2, (long)(toPack - emitted));
                            for (int ix = 0; ix < nxLimit; ix++, x2 += dx2)
                            {
                                Unsafe.Add(ref dstBase, emitted++) = new PackedItemPlacement(
                                    userId, od1, od2, od3, (decimal)x2, yDec2, zDec2, dx2Dec, dy2Dec, dz2Dec);
                            }
                        }
                    }
                }
            }
            else if (fastIntCoords)
            {
                int dx1 = (int)plan.Dx1;
                decimal yDec = 0m;
                for (long iy = 0; iy < plan.Ny1 && emitted < block1Limit; iy++, yDec += dy1Dec)
                {
                    decimal zDec = 0m;
                    for (long iz = 0; iz < plan.Nz1 && emitted < block1Limit; iz++, zDec += dz1Dec)
                    {
                        int x = 0;
                        int nxLimit = (int)Math.Min(plan.Nx1, (long)(block1Limit - emitted));
                        for (int ix = 0; ix < nxLimit; ix++, x += dx1)
                        {
                            Unsafe.Add(ref dstBase, emitted++) = new PackedItemPlacement(
                                userId, od1, od2, od3, new decimal(x, 0, 0, false, decScale), yDec, zDec, dx1Dec, dy1Dec, dz1Dec);
                        }
                    }
                }

                if (plan.IsSplit && emitted < toPack)
                {
                    decimal dx2Dec = plan.Dx2 / (decimal)scale;
                    decimal dy2Dec = plan.Dy2 / (decimal)scale;
                    decimal dz2Dec = plan.Dz2 / (decimal)scale;
                    decimal oy2Dec = plan.OffsetY2 / (decimal)scale;
                    decimal oz2Dec = plan.OffsetZ2 / (decimal)scale;
                    int dx2 = (int)plan.Dx2;
                    int ox2 = (int)plan.OffsetX2;

                    decimal yDec2 = oy2Dec;
                    for (long iy = 0; iy < plan.Ny2 && emitted < toPack; iy++, yDec2 += dy2Dec)
                    {
                        decimal zDec2 = oz2Dec;
                        for (long iz = 0; iz < plan.Nz2 && emitted < toPack; iz++, zDec2 += dz2Dec)
                        {
                            int x2 = ox2;
                            int nxLimit = (int)Math.Min(plan.Nx2, (long)(toPack - emitted));
                            for (int ix = 0; ix < nxLimit; ix++, x2 += dx2)
                            {
                                Unsafe.Add(ref dstBase, emitted++) = new PackedItemPlacement(
                                    userId, od1, od2, od3, new decimal(x2, 0, 0, false, decScale), yDec2, zDec2, dx2Dec, dy2Dec, dz2Dec);
                            }
                        }
                    }
                }
            }
            else
            {
                decimal yDec = 0m;
                for (long iy = 0; iy < plan.Ny1 && emitted < block1Limit; iy++, yDec += dy1Dec)
                {
                    decimal zDec = 0m;
                    for (long iz = 0; iz < plan.Nz1 && emitted < block1Limit; iz++, zDec += dz1Dec)
                    {
                        decimal xDec = 0m;
                        long nxLimit = Math.Min(plan.Nx1, (long)(block1Limit - emitted));
                        for (long ix = 0; ix < nxLimit; ix++, xDec += dx1Dec)
                        {
                            Unsafe.Add(ref dstBase, emitted++) = new PackedItemPlacement(
                                userId, od1, od2, od3, xDec, yDec, zDec, dx1Dec, dy1Dec, dz1Dec);
                        }
                    }
                }

                if (plan.IsSplit && emitted < toPack)
                {
                    decimal dx2Dec = scale == 1L ? plan.Dx2 : plan.Dx2 / (decimal)scale;
                    decimal dy2Dec = scale == 1L ? plan.Dy2 : plan.Dy2 / (decimal)scale;
                    decimal dz2Dec = scale == 1L ? plan.Dz2 : plan.Dz2 / (decimal)scale;
                    decimal ox2Dec = scale == 1L ? plan.OffsetX2 : plan.OffsetX2 / (decimal)scale;
                    decimal oy2Dec = scale == 1L ? plan.OffsetY2 : plan.OffsetY2 / (decimal)scale;
                    decimal oz2Dec = scale == 1L ? plan.OffsetZ2 : plan.OffsetZ2 / (decimal)scale;

                    decimal yDec2 = oy2Dec;
                    for (long iy = 0; iy < plan.Ny2 && emitted < toPack; iy++, yDec2 += dy2Dec)
                    {
                        decimal zDec2 = oz2Dec;
                        for (long iz = 0; iz < plan.Nz2 && emitted < toPack; iz++, zDec2 += dz2Dec)
                        {
                            decimal xDec2 = ox2Dec;
                            long nxLimit = Math.Min(plan.Nx2, (long)(toPack - emitted));
                            for (long ix = 0; ix < nxLimit; ix++, xDec2 += dx2Dec)
                            {
                                Unsafe.Add(ref dstBase, emitted++) = new PackedItemPlacement(
                                    userId, od1, od2, od3, xDec2, yDec2, zDec2, dx2Dec, dy2Dec, dz2Dec);
                            }
                        }
                    }
                }
            }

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
        int toPack = Math.Min(totalValidCount, plan.TotalCap);
        decimal itemUnitVol = types[0].OrigD1 * types[0].OrigD2 * types[0].OrigD3;
        decimal packedVol = itemUnitVol * toPack;

        if (types.Length == 1 && types[0].RunCount == 1)
        {
            ref readonly var t0 = ref types[0];
            ref readonly var r0 = ref runs[t0.RunStart];
            return EmitSingleRunPlanScaled(
                in plan, scale,
                r0.UserId, r0.SpecIndex, t0.OrigD1, t0.OrigD2, t0.OrigD3,
                totalItemCount, totalValidCount, packedVol,
                containerVol, totalItemVol, anyInvalidItem,
                destinationPlacements, packedPerSpec, writePlacements,
                out writtenPlacements);
        }

        writtenPlacements = 0;
        if (writePlacements && destinationPlacements.Length < toPack)
        {
            throw new ArgumentException("Destination span is smaller than packed item count.", nameof(destinationPlacements));
        }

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

        decimal dx1Dec = scale == 1L ? plan.Dx1 : plan.Dx1 / (decimal)scale;
        decimal dy1Dec = scale == 1L ? plan.Dy1 : plan.Dy1 / (decimal)scale;
        decimal dz1Dec = scale == 1L ? plan.Dz1 : plan.Dz1 / (decimal)scale;

        int emitted = 0;
        int block1Limit = Math.Min(toPack, plan.Cap1);

        // General multi-run homogeneous path (hoisted decimal increments)
        int curType = 0;
        int curRun = types[0].RunStart;
        int curRunRem = runs[curRun].Count;

        decimal y1 = 0m;
        for (long iy = 0; iy < plan.Ny1 && emitted < block1Limit; iy++, y1 += dy1Dec)
        {
            decimal z1 = 0m;
            for (long iz = 0; iz < plan.Nz1 && emitted < block1Limit; iz++, z1 += dz1Dec)
            {
                decimal x1 = 0m;
                for (long ix = 0; ix < plan.Nx1 && emitted < block1Limit; ix++, x1 += dx1Dec)
                {
                    EmitHomogeneousOneDec(
                        x1, y1, z1, dx1Dec, dy1Dec, dz1Dec,
                        writePlacements, types, runs, destinationPlacements, packedPerSpec,
                        ref curType, ref curRun, ref curRunRem, ref emitted);
                }
            }
        }

        if (plan.IsSplit && emitted < toPack)
        {
            decimal dx2Dec = scale == 1L ? plan.Dx2 : plan.Dx2 / (decimal)scale;
            decimal dy2Dec = scale == 1L ? plan.Dy2 : plan.Dy2 / (decimal)scale;
            decimal dz2Dec = scale == 1L ? plan.Dz2 : plan.Dz2 / (decimal)scale;
            decimal ox2Dec = scale == 1L ? plan.OffsetX2 : plan.OffsetX2 / (decimal)scale;
            decimal oy2Dec = scale == 1L ? plan.OffsetY2 : plan.OffsetY2 / (decimal)scale;
            decimal oz2Dec = scale == 1L ? plan.OffsetZ2 : plan.OffsetZ2 / (decimal)scale;

            decimal y2 = oy2Dec;
            for (long iy = 0; iy < plan.Ny2 && emitted < toPack; iy++, y2 += dy2Dec)
            {
                decimal z2 = oz2Dec;
                for (long iz = 0; iz < plan.Nz2 && emitted < toPack; iz++, z2 += dz2Dec)
                {
                    decimal x2 = ox2Dec;
                    for (long ix = 0; ix < plan.Nx2 && emitted < toPack; ix++, x2 += dx2Dec)
                    {
                        EmitHomogeneousOneDec(
                            x2, y2, z2, dx2Dec, dy2Dec, dz2Dec,
                            writePlacements, types, runs, destinationPlacements, packedPerSpec,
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
    private static void EmitHomogeneousOneDec(
        decimal xDec, decimal yDec, decimal zDec, decimal dxDec, decimal dyDec, decimal dzDec,
        bool writePlacements,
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
                xDec, yDec, zDec,
                dxDec, dyDec, dzDec);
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
        decimal minPackedVolume, Int128 minScaledVol, bool requireCompletePack,
        Span<UniqueTypeScaled> types,
        Span<IdRun> runs,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements,
        int minAcceptedPackedCount,
        ref ExactPackVolume exactVolume)
    {
        writtenPlacements = 0;

        int maxCandidateLayers = types.Length * 3;
        CandidateLayerScaled[]? rentedLayers = null;

        long globalMinDim = long.MaxValue;
        for (int u = 0; u < types.Length; u++)
        {
            if (types[u].MinDim < globalMinDim) globalMinDim = types[u].MinDim;
        }

        Int128 totalContVol = (Int128)sL * sH * sW;
        Int128 scaledTotalItemVol = ComputeScaledTotalVolume(types);
        if (requireCompletePack)
        {
            minScaledVol = scaledTotalItemVol;
            if (minAcceptedPackedCount < totalValidCount) minAcceptedPackedCount = totalValidCount;
        }
        if (minScaledVol > totalContVol || minScaledVol > scaledTotalItemVol)
        {
            return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
        }

        var state = new ScaledSolverState
        {
            TotalContainerVolume = totalContVol,
            TotalItemVolume = scaledTotalItemVol,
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

            int initialScrapCap = totalValidCount >= 62 ? 64 : totalValidCount + 2;
            Span<ScrapPadNodeScaled> initialScrap = stackalloc ScrapPadNodeScaled[initialScrapCap];

            Int128 bestVolume = minScaledVol > 0 ? minScaledVol - 1 : 0;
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
                            bool pruneRem = types.Length == 1
                                ? state.PackedVolume + remBound <= bestVolume
                                : state.PackedVolume + remBound < bestVolume;
                            if (remBound == 0 || pruneRem)
                            {
                                state.Packing = false;
                                break;
                            }

                            FindNextLayerScaled(ref state, types);
                        }
                    }
                    while (state.Packing);

                    bool isBetter = state.PackedVolume > bestVolume
                        || (state.PackedVolume == bestVolume && bestVariant > 0 && state.PackedItemCount > bestPackedCount);
                    if (isBetter)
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

            if (!requireCompletePack && minPackedVolume > 0m && !(bestPackedCount == totalValidCount && minPackedVolume <= totalItemVol))
            {
                decimal checkVol = bestVolume <= (Int128)decimal.MaxValue
                    ? (decimal)bestVolume / scale / scale / scale
                    : ComputeExactDecimalVolumeFromScaledReport(ref state, types, runs, bestVariant, bestLayerThickness, sL, sW, sH, initialScrap);
                if (checkVol < minPackedVolume)
                {
                    return BuildSummary(false, totalItemCount, 0, 0m, containerVol, totalItemVol);
                }
            }

            // If caller only wanted counts and doesn't need placements, we already have exact bestPackedCount & bestVolume!
            if (!writePlacements && packedPerSpec.IsEmpty)
            {
                if (!Unsafe.IsNullRef(ref exactVolume))
                {
                    exactVolume = ExactPackVolume.FromScaled(scale, bestVolume);
                }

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Int128 SaturatingAddMulInt128(Int128 acc, Int128 unitVol, int count, Int128 cap)
    {
        if (count <= 0 || unitVol <= 0) return acc;
        if (acc >= cap) return cap;
        Int128 rem = cap - acc;
        if (unitVol >= rem || rem / unitVol < count) return cap;
        return acc + unitVol * count;
    }

    private static Int128 ComputeScaledTotalVolume(Span<UniqueTypeScaled> types)
    {
        Int128 sum = 0;
        for (int u = 0; u < types.Length; u++)
        {
            sum = SaturatingAddMulInt128(sum, types[u].Volume, types[u].TotalCount, Int128.MaxValue);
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

                Int128 eval = 0;
                for (int v = 0; v < uCount; v++)
                {
                    ref readonly var tv = ref types[v];
                    long d1 = Math.Abs(exdim - tv.D1);
                    long d2 = Math.Abs(exdim - tv.D2);
                    long d3 = Math.Abs(exdim - tv.D3);
                    long minD = d1 < d2 ? d1 : d2;
                    if (d3 < minD) minD = d3;
                    eval += (Int128)minD * tv.TotalCount;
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

                Int128 eval = 0;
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
                    eval += (Int128)minD * tv.TotalCount;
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
                    fitVol = SaturatingAddMulInt128(fitVol, t.Volume, t.RemainingCount, maxContainerRemVol);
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
                    fitVol = SaturatingAddMulInt128(fitVol, t.Volume, t.RemainingCount, maxContainerRemVol);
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
                        fitVol = SaturatingAddMulInt128(fitVol, t.Volume, t.RemainingCount, maxContainerRemVol);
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
                        fitVol = SaturatingAddMulInt128(fitVol, t.Volume, t.RemainingCount, maxContainerRemVol);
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

        Int128 eval = Int128.MaxValue;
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

                    Int128 layereval = 0;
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
                        layereval += (Int128)minD * tv.RemainingCount;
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

                    Int128 layereval = 0;
                    for (int v = 0; v < types.Length; v++)
                    {
                        ref readonly var tv = ref types[v];
                        if (tv.RemainingCount <= 0) continue;

                        long d1 = Math.Abs(exdim - tv.D1);
                        long d2 = Math.Abs(exdim - tv.D2);
                        long d3 = Math.Abs(exdim - tv.D3);
                        long minD = d1 < d2 ? d1 : d2;
                        if (d3 < minD) minD = d3;
                        layereval += (Int128)minD * tv.RemainingCount;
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
        Int128 eval = Int128.MaxValue;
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

                    Int128 layereval = 0;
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
                        layereval += (Int128)minD * tv.RemainingCount;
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

                    Int128 layereval = 0;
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
                        layereval += (Int128)minD * tv.RemainingCount;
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
                        coordX = nodes[pre].CumX;
                        nodes[pre].CumX += state.CBoxX;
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
                    if (types.Length == 1 || state.PackedVolume == state.TotalItemVolume)
                    {
                        state.HundredPercentPacked = true;
                    }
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
        decimal minPackedVolume,
        bool requireCompletePack,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        out int writtenPlacements,
        ref ExactPackVolume exactVolume)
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
                    Volume = ComputeVolumeSafe(spec.Dim1, spec.Dim2, spec.Dim3),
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
            validItemVol = SaturatingAddMulDecimal(validItemVol, types[u].Volume, types[u].TotalCount);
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
            TotalContainerVolume = containerVol,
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
                    decimal prevPackedY = state.PackedY;
                    PackLayerDecimal(ref state, activeTypes, runs, initialScrap, destinationPlacements, packedPerSpec, false, 0, vpy);
                    state.PackedY = DecimalAddRoundUp(state.PackedY, state.LayerThickness);
                    state.RemainPy = vpy - state.PackedY;

                    if (state.LayerInLayer != 0m && !state.HundredPercentPacked)
                    {
                        state.PrePackedY = state.PackedY;
                        state.PreRemainPy = state.RemainPy;
                        state.PackedY = DecimalAddRoundUp(prevPackedY, state.PreLayer);
                        state.RemainPy = state.PrePackedY > state.PackedY ? state.PrePackedY - state.PackedY : 0m;
                        state.RemainPz = state.LilZ;
                        state.LayerThickness = state.LayerInLayer;
                        state.LayerDone = false;
                        PackLayerDecimal(ref state, activeTypes, runs, initialScrap, destinationPlacements, packedPerSpec, false, 0, state.PrePackedY);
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

                if (state.PackedVolume > bestVolume || (state.PackedVolume == bestVolume && state.PackedItemCount > bestPackedCount))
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

        decimal effectiveBestVol = bestPackedCount == totalValidCount ? validItemVol : bestVolume;
        if (bestVariant == 0
            || bestPackedCount == 0
            || (requireCompletePack && bestPackedCount < totalValidCount)
            || (!requireCompletePack && minPackedVolume > 0m && effectiveBestVol < minPackedVolume))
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
            decimal prevPackedY = state.PackedY;
            PackLayerDecimal(ref state, activeTypes, runs, initialScrap, destinationPlacements, packedPerSpec, writePlacements, bestVariant, bpy);
            state.PackedY = DecimalAddRoundUp(state.PackedY, state.LayerThickness);
            state.RemainPy = bpy - state.PackedY;

            if (state.LayerInLayer > 0m && state.Packing)
            {
                state.PrePackedY = state.PackedY;
                state.PreRemainPy = state.RemainPy;
                state.PackedY = DecimalAddRoundUp(prevPackedY, state.PreLayer);
                state.RemainPy = state.PrePackedY > state.PackedY ? state.PrePackedY - state.PackedY : 0m;
                state.RemainPz = state.LilZ;
                state.LayerThickness = state.LayerInLayer;
                state.LayerDone = false;
                PackLayerDecimal(ref state, activeTypes, runs, initialScrap, destinationPlacements, packedPerSpec, writePlacements, bestVariant, state.PrePackedY);
                state.PackedY = state.PrePackedY;
                state.RemainPy = state.PreRemainPy;
                state.RemainPz = bpz;
            }

            if (state.Packing) FindNextLayerDecimal(ref state, activeTypes);
        }
        while (state.Packing);

        if (!Unsafe.IsNullRef(ref exactVolume) && state.PackedItemCount > 0)
        {
            BigInteger exact1e84 = BigInteger.Zero;
            for (int u = 0; u < activeTypes.Length; u++)
            {
                int packedForType = activeTypes[u].TotalCount - activeTypes[u].RemainingCount;
                if (packedForType > 0)
                {
                    ref readonly var t = ref activeTypes[u];
                    exact1e84 += ToExact28(t.D1) * ToExact28(t.D2) * ToExact28(t.D3) * packedForType;
                }
            }
            exactVolume = ExactPackVolume.FromFallback1e84(exact1e84);
        }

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
                    eval = SaturatingAddMulDecimal(eval, minD, tv.TotalCount);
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
                    eval = SaturatingAddMulDecimal(eval, minD, tv.TotalCount);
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
                        layereval = SaturatingAddMulDecimal(layereval, minD, tv.RemainingCount);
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
                        layereval = SaturatingAddMulDecimal(layereval, minD, tv.RemainingCount);
                    }
                    if (layereval < eval) { eval = layereval; bestThickness = exdim; }
                }
            }
        }

        state.LayerThickness = bestThickness;
        if (bestThickness == 0m || bestThickness > state.RemainPy) state.Packing = false;
    }

    private static void FindBoxDecimal(
        ref DecimalSolverState state,
        Span<UniqueTypeDecimal> types,
        decimal hmx, decimal hy, decimal hmy, decimal hz, decimal hmz,
        decimal xMin, decimal xMax, decimal yMin, decimal yLimit, decimal zMin, decimal zLimit,
        bool allowRightAlign)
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
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, xMin, xMax, yMin, yLimit, zMin, zLimit, allowRightAlign, t.D1, t.D2, t.D3);
                if (t.D1 == t.D3 && t.D3 == t.D2) continue;
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, xMin, xMax, yMin, yLimit, zMin, zLimit, allowRightAlign, t.D1, t.D3, t.D2);
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, xMin, xMax, yMin, yLimit, zMin, zLimit, allowRightAlign, t.D2, t.D1, t.D3);
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, xMin, xMax, yMin, yLimit, zMin, zLimit, allowRightAlign, t.D2, t.D3, t.D1);
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, xMin, xMax, yMin, yLimit, zMin, zLimit, allowRightAlign, t.D3, t.D1, t.D2);
                AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, xMin, xMax, yMin, yLimit, zMin, zLimit, allowRightAlign, t.D3, t.D2, t.D1);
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
                    AnalyzeBoxDecimal(ref state, u, hmx, hy, hmy, hz, hmz, xMin, xMax, yMin, yLimit, zMin, zLimit, allowRightAlign, ori.Dx, ori.Dy, ori.Dz);
                }
            }
        }
    }

    private static void AnalyzeBoxDecimal(
        ref DecimalSolverState state,
        int typeIdx,
        decimal hmx, decimal hy, decimal hmy, decimal hz, decimal hmz,
        decimal xMin, decimal xMax, decimal yMin, decimal yLimit, decimal zMin, decimal zLimit,
        bool allowRightAlign,
        decimal dim1, decimal dim2, decimal dim3)
    {
        if (dim1 > hmx || dim2 > hmy || dim3 > hmz) return;
        if (!DecimalSumSafeInBound(xMin, dim1, xMax)
            || !DecimalSumSafeInBound(yMin, dim2, yLimit)
            || !DecimalSumSafeInBound(zMin, dim3, zLimit))
        {
            return;
        }
        if (allowRightAlign)
        {
            decimal rx = xMax - dim1;
            if (rx < xMin || !DecimalSumSafeInBound(rx, dim1, xMax))
            {
                return;
            }
        }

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool DecimalSumSafeInBound(decimal a, decimal b, decimal limit)
    {
        return TryDecimalAddRoundUp(a, b, out decimal end) && end <= limit;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal DecimalAddRoundUp(decimal a, decimal b)
    {
        return TryDecimalAddRoundUp(a, b, out decimal res) ? res : decimal.MaxValue;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryDecimalAddRoundUp(decimal a, decimal b, out decimal result)
    {
        if (a < 0m || b < 0m || b > decimal.MaxValue - a)
        {
            result = 0m;
            return false;
        }
        decimal sum = a + b;
        if (a == 0m || b == 0m)
        {
            result = sum;
            return true;
        }
        if (a.Scale <= 12 && b.Scale <= 12 && a < 1_000_000_000_000_000m && b < 1_000_000_000_000_000m)
        {
            result = sum;
            return true;
        }
        return TryDecimalAddRoundUpExact(a, b, sum, out result);
    }

    private static bool TryDecimalAddRoundUpExact(decimal a, decimal b, decimal sum, out decimal result)
    {
        GetDecimalExactParts(a, out BigInteger mA, out int sA);
        GetDecimalExactParts(b, out BigInteger mB, out int sB);
        GetDecimalExactParts(sum, out BigInteger mS, out int sS);

        int sMax = Math.Max(Math.Max(sA, sB), sS);
        BigInteger eA = sA == sMax ? mA : mA * BigInteger.Pow(10, sMax - sA);
        BigInteger eB = sB == sMax ? mB : mB * BigInteger.Pow(10, sMax - sB);
        BigInteger eS = sS == sMax ? mS : mS * BigInteger.Pow(10, sMax - sS);

        BigInteger exactSum = eA + eB;
        if (eS >= exactSum)
        {
            result = sum;
            return true;
        }

        // sum rounded DOWN (< exactSum) -> advance conservatively by +1 ULP so subsequent coordinates never overlap
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(sum, bits);
        UInt128 u = ((UInt128)(uint)bits[2] << 64) | ((UInt128)(uint)bits[1] << 32) | (uint)bits[0];
        int scale = (bits[3] >> 16) & 0x7F;
        UInt128 maxMantissa = ((UInt128)uint.MaxValue << 64) | ((UInt128)uint.MaxValue << 32) | uint.MaxValue;

        while (true)
        {
            if (u < maxMantissa)
            {
                u++;
                result = new decimal((int)(uint)u, (int)(uint)(u >> 32), (int)(uint)(u >> 64), false, (byte)scale);
                return true;
            }
            if (scale == 0)
            {
                result = 0m;
                return false;
            }
            u = (u / 10) + 1;
            scale--;
            if (u <= maxMantissa)
            {
                result = new decimal((int)(uint)u, (int)(uint)(u >> 32), (int)(uint)(u >> 64), false, (byte)scale);
                return true;
            }
        }
    }

    private static void GetDecimalExactParts(decimal value, out BigInteger mantissa, out int scale)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        uint lo = (uint)bits[0];
        uint mid = (uint)bits[1];
        uint hi = (uint)bits[2];
        scale = (bits[3] >> 16) & 0x7F;
        UInt128 u = ((UInt128)hi << 64) | ((UInt128)mid << 32) | lo;
        mantissa = (BigInteger)u;
        if (bits[3] < 0) mantissa = -mantissa;
    }

    private static void PackLayerDecimal(
        ref DecimalSolverState state,
        Span<UniqueTypeDecimal> types,
        Span<IdRun> runs,
        ScrapPadNodeDecimal[] initialScrap,
        Span<PackedItemPlacement> destinationPlacements,
        Span<int> packedPerSpec,
        bool writePlacements,
        int bestVariant,
        decimal yLimit)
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

            decimal xMin = pre == -1 ? 0m : nodes[pre].CumX;
            decimal xMax = nodes[szIdx].CumX;
            decimal lenx = xMax - xMin;
            decimal lpz = state.RemainPz - nodes[szIdx].CumZ;
            decimal lenz = (pre == -1 && post == -1) ? lpz : (pre == -1 ? nodes[post].CumZ - nodes[szIdx].CumZ : nodes[pre].CumZ - nodes[szIdx].CumZ);
            FindBoxDecimal(ref state, types, lenx, state.LayerThickness, state.RemainPy, lenz, lpz,
                xMin, xMax, state.PackedY, yLimit, nodes[szIdx].CumZ, state.RemainPz, allowRightAlign: post != -1);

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
            decimal nextZ = DecimalAddRoundUp(nodes[szIdx].CumZ, state.CBoxZ);
            if (pre == -1 && post == -1)
            {
                if (state.CBoxX == nodes[szIdx].CumX) nodes[szIdx].CumZ = nextZ;
                else
                {
                    int n = AllocScrapNodeDecimal(ref state, ref nodes);
                    nodes[n] = new ScrapPadNodeDecimal { Pre = szIdx, Post = -1, CumX = nodes[szIdx].CumX, CumZ = nodes[szIdx].CumZ };
                    nodes[szIdx].Post = n; nodes[szIdx].CumX = state.CBoxX; nodes[szIdx].CumZ = nextZ;
                }
            }
            else if (pre == -1)
            {
                if (state.CBoxX == nodes[szIdx].CumX)
                {
                    if (nextZ == nodes[post].CumZ)
                    {
                        nodes[szIdx].CumZ = nodes[post].CumZ; nodes[szIdx].CumX = nodes[post].CumX;
                        int pp = nodes[post].Post; nodes[szIdx].Post = pp; if (pp != -1) nodes[pp].Pre = szIdx;
                    }
                    else nodes[szIdx].CumZ = nextZ;
                }
                else
                {
                    coordX = nodes[szIdx].CumX - state.CBoxX;
                    if (nextZ == nodes[post].CumZ) nodes[szIdx].CumX = coordX;
                    else
                    {
                        int n = AllocScrapNodeDecimal(ref state, ref nodes);
                        nodes[n] = new ScrapPadNodeDecimal { Pre = szIdx, Post = post, CumX = nodes[szIdx].CumX, CumZ = nextZ };
                        nodes[post].Pre = n; nodes[szIdx].Post = n; nodes[szIdx].CumX = coordX;
                    }
                }
            }
            else if (post == -1)
            {
                coordX = nodes[pre].CumX;
                decimal nextPreX = DecimalAddRoundUp(nodes[pre].CumX, state.CBoxX);
                if (state.CBoxX == nodes[szIdx].CumX - nodes[pre].CumX || nextPreX == nodes[szIdx].CumX)
                {
                    if (nextZ == nodes[pre].CumZ) { nodes[pre].CumX = nodes[szIdx].CumX; nodes[pre].Post = -1; }
                    else nodes[szIdx].CumZ = nextZ;
                }
                else if (nextZ == nodes[pre].CumZ) nodes[pre].CumX = nextPreX;
                else
                {
                    int n = AllocScrapNodeDecimal(ref state, ref nodes);
                    nodes[n] = new ScrapPadNodeDecimal { Pre = pre, Post = szIdx, CumX = nextPreX, CumZ = nextZ };
                    nodes[pre].Post = n; nodes[szIdx].Pre = n;
                }
            }
            else if (nodes[pre].CumZ == nodes[post].CumZ)
            {
                decimal nextPreX = DecimalAddRoundUp(nodes[pre].CumX, state.CBoxX);
                if (state.CBoxX == nodes[szIdx].CumX - nodes[pre].CumX || nextPreX == nodes[szIdx].CumX)
                {
                    coordX = nodes[pre].CumX;
                    if (nextZ == nodes[post].CumZ)
                    {
                        nodes[pre].CumX = nodes[post].CumX; int pp = nodes[post].Post; nodes[pre].Post = pp; if (pp != -1) nodes[pp].Pre = pre;
                    }
                    else nodes[szIdx].CumZ = nextZ;
                }
                else if (nodes[pre].CumX < state.Px - nodes[szIdx].CumX)
                {
                    if (nextZ == nodes[pre].CumZ) { nodes[szIdx].CumX -= state.CBoxX; coordX = nodes[szIdx].CumX; }
                    else
                    {
                        coordX = nodes[pre].CumX; int n = AllocScrapNodeDecimal(ref state, ref nodes);
                        nodes[n] = new ScrapPadNodeDecimal { Pre = pre, Post = szIdx, CumX = nextPreX, CumZ = nextZ };
                        nodes[pre].Post = n; nodes[szIdx].Pre = n;
                    }
                }
                else if (nextZ == nodes[pre].CumZ) { coordX = nodes[pre].CumX; nodes[pre].CumX = nextPreX; }
                else
                {
                    coordX = nodes[szIdx].CumX - state.CBoxX; int n = AllocScrapNodeDecimal(ref state, ref nodes);
                    nodes[n] = new ScrapPadNodeDecimal { Pre = szIdx, Post = post, CumX = nodes[szIdx].CumX, CumZ = nextZ };
                    nodes[post].Pre = n; nodes[szIdx].Post = n; nodes[szIdx].CumX = coordX;
                }
            }
            else
            {
                coordX = nodes[pre].CumX;
                decimal nextPreX = DecimalAddRoundUp(nodes[pre].CumX, state.CBoxX);
                if (state.CBoxX == nodes[szIdx].CumX - nodes[pre].CumX || nextPreX == nodes[szIdx].CumX)
                {
                    if (nextZ == nodes[pre].CumZ) { nodes[pre].CumX = nodes[szIdx].CumX; nodes[pre].Post = post; nodes[post].Pre = pre; }
                    else nodes[szIdx].CumZ = nextZ;
                }
                else if (nextZ == nodes[pre].CumZ) nodes[pre].CumX = nextPreX;
                else if (nextZ == nodes[post].CumZ) { coordX = nodes[szIdx].CumX - state.CBoxX; nodes[szIdx].CumX = coordX; }
                else
                {
                    int n = AllocScrapNodeDecimal(ref state, ref nodes);
                    nodes[n] = new ScrapPadNodeDecimal { Pre = pre, Post = szIdx, CumX = nextPreX, CumZ = nextZ };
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
                if (state.PackedItemCount == state.TotalValidItems
                    || (state.TotalContainerVolume > 0m && state.PackedVolume == state.TotalContainerVolume))
                {
                    state.Packing = false;
                    break;
                }
            }
            else if (state.PackedItemCount == state.TotalValidItems
                || (state.TotalContainerVolume > 0m && state.PackedVolume == state.TotalContainerVolume))
            {
                state.Packing = false;
                if (types.Length == 1 || state.PackedItemCount == state.TotalValidItems)
                {
                    state.HundredPercentPacked = true;
                }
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