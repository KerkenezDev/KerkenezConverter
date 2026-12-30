using System.IO.Compression;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools;

public sealed class ZipPackTool : IConversionTool
{
    public const string ToolId = "zip-pack";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.ManyToOne,
        Title: "Pack Files to ZIP",
        Description: "Combines multiple ordered files into a single ZIP archive with configurable compression.",
        CliCommand: "util zip-pack",
        CliAliases: ["zippack"],
        SupportedExtensions: [],
        Options:
        [
            new ToolOptionDefinition(
                Key: "compression",
                Label: "Compression level",
                Description: "ZIP deflate compression preset.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "optimal",
                AllowedValues: ["optimal", "fastest", "smallest", "none"],
                Choices:
                [
                    new("optimal", "Optimal", Details: "Balanced"),
                    new("fastest", "Fastest", Details: "Quick pack"),
                    new("smallest", "Smallest", Details: "Max deflate"),
                    new("none", "Store (None)", Details: "No compression")
                ])
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var first = inputPaths.FirstOrDefault() ?? throw new ArgumentException("At least one input file is required.");
        var baseDir = Path.GetDirectoryName(first) ?? Environment.CurrentDirectory;
        var defaultName = inputPaths.Count == 1
            ? Path.GetFileNameWithoutExtension(first) + ".zip"
            : "archive.zip";

        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            return Path.Combine(baseDir, defaultName);
        }

        if (Directory.Exists(outputDirectoryOrFile) ||
            outputDirectoryOrFile.EndsWith(Path.DirectorySeparatorChar) ||
            outputDirectoryOrFile.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return Path.Combine(outputDirectoryOrFile, defaultName);
        }

        return Path.GetFullPath(outputDirectoryOrFile);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var totalInputBytes = request.InputPaths.Sum(p => File.Exists(p) ? new FileInfo(p).Length : 0L);

        if (request.DryRun)
        {
            return new ConversionResult(
                Succeeded: true,
                OutputPaths: [request.OutputPath],
                InputBytes: totalInputBytes,
                OutputBytes: 0,
                Summary: $"Dry run: would pack {request.InputPaths.Count} file(s) -> '{Path.GetFileName(request.OutputPath)}'.");
        }

        var parentDir = Path.GetDirectoryName(request.OutputPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var level = request.Options.GetString("compression", "optimal")!.ToLowerInvariant() switch
        {
            "fastest" => CompressionLevel.Fastest,
            "smallest" => CompressionLevel.SmallestSize,
            "none" => CompressionLevel.NoCompression,
            _ => CompressionLevel.Optimal
        };

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mode = request.Overwrite ? FileMode.Create : FileMode.CreateNew;

        await using (var outStream = new FileStream(request.OutputPath, mode, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        using (var archive = new ZipArchive(outStream, ZipArchiveMode.Create, leaveOpen: false))
        {
            for (var i = 0; i < request.InputPaths.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var srcPath = request.InputPaths[i];
                var entryName = DisambiguateEntryName(Path.GetFileName(srcPath), usedNames);

                var entry = archive.CreateEntry(entryName, level);
                await using (var entryStream = entry.Open())
                await using (var srcStream = File.OpenRead(srcPath))
                {
                    await srcStream.CopyToAsync(entryStream, cancellationToken).ConfigureAwait(false);
                }

                progress?.Report(new ConversionProgress(
                    (i + 1) / (double)request.InputPaths.Count,
                    $"Packed {entryName}"));
            }
        }

        var outputBytes = new FileInfo(request.OutputPath).Length;
        return new ConversionResult(
            Succeeded: true,
            OutputPaths: [request.OutputPath],
            InputBytes: totalInputBytes,
            OutputBytes: outputBytes,
            Summary: $"Packed {request.InputPaths.Count} file(s) into '{Path.GetFileName(request.OutputPath)}'.",
            Metadata: new Dictionary<string, string>
            {
                ["entryCount"] = request.InputPaths.Count.ToString()
            });
    }

    private static string DisambiguateEntryName(string fileName, HashSet<string> usedNames)
    {
        if (usedNames.Add(fileName)) return fileName;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; i < 100_000; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (usedNames.Add(candidate)) return candidate;
        }

        throw new IOException($"Unable to disambiguate duplicate archive entry '{fileName}'.");
    }
}
