using ImageMagick;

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
