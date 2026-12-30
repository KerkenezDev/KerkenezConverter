using System.Globalization;
using System.Text;
using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;
using Kerkenez.Converter.Core.Tools.Pdf;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Kerkenez.Converter.Core.Tools.Ocr;

public sealed class OcrPdfTool : IConversionTool
{
    public const string ToolId = "ocr-pdf";

    private readonly IWindowsOcrService _ocr;
    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _ocrmypdfPathResolver;

    public OcrPdfTool()
        : this(new WinRtWindowsOcrService(), new ExternalProcessRunner(), null)
    {
    }

    public OcrPdfTool(
        IWindowsOcrService ocrService,
        IExternalProcessRunner processRunner,
        Func<string?>? ocrmypdfPathResolver = null)
    {
        _ocr = ocrService ?? throw new ArgumentNullException(nameof(ocrService));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _ocrmypdfPathResolver = ocrmypdfPathResolver ?? ResolveOcrMyPdfPath;
    }

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.OcrAndAi,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Scanned PDF → Searchable PDF",
        Description: "Runs local Windows OCR (with true PDF 3 Tr invisible text layer) or optional ocrmypdf for deskew/clean.",
        CliCommand: "ocr pdf",
        CliAliases: ["ocrpdf"],
        SupportedExtensions: [".pdf"],
        Options:
        [
            new ToolOptionDefinition("engine", "OCR engine", "Native WinRT OCR (zero setup) or external ocrmypdf CLI.", ToolOptionKind.Enum, "winrt", ["winrt", "ocrmypdf"], Choices:
            [
                new("winrt", "Windows OCR", Details: "Built-in · No setup"),
                new("ocrmypdf", "OCRmyPDF", Details: "External CLI · Deskew")
            ]),
            new ToolOptionDefinition("language", "Language", "BCP-47 tag for WinRT (e.g. en-US, tr-TR) or Tesseract code for ocrmypdf (e.g. tur+eng).", ToolOptionKind.String, ""),
            new ToolOptionDefinition("dpi", "OCR DPI", "Page rasterization DPI for WinRT OCR.", ToolOptionKind.Integer, 200, MinValue: 100, MaxValue: 400, VisibleWhenOptionKey: "engine", VisibleWhenOptionValue: "winrt"),
            new ToolOptionDefinition("pages", "Page range", "Optional page range (e.g. 1-3,7). Empty = all.", ToolOptionKind.String, ""),
            new ToolOptionDefinition("deskew", "Deskew (ocrmypdf)", "Straighten skewed scans when using ocrmypdf.", ToolOptionKind.Boolean, false, VisibleWhenOptionKey: "engine", VisibleWhenOptionValue: "ocrmypdf"),
            new ToolOptionDefinition("clean", "Clean (ocrmypdf)", "Clean scan artifacts when using ocrmypdf.", ToolOptionKind.Boolean, false, VisibleWhenOptionKey: "engine", VisibleWhenOptionValue: "ocrmypdf"),
            new ToolOptionDefinition("also-export-txt", "Also save sidecar .txt", "Write extracted plain text next to the searchable PDF.", ToolOptionKind.Boolean, false)
        ],
        RequiredDependencies: ["Windows OCR"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("PDF file path is required.");
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ".pdf", "_searchable");
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var engine = request.Options.GetString("engine", "winrt")!.ToLowerInvariant();
        var language = request.Options.GetString("language", "") ?? string.Empty;
        var dpi = Math.Clamp(request.Options.GetInt("dpi", 200), 100, 400);
        var pagesExpr = request.Options.GetString("pages", "");
        var deskew = request.Options.GetBool("deskew", false);
        var clean = request.Options.GetBool("clean", false);
        var exportTxt = request.Options.GetBool("also-export-txt", false);

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would OCR '{Path.GetFileName(inputPath)}' using engine '{engine}'.");
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        if (engine == "ocrmypdf")
        {
            return await RunOcrMyPdfAsync(inputPath, request.OutputPath, inputBytes, language, deskew, clean, cancellationToken)
                .ConfigureAwait(false);
        }

        PdfFontBootstrap.EnsureInitialized();
        var totalPages = PdfRasterizer.GetPageCount(inputPath);
        var selectedPages = PdfPageRangeParser.Parse(pagesExpr, totalPages);

        using var outDoc = new PdfDocument();
        outDoc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

        var combinedText = new StringBuilder();
        var totalWords = 0;

        using (var pig = UglyToad.PdfPig.PdfDocument.Open(inputPath))
        {
            for (var i = 0; i < selectedPages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pageNum = selectedPages[i];
                var srcPage = pig.GetPage(pageNum);
                var wPt = srcPage.Width > 0 ? srcPage.Width : 595.28;
                var hPt = srcPage.Height > 0 ? srcPage.Height : 841.89;

                using var rendered = PdfRasterizer.RenderPageToMagickImage(inputPath, pageNum - 1, dpi);
                var ocr = await _ocr.RecognizeAsync(rendered, language, cancellationToken).ConfigureAwait(false);

                totalWords += ocr.Lines.Sum(l => l.Words.Count);
                if (!string.IsNullOrWhiteSpace(ocr.FullText))
                {
                    combinedText.AppendLine($"--- Page {pageNum} ---");
                    combinedText.AppendLine(ocr.FullText);
                    combinedText.AppendLine();
                }

                var outPage = outDoc.AddPage();
                outPage.Width = XUnit.FromPoint(wPt);
                outPage.Height = XUnit.FromPoint(hPt);

                rendered.Format = MagickFormat.Jpeg;
                rendered.Quality = 88;
                var imgBytes = rendered.ToByteArray(MagickFormat.Jpeg);
                using (var ms = new MemoryStream(imgBytes))
                using (var xImg = XImage.FromStream(ms))
                using (var gfx = XGraphics.FromPdfPage(outPage))
                {
                    gfx.DrawImage(xImg, 0, 0, wPt, hPt);
                }

                InvisiblePdfTextInjector.InjectInvisibleTextLayer(outPage, ocr);

                progress?.Report(new ConversionProgress(
                    (i + 1) / (double)selectedPages.Count,
                    $"OCR page {pageNum}/{totalPages}"));
            }
        }

        var pageCount = outDoc.PageCount;
        outDoc.Save(request.OutputPath);

        var outputs = new List<string> { request.OutputPath };
        long totalOutBytes = new FileInfo(request.OutputPath).Length;

        if (exportTxt)
        {
            var txtPath = Path.ChangeExtension(request.OutputPath, ".txt");
            await File.WriteAllTextAsync(txtPath, combinedText.ToString(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            outputs.Add(txtPath);
            totalOutBytes += new FileInfo(txtPath).Length;
        }

        return new ConversionResult(
            true,
            outputs,
            inputBytes,
            totalOutBytes,
            $"Created searchable PDF ({pageCount} page(s), {totalWords} word(s)) with 3 Tr invisible text layer.",
            Metadata: new Dictionary<string, string>
            {
                ["engine"] = "winrt",
                ["pageCount"] = pageCount.ToString(CultureInfo.InvariantCulture),
                ["wordCount"] = totalWords.ToString(CultureInfo.InvariantCulture)
            });
    }

    private async Task<ConversionResult> RunOcrMyPdfAsync(
        string inputPath,
        string outputPath,
        long inputBytes,
        string language,
        bool deskew,
        bool clean,
        CancellationToken ct)
    {
        var exe = _ocrmypdfPathResolver();
        if (string.IsNullOrWhiteSpace(exe))
        {
            return new ConversionResult(
                false,
                [],
                inputBytes,
                0,
                ErrorMessage: "ocrmypdf CLI was not found on PATH. Install with 'pip install ocrmypdf' or use engine 'winrt'.");
        }

        var args = new List<string> { "--force-ocr" };
        if (deskew) args.Add("--deskew");
        if (clean) args.Add("--clean");
        if (!string.IsNullOrWhiteSpace(language))
        {
            args.Add("-l");
            args.Add(language.Trim());
        }
        args.Add(inputPath);
        args.Add(outputPath);

        var proc = await _processRunner.RunAsync(
            new ProcessRunRequest(exe, args, Timeout: TimeSpan.FromMinutes(10)),
            ct).ConfigureAwait(false);

        if (proc.TimedOut)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "ocrmypdf timed out.");
        }

        if (proc.ExitCode != 0 || !File.Exists(outputPath))
        {
            return new ConversionResult(
                false,
                [],
                inputBytes,
                0,
                ErrorMessage: string.IsNullOrWhiteSpace(proc.StandardError)
                    ? $"ocrmypdf exited with code {proc.ExitCode}."
                    : proc.StandardError.Trim());
        }

        return new ConversionResult(
            true,
            [outputPath],
            inputBytes,
            new FileInfo(outputPath).Length,
            $"Created searchable PDF via ocrmypdf -> '{Path.GetFileName(outputPath)}'.",
            Metadata: new Dictionary<string, string> { ["engine"] = "ocrmypdf" });
    }

    private static string? ResolveOcrMyPdfPath()
    {
        var report = new DependencyDetector().DetectAsync().GetAwaiter().GetResult();
        return report.Items.FirstOrDefault(i => i.Kind == DependencyKind.Ocrmypdf)?.ResolvedPath;
    }
}
