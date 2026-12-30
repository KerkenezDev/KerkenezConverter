using System.Globalization;
using System.Text;
using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools.Images;

public sealed class ImageIcoTool : IConversionTool
{
    public const string ToolId = "img-ico";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Images,
        Cardinality: ToolCardinality.OneToOne,
        Title: "ICO / Favicon Pack",
        Description: "Generates multi-size Windows .ico files (16–256px) and optional web favicon PNG bundles.",
        CliCommand: "img ico",
        CliAliases: ["icomypng"],
        SupportedExtensions: ImageToolHelpers.SupportedInputExtensions,
        Options:
        [
            new ToolOptionDefinition(
                Key: "sizes",
                Label: "Icon sizes (px)",
                Description: "Comma-separated square sizes (e.g. 16,32,48,64,128,256).",
                Kind: ToolOptionKind.String,
                DefaultValue: "16,32,48,64,128,256"),
            new ToolOptionDefinition(
                Key: "web-pack",
                Label: "Include web favicon pack",
                Description: "Also export PNG favicons, Apple Touch icon, Android icons, and site.webmanifest.",
                Kind: ToolOptionKind.Boolean,
                DefaultValue: false),
            new ToolOptionDefinition(
                Key: "svg-dpi",
                Label: "SVG DPI",
                Description: "Rasterization density when reading SVG vector inputs.",
                Kind: ToolOptionKind.Integer,
                DefaultValue: 256,
                MinValue: 72,
                MaxValue: 1200)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Input image path is required.");
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ".ico");
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var sizesRaw = request.Options.GetString("sizes", "16,32,48,64,128,256")!;
        var webPack = request.Options.GetBool("web-pack", false);
        var svgDpi = request.Options.GetInt("svg-dpi", 256);

        var sizes = ParseSizes(sizesRaw);
        if (sizes.Count == 0)
        {
            return new ConversionResult(
                Succeeded: false,
                OutputPaths: [],
                InputBytes: inputBytes,
                OutputBytes: 0,
                ErrorMessage: $"No valid icon sizes (1..256) found in '{sizesRaw}'.");
        }

        if (request.DryRun)
        {
            return new ConversionResult(
                Succeeded: true,
                OutputPaths: [request.OutputPath],
                InputBytes: inputBytes,
                OutputBytes: 0,
                Summary: $"Dry run: would generate ICO ({string.Join(",", sizes)}) -> '{Path.GetFileName(request.OutputPath)}'.");
        }

        progress?.Report(new ConversionProgress(0.2, $"Rendering {sizes.Count} icon frame(s)..."));

        using var source = ImageToolHelpers.ReadImage(inputPath, svgDpi);
        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var outputs = new List<string>();
        var icoFrames = new List<(uint Size, byte[] PngBytes)>(sizes.Count);
        foreach (var size in sizes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var frame = RenderSquareFrame(source, size);
            icoFrames.Add((size, frame.ToByteArray(MagickFormat.Png)));
        }

        // Write standard Windows ICONDIR + ICONDIRENTRY[] + PNG-encoded frames so every
        // requested resolution (16..256) is guaranteed to be embedded with full RGBA alpha.
        await using (var icoStream = new FileStream(
            request.OutputPath,
            request.Overwrite ? FileMode.Create : FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            65536,
            useAsync: true))
        using (var writer = new BinaryWriter(icoStream, Encoding.UTF8, leaveOpen: true))
        {
            // ICONDIR header (6 bytes)
            writer.Write((ushort)0); // reserved
            writer.Write((ushort)1); // type = 1 (icon)
            writer.Write((ushort)icoFrames.Count);

            var dataOffset = (uint)(6 + 16 * icoFrames.Count);
            foreach (var (size, pngBytes) in icoFrames)
            {
                var dim = size >= 256 ? (byte)0 : (byte)size;
                writer.Write(dim);                  // width (0 means 256)
                writer.Write(dim);                  // height (0 means 256)
                writer.Write((byte)0);              // color palette count
                writer.Write((byte)0);              // reserved
                writer.Write((ushort)1);            // color planes
                writer.Write((ushort)32);           // bits per pixel
                writer.Write((uint)pngBytes.Length);// image data size
                writer.Write(dataOffset);           // offset from start of file
                dataOffset += (uint)pngBytes.Length;
            }

            foreach (var (_, pngBytes) in icoFrames)
            {
                writer.Write(pngBytes);
            }
        }

        outputs.Add(request.OutputPath);
        long totalOutputBytes = new FileInfo(request.OutputPath).Length;

        if (webPack)
        {
            var outDir = Path.GetDirectoryName(request.OutputPath) ?? Environment.CurrentDirectory;
            (string FileName, uint Size)[] pngExports =
            [
                ("favicon-16x16.png", 16),
                ("favicon-32x32.png", 32),
                ("apple-touch-icon.png", 180),
                ("android-chrome-192x192.png", 192),
                ("android-chrome-512x512.png", 512)
            ];

            foreach (var (name, size) in pngExports)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var targetPath = Path.Combine(outDir, name);
                using var frame = RenderSquareFrame(source, size);
                frame.Format = MagickFormat.Png;
                frame.Write(targetPath);
                outputs.Add(targetPath);
                totalOutputBytes += new FileInfo(targetPath).Length;
            }

            var manifestPath = Path.Combine(outDir, "site.webmanifest");
            var manifestJson = """
            {
              "name": "",
              "short_name": "",
              "icons": [
                { "src": "/android-chrome-192x192.png", "sizes": "192x192", "type": "image/png" },
                { "src": "/android-chrome-512x512.png", "sizes": "512x512", "type": "image/png" }
              ],
              "theme_color": "#ffffff",
              "background_color": "#ffffff",
              "display": "standalone"
            }
            """;
            await File.WriteAllTextAsync(manifestPath, manifestJson, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            outputs.Add(manifestPath);
            totalOutputBytes += new FileInfo(manifestPath).Length;
        }

        progress?.Report(new ConversionProgress(1d, "Done"));

        return new ConversionResult(
            Succeeded: true,
            OutputPaths: outputs,
            InputBytes: inputBytes,
            OutputBytes: totalOutputBytes,
            Summary: $"Created '{Path.GetFileName(request.OutputPath)}' with {sizes.Count} frame(s)" + (webPack ? " + web favicon pack." : "."),
            Metadata: new Dictionary<string, string>
            {
                ["frameCount"] = sizes.Count.ToString(CultureInfo.InvariantCulture),
                ["sizes"] = string.Join(",", sizes),
                ["webPack"] = webPack ? "true" : "false"
            });
    }

    private static MagickImage RenderSquareFrame(MagickImage source, uint size)
    {
        var frame = (MagickImage)source.Clone();
        frame.Alpha(AlphaAction.Set);
        frame.BackgroundColor = MagickColors.Transparent;
        frame.Resize(new MagickGeometry(size, size) { IgnoreAspectRatio = false });
        frame.Extent(size, size, Gravity.Center, MagickColors.Transparent);
        return frame;
    }

    private static IReadOnlyList<uint> ParseSizes(string raw) =>
        raw.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0u)
            .Where(v => v is >= 1 and <= 256)
            .Distinct()
            .OrderBy(v => v)
            .ToArray();
}
