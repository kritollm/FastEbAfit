#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace FastEbAfit;

/// <summary>
/// Bitmask specifying which orthogonal 3D orientations are permitted when packing an item.
/// </summary>
/// <remarks>
/// <para>
/// FastEbAfit uses the axis convention <c>Dim1</c> = Length (X), <c>Dim2</c> = Width (Z), and
/// <c>Dim3</c> = Height (Y / vertical / up), matching <see cref="PackingContainerSpec"/>
/// (<c>Length</c>, <c>Width</c>, <c>Height</c>) and <see cref="PackedItemPlacement"/>
/// (<c>PackDimX</c>, <c>PackDimY</c>, <c>PackDimZ</c>).
/// </para>
/// <para>
/// Combine flags with bitwise OR to permit custom orientation subsets, or use the convenience
/// presets <see cref="Fixed"/>, <see cref="UprightOnly"/>, and <see cref="All"/>.
/// </para>
/// </remarks>
[Flags]
public enum ItemOrientations : byte
{
    /// <summary>No orientations permitted; the item cannot be placed and remains unpacked.</summary>
    None = 0,

    /// <summary>Places <c>Dim1</c> along X (Length), <c>Dim2</c> along Z (Width), and <c>Dim3</c> along Y (Height / up).</summary>
    Dim1X_Dim2Z_Dim3Y = 1 << 0,

    /// <summary>Places <c>Dim2</c> along X (Length), <c>Dim1</c> along Z (Width), and <c>Dim3</c> along Y (Height / up) — 90° yaw in the horizontal plane.</summary>
    Dim2X_Dim1Z_Dim3Y = 1 << 1,

    /// <summary>Places <c>Dim1</c> along X (Length), <c>Dim3</c> along Z (Width), and <c>Dim2</c> along Y (Height / up).</summary>
    Dim1X_Dim3Z_Dim2Y = 1 << 2,

    /// <summary>Places <c>Dim3</c> along X (Length), <c>Dim1</c> along Z (Width), and <c>Dim2</c> along Y (Height / up).</summary>
    Dim3X_Dim1Z_Dim2Y = 1 << 3,

    /// <summary>Places <c>Dim2</c> along X (Length), <c>Dim3</c> along Z (Width), and <c>Dim1</c> along Y (Height / up).</summary>
    Dim2X_Dim3Z_Dim1Y = 1 << 4,

    /// <summary>Places <c>Dim3</c> along X (Length), <c>Dim2</c> along Z (Width), and <c>Dim1</c> along Y (Height / up).</summary>
    Dim3X_Dim2Z_Dim1Y = 1 << 5,

    /// <summary>Locks the item to its canonical upright orientation (<see cref="Dim1X_Dim2Z_Dim3Y"/>) with no rotation.</summary>
    Fixed = Dim1X_Dim2Z_Dim3Y,

    /// <summary>Keeps <c>Dim3</c> vertical ("This Side Up"), allowing 0° or 90° horizontal rotation (<see cref="Dim1X_Dim2Z_Dim3Y"/> | <see cref="Dim2X_Dim1Z_Dim3Y"/>).</summary>
    UprightOnly = Dim1X_Dim2Z_Dim3Y | Dim2X_Dim1Z_Dim3Y,

    /// <summary>Permits all 6 orthogonal 3D orientations (default).</summary>
    All = Dim1X_Dim2Z_Dim3Y | Dim2X_Dim1Z_Dim3Y | Dim1X_Dim3Z_Dim2Y | Dim3X_Dim1Z_Dim2Y | Dim2X_Dim3Z_Dim1Y | Dim3X_Dim2Z_Dim1Y
}

/// <summary>
/// Container specification with dimensions in consistent length units (for example, centimeters)
/// and optional container orientation constraints.
/// Note: in EB-AFIT 3D coordinates, X maps to <see cref="Length"/>, Y maps to <see cref="Height"/>, and Z maps to <see cref="Width"/>.
/// </summary>
public readonly record struct PackingContainerSpec
{
    /// <summary>Caller-supplied container identifier.</summary>
    public int Id { get; init; }

    // Stored XOR-ed with ItemOrientations.Fixed (1) so zero-initialized structs (initobj / default)
    // decode to ItemOrientations.Fixed for 100% v1.2.0 binary & source compatibility, while occupying
    // existing 4-byte padding right after Id (preserving Unsafe.SizeOf<PackingContainerSpec>() == 56 B).
    private readonly byte _orientationsXorFixed;

    /// <summary>Container length along the X axis in the canonical <see cref="ItemOrientations.Fixed"/> orientation.</summary>
    public decimal Length { get; init; }

    /// <summary>Container width along the Z axis in the canonical <see cref="ItemOrientations.Fixed"/> orientation.</summary>
    public decimal Width { get; init; }

    /// <summary>Container height along the Y axis in the canonical <see cref="ItemOrientations.Fixed"/> orientation.</summary>
    public decimal Height { get; init; }

    /// <summary>Permitted 3D orientations for this container (default: <see cref="ItemOrientations.Fixed"/>).</summary>
    public ItemOrientations AllowedOrientations
    {
        get => (ItemOrientations)(_orientationsXorFixed ^ (byte)ItemOrientations.Fixed);
        init => _orientationsXorFixed = (byte)((byte)value ^ (byte)ItemOrientations.Fixed);
    }

    /// <summary>
    /// Initializes an empty container specification with <see cref="AllowedOrientations"/> defaulted to <see cref="ItemOrientations.Fixed"/>.
    /// </summary>
    public PackingContainerSpec()
    {
        _orientationsXorFixed = 0;
    }

    /// <summary>
    /// Initializes a container specification locked to its canonical <see cref="ItemOrientations.Fixed"/> orientation.
    /// </summary>
    /// <param name="Id">Caller-supplied container identifier.</param>
    /// <param name="Length">Container length along the X axis.</param>
    /// <param name="Width">Container width along the Z axis.</param>
    /// <param name="Height">Container height along the Y axis.</param>
    public PackingContainerSpec(int Id, decimal Length, decimal Width, decimal Height)
        : this(Id, Length, Width, Height, ItemOrientations.Fixed)
    {
    }

    /// <summary>
    /// Initializes a container specification with explicit allowed orientations.
    /// </summary>
    /// <param name="Id">Caller-supplied container identifier.</param>
    /// <param name="Length">Container length along the X axis in the canonical orientation.</param>
    /// <param name="Width">Container width along the Z axis in the canonical orientation.</param>
    /// <param name="Height">Container height along the Y axis in the canonical orientation.</param>
    /// <param name="AllowedOrientations">Permitted 3D orientations for this container.</param>
    public PackingContainerSpec(
        int Id,
        decimal Length,
        decimal Width,
        decimal Height,
        ItemOrientations AllowedOrientations)
    {
        this.Id = Id;
        this.Length = Length;
        this.Width = Width;
        this.Height = Height;
        _orientationsXorFixed = (byte)((byte)AllowedOrientations ^ (byte)ItemOrientations.Fixed);
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Id = ");
        builder.Append(Id);
        builder.Append(", Length = ");
        builder.Append(Length);
        builder.Append(", Width = ");
        builder.Append(Width);
        builder.Append(", Height = ");
        builder.Append(Height);
        builder.Append(", AllowedOrientations = ");
        builder.Append(AllowedOrientations);
        return true;
    }

    /// <summary>
    /// Deconstructs this specification into its four v1.0.0–v1.2.0 components.
    /// </summary>
    /// <param name="Id">Caller-supplied container identifier.</param>
    /// <param name="Length">Container length along the X axis.</param>
    /// <param name="Width">Container width along the Z axis.</param>
    /// <param name="Height">Container height along the Y axis.</param>
    public void Deconstruct(out int Id, out decimal Length, out decimal Width, out decimal Height)
    {
        Id = this.Id;
        Length = this.Length;
        Width = this.Width;
        Height = this.Height;
    }

    /// <summary>
    /// Deconstructs this specification into all five components, including <paramref name="AllowedOrientations"/>.
    /// </summary>
    /// <param name="Id">Caller-supplied container identifier.</param>
    /// <param name="Length">Container length along the X axis.</param>
    /// <param name="Width">Container width along the Z axis.</param>
    /// <param name="Height">Container height along the Y axis.</param>
    /// <param name="AllowedOrientations">Permitted 3D orientations for this container.</param>
    public void Deconstruct(
        out int Id,
        out decimal Length,
        out decimal Width,
        out decimal Height,
        out ItemOrientations AllowedOrientations)
    {
        Id = this.Id;
        Length = this.Length;
        Width = this.Width;
        Height = this.Height;
        AllowedOrientations = this.AllowedOrientations;
    }

    /// <summary>
    /// Maps this container's canonical dimensions (<see cref="Length"/>, <see cref="Width"/>, <see cref="Height"/>)
    /// into effective world-frame dimensions for a single chosen <see cref="ItemOrientations"/> flag.
    /// </summary>
    /// <param name="orientation">Single chosen container orientation flag.</param>
    /// <param name="effectiveLength">Effective container length along the X axis.</param>
    /// <param name="effectiveWidth">Effective container width along the Z axis.</param>
    /// <param name="effectiveHeight">Effective container height along the Y (vertical) axis.</param>
    public void GetEffectiveDimensions(
        ItemOrientations orientation,
        out decimal effectiveLength,
        out decimal effectiveWidth,
        out decimal effectiveHeight)
    {
        OrientationMath.GetEffectiveContainerDimensions(
            Length,
            Width,
            Height,
            orientation,
            out effectiveLength,
            out effectiveWidth,
            out effectiveHeight);
    }
}

/// <summary>
/// Item specification with dimensions in consistent length units (for example, centimeters)
/// and optional rotation constraints.
/// </summary>
public readonly record struct PackingItemSpec
{
    /// <summary>Caller-supplied item identifier.</summary>
    public int Id { get; init; }

    /// <summary>First item dimension (Length along X in the canonical <see cref="ItemOrientations.Fixed"/> orientation).</summary>
    public decimal Dim1 { get; init; }

    /// <summary>Second item dimension (Width along Z in the canonical <see cref="ItemOrientations.Fixed"/> orientation).</summary>
    public decimal Dim2 { get; init; }

    /// <summary>Third item dimension (Height along Y / vertical in the canonical <see cref="ItemOrientations.Fixed"/> and <see cref="ItemOrientations.UprightOnly"/> orientations).</summary>
    public decimal Dim3 { get; init; }

    /// <summary>Number of identical units for this specification.</summary>
    public int Quantity { get; init; }

    /// <summary>Permitted 3D orientations for this item (default: <see cref="ItemOrientations.All"/>).</summary>
    public ItemOrientations AllowedOrientations { get; init; }

    /// <summary>
    /// Initializes an empty item specification with <see cref="AllowedOrientations"/> defaulted to <see cref="ItemOrientations.All"/>.
    /// </summary>
    public PackingItemSpec()
    {
        AllowedOrientations = ItemOrientations.All;
    }

    /// <summary>
    /// Initializes an item specification allowing all 6 orthogonal orientations.
    /// </summary>
    /// <param name="Id">Caller-supplied item identifier.</param>
    /// <param name="Dim1">First item dimension (Length along X when upright).</param>
    /// <param name="Dim2">Second item dimension (Width along Z when upright).</param>
    /// <param name="Dim3">Third item dimension (Height along Y when upright).</param>
    /// <param name="Quantity">Number of identical units for this specification.</param>
    public PackingItemSpec(int Id, decimal Dim1, decimal Dim2, decimal Dim3, int Quantity)
        : this(Id, Dim1, Dim2, Dim3, Quantity, ItemOrientations.All)
    {
    }

    /// <summary>
    /// Initializes an item specification with explicit quantity and allowed orientations.
    /// </summary>
    /// <param name="Id">Caller-supplied item identifier.</param>
    /// <param name="Dim1">First item dimension (Length along X when upright).</param>
    /// <param name="Dim2">Second item dimension (Width along Z when upright).</param>
    /// <param name="Dim3">Third item dimension (Height along Y when upright).</param>
    /// <param name="Quantity">Number of identical units for this specification.</param>
    /// <param name="AllowedOrientations">Permitted 3D orientations for this item.</param>
    public PackingItemSpec(
        int Id,
        decimal Dim1,
        decimal Dim2,
        decimal Dim3,
        int Quantity = 1,
        ItemOrientations AllowedOrientations = ItemOrientations.All)
    {
        this.Id = Id;
        this.Dim1 = Dim1;
        this.Dim2 = Dim2;
        this.Dim3 = Dim3;
        this.Quantity = Quantity;
        this.AllowedOrientations = AllowedOrientations;
    }

    /// <summary>
    /// Deconstructs this specification into its five v1.0.0 components.
    /// </summary>
    /// <param name="Id">Caller-supplied item identifier.</param>
    /// <param name="Dim1">First item dimension.</param>
    /// <param name="Dim2">Second item dimension.</param>
    /// <param name="Dim3">Third item dimension.</param>
    /// <param name="Quantity">Number of identical units for this specification.</param>
    public void Deconstruct(out int Id, out decimal Dim1, out decimal Dim2, out decimal Dim3, out int Quantity)
    {
        Id = this.Id;
        Dim1 = this.Dim1;
        Dim2 = this.Dim2;
        Dim3 = this.Dim3;
        Quantity = this.Quantity;
    }

    /// <summary>
    /// Deconstructs this specification into all six components, including <paramref name="AllowedOrientations"/>.
    /// </summary>
    /// <param name="Id">Caller-supplied item identifier.</param>
    /// <param name="Dim1">First item dimension.</param>
    /// <param name="Dim2">Second item dimension.</param>
    /// <param name="Dim3">Third item dimension.</param>
    /// <param name="Quantity">Number of identical units for this specification.</param>
    /// <param name="AllowedOrientations">Permitted 3D orientations for this item.</param>
    public void Deconstruct(
        out int Id,
        out decimal Dim1,
        out decimal Dim2,
        out decimal Dim3,
        out int Quantity,
        out ItemOrientations AllowedOrientations)
    {
        Id = this.Id;
        Dim1 = this.Dim1;
        Dim2 = this.Dim2;
        Dim3 = this.Dim3;
        Quantity = this.Quantity;
        AllowedOrientations = this.AllowedOrientations;
    }
}

/// <summary>
/// Packed item placement in 3D container coordinates.
/// </summary>
/// <param name="Id">Caller-supplied item identifier.</param>
/// <param name="Dim1">Original first item dimension.</param>
/// <param name="Dim2">Original second item dimension.</param>
/// <param name="Dim3">Original third item dimension.</param>
/// <param name="CoordX">Packed minimum X coordinate inside the container.</param>
/// <param name="CoordY">Packed minimum Y (vertical) coordinate inside the container.</param>
/// <param name="CoordZ">Packed minimum Z coordinate inside the container.</param>
/// <param name="PackDimX">Rotated item extent along the X axis.</param>
/// <param name="PackDimY">Rotated item extent along the Y axis.</param>
/// <param name="PackDimZ">Rotated item extent along the Z axis.</param>
public readonly record struct PackedItemPlacement(
    int Id,
    decimal Dim1,
    decimal Dim2,
    decimal Dim3,
    decimal CoordX,
    decimal CoordY,
    decimal CoordZ,
    decimal PackDimX,
    decimal PackDimY,
    decimal PackDimZ);

/// <summary>
/// Summary metrics from a fast EB-AFIT packing run without heap allocation.
/// </summary>
public readonly record struct FastPackSummary
{
    /// <summary>True if every positive-quantity item was packed.</summary>
    public bool IsCompletePack { get; init; }

    // Stored XOR-ed with ItemOrientations.Fixed (1) so default(FastPackSummary).ContainerOrientation
    // decodes to ItemOrientations.Fixed, while occupying existing padding right after IsCompletePack
    // (preserving Unsafe.SizeOf<FastPackSummary>() == 96 B).
    private readonly byte _containerOrientationXorFixed;

    /// <summary>Chosen single container orientation flag (default: <see cref="ItemOrientations.Fixed"/>).</summary>
    /// <remarks>Placed adjacent to <see cref="IsCompletePack"/> so it occupies existing struct padding with 0 extra bytes.</remarks>
    public ItemOrientations ContainerOrientation
    {
        get => (ItemOrientations)(_containerOrientationXorFixed ^ (byte)ItemOrientations.Fixed);
        init => _containerOrientationXorFixed = (byte)((byte)value ^ (byte)ItemOrientations.Fixed);
    }

    /// <summary>Total number of requested positive-quantity units.</summary>
    public int TotalItemCount { get; init; }

    /// <summary>Number of units successfully packed.</summary>
    public int PackedCount { get; init; }

    /// <summary>Number of units that could not fit.</summary>
    public int UnpackedCount { get; init; }

    /// <summary>Total volume of packed units.</summary>
    public decimal PackedVolume { get; init; }

    /// <summary>Total volume of the container.</summary>
    public decimal ContainerVolume { get; init; }

    /// <summary>Total volume of all requested units.</summary>
    public decimal TotalItemVolume { get; init; }

    /// <summary>Percentage of container volume occupied (0..100).</summary>
    public decimal PercentContainerVolumePacked { get; init; }

    /// <summary>Percentage of requested item volume packed (0..100).</summary>
    public decimal PercentItemVolumePacked { get; init; }

    /// <summary>
    /// Initializes an empty packing summary with <see cref="ContainerOrientation"/> defaulted to <see cref="ItemOrientations.Fixed"/>.
    /// </summary>
    public FastPackSummary()
    {
        _containerOrientationXorFixed = 0;
    }

    /// <summary>
    /// Initializes a packing summary with <see cref="ContainerOrientation"/> defaulted to <see cref="ItemOrientations.Fixed"/>.
    /// </summary>
    public FastPackSummary(
        bool IsCompletePack,
        int TotalItemCount,
        int PackedCount,
        int UnpackedCount,
        decimal PackedVolume,
        decimal ContainerVolume,
        decimal TotalItemVolume,
        decimal PercentContainerVolumePacked,
        decimal PercentItemVolumePacked)
        : this(
            IsCompletePack,
            TotalItemCount,
            PackedCount,
            UnpackedCount,
            PackedVolume,
            ContainerVolume,
            TotalItemVolume,
            PercentContainerVolumePacked,
            PercentItemVolumePacked,
            ItemOrientations.Fixed)
    {
    }

    /// <summary>
    /// Initializes a packing summary with an explicit <paramref name="ContainerOrientation"/>.
    /// </summary>
    public FastPackSummary(
        bool IsCompletePack,
        int TotalItemCount,
        int PackedCount,
        int UnpackedCount,
        decimal PackedVolume,
        decimal ContainerVolume,
        decimal TotalItemVolume,
        decimal PercentContainerVolumePacked,
        decimal PercentItemVolumePacked,
        ItemOrientations ContainerOrientation)
    {
        this.IsCompletePack = IsCompletePack;
        this.TotalItemCount = TotalItemCount;
        this.PackedCount = PackedCount;
        this.UnpackedCount = UnpackedCount;
        this.PackedVolume = PackedVolume;
        this.ContainerVolume = ContainerVolume;
        this.TotalItemVolume = TotalItemVolume;
        this.PercentContainerVolumePacked = PercentContainerVolumePacked;
        this.PercentItemVolumePacked = PercentItemVolumePacked;
        _containerOrientationXorFixed = (byte)((byte)ContainerOrientation ^ (byte)ItemOrientations.Fixed);
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("IsCompletePack = ");
        builder.Append(IsCompletePack);
        builder.Append(", ContainerOrientation = ");
        builder.Append(ContainerOrientation);
        builder.Append(", TotalItemCount = ");
        builder.Append(TotalItemCount);
        builder.Append(", PackedCount = ");
        builder.Append(PackedCount);
        builder.Append(", UnpackedCount = ");
        builder.Append(UnpackedCount);
        builder.Append(", PackedVolume = ");
        builder.Append(PackedVolume);
        builder.Append(", ContainerVolume = ");
        builder.Append(ContainerVolume);
        builder.Append(", TotalItemVolume = ");
        builder.Append(TotalItemVolume);
        builder.Append(", PercentContainerVolumePacked = ");
        builder.Append(PercentContainerVolumePacked);
        builder.Append(", PercentItemVolumePacked = ");
        builder.Append(PercentItemVolumePacked);
        return true;
    }

    /// <summary>
    /// Deconstructs this summary into its nine v1.0.0–v1.2.0 components.
    /// </summary>
    public void Deconstruct(
        out bool IsCompletePack,
        out int TotalItemCount,
        out int PackedCount,
        out int UnpackedCount,
        out decimal PackedVolume,
        out decimal ContainerVolume,
        out decimal TotalItemVolume,
        out decimal PercentContainerVolumePacked,
        out decimal PercentItemVolumePacked)
    {
        IsCompletePack = this.IsCompletePack;
        TotalItemCount = this.TotalItemCount;
        PackedCount = this.PackedCount;
        UnpackedCount = this.UnpackedCount;
        PackedVolume = this.PackedVolume;
        ContainerVolume = this.ContainerVolume;
        TotalItemVolume = this.TotalItemVolume;
        PercentContainerVolumePacked = this.PercentContainerVolumePacked;
        PercentItemVolumePacked = this.PercentItemVolumePacked;
    }

    /// <summary>
    /// Deconstructs this summary into all ten components, including <paramref name="ContainerOrientation"/>.
    /// </summary>
    public void Deconstruct(
        out bool IsCompletePack,
        out int TotalItemCount,
        out int PackedCount,
        out int UnpackedCount,
        out decimal PackedVolume,
        out decimal ContainerVolume,
        out decimal TotalItemVolume,
        out decimal PercentContainerVolumePacked,
        out decimal PercentItemVolumePacked,
        out ItemOrientations ContainerOrientation)
    {
        IsCompletePack = this.IsCompletePack;
        TotalItemCount = this.TotalItemCount;
        PackedCount = this.PackedCount;
        UnpackedCount = this.UnpackedCount;
        PackedVolume = this.PackedVolume;
        ContainerVolume = this.ContainerVolume;
        TotalItemVolume = this.TotalItemVolume;
        PercentContainerVolumePacked = this.PercentContainerVolumePacked;
        PercentItemVolumePacked = this.PercentItemVolumePacked;
        ContainerOrientation = this.ContainerOrientation;
    }
}

/// <summary>
/// Managed result returned by the convenience <see cref="FastEbAfitPacker.Pack(in PackingContainerSpec, IReadOnlyList{PackingItemSpec})"/> overload.
/// </summary>
public sealed record PackResult
{
    /// <summary>Aggregate metrics for the packing run.</summary>
    public FastPackSummary Summary { get; init; }

    /// <summary>Placed items with 3D coordinates and orientations.</summary>
    public IReadOnlyList<PackedItemPlacement> PackedItems { get; init; }

    /// <summary>Remaining unpacked item units (expanded to unit quantity).</summary>
    public IReadOnlyList<PackingItemSpec> UnpackedItems { get; init; }

    /// <summary>Chosen single container orientation flag from <see cref="Summary"/>.</summary>
    public ItemOrientations ContainerOrientation => Summary.ContainerOrientation;

    /// <summary>Effective container length along the X axis for the chosen <see cref="ContainerOrientation"/>.</summary>
    public decimal EffectiveContainerLength { get; init; }

    /// <summary>Effective container width along the Z axis for the chosen <see cref="ContainerOrientation"/>.</summary>
    public decimal EffectiveContainerWidth { get; init; }

    /// <summary>Effective container height along the Y (vertical) axis for the chosen <see cref="ContainerOrientation"/>.</summary>
    public decimal EffectiveContainerHeight { get; init; }

    /// <summary>
    /// Initializes a packing result using the v1.0.0–v1.2.0 three-argument signature.
    /// </summary>
    public PackResult(
        FastPackSummary Summary,
        IReadOnlyList<PackedItemPlacement> PackedItems,
        IReadOnlyList<PackingItemSpec> UnpackedItems)
        : this(Summary, PackedItems, UnpackedItems, 0m, 0m, 0m)
    {
    }

    /// <summary>
    /// Initializes a packing result with explicit effective container dimensions.
    /// </summary>
    [JsonConstructor]
    public PackResult(
        FastPackSummary Summary,
        IReadOnlyList<PackedItemPlacement> PackedItems,
        IReadOnlyList<PackingItemSpec> UnpackedItems,
        decimal EffectiveContainerLength = 0m,
        decimal EffectiveContainerWidth = 0m,
        decimal EffectiveContainerHeight = 0m)
    {
        this.Summary = Summary;
        this.PackedItems = PackedItems;
        this.UnpackedItems = UnpackedItems;
        this.EffectiveContainerLength = EffectiveContainerLength;
        this.EffectiveContainerWidth = EffectiveContainerWidth;
        this.EffectiveContainerHeight = EffectiveContainerHeight;
    }

    /// <summary>
    /// Deconstructs this result into its three v1.0.0–v1.2.0 components.
    /// </summary>
    public void Deconstruct(
        out FastPackSummary Summary,
        out IReadOnlyList<PackedItemPlacement> PackedItems,
        out IReadOnlyList<PackingItemSpec> UnpackedItems)
    {
        Summary = this.Summary;
        PackedItems = this.PackedItems;
        UnpackedItems = this.UnpackedItems;
    }

    /// <summary>
    /// Deconstructs this result into all six components, including the effective container dimensions.
    /// </summary>
    public void Deconstruct(
        out FastPackSummary Summary,
        out IReadOnlyList<PackedItemPlacement> PackedItems,
        out IReadOnlyList<PackingItemSpec> UnpackedItems,
        out decimal EffectiveContainerLength,
        out decimal EffectiveContainerWidth,
        out decimal EffectiveContainerHeight)
    {
        Summary = this.Summary;
        PackedItems = this.PackedItems;
        UnpackedItems = this.UnpackedItems;
        EffectiveContainerLength = this.EffectiveContainerLength;
        EffectiveContainerWidth = this.EffectiveContainerWidth;
        EffectiveContainerHeight = this.EffectiveContainerHeight;
    }
}
