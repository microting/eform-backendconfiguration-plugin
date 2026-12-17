#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.Globalization;

/// <summary>
/// Natural ("human") name order for adhoc pickers: digit runs compare by numeric value, so "Vær. 2" sorts after
/// "Vær. 1" and before "Vær. 10"; text runs compare case-insensitively in Danish alphabet order (æ, ø, å after z).
/// Ties fall back to ordinal order, so the result is deterministic.
/// </summary>
public sealed class AdhocNaturalOrder : IComparer<string?>
{
    public static readonly AdhocNaturalOrder Instance = new();

    private static readonly CompareInfo TextCompare = ResolveCompareInfo();

    private AdhocNaturalOrder()
    {
    }

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var i = 0;
        var j = 0;
        while (i < x.Length && j < y.Length)
        {
            var xDigit = char.IsAsciiDigit(x[i]);
            var yDigit = char.IsAsciiDigit(y[j]);
            var xEnd = RunEnd(x, i, xDigit);
            var yEnd = RunEnd(y, j, yDigit);

            int result;
            if (xDigit && yDigit)
            {
                result = CompareNumbers(x.AsSpan(i, xEnd - i), y.AsSpan(j, yEnd - j));
            }
            else
            {
                result = TextCompare.Compare(x, i, xEnd - i, y, j, yEnd - j, CompareOptions.IgnoreCase);
            }

            if (result != 0)
            {
                return result;
            }

            i = xEnd;
            j = yEnd;
        }

        var lengthResult = (x.Length - i).CompareTo(y.Length - j);
        return lengthResult != 0 ? lengthResult : string.CompareOrdinal(x, y);
    }

    private static int RunEnd(string s, int start, bool digits)
    {
        var end = start;
        while (end < s.Length && char.IsAsciiDigit(s[end]) == digits)
        {
            end++;
        }

        return end;
    }

    /// <summary>Compares two digit runs by value without parsing, so any length works ("007" equals "7" here).</summary>
    private static int CompareNumbers(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        a = a.TrimStart('0');
        b = b.TrimStart('0');
        return a.Length != b.Length ? a.Length.CompareTo(b.Length) : a.SequenceCompareTo(b);
    }

    /// <summary>Danish collation; the invariant culture if the host runs without culture data.</summary>
    private static CompareInfo ResolveCompareInfo()
    {
        try
        {
            return CultureInfo.GetCultureInfo("da-DK").CompareInfo;
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture.CompareInfo;
        }
    }
}
