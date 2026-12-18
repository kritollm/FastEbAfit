#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using CromulentBisgetti.ContainerPacking.Entities;
using Xunit;

namespace FastEbAfit.Tests;

internal static class GeometryTestAssertions
{
    public static void AssertGeometricallyValid(
        in PackingContainerSpec container,
        IReadOnlyList<PackingItemSpec> inputs,
        IReadOnlyList<PackedItemPlacement> placements)
    {
        var remainingCounts = new Dictionary<int, int>();
        var dimsById = new Dictionary<int, decimal[]>();
        foreach (var item in inputs)
        {
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            remainingCounts[item.Id] = remainingCounts.TryGetValue(item.Id, out int c) ? c + item.Quantity : item.Quantity;
            dimsById[item.Id] = SortedDims(item.Dim1, item.Dim2, item.Dim3);
        }

        const decimal eps = 0.0001m;

        for (int i = 0; i < placements.Count; i++)
        {
            var p = placements[i];
            Assert.True(remainingCounts.TryGetValue(p.Id, out int rem) && rem > 0, $"Unexpected or over-packed item id {p.Id}.");
            remainingCounts[p.Id] = rem - 1;

            // Exact dimension permutation preservation
            decimal[] expected = dimsById[p.Id];
            decimal[] origDims = SortedDims(p.Dim1, p.Dim2, p.Dim3);
            decimal[] packedDims = SortedDims(p.PackDimX, p.PackDimY, p.PackDimZ);
            for (int d = 0; d < 3; d++)
            {
                Assert.True(Math.Abs(expected[d] - origDims[d]) <= eps, $"Original dimension mismatch for item {p.Id}.");
                Assert.True(Math.Abs(expected[d] - packedDims[d]) <= eps, $"Packed orientation dimension mismatch for item {p.Id}.");
            }

            // Strictly within container bounds (EB-AFIT: X=Length, Y=Height, Z=Width)
            Assert.True(p.CoordX >= -eps, $"CoordX < 0 for item {p.Id}: {p.CoordX}");
            Assert.True(p.CoordY >= -eps, $"CoordY < 0 for item {p.Id}: {p.CoordY}");
            Assert.True(p.CoordZ >= -eps, $"CoordZ < 0 for item {p.Id}: {p.CoordZ}");
            Assert.True(p.CoordX + p.PackDimX <= container.Length + eps, $"X overflow for item {p.Id}: {p.CoordX + p.PackDimX} > {container.Length}");
            Assert.True(p.CoordY + p.PackDimY <= container.Height + eps, $"Y overflow for item {p.Id}: {p.CoordY + p.PackDimY} > {container.Height}");
            Assert.True(p.CoordZ + p.PackDimZ <= container.Width + eps, $"Z overflow for item {p.Id}: {p.CoordZ + p.PackDimZ} > {container.Width}");
        }

        // Pairwise zero overlap
        for (int i = 0; i < placements.Count; i++)
        {
            var a = placements[i];
            for (int j = i + 1; j < placements.Count; j++)
            {
                var b = placements[j];
                bool overlapX = a.CoordX + a.PackDimX > b.CoordX + eps && b.CoordX + b.PackDimX > a.CoordX + eps;
                bool overlapY = a.CoordY + a.PackDimY > b.CoordY + eps && b.CoordY + b.PackDimY > a.CoordY + eps;
                bool overlapZ = a.CoordZ + a.PackDimZ > b.CoordZ + eps && b.CoordZ + b.PackDimZ > a.CoordZ + eps;
                Assert.False(overlapX && overlapY && overlapZ,
                    $"Items {a.Id} and {b.Id} overlap: A=({a.CoordX},{a.CoordY},{a.CoordZ} + {a.PackDimX}x{a.PackDimY}x{a.PackDimZ}) vs B=({b.CoordX},{b.CoordY},{b.CoordZ} + {b.PackDimX}x{b.PackDimY}x{b.PackDimZ})");
            }
        }
    }

    public static void AssertCromulentResultValid(Container container, IReadOnlyList<Item> inputs, AlgorithmPackingResult result)
    {
        var spec = new PackingContainerSpec(container.ID, container.Length, container.Width, container.Height);
        var specInputs = inputs.Select(i => new PackingItemSpec(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToArray();
        var placements = result.PackedItems
            .Select(p => new PackedItemPlacement(p.ID, p.Dim1, p.Dim2, p.Dim3, p.CoordX, p.CoordY, p.CoordZ, p.PackDimX, p.PackDimY, p.PackDimZ))
            .ToArray();

        AssertGeometricallyValid(in spec, specInputs, placements);
    }

    public static decimal[] SortedDims(decimal a, decimal b, decimal c)
    {
        var arr = new[] { a, b, c };
        Array.Sort(arr);
        return arr;
    }
}
