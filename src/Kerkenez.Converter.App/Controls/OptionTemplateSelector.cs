using System.Windows;
using System.Windows.Controls;
using Kerkenez.Converter.App.ViewModels;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.App.Controls;

public sealed class OptionTemplateSelector : DataTemplateSelector
{
    public DataTemplate? BooleanTemplate { get; set; }
    public DataTemplate? EnumTemplate { get; set; }
    public DataTemplate? ColorTemplate { get; set; }
    public DataTemplate? MultilineTemplate { get; set; }
    public DataTemplate? NumericTemplate { get; set; }
    public DataTemplate? FilePathTemplate { get; set; }
    public DataTemplate? TextTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
    {
        if (item is not OptionFieldViewModel field)
        {
            return base.SelectTemplate(item, container);
        }

        return field.Kind switch
        {
            ToolOptionKind.Boolean => BooleanTemplate ?? TextTemplate,
            ToolOptionKind.Enum or ToolOptionKind.Theme => EnumTemplate ?? TextTemplate,
            ToolOptionKind.Color => ColorTemplate ?? TextTemplate,
            ToolOptionKind.MultilineText => MultilineTemplate ?? TextTemplate,
            ToolOptionKind.Integer or ToolOptionKind.Double => NumericTemplate ?? TextTemplate,
            ToolOptionKind.FilePath => FilePathTemplate ?? TextTemplate,
            _ => TextTemplate
        };
    }
}
