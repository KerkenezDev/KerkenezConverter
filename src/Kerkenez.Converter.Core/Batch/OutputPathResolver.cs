namespace Kerkenez.Converter.Core.Batch;

public sealed class OutputPathResolver
{
    private readonly object _gate = new();
    private readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase);

    public string ReservePath(string desiredPath, bool overwrite, bool dryRun = false)
    {
        if (string.IsNullOrWhiteSpace(desiredPath))
        {
            throw new ArgumentException("Desired output path cannot be empty.", nameof(desiredPath));
        }

        var full = Path.GetFullPath(desiredPath);

        lock (_gate)
        {
            if (overwrite && !_reserved.Contains(full))
            {
                _reserved.Add(full);
                return full;
            }

            if (!IsTaken(full))
            {
                _reserved.Add(full);
                return full;
            }

            var directory = Path.GetDirectoryName(full) ?? Environment.CurrentDirectory;
            var fileName = Path.GetFileName(full);
            var (stem, extension) = SplitStemAndExtension(fileName);

            for (var index = 1; index < 100_000; index++)
            {
                var candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
                if (!IsTaken(candidate))
                {
                    _reserved.Add(candidate);
                    return candidate;
                }
            }

            throw new IOException($"Unable to find a collision-free output path for '{full}'.");
        }
    }

    public string ReserveDirectory(string desiredDir, bool overwrite)
    {
        if (string.IsNullOrWhiteSpace(desiredDir))
        {
            throw new ArgumentException("Desired output directory cannot be empty.", nameof(desiredDir));
        }

        var full = Path.GetFullPath(desiredDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        lock (_gate)
        {
            if (overwrite && !_reserved.Contains(full))
            {
                _reserved.Add(full);
                return full;
            }

            if (!IsTaken(full))
            {
                _reserved.Add(full);
                return full;
            }

            var parent = Path.GetDirectoryName(full) ?? Environment.CurrentDirectory;
            var name = Path.GetFileName(full);

            for (var index = 1; index < 100_000; index++)
            {
                var candidate = Path.Combine(parent, $"{name} ({index})");
                if (!IsTaken(candidate))
                {
                    _reserved.Add(candidate);
                    return candidate;
                }
            }

            throw new IOException($"Unable to find a collision-free output directory for '{full}'.");
        }
    }

    private bool IsTaken(string fullPath) =>
        _reserved.Contains(fullPath) || File.Exists(fullPath) || Directory.Exists(fullPath);

    private static (string Stem, string Extension) SplitStemAndExtension(string fileName)
    {
        // Preserve double extensions like .tar.gz or .b64.txt when numbering collisions.
        if (fileName.EndsWith(".b64.txt", StringComparison.OrdinalIgnoreCase))
        {
            return (fileName[..^8], fileName[^8..]);
        }
        if (fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            return (fileName[..^7], fileName[^7..]);
        }

        return (Path.GetFileNameWithoutExtension(fileName), Path.GetExtension(fileName));
    }
}
