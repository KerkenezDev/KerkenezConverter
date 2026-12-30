using System.IO;
using System.Text.Json;
using ImageMagick;
using Kerkenez.Converter.Cli;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Tools;
using Kerkenez.Converter.Core.Tools.Images;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class ImageSuiteToolsTests : IDisposable
{
    private readonly string _root;
    private readonly BatchRunner _runner;

    public ImageSuiteToolsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-img-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _runner = new BatchRunner(CoreToolRegistration.CreateDefaultRegistry());
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task ImageFormat_ConvertsPngWithAlphaToJpgWebpBmpTiffGif_AndRasterizesSvg()
    {
        var transparentPng = Path.Combine(_root, "alpha.png");
        using (var img = new MagickImage(MagickColors.Transparent, 64, 64))
        {
            img.Write(transparentPng, MagickFormat.Png);
        }

        // Convert transparent PNG -> JPG with custom red fill so alpha doesn't turn black.
        var jpgOut = Path.Combine(_root, "alpha.jpg");
        var jpgRes = await _runner.RunAsync(new BatchRequest(
            ImageFormatTool.ToolId,
            [transparentPng],
            OutputPath: jpgOut,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["format"] = "jpg",
                ["background"] = "#FF0000",
                ["quality"] = 95
            })));

        Assert.Equal(1, jpgRes.SucceededCount);
        using (var check = new MagickImage(jpgOut))
        {
            Assert.Equal(MagickFormat.Jpeg, check.Format);
            Assert.False(check.HasAlpha);
            var pixel = check.GetPixels().GetPixel(32, 32).ToColor()!;
            Assert.True(pixel.R > 220 && pixel.G < 30 && pixel.B < 30, $"Expected red fill, got R={pixel.R},G={pixel.G},B={pixel.B}");
        }

        // WebP, BMP, TIFF, GIF smoke tests
        foreach (var fmt in new[] { "webp", "bmp", "tiff", "gif" })
        {
            var res = await _runner.RunAsync(new BatchRequest(
                ImageFormatTool.ToolId,
                [transparentPng],
                OutputPath: Path.Combine(_root, $"out_{fmt}"),
                Options: new ToolOptionValues(new Dictionary<string, object?> { ["format"] = fmt })));
            Assert.True(res.SucceededCount == 1, res.Items[0].ErrorMessage ?? res.Items[0].Summary);
            Assert.True(File.Exists(res.Items[0].OutputPaths[0]));
        }

        // SVG rasterization
        var svgPath = Path.Combine(_root, "vector.svg");
        await File.WriteAllTextAsync(svgPath, """
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="50">
              <rect width="100" height="50" fill="#2563EB" />
            </svg>
            """);

        var svgOut = Path.Combine(_root, "vector.png");
        var svgRes = await _runner.RunAsync(new BatchRequest(
            ImageFormatTool.ToolId,
            [svgPath],
            OutputPath: svgOut,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["format"] = "png",
                ["svg-dpi"] = 192
            })));

        Assert.Equal(1, svgRes.SucceededCount);
        using var svgCheck = new MagickImage(svgOut);
        Assert.True(svgCheck.Width > 100 && svgCheck.Height > 50);
    }

    [Fact]
    public async Task ImageCompress_MeetsTargetMb_AndAutoDownscalesForTightBudget()
    {
        var noisyPng = Path.Combine(_root, "noisy.png");
        var rng = new Random(42);
        const uint w = 640;
        const uint h = 480;
        var rawRgb = new byte[w * h * 3];
        rng.NextBytes(rawRgb);

        var readSettings = new PixelReadSettings(w, h, StorageType.Char, PixelMapping.RGB);
        using (var img = new MagickImage())
        {
            img.ReadPixels(rawRgb, readSettings);
            img.Write(noisyPng, MagickFormat.Png);
        }

        var originalSize = new FileInfo(noisyPng).Length;
        Assert.True(originalSize > 500_000);

        const double targetMb = 0.08;
        var outJpg = Path.Combine(_root, "compressed.jpg");
        var res = await _runner.RunAsync(new BatchRequest(
            ImageCompressTool.ToolId,
            [noisyPng],
            OutputPath: outJpg,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["target-mb"] = targetMb,
                ["format"] = "jpg"
            })));

        Assert.True(res.SucceededCount == 1, res.Items[0].ErrorMessage ?? res.Items[0].Summary);
        Assert.True(res.Items[0].OutputBytes <= (long)(targetMb * 1024 * 1024));
        Assert.True(res.BytesSaved > 0);
        Assert.Equal("true", res.Items[0].Metadata!["targetReached"]);

        // Tight budget triggers auto-downscale
        var tightOut = Path.Combine(_root, "tight.jpg");
        var tightRes = await _runner.RunAsync(new BatchRequest(
            ImageCompressTool.ToolId,
            [noisyPng],
            OutputPath: tightOut,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["target-mb"] = 0.015,
                ["format"] = "jpg",
                ["auto-downscale"] = true
            })));

        Assert.Equal(1, tightRes.SucceededCount);
        using var check = new MagickImage(tightOut);
        Assert.True(check.Width < w, $"Expected downscaled width < {w}, got {check.Width}");
    }

    [Fact]
    public async Task ImageIco_GeneratesMultiSizeIco_AndWebFaviconPack()
    {
        var logoPng = Path.Combine(_root, "logo.png");
        using (var img = new MagickImage(MagickColors.CornflowerBlue, 400, 200))
        {
            img.Write(logoPng, MagickFormat.Png);
        }

        var packDir = Path.Combine(_root, "favicons");
        var res = await _runner.RunAsync(new BatchRequest(
            ImageIcoTool.ToolId,
            [logoPng],
            OutputPath: packDir,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["sizes"] = "16,32,64,256",
                ["web-pack"] = true
            })));

        Assert.True(res.SucceededCount == 1, res.Items[0].ErrorMessage ?? res.Items[0].Summary);
        var icoPath = Path.Combine(packDir, "logo.ico");
        Assert.True(File.Exists(icoPath));

        using (var collection = new MagickImageCollection(icoPath))
        {
            var widths = collection.Select(f => f.Width).OrderBy(x => x).ToArray();
            Assert.Equal(new uint[] { 16, 32, 64, 256 }, widths);
            Assert.All(collection, f => Assert.Equal(f.Width, f.Height));
        }

        Assert.True(File.Exists(Path.Combine(packDir, "favicon-16x16.png")));
        Assert.True(File.Exists(Path.Combine(packDir, "favicon-32x32.png")));
        Assert.True(File.Exists(Path.Combine(packDir, "apple-touch-icon.png")));
        Assert.True(File.Exists(Path.Combine(packDir, "android-chrome-192x192.png")));
        Assert.True(File.Exists(Path.Combine(packDir, "android-chrome-512x512.png")));

        var manifestPath = Path.Combine(packDir, "site.webmanifest");
        Assert.True(File.Exists(manifestPath));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
        Assert.Equal(2, doc.RootElement.GetProperty("icons").GetArrayLength());
    }

    [Fact]
    public async Task ImageResize_SupportsMaxEdgeNoUpscalePercentAndCropAspect()
    {
        var src = Path.Combine(_root, "square.png");
        using (var img = new MagickImage(MagickColors.Teal, 400, 400))
        {
            img.Write(src, MagickFormat.Png);
        }

        // max-edge with upscale=false keeps 400x400 when target is 1920
        var noUpOut = Path.Combine(_root, "noup.png");
        var noUp = await _runner.RunAsync(new BatchRequest(
            ImageResizeTool.ToolId,
            [src],
            OutputPath: noUpOut,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["mode"] = "max-edge",
                ["width"] = 1920,
                ["upscale"] = false
            })));
        Assert.Equal(1, noUp.SucceededCount);
        using (var c = new MagickImage(noUpOut)) { Assert.Equal(400u, c.Width); Assert.Equal(400u, c.Height); }

        // percent 50% -> 200x200
        var pctOut = Path.Combine(_root, "pct.png");
        await _runner.RunAsync(new BatchRequest(
            ImageResizeTool.ToolId,
            [src],
            OutputPath: pctOut,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["mode"] = "percent",
                ["percent"] = 50.0
            })));
        using (var c = new MagickImage(pctOut)) { Assert.Equal(200u, c.Width); Assert.Equal(200u, c.Height); }

        // crop-aspect 16:9 on 400x400 -> 400x225
        var cropOut = Path.Combine(_root, "crop.png");
        await _runner.RunAsync(new BatchRequest(
            ImageResizeTool.ToolId,
            [src],
            OutputPath: cropOut,
            Options: new ToolOptionValues(new Dictionary<string, object?>
            {
                ["mode"] = "crop-aspect",
                ["aspect"] = "16:9"
            })));
        using (var c = new MagickImage(cropOut)) { Assert.Equal(400u, c.Width); Assert.Equal(225u, c.Height); }
    }

    [Fact]
    public async Task ImageStripMetadata_RemovesExifAndPreservesDimensions()
    {
        var withExif = Path.Combine(_root, "photo.jpg");
        using (var img = new MagickImage(MagickColors.Orange, 120, 80))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Make, "KerkenezTestCam");
            exif.SetValue(ExifTag.Model, "UnitTest-1");
            img.SetProfile(exif);
            img.Write(withExif, MagickFormat.Jpeg);
        }

        using (var before = new MagickImage(withExif))
        {
            Assert.NotNull(before.GetExifProfile());
        }

        var cleanOut = Path.Combine(_root, "clean.jpg");
        var res = await _runner.RunAsync(new BatchRequest(
            ImageStripMetadataTool.ToolId,
            [withExif],
            OutputPath: cleanOut));

        Assert.True(res.SucceededCount == 1, res.Items[0].ErrorMessage ?? res.Items[0].Summary);
        using var after = new MagickImage(cleanOut);
        Assert.Null(after.GetExifProfile());
        Assert.Equal(120u, after.Width);
        Assert.Equal(80u, after.Height);
    }

    [Fact]
    public async Task ImageStitch_SupportsVerticalHorizontalGapAndStretch()
    {
        var img1 = Path.Combine(_root, "a.png");
        var img2 = Path.Combine(_root, "b.png");
        using (var a = new MagickImage(MagickColors.Navy, 200, 100)) { a.Write(img1, MagickFormat.Png); }
        using (var b = new MagickImage(MagickColors.Crimson, 300, 150)) { b.Write(img2, MagickFormat.Png); }

        var vOut = Path.Combine(_root, "vertical.png");
        var vRes = await _runner.RunAsync(new BatchRequest(
            ImageStitchTool.ToolId,
            [img1, img2],
            OutputPath: vOut,
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["direction"] = "vertical", ["gap"] = 20 })));
        Assert.Equal(1, vRes.SucceededCount);
        using (var c = new MagickImage(vOut)) { Assert.Equal(300u, c.Width); Assert.Equal(270u, c.Height); }

        var hOut = Path.Combine(_root, "horizontal.png");
        var hRes = await _runner.RunAsync(new BatchRequest(
            ImageStitchTool.ToolId,
            [img1, img2],
            OutputPath: hOut,
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["direction"] = "horizontal", ["gap"] = 10 })));
        Assert.Equal(1, hRes.SucceededCount);
        using (var c = new MagickImage(hOut)) { Assert.Equal(510u, c.Width); Assert.Equal(150u, c.Height); }

        var sOut = Path.Combine(_root, "stretched.png");
        await _runner.RunAsync(new BatchRequest(
            ImageStitchTool.ToolId,
            [img1, img2],
            OutputPath: sOut,
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["direction"] = "vertical", ["align"] = "stretch" })));
        using (var c = new MagickImage(sOut))
        {
            Assert.Equal(300u, c.Width);
            Assert.Equal(300u, c.Height); // 200x100 scaled to 300x150 + 300x150
        }
    }

    [Fact]
    public async Task CliAliases_ChangeImageFormatAndStitchImages_WorkEndToEnd()
    {
        var p1 = Path.Combine(_root, "one.png");
        var p2 = Path.Combine(_root, "two.png");
        using (var a = new MagickImage(MagickColors.Green, 64, 64)) { a.Write(p1, MagickFormat.Png); }
        using (var b = new MagickImage(MagickColors.Purple, 64, 64)) { b.Write(p2, MagickFormat.Png); }

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var fmtExit = await CliHost.InvokeAsync(
            ["changeimageformat", p1, "--format", "webp", "--output", Path.Combine(_root, "webp"), "--json"],
            stdout,
            stderr);
        Assert.Equal(0, fmtExit);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var outPath = doc.RootElement.GetProperty("items")[0].GetProperty("outputPaths")[0].GetString()!;
            Assert.EndsWith(".webp", outPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(outPath));
        }

        stdout.GetStringBuilder().Clear();
        var stitchPath = Path.Combine(_root, "cli_stitched.png");
        var stitchExit = await CliHost.InvokeAsync(
            ["stitchimages", p1, p2, "--direction", "vertical", "--gap", "10", "--output", stitchPath, "--json"],
            stdout,
            stderr);
        Assert.Equal(0, stitchExit);
        using var check = new MagickImage(stitchPath);
        Assert.Equal(64u, check.Width);
        Assert.Equal(138u, check.Height);
    }
}
