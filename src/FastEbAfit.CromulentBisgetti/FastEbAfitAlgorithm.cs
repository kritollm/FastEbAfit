#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using CromulentBisgetti.ContainerPacking.Algorithms;
using CromulentBisgetti.ContainerPacking.Entities;

namespace FastEbAfit.CromulentBisgetti;

/// <summary>
/// Unofficial drop-in <see cref="IPackingAlgorithm"/> adapter backed by <see cref="FastEbAfitPacker"/>.
/// Not affiliated with or endorsed by CromulentBisgetti or David Chapman.
/// </summary>
public sealed class FastEbAfitAlgorithm : IPackingAlgorithm
{
    /// <inheritdoc />
    public AlgorithmPackingResult Run(Container container, List<Item> items)
    {
        return FastEbAfitAdapter.Run(container, items);
    }
}

/// <summary>
/// Static drop-in helper mirroring <c>CromulentBisgetti.ContainerPacking.Algorithms.EB_AFIT.Run</c>
/// without mutating input <see cref="Item"/> instances.
/// </summary>
public static class FastEbAfitAdapter
{
    /// <summary>
    /// Packs <paramref name="items"/> into <paramref name="container"/> using <see cref="FastEbAfitPacker"/>.
    /// Does not mutate the input <see cref="Item"/> objects.
    /// </summary>
    public static AlgorithmPackingResult Run(Container container, IReadOnlyList<Item> items)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(items);

        long startTimestamp = Stopwatch.GetTimestamp();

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

            int totalExpanded = 0;
            for (int i = 0; i < specCount; i++)
            {
                var item = items[i];
                int qty = item.Quantity;
                specs[i] = new PackingItemSpec(item.ID, item.Dim1, item.Dim2, item.Dim3, qty);
                if (qty > 0)
                {
                    totalExpanded = checked(totalExpanded + qty);
                }
            }

            var containerSpec = new PackingContainerSpec(container.ID, container.Length, container.Width, container.Height);

            Span<PackedItemPlacement> placements = totalExpanded <= 32
                ? stackalloc PackedItemPlacement[totalExpanded]
                : (rentedPlacements = ArrayPool<PackedItemPlacement>.Shared.Rent(totalExpanded)).AsSpan(0, totalExpanded);

            var summary = FastEbAfitPacker.Pack(in containerSpec, specs, placements, packedPerSpec, out int written);

            var packedItems = new List<Item>(written);
            for (int i = 0; i < written; i++)
            {
                ref readonly var p = ref placements[i];
                packedItems.Add(new Item(p.Id, p.Dim1, p.Dim2, p.Dim3, 1)
                {
                    IsPacked = true,
                    CoordX = p.CoordX,
                    CoordY = p.CoordY,
                    CoordZ = p.CoordZ,
                    PackDimX = p.PackDimX,
                    PackDimY = p.PackDimY,
                    PackDimZ = p.PackDimZ
                });
            }

            var unpackedItems = new List<Item>(Math.Max(0, summary.UnpackedCount));
            for (int i = 0; i < specCount; i++)
            {
                var orig = items[i];
                if (orig.Quantity <= 0)
                {
                    continue;
                }

                int remaining = orig.Quantity - packedPerSpec[i];
                for (int r = 0; r < remaining; r++)
                {
                    unpackedItems.Add(new Item(orig.ID, orig.Dim1, orig.Dim2, orig.Dim3, 1)
                    {
                        IsPacked = false
                    });
                }
            }

            long elapsedMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

            return new AlgorithmPackingResult
            {
                AlgorithmID = 1,
                AlgorithmName = "EB-AFIT",
                IsCompletePack = summary.IsCompletePack,
                PackedItems = packedItems,
                UnpackedItems = unpackedItems,
                PackTimeInMilliseconds = elapsedMs,
                PercentContainerVolumePacked = summary.PercentContainerVolumePacked,
                PercentItemVolumePacked = summary.PercentItemVolumePacked
            };
        }
        finally
        {
            if (rentedPlacements != null) ArrayPool<PackedItemPlacement>.Shared.Return(rentedPlacements);
            if (rentedPackedPerSpec != null) ArrayPool<int>.Shared.Return(rentedPackedPerSpec);
            if (rentedSpecs != null) ArrayPool<PackingItemSpec>.Shared.Return(rentedSpecs);
        }
    }
}
