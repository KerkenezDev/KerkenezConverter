using System.Globalization;
using System.Text.RegularExpressions;

namespace Kerkenez.Converter.Core.Abstractions;

public enum ToolOptionKind
{
    Boolean,
    Integer,
    Double,
    String,
    Enum,
    Color,
    FilePath,
    DirectoryPath,
    MultilineText,
    Theme
}

public sealed record ToolOptionChoice(
    string Value,
    string Label,
    string? Group = null,
    string? Details = null,
    string? Description = null);

public sealed record ToolOptionDefinition(
    string Key,
    string Label,
    string Description,
    ToolOptionKind Kind,
    object? DefaultValue = null,
    IReadOnlyList<string>? AllowedValues = null,
    double? MinValue = null,
    double? MaxValue = null,
    bool Required = false,
    string? Group = null,
    IReadOnlyList<ToolOptionChoice>? Choices = null,
    string? VisibleWhenOptionKey = null,
    string? VisibleWhenOptionValue = null);

public sealed class ToolOptionValues
{
    public static ToolOptionValues Empty { get; } = new(new Dictionary<string, object?>());

    private readonly Dictionary<string, object?> _values;

    public ToolOptionValues(IReadOnlyDictionary<string, object?>? values = null)
    {
        _values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (values is not null)
        {
            foreach (var (k, v) in values)
            {
                _values[k] = v;
            }
        }
    }

    public IReadOnlyDictionary<string, object?> RawValues => _values;

    public bool TryGetRaw(string key, out object? value) => _values.TryGetValue(key, out value);

    public string? GetString(string key, string? defaultValue = null)
    {
        if (!_values.TryGetValue(key, out var raw) || raw is null)
        {
            return defaultValue;
        }

        return raw switch
        {
            string s => s,
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => raw.ToString() ?? defaultValue
        };
    }

    public bool GetBool(string key, bool defaultValue = false)
    {
        if (!_values.TryGetValue(key, out var raw) || raw is null)
        {
            return defaultValue;
        }

        return raw switch
        {
            bool b => b,
            string s when bool.TryParse(s, out var parsed) => parsed,
            _ => throw new FormatException($"Option '{key}' value '{raw}' is not a valid boolean.")
        };
    }

    public int GetInt(string key, int defaultValue = 0)
    {
        if (!_values.TryGetValue(key, out var raw) || raw is null)
        {
            return defaultValue;
        }

        return raw switch
        {
            int i => i,
            long l => checked((int)l),
            string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            IConvertible c => Convert.ToInt32(c, CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Option '{key}' value '{raw}' is not a valid integer.")
        };
    }

    public double GetDouble(string key, double defaultValue = 0d)
    {
        if (!_values.TryGetValue(key, out var raw) || raw is null)
        {
            return defaultValue;
        }

        return raw switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            string s when double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) => parsed,
            IConvertible c => Convert.ToDouble(c, CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Option '{key}' value '{raw}' is not a valid number.")
        };
    }

    public ToolOptionValues WithDefaults(IReadOnlyList<ToolOptionDefinition> definitions)
    {
        var merged = new Dictionary<string, object?>(_values, StringComparer.OrdinalIgnoreCase);
        foreach (var def in definitions)
        {
            if (!merged.ContainsKey(def.Key) && def.DefaultValue is not null)
            {
                merged[def.Key] = def.DefaultValue;
            }
        }

        return new ToolOptionValues(merged);
    }
}

public static partial class ToolOptionValidator
{
    [GeneratedRegex(@"^#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")]
    private static partial Regex HexColorRegex();

    public static IReadOnlyList<string> Validate(
        IReadOnlyList<ToolOptionDefinition> definitions,
        ToolOptionValues values)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(values);

        var errors = new List<string>();

        foreach (var def in definitions)
        {
            var hasValue = values.TryGetRaw(def.Key, out var raw) && raw is not null;
            if (!hasValue)
            {
                if (def.DefaultValue is not null)
                {
                    raw = def.DefaultValue;
                    hasValue = true;
                }
                else if (def.Required)
                {
                    errors.Add($"Option '{def.Key}' ({def.Label}) is required.");
                    continue;
                }
                else
                {
                    continue;
                }
            }

            if (raw is string strVal && string.IsNullOrWhiteSpace(strVal))
            {
                if (def.Required)
                {
                    errors.Add($"Option '{def.Key}' ({def.Label}) cannot be empty.");
                }
                continue;
            }

            switch (def.Kind)
            {
                case ToolOptionKind.Boolean:
                    if (raw is not bool && !(raw is string bs && bool.TryParse(bs, out _)))
                    {
                        errors.Add($"Option '{def.Key}' must be a boolean (true/false).");
                    }
                    break;

                case ToolOptionKind.Integer:
                    if (!TryConvertToInt(raw!, out var intVal))
                    {
                        errors.Add($"Option '{def.Key}' must be an integer.");
                        break;
                    }
                    if (def.MinValue.HasValue && intVal < def.MinValue.Value)
                    {
                        errors.Add($"Option '{def.Key}' must be >= {def.MinValue.Value}.");
                    }
                    if (def.MaxValue.HasValue && intVal > def.MaxValue.Value)
                    {
                        errors.Add($"Option '{def.Key}' must be <= {def.MaxValue.Value}.");
                    }
                    break;

                case ToolOptionKind.Double:
                    if (!TryConvertToDouble(raw!, out var dblVal) || double.IsNaN(dblVal) || double.IsInfinity(dblVal))
                    {
                        errors.Add($"Option '{def.Key}' must be a finite number.");
                        break;
                    }
                    if (def.MinValue.HasValue && dblVal < def.MinValue.Value)
                    {
                        errors.Add($"Option '{def.Key}' must be >= {def.MinValue.Value}.");
                    }
                    if (def.MaxValue.HasValue && dblVal > def.MaxValue.Value)
                    {
                        errors.Add($"Option '{def.Key}' must be <= {def.MaxValue.Value}.");
                    }
                    break;

                case ToolOptionKind.Enum:
                    var candidate = raw?.ToString() ?? string.Empty;
                    if (def.AllowedValues is { Count: > 0 })
                    {
                        if (!def.AllowedValues.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                        {
                            errors.Add($"Option '{def.Key}' value '{candidate}' is not valid. Allowed: {string.Join(", ", def.AllowedValues)}.");
                        }
                    }
                    else if (def.Choices is { Count: > 0 })
                    {
                        var allowed = def.Choices.Select(c => c.Value).ToArray();
                        if (!allowed.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                        {
                            errors.Add($"Option '{def.Key}' value '{candidate}' is not valid. Allowed: {string.Join(", ", allowed)}.");
                        }
                    }
                    break;

                case ToolOptionKind.Color:
                    var colorStr = raw?.ToString() ?? string.Empty;
                    if (!HexColorRegex().IsMatch(colorStr))
                    {
                        errors.Add($"Option '{def.Key}' value '{colorStr}' must be a hex color (#RGB, #RRGGBB, or #AARRGGBB).");
                    }
                    break;
            }
        }

        return errors;
    }

    private static bool TryConvertToInt(object raw, out int result)
    {
        switch (raw)
        {
            case int i:
                result = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                result = (int)l;
                return true;
            case string s:
                return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
            default:
                result = 0;
                return false;
        }
    }

    private static bool TryConvertToDouble(object raw, out double result)
    {
        switch (raw)
        {
            case double d:
                result = d;
                return true;
            case float f:
                result = f;
                return true;
            case int i:
                result = i;
                return true;
            case long l:
                result = l;
                return true;
            case string s:
                return double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out result);
            default:
                result = 0;
                return false;
        }
    }
}
