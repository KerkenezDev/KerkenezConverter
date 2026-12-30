namespace Kerkenez.Converter.Core.Batch;

public sealed record InputExpansionResult(
    IReadOnlyList<string> Files,
    IReadOnlyList<string> MissingInputs);

public static class InputExpander
{
    public static InputExpansionResult Expand(
        IEnumerable<string> rawInputs,
        bool recursive = false,
        IReadOnlyCollection<string>? allowedExtensions = null)
    {
        ArgumentNullException.ThrowIfNull(rawInputs);

        HashSet<string>? extFilter = null;
        if (allowedExtensions is { Count: > 0 })
        {
            extFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ext in allowedExtensions)
            {
                if (string.IsNullOrWhiteSpace(ext)) continue;
                var trimmed = ext.Trim();
                extFilter.Add(trimmed.StartsWith('.') ? trimmed : "." + trimmed);
            }
            if (extFilter.Count == 0) extFilter = null;
        }

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

        foreach (var raw in rawInputs)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var trimmed = raw.Trim();

            if (ContainsWildcard(trimmed))
            {
                var pattern = Path.GetFileName(trimmed);
                var baseDir = Path.GetDirectoryName(trimmed);
                if (string.IsNullOrWhiteSpace(baseDir))
                {
                    baseDir = Environment.CurrentDirectory;
                }

                if (!Directory.Exists(baseDir))
                {
                    missing.Add(trimmed);
                    continue;
                }

                var matchedAny = false;
                foreach (var path in Directory.EnumerateFiles(baseDir, pattern, searchOption))
                {
                    if (MatchesExtension(path, extFilter))
                    {
                        files.Add(Path.GetFullPath(path));
                        matchedAny = true;
                    }
                }

                if (!matchedAny)
                {
                    missing.Add(trimmed);
                }

                continue;
            }

            if (File.Exists(trimmed))
            {
                var full = Path.GetFullPath(trimmed);
                if (MatchesExtension(full, extFilter))
                {
                    files.Add(full);
                }
                continue;
            }

            if (Directory.Exists(trimmed))
            {
                foreach (var path in Directory.EnumerateFiles(trimmed, "*", searchOption))
                {
                    if (MatchesExtension(path, extFilter))
                    {
                        files.Add(Path.GetFullPath(path));
                    }
                }
                continue;
            }

            missing.Add(trimmed);
        }

        var sorted = files
            .OrderBy(f => f, NaturalSortComparer.OrdinalIgnoreCase)
            .ToArray();

        return new InputExpansionResult(sorted, missing);
    }

    private static bool ContainsWildcard(string path) =>
        path.Contains('*') || path.Contains('?');

    private static bool MatchesExtension(string path, HashSet<string>? extFilter)
    {
        if (extFilter is null) return true;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && extFilter.Contains(ext);
    }
}
