#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Xunit;

namespace FastEbAfit.Tests;

public sealed class AdversarialV13BreakTests
{
    private static readonly ItemOrientations[] AllSingleFlags =
    [
        ItemOrientations.Dim1X_Dim2Z_Dim3Y,
        ItemOrientations.Dim2X_Dim1Z_Dim3Y,
        ItemOrientations.Dim1X_Dim3Z_Dim2Y,
        ItemOrientations.Dim3X_Dim1Z_Dim2Y,
        ItemOrientations.Dim2X_Dim3Z_Dim1Y,
        ItemOrientations.Dim3X_Dim2Z_Dim1Y
    ];

    #region Helpers

    private static bool IsSingleValidFlag(ItemOrientations o)
    {
        ItemOrientations m = o & ItemOrientations.All;
        return o == m && m != ItemOrientations.None && (m & (m - 1)) == 0;
    }

    private static bool IsItemOrientationAllowed(
        decimal d1, decimal d2, decimal d3,
        decimal px, decimal py, decimal pz,
        ItemOrientations allowed)
    {
        ItemOrientations m = allowed & ItemOrientations.All;
        if (m == ItemOrientations.None) return false;
        if ((m & ItemOrientations.Dim1X_Dim2Z_Dim3Y) != 0 && px == d1 && py == d3 && pz == d2) return true;
        if ((m & ItemOrientations.Dim2X_Dim1Z_Dim3Y) != 0 && px == d2 && py == d3 && pz == d1) return true;
        if ((m & ItemOrientations.Dim1X_Dim3Z_Dim2Y) != 0 && px == d1 && py == d2 && pz == d3) return true;
        if ((m & ItemOrientations.Dim3X_Dim1Z_Dim2Y) != 0 && px == d3 && py == d2 && pz == d1) return true;
        if ((m & ItemOrientations.Dim2X_Dim3Z_Dim1Y) != 0 && px == d2 && py == d1 && pz == d3) return true;
        if ((m & ItemOrientations.Dim3X_Dim2Z_Dim1Y) != 0 && px == d3 && py == d1 && pz == d2) return true;
        return false;
    }

    private static void AssertValidSingleContainerStrict(
        in PackingContainerSpec container,
        ItemOrientations chosenOrientation,
        ReadOnlySpan<PackingItemSpec> inputs,
        ReadOnlySpan<PackedItemPlacement> placements,
        ReadOnlySpan<int> packedPerSpec = default)
    {
        ItemOrientations normCont = container.AllowedOrientations & ItemOrientations.All;
        if (normCont == ItemOrientations.None)
        {
            Assert.Equal(0, placements.Length);
            Assert.Equal(ItemOrientations.None, chosenOrientation);
            return;
        }

        Assert.True(IsSingleValidFlag(chosenOrientation),
            $"Chosen orientation {chosenOrientation} must be a single valid flag.");
        Assert.True((normCont & chosenOrientation) != 0,
            $"Chosen orientation {chosenOrientation} is not permitted by container mask {container.AllowedOrientations} (norm {normCont}).");

        container.GetEffectiveDimensions(chosenOrientation, out decimal effL, out decimal effW, out decimal effH);
        var effContainer = new PackingContainerSpec(container.Id, effL, effW, effH);

        var inputList = new List<PackingItemSpec>(inputs.Length);
        for (int i = 0; i < inputs.Length; i++) inputList.Add(inputs[i]);

        var placementList = new List<PackedItemPlacement>(placements.Length);
        for (int i = 0; i < placements.Length; i++) placementList.Add(placements[i]);

        GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in effContainer, placementList);
        GeometryTestAssertions.AssertGeometricallyValid(in effContainer, inputList, placementList);

        if (!packedPerSpec.IsEmpty)
        {
            int sum = 0;
            for (int i = 0; i < inputs.Length; i++)
            {
                int count = packedPerSpec[i];
                Assert.InRange(count, 0, Math.Max(0, inputs[i].Quantity));
                sum += count;
            }
            Assert.Equal(placements.Length, sum);
        }
    }

    private static void AssertValidMultiContainerStrict(
        IReadOnlyList<WeightedItemSpec> items,
        MultiContainerPackResult result,
        decimal? globalMaxWeight = null)
    {
        decimal expectedTotalWeight = 0m;
        decimal expectedTotalVol = 0m;
        int totalRequested = 0;

        foreach (var item in items)
        {
            if (item.Quantity <= 0 || item.Dim1 <= 0m || item.Dim2 <= 0m || item.Dim3 <= 0m) continue;
            decimal w = Math.Max(0m, item.Weight);
            totalRequested += item.Quantity;
            expectedTotalWeight += w * item.Quantity;
            expectedTotalVol += ComputeVolumeSafe(item.Dim1, item.Dim2, item.Dim3) * item.Quantity;
        }

        Assert.Equal(expectedTotalWeight, result.TotalWeight);
        Assert.Equal(expectedTotalVol, result.TotalItemVolume);

        if (result.IsSuccessful) Assert.Empty(result.UnpackedItems);
        else Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));

        int totalPacked = 0;
        var seenArrays = new HashSet<object>(ReferenceEqualityComparer.Instance);

        foreach (var c in result.Containers)
        {
            Assert.NotEmpty(c.Placements);
            Assert.True(seenArrays.Add(c.Placements), "Containers must not alias the same Placements array.");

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
                totalPacked++;
                continue;
            }

            Assert.NotNull(c.Template);
            var t = c.Template!;
            ItemOrientations normCont = t.AllowedOrientations & ItemOrientations.All;
            Assert.True(normCont != ItemOrientations.None, $"Container template {t.Name} with None orientation was emitted!");
            Assert.True(IsSingleValidFlag(c.ContainerOrientation),
                $"Container orientation {c.ContainerOrientation} must be a single valid flag.");
            Assert.True((normCont & c.ContainerOrientation) != 0,
                $"Container orientation {c.ContainerOrientation} not allowed by template {t.AllowedOrientations}.");

            var contSpec = new PackingContainerSpec(t.Id, t.Length, t.Width, t.Height, t.AllowedOrientations);
            contSpec.GetEffectiveDimensions(c.ContainerOrientation, out decimal effL, out decimal effW, out decimal effH);
            Assert.Equal(effL, c.Length);
            Assert.Equal(effW, c.Width);
            Assert.Equal(effH, c.Height);

            if (globalMaxWeight is > 0m)
                Assert.True(c.TotalWeight <= globalMaxWeight.Value, $"Weight {c.TotalWeight} > global cap {globalMaxWeight.Value}");
            if (t.MaxWeight is > 0m)
                Assert.True(c.TotalWeight <= t.MaxWeight.Value, $"Weight {c.TotalWeight} > template cap {t.MaxWeight.Value}");

            var effCont = new PackingContainerSpec(t.Id, effL, effW, effH);
            GeometryTestAssertions.AssertStrictBoundsAndZeroOverlap(in effCont, c.Placements);
            totalPacked += c.Placements.Count;
        }

        int unpackedUnits = result.UnpackedItems.Sum(u => u.Quantity);
        Assert.Equal(totalRequested, totalPacked + unpackedUnits);
    }

    private static decimal ComputeVolumeSafe(decimal d1, decimal d2, decimal d3)
    {
        if (d1 > d2) (d1, d2) = (d2, d1);
        if (d2 > d3) (d2, d3) = (d3, d2);
        if (d1 > d2) (d1, d2) = (d2, d1);
        return (d1 * d3) * d2;
    }

    private static BigInteger TotalShippingVolumeExact(MultiContainerPackResult result)
    {
        const int commonScale = 84;
        BigInteger total = BigInteger.Zero;
        foreach (var c in result.Containers)
        {
            var (mL, sL) = GetDecimalParts(c.Length);
            var (mW, sW) = GetDecimalParts(c.Width);
            var (mH, sH) = GetDecimalParts(c.Height);
            BigInteger prod = mL * mW * mH;
            int shift = commonScale - (sL + sW + sH);
            total += shift > 0 ? prod * BigInteger.Pow(10, shift) : prod;
        }
        return total;
    }

    private static (BigInteger Mantissa, int Scale) GetDecimalParts(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        UInt128 u = ((UInt128)(uint)bits[2] << 64) | ((UInt128)(uint)bits[1] << 32) | (uint)bits[0];
        BigInteger mantissa = (BigInteger)u;
        if (bits[3] < 0) mantissa = -mantissa;
        return (mantissa, (bits[3] >> 16) & 0x7F);
    }

    private static void AssertAutoBestNotWorse(
        MultiContainerPackResult autoBest,
        params MultiContainerPackResult[] others)
    {
        BigInteger autoVol = TotalShippingVolumeExact(autoBest);
        int autoUnpacked = autoBest.UnpackedItems.Sum(u => u.Quantity);

        foreach (var o in others)
        {
            int oUnpacked = o.UnpackedItems.Sum(u => u.Quantity);
            if (autoBest.IsSuccessful != o.IsSuccessful)
            {
                Assert.True(autoBest.IsSuccessful, "AutoBest failed when another strategy succeeded!");
                continue;
            }

            if (autoUnpacked != oUnpacked)
            {
                Assert.True(autoUnpacked < oUnpacked,
                    $"AutoBest unpacked {autoUnpacked} > other strategy unpacked {oUnpacked}.");
                continue;
            }

            if (autoBest.Containers.Count != o.Containers.Count)
            {
                Assert.True(autoBest.Containers.Count < o.Containers.Count,
                    $"AutoBest used {autoBest.Containers.Count} containers > other strategy {o.Containers.Count}.");
                continue;
            }

            BigInteger oVol = TotalShippingVolumeExact(o);
            Assert.True(autoVol <= oVol,
                $"AutoBest shipping volume {autoVol} > other strategy {oVol} at equal container count {autoBest.Containers.Count}.");
        }
    }

    #endregion

    #region Attack Vector 1: Asymmetric Custom Item Masks in Rotatable Containers (Must evaluate up to 6 orientations)

    [Fact]
    public void Attack1_AsymmetricItemMask_MustNotPruneContainerTo3Orientations()
    {
        // Item is (10, 20, 30), asymmetric mask allows ONLY:
        //   Dim1X_Dim2Z_Dim3Y -> placed (10, 30, 20) [X, Y, Z]
        //   Dim1X_Dim3Z_Dim2Y -> placed (10, 20, 30) [X, Y, Z]
        // Not yaw-symmetric!
        ItemOrientations asymmetric = ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim1X_Dim3Z_Dim2Y;
        var items = new[] { new PackingItemSpec(1, 10m, 20m, 30m, 1, asymmetric) };

        // Container canonical is (30, 10, 20).
        // Under yaw-symmetric dedup (effH, min(effL,effW), max(effL,effW)), ONLY 3 orientations survive:
        //   Dim1X_Dim2Z_Dim3Y: (30, 10, 20) -> effH=20, min=10, max=30 -> item needs X=10, Z=30, Y=20 (DOES NOT FIT X=30? Wait: 10<=30, 30<=10 FALSE!)
        //   Dim1X_Dim3Z_Dim2Y: (30, 20, 10) -> effH=10 (item Y>=20 -> FALSE)
        //   Dim2X_Dim3Z_Dim1Y: (10, 20, 30) -> effH=30, effL=10, effW=20 -> item (10, 30, 20) EXACT FIT!
        // Specifically, Dim2X_Dim1Z_Dim3Y gives (10, 30, 20) [L,W,H] which is yaw-equivalent to (30, 10, 20)
        // and fits item (10, 20, 30) [X,Y,Z] under Dim1X_Dim3Z_Dim2Y!
        var container = new PackingContainerSpec(1, 30m, 10m, 20m, ItemOrientations.All);

        Span<PackedItemPlacement> placements = stackalloc PackedItemPlacement[1];
        Span<int> perSpec = stackalloc int[1];

        var summary = FastEbAfitPacker.Pack(in container, items, placements, perSpec, out int written);
        var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);
        var listResult = FastEbAfitPacker.Pack(in container, items);

        Assert.True(summary.IsCompletePack,
            "Asymmetric item mask MUST fit in rotatable (30,10,20) container via Dim2X_Dim1Z_Dim3Y (10,30,20)!");
        Assert.Equal(1, written);
        Assert.Equal(countOnly, summary);
        Assert.Equal(summary, listResult.Summary);
        AssertValidSingleContainerStrict(in container, summary.ContainerOrientation, items, placements[..written], perSpec);
    }

    [Fact]
    public void Attack1_AsymmetricItemMask_ExhaustiveAll6ContainerOrientations_SingleAndGeneral()
    {
        ItemOrientations asymmetric = ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim1X_Dim3Z_Dim2Y;
        var container = new PackingContainerSpec(1, 47m, 19m, 31m, ItemOrientations.All);

        PackingItemSpec[][] itemSets =
        [
            [new PackingItemSpec(1, 19m, 31m, 47m, 1, asymmetric)],
            [new PackingItemSpec(1, 19m, 47m, 31m, 1, asymmetric)],
            [
                new PackingItemSpec(1, 19m, 15m, 31m, 2, asymmetric),
                new PackingItemSpec(2, 10m, 10m, 10m, 3, ItemOrientations.Fixed)
            ]
        ];

        foreach (var items in itemSets)
        {
            int maxQty = items.Sum(i => i.Quantity);
            var placements = new PackedItemPlacement[maxQty];
            var perSpec = new int[items.Length];

            var summary = FastEbAfitPacker.Pack(in container, items, placements, perSpec, out int written);
            var countOnly = FastEbAfitPacker.PackCountOnly(in container, items);
            Assert.Equal(countOnly, summary);

            // Verify against brute-forcing all 6 fixed orientations
            decimal bestBruteVol = 0m;
            foreach (var flag in AllSingleFlags)
            {
                container.GetEffectiveDimensions(flag, out decimal effL, out decimal effW, out decimal effH);
                var fixedCont = new PackingContainerSpec(1, effL, effW, effH, ItemOrientations.Fixed);
                var s = FastEbAfitPacker.PackCountOnly(in fixedCont, items);
                if (s.PackedVolume > bestBruteVol) bestBruteVol = s.PackedVolume;
            }

            Assert.Equal(bestBruteVol, summary.PackedVolume);
            AssertValidSingleContainerStrict(in container, summary.ContainerOrientation, items, placements.AsSpan(0, written), perSpec);
        }
    }

    #endregion

    #region Attack Vector 2: Non-Fixed Single-Flag Container Orientations

    [Theory]
    [InlineData(ItemOrientations.Dim2X_Dim1Z_Dim3Y)]
    [InlineData(ItemOrientations.Dim1X_Dim3Z_Dim2Y)]
    [InlineData(ItemOrientations.Dim3X_Dim1Z_Dim2Y)]
    [InlineData(ItemOrientations.Dim2X_Dim3Z_Dim1Y)]
    [InlineData(ItemOrientations.Dim3X_Dim2Z_Dim1Y)]
    public void Attack2_NonFixedSingleFlagContainer_WithAllAndConstrainedItems(ItemOrientations singleFlag)
    {
        var container = new PackingContainerSpec(1, 50m, 30m, 20m, singleFlag);
        container.GetEffectiveDimensions(singleFlag, out decimal effL, out decimal effW, out decimal effH);
        var equivalentFixed = new PackingContainerSpec(1, effL, effW, effH, ItemOrientations.Fixed);

        PackingItemSpec[][] cases =
        [
            // Single item, All
            [new PackingItemSpec(1, 10m, 15m, 25m, 1, ItemOrientations.All)],
            // Homogeneous, All
            [new PackingItemSpec(1, 10m, 10m, 10m, 12, ItemOrientations.All)],
            // General mixed, UprightOnly + Fixed
            [
                new PackingItemSpec(1, 10m, 12m, 18m, 3, ItemOrientations.UprightOnly),
                new PackingItemSpec(2, 8m, 9m, 11m, 4, ItemOrientations.Fixed)
            ],
            // Int64 scale
            [
                new PackingItemSpec(1, 2_000_001m, 1_000_000m, 1_000_000m, 1, ItemOrientations.All),
                new PackingItemSpec(2, 500_000m, 500_000m, 500_000m, 2, ItemOrientations.UprightOnly)
            ]
        ];

        foreach (var items in cases)
        {
            var cSpec = items[0].Dim1 > 1000m
                ? new PackingContainerSpec(1, 5_000_000m, 3_000_000m, 2_000_000m, singleFlag)
                : container;
            cSpec.GetEffectiveDimensions(singleFlag, out decimal eL, out decimal eW, out decimal eH);
            var equivFixed = new PackingContainerSpec(1, eL, eW, eH, ItemOrientations.Fixed);

            int maxQty = items.Sum(i => i.Quantity);
            var p1 = new PackedItemPlacement[maxQty];
            var p2 = new PackedItemPlacement[maxQty];
            var ps1 = new int[items.Length];

            var s1 = FastEbAfitPacker.Pack(in cSpec, items, p1, ps1, out int w1);
            var s1Count = FastEbAfitPacker.PackCountOnly(in cSpec, items);
            var s2 = FastEbAfitPacker.Pack(in equivFixed, items, p2, out int w2);

            Assert.Equal(singleFlag, s1.ContainerOrientation);
            Assert.Equal(s1Count, s1);
            Assert.Equal(s2.PackedCount, s1.PackedCount);
            Assert.Equal(s2.PackedVolume, s1.PackedVolume);
            Assert.Equal(w2, w1);
            AssertValidSingleContainerStrict(in cSpec, s1.ContainerOrientation, items, p1.AsSpan(0, w1), ps1);
        }
    }

    #endregion

    #region Attack Vector 3: Undefined High Bits, None, and default(PackingContainerSpec)/default(ContainerTemplate)

    [Fact]
    public void Attack3_UndefinedHighBits_None_AndDefaultStructs()
    {
        var items = new[]
        {
            new PackingItemSpec(1, 10m, 10m, 10m, 2, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 5m, 5m, 5m, 1, ItemOrientations.All)
        };

        // 0xC0 -> normalizes to None!
        var pureHighBitsCont = new PackingContainerSpec(1, 40m, 40m, 40m, (ItemOrientations)0xC0);
        var buf = new PackedItemPlacement[3];
        var ps = new int[2] { 99, 99 };
        var sHigh = FastEbAfitPacker.Pack(in pureHighBitsCont, items, buf, ps, out int wHigh);
        Assert.Equal(0, sHigh.PackedCount);
        Assert.Equal(0, wHigh);
        Assert.False(sHigh.IsCompletePack);
        Assert.Equal(ItemOrientations.None, sHigh.ContainerOrientation);
        Assert.Equal(0, ps[0]);
        Assert.Equal(0, ps[1]);

        // 0xFF -> normalizes to All!
        var allPlusHigh = new PackingContainerSpec(1, 40m, 40m, 20m, (ItemOrientations)0xFF);
        var sAllHigh = FastEbAfitPacker.Pack(in allPlusHigh, items, buf, ps, out int wAllHigh);
        Assert.True(sAllHigh.IsCompletePack);
        Assert.True(IsSingleValidFlag(sAllHigh.ContainerOrientation));
        AssertValidSingleContainerStrict(in allPlusHigh, sAllHigh.ContainerOrientation, items, buf.AsSpan(0, wAllHigh), ps);

        // default(PackingContainerSpec) -> 0x0x0, AllowedOrientations = None
        PackingContainerSpec defCont = default;
        var sDef = FastEbAfitPacker.Pack(in defCont, items, buf, ps, out int wDef);
        Assert.Equal(0, sDef.PackedCount);
        Assert.Equal(0, wDef);
        Assert.False(sDef.IsCompletePack);

        // MultiContainer with None, 0xC0, 0xFF, and default(ContainerTemplate)
        var wItems = new[]
        {
            new WeightedItemSpec(1, 10m, 10m, 35m, Weight: 2m, Quantity: 2, AllowedOrientations: ItemOrientations.UprightOnly)
        };
        var badTemplates = new[]
        {
            new ContainerTemplate(0, "ZeroDim", 0m, 0m, 0m),
            new ContainerTemplate(1, "None", 50m, 50m, 50m, null, ItemOrientations.None),
            new ContainerTemplate(2, "HighBitsOnly", 50m, 50m, 50m, null, (ItemOrientations)0xC0),
        };
        var rBad = MultiContainerPacker.Pack(wItems, badTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
        });
        Assert.False(rBad.IsSuccessful);
        Assert.Empty(rBad.Containers);
        Assert.Equal(2, rBad.UnpackedItems.Sum(u => u.Quantity));

        var mixedTemplates = new[]
        {
            new ContainerTemplate(0, "ZeroDim", 0m, 0m, 0m),
            new ContainerTemplate(1, "HighBitsOnly", 50m, 50m, 50m, null, (ItemOrientations)0xC0),
            new ContainerTemplate(2, "AllPlusHigh", 40m, 20m, 20m, MaxWeight: 10m, (ItemOrientations)0xFF)
        };
        var rGood = MultiContainerPacker.Pack(wItems, mixedTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
        });
        Assert.True(rGood.IsSuccessful);
        AssertValidMultiContainerStrict(wItems, rGood);
    }

    #endregion

    #region Attack Vector 4: Track 1 + Track 2 Combined + Explicit ROADMAP §1 SameDims_DiffWeights

    [Fact]
    public void Attack4_RoadmapSameDimsDiffWeights_Exact10BoxesAt100PctWeightUtil()
    {
        // 250 kg total, 25 kg cap => theoretical lower bound of 10 boxes.
        // Light items first (10 x 1 kg) before heavy (20 x 12 kg) in a 40x40x40 box.
        // Because candidate slice is capped or trims, let's test the canonical ROADMAP fixture
        // where VolumeThenInputOrder takes >10 boxes (or <=12) while VolumeThenWeightDescending & AutoBest hit 10!
        var items = new List<WeightedItemSpec>
        {
            new(1, 10m, 10m, 10m, Weight: 1m, Quantity: 10),
            new(2, 10m, 10m, 10m, Weight: 12m, Quantity: 20),
        };
        var templates = new[] { new ContainerTemplate(1, "Box-40x40x40-25kg", 40m, 40m, 40m, MaxWeight: 25m) };

        var rInput = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenInputOrder
        });
        var rWeight = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenWeightDescending
        });
        var rDom = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending
        });
        var rAuto = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
        });

        AssertValidMultiContainerStrict(items, rInput);
        AssertValidMultiContainerStrict(items, rWeight);
        AssertValidMultiContainerStrict(items, rDom);
        AssertValidMultiContainerStrict(items, rAuto);

        Assert.Equal(10, rWeight.Containers.Count);
        Assert.All(rWeight.Containers, c => Assert.Equal(25m, c.TotalWeight));
        Assert.Equal(10, rDom.Containers.Count);
        Assert.Equal(10, rAuto.Containers.Count);
        Assert.All(rAuto.Containers, c => Assert.Equal(25m, c.TotalWeight));
        AssertAutoBestNotWorse(rAuto, rInput, rWeight, rDom);
    }

    [Fact]
    public void Attack4_Track1AndTrack2_Combined_RotatableTemplates_WeightCaps_Downsizing_Bulk_TailReuse()
    {
        var templates = new[]
        {
            new ContainerTemplate(1, "Small-Rot", 30m, 20m, 10m, MaxWeight: 12m, ItemOrientations.All),
            new ContainerTemplate(2, "Med-Fixed", 40m, 30m, 20m, MaxWeight: 20m, ItemOrientations.Fixed),
            new ContainerTemplate(3, "Large-Rot", 60m, 40m, 20m, MaxWeight: 25m, ItemOrientations.All),
        };

        // Scenario A: mixed upright + fixed + weights triggering downsizing & weight trimming
        var itemsA = new[]
        {
            new WeightedItemSpec(1, 12m, 10m, 28m, Weight: 10m, Quantity: 6, AllowedOrientations: ItemOrientations.UprightOnly),
            new WeightedItemSpec(2, 12m, 10m, 28m, Weight: 2m, Quantity: 6, AllowedOrientations: ItemOrientations.UprightOnly),
            new WeightedItemSpec(3, 8m, 8m, 8m, Weight: 1m, Quantity: 10, AllowedOrientations: ItemOrientations.Fixed),
        };

        var rA_In = MultiContainerPacker.Pack(itemsA, templates, new MultiContainerOptions { OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenInputOrder, DownsizeWeightTrimmedContainers = true });
        var rA_Wt = MultiContainerPacker.Pack(itemsA, templates, new MultiContainerOptions { OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenWeightDescending, DownsizeWeightTrimmedContainers = true });
        var rA_Dom = MultiContainerPacker.Pack(itemsA, templates, new MultiContainerOptions { OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending, DownsizeWeightTrimmedContainers = true });
        var rA_Auto = MultiContainerPacker.Pack(itemsA, templates, new MultiContainerOptions { OrderingStrategy = MultiContainerOrderingStrategy.AutoBest, DownsizeWeightTrimmedContainers = true });

        AssertValidMultiContainerStrict(itemsA, rA_In);
        AssertValidMultiContainerStrict(itemsA, rA_Wt);
        AssertValidMultiContainerStrict(itemsA, rA_Dom);
        AssertValidMultiContainerStrict(itemsA, rA_Auto);
        AssertAutoBestNotWorse(rA_Auto, rA_In, rA_Wt, rA_Dom);

        // Scenario B: Bulk cloning + remainder with tall UprightOnly items requiring container rotation
        var itemsB = new[]
        {
            new WeightedItemSpec(1, 10m, 10m, 25m, Weight: 3m, Quantity: 35, AllowedOrientations: ItemOrientations.UprightOnly),
            new WeightedItemSpec(2, 8m, 8m, 8m, Weight: 1m, Quantity: 3, AllowedOrientations: ItemOrientations.Fixed)
        };
        var bulkOpts = new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest,
            EnableBulkOptimization = true,
            BulkMinimumQuantity = 20,
            BulkDominanceRatio = 0.5m,
            DownsizeWeightTrimmedContainers = true
        };
        var rB_Auto = MultiContainerPacker.Pack(itemsB, templates, bulkOpts);
        Assert.True(rB_Auto.IsSuccessful);
        AssertValidMultiContainerStrict(itemsB, rB_Auto);
        // Verify rotated template was actually usable for 25m-tall upright items!
        Assert.All(rB_Auto.Containers, c => Assert.True(c.Height >= 25m || c.Placements.All(p => p.Id != 1)));
    }

    #endregion

    #region Attack Vector 5: packedPerSpec Dirty-Buffer / Partial-Write Corruption

    [Fact]
    public void Attack5_PackedPerSpec_NoDirtyBufferWhenLaterOrientationWins()
    {
        // Orientation 0 (Fixed 60x15x20) packs only the small items (id=2), failing the tall item (id=1).
        // A later container orientation (20x15x60) packs ALL items.
        var container = new PackingContainerSpec(1, 60m, 15m, 20m, ItemOrientations.All);
        var items = new[]
        {
            new PackingItemSpec(1, 10m, 10m, 55m, 1, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 5m, 5m, 5m, 3, ItemOrientations.Fixed),
            new PackingItemSpec(3, 10m, 10m, 5m, 2, ItemOrientations.UprightOnly),
        };

        var placements = new PackedItemPlacement[6];
        var perSpec = new int[3] { 77, 88, 99 }; // dirty pre-fill

        var summary = FastEbAfitPacker.Pack(in container, items, placements, perSpec, out int written);
        var listResult = FastEbAfitPacker.Pack(in container, items);

        Assert.True(summary.IsCompletePack);
        Assert.Equal(6, written);
        Assert.Equal(1, perSpec[0]);
        Assert.Equal(3, perSpec[1]);
        Assert.Equal(2, perSpec[2]);
        Assert.Empty(listResult.UnpackedItems);
        AssertValidSingleContainerStrict(in container, summary.ContainerOrientation, items, placements.AsSpan(0, written), perSpec);

        // Partial-pack case where orientation 0 packs some items, orientation k > 0 packs MORE (but still partial)
        var partialContainer = new PackingContainerSpec(1, 35m, 12m, 14m, ItemOrientations.All);
        var partialItems = new[]
        {
            new PackingItemSpec(1, 10m, 10m, 30m, 2, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 6m, 6m, 6m, 4, ItemOrientations.Fixed)
        };
        var pBuf = new PackedItemPlacement[6];
        var pSpec = new int[2] { -5, 42 };
        var pSum = FastEbAfitPacker.Pack(in partialContainer, partialItems, pBuf, pSpec, out int pWritten);
        var pList = FastEbAfitPacker.Pack(in partialContainer, partialItems);
        var pCount = FastEbAfitPacker.PackCountOnly(in partialContainer, partialItems);

        Assert.Equal(pCount, pSum);
        Assert.Equal(pSum, pList.Summary);
        Assert.Equal(pSum.PackedCount, pWritten);
        Assert.Equal(pSum.UnpackedCount, pList.UnpackedItems.Count);
        AssertValidSingleContainerStrict(in partialContainer, pSum.ContainerOrientation, partialItems, pBuf.AsSpan(0, pWritten), pSpec);
    }

    #endregion

    #region Attack Vector 6: Extreme 28-Digit Decimals, Int64 Boundary & Decimal Fallback

    [Fact]
    public void Attack6_ExtremeDecimals_Int64Boundary_AndDecimalFallback()
    {
        // Case A: Int64 boundary (2_000_001m)
        var cont64 = new PackingContainerSpec(1, 4_000_002m, 2_000_001m, 1_500_000m, ItemOrientations.All);
        var items64 = new[]
        {
            new PackingItemSpec(1, 1_000_000m, 1_000_000m, 3_500_000m, 1, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 500_000m, 500_000m, 500_000m, 2, ItemOrientations.Fixed)
        };
        var buf64 = new PackedItemPlacement[3];
        var ps64 = new int[2];
        var s64 = FastEbAfitPacker.Pack(in cont64, items64, buf64, ps64, out int w64);
        Assert.True(s64.IsCompletePack);
        AssertValidSingleContainerStrict(in cont64, s64.ContainerOrientation, items64, buf64.AsSpan(0, w64), ps64);

        // Case B: Decimal fallback (> MaxScaledDimBound = 10^12, representable volume <= decimal.MaxValue)
        var contDec = new PackingContainerSpec(1, 2_000_000_000_000.1234567m, 1000m, 500m, ItemOrientations.All);
        var itemsDec = new[]
        {
            new PackingItemSpec(1, 400m, 400m, 1_800_000_000_000.1234567m, 1, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 100m, 100m, 100m, 2, ItemOrientations.Fixed)
        };
        var bufDec = new PackedItemPlacement[3];
        var psDec = new int[2];
        var sDec = FastEbAfitPacker.Pack(in contDec, itemsDec, bufDec, psDec, out int wDec);
        Assert.True(sDec.IsCompletePack);
        AssertValidSingleContainerStrict(in contDec, sDec.ContainerOrientation, itemsDec, bufDec.AsSpan(0, wDec), psDec);

        // Case C: Trailing zeros (20.0000m)
        var contTrail = new PackingContainerSpec(1, 30.0000m, 10.0000m, 10.0000m, ItemOrientations.All);
        var itemsTrail = new[]
        {
            new PackingItemSpec(1, 9.0000m, 9.0000m, 25.0000m, 1, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 5.0000m, 5.0000m, 4.0000m, 2, ItemOrientations.Fixed)
        };
        var bufTrail = new PackedItemPlacement[3];
        var psTrail = new int[2];
        var sTrail = FastEbAfitPacker.Pack(in contTrail, itemsTrail, bufTrail, psTrail, out int wTrail);
        Assert.True(sTrail.IsCompletePack);
        AssertValidSingleContainerStrict(in contTrail, sTrail.ContainerOrientation, itemsTrail, bufTrail.AsSpan(0, wTrail), psTrail);

        // Case D: Extreme 1e-28m and 1e20m weights with DominantResourceDescending / AutoBest
        var extremeTemplates = new[]
        {
            new ContainerTemplate(1, "Extreme-Rot", 40m, 20m, 10m, MaxWeight: 100000000000000000000m, ItemOrientations.All)
        };
        var extremeItems = new[]
        {
            new WeightedItemSpec(1, 8m, 8m, 35m, Weight: 0.0000000000000000000000000001m, Quantity: 2, AllowedOrientations: ItemOrientations.UprightOnly),
            new WeightedItemSpec(2, 8m, 8m, 8m, Weight: 60000000000000000000m, Quantity: 2, AllowedOrientations: ItemOrientations.Fixed)
        };
        var rDom = MultiContainerPacker.Pack(extremeItems, extremeTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending
        });
        var rAuto = MultiContainerPacker.Pack(extremeItems, extremeTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
        });
        Assert.True(rDom.IsSuccessful);
        Assert.True(rAuto.IsSuccessful);
        AssertValidMultiContainerStrict(extremeItems, rDom);
        AssertValidMultiContainerStrict(extremeItems, rAuto);
    }

    #endregion

    #region Attack Vector 7: Randomized Differential Fuzz (500+ Trials) + 0 B Span<T> Alloc

    [Fact]
    public void Attack7_DifferentialFuzz_500Trials_SingleContainerParityAndStrictBounds()
    {
        var rng = new Random(0x5EED_1300);
        var buf = new PackedItemPlacement[128];
        var perSpec = new int[16];

        ItemOrientations[] itemMasks =
        [
            ItemOrientations.All,
            ItemOrientations.UprightOnly,
            ItemOrientations.Fixed,
            ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim1X_Dim3Z_Dim2Y,
            ItemOrientations.Dim2X_Dim3Z_Dim1Y | ItemOrientations.Dim3X_Dim2Z_Dim1Y,
            ItemOrientations.Dim2X_Dim1Z_Dim3Y
        ];

        ItemOrientations[] contMasks =
        [
            ItemOrientations.Fixed,
            ItemOrientations.All,
            ItemOrientations.UprightOnly,
            ItemOrientations.Dim2X_Dim3Z_Dim1Y,
            ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim2X_Dim3Z_Dim1Y,
            (ItemOrientations)0xFF
        ];

        for (int trial = 0; trial < 500; trial++)
        {
            decimal cL = rng.Next(10, 61);
            decimal cW = rng.Next(10, 61);
            decimal cH = rng.Next(10, 61);
            var contMask = contMasks[rng.Next(contMasks.Length)];
            var container = new PackingContainerSpec(trial + 1, cL, cW, cH, contMask);

            int specCount = rng.Next(1, 8);
            var items = new PackingItemSpec[specCount];
            int totalQty = 0;
            for (int s = 0; s < specCount; s++)
            {
                decimal d1 = rng.Next(2, 28);
                decimal d2 = rng.Next(2, 28);
                decimal d3 = rng.Next(2, 28);
                int qty = rng.Next(1, 6);
                var im = itemMasks[rng.Next(itemMasks.Length)];
                items[s] = new PackingItemSpec(s + 1, d1, d2, d3, qty, im);
                totalQty += qty;
            }

            // 4-arg Span
            var s4 = FastEbAfitPacker.Pack(in container, items, buf.AsSpan(0, totalQty), out int w4);
            // 5-arg Span
            var s5 = FastEbAfitPacker.Pack(in container, items, buf.AsSpan(0, totalQty), perSpec.AsSpan(0, specCount), out int w5);
            // CountOnly
            var sc = FastEbAfitPacker.PackCountOnly(in container, items);
            // List
            var sl = FastEbAfitPacker.Pack(in container, items);

            Assert.Equal(s4, s5);
            Assert.Equal(s4, sc);
            Assert.Equal(s4, sl.Summary);
            Assert.Equal(w4, w5);
            Assert.Equal(w4, sl.PackedItems.Count);
            Assert.Equal(s4.UnpackedCount, sl.UnpackedItems.Count);

            AssertValidSingleContainerStrict(in container, s5.ContainerOrientation, items, buf.AsSpan(0, w5), perSpec.AsSpan(0, specCount));
        }
    }

    [Fact]
    public void Attack7_DifferentialFuzz_150Trials_MultiContainer_AutoBestNeverWorse()
    {
        var rng = new Random(unchecked((int)0xA070_B357));

        for (int trial = 0; trial < 150; trial++)
        {
            var templates = new[]
            {
                new ContainerTemplate(1, "S", rng.Next(18, 28), rng.Next(12, 22), rng.Next(10, 18), MaxWeight: rng.Next(8, 20),
                    trial % 3 == 0 ? ItemOrientations.All : ItemOrientations.Fixed),
                new ContainerTemplate(2, "M", rng.Next(28, 42), rng.Next(20, 32), rng.Next(15, 25), MaxWeight: rng.Next(18, 35),
                    ItemOrientations.All),
            };

            int specCount = rng.Next(2, 7);
            var items = new WeightedItemSpec[specCount];
            for (int s = 0; s < specCount; s++)
            {
                ItemOrientations im = ((trial + s) % 4) switch
                {
                    0 => ItemOrientations.All,
                    1 => ItemOrientations.UprightOnly,
                    2 => ItemOrientations.Fixed,
                    _ => ItemOrientations.Dim1X_Dim2Z_Dim3Y | ItemOrientations.Dim1X_Dim3Z_Dim2Y
                };
                items[s] = new WeightedItemSpec(
                    s + 1,
                    rng.Next(4, 18),
                    rng.Next(4, 18),
                    rng.Next(4, 24),
                    Weight: rng.Next(1, 14),
                    Quantity: rng.Next(1, 5),
                    AllowedOrientations: im);
            }

            var rIn = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions { OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenInputOrder });
            var rWt = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions { OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenWeightDescending });
            var rDom = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions { OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending });
            var rAuto = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions { OrderingStrategy = MultiContainerOrderingStrategy.AutoBest });

            AssertValidMultiContainerStrict(items, rIn);
            AssertValidMultiContainerStrict(items, rWt);
            AssertValidMultiContainerStrict(items, rDom);
            AssertValidMultiContainerStrict(items, rAuto);
            AssertAutoBestNotWorse(rAuto, rIn, rWt, rDom);
        }
    }

    [Fact]
    public void Attack7_SpanApi_ZeroAllocAfterWarmup_RotatableContainer()
    {
        var container = new PackingContainerSpec(1, 45m, 25m, 18m, ItemOrientations.All);
        var items = new[]
        {
            new PackingItemSpec(1, 12m, 10m, 30m, 2, ItemOrientations.UprightOnly),
            new PackingItemSpec(2, 8m, 7m, 6m, 5, ItemOrientations.Fixed),
            new PackingItemSpec(3, 5m, 5m, 5m, 4, ItemOrientations.All)
        };
        var buf = new PackedItemPlacement[16];
        var perSpec = new int[3];

        // Warmup thoroughly past Tier-1 / PGO promotion
        for (int i = 0; i < 64; i++)
        {
            _ = FastEbAfitPacker.Pack(in container, items, buf, perSpec, out _);
            _ = FastEbAfitPacker.PackCountOnly(in container, items);
        }

        long b1 = GC.GetAllocatedBytesForCurrentThread();
        var sPack = FastEbAfitPacker.Pack(in container, items, buf, perSpec, out int w);
        long b2 = GC.GetAllocatedBytesForCurrentThread();
        var sCount = FastEbAfitPacker.PackCountOnly(in container, items);
        long b3 = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(sCount, sPack);
        Assert.Equal(0L, b2 - b1);
        Assert.Equal(0L, b3 - b2);
        AssertValidSingleContainerStrict(in container, sPack.ContainerOrientation, items, buf.AsSpan(0, w), perSpec);
    }

    #endregion

    #region Attack Vector 8: Multi-Threaded Parallel.For Determinism & Non-Aliasing

    [Fact]
    public void Attack8_ParallelFor_DeterminismAndNonAliasing()
    {
        var templates = new[]
        {
            new ContainerTemplate(1, "Rot-A", 40m, 25m, 15m, MaxWeight: 20m, ItemOrientations.All),
            new ContainerTemplate(2, "Rot-B", 50m, 35m, 20m, MaxWeight: 30m, ItemOrientations.All)
        };
        var items = new[]
        {
            new WeightedItemSpec(1, 10m, 12m, 30m, Weight: 8m, Quantity: 6, AllowedOrientations: ItemOrientations.UprightOnly),
            new WeightedItemSpec(2, 9m, 8m, 7m, Weight: 2m, Quantity: 10, AllowedOrientations: ItemOrientations.Fixed),
            new WeightedItemSpec(3, 6m, 6m, 6m, Weight: 1m, Quantity: 12, AllowedOrientations: ItemOrientations.All)
        };
        var opts = new MultiContainerOptions { OrderingStrategy = MultiContainerOrderingStrategy.AutoBest };

        var baseline = MultiContainerPacker.Pack(items, templates, opts);
        AssertValidMultiContainerStrict(items, baseline);

        var results = new MultiContainerPackResult[32];
        Parallel.For(0, results.Length, i =>
        {
            results[i] = MultiContainerPacker.Pack(items, templates, opts);
        });

        for (int i = 0; i < results.Length; i++)
        {
            var r = results[i];
            AssertValidMultiContainerStrict(items, r);
            Assert.Equal(baseline.IsSuccessful, r.IsSuccessful);
            Assert.Equal(baseline.Containers.Count, r.Containers.Count);
            for (int c = 0; c < baseline.Containers.Count; c++)
            {
                Assert.Equal(baseline.Containers[c].ContainerOrientation, r.Containers[c].ContainerOrientation);
                Assert.Equal(baseline.Containers[c].Length, r.Containers[c].Length);
                Assert.Equal(baseline.Containers[c].Width, r.Containers[c].Width);
                Assert.Equal(baseline.Containers[c].Height, r.Containers[c].Height);
                Assert.Equal(baseline.Containers[c].TotalWeight, r.Containers[c].TotalWeight);
                Assert.Equal(baseline.Containers[c].Placements.Count, r.Containers[c].Placements.Count);
                for (int p = 0; p < baseline.Containers[c].Placements.Count; p++)
                {
                    Assert.Equal(baseline.Containers[c].Placements[p], r.Containers[c].Placements[p]);
                }
            }
        }
    }

    #endregion
}
