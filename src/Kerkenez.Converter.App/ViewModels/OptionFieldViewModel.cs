using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.App.ViewModels;

public sealed partial class OptionFieldViewModel : ObservableObject
{
    private readonly Action _onChanged;

    public static IReadOnlyList<string> QuickColorPresets { get; } =
    [
        "#111827", "#FFFFFF", "#2563EB", "#16A34A", "#D97706", "#DC2626", "#7C3AED", "#64748B"
    ];

    public OptionFieldViewModel(ToolOptionDefinition definition, Action onChanged)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));

        if (definition.Kind == ToolOptionKind.Boolean)
        {
            _boolValue = definition.DefaultValue is bool b && b;
            _textValue = _boolValue ? "true" : "false";
        }
        else
        {
            _textValue = definition.DefaultValue switch
            {
                null => string.Empty,
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => definition.DefaultValue.ToString() ?? string.Empty
            };
        }
    }

    public ToolOptionDefinition Definition { get; }
    public string Key => Definition.Key;
    public string Label => Definition.Label;
    public string Description => Definition.Description;
    public ToolOptionKind Kind => Definition.Kind;
    public IReadOnlyList<string> AllowedValues => Definition.AllowedValues ?? [];

    public string RangeHint => (Definition.MinValue, Definition.MaxValue) switch
    {
        (not null, not null) => $"Range: {Definition.MinValue} – {Definition.MaxValue}",
        (not null, null) => $"Min: {Definition.MinValue}",
        (null, not null) => $"Max: {Definition.MaxValue}",
        _ => string.Empty
    };

    [ObservableProperty]
    private string _textValue = string.Empty;

    [ObservableProperty]
    private bool _boolValue;

    partial void OnTextValueChanged(string value)
    {
        if (Kind == ToolOptionKind.Boolean && bool.TryParse(value, out var parsed) && parsed != BoolValue)
        {
            BoolValue = parsed;
        }
        _onChanged();
    }

    partial void OnBoolValueChanged(bool value)
    {
        if (Kind == ToolOptionKind.Boolean)
        {
            var next = value ? "true" : "false";
            if (!string.Equals(TextValue, next, StringComparison.OrdinalIgnoreCase))
            {
                TextValue = next;
            }
        }
        _onChanged();
    }

    [RelayCommand]
    private void ApplyPresetColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            TextValue = hex;
        }
    }

    public object? ToOptionValue()
    {
        return Kind switch
        {
            ToolOptionKind.Boolean => BoolValue,
            ToolOptionKind.Integer => int.TryParse(TextValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)
                ? i
                : TextValue,
            ToolOptionKind.Double => double.TryParse(TextValue, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d)
                ? d
                : TextValue,
            _ => string.IsNullOrWhiteSpace(TextValue) && !Definition.Required ? null : TextValue
        };
    }
}
