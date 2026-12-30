using System.Globalization;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class PdfToImagesTool : IConversionTool
{
    public const string ToolId = "pdf-to-images";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.PdfAndDocuments,
        Cardinality: ToolCardinality.OneToMany,
        Title: "PDF to Images",
        Description: "Renders PDF pages to PNG, JPG, or WebP images locally using PDFium.",
        CliCommand: "pdf to-images",
        CliAliases: ["pdftoimages"],
        SupportedExtensions: [".pdf"],
        Options:
        [
            new ToolOptionDefinition("format", "Format", "Output image format.", ToolOptionKind.Enum, "png", ["png", "jpg", "webp"], Choices: ImageToolHelpers.SimpleImageFormatChoices),
            new ToolOptionDefinition("dpi", "DPI", "Rendering resolution.", ToolOptionKind.Integer, 150, MinValue: 72, MaxValue: 600),
            new ToolOptionDefinition("quality", "Quality", "Encoding quality for JPG/WebP (1–100).", ToolOptionKind.Integer, 90, MinValue: 1, MaxValue: 100),
            new ToolOptionDefinition("pages", "Page range", "Optional page range (e.g. 1-3,7). Empty = all.", ToolOptionKind.String, "")
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("PDF file path is required.");
        var folderName = Path.GetFileNameWithoutExtension(input) + "_images";
        return string.IsNullOrWhiteSpace(outputDirectoryOrFile)
            ? Path.Combine(Path.GetDirectoryName(input) ?? Environment.CurrentDirectory, folderName)
            : Path.Combine(Path.GetFullPath(outputDirectoryOrFile), folderName);
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var formatName = request.Options.GetString("format", "png")!;
        var (format, ext, _) = ImageToolHelpers.ResolveFormat(formatName);
        var dpi = Math.Clamp(request.Options.GetInt("dpi", 150), 72, 600);
        var quality = Math.Clamp(request.Options.GetInt("quality", 90), 1, 100);
        var pagesExpr = request.Options.GetString("pages", "");

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would render '{Path.GetFileName(inputPath)}' to {formatName.ToUpperInvariant()} at {dpi} DPI."));
        }

        var pageCount = PdfRasterizer.GetPageCount(inputPath);
        var selected = PdfPageRangeParser.Parse(pagesExpr, pageCount);
        var outDir = Path.GetFullPath(request.OutputPath);
        Directory.CreateDirectory(outDir);
        var stem = Path.GetFileNameWithoutExtension(inputPath);

        var outputs = new List<string>(selected.Count);
        long totalOutBytes = 0;

        for (var i = 0; i < selected.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageNum = selected[i];
            using var image = PdfRasterizer.RenderPageToMagickImage(inputPath, pageNum - 1, dpi);
            image.Format = format;
            image.Quality = (uint)quality;

            var targetPath = Path.Combine(outDir, $"{stem}_page_{pageNum:D3}{ext}");
            image.Write(targetPath);
            outputs.Add(targetPath);
            totalOutBytes += new FileInfo(targetPath).Length;

            progress?.Report(new ConversionProgress((i + 1) / (double)selected.Count, $"Rendered page {pageNum}/{pageCount}"));
        }

        return Task.FromResult(new ConversionResult(
            true,
            outputs,
            inputBytes,
            totalOutBytes,
            $"Rendered {outputs.Count} page(s) to {formatName.ToUpperInvariant()}.",
            Metadata: new Dictionary<string, string>
            {
                ["pageCount"] = outputs.Count.ToString(CultureInfo.InvariantCulture),
                ["dpi"] = dpi.ToString(CultureInfo.InvariantCulture)
            }));
    }
}
