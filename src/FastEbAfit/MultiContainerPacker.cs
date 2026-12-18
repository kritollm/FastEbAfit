#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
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

    private readonly record struct UnitMeta(
        int UnitId,
        int OrigId,
        decimal Dim1,
        decimal Dim2,
        decimal Dim3,
        decimal SortedA,
        decimal SortedB,
        decimal SortedC,
        decimal Volume,
        decimal Weight,
        ItemOrientations AllowedOrientations);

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

        int totalInputUnits = 0;
        decimal totalWeight = 0m;
        decimal totalItemVolume = 0m;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            totalInputUnits = checked(totalInputUnits + item.Quantity);
            decimal w = Math.Max(0m, item.Weight);
            totalWeight += w * item.Quantity;
            totalItemVolume += item.Dim1 * item.Dim2 * item.Dim3 * item.Quantity;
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

        var templateInfos = BuildSortedTemplates(templates, options.MaxWeightPerContainer);
        if (templateInfos.Length == 0)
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

        if (options.EnableBulkOptimization && TryAnalyzeBulk(items, totalInputUnits, options, out var bulkItem, out int bulkQty, out var otherItems))
        {
            var bulkResult = TryPackBulk(bulkItem, bulkQty, otherItems, templateInfos, options, totalWeight, totalItemVolume);
            if (bulkResult != null)
            {
                return bulkResult;
            }
        }

        var unitMetas = ExpandToUnitMetas(items);
        return PackUnits(unitMetas, templateInfos, options, totalWeight, totalItemVolume);
    }

    private static TemplateInfo[] BuildSortedTemplates(IReadOnlyList<ContainerTemplate> templates, decimal? globalMaxWeight)
    {
        var list = new List<TemplateInfo>(templates.Count);
        decimal globalCap = globalMaxWeight.HasValue && globalMaxWeight.Value > 0m ? globalMaxWeight.Value : 0m;

        for (int i = 0; i < templates.Count; i++)
        {
            var t = templates[i];
            if (t.Length <= 0m || t.Width <= 0m || t.Height <= 0m)
            {
                continue;
            }

            var (a, b, c) = SortDimsAscending(t.Length, t.Width, t.Height);
            decimal templateCap = t.MaxWeight.HasValue && t.MaxWeight.Value > 0m ? t.MaxWeight.Value : 0m;
            decimal effectiveMaxWeight = (globalCap > 0m && templateCap > 0m)
                ? Math.Min(globalCap, templateCap)
                : (globalCap > 0m ? globalCap : templateCap);

            list.Add(new TemplateInfo(
                t,
                t.Length * t.Width * t.Height,
                a, b, c,
                effectiveMaxWeight));
        }

        list.Sort((x, y) =>
        {
            int cmp = x.Volume.CompareTo(y.Volume);
            return cmp != 0 ? cmp : x.Template.Id.CompareTo(y.Template.Id);
        });

        return list.ToArray();
    }

    private static List<UnitMeta> ExpandToUnitMetas(IReadOnlyList<WeightedItemSpec> items)
    {
        int capacity = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Quantity > 0 && items[i].Dim1 > 0m && items[i].Dim2 > 0m && items[i].Dim3 > 0m)
            {
                capacity += items[i].Quantity;
            }
        }

        var result = new List<UnitMeta>(capacity);
        int unitId = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            var (a, b, c) = SortDimsAscending(item.Dim1, item.Dim2, item.Dim3);
            decimal vol = item.Dim1 * item.Dim2 * item.Dim3;
            decimal weight = Math.Max(0m, item.Weight);
            ItemOrientations allowed = OrientationMath.Normalize(item.AllowedOrientations);

            for (int q = 0; q < item.Quantity; q++)
            {
                result.Add(new UnitMeta(
                    unitId++,
                    item.Id,
                    item.Dim1,
                    item.Dim2,
                    item.Dim3,
                    a, b, c,
                    vol,
                    weight,
                    allowed));
            }
        }

        return result;
    }

    private static bool TryAnalyzeBulk(
        IReadOnlyList<WeightedItemSpec> items,
        int totalUnits,
        MultiContainerOptions options,
        out WeightedItemSpec bulkItem,
        out int bulkQuantity,
        out List<WeightedItemSpec> otherItems)
    {
        bulkItem = default;
        bulkQuantity = 0;
        otherItems = new List<WeightedItemSpec>();

        if (totalUnits < options.BulkMinimumQuantity)
        {
            return false;
        }

        var groups = new Dictionary<(int Id, decimal D1, decimal D2, decimal D3, decimal Weight, ItemOrientations AllowedOrientations), (WeightedItemSpec Sample, int Qty)>();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            decimal w = Math.Max(0m, item.Weight);
            ItemOrientations orient = OrientationMath.Normalize(item.AllowedOrientations);
            var key = (item.Id, item.Dim1, item.Dim2, item.Dim3, w, orient);
            if (groups.TryGetValue(key, out var existing))
            {
                groups[key] = (existing.Sample, existing.Qty + item.Quantity);
            }
            else
            {
                groups[key] = (item with { Weight = w, AllowedOrientations = orient }, item.Quantity);
            }
        }

        if (groups.Count == 0)
        {
            return false;
        }

        WeightedItemSpec bestSample = default;
        int bestQty = 0;
        foreach (var entry in groups.Values)
        {
            if (entry.Qty > bestQty)
            {
                bestQty = entry.Qty;
                bestSample = entry.Sample;
            }
        }

        decimal ratio = (decimal)bestQty / totalUnits;
        if (bestQty < options.BulkMinimumQuantity || ratio < options.BulkDominanceRatio)
        {
            return false;
        }

        bulkItem = bestSample;
        bulkQuantity = bestQty;
        decimal bw = Math.Max(0m, bestSample.Weight);
        ItemOrientations bestOrient = OrientationMath.Normalize(bestSample.AllowedOrientations);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            if (item.Id != bestSample.Id
                || item.Dim1 != bestSample.Dim1
                || item.Dim2 != bestSample.Dim2
                || item.Dim3 != bestSample.Dim3
                || Math.Max(0m, item.Weight) != bw
                || OrientationMath.Normalize(item.AllowedOrientations) != bestOrient)
            {
                otherItems.Add(item);
            }
        }

        return true;
    }

    private static MultiContainerPackResult? TryPackBulk(
        WeightedItemSpec bulkItem,
        int bulkQuantity,
        List<WeightedItemSpec> otherItems,
        TemplateInfo[] sortedTemplates,
        MultiContainerOptions options,
        decimal totalWeight,
        decimal totalItemVolume)
    {
        ItemOrientations bulkOrient = OrientationMath.Normalize(bulkItem.AllowedOrientations);
        if (bulkOrient == ItemOrientations.None)
        {
            return null;
        }

        var (unitA, unitB, unitC) = SortDimsAscending(bulkItem.Dim1, bulkItem.Dim2, bulkItem.Dim3);
        decimal unitVol = bulkItem.Dim1 * bulkItem.Dim2 * bulkItem.Dim3;
        decimal unitWeight = Math.Max(0m, bulkItem.Weight);

        int maxItemsPerBox = 0;
        int bestTestCount = 0;
        TemplateInfo bestTemplateInfo = default;
        bool hasBest = false;

        void EvaluateTemplate(in TemplateInfo ti, int effectiveCap)
        {
            int testCount = Math.Min(100, Math.Min(bulkQuantity, effectiveCap));
            if (testCount <= 0)
            {
                return;
            }

            var containerSpec = new PackingContainerSpec(ti.Template.Id, ti.Template.Length, ti.Template.Width, ti.Template.Height);
            var itemSpec = new PackingItemSpec(bulkItem.Id, bulkItem.Dim1, bulkItem.Dim2, bulkItem.Dim3, testCount, bulkOrient);
            var summary = FastEbAfitPacker.PackCountOnly(in containerSpec, MemoryMarshal.CreateReadOnlySpan(ref itemSpec, 1));
            int packedCount = Math.Min(summary.PackedCount, effectiveCap);

            if (packedCount > maxItemsPerBox || (packedCount == maxItemsPerBox && packedCount > 0 && ti.Volume < bestTemplateInfo.Volume))
            {
                maxItemsPerBox = packedCount;
                bestTestCount = testCount;
                bestTemplateInfo = ti;
                hasBest = true;
            }
        }

        int templateCount = sortedTemplates.Length;
        int[]? rentedCaps = null;
        Span<int> effectiveCaps = templateCount <= 64
            ? stackalloc int[templateCount]
            : (rentedCaps = ArrayPool<int>.Shared.Rent(templateCount)).AsSpan(0, templateCount);

        try
        {
            int maxEffectiveCap = 0;
            for (int t = 0; t < templateCount; t++)
            {
                ref readonly var ti = ref sortedTemplates[t];
                bool fits = bulkOrient == ItemOrientations.All
                    ? (unitA <= ti.SortedA && unitB <= ti.SortedB && unitC <= ti.SortedC)
                    : OrientationMath.FitsContainer(
                        bulkItem.Dim1,
                        bulkItem.Dim2,
                        bulkItem.Dim3,
                        bulkOrient,
                        ti.Template.Length,
                        ti.Template.Width,
                        ti.Template.Height);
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
            bool ceilingReached = false;

            if (globalStopCount > 0)
            {
                // Pass A: check only templates whose upper bound can reach globalStopCount, smallest volume first.
                for (int t = 0; t < templateCount; t++)
                {
                    int effectiveCap = effectiveCaps[t];
                    if (effectiveCap < globalStopCount)
                    {
                        continue;
                    }

                    EvaluateTemplate(in sortedTemplates[t], effectiveCap);
                    if (maxItemsPerBox >= globalStopCount)
                    {
                        ceilingReached = true;
                        break;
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

                    if (effectiveCap == maxItemsPerBox && hasBest && sortedTemplates[t].Volume >= bestTemplateInfo.Volume)
                    {
                        continue;
                    }

                    EvaluateTemplate(in sortedTemplates[t], effectiveCap);
                }
            }
        }
        finally
        {
            if (rentedCaps != null)
            {
                ArrayPool<int>.Shared.Return(rentedCaps);
            }
        }

        if (!hasBest || maxItemsPerBox == 0)
        {
            return null;
        }

        int maxContainers = options.MaxContainers;
        int fullBoxes = bulkQuantity / maxItemsPerBox;
        int remQty = bulkQuantity % maxItemsPerBox;

        int boxesToEmit = Math.Min(fullBoxes, maxContainers);
        var containers = new List<PackedContainer>(boxesToEmit + 4);

        if (boxesToEmit > 0)
        {
            var containerSpec = new PackingContainerSpec(bestTemplateInfo.Template.Id, bestTemplateInfo.Template.Length, bestTemplateInfo.Template.Width, bestTemplateInfo.Template.Height);
            var itemSpec = new PackingItemSpec(bulkItem.Id, bulkItem.Dim1, bulkItem.Dim2, bulkItem.Dim3, bestTestCount, bulkOrient);
            var placementsBuf = new PackedItemPlacement[bestTestCount];
            FastEbAfitPacker.Pack(in containerSpec, MemoryMarshal.CreateReadOnlySpan(ref itemSpec, 1), placementsBuf, out int written);

            int kept = Math.Min(written, maxItemsPerBox);
            var trimmedPlacements = new PackedItemPlacement[kept];
            Array.Copy(placementsBuf, 0, trimmedPlacements, 0, kept);

            decimal boxWeight = unitWeight * kept;
            decimal utilization = bestTemplateInfo.Volume > 0m ? (unitVol * kept / bestTemplateInfo.Volume) * 100m : 0m;

            for (int b = 0; b < boxesToEmit; b++)
            {
                containers.Add(new PackedContainer(
                    bestTemplateInfo.Template,
                    bestTemplateInfo.Template.Length,
                    bestTemplateInfo.Template.Width,
                    bestTemplateInfo.Template.Height,
                    boxWeight,
                    utilization,
                    IsOversized: false,
                    trimmedPlacements));
            }
        }

        int unemittedBulk = (fullBoxes - boxesToEmit) * maxItemsPerBox + remQty;
        var remainingSpecs = new List<WeightedItemSpec>(otherItems.Count + (unemittedBulk > 0 ? 1 : 0));
        if (unemittedBulk > 0)
        {
            remainingSpecs.Add(bulkItem with { Quantity = unemittedBulk });
        }
        remainingSpecs.AddRange(otherItems);

        if (remainingSpecs.Count == 0)
        {
            return new MultiContainerPackResult(
                IsSuccessful: true,
                ErrorMessage: null,
                Containers: containers,
                UnpackedItems: Array.Empty<WeightedItemSpec>(),
                TotalWeight: totalWeight,
                TotalItemVolume: totalItemVolume);
        }

        if (containers.Count >= maxContainers)
        {
            return new MultiContainerPackResult(
                IsSuccessful: false,
                ErrorMessage: $"Max container limit ({maxContainers}) reached with {CountTotalUnits(remainingSpecs)} remaining units.",
                Containers: containers,
                UnpackedItems: ExpandRemainingAsSpecs(remainingSpecs),
                TotalWeight: totalWeight,
                TotalItemVolume: totalItemVolume);
        }

        var remMetas = ExpandToUnitMetas(remainingSpecs);
        var remOptions = options with { MaxContainers = maxContainers - containers.Count, EnableBulkOptimization = false };
        var remResult = PackUnits(remMetas, sortedTemplates, remOptions, totalWeight, totalItemVolume);
        containers.AddRange(remResult.Containers);

        return new MultiContainerPackResult(
            remResult.IsSuccessful,
            remResult.ErrorMessage,
            containers,
            remResult.UnpackedItems,
            totalWeight,
            totalItemVolume);
    }

    private static MultiContainerPackResult PackUnits(
        List<UnitMeta> allUnits,
        TemplateInfo[] sortedTemplates,
        MultiContainerOptions options,
        decimal totalWeight,
        decimal totalItemVolume)
    {
        var containers = new List<PackedContainer>();
        var packable = new List<UnitMeta>(allUnits.Count);
        var oversize = new List<UnitMeta>();
        List<UnitMeta>? unorientable = null;

        for (int i = 0; i < allUnits.Count; i++)
        {
            var u = allUnits[i];
            if (u.AllowedOrientations == ItemOrientations.None)
            {
                (unorientable ??= new List<UnitMeta>()).Add(u);
            }
            else if (FitsAnyTemplate(in u, sortedTemplates))
            {
                packable.Add(u);
            }
            else
            {
                oversize.Add(u);
            }
        }

        // Single-container fast pass when no oversize units or enough budget remains
        if (packable.Count > 0 && containers.Count + oversize.Count < options.MaxContainers)
        {
            if (TryPackSingleContainer(packable, sortedTemplates, out var singleContainer))
            {
                containers.Add(singleContainer);
                packable.Clear();
            }
        }

        // Multi-container pass
        if (packable.Count > 0)
        {
            int multiBudget = Math.Max(0, options.MaxContainers - oversize.Count);
            if (multiBudget > 0)
            {
                PackMultipleContainers(packable, sortedTemplates, options, multiBudget, containers);
            }
        }

        // Emit oversize containers up to MaxContainers
        int emittedOversize = 0;
        while (emittedOversize < oversize.Count && containers.Count < options.MaxContainers)
        {
            var oversizeUnit = oversize[emittedOversize];
            containers.Add(CreateOversizeContainer(in oversizeUnit));
            emittedOversize++;
        }

        int unorientableCount = unorientable?.Count ?? 0;
        int limitUnpackedCount = packable.Count + (oversize.Count - emittedOversize);
        var unpacked = new List<WeightedItemSpec>(limitUnpackedCount + unorientableCount);
        for (int i = 0; i < packable.Count; i++)
        {
            var u = packable[i];
            unpacked.Add(new WeightedItemSpec(u.OrigId, u.Dim1, u.Dim2, u.Dim3, u.Weight, 1, u.AllowedOrientations));
        }
        for (int i = emittedOversize; i < oversize.Count; i++)
        {
            var u = oversize[i];
            unpacked.Add(new WeightedItemSpec(u.OrigId, u.Dim1, u.Dim2, u.Dim3, u.Weight, 1, u.AllowedOrientations));
        }
        if (unorientable != null)
        {
            for (int i = 0; i < unorientable.Count; i++)
            {
                var u = unorientable[i];
                unpacked.Add(new WeightedItemSpec(u.OrigId, u.Dim1, u.Dim2, u.Dim3, u.Weight, 1, u.AllowedOrientations));
            }
        }

        bool success = unpacked.Count == 0;
        string? error = null;
        if (!success)
        {
            if (unorientableCount > 0 && limitUnpackedCount == 0)
            {
                error = $"{unorientableCount} item(s) have no allowed orientations (ItemOrientations.None) and cannot be packed.";
            }
            else if (unorientableCount > 0)
            {
                error = $"{unpacked.Count} item(s) could not be packed ({unorientableCount} with no allowed orientations, {limitUnpackedCount} exceeding MaxContainers ({options.MaxContainers})).";
            }
            else
            {
                error = $"{unpacked.Count} item(s) could not be packed within MaxContainers ({options.MaxContainers}).";
            }
        }

        return new MultiContainerPackResult(success, error, containers, unpacked, totalWeight, totalItemVolume);
    }

    private static bool TryPackSingleContainer(
        List<UnitMeta> packable,
        TemplateInfo[] sortedTemplates,
        out PackedContainer container)
    {
        container = default!;

        decimal totalVol = 0m;
        decimal totalWeight = 0m;
        decimal maxA = 0m, maxB = 0m, maxC = 0m;
        bool allFree = true;

        int n = packable.Count;
        var specs = new PackingItemSpec[n];
        for (int i = 0; i < n; i++)
        {
            var u = packable[i];
            specs[i] = new PackingItemSpec(i, u.Dim1, u.Dim2, u.Dim3, 1, u.AllowedOrientations);
            totalVol += u.Volume;
            totalWeight += u.Weight;
            if (u.SortedA > maxA) maxA = u.SortedA;
            if (u.SortedB > maxB) maxB = u.SortedB;
            if (u.SortedC > maxC) maxC = u.SortedC;
            if (u.AllowedOrientations != ItemOrientations.All)
            {
                allFree = false;
            }
        }

        var placements = new PackedItemPlacement[n];
        for (int t = 0; t < sortedTemplates.Length; t++)
        {
            ref readonly var ti = ref sortedTemplates[t];
            if (ti.EffectiveMaxWeight > 0m && totalWeight > ti.EffectiveMaxWeight)
            {
                continue;
            }
            if (ti.Volume < totalVol)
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
                for (int i = 0; i < n; i++)
                {
                    var u = packable[i];
                    if (u.AllowedOrientations != ItemOrientations.All && !FitsTemplateDimensions(in u, in ti))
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

            var cSpec = new PackingContainerSpec(ti.Template.Id, ti.Template.Length, ti.Template.Width, ti.Template.Height);
            var summary = FastEbAfitPacker.Pack(in cSpec, specs, placements, out int written);
            if (!summary.IsCompletePack || written != n)
            {
                continue;
            }

            var remapped = new PackedItemPlacement[written];
            for (int i = 0; i < written; i++)
            {
                var p = placements[i];
                remapped[i] = p with { Id = packable[p.Id].OrigId };
            }

            decimal util = ti.Volume > 0m ? (totalVol / ti.Volume) * 100m : 0m;
            container = new PackedContainer(
                ti.Template,
                ti.Template.Length,
                ti.Template.Width,
                ti.Template.Height,
                totalWeight,
                util,
                IsOversized: false,
                remapped);
            return true;
        }

        return false;
    }

    private static void PackMultipleContainers(
        List<UnitMeta> remaining,
        TemplateInfo[] sortedTemplates,
        MultiContainerOptions options,
        int maxContainers,
        List<PackedContainer> containers)
    {
        // Largest-volume-first ("Rocks in a Jar")
        remaining.Sort((a, b) => b.Volume.CompareTo(a.Volume));

        int initialLimit = Math.Max(1, options.InitialCandidateLimit);
        int maxAdaptive = Math.Max(initialLimit, options.MaxAdaptiveCandidateLimit);
        int bufferSize = Math.Min(remaining.Count, maxAdaptive);

        var candSpecsBuf = ArrayPool<PackingItemSpec>.Shared.Rent(bufferSize);
        var candIndicesBuf = ArrayPool<int>.Shared.Rent(bufferSize);
        var baseCandSpecsBuf = ArrayPool<PackingItemSpec>.Shared.Rent(bufferSize);
        var basePrefixVol = ArrayPool<decimal>.Shared.Rent(bufferSize + 1);
        var basePrefixWeight = ArrayPool<decimal>.Shared.Rent(bufferSize + 1);
        var baseHeaviestPrefix = ArrayPool<decimal>.Shared.Rent(bufferSize + 1);
        var sortedLightestWeights = ArrayPool<decimal>.Shared.Rent(bufferSize);
        var sortedHeaviestWeights = ArrayPool<decimal>.Shared.Rent(bufferSize);
        var placementsBuf = ArrayPool<PackedItemPlacement>.Shared.Rent(bufferSize);
        var keptIndicesBuf = ArrayPool<int>.Shared.Rent(bufferSize);
        var packedMask = ArrayPool<bool>.Shared.Rent(remaining.Count);

        try
        {
            while (remaining.Count > 0 && containers.Count < maxContainers)
            {
                int remCount = remaining.Count;
                decimal maxA = 0m, maxB = 0m, maxC = 0m;
                bool allRemainingFree = true;
                for (int i = 0; i < remCount; i++)
                {
                    var u = remaining[i];
                    if (u.SortedA > maxA) maxA = u.SortedA;
                    if (u.SortedB > maxB) maxB = u.SortedB;
                    if (u.SortedC > maxC) maxC = u.SortedC;
                    if (u.AllowedOrientations != ItemOrientations.All)
                    {
                        allRemainingFree = false;
                    }
                }

                int passCount = remCount > initialLimit && maxAdaptive > initialLimit ? 2 : 1;
                int bestTemplateIdx = -1;
                int bestPackedCount = 0;
                int winningCandLimit = 0;
                decimal bestUtilization = 0m;
                PackedItemPlacement[]? bestPlacements = null;
                int[]? bestPackedRemIndices = null;
                decimal bestWeight = 0m;

                for (int pass = 0; pass < passCount; pass++)
                {
                    int candLimit = pass == 0 ? Math.Min(remCount, initialLimit) : Math.Min(remCount, maxAdaptive);

                    // Precompute base slice once per outer iteration for templates that fit all remaining dims
                    int baseCount = candLimit;
                    basePrefixVol[0] = 0m;
                    basePrefixWeight[0] = 0m;
                    for (int i = 0; i < baseCount; i++)
                    {
                        var u = remaining[i];
                        baseCandSpecsBuf[i] = new PackingItemSpec(i, u.Dim1, u.Dim2, u.Dim3, 1, u.AllowedOrientations);
                        basePrefixVol[i + 1] = basePrefixVol[i] + u.Volume;
                        basePrefixWeight[i + 1] = basePrefixWeight[i] + u.Weight;
                        sortedHeaviestWeights[i] = u.Weight;
                    }
                    Array.Sort(sortedHeaviestWeights, 0, baseCount);
                    baseHeaviestPrefix[0] = 0m;
                    for (int i = 0; i < baseCount; i++)
                    {
                        baseHeaviestPrefix[i + 1] = baseHeaviestPrefix[i] + sortedHeaviestWeights[baseCount - 1 - i];
                    }

                    for (int t = 0; t < sortedTemplates.Length; t++)
                    {
                        ref readonly var ti = ref sortedTemplates[t];
                        if (maxA > ti.SortedA || maxB > ti.SortedB || maxC > ti.SortedC)
                        {
                            // Still allow templates that fit at least one item in remaining
                        }

                        // Early stop if we already packed all remaining items and larger templates can only have <= utilization
                        if (bestPackedCount == remCount && ti.Volume >= sortedTemplates[bestTemplateIdx].Volume)
                        {
                            break;
                        }

                        int candCount;
                        bool usedBaseSlice;
                        if (allRemainingFree)
                        {
                            usedBaseSlice = maxA <= ti.SortedA && maxB <= ti.SortedB && maxC <= ti.SortedC;
                        }
                        else
                        {
                            usedBaseSlice = true;
                            for (int i = 0; i < baseCount; i++)
                            {
                                var u = remaining[i];
                                if (!FitsTemplateDimensions(in u, in ti))
                                {
                                    usedBaseSlice = false;
                                    break;
                                }
                            }
                        }
                        decimal templateVolLimit = ti.Volume * 3.0m;

                        if (usedBaseSlice)
                        {
                            candCount = UpperBoundPrefix(basePrefixVol, baseCount, templateVolLimit);
                            if (candCount == 0)
                            {
                                continue;
                            }
                        }
                        else
                        {
                            candCount = 0;
                            decimal volAcc = 0m;
                            for (int i = 0; i < remCount && candCount < candLimit; i++)
                            {
                                var u = remaining[i];
                                if (!FitsTemplateDimensions(in u, in ti))
                                {
                                    continue;
                                }

                                candIndicesBuf[candCount] = i;
                                candSpecsBuf[candCount] = new PackingItemSpec(i, u.Dim1, u.Dim2, u.Dim3, 1, u.AllowedOrientations);
                                sortedLightestWeights[candCount] = u.Weight;
                                sortedHeaviestWeights[candCount] = u.Weight;
                                candCount++;
                                volAcc += u.Volume;
                                if (volAcc > templateVolLimit)
                                {
                                    break;
                                }
                            }

                            if (candCount == 0)
                            {
                                continue;
                            }
                        }

                        // Upper bound by volume (smallest fitting items)
                        int maxByVol = 0;
                        if (usedBaseSlice)
                        {
                            // Since remaining is sorted descending by volume, take from end of candCount slice for smallest volumes
                            decimal vAcc = 0m;
                            for (int i = candCount - 1; i >= 0; i--)
                            {
                                vAcc += remaining[i].Volume;
                                if (vAcc <= ti.Volume)
                                {
                                    maxByVol++;
                                }
                                else
                                {
                                    break;
                                }
                            }
                        }
                        else
                        {
                            decimal vAcc = 0m;
                            for (int i = candCount - 1; i >= 0; i--)
                            {
                                vAcc += remaining[candIndicesBuf[i]].Volume;
                                if (vAcc <= ti.Volume)
                                {
                                    maxByVol++;
                                }
                                else
                                {
                                    break;
                                }
                            }
                        }

                        if (maxByVol == 0)
                        {
                            continue;
                        }

                        int maxByWeight = candCount;
                        bool needsWeightCheck = false;
                        if (ti.EffectiveMaxWeight > 0m)
                        {
                            if (usedBaseSlice)
                            {
                                // Check lightest weights in candCount slice
                                for (int i = 0; i < candCount; i++)
                                {
                                    sortedLightestWeights[i] = remaining[i].Weight;
                                }
                            }

                            Array.Sort(sortedLightestWeights, 0, candCount);
                            maxByWeight = 0;
                            decimal wAcc = 0m;
                            for (int i = 0; i < candCount; i++)
                            {
                                wAcc += sortedLightestWeights[i];
                                if (wAcc <= ti.EffectiveMaxWeight)
                                {
                                    maxByWeight++;
                                }
                                else
                                {
                                    break;
                                }
                            }

                            if (maxByWeight == 0)
                            {
                                continue;
                            }

                            int heavyCheckCount = Math.Min(maxByVol, candCount);
                            decimal heaviestSum = 0m;
                            if (usedBaseSlice && candCount == baseCount)
                            {
                                heaviestSum = baseHeaviestPrefix[heavyCheckCount];
                            }
                            else
                            {
                                for (int i = 0; i < heavyCheckCount; i++)
                                {
                                    heaviestSum += sortedLightestWeights[candCount - 1 - i];
                                }
                            }

                            needsWeightCheck = heaviestSum > ti.EffectiveMaxWeight;
                        }

                        int upperCount = Math.Min(maxByVol, maxByWeight);
                        if (upperCount < bestPackedCount)
                        {
                            continue;
                        }

                        if (upperCount == bestPackedCount && bestPackedCount > 0)
                        {
                            // Max possible packed volume with upperCount items (largest upperCount candidates)
                            decimal topVol = 0m;
                            if (usedBaseSlice)
                            {
                                topVol = basePrefixVol[upperCount];
                            }
                            else
                            {
                                for (int i = 0; i < upperCount; i++)
                                {
                                    topVol += remaining[candIndicesBuf[i]].Volume;
                                }
                            }

                            decimal upperUtil = ti.Volume > 0m ? Math.Min(100m, (topVol / ti.Volume) * 100m) : 0m;
                            if (upperUtil <= bestUtilization + 0.01m)
                            {
                                continue;
                            }
                        }

                        var candSpan = usedBaseSlice
                            ? baseCandSpecsBuf.AsSpan(0, candCount)
                            : candSpecsBuf.AsSpan(0, candCount);
                        var cSpec = new PackingContainerSpec(ti.Template.Id, ti.Template.Length, ti.Template.Width, ti.Template.Height);

                        if (!needsWeightCheck)
                        {
                            var summary = FastEbAfitPacker.PackCountOnly(in cSpec, candSpan);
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
                                bestPackedCount = summary.PackedCount;
                                winningCandLimit = candLimit;
                                bestUtilization = util;
                                bestPlacements = null; // Materialize only after winning template is picked
                                bestPackedRemIndices = null;
                            }
                        }
                        else
                        {
                            var summary = FastEbAfitPacker.Pack(in cSpec, candSpan, placementsBuf, out int written);
                            if (written == 0)
                            {
                                continue;
                            }

                            decimal sumWeight = 0m;
                            for (int i = 0; i < written; i++)
                            {
                                sumWeight += remaining[placementsBuf[i].Id].Weight;
                            }

                            if (sumWeight <= ti.EffectiveMaxWeight)
                            {
                                decimal util = ti.Volume > 0m ? (summary.PackedVolume / ti.Volume) * 100m : 0m;
                                bool better = written > bestPackedCount
                                    || (written == bestPackedCount && util > bestUtilization + 0.01m);

                                if (better)
                                {
                                    bestTemplateIdx = t;
                                    bestPackedCount = written;
                                    bestUtilization = util;
                                    bestWeight = sumWeight;
                                    bestPlacements = new PackedItemPlacement[written];
                                    bestPackedRemIndices = new int[written];
                                    for (int i = 0; i < written; i++)
                                    {
                                        var p = placementsBuf[i];
                                        bestPackedRemIndices[i] = p.Id;
                                        bestPlacements[i] = p with { Id = remaining[p.Id].OrigId };
                                    }
                                }
                            }
                            else
                            {
                                // Trim heaviest items greedily until weight <= EffectiveMaxWeight
                                for (int i = 0; i < written; i++)
                                {
                                    keptIndicesBuf[i] = i;
                                }
                                Array.Sort(keptIndicesBuf, 0, written, Comparer<int>.Create((a, b) =>
                                    remaining[placementsBuf[b].Id].Weight.CompareTo(remaining[placementsBuf[a].Id].Weight)));

                                int keptCount = 0;
                                decimal keptWeight = 0m;
                                decimal keptVol = 0m;
                                decimal trimMaxA = 0m, trimMaxB = 0m, trimMaxC = 0m;
                                bool trimAllFree = true;
                                int[] tempKeptPos = new int[written];

                                for (int k = 0; k < written; k++)
                                {
                                    int pos = keptIndicesBuf[k];
                                    var u = remaining[placementsBuf[pos].Id];
                                    if (keptWeight + u.Weight <= ti.EffectiveMaxWeight)
                                    {
                                        tempKeptPos[keptCount++] = pos;
                                        keptWeight += u.Weight;
                                        keptVol += u.Volume;
                                        if (u.SortedA > trimMaxA) trimMaxA = u.SortedA;
                                        if (u.SortedB > trimMaxB) trimMaxB = u.SortedB;
                                        if (u.SortedC > trimMaxC) trimMaxC = u.SortedC;
                                        if (u.AllowedOrientations != ItemOrientations.All)
                                        {
                                            trimAllFree = false;
                                        }
                                    }
                                }

                                if (keptCount == 0)
                                {
                                    continue;
                                }

                                int chosenTemplateIdx = t;
                                PackedItemPlacement[] chosenPlacements;
                                int[] chosenRemIndices;
                                decimal chosenUtil = ti.Volume > 0m ? (keptVol / ti.Volume) * 100m : 0m;

                                bool downsized = false;
                                if (options.DownsizeWeightTrimmedContainers && keptCount < written)
                                {
                                    var trimmedSpecs = new PackingItemSpec[keptCount];
                                    for (int i = 0; i < keptCount; i++)
                                    {
                                        int remIdx = placementsBuf[tempKeptPos[i]].Id;
                                        var u = remaining[remIdx];
                                        trimmedSpecs[i] = new PackingItemSpec(remIdx, u.Dim1, u.Dim2, u.Dim3, 1, u.AllowedOrientations);
                                    }

                                    for (int s = 0; s < t; s++)
                                    {
                                        ref readonly var smallTi = ref sortedTemplates[s];
                                        if (smallTi.Volume >= ti.Volume || smallTi.Volume < keptVol)
                                        {
                                            continue;
                                        }
                                        if (smallTi.EffectiveMaxWeight > 0m && keptWeight > smallTi.EffectiveMaxWeight)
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
                                            for (int i = 0; i < keptCount; i++)
                                            {
                                                var u = remaining[trimmedSpecs[i].Id];
                                                if (u.AllowedOrientations != ItemOrientations.All && !FitsTemplateDimensions(in u, in smallTi))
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

                                        var sSpec = new PackingContainerSpec(smallTi.Template.Id, smallTi.Template.Length, smallTi.Template.Width, smallTi.Template.Height);
                                        var sSummary = FastEbAfitPacker.PackCountOnly(in sSpec, trimmedSpecs);
                                        if (sSummary.PackedCount == keptCount)
                                        {
                                            var sPlacements = new PackedItemPlacement[keptCount];
                                            FastEbAfitPacker.Pack(in sSpec, trimmedSpecs, sPlacements, out int sWritten);
                                            if (sWritten == keptCount)
                                            {
                                                chosenTemplateIdx = s;
                                                chosenUtil = smallTi.Volume > 0m ? (keptVol / smallTi.Volume) * 100m : 0m;
                                                chosenPlacements = new PackedItemPlacement[keptCount];
                                                chosenRemIndices = new int[keptCount];
                                                for (int i = 0; i < keptCount; i++)
                                                {
                                                    var p = sPlacements[i];
                                                    chosenRemIndices[i] = p.Id;
                                                    chosenPlacements[i] = p with { Id = remaining[p.Id].OrigId };
                                                }

                                                downsized = true;
                                                bool isBetterDownsized = keptCount > bestPackedCount
                                                    || (keptCount == bestPackedCount && chosenUtil > bestUtilization + 0.01m);
                                                if (isBetterDownsized)
                                                {
                                                    bestTemplateIdx = chosenTemplateIdx;
                                                    bestPackedCount = keptCount;
                                                    bestUtilization = chosenUtil;
                                                    bestWeight = keptWeight;
                                                    bestPlacements = chosenPlacements;
                                                    bestPackedRemIndices = chosenRemIndices;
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
                                        chosenPlacements = new PackedItemPlacement[keptCount];
                                        chosenRemIndices = new int[keptCount];
                                        for (int i = 0; i < keptCount; i++)
                                        {
                                            var p = placementsBuf[tempKeptPos[i]];
                                            chosenRemIndices[i] = p.Id;
                                            chosenPlacements[i] = p with { Id = remaining[p.Id].OrigId };
                                        }

                                        bestTemplateIdx = chosenTemplateIdx;
                                        bestPackedCount = keptCount;
                                        bestUtilization = chosenUtil;
                                        bestWeight = keptWeight;
                                        bestPlacements = chosenPlacements;
                                        bestPackedRemIndices = chosenRemIndices;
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
                if (bestPlacements == null || bestPackedRemIndices == null)
                {
                    // Materialize winner now via Pack
                    int candCount = 0;
                    decimal volAcc = 0m;
                    decimal templateVolLimit = winTi.Volume * 3.0m;
                    int candLimit = Math.Min(remCount, winningCandLimit);
                    for (int i = 0; i < remCount && candCount < candLimit; i++)
                    {
                        var u = remaining[i];
                        if (!FitsTemplateDimensions(in u, in winTi))
                        {
                            continue;
                        }

                        candSpecsBuf[candCount++] = new PackingItemSpec(i, u.Dim1, u.Dim2, u.Dim3, 1, u.AllowedOrientations);
                        volAcc += u.Volume;
                        if (volAcc > templateVolLimit)
                        {
                            break;
                        }
                    }

                    var winSpec = new PackingContainerSpec(winTi.Template.Id, winTi.Template.Length, winTi.Template.Width, winTi.Template.Height);
                    FastEbAfitPacker.Pack(in winSpec, candSpecsBuf.AsSpan(0, candCount), placementsBuf, out int written);
                    bestPlacements = new PackedItemPlacement[written];
                    bestPackedRemIndices = new int[written];
                    bestWeight = 0m;
                    decimal winVol = 0m;
                    for (int i = 0; i < written; i++)
                    {
                        var p = placementsBuf[i];
                        bestPackedRemIndices[i] = p.Id;
                        bestPlacements[i] = p with { Id = remaining[p.Id].OrigId };
                        bestWeight += remaining[p.Id].Weight;
                        winVol += remaining[p.Id].Volume;
                    }
                    bestUtilization = winTi.Volume > 0m ? (winVol / winTi.Volume) * 100m : 0m;
                    bestPackedCount = written;
                }

                var winContainer = new PackedContainer(
                    winTi.Template,
                    winTi.Template.Length,
                    winTi.Template.Width,
                    winTi.Template.Height,
                    bestWeight,
                    bestUtilization,
                    IsOversized: false,
                    bestPlacements);
                containers.Add(winContainer);

                // Compact remaining in-place
                Array.Clear(packedMask, 0, remCount);
                for (int i = 0; i < bestPackedRemIndices.Length; i++)
                {
                    packedMask[bestPackedRemIndices[i]] = true;
                }

                int writePos = 0;
                for (int i = 0; i < remCount; i++)
                {
                    if (!packedMask[i])
                    {
                        remaining[writePos++] = remaining[i];
                    }
                }
                remaining.RemoveRange(writePos, remCount - writePos);

                // Identical-tail container reuse
                if (remaining.Count >= bestPackedCount && AreAllIdentical(remaining) && AllPlacementsMatch(bestPlacements, remaining[0]))
                {
                    decimal tailBoxWeight = bestPackedCount * remaining[0].Weight;
                    if (winContainer.TotalWeight == tailBoxWeight)
                    {
                        while (remaining.Count >= bestPackedCount && containers.Count < maxContainers)
                        {
                            int takeStart = remaining.Count - bestPackedCount;
                            var clonedPlacements = new PackedItemPlacement[bestPackedCount];
                            for (int i = 0; i < bestPackedCount; i++)
                            {
                                clonedPlacements[i] = bestPlacements[i] with { Id = remaining[takeStart + i].OrigId };
                            }

                            containers.Add(winContainer with { Placements = clonedPlacements });
                            remaining.RemoveRange(takeStart, bestPackedCount);
                        }
                    }
                }
            }
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(packedMask);
            ArrayPool<int>.Shared.Return(keptIndicesBuf);
            ArrayPool<PackedItemPlacement>.Shared.Return(placementsBuf);
            ArrayPool<decimal>.Shared.Return(sortedHeaviestWeights);
            ArrayPool<decimal>.Shared.Return(sortedLightestWeights);
            ArrayPool<decimal>.Shared.Return(baseHeaviestPrefix);
            ArrayPool<decimal>.Shared.Return(basePrefixWeight);
            ArrayPool<decimal>.Shared.Return(basePrefixVol);
            ArrayPool<PackingItemSpec>.Shared.Return(baseCandSpecsBuf);
            ArrayPool<int>.Shared.Return(candIndicesBuf);
            ArrayPool<PackingItemSpec>.Shared.Return(candSpecsBuf);
        }
    }

    private static int UpperBoundPrefix(decimal[] prefixSums, int count, decimal limit)
    {
        for (int i = 1; i <= count; i++)
        {
            if (prefixSums[i] > limit)
            {
                return i;
            }
        }
        return count;
    }

    private static bool AreAllIdentical(List<UnitMeta> units)
    {
        if (units.Count <= 1)
        {
            return true;
        }

        var first = units[0];
        for (int i = 1; i < units.Count; i++)
        {
            var u = units[i];
            if (u.Dim1 != first.Dim1
                || u.Dim2 != first.Dim2
                || u.Dim3 != first.Dim3
                || u.Weight != first.Weight
                || u.AllowedOrientations != first.AllowedOrientations)
            {
                return false;
            }
        }
        return true;
    }

    private static bool AllPlacementsMatch(PackedItemPlacement[] placements, UnitMeta sample)
    {
        bool allFree = sample.AllowedOrientations == ItemOrientations.All;
        for (int i = 0; i < placements.Length; i++)
        {
            var p = placements[i];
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
    private static bool FitsTemplateDimensions(in UnitMeta unit, in TemplateInfo ti)
    {
        if (unit.AllowedOrientations == ItemOrientations.All)
        {
            return unit.SortedA <= ti.SortedA && unit.SortedB <= ti.SortedB && unit.SortedC <= ti.SortedC;
        }

        return OrientationMath.FitsContainer(
            unit.Dim1,
            unit.Dim2,
            unit.Dim3,
            unit.AllowedOrientations,
            ti.Template.Length,
            ti.Template.Width,
            ti.Template.Height);
    }

    private static bool FitsAnyTemplate(in UnitMeta unit, TemplateInfo[] sortedTemplates)
    {
        for (int t = 0; t < sortedTemplates.Length; t++)
        {
            ref readonly var ti = ref sortedTemplates[t];
            if (ti.EffectiveMaxWeight > 0m && unit.Weight > ti.EffectiveMaxWeight)
            {
                continue;
            }

            if (FitsTemplateDimensions(in unit, in ti))
            {
                return true;
            }
        }

        return false;
    }

    private static PackedContainer CreateOversizeContainer(in UnitMeta unit)
    {
        if (!OrientationMath.TryChooseOversizeOrientation(
            unit.Dim1,
            unit.Dim2,
            unit.Dim3,
            unit.AllowedOrientations,
            out decimal px,
            out decimal py,
            out decimal pz))
        {
            throw new InvalidOperationException("Cannot create an oversized container for an item with no allowed orientations.");
        }

        var placement = new PackedItemPlacement(
            unit.OrigId,
            unit.Dim1,
            unit.Dim2,
            unit.Dim3,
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
            TotalWeight: unit.Weight,
            VolumeUtilizationPercent: 100m,
            IsOversized: true,
            Placements: new[] { placement });
    }

    private static int SafeCap(decimal numerator, decimal denominator, int maxCap)
    {
        if (denominator <= 0m)
        {
            return maxCap;
        }

        decimal quotient = decimal.Floor(numerator / denominator);
        if (quotient <= 0m)
        {
            return 0;
        }

        return quotient >= maxCap ? maxCap : (int)quotient;
    }

    private static (decimal A, decimal B, decimal C) SortDimsAscending(decimal a, decimal b, decimal c)
    {
        if (a > b) (a, b) = (b, a);
        if (b > c) (b, c) = (c, b);
        if (a > b) (a, b) = (b, a);
        return (a, b, c);
    }

    private static int CountTotalUnits(IReadOnlyList<WeightedItemSpec> items)
    {
        int total = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Quantity > 0 && items[i].Dim1 > 0m && items[i].Dim2 > 0m && items[i].Dim3 > 0m)
            {
                total += items[i].Quantity;
            }
        }
        return total;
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
