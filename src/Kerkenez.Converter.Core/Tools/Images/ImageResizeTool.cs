using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools.Images;

public sealed class ImageResizeTool : IConversionTool
{
    public const string ToolId = "img-resize";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Images,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Batch Resize & Crop",
        Description: "Resizes images by max edge, dimensions, or percentage, or center-crops to aspect ratio presets.",
        CliCommand: "img resize",
        CliAliases: ["resizeimage"],
        SupportedExtensions: ImageToolHelpers.SupportedInputExtensions,
        Options:
        [
            new ToolOptionDefinition(
                Key: "mode",
                Label: "Resize mode",
                Description: "How target dimensions are calculated.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "max-edge",
                AllowedValues: ["max-edge", "dimensions", "percent", "crop-aspect"],
                Choices:
                [
                    new("max-edge", "Max Edge", Details: "Fit longest side"),
                    new("dimensions", "Exact Dimensions", Details: "Width × Height"),
                    new("percent", "Percentage", Details: "Scale ratio"),
                    new("crop-aspect", "Crop to Aspect", Details: "Center crop")
                ]),
            new ToolOptionDefinition(
                Key: "width",
                Label: "Width / Max edge (px)",
                Description: "Target width (or longest edge in max-edge mode).",
                Kind: ToolOptionKind.Integer,
                DefaultValue: 1920,
                MinValue: 0,
                MaxValue: 32768,
                VisibleWhenOptionKey: "mode",
                VisibleWhenOptionValue: "max-edge|dimensions"),
            new ToolOptionDefinition(
                Key: "height",
                Label: "Height (px)",
                Description: "Target height for dimensions mode (0 = auto).",
                Kind: ToolOptionKind.Integer,
                DefaultValue: 1080,
                MinValue: 0,
                MaxValue: 32768,
                VisibleWhenOptionKey: "mode",
                VisibleWhenOptionValue: "dimensions"),
            new ToolOptionDefinition(
                Key: "percent",
                Label: "Scale (%)",
                Description: "Percentage scale for percent mode.",
                Kind: ToolOptionKind.Double,
                DefaultValue: 50.0,
                MinValue: 1,
                MaxValue: 1000,
                VisibleWhenOptionKey: "mode",
                VisibleWhenOptionValue: "percent"),
            new ToolOptionDefinition(
                Key: "aspect",
                Label: "Aspect ratio",
                Description: "Target center-crop aspect ratio for crop-aspect mode.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "16:9",
                AllowedValues: ["1:1", "4:3", "3:2", "16:9", "9:16", "4:5"],
                Choices:
                [
                    new("1:1", "1:1", Details: "Square"),
                    new("4:3", "4:3", Details: "Classic"),
                    new("3:2", "3:2", Details: "DSLR photo"),
                    new("16:9", "16:9", Details: "Widescreen"),
                    new("9:16", "9:16", Details: "Vertical / Story"),
                    new("4:5", "4:5", Details: "Portrait post")
                ],
                VisibleWhenOptionKey: "mode",
                VisibleWhenOptionValue: "crop-aspect"),
            new ToolOptionDefinition(
                Key: "upscale",
                Label: "Allow upscaling",
                Description: "Allow enlarging images smaller than the target size.",
                Kind: ToolOptionKind.Boolean,
                DefaultValue: false),
            new ToolOptionDefinition(
                Key: "quality",
                Label: "Quality",
                Description: "Encoding quality for lossy output formats (1–100).",
                Kind: ToolOptionKind.Integer,
                DefaultValue: 90,
                MinValue: 1,
                MaxValue: 100)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Input image path is required.");
        var ext = Path.GetExtension(input);
        if (string.Equals(ext, ".svg", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(ext))
        {
            ext = ".png";
        }

        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ext, "_resized");
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var mode = request.Options.GetString("mode", "max-edge")!.ToLowerInvariant();
        var width = Math.Max(0, request.Options.GetInt("width", 1920));
        var height = Math.Max(0, request.Options.GetInt("height", 1080));
        var percent = Math.Clamp(request.Options.GetDouble("percent", 50.0), 1d, 1000d);
        var aspect = request.Options.GetString("aspect", "16:9")!;
        var upscale = request.Options.GetBool("upscale", false);
        var quality = Math.Clamp(request.Options.GetInt("quality", 90), 1, 100);

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                Succeeded: true,
                OutputPaths: [request.OutputPath],
                InputBytes: inputBytes,
                OutputBytes: 0,
                Summary: $"Dry run: would resize '{Path.GetFileName(inputPath)}' using mode '{mode}'."));
        }

        progress?.Report(new ConversionProgress(0.25, $"Resizing {Path.GetFileName(inputPath)}..."));
        using var image = ImageToolHelpers.ReadImage(inputPath);

        switch (mode)
        {
            case "max-edge":
                if (width > 0)
                {
                    var geo = new MagickGeometry((uint)width, (uint)width) { Greater = !upscale };
                    image.Resize(geo);
                }
                break;

            case "dimensions":
                if (width > 0 || height > 0)
                {
                    var geo = new MagickGeometry((uint)width, (uint)height) { Greater = !upscale };
                    image.Resize(geo);
                }
                break;

            case "percent":
                image.Resize(new Percentage(percent));
                break;

            case "crop-aspect":
                var (rw, rh) = ParseAspect(aspect);
                var targetRatio = rw / rh;
                var currentRatio = image.Width / (double)image.Height;

                uint cropW = image.Width;
                uint cropH = image.Height;
                if (currentRatio > targetRatio)
                {
                    cropW = Math.Max(1u, (uint)Math.Round(image.Height * targetRatio));
                }
                else if (currentRatio < targetRatio)
                {
                    cropH = Math.Max(1u, (uint)Math.Round(image.Width / targetRatio));
                }

                image.Crop(cropW, cropH, Gravity.Center);
                image.ResetPage();
                break;
        }

        image.Quality = (uint)quality;
        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
        image.Write(request.OutputPath);
        var outputBytes = new FileInfo(request.OutputPath).Length;
        progress?.Report(new ConversionProgress(1d, "Done"));

        return Task.FromResult(new ConversionResult(
            Succeeded: true,
            OutputPaths: [request.OutputPath],
            InputBytes: inputBytes,
            OutputBytes: outputBytes,
            Summary: $"Resized '{Path.GetFileName(inputPath)}' -> {image.Width}x{image.Height}.",
            Metadata: new Dictionary<string, string>
            {
                ["mode"] = mode,
                ["dimensions"] = $"{image.Width}x{image.Height}"
            }));
    }

    private static (double W, double H) ParseAspect(string aspect) =>
        aspect switch
        {
            "1:1" => (1, 1),
            "4:3" => (4, 3),
            "3:2" => (3, 2),
            "9:16" => (9, 16),
            "4:5" => (4, 5),
            _ => (16, 9)
        };
}
