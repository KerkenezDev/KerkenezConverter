using System.Globalization;
using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class PdfCompressTool : IConversionTool
{
    public const string ToolId = "pdf-compress";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.PdfAndDocuments,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Compress PDF",
        Description: "Shrinks PDF size by safely re-encoding RGB/Grayscale images or rasterizing pages to a target DPI/MB.",
        CliCommand: "pdf compress",
        CliAliases: ["compresspdf"],
        SupportedExtensions: [".pdf"],
        Options:
        [
            new ToolOptionDefinition("mode", "Mode", "smart-images preserves text; rasterize re-renders pages as JPEGs.", ToolOptionKind.Enum, "smart-images", ["smart-images", "rasterize"]),
            new ToolOptionDefinition("dpi", "Target DPI", "Resolution cap for rasterize mode (72–300).", ToolOptionKind.Integer, 150, MinValue: 72, MaxValue: 300),
            new ToolOptionDefinition("quality", "JPEG quality", "Re-encoding quality (15–95).", ToolOptionKind.Integer, 70, MinValue: 15, MaxValue: 95),
            new ToolOptionDefinition("target-mb", "Target size (MB)", "Optional target size in MiB for rasterize mode (0 = disabled).", ToolOptionKind.Double, 0.0, MinValue: 0, MaxValue: 500)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("PDF file path is required.");
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ".pdf", "_compressed");
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var mode = request.Options.GetString("mode", "smart-images")!.ToLowerInvariant();
        var dpi = Math.Clamp(request.Options.GetInt("dpi", 150), 72, 300);
        var quality = Math.Clamp(request.Options.GetInt("quality", 70), 15, 95);
        var targetMb = Math.Max(0d, request.Options.GetDouble("target-mb", 0d));

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would compress '{Path.GetFileName(inputPath)}' using mode '{mode}'."));
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        if (mode == "rasterize")
        {
            var pageCount = PdfRasterizer.GetPageCount(inputPath);
            var targetBytes = targetMb > 0 ? (long)(targetMb * 1024d * 1024d) : long.MaxValue;
            var curDpi = dpi;
            var curQ = quality;
            byte[] bestPdf = [];

            for (var attempt = 0; attempt < 5; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bestPdf = BuildRasterizedPdfBytes(inputPath, pageCount, curDpi, curQ, cancellationToken);
                if (bestPdf.Length <= targetBytes || (curQ <= 25 && curDpi <= 72))
                {
                    break;
                }

                curQ = Math.Max(25, curQ - 15);
                if (curQ <= 35 && curDpi > 72)
                {
                    curDpi = Math.Max(72, (int)Math.Round(curDpi * 0.8));
                }
            }

            File.WriteAllBytes(request.OutputPath, bestPdf);
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                bestPdf.Length,
                $"Rasterized {pageCount} page(s) at {curDpi} DPI / Q{curQ}.",
                Metadata: new Dictionary<string, string>
                {
                    ["mode"] = "rasterize",
                    ["finalDpi"] = curDpi.ToString(CultureInfo.InvariantCulture),
                    ["finalQuality"] = curQ.ToString(CultureInfo.InvariantCulture)
                }));
        }

        // smart-images: safely re-encode 8-bit RGB/Grayscale DCTDecode XObjects only; skip SMask/CMYK/ICCBased.
        var reencodedCount = 0;
        var skippedCount = 0;
        using (var doc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Modify))
        {
            doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
            doc.Options.CompressContentStreams = true;

            var visited = new HashSet<PdfObject>();
            foreach (var page in doc.Pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resources = page.Elements.GetDictionary("/Resources");
                var xObjects = resources?.Elements.GetDictionary("/XObject");
                if (xObjects is null) continue;

                foreach (var key in xObjects.Elements.Keys.ToArray())
                {
                    var obj = xObjects.Elements.GetObject(key);
                    if (obj is not PdfDictionary dict || !visited.Add(dict)) continue;

                    var subtype = dict.Elements.GetName("/Subtype");
                    if (subtype != "/Image") continue;

                    if (TryReencodeSafeJpegXObject(dict, quality))
                    {
                        reencodedCount++;
                    }
                    else
                    {
                        skippedCount++;
                    }
                }
            }

            doc.Save(request.OutputPath);
        }

        var outputBytes = new FileInfo(request.OutputPath).Length;
        progress?.Report(new ConversionProgress(1d, "Done"));

        return Task.FromResult(new ConversionResult(
            true,
            [request.OutputPath],
            inputBytes,
            outputBytes,
            $"Compressed PDF (re-encoded {reencodedCount} image(s), skipped {skippedCount} complex stream(s)).",
            Metadata: new Dictionary<string, string>
            {
                ["mode"] = "smart-images",
                ["reencodedImages"] = reencodedCount.ToString(CultureInfo.InvariantCulture),
                ["skippedImages"] = skippedCount.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private static bool TryReencodeSafeJpegXObject(PdfDictionary dict, int quality)
    {
        // Only touch plain 8-bit DeviceRGB / DeviceGray DCTDecode streams with no alpha/mask.
        if (dict.Elements.ContainsKey("/SMask") || dict.Elements.ContainsKey("/Mask")) return false;
        if (dict.Elements.GetName("/Filter") != "/DCTDecode") return false;
        if (dict.Elements.GetInteger("/BitsPerComponent") is not (0 or 8)) return false;

        var colorSpace = dict.Elements.GetName("/ColorSpace");
        if (colorSpace is not ("/DeviceRGB" or "/DeviceGray")) return false;

        var raw = dict.Stream?.Value;
        if (raw is null || raw.Length == 0) return false;

        try
        {
            using var img = new MagickImage(raw);
            img.Format = MagickFormat.Jpeg;
            img.Quality = (uint)quality;
            img.Strip();

            var smaller = img.ToByteArray(MagickFormat.Jpeg);
            if (smaller.Length >= raw.Length) return false;

            dict.Stream!.Value = smaller;
            dict.Elements.SetInteger("/Length", smaller.Length);
            dict.Elements.SetInteger("/Width", (int)img.Width);
            dict.Elements.SetInteger("/Height", (int)img.Height);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] BuildRasterizedPdfBytes(
        string pdfPath,
        int pageCount,
        int dpi,
        int quality,
        CancellationToken ct)
    {
        using var outDoc = new PdfDocument();
        outDoc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

        using var pig = UglyToad.PdfPig.PdfDocument.Open(pdfPath);
        for (var i = 0; i < pageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var srcPage = pig.GetPage(i + 1);
            var wPt = srcPage.Width > 0 ? srcPage.Width : 595.28;
            var hPt = srcPage.Height > 0 ? srcPage.Height : 841.89;

            using var raster = PdfRasterizer.RenderPageToMagickImage(pdfPath, i, dpi);
            raster.Format = MagickFormat.Jpeg;
            raster.Quality = (uint)quality;
            var jpegBytes = raster.ToByteArray(MagickFormat.Jpeg);

            var outPage = outDoc.AddPage();
            outPage.Width = XUnit.FromPoint(wPt);
            outPage.Height = XUnit.FromPoint(hPt);

            using var imgStream = new MemoryStream(jpegBytes);
            using var xImg = XImage.FromStream(imgStream);
            using var gfx = XGraphics.FromPdfPage(outPage);
            gfx.DrawImage(xImg, 0, 0, wPt, hPt);
        }

        using var ms = new MemoryStream();
        outDoc.Save(ms, closeStream: false);
        return ms.ToArray();
    }
}
