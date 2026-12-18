#nullable enable

using System.Collections.Generic;
using System.Linq;
using CromulentBisgetti.ContainerPacking;
using CromulentBisgetti.ContainerPacking.Algorithms;
using CromulentBisgetti.ContainerPacking.Entities;
using FastEbAfit.CromulentBisgetti;
using Xunit;

namespace FastEbAfit.Tests;

public sealed class CromulentBisgettiAdapterTests
{
    [Fact]
    public void Adapter_ImplementsIPackingAlgorithm_AndDoesNotMutateInputItems()
    {
        IPackingAlgorithm algorithm = new FastEbAfitAlgorithm();
        var container = new Container(1, 60m, 40m, 30m);
        var items = new List<Item>
        {
            new(10, 30m, 20m, 15m, 3),
            new(20, 70m, 10m, 10m, 2) // Does not fit
        };

        var result = algorithm.Run(container, items);

        Assert.False(result.IsCompletePack);
        Assert.Equal(3, result.PackedItems.Count);
        Assert.Equal(2, result.UnpackedItems.Count);
        Assert.All(result.PackedItems, p => Assert.Equal(10, p.ID));
        Assert.All(result.UnpackedItems, u =>
        {
            Assert.Equal(20, u.ID);
            Assert.False(u.IsPacked);
        });

        // Input objects must remain completely unmutated
        Assert.Equal(3, items[0].Quantity);
        Assert.False(items[0].IsPacked);
        Assert.Equal(0m, items[0].CoordX);
        Assert.Equal(2, items[1].Quantity);

        GeometryTestAssertions.AssertCromulentResultValid(container, items, result);
    }

    [Fact]
    public void Adapter_WorksWithPackingServiceAndMatchesMetrics()
    {
        var containers = new List<Container> { new(7, 50m, 40m, 30m) };
        var items = new List<Item>
        {
            new(1, 25m, 20m, 15m, 8) // Exact 2x2x2 = 8 units = 100% fill
        };

        var fastRes = FastEbAfitAdapter.Run(containers[0], items);
        var refRes = PackingService.Pack(containers, items.Select(i => new Item(i.ID, i.Dim1, i.Dim2, i.Dim3, i.Quantity)).ToList(), new List<int> { (int)AlgorithmType.EB_AFIT })
            .Single().AlgorithmPackingResults.Single();

        Assert.True(fastRes.IsCompletePack);
        Assert.Equal(8, fastRes.PackedItems.Count);
        Assert.Empty(fastRes.UnpackedItems);
        Assert.Equal(100m, fastRes.PercentContainerVolumePacked);
        Assert.Equal(100m, fastRes.PercentItemVolumePacked);
        Assert.Equal(refRes.PackedItems.Count, fastRes.PackedItems.Count);
        GeometryTestAssertions.AssertCromulentResultValid(containers[0], items, fastRes);
    }

    [Fact]
    public void Adapter_NullArguments_ThrowArgumentNullException()
    {
        var container = new Container(1, 50m, 40m, 30m);
        var items = new List<Item> { new(1, 10m, 10m, 10m, 1) };

        Assert.Throws<System.ArgumentNullException>(() => FastEbAfitAdapter.Run(null!, items));
        Assert.Throws<System.ArgumentNullException>(() => FastEbAfitAdapter.Run(container, null!));

        IPackingAlgorithm algorithm = new FastEbAfitAlgorithm();
        Assert.Throws<System.ArgumentNullException>(() => algorithm.Run(null!, items));
        Assert.Throws<System.ArgumentNullException>(() => algorithm.Run(container, null!));
    }
}
