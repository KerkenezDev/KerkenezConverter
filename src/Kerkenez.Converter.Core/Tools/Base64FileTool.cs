using System.Text;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools;

public sealed class Base64FileTool : IConversionTool
{
    public const string ToolId = "base64-file";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Base64 File Encode / Decode",
        Description: "Encodes any file to Base64 text or decodes a Base64 text file back to binary.",
        CliCommand: "util base64",
        CliAliases: ["base64file"],
        SupportedExtensions: [],
        Options:
        [
            new ToolOptionDefinition(
                Key: "mode",
                Label: "Mode",
                Description: "Encode binary file to Base64 or decode Base64 text to binary.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "encode",
                AllowedValues: ["encode", "decode"],
                Choices:
                [
                    new("encode", "Encode", Details: "File → Base64"),
                    new("decode", "Decode", Details: "Base64 → File")
                ]),
            new ToolOptionDefinition(
                Key: "line-wrap",
                Label: "Wrap lines (76 chars)",
                Description: "Insert line breaks every 76 characters when encoding.",
                Kind: ToolOptionKind.Boolean,
                DefaultValue: false)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var mode = options.GetString("mode", "encode")!;
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Input file path is required.");
        var defaultFileName = BuildOutputFileName(input, mode);

        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            var dir = Path.GetDirectoryName(input) ?? Environment.CurrentDirectory;
            return Path.Combine(dir, defaultFileName);
        }

        if (Directory.Exists(outputDirectoryOrFile) ||
            outputDirectoryOrFile.EndsWith(Path.DirectorySeparatorChar) ||
            outputDirectoryOrFile.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return Path.Combine(outputDirectoryOrFile, defaultFileName);
        }

        return Path.GetFullPath(outputDirectoryOrFile);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var mode = request.Options.GetString("mode", "encode")!.ToLowerInvariant();
        var lineWrap = request.Options.GetBool("line-wrap", false);

        if (request.DryRun)
        {
            return new ConversionResult(
                Succeeded: true,
                OutputPaths: [request.OutputPath],
                InputBytes: inputBytes,
                OutputBytes: 0,
                Summary: $"Dry run: would {mode} '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}'.");
        }

        var parentDir = Path.GetDirectoryName(request.OutputPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        progress?.Report(new ConversionProgress(0.25, $"Reading {Path.GetFileName(inputPath)}..."));

        if (mode == "encode")
        {
            var raw = await File.ReadAllBytesAsync(inputPath, cancellationToken).ConfigureAwait(false);
            var format = lineWrap ? Base64FormattingOptions.InsertLineBreaks : Base64FormattingOptions.None;
            var encoded = Convert.ToBase64String(raw, format);
            await File.WriteAllTextAsync(request.OutputPath, encoded, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var text = await File.ReadAllTextAsync(inputPath, cancellationToken).ConfigureAwait(false);
            var cleaned = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
            var decoded = Convert.FromBase64String(cleaned);
            await File.WriteAllBytesAsync(request.OutputPath, decoded, cancellationToken).ConfigureAwait(false);
        }

        var outputBytes = new FileInfo(request.OutputPath).Length;
        progress?.Report(new ConversionProgress(1d, "Done"));

        return new ConversionResult(
            Succeeded: true,
            OutputPaths: [request.OutputPath],
            InputBytes: inputBytes,
            OutputBytes: outputBytes,
            Summary: $"{mode}d '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}'.");
    }

    private static string BuildOutputFileName(string inputPath, string mode)
    {
        var fileName = Path.GetFileName(inputPath);
        if (string.Equals(mode, "encode", StringComparison.OrdinalIgnoreCase))
        {
            return fileName + ".b64.txt";
        }

        if (fileName.EndsWith(".b64.txt", StringComparison.OrdinalIgnoreCase))
        {
            return fileName[..^8];
        }

        if (fileName.EndsWith(".b64", StringComparison.OrdinalIgnoreCase))
        {
            return fileName[..^4];
        }

        return Path.GetFileNameWithoutExtension(fileName) + ".decoded";
    }
}
