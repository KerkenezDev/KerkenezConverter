using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.App.ViewModels;

public sealed class ToolCardViewModel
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
