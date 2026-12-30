using System.Runtime.InteropServices.WindowsRuntime;
using ImageMagick;
using Kerkenez.Converter.Core.Tools.Images;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Kerkenez.Converter.Core.Tools.Ocr;

public interface IWindowsOcrService
{
    Task<OcrPageResult> RecognizeAsync(
        MagickImage image,
        string? languageTag = null,
        CancellationToken cancellationToken = default);
}

public sealed class WinRtWindowsOcrService : IWindowsOcrService
{
    public async Task<OcrPageResult> RecognizeAsync(
        MagickImage image,
        string? languageTag = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        cancellationToken.ThrowIfCancellationRequested();

        var engine = CreateEngine(languageTag);

        using var work = (MagickImage)image.Clone();
        ImageToolHelpers.FlattenIfOpaqueFormat(work, targetSupportsAlpha: false, "#FFFFFF");

        var width = (int)work.Width;
        var height = (int)work.Height;
        var bgraBytes = work.GetPixels().ToByteArray(PixelMapping.BGRA)
            ?? throw new InvalidOperationException("Failed to extract BGRA pixel buffer for OCR.");

        using var bitmap = new SoftwareBitmap(
            BitmapPixelFormat.Bgra8,
            width,
            height,
            BitmapAlphaMode.Premultiplied);
        bitmap.CopyFromBuffer(bgraBytes.AsBuffer());

        cancellationToken.ThrowIfCancellationRequested();
        var result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken).ConfigureAwait(false);

        var lines = new List<OcrLineResult>(result.Lines.Count);
        foreach (var line in result.Lines)
        {
            var words = line.Words
                .Select(w => new OcrWordBox(
                    w.Text,
                    w.BoundingRect.X,
                    w.BoundingRect.Y,
                    w.BoundingRect.Width,
                    w.BoundingRect.Height))
                .ToArray();

            lines.Add(new OcrLineResult(line.Text, words));
        }

        var fullText = string.Join(Environment.NewLine, lines.Select(l => l.Text));
        return new OcrPageResult(fullText, engine.RecognizerLanguage.LanguageTag, width, height, lines);
    }

    private static OcrEngine CreateEngine(string? languageTag)
    {
        var available = OcrEngine.AvailableRecognizerLanguages;
        if (available.Count == 0)
        {
            throw new InvalidOperationException(
                "No Windows OCR language packs are installed. Install via Settings -> Time & Language -> Language & region (or PowerShell: Install-Language en-US / tr-TR).");
        }

        if (!string.IsNullOrWhiteSpace(languageTag))
        {
            var lang = new Language(languageTag.Trim());
            var exact = OcrEngine.TryCreateFromLanguage(lang);
            if (exact is not null)
            {
                return exact;
            }

            var installedTags = string.Join(", ", available.Select(l => l.LanguageTag));
            throw new InvalidOperationException(
                $"Windows OCR language pack '{languageTag}' is not installed. Available: {installedTags}");
        }

        return OcrEngine.TryCreateFromUserProfileLanguages()
            ?? OcrEngine.TryCreateFromLanguage(available[0])
            ?? throw new InvalidOperationException("Unable to initialize Windows OCR engine.");
    }
}
