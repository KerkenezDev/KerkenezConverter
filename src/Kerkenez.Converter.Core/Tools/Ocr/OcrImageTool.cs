using System.Globalization;
using System.Text;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Ocr;

public sealed class OcrImageTool(IWindowsOcrService ocrService) : IConversionTool
{
    public const string ToolId = "ocr-image";
    private readonly IWindowsOcrService _ocr = ocrService ?? throw new ArgumentNullException(nameof(ocrService));

    public OcrImageTool() : this(new WinRtWindowsOcrService())
    {
    }

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.OcrAndAi,
        Cardinality: ToolCardinality.OneToOne,
        Title: "OCR Image to Text",
        Description: "Extracts text from images or screenshots locally using native Windows OCR (zero tessdata setup).",
        CliCommand: "ocr image",
        CliAliases: ["ocrimg"],
        SupportedExtensions: ImageToolHelpers.SupportedInputExtensions,
        Options:
        [
            new ToolOptionDefinition("language", "Language tag", "Optional BCP-47 language tag (e.g. en-US, tr-TR). Empty = auto.", ToolOptionKind.String, ""),
            new ToolOptionDefinition("format", "Output format", "Export recognized text as plain text or Markdown.", ToolOptionKind.Enum, "txt", ["txt", "md"], Choices:
            [
                new("txt", "Plain Text", Details: ".txt"),
                new("md", "Markdown", Details: ".md")
            ])
        ],
        RequiredDependencies: ["Windows OCR"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Input image path is required.");
        var ext = string.Equals(options.GetString("format", "txt"), "md", StringComparison.OrdinalIgnoreCase)
            ? ".md"
            : ".txt";
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ext);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var language = request.Options.GetString("language", "");
        var format = request.Options.GetString("format", "txt")!.ToLowerInvariant();

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would OCR '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}'.");
        }

        progress?.Report(new ConversionProgress(0.25, "Running Windows OCR..."));
        using var image = ImageToolHelpers.ReadImage(inputPath);
        var ocr = await _ocr.RecognizeAsync(image, language, cancellationToken).ConfigureAwait(false);

        var outputContent = format == "md"
            ? $"# OCR: {Path.GetFileName(inputPath)}{Environment.NewLine}{Environment.NewLine}{ocr.FullText}{Environment.NewLine}"
            : ocr.FullText;

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
        await File.WriteAllTextAsync(request.OutputPath, outputContent, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        var outputBytes = new FileInfo(request.OutputPath).Length;
        var wordCount = ocr.Lines.Sum(l => l.Words.Count);

        progress?.Report(new ConversionProgress(1d, "Done"));

        return new ConversionResult(
            true,
            [request.OutputPath],
            inputBytes,
            outputBytes,
            $"Recognized {ocr.Lines.Count} line(s), {wordCount} word(s) ({ocr.LanguageTag}).",
            Metadata: new Dictionary<string, string>
            {
                ["language"] = ocr.LanguageTag,
                ["lineCount"] = ocr.Lines.Count.ToString(CultureInfo.InvariantCulture),
                ["wordCount"] = wordCount.ToString(CultureInfo.InvariantCulture),
                ["text"] = ocr.FullText
            });
    }
}
