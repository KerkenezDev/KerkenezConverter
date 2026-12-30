using System.Globalization;
using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class PdfWatermarkTool : IConversionTool
{
    public const string ToolId = "pdf-watermark";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.PdfAndDocuments,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Watermark & Page Numbers",
        Description: "Overlays diagonal translucent text watermarks and/or formatted page numbers onto a PDF.",
        CliCommand: "pdf watermark",
        CliAliases: ["watermarkpdf"],
        SupportedExtensions: [".pdf"],
        Options:
        [
            new ToolOptionDefinition("text", "Watermark text", "Text to stamp across every page (optional if page numbers enabled).", ToolOptionKind.String, ""),
            new ToolOptionDefinition("color", "Color", "Watermark text hex color.", ToolOptionKind.Color, "#64748B"),
            new ToolOptionDefinition("opacity", "Opacity", "Watermark opacity (0.05–1.0).", ToolOptionKind.Double, 0.25, MinValue: 0.05, MaxValue: 1.0),
            new ToolOptionDefinition("font-size", "Font size", "Watermark font size in points.", ToolOptionKind.Integer, 48, MinValue: 8, MaxValue: 144),
            new ToolOptionDefinition("angle", "Angle (deg)", "Rotation angle for watermark text.", ToolOptionKind.Double, -45.0, MinValue: -90, MaxValue: 90),
            new ToolOptionDefinition("page-numbers", "Add page numbers", "Stamp page numbers onto each page.", ToolOptionKind.Boolean, false),
            new ToolOptionDefinition("page-number-format", "Number format", "Use {page} and {total} placeholders.", ToolOptionKind.String, "Page {page} of {total}", VisibleWhenOptionKey: "page-numbers", VisibleWhenOptionValue: "true"),
            new ToolOptionDefinition("page-number-position", "Number position", "Where to place page numbers.", ToolOptionKind.Enum, "bottom-center", ["bottom-center", "bottom-right", "bottom-left", "top-right"], Choices:
            [
                new("bottom-center", "Bottom Center"),
                new("bottom-right", "Bottom Right"),
                new("bottom-left", "Bottom Left"),
                new("top-right", "Top Right")
            ], VisibleWhenOptionKey: "page-numbers", VisibleWhenOptionValue: "true")
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("PDF file path is required.");
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ".pdf", "_watermarked");
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var watermarkText = request.Options.GetString("text", "") ?? string.Empty;
        var colorHex = request.Options.GetString("color", "#64748B")!;
        var opacity = Math.Clamp(request.Options.GetDouble("opacity", 0.25), 0.05, 1.0);
        var fontSize = Math.Clamp(request.Options.GetInt("font-size", 48), 8, 144);
        var angle = request.Options.GetDouble("angle", -45.0);
        var addNumbers = request.Options.GetBool("page-numbers", false);
        var numberFmt = request.Options.GetString("page-number-format", "Page {page} of {total}")!;
        var numberPos = request.Options.GetString("page-number-position", "bottom-center")!.ToLowerInvariant();

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would watermark '{Path.GetFileName(inputPath)}'."));
        }

        PdfFontBootstrap.EnsureInitialized();

        var parsedColor = ImageToolHelpers.ParseColor(colorHex);
        var alpha = (byte)Math.Clamp((int)Math.Round(opacity * 255), 1, 255);
        var wmBrush = new XSolidBrush(XColor.FromArgb(alpha, parsedColor.R, parsedColor.G, parsedColor.B));
        var wmFont = new XFont("Segoe UI", fontSize, XFontStyleEx.Bold);
        var numFont = new XFont("Segoe UI", 10, XFontStyleEx.Regular);
        var numBrush = new XSolidBrush(XColor.FromArgb(200, 55, 65, 81));

        using var doc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Modify);
        var total = doc.PageCount;

        for (var i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = doc.Pages[i];
            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);

            if (!string.IsNullOrWhiteSpace(watermarkText))
            {
                var state = gfx.Save();
                gfx.TranslateTransform(page.Width.Point / 2.0, page.Height.Point / 2.0);
                gfx.RotateTransform(angle);
                var size = gfx.MeasureString(watermarkText, wmFont);
                gfx.DrawString(watermarkText, wmFont, wmBrush, -size.Width / 2.0, size.Height / 4.0);
                gfx.Restore(state);
            }

            if (addNumbers)
            {
                var label = numberFmt
                    .Replace("{page}", (i + 1).ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                    .Replace("{total}", total.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);

                var sz = gfx.MeasureString(label, numFont);
                const double pad = 24;
                var (x, y) = numberPos switch
                {
                    "bottom-right" => (page.Width.Point - sz.Width - pad, page.Height.Point - pad),
                    "bottom-left" => (pad, page.Height.Point - pad),
                    "top-right" => (page.Width.Point - sz.Width - pad, pad + sz.Height),
                    _ => ((page.Width.Point - sz.Width) / 2.0, page.Height.Point - pad)
                };
                gfx.DrawString(label, numFont, numBrush, x, y);
            }

            progress?.Report(new ConversionProgress((i + 1) / (double)total, $"Stamped page {i + 1}/{total}"));
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
        doc.Save(request.OutputPath);
        var outBytes = new FileInfo(request.OutputPath).Length;

        return Task.FromResult(new ConversionResult(
            true,
            [request.OutputPath],
            inputBytes,
            outBytes,
            $"Stamped {total} page(s) -> '{Path.GetFileName(request.OutputPath)}'."));
    }
}
