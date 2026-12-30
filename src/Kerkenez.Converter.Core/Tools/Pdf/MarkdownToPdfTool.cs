using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class MarkdownToPdfTool : IConversionTool
{
    public const string ToolId = "md-pdf";

    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _browserPathResolver;
    private readonly string? _themesDirectoryOverride;

    public MarkdownToPdfTool()
        : this(new ExternalProcessRunner(), browserPathResolver: null, themesDirectoryOverride: null)
    {
    }

    public MarkdownToPdfTool(
        IExternalProcessRunner processRunner,
        Func<string?>? browserPathResolver = null,
        string? themesDirectoryOverride = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _browserPathResolver = browserPathResolver ?? ResolveInstalledBrowserPath;
        _themesDirectoryOverride = themesDirectoryOverride;
    }

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.PdfAndDocuments,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Markdown to PDF",
        Description: "Renders Markdown to PDF offline with theme presets, per-element custom colors, tables, and local KaTeX.",
        CliCommand: "md pdf",
        CliAliases: ["pdfmymd"],
        SupportedExtensions: [".md", ".markdown", ".txt"],
        Options:
        [
            new ToolOptionDefinition("theme", "Theme preset / JSON", "Built-in preset (light, dark, sepia, github, academic), saved name, or JSON file path.", ToolOptionKind.Theme, "light", ["light", "dark", "sepia", "github", "academic"], Choices:
            [
                new("light", "Light", Details: "Clean white"),
                new("dark", "Dark", Details: "Night reading"),
                new("sepia", "Sepia", Details: "Warm paper"),
                new("github", "GitHub", Details: "Docs style"),
                new("academic", "Academic", Details: "Serif print")
            ]),
            new ToolOptionDefinition("page-size", "Page size", "PDF paper size.", ToolOptionKind.Enum, "A4", ["A4", "Letter", "Legal"], Choices:
            [
                new("A4", "A4", Details: "210 × 297 mm"),
                new("Letter", "Letter", Details: "8.5 × 11 in"),
                new("Legal", "Legal", Details: "8.5 × 14 in")
            ]),
            new ToolOptionDefinition("margin-mm", "Margin (mm)", "Page margin in millimeters.", ToolOptionKind.Integer, 16, MinValue: 0, MaxValue: 60),
            new ToolOptionDefinition("font-family", "Body font", "CSS font-family override (optional).", ToolOptionKind.String, ""),
            new ToolOptionDefinition("font-size", "Font size (px)", "Base body font size.", ToolOptionKind.Integer, 14, MinValue: 8, MaxValue: 32),
            new ToolOptionDefinition("page-bg", "Page background", "Override page background hex color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("text-color", "Body text", "Override body text hex color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("h1-color", "Heading 1 (H1)", "Override H1 color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("h2-color", "Heading 2 (H2)", "Override H2 color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("h3-color", "Heading 3 (H3)", "Override H3 color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("link-color", "Links", "Override hyperlink color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("inline-code-text", "Inline code text", "Override inline code text color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("inline-code-bg", "Inline code bg", "Override inline code background color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("code-text", "Code block text", "Override code block text color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("code-bg", "Code block bg", "Override code block background color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("quote-border", "Blockquote border", "Override blockquote accent border color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("quote-bg", "Blockquote bg", "Override blockquote background color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("table-header-bg", "Table header bg", "Override table header background color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("table-header-text", "Table header text", "Override table header text color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("table-border", "Table border", "Override table border color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("table-stripe", "Table stripe bg", "Override alternating row background color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("hr-color", "Horizontal rule", "Override <hr> divider color.", ToolOptionKind.Color, null, Group: "Colors"),
            new ToolOptionDefinition("save-theme", "Save custom theme as", "Optional name to save this customized theme JSON profile for reuse.", ToolOptionKind.String, "")
        ],
        RequiredDependencies: ["Edge / Chrome Headless"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Markdown file path is required.");
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ".pdf");
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var theme = BuildEffectiveTheme(request.Options);

        var saveThemeName = request.Options.GetString("save-theme", "");
        string? savedThemePath = null;
        if (!request.DryRun && !string.IsNullOrWhiteSpace(saveThemeName))
        {
            savedThemePath = MarkdownThemeStore.Save(theme with { Name = saveThemeName.Trim() }, _themesDirectoryOverride);
        }

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would render '{Path.GetFileName(inputPath)}' with theme '{theme.Name}' -> '{Path.GetFileName(request.OutputPath)}'.");
        }

        var browserPath = _browserPathResolver();
        if (string.IsNullOrWhiteSpace(browserPath))
        {
            return new ConversionResult(
                false,
                [],
                inputBytes,
                0,
                ErrorMessage: "No headless Chromium browser found. Install Microsoft Edge, Google Chrome, or Brave for Markdown-to-PDF.");
        }

        var markdown = await File.ReadAllTextAsync(inputPath, cancellationToken).ConfigureAwait(false);
        var html = MarkdownHtmlRenderer.RenderHtmlDocument(markdown, theme, Path.GetFileNameWithoutExtension(inputPath));

        var tempDir = Path.Combine(Path.GetTempPath(), "kconv-mdpdf-" + Guid.NewGuid().ToString("N"));
        var profileDir = Path.Combine(tempDir, "profile");
        var htmlPath = Path.Combine(tempDir, "document.html");
        Directory.CreateDirectory(profileDir);

        try
        {
            await File.WriteAllTextAsync(htmlPath, html, cancellationToken).ConfigureAwait(false);
            ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

            var outPdf = Path.GetFullPath(request.OutputPath);
            var fileUri = new Uri(htmlPath).AbsoluteUri;
            progress?.Report(new ConversionProgress(0.3, "Printing HTML to PDF via headless browser..."));

            var procResult = await _processRunner.RunAsync(
                new ProcessRunRequest(
                    browserPath,
                    [
                        "--headless=new",
                        "--disable-gpu",
                        "--no-first-run",
                        "--no-default-browser-check",
                        "--no-pdf-header-footer",
                        $"--user-data-dir={profileDir}",
                        $"--print-to-pdf={outPdf}",
                        fileUri
                    ],
                    Timeout: TimeSpan.FromSeconds(60)),
                cancellationToken).ConfigureAwait(false);

            if (procResult.TimedOut)
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "Headless browser timed out while rendering PDF.");
            }

            if (procResult.ExitCode != 0 || !File.Exists(outPdf))
            {
                var err = string.IsNullOrWhiteSpace(procResult.StandardError)
                    ? $"Browser exited with code {procResult.ExitCode}."
                    : procResult.StandardError.Trim();
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: err);
            }

            var outBytes = new FileInfo(outPdf).Length;
            var meta = new Dictionary<string, string>
            {
                ["theme"] = theme.Name,
                ["h1Color"] = theme.Heading1Color,
                ["pageBackground"] = theme.PageBackground
            };
            if (savedThemePath is not null)
            {
                meta["savedThemePath"] = savedThemePath;
            }

            progress?.Report(new ConversionProgress(1d, "Done"));
            return new ConversionResult(
                true,
                [outPdf],
                inputBytes,
                outBytes,
                $"Rendered '{Path.GetFileName(inputPath)}' with theme '{theme.Name}'.",
                Metadata: meta);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    public MarkdownTheme BuildEffectiveTheme(ToolOptionValues options)
    {
        var baseName = options.GetString("theme", "light");
        var theme = MarkdownThemeStore.Resolve(baseName, _themesDirectoryOverride);

        string Pick(string key, string fallback)
        {
            var val = options.GetString(key);
            return string.IsNullOrWhiteSpace(val) ? fallback : val.Trim();
        }

        return theme with
        {
            PageSize = Pick("page-size", theme.PageSize),
            MarginMm = options.TryGetRaw("margin-mm", out var m) && m is not null ? options.GetInt("margin-mm", theme.MarginMm) : theme.MarginMm,
            FontFamily = Pick("font-family", theme.FontFamily),
            FontSizePx = options.TryGetRaw("font-size", out var fs) && fs is not null ? options.GetInt("font-size", theme.FontSizePx) : theme.FontSizePx,
            PageBackground = Pick("page-bg", theme.PageBackground),
            BodyText = Pick("text-color", theme.BodyText),
            Heading1Color = Pick("h1-color", theme.Heading1Color),
            Heading2Color = Pick("h2-color", theme.Heading2Color),
            Heading3Color = Pick("h3-color", theme.Heading3Color),
            LinkColor = Pick("link-color", theme.LinkColor),
            InlineCodeText = Pick("inline-code-text", theme.InlineCodeText),
            InlineCodeBackground = Pick("inline-code-bg", theme.InlineCodeBackground),
            CodeBlockText = Pick("code-text", theme.CodeBlockText),
            CodeBlockBackground = Pick("code-bg", theme.CodeBlockBackground),
            BlockquoteBorder = Pick("quote-border", theme.BlockquoteBorder),
            BlockquoteBackground = Pick("quote-bg", theme.BlockquoteBackground),
            TableHeaderBackground = Pick("table-header-bg", theme.TableHeaderBackground),
            TableHeaderText = Pick("table-header-text", theme.TableHeaderText),
            TableBorderColor = Pick("table-border", theme.TableBorderColor),
            TableStripeBackground = Pick("table-stripe", theme.TableStripeBackground),
            HorizontalRuleColor = Pick("hr-color", theme.HorizontalRuleColor)
        };
    }

    private static string? ResolveInstalledBrowserPath()
    {
        var report = new DependencyDetector().DetectAsync().GetAwaiter().GetResult();
        return report.Items.FirstOrDefault(i => i.Kind == DependencyKind.EdgeOrChromeHeadless)?.ResolvedPath;
    }
}
