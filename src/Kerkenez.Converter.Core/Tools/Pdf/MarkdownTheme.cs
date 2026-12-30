using System.Text;
using System.Text.Json;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed record MarkdownTheme(
    string Name,
    string PageBackground,
    string BodyText,
    string Heading1Color,
    string Heading2Color,
    string Heading3Color,
    string Heading4To6Color,
    string LinkColor,
    string InlineCodeText,
    string InlineCodeBackground,
    string CodeBlockText,
    string CodeBlockBackground,
    string BlockquoteBorder,
    string BlockquoteBackground,
    string BlockquoteText,
    string TableHeaderBackground,
    string TableHeaderText,
    string TableBorderColor,
    string TableStripeBackground,
    string HorizontalRuleColor,
    string FontFamily = "Segoe UI, Arial, sans-serif",
    string MonoFontFamily = "Consolas, Courier New, monospace",
    int FontSizePx = 14,
    double LineHeight = 1.6,
    string PageSize = "A4",
    int MarginMm = 16);

public static class MarkdownThemePresets
{
    public static MarkdownTheme Light { get; } = new(
        Name: "light",
        PageBackground: "#FFFFFF",
        BodyText: "#1F2937",
        Heading1Color: "#111827",
        Heading2Color: "#1F2937",
        Heading3Color: "#374151",
        Heading4To6Color: "#4B5563",
        LinkColor: "#2563EB",
        InlineCodeText: "#BE185D",
        InlineCodeBackground: "#F3F4F6",
        CodeBlockText: "#1F2937",
        CodeBlockBackground: "#F8FAFC",
        BlockquoteBorder: "#CBD5E1",
        BlockquoteBackground: "#F8FAFC",
        BlockquoteText: "#475569",
        TableHeaderBackground: "#F1F5F9",
        TableHeaderText: "#0F172A",
        TableBorderColor: "#CBD5E1",
        TableStripeBackground: "#F8FAFC",
        HorizontalRuleColor: "#E2E8F0");

    public static MarkdownTheme Dark { get; } = new(
        Name: "dark",
        PageBackground: "#0F172A",
        BodyText: "#E2E8F0",
        Heading1Color: "#F8FAFC",
        Heading2Color: "#E2E8F0",
        Heading3Color: "#CBD5E1",
        Heading4To6Color: "#94A3B8",
        LinkColor: "#38BDF8",
        InlineCodeText: "#F472B6",
        InlineCodeBackground: "#1E293B",
        CodeBlockText: "#E2E8F0",
        CodeBlockBackground: "#1E293B",
        BlockquoteBorder: "#38BDF8",
        BlockquoteBackground: "#1E293B",
        BlockquoteText: "#CBD5E1",
        TableHeaderBackground: "#1E293B",
        TableHeaderText: "#F8FAFC",
        TableBorderColor: "#334155",
        TableStripeBackground: "#162032",
        HorizontalRuleColor: "#334155");

    public static MarkdownTheme Sepia { get; } = new(
        Name: "sepia",
        PageBackground: "#FBF0D9",
        BodyText: "#3E2C1C",
        Heading1Color: "#2C1D11",
        Heading2Color: "#3E2C1C",
        Heading3Color: "#5C4033",
        Heading4To6Color: "#6B4F3A",
        LinkColor: "#9A3412",
        InlineCodeText: "#7C2D12",
        InlineCodeBackground: "#EFE0C3",
        CodeBlockText: "#3E2C1C",
        CodeBlockBackground: "#F2E4C9",
        BlockquoteBorder: "#B45309",
        BlockquoteBackground: "#F4E8D1",
        BlockquoteText: "#5C4033",
        TableHeaderBackground: "#E8D5B5",
        TableHeaderText: "#2C1D11",
        TableBorderColor: "#CBB492",
        TableStripeBackground: "#F6EAD4",
        HorizontalRuleColor: "#D6C1A0",
        FontFamily: "Georgia, Times New Roman, serif");

    public static MarkdownTheme GitHub { get; } = new(
        Name: "github",
        PageBackground: "#FFFFFF",
        BodyText: "#1F2328",
        Heading1Color: "#1F2328",
        Heading2Color: "#1F2328",
        Heading3Color: "#1F2328",
        Heading4To6Color: "#656D76",
        LinkColor: "#0969DA",
        InlineCodeText: "#1F2328",
        InlineCodeBackground: "#EFF1F3",
        CodeBlockText: "#1F2328",
        CodeBlockBackground: "#F6F8FA",
        BlockquoteBorder: "#D0D7DE",
        BlockquoteBackground: "#FFFFFF",
        BlockquoteText: "#656D76",
        TableHeaderBackground: "#F6F8FA",
        TableHeaderText: "#1F2328",
        TableBorderColor: "#D0D7DE",
        TableStripeBackground: "#F6F8FA",
        HorizontalRuleColor: "#D8DEE4");

    public static MarkdownTheme Academic { get; } = new(
        Name: "academic",
        PageBackground: "#FFFFFF",
        BodyText: "#1A1A1A",
        Heading1Color: "#0F172A",
        Heading2Color: "#1E3A5F",
        Heading3Color: "#334155",
        Heading4To6Color: "#475569",
        LinkColor: "#1E3A8A",
        InlineCodeText: "#1E293B",
        InlineCodeBackground: "#F1F5F9",
        CodeBlockText: "#111827",
        CodeBlockBackground: "#F8FAFC",
        BlockquoteBorder: "#1E3A5F",
        BlockquoteBackground: "#F8FAFC",
        BlockquoteText: "#334155",
        TableHeaderBackground: "#1E3A5F",
        TableHeaderText: "#FFFFFF",
        TableBorderColor: "#94A3B8",
        TableStripeBackground: "#F1F5F9",
        HorizontalRuleColor: "#94A3B8",
        FontFamily: "Times New Roman, Georgia, serif",
        FontSizePx: 13,
        LineHeight: 1.55);

    public static IReadOnlyList<MarkdownTheme> All { get; } =
        [Light, Dark, Sepia, GitHub, Academic];

    public static MarkdownTheme? TryGet(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? Light
            : All.FirstOrDefault(t => string.Equals(t.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
}

public static class MarkdownThemeStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static string GetDefaultThemesDirectory() =>
        Path.Combine(AppIdentity.GetRoamingDataDirectory(), "themes");

    private static string GetLegacyThemesDirectory() =>
        Path.Combine(AppIdentity.GetAppDataDirectory(), "themes");

    public static MarkdownTheme Resolve(string? themeNameOrJsonPath, string? themesDirectoryOverride = null)
    {
        if (string.IsNullOrWhiteSpace(themeNameOrJsonPath))
        {
            return MarkdownThemePresets.Light;
        }

        var trimmed = themeNameOrJsonPath.Trim();

        // Direct JSON file path
        if (File.Exists(trimmed))
        {
            var json = File.ReadAllText(trimmed, Encoding.UTF8);
            return JsonSerializer.Deserialize<MarkdownTheme>(json, JsonOptions)
                ?? throw new InvalidDataException($"Theme JSON '{trimmed}' could not be parsed.");
        }

        // Built-in preset
        var preset = MarkdownThemePresets.TryGet(trimmed);
        if (preset is not null)
        {
            return preset;
        }

        // Saved user theme profile by name (roaming first, then legacy local fallback)
        var fileName = SanitizeFileName(trimmed) + ".json";
        var dir = themesDirectoryOverride ?? GetDefaultThemesDirectory();
        var savedPath = Path.Combine(dir, fileName);
        if (File.Exists(savedPath))
        {
            var json = File.ReadAllText(savedPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<MarkdownTheme>(json, JsonOptions)
                ?? throw new InvalidDataException($"Saved theme '{savedPath}' could not be parsed.");
        }

        if (themesDirectoryOverride is null)
        {
            var legacyPath = Path.Combine(GetLegacyThemesDirectory(), fileName);
            if (File.Exists(legacyPath))
            {
                var json = File.ReadAllText(legacyPath, Encoding.UTF8);
                return JsonSerializer.Deserialize<MarkdownTheme>(json, JsonOptions)
                    ?? throw new InvalidDataException($"Saved theme '{legacyPath}' could not be parsed.");
            }
        }

        throw new ArgumentException(
            $"Unknown Markdown theme '{trimmed}'. Built-in presets: {string.Join(", ", MarkdownThemePresets.All.Select(t => t.Name))}.");
    }

    public static string Save(MarkdownTheme theme, string? themesDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var dir = themesDirectoryOverride ?? GetDefaultThemesDirectory();
        Directory.CreateDirectory(dir);
        var fileName = SanitizeFileName(theme.Name) + ".json";
        var target = Path.Combine(dir, fileName);
        File.WriteAllText(target, JsonSerializer.Serialize(theme, JsonOptions), new UTF8Encoding(false));
        return target;
    }

    public static IReadOnlyList<string> ListAvailableNames(string? themesDirectoryOverride = null)
    {
        var names = new List<string>(MarkdownThemePresets.All.Select(t => t.Name));
        void ScanDir(string dir)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(name);
                }
            }
        }

        ScanDir(themesDirectoryOverride ?? GetDefaultThemesDirectory());
        if (themesDirectoryOverride is null)
        {
            ScanDir(GetLegacyThemesDirectory());
        }

        return names;
    }

    private static string SanitizeFileName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = raw.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return chars.Length == 0 ? "custom" : new string(chars);
    }
}
