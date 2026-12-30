using System.Globalization;
using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class ImageToPdfTool : IConversionTool
{
    public const string ToolId = "pdf-from-images";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.PdfAndDocuments,
        Cardinality: ToolCardinality.ManyToOne,
        Title: "Image to PDF",
        Description: "Combines ordered images into a single PDF with configurable page size, orientation, margins, and quality.",
        CliCommand: "pdf from-images",
        CliAliases: ["imagetopdf"],
        SupportedExtensions: ImageToolHelpers.SupportedInputExtensions,
        Options:
        [
            new ToolOptionDefinition("page-size", "Page size", "Target PDF page size.", ToolOptionKind.Enum, "fit", ["fit", "a4", "letter"], Choices:
            [
                new("fit", "Fit to Image", Details: "Exact aspect"),
                new("a4", "A4", Details: "210 × 297 mm"),
                new("letter", "Letter", Details: "8.5 × 11 in")
            ]),
            new ToolOptionDefinition("orientation", "Orientation", "Page orientation for fixed page sizes.", ToolOptionKind.Enum, "auto", ["auto", "portrait", "landscape"], Choices:
            [
                new("auto", "Auto", Details: "Match image"),
                new("portrait", "Portrait", Details: "Tall"),
                new("landscape", "Landscape", Details: "Wide")
            ], VisibleWhenOptionKey: "page-size", VisibleWhenOptionValue: "a4|letter"),
            new ToolOptionDefinition("margin-mm", "Margin (mm)", "Uniform page margin in millimeters.", ToolOptionKind.Integer, 0, MinValue: 0, MaxValue: 50),
            new ToolOptionDefinition("background", "Background fill", "Fill color behind transparent images.", ToolOptionKind.Color, "#FFFFFF"),
            new ToolOptionDefinition("quality", "JPEG quality", "Image quality (100 uses lossless PNG embedding).", ToolOptionKind.Integer, 88, MinValue: 1, MaxValue: 100),
            new ToolOptionDefinition("dpi", "DPI", "Reference DPI when page-size is set to fit.", ToolOptionKind.Integer, 150, MinValue: 72, MaxValue: 600)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var first = inputPaths.FirstOrDefault() ?? throw new ArgumentException("At least one image path is required.");
        var name = inputPaths.Count == 1 ? Path.GetFileNameWithoutExtension(first) + ".pdf" : "images.pdf";
        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            return Path.Combine(Path.GetDirectoryName(first) ?? Environment.CurrentDirectory, name);
        }

        var trimmed = outputDirectoryOrFile.Trim();
        if (Directory.Exists(trimmed) || trimmed.EndsWith('\\') || trimmed.EndsWith('/') || !Path.HasExtension(trimmed))
        {
            return Path.Combine(Path.GetFullPath(trimmed), name);
        }

        return Path.GetFullPath(trimmed);
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var totalInputBytes = request.InputPaths.Sum(p => File.Exists(p) ? new FileInfo(p).Length : 0L);

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                totalInputBytes,
                0,
                $"Dry run: would combine {request.InputPaths.Count} image(s) -> '{Path.GetFileName(request.OutputPath)}'."));
        }

        var pageSize = request.Options.GetString("page-size", "fit")!.ToLowerInvariant();
        var orientation = request.Options.GetString("orientation", "auto")!.ToLowerInvariant();
        var marginPt = request.Options.GetInt("margin-mm", 0) * 72.0 / 25.4;
        var bgHex = request.Options.GetString("background", "#FFFFFF")!;
        var quality = Math.Clamp(request.Options.GetInt("quality", 88), 1, 100);
        var dpi = Math.Clamp(request.Options.GetInt("dpi", 150), 72, 600);

        using var document = new PdfDocument();

        for (var i = 0; i < request.InputPaths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var magick = ImageToolHelpers.ReadImage(request.InputPaths[i], dpi);
            ImageToolHelpers.FlattenIfOpaqueFormat(magick, targetSupportsAlpha: false, bgHex);

            byte[] imgBytes;
            if (quality >= 100)
            {
                imgBytes = magick.ToByteArray(MagickFormat.Png);
            }
            else
            {
                magick.Format = MagickFormat.Jpeg;
                magick.Quality = (uint)quality;
                imgBytes = magick.ToByteArray(MagickFormat.Jpeg);
            }

            var page = document.AddPage();
            var imgWpt = magick.Width * 72.0 / dpi;
            var imgHpt = magick.Height * 72.0 / dpi;

            double pageW;
            double pageH;
            if (pageSize == "a4")
            {
                pageW = 595.28;
                pageH = 841.89;
            }
            else if (pageSize == "letter")
            {
                pageW = 612.0;
                pageH = 792.0;
            }
            else
            {
                pageW = imgWpt + marginPt * 2;
                pageH = imgHpt + marginPt * 2;
            }

            if (pageSize != "fit")
            {
                var makeLandscape = orientation == "landscape" ||
                    (orientation == "auto" && magick.Width > magick.Height);
                if (makeLandscape && pageH > pageW)
                {
                    (pageW, pageH) = (pageH, pageW);
                }
                else if (orientation == "portrait" && pageW > pageH)
                {
                    (pageW, pageH) = (pageH, pageW);
                }
            }

            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);

            var availW = Math.Max(1.0, pageW - marginPt * 2);
            var availH = Math.Max(1.0, pageH - marginPt * 2);
            var scale = Math.Min(availW / imgWpt, availH / imgHpt);
            var drawW = imgWpt * scale;
            var drawH = imgHpt * scale;
            var x = marginPt + (availW - drawW) / 2.0;
            var y = marginPt + (availH - drawH) / 2.0;

            using var imgStream = new MemoryStream(imgBytes);
            using var xImg = XImage.FromStream(imgStream);
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawImage(xImg, x, y, drawW, drawH);

            progress?.Report(new ConversionProgress(
                (i + 1) / (double)request.InputPaths.Count,
                $"Added page {i + 1}/{request.InputPaths.Count}"));
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
        var pageCount = document.PageCount;
        document.Save(request.OutputPath);
        var outputBytes = new FileInfo(request.OutputPath).Length;

        return Task.FromResult(new ConversionResult(
            true,
            [request.OutputPath],
            totalInputBytes,
            outputBytes,
            $"Created PDF with {pageCount} page(s) -> '{Path.GetFileName(request.OutputPath)}'.",
            Metadata: new Dictionary<string, string>
            {
                ["pageCount"] = pageCount.ToString(CultureInfo.InvariantCulture)
            }));
    }
}
