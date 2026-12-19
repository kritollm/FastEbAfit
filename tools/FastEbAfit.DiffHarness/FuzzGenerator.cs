#nullable enable

using System;
using System.Collections.Generic;

namespace FastEbAfit.DiffHarness;

internal static class FuzzGenerator
{
    public const string GeneratorVersion = "1.0";

    private static readonly ItemOrientations[] CustomMasks =
    [
        ItemOrientations.Dim1X_Dim3Z_Dim2Y | ItemOrientations.Dim3X_Dim1Z_Dim2Y,
        ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim3X_Dim2Z_Dim1Y,
        ItemOrientations.Dim2X_Dim1Z_Dim3Y | ItemOrientations.Dim2X_Dim3Z_Dim1Y
    ];

    public static int DeriveTrialSeed(int masterSeed, int trialIndex)
    {
        unchecked
        {
            // Strictly bijective 31-bit mix over [0, int.MaxValue]:
            // - odd multipliers are invertible mod 2^31
            // - right-xorshifts are triangularly invertible over bits 0..30
            // Guarantees zero collisions across all 2^31 trial indices and avoids Random(+x) == Random(-x).
            const uint mask31 = 0x7FFF_FFFFu;
            uint z = ((uint)masterSeed + ((uint)trialIndex + 1u) * 0x9E37_79B9u) & mask31;
            z = ((z ^ (z >> 16)) * 0x45D9_F3Bu) & mask31;
            z = ((z ^ (z >> 15)) * 0x45D9_F3Bu) & mask31;
            z = (z ^ (z >> 16)) & mask31;
            return (int)z;
        }
    }

    public static OrderCase GenerateCase(int masterSeed, int trialIndex, FuzzProfile profile)
    {
        int trialSeed = DeriveTrialSeed(masterSeed, trialIndex);
        var rng = new Random(trialSeed);

        FuzzProfile effective = profile == FuzzProfile.Mixed
            ? PickMixedCategory(rng)
            : profile;

        string tag = effective.ToString().ToLowerInvariant();
        string name = $"fuzz_{tag}_{trialIndex:D4}";

        return effective switch
        {
            FuzzProfile.SmallInt => CreateSmallInt(name, trialIndex, trialSeed, rng),
            FuzzProfile.Reals => CreateReals(name, trialIndex, trialSeed, rng),
            FuzzProfile.ManyUnique => CreateManyUnique(name, trialIndex, trialSeed, rng),
            FuzzProfile.Int64Scale => CreateScaledSmallInt(name, trialIndex, trialSeed, rng, 1_000_000m),
            FuzzProfile.DecimalFallback => CreateScaledSmallInt(name, trialIndex, trialSeed, rng, 1.0000001m),
            FuzzProfile.Homogeneous => CreateHomogeneous(name, trialIndex, trialSeed, rng),
            FuzzProfile.Constrained => CreateConstrained(name, trialIndex, trialSeed, rng),
            _ => CreateSmallInt(name, trialIndex, trialSeed, rng)
        };
    }

    private static FuzzProfile PickMixedCategory(Random rng)
    {
        // Deterministic well-balanced mix across solver paths & failure modes
        // while keeping ~95% unconstrained for rich differential volume comparison.
        int bucket = rng.Next(100);
        if (bucket < 40) return FuzzProfile.SmallInt;
        if (bucket < 60) return FuzzProfile.Reals;
        if (bucket < 70) return FuzzProfile.ManyUnique;
        if (bucket < 80) return FuzzProfile.Homogeneous;
        if (bucket < 88) return FuzzProfile.DecimalFallback;
        if (bucket < 95) return FuzzProfile.Int64Scale;
        return FuzzProfile.Constrained;
    }

    private static OrderCase CreateSmallInt(string name, int trialIndex, int trialSeed, Random rng)
    {
        decimal cL;
        decimal cW;
        decimal cH;
        int shape = rng.Next(4);
        if (shape == 0)
        {
            // Cube (exercises symmetry dedup)
            int s = rng.Next(6, 20);
            cL = s;
            cW = s;
            cH = s;
        }
        else if (shape == 1)
        {
            // Square prism
            int s = rng.Next(6, 20);
            cL = s;
            cW = s;
            cH = rng.Next(4, 18);
        }
        else
        {
            cL = rng.Next(4, 21);
            cW = rng.Next(4, 21);
            cH = rng.Next(2, 18);
        }

        int typeCount = rng.Next(1, 7);
        var items = new List<PackingItemSpec>(typeCount);
        int totalUnits = 0;
        for (int t = 0; t < typeCount; t++)
        {
            decimal d1 = rng.Next(1, 9);
            decimal d2 = rng.Next(1, 9);
            decimal d3 = rng.Next(1, 9);
            int qty = rng.Next(1, 6);
            totalUnits += qty;
            items.Add(new PackingItemSpec(t + 1, d1, d2, d3, qty, ItemOrientations.All));
        }

        return new OrderCase(name, new PackingContainerSpec(trialIndex + 1, cL, cW, cH), items, totalUnits, false, trialIndex, trialSeed);
    }

    private static OrderCase CreateReals(string name, int trialIndex, int trialSeed, Random rng)
    {
        decimal cL = Math.Round((decimal)(25 + rng.NextDouble() * 95), 2);
        decimal cW = Math.Round((decimal)(20 + rng.NextDouble() * 80), 2);
        decimal cH = Math.Round((decimal)(15 + rng.NextDouble() * 100), 2);

        int typeCount = rng.Next(1, 8);
        var items = new List<PackingItemSpec>(typeCount);
        int totalUnits = 0;
        for (int t = 0; t < typeCount; t++)
        {
            decimal d1 = Math.Round((decimal)(3 + rng.NextDouble() * 42), 2);
            decimal d2 = Math.Round((decimal)(2 + rng.NextDouble() * 32), 2);
            decimal d3 = Math.Round((decimal)(1.5 + rng.NextDouble() * 22), 2);
            int qty = rng.Next(1, 7);
            totalUnits += qty;
            items.Add(new PackingItemSpec(t + 1, d1, d2, d3, qty, ItemOrientations.All));
        }

        return new OrderCase(name, new PackingContainerSpec(trialIndex + 1, cL, cW, cH), items, totalUnits, false, trialIndex, trialSeed);
    }

    private static OrderCase CreateManyUnique(string name, int trialIndex, int trialSeed, Random rng)
    {
        decimal cL = rng.Next(10, 25);
        decimal cW = rng.Next(10, 25);
        decimal cH = rng.Next(8, 22);

        int typeCount = rng.Next(15, 73); // Spans <=64 bitmask path and >64 general path
        var items = new List<PackingItemSpec>(typeCount);
        int totalUnits = 0;
        for (int t = 0; t < typeCount; t++)
        {
            decimal d1 = rng.Next(1, 8);
            decimal d2 = rng.Next(1, 8);
            decimal d3 = rng.Next(1, 8);
            items.Add(new PackingItemSpec(t + 1, d1, d2, d3, 1, ItemOrientations.All));
            totalUnits++;
        }

        return new OrderCase(name, new PackingContainerSpec(trialIndex + 1, cL, cW, cH), items, totalUnits, false, trialIndex, trialSeed);
    }

    private static OrderCase CreateScaledSmallInt(string name, int trialIndex, int trialSeed, Random rng, decimal scale)
    {
        decimal cL = rng.Next(4, 21) * scale;
        decimal cW = rng.Next(4, 21) * scale;
        decimal cH = rng.Next(4, 18) * scale;

        int typeCount = rng.Next(1, 6);
        var items = new List<PackingItemSpec>(typeCount);
        int totalUnits = 0;
        for (int t = 0; t < typeCount; t++)
        {
            decimal d1 = rng.Next(1, 9) * scale;
            decimal d2 = rng.Next(1, 9) * scale;
            decimal d3 = rng.Next(1, 9) * scale;
            int qty = rng.Next(1, 6);
            totalUnits += qty;
            items.Add(new PackingItemSpec(t + 1, d1, d2, d3, qty, ItemOrientations.All));
        }

        return new OrderCase(name, new PackingContainerSpec(trialIndex + 1, cL, cW, cH), items, totalUnits, false, trialIndex, trialSeed);
    }

    private static OrderCase CreateHomogeneous(string name, int trialIndex, int trialSeed, Random rng)
    {
        decimal cL = rng.Next(8, 45);
        decimal cW = rng.Next(8, 40);
        decimal cH = rng.Next(8, 40);

        decimal d1 = rng.Next(1, 10);
        decimal d2 = rng.Next(1, 10);
        decimal d3 = rng.Next(1, 10);
        int qty = rng.Next(10, 121);

        var items = new List<PackingItemSpec>(1)
        {
            new(1, d1, d2, d3, qty, ItemOrientations.All)
        };

        return new OrderCase(name, new PackingContainerSpec(trialIndex + 1, cL, cW, cH), items, qty, false, trialIndex, trialSeed);
    }

    private static OrderCase CreateConstrained(string name, int trialIndex, int trialSeed, Random rng)
    {
        decimal cL = rng.Next(10, 36);
        decimal cW = rng.Next(10, 32);
        decimal cH = rng.Next(10, 32);

        int typeCount = rng.Next(2, 7);
        var items = new List<PackingItemSpec>(typeCount);
        int totalUnits = 0;
        bool hasConstraint = false;

        for (int t = 0; t < typeCount; t++)
        {
            decimal d1 = rng.Next(2, 12);
            decimal d2 = rng.Next(2, 12);
            decimal d3 = rng.Next(2, 12);
            int qty = rng.Next(1, 5);
            ItemOrientations mask = PickMask(rng);

            // Occasionally emit duplicate (Id, D1, D2, D3) with a different orientation mask to stress max-flow accounting
            if (t == 1 && rng.Next(3) == 0)
            {
                PackingItemSpec prev = items[0];
                ItemOrientations altMask = prev.AllowedOrientations == ItemOrientations.Fixed
                    ? ItemOrientations.All
                    : ItemOrientations.Fixed;
                items.Add(new PackingItemSpec(prev.Id, prev.Dim1, prev.Dim2, prev.Dim3, 1, altMask));
                totalUnits += 1;
                if (altMask != ItemOrientations.All) hasConstraint = true;
                continue;
            }

            if (mask != ItemOrientations.All) hasConstraint = true;
            items.Add(new PackingItemSpec(t + 1, d1, d2, d3, qty, mask));
            totalUnits += qty;
        }

        // Guarantee at least one item is actually constrained in the Constrained profile
        if (!hasConstraint)
        {
            PackingItemSpec first = items[0];
            items[0] = first with { AllowedOrientations = ItemOrientations.UprightOnly };
            hasConstraint = true;
        }

        return new OrderCase(name, new PackingContainerSpec(trialIndex + 1, cL, cW, cH), items, totalUnits, hasConstraint, trialIndex, trialSeed);
    }

    private static ItemOrientations PickMask(Random rng)
    {
        return rng.Next(6) switch
        {
            0 => ItemOrientations.All,
            1 => ItemOrientations.UprightOnly,
            2 => ItemOrientations.Fixed,
            3 => ItemOrientations.None,
            _ => CustomMasks[rng.Next(CustomMasks.Length)]
        };
    }
}
