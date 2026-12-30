using System.Text;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Utilities;

public sealed class Base64TextTool : IConversionTool
{
    public const string ToolId = "base64-text";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.NoFileInput,
        Title: "Base64 Text Encode / Decode",
        Description: "Encodes or decodes UTF-8 text using standard or URL-safe Base64 (no file required).",
        CliCommand: "util base64-text",
        CliAliases: ["base64text"],
        SupportedExtensions: [],
        Options:
        [
            new ToolOptionDefinition("mode", "Mode", "Encode UTF-8 text or decode Base64 text.", ToolOptionKind.Enum, "encode", ["encode", "decode"], Choices:
            [
                new("encode", "Encode", Details: "Text → Base64"),
                new("decode", "Decode", Details: "Base64 → Text")
            ]),
            new ToolOptionDefinition("url-safe", "URL-safe Base64", "Use '-' and '_' without padding '='.", ToolOptionKind.Boolean, false),
            new ToolOptionDefinition("line-wrap", "Wrap lines (76 chars)", "Insert line breaks every 76 chars (standard encode only).", ToolOptionKind.Boolean, false)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            return string.Empty;
        }

        var trimmed = outputDirectoryOrFile.Trim();
        var isDir = Directory.Exists(trimmed)
            || trimmed.EndsWith(Path.DirectorySeparatorChar)
            || trimmed.EndsWith(Path.AltDirectorySeparatorChar);

        return isDir ? Path.Combine(Path.GetFullPath(trimmed), "base64.txt") : Path.GetFullPath(trimmed);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = request.TextInput ?? string.Empty;
        var mode = request.Options.GetString("mode", "encode")!.ToLowerInvariant();
        var urlSafe = request.Options.GetBool("url-safe", false);
        var lineWrap = request.Options.GetBool("line-wrap", false);
        var inputBytes = Encoding.UTF8.GetByteCount(text);

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                string.IsNullOrWhiteSpace(request.OutputPath) ? [] : [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would {mode} {inputBytes} byte(s) of text.");
        }

        string resultText;
        try
        {
            if (mode == "encode")
            {
                var raw = Encoding.UTF8.GetBytes(text);
                if (urlSafe)
                {
                    resultText = Convert.ToBase64String(raw).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                }
                else
                {
                    var fmt = lineWrap ? Base64FormattingOptions.InsertLineBreaks : Base64FormattingOptions.None;
                    resultText = Convert.ToBase64String(raw, fmt);
                }
            }
            else
            {
                var cleaned = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
                if (urlSafe)
                {
                    cleaned = cleaned.Replace('-', '+').Replace('_', '/');
                    var mod = cleaned.Length % 4;
                    if (mod == 2) cleaned += "==";
                    else if (mod == 3) cleaned += "=";
                    else if (mod == 1) throw new FormatException("Invalid URL-safe Base64 length.");
                }
                var decoded = Convert.FromBase64String(cleaned);
                resultText = Encoding.UTF8.GetString(decoded);
            }
        }
        catch (FormatException ex)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Invalid Base64 input: {ex.Message}");
        }

        var outputPaths = new List<string>();
        long outBytes = 0;
        if (!string.IsNullOrWhiteSpace(request.OutputPath))
        {
            ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
            await File.WriteAllTextAsync(request.OutputPath, resultText, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            outputPaths.Add(request.OutputPath);
            outBytes = new FileInfo(request.OutputPath).Length;
        }

        progress?.Report(new ConversionProgress(1d, "Done"));
        return new ConversionResult(
            true,
            outputPaths,
            inputBytes,
            outBytes,
            Summary: resultText,
            Metadata: new Dictionary<string, string>
            {
                ["mode"] = mode,
                ["urlSafe"] = urlSafe ? "true" : "false",
                ["result"] = resultText
            });
    }
}
