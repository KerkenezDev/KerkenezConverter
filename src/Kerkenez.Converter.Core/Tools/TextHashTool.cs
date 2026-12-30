using System.Security.Cryptography;
using System.Text;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools;

public sealed class TextHashTool : IConversionTool
{
    public const string ToolId = "text-hash";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.NoFileInput,
        Title: "Text Hash / Checksum",
        Description: "Computes SHA-256, SHA-512, or MD5 digest of pasted text (UTF-8).",
        CliCommand: "util text-hash",
        CliAliases: ["texthash"],
        SupportedExtensions: [],
        Options:
        [
            new ToolOptionDefinition(
                Key: "algorithm",
                Label: "Algorithm",
                Description: "Cryptographic hash algorithm.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "sha256",
                AllowedValues: ["sha256", "sha512", "md5"],
                Choices:
                [
                    new("sha256", "SHA-256", Details: "Recommended"),
                    new("sha512", "SHA-512", Details: "512-bit"),
                    new("md5", "MD5", Details: "Legacy checksum")
                ]),
            new ToolOptionDefinition(
                Key: "uppercase",
                Label: "Uppercase hex",
                Description: "Format digest using uppercase hexadecimal characters.",
                Kind: ToolOptionKind.Boolean,
                DefaultValue: false)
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

        if (Directory.Exists(outputDirectoryOrFile) ||
            outputDirectoryOrFile.EndsWith(Path.DirectorySeparatorChar) ||
            outputDirectoryOrFile.EndsWith(Path.AltDirectorySeparatorChar))
        {
            var algo = options.GetString("algorithm", "sha256")!.ToLowerInvariant();
            return Path.Combine(outputDirectoryOrFile, $"text.{algo}.txt");
        }

        return Path.GetFullPath(outputDirectoryOrFile);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var text = request.TextInput ?? string.Empty;
        var inputBytes = Encoding.UTF8.GetBytes(text);
        var algo = request.Options.GetString("algorithm", "sha256")!.ToLowerInvariant();
        var uppercase = request.Options.GetBool("uppercase", false);

        var hashBytes = algo switch
        {
            "sha512" => SHA512.HashData(inputBytes),
            "md5" => MD5.HashData(inputBytes),
            _ => SHA256.HashData(inputBytes)
        };

        var digest = Convert.ToHexString(hashBytes);
        if (!uppercase)
        {
            digest = digest.ToLowerInvariant();
        }

        var outputPaths = new List<string>();
        long outputBytes = 0;

        if (!request.DryRun && !string.IsNullOrWhiteSpace(request.OutputPath))
        {
            var parentDir = Path.GetDirectoryName(request.OutputPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            await File.WriteAllTextAsync(request.OutputPath, digest, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            outputPaths.Add(request.OutputPath);
            outputBytes = new FileInfo(request.OutputPath).Length;
        }

        progress?.Report(new ConversionProgress(1d, $"{algo.ToUpperInvariant()} computed"));

        return new ConversionResult(
            Succeeded: true,
            OutputPaths: outputPaths,
            InputBytes: inputBytes.Length,
            OutputBytes: outputBytes,
            Summary: $"{algo.ToUpperInvariant()}: {digest}",
            Metadata: new Dictionary<string, string>
            {
                ["algorithm"] = algo,
                ["digest"] = digest
            });
    }
}
