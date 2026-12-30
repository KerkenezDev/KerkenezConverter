using System.Globalization;
using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools.Images;

public sealed class ImageStitchTool : IConversionTool
{
    public const string ToolId = "img-stitch";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Images,
        Cardinality: ToolCardinality.ManyToOne,
        Title: "Image Stitch",
        Description: "Combines multiple screenshots or images vertically or horizontally into a single image.",
        CliCommand: "img stitch",
        CliAliases: ["stitchimages"],
        SupportedExtensions: ImageToolHelpers.SupportedInputExtensions,
        Options:
        [
            new ToolOptionDefinition(
                Key: "direction",
                Label: "Direction",
                Description: "Stack images vertically or place side-by-side horizontally.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "vertical",
                AllowedValues: ["vertical", "horizontal"],
                Choices:
                [
                    new("vertical", "Vertical", Details: "Top to bottom"),
                    new("horizontal", "Horizontal", Details: "Left to right")
                ]),
            new ToolOptionDefinition(
                Key: "gap",
                Label: "Gap (px)",
                Description: "Spacing between stitched images.",
                Kind: ToolOptionKind.Integer,
                DefaultValue: 0,
                MinValue: 0,
                MaxValue: 500),
            new ToolOptionDefinition(
                Key: "background",
                Label: "Background color",
                Description: "Canvas and gap fill color.",
                Kind: ToolOptionKind.Color,
                DefaultValue: "#FFFFFF"),
            new ToolOptionDefinition(
                Key: "align",
                Label: "Alignment",
                Description: "How smaller images align along the cross axis.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "center",
                AllowedValues: ["center", "start", "end", "stretch"],
                Choices:
                [
                    new("center", "Center"),
                    new("start", "Start", Details: "Left / Top"),
                    new("end", "End", Details: "Right / Bottom"),
                    new("stretch", "Stretch", Details: "Match size")
                ]),
            new ToolOptionDefinition(
                Key: "format",
                Label: "Output format",
                Description: "Format of the stitched image.",
                Kind: ToolOptionKind.Enum,
                DefaultValue: "png",
                AllowedValues: ["png", "jpg", "webp"],
                Choices: ImageToolHelpers.SimpleImageFormatChoices),
            new ToolOptionDefinition(
                Key: "quality",
                Label: "Quality",
                Description: "Encoding quality for JPG/WebP output (1–100).",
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
        var first = inputPaths.FirstOrDefault() ?? throw new ArgumentException("At least one image path is required.");
        var (_, ext, _) = ImageToolHelpers.ResolveFormat(options.GetString("format", "png")!);
        var fileName = $"stitched{ext}";

        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            var dir = Path.GetDirectoryName(first) ?? Environment.CurrentDirectory;
            return Path.Combine(dir, fileName);
        }

        if (Directory.Exists(outputDirectoryOrFile) ||
            outputDirectoryOrFile.EndsWith(Path.DirectorySeparatorChar) ||
            outputDirectoryOrFile.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return Path.Combine(Path.GetFullPath(outputDirectoryOrFile), fileName);
        }

        return Path.GetFullPath(outputDirectoryOrFile);
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var totalInputBytes = request.InputPaths.Sum(p => File.Exists(p) ? new FileInfo(p).Length : 0L);
        var direction = request.Options.GetString("direction", "vertical")!.ToLowerInvariant();
        var isVertical = direction == "vertical";
        var gap = (uint)Math.Max(0, request.Options.GetInt("gap", 0));
        var bgHex = request.Options.GetString("background", "#FFFFFF")!;
        var align = request.Options.GetString("align", "center")!.ToLowerInvariant();
        var formatName = request.Options.GetString("format", "png")!;
        var (format, _, supportsAlpha) = ImageToolHelpers.ResolveFormat(formatName);
        var quality = Math.Clamp(request.Options.GetInt("quality", 90), 1, 100);

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                Succeeded: true,
                OutputPaths: [request.OutputPath],
                InputBytes: totalInputBytes,
                OutputBytes: 0,
                Summary: $"Dry run: would stitch {request.InputPaths.Count} image(s) ({direction}) -> '{Path.GetFileName(request.OutputPath)}'."));
        }

        var frames = new List<MagickImage>(request.InputPaths.Count);
        try
        {
            foreach (var path in request.InputPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                frames.Add(ImageToolHelpers.ReadImage(path));
            }

            if (align == "stretch")
            {
                var maxCross = isVertical
                    ? frames.Max(f => f.Width)
                    : frames.Max(f => f.Height);

                foreach (var frame in frames)
                {
                    if (isVertical && frame.Width != maxCross)
                    {
                        var newH = Math.Max(1u, (uint)Math.Round(frame.Height * (maxCross / (double)frame.Width)));
                        frame.Resize(maxCross, newH);
                    }
                    else if (!isVertical && frame.Height != maxCross)
                    {
                        var newW = Math.Max(1u, (uint)Math.Round(frame.Width * (maxCross / (double)frame.Height)));
                        frame.Resize(newW, maxCross);
                    }
                }
            }

            var totalGaps = frames.Count > 1 ? gap * (uint)(frames.Count - 1) : 0u;
            var canvasW = isVertical
                ? frames.Max(f => f.Width)
                : (uint)frames.Sum(f => (long)f.Width) + totalGaps;
            var canvasH = isVertical
                ? (uint)frames.Sum(f => (long)f.Height) + totalGaps
                : frames.Max(f => f.Height);

            using var canvas = new MagickImage(ImageToolHelpers.ParseColor(bgHex), canvasW, canvasH);

            int cursor = 0;
            for (var i = 0; i < frames.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var f = frames[i];

                int x;
                int y;
                if (isVertical)
                {
                    y = cursor;
                    x = align switch
                    {
                        "start" or "stretch" => 0,
                        "end" => (int)(canvasW - f.Width),
                        _ => (int)((canvasW - f.Width) / 2)
                    };
                    cursor += (int)(f.Height + gap);
                }
                else
                {
                    x = cursor;
                    y = align switch
                    {
                        "start" or "stretch" => 0,
                        "end" => (int)(canvasH - f.Height),
                        _ => (int)((canvasH - f.Height) / 2)
                    };
                    cursor += (int)(f.Width + gap);
                }

                canvas.Composite(f, x, y, CompositeOperator.Over);
                progress?.Report(new ConversionProgress((i + 1) / (double)frames.Count, $"Composited {i + 1}/{frames.Count}"));
            }

            ImageToolHelpers.FlattenIfOpaqueFormat(canvas, supportsAlpha, bgHex);
            canvas.Format = format;
            canvas.Quality = (uint)quality;

            ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
            canvas.Write(request.OutputPath);
            var outputBytes = new FileInfo(request.OutputPath).Length;

            return Task.FromResult(new ConversionResult(
                Succeeded: true,
                OutputPaths: [request.OutputPath],
                InputBytes: totalInputBytes,
                OutputBytes: outputBytes,
                Summary: $"Stitched {frames.Count} image(s) -> {canvas.Width}x{canvas.Height}.",
                Metadata: new Dictionary<string, string>
                {
                    ["frameCount"] = frames.Count.ToString(CultureInfo.InvariantCulture),
                    ["dimensions"] = $"{canvas.Width}x{canvas.Height}",
                    ["direction"] = direction
                }));
        }
        finally
        {
            foreach (var f in frames) f.Dispose();
        }
    }
}
