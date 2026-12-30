using System.Text;
using System.Text.RegularExpressions;
using Kerkenez.Converter.Core.Tools.Pdf;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Kerkenez.Converter.Core.Tools.Ocr;

public static partial class InvisiblePdfTextInjector
{
    [GeneratedRegex(@"\bBT\b")]
    private static partial Regex BeginTextRegex();

    [GeneratedRegex(@"\bET\b")]
    private static partial Regex EndTextRegex();

    /// <summary>
    /// Draws OCR words at scaled coordinates and patches the appended PDF content stream
    /// to use true PDF invisible text rendering mode (<c>3 Tr</c>) instead of alpha=0.
    /// </summary>
    public static void InjectInvisibleTextLayer(PdfPage page, OcrPageResult ocr)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(ocr);

        if (ocr.Lines.Count == 0 || ocr.ImageWidth <= 0 || ocr.ImageHeight <= 0)
        {
            return;
        }

        PdfFontBootstrap.EnsureInitialized();

        var existingContentCount = page.Contents.Elements.Count;
        var scaleX = page.Width.Point / ocr.ImageWidth;
        var scaleY = page.Height.Point / ocr.ImageHeight;

        using (var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append))
        {
            foreach (var line in ocr.Lines)
            {
                foreach (var word in line.Words)
                {
                    if (string.IsNullOrWhiteSpace(word.Text)) continue;

                    var fontSizePt = Math.Max(4.0, word.Height * scaleY * 0.92);
                    var font = new XFont("Segoe UI", fontSizePt, XFontStyleEx.Regular);
                    var xPt = word.X * scaleX;
                    var baselineYPt = (word.Y + word.Height * 0.85) * scaleY;

                    gfx.DrawString(word.Text, font, XBrushes.Black, new XPoint(xPt, baselineYPt));
                }
            }
        }

        // Patch newly appended content stream(s) to wrap every BT..ET block with 3 Tr (invisible text) / 0 Tr.
        for (var i = existingContentCount; i < page.Contents.Elements.Count; i++)
        {
            var content = page.Contents.Elements.GetObject(i) as PdfDictionary;
            if (content?.Stream?.Value is null) continue;

            byte[] rawBytes;
            try
            {
                rawBytes = content.Stream.UnfilteredValue;
            }
            catch
            {
                rawBytes = content.Stream.Value;
            }

            var text = Encoding.Latin1.GetString(rawBytes);
            if (!text.Contains("BT", StringComparison.Ordinal)) continue;

            var patched = BeginTextRegex().Replace(text, "BT 3 Tr");
            patched = EndTextRegex().Replace(patched, "0 Tr ET");

            var patchedBytes = Encoding.Latin1.GetBytes(patched);
            content.Stream.Value = patchedBytes;
            content.Elements.Remove("/Filter");
            content.Elements.Remove("/DecodeParms");
            content.Elements.SetInteger("/Length", patchedBytes.Length);
        }
    }
}
