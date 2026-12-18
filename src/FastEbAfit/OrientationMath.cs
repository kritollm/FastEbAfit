#nullable enable

using System.Runtime.CompilerServices;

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
        byte m = (byte)(allowed & ItemOrientations.All);
        if (m == (byte)ItemOrientations.All)
        {
            return 0x3F;
        }
        if (m == 0)
        {
            return 0;
        }

        // Real-world flag bit positions:
        // F0 (bit 0) = Dim1X_Dim2Z_Dim3Y = (D1, D3, D2)
        // F1 (bit 1) = Dim2X_Dim1Z_Dim3Y = (D2, D3, D1)
        // F2 (bit 2) = Dim1X_Dim3Z_Dim2Y = (D1, D2, D3)
        // F3 (bit 3) = Dim3X_Dim1Z_Dim2Y = (D3, D2, D1)
        // F4 (bit 4) = Dim2X_Dim3Z_Dim1Y = (D2, D1, D3)
        // F5 (bit 5) = Dim3X_Dim2Z_Dim1Y = (D3, D1, D2)
        int f0 = (m >> 0) & 1;
        int f1 = (m >> 1) & 1;
        int f2 = (m >> 2) & 1;
        int f3 = (m >> 3) & 1;
        int f4 = (m >> 4) & 1;
        int f5 = (m >> 5) & 1;

        return variant switch
        {
            1 => (byte)((f2 << 0) | (f0 << 1) | (f4 << 2) | (f1 << 3) | (f5 << 4) | (f3 << 5)),
            2 => (byte)((f3 << 0) | (f1 << 1) | (f5 << 2) | (f0 << 3) | (f4 << 4) | (f2 << 5)),
            3 => (byte)((f1 << 0) | (f3 << 1) | (f0 << 2) | (f5 << 3) | (f2 << 4) | (f4 << 5)),
            4 => (byte)((f4 << 0) | (f5 << 1) | (f2 << 2) | (f3 << 3) | (f0 << 4) | (f1 << 5)),
            5 => (byte)((f0 << 0) | (f2 << 1) | (f1 << 2) | (f4 << 3) | (f3 << 4) | (f5 << 5)),
            _ => (byte)((f5 << 0) | (f4 << 1) | (f3 << 2) | (f2 << 3) | (f1 << 4) | (f0 << 5)),
        };
    }
}
