using System.Collections.Generic;
using System.Text;

namespace TPP.Matchmaker.Sets;

/// <summary>
/// Orders strings by Unicode code point (the order of their UTF-8 bytes), which is how set
/// instantiation sorts names: recorded results depend on it. Ordinal comparison differs from it for
/// characters outside the BMP.
/// </summary>
public sealed class CodePointComparer : IComparer<string>
{
    public static readonly CodePointComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x == null) return -1;
        if (y == null) return 1;
        StringRuneEnumerator a = x.EnumerateRunes(), b = y.EnumerateRunes();
        while (true)
        {
            bool hasA = a.MoveNext(), hasB = b.MoveNext();
            if (!hasA || !hasB) return hasA.CompareTo(hasB);
            int c = a.Current.Value.CompareTo(b.Current.Value);
            if (c != 0) return c;
        }
    }
}
