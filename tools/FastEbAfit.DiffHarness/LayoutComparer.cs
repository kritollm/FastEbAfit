#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;

namespace FastEbAfit.DiffHarness;

internal static class LayoutComparer
{
    internal readonly record struct ExactSelectionKey(int Id, BigInteger D1, BigInteger D2, BigInteger D3);

    internal readonly record struct ExactPlacementKey(
        int Id,
        BigInteger D1,
        BigInteger D2,
        BigInteger D3,
        BigInteger X,
        BigInteger Y,
        BigInteger Z,
        BigInteger PX,
        BigInteger PY,
        BigInteger PZ);

    public static ExactPlacementKey ToExactPlacementKey(in PackedItemPlacement p) =>
        new(
            p.Id,
            ExactMath.ToExact28(p.Dim1),
            ExactMath.ToExact28(p.Dim2),
            ExactMath.ToExact28(p.Dim3),
            ExactMath.ToExact28(p.CoordX),
            ExactMath.ToExact28(p.CoordY),
            ExactMath.ToExact28(p.CoordZ),
            ExactMath.ToExact28(p.PackDimX),
            ExactMath.ToExact28(p.PackDimY),
            ExactMath.ToExact28(p.PackDimZ));

    public static ComparisonOutcome ClassifyEqualVolume(
        ReadOnlySpan<PackedItemPlacement> fastPlacements,
        ReadOnlySpan<PackedItemPlacement> refPlacements)
    {
        if (fastPlacements.Length != refPlacements.Length)
        {
            return ComparisonOutcome.SameVolumeDifferentSelection;
        }

        // 1. Compare exact selected item multisets (Id, Dim1, Dim2, Dim3)
        var selectionCounts = new Dictionary<ExactSelectionKey, int>(fastPlacements.Length);
        for (int i = 0; i < fastPlacements.Length; i++)
        {
            ref readonly PackedItemPlacement p = ref fastPlacements[i];
            var key = new ExactSelectionKey(
                p.Id,
                ExactMath.ToExact28(p.Dim1),
                ExactMath.ToExact28(p.Dim2),
                ExactMath.ToExact28(p.Dim3));
            selectionCounts[key] = selectionCounts.TryGetValue(key, out int c) ? c + 1 : 1;
        }

        for (int i = 0; i < refPlacements.Length; i++)
        {
            ref readonly PackedItemPlacement p = ref refPlacements[i];
            var key = new ExactSelectionKey(
                p.Id,
                ExactMath.ToExact28(p.Dim1),
                ExactMath.ToExact28(p.Dim2),
                ExactMath.ToExact28(p.Dim3));
            if (!selectionCounts.TryGetValue(key, out int remaining) || remaining <= 0)
            {
                return ComparisonOutcome.SameVolumeDifferentSelection;
            }
            selectionCounts[key] = remaining - 1;
        }

        // 2. Compare full exact placement multisets INCLUDING original (Dim1, Dim2, Dim3)
        //    to avoid false positives when duplicate IDs carry permuted dimensions.
        var placementCounts = new Dictionary<ExactPlacementKey, int>(fastPlacements.Length);
        for (int i = 0; i < fastPlacements.Length; i++)
        {
            ExactPlacementKey key = ToExactPlacementKey(in fastPlacements[i]);
            placementCounts[key] = placementCounts.TryGetValue(key, out int c) ? c + 1 : 1;
        }

        for (int i = 0; i < refPlacements.Length; i++)
        {
            ExactPlacementKey key = ToExactPlacementKey(in refPlacements[i]);
            if (!placementCounts.TryGetValue(key, out int remaining) || remaining <= 0)
            {
                return ComparisonOutcome.SameItemsDifferentCoords;
            }
            placementCounts[key] = remaining - 1;
        }

        return ComparisonOutcome.ExactLayoutMatch;
    }

    public static BigInteger SumExactVolume84(ReadOnlySpan<PackedItemPlacement> placements)
    {
        BigInteger total = BigInteger.Zero;
        for (int i = 0; i < placements.Length; i++)
        {
            ref readonly PackedItemPlacement p = ref placements[i];
            total += ExactMath.ExactVolume84(p.Dim1, p.Dim2, p.Dim3);
        }
        return total;
    }
}
