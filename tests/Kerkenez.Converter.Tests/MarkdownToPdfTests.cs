using System.IO;
using System.Text.Json;
using Kerkenez.Converter.Cli;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Pdf;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class MarkdownToPdfTests : IDisposable
{
    private readonly string _root;

    public MarkdownToPdfTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-md-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ThemePresetsAndCustomStore_RoundTripCleanly()
    {
        Assert.Equal(5, MarkdownThemePresets.All.Count);
        foreach (var preset in MarkdownThemePresets.All)
        {
            Assert.NotNull(MarkdownThemePresets.TryGet(preset.Name));
        }

        var custom = MarkdownThemePresets.Dark with
        {
            Name = "My Ocean Theme",
            Heading1Color = "#38BDF8",
            TableHeaderBackground = "#0284C7"
        };

        var savedPath = MarkdownThemeStore.Save(custom, _root);
        Assert.True(File.Exists(savedPath));

        var loadedByName = MarkdownThemeStore.Resolve("My Ocean Theme", _root);
        Assert.Equal("#38BDF8", loadedByName.Heading1Color);
        Assert.Equal("#0284C7", loadedByName.TableHeaderBackground);

        var loadedByPath = MarkdownThemeStore.Resolve(savedPath, _root);
        Assert.Equal("#38BDF8", loadedByPath.Heading1Color);
    }

    [Fact]
    public void HtmlRenderer_AppliesPerElementColors_AndIsCompletelyOffline()
    {
        var tool = new MarkdownToPdfTool(new NoOpRunner(), () => @"C:\fake\msedge.exe", _root);
        var opts = new ToolOptionValues(new Dictionary<string, object?>
        {
            ["theme"] = "dark",
            ["page-bg"] = "#101820",
            ["h1-color"] = "#F43F5E",
            ["h2-color"] = "#38BDF8",
            ["link-color"] = "#A3E635",
            ["code-bg"] = "#1E293B",
            ["quote-border"] = "#F59E0B",
            ["table-header-bg"] = "#0EA5E9",
            ["table-stripe"] = "#172030",
            ["hr-color"] = "#334155"
        });

        var effective = tool.BuildEffectiveTheme(opts);
        var md = """
            # Main Heading
            ## Sub Heading
            A [link](https://example.com) and `inline()`.

            > Quote block

            ```csharp
            var x = 42;
            ```

            | Col A | Col B |
            | ----- | ----- |
            | 1     | 2     |

            ---
            """;

        var html = MarkdownHtmlRenderer.RenderHtmlDocument(md, effective, "Custom Test");

        Assert.Contains("background-color: #101820;", html);
        Assert.Contains("h1 { color: #F43F5E;", html);
        Assert.Contains("h2 { color: #38BDF8;", html);
        Assert.Contains("a { color: #A3E635;", html);
        Assert.Contains("background-color: #1E293B;", html);
        Assert.Contains("border-left: 4px solid #F59E0B;", html);
        Assert.Contains("background-color: #0EA5E9;", html);
        Assert.Contains("background-color: #172030;", html);
        Assert.Contains("border-top: 1px solid #334155;", html);
        // Ensure no external stylesheet/script CDNs were injected into <head>
        var head = html[..html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase)];
        Assert.DoesNotContain("https://", head, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", head, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MarkdownToPdfTool_PassesIsolatedProfileAndSavesCustomTheme()
    {
        var mdPath = Path.Combine(_root, "doc.md");
        var outPdf = Path.Combine(_root, "doc.pdf");
        await File.WriteAllTextAsync(mdPath, "# Hello\n\nBody text");

        var runner = new CapturingBrowserRunner();
        var tool = new MarkdownToPdfTool(runner, () => @"C:\fake\chrome.exe", _root);
        var opts = new ToolOptionValues(new Dictionary<string, object?>
        {
            ["theme"] = "sepia",
            ["h1-color"] = "#E11D48",
            ["save-theme"] = "my-sepia"
        });

        var res = await tool.ExecuteAsync(new ConversionRequest([mdPath], outPdf, opts));
        Assert.True(res.Succeeded, res.ErrorMessage);
        Assert.Contains(runner.LastArgs, a => a.StartsWith("--user-data-dir=", StringComparison.Ordinal));
        Assert.Contains(runner.LastArgs, a => a == "--headless=new");
        Assert.Contains(runner.LastArgs, a => a == "--no-pdf-header-footer");
        Assert.Contains(runner.LastArgs, a => a.StartsWith("--print-to-pdf=", StringComparison.Ordinal));

        Assert.True(res.Metadata!.ContainsKey("savedThemePath"));
        Assert.True(File.Exists(res.Metadata["savedThemePath"]));
    }

    [Fact]
    public async Task MarkdownToPdf_LiveHeadlessBrowserAndCli_ProducesReadablePdf()
    {
        var deps = await new DependencyDetector().DetectAsync();
        var browser = deps.Items.FirstOrDefault(i => i.Kind == DependencyKind.EdgeOrChromeHeadless)?.ResolvedPath;
        if (string.IsNullOrWhiteSpace(browser))
        {
            return; // Skip gracefully if running on a host without Edge/Chrome/Brave.
        }

        var mdPath = Path.Combine(_root, "live.md");
        var pdfPath = Path.Combine(_root, "live.pdf");
        await File.WriteAllTextAsync(mdPath, """
            # Kerkenez Live PDF

            Custom themed markdown rendered completely offline.

            | Feature | Status |
            | ------- | ------ |
            | Themes  | Ready  |
            """);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = await CliHost.InvokeAsync(
            ["pdfmymd", mdPath, "--theme", "dark", "--h1-color", "#38BDF8", "--output", pdfPath, "--json"],
            stdout,
            stderr);

        Assert.Equal(0, exit);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        }

        Assert.True(File.Exists(pdfPath));
        using var pig = UglyToad.PdfPig.PdfDocument.Open(pdfPath);
        Assert.True(pig.NumberOfPages >= 1);
        var text = pig.GetPage(1).Text;
        Assert.Contains("Kerkenez", text);
        Assert.Contains("Themes", text);
    }

    private sealed class NoOpRunner : IExternalProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, false, false, TimeSpan.Zero));
    }

    private sealed class CapturingBrowserRunner : IExternalProcessRunner
    {
        public IReadOnlyList<string> LastArgs { get; private set; } = [];

        public async Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            LastArgs = request.Arguments;
            var printArg = request.Arguments.First(a => a.StartsWith("--print-to-pdf=", StringComparison.Ordinal));
            var outPdf = printArg["--print-to-pdf=".Length..];
            await File.WriteAllBytesAsync(outPdf, [0x25, 0x50, 0x44, 0x46], cancellationToken);
            return new ProcessRunResult(0, string.Empty, string.Empty, false, false, TimeSpan.Zero);
        }
    }
}
