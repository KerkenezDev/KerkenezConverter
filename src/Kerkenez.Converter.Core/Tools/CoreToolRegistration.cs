using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;
using Kerkenez.Converter.Core.Tools.Media;
using Kerkenez.Converter.Core.Tools.Ocr;
using Kerkenez.Converter.Core.Tools.Pdf;
using Kerkenez.Converter.Core.Tools.Utilities;

namespace Kerkenez.Converter.Core.Tools;

public static class CoreToolRegistration
{
    public static ToolRegistry CreateDefaultRegistry()
    {
        return new ToolRegistry()
            // Phase 4: Image Suite
            .Register(new ImageFormatTool())
            .Register(new ImageCompressTool())
            .Register(new ImageIcoTool())
            .Register(new ImageResizeTool())
            .Register(new ImageStripMetadataTool())
            .Register(new ImageStitchTool())
            // Phase 5: PDF & Document Suite
            .Register(new ImageToPdfTool())
            .Register(new PdfMergeTool())
            .Register(new PdfPagesTool())
            .Register(new PdfToImagesTool())
            .Register(new PdfCompressTool())
            .Register(new PdfSecurityTool())
            .Register(new PdfWatermarkTool())
            .Register(new MarkdownToPdfTool())
            .Register(new OfficeToPdfTool())
            // Phase 6: OCR & AI Transcription Suite
            .Register(new OcrImageTool())
            .Register(new OcrPdfTool())
            .Register(new TranscribeMediaTool())
            // Phase 7: Video & Audio Suite (out-of-process FFmpeg / FFprobe)
            .Register(new VideoCompressTool())
            .Register(new AudioCompressTool())
            .Register(new VideoFormatTool())
            .Register(new VideoTrimTool())
            .Register(new VideoToGifTool())
            .Register(new VideoAudioTrackTool())
            .Register(new VideoSubtitleTool())
            .Register(new AudioFormatTool())
            .Register(new AudioMergeTool())
            .Register(new AudioExtendTool())
            // Phase 8: Data & Quick Utilities (Pure C# MIT/Apache-2.0)
            .Register(new DataConvertTool())
            .Register(new QrCodeTool())
            .Register(new ArchiveExtractTool())
            .Register(new ArchiveConvertTool())
            .Register(new FileHashTool())
            .Register(new Base64TextTool())
            // Phase 1: Vertical-Slice Utilities
            .Register(new Base64FileTool())
            .Register(new ZipPackTool())
            .Register(new ZipExtractTool())
            .Register(new TextHashTool());
    }
}
