using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools.Images;

public sealed class ImageFormatTool : IConversionTool
{
    public const string ToolId = "img-format";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Images,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Image Format Converter",
        Description: "Converts images across PNG, JPG, WebP, AVIF, HEIC, BMP, TIFF, GIF, and rasterizes SVG files.",
        CliCommand: "img format",
        CliAliases: ["changeimageformat"],
        SupportedExtensions: ImageToolHelpers.SupportedInputExtensions,
        Options:
        [
            new ToolOptionDefinition(
                Key: "format",
                Label: "Target format",
                Description: "Output image format.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "webp",
                AllowedValues: ImageToolHelpers.OutputFormatValues,
                Choices: ImageToolHelpers.OutputFormatChoices),
            new ToolOptionDefinition(
                Key: "quality",
                Label: "Quality",
                Description: "Lossy encoding quality (1–100).",
                Kind: ToolOptionKind.Integer,
                DefaultValue: 85,
                MinValue: 1,
                MaxValue: 100),
            new ToolOptionDefinition(
                Key: "background",
                Label: "Transparency fill",
                Description: "Background color when converting transparent images to JPG/BMP.",
                Kind: ToolOptionKind.Color,
                DefaultValue: "#FFFFFF"),
            new ToolOptionDefinition(
                Key: "svg-dpi",
                Label: "SVG DPI",
                Description: "Rasterization density when reading SVG vector inputs.",
                Kind: ToolOptionKind.Integer,
                DefaultValue: 192,
                MinValue: 36,
                MaxValue: 1200),
            new ToolOptionDefinition(
                Key: "strip-metadata",
                Label: "Strip metadata",
                Description: "Remove EXIF, GPS, IPTC, and XMP metadata from the output.",
                Kind: ToolOptionKind.Boolean,
                DefaultValue: false)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Input image path is required.");
        var (_, ext, _) = ImageToolHelpers.ResolveFormat(options.GetString("format", "webp")!);
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ext);
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var formatName = request.Options.GetString("format", "webp")!;
        var (format, _, supportsAlpha) = ImageToolHelpers.ResolveFormat(formatName);
        var quality = Math.Clamp(request.Options.GetInt("quality", 85), 1, 100);
        var bgHex = request.Options.GetString("background", "#FFFFFF")!;
        var svgDpi = request.Options.GetInt("svg-dpi", 192);
        var stripMeta = request.Options.GetBool("strip-metadata", false);

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                Succeeded: true,
                OutputPaths: [request.OutputPath],
                InputBytes: inputBytes,
                OutputBytes: 0,
                Summary: $"Dry run: would convert '{Path.GetFileName(inputPath)}' -> {formatName.ToUpperInvariant()} ('{Path.GetFileName(request.OutputPath)}')."));
        }

        progress?.Report(new ConversionProgress(0.2, $"Loading {Path.GetFileName(inputPath)}..."));

        using var image = ImageToolHelpers.ReadImage(inputPath, svgDpi);
        ImageToolHelpers.FlattenIfOpaqueFormat(image, supportsAlpha, bgHex);
        if (stripMeta)
        {
            image.Strip();
        }

        image.Format = format;
        image.Quality = (uint)quality;

        cancellationToken.ThrowIfCancellationRequested();
        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
        progress?.Report(new ConversionProgress(0.7, $"Writing {Path.GetFileName(request.OutputPath)}..."));

        image.Write(request.OutputPath);
        var outputBytes = new FileInfo(request.OutputPath).Length;
        progress?.Report(new ConversionProgress(1d, "Done"));

        return Task.FromResult(new ConversionResult(
            Succeeded: true,
            OutputPaths: [request.OutputPath],
            InputBytes: inputBytes,
            OutputBytes: outputBytes,
            Summary: $"Converted '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}'.",
            Metadata: new Dictionary<string, string>
            {
                ["format"] = formatName.ToLowerInvariant(),
                ["dimensions"] = $"{image.Width}x{image.Height}"
            }));
    }
}
