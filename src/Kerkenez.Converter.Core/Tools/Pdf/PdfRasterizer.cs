using Docnet.Core;
using Docnet.Core.Models;
using ImageMagick;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public static class PdfRasterizer
{
    private static readonly object PdfiumGate = new();

    public static int GetPageCount(string pdfPath)
    {
        lock (PdfiumGate)
        {
            using var docReader = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(1080, 1920));
            return docReader.GetPageCount();
        }
    }

    public static MagickImage RenderPageToMagickImage(string pdfPath, int pageIndexZeroBased, int dpi = 150)
    {
        var clampedDpi = Math.Clamp(dpi, 72, 600);
        // Estimate canvas from standard PDF points via PdfPig first, then scale smoothly by DPI.
        double widthPt = 595.28;
        double heightPt = 841.89;
        using (var pig = UglyToad.PdfPig.PdfDocument.Open(pdfPath))
        {
            var page = pig.GetPage(pageIndexZeroBased + 1);
            if (page.Width > 0 && page.Height > 0)
            {
                widthPt = page.Width;
                heightPt = page.Height;
            }
        }

        var targetW = Math.Max(16, (int)Math.Round(widthPt * clampedDpi / 72.0));
        var targetH = Math.Max(16, (int)Math.Round(heightPt * clampedDpi / 72.0));

        byte[] bgra;
        int renderedW;
        int renderedH;

        var minDim = Math.Min(targetW, targetH);
        var maxDim = Math.Max(targetW, targetH);

        lock (PdfiumGate)
        {
            using var docReader = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(minDim, maxDim));
            using var pageReader = docReader.GetPageReader(pageIndexZeroBased);
            bgra = pageReader.GetImage();
            renderedW = pageReader.GetPageWidth();
            renderedH = pageReader.GetPageHeight();
        }

        var settings = new PixelReadSettings((uint)renderedW, (uint)renderedH, StorageType.Char, PixelMapping.BGRA);
        using var rendered = new MagickImage();
        rendered.ReadPixels(bgra, settings);

        // Composite onto an opaque white background because PDFium leaves unpainted regions transparent.
        var flattened = new MagickImage(MagickColors.White, (uint)renderedW, (uint)renderedH);
        flattened.Composite(rendered, CompositeOperator.Over);
        flattened.Alpha(AlphaAction.Off);
        return flattened;
    }
}
