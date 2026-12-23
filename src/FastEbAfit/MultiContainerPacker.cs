#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FastEbAfit;

/// <summary>
/// High-performance, domain-independent multi-container 3D bin packer powered by <see cref="FastEbAfitPacker"/>.
/// Supports weight limits (global and per-template), rotation constraints (<see cref="ItemOrientations"/>),
/// bulk cloning with two-pass ceiling-first search, branch-and-bound template pruning,
/// weight-trimmed container downsizing, and identical-tail reuse.
/// </summary>
public static class MultiContainerPacker
{
    private readonly record struct TemplateInfo(
        ContainerTemplate Template,
        decimal Volume,
        decimal SortedA,
        decimal SortedB,
        decimal SortedC,
        decimal EffectiveMaxWeight);

    private struct BulkGroup
    {
        public WeightedItemSpec Sample;
        public decimal NormWeight;
        public ItemOrientations NormOrient;
        public int Qty;
    }

    private struct ItemGroup
    {
        public decimal Dim1;
        public decimal Dim2;
        public decimal Dim3;
        public decimal SortedA;
        public decimal SortedB;
        public decimal SortedC;
        public decimal Volume;
        public decimal Weight;
        public ItemOrientations AllowedOrientations;
        public int RemainingCount;
        public int SingleOrigId;
        public int RunHead;
        public int RunTail;
        public int FirstOrder;
    }

    private struct OrigRun
    {
        public int OrigId;
        public int Count;
        public int Next;
    }

    private struct WeightCountEntry : IComparable<WeightCountEntry>
    {
        public decimal Weight;
        public int Count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly int CompareTo(WeightCountEntry other) => Weight.CompareTo(other.Weight);
    }

    private readonly struct TrimEntry : IComparable<TrimEntry>
    {
        public readonly decimal Weight;
        public readonly int Pos;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TrimEntry(decimal weight, int pos)
        {
            Weight = weight;
            Pos = pos;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int CompareTo(TrimEntry other)
        {
            int cmp = other.Weight.CompareTo(Weight);
            return cmp != 0 ? cmp : Pos.CompareTo(other.Pos);
        }
    }

    private struct TemplateEval
    {
        public int TemplateIdx;
        public int UpperCount;
        public int MaxByWeight;
        public bool UsedBaseSlice;
        public bool NeedsWeightCheck;
    }

    /// <summary>
    /// Packs <paramref name="items"/> into the smallest/best-utilized set of <paramref name="templates"/>.
    /// </summary>
    public static MultiContainerPackResult Pack(
        IReadOnlyList<WeightedItemSpec> items,
        IReadOnlyList<ContainerTemplate> templates,
        MultiContainerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(templates);

        options ??= new MultiContainerOptions();

        if (options.BulkMinimumQuantity <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.BulkMinimumQuantity),
                options.BulkMinimumQuantity,
                "BulkMinimumQuantity must be positive.");
        }

        if (options.BulkDominanceRatio < 0m || options.BulkDominanceRatio > 1m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.BulkDominanceRatio),
                options.BulkDominanceRatio,
                "BulkDominanceRatio must be within [0, 1].");
        }

        if (options.InitialCandidateLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.InitialCandidateLimit),
                options.InitialCandidateLimit,
                "InitialCandidateLimit must be positive.");
        }

        if (options.MaxAdaptiveCandidateLimit < options.InitialCandidateLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.MaxAdaptiveCandidateLimit),
                options.MaxAdaptiveCandidateLimit,
                $"MaxAdaptiveCandidateLimit ({options.MaxAdaptiveCandidateLimit}) must be >= InitialCandidateLimit ({options.InitialCandidateLimit}).");
        }

        if ((uint)options.OrderingStrategy > (uint)MultiContainerOrderingStrategy.AutoBest)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.OrderingStrategy),
                options.OrderingStrategy,
                $"Unsupported OrderingStrategy value: {options.OrderingStrategy}.");
        }

        int itemCount = items.Count;
        int totalInputUnits = 0;
        decimal totalWeight = 0m;
        decimal totalItemVolume = 0m;
        for (int i = 0; i < itemCount; i++)
        {
            var item = items[i];
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            totalInputUnits = checked(totalInputUnits + item.Quantity);
            decimal w = Math.Max(0m, item.Weight);
            totalWeight = SaturatingAddMulDecimal(totalWeight, w, item.Quantity);
            totalItemVolume = SaturatingAddMulDecimal(totalItemVolume, ComputeVolumeSafe(item.Dim1, item.Dim2, item.Dim3), item.Quantity);
        }

        if (totalInputUnits == 0)
        {
            return new MultiContainerPackResult(
                IsSuccessful: true,
                ErrorMessage: null,
                Containers: Array.Empty<PackedContainer>(),
                UnpackedItems: Array.Empty<WeightedItemSpec>(),
                TotalWeight: 0m,
                TotalItemVolume: 0m);
        }

        int rawTemplateCount = templates.Count;
        TemplateInfo[]? rentedTemplates = rawTemplateCount > 0
            ? ArrayPool<TemplateInfo>.Shared.Rent(rawTemplateCount)
            : null;

        try
        {
            int templateCount = 0;
            if (rentedTemplates != null)
            {
                templateCount = BuildSortedTemplates(templates, options.MaxWeightPerContainer, rentedTemplates);
            }

            if (templateCount == 0)
            {
                return new MultiContainerPackResult(
                    IsSuccessful: false,
                    ErrorMessage: "No valid container templates available.",
                    Containers: Array.Empty<PackedContainer>(),
                    UnpackedItems: ExpandRemainingAsSpecs(items),
                    TotalWeight: totalWeight,
                    TotalItemVolume: totalItemVolume);
            }

            if (options.MaxContainers <= 0)
            {
                return new MultiContainerPackResult(
                    IsSuccessful: false,
                    ErrorMessage: $"MaxContainers must be positive (actual={options.MaxContainers}).",
                    Containers: Array.Empty<PackedContainer>(),
                    UnpackedItems: ExpandRemainingAsSpecs(items),
                    TotalWeight: totalWeight,
                    TotalItemVolume: totalItemVolume);
            }

            ReadOnlySpan<TemplateInfo> sortedTemplates = rentedTemplates.AsSpan(0, templateCount);

            if (options.EnableBulkOptimization
                && TryAnalyzeBulk(items, totalInputUnits, options, out var bulkItem, out int bulkQty, out int otherSpecCount))
            {
                var bulkResult = TryPackBulk(
                    items,
                    bulkItem,
                    bulkQty,
                    otherSpecCount,
                    sortedTemplates,
                    options,
                    totalWeight,
                    totalItemVolume);
                if (bulkResult != null)
                {
                    return bulkResult;
                }
            }

            var containers = new List<PackedContainer>();
            var (success, error, unpacked) = PackItemsGrouped(
                items,
                skipBulkKey: false,
                bulkItem: default,
                unemittedBulk: 0,
                bulkNormWeight: 0m,
                bulkNormOrient: ItemOrientations.None,
                sortedTemplates,
                options,
                options.MaxContainers,
                containers);

            return new MultiContainerPackResult(success, error, containers, unpacked, totalWeight, totalItemVolume);
        }
        finally
        {
            if (rentedTemplates != null)
            {
                ArrayPool<TemplateInfo>.Shared.Return(rentedTemplates, clearArray: true);
            }
        }
    }

    private static int BuildSortedTemplates(
        IReadOnlyList<ContainerTemplate> templates,
        decimal? globalMaxWeight,
        TemplateInfo[] destination)
    {
        int count = 0;
        decimal globalCap = globalMaxWeight.HasValue && globalMaxWeight.Value > 0m ? globalMaxWeight.Value : 0m;

        for (int i = 0; i < templates.Count; i++)
        {
            var t = templates[i];
            if (t.Length <= 0m || t.Width <= 0m || t.Height <= 0m
                || OrientationMath.Normalize(t.AllowedOrientations) == ItemOrientations.None)
            {
                continue;
            }

            SortDimsAscending(t.Length, t.Width, t.Height, out decimal a, out decimal b, out decimal c);
            decimal templateCap = t.MaxWeight.HasValue && t.MaxWeight.Value > 0m ? t.MaxWeight.Value : 0m;
            decimal effectiveMaxWeight = (globalCap > 0m && templateCap > 0m)
                ? Math.Min(globalCap, templateCap)
                : (globalCap > 0m ? globalCap : templateCap);

            destination[count++] = new TemplateInfo(
                t,
                ComputeVolumeSafe(t.Length, t.Width, t.Height),
                a, b, c,
                effectiveMaxWeight);
        }

        if (count <= 32)
        {
            // Zero-delegate insertion sort for typical template counts
            for (int i = 1; i < count; i++)
            {
                var key = destination[i];
                int j = i - 1;
                while (j >= 0 && CompareTemplates(in destination[j], in key) > 0)
                {
                    destination[j + 1] = destination[j];
                    j--;
                }
                destination[j + 1] = key;
            }
        }
        else
        {
            Array.Sort(destination, 0, count, TemplateComparer.Instance);
        }

        return count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompareTemplates(in TemplateInfo x, in TemplateInfo y)
    {
        int cmp = x.Volume.CompareTo(y.Volume);
        return cmp != 0 ? cmp : x.Template.Id.CompareTo(y.Template.Id);
    }

    private sealed class TemplateComparer : IComparer<TemplateInfo>
    {
        public static readonly TemplateComparer Instance = new();
        public int Compare(TemplateInfo x, TemplateInfo y) => CompareTemplates(in x, in y);
    }

    private static bool TryAnalyzeBulk(
        IReadOnlyList<WeightedItemSpec> items,
        int totalUnits,
        MultiContainerOptions options,
        out WeightedItemSpec bulkItem,
        out int bulkQuantity,
        out int otherSpecCount)
    {
        bulkItem = default;
        bulkQuantity = 0;
        otherSpecCount = 0;

        if (totalUnits < options.BulkMinimumQuantity)
        {
            return false;
        }

        int n = items.Count;
        BulkGroup[]? rentedGroups = null;
        int[]? rentedBuckets = null;

        try
        {
            Span<BulkGroup> groups = n <= 16
                ? stackalloc BulkGroup[n]
                : (rentedGroups = ArrayPool<BulkGroup>.Shared.Rent(n)).AsSpan(0, n);

            int groupCount = 0;
            bool useHash = n > 16;
            int hashMask = 0;
            Span<int> buckets = default;

            if (useHash)
            {
                int hashSize = 1;
                int minHash = Math.Max(32, n * 2);
                while (hashSize < minHash) hashSize <<= 1;
                hashMask = hashSize - 1;
                buckets = (rentedBuckets = ArrayPool<int>.Shared.Rent(hashSize)).AsSpan(0, hashSize);
                buckets.Fill(-1);
            }

            for (int i = 0; i < n; i++)
            {
                var item = items[i];
                if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
                {
                    continue;
                }

                decimal w = Math.Max(0m, item.Weight);
                ItemOrientations orient = OrientationMath.Normalize(item.AllowedOrientations);

                int found = -1;
                int slot = 0;
                if (useHash)
                {
                    slot = HashCode.Combine(item.Id, item.Dim1, item.Dim2, item.Dim3, w, orient) & hashMask;
                    while (buckets[slot] != -1)
                    {
                        int cand = buckets[slot];
                        ref readonly var g = ref groups[cand];
                        if (g.Sample.Id == item.Id
                            && g.Sample.Dim1 == item.Dim1
                            && g.Sample.Dim2 == item.Dim2
                            && g.Sample.Dim3 == item.Dim3
                            && g.NormWeight == w
                            && g.NormOrient == orient)
                        {
                            found = cand;
                            break;
                        }
                        slot = (slot + 1) & hashMask;
                    }
                }
                else
                {
                    for (int gIdx = 0; gIdx < groupCount; gIdx++)
                    {
                        ref readonly var g = ref groups[gIdx];
                        if (g.Sample.Id == item.Id
                            && g.Sample.Dim1 == item.Dim1
                            && g.Sample.Dim2 == item.Dim2
                            && g.Sample.Dim3 == item.Dim3
                            && g.NormWeight == w
                            && g.NormOrient == orient)
                        {
                            found = gIdx;
                            break;
                        }
                    }
                }

                if (found >= 0)
                {
                    groups[found].Qty += item.Quantity;
                }
                else
                {
                    int newIdx = groupCount++;
                    if (useHash)
                    {
                        buckets[slot] = newIdx;
                    }
                    groups[newIdx] = new BulkGroup
                    {
                        Sample = item with { Weight = w, AllowedOrientations = orient },
                        NormWeight = w,
                        NormOrient = orient,
                        Qty = item.Quantity
                    };
                }
            }

            if (groupCount == 0)
            {
                return false;
            }

            int bestIdx = 0;
            int bestQty = groups[0].Qty;
            for (int gIdx = 1; gIdx < groupCount; gIdx++)
            {
                if (groups[gIdx].Qty > bestQty)
                {
                    bestQty = groups[gIdx].Qty;
                    bestIdx = gIdx;
                }
            }

            decimal ratio = (decimal)bestQty / totalUnits;
            if (bestQty < options.BulkMinimumQuantity || ratio < options.BulkDominanceRatio)
            {
                return false;
            }

            ref readonly var best = ref groups[bestIdx];
            bulkItem = best.Sample;
            bulkQuantity = bestQty;
            otherSpecCount = groupCount - 1;
            return true;
        }
        finally
        {
            if (rentedBuckets != null) ArrayPool<int>.Shared.Return(rentedBuckets);
            if (rentedGroups != null) ArrayPool<BulkGroup>.Shared.Return(rentedGroups);
        }
    }

    private static MultiContainerPackResult? TryPackBulk(
        IReadOnlyList<WeightedItemSpec> items,
        WeightedItemSpec bulkItem,
        int bulkQuantity,
        int otherSpecCount,
        ReadOnlySpan<TemplateInfo> sortedTemplates,
        MultiContainerOptions options,
        decimal totalWeight,
        decimal totalItemVolume)
    {
        ItemOrientations bulkOrient = OrientationMath.Normalize(bulkItem.AllowedOrientations);
        if (bulkOrient == ItemOrientations.None)
        {
            return null;
        }

        SortDimsAscending(bulkItem.Dim1, bulkItem.Dim2, bulkItem.Dim3, out decimal unitA, out decimal unitB, out decimal unitC);
        decimal unitVol = ComputeVolumeSafe(bulkItem.Dim1, bulkItem.Dim2, bulkItem.Dim3);
        decimal unitWeight = Math.Max(0m, bulkItem.Weight);

        int maxItemsPerBox = 0;
        int bestTestCount = 0;
        TemplateInfo bestTemplateInfo = default;
        ItemOrientations bestContainerOrientation = ItemOrientations.Fixed;
        bool hasBest = false;
        bool havePassAPlacements = false;

        int templateCount = sortedTemplates.Length;
        int[]? rentedCaps = null;
        PackedItemPlacement[]? passABuf = null;

        try
        {
            Span<int> effectiveCaps = templateCount <= 64
                ? stackalloc int[templateCount]
                : (rentedCaps = ArrayPool<int>.Shared.Rent(templateCount)).AsSpan(0, templateCount);

            int maxEffectiveCap = 0;
            for (int t = 0; t < templateCount; t++)
            {
                ref readonly var ti = ref sortedTemplates[t];
                bool fits = bulkOrient == ItemOrientations.All
                    ? (unitA <= ti.SortedA && unitB <= ti.SortedB && unitC <= ti.SortedC)
                    : OrientationMath.FitsContainerWithOrientation(
                        bulkItem.Dim1,
                        bulkItem.Dim2,
                        bulkItem.Dim3,
                        bulkOrient,
                        ti.Template.Length,
                        ti.Template.Width,
                        ti.Template.Height,
                        ti.Template.AllowedOrientations);
                if (!fits)
                {
                    effectiveCaps[t] = 0;
                    continue;
                }

                int maxByVol = unitVol > 0m ? SafeCap(ti.Volume, unitVol, 100) : 100;
                int maxByWeight = (ti.EffectiveMaxWeight > 0m && unitWeight > 0m)
                    ? SafeCap(ti.EffectiveMaxWeight, unitWeight, int.MaxValue)
                    : int.MaxValue;
                int effectiveCap = Math.Min(maxByVol, maxByWeight);
                effectiveCaps[t] = effectiveCap;
                if (effectiveCap > maxEffectiveCap)
                {
                    maxEffectiveCap = effectiveCap;
                }
            }

            if (maxEffectiveCap <= 0)
            {
                return null;
            }

            int globalStopCount = Math.Min(100, Math.Min(bulkQuantity, maxEffectiveCap));
            int maxContainers = options.MaxContainers;
            bool ceilingReached = false;

            if (globalStopCount > 0)
            {
                bool canEmitFullBox = bulkQuantity >= globalStopCount && maxContainers > 0;
                if (canEmitFullBox)
                {
                    passABuf = ArrayPool<PackedItemPlacement>.Shared.Rent(globalStopCount);
                }

                // Pass A: check only templates whose upper bound can reach globalStopCount, smallest volume first.
                // When we can emit at least one full box, pack directly into pooled passABuf to avoid a redundant PackCountOnly + Pack pair.
                for (int t = 0; t < templateCount; t++)
                {
                    int effectiveCap = effectiveCaps[t];
                    if (effectiveCap < globalStopCount)
                    {
                        continue;
                    }

                    ref readonly var ti = ref sortedTemplates[t];
                    int testCount = Math.Min(100, Math.Min(bulkQuantity, effectiveCap));
                    if (testCount <= 0)
                    {
                        continue;
                    }

                    var containerSpec = new PackingContainerSpec(ti.Template.Id, ti.Template.Length, ti.Template.Width, ti.Template.Height, ti.Template.AllowedOrientations);
                    var itemSpec = new PackingItemSpec(bulkItem.Id, bulkItem.Dim1, bulkItem.Dim2, bulkItem.Dim3, testCount, bulkOrient);

                    int rawPacked;
                    ItemOrientations passAOrient;
                    if (passABuf != null)
                    {
                        decimal minPassAVol = maxItemsPerBox > 0 ? unitVol * maxItemsPerBox : 0m;
                        var passASummary = minPassAVol > 0m
                            ? FastEbAfitPacker.PackWithMinVolume(
                                in containerSpec,
                                MemoryMarshal.CreateReadOnlySpan(ref itemSpec, 1),
                                passABuf.AsSpan(0, testCount),
                                minPassAVol,
                                out rawPacked)
                            : FastEbAfitPacker.Pack(
                                in containerSpec,
                                MemoryMarshal.CreateReadOnlySpan(ref itemSpec, 1),
                                passABuf.AsSpan(0, testCount),
                                out rawPacked);
                        passAOrient = passASummary.ContainerOrientation;
                    }
                    else
                    {
                        decimal minPassAVol = maxItemsPerBox > 0 ? unitVol * maxItemsPerBox : 0m;
                        var passASummary = minPassAVol > 0m
                            ? FastEbAfitPacker.PackCountOnlyWithMinVolume(
                                in containerSpec,
                                MemoryMarshal.CreateReadOnlySpan(ref itemSpec, 1),
                                minPassAVol)
                            : FastEbAfitPacker.PackCountOnly(
                                in containerSpec,
                                MemoryMarshal.CreateReadOnlySpan(ref itemSpec, 1));
                        rawPacked = passASummary.PackedCount;
                        passAOrient = passASummary.ContainerOrientation;
                    }

                    int packedCount = Math.Min(rawPacked, effectiveCap);
                    if (packedCount > maxItemsPerBox || (packedCount == maxItemsPerBox && packedCount > 0 && ti.Volume < bestTemplateInfo.Volume))
                    {
                        maxItemsPerBox = packedCount;
                        bestTestCount = testCount;
                        bestTemplateInfo = ti;
                        bestContainerOrientation = passAOrient;
                        hasBest = true;

                        if (packedCount >= globalStopCount)
                        {
                            ceilingReached = true;
                            havePassAPlacements = passABuf != null && rawPacked >= packedCount;
                            break;
                        }
                        havePassAPlacements = false;
                    }
                }
            }

            // Pass B: fallback when ceiling was unreachable.
            if (!ceilingReached)
            {
                for (int t = 0; t < templateCount; t++)
                {
                    int effectiveCap = effectiveCaps[t];
                    if (effectiveCap <= 0 || effectiveCap >= globalStopCount)
                    {
                        continue;
                    }

                    if (effectiveCap < maxItemsPerBox)
                    {
                        continue;
                    }

                    ref readonly var ti = ref sortedTemplates[t];
                    if (effectiveCap == maxItemsPerBox && hasBest && ti.Volume >= bestTemplateInfo.Volume)
                    {
                        continue;
                    }

                    int testCount = Math.Min(100, Math.Min(bulkQuantity, effectiveCap));
                    if (testCount <= 0)
                    {
                        continue;
                    }

                    var containerSpec = new PackingContainerSpec(ti.Template.Id, ti.Template.Length, ti.Template.Width, ti.Template.Height, ti.Template.AllowedOrientations);
                    var itemSpec = new PackingItemSpec(bulkItem.Id, bulkItem.Dim1, bulkItem.Dim2, bulkItem.Dim3, testCount, bulkOrient);
                    var passBSummary = FastEbAfitPacker.PackCountOnly(
                        in containerSpec,
                        MemoryMarshal.CreateReadOnlySpan(ref itemSpec, 1));
                    int rawPacked = passBSummary.PackedCount;
                    int packedCount = Math.Min(rawPacked, effectiveCap);

                    if (packedCount > maxItemsPerBox || (packedCount == maxItemsPerBox && packedCount > 0 && ti.Volume < bestTemplateInfo.Volume))
                    {
                        maxItemsPerBox = packedCount;
                        bestTestCount = testCount;
                        bestTemplateInfo = ti;
                        bestContainerOrientation = passBSummary.ContainerOrientation;
                        hasBest = true;
                    }
                }
            }

            if (!hasBest || maxItemsPerBox == 0)
            {
                return null;
            }

            int fullBoxes = bulkQuantity / maxItemsPerBox;
            int remQty = bulkQuantity % maxItemsPerBox;
            int boxesToEmit = Math.Min(fullBoxes, maxContainers);
            int unemittedBulk = (fullBoxes - boxesToEmit) * maxItemsPerBox + remQty;

            int initialListCap = otherSpecCount == 0
                ? (unemittedBulk == 0 ? boxesToEmit : (unemittedBulk <= maxItemsPerBox && boxesToEmit < maxContainers ? boxesToEmit + 1 : boxesToEmit))
                : boxesToEmit + 4;
            var containers = new List<PackedContainer>(initialListCap);

            if (boxesToEmit > 0)
            {
                PackedItemPlacement[] trimmedPlacements;
                if (havePassAPlacements && passABuf != null)
                {
                    trimmedPlacements = new PackedItemPlacement[maxItemsPerBox];
                    Array.Copy(passABuf, 0, trimmedPlacements, 0, maxItemsPerBox);
                }
                else
                {
                    bool ownBuf = passABuf == null || passABuf.Length < bestTestCount;
                    PackedItemPlacement[] buf = ownBuf
                        ? ArrayPool<PackedItemPlacement>.Shared.Rent(bestTestCount)
                        : passABuf!;
                    try
                    {
                        var containerSpec = new PackingContainerSpec(bestTemplateInfo.Template.Id, bestTemplateInfo.Template.Length, bestTemplateInfo.Template.Width, bestTemplateInfo.Template.Height, bestTemplateInfo.Template.AllowedOrientations);
                        var itemSpec = new PackingItemSpec(bulkItem.Id, bulkItem.Dim1, bulkItem.Dim2, bulkItem.Dim3, bestTestCount, bulkOrient);
                        var bulkSummary = FastEbAfitPacker.Pack(
                            in containerSpec,
                            MemoryMarshal.CreateReadOnlySpan(ref itemSpec, 1),
                            buf.AsSpan(0, bestTestCount),
                            out int written);
                        bestContainerOrientation = bulkSummary.ContainerOrientation;
                        int kept = Math.Min(written, maxItemsPerBox);
                        trimmedPlacements = new PackedItemPlacement[kept];
                        Array.Copy(buf, 0, trimmedPlacements, 0, kept);
                    }
                    finally
                    {
                        if (ownBuf) ArrayPool<PackedItemPlacement>.Shared.Return(buf);
                    }
                }

                int keptCount = trimmedPlacements.Length;
                decimal boxWeight = SaturatingAddMulDecimal(0m, unitWeight, keptCount);
                if (bestTemplateInfo.EffectiveMaxWeight > 0m && boxWeight > bestTemplateInfo.EffectiveMaxWeight)
                {
                    boxWeight = bestTemplateInfo.EffectiveMaxWeight;
                }
                decimal utilization = bestTemplateInfo.Volume > 0m ? (SaturatingAddMulDecimal(0m, unitVol, keptCount) / bestTemplateInfo.Volume) * 100m : 0m;

                for (int b = 0; b < boxesToEmit; b++)
                {
                    PackedItemPlacement[] boxPlacements;
                    if (b == 0)
                    {
                        boxPlacements = trimmedPlacements;
                    }
                    else
                    {
                        boxPlacements = new PackedItemPlacement[keptCount];
                        Array.Copy(trimmedPlacements, 0, boxPlacements, 0, keptCount);
                    }

                    containers.Add(CreatePackedContainerFromTemplate(
                        in bestTemplateInfo,
                        bestContainerOrientation,
                        boxWeight,
                        utilization,
                        boxPlacements));
                }
            }

            if (unemittedBulk == 0 && otherSpecCount == 0)
            {
                return new MultiContainerPackResult(
                    IsSuccessful: true,
                    ErrorMessage: null,
                    Containers: containers,
                    UnpackedItems: Array.Empty<WeightedItemSpec>(),
                    TotalWeight: totalWeight,
                    TotalItemVolume: totalItemVolume);
            }

            // Fast path for pure single-item bulk remainder (e.g., final partial box of Bulk 1000)
            if (otherSpecCount == 0 && unemittedBulk > 0 && unemittedBulk <= maxItemsPerBox && containers.Count < maxContainers)
            {
                bool ownRemBuf = passABuf == null || passABuf.Length < unemittedBulk;
                PackedItemPlacement[] remBuf = ownRemBuf
                    ? ArrayPool<PackedItemPlacement>.Shared.Rent(unemittedBulk)
                    : passABuf!;
                try
                {
                    var remItemSpec = new PackingItemSpec(bulkItem.Id, bulkItem.Dim1, bulkItem.Dim2, bulkItem.Dim3, unemittedBulk, bulkOrient);
                    for (int t = 0; t < templateCount; t++)
                    {
                        if (effectiveCaps[t] < unemittedBulk)
                        {
                            continue;
                        }

                        ref readonly var ti = ref sortedTemplates[t];
                        var cSpec = new PackingContainerSpec(ti.Template.Id, ti.Template.Length, ti.Template.Width, ti.Template.Height, ti.Template.AllowedOrientations);
                        var summary = FastEbAfitPacker.PackCompleteOnly(
                            in cSpec,
                            MemoryMarshal.CreateReadOnlySpan(ref remItemSpec, 1),
                            remBuf.AsSpan(0, unemittedBulk),
                            out int written);
                        if (!summary.IsCompletePack || written != unemittedBulk)
                        {
                            continue;
                        }

                        var finalRemPlacements = new PackedItemPlacement[written];
                        Array.Copy(remBuf, 0, finalRemPlacements, 0, written);
                        decimal remBoxWeight = SaturatingAddMulDecimal(0m, unitWeight, written);
                        if (ti.EffectiveMaxWeight > 0m && remBoxWeight > ti.EffectiveMaxWeight)
                        {
                            remBoxWeight = ti.EffectiveMaxWeight;
                        }
                        decimal remUtil = ti.Volume > 0m ? (SaturatingAddMulDecimal(0m, unitVol, written) / ti.Volume) * 100m : 0m;
                        containers.Add(CreatePackedContainerFromTemplate(
                            in ti,
                            summary.ContainerOrientation,
                            remBoxWeight,
                            remUtil,
                            finalRemPlacements));

                        return new MultiContainerPackResult(
                            IsSuccessful: true,
                            ErrorMessage: null,
                            Containers: containers,
                            UnpackedItems: Array.Empty<WeightedItemSpec>(),
                            TotalWeight: totalWeight,
                            TotalItemVolume: totalItemVolume);
                    }
                }
                finally
                {
                    if (ownRemBuf) ArrayPool<PackedItemPlacement>.Shared.Return(remBuf);
                }
            }

            if (containers.Count >= maxContainers)
            {
                var unpacked = ExpandRemainingWithBulk(items, bulkItem, unemittedBulk, unitWeight, bulkOrient);
                return new MultiContainerPackResult(
                    IsSuccessful: false,
                    ErrorMessage: $"Max container limit ({maxContainers}) reached with {unpacked.Count} remaining units.",
                    Containers: containers,
                    UnpackedItems: unpacked,
                    TotalWeight: totalWeight,
                    TotalItemVolume: totalItemVolume);
            }

            var (remSuccess, remError, remUnpacked) = PackItemsGrouped(
                items,
                skipBulkKey: true,
                bulkItem,
                unemittedBulk,
                unitWeight,
                bulkOrient,
                sortedTemplates,
                options,
                maxContainers - containers.Count,
                containers);

            return new MultiContainerPackResult(
                remSuccess,
                remError,
                containers,
                remUnpacked,
                totalWeight,
                totalItemVolume);
        }
        finally
        {
            if (passABuf != null) ArrayPool<PackedItemPlacement>.Shared.Return(passABuf);
            if (rentedCaps != null) ArrayPool<int>.Shared.Return(rentedCaps);
        }
    }

    private static (bool IsSuccessful, string? ErrorMessage, IReadOnlyList<WeightedItemSpec> UnpackedItems) PackItemsGrouped(
        IReadOnlyList<WeightedItemSpec> items,
        bool skipBulkKey,
        WeightedItemSpec bulkItem,
        int unemittedBulk,
        decimal bulkNormWeight,
        ItemOrientations bulkNormOrient,
        ReadOnlySpan<TemplateInfo> sortedTemplates,
        MultiContainerOptions options,
        int maxContainers,
        List<PackedContainer> containers)
    {
        int maxSpecsEstimate = items.Count + (unemittedBulk > 0 ? 1 : 0);
        ItemGroup[]? rentedGroups = null;
        OrigRun[]? rentedRuns = null;
        int[]? rentedBuckets = null;
        int[]? rentedVolBuckets = null;

        List<WeightedItemSpec>? oversize = null;
        List<WeightedItemSpec>? unorientable = null;
        int oversizeUnitCount = 0;
        int unorientableUnitCount = 0;

        int groupCount = 0;
        int runCount = 0;
        int totalPackableUnits = 0;

        try
        {
            rentedGroups = ArrayPool<ItemGroup>.Shared.Rent(maxSpecsEstimate);
            bool useHash = maxSpecsEstimate > 16;
            int hashMask = 0;
            Span<int> buckets = default;
            Span<int> volBuckets = default;
            if (useHash)
            {
                int hashSize = 1;
                int minHash = Math.Max(32, maxSpecsEstimate * 2);
                while (hashSize < minHash) hashSize <<= 1;
                hashMask = hashSize - 1;
                buckets = (rentedBuckets = ArrayPool<int>.Shared.Rent(hashSize)).AsSpan(0, hashSize);
                buckets.Fill(-1);
                volBuckets = (rentedVolBuckets = ArrayPool<int>.Shared.Rent(hashSize)).AsSpan(0, hashSize);
                volBuckets.Fill(-1);
            }

            static void AddSpec(
                in WeightedItemSpec item,
                int qty,
                decimal weight,
                ItemOrientations orient,
                ReadOnlySpan<TemplateInfo> sortedTemplates,
                ItemGroup[] rentedGroups,
                ref OrigRun[]? rentedRuns,
                bool useHash,
                Span<int> buckets,
                Span<int> volBuckets,
                int hashMask,
                ref int groupCount,
                ref int runCount,
                ref int totalPackableUnits,
                int maxSpecsEstimate,
                ref List<WeightedItemSpec>? oversize,
                ref int oversizeUnitCount,
                ref List<WeightedItemSpec>? unorientable,
                ref int unorientableUnitCount)
            {
                if (orient == ItemOrientations.None)
                {
                    (unorientable ??= new List<WeightedItemSpec>()).Add(item with { Weight = weight, Quantity = qty, AllowedOrientations = orient });
                    unorientableUnitCount += qty;
                    return;
                }

                SortDimsAscending(item.Dim1, item.Dim2, item.Dim3, out decimal a, out decimal b, out decimal c);
                if (!FitsAnyTemplate(item.Dim1, item.Dim2, item.Dim3, a, b, c, weight, orient, sortedTemplates))
                {
                    (oversize ??= new List<WeightedItemSpec>()).Add(item with { Weight = weight, Quantity = qty, AllowedOrientations = orient });
                    oversizeUnitCount += qty;
                    return;
                }

                totalPackableUnits += qty;
                decimal vol = ComputeVolumeSafe(item.Dim1, item.Dim2, item.Dim3);
                int found = -1;
                int slot = 0;
                int volSlot = 0;
                if (useHash)
                {
                    volSlot = vol.GetHashCode() & hashMask;
                    while (volBuckets[volSlot] != -1 && rentedGroups[volBuckets[volSlot]].Volume != vol)
                    {
                        volSlot = (volSlot + 1) & hashMask;
                    }

                    slot = HashCode.Combine(item.Dim1, item.Dim2, item.Dim3, weight, orient) & hashMask;
                    while (buckets[slot] != -1)
                    {
                        int cand = buckets[slot];
                        ref readonly var g = ref rentedGroups[cand];
                        if (g.Dim1 == item.Dim1
                            && g.Dim2 == item.Dim2
                            && g.Dim3 == item.Dim3
                            && g.Weight == weight
                            && g.AllowedOrientations == orient)
                        {
                            // Only coalesce if no intervening different group of the same volume appeared since cand
                            if (volBuckets[volSlot] == cand)
                            {
                                found = cand;
                            }
                            break;
                        }
                        slot = (slot + 1) & hashMask;
                    }
                }
                else
                {
                    for (int gIdx = groupCount - 1; gIdx >= 0; gIdx--)
                    {
                        ref readonly var g = ref rentedGroups[gIdx];
                        if (g.Dim1 == item.Dim1
                            && g.Dim2 == item.Dim2
                            && g.Dim3 == item.Dim3
                            && g.Weight == weight
                            && g.AllowedOrientations == orient)
                        {
                            found = gIdx;
                            break;
                        }
                        if (g.Volume == vol)
                        {
                            // Intervening equal-volume spec with different physical/weight properties:
                            // preserve exact input interleaving instead of coalescing across it.
                            break;
                        }
                    }
                }

                if (found >= 0)
                {
                    ref var g = ref rentedGroups[found];
                    if (g.RunHead == -1)
                    {
                        if (g.SingleOrigId == item.Id)
                        {
                            g.RemainingCount += qty;
                            return;
                        }

                        // Promote to linked run list to preserve exact per-unit OrigId accounting
                        rentedRuns ??= ArrayPool<OrigRun>.Shared.Rent(Math.Max(16, maxSpecsEstimate * 2));
                        if (runCount + 2 > rentedRuns.Length)
                        {
                            var grown = ArrayPool<OrigRun>.Shared.Rent(rentedRuns.Length * 2);
                            Array.Copy(rentedRuns, grown, runCount);
                            ArrayPool<OrigRun>.Shared.Return(rentedRuns);
                            rentedRuns = grown;
                        }

                        int r0 = runCount++;
                        int r1 = runCount++;
                        rentedRuns[r0] = new OrigRun { OrigId = g.SingleOrigId, Count = g.RemainingCount, Next = r1 };
                        rentedRuns[r1] = new OrigRun { OrigId = item.Id, Count = qty, Next = -1 };
                        g.RunHead = r0;
                        g.RunTail = r1;
                        g.RemainingCount += qty;
                    }
                    else
                    {
                        ref var tail = ref rentedRuns![g.RunTail];
                        if (tail.OrigId == item.Id)
                        {
                            tail.Count += qty;
                        }
                        else
                        {
                            if (runCount + 1 > rentedRuns.Length)
                            {
                                var grown = ArrayPool<OrigRun>.Shared.Rent(rentedRuns.Length * 2);
                                Array.Copy(rentedRuns, grown, runCount);
                                ArrayPool<OrigRun>.Shared.Return(rentedRuns);
                                rentedRuns = grown;
                            }

                            int rNew = runCount++;
                            rentedRuns[rNew] = new OrigRun { OrigId = item.Id, Count = qty, Next = -1 };
                            rentedRuns[g.RunTail].Next = rNew;
                            g.RunTail = rNew;
                        }
                        g.RemainingCount += qty;
                    }
                }
                else
                {
                    int newIdx = groupCount++;
                    if (useHash)
                    {
                        buckets[slot] = newIdx;
                        volBuckets[volSlot] = newIdx;
                    }

                    rentedGroups[newIdx] = new ItemGroup
                    {
                        Dim1 = item.Dim1,
                        Dim2 = item.Dim2,
                        Dim3 = item.Dim3,
                        SortedA = a,
                        SortedB = b,
                        SortedC = c,
                        Volume = vol,
                        Weight = weight,
                        AllowedOrientations = orient,
                        RemainingCount = qty,
                        SingleOrigId = item.Id,
                        RunHead = -1,
                        RunTail = -1,
                        FirstOrder = newIdx
                    };
                }
            }

            if (unemittedBulk > 0)
            {
                AddSpec(
                    in bulkItem, unemittedBulk, bulkNormWeight, bulkNormOrient,
                    sortedTemplates, rentedGroups, ref rentedRuns, useHash, buckets, volBuckets, hashMask,
                    ref groupCount, ref runCount, ref totalPackableUnits, maxSpecsEstimate,
                    ref oversize, ref oversizeUnitCount, ref unorientable, ref unorientableUnitCount);
            }

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
                {
                    continue;
                }

                decimal w = Math.Max(0m, item.Weight);
                ItemOrientations orient = OrientationMath.Normalize(item.AllowedOrientations);

                if (skipBulkKey
                    && item.Id == bulkItem.Id
                    && item.Dim1 == bulkItem.Dim1
                    && item.Dim2 == bulkItem.Dim2
                    && item.Dim3 == bulkItem.Dim3
                    && w == bulkNormWeight
                    && orient == bulkNormOrient)
                {
                    continue;
                }

                AddSpec(
                    in item, item.Quantity, w, orient,
                    sortedTemplates, rentedGroups, ref rentedRuns, useHash, buckets, volBuckets, hashMask,
                    ref groupCount, ref runCount, ref totalPackableUnits, maxSpecsEstimate,
                    ref oversize, ref oversizeUnitCount, ref unorientable, ref unorientableUnitCount);
            }

            // Note: we only need bucket lookup during insertion
            if (rentedVolBuckets != null)
            {
                ArrayPool<int>.Shared.Return(rentedVolBuckets);
                rentedVolBuckets = null;
            }
            if (rentedBuckets != null)
            {
                ArrayPool<int>.Shared.Return(rentedBuckets);
                rentedBuckets = null;
            }

            Span<ItemGroup> groups = rentedGroups.AsSpan(0, groupCount);
            int startContainerCount = containers.Count;
            int remainingBudget = maxContainers;

            // Single-container fast pass when no oversize units or enough budget remains
            if (totalPackableUnits > 0 && oversizeUnitCount < remainingBudget)
            {
                if (TryPackSingleContainerGrouped(groups, rentedRuns, totalPackableUnits, sortedTemplates, out var singleContainer))
                {
                    containers.Add(singleContainer);
                    totalPackableUnits = 0;
                    for (int g = 0; g < groupCount; g++)
                    {
                        groups[g].RemainingCount = 0;
                    }
                }
            }

            // Multi-container pass
            if (totalPackableUnits > 0)
            {
                int multiBudget = Math.Max(0, remainingBudget - oversizeUnitCount);
                if (multiBudget > 0)
                {
                    if (options.OrderingStrategy == MultiContainerOrderingStrategy.AutoBest
                        && HasAnyWeightCap(sortedTemplates))
                    {
                        totalPackableUnits = PackMultipleContainersAutoBest(
                            groups,
                            rentedRuns,
                            runCount,
                            totalPackableUnits,
                            sortedTemplates,
                            options,
                            multiBudget,
                            containers);
                    }
                    else
                    {
                        var strategy = options.OrderingStrategy == MultiContainerOrderingStrategy.AutoBest
                            ? MultiContainerOrderingStrategy.VolumeThenInputOrder
                            : options.OrderingStrategy;
                        totalPackableUnits = PackMultipleContainersGrouped(
                            groups,
                            rentedRuns,
                            totalPackableUnits,
                            sortedTemplates,
                            options,
                            multiBudget,
                            containers,
                            strategy,
                            isPreSorted: false);
                    }
                }
            }

            int usedContainers = containers.Count - startContainerCount;

            // Emit oversize containers up to maxContainers
            int emittedOversize = 0;
            if (oversize != null)
            {
                for (int i = 0; i < oversize.Count && usedContainers < maxContainers; i++)
                {
                    var spec = oversize[i];
                    for (int q = 0; q < spec.Quantity && usedContainers < maxContainers; q++)
                    {
                        containers.Add(CreateOversizeContainer(spec.Id, spec.Dim1, spec.Dim2, spec.Dim3, spec.Weight, spec.AllowedOrientations));
                        emittedOversize++;
                        usedContainers++;
                    }
                }
            }

            int limitUnpackedCount = totalPackableUnits + (oversizeUnitCount - emittedOversize);
            if (limitUnpackedCount == 0 && unorientableUnitCount == 0)
            {
                return (true, null, Array.Empty<WeightedItemSpec>());
            }

            var unpacked = new List<WeightedItemSpec>(limitUnpackedCount + unorientableUnitCount);
            for (int g = 0; g < groupCount; g++)
            {
                ref var grp = ref groups[g];
                while (grp.RemainingCount > 0)
                {
                    int origId = ConsumeOrigId(ref grp, rentedRuns);
                    unpacked.Add(new WeightedItemSpec(origId, grp.Dim1, grp.Dim2, grp.Dim3, grp.Weight, 1, grp.AllowedOrientations));
                }
            }

            if (oversize != null && emittedOversize < oversizeUnitCount)
            {
                int skip = emittedOversize;
                for (int i = 0; i < oversize.Count; i++)
                {
                    var spec = oversize[i];
                    if (skip >= spec.Quantity)
                    {
                        skip -= spec.Quantity;
                        continue;
                    }

                    int rem = spec.Quantity - skip;
                    skip = 0;
                    for (int q = 0; q < rem; q++)
                    {
                        unpacked.Add(spec with { Quantity = 1 });
                    }
                }
            }

            if (unorientable != null)
            {
                for (int i = 0; i < unorientable.Count; i++)
                {
                    var spec = unorientable[i];
                    for (int q = 0; q < spec.Quantity; q++)
                    {
                        unpacked.Add(spec with { Quantity = 1 });
                    }
                }
            }

            string error;
            if (unorientableUnitCount > 0 && limitUnpackedCount == 0)
            {
                error = $"{unorientableUnitCount} item(s) have no allowed orientations (ItemOrientations.None) and cannot be packed.";
            }
            else if (unorientableUnitCount > 0)
            {
                error = $"{unpacked.Count} item(s) could not be packed ({unorientableUnitCount} with no allowed orientations, {limitUnpackedCount} exceeding MaxContainers ({maxContainers})).";
            }
            else
            {
                error = $"{unpacked.Count} item(s) could not be packed within MaxContainers ({maxContainers}).";
            }

            return (false, error, unpacked);
        }
        finally
        {
            if (rentedVolBuckets != null) ArrayPool<int>.Shared.Return(rentedVolBuckets);
            if (rentedBuckets != null) ArrayPool<int>.Shared.Return(rentedBuckets);
            if (rentedRuns != null) ArrayPool<OrigRun>.Shared.Return(rentedRuns);
            if (rentedGroups != null) ArrayPool<ItemGroup>.Shared.Return(rentedGroups);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ConsumeOrigId(ref ItemGroup group, OrigRun[]? runs)
    {
        group.RemainingCount--;
        if (group.RunHead == -1)
        {
            return group.SingleOrigId;
        }

        ref var head = ref runs![group.RunHead];
        int origId = head.OrigId;
        head.Count--;
        if (head.Count == 0)
        {
            group.RunHead = head.Next;
        }
        return origId;
    }

    private static bool TryPackSingleContainerGrouped(
        Span<ItemGroup> groups,
        OrigRun[]? runs,
        int totalUnits,
        ReadOnlySpan<TemplateInfo> sortedTemplates,
        out PackedContainer container)
    {
        container = default!;

        int groupCount = groups.Length;
        decimal totalVol = 0m;
        decimal totalWeight = 0m;
        decimal maxA = 0m, maxB = 0m, maxC = 0m;
        bool allFree = true;
        bool anyHighPrecWeight = false;
        bool weightOverflowed = false;
        bool allExactVol = true;

        for (int i = 0; i < groupCount; i++)
        {
            ref readonly var g = ref groups[i];
            if (!HasExactDecimalTripleProduct(g.Dim1, g.Dim2, g.Dim3))
            {
                allExactVol = false;
            }
            totalVol = SaturatingAddMulDecimal(totalVol, g.Volume, g.RemainingCount);
            if (NeedsExactDecimalWeight(g.Weight))
            {
                anyHighPrecWeight = true;
            }
            if (!CanAddMulWithin(totalWeight, g.Weight, g.RemainingCount, decimal.MaxValue, out decimal nextW))
            {
                weightOverflowed = true;
                totalWeight = decimal.MaxValue;
            }
            else
            {
                totalWeight = nextW;
            }
            if (g.SortedA > maxA) maxA = g.SortedA;
            if (g.SortedB > maxB) maxB = g.SortedB;
            if (g.SortedC > maxC) maxC = g.SortedC;
            if (g.AllowedOrientations != ItemOrientations.All)
            {
                allFree = false;
            }
        }

        // Pre-screen templates before touching any spec/placement buffer (saves 64 KB on Scaling 300, 3.9 KB on Mixed 170!)
        int firstEligible = -1;
        for (int t = 0; t < sortedTemplates.Length; t++)
        {
            ref readonly var ti = ref sortedTemplates[t];
            if (ti.EffectiveMaxWeight > 0m && !IsGroupsTotalWeightWithinCap(groups, totalWeight, weightOverflowed, anyHighPrecWeight, ti.EffectiveMaxWeight))
            {
                continue;
            }
            bool exactVolCheck = allExactVol && HasExactDecimalTripleProduct(ti.Template.Length, ti.Template.Width, ti.Template.Height);
            if (exactVolCheck && ti.Volume < totalVol)
            {
                continue;
            }
            if (maxA > ti.SortedA || maxB > ti.SortedB || maxC > ti.SortedC)
            {
                continue;
            }

            firstEligible = t;
            break;
        }

        if (firstEligible < 0)
        {
            return false;
        }

        PackingItemSpec[]? rentedSpecs = null;
        PackedItemPlacement[]? rentedPlacements = null;

        try
        {
            Span<PackingItemSpec> specs = groupCount <= 16
                ? stackalloc PackingItemSpec[groupCount]
                : (rentedSpecs = ArrayPool<PackingItemSpec>.Shared.Rent(groupCount)).AsSpan(0, groupCount);

            for (int i = 0; i < groupCount; i++)
            {
                ref readonly var g = ref groups[i];
                specs[i] = new PackingItemSpec(i, g.Dim1, g.Dim2, g.Dim3, g.RemainingCount, g.AllowedOrientations);
            }

            Span<PackedItemPlacement> placements = totalUnits == 1
                ? stackalloc PackedItemPlacement[1]
                : (rentedPlacements = ArrayPool<PackedItemPlacement>.Shared.Rent(totalUnits)).AsSpan(0, totalUnits);

            for (int t = firstEligible; t < sortedTemplates.Length; t++)
            {
                ref readonly var ti = ref sortedTemplates[t];
                if (ti.EffectiveMaxWeight > 0m && !IsGroupsTotalWeightWithinCap(groups, totalWeight, weightOverflowed, anyHighPrecWeight, ti.EffectiveMaxWeight))
                {
                    continue;
                }
                bool exactVolCheck = allExactVol && HasExactDecimalTripleProduct(ti.Template.Length, ti.Template.Width, ti.Template.Height);
                if (exactVolCheck && ti.Volume < totalVol)
                {
                    continue;
                }
                if (maxA > ti.SortedA || maxB > ti.SortedB || maxC > ti.SortedC)
                {
                    continue;
                }

                if (!allFree)
                {
                    bool allFit = true;
                    for (int i = 0; i < groupCount; i++)
                    {
                        ref readonly var g = ref groups[i];
                        if (g.AllowedOrientations != ItemOrientations.All && !FitsTemplateDimensions(in g, in ti))
                        {
                            allFit = false;
                            break;
                        }
                    }
                    if (!allFit)
                    {
                        continue;
                    }
                }

                var cSpec = new PackingContainerSpec(ti.Template.Id, ti.Template.Length, ti.Template.Width, ti.Template.Height, ti.Template.AllowedOrientations);
                var summary = FastEbAfitPacker.PackCompleteOnly(in cSpec, specs, placements, out int written);
                if (!summary.IsCompletePack || written != totalUnits)
                {
                    continue;
                }

                var remapped = new PackedItemPlacement[written];
                for (int i = 0; i < written; i++)
                {
                    ref readonly var p = ref placements[i];
                    int origId = ConsumeOrigId(ref groups[p.Id], runs);
                    remapped[i] = p with { Id = origId };
                }

                decimal util = ti.Volume > 0m ? (totalVol / ti.Volume) * 100m : 0m;
                decimal emittedWeight = ti.EffectiveMaxWeight > 0m && totalWeight > ti.EffectiveMaxWeight
                    ? ti.EffectiveMaxWeight
                    : totalWeight;
                container = CreatePackedContainerFromTemplate(
                    in ti,
                    summary.ContainerOrientation,
                    emittedWeight,
                    util,
                    remapped);
                return true;
            }

            return false;
        }
        finally
        {
            if (rentedPlacements != null) ArrayPool<PackedItemPlacement>.Shared.Return(rentedPlacements);
            if (rentedSpecs != null) ArrayPool<PackingItemSpec>.Shared.Return(rentedSpecs);
        }
    }

    private static int PackMultipleContainersAutoBest(
        Span<ItemGroup> groups,
        OrigRun[]? runs,
        int runCount,
        int remainingTotalUnits,
        ReadOnlySpan<TemplateInfo> sortedTemplates,
        MultiContainerOptions options,
        int multiBudget,
        List<PackedContainer> containers)
    {
        int groupCount = groups.Length;
        ItemGroup[]? volInputGroups = null;
        ItemGroup[]? volWeightGroups = null;
        ItemGroup[]? domGroups = null;
        ItemGroup[]? trialGroups = null;
        OrigRun[]? trialRuns = null;
        ItemGroup[]? bestGroups = null;
        OrigRun[]? bestRuns = null;

        try
        {
            ReadOnlySpan<MultiContainerOrderingStrategy> candidates = stackalloc MultiContainerOrderingStrategy[]
            {
                MultiContainerOrderingStrategy.VolumeThenInputOrder,
                MultiContainerOrderingStrategy.VolumeThenWeightDescending,
                MultiContainerOrderingStrategy.DominantResourceDescending
            };

            volInputGroups = ArrayPool<ItemGroup>.Shared.Rent(groupCount);
            volWeightGroups = ArrayPool<ItemGroup>.Shared.Rent(groupCount);
            domGroups = ArrayPool<ItemGroup>.Shared.Rent(groupCount);
            trialGroups = ArrayPool<ItemGroup>.Shared.Rent(groupCount);
            bestGroups = ArrayPool<ItemGroup>.Shared.Rent(groupCount);
            if (runs != null && runCount > 0)
            {
                trialRuns = ArrayPool<OrigRun>.Shared.Rent(runCount);
                bestRuns = ArrayPool<OrigRun>.Shared.Rent(runCount);
            }

            // Build all three candidate orderings once to skip duplicate permutations cleanly.
            groups.CopyTo(volInputGroups.AsSpan(0, groupCount));
            SortGroupsDescendingByVolume(volInputGroups.AsSpan(0, groupCount));

            groups.CopyTo(volWeightGroups.AsSpan(0, groupCount));
            SortGroupsVolumeThenWeightDesc(volWeightGroups.AsSpan(0, groupCount));

            groups.CopyTo(domGroups.AsSpan(0, groupCount));
            SortGroupsDominantResourceDesc(domGroups.AsSpan(0, groupCount), sortedTemplates);

            bool hasBest = false;
            int bestRemainingUnits = int.MaxValue;
            int bestContainerCount = int.MaxValue;
            BigInteger bestShippingVolume = BigInteger.Zero;
            List<PackedContainer>? bestContainers = null;

            for (int c = 0; c < candidates.Length; c++)
            {
                var strategy = candidates[c];
                ItemGroup[] orderedBuf = c switch
                {
                    0 => volInputGroups,
                    1 => volWeightGroups,
                    _ => domGroups
                };

                // Skip duplicate orderings already evaluated.
                if (c == 1 && AreGroupOrderingsEqual(volInputGroups, volWeightGroups, groupCount))
                {
                    continue;
                }
                if (c == 2 && (AreGroupOrderingsEqual(volInputGroups, domGroups, groupCount)
                    || AreGroupOrderingsEqual(volWeightGroups, domGroups, groupCount)))
                {
                    continue;
                }

                orderedBuf.AsSpan(0, groupCount).CopyTo(trialGroups.AsSpan(0, groupCount));
                if (runs != null && runCount > 0)
                {
                    Array.Copy(runs, 0, trialRuns!, 0, runCount);
                }

                var trialContainers = new List<PackedContainer>();
                int trialRemaining = PackMultipleContainersGrouped(
                    trialGroups.AsSpan(0, groupCount),
                    trialRuns,
                    remainingTotalUnits,
                    sortedTemplates,
                    options,
                    multiBudget,
                    trialContainers,
                    strategy,
                    isPreSorted: true);

                int trialCount = trialContainers.Count;
                BigInteger trialShippingVolume = BigInteger.Zero;
                bool isBetter = false;

                if (!hasBest)
                {
                    isBetter = true;
                }
                else if (trialRemaining < bestRemainingUnits)
                {
                    // Covers both IsSuccessful (0 < >0) and fewer UnpackedItems.
                    isBetter = true;
                }
                else if (trialRemaining == bestRemainingUnits)
                {
                    if (trialCount < bestContainerCount)
                    {
                        isBetter = true;
                    }
                    else if (trialCount == bestContainerCount)
                    {
                        trialShippingVolume = ComputeTotalShippingVolumeExact(trialContainers);
                        if (bestShippingVolume == BigInteger.Zero && bestContainers != null && bestContainers.Count > 0)
                        {
                            bestShippingVolume = ComputeTotalShippingVolumeExact(bestContainers);
                        }
                        if (trialShippingVolume < bestShippingVolume)
                        {
                            isBetter = true;
                        }
                    }
                }

                if (isBetter)
                {
                    hasBest = true;
                    bestRemainingUnits = trialRemaining;
                    bestContainerCount = trialCount;
                    bestShippingVolume = trialShippingVolume;
                    bestContainers = trialContainers;
                    trialGroups.AsSpan(0, groupCount).CopyTo(bestGroups.AsSpan(0, groupCount));
                    if (runs != null && runCount > 0)
                    {
                        Array.Copy(trialRuns!, 0, bestRuns!, 0, runCount);
                    }
                }
            }

            if (bestContainers != null)
            {
                containers.AddRange(bestContainers);
                bestGroups.AsSpan(0, groupCount).CopyTo(groups);
                if (runs != null && runCount > 0)
                {
                    Array.Copy(bestRuns!, 0, runs, 0, runCount);
                }
                return bestRemainingUnits;
            }

            return remainingTotalUnits;
        }
        finally
        {
            if (bestRuns != null) ArrayPool<OrigRun>.Shared.Return(bestRuns);
            if (trialRuns != null) ArrayPool<OrigRun>.Shared.Return(trialRuns);
            if (bestGroups != null) ArrayPool<ItemGroup>.Shared.Return(bestGroups, clearArray: true);
            if (trialGroups != null) ArrayPool<ItemGroup>.Shared.Return(trialGroups, clearArray: true);
            if (domGroups != null) ArrayPool<ItemGroup>.Shared.Return(domGroups, clearArray: true);
            if (volWeightGroups != null) ArrayPool<ItemGroup>.Shared.Return(volWeightGroups, clearArray: true);
            if (volInputGroups != null) ArrayPool<ItemGroup>.Shared.Return(volInputGroups, clearArray: true);
        }
    }

    private static int PackMultipleContainersGrouped(
        Span<ItemGroup> groups,
        OrigRun[]? runs,
        int remainingTotalUnits,
        ReadOnlySpan<TemplateInfo> sortedTemplates,
        MultiContainerOptions options,
        int multiBudget,
        List<PackedContainer> containers,
        MultiContainerOrderingStrategy orderingStrategy = MultiContainerOrderingStrategy.VolumeThenInputOrder,
        bool isPreSorted = false)
    {
        int startContainerCount = containers.Count;
        int maxTotalContainers = startContainerCount + multiBudget;
        int groupCount = groups.Length;
        bool isVolumeDescending = orderingStrategy != MultiContainerOrderingStrategy.DominantResourceDescending;
        if (!isPreSorted)
        {
            SortGroupsForStrategy(groups, sortedTemplates, orderingStrategy);
        }

        int initialLimit = Math.Max(1, options.InitialCandidateLimit);
        int maxAdaptive = Math.Max(initialLimit, options.MaxAdaptiveCandidateLimit);
        int bufferSize = Math.Min(remainingTotalUnits, maxAdaptive);

        int templateCount = sortedTemplates.Length;
        TemplateEval[]? rentedEvals = null;
        PackingItemSpec[]? candSpecsBuf = null;
        PackingItemSpec[]? baseCandSpecsBuf = null;
        PackingItemSpec[]? trimmedSpecsBuf = null;
        WeightCountEntry[]? baseWeightSorted = null;
        WeightCountEntry[]? tempWeightSorted = null;
        int[]? trimmedGroupMap = null;
        PackedItemPlacement[]? placementsBuf = null;
        PackedItemPlacement[]? sPlacementsBuf = null;
        PackedItemPlacement[]? bestPlacementsBuf = null;
        int[]? bestGroupIdxBuf = null;
        int[]? tempKeptPosBuf = null;
        TrimEntry[]? trimEntriesBuf = null;

        try
        {
            candSpecsBuf = ArrayPool<PackingItemSpec>.Shared.Rent(groupCount);
            baseCandSpecsBuf = ArrayPool<PackingItemSpec>.Shared.Rent(groupCount);
            trimmedSpecsBuf = ArrayPool<PackingItemSpec>.Shared.Rent(groupCount);
            baseWeightSorted = ArrayPool<WeightCountEntry>.Shared.Rent(groupCount);
            tempWeightSorted = ArrayPool<WeightCountEntry>.Shared.Rent(groupCount);
            trimmedGroupMap = ArrayPool<int>.Shared.Rent(groupCount);
            placementsBuf = ArrayPool<PackedItemPlacement>.Shared.Rent(bufferSize);
            sPlacementsBuf = ArrayPool<PackedItemPlacement>.Shared.Rent(bufferSize);
            bestPlacementsBuf = ArrayPool<PackedItemPlacement>.Shared.Rent(bufferSize);
            bestGroupIdxBuf = ArrayPool<int>.Shared.Rent(bufferSize);
            tempKeptPosBuf = ArrayPool<int>.Shared.Rent(bufferSize);
            trimEntriesBuf = ArrayPool<TrimEntry>.Shared.Rent(bufferSize);

            Span<TemplateEval> evals = templateCount <= 64
                ? stackalloc TemplateEval[templateCount]
                : (rentedEvals = ArrayPool<TemplateEval>.Shared.Rent(templateCount)).AsSpan(0, templateCount);

            // Reserve approximate container list capacity upfront to avoid repeated doubling (e.g. Scaling 300)
            decimal totalPackableWeight = 0m;
            decimal totalPackableVol = 0m;
            for (int g = 0; g < groupCount; g++)
            {
                totalPackableWeight = SaturatingAddMulDecimal(totalPackableWeight, groups[g].Weight, groups[g].RemainingCount);
                totalPackableVol = SaturatingAddMulDecimal(totalPackableVol, groups[g].Volume, groups[g].RemainingCount);
            }
            decimal maxTemplateVol = sortedTemplates[templateCount - 1].Volume;
            decimal maxTemplateWeight = 0m;
            bool allTemplatesWeighted = true;
            for (int t = 0; t < templateCount; t++)
            {
                decimal effW = sortedTemplates[t].EffectiveMaxWeight;
                if (effW <= 0m)
                {
                    allTemplatesWeighted = false;
                    break;
                }
                if (effW > maxTemplateWeight) maxTemplateWeight = effW;
            }
            int estByVol = maxTemplateVol > 0m ? Math.Min(multiBudget, SafeCap(totalPackableVol, maxTemplateVol, multiBudget) + 1) : 1;
            int estByWeight = (allTemplatesWeighted && maxTemplateWeight > 0m)
                ? Math.Min(multiBudget, SafeCap(totalPackableWeight, maxTemplateWeight, multiBudget) + 1)
                : 1;
            int estContainers = Math.Min(multiBudget, Math.Max(estByVol, estByWeight));
            if (estContainers > 4)
            {
                containers.EnsureCapacity(startContainerCount + estContainers);
            }

            Span<ItemOrientations> weightOrients = stackalloc ItemOrientations[6];

            while (remainingTotalUnits > 0 && containers.Count < maxTotalContainers)
            {
                decimal maxA = 0m, maxB = 0m, maxC = 0m;
                bool allRemainingFree = true;
                int activeGroupCount = 0;

                for (int g = 0; g < groupCount; g++)
                {
                    ref readonly var grp = ref groups[g];
                    if (grp.RemainingCount <= 0)
                    {
                        continue;
                    }

                    activeGroupCount++;
                    if (grp.SortedA > maxA) maxA = grp.SortedA;
                    if (grp.SortedB > maxB) maxB = grp.SortedB;
                    if (grp.SortedC > maxC) maxC = grp.SortedC;
                    if (grp.AllowedOrientations != ItemOrientations.All)
                    {
                        allRemainingFree = false;
                    }
                }

                if (activeGroupCount == 0)
                {
                    break;
                }

                int passCount = remainingTotalUnits > initialLimit && maxAdaptive > initialLimit ? 2 : 1;
                int bestTemplateIdx = -1;
                ItemOrientations bestContainerOrientation = ItemOrientations.Fixed;
                int bestPackedCount = 0;
                int winningCandLimit = 0;
                decimal bestUtilization = 0m;
                decimal bestWeight = 0m;
                bool hasBestPlacements = false;

                for (int pass = 0; pass < passCount; pass++)
                {
                    int candLimit = pass == 0
                        ? Math.Min(remainingTotalUnits, initialLimit)
                        : Math.Min(remainingTotalUnits, maxAdaptive);

                    // Precompute base grouped slice (first candLimit units in descending volume order)
                    int baseGroupCount = 0;
                    int baseUnits = 0;
                    for (int g = 0; g < groupCount && baseUnits < candLimit; g++)
                    {
                        ref readonly var grp = ref groups[g];
                        if (grp.RemainingCount <= 0)
                        {
                            continue;
                        }

                        int take = Math.Min(grp.RemainingCount, candLimit - baseUnits);
                        baseCandSpecsBuf[baseGroupCount] = new PackingItemSpec(g, grp.Dim1, grp.Dim2, grp.Dim3, take, grp.AllowedOrientations);
                        baseWeightSorted[baseGroupCount] = new WeightCountEntry { Weight = grp.Weight, Count = take };
                        baseGroupCount++;
                        baseUnits += take;
                    }
                    SortWeightEntriesAscending(baseWeightSorted.AsSpan(0, baseGroupCount));

                    // Pre-score template upper bounds and probe in (UpperCount DESC, TemplateIdx ASC) order
                    // so high-capacity templates prune low-capacity templates (e.g. S1..M1 in Scaling 300 & S1..M2 in Mixed 170).
                    int evalCount = 0;
                    for (int t = 0; t < templateCount; t++)
                    {
                        ref readonly var ti = ref sortedTemplates[t];
                        bool usedBaseSlice;
                        if (allRemainingFree)
                        {
                            usedBaseSlice = maxA <= ti.SortedA && maxB <= ti.SortedB && maxC <= ti.SortedC;
                        }
                        else
                        {
                            usedBaseSlice = true;
                            for (int i = 0; i < baseGroupCount; i++)
                            {
                                ref readonly var grp = ref groups[baseCandSpecsBuf[i].Id];
                                if (!FitsTemplateDimensions(in grp, in ti))
                                {
                                    usedBaseSlice = false;
                                    break;
                                }
                            }
                        }

                        decimal templateVolLimit = SaturatingTriple(ti.Volume);
                        PackingItemSpec[] activeSpecsArr = candSpecsBuf;
                        int candGroupCount;
                        int candUnits;

                        BuildCandidateSlice(
                            groups,
                            baseCandSpecsBuf,
                            baseGroupCount,
                            usedBaseSlice,
                            candLimit,
                            in ti,
                            templateVolLimit,
                            candSpecsBuf,
                            out candGroupCount,
                            out candUnits);

                        if (candUnits == 0)
                        {
                            continue;
                        }

                        int maxByVol = ComputeMaxByVol(groups, activeSpecsArr, candGroupCount, candUnits, in ti, isVolumeDescending);
                        if (maxByVol == 0)
                        {
                            continue;
                        }

                        int maxByWeight = candUnits;
                        bool needsWeightCheck = false;
                        if (ti.EffectiveMaxWeight > 0m)
                        {
                            if (!ComputeWeightBounds(
                                groups,
                                activeSpecsArr,
                                candGroupCount,
                                candUnits,
                                maxByVol,
                                usedBaseSlice && candUnits == baseUnits,
                                baseWeightSorted.AsSpan(0, baseGroupCount),
                                tempWeightSorted,
                                ti.EffectiveMaxWeight,
                                out maxByWeight,
                                out needsWeightCheck))
                            {
                                continue;
                            }
                        }

                        int upperCount = Math.Min(maxByVol, maxByWeight);
                        evals[evalCount++] = new TemplateEval
                        {
                            TemplateIdx = t,
                            UpperCount = upperCount,
                            MaxByWeight = maxByWeight,
                            UsedBaseSlice = usedBaseSlice,
                            NeedsWeightCheck = needsWeightCheck
                        };
                    }

                    SortTemplateEvals(evals.Slice(0, evalCount));

                    for (int ei = 0; ei < evalCount; ei++)
                    {
                        ref readonly var eval = ref evals[ei];
                        int upperCount = eval.UpperCount;
                        if (upperCount < bestPackedCount)
                        {
                            break;
                        }

                        int t = eval.TemplateIdx;
                        ref readonly var ti = ref sortedTemplates[t];

                        // Skip templates that cannot beat a complete pack of all remaining items
                        if (bestTemplateIdx >= 0 && bestPackedCount == remainingTotalUnits && ti.Volume >= sortedTemplates[bestTemplateIdx].Volume)
                        {
                            continue;
                        }

                        decimal templateVolLimit = SaturatingTriple(ti.Volume);
                        BuildCandidateSlice(
                            groups,
                            baseCandSpecsBuf,
                            baseGroupCount,
                            eval.UsedBaseSlice,
                            candLimit,
                            in ti,
                            templateVolLimit,
                            candSpecsBuf,
                            out int candGroupCount,
                            out int candUnits);

                        if (candUnits == 0)
                        {
                            continue;
                        }

                        bool canDownsizeTrimmed = eval.NeedsWeightCheck
                            && options.DownsizeWeightTrimmedContainers
                            && t > 0
                            && candUnits > bestPackedCount;

                        if (upperCount == bestPackedCount && bestPackedCount > 0 && !canDownsizeTrimmed)
                        {
                            // Max possible packed volume with upperCount items (largest upperCount candidates)
                            decimal topVol = SumLargestVolume(groups, candSpecsBuf, candGroupCount, upperCount, isVolumeDescending);
                            decimal upperUtil = ComputeUtilizationPercentCapped(topVol, ti.Volume);
                            if (upperUtil <= bestUtilization + 0.01m)
                            {
                                continue;
                            }
                        }

                        decimal minRequiredVol = 0m;
                        if (bestPackedCount > 0)
                        {
                            if (upperCount == bestPackedCount)
                            {
                                decimal frac = (bestUtilization + 0.01m) / 100m;
                                decimal rawMin = frac >= 1m ? ti.Volume : frac * ti.Volume;
                                minRequiredVol = rawMin > 0m ? decimal.Floor(rawMin) : 0m;
                                if (canDownsizeTrimmed)
                                {
                                    decimal trimFloor = SumSmallestVolume(groups, candSpecsBuf, candGroupCount, bestPackedCount + 1, isVolumeDescending);
                                    if (trimFloor < minRequiredVol)
                                    {
                                        minRequiredVol = trimFloor;
                                    }
                                }
                            }
                            else
                            {
                                decimal topBestVol = SumLargestVolume(groups, candSpecsBuf, candGroupCount, bestPackedCount, isVolumeDescending);
                                decimal maxUtilAtBestCount = ComputeUtilizationPercentCapped(topBestVol, ti.Volume);
                                if (maxUtilAtBestCount <= bestUtilization + 0.01m)
                                {
                                    minRequiredVol = SumSmallestVolume(groups, candSpecsBuf, candGroupCount, bestPackedCount + 1, isVolumeDescending);
                                }
                            }
                        }

                        int maxByWeight = eval.MaxByWeight;
                        bool needsWeightCheck = eval.NeedsWeightCheck;
                        var activeSpecsArr = candSpecsBuf;
                        var cSpec = new PackingContainerSpec(ti.Template.Id, ti.Template.Length, ti.Template.Width, ti.Template.Height, ti.Template.AllowedOrientations);

                        // Fast path for homogeneous single-group candidate (e.g. Scaling 300):
                        // cap directly to maxByWeight so analytical grid hits immediately without trim/downsize.
                        if (candGroupCount == 1)
                        {
                            int singleGIdx = activeSpecsArr[0].Id;
                            ref readonly var sg = ref groups[singleGIdx];
                            int originalQty = activeSpecsArr[0].Quantity;
                            int targetQty = needsWeightCheck ? Math.Min(originalQty, maxByWeight) : originalQty;
                            var cappedSpec = activeSpecsArr[0] with { Quantity = targetQty };

                            int singleWritten;
                            var singleSummary = minRequiredVol > 0m
                                ? FastEbAfitPacker.PackWithMinVolume(
                                    in cSpec,
                                    MemoryMarshal.CreateReadOnlySpan(ref cappedSpec, 1),
                                    placementsBuf.AsSpan(0, targetQty),
                                    minRequiredVol,
                                    out singleWritten)
                                : FastEbAfitPacker.Pack(
                                    in cSpec,
                                    MemoryMarshal.CreateReadOnlySpan(ref cappedSpec, 1),
                                    placementsBuf.AsSpan(0, targetQty),
                                    out singleWritten);

                            if (singleWritten > 0)
                            {
                                bool highPrecSingle = NeedsExactDecimalWeight(sg.Weight) || NeedsExactDecimalWeight(ti.EffectiveMaxWeight);
                                bool withinWeight = ti.EffectiveMaxWeight <= 0m
                                    || (highPrecSingle
                                        ? ExactDecimalMulAtMost(sg.Weight, singleWritten, ti.EffectiveMaxWeight)
                                        : CanAddMulWithin(0m, sg.Weight, singleWritten, ti.EffectiveMaxWeight, out _));
                                if (withinWeight)
                                {
                                    decimal sw = SaturatingAddMulDecimal(0m, sg.Weight, singleWritten);
                                    if (ti.EffectiveMaxWeight > 0m && sw > ti.EffectiveMaxWeight)
                                    {
                                        sw = ti.EffectiveMaxWeight;
                                    }
                                    decimal util = ti.Volume > 0m ? (singleSummary.PackedVolume / ti.Volume) * 100m : 0m;
                                    if (singleWritten > bestPackedCount || (singleWritten == bestPackedCount && util > bestUtilization + 0.01m))
                                    {
                                        bestTemplateIdx = t;
                                        bestContainerOrientation = singleSummary.ContainerOrientation;
                                        bestPackedCount = singleWritten;
                                        winningCandLimit = candLimit;
                                        bestUtilization = util;
                                        bestWeight = sw;
                                        Array.Copy(placementsBuf, 0, bestPlacementsBuf, 0, singleWritten);
                                        bestGroupIdxBuf.AsSpan(0, singleWritten).Fill(singleGIdx);
                                        hasBestPlacements = true;
                                    }
                                }
                            }

                            // Fallback only if capped pack fell short of maxByWeight and uncapped qty could theoretically pack more before trim
                            if (!needsWeightCheck || singleWritten >= maxByWeight || originalQty <= maxByWeight)
                            {
                                continue;
                            }
                        }

                        var candSpan = activeSpecsArr.AsSpan(0, candGroupCount);

                        if (!needsWeightCheck)
                        {
                            var summary = minRequiredVol > 0m
                                ? FastEbAfitPacker.PackCountOnlyWithMinVolume(in cSpec, candSpan, minRequiredVol)
                                : FastEbAfitPacker.PackCountOnly(in cSpec, candSpan);
                            if (summary.PackedCount == 0)
                            {
                                continue;
                            }

                            decimal util = ti.Volume > 0m ? (summary.PackedVolume / ti.Volume) * 100m : 0m;
                            bool better = summary.PackedCount > bestPackedCount
                                || (summary.PackedCount == bestPackedCount && util > bestUtilization + 0.01m);

                            if (better)
                            {
                                bestTemplateIdx = t;
                                bestContainerOrientation = summary.ContainerOrientation;
                                bestPackedCount = summary.PackedCount;
                                winningCandLimit = candLimit;
                                bestUtilization = util;
                                hasBestPlacements = false;
                            }
                        }
                        else
                        {
                            // When a template permits multiple orientations under a weight cap, evaluate each distinct
                            // container orientation independently so a higher-volume overweight orientation cannot hide
                            // a feasible weight-compliant orientation (e.g., Fixed vs Yaw).
                            int weightOrientCount;
                            ItemOrientations tmplNormOrient = OrientationMath.Normalize(ti.Template.AllowedOrientations);
                            if (tmplNormOrient == ItemOrientations.Fixed)
                            {
                                weightOrients[0] = ItemOrientations.Fixed;
                                weightOrientCount = 1;
                            }
                            else
                            {
                                bool allCandYawSym = true;
                                for (int i = 0; i < candGroupCount; i++)
                                {
                                    if (!OrientationMath.IsHorizontalYawSymmetric(candSpan[i].AllowedOrientations))
                                    {
                                        allCandYawSym = false;
                                        break;
                                    }
                                }
                                weightOrientCount = OrientationMath.GetDistinctContainerOrientations(
                                    ti.Template.Length,
                                    ti.Template.Width,
                                    ti.Template.Height,
                                    tmplNormOrient,
                                    allCandYawSym,
                                    weightOrients);
                                if (weightOrientCount == 0)
                                {
                                    continue;
                                }
                            }

                            for (int wo = 0; wo < weightOrientCount; wo++)
                            {
                                ItemOrientations curOrient = weightOrients[wo];
                                PackingContainerSpec evalSpec;
                                if (weightOrientCount == 1 && tmplNormOrient == ItemOrientations.Fixed)
                                {
                                    evalSpec = cSpec;
                                }
                                else
                                {
                                    OrientationMath.GetEffectiveContainerDimensions(
                                        ti.Template.Length,
                                        ti.Template.Width,
                                        ti.Template.Height,
                                        curOrient,
                                        out decimal effL,
                                        out decimal effW,
                                        out decimal effH);
                                    evalSpec = new PackingContainerSpec(ti.Template.Id, effL, effW, effH, ItemOrientations.Fixed);
                                }

                                int written;
                                var summary = minRequiredVol > 0m
                                    ? FastEbAfitPacker.PackWithMinVolume(in evalSpec, candSpan, placementsBuf.AsSpan(0, candUnits), minRequiredVol, out written)
                                    : FastEbAfitPacker.Pack(in evalSpec, candSpan, placementsBuf.AsSpan(0, candUnits), out written);
                                if (written == 0)
                                {
                                    continue;
                                }

                                ItemOrientations chosenOrient = weightOrientCount == 1 && tmplNormOrient == ItemOrientations.Fixed
                                    ? summary.ContainerOrientation
                                    : curOrient;

                                decimal sumWeight = 0m;
                                bool sumOverflowed = false;
                                bool anyHighPrecPlaced = NeedsExactDecimalWeight(ti.EffectiveMaxWeight);
                                for (int i = 0; i < written; i++)
                                {
                                    decimal w = groups[placementsBuf[i].Id].Weight;
                                    if (NeedsExactDecimalWeight(w)) anyHighPrecPlaced = true;
                                    if (w > decimal.MaxValue - sumWeight)
                                    {
                                        sumOverflowed = true;
                                        sumWeight = decimal.MaxValue;
                                    }
                                    else
                                    {
                                        sumWeight += w;
                                    }
                                }

                                bool withinCap = !sumOverflowed
                                    && (anyHighPrecPlaced
                                        ? IsPlacementsWeightWithinCapExact(placementsBuf, written, groups, ti.EffectiveMaxWeight)
                                        : sumWeight <= ti.EffectiveMaxWeight);

                                if (withinCap)
                                {
                                    if (sumWeight > ti.EffectiveMaxWeight)
                                    {
                                        sumWeight = ti.EffectiveMaxWeight;
                                    }
                                    decimal util = ti.Volume > 0m ? (summary.PackedVolume / ti.Volume) * 100m : 0m;
                                    bool better = written > bestPackedCount
                                        || (written == bestPackedCount && util > bestUtilization + 0.01m);

                                    if (better)
                                    {
                                        bestTemplateIdx = t;
                                        bestContainerOrientation = chosenOrient;
                                        bestPackedCount = written;
                                        bestUtilization = util;
                                        bestWeight = sumWeight;
                                        Array.Copy(placementsBuf, 0, bestPlacementsBuf, 0, written);
                                        for (int i = 0; i < written; i++)
                                        {
                                            bestGroupIdxBuf[i] = placementsBuf[i].Id;
                                        }
                                        hasBestPlacements = true;
                                    }
                                }
                                else
                                {
                                    // Trim heaviest items greedily until weight <= EffectiveMaxWeight (zero-alloc deterministic sort)
                                    for (int i = 0; i < written; i++)
                                    {
                                        trimEntriesBuf[i] = new TrimEntry(groups[placementsBuf[i].Id].Weight, i);
                                    }
                                    trimEntriesBuf.AsSpan(0, written).Sort();

                                    int keptCount = 0;
                                    decimal keptWeight = 0m;
                                    decimal keptVol = 0m;
                                    decimal trimMaxA = 0m, trimMaxB = 0m, trimMaxC = 0m;
                                    bool trimAllFree = true;

                                    for (int k = 0; k < written; k++)
                                    {
                                        int pos = trimEntriesBuf[k].Pos;
                                        ref readonly var grp = ref groups[placementsBuf[pos].Id];
                                        bool fitsTrimWeight = anyHighPrecPlaced
                                            ? IsCandidateTrimWeightWithinCapExact(tempKeptPosBuf, keptCount, placementsBuf, grp.Weight, groups, ti.EffectiveMaxWeight)
                                            : grp.Weight <= ti.EffectiveMaxWeight - keptWeight;
                                        if (fitsTrimWeight)
                                        {
                                            tempKeptPosBuf[keptCount++] = pos;
                                            keptWeight = SaturatingAddMulDecimal(keptWeight, grp.Weight, 1);
                                            if (keptWeight > ti.EffectiveMaxWeight) keptWeight = ti.EffectiveMaxWeight;
                                            keptVol += grp.Volume;
                                            if (grp.SortedA > trimMaxA) trimMaxA = grp.SortedA;
                                            if (grp.SortedB > trimMaxB) trimMaxB = grp.SortedB;
                                            if (grp.SortedC > trimMaxC) trimMaxC = grp.SortedC;
                                            if (grp.AllowedOrientations != ItemOrientations.All)
                                            {
                                                trimAllFree = false;
                                            }
                                        }
                                    }

                                    if (keptCount == 0 || keptCount < bestPackedCount)
                                    {
                                        continue;
                                    }

                                    decimal chosenUtil = ti.Volume > 0m ? (keptVol / ti.Volume) * 100m : 0m;
                                    bool downsized = false;

                                    if (options.DownsizeWeightTrimmedContainers && keptCount < written)
                                    {
                                        decimal minBeatUtil = (keptCount == bestPackedCount && bestPackedCount > 0)
                                            ? bestUtilization + 0.01m
                                            : -1m;

                                        // Build grouped trimmed specs once (only if at least one smaller template is eligible)
                                        bool anySmallerEligible = false;
                                        for (int s = 0; s < t; s++)
                                        {
                                            ref readonly var smallTi = ref sortedTemplates[s];
                                            if (smallTi.Volume >= ti.Volume || smallTi.Volume < keptVol) continue;
                                            if (minBeatUtil >= 0m && smallTi.Volume > 0m && (keptVol / smallTi.Volume) * 100m <= minBeatUtil) break;
                                            if (smallTi.EffectiveMaxWeight > 0m
                                                && (keptWeight > smallTi.EffectiveMaxWeight
                                                    || ((anyHighPrecPlaced || NeedsExactDecimalWeight(smallTi.EffectiveMaxWeight))
                                                        && !IsCandidateTrimWeightWithinCapExact(tempKeptPosBuf, keptCount, placementsBuf, 0m, groups, smallTi.EffectiveMaxWeight))))
                                            {
                                                continue;
                                            }
                                            if (trimMaxA > smallTi.SortedA || trimMaxB > smallTi.SortedB || trimMaxC > smallTi.SortedC) continue;
                                            anySmallerEligible = true;
                                            break;
                                        }

                                        if (anySmallerEligible)
                                        {
                                            trimmedGroupMap.AsSpan(0, groupCount).Fill(-1);
                                            int trimmedSpecCount = 0;
                                            for (int i = 0; i < keptCount; i++)
                                            {
                                                int gIdx = placementsBuf[tempKeptPosBuf[i]].Id;
                                                int slot = trimmedGroupMap[gIdx];
                                                if (slot >= 0)
                                                {
                                                    trimmedSpecsBuf[slot] = trimmedSpecsBuf[slot] with { Quantity = trimmedSpecsBuf[slot].Quantity + 1 };
                                                }
                                                else
                                                {
                                                    ref readonly var grp = ref groups[gIdx];
                                                    trimmedGroupMap[gIdx] = trimmedSpecCount;
                                                    trimmedSpecsBuf[trimmedSpecCount++] = new PackingItemSpec(gIdx, grp.Dim1, grp.Dim2, grp.Dim3, 1, grp.AllowedOrientations);
                                                }
                                            }

                                            ReadOnlySpan<PackingItemSpec> trimmedSpan = trimmedSpecsBuf.AsSpan(0, trimmedSpecCount);

                                            for (int s = 0; s < t; s++)
                                            {
                                                ref readonly var smallTi = ref sortedTemplates[s];
                                                if (smallTi.Volume >= ti.Volume || smallTi.Volume < keptVol)
                                                {
                                                    continue;
                                                }
                                                if (minBeatUtil >= 0m && smallTi.Volume > 0m && (keptVol / smallTi.Volume) * 100m <= minBeatUtil)
                                                {
                                                    break;
                                                }
                                                if (smallTi.EffectiveMaxWeight > 0m
                                                    && (keptWeight > smallTi.EffectiveMaxWeight
                                                        || ((anyHighPrecPlaced || NeedsExactDecimalWeight(smallTi.EffectiveMaxWeight))
                                                            && !IsCandidateTrimWeightWithinCapExact(tempKeptPosBuf, keptCount, placementsBuf, 0m, groups, smallTi.EffectiveMaxWeight))))
                                                {
                                                    continue;
                                                }
                                                if (trimMaxA > smallTi.SortedA || trimMaxB > smallTi.SortedB || trimMaxC > smallTi.SortedC)
                                                {
                                                    continue;
                                                }

                                                if (!trimAllFree)
                                                {
                                                    bool allFitSmall = true;
                                                    for (int i = 0; i < trimmedSpecCount; i++)
                                                    {
                                                        ref readonly var grp = ref groups[trimmedSpan[i].Id];
                                                        if (grp.AllowedOrientations != ItemOrientations.All && !FitsTemplateDimensions(in grp, in smallTi))
                                                        {
                                                            allFitSmall = false;
                                                            break;
                                                        }
                                                    }
                                                    if (!allFitSmall)
                                                    {
                                                        continue;
                                                    }
                                                }

                                                var sSpec = new PackingContainerSpec(smallTi.Template.Id, smallTi.Template.Length, smallTi.Template.Width, smallTi.Template.Height, smallTi.Template.AllowedOrientations);
                                                var sSummary = FastEbAfitPacker.PackCompleteOnly(in sSpec, trimmedSpan, sPlacementsBuf.AsSpan(0, keptCount), out int sWritten);
                                                if (sWritten == keptCount)
                                                {
                                                    decimal downsizedUtil = smallTi.Volume > 0m ? (keptVol / smallTi.Volume) * 100m : 0m;
                                                    downsized = true;
                                                    if (keptCount > bestPackedCount || (keptCount == bestPackedCount && downsizedUtil > bestUtilization + 0.01m))
                                                    {
                                                        bestTemplateIdx = s;
                                                        bestContainerOrientation = sSummary.ContainerOrientation;
                                                        bestPackedCount = keptCount;
                                                        bestUtilization = downsizedUtil;
                                                        bestWeight = keptWeight;
                                                        Array.Copy(sPlacementsBuf, 0, bestPlacementsBuf, 0, keptCount);
                                                        for (int i = 0; i < keptCount; i++)
                                                        {
                                                            bestGroupIdxBuf[i] = sPlacementsBuf[i].Id;
                                                        }
                                                        hasBestPlacements = true;
                                                    }
                                                    break;
                                                }
                                            }
                                        }
                                    }

                                    if (!downsized)
                                    {
                                        bool isBetter = keptCount > bestPackedCount
                                            || (keptCount == bestPackedCount && chosenUtil > bestUtilization + 0.01m);

                                        if (isBetter)
                                        {
                                            bestTemplateIdx = t;
                                            bestContainerOrientation = chosenOrient;
                                            bestPackedCount = keptCount;
                                            bestUtilization = chosenUtil;
                                            bestWeight = keptWeight;
                                            for (int i = 0; i < keptCount; i++)
                                            {
                                                var p = placementsBuf[tempKeptPosBuf[i]];
                                                bestPlacementsBuf[i] = p;
                                                bestGroupIdxBuf[i] = p.Id;
                                            }
                                            hasBestPlacements = true;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    if (bestTemplateIdx >= 0)
                    {
                        break;
                    }
                }

                if (bestTemplateIdx < 0 || bestPackedCount == 0)
                {
                    break;
                }

                ref readonly var winTi = ref sortedTemplates[bestTemplateIdx];
                if (!hasBestPlacements)
                {
                    // Materialize winner now via Pack (reusing BuildCandidateSlice)
                    decimal templateVolLimit = SaturatingTriple(winTi.Volume);
                    int candLimit = Math.Min(remainingTotalUnits, winningCandLimit);
                    BuildCandidateSlice(
                        groups,
                        baseCandSpecsBuf,
                        baseGroupCount: 0,
                        usedBaseSlice: false,
                        candLimit,
                        in winTi,
                        templateVolLimit,
                        candSpecsBuf,
                        out int candGroupCount,
                        out int candUnits);

                    var winSpec = new PackingContainerSpec(winTi.Template.Id, winTi.Template.Length, winTi.Template.Width, winTi.Template.Height, winTi.Template.AllowedOrientations);
                    var winSummary = FastEbAfitPacker.Pack(in winSpec, candSpecsBuf.AsSpan(0, candGroupCount), bestPlacementsBuf.AsSpan(0, candUnits), out int written);
                    bestContainerOrientation = winSummary.ContainerOrientation;
                    bestWeight = 0m;
                    bool winOverflowed = false;
                    decimal winVol = 0m;
                    bool anyHighPrecWin = NeedsExactDecimalWeight(winTi.EffectiveMaxWeight);
                    for (int i = 0; i < written; i++)
                    {
                        int gIdx = bestPlacementsBuf[i].Id;
                        bestGroupIdxBuf[i] = gIdx;
                        decimal w = groups[gIdx].Weight;
                        if (NeedsExactDecimalWeight(w)) anyHighPrecWin = true;
                        if (w > decimal.MaxValue - bestWeight)
                        {
                            winOverflowed = true;
                            bestWeight = decimal.MaxValue;
                        }
                        else
                        {
                            bestWeight += w;
                        }
                        winVol += groups[gIdx].Volume;
                    }

                    // Unconditional belt-and-suspenders weight enforcement on materialized candidate
                    if (winTi.EffectiveMaxWeight > 0m
                        && (winOverflowed
                            || (anyHighPrecWin
                                ? !IsPlacementsWeightWithinCapExact(bestPlacementsBuf, written, groups, winTi.EffectiveMaxWeight)
                                : bestWeight > winTi.EffectiveMaxWeight)))
                    {
                        for (int i = 0; i < written; i++)
                        {
                            trimEntriesBuf[i] = new TrimEntry(groups[bestPlacementsBuf[i].Id].Weight, i);
                        }
                        trimEntriesBuf.AsSpan(0, written).Sort();

                        int keptCount = 0;
                        decimal keptWeight = 0m;
                        decimal keptVol = 0m;
                        for (int k = 0; k < written; k++)
                        {
                            int pos = trimEntriesBuf[k].Pos;
                            ref readonly var grp = ref groups[bestPlacementsBuf[pos].Id];
                            bool fitsWinTrim = anyHighPrecWin
                                ? IsCandidateTrimWeightWithinCapExact(tempKeptPosBuf, keptCount, bestPlacementsBuf, grp.Weight, groups, winTi.EffectiveMaxWeight)
                                : grp.Weight <= winTi.EffectiveMaxWeight - keptWeight;
                            if (fitsWinTrim)
                            {
                                tempKeptPosBuf[keptCount++] = pos;
                                keptWeight = SaturatingAddMulDecimal(keptWeight, grp.Weight, 1);
                                if (keptWeight > winTi.EffectiveMaxWeight) keptWeight = winTi.EffectiveMaxWeight;
                                keptVol += grp.Volume;
                            }
                        }

                        if (keptCount == 0)
                        {
                            break;
                        }

                        for (int i = 0; i < keptCount; i++)
                        {
                            var p = bestPlacementsBuf[tempKeptPosBuf[i]];
                            placementsBuf[i] = p;
                        }
                        Array.Copy(placementsBuf, 0, bestPlacementsBuf, 0, keptCount);
                        for (int i = 0; i < keptCount; i++)
                        {
                            bestGroupIdxBuf[i] = bestPlacementsBuf[i].Id;
                        }
                        written = keptCount;
                        bestWeight = keptWeight;
                        winVol = keptVol;
                    }

                    bestUtilization = winTi.Volume > 0m ? (winVol / winTi.Volume) * 100m : 0m;
                    bestPackedCount = written;
                }

                var winPlacements = new PackedItemPlacement[bestPackedCount];
                for (int i = 0; i < bestPackedCount; i++)
                {
                    int gIdx = bestGroupIdxBuf[i];
                    int origId = ConsumeOrigId(ref groups[gIdx], runs);
                    winPlacements[i] = bestPlacementsBuf[i] with { Id = origId };
                }
                remainingTotalUnits -= bestPackedCount;

                var winContainer = CreatePackedContainerFromTemplate(
                    in winTi,
                    bestContainerOrientation,
                    bestWeight,
                    bestUtilization,
                    winPlacements);
                containers.Add(winContainer);

                // Identical-tail container reuse (O(1) homogeneity check via remaining active group count)
                int postActiveCount = 0;
                int lastActiveIdx = -1;
                for (int g = 0; g < groupCount; g++)
                {
                    if (groups[g].RemainingCount > 0)
                    {
                        postActiveCount++;
                        lastActiveIdx = g;
                        if (postActiveCount > 1) break;
                    }
                }

                if (postActiveCount == 1)
                {
                    ref var lastGrp = ref groups[lastActiveIdx];
                    if (lastGrp.RemainingCount >= bestPackedCount)
                    {
                        bool allSameGroup = true;
                        for (int i = 0; i < bestPackedCount; i++)
                        {
                            if (bestGroupIdxBuf[i] != lastActiveIdx)
                            {
                                allSameGroup = false;
                                break;
                            }
                        }

                        if (allSameGroup && AllPlacementsMatch(winPlacements, in lastGrp))
                        {
                            bool sameSingleId = lastGrp.RunHead == -1 && AllPlacementsHaveId(winPlacements, lastGrp.SingleOrigId);
                            while (lastGrp.RemainingCount >= bestPackedCount && containers.Count < maxTotalContainers)
                            {
                                var clonedPlacements = new PackedItemPlacement[bestPackedCount];
                                if (sameSingleId)
                                {
                                    Array.Copy(winPlacements, 0, clonedPlacements, 0, bestPackedCount);
                                    lastGrp.RemainingCount -= bestPackedCount;
                                }
                                else
                                {
                                    for (int i = 0; i < bestPackedCount; i++)
                                    {
                                        int origId = ConsumeOrigId(ref lastGrp, runs);
                                        clonedPlacements[i] = winPlacements[i] with { Id = origId };
                                    }
                                }

                                containers.Add(winContainer with { Placements = clonedPlacements });
                                remainingTotalUnits -= bestPackedCount;
                            }
                        }
                    }
                }
            }

            return remainingTotalUnits;
        }
        finally
        {
            if (rentedEvals != null) ArrayPool<TemplateEval>.Shared.Return(rentedEvals);
            if (trimEntriesBuf != null) ArrayPool<TrimEntry>.Shared.Return(trimEntriesBuf);
            if (tempKeptPosBuf != null) ArrayPool<int>.Shared.Return(tempKeptPosBuf);
            if (bestGroupIdxBuf != null) ArrayPool<int>.Shared.Return(bestGroupIdxBuf);
            if (bestPlacementsBuf != null) ArrayPool<PackedItemPlacement>.Shared.Return(bestPlacementsBuf);
            if (sPlacementsBuf != null) ArrayPool<PackedItemPlacement>.Shared.Return(sPlacementsBuf);
            if (placementsBuf != null) ArrayPool<PackedItemPlacement>.Shared.Return(placementsBuf);
            if (trimmedGroupMap != null) ArrayPool<int>.Shared.Return(trimmedGroupMap);
            if (tempWeightSorted != null) ArrayPool<WeightCountEntry>.Shared.Return(tempWeightSorted);
            if (baseWeightSorted != null) ArrayPool<WeightCountEntry>.Shared.Return(baseWeightSorted);
            if (trimmedSpecsBuf != null) ArrayPool<PackingItemSpec>.Shared.Return(trimmedSpecsBuf);
            if (baseCandSpecsBuf != null) ArrayPool<PackingItemSpec>.Shared.Return(baseCandSpecsBuf);
            if (candSpecsBuf != null) ArrayPool<PackingItemSpec>.Shared.Return(candSpecsBuf);
        }
    }

    private static void BuildCandidateSlice(
        ReadOnlySpan<ItemGroup> groups,
        PackingItemSpec[] baseCandSpecsBuf,
        int baseGroupCount,
        bool usedBaseSlice,
        int candLimit,
        in TemplateInfo ti,
        decimal templateVolLimit,
        PackingItemSpec[] candSpecsBuf,
        out int candGroupCount,
        out int candUnits)
    {
        candGroupCount = 0;
        candUnits = 0;
        decimal volAcc = 0m;
        bool stopped = false;

        if (usedBaseSlice)
        {
            for (int i = 0; i < baseGroupCount && !stopped; i++)
            {
                var spec = baseCandSpecsBuf[i];
                decimal unitVol = groups[spec.Id].Volume;
                int takeMax = spec.Quantity;
                if (CanAddMulWithin(volAcc, unitVol, takeMax, templateVolLimit, out decimal nextVol))
                {
                    candSpecsBuf[candGroupCount++] = spec;
                    volAcc = nextVol;
                    candUnits += takeMax;
                }
                else
                {
                    int take = ComputeStopCount(volAcc, unitVol, takeMax, templateVolLimit);
                    candSpecsBuf[candGroupCount++] = spec with { Quantity = take };
                    candUnits += take;
                    stopped = true;
                }
            }
            return;
        }

        int groupCount = groups.Length;
        for (int g = 0; g < groupCount && candUnits < candLimit && !stopped; g++)
        {
            ref readonly var grp = ref groups[g];
            if (grp.RemainingCount <= 0 || !FitsTemplateDimensions(in grp, in ti))
            {
                continue;
            }

            int takeMax = Math.Min(grp.RemainingCount, candLimit - candUnits);
            if (CanAddMulWithin(volAcc, grp.Volume, takeMax, templateVolLimit, out decimal nextVol))
            {
                candSpecsBuf[candGroupCount++] = new PackingItemSpec(g, grp.Dim1, grp.Dim2, grp.Dim3, takeMax, grp.AllowedOrientations);
                volAcc = nextVol;
                candUnits += takeMax;
            }
            else
            {
                int take = ComputeStopCount(volAcc, grp.Volume, takeMax, templateVolLimit);
                candSpecsBuf[candGroupCount++] = new PackingItemSpec(g, grp.Dim1, grp.Dim2, grp.Dim3, take, grp.AllowedOrientations);
                candUnits += take;
                stopped = true;
            }
        }
    }

    private static int ComputeMaxByVol(
        ReadOnlySpan<ItemGroup> groups,
        PackingItemSpec[] specs,
        int specCount,
        int candUnits,
        in TemplateInfo ti,
        bool isVolumeDescending)
    {
        if (!HasExactDecimalTripleProduct(ti.Template.Length, ti.Template.Width, ti.Template.Height))
        {
            return candUnits;
        }

        if (!isVolumeDescending)
        {
            return ComputeMaxByVolUnsorted(groups, specs, specCount, candUnits, in ti);
        }

        decimal templateVol = ti.Volume;
        int maxByVol = 0;
        decimal vAcc = 0m;
        for (int i = specCount - 1; i >= 0; i--)
        {
            var spec = specs[i];
            ref readonly var grp = ref groups[spec.Id];
            if (!HasExactDecimalTripleProduct(grp.Dim1, grp.Dim2, grp.Dim3))
            {
                return candUnits;
            }

            decimal unitVol = grp.Volume;
            int qty = spec.Quantity;
            if (CanAddMulWithin(vAcc, unitVol, qty, templateVol, out decimal nextVol))
            {
                vAcc = nextVol;
                maxByVol += qty;
            }
            else
            {
                int fit = unitVol > 0m ? SafeCap(templateVol - vAcc, unitVol, qty) : qty;
                while (fit > 0 && !CanAddMulWithin(vAcc, unitVol, fit, templateVol, out _)) fit--;
                while (fit < qty && CanAddMulWithin(vAcc, unitVol, fit + 1, templateVol, out _)) fit++;
                maxByVol += fit;
                break;
            }
        }
        return maxByVol;
    }

    private struct VolumeQtyEntry : IComparable<VolumeQtyEntry>
    {
        public decimal Volume;
        public int Qty;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly int CompareTo(VolumeQtyEntry other) => Volume.CompareTo(other.Volume);
    }

    private static int ComputeMaxByVolUnsorted(
        ReadOnlySpan<ItemGroup> groups,
        PackingItemSpec[] specs,
        int specCount,
        int candUnits,
        in TemplateInfo ti)
    {
        VolumeQtyEntry[]? rented = null;
        try
        {
            Span<VolumeQtyEntry> entries = specCount <= 16
                ? stackalloc VolumeQtyEntry[specCount]
                : (rented = ArrayPool<VolumeQtyEntry>.Shared.Rent(specCount)).AsSpan(0, specCount);

            for (int i = 0; i < specCount; i++)
            {
                var spec = specs[i];
                ref readonly var grp = ref groups[spec.Id];
                if (!HasExactDecimalTripleProduct(grp.Dim1, grp.Dim2, grp.Dim3))
                {
                    return candUnits;
                }
                entries[i] = new VolumeQtyEntry { Volume = grp.Volume, Qty = spec.Quantity };
            }

            entries.Sort();

            decimal templateVol = ti.Volume;
            int maxByVol = 0;
            decimal vAcc = 0m;
            for (int i = 0; i < specCount; i++)
            {
                decimal unitVol = entries[i].Volume;
                int qty = entries[i].Qty;
                if (CanAddMulWithin(vAcc, unitVol, qty, templateVol, out decimal nextVol))
                {
                    vAcc = nextVol;
                    maxByVol += qty;
                }
                else
                {
                    int fit = unitVol > 0m ? SafeCap(templateVol - vAcc, unitVol, qty) : qty;
                    while (fit > 0 && !CanAddMulWithin(vAcc, unitVol, fit, templateVol, out _)) fit--;
                    while (fit < qty && CanAddMulWithin(vAcc, unitVol, fit + 1, templateVol, out _)) fit++;
                    maxByVol += fit;
                    break;
                }
            }
            return maxByVol;
        }
        finally
        {
            if (rented != null) ArrayPool<VolumeQtyEntry>.Shared.Return(rented);
        }
    }

    private static bool ComputeWeightBounds(
        ReadOnlySpan<ItemGroup> groups,
        PackingItemSpec[] specs,
        int specCount,
        int candUnits,
        int maxByVol,
        bool reuseBaseWeights,
        ReadOnlySpan<WeightCountEntry> baseWeightSorted,
        WeightCountEntry[] tempWeightSorted,
        decimal effectiveMaxWeight,
        out int maxByWeight,
        out bool needsWeightCheck)
    {
        bool capHighPrec = NeedsExactDecimalWeight(effectiveMaxWeight);

        if (specCount == 1)
        {
            decimal singleW = groups[specs[0].Id].Weight;
            maxByWeight = singleW > 0m ? SafeCap(effectiveMaxWeight, singleW, candUnits) : candUnits;
            int maxPack = Math.Min(maxByVol, candUnits);
            bool highPrec = capHighPrec || NeedsExactDecimalWeight(singleW);
            needsWeightCheck = highPrec
                ? !ExactDecimalMulAtMost(singleW, maxPack, effectiveMaxWeight)
                : !CanAddMulWithin(0m, singleW, maxPack, effectiveMaxWeight, out _);
            return maxByWeight > 0;
        }

        ReadOnlySpan<WeightCountEntry> wEntries;
        if (reuseBaseWeights)
        {
            wEntries = baseWeightSorted;
        }
        else
        {
            for (int i = 0; i < specCount; i++)
            {
                var spec = specs[i];
                tempWeightSorted[i] = new WeightCountEntry { Weight = groups[spec.Id].Weight, Count = spec.Quantity };
            }
            SortWeightEntriesAscending(tempWeightSorted.AsSpan(0, specCount));
            wEntries = tempWeightSorted.AsSpan(0, specCount);
        }

        bool anyHighPrec = capHighPrec;
        maxByWeight = 0;
        decimal wAcc = 0m;
        for (int i = 0; i < wEntries.Length; i++)
        {
            decimal uw = wEntries[i].Weight;
            if (NeedsExactDecimalWeight(uw)) anyHighPrec = true;
            int cnt = wEntries[i].Count;
            if (uw <= 0m)
            {
                maxByWeight += cnt;
            }
            else if (CanAddMulWithin(wAcc, uw, cnt, effectiveMaxWeight, out decimal nextW))
            {
                wAcc = nextW;
                maxByWeight += cnt;
            }
            else
            {
                int fit = SafeCap(effectiveMaxWeight - wAcc, uw, cnt);
                while (fit > 0 && !CanAddMulWithin(wAcc, uw, fit, effectiveMaxWeight, out _)) fit--;
                while (fit < cnt && CanAddMulWithin(wAcc, uw, fit + 1, effectiveMaxWeight, out _)) fit++;
                maxByWeight += fit;
                break;
            }
        }

        // For high-precision weights where decimal addition/multiplication may round down near the cap,
        // keep a conservative upper count and always route through the exact weight-checked path.
        if (anyHighPrec)
        {
            if (maxByWeight < candUnits)
            {
                // Allow +1 candidate in case decimal sum rounded up during lower-bound scan; exact check enforces cap
                maxByWeight = Math.Min(candUnits, maxByWeight + 1);
            }
            if (maxByWeight == 0)
            {
                // Re-check lightest single item against exact cap
                if (wEntries.Length > 0 && wEntries[0].Weight <= effectiveMaxWeight)
                {
                    maxByWeight = 1;
                }
                else
                {
                    needsWeightCheck = false;
                    return false;
                }
            }
            needsWeightCheck = true;
            return true;
        }

        if (maxByWeight == 0)
        {
            needsWeightCheck = false;
            return false;
        }

        int heavyRem = Math.Min(maxByVol, candUnits);
        decimal heaviestSum = 0m;
        bool exceeded = false;
        for (int i = wEntries.Length - 1; i >= 0 && heavyRem > 0; i--)
        {
            int take = Math.Min(heavyRem, wEntries[i].Count);
            if (!CanAddMulWithin(heaviestSum, wEntries[i].Weight, take, effectiveMaxWeight, out decimal nextHeavy))
            {
                exceeded = true;
                break;
            }
            heaviestSum = nextHeavy;
            heavyRem -= take;
        }
        needsWeightCheck = exceeded;
        return true;
    }

    private static void SortTemplateEvals(Span<TemplateEval> evals)
    {
        int count = evals.Length;
        for (int i = 1; i < count; i++)
        {
            var key = evals[i];
            int j = i - 1;
            while (j >= 0 && (evals[j].UpperCount < key.UpperCount
                || (evals[j].UpperCount == key.UpperCount && evals[j].TemplateIdx > key.TemplateIdx)))
            {
                evals[j + 1] = evals[j];
                j--;
            }
            evals[j + 1] = key;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal SumLargestVolume(ReadOnlySpan<ItemGroup> groups, PackingItemSpec[] specs, int specCount, int count, bool isVolumeDescending)
    {
        if (!isVolumeDescending)
        {
            return SumExtremeVolumeUnsorted(groups, specs, specCount, count, largest: true);
        }

        decimal sum = 0m;
        int rem = count;
        for (int i = 0; i < specCount && rem > 0; i++)
        {
            var spec = specs[i];
            int take = Math.Min(rem, spec.Quantity);
            sum = SaturatingAddMulDecimal(sum, groups[spec.Id].Volume, take);
            rem -= take;
        }
        return sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal SumSmallestVolume(ReadOnlySpan<ItemGroup> groups, PackingItemSpec[] specs, int specCount, int count, bool isVolumeDescending)
    {
        if (!isVolumeDescending)
        {
            return SumExtremeVolumeUnsorted(groups, specs, specCount, count, largest: false);
        }

        decimal sum = 0m;
        int rem = count;
        for (int i = specCount - 1; i >= 0 && rem > 0; i--)
        {
            var spec = specs[i];
            int take = Math.Min(rem, spec.Quantity);
            sum = SaturatingAddMulDecimal(sum, groups[spec.Id].Volume, take);
            rem -= take;
        }
        return sum;
    }

    private static decimal SumExtremeVolumeUnsorted(ReadOnlySpan<ItemGroup> groups, PackingItemSpec[] specs, int specCount, int count, bool largest)
    {
        VolumeQtyEntry[]? rented = null;
        try
        {
            Span<VolumeQtyEntry> entries = specCount <= 16
                ? stackalloc VolumeQtyEntry[specCount]
                : (rented = ArrayPool<VolumeQtyEntry>.Shared.Rent(specCount)).AsSpan(0, specCount);

            for (int i = 0; i < specCount; i++)
            {
                var spec = specs[i];
                entries[i] = new VolumeQtyEntry { Volume = groups[spec.Id].Volume, Qty = spec.Quantity };
            }

            entries.Sort();

            decimal sum = 0m;
            int rem = count;
            if (largest)
            {
                for (int i = specCount - 1; i >= 0 && rem > 0; i--)
                {
                    int take = Math.Min(rem, entries[i].Qty);
                    sum = SaturatingAddMulDecimal(sum, entries[i].Volume, take);
                    rem -= take;
                }
            }
            else
            {
                for (int i = 0; i < specCount && rem > 0; i++)
                {
                    int take = Math.Min(rem, entries[i].Qty);
                    sum = SaturatingAddMulDecimal(sum, entries[i].Volume, take);
                    rem -= take;
                }
            }
            return sum;
        }
        finally
        {
            if (rented != null) ArrayPool<VolumeQtyEntry>.Shared.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal ComputeUtilizationPercentCapped(decimal vol, decimal containerVol)
    {
        if (containerVol <= 0m || vol <= 0m) return 0m;
        if (vol >= containerVol) return 100m;
        return (vol / containerVol) * 100m;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeStopCount(decimal currentVol, decimal unitVol, int takeMax, decimal volLimit)
    {
        int fit = unitVol > 0m ? SafeCap(volLimit - currentVol, unitVol, takeMax) : takeMax;
        int take = fit + 1;
        if (take > takeMax) take = takeMax;
        while (take > 1 && !CanAddMulWithin(currentVol, unitVol, take - 1, volLimit, out _)) take--;
        while (take < takeMax && CanAddMulWithin(currentVol, unitVol, take, volLimit, out _)) take++;
        return take;
    }

    private static bool HasAnyWeightCap(ReadOnlySpan<TemplateInfo> sortedTemplates)
    {
        for (int t = 0; t < sortedTemplates.Length; t++)
        {
            if (sortedTemplates[t].EffectiveMaxWeight > 0m)
            {
                return true;
            }
        }
        return false;
    }

    private static void SortGroupsForStrategy(
        Span<ItemGroup> groups,
        ReadOnlySpan<TemplateInfo> sortedTemplates,
        MultiContainerOrderingStrategy strategy)
    {
        switch (strategy)
        {
            case MultiContainerOrderingStrategy.VolumeThenInputOrder:
                SortGroupsDescendingByVolume(groups);
                break;
            case MultiContainerOrderingStrategy.VolumeThenWeightDescending:
                SortGroupsVolumeThenWeightDesc(groups);
                break;
            case MultiContainerOrderingStrategy.DominantResourceDescending:
                SortGroupsDominantResourceDesc(groups, sortedTemplates);
                break;
            default:
                SortGroupsDescendingByVolume(groups);
                break;
        }
    }

    private static void SortGroupsDescendingByVolume(Span<ItemGroup> groups)
    {
        int count = groups.Length;
        if (count <= 1) return;

        if (count <= 32)
        {
            for (int i = 1; i < count; i++)
            {
                var key = groups[i];
                int j = i - 1;
                while (j >= 0 && CompareGroupsDesc(in groups[j], in key) > 0)
                {
                    groups[j + 1] = groups[j];
                    j--;
                }
                groups[j + 1] = key;
            }
        }
        else
        {
            groups.Sort(static (a, b) => CompareGroupsDesc(in a, in b));
        }
    }

    private static void SortGroupsVolumeThenWeightDesc(Span<ItemGroup> groups)
    {
        int count = groups.Length;
        if (count <= 1) return;

        if (count <= 32)
        {
            for (int i = 1; i < count; i++)
            {
                var key = groups[i];
                int j = i - 1;
                while (j >= 0 && CompareGroupsVolumeWeightDesc(in groups[j], in key) > 0)
                {
                    groups[j + 1] = groups[j];
                    j--;
                }
                groups[j + 1] = key;
            }
        }
        else
        {
            groups.Sort(static (a, b) => CompareGroupsVolumeWeightDesc(in a, in b));
        }
    }

    private readonly struct DominantRationalEntry
    {
        public readonly BigInteger ScoreNum;
        public readonly BigInteger ScoreDen;
        public readonly BigInteger VolumeExact;
        public readonly decimal Weight;
        public readonly int FirstOrder;
        public readonly ItemGroup Group;

        public DominantRationalEntry(
            BigInteger scoreNum,
            BigInteger scoreDen,
            BigInteger volumeExact,
            decimal weight,
            int firstOrder,
            in ItemGroup group)
        {
            ScoreNum = scoreNum;
            ScoreDen = scoreDen;
            VolumeExact = volumeExact;
            Weight = weight;
            FirstOrder = firstOrder;
            Group = group;
        }
    }

    private static BigInteger ToExact28(decimal value)
    {
        GetDecimalExactParts(value, out BigInteger mantissa, out int scale);
        int shift = 28 - scale;
        return shift > 0 ? mantissa * BigInteger.Pow(10, shift) : mantissa;
    }

    private static BigInteger ComputeExactVolume84(decimal d1, decimal d2, decimal d3)
        => ToExact28(d1) * ToExact28(d2) * ToExact28(d3);

    private static void SortGroupsDominantResourceDesc(
        Span<ItemGroup> groups,
        ReadOnlySpan<TemplateInfo> sortedTemplates)
    {
        int count = groups.Length;
        if (count <= 1) return;

        BigInteger refVolExact = BigInteger.Zero;
        decimal refWeight = 0m;
        for (int t = 0; t < sortedTemplates.Length; t++)
        {
            var tpl = sortedTemplates[t].Template;
            BigInteger tVolExact = ComputeExactVolume84(tpl.Length, tpl.Width, tpl.Height);
            if (tVolExact > refVolExact) refVolExact = tVolExact;
            if (sortedTemplates[t].EffectiveMaxWeight > refWeight) refWeight = sortedTemplates[t].EffectiveMaxWeight;
        }

        // Gracefully fall back when no template has a valid reference volume.
        if (refVolExact <= BigInteger.Zero)
        {
            SortGroupsVolumeThenWeightDesc(groups);
            return;
        }

        bool hasWeightCap = refWeight > 0m;
        BigInteger mRefWeight = BigInteger.Zero;
        BigInteger refWeightPow = BigInteger.One;
        if (hasWeightCap)
        {
            GetDecimalExactParts(refWeight, out mRefWeight, out int sRefWeight);
            refWeightPow = BigInteger.Pow(10, sRefWeight);
        }

        var entries = ArrayPool<DominantRationalEntry>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                ref readonly var g = ref groups[i];
                BigInteger volExact = ComputeExactVolume84(g.Dim1, g.Dim2, g.Dim3);
                BigInteger scoreNum;
                BigInteger scoreDen;

                if (hasWeightCap)
                {
                    GetDecimalExactParts(g.Weight, out BigInteger mW, out int sW);
                    BigInteger wNum = mW * refWeightPow;
                    BigInteger wDen = mRefWeight * BigInteger.Pow(10, sW);

                    if (wNum * refVolExact > volExact * wDen)
                    {
                        scoreNum = wNum;
                        scoreDen = wDen;
                    }
                    else
                    {
                        scoreNum = volExact;
                        scoreDen = refVolExact;
                    }
                }
                else
                {
                    // Unweighted: rank strictly by exact 10^84 volume DESC (no decimal rounding loss).
                    scoreNum = volExact;
                    scoreDen = BigInteger.One;
                }

                entries[i] = new DominantRationalEntry(scoreNum, scoreDen, volExact, g.Weight, g.FirstOrder, in g);
            }

            Span<DominantRationalEntry> span = entries.AsSpan(0, count);
            if (count <= 32)
            {
                for (int i = 1; i < count; i++)
                {
                    var key = span[i];
                    int j = i - 1;
                    while (j >= 0 && CompareDominantEntriesDesc(in span[j], in key) > 0)
                    {
                        span[j + 1] = span[j];
                        j--;
                    }
                    span[j + 1] = key;
                }
            }
            else
            {
                span.Sort(static (a, b) => CompareDominantEntriesDesc(in a, in b));
            }

            for (int i = 0; i < count; i++)
            {
                groups[i] = span[i].Group;
            }
        }
        finally
        {
            ArrayPool<DominantRationalEntry>.Shared.Return(entries, clearArray: true);
        }
    }

    private static int CompareDominantEntriesDesc(in DominantRationalEntry a, in DominantRationalEntry b)
    {
        BigInteger lhs = b.ScoreNum * a.ScoreDen;
        BigInteger rhs = a.ScoreNum * b.ScoreDen;
        int cmp = lhs.CompareTo(rhs);
        if (cmp != 0) return cmp;
        cmp = b.VolumeExact.CompareTo(a.VolumeExact);
        if (cmp != 0) return cmp;
        cmp = b.Weight.CompareTo(a.Weight);
        return cmp != 0 ? cmp : a.FirstOrder.CompareTo(b.FirstOrder);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompareGroupsDesc(in ItemGroup a, in ItemGroup b)
    {
        int cmp = b.Volume.CompareTo(a.Volume);
        return cmp != 0 ? cmp : a.FirstOrder.CompareTo(b.FirstOrder);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompareGroupsVolumeWeightDesc(in ItemGroup a, in ItemGroup b)
    {
        int cmp = b.Volume.CompareTo(a.Volume);
        if (cmp != 0) return cmp;
        cmp = b.Weight.CompareTo(a.Weight);
        return cmp != 0 ? cmp : a.FirstOrder.CompareTo(b.FirstOrder);
    }

    private static bool AreGroupOrderingsEqual(ItemGroup[] a, ItemGroup[] b, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (a[i].FirstOrder != b[i].FirstOrder)
            {
                return false;
            }
        }
        return true;
    }

    private static BigInteger ComputeTotalShippingVolumeExact(List<PackedContainer> containers)
    {
        const int commonScale = 84; // max scale of decimal * decimal * decimal = 28 * 3
        BigInteger total = BigInteger.Zero;
        for (int i = 0; i < containers.Count; i++)
        {
            var c = containers[i];
            GetDecimalExactParts(c.Length, out BigInteger mL, out int sL);
            GetDecimalExactParts(c.Width, out BigInteger mW, out int sW);
            GetDecimalExactParts(c.Height, out BigInteger mH, out int sH);
            BigInteger prod = mL * mW * mH;
            int shift = commonScale - (sL + sW + sH);
            total += shift > 0 ? prod * BigInteger.Pow(10, shift) : prod;
        }
        return total;
    }

    private static void SortWeightEntriesAscending(Span<WeightCountEntry> entries)
    {
        int count = entries.Length;
        if (count <= 1) return;

        if (count <= 16)
        {
            for (int i = 1; i < count; i++)
            {
                var key = entries[i];
                int j = i - 1;
                while (j >= 0 && entries[j].Weight > key.Weight)
                {
                    entries[j + 1] = entries[j];
                    j--;
                }
                entries[j + 1] = key;
            }
        }
        else
        {
            entries.Sort();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AllPlacementsHaveId(PackedItemPlacement[] placements, int origId)
    {
        for (int i = 0; i < placements.Length; i++)
        {
            if (placements[i].Id != origId)
            {
                return false;
            }
        }
        return true;
    }

    private static bool AllPlacementsMatch(PackedItemPlacement[] placements, in ItemGroup sample)
    {
        bool allFree = sample.AllowedOrientations == ItemOrientations.All;
        for (int i = 0; i < placements.Length; i++)
        {
            ref readonly var p = ref placements[i];
            if (p.Dim1 != sample.Dim1 || p.Dim2 != sample.Dim2 || p.Dim3 != sample.Dim3)
            {
                return false;
            }

            if (!allFree && !OrientationMath.IsPlacementAllowed(
                p.Dim1,
                p.Dim2,
                p.Dim3,
                p.PackDimX,
                p.PackDimY,
                p.PackDimZ,
                sample.AllowedOrientations))
            {
                return false;
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static PackedContainer CreatePackedContainerFromTemplate(
        in TemplateInfo ti,
        ItemOrientations chosenOrientation,
        decimal weight,
        decimal utilization,
        IReadOnlyList<PackedItemPlacement> placements)
    {
        if (chosenOrientation == ItemOrientations.Fixed)
        {
            return new PackedContainer(
                ti.Template,
                ti.Template.Length,
                ti.Template.Width,
                ti.Template.Height,
                weight,
                utilization,
                IsOversized: false,
                placements,
                ItemOrientations.Fixed);
        }

        OrientationMath.GetEffectiveContainerDimensions(
            ti.Template.Length,
            ti.Template.Width,
            ti.Template.Height,
            chosenOrientation,
            out decimal effL,
            out decimal effW,
            out decimal effH);

        return new PackedContainer(
            ti.Template,
            effL,
            effW,
            effH,
            weight,
            utilization,
            IsOversized: false,
            placements,
            chosenOrientation);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FitsTemplateDimensions(in ItemGroup grp, in TemplateInfo ti)
    {
        if (grp.AllowedOrientations == ItemOrientations.All)
        {
            return grp.SortedA <= ti.SortedA && grp.SortedB <= ti.SortedB && grp.SortedC <= ti.SortedC;
        }

        return OrientationMath.FitsContainerWithOrientation(
            grp.Dim1,
            grp.Dim2,
            grp.Dim3,
            grp.AllowedOrientations,
            ti.Template.Length,
            ti.Template.Width,
            ti.Template.Height,
            ti.Template.AllowedOrientations);
    }

    private static bool FitsAnyTemplate(
        decimal dim1,
        decimal dim2,
        decimal dim3,
        decimal sortedA,
        decimal sortedB,
        decimal sortedC,
        decimal weight,
        ItemOrientations allowedOrientations,
        ReadOnlySpan<TemplateInfo> sortedTemplates)
    {
        bool allFree = allowedOrientations == ItemOrientations.All;
        for (int t = 0; t < sortedTemplates.Length; t++)
        {
            ref readonly var ti = ref sortedTemplates[t];
            if (ti.EffectiveMaxWeight > 0m && weight > ti.EffectiveMaxWeight)
            {
                continue;
            }

            bool fits = allFree
                ? (sortedA <= ti.SortedA && sortedB <= ti.SortedB && sortedC <= ti.SortedC)
                : OrientationMath.FitsContainerWithOrientation(dim1, dim2, dim3, allowedOrientations, ti.Template.Length, ti.Template.Width, ti.Template.Height, ti.Template.AllowedOrientations);

            if (fits)
            {
                return true;
            }
        }

        return false;
    }

    private static PackedContainer CreateOversizeContainer(
        int origId,
        decimal dim1,
        decimal dim2,
        decimal dim3,
        decimal weight,
        ItemOrientations allowedOrientations)
    {
        if (!OrientationMath.TryChooseOversizeOrientation(
            dim1,
            dim2,
            dim3,
            allowedOrientations,
            out decimal px,
            out decimal py,
            out decimal pz))
        {
            throw new InvalidOperationException("Cannot create an oversized container for an item with no allowed orientations.");
        }

        var placement = new PackedItemPlacement(
            origId,
            dim1,
            dim2,
            dim3,
            CoordX: 0m,
            CoordY: 0m,
            CoordZ: 0m,
            PackDimX: px,
            PackDimY: py,
            PackDimZ: pz);

        return new PackedContainer(
            Template: null,
            Length: px,
            Width: pz,
            Height: py,
            TotalWeight: weight,
            VolumeUtilizationPercent: 100m,
            IsOversized: true,
            Placements: new[] { placement });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SafeCap(decimal numerator, decimal denominator, int maxCap)
    {
        if (denominator <= 0m)
        {
            return maxCap;
        }
        if (numerator <= 0m || maxCap <= 0)
        {
            return 0;
        }

        bool highPrec = NeedsExactDecimalWeight(denominator) || NeedsExactDecimalWeight(numerator);

        // Fast overflow-safe check: avoids dividing by tiny denominators (e.g. 1e-28m) and skips division when maxCap fits
        if (!highPrec && denominator <= decimal.MaxValue / maxCap && denominator * maxCap <= numerator)
        {
            return maxCap;
        }
        if (highPrec && ExactDecimalMulAtMost(denominator, maxCap, numerator))
        {
            return maxCap;
        }

        decimal quotient = decimal.Floor(numerator / denominator);
        int cap = quotient >= maxCap ? maxCap : (quotient <= 0m ? 0 : (int)quotient);

        if (highPrec)
        {
            while (cap > 0 && !ExactDecimalMulAtMost(denominator, cap, numerator))
            {
                cap--;
            }
            while (cap < maxCap && ExactDecimalMulAtMost(denominator, cap + 1, numerator))
            {
                cap++;
            }
        }
        else
        {
            // Guard against 28-digit decimal division rounding up (e.g. 59.999... / 30 == 2)
            while (cap > 0 && (denominator > decimal.MaxValue / cap || denominator * cap > numerator))
            {
                cap--;
            }
            while (cap < maxCap && denominator <= decimal.MaxValue / (cap + 1) && denominator * (cap + 1) <= numerator)
            {
                cap++;
            }
        }
        return cap;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal ComputeVolumeSafe(decimal d1, decimal d2, decimal d3)
    {
        SortDimsAscending(d1, d2, d3, out decimal a, out decimal b, out decimal c);
        return (a * c) * b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal SaturatingTriple(decimal value)
        => value > decimal.MaxValue / 3m ? decimal.MaxValue : value * 3.0m;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal SaturatingAddMulDecimal(decimal acc, decimal val, int count)
    {
        if (val <= 0m || count <= 0 || acc == decimal.MaxValue) return acc;
        if (val > decimal.MaxValue / count) return decimal.MaxValue;
        decimal prod = val * count;
        return prod > decimal.MaxValue - acc ? decimal.MaxValue : acc + prod;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanAddMulWithin(decimal acc, decimal unit, int count, decimal limit, out decimal next)
    {
        if (unit <= 0m || count <= 0)
        {
            next = acc;
            return acc <= limit;
        }
        if (acc > limit)
        {
            next = acc;
            return false;
        }
        decimal rem = limit - acc;
        if (unit > rem / count)
        {
            next = acc;
            return false;
        }
        decimal prod = unit * count;
        if (prod > rem)
        {
            next = acc;
            return false;
        }
        next = acc + prod;
        return next <= limit;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasExactDecimalTripleProduct(decimal a, decimal b, decimal c)
    {
        // Guaranteed exact in 96-bit decimal (28-29 sig digits, max scale 28) when each factor has <=8 fractional digits and <10^9 magnitude.
        return a.Scale <= 8 && b.Scale <= 8 && c.Scale <= 8
            && a < 1_000_000_000m && b < 1_000_000_000m && c < 1_000_000_000m;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NeedsExactDecimalWeight(decimal value)
        => value.Scale > 12 || value >= 1_000_000_000_000_000m;

    private static bool IsGroupsTotalWeightWithinCap(
        ReadOnlySpan<ItemGroup> groups,
        decimal cachedTotalWeight,
        bool weightOverflowed,
        bool anyHighPrecWeight,
        decimal cap)
    {
        if (weightOverflowed) return false;
        if (!anyHighPrecWeight && !NeedsExactDecimalWeight(cap)) return cachedTotalWeight <= cap;

        GetDecimalExactParts(cap, out BigInteger mCap, out int sCap);
        int maxScale = sCap;
        for (int i = 0; i < groups.Length; i++)
        {
            int s = groups[i].Weight.Scale;
            if (s > maxScale) maxScale = s;
        }

        BigInteger sumScaled = BigInteger.Zero;
        for (int i = 0; i < groups.Length; i++)
        {
            ref readonly var g = ref groups[i];
            if (g.RemainingCount <= 0 || g.Weight <= 0m) continue;
            GetDecimalExactParts(g.Weight, out BigInteger mW, out int sW);
            BigInteger scaled = sW == maxScale ? mW : mW * BigInteger.Pow(10, maxScale - sW);
            sumScaled += scaled * g.RemainingCount;
        }

        BigInteger capScaled = sCap == maxScale ? mCap : mCap * BigInteger.Pow(10, maxScale - sCap);
        return sumScaled <= capScaled;
    }

    private static bool IsPlacementsWeightWithinCapExact(
        PackedItemPlacement[] placements,
        int count,
        ReadOnlySpan<ItemGroup> groups,
        decimal cap)
    {
        GetDecimalExactParts(cap, out BigInteger mCap, out int sCap);
        int maxScale = sCap;
        for (int i = 0; i < count; i++)
        {
            int s = groups[placements[i].Id].Weight.Scale;
            if (s > maxScale) maxScale = s;
        }

        BigInteger sumScaled = BigInteger.Zero;
        for (int i = 0; i < count; i++)
        {
            decimal w = groups[placements[i].Id].Weight;
            if (w <= 0m) continue;
            GetDecimalExactParts(w, out BigInteger mW, out int sW);
            sumScaled += sW == maxScale ? mW : mW * BigInteger.Pow(10, maxScale - sW);
        }

        BigInteger capScaled = sCap == maxScale ? mCap : mCap * BigInteger.Pow(10, maxScale - sCap);
        return sumScaled <= capScaled;
    }

    private static bool IsCandidateTrimWeightWithinCapExact(
        int[] keptPos,
        int keptCount,
        PackedItemPlacement[] placements,
        decimal addWeight,
        ReadOnlySpan<ItemGroup> groups,
        decimal cap)
    {
        GetDecimalExactParts(cap, out BigInteger mCap, out int sCap);
        int maxScale = Math.Max(sCap, addWeight.Scale);
        for (int i = 0; i < keptCount; i++)
        {
            int s = groups[placements[keptPos[i]].Id].Weight.Scale;
            if (s > maxScale) maxScale = s;
        }

        GetDecimalExactParts(addWeight, out BigInteger mAdd, out int sAdd);
        BigInteger sumScaled = sAdd == maxScale ? mAdd : mAdd * BigInteger.Pow(10, maxScale - sAdd);
        for (int i = 0; i < keptCount; i++)
        {
            decimal w = groups[placements[keptPos[i]].Id].Weight;
            if (w <= 0m) continue;
            GetDecimalExactParts(w, out BigInteger mW, out int sW);
            sumScaled += sW == maxScale ? mW : mW * BigInteger.Pow(10, maxScale - sW);
        }

        BigInteger capScaled = sCap == maxScale ? mCap : mCap * BigInteger.Pow(10, maxScale - sCap);
        return sumScaled <= capScaled;
    }

    private static bool ExactDecimalMulAtMost(decimal factor, int count, decimal limit)
    {
        if (factor <= 0m || count <= 0) return limit >= 0m;
        GetDecimalExactParts(factor, out BigInteger mF, out int sF);
        GetDecimalExactParts(limit, out BigInteger mL, out int sL);
        int maxScale = Math.Max(sF, sL);
        BigInteger lhs = (sF == maxScale ? mF : mF * BigInteger.Pow(10, maxScale - sF)) * count;
        BigInteger rhs = sL == maxScale ? mL : mL * BigInteger.Pow(10, maxScale - sL);
        return lhs <= rhs;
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SortDimsAscending(decimal a, decimal b, decimal c, out decimal outA, out decimal outB, out decimal outC)
    {
        if (a > b) (a, b) = (b, a);
        if (b > c) (b, c) = (c, b);
        if (a > b) (a, b) = (b, a);
        outA = a;
        outB = b;
        outC = c;
    }

    private static List<WeightedItemSpec> ExpandRemainingWithBulk(
        IReadOnlyList<WeightedItemSpec> items,
        WeightedItemSpec bulkItem,
        int unemittedBulk,
        decimal bulkNormWeight,
        ItemOrientations bulkNormOrient)
    {
        var list = new List<WeightedItemSpec>();
        for (int q = 0; q < unemittedBulk; q++)
        {
            list.Add(bulkItem with { Quantity = 1 });
        }

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            if (item.Id == bulkItem.Id
                && item.Dim1 == bulkItem.Dim1
                && item.Dim2 == bulkItem.Dim2
                && item.Dim3 == bulkItem.Dim3
                && Math.Max(0m, item.Weight) == bulkNormWeight
                && OrientationMath.Normalize(item.AllowedOrientations) == bulkNormOrient)
            {
                continue;
            }

            for (int q = 0; q < item.Quantity; q++)
            {
                list.Add(item with { Quantity = 1 });
            }
        }
        return list;
    }

    private static IReadOnlyList<WeightedItemSpec> ExpandRemainingAsSpecs(IReadOnlyList<WeightedItemSpec> items)
    {
        var list = new List<WeightedItemSpec>();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            for (int q = 0; q < item.Quantity; q++)
            {
                list.Add(item with { Quantity = 1 });
            }
        }
        return list;
    }
}
