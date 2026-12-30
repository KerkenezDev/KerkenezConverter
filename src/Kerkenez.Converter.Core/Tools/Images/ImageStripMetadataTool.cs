using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools.Images;

public sealed class ImageStripMetadataTool : IConversionTool
{
    public const string ToolId = "img-strip-meta";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Images,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Strip Metadata (EXIF / GPS)",
        Description: "Removes EXIF, GPS location, IPTC, XMP, and comment metadata while preserving pixel orientation.",
        CliCommand: "img strip-meta",
        CliAliases: ["stripexif"],
        SupportedExtensions: ImageToolHelpers.SupportedInputExtensions,
        Options:
        [
            new ToolOptionDefinition(
                Key: "preserve-icc",
                Label: "Preserve ICC color profile",
                Description: "Keep embedded color profile for accurate colors after stripping metadata.",
                Kind: ToolOptionKind.Boolean,
                DefaultValue: true),
            new ToolOptionDefinition(
                Key: "quality",
                Label: "Quality",
                Description: "Encoding quality for lossy output formats (1–100).",
                Kind: ToolOptionKind.Integer,
                DefaultValue: 95,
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
        if (string.IsNullOrEmpty(ext)) ext = ".png";
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ext, "_clean");
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var preserveIcc = request.Options.GetBool("preserve-icc", true);
        var quality = Math.Clamp(request.Options.GetInt("quality", 95), 1, 100);

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                Succeeded: true,
                OutputPaths: [request.OutputPath],
                InputBytes: inputBytes,
                OutputBytes: 0,
                Summary: $"Dry run: would strip metadata from '{Path.GetFileName(inputPath)}'."));
        }

        progress?.Report(new ConversionProgress(0.3, $"Sanitizing {Path.GetFileName(inputPath)}..."));
        using var image = ImageToolHelpers.ReadImage(inputPath); // AutoOrient runs before stripping!

        var profileNames = image.ProfileNames.ToArray();
        var iccBytes = preserveIcc ? image.GetColorProfile()?.ToByteArray() : null;

        image.Strip();

        if (iccBytes is { Length: > 0 })
        {
            image.SetProfile(new ColorProfile(iccBytes));
        }

        var removed = preserveIcc
            ? profileNames.Where(p => !string.Equals(p, "icc", StringComparison.OrdinalIgnoreCase)).ToArray()
            : profileNames;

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
            Summary: removed.Length > 0
                ? $"Stripped {string.Join(", ", removed)} from '{Path.GetFileName(inputPath)}'."
                : $"Saved sanitized copy of '{Path.GetFileName(inputPath)}'.",
            Metadata: new Dictionary<string, string>
            {
                ["removedProfiles"] = string.Join(",", removed),
                ["dimensions"] = $"{image.Width}x{image.Height}"
            }));
    }
}
