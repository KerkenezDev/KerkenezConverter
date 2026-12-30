namespace Kerkenez.Converter.Core.Batch;

public sealed class NaturalSortComparer : IComparer<string>
{
    public static NaturalSortComparer OrdinalIgnoreCase { get; } = new(StringComparison.OrdinalIgnoreCase);

    private readonly bool _ignoreCase;

    private NaturalSortComparer(StringComparison comparison)
    {
        _ignoreCase = comparison is StringComparison.OrdinalIgnoreCase or StringComparison.InvariantCultureIgnoreCase;
    }

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        var ix = 0;
        var iy = 0;
        var lenX = x.Length;
        var lenY = y.Length;

        while (ix < lenX && iy < lenY)
        {
            var cx = x[ix];
            var cy = y[iy];

            if (IsAsciiDigit(cx) && IsAsciiDigit(cy))
            {
                var startX = ix;
                var startY = iy;

                while (ix < lenX && IsAsciiDigit(x[ix])) ix++;
                while (iy < lenY && IsAsciiDigit(y[iy])) iy++;

                var sigStartX = startX;
                while (sigStartX < ix - 1 && x[sigStartX] == '0') sigStartX++;

                var sigStartY = startY;
                while (sigStartY < iy - 1 && y[sigStartY] == '0') sigStartY++;

                var sigLenX = ix - sigStartX;
                var sigLenY = iy - sigStartY;

                if (sigLenX != sigLenY)
                {
                    return sigLenX.CompareTo(sigLenY);
                }

                for (var offset = 0; offset < sigLenX; offset++)
                {
                    var cmpDigit = x[sigStartX + offset].CompareTo(y[sigStartY + offset]);
                    if (cmpDigit != 0)
                    {
                        return cmpDigit;
                    }
                }

                var rawLenX = ix - startX;
                var rawLenY = iy - startY;
                if (rawLenX != rawLenY)
                {
                    return rawLenX.CompareTo(rawLenY);
                }

                continue;
            }

            var foldX = _ignoreCase ? char.ToUpperInvariant(cx) : cx;
            var foldY = _ignoreCase ? char.ToUpperInvariant(cy) : cy;
            if (foldX != foldY)
            {
                return foldX.CompareTo(foldY);
            }

            ix++;
            iy++;
        }

        if (lenX != lenY)
        {
            return lenX.CompareTo(lenY);
        }

        return string.CompareOrdinal(x, y);
    }

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';
}
