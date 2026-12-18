#nullable enable

using System;
using System.Collections.Generic;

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
/// Container specification with dimensions in consistent length units (for example, centimeters).
/// Note: in EB-AFIT 3D coordinates, X maps to <see cref="Length"/>, Y maps to <see cref="Height"/>, and Z maps to <see cref="Width"/>.
/// </summary>
/// <param name="Id">Caller-supplied container identifier.</param>
/// <param name="Length">Container length along the X axis.</param>
/// <param name="Width">Container width along the Z axis.</param>
/// <param name="Height">Container height along the Y axis.</param>
public readonly record struct PackingContainerSpec(int Id, decimal Length, decimal Width, decimal Height);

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
/// <param name="IsCompletePack">True if every positive-quantity item was packed.</param>
/// <param name="TotalItemCount">Total number of requested positive-quantity units.</param>
/// <param name="PackedCount">Number of units successfully packed.</param>
/// <param name="UnpackedCount">Number of units that could not fit.</param>
/// <param name="PackedVolume">Total volume of packed units.</param>
/// <param name="ContainerVolume">Total volume of the container.</param>
/// <param name="TotalItemVolume">Total volume of all requested units.</param>
/// <param name="PercentContainerVolumePacked">Percentage of container volume occupied (0..100).</param>
/// <param name="PercentItemVolumePacked">Percentage of requested item volume packed (0..100).</param>
public readonly record struct FastPackSummary(
    bool IsCompletePack,
    int TotalItemCount,
    int PackedCount,
    int UnpackedCount,
    decimal PackedVolume,
    decimal ContainerVolume,
    decimal TotalItemVolume,
    decimal PercentContainerVolumePacked,
    decimal PercentItemVolumePacked);

/// <summary>
/// Managed result returned by the convenience <see cref="FastEbAfitPacker.Pack(in PackingContainerSpec, IReadOnlyList{PackingItemSpec})"/> overload.
/// </summary>
/// <param name="Summary">Aggregate metrics for the packing run.</param>
/// <param name="PackedItems">Placed items with 3D coordinates and orientations.</param>
/// <param name="UnpackedItems">Remaining unpacked item units (expanded to unit quantity).</param>
public sealed record PackResult(
    FastPackSummary Summary,
    IReadOnlyList<PackedItemPlacement> PackedItems,
    IReadOnlyList<PackingItemSpec> UnpackedItems);
