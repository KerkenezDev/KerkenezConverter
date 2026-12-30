using System.IO.Compression;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools;

public sealed class ZipExtractTool : IConversionTool
{
    public const string ToolId = "zip-extract";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.OneToMany,
        Title: "Extract ZIP Archive",
        Description: "Extracts files from a ZIP archive into a target folder with path-traversal protection.",
        CliCommand: "util zip-extract",
        CliAliases: ["zipextract"],
        SupportedExtensions: [".zip"],
        Options: []);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("ZIP file path is required.");
        var folderName = Path.GetFileNameWithoutExtension(input);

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
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var destinationRoot = Path.GetFullPath(request.OutputPath);
        var destinationRootWithSep = destinationRoot.EndsWith(Path.DirectorySeparatorChar)
            ? destinationRoot
            : destinationRoot + Path.DirectorySeparatorChar;

        if (request.DryRun)
        {
            return new ConversionResult(
                Succeeded: true,
                OutputPaths: [destinationRoot],
                InputBytes: inputBytes,
                OutputBytes: 0,
                Summary: $"Dry run: would extract '{Path.GetFileName(inputPath)}' -> '{destinationRoot}'.");
        }

        var extractedPaths = new List<string>();
        long totalOutputBytes = 0;

        using var archive = ZipFile.OpenRead(inputPath);

        // Pre-validate every entry for Zip-Slip path traversal before writing anything to disk.
        foreach (var entry in archive.Entries)
        {
            var targetPath = Path.GetFullPath(Path.Combine(destinationRoot, entry.FullName));
            if (!targetPath.StartsWith(destinationRootWithSep, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(targetPath, destinationRoot, StringComparison.OrdinalIgnoreCase))
            {
                return new ConversionResult(
                    Succeeded: false,
                    OutputPaths: [],
                    InputBytes: inputBytes,
                    OutputBytes: 0,
                    ErrorMessage: $"Archive entry '{entry.FullName}' attempts path traversal outside the destination directory.");
            }
        }

        Directory.CreateDirectory(destinationRoot);

        for (var i = 0; i < archive.Entries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = archive.Entries[i];
            var targetPath = Path.GetFullPath(Path.Combine(destinationRoot, entry.FullName));

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            var targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            await using (var src = entry.Open())
            await using (var dst = new FileStream(
                targetPath,
                request.Overwrite ? FileMode.Create : FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true))
            {
                await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
            }

            totalOutputBytes += new FileInfo(targetPath).Length;
            extractedPaths.Add(targetPath);

            progress?.Report(new ConversionProgress(
                (i + 1) / (double)Math.Max(1, archive.Entries.Count),
                $"Extracted {entry.Name}"));
        }

        return new ConversionResult(
            Succeeded: true,
            OutputPaths: extractedPaths,
            InputBytes: inputBytes,
            OutputBytes: totalOutputBytes,
            Summary: $"Extracted {extractedPaths.Count} file(s) from '{Path.GetFileName(inputPath)}'.",
            Metadata: new Dictionary<string, string>
            {
                ["entryCount"] = extractedPaths.Count.ToString()
            });
    }
}
