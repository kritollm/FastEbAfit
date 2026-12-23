#nullable enable

using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace FastEbAfit;

/// <summary>
/// Container template definition for multi-container packing.
/// </summary>
public sealed record ContainerTemplate
{
    /// <summary>Caller-supplied template identifier.</summary>
    public int Id { get; init; }

    /// <summary>Human-readable template name.</summary>
    public string Name { get; init; }

    /// <summary>Container length (in consistent length units, e.g., cm) in the canonical orientation.</summary>
    public decimal Length { get; init; }

    /// <summary>Container width in the canonical orientation.</summary>
    public decimal Width { get; init; }

    /// <summary>Container height in the canonical orientation.</summary>
    public decimal Height { get; init; }

    /// <summary>Optional maximum weight capacity for this template.</summary>
    public decimal? MaxWeight { get; init; }

    /// <summary>Permitted 3D orientations for this container template (default: <see cref="ItemOrientations.Fixed"/>).</summary>
    public ItemOrientations AllowedOrientations { get; init; }

    /// <summary>
    /// Initializes a container template locked to its canonical <see cref="ItemOrientations.Fixed"/> orientation.
    /// </summary>
    /// <param name="Id">Caller-supplied template identifier.</param>
    /// <param name="Name">Human-readable template name.</param>
    /// <param name="Length">Container length.</param>
    /// <param name="Width">Container width.</param>
    /// <param name="Height">Container height.</param>
    /// <param name="MaxWeight">Optional maximum weight capacity for this template.</param>
    public ContainerTemplate(
        int Id,
        string Name,
        decimal Length,
        decimal Width,
        decimal Height,
        decimal? MaxWeight)
        : this(Id, Name, Length, Width, Height, MaxWeight, ItemOrientations.Fixed)
    {
    }

    /// <summary>
    /// Initializes a container template with optional weight limit and allowed orientations.
    /// </summary>
    /// <param name="Id">Caller-supplied template identifier.</param>
    /// <param name="Name">Human-readable template name.</param>
    /// <param name="Length">Container length in the canonical orientation.</param>
    /// <param name="Width">Container width in the canonical orientation.</param>
    /// <param name="Height">Container height in the canonical orientation.</param>
    /// <param name="MaxWeight">Optional maximum weight capacity for this template.</param>
    /// <param name="AllowedOrientations">Permitted 3D orientations for this container template.</param>
    [JsonConstructor]
    public ContainerTemplate(
        int Id,
        string Name,
        decimal Length,
        decimal Width,
        decimal Height,
        decimal? MaxWeight = null,
        ItemOrientations AllowedOrientations = ItemOrientations.Fixed)
    {
        this.Id = Id;
        this.Name = Name;
        this.Length = Length;
        this.Width = Width;
        this.Height = Height;
        this.MaxWeight = MaxWeight;
        this.AllowedOrientations = AllowedOrientations;
    }

    /// <summary>
    /// Deconstructs this template into its six v1.0.0–v1.2.0 components.
    /// </summary>
    public void Deconstruct(
        out int Id,
        out string Name,
        out decimal Length,
        out decimal Width,
        out decimal Height,
        out decimal? MaxWeight)
    {
        Id = this.Id;
        Name = this.Name;
        Length = this.Length;
        Width = this.Width;
        Height = this.Height;
        MaxWeight = this.MaxWeight;
    }

    /// <summary>
    /// Deconstructs this template into all seven components, including <paramref name="AllowedOrientations"/>.
    /// </summary>
    public void Deconstruct(
        out int Id,
        out string Name,
        out decimal Length,
        out decimal Width,
        out decimal Height,
        out decimal? MaxWeight,
        out ItemOrientations AllowedOrientations)
    {
        Id = this.Id;
        Name = this.Name;
        Length = this.Length;
        Width = this.Width;
        Height = this.Height;
        MaxWeight = this.MaxWeight;
        AllowedOrientations = this.AllowedOrientations;
    }
}

/// <summary>
/// Item specification with optional weight, quantity, and rotation constraints for multi-container packing.
/// </summary>
public readonly record struct WeightedItemSpec
{
    /// <summary>Caller-supplied item identifier.</summary>
    public int Id { get; init; }

    /// <summary>First item dimension (Length along X in the canonical <see cref="ItemOrientations.Fixed"/> orientation).</summary>
    public decimal Dim1 { get; init; }

    /// <summary>Second item dimension (Width along Z in the canonical <see cref="ItemOrientations.Fixed"/> orientation).</summary>
    public decimal Dim2 { get; init; }

    /// <summary>Third item dimension (Height along Y / vertical in the canonical <see cref="ItemOrientations.Fixed"/> and <see cref="ItemOrientations.UprightOnly"/> orientations).</summary>
    public decimal Dim3 { get; init; }

    /// <summary>Weight of a single unit.</summary>
    public decimal Weight { get; init; }

    /// <summary>Number of units.</summary>
    public int Quantity { get; init; }

    /// <summary>Permitted 3D orientations for this item (default: <see cref="ItemOrientations.All"/>).</summary>
    public ItemOrientations AllowedOrientations { get; init; }

    /// <summary>
    /// Initializes an empty weighted item specification with <see cref="AllowedOrientations"/> defaulted to <see cref="ItemOrientations.All"/>.
    /// </summary>
    public WeightedItemSpec()
    {
        AllowedOrientations = ItemOrientations.All;
    }

    /// <summary>
    /// Initializes a weighted item specification allowing all 6 orthogonal orientations.
    /// </summary>
    /// <param name="Id">Caller-supplied item identifier.</param>
    /// <param name="Dim1">First item dimension (Length along X when upright).</param>
    /// <param name="Dim2">Second item dimension (Width along Z when upright).</param>
    /// <param name="Dim3">Third item dimension (Height along Y when upright).</param>
    /// <param name="Weight">Weight of a single unit.</param>
    /// <param name="Quantity">Number of units.</param>
    public WeightedItemSpec(int Id, decimal Dim1, decimal Dim2, decimal Dim3, decimal Weight, int Quantity)
        : this(Id, Dim1, Dim2, Dim3, Weight, Quantity, ItemOrientations.All)
    {
    }

    /// <summary>
    /// Initializes a weighted item specification with explicit weight, quantity, and allowed orientations.
    /// </summary>
    /// <param name="Id">Caller-supplied item identifier.</param>
    /// <param name="Dim1">First item dimension (Length along X when upright).</param>
    /// <param name="Dim2">Second item dimension (Width along Z when upright).</param>
    /// <param name="Dim3">Third item dimension (Height along Y when upright).</param>
    /// <param name="Weight">Weight of a single unit.</param>
    /// <param name="Quantity">Number of units.</param>
    /// <param name="AllowedOrientations">Permitted 3D orientations for this item.</param>
    public WeightedItemSpec(
        int Id,
        decimal Dim1,
        decimal Dim2,
        decimal Dim3,
        decimal Weight = 0m,
        int Quantity = 1,
        ItemOrientations AllowedOrientations = ItemOrientations.All)
    {
        this.Id = Id;
        this.Dim1 = Dim1;
        this.Dim2 = Dim2;
        this.Dim3 = Dim3;
        this.Weight = Weight;
        this.Quantity = Quantity;
        this.AllowedOrientations = AllowedOrientations;
    }

    /// <summary>
    /// Deconstructs this specification into its six v1.0.0 components.
    /// </summary>
    /// <param name="Id">Caller-supplied item identifier.</param>
    /// <param name="Dim1">First item dimension.</param>
    /// <param name="Dim2">Second item dimension.</param>
    /// <param name="Dim3">Third item dimension.</param>
    /// <param name="Weight">Weight of a single unit.</param>
    /// <param name="Quantity">Number of units.</param>
    public void Deconstruct(
        out int Id,
        out decimal Dim1,
        out decimal Dim2,
        out decimal Dim3,
        out decimal Weight,
        out int Quantity)
    {
        Id = this.Id;
        Dim1 = this.Dim1;
        Dim2 = this.Dim2;
        Dim3 = this.Dim3;
        Weight = this.Weight;
        Quantity = this.Quantity;
    }

    /// <summary>
    /// Deconstructs this specification into all seven components, including <paramref name="AllowedOrientations"/>.
    /// </summary>
    /// <param name="Id">Caller-supplied item identifier.</param>
    /// <param name="Dim1">First item dimension.</param>
    /// <param name="Dim2">Second item dimension.</param>
    /// <param name="Dim3">Third item dimension.</param>
    /// <param name="Weight">Weight of a single unit.</param>
    /// <param name="Quantity">Number of units.</param>
    /// <param name="AllowedOrientations">Permitted 3D orientations for this item.</param>
    public void Deconstruct(
        out int Id,
        out decimal Dim1,
        out decimal Dim2,
        out decimal Dim3,
        out decimal Weight,
        out int Quantity,
        out ItemOrientations AllowedOrientations)
    {
        Id = this.Id;
        Dim1 = this.Dim1;
        Dim2 = this.Dim2;
        Dim3 = this.Dim3;
        Weight = this.Weight;
        Quantity = this.Quantity;
        AllowedOrientations = this.AllowedOrientations;
    }
}

/// <summary>
/// Item ordering strategy used by <see cref="MultiContainerPacker"/> during multi-container packing.
/// </summary>
public enum MultiContainerOrderingStrategy
{
    /// <summary>
    /// Sort item groups by volume descending, preserving input order on equal-volume ties.
    /// This is the default strategy and is bit-for-bit identical to v1.2.0 behavior.
    /// </summary>
    VolumeThenInputOrder = 0,

    /// <summary>
    /// Sort item groups by volume descending, breaking equal-volume ties by weight descending
    /// and then input order ascending. Keeps lighter items available as weight fillers on weight-constrained orders.
    /// </summary>
    VolumeThenWeightDescending = 1,

    /// <summary>
    /// Sort item groups by 2D vector bin-packing dominant resource score
    /// <c>max(volume / refVolume, weight / refWeight)</c> descending, tie-breaking by volume descending,
    /// weight descending, and input order ascending. Falls back to <see cref="VolumeThenWeightDescending"/>
    /// when no container template has a weight limit.
    /// </summary>
    DominantResourceDescending = 2,

    /// <summary>
    /// For weight-constrained multi-container orders, evaluate distinct candidate orderings
    /// (<see cref="VolumeThenInputOrder"/>, <see cref="VolumeThenWeightDescending"/>, and
    /// <see cref="DominantResourceDescending"/>), skipping duplicate orderings and skipping extra passes
    /// when unweighted or single-container packing succeeds. Selects the best result by success,
    /// fewest unpacked items, fewest containers, and lowest total shipping container volume.
    /// </summary>
    AutoBest = 3
}

/// <summary>
/// Configuration options for <see cref="MultiContainerPacker"/>.
/// </summary>
public sealed record MultiContainerOptions
{
    /// <summary>Maximum number of output containers allowed (default: 50).</summary>
    public int MaxContainers { get; init; } = 50;

    /// <summary>Optional global maximum weight per container (combined via minimum with per-template <see cref="ContainerTemplate.MaxWeight"/>).</summary>
    public decimal? MaxWeightPerContainer { get; init; }

    /// <summary>Enable fast-path cloning when a single item type dominates the order (default: true).</summary>
    public bool EnableBulkOptimization { get; init; } = true;

    /// <summary>Minimum quantity of the dominant item required to trigger bulk optimization (default: 50).</summary>
    public int BulkMinimumQuantity { get; init; } = 50;

    /// <summary>Minimum fraction (0..1) of total units held by the dominant item to trigger bulk optimization (default: 0.8).</summary>
    public decimal BulkDominanceRatio { get; init; } = 0.8m;

    /// <summary>Initial candidate slice size passed per container iteration (default: 100).</summary>
    public int InitialCandidateLimit { get; init; } = 100;

    /// <summary>Fallback candidate slice size if the initial slice yields no valid packing (default: 200).</summary>
    public int MaxAdaptiveCandidateLimit { get; init; } = 200;

    /// <summary>When weight limits trim items out of a large container, test smaller templates to maximize utilization (default: true).</summary>
    public bool DownsizeWeightTrimmedContainers { get; init; } = true;

    /// <summary>Item ordering strategy used during multi-container packing (default: <see cref="MultiContainerOrderingStrategy.VolumeThenInputOrder"/>).</summary>
    public MultiContainerOrderingStrategy OrderingStrategy { get; init; } = MultiContainerOrderingStrategy.VolumeThenInputOrder;
}

/// <summary>
/// A single packed (or oversized) output container produced by <see cref="MultiContainerPacker"/>.
/// </summary>
public sealed record PackedContainer
{
    /// <summary>Selected container template, or <see langword="null"/> for an oversized single-item container.</summary>
    public ContainerTemplate? Template { get; init; }

    /// <summary>Effective outer container length along the X axis matching <see cref="Placements"/>.</summary>
    public decimal Length { get; init; }

    /// <summary>Effective outer container width along the Z axis matching <see cref="Placements"/>.</summary>
    public decimal Width { get; init; }

    /// <summary>Effective outer container height along the Y (vertical) axis matching <see cref="Placements"/>.</summary>
    public decimal Height { get; init; }

    /// <summary>Sum of weights of all units in this container.</summary>
    public decimal TotalWeight { get; init; }

    /// <summary>Percentage of container volume filled by packed items.</summary>
    public decimal VolumeUtilizationPercent { get; init; }

    /// <summary>True when the unit exceeded all available templates by dimensions or weight.</summary>
    public bool IsOversized { get; init; }

    /// <summary>3D placements of all units inside this container.</summary>
    public IReadOnlyList<PackedItemPlacement> Placements { get; init; }

    /// <summary>Chosen single orientation flag applied to <see cref="Template"/> (default: <see cref="ItemOrientations.Fixed"/>).</summary>
    public ItemOrientations ContainerOrientation { get; init; }

    /// <summary>
    /// Initializes a packed container with <see cref="ContainerOrientation"/> defaulted to <see cref="ItemOrientations.Fixed"/>.
    /// </summary>
    public PackedContainer(
        ContainerTemplate? Template,
        decimal Length,
        decimal Width,
        decimal Height,
        decimal TotalWeight,
        decimal VolumeUtilizationPercent,
        bool IsOversized,
        IReadOnlyList<PackedItemPlacement> Placements)
        : this(Template, Length, Width, Height, TotalWeight, VolumeUtilizationPercent, IsOversized, Placements, ItemOrientations.Fixed)
    {
    }

    /// <summary>
    /// Initializes a packed container with an explicit <paramref name="ContainerOrientation"/>.
    /// </summary>
    [JsonConstructor]
    public PackedContainer(
        ContainerTemplate? Template,
        decimal Length,
        decimal Width,
        decimal Height,
        decimal TotalWeight,
        decimal VolumeUtilizationPercent,
        bool IsOversized,
        IReadOnlyList<PackedItemPlacement> Placements,
        ItemOrientations ContainerOrientation = ItemOrientations.Fixed)
    {
        this.Template = Template;
        this.Length = Length;
        this.Width = Width;
        this.Height = Height;
        this.TotalWeight = TotalWeight;
        this.VolumeUtilizationPercent = VolumeUtilizationPercent;
        this.IsOversized = IsOversized;
        this.Placements = Placements;
        this.ContainerOrientation = ContainerOrientation;
    }

    /// <summary>
    /// Deconstructs this packed container into its eight v1.0.0–v1.2.0 components.
    /// </summary>
    public void Deconstruct(
        out ContainerTemplate? Template,
        out decimal Length,
        out decimal Width,
        out decimal Height,
        out decimal TotalWeight,
        out decimal VolumeUtilizationPercent,
        out bool IsOversized,
        out IReadOnlyList<PackedItemPlacement> Placements)
    {
        Template = this.Template;
        Length = this.Length;
        Width = this.Width;
        Height = this.Height;
        TotalWeight = this.TotalWeight;
        VolumeUtilizationPercent = this.VolumeUtilizationPercent;
        IsOversized = this.IsOversized;
        Placements = this.Placements;
    }

    /// <summary>
    /// Deconstructs this packed container into all nine components, including <paramref name="ContainerOrientation"/>.
    /// </summary>
    public void Deconstruct(
        out ContainerTemplate? Template,
        out decimal Length,
        out decimal Width,
        out decimal Height,
        out decimal TotalWeight,
        out decimal VolumeUtilizationPercent,
        out bool IsOversized,
        out IReadOnlyList<PackedItemPlacement> Placements,
        out ItemOrientations ContainerOrientation)
    {
        Template = this.Template;
        Length = this.Length;
        Width = this.Width;
        Height = this.Height;
        TotalWeight = this.TotalWeight;
        VolumeUtilizationPercent = this.VolumeUtilizationPercent;
        IsOversized = this.IsOversized;
        Placements = this.Placements;
        ContainerOrientation = this.ContainerOrientation;
    }
}

/// <summary>
/// Result of a <see cref="MultiContainerPacker.Pack"/> invocation.
/// </summary>
/// <param name="IsSuccessful">True if all positive-quantity units fit within <see cref="MultiContainerOptions.MaxContainers"/>.</param>
/// <param name="ErrorMessage">Error description when <paramref name="IsSuccessful"/> is <see langword="false"/>.</param>
/// <param name="Containers">Produced packed (and oversized) containers.</param>
/// <param name="UnpackedItems">Units left unpacked if the container limit was reached.</param>
/// <param name="TotalWeight">Total weight across all input items.</param>
/// <param name="TotalItemVolume">Total volume across all input items.</param>
public sealed record MultiContainerPackResult(
    bool IsSuccessful,
    string? ErrorMessage,
    IReadOnlyList<PackedContainer> Containers,
    IReadOnlyList<WeightedItemSpec> UnpackedItems,
    decimal TotalWeight,
    decimal TotalItemVolume);
