using System.Globalization;
using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools.Images;

public sealed class ImageCompressTool : IConversionTool
{
    public const string ToolId = "img-compress";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Images,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Compress Image to Target MB",
        Description: "Binary-searches encoding quality (and optionally downscales) to fit an image under a target MB limit.",
        CliCommand: "img compress",
        CliAliases: ["compressmyimage"],
        SupportedExtensions: ImageToolHelpers.SupportedInputExtensions,
        Options:
        [
            new ToolOptionDefinition(
                Key: "target-mb",
                Label: "Target size (MB)",
                Description: "Maximum desired file size in MiB.",
                Kind: ToolOptionKind.Double,
                DefaultValue: 1.0,
                MinValue: 0.01,
                MaxValue: 500),
            new ToolOptionDefinition(
                Key: "format",
                Label: "Output format",
                Description: "Keep compatible lossy format (auto) or switch to JPG/WebP/AVIF.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "auto",
                AllowedValues: ["auto", "jpg", "webp", "avif"],
                Choices: ImageToolHelpers.LossyCompressFormatChoices),
            new ToolOptionDefinition(
                Key: "max-edge",
                Label: "Max edge (px)",
                Description: "Optional longest-edge cap before compressing (0 = keep original).",
                Kind: ToolOptionKind.Integer,
                DefaultValue: 0,
                MinValue: 0,
                MaxValue: 16384),
            new ToolOptionDefinition(
                Key: "strip-metadata",
                Label: "Strip metadata",
                Description: "Remove EXIF/GPS/XMP profiles to save bytes and protect privacy.",
                Kind: ToolOptionKind.Boolean,
                DefaultValue: true),
            new ToolOptionDefinition(
                Key: "auto-downscale",
                Label: "Auto-downscale if needed",
                Description: "Scale dimensions down iteratively if minimum quality still exceeds target.",
                Kind: ToolOptionKind.Boolean,
                DefaultValue: true),
            new ToolOptionDefinition(
                Key: "background",
                Label: "Transparency fill",
                Description: "Background color when flattening transparency to JPG.",
                Kind: ToolOptionKind.Color,
                DefaultValue: "#FFFFFF")
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Input image path is required.");
        var targetFormat = options.GetString("format", "auto")!;
        var (_, ext, _) = ResolveTargetFormat(input, targetFormat, sourceHasAlpha: false);
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ext, "_compressed");
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var targetMb = Math.Max(0.01d, request.Options.GetDouble("target-mb", 1.0));
        var targetBytes = Math.Max(1024L, (long)(targetMb * 1024d * 1024d));
        var formatOpt = request.Options.GetString("format", "auto")!;
        var maxEdge = Math.Max(0, request.Options.GetInt("max-edge", 0));
        var stripMeta = request.Options.GetBool("strip-metadata", true);
        var autoDownscale = request.Options.GetBool("auto-downscale", true);
        var bgHex = request.Options.GetString("background", "#FFFFFF")!;

        if (request.DryRun)
        {
            return new ConversionResult(
                Succeeded: true,
                OutputPaths: [request.OutputPath],
                InputBytes: inputBytes,
                OutputBytes: 0,
                Summary: $"Dry run: would compress '{Path.GetFileName(inputPath)}' to <= {targetMb.ToString("0.##", CultureInfo.InvariantCulture)} MB.");
        }

        progress?.Report(new ConversionProgress(0.15, $"Analyzing {Path.GetFileName(inputPath)}..."));

        using var source = ImageToolHelpers.ReadImage(inputPath);
        var (format, _, supportsAlpha) = ResolveTargetFormat(inputPath, formatOpt, source.HasAlpha);
        ImageToolHelpers.FlattenIfOpaqueFormat(source, supportsAlpha, bgHex);

        if (stripMeta)
        {
            source.Strip();
        }

        if (maxEdge > 0 && (source.Width > maxEdge || source.Height > maxEdge))
        {
            source.Resize(new MagickGeometry((uint)maxEdge, (uint)maxEdge) { Greater = true });
        }

        source.Format = format;

        byte[]? bestBytes = null;
        var chosenQuality = 15;
        var targetReached = false;
        var finalWidth = source.Width;
        var finalHeight = source.Height;

        const int minQuality = 15;
        const int maxQuality = 95;
        const uint minEdgePx = 128;

        for (var scalePass = 0; scalePass < 8; scalePass++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // First try binary search on quality 15..95.
            var low = minQuality;
            var high = maxQuality;
            byte[]? passBest = null;
            var passQuality = minQuality;

            while (low <= high)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var mid = (low + high) / 2;
                var candidate = EncodeToBytes(source, format, (uint)mid);

                if (candidate.Length <= targetBytes)
                {
                    passBest = candidate;
                    passQuality = mid;
                    low = mid + 1; // Try higher quality while staying under target.
                }
                else
                {
                    high = mid - 1;
                }
            }

            if (passBest is not null)
            {
                bestBytes = passBest;
                chosenQuality = passQuality;
                finalWidth = source.Width;
                finalHeight = source.Height;
                targetReached = true;
                break;
            }

            // Even minQuality exceeded target: capture smallest attempt so far.
            var floorBytes = EncodeToBytes(source, format, minQuality);
            if (bestBytes is null || floorBytes.Length < bestBytes.Length)
            {
                bestBytes = floorBytes;
                chosenQuality = minQuality;
                finalWidth = source.Width;
                finalHeight = source.Height;
            }

            if (!autoDownscale || Math.Max(source.Width, source.Height) <= minEdgePx)
            {
                break;
            }

            var newW = Math.Max(1u, (uint)Math.Round(source.Width * 0.85));
            var newH = Math.Max(1u, (uint)Math.Round(source.Height * 0.85));
            source.Resize(newW, newH);
            progress?.Report(new ConversionProgress(0.3 + scalePass * 0.08, $"Downscaling to {newW}x{newH}..."));
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
        await File.WriteAllBytesAsync(request.OutputPath, bestBytes!, cancellationToken).ConfigureAwait(false);
        progress?.Report(new ConversionProgress(1d, "Done"));

        return new ConversionResult(
            Succeeded: true,
            OutputPaths: [request.OutputPath],
            InputBytes: inputBytes,
            OutputBytes: bestBytes!.Length,
            Summary: targetReached
                ? $"Compressed '{Path.GetFileName(inputPath)}' to Q{chosenQuality} ({finalWidth}x{finalHeight})."
                : $"Compressed '{Path.GetFileName(inputPath)}' to minimum Q{chosenQuality} ({finalWidth}x{finalHeight}), target not fully reached.",
            Metadata: new Dictionary<string, string>
            {
                ["chosenQuality"] = chosenQuality.ToString(CultureInfo.InvariantCulture),
                ["dimensions"] = $"{finalWidth}x{finalHeight}",
                ["targetReached"] = targetReached ? "true" : "false",
                ["format"] = format.ToString().ToLowerInvariant()
            });
    }

    private static byte[] EncodeToBytes(MagickImage image, MagickFormat format, uint quality)
    {
        using var clone = image.Clone();
        clone.Format = format;
        clone.Quality = quality;
        using var ms = new MemoryStream();
        clone.Write(ms, format);
        return ms.ToArray();
    }

    private static (MagickFormat Format, string Extension, bool SupportsAlpha) ResolveTargetFormat(
        string inputPath,
        string requested,
        bool sourceHasAlpha)
    {
        if (!string.Equals(requested, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return ImageToolHelpers.ResolveFormat(requested);
        }

        var ext = Path.GetExtension(inputPath).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => (MagickFormat.Jpeg, ".jpg", false),
            ".webp" => (MagickFormat.WebP, ".webp", true),
            ".avif" => (MagickFormat.Avif, ".avif", true),
            _ when sourceHasAlpha => (MagickFormat.WebP, ".webp", true),
            _ => (MagickFormat.Jpeg, ".jpg", false)
        };
    }
}
