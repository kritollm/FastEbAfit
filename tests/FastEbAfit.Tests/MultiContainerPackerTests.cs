#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace FastEbAfit.Tests;

public sealed class MultiContainerPackerTests
{
    private static readonly IReadOnlyList<ContainerTemplate> StandardTemplates =
    [
        new(1, "SmallBox", 25m, 18m, 12m),
        new(2, "MediumBox", 40m, 30m, 20m),
        new(3, "LargeBox", 60m, 40m, 35m),
        new(4, "ExtraLargeBox", 70m, 45m, 60m)
    ];

    private static void AssertAllContainersValid(IReadOnlyList<WeightedItemSpec> items, MultiContainerPackResult result)
    {
        foreach (var c in result.Containers)
        {
            if (c.IsOversized)
            {
                Assert.Single(c.Placements);
                continue;
            }

            Assert.NotNull(c.Template);
            var cSpec = new PackingContainerSpec(c.Template!.Id, c.Length, c.Width, c.Height);
            var inputs = c.Placements
                .GroupBy(p => (p.Id, p.Dim1, p.Dim2, p.Dim3))
                .Select(g => new PackingItemSpec(g.Key.Id, g.Key.Dim1, g.Key.Dim2, g.Key.Dim3, g.Count()))
                .ToArray();
            GeometryTestAssertions.AssertGeometricallyValid(in cSpec, inputs, c.Placements);
        }

        // Exact accounting of packed + unpacked unit counts
        int requested = items.Where(i => i.Quantity > 0 && i.Dim1 > 0m && i.Dim2 > 0m && i.Dim3 > 0m).Sum(i => i.Quantity);
        int accounted = result.Containers.Sum(c => c.Placements.Count) + result.UnpackedItems.Sum(u => u.Quantity);
        Assert.Equal(requested, accounted);
    }

    [Fact]
    public void SingleContainer_SelectsSmallestFittingTemplate()
    {
        var items = new List<WeightedItemSpec>
        {
            new(1, 20m, 15m, 10m, Weight: 1.5m, Quantity: 1)
        };

        var result = MultiContainerPacker.Pack(items, StandardTemplates);

        Assert.True(result.IsSuccessful);
        var container = Assert.Single(result.Containers);
        Assert.Equal("SmallBox", container.Template!.Name);
        Assert.Equal(1.5m, container.TotalWeight);
        AssertAllContainersValid(items, result);
    }

    [Fact]
    public void MultiContainer_GlobalAndTemplateWeightLimits_AreStrictlyRespected()
    {
        var templates = new List<ContainerTemplate>
        {
            new(1, "Medium_20kgCap", 40m, 30m, 20m, MaxWeight: 20m),
            new(2, "Large_35kgCap", 70m, 45m, 60m, MaxWeight: 35m)
        };

        var items = new List<WeightedItemSpec>
        {
            new(1, 20m, 15m, 10m, Weight: 6.0m, Quantity: 12) // 72 kg total
        };

        var options = new MultiContainerOptions
        {
            MaxWeightPerContainer = 18m, // Tighter than both template caps
            EnableBulkOptimization = false
        };

        var result = MultiContainerPacker.Pack(items, templates, options);

        Assert.True(result.IsSuccessful);
        Assert.All(result.Containers, c => Assert.True(c.TotalWeight <= 18m, $"Container weight {c.TotalWeight} exceeded 18kg limit."));
        AssertAllContainersValid(items, result);
    }

    [Fact]
    public void WeightTrimmedItems_DownsizeToSmallerContainerForHigherUtilization()
    {
        // Items fit geometrically in LargeBox (6 items) or SmallBox (2 items),
        // but 22kg weight cap forces only 2x 10kg items per container -> SmallBox gives much higher utilization.
        var templates = new List<ContainerTemplate>
        {
            new(1, "Small", 30m, 20m, 20m),   // 12,000 cm3
            new(2, "Large", 70m, 40m, 40m)    // 112,000 cm3
        };

        var items = new List<WeightedItemSpec>
        {
            new(1, 25m, 18m, 9m, Weight: 10m, Quantity: 3)
        };

        var options = new MultiContainerOptions
        {
            MaxWeightPerContainer = 22m,
            EnableBulkOptimization = false,
            DownsizeWeightTrimmedContainers = true
        };

        var result = MultiContainerPacker.Pack(items, templates, options);

        Assert.True(result.IsSuccessful);
        Assert.Equal(2, result.Containers.Count);
        Assert.All(result.Containers, c =>
        {
            Assert.Equal("Small", c.Template!.Name);
            Assert.True(c.TotalWeight <= 22m);
        });
        AssertAllContainersValid(items, result);
    }

    [Fact]
    public void BulkOptimization_PassACeilingAndPassBFallback_ProduceValidOptimalContainers()
    {
        // Pass A scenario: 1000 light units, weight cap forces 70 per box (0.5m * 70 = 35m) -> selects tightest box hitting 70
        var itemsPassA = new List<WeightedItemSpec>
        {
            new(1, 15m, 10m, 8m, Weight: 0.5m, Quantity: 1000)
        };
        var options = new MultiContainerOptions
        {
            MaxWeightPerContainer = 35m,
            EnableBulkOptimization = true
        };

        var passAResult = MultiContainerPacker.Pack(itemsPassA, StandardTemplates, options);
        Assert.True(passAResult.IsSuccessful);
        Assert.Equal(15, passAResult.Containers.Count); // ceil(1000 / 70) = 15
        Assert.All(passAResult.Containers, c => Assert.True(c.TotalWeight <= 35m));
        AssertAllContainersValid(itemsPassA, passAResult);

        // Pass B fallback: weight cap is high, volume is the bottleneck -> all templates under globalStopCount (100)
        var itemsPassB = new List<WeightedItemSpec>
        {
            new(2, 20m, 15m, 12m, Weight: 0.2m, Quantity: 150)
        };
        var passBTemplates = new List<ContainerTemplate>
        {
            new(10, "Box40", 40m, 30m, 20m),
            new(11, "Box60", 60m, 40m, 30m)
        };

        var passBResult = MultiContainerPacker.Pack(itemsPassB, passBTemplates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 500m,
            EnableBulkOptimization = true
        });
        Assert.True(passBResult.IsSuccessful);
        Assert.All(passBResult.Containers, c => Assert.Equal("Box60", c.Template!.Name));
        AssertAllContainersValid(itemsPassB, passBResult);
    }

    [Fact]
    public void IdenticalTailReuse_MatchesNonBulkMultiContainerParity()
    {
        var items = new List<WeightedItemSpec>
        {
            new(1, 45m, 35m, 25m, Weight: 12m, Quantity: 2),   // Large front items
            new(2, 20m, 15m, 10m, Weight: 3.5m, Quantity: 180) // Identical tail
        };

        var options = new MultiContainerOptions
        {
            MaxContainers = 100,
            MaxWeightPerContainer = 35m,
            EnableBulkOptimization = false
        };

        var result = MultiContainerPacker.Pack(items, StandardTemplates, options);

        Assert.True(result.IsSuccessful);
        Assert.All(result.Containers, c => Assert.True(c.TotalWeight <= 35m));
        AssertAllContainersValid(items, result);
    }

    [Fact]
    public void OversizeByDimensionsOrWeight_CreatesOversizedContainers()
    {
        var items = new List<WeightedItemSpec>
        {
            new(1, 200m, 100m, 50m, Weight: 10m, Quantity: 1), // Oversize by dims
            new(2, 20m, 15m, 10m, Weight: 45m, Quantity: 1),   // Oversize by weight (> 35kg)
            new(3, 20m, 15m, 10m, Weight: 2m, Quantity: 2)     // Fits SmallBox
        };

        var result = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 35m
        });

        Assert.True(result.IsSuccessful);
        Assert.Equal(3, result.Containers.Count);
        Assert.Equal(2, result.Containers.Count(c => c.IsOversized));
        Assert.Equal(1, result.Containers.Count(c => !c.IsOversized));
        AssertAllContainersValid(items, result);
    }

    [Fact]
    public void MaxContainersExceeded_ReturnsPartialContainersAndUnpackedItems()
    {
        // Exact ExtraLargeBox dimensions (70x45x60) -> at most 1 unit fits per container
        var items = new List<WeightedItemSpec>
        {
            new(1, 70m, 45m, 60m, Weight: 10m, Quantity: 5)
        };

        var result = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions
        {
            MaxContainers = 3,
            EnableBulkOptimization = false
        });

        Assert.False(result.IsSuccessful);
        Assert.NotNull(result.ErrorMessage);
        Assert.Equal(3, result.Containers.Count);
        Assert.Equal(2, result.UnpackedItems.Sum(u => u.Quantity));
        AssertAllContainersValid(items, result);
    }

    [Fact]
    public void NullGuards_ThrowArgumentNullException()
    {
        var items = new List<WeightedItemSpec> { new(1, 10m, 10m, 10m, 1m, 1) };

        Assert.Throws<ArgumentNullException>(() => MultiContainerPacker.Pack(null!, StandardTemplates));
        Assert.Throws<ArgumentNullException>(() => MultiContainerPacker.Pack(items, null!));
    }

    [Theory]
    [InlineData(0, 0.8, 100, 200)]
    [InlineData(-5, 0.8, 100, 200)]
    [InlineData(50, -0.01, 100, 200)]
    [InlineData(50, 1.01, 100, 200)]
    [InlineData(50, 0.8, 0, 200)]
    [InlineData(50, 0.8, -1, 200)]
    [InlineData(50, 0.8, 100, 99)]
    public void InvalidOptions_ThrowArgumentOutOfRangeException(
        int bulkMinQty,
        double bulkDominanceRatio,
        int initialCandLimit,
        int maxAdaptiveCandLimit)
    {
        var items = new List<WeightedItemSpec> { new(1, 10m, 10m, 10m, 1m, 1) };
        var options = new MultiContainerOptions
        {
            BulkMinimumQuantity = bulkMinQty,
            BulkDominanceRatio = (decimal)bulkDominanceRatio,
            InitialCandidateLimit = initialCandLimit,
            MaxAdaptiveCandidateLimit = maxAdaptiveCandLimit
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => MultiContainerPacker.Pack(items, StandardTemplates, options));
    }

    [Fact]
    public void NegativeWeights_AreClampedToZero()
    {
        var items = new List<WeightedItemSpec>
        {
            new(1, 15m, 10m, 10m, Weight: -5m, Quantity: 3)
        };

        var result = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 10m
        });

        Assert.True(result.IsSuccessful);
        Assert.Equal(0m, result.TotalWeight);
        Assert.All(result.Containers, c => Assert.Equal(0m, c.TotalWeight));
        AssertAllContainersValid(items, result);
    }

    [Fact]
    public void BulkOptimization_PerTemplateMaxWeight_WithAndWithoutGlobalLimit_SelectsHighestCountAndTightestTemplate()
    {
        // Case 1: Global MaxWeightPerContainer == null, templates define different MaxWeight values
        var perTemplateCaps = new List<ContainerTemplate>
        {
            new(1, "Small_10kg", 30m, 30m, 30m, MaxWeight: 10m),
            new(2, "Medium_20kg", 40m, 40m, 40m, MaxWeight: 20m),
            new(3, "Large_20kg", 60m, 60m, 60m, MaxWeight: 20m)
        };
        var items = new List<WeightedItemSpec>
        {
            new(1, 5m, 5m, 5m, Weight: 1m, Quantity: 60)
        };

        var resNoGlobal = MultiContainerPacker.Pack(items, perTemplateCaps, new MultiContainerOptions
        {
            MaxWeightPerContainer = null,
            EnableBulkOptimization = true,
            BulkMinimumQuantity = 50
        });

        Assert.True(resNoGlobal.IsSuccessful);
        Assert.Equal(3, resNoGlobal.Containers.Count);
        Assert.All(resNoGlobal.Containers, c =>
        {
            Assert.Equal("Medium_20kg", c.Template!.Name);
            Assert.Equal(20, c.Placements.Count);
            Assert.True(c.TotalWeight <= 20m);
        });
        AssertAllContainersValid(items, resNoGlobal);

        // Case 2: Pass A ceiling missed on unlimited-weight Large box (geometry caps at 4), Pass B picks tightest Small box (also 4)
        var passBFallbackTemplates = new List<ContainerTemplate>
        {
            new(10, "TightSmall_4kg", 20m, 20m, 20m, MaxWeight: 4m), // effectiveCap = 4, fits 4
            new(11, "AwkwardLarge_NoCap", 25m, 25m, 15m, MaxWeight: null) // effectiveCap = 9, geometry fits only 4
        };
        var cubes = new List<WeightedItemSpec>
        {
            new(2, 10m, 10m, 10m, Weight: 1m, Quantity: 60)
        };

        var resPassBTie = MultiContainerPacker.Pack(cubes, passBFallbackTemplates, new MultiContainerOptions
        {
            MaxWeightPerContainer = null,
            EnableBulkOptimization = true,
            BulkMinimumQuantity = 50
        });

        Assert.True(resPassBTie.IsSuccessful);
        Assert.Equal(15, resPassBTie.Containers.Count);
        Assert.All(resPassBTie.Containers, c =>
        {
            Assert.Equal("TightSmall_4kg", c.Template!.Name);
            Assert.Equal(4, c.Placements.Count);
            Assert.True(c.TotalWeight <= 4m);
        });
        AssertAllContainersValid(cubes, resPassBTie);

        // Case 3: Global MaxWeightPerContainer overrides larger template MaxWeight while tighter template MaxWeight still applies
        var resWithGlobal = MultiContainerPacker.Pack(items, perTemplateCaps, new MultiContainerOptions
        {
            MaxWeightPerContainer = 15m,
            EnableBulkOptimization = true,
            BulkMinimumQuantity = 50
        });

        Assert.True(resWithGlobal.IsSuccessful);
        Assert.Equal(4, resWithGlobal.Containers.Count);
        Assert.All(resWithGlobal.Containers, c =>
        {
            Assert.Equal("Medium_20kg", c.Template!.Name);
            Assert.Equal(15, c.Placements.Count);
            Assert.True(c.TotalWeight <= 15m);
        });
        AssertAllContainersValid(items, resWithGlobal);
    }

    [Fact]
    public void IdenticalTailReuse_SameDimensionsDifferentWeights_RespectsWeightLimits()
    {
        var items = new List<WeightedItemSpec>
        {
            new(1, 20m, 15m, 10m, Weight: 1m, Quantity: 4),
            new(2, 20m, 15m, 10m, Weight: 20m, Quantity: 6)
        };

        var result = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions
        {
            MaxWeightPerContainer = 25m,
            EnableBulkOptimization = false
        });

        Assert.True(result.IsSuccessful);
        Assert.All(result.Containers, c => Assert.True(c.TotalWeight <= 25m, $"Weight {c.TotalWeight} exceeded 25kg."));
        AssertAllContainersValid(items, result);
        AssertMultiContainerInvariants(items, result, maxWeightPerContainer: 25m);
    }

    [Fact]
    public void Determinism_RepeatedCallsProduceIdenticalResults()
    {
        var templates = new List<ContainerTemplate>
        {
            new(1, "S", 25m, 20m, 15m, MaxWeight: 15m),
            new(2, "M", 45m, 35m, 25m, MaxWeight: 30m),
            new(3, "L", 70m, 45m, 60m)
        };
        var items = new List<WeightedItemSpec>
        {
            new(1, 15m, 10m, 8m, Weight: 0.5m, Quantity: 95),
            new(2, 30m, 20m, 12m, Weight: 6.5m, Quantity: 4),
            new(3, 12m, 10m, 8m, Weight: 1.2m, Quantity: 7)
        };
        var options = new MultiContainerOptions { MaxWeightPerContainer = 28m, EnableBulkOptimization = true };

        var baseline = MultiContainerPacker.Pack(items, templates, options);
        for (int run = 0; run < 5; run++)
        {
            var current = MultiContainerPacker.Pack(items, templates, options);
            Assert.Equal(baseline.IsSuccessful, current.IsSuccessful);
            Assert.Equal(baseline.TotalWeight, current.TotalWeight);
            Assert.Equal(baseline.TotalItemVolume, current.TotalItemVolume);
            Assert.Equal(baseline.Containers.Count, current.Containers.Count);
            Assert.Equal(baseline.UnpackedItems.Count, current.UnpackedItems.Count);

            for (int c = 0; c < baseline.Containers.Count; c++)
            {
                var bc = baseline.Containers[c];
                var cc = current.Containers[c];
                Assert.Equal(bc.Template?.Id, cc.Template?.Id);
                Assert.Equal(bc.TotalWeight, cc.TotalWeight);
                Assert.Equal(bc.VolumeUtilizationPercent, cc.VolumeUtilizationPercent);
                Assert.Equal(bc.IsOversized, cc.IsOversized);
                Assert.Equal(bc.Placements, cc.Placements);
            }
        }
    }

    [Fact]
    public void RandomizedDifferentialInvariantFuzz_50Trials_BulkOnAndOff_AllInvariantsHold()
    {
        var rng = new Random(20261219);

        for (int trial = 0; trial < 50; trial++)
        {
            int templateCount = rng.Next(2, 7);
            var templates = new List<ContainerTemplate>(templateCount);
            for (int t = 0; t < templateCount; t++)
            {
                decimal len = Math.Round((decimal)(25 + rng.NextDouble() * 95), 2);
                decimal wid = Math.Round((decimal)(20 + rng.NextDouble() * 70), 2);
                decimal hgt = Math.Round((decimal)(15 + rng.NextDouble() * 80), 2);
                decimal? tMaxWeight = rng.Next(3) == 0 ? null : Math.Round((decimal)(8 + rng.NextDouble() * 45), 2);
                templates.Add(new ContainerTemplate(t + 1, $"T{t + 1}", len, wid, hgt, tMaxWeight));
            }

            int typeCount = rng.Next(1, 6);
            var items = new List<WeightedItemSpec>(typeCount);
            for (int i = 0; i < typeCount; i++)
            {
                decimal d1 = Math.Round((decimal)(4 + rng.NextDouble() * 36), 2);
                decimal d2 = Math.Round((decimal)(3 + rng.NextDouble() * 28), 2);
                decimal d3 = Math.Round((decimal)(2 + rng.NextDouble() * 20), 2);
                decimal weight = rng.Next(6) == 0 ? 0m : Math.Round((decimal)(0.2 + rng.NextDouble() * 12), 2);
                int qty = (i == 0 && rng.Next(2) == 0) ? rng.Next(50, 95) : rng.Next(1, 12);
                items.Add(new WeightedItemSpec(i + 1, d1, d2, d3, weight, qty));
            }

            decimal? globalMaxWeight = rng.Next(2) == 0 ? null : Math.Round((decimal)(12 + rng.NextDouble() * 35), 2);
            int maxContainers = rng.Next(40, 120);

            var bulkOnOpts = new MultiContainerOptions
            {
                MaxContainers = maxContainers,
                MaxWeightPerContainer = globalMaxWeight,
                EnableBulkOptimization = true,
                BulkMinimumQuantity = 50,
                BulkDominanceRatio = 0.8m
            };

            var bulkOffOpts = bulkOnOpts with { EnableBulkOptimization = false };

            var resBulkOn = MultiContainerPacker.Pack(items, templates, bulkOnOpts);
            var resBulkOff = MultiContainerPacker.Pack(items, templates, bulkOffOpts);

            AssertAllContainersValid(items, resBulkOn);
            AssertAllContainersValid(items, resBulkOff);
            AssertMultiContainerInvariants(items, resBulkOn, globalMaxWeight);
            AssertMultiContainerInvariants(items, resBulkOff, globalMaxWeight);

            if (resBulkOn.IsSuccessful && resBulkOff.IsSuccessful)
            {
                Assert.Equal(resBulkOn.TotalWeight, resBulkOff.TotalWeight);
                Assert.Equal(resBulkOn.TotalItemVolume, resBulkOff.TotalItemVolume);
            }
        }
    }

    private static void AssertMultiContainerInvariants(
        IReadOnlyList<WeightedItemSpec> items,
        MultiContainerPackResult result,
        decimal? maxWeightPerContainer)
    {
        var weightLookup = items
            .Where(i => i.Quantity > 0 && i.Dim1 > 0m && i.Dim2 > 0m && i.Dim3 > 0m)
            .GroupBy(i => (i.Id, i.Dim1, i.Dim2, i.Dim3))
            .ToDictionary(g => g.Key, g => Math.Max(0m, g.First().Weight));

        var expectedCounts = items
            .Where(i => i.Quantity > 0 && i.Dim1 > 0m && i.Dim2 > 0m && i.Dim3 > 0m)
            .GroupBy(i => (i.Id, i.Dim1, i.Dim2, i.Dim3))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        var actualCounts = new Dictionary<(int Id, decimal D1, decimal D2, decimal D3), int>();

        foreach (var c in result.Containers)
        {
            decimal sumWeight = 0m;
            foreach (var p in c.Placements)
            {
                var key = (p.Id, p.Dim1, p.Dim2, p.Dim3);
                actualCounts[key] = actualCounts.TryGetValue(key, out int cnt) ? cnt + 1 : 1;
                if (weightLookup.TryGetValue(key, out decimal unitW))
                {
                    sumWeight += unitW;
                }
            }

            Assert.Equal(sumWeight, c.TotalWeight);

            if (!c.IsOversized)
            {
                Assert.NotNull(c.Template);
                if (maxWeightPerContainer is > 0m)
                {
                    Assert.True(c.TotalWeight <= maxWeightPerContainer.Value,
                        $"Container {c.Template!.Name} weight {c.TotalWeight} exceeded global cap {maxWeightPerContainer.Value}.");
                }
                if (c.Template!.MaxWeight is > 0m)
                {
                    Assert.True(c.TotalWeight <= c.Template.MaxWeight.Value,
                        $"Container {c.Template.Name} weight {c.TotalWeight} exceeded template cap {c.Template.MaxWeight.Value}.");
                }
                Assert.InRange(c.VolumeUtilizationPercent, 0m, 100.01m);
            }
        }

        foreach (var u in result.UnpackedItems)
        {
            var key = (u.Id, u.Dim1, u.Dim2, u.Dim3);
            actualCounts[key] = actualCounts.TryGetValue(key, out int cnt) ? cnt + u.Quantity : u.Quantity;
        }

        Assert.Equal(expectedCounts.Count, actualCounts.Count);
        foreach (var kv in expectedCounts)
        {
            Assert.True(actualCounts.TryGetValue(kv.Key, out int actualQty) && actualQty == kv.Value,
                $"Unit count mismatch for item {kv.Key}: expected {kv.Value}, actual {actualQty}.");
        }
    }
}
