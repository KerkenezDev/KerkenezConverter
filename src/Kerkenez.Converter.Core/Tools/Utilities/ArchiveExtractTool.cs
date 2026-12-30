using Kerkenez.Converter.Core.Abstractions;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Kerkenez.Converter.Core.Tools.Utilities;

public sealed class ArchiveExtractTool : IConversionTool
{
    public const string ToolId = "archive-extract";

    public static readonly string[] ArchiveExtensions =
    [
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz"
    ];

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.OneToMany,
        Title: "Extract Archive (.zip/.7z/.rar/.tar.gz)",
        Description: "Extracts ZIP, 7z, TAR, GZ/TGZ, BZ2, XZ, and read-only RAR archives via SharpCompress with path-traversal protection.",
        CliCommand: "archive extract",
        CliAliases: ["extractarchive"],
        SupportedExtensions: ArchiveExtensions,
        Options:
        [
            new ToolOptionDefinition("password", "Password", "Optional password for encrypted archives.", ToolOptionKind.String)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Archive file path is required.");
        var folderName = StripArchiveExtension(Path.GetFileName(input));

        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            var dir = Path.GetDirectoryName(input) ?? Environment.CurrentDirectory;
            return Path.Combine(dir, folderName);
        }

        return Path.Combine(Path.GetFullPath(outputDirectoryOrFile), folderName);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var password = request.Options.GetString("password");
        var destinationRoot = Path.GetFullPath(request.OutputPath);
        var destinationRootWithSep = destinationRoot.EndsWith(Path.DirectorySeparatorChar)
            ? destinationRoot
            : destinationRoot + Path.DirectorySeparatorChar;

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [destinationRoot],
                inputBytes,
                0,
                $"Dry run: would extract '{Path.GetFileName(inputPath)}' -> '{destinationRoot}'.");
        }

        var readerOptions = new ReaderOptions
        {
            Password = string.IsNullOrEmpty(password) ? null : password
        };

        try
        {
            var extractedPaths = new List<string>();
            long totalOutputBytes = 0;

            if (IsCompoundStreamArchive(inputPath))
            {
                // Pre-scan entries for path traversal before creating any output files.
                await using (var scanStream = File.OpenRead(inputPath))
                using (var scanReader = ReaderFactory.Open(scanStream, readerOptions))
                {
                    while (scanReader.MoveToNextEntry())
                    {
                        var key = scanReader.Entry.Key ?? string.Empty;
                        if (IsMetadataPseudoEntry(key)) continue;
                        if (!TryResolveSafePath(destinationRoot, destinationRootWithSep, key, out _))
                        {
                            return new ConversionResult(
                                false, [], inputBytes, 0,
                                ErrorMessage: $"Archive entry '{key}' attempts path traversal outside the destination directory.");
                        }
                    }
                }

                Directory.CreateDirectory(destinationRoot);

                await using var stream = File.OpenRead(inputPath);
                using var reader = ReaderFactory.Open(stream, readerOptions);
                while (reader.MoveToNextEntry())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (reader.Entry.IsDirectory) continue;

                    var key = reader.Entry.Key ?? string.Empty;
                    if (IsMetadataPseudoEntry(key)) continue;
                    if (!TryResolveSafePath(destinationRoot, destinationRootWithSep, key, out var targetPath))
                    {
                        continue;
                    }

                    var dir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

                    await using var src = reader.OpenEntryStream();
                    await using var dst = new FileStream(
                        targetPath,
                        request.Overwrite ? FileMode.Create : FileMode.CreateNew,
                        FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);

                    totalOutputBytes += new FileInfo(targetPath).Length;
                    extractedPaths.Add(targetPath);
                }
            }
            else
            {
                using var archive = ArchiveFactory.Open(inputPath, readerOptions);
                var entries = archive.Entries.ToList();

                // Pre-validate every entry before writing anything.
                foreach (var entry in entries)
                {
                    var key = entry.Key ?? string.Empty;
                    if (IsMetadataPseudoEntry(key)) continue;
                    if (!TryResolveSafePath(destinationRoot, destinationRootWithSep, key, out _))
                    {
                        return new ConversionResult(
                            false, [], inputBytes, 0,
                            ErrorMessage: $"Archive entry '{key}' attempts path traversal outside the destination directory.");
                    }
                }

                Directory.CreateDirectory(destinationRoot);

                for (var i = 0; i < entries.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = entries[i];
                    var key = entry.Key ?? string.Empty;
                    if (entry.IsDirectory || IsMetadataPseudoEntry(key)) continue;

                    TryResolveSafePath(destinationRoot, destinationRootWithSep, key, out var targetPath);
                    var dir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

                    await using var src = entry.OpenEntryStream();
                    await using var dst = new FileStream(
                        targetPath,
                        request.Overwrite ? FileMode.Create : FileMode.CreateNew,
                        FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);

                    totalOutputBytes += new FileInfo(targetPath).Length;
                    extractedPaths.Add(targetPath);
                    progress?.Report(new ConversionProgress((i + 1) / (double)Math.Max(1, entries.Count), $"Extracted {Path.GetFileName(targetPath)}"));
                }
            }

            return new ConversionResult(
                true,
                extractedPaths,
                inputBytes,
                totalOutputBytes,
                $"Extracted {extractedPaths.Count} file(s) from '{Path.GetFileName(inputPath)}'.",
                Metadata: new Dictionary<string, string>
                {
                    ["entryCount"] = extractedPaths.Count.ToString()
                });
        }
        catch (Exception ex) when (ex is ArchiveException or CryptographicException or InvalidFormatException or InvalidOperationException)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Failed to extract archive: {ex.Message}");
        }
    }

    internal static bool IsMetadataPseudoEntry(string entryKey)
    {
        if (string.IsNullOrWhiteSpace(entryKey)) return true;
        var segments = entryKey.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(seg =>
            seg.StartsWith("PaxHeaders.", StringComparison.OrdinalIgnoreCase)
            || string.Equals(seg, "PaxHeaders", StringComparison.OrdinalIgnoreCase)
            || string.Equals(seg, "pax_global_header", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsCompoundStreamArchive(string path)
    {
        var lower = path.ToLowerInvariant();
        return lower.EndsWith(".tar.gz", StringComparison.Ordinal)
            || lower.EndsWith(".tgz", StringComparison.Ordinal)
            || lower.EndsWith(".tar.bz2", StringComparison.Ordinal)
            || lower.EndsWith(".tbz2", StringComparison.Ordinal)
            || lower.EndsWith(".tar.xz", StringComparison.Ordinal)
            || lower.EndsWith(".txz", StringComparison.Ordinal);
    }

    internal static string StripArchiveExtension(string fileName)
    {
        string[] compound = [".tar.gz", ".tar.bz2", ".tar.xz"];
        foreach (var ext in compound)
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return fileName[..^ext.Length];
            }
        }
        return Path.GetFileNameWithoutExtension(fileName);
    }

    internal static bool TryResolveSafePath(
        string destinationRoot,
        string destinationRootWithSep,
        string entryKey,
        out string fullTargetPath)
    {
        fullTargetPath = string.Empty;
        if (string.IsNullOrWhiteSpace(entryKey))
        {
            return false;
        }

        var normalized = entryKey.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized))
        {
            return false;
        }

        var candidate = Path.GetFullPath(Path.Combine(destinationRoot, normalized));
        if (!candidate.StartsWith(destinationRootWithSep, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(candidate, destinationRoot, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        fullTargetPath = candidate;
        return true;
    }
}
