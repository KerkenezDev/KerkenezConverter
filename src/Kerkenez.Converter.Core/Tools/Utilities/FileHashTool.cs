using System.Security.Cryptography;
using System.Text;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Utilities;

public sealed class FileHashTool : IConversionTool
{
    public const string ToolId = "file-hash";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.OneToOne,
        Title: "File Hash / Checksum",
        Description: "Computes streaming SHA-256, SHA-512, SHA-1, or MD5 file digests with optional expected-hash verification.",
        CliCommand: "util file-hash",
        CliAliases: ["filehash"],
        SupportedExtensions: [],
        Options:
        [
            new ToolOptionDefinition("algorithm", "Algorithm", "Cryptographic hash algorithm.", ToolOptionKind.Enum, "sha256", ["sha256", "sha512", "sha1", "md5"], Choices:
            [
                new("sha256", "SHA-256", Details: "Recommended"),
                new("sha512", "SHA-512", Details: "512-bit"),
                new("sha1", "SHA-1", Details: "Legacy"),
                new("md5", "MD5", Details: "Legacy checksum")
            ]),
            new ToolOptionDefinition("uppercase", "Uppercase hex", "Format digest using uppercase hex characters.", ToolOptionKind.Boolean, false),
            new ToolOptionDefinition("expected", "Expected hash", "Optional expected hex digest to verify against.", ToolOptionKind.String),
            new ToolOptionDefinition("write-file", "Write checksum file", "Write '<digest>  <filename>' to the output path.", ToolOptionKind.Boolean, false)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Input file path is required.");
        var algo = options.GetString("algorithm", "sha256")!.ToLowerInvariant();
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, "." + algo);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var algo = request.Options.GetString("algorithm", "sha256")!.ToLowerInvariant();
        var uppercase = request.Options.GetBool("uppercase", false);
        var expected = request.Options.GetString("expected");
        var writeFile = request.Options.GetBool("write-file", false);

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                writeFile ? [request.OutputPath] : [],
                inputBytes,
                0,
                $"Dry run: would compute {algo.ToUpperInvariant()} for '{Path.GetFileName(inputPath)}'.");
        }

        progress?.Report(new ConversionProgress(0.2, $"Hashing {Path.GetFileName(inputPath)} ({algo.ToUpperInvariant()})..."));

        byte[] hashBytes;
        await using (var fs = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
        {
            hashBytes = algo switch
            {
                "sha512" => await SHA512.HashDataAsync(fs, cancellationToken).ConfigureAwait(false),
                "sha1" => await SHA1.HashDataAsync(fs, cancellationToken).ConfigureAwait(false),
                "md5" => await MD5.HashDataAsync(fs, cancellationToken).ConfigureAwait(false),
                _ => await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false)
            };
        }

        var digest = Convert.ToHexString(hashBytes);
        if (!uppercase) digest = digest.ToLowerInvariant();

        var metadata = new Dictionary<string, string>
        {
            ["algorithm"] = algo,
            ["digest"] = digest
        };

        var succeeded = true;
        string? errorMessage = null;
        if (!string.IsNullOrWhiteSpace(expected))
        {
            var normalizedExpected = expected.Trim();
            var matched = string.Equals(digest, normalizedExpected, StringComparison.OrdinalIgnoreCase);
            metadata["verified"] = matched ? "true" : "false";
            metadata["expected"] = normalizedExpected;
            if (!matched)
            {
                succeeded = false;
                errorMessage = $"Hash mismatch for '{Path.GetFileName(inputPath)}': expected {normalizedExpected}, got {digest}.";
            }
        }

        var outputPaths = new List<string>();
        long outBytes = 0;
        if (writeFile && !string.IsNullOrWhiteSpace(request.OutputPath))
        {
            ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
            var line = $"{digest}  {Path.GetFileName(inputPath)}\n";
            await File.WriteAllTextAsync(request.OutputPath, line, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            outputPaths.Add(request.OutputPath);
            outBytes = new FileInfo(request.OutputPath).Length;
        }

        progress?.Report(new ConversionProgress(1d, "Done"));
        return new ConversionResult(
            succeeded,
            outputPaths,
            inputBytes,
            outBytes,
            Summary: succeeded
                ? $"{algo.ToUpperInvariant()}({Path.GetFileName(inputPath)}) = {digest}" + (metadata.ContainsKey("verified") ? " [VERIFIED]" : string.Empty)
                : null,
            ErrorMessage: errorMessage,
            Metadata: metadata);
    }
}
