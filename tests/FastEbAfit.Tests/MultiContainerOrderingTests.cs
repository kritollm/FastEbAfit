#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Xunit;

namespace FastEbAfit.Tests;

public sealed class MultiContainerOrderingTests
{
    private static readonly ContainerTemplate[] StandardTemplates =
    {
        new(1, "Box-40x40x40-25kg", 40m, 40m, 40m, MaxWeight: 25m)
    };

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
        uint lo = (uint)bits[0];
        uint mid = (uint)bits[1];
        uint hi = (uint)bits[2];
        int scale = (bits[3] >> 16) & 0x7F;
        UInt128 u = ((UInt128)hi << 64) | ((UInt128)mid << 32) | lo;
        BigInteger mantissa = (BigInteger)u;
        if (bits[3] < 0) mantissa = -mantissa;
        return (mantissa, scale);
    }

    private static void AssertResultsIdentical(MultiContainerPackResult expected, MultiContainerPackResult actual)
    {
        Assert.Equal(expected.IsSuccessful, actual.IsSuccessful);
        Assert.Equal(expected.ErrorMessage, actual.ErrorMessage);
        Assert.Equal(expected.TotalWeight, actual.TotalWeight);
        Assert.Equal(expected.TotalItemVolume, actual.TotalItemVolume);
        Assert.Equal(expected.UnpackedItems.Count, actual.UnpackedItems.Count);
        Assert.Equal(expected.Containers.Count, actual.Containers.Count);

        for (int i = 0; i < expected.UnpackedItems.Count; i++)
        {
            Assert.Equal(expected.UnpackedItems[i], actual.UnpackedItems[i]);
        }

        for (int i = 0; i < expected.Containers.Count; i++)
        {
            var ec = expected.Containers[i];
            var ac = actual.Containers[i];
            Assert.Equal(ec.Template, ac.Template);
            Assert.Equal(ec.Length, ac.Length);
            Assert.Equal(ec.Width, ac.Width);
            Assert.Equal(ec.Height, ac.Height);
            Assert.Equal(ec.TotalWeight, ac.TotalWeight);
            Assert.Equal(ec.VolumeUtilizationPercent, ac.VolumeUtilizationPercent);
            Assert.Equal(ec.IsOversized, ac.IsOversized);
            Assert.Equal(ec.Placements.Count, ac.Placements.Count);

            for (int j = 0; j < ec.Placements.Count; j++)
            {
                Assert.Equal(ec.Placements[j], ac.Placements[j]);
            }
        }
    }

    private static void AssertNoAliasedPlacements(MultiContainerPackResult result)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var c in result.Containers)
        {
            Assert.True(seen.Add(c.Placements), "Multiple containers must not share the same Placements array instance.");
        }
    }

    [Fact]
    public void DefaultOption_IsVolumeThenInputOrder()
    {
        var options = new MultiContainerOptions();
        Assert.Equal(MultiContainerOrderingStrategy.VolumeThenInputOrder, options.OrderingStrategy);
    }

    [Fact]
    public void InvalidOrderingStrategy_ThrowsArgumentOutOfRangeException()
    {
        var items = new[] { new WeightedItemSpec(1, 10m, 10m, 10m, Weight: 1m, Quantity: 2) };
        var options = new MultiContainerOptions { OrderingStrategy = (MultiContainerOrderingStrategy)999 };

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            MultiContainerPacker.Pack(items, StandardTemplates, options));
        Assert.Equal(nameof(MultiContainerOptions.OrderingStrategy), ex.ParamName);
    }

    [Fact]
    public void VolumeThenInputOrder_MatchesDefaultBitForBit_WithEqualVolumeInterleaving()
    {
        // Interleaved equal-volume items with different weights: input order must be preserved identically.
        var items = new[]
        {
            new WeightedItemSpec(1, 10m, 10m, 10m, Weight: 1m, Quantity: 10),
            new WeightedItemSpec(2, 10m, 10m, 10m, Weight: 12m, Quantity: 10),
            new WeightedItemSpec(3, 10m, 10m, 10m, Weight: 1m, Quantity: 10),
            new WeightedItemSpec(4, 10m, 10m, 10m, Weight: 12m, Quantity: 10),
        };

        var defaultResult = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions());
        var explicitResult = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenInputOrder
        });

        GeometryTestAssertions.AssertMultiContainerValid(items, defaultResult);
        GeometryTestAssertions.AssertMultiContainerValid(items, explicitResult);
        AssertResultsIdentical(defaultResult, explicitResult);
    }

    [Fact]
    public void SameDims_DiffWeights_WeightDescendingAndAutoBest_HitOptimal10BoxesAt100PercentWeight()
    {
        // 20 x 12 kg = 240 kg + 10 x 1 kg = 10 kg => 250 kg total, 25 kg cap => lower bound 10 boxes.
        // Light items listed first to expose the input-order trap (11 boxes vs 10 boxes).
        var items = new[]
        {
            new WeightedItemSpec(1, 10m, 10m, 10m, Weight: 1m, Quantity: 10),
            new WeightedItemSpec(2, 10m, 10m, 10m, Weight: 12m, Quantity: 20),
        };

        var inputOrder = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenInputOrder
        });
        var weightDesc = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenWeightDescending
        });
        var dominant = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending
        });
        var autoBest = MultiContainerPacker.Pack(items, StandardTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
        });

        GeometryTestAssertions.AssertMultiContainerValid(items, inputOrder);
        GeometryTestAssertions.AssertMultiContainerValid(items, weightDesc);
        GeometryTestAssertions.AssertMultiContainerValid(items, dominant);
        GeometryTestAssertions.AssertMultiContainerValid(items, autoBest);

        Assert.True(inputOrder.IsSuccessful);
        Assert.True(weightDesc.IsSuccessful);
        Assert.True(dominant.IsSuccessful);
        Assert.True(autoBest.IsSuccessful);

        // All weight-aware strategies hit the exact 10-box theoretical lower bound at 100% weight utilization.
        Assert.True(inputOrder.Containers.Count >= 10);
        Assert.Equal(10, weightDesc.Containers.Count);
        Assert.Equal(10, dominant.Containers.Count);
        Assert.Equal(10, autoBest.Containers.Count);

        Assert.All(weightDesc.Containers, c => Assert.Equal(25m, c.TotalWeight));
        Assert.All(dominant.Containers, c => Assert.Equal(25m, c.TotalWeight));
        Assert.All(autoBest.Containers, c => Assert.Equal(25m, c.TotalWeight));

        AssertNoAliasedPlacements(weightDesc);
        AssertNoAliasedPlacements(autoBest);
    }

    [Fact]
    public void DominantResourceDescending_MixedVolumeDenseHeavyAndBulkyLight_ValidAndBeatsOrMatchesVolume()
    {
        var templates = new[]
        {
            new ContainerTemplate(1, "Std-40x40x40-25kg", 40m, 40m, 40m, MaxWeight: 25m)
        };

        // Bulky light items (vol = 2000, weight = 0.5) vs smaller dense heavy items (vol = 1000, weight = 12).
        // Under pure volume sort, bulky light items consume the early slices; dominant resource elevates
        // the dense heavy items because 12/25 = 0.48 >> 2000/64000 = 0.03125.
        var items = new[]
        {
            new WeightedItemSpec(1, 20m, 10m, 10m, Weight: 0.5m, Quantity: 20),
            new WeightedItemSpec(2, 10m, 10m, 10m, Weight: 12m, Quantity: 16),
            new WeightedItemSpec(3, 8m, 8m, 8m, Weight: 1m, Quantity: 16),
        };

        var volOnly = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenInputOrder
        });
        var volWeight = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenWeightDescending
        });
        var dominant = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending
        });
        var autoBest = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
        });

        GeometryTestAssertions.AssertMultiContainerValid(items, volOnly);
        GeometryTestAssertions.AssertMultiContainerValid(items, volWeight);
        GeometryTestAssertions.AssertMultiContainerValid(items, dominant);
        GeometryTestAssertions.AssertMultiContainerValid(items, autoBest);

        Assert.True(dominant.IsSuccessful);
        Assert.True(autoBest.IsSuccessful);
        Assert.True(dominant.Containers.Count <= volOnly.Containers.Count);
        Assert.True(dominant.Containers.Count <= volWeight.Containers.Count);
        Assert.True(autoBest.Containers.Count <= dominant.Containers.Count);
    }

    [Fact]
    public void DominantResourceDescending_UnweightedTemplates_FallsBackToVolumeThenWeightDescending()
    {
        var unweightedTemplates = new[]
        {
            new ContainerTemplate(1, "Unweighted-30x30x30", 30m, 30m, 30m)
        };

        var items = new[]
        {
            new WeightedItemSpec(1, 10m, 10m, 10m, Weight: 1m, Quantity: 15),
            new WeightedItemSpec(2, 10m, 10m, 10m, Weight: 10m, Quantity: 15),
            new WeightedItemSpec(3, 15m, 10m, 10m, Weight: 2m, Quantity: 8),
        };

        var volWeight = MultiContainerPacker.Pack(items, unweightedTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenWeightDescending
        });
        var dominant = MultiContainerPacker.Pack(items, unweightedTemplates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending
        });

        GeometryTestAssertions.AssertMultiContainerValid(items, volWeight);
        GeometryTestAssertions.AssertMultiContainerValid(items, dominant);
        AssertResultsIdentical(volWeight, dominant);
    }

    [Fact]
    public void DominantResourceDescending_ExtremeDecimalWeights_DoesNotOverflow()
    {
        var templates = new[]
        {
            new ContainerTemplate(1, "Extreme-Weight", 40m, 40m, 40m, MaxWeight: 25_000_000_000_000_000_000_000m)
        };

        var items = new[]
        {
            new WeightedItemSpec(1, 10m, 10m, 10m, Weight: 1_000_000_000_000_000_000_000m, Quantity: 10),
            new WeightedItemSpec(2, 10m, 10m, 10m, Weight: 12_000_000_000_000_000_000_000m, Quantity: 20),
            new WeightedItemSpec(3, 20m, 10m, 10m, Weight: 0.0000000000000000000000000001m, Quantity: 4),
        };

        var dominant = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending
        });
        var autoBest = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
        });

        GeometryTestAssertions.AssertMultiContainerValid(items, dominant);
        GeometryTestAssertions.AssertMultiContainerValid(items, autoBest);
        Assert.True(dominant.IsSuccessful);
        Assert.True(autoBest.IsSuccessful);
        // Total weight = 250e21 + 4e-28 > 10 * 25e21, so exact weight enforcement requires 11 boxes.
        Assert.Equal(11, dominant.Containers.Count);
        Assert.Equal(11, autoBest.Containers.Count);
    }

    [Fact]
    public void AutoBest_IsAlwaysAtLeastAsGoodAsEveryIndividualStrategy_AcrossRandomizedWeightConstrainedOrders()
    {
        var templates = new[]
        {
            new ContainerTemplate(1, "S", 20m, 20m, 20m, MaxWeight: 10m),
            new ContainerTemplate(2, "M", 30m, 30m, 30m, MaxWeight: 18m),
            new ContainerTemplate(3, "L", 40m, 40m, 40m, MaxWeight: 25m),
        };

        var rng = new Random(13001);
        for (int trial = 0; trial < 40; trial++)
        {
            int specCount = rng.Next(2, 8);
            var items = new WeightedItemSpec[specCount];
            for (int i = 0; i < specCount; i++)
            {
                decimal d1 = rng.Next(5, 18);
                decimal d2 = rng.Next(5, 18);
                decimal d3 = rng.Next(5, 18);
                decimal weight = rng.Next(1, 15);
                int qty = rng.Next(1, 12);
                items[i] = new WeightedItemSpec(i + 1, d1, d2, d3, weight, qty);
            }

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

            GeometryTestAssertions.AssertMultiContainerValid(items, rAuto);
            AssertNoAliasedPlacements(rAuto);

            foreach (var single in new[] { rInput, rWeight, rDom })
            {
                if (single.IsSuccessful)
                {
                    Assert.True(rAuto.IsSuccessful);
                }

                if (rAuto.IsSuccessful == single.IsSuccessful)
                {
                    Assert.True(rAuto.UnpackedItems.Count <= single.UnpackedItems.Count);
                    if (rAuto.UnpackedItems.Count == single.UnpackedItems.Count)
                    {
                        Assert.True(
                            rAuto.Containers.Count <= single.Containers.Count,
                            $"Trial {trial}: AutoBest used {rAuto.Containers.Count} containers > {single.Containers.Count}.");
                        if (rAuto.Containers.Count == single.Containers.Count)
                        {
                            Assert.True(
                                TotalShippingVolumeExact(rAuto) <= TotalShippingVolumeExact(single),
                                $"Trial {trial}: AutoBest shipping volume exceeded single strategy on equal container count.");
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void AutoBest_Unweighted_MatchesVolumeThenInputOrder()
    {
        var templates = new[]
        {
            new ContainerTemplate(1, "Box", 30m, 30m, 30m)
        };
        var items = new[]
        {
            new WeightedItemSpec(1, 10m, 10m, 10m, Weight: 1m, Quantity: 20),
            new WeightedItemSpec(2, 10m, 10m, 10m, Weight: 10m, Quantity: 20),
        };

        var inputOrder = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.VolumeThenInputOrder
        });
        var autoBest = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
        });

        AssertResultsIdentical(inputOrder, autoBest);
    }

    [Fact]
    public void AutoBest_WithBulkAndMixedRemainder_PacksCorrectlyWithNoAliasing()
    {
        var templates = new[]
        {
            new ContainerTemplate(1, "Box-40-25kg", 40m, 40m, 40m, MaxWeight: 25m)
        };
        // 150 units of bulk item (triggers bulk optimization) + mixed heavy/light remainder items.
        var items = new[]
        {
            new WeightedItemSpec(1, 10m, 10m, 10m, Weight: 1m, Quantity: 150),
            new WeightedItemSpec(2, 10m, 10m, 10m, Weight: 12m, Quantity: 10),
            new WeightedItemSpec(3, 10m, 10m, 10m, Weight: 1m, Quantity: 5),
        };

        var result = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            EnableBulkOptimization = true,
            BulkMinimumQuantity = 50,
            BulkDominanceRatio = 0.8m,
            OrderingStrategy = MultiContainerOrderingStrategy.AutoBest
        });

        GeometryTestAssertions.AssertMultiContainerValid(items, result);
        Assert.True(result.IsSuccessful);
        AssertNoAliasedPlacements(result);
    }

    [Fact]
    public void AllStrategies_AreDeterministicAcrossRepeatedAndParallelCalls()
    {
        var items = new[]
        {
            new WeightedItemSpec(1, 10m, 10m, 10m, Weight: 1m, Quantity: 10),
            new WeightedItemSpec(2, 10m, 10m, 10m, Weight: 12m, Quantity: 20),
            new WeightedItemSpec(3, 15m, 10m, 10m, Weight: 3m, Quantity: 6),
        };

        foreach (MultiContainerOrderingStrategy strategy in Enum.GetValues<MultiContainerOrderingStrategy>())
        {
            var options = new MultiContainerOptions { OrderingStrategy = strategy };
            var baseline = MultiContainerPacker.Pack(items, StandardTemplates, options);
            GeometryTestAssertions.AssertMultiContainerValid(items, baseline);

            var parallelResults = new MultiContainerPackResult[8];
            Parallel.For(0, parallelResults.Length, i =>
            {
                parallelResults[i] = MultiContainerPacker.Pack(items, StandardTemplates, options);
            });

            foreach (var r in parallelResults)
            {
                AssertResultsIdentical(baseline, r);
            }
        }
    }

    [Fact]
    public void DominantResourceDescending_HighPrecisionEqualRoundedVolume_RanksStrictlyLargerFirst()
    {
        // Astra #6 precision repro:
        // x = 3.0000000000000000000000000001m => (2 * x * 0.5) rounds to 3m in decimal,
        // matching (2 * 3 * 0.5) = 3m. Exact 10^84 volume math must rank item 2 strictly first.
        const decimal x = 3.0000000000000000000000000001m;
        var templates = new[]
        {
            new ContainerTemplate(1, "UnitBox", 2m, 3.1m, 0.5m)
        };
        var items = new[]
        {
            new WeightedItemSpec(1, 2m, 3m, 0.5m, Weight: 0m, Quantity: 1),
            new WeightedItemSpec(2, 2m, x, 0.5m, Weight: 0m, Quantity: 1),
        };

        var result = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending
        });

        Assert.True(result.IsSuccessful);
        Assert.Equal(2, result.Containers.Count);
        Assert.Equal(2, result.Containers[0].Placements[0].Id);
        Assert.Equal(1, result.Containers[1].Placements[0].Id);
    }

    [Fact]
    public void DominantResourceDescending_TinySub1eMinus10Dimensions_DoesNotUnderflowReferenceVolume()
    {
        // Astra #6 underflow repro:
        // d = 1e-10m => decimal d*d*d = 1e-30 underflows to 0m.
        // With exact 10^84 volume math, item 2 (vol ratio 0.9, weight ratio 0.1) strictly beats
        // item 1 (vol ratio 0.6, weight ratio 0.3) instead of falling back to weight ratio.
        const decimal d = 1e-10m;
        var templates = new[]
        {
            new ContainerTemplate(1, "TinyBox", d, d, d, MaxWeight: 1m)
        };
        var items = new[]
        {
            new WeightedItemSpec(1, 0.6m * d, d, d, Weight: 0.3m, Quantity: 1),
            new WeightedItemSpec(2, 0.9m * d, d, d, Weight: 0.1m, Quantity: 1),
        };

        var result = MultiContainerPacker.Pack(items, templates, new MultiContainerOptions
        {
            OrderingStrategy = MultiContainerOrderingStrategy.DominantResourceDescending
        });

        Assert.True(result.IsSuccessful);
        Assert.Equal(2, result.Containers.Count);
        Assert.Equal(2, result.Containers[0].Placements[0].Id);
        Assert.Equal(1, result.Containers[1].Placements[0].Id);
    }
}
