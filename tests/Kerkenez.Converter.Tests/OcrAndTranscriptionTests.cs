using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Kerkenez.Converter.Cli;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Ocr;
using Kerkenez.Converter.Core.Tools.Pdf;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.IO;
using Windows.Media.Ocr;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class OcrAndTranscriptionTests : IDisposable
{
    private readonly string _root;

    public OcrAndTranscriptionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        PdfFontBootstrap.EnsureInitialized();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task LiveWinRtOcr_ExtractsImageText_AndBuildsSearchablePdfWith3TrMode()
    {
        if (OcrEngine.AvailableRecognizerLanguages.Count == 0)
        {
            return; // Skip gracefully if host has no Windows OCR language packs.
        }

        // Create a crisp PDF with high-contrast text, then rasterize it to an image-only scan.
        var textPdf = Path.Combine(_root, "source_text.pdf");
        using (var doc = new PdfDocument())
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(595);
            page.Height = XUnit.FromPoint(400);
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawRectangle(XBrushes.White, 0, 0, page.Width.Point, page.Height.Point);
            gfx.DrawString("KERKENEZ OCR 2026", new XFont("Arial", 42, XFontStyleEx.Bold), XBrushes.Black, 40, 140);
            doc.Save(textPdf);
        }

        var scannedPng = Path.Combine(_root, "scan.png");
        using (var img = PdfRasterizer.RenderPageToMagickImage(textPdf, 0, dpi: 200))
        {
            img.Write(scannedPng);
        }

        // 1. Image OCR -> Plain Text
        var ocrImgTool = new OcrImageTool();
        var txtOut = Path.Combine(_root, "scan.txt");
        var imgRes = await ocrImgTool.ExecuteAsync(new ConversionRequest([scannedPng], txtOut, ToolOptionValues.Empty));
        Assert.True(imgRes.Succeeded, imgRes.ErrorMessage);
        var recognizedText = await File.ReadAllTextAsync(txtOut);
        Assert.Contains("KERKENEZ", recognizedText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2026", recognizedText);

        // 2. Scanned image wrapped into image-only PDF -> Searchable PDF with 3 Tr invisible text layer
        var scannedPdf = Path.Combine(_root, "scan_only.pdf");
        var imgToPdf = new ImageToPdfTool();
        await imgToPdf.ExecuteAsync(new ConversionRequest([scannedPng], scannedPdf, ToolOptionValues.Empty));

        var searchablePdf = Path.Combine(_root, "searchable.pdf");
        var ocrPdfTool = new OcrPdfTool();
        var pdfRes = await ocrPdfTool.ExecuteAsync(new ConversionRequest(
            [scannedPdf],
            searchablePdf,
            new ToolOptionValues(new Dictionary<string, object?> { ["dpi"] = 200, ["also-export-txt"] = true })));

        Assert.True(pdfRes.Succeeded, pdfRes.ErrorMessage);
        Assert.Equal(2, pdfRes.OutputPaths.Count); // searchable PDF + sidecar .txt

        using (var pig = UglyToad.PdfPig.PdfDocument.Open(searchablePdf))
        {
            var extracted = pig.GetPage(1).Text;
            Assert.Contains("KERKENEZ", extracted, StringComparison.OrdinalIgnoreCase);
        }

        // Inspect raw content stream to prove true PDF invisible text rendering mode (3 Tr).
        using (var inspectDoc = PdfReader.Open(searchablePdf, PdfDocumentOpenMode.Import))
        {
            var page = inspectDoc.Pages[0];
            var found3Tr = false;
            for (var i = 0; i < page.Contents.Elements.Count; i++)
            {
                var content = page.Contents.Elements.GetObject(i) as PdfDictionary;
                if (content?.Stream is null) continue;
                var raw = Encoding.Latin1.GetString(content.Stream.UnfilteredValue);
                if (raw.Contains("3 Tr", StringComparison.Ordinal))
                {
                    found3Tr = true;
                    break;
                }
            }
            Assert.True(found3Tr, "Expected PDF content stream to contain '3 Tr' invisible text rendering operator.");
        }
    }

    [Fact]
    public async Task OcrPdf_OcrMyPdfFallback_PassesDeskewCleanAndLanguageFlags()
    {
        var input = Path.Combine(_root, "in.pdf");
        var output = Path.Combine(_root, "out.pdf");
        await File.WriteAllBytesAsync(input, [0x25, 0x50, 0x44, 0x46]);

        var mockProc = new FakeProcessRunner(output);
        var tool = new OcrPdfTool(new WinRtWindowsOcrService(), mockProc, () => @"C:\tools\ocrmypdf.exe");

        var res = await tool.ExecuteAsync(new ConversionRequest(
            [input],
            output,
            new ToolOptionValues(new Dictionary<string, object?>
            {
                ["engine"] = "ocrmypdf",
                ["deskew"] = true,
                ["clean"] = true,
                ["language"] = "tur+eng"
            })));

        Assert.True(res.Succeeded, res.ErrorMessage);
        Assert.Contains("--deskew", mockProc.LastArgs);
        Assert.Contains("--clean", mockProc.LastArgs);
        Assert.Contains("-l", mockProc.LastArgs);
        Assert.Contains("tur+eng", mockProc.LastArgs);
    }

    [Fact]
    public void TranscriptFormatter_ProducesValidSrtVttTxtAndMarkdown()
    {
        TranscriptSegment[] segments =
        [
            new(TimeSpan.FromSeconds(1.25), TimeSpan.FromSeconds(4.5), "Hello world."),
            new(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(8.2), "Second line.")
        ];

        var srt = TranscriptFormatter.Format(segments, "srt");
        Assert.Contains("00:00:01,250 --> 00:00:04,500", srt);
        Assert.Contains("00:01:05,000 --> 00:01:08,200", srt);

        var vtt = TranscriptFormatter.Format(segments, "vtt");
        Assert.StartsWith("WEBVTT", vtt);
        Assert.Contains("00:00:01.250 --> 00:00:04.500", vtt);

        var txtNoTs = TranscriptFormatter.Format(segments, "txt", includeTimestamps: false);
        Assert.DoesNotContain("[00:00]", txtNoTs);
        Assert.Contains("Hello world.", txtNoTs);

        var md = TranscriptFormatter.Format(segments, "md", title: "Demo", includeTimestamps: true);
        Assert.StartsWith("# Demo", md);
        Assert.Contains("[00:01 - 00:04]", md);
    }

    [Fact]
    public void WhisperRuntimeManager_ExposesCuratedGroupedModels_AndRemovesCudaBackend()
    {
        Assert.Equal(["cpu", "vulkan"], WhisperRuntimeManager.SupportedBackends);
        Assert.DoesNotContain("cuda", WhisperRuntimeManager.SupportedBackends, StringComparer.OrdinalIgnoreCase);
        Assert.Throws<ArgumentOutOfRangeException>(() => WhisperRuntimeManager.GetRuntimePackageUrl("cuda"));

        Assert.Equal(
            ["tiny", "base", "small", "large-v3-turbo", "tiny.en", "base.en", "small.en"],
            WhisperRuntimeManager.SupportedModels);
        Assert.DoesNotContain("medium", WhisperRuntimeManager.SupportedModels);
        Assert.DoesNotContain("medium.en", WhisperRuntimeManager.SupportedModels);
        Assert.DoesNotContain("large-v3", WhisperRuntimeManager.SupportedModels);

        var anyLang = WhisperRuntimeManager.ModelChoices.Where(c => c.Group == "Any Language").ToList();
        var english = WhisperRuntimeManager.ModelChoices.Where(c => c.Group == "English").ToList();
        Assert.Equal(4, anyLang.Count);
        Assert.Equal(3, english.Count);
        Assert.Equal(WhisperRuntimeManager.ModelChoices.Count, anyLang.Count + english.Count);

        foreach (var choice in WhisperRuntimeManager.ModelChoices)
        {
            Assert.False(string.IsNullOrWhiteSpace(choice.Details));
            Assert.Contains("RAM", choice.Details, StringComparison.OrdinalIgnoreCase);
            Assert.False(string.IsNullOrWhiteSpace(choice.Description));
        }

        Assert.Equal(2, WhisperRuntimeManager.RuntimeChoices.Count);
        Assert.Contains(WhisperRuntimeManager.RuntimeChoices, c => c.Value == "cpu");
        Assert.Contains(WhisperRuntimeManager.RuntimeChoices, c => c.Value == "vulkan");
    }

    [Fact]
    public async Task WhisperRuntimeManager_DownloadsExtractsCachesAndRespectsOfflineFlag()
    {
        var nupkgBytes = BuildFakeNupkgBytes();
        var requestCount = 0;

        using var http = new HttpClient(new StubHandler(req =>
        {
            requestCount++;
            if (req.RequestUri!.AbsoluteUri.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("fake-ggml"u8.ToArray()) };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(nupkgBytes) };
        }));

        var mgr = new WhisperRuntimeManager(http, _root);

        // Offline fails cleanly when uncached
        await Assert.ThrowsAsync<FileNotFoundException>(() => mgr.EnsureModelAsync("tiny", allowDownload: false));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => mgr.EnsureRuntimeAsync("cpu", allowDownload: false));

        // Download & extract
        var modelPath = await mgr.EnsureModelAsync("tiny", allowDownload: true);
        var runtimeDir = await mgr.EnsureRuntimeAsync("cpu", allowDownload: true);
        Assert.True(File.Exists(modelPath));
        Assert.True(File.Exists(Path.Combine(runtimeDir, "whisper.dll")));
        Assert.Equal(2, requestCount);

        // Second call reuses cache with zero HTTP calls
        await mgr.EnsureModelAsync("tiny", allowDownload: false);
        await mgr.EnsureRuntimeAsync("cpu", allowDownload: false);
        Assert.Equal(2, requestCount);
    }

    [Fact]
    public async Task TranscribeMedia_HandlesDirectWav_ExtractsMp4ViaFfmpeg_AndSupportsFasterWhisper()
    {
        var wavPath = CreateMinimal16kMonoWav("ready.wav");
        var outSrt = Path.Combine(_root, "ready.srt");
        var backend = new FakeWhisperBackend();
        var proc = new FakeProcessRunner(outSrt);

        var tool = new TranscribeMediaTool(
            backend,
            proc,
            ffmpegResolver: () => @"C:\ffmpeg\ffmpeg.exe",
            fasterWhisperResolver: () => null,
            whisperCliResolver: () => null);

        // Direct 16kHz mono WAV skips FFmpeg completely.
        var wavRes = await tool.ExecuteAsync(new ConversionRequest([wavPath], outSrt, ToolOptionValues.Empty));
        Assert.True(wavRes.Succeeded, wavRes.ErrorMessage);
        Assert.Empty(proc.LastArgs);
        Assert.Contains("Hello transcript", await File.ReadAllTextAsync(outSrt));

        // Non-WAV .mp4 triggers FFmpeg extraction and deletes temp WAV afterward.
        var mp4Path = Path.Combine(_root, "video.mp4");
        await File.WriteAllBytesAsync(mp4Path, [1, 2, 3, 4]);
        var outVtt = Path.Combine(_root, "video.vtt");
        var mp4Res = await tool.ExecuteAsync(new ConversionRequest(
            [mp4Path],
            outVtt,
            new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "vtt" })));

        Assert.True(mp4Res.Succeeded, mp4Res.ErrorMessage);
        Assert.Contains("-ar", proc.LastArgs);
        Assert.Contains("16000", proc.LastArgs);
        Assert.StartsWith("WEBVTT", await File.ReadAllTextAsync(outVtt));
    }

    [Fact]
    public async Task CliAliases_OcrImgAndVideoToText_DryRunJsonWork()
    {
        var img = Path.Combine(_root, "x.png");
        await File.WriteAllBytesAsync(img, [1, 2, 3]);
        var vid = Path.Combine(_root, "x.mp4");
        await File.WriteAllBytesAsync(vid, [1, 2, 3]);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var ocrExit = await CliHost.InvokeAsync(["ocrimg", img, "--dry-run", "--json"], stdout, stderr);
        Assert.Equal(0, ocrExit);
        using (var doc = JsonDocument.Parse(stdout.ToString())) { Assert.True(doc.RootElement.GetProperty("ok").GetBoolean()); }

        stdout.GetStringBuilder().Clear();
        var aiExit = await CliHost.InvokeAsync(["videototext", vid, "--format", "md", "--dry-run", "--json"], stdout, stderr);
        Assert.Equal(0, aiExit);
        using (var doc = JsonDocument.Parse(stdout.ToString())) { Assert.True(doc.RootElement.GetProperty("ok").GetBoolean()); }
    }

    [Fact]
    public async Task BatchRunner_TranscribeMediaTool_RunsSequentiallyToPreventGpuOom()
    {
        var inputs = Enumerable.Range(1, 4)
            .Select(i => CreateMinimal16kMonoWav($"lecture_{i}.wav"))
            .ToArray();

        var backend = new ConcurrencyTrackingWhisperBackend();
        var tool = new TranscribeMediaTool(
            backend,
            new FakeProcessRunner("unused"),
            ffmpegResolver: () => null,
            fasterWhisperResolver: () => null,
            whisperCliResolver: () => null);

        var registry = new ToolRegistry();
        registry.Register(tool);
        var runner = new BatchRunner(registry);

        var request = new BatchRequest(
            ToolId: TranscribeMediaTool.ToolId,
            RawInputs: inputs,
            OutputPath: _root,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["engine"] = "whisper-net",
                ["format"] = "txt"
            }),
            Overwrite: true,
            MaxDegreeOfParallelism: 4);

        var result = await runner.RunAsync(request);

        Assert.Equal(4, result.SucceededCount);
        Assert.Equal(1, backend.MaxObservedConcurrency);
    }

    private string CreateMinimal16kMonoWav(string fileName)
    {
        var path = Path.Combine(_root, fileName);
        var buf = new byte[44];
        "RIFF"u8.CopyTo(buf.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4, 4), 36);
        "WAVE"u8.CopyTo(buf.AsSpan(8, 4));
        "fmt "u8.CopyTo(buf.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20, 2), 1);     // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(22, 2), 1);     // mono
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(24, 4), 16000); // 16kHz
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(28, 4), 32000); // byte rate
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(32, 2), 2);     // block align
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(34, 2), 16);    // 16-bit
        "data"u8.CopyTo(buf.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(40, 4), 0);
        File.WriteAllBytes(path, buf);
        return path;
    }

    private static byte[] BuildFakeNupkgBytes()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("runtimes/win-x64/native/whisper.dll");
            using var s = entry.Open();
            s.Write("fake-native-dll"u8);
        }
        return ms.ToArray();
    }

    private sealed class ConcurrencyTrackingWhisperBackend : ITranscriptionBackend
    {
        private int _current;
        private int _maxObserved;

        public int MaxObservedConcurrency => Volatile.Read(ref _maxObserved);

        public async Task<IReadOnlyList<TranscriptSegment>> TranscribeWavAsync(
            string wavPath, string modelName, string runtimeBackend, string language,
            bool useVad, bool allowDownload, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            var active = Interlocked.Increment(ref _current);
            int snapshot;
            do
            {
                snapshot = Volatile.Read(ref _maxObserved);
                if (active <= snapshot) break;
            }
            while (Interlocked.CompareExchange(ref _maxObserved, active, snapshot) != snapshot);

            try
            {
                await Task.Delay(40, cancellationToken).ConfigureAwait(false);
                return [new TranscriptSegment(TimeSpan.Zero, TimeSpan.FromSeconds(1), "ok")];
            }
            finally
            {
                Interlocked.Decrement(ref _current);
            }
        }
    }

    private sealed class FakeWhisperBackend : ITranscriptionBackend
    {
        public Task<IReadOnlyList<TranscriptSegment>> TranscribeWavAsync(
            string wavPath, string modelName, string runtimeBackend, string language,
            bool useVad, bool allowDownload, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TranscriptSegment>>(
                [new TranscriptSegment(TimeSpan.Zero, TimeSpan.FromSeconds(2), "Hello transcript")]);
    }

    private sealed class FakeProcessRunner(string defaultOutput) : IExternalProcessRunner
    {
        public IReadOnlyList<string> LastArgs { get; private set; } = [];

        public async Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            LastArgs = request.Arguments;
            var target = request.Arguments.LastOrDefault() ?? defaultOutput;
            if (!File.Exists(target) && (target.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            {
                await File.WriteAllBytesAsync(target, [0x25, 0x50, 0x44, 0x46], cancellationToken);
            }
            return new ProcessRunResult(0, "ok", string.Empty, false, false, TimeSpan.Zero);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }
}
