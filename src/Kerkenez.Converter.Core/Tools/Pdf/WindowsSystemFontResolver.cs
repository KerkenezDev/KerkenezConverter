using PdfSharp.Fonts;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class WindowsSystemFontResolver : IFontResolver
{
    private static readonly string FontsDirectory =
        Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

    public string DefaultFontName => "Segoe UI";

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        var key = familyName.Trim().ToLowerInvariant();
        var file = (key, bold, italic) switch
        {
            ("segoe ui", true, true) => "segoeuiz.ttf",
            ("segoe ui", true, false) => "segoeuib.ttf",
            ("segoe ui", false, true) => "segoeuii.ttf",
            ("segoe ui", false, false) => "segoeui.ttf",
            ("arial" or "helvetica", true, true) => "arialbi.ttf",
            ("arial" or "helvetica", true, false) => "arialbd.ttf",
            ("arial" or "helvetica", false, true) => "ariali.ttf",
            ("arial" or "helvetica", false, false) => "arial.ttf",
            ("calibri", true, true) => "calibriz.ttf",
            ("calibri", true, false) => "calibrib.ttf",
            ("calibri", false, true) => "calibrii.ttf",
            ("calibri", false, false) => "calibri.ttf",
            ("consolas", true, true) => "consolaz.ttf",
            ("consolas", true, false) => "consolab.ttf",
            ("consolas", false, true) => "consolai.ttf",
            ("consolas", false, false) => "consola.ttf",
            ("times new roman" or "times", true, true) => "timesbi.ttf",
            ("times new roman" or "times", true, false) => "timesbd.ttf",
            ("times new roman" or "times", false, true) => "timesi.ttf",
            ("times new roman" or "times", false, false) => "times.ttf",
            ("courier new" or "courier", true, true) => "courbi.ttf",
            ("courier new" or "courier", true, false) => "courbd.ttf",
            ("courier new" or "courier", false, true) => "couri.ttf",
            ("courier new" or "courier", false, false) => "cour.ttf",
            _ => "arial.ttf"
        };

        var candidatePath = Path.Combine(FontsDirectory, file);
        if (!File.Exists(candidatePath))
        {
            file = FallbackFontFile();
        }

        return new FontResolverInfo(file);
    }

    public byte[]? GetFont(string faceName)
    {
        var path = Path.Combine(FontsDirectory, faceName);
        if (File.Exists(path))
        {
            return File.ReadAllBytes(path);
        }

        var fallback = Path.Combine(FontsDirectory, FallbackFontFile());
        return File.Exists(fallback) ? File.ReadAllBytes(fallback) : null;
    }

    private static string FallbackFontFile()
    {
        foreach (var candidate in new[] { "arial.ttf", "segoeui.ttf", "calibri.ttf", "tahoma.ttf" })
        {
            if (File.Exists(Path.Combine(FontsDirectory, candidate)))
            {
                return candidate;
            }
        }

        var anyTtf = Directory.EnumerateFiles(FontsDirectory, "*.ttf").FirstOrDefault();
        return anyTtf is not null ? Path.GetFileName(anyTtf) : "arial.ttf";
    }
}

public static class PdfFontBootstrap
{
    private static readonly object Gate = new();

    public static void EnsureInitialized()
    {
        lock (Gate)
        {
            GlobalFontSettings.FontResolver ??= new WindowsSystemFontResolver();
        }
    }
}
