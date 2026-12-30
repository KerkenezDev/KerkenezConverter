using System.IO;
using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools;
using Kerkenez.Converter.Core.Tools.Pdf;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class PdfSuiteToolsTests : IDisposable
{
    private readonly string _root;
    private readonly BatchRunner _runner;

    public PdfSuiteToolsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-pdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _runner = new BatchRunner(CoreToolRegistration.CreateDefaultRegistry());
        PdfFontBootstrap.EnsureInitialized();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string CreateSamplePdf(string fileName, int pageCount, string prefix = "Doc")
    {
        var path = Path.Combine(_root, fileName);
        using var doc = new PdfDocument();
        var font = new XFont("Segoe UI", 16, XFontStyleEx.Regular);

        for (var i = 1; i <= pageCount; i++)
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(595);
            page.Height = XUnit.FromPoint(842);
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawString($"{prefix} page {i}", font, XBrushes.Black, 60, 80);
        }

        doc.Save(path);
        return path;
    }

    [Fact]
    public void PageRangeParser_SupportsRangesReorderingOpenEndedAndValidation()
    {
        Assert.Equal([1, 2, 3, 4, 5], PdfPageRangeParser.Parse("", 5));
        Assert.Equal([1, 2, 3, 5], PdfPageRangeParser.Parse("1-3,5", 5));
        Assert.Equal([4, 3, 2], PdfPageRangeParser.Parse("4-2", 5));
        Assert.Equal([3, 4, 5], PdfPageRangeParser.Parse("3-", 5));
        Assert.Equal([5, 1, 3], PdfPageRangeParser.Parse("5,1,3", 5));

        Assert.Throws<ArgumentException>(() => PdfPageRangeParser.Parse("1-9", 5));
        Assert.Throws<ArgumentException>(() => PdfPageRangeParser.Parse("abc", 5));
    }

    [Fact]
    public async Task ImageToPdf_CreatesMultiPageA4Pdf()
    {
        var p1 = Path.Combine(_root, "p1.png");
        var p2 = Path.Combine(_root, "p2.png");
        using (var a = new MagickImage(MagickColors.Transparent, 200, 100)) { a.Write(p1, MagickFormat.Png); }
        using (var b = new MagickImage(MagickColors.SteelBlue, 100, 200)) { b.Write(p2, MagickFormat.Png); }

        var pdfOut = Path.Combine(_root, "from_images.pdf");
        var res = await _runner.RunAsync(new BatchRequest(
            ImageToPdfTool.ToolId,
            [p1, p2],
            OutputPath: pdfOut,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["page-size"] = "a4",
                ["margin-mm"] = 10,
                ["background"] = "#F8FAFC",
                ["quality"] = 85
            })));

        Assert.True(res.SucceededCount == 1, res.Items[0].ErrorMessage ?? res.Items[0].Summary);
        using var pig = UglyToad.PdfPig.PdfDocument.Open(pdfOut);
        Assert.Equal(2, pig.NumberOfPages);
    }

    [Fact]
    public async Task PdfMergeAndPages_MergeExtractRotateRemoveAndSplitEach()
    {
        var pdfA = CreateSamplePdf("a.pdf", 2, "A");
        var pdfB = CreateSamplePdf("b.pdf", 1, "B");
        var merged = Path.Combine(_root, "merged.pdf");

        var mergeRes = await _runner.RunAsync(new BatchRequest(PdfMergeTool.ToolId, [pdfA, pdfB], OutputPath: merged));
        Assert.True(mergeRes.SucceededCount == 1, mergeRes.Items[0].ErrorMessage ?? mergeRes.Items[0].Summary);
        using (var pig = UglyToad.PdfPig.PdfDocument.Open(merged))
        {
            Assert.Equal(3, pig.NumberOfPages);
        }

        // Extract & reorder + rotate 90
        var extracted = Path.Combine(_root, "extracted.pdf");
        var extRes = await _runner.RunAsync(new BatchRequest(
            PdfPagesTool.ToolId,
            [merged],
            OutputPath: extracted,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["mode"] = "extract",
                ["pages"] = "3,1",
                ["rotate"] = "90"
            })));
        Assert.Equal(1, extRes.SucceededCount);
        using (var doc = PdfReader.Open(extracted, PdfDocumentOpenMode.Import))
        {
            Assert.Equal(2, doc.PageCount);
            Assert.Equal(90, doc.Pages[0].Rotate);
        }

        // Remove page 2
        var removed = Path.Combine(_root, "removed.pdf");
        var remRes = await _runner.RunAsync(new BatchRequest(
            PdfPagesTool.ToolId,
            [merged],
            OutputPath: removed,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["mode"] = "remove",
                ["pages"] = "2"
            })));
        Assert.Equal(1, remRes.SucceededCount);
        using (var pig = UglyToad.PdfPig.PdfDocument.Open(removed))
        {
            Assert.Equal(2, pig.NumberOfPages);
        }

        // Split-each
        var splitDir = Path.Combine(_root, "split_out");
        var splitRes = await _runner.RunAsync(new BatchRequest(
            PdfPagesTool.ToolId,
            [merged],
            OutputPath: splitDir,
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["mode"] = "split-each" })));
        Assert.Equal(1, splitRes.SucceededCount);
        Assert.Equal(3, splitRes.Items[0].OutputPaths.Count);
    }

    [Fact]
    public async Task PdfToImages_RendersPagesViaPdfium()
    {
        var pdf = CreateSamplePdf("render.pdf", 2, "Render");
        var outDir = Path.Combine(_root, "rendered");

        var res = await _runner.RunAsync(new BatchRequest(
            PdfToImagesTool.ToolId,
            [pdf],
            OutputPath: outDir,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["format"] = "png",
                ["dpi"] = 96
            })));

        Assert.Equal(1, res.SucceededCount);
        Assert.Equal(2, res.Items[0].OutputPaths.Count);
        using var firstImg = new MagickImage(res.Items[0].OutputPaths[0]);
        Assert.True(firstImg.Width > 500 && firstImg.Height > 700);
    }

    [Fact]
    public async Task PdfCompress_ShrinksImageHeavyPdfInSmartAndRasterizeModes()
    {
        var noisyPng = Path.Combine(_root, "big.png");
        var rng = new Random(7);
        var pixels = new byte[500 * 400 * 3];
        rng.NextBytes(pixels);
        using (var m = new MagickImage())
        {
            m.ReadPixels(pixels, new PixelReadSettings(500, 400, StorageType.Char, PixelMapping.RGB));
            m.Format = MagickFormat.Jpeg;
            m.Quality = 95;
            m.Write(noisyPng);
        }

        var bigPdf = Path.Combine(_root, "big.pdf");
        await _runner.RunAsync(new BatchRequest(
            ImageToPdfTool.ToolId,
            [noisyPng],
            OutputPath: bigPdf,
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["quality"] = 95 })));

        var smartOut = Path.Combine(_root, "smart.pdf");
        var smartRes = await _runner.RunAsync(new BatchRequest(
            PdfCompressTool.ToolId,
            [bigPdf],
            OutputPath: smartOut,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["mode"] = "smart-images",
                ["quality"] = 40
            })));
        Assert.True(smartRes.SucceededCount == 1, smartRes.Items[0].ErrorMessage ?? smartRes.Items[0].Summary);
        Assert.True(smartRes.BytesSaved > 0);
        using (var pig = UglyToad.PdfPig.PdfDocument.Open(smartOut)) { Assert.Equal(1, pig.NumberOfPages); }

        var rastOut = Path.Combine(_root, "rast.pdf");
        var rastRes = await _runner.RunAsync(new BatchRequest(
            PdfCompressTool.ToolId,
            [bigPdf],
            OutputPath: rastOut,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["mode"] = "rasterize",
                ["dpi"] = 72,
                ["quality"] = 45
            })));
        Assert.True(rastRes.SucceededCount == 1, rastRes.Items[0].ErrorMessage ?? rastRes.Items[0].Summary);
        Assert.True(rastRes.BytesSaved > 0);
        using (var pig = UglyToad.PdfPig.PdfDocument.Open(rastOut)) { Assert.Equal(1, pig.NumberOfPages); }
    }

    [Fact]
    public async Task PdfSecurity_ProtectsAndUnlocksPdf()
    {
        var src = CreateSamplePdf("plain.pdf", 2, "Secret");
        var locked = Path.Combine(_root, "locked.pdf");
        var unlocked = Path.Combine(_root, "unlocked.pdf");

        var protectRes = await _runner.RunAsync(new BatchRequest(
            PdfSecurityTool.ToolId,
            [src],
            OutputPath: locked,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["action"] = "protect",
                ["user-password"] = "open123",
                ["owner-password"] = "owner456"
            })));
        Assert.True(protectRes.SucceededCount == 1, protectRes.Items[0].ErrorMessage ?? protectRes.Items[0].Summary);

        // Opening without password should fail.
        Assert.ThrowsAny<Exception>(() => PdfReader.Open(locked, PdfDocumentOpenMode.Import));

        var unlockRes = await _runner.RunAsync(new BatchRequest(
            PdfSecurityTool.ToolId,
            [locked],
            OutputPath: unlocked,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["action"] = "unlock",
                ["user-password"] = "open123"
            })));
        Assert.True(unlockRes.SucceededCount == 1, unlockRes.Items[0].ErrorMessage ?? unlockRes.Items[0].Summary);

        using var pig = UglyToad.PdfPig.PdfDocument.Open(unlocked);
        Assert.Equal(2, pig.NumberOfPages);
    }

    [Fact]
    public async Task PdfWatermark_StampsWatermarkTextAndPageNumbers()
    {
        var src = CreateSamplePdf("wm_src.pdf", 2, "Body");
        var outPdf = Path.Combine(_root, "wm_out.pdf");

        var res = await _runner.RunAsync(new BatchRequest(
            PdfWatermarkTool.ToolId,
            [src],
            OutputPath: outPdf,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["text"] = "CONFIDENTIAL",
                ["color"] = "#DC2626",
                ["opacity"] = 0.3,
                ["page-numbers"] = true
            })));

        Assert.Equal(1, res.SucceededCount);
        using var pig = UglyToad.PdfPig.PdfDocument.Open(outPdf);
        var p1Text = pig.GetPage(1).Text;
        var p2Text = pig.GetPage(2).Text;

        Assert.Contains("CONFIDENTIAL", p1Text);
        Assert.Contains("Page 1 of 2", p1Text);
        Assert.Contains("Page 2 of 2", p2Text);
    }

    [Fact]
    public async Task OfficeToPdf_UsesLibreOfficeMock_AndReportsMissingEnginesCleanly()
    {
        var pptx = Path.Combine(_root, "deck.pptx");
        await File.WriteAllBytesAsync(pptx, [1, 2, 3]);
        var outPdf = Path.Combine(_root, "deck.pdf");

        var mockProc = new FakeLibreOfficeRunner();
        var tool = new OfficeToPdfTool(
            mockProc,
            new StaComRunner(),
            libreOfficePathResolver: () => @"C:\LibreOffice\soffice.exe",
            progIdExists: _ => false);

        var res = await tool.ExecuteAsync(new ConversionRequest([pptx], outPdf, ToolOptionValues.Empty));
        Assert.True(res.Succeeded, res.ErrorMessage);
        Assert.Contains("--headless", mockProc.LastArgs);
        Assert.Contains("--convert-to", mockProc.LastArgs);
        Assert.Contains("pdf", mockProc.LastArgs);
        Assert.True(File.Exists(outPdf));

        var missingTool = new OfficeToPdfTool(
            mockProc,
            new StaComRunner(),
            libreOfficePathResolver: () => null,
            progIdExists: _ => false);
        var missingRes = await missingTool.ExecuteAsync(new ConversionRequest([pptx], outPdf, ToolOptionValues.Empty));
        Assert.False(missingRes.Succeeded);
        Assert.Contains("LibreOffice", missingRes.ErrorMessage);
    }

    private sealed class FakeLibreOfficeRunner : IExternalProcessRunner
    {
        public IReadOnlyList<string> LastArgs { get; private set; } = [];

        public async Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            LastArgs = request.Arguments;
            var outDirIdx = request.Arguments.ToList().IndexOf("--outdir");
            var outDir = request.Arguments[outDirIdx + 1];
            var input = request.Arguments[^1];
            var pdfPath = Path.Combine(outDir, Path.GetFileNameWithoutExtension(input) + ".pdf");
            await File.WriteAllBytesAsync(pdfPath, [0x25, 0x50, 0x44, 0x46], cancellationToken);
            return new ProcessRunResult(0, "ok", string.Empty, false, false, TimeSpan.Zero);
        }
    }
}
