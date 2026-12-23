#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FastEbAfit;

/// <summary>
/// Zero-allocation orientation constraint helpers shared by <see cref="FastEbAfitPacker"/>
/// and <see cref="MultiContainerPacker"/>.
/// </summary>
internal static class OrientationMath
{
    /// <summary>
    /// Masks out undefined high bits (bits 6..7) so only valid <see cref="ItemOrientations"/> flags remain.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ItemOrientations Normalize(ItemOrientations orientations) => orientations & ItemOrientations.All;

    /// <summary>
    /// Returns <see langword="true"/> if an item with dimensions (<paramref name="d1"/>, <paramref name="d2"/>, <paramref name="d3"/>)
    /// fits inside a container of dimensions (<paramref name="lengthX"/> along X, <paramref name="widthZ"/> along Z,
    /// <paramref name="heightY"/> along Y) in at least one orientation allowed by <paramref name="allowed"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool FitsContainer(
        decimal d1, decimal d2, decimal d3,
        ItemOrientations allowed,
        decimal lengthX, decimal widthZ, decimal heightY)
    {
        ItemOrientations mask = allowed & ItemOrientations.All;
        if (mask == ItemOrientations.None)
        {
            return false;
        }

        if ((mask & ItemOrientations.Dim1X_Dim2Z_Dim3Y) != 0 && d1 <= lengthX && d2 <= widthZ && d3 <= heightY) return true;
        if ((mask & ItemOrientations.Dim2X_Dim1Z_Dim3Y) != 0 && d2 <= lengthX && d1 <= widthZ && d3 <= heightY) return true;
        if ((mask & ItemOrientations.Dim1X_Dim3Z_Dim2Y) != 0 && d1 <= lengthX && d3 <= widthZ && d2 <= heightY) return true;
        if ((mask & ItemOrientations.Dim3X_Dim1Z_Dim2Y) != 0 && d3 <= lengthX && d1 <= widthZ && d2 <= heightY) return true;
        if ((mask & ItemOrientations.Dim2X_Dim3Z_Dim1Y) != 0 && d2 <= lengthX && d3 <= widthZ && d1 <= heightY) return true;
        if ((mask & ItemOrientations.Dim3X_Dim2Z_Dim1Y) != 0 && d3 <= lengthX && d2 <= widthZ && d1 <= heightY) return true;
        return false;
    }

    /// <summary>
    /// Finds the first allowed orientation fitting within (<paramref name="limitX"/>, <paramref name="limitY"/>, <paramref name="limitZ"/>),
    /// where X = Length, Y = Height, Z = Width.
    /// When <see cref="Normalize(ItemOrientations)"/> equals <see cref="ItemOrientations.All"/>, tests orientations in the
    /// exact v1.0.0 order: (d1,d2,d3), (d1,d3,d2), (d2,d1,d3), (d2,d3,d1), (d3,d1,d2), (d3,d2,d1).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryFindSingleFit(
        decimal d1, decimal d2, decimal d3,
        ItemOrientations allowed,
        decimal limitX, decimal limitY, decimal limitZ,
        out decimal px, out decimal py, out decimal pz)
    {
        ItemOrientations mask = allowed & ItemOrientations.All;
        if (mask == ItemOrientations.All)
        {
            if (d1 <= limitX && d2 <= limitY && d3 <= limitZ) { px = d1; py = d2; pz = d3; return true; }
            if (d1 <= limitX && d3 <= limitY && d2 <= limitZ) { px = d1; py = d3; pz = d2; return true; }
            if (d2 <= limitX && d1 <= limitY && d3 <= limitZ) { px = d2; py = d1; pz = d3; return true; }
            if (d2 <= limitX && d3 <= limitY && d1 <= limitZ) { px = d2; py = d3; pz = d1; return true; }
            if (d3 <= limitX && d1 <= limitY && d2 <= limitZ) { px = d3; py = d1; pz = d2; return true; }
            if (d3 <= limitX && d2 <= limitY && d1 <= limitZ) { px = d3; py = d2; pz = d1; return true; }
            px = py = pz = 0m;
            return false;
        }

        if (mask == ItemOrientations.None)
        {
            px = py = pz = 0m;
            return false;
        }

        if ((mask & ItemOrientations.Dim1X_Dim2Z_Dim3Y) != 0 && d1 <= limitX && d3 <= limitY && d2 <= limitZ) { px = d1; py = d3; pz = d2; return true; }
        if ((mask & ItemOrientations.Dim2X_Dim1Z_Dim3Y) != 0 && d2 <= limitX && d3 <= limitY && d1 <= limitZ) { px = d2; py = d3; pz = d1; return true; }
        if ((mask & ItemOrientations.Dim1X_Dim3Z_Dim2Y) != 0 && d1 <= limitX && d2 <= limitY && d3 <= limitZ) { px = d1; py = d2; pz = d3; return true; }
        if ((mask & ItemOrientations.Dim3X_Dim1Z_Dim2Y) != 0 && d3 <= limitX && d2 <= limitY && d1 <= limitZ) { px = d3; py = d2; pz = d1; return true; }
        if ((mask & ItemOrientations.Dim2X_Dim3Z_Dim1Y) != 0 && d2 <= limitX && d1 <= limitY && d3 <= limitZ) { px = d2; py = d1; pz = d3; return true; }
        if ((mask & ItemOrientations.Dim3X_Dim2Z_Dim1Y) != 0 && d3 <= limitX && d1 <= limitY && d2 <= limitZ) { px = d3; py = d1; pz = d2; return true; }

        px = py = pz = 0m;
        return false;
    }

    /// <summary>
    /// Chooses an allowed orientation for a standalone oversized container: minimum <paramref name="packDimY"/> (Height),
    /// tie-breaking by maximum <paramref name="packDimX"/> (Length), then maximum <paramref name="packDimZ"/> (Width).
    /// Returns <see langword="false"/> if <see cref="Normalize(ItemOrientations)"/> is <see cref="ItemOrientations.None"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryChooseOversizeOrientation(
        decimal d1, decimal d2, decimal d3,
        ItemOrientations allowed,
        out decimal packDimX, out decimal packDimY, out decimal packDimZ)
    {
        ItemOrientations mask = allowed & ItemOrientations.All;
        if (mask == ItemOrientations.None)
        {
            packDimX = packDimY = packDimZ = 0m;
            return false;
        }

        if (mask == ItemOrientations.All)
        {
            decimal a = d1, b = d2, c = d3;
            if (a > b) (a, b) = (b, a);
            if (b > c) (b, c) = (c, b);
            if (a > b) (a, b) = (b, a);
            packDimX = c;
            packDimY = a;
            packDimZ = b;
            return true;
        }

        bool found = false;
        decimal bestX = 0m, bestY = 0m, bestZ = 0m;

        if ((mask & ItemOrientations.Dim1X_Dim2Z_Dim3Y) != 0) ConsiderOversize(d1, d3, d2, ref found, ref bestX, ref bestY, ref bestZ);
        if ((mask & ItemOrientations.Dim2X_Dim1Z_Dim3Y) != 0) ConsiderOversize(d2, d3, d1, ref found, ref bestX, ref bestY, ref bestZ);
        if ((mask & ItemOrientations.Dim1X_Dim3Z_Dim2Y) != 0) ConsiderOversize(d1, d2, d3, ref found, ref bestX, ref bestY, ref bestZ);
        if ((mask & ItemOrientations.Dim3X_Dim1Z_Dim2Y) != 0) ConsiderOversize(d3, d2, d1, ref found, ref bestX, ref bestY, ref bestZ);
        if ((mask & ItemOrientations.Dim2X_Dim3Z_Dim1Y) != 0) ConsiderOversize(d2, d1, d3, ref found, ref bestX, ref bestY, ref bestZ);
        if ((mask & ItemOrientations.Dim3X_Dim2Z_Dim1Y) != 0) ConsiderOversize(d3, d1, d2, ref found, ref bestX, ref bestY, ref bestZ);

        packDimX = bestX;
        packDimY = bestY;
        packDimZ = bestZ;
        return found;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ConsiderOversize(
        decimal cx, decimal cy, decimal cz,
        ref bool found, ref decimal bestX, ref decimal bestY, ref decimal bestZ)
    {
        if (!found || cy < bestY || (cy == bestY && (cx > bestX || (cx == bestX && cz > bestZ))))
        {
            found = true;
            bestX = cx;
            bestY = cy;
            bestZ = cz;
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> if the placed dimensions (<paramref name="packDimX"/>, <paramref name="packDimY"/>, <paramref name="packDimZ"/>)
    /// match at least one orientation permitted by <paramref name="allowed"/> for an item of (<paramref name="d1"/>, <paramref name="d2"/>, <paramref name="d3"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsPlacementAllowed(
        decimal d1, decimal d2, decimal d3,
        decimal packDimX, decimal packDimY, decimal packDimZ,
        ItemOrientations allowed)
    {
        ItemOrientations mask = allowed & ItemOrientations.All;
        if (mask == ItemOrientations.None)
        {
            return false;
        }

        if ((mask & ItemOrientations.Dim1X_Dim2Z_Dim3Y) != 0 && packDimX == d1 && packDimY == d3 && packDimZ == d2) return true;
        if ((mask & ItemOrientations.Dim2X_Dim1Z_Dim3Y) != 0 && packDimX == d2 && packDimY == d3 && packDimZ == d1) return true;
        if ((mask & ItemOrientations.Dim1X_Dim3Z_Dim2Y) != 0 && packDimX == d1 && packDimY == d2 && packDimZ == d3) return true;
        if ((mask & ItemOrientations.Dim3X_Dim1Z_Dim2Y) != 0 && packDimX == d3 && packDimY == d2 && packDimZ == d1) return true;
        if ((mask & ItemOrientations.Dim2X_Dim3Z_Dim1Y) != 0 && packDimX == d2 && packDimY == d1 && packDimZ == d3) return true;
        if ((mask & ItemOrientations.Dim3X_Dim2Z_Dim1Y) != 0 && packDimX == d3 && packDimY == d1 && packDimZ == d2) return true;
        return false;
    }

    /// <summary>
    /// Maps real-world dimensions (<paramref name="outDx"/> along X/Length, <paramref name="outDy"/> along Y/Height,
    /// <paramref name="outDz"/> along Z/Width) into the EB-AFIT solver frame for <paramref name="variant"/> (1..6).
    /// Exact inverse of <c>MapVariantCoordinates</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void InverseMapVariantDims(
        int variant,
        long outDx, long outDy, long outDz,
        out long sx, out long sy, out long sz)
    {
        switch (variant)
        {
            case 1: sx = outDx; sy = outDy; sz = outDz; return;
            case 2: sx = outDz; sy = outDy; sz = outDx; return;
            case 3: sx = outDz; sy = outDx; sz = outDy; return;
            case 4: sx = outDy; sy = outDx; sz = outDz; return;
            case 5: sx = outDx; sy = outDz; sz = outDy; return;
            default: sx = outDy; sy = outDz; sz = outDx; return;
        }
    }

    /// <summary>
    /// Maps real-world decimal dimensions (<paramref name="outDx"/> along X/Length, <paramref name="outDy"/> along Y/Height,
    /// <paramref name="outDz"/> along Z/Width) into the EB-AFIT solver frame for <paramref name="variant"/> (1..6).
    /// Exact inverse of <c>MapVariantCoordinates</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void InverseMapVariantDims(
        int variant,
        decimal outDx, decimal outDy, decimal outDz,
        out decimal sx, out decimal sy, out decimal sz)
    {
        switch (variant)
        {
            case 1: sx = outDx; sy = outDy; sz = outDz; return;
            case 2: sx = outDz; sy = outDy; sz = outDx; return;
            case 3: sx = outDz; sy = outDx; sz = outDy; return;
            case 4: sx = outDy; sy = outDx; sz = outDz; return;
            case 5: sx = outDx; sy = outDz; sz = outDy; return;
            default: sx = outDy; sy = outDz; sz = outDx; return;
        }
    }

    // Static 6x64 LUT in PE data segment mapping (variant - 1, realWorldMask) -> 6-bit solver origIdx mask.
    private static ReadOnlySpan<byte> VariantSolverMaskLut =>
    [
        // Variant 1
        0x00, 0x02, 0x08, 0x0A, 0x01, 0x03, 0x09, 0x0B, 0x20, 0x22, 0x28, 0x2A, 0x21, 0x23, 0x29, 0x2B,
        0x04, 0x06, 0x0C, 0x0E, 0x05, 0x07, 0x0D, 0x0F, 0x24, 0x26, 0x2C, 0x2E, 0x25, 0x27, 0x2D, 0x2F,
        0x10, 0x12, 0x18, 0x1A, 0x11, 0x13, 0x19, 0x1B, 0x30, 0x32, 0x38, 0x3A, 0x31, 0x33, 0x39, 0x3B,
        0x14, 0x16, 0x1C, 0x1E, 0x15, 0x17, 0x1D, 0x1F, 0x34, 0x36, 0x3C, 0x3E, 0x35, 0x37, 0x3D, 0x3F,
        // Variant 2
        0x00, 0x08, 0x02, 0x0A, 0x20, 0x28, 0x22, 0x2A, 0x01, 0x09, 0x03, 0x0B, 0x21, 0x29, 0x23, 0x2B,
        0x10, 0x18, 0x12, 0x1A, 0x30, 0x38, 0x32, 0x3A, 0x11, 0x19, 0x13, 0x1B, 0x31, 0x39, 0x33, 0x3B,
        0x04, 0x0C, 0x06, 0x0E, 0x24, 0x2C, 0x26, 0x2E, 0x05, 0x0D, 0x07, 0x0F, 0x25, 0x2D, 0x27, 0x2F,
        0x14, 0x1C, 0x16, 0x1E, 0x34, 0x3C, 0x36, 0x3E, 0x15, 0x1D, 0x17, 0x1F, 0x35, 0x3D, 0x37, 0x3F,
        // Variant 3
        0x00, 0x04, 0x01, 0x05, 0x10, 0x14, 0x11, 0x15, 0x02, 0x06, 0x03, 0x07, 0x12, 0x16, 0x13, 0x17,
        0x20, 0x24, 0x21, 0x25, 0x30, 0x34, 0x31, 0x35, 0x22, 0x26, 0x23, 0x27, 0x32, 0x36, 0x33, 0x37,
        0x08, 0x0C, 0x09, 0x0D, 0x18, 0x1C, 0x19, 0x1D, 0x0A, 0x0E, 0x0B, 0x0F, 0x1A, 0x1E, 0x1B, 0x1F,
        0x28, 0x2C, 0x29, 0x2D, 0x38, 0x3C, 0x39, 0x3D, 0x2A, 0x2E, 0x2B, 0x2F, 0x3A, 0x3E, 0x3B, 0x3F,
        // Variant 4
        0x00, 0x10, 0x20, 0x30, 0x04, 0x14, 0x24, 0x34, 0x08, 0x18, 0x28, 0x38, 0x0C, 0x1C, 0x2C, 0x3C,
        0x01, 0x11, 0x21, 0x31, 0x05, 0x15, 0x25, 0x35, 0x09, 0x19, 0x29, 0x39, 0x0D, 0x1D, 0x2D, 0x3D,
        0x02, 0x12, 0x22, 0x32, 0x06, 0x16, 0x26, 0x36, 0x0A, 0x1A, 0x2A, 0x3A, 0x0E, 0x1E, 0x2E, 0x3E,
        0x03, 0x13, 0x23, 0x33, 0x07, 0x17, 0x27, 0x37, 0x0B, 0x1B, 0x2B, 0x3B, 0x0F, 0x1F, 0x2F, 0x3F,
        // Variant 5
        0x00, 0x01, 0x04, 0x05, 0x02, 0x03, 0x06, 0x07, 0x10, 0x11, 0x14, 0x15, 0x12, 0x13, 0x16, 0x17,
        0x08, 0x09, 0x0C, 0x0D, 0x0A, 0x0B, 0x0E, 0x0F, 0x18, 0x19, 0x1C, 0x1D, 0x1A, 0x1B, 0x1E, 0x1F,
        0x20, 0x21, 0x24, 0x25, 0x22, 0x23, 0x26, 0x27, 0x30, 0x31, 0x34, 0x35, 0x32, 0x33, 0x36, 0x37,
        0x28, 0x29, 0x2C, 0x2D, 0x2A, 0x2B, 0x2E, 0x2F, 0x38, 0x39, 0x3C, 0x3D, 0x3A, 0x3B, 0x3E, 0x3F,
        // Variant 6
        0x00, 0x20, 0x10, 0x30, 0x08, 0x28, 0x18, 0x38, 0x04, 0x24, 0x14, 0x34, 0x0C, 0x2C, 0x1C, 0x3C,
        0x02, 0x22, 0x12, 0x32, 0x0A, 0x2A, 0x1A, 0x3A, 0x06, 0x26, 0x16, 0x36, 0x0E, 0x2E, 0x1E, 0x3E,
        0x01, 0x21, 0x11, 0x31, 0x09, 0x29, 0x19, 0x39, 0x05, 0x25, 0x15, 0x35, 0x0D, 0x2D, 0x1D, 0x3D,
        0x03, 0x23, 0x13, 0x33, 0x0B, 0x2B, 0x1B, 0x3B, 0x07, 0x27, 0x17, 0x37, 0x0F, 0x2F, 0x1F, 0x3F
    ];

    /// <summary>
    /// Converts a real-world <see cref="ItemOrientations"/> mask into a 6-bit mask of solver-frame
    /// orientation indices (bits 0..5 corresponding to <c>origIdx</c> 0..5:
    /// 0=(D1,D2,D3), 1=(D1,D3,D2), 2=(D2,D1,D3), 3=(D2,D3,D1), 4=(D3,D1,D2), 5=(D3,D2,D1))
    /// such that applying <c>MapVariantCoordinates(variant)</c> to any enabled solver-frame orientation
    /// produces an orientation allowed by <paramref name="allowed"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte GetSolverOrigIdxMaskForVariant(int variant, ItemOrientations allowed)
    {
        int m = (byte)(allowed & ItemOrientations.All);
        int v = (uint)(variant - 1) <= 5u ? (variant - 1) : 5;
        return Unsafe.Add(ref MemoryMarshal.GetReference(VariantSolverMaskLut), (v << 6) | m);
    }

    /// <summary>
    /// Maps canonical container dimensions (<paramref name="length"/> = Dim1, <paramref name="width"/> = Dim2,
    /// <paramref name="height"/> = Dim3) into effective world-frame dimensions for the chosen single orientation flag.
    /// Falls back to canonical dimensions for <see cref="ItemOrientations.Fixed"/>, <see cref="ItemOrientations.None"/>, or unrecognized flags.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void GetEffectiveContainerDimensions(
        decimal length,
        decimal width,
        decimal height,
        ItemOrientations singleOrientation,
        out decimal effL,
        out decimal effW,
        out decimal effH)
    {
        switch (singleOrientation & ItemOrientations.All)
        {
            case ItemOrientations.Dim2X_Dim1Z_Dim3Y:
                effL = width; effW = length; effH = height; return;
            case ItemOrientations.Dim1X_Dim3Z_Dim2Y:
                effL = length; effW = height; effH = width; return;
            case ItemOrientations.Dim3X_Dim1Z_Dim2Y:
                effL = height; effW = length; effH = width; return;
            case ItemOrientations.Dim2X_Dim3Z_Dim1Y:
                effL = width; effW = height; effH = length; return;
            case ItemOrientations.Dim3X_Dim2Z_Dim1Y:
                effL = height; effW = width; effH = length; return;
            default:
                effL = length; effW = width; effH = height; return;
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> iff an item's allowed orientation mask is symmetric under a 90-degree
    /// horizontal yaw rotation (bits (0,1), (2,3), and (4,5) are paired identically).
    /// True for <see cref="ItemOrientations.All"/>, <see cref="ItemOrientations.UprightOnly"/>, and <see cref="ItemOrientations.None"/>;
    /// false for <see cref="ItemOrientations.Fixed"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsHorizontalYawSymmetric(ItemOrientations mask)
    {
        int m = (byte)(mask & ItemOrientations.All);
        return ((m & 0b01_01_01) << 1) == (m & 0b10_10_10);
    }

    /// <summary>
    /// Populates <paramref name="destination"/> (length &gt;= 6 recommended) with the canonical distinct single container
    /// orientation flags permitted by <paramref name="containerAllowed"/>.
    /// When <paramref name="allItemsYawSymmetric"/> is <see langword="true"/>, deduplicates by
    /// (<c>effH</c>, <c>min(effL, effW)</c>, <c>max(effL, effW)</c>) yielding at most 3 orientations;
    /// otherwise deduplicates by (<c>effL</c>, <c>effW</c>, <c>effH</c>) yielding at most 6 orientations.
    /// </summary>
    public static int GetDistinctContainerOrientations(
        decimal length,
        decimal width,
        decimal height,
        ItemOrientations containerAllowed,
        bool allItemsYawSymmetric,
        Span<ItemOrientations> destination)
    {
        ItemOrientations mask = containerAllowed & ItemOrientations.All;
        if (mask == ItemOrientations.None)
        {
            return 0;
        }

        ReadOnlySpan<ItemOrientations> canonical =
        [
            ItemOrientations.Dim1X_Dim2Z_Dim3Y,
            ItemOrientations.Dim2X_Dim1Z_Dim3Y,
            ItemOrientations.Dim1X_Dim3Z_Dim2Y,
            ItemOrientations.Dim3X_Dim1Z_Dim2Y,
            ItemOrientations.Dim2X_Dim3Z_Dim1Y,
            ItemOrientations.Dim3X_Dim2Z_Dim1Y
        ];

        Span<decimal> seenA = stackalloc decimal[6];
        Span<decimal> seenB = stackalloc decimal[6];
        Span<decimal> seenC = stackalloc decimal[6];
        int count = 0;

        for (int i = 0; i < canonical.Length; i++)
        {
            ItemOrientations flag = canonical[i];
            if ((mask & flag) == 0)
            {
                continue;
            }

            GetEffectiveContainerDimensions(length, width, height, flag, out decimal effL, out decimal effW, out decimal effH);

            decimal ka, kb, kc;
            if (allItemsYawSymmetric)
            {
                ka = effH;
                if (effL <= effW)
                {
                    kb = effL;
                    kc = effW;
                }
                else
                {
                    kb = effW;
                    kc = effL;
                }
            }
            else
            {
                ka = effL;
                kb = effW;
                kc = effH;
            }

            bool dup = false;
            for (int j = 0; j < count; j++)
            {
                if (seenA[j] == ka && seenB[j] == kb && seenC[j] == kc)
                {
                    dup = true;
                    break;
                }
            }

            if (!dup)
            {
                seenA[count] = ka;
                seenB[count] = kb;
                seenC[count] = kc;
                destination[count] = flag;
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Returns <see langword="true"/> if an item with dimensions (<paramref name="d1"/>, <paramref name="d2"/>, <paramref name="d3"/>)
    /// and allowed mask <paramref name="itemAllowed"/> fits inside a container of canonical dimensions
    /// (<paramref name="contL"/>, <paramref name="contW"/>, <paramref name="contH"/>) in at least one orientation permitted by
    /// <paramref name="contAllowed"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool FitsContainerWithOrientation(
        decimal d1,
        decimal d2,
        decimal d3,
        ItemOrientations itemAllowed,
        decimal contL,
        decimal contW,
        decimal contH,
        ItemOrientations contAllowed)
    {
        ItemOrientations cMask = contAllowed & ItemOrientations.All;
        if (cMask == ItemOrientations.None)
        {
            return false;
        }

        ItemOrientations iMask = itemAllowed & ItemOrientations.All;
        if (iMask == ItemOrientations.None)
        {
            return false;
        }

        if (cMask == ItemOrientations.Fixed)
        {
            return FitsContainer(d1, d2, d3, iMask, contL, contW, contH);
        }

        if ((cMask & ItemOrientations.Dim1X_Dim2Z_Dim3Y) != 0 && FitsContainer(d1, d2, d3, iMask, contL, contW, contH)) return true;
        if ((cMask & ItemOrientations.Dim2X_Dim1Z_Dim3Y) != 0 && FitsContainer(d1, d2, d3, iMask, contW, contL, contH)) return true;
        if ((cMask & ItemOrientations.Dim1X_Dim3Z_Dim2Y) != 0 && FitsContainer(d1, d2, d3, iMask, contL, contH, contW)) return true;
        if ((cMask & ItemOrientations.Dim3X_Dim1Z_Dim2Y) != 0 && FitsContainer(d1, d2, d3, iMask, contH, contL, contW)) return true;
        if ((cMask & ItemOrientations.Dim2X_Dim3Z_Dim1Y) != 0 && FitsContainer(d1, d2, d3, iMask, contW, contH, contL)) return true;
        if ((cMask & ItemOrientations.Dim3X_Dim2Z_Dim1Y) != 0 && FitsContainer(d1, d2, d3, iMask, contH, contW, contL)) return true;
        return false;
    }
}
