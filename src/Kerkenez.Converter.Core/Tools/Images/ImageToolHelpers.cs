using ImageMagick;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools.Images;

internal static class ImageToolHelpers
{
    public static readonly string[] SupportedInputExtensions =
    [
        ".png", ".jpg", ".jpeg", ".webp", ".avif", ".heic", ".heif",
        ".bmp", ".tif", ".tiff", ".gif", ".svg", ".ico"
    ];

    public static readonly string[] OutputFormatValues =
    [
        "png", "jpg", "webp", "avif", "heic", "bmp", "tiff", "gif"
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> OutputFormatChoices =
    [
        new("webp", "WebP", Group: "Modern Web", Details: "Small · Alpha"),
        new("avif", "AVIF", Group: "Modern Web", Details: "Smallest · Alpha"),
        new("heic", "HEIC", Group: "Modern Web", Details: "Apple · Alpha"),
        new("png", "PNG", Group: "Standard", Details: "Lossless · Alpha"),
        new("jpg", "JPG", Group: "Standard", Details: "Photo · No alpha"),
        new("gif", "GIF", Group: "Standard", Details: "256 colors"),
        new("bmp", "BMP", Group: "Standard", Details: "Uncompressed"),
        new("tiff", "TIFF", Group: "Standard", Details: "Print / Archive")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> LossyCompressFormatChoices =
    [
        new("auto", "Auto", Details: "Keep format"),
        new("jpg", "JPG", Details: "Photo"),
        new("webp", "WebP", Details: "Modern web"),
        new("avif", "AVIF", Details: "Smallest")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> SimpleImageFormatChoices =
    [
        new("png", "PNG", Details: "Lossless"),
        new("jpg", "JPG", Details: "Smaller"),
        new("webp", "WebP", Details: "Modern")
    ];

    public static (MagickFormat Format, string Extension, bool SupportsAlpha) ResolveFormat(string formatName) =>
        formatName.Trim().ToLowerInvariant() switch
        {
            "png" => (MagickFormat.Png, ".png", true),
            "jpg" or "jpeg" => (MagickFormat.Jpeg, ".jpg", false),
            "webp" => (MagickFormat.WebP, ".webp", true),
            "avif" => (MagickFormat.Avif, ".avif", true),
            "heic" or "heif" => (MagickFormat.Heic, ".heic", true),
            "bmp" => (MagickFormat.Bmp, ".bmp", false),
            "tif" or "tiff" => (MagickFormat.Tiff, ".tiff", true),
            "gif" => (MagickFormat.Gif, ".gif", true),
            _ => throw new ArgumentException($"Unsupported image format '{formatName}'.")
        };

    public static MagickImage ReadImage(string path, int svgDpi = 192)
    {
        var ext = Path.GetExtension(path);
        var isSvg = string.Equals(ext, ".svg", StringComparison.OrdinalIgnoreCase);

        MagickImage image;
        if (isSvg)
        {
            var settings = new MagickReadSettings
            {
                Density = new Density(Math.Clamp(svgDpi, 36, 1200)),
                BackgroundColor = MagickColors.Transparent,
                Format = MagickFormat.Svg
            };
            image = new MagickImage(path, settings);
        }
        else
        {
            image = new MagickImage(path);
        }

        image.AutoOrient();
        return image;
    }

    public static void FlattenIfOpaqueFormat(MagickImage image, bool targetSupportsAlpha, string backgroundHex)
    {
        if (targetSupportsAlpha || !image.HasAlpha)
        {
            return;
        }

        var bgColor = ParseColor(backgroundHex);
        using var canvas = new MagickImage(bgColor, image.Width, image.Height);
        canvas.Composite(image, CompositeOperator.Over);
        canvas.Alpha(AlphaAction.Off);

        var bytes = canvas.ToByteArray(MagickFormat.Bmp);
        image.Read(bytes);
        image.Alpha(AlphaAction.Off);
    }

    public static MagickColor ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return MagickColors.White;
        }

        try
        {
            return new MagickColor(hex.Trim());
        }
        catch
        {
            return MagickColors.White;
        }
    }

    public static string ResolveSingleFileOutputPath(
        string inputPath,
        string? outputDirectoryOrFile,
        string targetExtension,
        string? fileNameSuffix = null)
    {
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        var fileName = $"{stem}{fileNameSuffix}{targetExtension}";

        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            var dir = Path.GetDirectoryName(inputPath) ?? Environment.CurrentDirectory;
            return Path.Combine(dir, fileName);
        }

        var trimmed = outputDirectoryOrFile.Trim();
        var isDirectory = Directory.Exists(trimmed)
            || trimmed.EndsWith(Path.DirectorySeparatorChar)
            || trimmed.EndsWith(Path.AltDirectorySeparatorChar)
            || !Path.HasExtension(trimmed);

        if (isDirectory)
        {
            return Path.Combine(Path.GetFullPath(trimmed), fileName);
        }

        return Path.GetFullPath(trimmed);
    }

    public static void EnsureParentDirectory(string filePath)
    {
        var parent = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }
    }
}
