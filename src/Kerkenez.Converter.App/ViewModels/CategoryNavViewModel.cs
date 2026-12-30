using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.App.ViewModels;

public sealed partial class CategoryNavViewModel : ObservableObject
{
    public CategoryNavViewModel(
        ToolCategory category,
        string title,
        string iconGlyph,
        string description,
        IEnumerable<ToolCardViewModel> tools)
    {
        Category = category;
        Title = title;
        IconGlyph = iconGlyph;
        Description = description;
        Tools = new ObservableCollection<ToolCardViewModel>(tools);
    }

    public ToolCategory Category { get; }
    public string Title { get; }
    public string IconGlyph { get; }
    public string Description { get; }
    public ObservableCollection<ToolCardViewModel> Tools { get; }

    public int ToolCount => Tools.Count;
    public bool HasTools => Tools.Count > 0;
    public string ToolCountBadge => Tools.Count == 0 ? "Soon" : Tools.Count.ToString();

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;
}
