using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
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

        Choices = definition.Choices is { Count: > 0 }
            ? definition.Choices
            : AllowedValues.Select(v => new ToolOptionChoice(v, v)).ToList();

        if (definition.Kind is ToolOptionKind.Enum or ToolOptionKind.Theme && Choices.Count > 0)
        {
            var matched = Choices.FirstOrDefault(c => string.Equals(c.Value, _textValue, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                _textValue = matched.Value;
            }
        }

        var choicesView = new ListCollectionView(Choices.ToList());
        if (Choices.Any(c => !string.IsNullOrWhiteSpace(c.Group)))
        {
            choicesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ToolOptionChoice.Group)));
        }
        OptionChoicesView = choicesView;
    }

    public ToolOptionDefinition Definition { get; }
    public string Key => Definition.Key;
    public string Label => Definition.Label;
    public string Description => Definition.Description;
    public ToolOptionKind Kind => Definition.Kind;
    public string? GroupName => Definition.Group;
    public string? VisibleWhenOptionKey => Definition.VisibleWhenOptionKey;
    public string? VisibleWhenOptionValue => Definition.VisibleWhenOptionValue;
    public IReadOnlyList<string> AllowedValues => Definition.AllowedValues ?? [];
    public IReadOnlyList<ToolOptionChoice> Choices { get; private set; }
    public ICollectionView OptionChoicesView { get; private set; }

    public void UpdateChoices(IReadOnlyList<ToolOptionChoice> newChoices)
    {
        ArgumentNullException.ThrowIfNull(newChoices);
        var preservedValue = TextValue;
        Choices = newChoices;
        var choicesView = new ListCollectionView(newChoices.ToList());
        if (newChoices.Any(c => !string.IsNullOrWhiteSpace(c.Group)))
        {
            choicesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ToolOptionChoice.Group)));
        }
        OptionChoicesView = choicesView;
        OnPropertyChanged(nameof(Choices));
        OnPropertyChanged(nameof(OptionChoicesView));
        if (!string.IsNullOrEmpty(preservedValue))
        {
            TextValue = preservedValue;
        }
        OnPropertyChanged(nameof(SelectedChoiceSummary));
        OnPropertyChanged(nameof(HasSelectedChoiceSummary));
    }

    public string SelectedChoiceSummary =>
        Choices.FirstOrDefault(c => string.Equals(c.Value, TextValue, StringComparison.OrdinalIgnoreCase))?.Description ?? string.Empty;

    public bool HasSelectedChoiceSummary => !string.IsNullOrWhiteSpace(SelectedChoiceSummary);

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

    [ObservableProperty]
    private bool _isConditionMet = true;

    [ObservableProperty]
    private bool _isGroupCollapsed;

    [ObservableProperty]
    private bool _isGroupHeaderStart;

    [ObservableProperty]
    private string _groupHeaderTitle = string.Empty;

    [ObservableProperty]
    private bool _isGroupExpanded = true;

    public bool IsVisible => IsConditionMet && !IsGroupCollapsed;

    partial void OnIsConditionMetChanged(bool value) => OnPropertyChanged(nameof(IsVisible));
    partial void OnIsGroupCollapsedChanged(bool value) => OnPropertyChanged(nameof(IsVisible));

    partial void OnTextValueChanged(string value)
    {
        if (Kind == ToolOptionKind.Boolean && bool.TryParse(value, out var parsed) && parsed != BoolValue)
        {
            BoolValue = parsed;
        }
        OnPropertyChanged(nameof(SelectedChoiceSummary));
        OnPropertyChanged(nameof(HasSelectedChoiceSummary));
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
