using System.IO.Compression;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Kerkenez.Converter.Core.Tools.Utilities;

public sealed class ArchiveConvertTool : IConversionTool
{
    public const string ToolId = "archive-convert";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Convert Archive to ZIP",
        Description: "Repacks .7z, read-only .rar, .tar, .tar.gz/.tgz, .bz2, .xz, or .zip archives into a standard .zip file.",
        CliCommand: "archive convert",
        CliAliases: ["tozip"],
        SupportedExtensions: ArchiveExtractTool.ArchiveExtensions,
        Options:
        [
            new ToolOptionDefinition("compression", "Compression level", "ZIP compression preset.", ToolOptionKind.Enum, "optimal", ["optimal", "fastest", "smallest", "none"], Choices:
            [
                new("optimal", "Optimal", Details: "Balanced"),
                new("fastest", "Fastest", Details: "Quick pack"),
                new("smallest", "Smallest", Details: "Max deflate"),
                new("none", "Store (None)", Details: "No compression")
            ]),
            new ToolOptionDefinition("password", "Password", "Optional password for encrypted input archives.", ToolOptionKind.String)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Archive file path is required.");
        var stem = ArchiveExtractTool.StripArchiveExtension(Path.GetFileName(input));
        var fileName = stem + ".zip";

        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            var dir = Path.GetDirectoryName(input) ?? Environment.CurrentDirectory;
            return Path.Combine(dir, fileName);
        }

        var trimmed = outputDirectoryOrFile.Trim();
        var isDir = Directory.Exists(trimmed)
            || trimmed.EndsWith(Path.DirectorySeparatorChar)
            || trimmed.EndsWith(Path.AltDirectorySeparatorChar)
            || !Path.HasExtension(trimmed);

        return isDir ? Path.Combine(Path.GetFullPath(trimmed), fileName) : Path.GetFullPath(trimmed);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var compressionStr = request.Options.GetString("compression", "optimal")!.ToLowerInvariant();
        var password = request.Options.GetString("password");

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would convert '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}'.");
        }

        var level = compressionStr switch
        {
            "fastest" => CompressionLevel.Fastest,
            "smallest" => CompressionLevel.SmallestSize,
            "none" => CompressionLevel.NoCompression,
            _ => CompressionLevel.Optimal
        };

        var readerOptions = new ReaderOptions
        {
            Password = string.IsNullOrEmpty(password) ? null : password
        };

        var fakeRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "kconv-validate"));
        var fakeRootWithSep = fakeRoot + Path.DirectorySeparatorChar;

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        try
        {
            var entryCount = 0;
            await using (var outStream = new FileStream(
                request.OutputPath,
                request.Overwrite ? FileMode.Create : FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var zip = new ZipArchive(outStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                if (ArchiveExtractTool.IsCompoundStreamArchive(inputPath))
                {
                    await using var inStream = File.OpenRead(inputPath);
                    using var reader = ReaderFactory.Open(inStream, readerOptions);
                    while (reader.MoveToNextEntry())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (reader.Entry.IsDirectory) continue;

                        var key = reader.Entry.Key ?? string.Empty;
                        if (ArchiveExtractTool.IsMetadataPseudoEntry(key)) continue;
                        if (!ArchiveExtractTool.TryResolveSafePath(fakeRoot, fakeRootWithSep, key, out _))
                        {
                            throw new InvalidDataException($"Archive entry '{key}' attempts path traversal.");
                        }

                        var entryName = key.Replace('\\', '/').TrimStart('/');
                        var zipEntry = zip.CreateEntry(entryName, level);
                        await using var src = reader.OpenEntryStream();
                        await using var dst = zipEntry.Open();
                        await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
                        entryCount++;
                    }
                }
                else
                {
                    using var archive = ArchiveFactory.Open(inputPath, readerOptions);
                    var entries = archive.Entries.Where(e => !e.IsDirectory && !ArchiveExtractTool.IsMetadataPseudoEntry(e.Key ?? string.Empty)).ToList();

                    foreach (var entry in entries)
                    {
                        var key = entry.Key ?? string.Empty;
                        if (!ArchiveExtractTool.TryResolveSafePath(fakeRoot, fakeRootWithSep, key, out _))
                        {
                            throw new InvalidDataException($"Archive entry '{key}' attempts path traversal.");
                        }
                    }

                    for (var i = 0; i < entries.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = entries[i];
                        var entryName = (entry.Key ?? string.Empty).Replace('\\', '/').TrimStart('/');
                        var zipEntry = zip.CreateEntry(entryName, level);
                        await using var src = entry.OpenEntryStream();
                        await using var dst = zipEntry.Open();
                        await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
                        entryCount++;
                        progress?.Report(new ConversionProgress((i + 1) / (double)Math.Max(1, entries.Count), $"Packed {Path.GetFileName(entryName)}"));
                    }
                }
            }

            var outBytes = new FileInfo(request.OutputPath).Length;
            progress?.Report(new ConversionProgress(1d, "Done"));
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                outBytes,
                $"Converted '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}' ({entryCount} file(s)).",
                Metadata: new Dictionary<string, string>
                {
                    ["entryCount"] = entryCount.ToString()
                });
        }
        catch (Exception ex) when (ex is ArchiveException or CryptographicException or InvalidFormatException or InvalidDataException or InvalidOperationException)
        {
            if (File.Exists(request.OutputPath))
            {
                try { File.Delete(request.OutputPath); } catch { /* best-effort */ }
            }
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Failed to convert archive: {ex.Message}");
        }
    }
}
