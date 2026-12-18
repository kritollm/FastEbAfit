#nullable enable

using System.Collections.Generic;

namespace FastEbAfit;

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
/// Item specification with dimensions in consistent length units (for example, centimeters).
/// </summary>
/// <param name="Id">Caller-supplied item identifier.</param>
/// <param name="Dim1">First item dimension.</param>
/// <param name="Dim2">Second item dimension.</param>
/// <param name="Dim3">Third item dimension.</param>
/// <param name="Quantity">Number of identical units for this specification.</param>
public readonly record struct PackingItemSpec(int Id, decimal Dim1, decimal Dim2, decimal Dim3, int Quantity = 1);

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
