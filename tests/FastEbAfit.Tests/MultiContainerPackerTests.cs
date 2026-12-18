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
        // Pass A scenario: 1000 light units, weight cap forces 76 per box -> selects tightest box hitting 76
        var itemsPassA = new List<WeightedItemSpec>
        {
            new(1, 19m, 8m, 12m, Weight: 0.46m, Quantity: 1000)
        };
        var options = new MultiContainerOptions
        {
            MaxWeightPerContainer = 35m,
            EnableBulkOptimization = true
        };

        var passAResult = MultiContainerPacker.Pack(itemsPassA, StandardTemplates, options);
        Assert.True(passAResult.IsSuccessful);
        Assert.Equal(14, passAResult.Containers.Count); // ceil(1000 / 76) = 14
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
}
