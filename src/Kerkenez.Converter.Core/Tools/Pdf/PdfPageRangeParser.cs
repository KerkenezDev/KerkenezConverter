namespace Kerkenez.Converter.Core.Tools.Pdf;

public static class PdfPageRangeParser
{
    public static IReadOnlyList<int> Parse(string? expression, int totalPages)
    {
        if (totalPages <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalPages), "Total pages must be positive.");
        }

        if (string.IsNullOrWhiteSpace(expression))
        {
            return Enumerable.Range(1, totalPages).ToArray();
        }

        var result = new List<int>();
        var tokens = expression.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var token in tokens)
        {
            if (token.Contains('-'))
            {
                var bounds = token.Split('-', 2, StringSplitOptions.TrimEntries);
                if (bounds.Length != 2)
                {
                    throw new ArgumentException($"Invalid page range '{token}'.");
                }

                var start = string.IsNullOrEmpty(bounds[0]) ? 1 : ParsePageNumber(bounds[0], token);
                var end = string.IsNullOrEmpty(bounds[1]) ? totalPages : ParsePageNumber(bounds[1], token);

                ValidateBounds(start, totalPages, token);
                ValidateBounds(end, totalPages, token);

                if (start <= end)
                {
                    for (var p = start; p <= end; p++) result.Add(p);
                }
                else
                {
                    for (var p = start; p >= end; p--) result.Add(p);
                }
            }
            else
            {
                var page = ParsePageNumber(token, token);
                ValidateBounds(page, totalPages, token);
                result.Add(page);
            }
        }

        if (result.Count == 0)
        {
            throw new ArgumentException($"Page range '{expression}' matched no pages.");
        }

        return result;
    }

    private static int ParsePageNumber(string raw, string token)
    {
        if (!int.TryParse(raw, out var value))
        {
            throw new ArgumentException($"Invalid page number '{raw}' in range '{token}'.");
        }
        return value;
    }

    private static void ValidateBounds(int page, int totalPages, string token)
    {
        if (page < 1 || page > totalPages)
        {
            throw new ArgumentException($"Page {page} in '{token}' is out of bounds (1..{totalPages}).");
        }
    }
}
