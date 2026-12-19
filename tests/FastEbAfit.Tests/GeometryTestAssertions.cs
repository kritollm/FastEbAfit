#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using CromulentBisgetti.ContainerPacking.Entities;
using Xunit;

namespace FastEbAfit.Tests;

internal static class GeometryTestAssertions
{
    private const decimal GeometryEpsilon = 0.0001m;

    public static bool IsOrientationAllowed(
        decimal d1,
        decimal d2,
        decimal d3,
        decimal packDimX,
        decimal packDimY,
        decimal packDimZ,
        ItemOrientations allowed)
    {
        ItemOrientations mask = allowed & ItemOrientations.All;
        if (mask == ItemOrientations.None)
        {
            return false;
        }

        if ((mask & ItemOrientations.Dim1X_Dim2Z_Dim3Y) != 0 && packDimX == d1 && packDimY == d3 && packDimZ == d2) return true;
        if ((mask & ItemOrientations.Dim2X_Dim1Z_Dim3Y) != 0 && packDimX == d2 && packDimY == d3 && packDimZ == d1) return true;
        if ((mask & ItemOrientations.Dim1X_Dim3Z_Dim2Y) != 0 && packDimX == d1 && packDimY == d2 && packDimZ == d3) return true;
        if ((mask & ItemOrientations.Dim3X_Dim1Z_Dim2Y) != 0 && packDimX == d3 && packDimY == d2 && packDimZ == d1) return true;
        if ((mask & ItemOrientations.Dim2X_Dim3Z_Dim1Y) != 0 && packDimX == d2 && packDimY == d1 && packDimZ == d3) return true;
        if ((mask & ItemOrientations.Dim3X_Dim2Z_Dim1Y) != 0 && packDimX == d3 && packDimY == d1 && packDimZ == d2) return true;

        return false;
    }

    public static void AssertOrientationAllowed(
        decimal d1,
        decimal d2,
        decimal d3,
        decimal packDimX,
        decimal packDimY,
        decimal packDimZ,
        ItemOrientations allowed)
    {
        Assert.True(
            IsOrientationAllowed(d1, d2, d3, packDimX, packDimY, packDimZ, allowed),
            $"Placement orientation ({packDimX}, {packDimY}, {packDimZ}) [X,Y,Z] is not permitted for item ({d1}, {d2}, {d3}) with AllowedOrientations={allowed}.");
    }

    public static void AssertGeometricallyValid(
        in PackingContainerSpec container,
        IReadOnlyList<PackingItemSpec> inputs,
        IReadOnlyList<PackedItemPlacement> placements)
    {
        var supplyByKey = new Dictionary<(int Id, decimal D1, decimal D2, decimal D3), Dictionary<ItemOrientations, int>>();
        foreach (var item in inputs)
        {
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            ItemOrientations norm = item.AllowedOrientations & ItemOrientations.All;
            if (norm == ItemOrientations.None)
            {
                continue;
            }

            var key = (item.Id, item.Dim1, item.Dim2, item.Dim3);
            if (!supplyByKey.TryGetValue(key, out var maskCaps))
            {
                maskCaps = new Dictionary<ItemOrientations, int>();
                supplyByKey[key] = maskCaps;
            }

            maskCaps[norm] = maskCaps.TryGetValue(norm, out int existing) ? existing + item.Quantity : item.Quantity;
        }

        AssertContainerBoundsAndNonOverlap(in container, placements);

        var placementsByKey = new Dictionary<(int Id, decimal D1, decimal D2, decimal D3), List<PackedItemPlacement>>();
        for (int i = 0; i < placements.Count; i++)
        {
            var p = placements[i];
            var key = (p.Id, p.Dim1, p.Dim2, p.Dim3);
            Assert.True(
                supplyByKey.ContainsKey(key),
                $"Placement for item id {p.Id} ({p.Dim1}x{p.Dim2}x{p.Dim3}) has no valid packable input spec (possibly invalid dims, zero qty, or AllowedOrientations.None).");

            if (!placementsByKey.TryGetValue(key, out var list))
            {
                list = new List<PackedItemPlacement>();
                placementsByKey[key] = list;
            }

            list.Add(p);
        }

        foreach (var kv in placementsByKey)
        {
            AssertPlacementsMatchOrientationSupply(kv.Key, kv.Value, supplyByKey[kv.Key], requireExactTotalMatch: false);
        }
    }

    public static void AssertMultiContainerValid(
        IReadOnlyList<WeightedItemSpec> items,
        MultiContainerPackResult result,
        decimal? globalMaxWeight = null)
    {
        var supplyByFullKey = new Dictionary<(int Id, decimal D1, decimal D2, decimal D3, decimal Weight, ItemOrientations NormAllowed), int>();
        var weightRangesByDimKey = new Dictionary<(int Id, decimal D1, decimal D2, decimal D3), (decimal MinW, decimal MaxW)>();

        decimal expectedTotalWeight = 0m;
        decimal expectedTotalVolume = 0m;
        int totalRequestedUnits = 0;

        foreach (var item in items)
        {
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m)
            {
                continue;
            }

            decimal w = Math.Max(0m, item.Weight);
            ItemOrientations norm = item.AllowedOrientations & ItemOrientations.All;

            totalRequestedUnits += item.Quantity;
            expectedTotalWeight += w * item.Quantity;
            expectedTotalVolume += item.Dim1 * item.Dim2 * item.Dim3 * item.Quantity;

            var fullKey = (item.Id, item.Dim1, item.Dim2, item.Dim3, w, norm);
            supplyByFullKey[fullKey] = supplyByFullKey.TryGetValue(fullKey, out int existing) ? existing + item.Quantity : item.Quantity;

            var dimKey = (item.Id, item.Dim1, item.Dim2, item.Dim3);
            if (weightRangesByDimKey.TryGetValue(dimKey, out var range))
            {
                weightRangesByDimKey[dimKey] = (Math.Min(range.MinW, w), Math.Max(range.MaxW, w));
            }
            else
            {
                weightRangesByDimKey[dimKey] = (w, w);
            }
        }

        Assert.Equal(expectedTotalWeight, result.TotalWeight);
        Assert.Equal(expectedTotalVolume, result.TotalItemVolume);

        if (result.IsSuccessful)
        {
            Assert.Empty(result.UnpackedItems);
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        }

        if (result.UnpackedItems.Count > 0)
        {
            Assert.False(result.IsSuccessful);
        }

        // Subtract unpacked items from supply
        decimal unpackedWeight = 0m;
        int unpackedUnits = 0;
        foreach (var u in result.UnpackedItems)
        {
            Assert.True(u.Quantity > 0, $"Unpacked item {u.Id} has non-positive quantity {u.Quantity}.");
            decimal uw = Math.Max(0m, u.Weight);
            ItemOrientations uNorm = u.AllowedOrientations & ItemOrientations.All;
            var fullKey = (u.Id, u.Dim1, u.Dim2, u.Dim3, uw, uNorm);

            Assert.True(
                supplyByFullKey.TryGetValue(fullKey, out int avail) && avail >= u.Quantity,
                $"Unpacked item {u.Id} ({u.Dim1}x{u.Dim2}x{u.Dim3}, W={uw}, Orient={uNorm}, Qty={u.Quantity}) exceeds requested supply.");
            supplyByFullKey[fullKey] = avail - u.Quantity;

            unpackedWeight += uw * u.Quantity;
            unpackedUnits += u.Quantity;
        }

        // Every ItemOrientations.None item MUST have been left completely unpacked
        foreach (var kv in supplyByFullKey)
        {
            if (kv.Key.NormAllowed == ItemOrientations.None)
            {
                Assert.True(
                    kv.Value == 0,
                    $"Item {kv.Key.Id} with AllowedOrientations.None had {kv.Value} unit(s) missing from UnpackedItems (must never be placed in normal or oversized containers).");
            }
        }

        // Validate every container (normal AND oversized) and collect all placements
        var allPlacementsByKey = new Dictionary<(int Id, decimal D1, decimal D2, decimal D3), List<PackedItemPlacement>>();
        int totalPackedUnits = 0;
        decimal packedWeightSum = 0m;

        foreach (var c in result.Containers)
        {
            Assert.NotEmpty(c.Placements);
            Assert.True(c.Length > 0m && c.Width > 0m && c.Height > 0m, "Container dimensions must be positive.");

            if (c.IsOversized)
            {
                Assert.Null(c.Template);
                var p = Assert.Single(c.Placements);
                Assert.Equal(0m, p.CoordX);
                Assert.Equal(0m, p.CoordY);
                Assert.Equal(0m, p.CoordZ);
                Assert.Equal(p.PackDimX, c.Length);
                Assert.Equal(p.PackDimY, c.Height);
                Assert.Equal(p.PackDimZ, c.Width);
                Assert.InRange(c.VolumeUtilizationPercent, 99.99m, 100.01m);

                var oversizeContainerSpec = new PackingContainerSpec(0, c.Length, c.Width, c.Height);
                AssertContainerBoundsAndNonOverlap(in oversizeContainerSpec, c.Placements);
            }
            else
            {
                Assert.NotNull(c.Template);
                Assert.Equal(c.Template!.Length, c.Length);
                Assert.Equal(c.Template.Width, c.Width);
                Assert.Equal(c.Template.Height, c.Height);

                if (globalMaxWeight is > 0m)
                {
                    Assert.True(
                        c.TotalWeight <= globalMaxWeight.Value,
                        $"Container {c.Template.Name} weight {c.TotalWeight} exceeded global cap {globalMaxWeight.Value}.");
                }

                if (c.Template.MaxWeight is > 0m)
                {
                    Assert.True(
                        c.TotalWeight <= c.Template.MaxWeight.Value,
                        $"Container {c.Template.Name} weight {c.TotalWeight} exceeded template cap {c.Template.MaxWeight.Value}.");
                }

                Assert.InRange(c.VolumeUtilizationPercent, 0m, 100.01m);

                var cSpec = new PackingContainerSpec(c.Template.Id, c.Length, c.Width, c.Height);
                AssertContainerBoundsAndNonOverlap(in cSpec, c.Placements);
            }

            decimal minExpectedWeight = 0m;
            decimal maxExpectedWeight = 0m;
            foreach (var p in c.Placements)
            {
                var dimKey = (p.Id, p.Dim1, p.Dim2, p.Dim3);
                Assert.True(
                    weightRangesByDimKey.TryGetValue(dimKey, out var range),
                    $"Placed item {p.Id} ({p.Dim1}x{p.Dim2}x{p.Dim3}) does not correspond to any valid input spec.");
                minExpectedWeight += range.MinW;
                maxExpectedWeight += range.MaxW;

                if (!allPlacementsByKey.TryGetValue(dimKey, out var list))
                {
                    list = new List<PackedItemPlacement>();
                    allPlacementsByKey[dimKey] = list;
                }

                list.Add(p);
                totalPackedUnits++;
            }

            if (minExpectedWeight == maxExpectedWeight)
            {
                Assert.Equal(minExpectedWeight, c.TotalWeight);
            }
            else
            {
                Assert.InRange(c.TotalWeight, minExpectedWeight, maxExpectedWeight);
            }

            packedWeightSum += c.TotalWeight;
        }

        Assert.Equal(totalRequestedUnits, totalPackedUnits + unpackedUnits);
        Assert.True(
            Math.Abs(expectedTotalWeight - (packedWeightSum + unpackedWeight)) <= 0.000000000000000000000001m,
            $"Total weight conservation mismatch: expected={expectedTotalWeight}, actual={packedWeightSum + unpackedWeight}");

        // Collapse remaining (non-unpacked) supply by (Id, Dim1, Dim2, Dim3) -> AllowedOrientations capacities
        var expectedPackedSupplyByKey = new Dictionary<(int Id, decimal D1, decimal D2, decimal D3), Dictionary<ItemOrientations, int>>();
        foreach (var kv in supplyByFullKey)
        {
            if (kv.Value == 0)
            {
                continue;
            }

            var dimKey = (kv.Key.Id, kv.Key.D1, kv.Key.D2, kv.Key.D3);
            if (!expectedPackedSupplyByKey.TryGetValue(dimKey, out var maskCaps))
            {
                maskCaps = new Dictionary<ItemOrientations, int>();
                expectedPackedSupplyByKey[dimKey] = maskCaps;
            }

            maskCaps[kv.Key.NormAllowed] = maskCaps.TryGetValue(kv.Key.NormAllowed, out int existing)
                ? existing + kv.Value
                : kv.Value;
        }

        Assert.Equal(expectedPackedSupplyByKey.Count, allPlacementsByKey.Count);
        foreach (var kv in expectedPackedSupplyByKey)
        {
            Assert.True(
                allPlacementsByKey.TryGetValue(kv.Key, out var groupPlacements),
                $"Missing packed placements for item {kv.Key.Id} ({kv.Key.D1}x{kv.Key.D2}x{kv.Key.D3}).");
            AssertPlacementsMatchOrientationSupply(kv.Key, groupPlacements!, kv.Value, requireExactTotalMatch: true);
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

    /// <summary>
    /// Strict zero-epsilon container bounds and pairwise AABB non-overlap check (catches 1-ULP decimal rounding defects).
    /// </summary>
    public static void AssertStrictBoundsAndZeroOverlap(
        in PackingContainerSpec container,
        IReadOnlyList<PackedItemPlacement> placements)
    {
        for (int i = 0; i < placements.Count; i++)
        {
            var p = placements[i];
            Assert.True(p.CoordX >= 0m, $"Strict CoordX < 0 for item {p.Id}: {p.CoordX}");
            Assert.True(p.CoordY >= 0m, $"Strict CoordY < 0 for item {p.Id}: {p.CoordY}");
            Assert.True(p.CoordZ >= 0m, $"Strict CoordZ < 0 for item {p.Id}: {p.CoordZ}");
            Assert.True(p.CoordX + p.PackDimX <= container.Length, $"Strict X overflow for item {p.Id}: {p.CoordX + p.PackDimX} > {container.Length}");
            Assert.True(p.CoordY + p.PackDimY <= container.Height, $"Strict Y overflow for item {p.Id}: {p.CoordY + p.PackDimY} > {container.Height}");
            Assert.True(p.CoordZ + p.PackDimZ <= container.Width, $"Strict Z overflow for item {p.Id}: {p.CoordZ + p.PackDimZ} > {container.Width}");

            for (int j = i + 1; j < placements.Count; j++)
            {
                var b = placements[j];
                bool ox = p.CoordX < b.CoordX + b.PackDimX && b.CoordX < p.CoordX + p.PackDimX;
                bool oy = p.CoordY < b.CoordY + b.PackDimY && b.CoordY < p.CoordY + p.PackDimY;
                bool oz = p.CoordZ < b.CoordZ + b.PackDimZ && b.CoordZ < p.CoordZ + p.PackDimZ;
                Assert.False(ox && oy && oz, $"Strict overlap detected between item {p.Id} and item {b.Id}.");
            }
        }
    }

    private static void AssertContainerBoundsAndNonOverlap(
        in PackingContainerSpec container,
        IReadOnlyList<PackedItemPlacement> placements)
    {
        for (int i = 0; i < placements.Count; i++)
        {
            var p = placements[i];

            // Exact dimension permutation preservation
            decimal[] origDims = SortedDims(p.Dim1, p.Dim2, p.Dim3);
            decimal[] packedDims = SortedDims(p.PackDimX, p.PackDimY, p.PackDimZ);
            for (int d = 0; d < 3; d++)
            {
                Assert.True(
                    Math.Abs(origDims[d] - packedDims[d]) <= GeometryEpsilon,
                    $"Packed orientation dimension mismatch for item {p.Id}: orig=({p.Dim1},{p.Dim2},{p.Dim3}) vs packed=({p.PackDimX},{p.PackDimY},{p.PackDimZ}).");
            }

            // Strictly within container bounds (EB-AFIT: X=Length, Y=Height, Z=Width)
            Assert.True(p.CoordX >= -GeometryEpsilon, $"CoordX < 0 for item {p.Id}: {p.CoordX}");
            Assert.True(p.CoordY >= -GeometryEpsilon, $"CoordY < 0 for item {p.Id}: {p.CoordY}");
            Assert.True(p.CoordZ >= -GeometryEpsilon, $"CoordZ < 0 for item {p.Id}: {p.CoordZ}");
            Assert.True(p.CoordX + p.PackDimX <= container.Length + GeometryEpsilon, $"X overflow for item {p.Id}: {p.CoordX + p.PackDimX} > {container.Length}");
            Assert.True(p.CoordY + p.PackDimY <= container.Height + GeometryEpsilon, $"Y overflow for item {p.Id}: {p.CoordY + p.PackDimY} > {container.Height}");
            Assert.True(p.CoordZ + p.PackDimZ <= container.Width + GeometryEpsilon, $"Z overflow for item {p.Id}: {p.CoordZ + p.PackDimZ} > {container.Width}");
        }

        // Pairwise zero overlap
        for (int i = 0; i < placements.Count; i++)
        {
            var a = placements[i];
            for (int j = i + 1; j < placements.Count; j++)
            {
                var b = placements[j];
                bool overlapX = a.CoordX + a.PackDimX > b.CoordX + GeometryEpsilon && b.CoordX + b.PackDimX > a.CoordX + GeometryEpsilon;
                bool overlapY = a.CoordY + a.PackDimY > b.CoordY + GeometryEpsilon && b.CoordY + b.PackDimY > a.CoordY + GeometryEpsilon;
                bool overlapZ = a.CoordZ + a.PackDimZ > b.CoordZ + GeometryEpsilon && b.CoordZ + b.PackDimZ > a.CoordZ + GeometryEpsilon;
                Assert.False(
                    overlapX && overlapY && overlapZ,
                    $"Items {a.Id} and {b.Id} overlap: A=({a.CoordX},{a.CoordY},{a.CoordZ} + {a.PackDimX}x{a.PackDimY}x{a.PackDimZ}) vs B=({b.CoordX},{b.CoordY},{b.CoordZ} + {b.PackDimX}x{b.PackDimY}x{b.PackDimZ})");
            }
        }
    }

    private static void AssertPlacementsMatchOrientationSupply(
        (int Id, decimal D1, decimal D2, decimal D3) key,
        List<PackedItemPlacement> groupPlacements,
        Dictionary<ItemOrientations, int> maskCapacities,
        bool requireExactTotalMatch)
    {
        int totalCapacity = 0;
        foreach (int cap in maskCapacities.Values)
        {
            totalCapacity += cap;
        }

        if (requireExactTotalMatch)
        {
            Assert.Equal(totalCapacity, groupPlacements.Count);
        }
        else
        {
            Assert.True(
                groupPlacements.Count <= totalCapacity,
                $"Over-packed item id {key.Id} ({key.D1}x{key.D2}x{key.D3}): packed {groupPlacements.Count} > available {totalCapacity}.");
        }

        if (maskCapacities.Count == 1)
        {
            ItemOrientations onlyMask = maskCapacities.Keys.First();
            foreach (var p in groupPlacements)
            {
                AssertOrientationAllowed(key.D1, key.D2, key.D3, p.PackDimX, p.PackDimY, p.PackDimZ, onlyMask);
            }
            return;
        }

        // Exact bipartite max-flow matching between distinct placed (PackDimX, PackDimY, PackDimZ) triples
        // (at most 6 nodes) and distinct AllowedOrientations supply buckets.
        var placedCounts = new Dictionary<(decimal X, decimal Y, decimal Z), int>();
        foreach (var p in groupPlacements)
        {
            var pKey = (p.PackDimX, p.PackDimY, p.PackDimZ);
            placedCounts[pKey] = placedCounts.TryGetValue(pKey, out int c) ? c + 1 : 1;
        }

        var leftNodes = placedCounts.ToArray();
        var rightNodes = maskCapacities.ToArray();

        int source = 0;
        int leftStart = 1;
        int rightStart = leftStart + leftNodes.Length;
        int sink = rightStart + rightNodes.Length;
        int nodeCount = sink + 1;

        var capMatrix = new int[nodeCount, nodeCount];
        for (int i = 0; i < leftNodes.Length; i++)
        {
            capMatrix[source, leftStart + i] = leftNodes[i].Value;
            var dims = leftNodes[i].Key;
            for (int j = 0; j < rightNodes.Length; j++)
            {
                if (IsOrientationAllowed(key.D1, key.D2, key.D3, dims.X, dims.Y, dims.Z, rightNodes[j].Key))
                {
                    capMatrix[leftStart + i, rightStart + j] = leftNodes[i].Value;
                }
            }
        }

        for (int j = 0; j < rightNodes.Length; j++)
        {
            capMatrix[rightStart + j, sink] = rightNodes[j].Value;
        }

        int maxFlow = ComputeMaxFlow(capMatrix, nodeCount, source, sink);
        Assert.True(
            maxFlow == groupPlacements.Count,
            $"Placements for item id {key.Id} ({key.D1}x{key.D2}x{key.D3}) violate mixed AllowedOrientations constraints (matched {maxFlow} of {groupPlacements.Count}).");
    }

    private static int ComputeMaxFlow(int[,] cap, int nodeCount, int source, int sink)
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
}
