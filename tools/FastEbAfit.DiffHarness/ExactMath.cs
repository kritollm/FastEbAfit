#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace FastEbAfit.DiffHarness;

internal static class ExactMath
{
    public static readonly BigInteger Ten28 = BigInteger.Pow(10, 28);
    public static readonly BigInteger Ten84 = BigInteger.Pow(10, 84);

    private static readonly Dictionary<string, ItemOrientations> OrientationTokens =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["None"] = ItemOrientations.None,
            ["Fixed"] = ItemOrientations.Fixed,
            ["UprightOnly"] = ItemOrientations.UprightOnly,
            ["All"] = ItemOrientations.All,
            ["Dim1X_Dim2Z_Dim3Y"] = ItemOrientations.Dim1X_Dim2Z_Dim3Y,
            ["Dim2X_Dim1Z_Dim3Y"] = ItemOrientations.Dim2X_Dim1Z_Dim3Y,
            ["Dim1X_Dim3Z_Dim2Y"] = ItemOrientations.Dim1X_Dim3Z_Dim2Y,
            ["Dim3X_Dim1Z_Dim2Y"] = ItemOrientations.Dim3X_Dim1Z_Dim2Y,
            ["Dim2X_Dim3Z_Dim1Y"] = ItemOrientations.Dim2X_Dim3Z_Dim1Y,
            ["Dim3X_Dim2Z_Dim1Y"] = ItemOrientations.Dim3X_Dim2Z_Dim1Y
        };

    public static BigInteger ToExact28(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        BigInteger mant = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        int scale = (bits[3] >> 16) & 0x7F;
        BigInteger scaled = scale == 28 ? mant : mant * BigInteger.Pow(10, 28 - scale);
        return bits[3] < 0 ? -scaled : scaled;
    }

    public static BigInteger ExactVolume84(decimal d1, decimal d2, decimal d3)
    {
        return ToExact28(d1) * ToExact28(d2) * ToExact28(d3);
    }

    public static string FormatExactVolume84(BigInteger exactVol84)
    {
        if (exactVol84.IsZero)
        {
            return "0";
        }

        bool negative = exactVol84.Sign < 0;
        BigInteger abs = negative ? BigInteger.Negate(exactVol84) : exactVol84;
        BigInteger intPart = BigInteger.DivRem(abs, Ten84, out BigInteger fracPart);

        if (fracPart.IsZero)
        {
            return negative ? "-" + intPart.ToString(CultureInfo.InvariantCulture) : intPart.ToString(CultureInfo.InvariantCulture);
        }

        string fracStr = fracPart.ToString(CultureInfo.InvariantCulture).PadLeft(84, '0').TrimEnd('0');
        string prefix = negative ? "-" : string.Empty;
        return prefix + intPart.ToString(CultureInfo.InvariantCulture) + "." + fracStr;
    }

    public static string FormatExactDecimal28(BigInteger exact28)
    {
        if (exact28.IsZero)
        {
            return "0";
        }

        bool negative = exact28.Sign < 0;
        BigInteger abs = negative ? BigInteger.Negate(exact28) : exact28;
        BigInteger intPart = BigInteger.DivRem(abs, Ten28, out BigInteger fracPart);

        if (fracPart.IsZero)
        {
            return negative ? "-" + intPart.ToString(CultureInfo.InvariantCulture) : intPart.ToString(CultureInfo.InvariantCulture);
        }

        string fracStr = fracPart.ToString(CultureInfo.InvariantCulture).PadLeft(28, '0').TrimEnd('0');
        string prefix = negative ? "-" : string.Empty;
        return prefix + intPart.ToString(CultureInfo.InvariantCulture) + "." + fracStr;
    }

    public static bool TryParseExactDecimal(string raw, out decimal value, out string? error)
    {
        value = 0m;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Value is empty.";
            return false;
        }

        string s = raw.Trim();
        if (s.Contains(',', StringComparison.Ordinal))
        {
            error = $"Invalid decimal '{s}': commas are not allowed. Use '.' as the decimal separator without thousands separators.";
            return false;
        }

        if (!TryParseDecimalLiteralParts(s, out bool isNegative, out BigInteger mantissa, out int exponent10))
        {
            error = $"Invalid decimal literal '{s}'.";
            return false;
        }

        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (!decimal.TryParse(s, styles, CultureInfo.InvariantCulture, out decimal parsed))
        {
            error = $"Value '{s}' is out of range for System.Decimal.";
            return false;
        }

        // Reject silent rounding (e.g. 1.00000000000000000000000000001 -> 1.0 or 1e-29 -> 0)
        // by verifying exact mathematical equality between the literal and the parsed decimal bits.
        if (mantissa.IsZero)
        {
            if (parsed != 0m)
            {
                error = $"Value '{s}' did not round-trip accurately as System.Decimal.";
                return false;
            }
            value = 0m;
            return true;
        }

        int targetExp = exponent10 + 28;
        if (targetExp < 0 || targetExp > 1000)
        {
            error = $"Value '{s}' cannot be represented exactly as System.Decimal (would round or underflow).";
            return false;
        }

        BigInteger literalExact28 = mantissa * BigInteger.Pow(10, targetExp);
        if (isNegative)
        {
            literalExact28 = BigInteger.Negate(literalExact28);
        }

        BigInteger parsedExact28 = ToExact28(parsed);
        if (literalExact28 != parsedExact28)
        {
            error = $"Value '{s}' cannot be represented exactly as System.Decimal without rounding (parsed as {parsed.ToString(CultureInfo.InvariantCulture)}).";
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryParseDecimalLiteralParts(string s, out bool isNegative, out BigInteger mantissa, out int exponent10)
    {
        isNegative = false;
        mantissa = BigInteger.Zero;
        exponent10 = 0;

        int i = 0;
        if (i >= s.Length)
        {
            return false;
        }

        if (s[i] == '-')
        {
            isNegative = true;
            i++;
        }
        else if (s[i] == '+')
        {
            i++;
        }

        int intDigits = 0;
        int fracDigits = 0;
        bool seenDot = false;
        int mantStart = i;
        int mantEnd = i;

        // Parse integer and optional fractional digits
        while (i < s.Length)
        {
            char c = s[i];
            if (c >= '0' && c <= '9')
            {
                if (seenDot)
                {
                    fracDigits++;
                }
                else
                {
                    intDigits++;
                }
                i++;
                mantEnd = i;
            }
            else if (c == '.' && !seenDot)
            {
                seenDot = true;
                i++;
                mantEnd = i;
            }
            else
            {
                break;
            }
        }

        if (intDigits + fracDigits == 0)
        {
            return false;
        }

        // Guard against absurdly huge literal strings causing BigInteger.Parse stalls
        if (intDigits + fracDigits > 200)
        {
            return false;
        }

        // Build clean digit string without '.'
        Span<char> digitsBuf = stackalloc char[intDigits + fracDigits];
        int pos = 0;
        for (int k = mantStart; k < mantEnd; k++)
        {
            if (s[k] != '.')
            {
                digitsBuf[pos++] = s[k];
            }
        }

        // Strip leading zeros for efficient BigInteger parse
        int firstNonZero = 0;
        while (firstNonZero < pos && digitsBuf[firstNonZero] == '0')
        {
            firstNonZero++;
        }

        int expFromSuffix = 0;
        if (i < s.Length)
        {
            if (s[i] != 'e' && s[i] != 'E')
            {
                return false;
            }

            i++;
            if (i >= s.Length)
            {
                return false;
            }

            bool expNeg = false;
            if (s[i] == '-')
            {
                expNeg = true;
                i++;
            }
            else if (s[i] == '+')
            {
                i++;
            }

            if (i >= s.Length)
            {
                return false;
            }

            int expDigits = 0;
            long expVal = 0;
            while (i < s.Length)
            {
                char c = s[i++];
                if (c < '0' || c > '9')
                {
                    return false;
                }
                expDigits++;
                if (expVal < 1_000_000)
                {
                    expVal = expVal * 10 + (c - '0');
                }
            }

            if (expDigits == 0)
            {
                return false;
            }

            if (expVal >= 1_000_000)
            {
                expFromSuffix = expNeg ? -1_000_000 : 1_000_000;
            }
            else
            {
                expFromSuffix = expNeg ? -(int)expVal : (int)expVal;
            }
        }

        if (firstNonZero == pos)
        {
            mantissa = BigInteger.Zero;
            exponent10 = 0;
            return true;
        }

        // Strip trailing zeros from mantissa while adjusting exponent so e.g. 1.000000...0e-29 works properly
        int lastNonZero = pos - 1;
        while (lastNonZero > firstNonZero && digitsBuf[lastNonZero] == '0')
        {
            lastNonZero--;
        }

        int trailingZeros = (pos - 1) - lastNonZero;
        ReadOnlySpan<char> significant = digitsBuf.Slice(firstNonZero, lastNonZero - firstNonZero + 1);
        mantissa = BigInteger.Parse(significant, NumberStyles.None, CultureInfo.InvariantCulture);
        exponent10 = expFromSuffix - fracDigits + trailingZeros;
        return true;
    }

    public static bool TryParseStrictOrientations(string raw, out ItemOrientations value, out string? error)
    {
        value = ItemOrientations.None;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "AllowedOrientations value is empty.";
            return false;
        }

        string[] parts = raw.Split(new[] { '|', ',' }, StringSplitOptions.None);
        ItemOrientations result = ItemOrientations.None;
        bool sawNone = false;
        bool sawNonZero = false;

        foreach (string part in parts)
        {
            string token = part.Trim();
            if (token.Length == 0)
            {
                error = $"Invalid AllowedOrientations '{raw}': empty token or trailing separator.";
                return false;
            }

            if (!OrientationTokens.TryGetValue(token, out ItemOrientations flag))
            {
                error = $"Invalid AllowedOrientations token '{token}' in '{raw}'. Allowed names: None, Fixed, UprightOnly, All, Dim1X_Dim2Z_Dim3Y, Dim2X_Dim1Z_Dim3Y, Dim1X_Dim3Z_Dim2Y, Dim3X_Dim1Z_Dim2Y, Dim2X_Dim3Z_Dim1Y, Dim3X_Dim2Z_Dim1Y.";
                return false;
            }

            if (flag == ItemOrientations.None)
            {
                sawNone = true;
            }
            else
            {
                sawNonZero = true;
                result |= flag;
            }
        }

        if (sawNone && sawNonZero)
        {
            error = $"Invalid AllowedOrientations '{raw}': cannot combine 'None' with other orientation flags.";
            return false;
        }

        value = sawNone ? ItemOrientations.None : result;
        return true;
    }

    public static bool IsOrientationAllowedExact(
        BigInteger d1,
        BigInteger d2,
        BigInteger d3,
        BigInteger packDimX,
        BigInteger packDimY,
        BigInteger packDimZ,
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

    public static void SortThree(ref BigInteger a, ref BigInteger b, ref BigInteger c)
    {
        if (a > b) (a, b) = (b, a);
        if (b > c) (b, c) = (c, b);
        if (a > b) (a, b) = (b, a);
    }

    public static string SanitizeConsoleText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        bool needsEscape = false;
        for (int i = 0; i < value.Length; i++)
        {
            if (ShouldReplaceChar(value[i]))
            {
                needsEscape = true;
                break;
            }
        }

        if (!needsEscape)
        {
            return value;
        }

        Span<char> buf = value.Length <= 256 ? stackalloc char[value.Length] : new char[value.Length];
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '|')
            {
                buf[i] = '/';
            }
            else if (ShouldReplaceChar(c))
            {
                buf[i] = '?';
            }
            else
            {
                buf[i] = c;
            }
        }

        return new string(buf);
    }

    private static bool ShouldReplaceChar(char c)
    {
        // C0 controls, DEL, C1 controls (U+007F..U+009F), pipe (breaks Markdown tables),
        // Unicode line/paragraph separators, and bidi override/isolate formatting controls.
        return c < 0x20
            || (c >= 0x7F && c <= 0x9F)
            || c == '|'
            || c == '\u200E' || c == '\u200F'
            || c == '\u2028' || c == '\u2029'
            || (c >= '\u202A' && c <= '\u202E')
            || (c >= '\u2066' && c <= '\u2069');
    }
}
