using CommunityToolkit.Mvvm.ComponentModel;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.App.ViewModels;

public sealed partial class ToolCardViewModel : ObservableObject
{
    public ToolCardViewModel(IConversionTool tool)
    {
        Tool = tool ?? throw new ArgumentNullException(nameof(tool));
    }

    public IConversionTool Tool { get; }
    public ToolMetadata Metadata => Tool.Metadata;
    public string Id => Metadata.Id;
    public string Title => Metadata.Title;
    public string Description => Metadata.Description;
    public ToolCategory Category => Metadata.Category;
    public ToolCardinality Cardinality => Metadata.Cardinality;
    public string CliCommand => Metadata.CliCommand;

    [ObservableProperty]
    private bool _isSelected;

    public string IconGlyph => Id switch
    {
        "img-format" => "\uE8B9",
        "img-compress" => "\uE740",
        "img-ico" => "\uE91B",
        "img-resize" => "\uE7A8",
        "img-strip-meta" => "\uE72E",
        "img-stitch" => "\uE80A",
        "pdf-from-images" => "\uEB9F",
        "pdf-merge" => "\uE8F1",
        "pdf-pages" => "\uE8C6",
        "pdf-to-images" => "\uE8B9",
        "pdf-compress" => "\uE740",
        "pdf-security" => "\uE72E",
        "pdf-watermark" => "\uE70F",
        "md-pdf" => "\uE8A5",
        "office-pdf" => "\uE8A1",
        "ocr-image" => "\uE8C1",
        "ocr-pdf" => "\uE721",
        "ai-transcribe" => "\uE720",
        "video-compress" => "\uE740",
        "audio-compress" => "\uE767",
        "video-format" => "\uE714",
        "video-trim" => "\uE8C6",
        "video-gif" => "\uE768",
        "video-audio" => "\uE8D6",
        "video-subtitles" => "\uE7F0",
        "audio-format" => "\uE8D6",
        "audio-merge" => "\uE8F1",
        "audio-extend" => "\uE8EE",
        "data-convert" => "\uE9F9",
        "util-qr" => "\uED14",
        "archive-extract" => "\uE8B7",
        "archive-convert" => "\uE7B8",
        "zip-pack" => "\uE7B8",
        "zip-extract" => "\uE8B7",
        "file-hash" => "\uE8D7",
        "text-hash" => "\uE8D7",
        "base64-file" => "\uE943",
        "base64-text" => "\uE943",
        _ => "\uE90F"
    };

    public string CardinalityBadge => Cardinality switch
    {
        ToolCardinality.OneToOne => "1 → 1",
        ToolCardinality.ManyToOne => "N → 1",
        ToolCardinality.OneToMany => "1 → N",
        ToolCardinality.NoFileInput => "Text / Input",
        _ => Cardinality.ToString()
    };

    public string SupportedExtensionsSummary => Metadata.SupportedExtensions.Count == 0
        ? "All files"
        : string.Join(", ", Metadata.SupportedExtensions);
}
