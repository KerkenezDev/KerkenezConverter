using System.Globalization;
using System.Text;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Batch;

public static class CliCommandFormatter
{
    public static string FormatCommand(
        IConversionTool tool,
        IReadOnlyList<string> inputs,
        string? outputPath,
        ToolOptionValues options,
        bool recursive = false,
        bool overwrite = false,
        bool dryRun = false,
        bool json = false)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(options);

        var sb = new StringBuilder();
        sb.Append(AppIdentity.CliName);
        sb.Append(' ');
        sb.Append(tool.Metadata.CliCommand);

        foreach (var input in inputs)
        {
            if (string.IsNullOrWhiteSpace(input)) continue;
            sb.Append(' ');
            sb.Append(QuoteIfNeeded(input));
        }

        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            sb.Append(" --output ");
            sb.Append(QuoteIfNeeded(outputPath));
        }

        foreach (var def in tool.Metadata.Options)
        {
            if (!options.TryGetRaw(def.Key, out var raw) || raw is null)
            {
                continue;
            }

            if (ValuesEqual(raw, def.DefaultValue))
            {
                continue;
            }

            if (def.Kind == ToolOptionKind.Boolean)
            {
                var flagVal = options.GetBool(def.Key);
                sb.Append(" --");
                sb.Append(def.Key);
                if (!flagVal)
                {
                    sb.Append(" false");
                }
            }
            else
            {
                var formatted = raw switch
                {
                    IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                    _ => raw.ToString() ?? string.Empty
                };

                sb.Append(" --");
                sb.Append(def.Key);
                sb.Append(' ');
                sb.Append(QuoteIfNeeded(formatted));
            }
        }

        if (recursive) sb.Append(" --recursive");
        if (overwrite) sb.Append(" --overwrite");
        if (dryRun) sb.Append(" --dry-run");
        if (json) sb.Append(" --json");

        return sb.ToString();
    }

    private static bool ValuesEqual(object current, object? defaultValue)
    {
        if (defaultValue is null) return false;
        if (Equals(current, defaultValue)) return true;

        var cs = current is IFormattable cf
            ? cf.ToString(null, CultureInfo.InvariantCulture)
            : current.ToString();
        var ds = defaultValue is IFormattable df
            ? df.ToString(null, CultureInfo.InvariantCulture)
            : defaultValue.ToString();

        return string.Equals(cs, ds, StringComparison.OrdinalIgnoreCase);
    }

    private static string QuoteIfNeeded(string value)
    {
        if (value.Length == 0) return "\"\"";

        var needsQuotes = value.Any(c => char.IsWhiteSpace(c) || c == '"' || c == '&' || c == '|' || c == '^');
        if (!needsQuotes) return value;

        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }
}
